using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using TinyClips.Core.Capture;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage;
using WinRT.Interop;
using VirtualKey = Windows.System.VirtualKey;

namespace TinyClips.App;

internal sealed class ScreenshotPreviewWindow : Window
{
    internal const int WidthDip = 252;
    internal const int HeightDip = 184;
    private readonly string _path;
    private readonly ScreenshotTemporaryFileLease? _lease;
    private readonly DispatcherQueueTimer _timer;
    private readonly nint _hwnd;
    private readonly SubclassProc _subclass = PreviewWindowProc;
    private readonly Button _copy;
    private readonly Image _thumbnail;
    private readonly TextBlock _status;
    private ScreenshotTemporaryFileLease? _dragLease;
    private bool _dragging;
    private bool _hovering;
    private bool _busy;
    private bool _keyboardFocus;
    private bool _closed;
    private bool _dismissAfterDrag;
    private bool _subclassInstalled;

    internal bool IsPinned { get; private set; }
    internal bool IsInteracting => _dragging || _busy || _keyboardFocus || _hovering;

    internal ScreenshotPreviewWindow(string path, ScreenshotTemporaryFileLease? lease, ICaptureSettings settings,
        Func<Task>? annotate, Func<Task<bool>> saveOrShow)
    {
        _path = path;
        _lease = lease;
        Title = "Screenshot Preview";
        _hwnd = WindowNative.GetWindowHandle(this);
        var presenter = OverlappedPresenter.CreateForContextMenu();
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;

        var root = new Grid
        {
            Padding = new Thickness(8),
            RowSpacing = 6,
            RequestedTheme = settings.Theme switch
            {
                AppTheme.Light => ElementTheme.Light,
                AppTheme.Dark => ElementTheme.Dark,
                _ => ElementTheme.Default,
            },
        };
        SystemBackdrop = new DesktopAcrylicBackdrop();
        root.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.PointerEntered += (_, _) => { _hovering = true; RestartTimeout(); };
        root.PointerExited += (_, _) => { _hovering = false; RestartTimeout(); };
        root.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Escape) return;
            e.Handled = true;
            Dismiss();
        };

        _thumbnail = new Image { Stretch = Stretch.Uniform, CanDrag = true };
        AutomationProperties.SetName(_thumbnail, "Screenshot thumbnail");
        ToolTipService.SetToolTip(_thumbnail, "Drag the screenshot into another app");
        _thumbnail.DragStarting += OnDragStarting;
        _thumbnail.DropCompleted += (_, _) => EndDrag();
        root.Children.Add(_thumbnail);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        _copy = ActionButton("Copy", "\uE8C8", async () =>
        {
            if (_lease is null) await ClipboardService.CopySavedClipAsync(_path, CaptureType.Screenshot);
            else await ClipboardService.CopyTemporaryScreenshotAsync(_path);
            return true;
        });
        actions.Children.Add(_copy);
        if (annotate is not null)
            actions.Children.Add(ActionButton("Annotate", "\uE70F", async () => { await annotate(); return true; }));
        actions.Children.Add(ActionButton(lease is null ? "Show in File Explorer" : "Save As…",
            lease is null ? "\uE8B7" : "\uE74E", saveOrShow));

        var pin = new ToggleButton { Content = new FontIcon { Glyph = "\uE718", FontSize = 15 } };
        NameAction(pin, "Pin preview");
        pin.Checked += (_, _) => { IsPinned = true; NameAction(pin, "Unpin preview"); RestartTimeout(); };
        pin.Unchecked += (_, _) => { IsPinned = false; NameAction(pin, "Pin preview"); RestartTimeout(); };
        actions.Children.Add(pin);
        actions.Children.Add(ActionButton("Close", "\uE711", () => Task.FromResult(true)));
        Grid.SetRow(actions, 1);
        root.Children.Add(actions);

        _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        Grid.SetRow(_status, 2);
        root.Children.Add(_status);
        Content = root;

        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(settings.ScreenshotPreviewTimeout);
        _timer.IsRepeating = false;
        _timer.Tick += (_, _) => Dismiss();
        Activated += (_, e) =>
        {
            _keyboardFocus = e.WindowActivationState != WindowActivationState.Deactivated;
            RestartTimeout();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            if (_subclassInstalled) RemoveWindowSubclass(_hwnd, _subclass, 1);
            _lease?.Dispose();
        };
    }

    internal async Task PrepareAsync()
    {
        _subclassInstalled = SetWindowSubclass(_hwnd, _subclass, 1, 0);
        if (!_subclassInstalled)
            throw new Win32Exception("Couldn't set nonactivating behavior for the screenshot preview.");
        if (!OverlayWindowHelpers.ExcludeFromCapture(_hwnd))
            throw new CaptureVisibilityException(Marshal.GetLastWin32Error(), excluded: true);
        WindowCaptureVisibility.Register(this, alwaysExcluded: true);

        using var lease = _lease?.Retain();
        var file = await StorageFile.GetFileFromPathAsync(_path);
        using var stream = await file.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        stream.Seek(0);
        var image = new BitmapImage();
        if (decoder.OrientedPixelWidth >= decoder.OrientedPixelHeight) image.DecodePixelWidth = 640;
        else image.DecodePixelHeight = 640;
        await image.SetSourceAsync(stream);
        if (!_closed) _thumbnail.Source = image;
    }

    internal AppWindowTarget PreparePosition(MonitorInfo? monitor) =>
        AppWindowPlacement.PrepareForTargetMonitor(AppWindow, _hwnd, monitor);

    internal void Place(AppWindowTarget target, int index)
    {
        var work = target.WorkArea;
        var width = AppWindowPlacement.DipToPixels(WidthDip, target.Scale);
        var height = AppWindowPlacement.DipToPixels(HeightDip, target.Scale);
        var gap = AppWindowPlacement.DipToPixels(8, target.Scale);
        var margin = AppWindowPlacement.DipToPixels(16, target.Scale);
        AppWindow.MoveAndResize(AppWindowPlacement.ClampToWorkArea(work, work.X + work.Width - width - margin,
            work.Y + work.Height - margin - height - index * (height + gap), width, height));
    }

    internal void ShowPreview()
    {
        AppWindow.Show(activateWindow: false);
        RestartTimeout();
    }

    internal void FocusPreview()
    {
        Activate();
        _copy.Focus(FocusState.Programmatic);
    }

    internal void Dismiss()
    {
        if (_closed) return;
        if (_dragging) _dismissAfterDrag = true;
        else Close();
    }

    private void RestartTimeout()
    {
        if (_closed) return;
        _timer.Stop();
        if (!IsInteracting && !IsPinned) _timer.Start();
    }

    private Button ActionButton(string name, string glyph, Func<Task<bool>> action)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 15 } };
        NameAction(button, name);
        button.Click += async (_, _) =>
        {
            if (_busy) return;
            _busy = true;
            RestartTimeout();
            using var lease = _lease?.Retain();
            try
            {
                if (await action()) Dismiss();
            }
            catch (Exception ex)
            {
                ShowActionError(name, ex);
            }
            finally
            {
                _busy = false;
                RestartTimeout();
            }
        };
        return button;
    }

    private static void NameAction(Control button, string name)
    {
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
    }

    private async void OnDragStarting(UIElement sender, DragStartingEventArgs e)
    {
        if (_dragging) { e.Cancel = true; return; }
        _dragging = true;
        RestartTimeout();
        var deferral = e.GetDeferral();
        try
        {
            _dragLease = _lease?.Retain();
            var file = await StorageFile.GetFileFromPathAsync(_path);
            e.Data.SetStorageItems([file], readOnly: true);
            e.AllowedOperations = DataPackageOperation.Copy;
        }
        catch (Exception ex)
        {
            e.Cancel = true;
            EndDrag();
            ShowActionError("Drag", ex);
        }
        finally { deferral.Complete(); }
    }

    private void EndDrag()
    {
        _dragging = false;
        _dragLease?.Dispose();
        _dragLease = null;
        if (_dismissAfterDrag) Dismiss();
        RestartTimeout();
    }

    private void ShowActionError(string action, Exception exception)
    {
        CrashDiagnostics.Log($"Screenshot preview: {action}", exception, handled: true);
        if (_closed) return;
        _status.Text = "Couldn't complete that action.";
        _status.Visibility = Visibility.Visible;
        var peer = FrameworkElementAutomationPeer.FromElement(_status)
            ?? FrameworkElementAutomationPeer.CreatePeerForElement(_status);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private static nint PreviewWindowProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data) =>
        message == 0x0021 /* WM_MOUSEACTIVATE */ ? 3 /* MA_NOACTIVATE */ : DefSubclassProc(hwnd, message, wParam, lParam);

    private delegate nint SubclassProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint hwnd, SubclassProc proc, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc proc, nuint id);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);
}
