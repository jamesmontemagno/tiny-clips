using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Graphics.Canvas;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using TinyClips.Core.Capture;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;
using Windows.System;

namespace TinyClips.App;

public sealed partial class ScreenPickerItem(MonitorInfo monitor, string title, string subtitle) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewPlaceholderVisibility))]
    private ImageSource? preview;

    [ObservableProperty]
    private string previewStatus = AppText.Get("PickerLoadingPreview");

    public MonitorInfo Monitor { get; } = monitor;
    public string Title { get; } = title;
    public string Subtitle { get; } = subtitle;
    public string AccessibleName => AppText.Format("PickerAccessibleDetails", Title, Subtitle);
    public Visibility PreviewPlaceholderVisibility => Preview is null ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>
/// A centered overlay that lets the user pick which physical display to capture when
/// more than one monitor is present. Resolves with the chosen monitor, or null on cancel.
/// </summary>
public sealed partial class ScreenPickerWindow : Window
{
    private const int CornerRadiusDip = 8;

    private readonly TaskCompletionSource<MonitorInfo?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<ScreenPickerItem> _items = [];
    private MonitorInfo? _selectedMonitor;
    private bool _layoutApplied;
    private int _windowWidth;
    private int _windowHeight;
    private double _windowScale = 1.0;

    private ScreenPickerWindow(IReadOnlyList<MonitorInfo> monitors)
    {
        InitializeComponent();
        Title = AppText.Get("PickerDisplayWindow.Title");
        WindowCaptureVisibility.Register(this, alwaysExcluded: true);
        ConfigurePresenter();
        RootGrid.KeyDown += OnKeyDown;
        Activated += OnActivated;
        Closed += OnClosed;

        for (var i = 0; i < monitors.Count; i++)
        {
            var m = monitors[i];
            var title = m.IsPrimary
                ? AppText.Format("PickerPrimaryDisplay", i + 1)
                : AppText.Format("PickerDisplayNumber", i + 1);
            _items.Add(new ScreenPickerItem(m, title, $"{m.Width} × {m.Height}"));
        }

        ScreenList.ItemsSource = _items;
        CenterOnPrimaryDisplay(560, monitors.Count > 2 ? 500 : 320);
    }

    public static async Task<MonitorInfo?> RunAsync(
        IReadOnlyList<MonitorInfo> monitors,
        IReadOnlyDictionary<nint, CapturedFrame>? frozenBackdrops = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var window = new ScreenPickerWindow(monitors);
        if (frozenBackdrops is not null)
        {
            foreach (var item in window._items)
            {
                if (frozenBackdrops.TryGetValue(item.Monitor.HMonitor, out var frame))
                {
                    _ = window.LoadFrozenPreviewAsync(item, frame);
                }
                else
                {
                    item.PreviewStatus = AppText.Get("PickerPreviewUnavailable");
                }
            }
        }
        else
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
            if (OverlayWindowHelpers.ExcludeFromCapture(hwnd))
            {
                // Start the one-shot captures before activation. Showing the picker triggers composition
                // without putting the picker itself in the frames.
                _ = window.LoadPreviewsAsync(App.Services.GetRequiredService<IScreenCaptureService>());
            }
            else
            {
                Debug.WriteLine($"Display previews skipped: could not exclude the picker (Win32 {Marshal.GetLastWin32Error()}).");
                foreach (var item in window._items)
                {
                    item.PreviewStatus = AppText.Get("PickerPreviewUnavailable");
                }
            }
        }
        try
        {
            window.Activate();
            return await window._result.Task.WaitAsync(token);
        }
        finally
        {
            window.Complete(null);
        }
    }

    private async Task LoadPreviewsAsync(IScreenCaptureService capture)
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var previews = Task.WhenAll(_items.Select(item => LoadPreviewAsync(capture, item, cancellation.Token)));
        if (await Task.WhenAny(previews, _result.Task) != previews)
        {
            cancellation.Cancel();
        }

        await previews;
    }

    private async Task LoadPreviewAsync(IScreenCaptureService capture, ScreenPickerItem item, CancellationToken token)
    {
        try
        {
            var frame = await capture.CaptureMonitorAsync(item.Monitor.HMonitor, cancellationToken: token);
            if (_result.Task.IsCompleted)
            {
                return;
            }

            await SetPreviewAsync(item, frame, token);
        }
        catch (Exception ex) when (ex is COMException or SharpGen.Runtime.SharpGenException
            or ArgumentException or InvalidOperationException or NotSupportedException or TimeoutException
            or UnauthorizedAccessException or OperationCanceledException)
        {
            if (!_result.Task.IsCompleted)
            {
                Debug.WriteLine($"Preview unavailable for {item.Title}: {ex}");
                item.PreviewStatus = AppText.Get("PickerPreviewUnavailable");
            }
        }
    }

    private async Task LoadFrozenPreviewAsync(ScreenPickerItem item, CapturedFrame frame)
    {
        try
        {
            await SetPreviewAsync(item, frame, CancellationToken.None);
        }
        catch (Exception ex) when (ex is COMException or SharpGen.Runtime.SharpGenException
            or ArgumentException or InvalidOperationException or NotSupportedException
            or UnauthorizedAccessException)
        {
            if (!_result.Task.IsCompleted)
            {
                Debug.WriteLine($"Frozen preview unavailable for {item.Title}: {ex}");
                item.PreviewStatus = AppText.Get("PickerPreviewUnavailable");
            }
        }
    }

    private async Task SetPreviewAsync(ScreenPickerItem item, CapturedFrame frame, CancellationToken token)
    {
        using var bitmap = await Task.Run(() => CreateThumbnail(frame), token);
        if (_result.Task.IsCompleted)
        {
            return;
        }

        var image = new SoftwareBitmapSource();
        await image.SetBitmapAsync(bitmap);
        if (!_result.Task.IsCompleted)
        {
            item.Preview = image;
        }
    }

    private static SoftwareBitmap CreateThumbnail(CapturedFrame frame)
    {
        var scale = Math.Min(1, Math.Min(480.0 / frame.Width, 270.0 / frame.Height));
        var width = Math.Max(1, (int)Math.Round(frame.Width * scale));
        var height = Math.Max(1, (int)Math.Round(frame.Height * scale));

        var device = CanvasDevice.GetSharedDevice();
        using var source = CanvasBitmap.CreateFromBytes(
            device, frame.BgraPixels, frame.Width, frame.Height, DirectXPixelFormat.B8G8R8A8UIntNormalized, 96,
            CanvasAlphaMode.Premultiplied);
        using var thumbnail = new CanvasRenderTarget(device, width, height, 96);
        using (var drawing = thumbnail.CreateDrawingSession())
        {
            drawing.Clear(Microsoft.UI.Colors.Transparent);
            drawing.DrawImage(source, new Rect(0, 0, width, height), source.Bounds, 1, CanvasImageInterpolation.HighQualityCubic);
        }

        return SoftwareBitmap.CreateCopyFromBuffer(
            thumbnail.GetPixelBytes().AsBuffer(), BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Premultiplied);
    }

    private void OnScreenClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ScreenPickerItem item)
        {
            Complete(item.Monitor);
        }
    }

    private void OnScreenContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is ScreenPickerItem item)
        {
            AutomationProperties.SetName(args.ItemContainer, item.AccessibleName);
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Complete(null);

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated || _layoutApplied)
        {
            return;
        }

        _layoutApplied = true;
        OverlayWindowHelpers.ApplyRoundedRegion(
            WinRT.Interop.WindowNative.GetWindowHandle(this),
            _windowWidth, _windowHeight, _windowScale, CornerRadiusDip);
        ScreenList.Focus(FocusState.Programmatic);
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            Complete(null);
        }
    }

    private void ConfigurePresenter()
    {
        var presenter = OverlappedPresenter.CreateForContextMenu();
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);

        AppWindow.IsShownInSwitchers = false;
    }

    private void CenterOnPrimaryDisplay(int width, int height)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var scale = AppWindowPlacement.GetScaleForWindow(hwnd);
        var w = (int)Math.Round(width * scale);
        var h = (int)Math.Round(height * scale);

        if (DisplayArea.Primary?.WorkArea is { } work)
        {
            w = Math.Min(w, work.Width);
            h = Math.Min(h, work.Height);
            var x = work.X + Math.Max(0, (work.Width - w) / 2);
            var y = work.Y + Math.Max(0, (work.Height - h) / 2);
            AppWindow.Move(new PointInt32(x, y));
        }

        AppWindow.Resize(new SizeInt32(w, h));
        _windowWidth = w;
        _windowHeight = h;
        _windowScale = scale;
    }

    private void Complete(MonitorInfo? monitor)
    {
        if (_result.Task.IsCompleted)
        {
            return;
        }

        _selectedMonitor = monitor;
        Close();
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        Activated -= OnActivated;
        _result.TrySetResult(_selectedMonitor);
    }
}
