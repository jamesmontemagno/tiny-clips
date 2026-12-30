using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
#if TINYCLIPS_STORE_BUILD
using Windows.Services.Store;
using WinRT.Interop;
#endif

namespace TinyClips.App;

/// <summary>Store review and feedback prompt with a stable HWND for the native Store flow.</summary>
public sealed partial class StoreReviewPromptWindow : Window
{
    private const int MinimumWidthDip = 440;
    private const int MinimumHeightDip = 340;
    private const int WindowWidthDip = 500;
    private const int WindowHeightDip = 370;

    private readonly Action<bool> _onClosed;
    private readonly Action? _onReviewSucceeded;
    private readonly WindowChromeController _chromeController;
    private bool _isManualPrompt;
    private bool _reviewAttempted;
    private bool _reviewInProgress;
    private bool _reviewCompleted;
    private bool _isClosed;
    private bool _feedbackRequested;
    private string? _lastReviewFailureMessage;

    public StoreReviewPromptWindow(
        Action<bool> onClosed,
        bool isManualPrompt = false,
        Action? onReviewSucceeded = null)
    {
        _onClosed = onClosed;
        _onReviewSucceeded = onReviewSucceeded;
        InitializeComponent();
        Title = AppText.Get("ExtraPrefReviewBar.Title");

        if (isManualPrompt)
        {
            EnableManualMode();
        }

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        WindowCaptureVisibility.Register(this, alwaysExcluded: true);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindowPlacement.CenterInCurrentWorkAreaAtDipSize(
            AppWindow,
            hwnd,
            WindowWidthDip,
            WindowHeightDip);
        _chromeController = new WindowChromeController(
            this,
            RootGrid,
            MinimumWidthDip,
            MinimumHeightDip);

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
        }

        RootGrid.RequestedTheme = App.Services.GetRequiredService<ICaptureSettings>().Theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };

        RootGrid.KeyDown += OnRootKeyDown;
        RootGrid.Loaded += OnRootLoaded;
        AppWindow.Closing += OnAppWindowClosing;
        Closed += OnWindowClosed;
    }

    private void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        RootGrid.Loaded -= OnRootLoaded;
        (_isManualPrompt ? ReviewButton : NotNowButton).Focus(FocusState.Programmatic);
    }

    internal void EnableManualMode()
    {
        if (_isClosed)
        {
            return;
        }

        _isManualPrompt = true;
        NotNowButton.Content = AppText.Get("ExtraPrefClose");
        AutomationProperties.SetName(NotNowButton, AppText.Get("ExtraPrefClosePrompt"));
        AutomationProperties.SetHelpText(NotNowButton, AppText.Get("ExtraPrefCloseHelp"));

        if (!_reviewInProgress && !_reviewCompleted)
        {
            _reviewAttempted = false;
            ReviewButton.IsEnabled = true;
            if (_lastReviewFailureMessage is not null)
            {
                ReviewStatusBar.Message = FormatFailureMessage(_lastReviewFailureMessage);
                RootGrid.UpdateLayout();
                ReviewStatusBar.StartBringIntoView();
            }

            if (RootGrid.IsLoaded)
            {
                ReviewButton.Focus(FocusState.Programmatic);
            }
        }
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Escape || _reviewInProgress || _isClosed)
        {
            return;
        }

        e.Handled = true;
        Close();
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        // Alt+F4 and the title-bar close button must not invalidate the owner HWND while the
        // native Store surface is active.
        if (_reviewInProgress)
        {
            args.Cancel = true;
        }
    }

    private void OnNotNowClicked(object sender, RoutedEventArgs e)
    {
        if (!_reviewInProgress && !_isClosed)
        {
            Close();
        }
    }

    private void OnFeedbackClicked(object sender, RoutedEventArgs e)
    {
        if (_reviewInProgress || _isClosed)
        {
            return;
        }

        _feedbackRequested = true;
        Close();
    }

    private void OnReviewClicked(object sender, RoutedEventArgs e)
#if TINYCLIPS_STORE_BUILD
        => _ = RequestReviewAsync();
#else
    {
        if (_reviewAttempted || _reviewInProgress || _isClosed)
        {
            return;
        }

        _reviewAttempted = true;
        _reviewInProgress = true;
        ReviewButton.IsEnabled = false;
        FeedbackButton.IsEnabled = false;
        NotNowButton.IsEnabled = false;
        ReviewBusyPanel.Visibility = Visibility.Visible;
        ReviewStatusBar.IsOpen = false;

        ReportReviewFailure(AppText.Get("ExtraPrefReviewStoreOnly"));
    }
#endif

#if TINYCLIPS_STORE_BUILD
    private async Task RequestReviewAsync()
    {
        if (_reviewAttempted || _reviewInProgress || _isClosed)
        {
            return;
        }

        _reviewAttempted = true;
        _reviewInProgress = true;
        ReviewButton.IsEnabled = false;
        FeedbackButton.IsEnabled = false;
        NotNowButton.IsEnabled = false;
        ReviewBusyPanel.Visibility = Visibility.Visible;
        ReviewStatusBar.IsOpen = false;

        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hwnd == 0 || _isClosed)
            {
                ReportReviewFailure(AppText.Get("ExtraPrefReviewInvalid"));
                return;
            }

            var context = StoreContext.GetDefault();
            InitializeWithWindow.Initialize(context, hwnd);
            var result = await context.RequestRateAndReviewAppAsync();
            if (result.ExtendedError is { } error)
            {
                ReportReviewFailure(
                    GetReviewFailureMessage(result.Status),
                    error);
                return;
            }

            switch (result.Status)
            {
                case StoreRateAndReviewStatus.Succeeded:
                    _reviewCompleted = true;
                    try
                    {
                        _onReviewSucceeded?.Invoke();
                    }
                    catch (Exception ex)
                    {
                        ReportReviewFailure(
                            AppText.Get("ExtraPrefReviewForgot"),
                            ex,
                            reviewCompleted: true);
                        return;
                    }

                    _reviewInProgress = false;
                    Close();
                    return;
                case StoreRateAndReviewStatus.CanceledByUser:
                    _reviewInProgress = false;
                    Close();
                    return;
                case StoreRateAndReviewStatus.NetworkError:
                case StoreRateAndReviewStatus.Error:
                    ReportReviewFailure(GetReviewFailureMessage(result.Status));
                    return;
                default:
                    ReportReviewFailure(AppText.Get("ExtraPrefReviewIncomplete"));
                    return;
            }
        }
        catch (Exception ex)
        {
            ReportReviewFailure(
                _reviewCompleted
                    ? AppText.Get("ExtraPrefReviewCloseError")
                    : AppText.Get("ExtraPrefReviewFlowError"),
                ex,
                reviewCompleted: _reviewCompleted);
        }
    }

    private static string GetReviewFailureMessage(StoreRateAndReviewStatus status) =>
        status == StoreRateAndReviewStatus.NetworkError
            ? AppText.Get("ExtraPrefReviewNetwork")
            : AppText.Get("ExtraPrefReviewIncomplete");
#endif

    private string FormatFailureMessage(string message) =>
        _isManualPrompt
            ? AppText.Format("ExtraPrefReviewRetry", message)
            : AppText.Format("ExtraPrefReviewNoRetry", message);

    private void ReportReviewFailure(
        string message,
        Exception? exception = null,
        bool reviewCompleted = false)
    {
        _reviewInProgress = false;
        _reviewCompleted = reviewCompleted;
        ReviewBusyPanel.Visibility = Visibility.Collapsed;
        _lastReviewFailureMessage = reviewCompleted ? null : message;
        ReviewStatusBar.Title = reviewCompleted ? AppText.Get("ExtraPrefReviewSent") : AppText.Get("ExtraPrefReviewFailed");
        ReviewStatusBar.Message = reviewCompleted ? message : FormatFailureMessage(message);
        ReviewStatusBar.IsOpen = true;
        RootGrid.UpdateLayout();
        ReviewStatusBar.StartBringIntoView();
        ReviewButton.IsEnabled = _isManualPrompt && !reviewCompleted;
        if (ReviewButton.IsEnabled)
        {
            _reviewAttempted = false;
        }

        FeedbackButton.IsEnabled = true;
        NotNowButton.IsEnabled = true;
        NotNowButton.Content = AppText.Get("ExtraPrefClose");
        AutomationProperties.SetName(NotNowButton, AppText.Get("ExtraPrefClosePrompt"));
        AutomationProperties.SetHelpText(NotNowButton, AppText.Get("ExtraPrefClosePromptHelp"));

        if (exception is not null)
        {
            Debug.WriteLine($"Store review request failed: {exception}");
        }

        (ReviewButton.IsEnabled ? ReviewButton : NotNowButton).Focus(FocusState.Programmatic);
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        RootGrid.KeyDown -= OnRootKeyDown;
        RootGrid.Loaded -= OnRootLoaded;
        AppWindow.Closing -= OnAppWindowClosing;
        Closed -= OnWindowClosed;
        _onClosed(_feedbackRequested);
    }
}
