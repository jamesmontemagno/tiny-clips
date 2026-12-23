using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using TinyClips.App.Controls;
using TinyClips.Core.Capture;
using TinyClips.Core.Editing;
using TinyClips.Core.Services;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System;
using WinRT.Interop;

namespace TinyClips.App;

internal sealed class ScreenshotPinWindow : Window
{
    private const int ExStyle = -20;
    private const int Layered = 0x80000;
    private const int Transparent = 0x20;
    private readonly byte[] _png;
    private readonly int _pixelWidth;
    private readonly int _pixelHeight;
    private readonly nint _hwnd;
    private readonly Image _image;
    private readonly ScrollViewer _viewport;
    private readonly Grid _root;
    private readonly MenuFlyout _actions = new();
    private readonly MenuFlyoutItem _clickThroughAction = new();
    private readonly CopiedToast _copied = new() { VerticalAlignment = VerticalAlignment.Center };
    private bool _nativeSize;
    private bool _clickThrough;
    private int _opacity = 100;
    private XamlRoot? _xamlRoot;
    private (PixelRect WorkArea, double Scale)? _nativeLayoutInputs;
    private (PointInt32 Cursor, PointInt32 Origin, int Width, bool Resize)? _drag;

    private ScreenshotPinWindow(byte[] png, BitmapImage source, string title)
    {
        _png = png;
        _pixelWidth = source.PixelWidth;
        _pixelHeight = source.PixelHeight;
        Title = title;
        _hwnd = WindowNative.GetWindowHandle(this);
        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsAlwaysOnTop = true;
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;

        _image = new Image { Source = source, Stretch = Stretch.Uniform };
        AutomationProperties.SetName(_image, title);
        _viewport = new ScrollViewer
        {
            Content = _image,
            IsTabStop = true,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            ZoomMode = ZoomMode.Disabled
        };
        _root = new Grid { ContextFlyout = _actions };
        _root.Children.Add(_viewport);
        // A pin can be small, so its copy note sits in the middle rather than at the bottom.
        _root.Children.Add(_copied);
        AutomationProperties.SetName(_viewport, $"Pinned screenshot: {title}");
        AutomationProperties.SetHelpText(_viewport, "Space opens pin actions. Escape closes the pin. Arrows move it. Shift plus arrows resize it.");
        _root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnKeyDown), handledEventsToo: true);
        _image.PointerPressed += OnPointerPressed;
        _image.PointerMoved += OnPointerMoved;
        _image.PointerReleased += (_, e) => _image.ReleasePointerCapture(e.Pointer);
        _image.PointerCaptureLost += (_, _) => _drag = null;
        _viewport.Loaded += (_, _) =>
        {
            if (_xamlRoot is not null) return;
            if (_viewport.XamlRoot is { } root)
            {
                _xamlRoot = root;
                root.Changed += OnRasterizationChanged;
                UpdateImageLayout();
            }
            _viewport.Focus(FocusState.Programmatic);
        };
        Closed += OnClosed;
        Content = _root;
        BuildActions();

        var display = GetCursorPos(out var cursor)
            ? DisplayArea.GetFromPoint(cursor, DisplayAreaFallback.Nearest)
            : DisplayArea.Primary;
        var work = WorkArea(display ?? DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest));
        var scale = Math.Min(1, Math.Min(work.Width * 0.55 / _pixelWidth, work.Height * 0.55 / _pixelHeight));
        var width = Math.Max(1, (int)Math.Round(_pixelWidth * scale));
        var height = Math.Max(1, (int)Math.Round(_pixelHeight * scale));
        AppWindowPlacement.PrepareForTargetWorkArea(AppWindow, _hwnd, work);
        AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - width) / 2,
            work.Y + (work.Height - height) / 2, width, height));
        AppWindow.Changed += OnAppWindowChanged;
    }

    internal static async Task<ScreenshotPinWindow> CreateAsync(
        SoftwareBitmap bitmap, string title, CancellationToken cancellationToken = default)
    {
        using var encoded = await ClipboardService.EncodeBitmapAsync(bitmap, cancellationToken);
        using var input = encoded.GetInputStreamAt(0).AsStreamForRead();
        using var bytes = new MemoryStream();
        await input.CopyToAsync(bytes, cancellationToken);
        var png = bytes.ToArray();
        using var displayStream = new MemoryStream(png, writable: false).AsRandomAccessStream();
        var source = new BitmapImage();
        await source.SetSourceAsync(displayStream);
        cancellationToken.ThrowIfCancellationRequested();
        var pin = new ScreenshotPinWindow(png, source, title);
        WindowCaptureVisibility.Register(pin, alwaysExcluded: true);
        try
        {
            pin.SetAppearance(100, clickThrough: false);
        }
        catch (Win32Exception)
        {
            pin.Close();
            throw;
        }
        var margins = new ShadowMargins { Bottom = 1 };
        var result = DwmExtendFrameIntoClientArea(pin._hwnd, in margins);
        if (result < 0)
            System.Diagnostics.Debug.WriteLine($"Pinned screenshot DWM shadow unavailable: 0x{result:X8}");
        return pin;
    }

    internal static async Task<ScreenshotPinWindow> CreateFromFileAsync(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied, new BitmapTransform(), ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.ColorManageToSRgb);
        return await CreateAsync(bitmap, Path.GetFileName(path));
    }

    internal void RestoreInteraction()
    {
        if (_clickThrough && !ApplyAppearance(_opacity, clickThrough: false)) return;
        if (_nativeSize)
        {
            _nativeLayoutInputs = null;
            RefitNativeViewport();
        }
        else
        {
            var work = WorkArea(DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest));
            MoveAndFit(work, AppWindow.Size.Width, AppWindow.Size.Height);
        }
        Activate();
        _viewport.Focus(FocusState.Keyboard);
    }

    private void BuildActions()
    {
        _actions.Items.Add(Item("Zoom 1:1", ShowNativePixels));
        _actions.Items.Add(Item("Make larger", () => Resize(AppWindow.Size.Width * 1.25)));
        _actions.Items.Add(Item("Make smaller", () => Resize(AppWindow.Size.Width * 0.8)));
        var opacity = new MenuFlyoutSubItem { Text = "Opacity" };
        foreach (var percent in new[] { 100, 80, 60, 40, 20 })
            opacity.Items.Add(Item($"{percent}%", () => ApplyAppearance(percent, _clickThrough)));
        _actions.Items.Add(opacity);
        _clickThroughAction.Text = "Enable click-through";
        _clickThroughAction.Click += (_, _) => ToggleClickThrough();
        _actions.Items.Add(_clickThroughAction);
        _actions.Items.Add(new MenuFlyoutSeparator());
        _actions.Items.Add(AsyncItem("Copy", CopyAsync));
        _actions.Items.Add(AsyncItem("Open in editor", () => ((App)Application.Current).OpenPinnedScreenshotAsync(_png)));
        _actions.Items.Add(Item("Close pin", Close));
    }

    private void ToggleClickThrough()
    {
        if (_clickThrough)
        {
            RestoreInteraction();
            return;
        }

        const string guidanceKey = "ScreenshotPinClickThroughExplained";
        var settings = App.Services.GetRequiredService<ISettingsService>();
        var firstUse = !settings.Get(guidanceKey, false);
        // A pin can be smaller than a ContentDialog. Use an owned system prompt instead.
        if (firstUse && MessageBox(_hwnd,
            "Clicks will go to the window behind this screenshot.\n\n" +
            "To use the pin again, open Tiny Clips from the system tray. Select Pinned screenshots " +
            "(the pin icon beside the title), choose the screenshot, then select Focus and enable interaction.",
            "Enable click-through?", 0x00000004 /* MB_YESNO */ | 0x00000040 /* MB_ICONINFORMATION */) != 6 /* IDYES */)
            return;

        if (ApplyAppearance(_opacity, clickThrough: true) && firstUse)
            settings.Set(guidanceKey, true);
    }

    private static MenuFlyoutItem Item(string text, Action action)
    {
        var item = new MenuFlyoutItem { Text = text };
        item.Click += (_, _) => action();
        return item;
    }

    private static MenuFlyoutItem AsyncItem(string text, Func<Task> action)
    {
        var item = new MenuFlyoutItem { Text = text };
        item.Click += async (_, _) => await action();
        return item;
    }

    private async Task CopyAsync()
    {
        try
        {
            using var stream = new MemoryStream(_png, writable: false).AsRandomAccessStream();
            await ClipboardService.SetBitmapContentAsync(stream);
            _copied.Show();
        }
        catch (Exception ex) when (ex is COMException or IOException or InvalidOperationException)
        {
            CrashDiagnostics.Log("Copy pinned screenshot", ex, handled: true);
            App.ShowMessageNotification("Couldn't copy the pinned screenshot.");
        }
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Escape: Close(); break;
            case VirtualKey.Space:
            case VirtualKey.F10 when ShiftDown():
                _actions.ShowAt(_root);
                break;
            case VirtualKey.C when InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down):
                _ = CopyAsync();
                break;
            case VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down:
                var dx = e.Key == VirtualKey.Left ? -12 : e.Key == VirtualKey.Right ? 12 : 0;
                var dy = e.Key == VirtualKey.Up ? -12 : e.Key == VirtualKey.Down ? 12 : 0;
                if (ShiftDown())
                    Resize(AppWindow.Size.Width + dx - dy);
                else
                    AppWindow.Move(new PointInt32(AppWindow.Position.X + dx, AppWindow.Position.Y + dy));
                break;
            default: return;
        }
        e.Handled = true;
    }

    private static bool ShiftDown() => InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
        .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(_image).Properties.IsLeftButtonPressed
            || !GetCursorPos(out var cursor) || !_image.CapturePointer(e.Pointer)) return;
        _drag = (cursor, AppWindow.Position, AppWindow.Size.Width, ShiftDown());
        _viewport.Focus(FocusState.Pointer);
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_drag is not { } drag || !GetCursorPos(out var cursor)) return;
        var dx = cursor.X - drag.Cursor.X;
        var dy = cursor.Y - drag.Cursor.Y;
        if (drag.Resize)
            Resize(drag.Width + (Math.Abs(dx) >= Math.Abs(dy) ? dx : dy * _pixelWidth / (double)_pixelHeight));
        else
            AppWindow.Move(new PointInt32(drag.Origin.X + dx, drag.Origin.Y + dy));
    }

    private static RectInt32 WorkArea(DisplayArea display)
    {
        var work = display.WorkArea;
        var bounds = display.OuterBounds;
        var desktop = ScreenshotPinNativeLayout.DesktopWorkArea(
            new PixelRect(bounds.X, bounds.Y, bounds.Width, bounds.Height),
            new PixelRect(work.X, work.Y, work.Width, work.Height));
        return new RectInt32(desktop.X, desktop.Y, desktop.Width, desktop.Height);
    }

    private void Resize(double proposedWidth)
    {
        var work = WorkArea(DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest));
        var ratio = _pixelWidth / (double)_pixelHeight;
        var maxWidth = Math.Max(1, Math.Min(work.Width, work.Height * ratio));
        var width = (int)Math.Round(Math.Clamp(proposedWidth, Math.Min(64, maxWidth), maxWidth));
        _nativeSize = false;
        MoveAndFit(work, width, Math.Max(1, (int)Math.Round(width / ratio)));
        UpdateImageLayout();
    }

    private void ShowNativePixels()
    {
        _nativeSize = true;
        _nativeLayoutInputs = null;
        UpdateImageLayout();
    }

    private void MoveAndFit(RectInt32 work, int width, int height)
    {
        var origin = AppWindow.Position;
        var fit = AppWindowPlacement.ClampToWorkArea(work, origin.X, origin.Y, width, height);
        if (origin.X != fit.X || origin.Y != fit.Y || AppWindow.Size.Width != fit.Width || AppWindow.Size.Height != fit.Height)
            AppWindow.MoveAndResize(fit);
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        Closed -= OnClosed;
        AppWindow.Changed -= OnAppWindowChanged;
        if (_xamlRoot is not null) _xamlRoot.Changed -= OnRasterizationChanged;
    }

    private void OnRasterizationChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (_nativeSize) RefitNativeViewport();
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (_nativeSize && (args.DidPositionChange || args.DidSizeChange)) RefitNativeViewport();
    }

    private void RefitNativeViewport()
    {
        var work = WorkArea(DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest));
        var workArea = new PixelRect(work.X, work.Y, work.Width, work.Height);
        var scale = _xamlRoot?.RasterizationScale ?? AppWindowPlacement.GetScaleForWindow(_hwnd);
        if (_nativeLayoutInputs is { } previous && previous == (workArea, scale)) return;
        _nativeLayoutInputs = (workArea, scale);

        var origin = AppWindow.Position;
        var layout = ScreenshotPinNativeLayout.Create(_pixelWidth, _pixelHeight, scale, workArea, origin.X, origin.Y);
        _image.Width = layout.ImageWidthDip;
        _image.Height = layout.ImageHeightDip;
        var viewport = layout.Viewport;
        if (origin.X != viewport.X || origin.Y != viewport.Y ||
            AppWindow.Size.Width != viewport.Width || AppWindow.Size.Height != viewport.Height)
        {
            AppWindow.MoveAndResize(new RectInt32(viewport.X, viewport.Y, viewport.Width, viewport.Height));
        }
    }

    private void UpdateImageLayout()
    {
        if (_nativeSize) RefitNativeViewport();
        else _image.Width = _image.Height = double.NaN;
        _image.Stretch = _nativeSize ? Stretch.Fill : Stretch.Uniform;
        _viewport.HorizontalScrollMode = _viewport.VerticalScrollMode = _nativeSize ? ScrollMode.Enabled : ScrollMode.Disabled;
        _viewport.HorizontalScrollBarVisibility = _viewport.VerticalScrollBarVisibility =
            _nativeSize ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
    }

    private bool ApplyAppearance(int opacity, bool clickThrough)
    {
        try
        {
            SetAppearance(opacity, clickThrough);
            _opacity = opacity;
            _clickThrough = clickThrough;
            _clickThroughAction.Text = clickThrough ? "Disable click-through" : "Enable click-through";
            return true;
        }
        catch (Win32Exception ex)
        {
            CrashDiagnostics.Log("Change pinned screenshot appearance", ex, handled: true);
            try { SetAppearance(_opacity, _clickThrough); }
            catch (Win32Exception restoreError)
            {
                CrashDiagnostics.Log("Restore pinned screenshot exclusion", restoreError, handled: true);
                Close();
            }
            App.ShowMessageNotification("Windows couldn't change the pin without affecting capture exclusion.");
            return false;
        }
    }

    private void SetAppearance(int opacity, bool clickThrough)
    {
        var style = GetWindowLong(_hwnd, ExStyle) & ~(Layered | Transparent);
        if (opacity != 100 || clickThrough) style |= Layered;
        if (clickThrough) style |= Transparent;
        Marshal.SetLastPInvokeError(0);
        if (SetWindowLong(_hwnd, ExStyle, style) == 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error != 0) throw new Win32Exception(error);
        }
        if ((style & Layered) != 0
            && !SetLayeredWindowAttributes(_hwnd, 0, (byte)Math.Round(opacity * 255 / 100d), 2))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        if (!OverlayWindowHelpers.ExcludeFromCapture(_hwnd))
            throw new CaptureVisibilityException(Marshal.GetLastPInvokeError(), excluded: true);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(nint hwnd, string text, string caption, uint type);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out PointInt32 point);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong(nint hwnd, int index, int value);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(nint hwnd, uint colorKey, byte alpha, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct ShadowMargins
    {
        public int Left, Right, Top, Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(nint hwnd, in ShadowMargins margins);
}
