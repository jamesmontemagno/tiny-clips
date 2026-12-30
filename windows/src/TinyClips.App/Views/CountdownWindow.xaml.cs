using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media.Animation;
using TinyClips.Core.Capture;
using Windows.Graphics;
using WinRT.Interop;

namespace TinyClips.App;

/// <summary>
/// A centered, circular countdown badge shown before a capture begins. Capture visibility follows the session's
/// inclusion preference unless a frozen screenshot is being acquired.
/// </summary>
public sealed partial class CountdownWindow : Window
{
    private const int ShapeInsetDip = 2;
    private const int FadeOutMs = 140;
    private const int DigitFadeOutMs = 90;

    private CountdownWindow(bool alwaysExcluded)
    {
        InitializeComponent();
        WindowCaptureVisibility.Register(this, alwaysExcluded: alwaysExcluded);
        ConfigurePresenter();
    }

    /// <summary>
    /// Returns only after the desktop compositor has presented the desktop without the badge.
    /// </summary>
    public static async Task RunAsync(
        int seconds,
        MonitorInfo? monitor = null,
        CancellationToken cancellationToken = default,
        bool nonActivating = false,
        bool alwaysExcluded = false,
        Action? cancelRecording = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var window = new CountdownWindow(alwaysExcluded);
        void OnCancel(object sender, RoutedEventArgs args) => cancelRecording?.Invoke();
        try
        {
            if (cancelRecording is not null)
            {
                window.CountView.Height = 50;
                window.CountView.Margin = new Thickness(0, 0, 0, 28);
                window.CancelButton.Visibility = Visibility.Visible;
                window.CancelButton.Click += OnCancel;
            }

            if (nonActivating)
            {
                window.AppWindow.Show(false);
            }
            else
            {
                window.Activate();
            }
            CaptureFlowTrace.Mark("countdown: window shown");

            // Applying SetWindowRgn before the first present can leave the surface blank.
            window.CenterOnMonitor(monitor);
            await window.CountDownAsync(Math.Max(1, seconds), cancellationToken);
            window.AppWindow.Hide();
        }
        finally
        {
            window.CancelButton.Click -= OnCancel;
            window.Close();
        }

        // Monitor capture uses the first WGC frame, which can still contain a just-hidden window.
        Marshal.ThrowExceptionForHR(DwmFlush());
        cancellationToken.ThrowIfCancellationRequested();
        CaptureFlowTrace.Mark("countdown: overlay cleared");
    }

    private async Task CountDownAsync(int seconds, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        FadeBadge(1, 180);
        for (var remaining = seconds; remaining > 0; remaining--)
        {
            AnimateCountText(remaining);
            var deadline = TimeSpan.FromSeconds(seconds - remaining + 1);
            // Finish each transition inside its second, including the fade before capture.
            var fadeMs = remaining == 1 ? FadeOutMs : DigitFadeOutMs;
            await WaitUntilAsync(deadline - TimeSpan.FromMilliseconds(fadeMs));
            if (remaining == 1)
            {
                FadeBadge(0, fadeMs);
            }
            else
            {
                AnimateCountOut();
            }
            await WaitUntilAsync(deadline);
        }
        CaptureFlowTrace.Mark("countdown: reached zero");

        Task WaitUntilAsync(TimeSpan deadline)
        {
            var delay = deadline - clock.Elapsed;
            return Task.Delay(delay > TimeSpan.Zero ? delay : TimeSpan.Zero, cancellationToken);
        }
    }

    private void AnimateCountText(int remaining)
    {
        var finalSecond = remaining == 1;
        CountText.Text = remaining.ToString();
        AutomationProperties.SetName(CountText, AppText.Count("PickerCountdownSeconds", remaining));
        CountText.Opacity = 0;
        CountScale.ScaleX = CountScale.ScaleY = 0.94;
        var scale = finalSecond ? 1.2 : 1;

        var storyboard = new Storyboard();
        storyboard.Children.Add(CreateAnimation(CountText, "Opacity", 1, 160));
        storyboard.Children.Add(CreateAnimation(CountScale, "ScaleX", scale, finalSecond ? 280 : 180));
        storyboard.Children.Add(CreateAnimation(CountScale, "ScaleY", scale, finalSecond ? 280 : 180));
        storyboard.Begin();
    }

    private void AnimateCountOut()
    {
        var storyboard = new Storyboard();
        storyboard.Children.Add(CreateAnimation(CountText, "Opacity", 0, DigitFadeOutMs));
        storyboard.Children.Add(CreateAnimation(CountScale, "ScaleX", 0.94, DigitFadeOutMs));
        storyboard.Children.Add(CreateAnimation(CountScale, "ScaleY", 0.94, DigitFadeOutMs));
        storyboard.Begin();
    }

    private void FadeBadge(double to, int milliseconds)
    {
        var storyboard = new Storyboard();
        storyboard.Children.Add(CreateAnimation(CountdownBadge, "Opacity", to, milliseconds));
        storyboard.Begin();
    }

    private static DoubleAnimation CreateAnimation(DependencyObject target, string property, double to, int milliseconds)
    {
        var animation = new DoubleAnimation
        {
            To = to,
            Duration = TimeSpan.FromMilliseconds(milliseconds),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        return animation;
    }

    private void ConfigurePresenter()
    {
        var presenter = OverlappedPresenter.CreateForContextMenu();
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);

        AppWindow.IsShownInSwitchers = false;
    }

    private void CenterOnMonitor(MonitorInfo? monitor)
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        var target = AppWindowPlacement.PrepareForTargetMonitor(AppWindow, hwnd, monitor);
        var work = target.WorkArea;
        var side = AppWindowPlacement.DipToPixels(BadgeFace.Width + 2 * ShapeInsetDip, target.Scale);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = side;
            presenter.PreferredMinimumHeight = side;
        }

        AppWindow.Resize(new SizeInt32(side, side));
        // Windows can enforce a wider minimum. Center the actual host, not the requested square.
        var size = AppWindow.Size;
        AppWindow.Move(new PointInt32(
            work.X + (work.Width - size.Width) / 2,
            work.Y + (work.Height - size.Height) / 2));

        OverlayWindowHelpers.RemoveSystemBorder(hwnd);
        OverlayWindowHelpers.ApplyCenteredCircularRegion(hwnd, size.Width, size.Height, side);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();
}
