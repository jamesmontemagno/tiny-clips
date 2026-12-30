using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using TinyClips.App.Controls;
using TinyClips.Core.Capture;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.UI.ViewManagement;
using WinRT.Interop;
using VirtualKey = Windows.System.VirtualKey;

namespace TinyClips.App;

public sealed partial class ScreenshotPreviewWindow : Window
{
    internal const int WidthDip = 252;
    internal const int HeightDip = 184;
    private static readonly TimeSpan CopiedHold = TimeSpan.FromMilliseconds(600);
    private readonly string _path;
    private readonly ScreenshotTemporaryFileLease? _lease;
    private readonly DispatcherQueueTimer _timer;
    private readonly nint _hwnd;
    private readonly SubclassProc _subclass = PreviewWindowProc;
    private ScreenshotTemporaryFileLease? _dragLease;
    private bool _dragging;
    private bool _hovering;
    private bool _busy;
    private bool _keyboardFocus;
    private bool _closed;
    private bool _leaving;
    private bool _dismissAfterDrag;
    private bool _subclassInstalled;

    internal bool IsPinned { get; private set; }
    internal bool IsInteracting => _dragging || _busy || _keyboardFocus || _hovering;

    internal ScreenshotPreviewWindow(string path, ScreenshotTemporaryFileLease? lease, ICaptureSettings settings,
        Func<Task>? annotate, Func<Task<bool>> saveOrShow)
    {
        InitializeComponent();
        _path = path;
        _lease = lease;
        Title = AppText.Get("OverlayUIPreview");
        _hwnd = WindowNative.GetWindowHandle(this);
        var presenter = OverlappedPresenter.CreateForContextMenu();
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;

        PreviewCard.RequestedTheme = settings.Theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        LeaveStack.Completed += (_, _) => Dismiss();
        PreviewCard.PointerEntered += (_, _) => { _hovering = true; RestartTimeout(); };
        PreviewCard.PointerExited += (_, _) => { _hovering = false; RestartTimeout(); };
        PreviewCard.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Escape) return;
            e.Handled = true;
            LeavePreview();
        };

        Thumbnail.DragStarting += OnDragStarting;
        Thumbnail.DropCompleted += (_, _) => EndDrag();

        BindAction(CopyButton, AppText.Get("OverlayUICopyShot"), async () =>
        {
            if (_lease is null) await ClipboardService.CopySavedClipAsync(_path, CaptureType.Screenshot);
            else await ClipboardService.CopyTemporaryScreenshotAsync(_path);
            // Show the check mark before the preview leaves, so the copy is seen to work.
            CopyFeedback.Show(CopyButton);
            await Task.Delay(CopiedHold);
            return !_closed;
        });
        if (annotate is not null)
            BindAction(AnnotateButton, AppText.Get("OverlayUIAnnotate"), async () => { await annotate(); return true; });
        else
            AnnotateButton.Visibility = Visibility.Collapsed;
        FileIcon.Glyph = lease is null ? "\uE8B7" : "\uE74E";
        BindAction(FileButton, lease is null ? AppText.Get("MenuShowInExplorer") : AppText.Get("EditorSaveAsLabel.Text"), saveOrShow);
        NameAction(PinButton, AppText.Get("OverlayUIPin"));
        PinButton.Checked += (_, _) => SetPinned(true);
        PinButton.Unchecked += (_, _) => SetPinned(false);
        NameAction(CloseButton, AppText.Get("OverlayUIClose"));
        CloseButton.Click += (_, _) => LeavePreview();

        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(settings.ScreenshotPreviewTimeout);
        _timer.IsRepeating = false;
        _timer.Tick += (_, _) => LeavePreview();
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
        if (!_closed) Thumbnail.Source = image;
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
        if (new UISettings().AnimationsEnabled) EnterStack.Begin();
        RestartTimeout();
    }

    internal void FocusPreview()
    {
        if (_closed || _leaving) return;
        Activate();
        CopyButton.Focus(FocusState.Keyboard);
    }

    private void LeavePreview()
    {
        if (_closed || _leaving) return;
        if (_dragging || !new UISettings().AnimationsEnabled)
        {
            Dismiss();
            return;
        }
        _leaving = true;
        _timer.Stop();
        PreviewCard.IsHitTestVisible = false;
        LeaveStack.Begin();
    }

    // Stack eviction, shutdown and failed preparation need synchronous cleanup.
    internal void Dismiss()
    {
        if (_closed) return;
        if (_dragging) _dismissAfterDrag = true;
        else Close();
    }

    private void RestartTimeout()
    {
        if (_closed || _leaving) return;
        _timer.Stop();
        if (!IsInteracting && !IsPinned) _timer.Start();
    }

    private void SetPinned(bool pinned)
    {
        IsPinned = pinned;
        PinIcon.Glyph = pinned ? "\uE77A" : "\uE718";
        NameAction(PinButton, pinned ? AppText.Get("OverlayUIUnpin") : AppText.Get("OverlayUIPin"));
        RestartTimeout();
    }

    private void BindAction(Button button, string name, Func<Task<bool>> action)
    {
        NameAction(button, name);
        button.Click += async (_, _) =>
        {
            if (_busy || _closed || _leaving) return;
            _busy = true;
            RestartTimeout();
            using var lease = _lease?.Retain();
            try
            {
                if (await action()) LeavePreview();
            }
            catch (Exception ex)
            {
                ShowActionError(button.Name, ex);
            }
            finally
            {
                _busy = false;
                RestartTimeout();
            }
        };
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
            e.Data.SetStorageItems(new IStorageItem[] { file }, readOnly: true);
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
        StatusText.Text = AppText.Get("OverlayUIActionFailed");
        StatusText.Visibility = Visibility.Visible;
        AutomationProperties.SetName(StatusText, StatusText.Text);
        var peer = FrameworkElementAutomationPeer.FromElement(StatusText)
            ?? FrameworkElementAutomationPeer.CreatePeerForElement(StatusText);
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
