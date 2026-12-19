using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using TinyClips.App.Controls.Studio;
using TinyClips.App.ViewModels;
using TinyClips.Core.Capture;
using TinyClips.Core.Editing;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using Windows.Graphics.Imaging;
using Windows.System;
using Windows.UI.Core;

namespace TinyClips.App;

public sealed partial class GifTrimmerWindow : Window
{
    private readonly string? _filePath;
    private readonly GifEditorSource? _selection;
    private readonly WindowChromeController _chromeController;
    private readonly CancellationTokenSource _closing = new();
    private readonly TaskCompletionSource _inputReleased = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private GifEditorSession? _session;
    private XamlRoot? _root;
    private bool _closed;
    private bool _committing;
    private bool _confirming;
    private bool _finished;
    private string? _error;
    private Action? _retry;
    private string? _invalidLimit;
    private CancellationTokenSource? _preview;
    private CapturedFrame? _frame;
    private long _time;
    private bool _actualSize;
    private bool _cropping;
    private bool _restoreFit;
    private PixelRect? _draft;
    private PixelRect? _beforeDrag;
    private PointD? _press;
    private CropDragMode _drag;

    public event EventHandler<string?>? Completed;
    public event EventHandler? Discarded;

    internal bool IsVideoSelection => _selection is not null;
    internal bool IsClosed => _closed;
    internal Task InputReleased => _inputReleased.Task;

    internal void CloseForExit()
    {
        if (IsVideoSelection && _committing) _closing.Cancel();
        else Close();
    }

    public GifTrimmerWindow(string filePath) : this(filePath, null) { }
    internal GifTrimmerWindow(GifEditorSource selection) : this(null, selection) { }

    private GifTrimmerWindow(string? path, GifEditorSource? selection)
    {
        _filePath = path;
        _selection = selection;
        InitializeComponent();
        WindowCaptureVisibility.Register(this);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppTitleBar.Subtitle = path is null ? "Video selection" : Path.GetFileName(path);
        AutomationProperties.SetHelpText(AppTitleBar, AppTitleBar.Subtitle);
        AppWindowPlacement.CenterInCurrentWorkAreaAtDipSize(
            AppWindow, WinRT.Interop.WindowNative.GetWindowHandle(this), 960, 760);
        _chromeController = new WindowChromeController(this, RootGrid, 600, 500);
        StudioGlyphRow.Attach(EditTools, allowIconOnly: true);
        RootGrid.RequestedTheme = App.Services.GetRequiredService<ICaptureSettings>().Theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        OriginalButton.Visibility = OriginalDivider.Visibility = ShowIf(!IsVideoSelection);
        RootGrid.KeyDown += OnRootKeyDown;
        RootGrid.Loaded += OnLoaded;
        AppWindow.Closing += (_, args) => args.Cancel = _committing || _confirming;
        Closed += OnWindowClosed;
        RefreshActions();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        RootGrid.Loaded -= OnLoaded;
        _root = RootGrid.XamlRoot;
        _root.Changed += OnScaleChanged;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        ClearFailure();
        SetStatus("Opening GIF…");
        RefreshActions();
        var token = _closing.Token;
        try
        {
            var source = _selection ?? await Task.Run(() => GifEditorSource.OpenAsync(_filePath!, token), token);
            if (_closed)
            {
                await source.DisposeAsync();
                return;
            }
            _session = new GifEditorSession(source);
            TrimBar.KeyboardStep = source.Count > 1 ? 1.0 / (source.Count - 1) : 1;
            TrimBar.ValueFormatter = fraction => $"frame {FromFraction(fraction) + 1}";
            _session.Changed += OnSessionChanged;
            ReadLimit();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Fail($"Could not open the GIF: {ex.Message}", () => _ = LoadAsync());
        }
    }

    private void ReadLimit()
    {
        if (_session is not { } session || _committing) return;
        var custom = LimitCombo.SelectedIndex == 5;
        CustomLimit.Visibility = ShowIf(custom);
        PriorityCombo.IsEnabled = LimitCombo.SelectedIndex > 0;
        _invalidLimit = null;
        GifFitLimit? limit = null;
        var label = "Off";
        if (LimitCombo.SelectedIndex > 0)
        {
            var mb = !custom || Units.SelectedIndex == 1;
            var amount = custom ? CustomAmount.Text.Trim() : (string)((ComboBoxItem)LimitCombo.SelectedItem).Tag;
            var priority = PriorityCombo.SelectedIndex == 0 ? GifFitPriority.SharpText : GifFitPriority.SmoothMotion;
            try
            {
                limit = new(GifFitLimit.Parse(amount, mb, CultureInfo.CurrentCulture), priority);
                label = $"Under {amount} {(mb ? "MB" : "KB")}";
            }
            catch (FormatException ex)
            {
                _invalidLimit = ex.Message;
                limit = new(0, priority);
                label = "Custom";
            }
        }
        LimitHint.Text = _invalidLimit ?? "1 KB = 1,000 bytes. 1 MB = 1,000,000 bytes.";
        LimitButton.Content = $"Fit to Size: {label}";
        ToolTipService.SetToolTip(LimitButton, LimitButton.Content);
        AutomationProperties.SetName(LimitButton, $"Fit to Size: {label}");
        _ = session.UpdateAsync(session.Edit, limit);
    }

    private void OnLimitChanged(object sender, SelectionChangedEventArgs e) => ReadLimit();
    private void OnCustomChanged(object sender, TextChangedEventArgs e) => ReadLimit();
    private void OnRaiseLimit(object sender, RoutedEventArgs e) => FitFlyout.ShowAt(LimitButton);
    private void OnTurnOff(object sender, RoutedEventArgs e) => LimitCombo.SelectedIndex = 0;
    private void OnShorten(object sender, RoutedEventArgs e) => TrimBar.Focus(FocusState.Keyboard);

    private void OnMeasureAction(object sender, RoutedEventArgs e)
    {
        if (_committing) return;
        if (_retry is { } retry) retry();
        else if (_session is { IsMeasuring: true } measuring) measuring.Cancel();
        else if (_session is { } session) _ = session.UpdateAsync(session.Edit, session.Limit, retry: true);
    }

    private static Visibility ShowIf(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

    private void OnSessionChanged()
    {
        if (_session is not { } session || _closed) return;
        ClearFailure();
        var edit = session.Edit;
        TrimBar.StartFraction = Fraction(edit.First);
        TrimBar.EndFraction = edit.Source.Count == 1 ? 1 : Fraction(edit.Last);
        StartLabel.Text = $"In  {edit.First + 1}";
        EndLabel.Text = $"Out  {edit.Last + 1}";
        CountLabel.Text = edit.Source.Count == 1 ? "1 frame selected" : $"{session.Edited.Count} of {edit.Source.Count} frames selected";
        if (_cropping)
        {
            _restoreFit |= session.ShowingFit;
            session.SelectPreview(false);
        }
        else
        {
            Show(Math.Clamp(_time, 0, session.Duration - 1));
        }
        RefreshActions();
    }

    private static string MeasuredSize(long bytes) => bytes >= 1_000_000
        ? $"{bytes / 1_000_000d:N2} MB" : $"{bytes / 1_000d:N2} KB";

    private void RefreshActions()
    {
        if (_closed) return;
        var session = _session;
        var available = !_committing && !_confirming && !_cropping;
        var editable = available && session is not null;
        var fitting = session?.Limit is not null;
        var winner = session?.Result?.Winner;
        var measured = session?.Result is { Winner: null };
        EditedButton.IsEnabled = ActualSizeButton.IsEnabled = FitWindowButton.IsEnabled = editable;
        CropButton.IsEnabled = TrimBar.IsEnabled = PlayToggle.IsEnabled = SpeedCombo.IsEnabled = editable;
        OriginalButton.IsEnabled = editable && !IsVideoSelection;
        PrevFrameButton.IsEnabled = editable && GifEdit.AtTime(session!.Samples, _time) > 0;
        NextFrameButton.IsEnabled = editable && GifEdit.AtTime(session!.Samples, _time) + 1 < session.Samples.Count;
        ExportFrameButton.IsEnabled = editable && _frame is not null;
        LimitButton.IsEnabled = editable;
        CancelButton.Visibility = ShowIf(IsVideoSelection && !_cropping);
        CancelButton.IsEnabled = available;
        SaveLabel.Text = fitting ? "Save fitted copy" : IsVideoSelection ? "Save GIF" : "Save Trimmed";
        AutomationProperties.SetName(SaveTrimmedButton, SaveLabel.Text);
        ToolTipService.SetToolTip(SaveTrimmedButton, $"{SaveLabel.Text} (Ctrl+S)");
        SaveTrimmedButton.IsEnabled = editable && session!.CanSave;
        EditedButton.IsChecked = session?.ShowingFit != true;
        FittedButton.IsChecked = session?.ShowingFit == true;
        FittedButton.IsEnabled = editable && winner is not null;
        BusyBar.Visibility = ShowIf(_committing || session?.IsMeasuring == true);
        AutomationProperties.SetName(BusyBar, _committing ? "Saving" : "Measuring GIF");
        Recovery.Visibility = ShowIf(measured && _error is null && editable);
        MeasureAction.Content = session?.IsMeasuring == true && _error is null ? "Cancel fit" : "Retry";
        MeasureAction.Visibility = ShowIf(available && (_retry is not null ||
            (fitting && _invalidLimit is null && session?.Result is null)));
        ReflowFooter();

        // The footer describes the file Save writes, even when comparing the edited preview.
        if (_cropping) ResultSummary.Text = "Crop the loop";
        else if (session is not { Edited.Count: > 0 }) ResultSummary.Text = "GIF";
        else if (winner is not null)
        {
            var frames = winner.Samples.Count == 1 ? "1 frame" : $"{winner.Samples.Count} frames";
            ResultSummary.Text = $"Fitted GIF · {winner.Width} × {winner.Height} · {frames} · {session.Duration / 100d:0.00} s";
        }
        else
        {
            var bounds = session.Edit.Bounds;
            ResultSummary.Text = $"GIF · {bounds.Width} × {bounds.Height} · {session.Duration / 100d:0.00} s";
        }

        if (_committing) SetStatus("Saving…");
        else if (_error is not null) SetStatus(_error);
        else if (_cropping) SetStatus("Drag to crop. Arrows move; Shift + arrows resize. Esc cancels.");
        else if (_invalidLimit is not null) SetStatus(_invalidLimit);
        else if (session?.Error is { } error) SetStatus(error);
        else if (session?.IsMeasuring == true) SetStatus("Measuring…");
        else if (winner is not null)
        {
            SetStatus($"{MeasuredSize(winner.ByteCount)} measured ({winner.ByteCount:N0} bytes)");
        }
        else if (session?.Result is { } miss && session.Limit is { } cap)
        {
            var over = miss.SmallestBytes - cap.Bytes;
            SetStatus($"Smallest tried: {miss.SmallestBytes:N0} bytes. " +
                (over == 0 ? "Exactly at the limit; needs 1 byte less." : $"{over:N0} bytes over the limit."));
        }
        else if (fitting) SetStatus("Measurement canceled.");
        else if (session is not null) SetStatus(IsVideoSelection
            ? "Saves a GIF and returns to the video."
            : "Saves a new GIF. The original is kept.");
    }

    private void OnFooterSizeChanged(object sender, SizeChangedEventArgs e) => ReflowFooter();

    private void ReflowFooter()
    {
        var resultRoom = Footer.ActualWidth - Footer.ColumnSpacing - SaveActions.ActualWidth;
        var wrap = resultRoom < (MeasureAction.Visibility == Visibility.Visible ? 320 : 216)
            || Recovery.Visibility == Visibility.Visible || _error is not null;
        if (Grid.GetRow(SaveActions) == (wrap ? 1 : 0)) return;
        Grid.SetColumnSpan(ResultPanel, wrap ? 2 : 1);
        Grid.SetRow(SaveActions, wrap ? 1 : 0);
        SaveActions.Margin = new Thickness(0, wrap ? 8 : 0, 0, 0);
    }

    private void SetStatus(string message)
    {
        AutomationProperties.SetHelpText(SaveTrimmedButton, $"{ResultSummary.Text}. {message}");
        if (StatusText.Text == message) return;
        StatusText.Text = message;
        var peer = FrameworkElementAutomationPeer.FromElement(StatusText)
            ?? FrameworkElementAutomationPeer.CreatePeerForElement(StatusText);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void ClearFailure()
    {
        _error = null;
        _retry = null;
    }

    private void Fail(string message, Action retry)
    {
        if (_closed) return;
        _error = message;
        _retry = retry;
        RefreshActions();
    }

    // The comparison is anchored to the edited clock, not to an index in a thinned GIF.
    private double Fraction(int index) => (double)index / Math.Max(1, _session!.Edit.Source.Count - 1);
    private int FromFraction(double fraction) => (int)Math.Round(fraction * (_session!.Edit.Source.Count - 1));

    private void SetRange(int first, int last, bool showEnd)
    {
        if (_session is not { } session || _committing || _cropping) return;
        var edit = session.Edit with { First = first, Last = last };
        if (edit == session.Edit) return;
        _time = 0;
        _ = session.UpdateAsync(edit, session.Limit);
        if (showEnd) Show(session.Edited[^1].Start);
    }

    private void OnTrimStartChanged(object sender, double fraction)
    {
        if (_session is { Edit: var edit }) SetRange(Math.Min(FromFraction(fraction), edit.Last), edit.Last, false);
    }

    private void OnTrimEndChanged(object sender, double fraction)
    {
        if (_session is { Edit: var edit }) SetRange(edit.First, Math.Max(FromFraction(fraction), edit.First), true);
    }

    private void OnTrimRangeChanged(object sender, (double Start, double End) range)
    {
        if (_session is not { Edit: var edit }) return;
        var width = edit.Last - edit.First;
        var first = Math.Clamp(FromFraction(range.Start), 0, edit.Source.Count - 1 - width);
        SetRange(first, first + width, false);
    }

    private void OnTrimSeek(object sender, double fraction)
    {
        if (_session is not { } session) return;
        var index = Math.Clamp(FromFraction(fraction) - session.Edit.First, 0, session.Edited.Count - 1);
        Show(session.Edited[index].Start);
    }

    private void OnSpeedChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_session is not { } session || _committing || SpeedCombo.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        var speed = double.Parse(tag, CultureInfo.InvariantCulture);
        var index = GifEdit.AtTime(session.Edited, _time);
        _ = session.UpdateAsync(session.Edit with { Speed = speed }, session.Limit);
        Show(session.Edited[index].Start);
    }

    private void OnPreviewMode(object sender, RoutedEventArgs e)
    {
        if (_session is not { } session) return;
        session.SelectPreview(ReferenceEquals(sender, FittedButton));
        Show(_time);
        RefreshActions();
    }

    private void OnPrevFrame(object sender, RoutedEventArgs e) => Step(-1);
    private void OnNextFrame(object sender, RoutedEventArgs e) => Step(1);
    private void Step(int by)
    {
        if (_session is not { Samples: var samples }) return;
        var next = Math.Clamp(GifEdit.AtTime(samples, _time) + by, 0, samples.Count - 1);
        Show(samples[next].Start);
    }

    private void OnPlayToggled(object sender, RoutedEventArgs e)
    {
        if (PlayToggle.IsChecked == true) Show(0, play: true);
        else StopPlayback();
    }

    private void StopPlayback(bool cancelSeek = false)
    {
        // A pending first paint is also the paused preview if a save fails or a prompt is dismissed.
        if (cancelSeek || _frame is not null)
        {
            _preview?.Cancel();
            _preview = null;
        }
        PlayToggle.IsChecked = false;
        PlayIcon.Glyph = "\uE768";
        AutomationProperties.SetName(PlayToggle, "Play loop");
        ToolTipService.SetToolTip(PlayToggle, "Play loop");
    }

    private void Show(long time, bool play = false)
    {
        if (_session is not { } session || _closed) return;
        StopPlayback(cancelSeek: true);
        _time = time;
        if (play)
        {
            PlayToggle.IsChecked = true;
            PlayIcon.Glyph = "\uE769";
            AutomationProperties.SetName(PlayToggle, "Pause loop");
            ToolTipService.SetToolTip(PlayToggle, "Pause loop");
        }
        _frame = null;
        ExportFrameButton.IsEnabled = false;
        PreviewImage.Source = null;
        _preview = new CancellationTokenSource();
        _ = DisplayAsync(session, time, _preview);
    }

    private async Task DisplayAsync(GifEditorSession session, long time, CancellationTokenSource request)
    {
        var token = request.Token;
        using (request)
        {
            try
            {
                var samples = session.Samples;
                var preview = session.ShowingFit ? session.Result?.Winner : null;
                var hold = Task.CompletedTask;
                WriteableBitmap? bitmap = null;
                do
                {
                    var index = GifEdit.AtTime(samples, time);
                    var sample = samples[index];
                    // Decode the next image during the current hold, never before painting the first.
                    var frame = await session.ReadAsync(time, _cropping, token);
                    await hold;
                    token.ThrowIfCancellationRequested();
                    _frame = frame;
                    _time = time;
                    var firstPaint = bitmap is null;
                    bitmap ??= new WriteableBitmap(frame.Width, frame.Height);
                    using (var buffer = bitmap.PixelBuffer.AsStream()) buffer.Write(frame.BgraPixels);
                    bitmap.Invalidate();
                    PreviewImage.Source = bitmap;
                    TrimBar.PlayheadFraction = Fraction(session.Edited[GifEdit.AtTime(session.Edited, time)].SourceIndex);
                    CurrentLabel.Text = $"{time / 100d:0.00} / {session.Duration / 100d:0.00} s";
                    FrameLabel.Text = $"Frame {index + 1} of {samples.Count}";
                    PrevFrameButton.IsEnabled = index > 0;
                    NextFrameButton.IsEnabled = index + 1 < samples.Count;
                    if (firstPaint)
                    {
                        if (preview is not null) session.PreviewDisplayed(preview);
                        LayoutPreview();
                        RefreshActions();
                    }
                    if (PlayToggle.IsChecked != true) return;
                    hold = Task.Delay(TimeSpan.FromMilliseconds((sample.Start + sample.Duration - time) * 10), token);
                    time = index + 1 == samples.Count ? 0 : samples[index + 1].Start;
                } while (!token.IsCancellationRequested);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (request != _preview) return;
                StopPlayback();
                Fail($"Could not preview the frame: {ex.Message}", () =>
                {
                    ClearFailure();
                    Show(_time);
                });
            }
            finally
            {
                if (request == _preview) _preview = null;
            }
        }
    }

    private void OnZoom(object sender, RoutedEventArgs e)
    {
        _actualSize = ReferenceEquals(sender, ActualSizeButton);
        ActualSizeButton.IsChecked = _actualSize;
        FitWindowButton.IsChecked = !_actualSize;
        LayoutPreview();
    }

    private void OnScaleChanged(XamlRoot sender, XamlRootChangedEventArgs args) => LayoutPreview();
    private void OnViewportSizeChanged(object sender, SizeChangedEventArgs args) => LayoutPreview();

    private void LayoutPreview()
    {
        if (_frame is not { } frame || Viewport.ActualWidth <= 0 || Viewport.ActualHeight <= 0) return;
        var fit = Math.Min(Viewport.ActualWidth / frame.Width, Viewport.ActualHeight / frame.Height);
        var scale = _actualSize && !_cropping
            ? ScreenshotEditorZoomMath.NativeSizeZoomFactor(1, _root?.RasterizationScale ?? 1) ?? fit : fit;
        PreviewSurface.Width = frame.Width * scale;
        PreviewSurface.Height = frame.Height * scale;
        if (_cropping) DrawCrop();
    }

    private ScreenshotCropLayout CropLayout => new(new RectD(0, 0, PreviewSurface.Width, PreviewSurface.Height),
        _session!.Edit.Source.Width, _session.Edit.Source.Height, 1);

    private void OnCrop(object sender, RoutedEventArgs e)
    {
        if (_session is not { } session || _committing) return;
        _restoreFit = session.ShowingFit;
        session.SelectPreview(false);
        _draft = session.Edit.Crop;
        SetCropping(true);
        PreviewSurface.Focus(FocusState.Keyboard);
    }

    private void SetCropping(bool active)
    {
        _cropping = active;
        _press = null;
        EditTools.Visibility = ShowIf(!active);
        CropLayer.Visibility = CropTools.Visibility = ShowIf(active);
        PreviewSurface.IsTabStop = active;
        if (!active) _session?.SelectPreview(_restoreFit);
        Show(_time);
        RefreshActions();
        if (!active)
        {
            AutomationProperties.SetName(PreviewSurface, string.Empty);
            CropButton.Focus(FocusState.Programmatic);
        }
    }

    private void OnResetCrop(object sender, RoutedEventArgs e)
    {
        _draft = null;
        DrawCrop();
    }

    private void OnAbandonCrop(object sender, RoutedEventArgs e) => SetCropping(false);

    private void OnApplyCrop(object sender, RoutedEventArgs e)
    {
        if (_session is not { } session) return;
        if (session.Edit.Crop != _draft)
        {
            _restoreFit = false;
            _ = session.UpdateAsync(session.Edit with { Crop = _draft }, session.Limit);
        }
        SetCropping(false);
    }

    private void DrawCrop()
    {
        if (!_cropping || _frame is null) return;
        var layout = CropLayout;
        var rect = layout.Bounds(_draft);
        var pixels = _draft ?? new PixelRect(0, 0, layout.PixelWidth, layout.PixelHeight);
        CropReadout.Text = $"{pixels.Width} × {pixels.Height} px at {pixels.X}, {pixels.Y}";
        AutomationProperties.SetName(PreviewSurface, $"Crop: {CropReadout.Text}. Arrows move; Shift plus arrows resize.");
        CropLayer.Children.Clear();
        var shade = new SolidColorBrush(Microsoft.UI.Colors.Black) { Opacity = 0.48 };
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        var black = new SolidColorBrush(Microsoft.UI.Colors.Black);
        void Box(double x, double y, double width, double height, Brush? fill, Brush? stroke = null)
        {
            var box = new Border
            {
                Width = Math.Max(0, width), Height = Math.Max(0, height), Background = fill,
                BorderBrush = stroke, BorderThickness = new Thickness(stroke is null ? 0 : 1),
            };
            Canvas.SetLeft(box, x);
            Canvas.SetTop(box, y);
            CropLayer.Children.Add(box);
        }

        Box(0, 0, layout.Image.Width, rect.Top, shade);
        Box(0, rect.Bottom, layout.Image.Width, layout.Image.Height - rect.Bottom, shade);
        Box(0, rect.Top, rect.Left, rect.Height, shade);
        Box(rect.Right, rect.Top, layout.Image.Width - rect.Right, rect.Height, shade);
        Box(rect.Left, rect.Top, rect.Width, rect.Height, null, white);
        foreach (var x in new[] { rect.Left, rect.Center.X, rect.Right })
            foreach (var y in new[] { rect.Top, rect.Center.Y, rect.Bottom })
                if (x != rect.Center.X || y != rect.Center.Y) Box(x - 5, y - 5, 10, 10, white, black);
    }

    private void OnPreviewPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_frame is null || (!_cropping && !_actualSize)) return;
        var pointer = e.GetCurrentPoint(PreviewSurface);
        if (!pointer.Properties.IsLeftButtonPressed || !PreviewSurface.CapturePointer(e.Pointer)) return;
        _press = new PointD(pointer.Position.X, pointer.Position.Y);
        if (_cropping)
        {
            PreviewSurface.Focus(FocusState.Pointer);
            _drag = CropLayout.HitTest(_press.Value, _draft);
            _beforeDrag = _draft;
        }
        e.Handled = true;
    }

    private void OnPreviewMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_press is not { } start) return;
        var current = e.GetCurrentPoint(PreviewSurface).Position;
        if (_cropping)
        {
            _draft = CropLayout.Drag(_drag, _beforeDrag, start, new PointD(current.X, current.Y));
            DrawCrop();
        }
        else
        {
            Viewport.ChangeView(Viewport.HorizontalOffset + start.X - current.X,
                Viewport.VerticalOffset + start.Y - current.Y, null, true);
        }
        e.Handled = true;
    }

    private void OnPreviewReleased(object sender, PointerRoutedEventArgs e)
    {
        _press = null;
        PreviewSurface.ReleasePointerCapture(e.Pointer);
    }

    private void OnCropKey(object sender, KeyRoutedEventArgs e)
    {
        if (!_cropping || _frame is null) return;
        var (dx, dy) = e.Key switch
        {
            VirtualKey.Left => (-1, 0),
            VirtualKey.Right => (1, 0),
            VirtualKey.Up => (0, -1),
            VirtualKey.Down => (0, 1),
            _ => (0, 0),
        };
        if (dx == 0 && dy == 0) return;
        var resize = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);
        _draft = CropLayout.Adjust(resize ? CropDragMode.BottomRight : CropDragMode.Move, _draft, dx, dy);
        DrawCrop();
        e.Handled = true;
    }

    private async void OnExportFrame(object sender, RoutedEventArgs e)
    {
        if (_frame is not { } frame || _committing || _cropping) return;
        StopPlayback();
        _committing = true;
        RefreshActions();
        try
        {
            var storage = App.Services.GetRequiredService<IClipStorageService>();
            var path = storage.GenerateFilePath(CaptureType.Screenshot, ".png", "(frame)");
            if (IsVideoSelection) VideoEditorInput.RequirePermanentOutput(path);
            var file = await ScreenshotExportFile.WriteNewAsync(path, async (stage, token) =>
            {
                using var stream = File.Create(stage).AsRandomAccessStream();
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                    (uint)frame.Width, (uint)frame.Height, 96, 96, frame.BgraPixels);
                await encoder.FlushAsync().AsTask(token);
            }, _closing.Token);
            if (!_closing.IsCancellationRequested)
            {
                ClearFailure();
                App.ShowSaveNotification(file);
            }
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Fail($"Could not export the frame: {ex.Message}", () => OnExportFrame(sender, e));
        }
        finally
        {
            _committing = false;
            if (IsVideoSelection && _closing.IsCancellationRequested) Finish(null);
            else RefreshActions();
        }
    }

    private void OnSaveTrimmed(object sender, RoutedEventArgs e) => _ = SaveAsync();

    private async Task SaveAsync()
    {
        if (_session is not { CanSave: true } session || !SaveTrimmedButton.IsEnabled || _committing || _closed) return;
        StopPlayback();
        _committing = true;
        RefreshActions();
        string output;
        try
        {
            var storage = App.Services.GetRequiredService<IClipStorageService>();
            var path = storage.GenerateFilePath(CaptureType.Gif, ".gif", session.Limit is not null ? "(fitted)" : "(trimmed)");
            if (_selection is not null)
            {
                var stem = Path.GetFileNameWithoutExtension(_selection.SuggestedName);
                path = Path.Combine(Path.GetDirectoryName(path)!, stem + (session.Limit is null ? ".gif" : " (fitted).gif"));
                VideoEditorInput.RequirePermanentOutput(path);
            }
            output = await session.SaveAsync(path, _closing.Token);
        }
        catch (Exception ex)
        {
            _committing = false;
            if (IsVideoSelection && _closing.IsCancellationRequested)
            {
                if (ex is not OperationCanceledException) CrashDiagnostics.Log("GifEditorExit", ex, handled: true);
                Finish(null);
                return;
            }
            Fail($"Could not save the GIF: {ex.Message}", () => _ = SaveAsync());
            return;
        }
        _committing = false;
        Finish(output);
    }

    private async void OnDeleteGif(object sender, RoutedEventArgs e)
    {
        if (_filePath is null || _committing || _confirming || _closed) return;
        StopPlayback();
        _confirming = true;
        RefreshActions();
        var deleted = false;
        try
        {
            if (!await EditorSourceDeletion.ConfirmAsync(RootGrid, _filePath, CaptureType.Gif) || _closed) return;
            _session?.Cancel();
            var error = await EditorSourceDeletion.TryDeleteAsync(_filePath);
            deleted = error is null;
            if (error is not null) await EditorSourceDeletion.ShowFailureAsync(RootGrid, _filePath, error);
        }
        finally
        {
            _confirming = false;
            if (!deleted && !_closed)
            {
                RefreshActions();
                OriginalButton.Focus(FocusState.Programmatic);
            }
        }
        if (deleted) Finish(null, discarded: true);
    }

    private async void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!EditorEscapeConfirmation.IsUnmodifiedEscape(e) || _committing || _confirming || _closed ||
            SpeedCombo.IsDropDownOpen || FitFlyout.IsOpen || e.OriginalSource is TextBox) return;
        e.Handled = true;
        if (_cropping)
        {
            SetCropping(false);
            return;
        }

        var confirm = App.Services.GetRequiredService<ICaptureSettings>().ConfirmEditorEscape;
        var changed = _session is { } session && (!session.Edit.IsOriginal || session.Limit is not null);
        if (_selection is null && EditorEscape.ResolvePrompt(confirm, changed) is { } prompt)
        {
            StopPlayback();
            _confirming = true;
            RefreshActions();
            try
            {
                if (!await EditorEscapeConfirmation.ConfirmAsync(RootGrid, prompt, EditorEscapeSurface.GifTrimmer)) return;
            }
            finally
            {
                _confirming = false;
                RefreshActions();
            }
        }
        Finish(null);
    }

    private void OnDone(object sender, RoutedEventArgs e) => Finish(null);

    private void Finish(string? path, bool discarded = false)
    {
        if (_finished || _committing || _confirming || _closed) return;
        _finished = true;
        if (discarded) Discarded?.Invoke(this, EventArgs.Empty);
        else Completed?.Invoke(this, path);
        Close();
    }

    private async void OnWindowClosed(object sender, WindowEventArgs e)
    {
        _closed = true;
        // The system close button bypasses Finish. Keep the original or cancel a video selection.
        if (!_finished) Completed?.Invoke(this, null);
        if (_root is not null) _root.Changed -= OnScaleChanged;
        StopPlayback(cancelSeek: true);
        _closing.Cancel();
        try
        {
            if (_session is not null)
            {
                _session.Changed -= OnSessionChanged;
                await _session.DisposeAsync();
            }
            else if (_selection is not null) await _selection.DisposeAsync();
        }
        catch (Exception ex)
        {
            CrashDiagnostics.Log("GifEditorCleanup", ex, handled: true);
            if (IsVideoSelection) _inputReleased.TrySetException(ex);
            else App.ShowMessageNotification("Could not release the GIF editor input: " + ex.Message);
        }
        finally
        {
            _closing.Dispose();
            _inputReleased.TrySetResult();
        }
    }
}
