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
using TinyClips.App.Controls;
using TinyClips.App.Controls.Studio;
using TinyClips.App.ViewModels;
using TinyClips.Core.Capture;
using TinyClips.Core.Editing;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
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
    private CancellationTokenSource? _frameCopy;
    private bool _closeAfterCopy;
    private bool _annotating;
    private CapturedFrame? _frame;
    private long _time;
    private enum JoinPreview { None, Tail, Head }
    private JoinPreview _joinPreview;
    private bool _actualSize;
    private bool _cropping;
    private bool _restoreFit;
    private bool _cropFromRecovery;
    private PointD? _restorePan;
    private PixelRect? _draft;
    private PixelRect? _beforeDrag;
    private PointD? _press;
    private CropDragMode _drag;

    public event EventHandler<string?>? Completed;
    public event EventHandler? Discarded;

    internal bool IsVideoSelection => _selection is not null;
    private bool IsFromStudio => _selection?.Origin == GifSelectionOrigin.Studio;
    internal bool IsClosed => _closed;
    internal bool HasCopiedFrame { get; private set; }
    internal Task InputReleased => _inputReleased.Task;

    internal void CloseForExit()
    {
        _frameCopy?.Cancel();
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
        Title = AppText.Get("TrimGifWindow.Title");
        WindowCaptureVisibility.Register(this);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppTitleBar.Subtitle = path is null
            ? IsFromStudio ? AppText.Get("TrimStudioSelection") : AppText.Get("TrimVideoSelection")
            : Path.GetFileName(path);
        AutomationProperties.SetHelpText(AppTitleBar, AppTitleBar.Subtitle);
        if (IsFromStudio)
        {
            AutomationProperties.SetName(CancelButton, AppText.Get("TrimCancelStudio"));
            ToolTipService.SetToolTip(CancelButton, AppText.Get("TrimReturnStudio"));
        }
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
        OriginalButton.Visibility = ShowIf(!IsVideoSelection);
        RootGrid.KeyDown += OnRootKeyDown;
        RootGrid.Loaded += OnLoaded;
        AppWindow.Closing += (_, args) => args.Cancel = _committing || _confirming || DeferCloseForCopy();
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
        SetStatus(AppText.Get("TrimOpeningLabel.Text"));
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
            TrimBar.ValueFormatter = fraction => AppText.Format("TrimFrameNumber", FromFraction(fraction) + 1);
            _session.Changed += OnSessionChanged;
            ReadLimit();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Fail(AppText.Format("TrimOpenFailed", ex.Message), () => _ = LoadAsync());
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
        var label = AppText.Get("TrimOffItem.Content");
        if (LimitCombo.SelectedIndex > 0)
        {
            var mb = !custom || Units.SelectedIndex == 1;
            var amount = custom ? CustomAmount.Text.Trim() : (string)((ComboBoxItem)LimitCombo.SelectedItem).Tag;
            var priority = PriorityCombo.SelectedIndex == 0 ? GifFitPriority.SharpText : GifFitPriority.SmoothMotion;
            try
            {
                limit = new(GifFitLimit.Parse(amount, mb, CultureInfo.CurrentCulture), priority);
                label = AppText.Format("TrimUnderAmount", amount, mb ? "MB" : "KB");
            }
            catch (FormatException ex)
            {
                _invalidLimit = ex.Message;
                limit = new(0, priority);
                label = AppText.Get("TrimCustomItem.Content");
            }
        }
        LimitHint.Text = _invalidLimit ?? AppText.Get("TrimUnits");
        var description = AppText.Format("TrimLimitValue", label);
        LimitLabel.Text = limit is { Bytes: > 0 } ? label : description;
        ToolTipService.SetToolTip(LimitButton, description);
        AutomationProperties.SetName(LimitButton, description);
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
        StartLabel.Text = $"{AppText.Get("TrimIn")}  {edit.First + 1}";
        EndLabel.Text = $"{AppText.Get("TrimOut")}  {edit.Last + 1}";
        CountLabel.Text = session.SelectionSummary;
        if (_cropping)
        {
            _restoreFit |= session.ShowingFit;
            session.SelectPreview(false);
        }
        else
        {
            Show(Math.Clamp(_time, 0, session.Duration - 1), join: _joinPreview);
        }
        RefreshActions();
    }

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
        JoinPreviewButton.IsEnabled = FinalHoldCombo.IsEnabled = editable;
        OriginalButton.IsEnabled = editable && !IsVideoSelection;
        PrevFrameButton.IsEnabled = editable && GifEdit.AtTime(session!.Samples, _time) > 0;
        NextFrameButton.IsEnabled = editable && GifEdit.AtTime(session!.Samples, _time) + 1 < session.Samples.Count;
        RefreshFrameActions();
        LimitButton.IsEnabled = editable;
        CancelButton.Visibility = ShowIf(IsVideoSelection && !_cropping);
        CancelButton.IsEnabled = available;
        SaveLabel.Text = fitting ? AppText.Get("TrimSaveFitted") : IsVideoSelection ? AppText.Get("TrimSaveGif") : AppText.Get("TrimSaveCopy");
        AutomationProperties.SetName(SaveTrimmedButton, SaveLabel.Text);
        ToolTipService.SetToolTip(SaveTrimmedButton, $"{SaveLabel.Text} (Ctrl+S)");
        SaveTrimmedButton.IsEnabled = editable && session!.CanSave;
        Comparison.Visibility = ShowIf(winner is not null);
        EditedButton.IsChecked = session?.ShowingFit != true;
        FittedButton.IsChecked = session?.ShowingFit == true;
        FittedButton.IsEnabled = editable && winner is not null;
        BusyRing.IsActive = !_cropping && (_committing || session?.IsMeasuring == true);
        BusyRing.Visibility = ShowIf(BusyRing.IsActive);
        AutomationProperties.SetName(BusyRing, _committing ? AppText.Get("TrimSaving") : AppText.Get("TrimMeasuringGif"));
        Recovery.Visibility = ShowIf(measured && _error is null && editable);
        MeasureAction.Content = session?.IsMeasuring == true && _error is null ? AppText.Get("TrimCancelFit") : AppText.Get("TrimRetryButton.Content");
        MeasureAction.Visibility = ShowIf(available && (_retry is not null ||
            (fitting && _invalidLimit is null && session?.Result is null)));
        if (_cropping) return;
        ResultSummary.Text = session is { Edited.Count: > 0 } ? session.OutputSummary : "GIF";
        if (_committing) SetStatus(AppText.Get("TrimSavingProgress"));
        else if (_frameCopy is { IsCancellationRequested: false }) SetStatus(AppText.Get("TrimCopying"));
        else if (_error is not null) SetStatus(_error);
        else if (_invalidLimit is not null) SetStatus(_invalidLimit);
        else if (session?.Error is { } error) SetStatus(error);
        else if (session?.IsMeasuring == true) SetStatus(AppText.Get("TrimMeasuring"));
        else if (session?.Result is not null)
            SetStatus(winner is not null && !session.CanSave && !session.ShowingFit ? AppText.Get("TrimCheckFitted") : string.Empty);
        else if (fitting) SetStatus(AppText.Get("TrimCanceled"));
        else if (session is not null) SetStatus(IsVideoSelection
            ? IsFromStudio ? AppText.Get("TrimSaveReturnStudio") : AppText.Get("TrimSaveReturnVideo")
            : AppText.Get("TrimSaveNewGif"));
    }

    private void OnPlaybackSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Stack the captions above their toggles before the clock loses its column at large text sizes.
        static double InlineWidth(StackPanel panel) => panel.Visibility == Visibility.Collapsed
            ? 0 : panel.Spacing + panel.Children.Sum(item => item.DesiredSize.Width);
        var clockRoom = PlaybackRow.ActualWidth - PlayButtons.ActualWidth - 3 * PlaybackRow.ColumnSpacing
            - InlineWidth(Comparison) - InlineWidth(ZoomControls);
        Comparison.Orientation = ZoomControls.Orientation = clockRoom < 90 ? Orientation.Vertical : Orientation.Horizontal;
    }

    private void OnActionsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var (row, readout, actions) = _cropping ? (CropTools, CropInfo, CropActions) : (Footer, ResultPanel, SaveActions);
        var wrap = row.ActualWidth - row.ColumnSpacing - actions.ActualWidth < 216;
        if (Grid.GetRow(actions) == (wrap ? 1 : 0)) return;
        Grid.SetColumnSpan(readout, wrap ? 2 : 1);
        Grid.SetRow(actions, wrap ? 1 : 0);
        actions.Margin = new Thickness(0, wrap ? 8 : 0, 0, 0);
    }

    private void SetStatus(string message)
    {
        var detail = message;
        if (_session is { Result: { } result, Limit: { } limit })
        {
            var bytes = result.Winner?.ByteCount ?? result.SmallestBytes;
            var note = message.Length == 0 ? string.Empty : $"\n{message}";
            message = GifEditorSession.FileSizeStatus(bytes, limit.Bytes) + note;
            detail = GifEditorSession.FileSizeStatus(bytes, limit.Bytes, includeBytes: true) + note;
        }
        AutomationProperties.SetHelpText(SaveTrimmedButton, $"{ResultSummary.Text}. {detail}");
        if (StatusText.Text == message && Equals(ToolTipService.GetToolTip(StatusText), detail)) return;
        StatusText.Text = message;
        AutomationProperties.SetHelpText(StatusText, detail == message ? string.Empty : detail);
        ToolTipService.SetToolTip(StatusText, detail);
        Announce(StatusText);
    }

    private static void Announce(TextBlock label)
    {
        var peer = FrameworkElementAutomationPeer.FromElement(label)
            ?? FrameworkElementAutomationPeer.CreatePeerForElement(label);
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
        if (_joinPreview != JoinPreview.None) StopPlayback();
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
        if (_joinPreview != JoinPreview.None) StopPlayback();
        _ = session.UpdateAsync(session.Edit with { Speed = speed }, session.Limit);
        Show(session.Edited[index].Start);
    }

    private void OnFinalHoldChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_session is not { } session || _committing || FinalHoldCombo.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        var hold = int.Parse(tag, CultureInfo.InvariantCulture);
        var index = GifEdit.AtTime(session.Edited, _time);
        StopPlayback();
        _time = session.Edited[index].Start;
        _ = session.UpdateAsync(session.Edit with { FinalHoldCentiseconds = hold }, session.Limit);
    }

    private void OnPreviewMode(object sender, RoutedEventArgs e)
    {
        if (_session is not { } session) return;
        session.SelectPreview(ReferenceEquals(sender, FittedButton));
        Show(_time, join: _joinPreview);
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

    private void OnJoinPreviewToggled(object sender, RoutedEventArgs e)
    {
        if (_session is not { } session) return;
        if (_joinPreview != JoinPreview.None) StopPlayback();
        else Show(session.JoinTailStart, join: JoinPreview.Tail);
    }

    private void StopPlayback(bool cancelSeek = false)
    {
        if (cancelSeek) _frameCopy?.Cancel();
        // A pending first paint is also the paused preview if a save fails or a prompt is dismissed.
        if (cancelSeek || _frame is not null)
        {
            _preview?.Cancel();
            _preview = null;
        }
        PlayToggle.IsChecked = false;
        SetJoinPreview(JoinPreview.None);
        PlayIcon.Glyph = "\uE768";
        AutomationProperties.SetName(PlayToggle, AppText.Get("TrimPlayLoop"));
        ToolTipService.SetToolTip(PlayToggle, AppText.Get("TrimPlayLoop"));
    }

    private void SetJoinPreview(JoinPreview phase)
    {
        var active = phase != JoinPreview.None;
        _joinPreview = phase;
        JoinPreviewButton.IsChecked = active;
        JoinPreviewButton.Content = active ? AppText.Get("TrimStopJoin") : AppText.Get("TrimJoinButton.Content");
    }

    private void Show(long time, bool play = false, JoinPreview join = JoinPreview.None)
    {
        if (_session is not { } session || _closed) return;
        StopPlayback(cancelSeek: true);
        _time = time;
        SetJoinPreview(join);
        if (play || join != JoinPreview.None)
        {
            PlayToggle.IsChecked = true;
            PlayIcon.Glyph = "\uE769";
            AutomationProperties.SetName(PlayToggle, AppText.Get("TrimPauseLoop"));
            ToolTipService.SetToolTip(PlayToggle, AppText.Get("TrimPauseLoop"));
        }
        _frame = null;
        RefreshFrameActions();
        PreviewImage.Source = null;
        CropErrorPanel.Visibility = Visibility.Collapsed;
        _preview = new CancellationTokenSource();
        _ = DisplayAsync(session, time, join, _preview);
    }

    private async Task DisplayAsync(GifEditorSession session, long time, JoinPreview join, CancellationTokenSource request)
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
                    var firstPaint = bitmap is null;
                    bitmap ??= new WriteableBitmap(frame.Width, frame.Height);
                    using (var buffer = bitmap.PixelBuffer.AsStream()) buffer.Write(frame.BgraPixels);
                    bitmap.Invalidate();
                    PreviewImage.Source = bitmap;
                    _frame = frame;
                    _time = time;
                    TrimBar.PlayheadFraction = Fraction(session.Edited[GifEdit.AtTime(session.Edited, time)].SourceIndex);
                    CurrentLabel.Text = $"{time / 100d:0.00} / {session.Duration / 100d:0.00} s";
                    FrameLabel.Text = AppText.Format("TrimFrameCount", index + 1, samples.Count);
                    PrevFrameButton.IsEnabled = index > 0;
                    NextFrameButton.IsEnabled = index + 1 < samples.Count;
                    if (firstPaint)
                    {
                        if (preview is not null) session.PreviewDisplayed(preview);
                        LayoutPreview();
                        RefreshActions();
                        if (!_cropping && _restorePan is { } pan)
                        {
                            _restorePan = null;
                            Viewport.UpdateLayout();
                            Viewport.ChangeView(pan.X, pan.Y, null, true);
                        }
                    }
                    if (PlayToggle.IsChecked != true) return;
                    _joinPreview = join;
                    var frameEnd = sample.Start + sample.Duration;
                    var end = join == JoinPreview.Head ? Math.Min(frameEnd, session.JoinHeadEnd) : frameEnd;
                    hold = Task.Delay(TimeSpan.FromMilliseconds((end - time) * 10), token);
                    if (join == JoinPreview.Head && end == session.JoinHeadEnd)
                    {
                        await hold;
                        token.ThrowIfCancellationRequested();
                        StopPlayback();
                        return;
                    }
                    if (index + 1 == samples.Count)
                    {
                        time = 0;
                        if (join == JoinPreview.Tail) join = JoinPreview.Head;
                    }
                    else time = end;
                } while (!token.IsCancellationRequested);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (request != _preview) return;
                StopPlayback();
                var message = AppText.Format("TrimPreviewFailure", ex.Message);
                if (_cropping)
                {
                    CropError.Text = message;
                    CropErrorPanel.Visibility = Visibility.Visible;
                    Announce(CropError);
                }
                else Fail(message, () =>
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
        // Leave room for the grips centered on the image edges.
        var inset = _cropping ? 12 : 0;
        var fit = Math.Min(Math.Max(1, Viewport.ActualWidth - inset) / frame.Width,
            Math.Max(1, Viewport.ActualHeight - inset) / frame.Height);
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
        _restorePan = _actualSize ? new PointD(Viewport.HorizontalOffset, Viewport.VerticalOffset) : null;
        _cropFromRecovery = sender is MenuFlyoutItem;
        session.SelectPreview(false);
        _draft = session.Edit.Crop;
        SetCropping(true);
    }

    private void SetCropping(bool active)
    {
        _cropping = active;
        _press = null;
        EditTools.Visibility = Transport.Visibility = Footer.Visibility = ShowIf(!active);
        CropLayer.Visibility = CropTools.Visibility = ShowIf(active);
        PreviewSurface.IsTabStop = active;
        if (!active) _session?.SelectPreview(_restoreFit);
        Show(_time);
        RefreshActions();
        if (active)
        {
            DrawCrop();
            AutomationProperties.SetHelpText(PreviewSurface, AppText.Get("TrimCropHint"));
            PreviewSurface.Focus(FocusState.Keyboard);
        }
        else
        {
            AutomationProperties.SetName(PreviewSurface, string.Empty);
            AutomationProperties.SetHelpText(PreviewSurface, string.Empty);
            Control invoker = _cropFromRecovery && Recovery.Visibility == Visibility.Visible ? Recovery : CropButton;
            invoker.Focus(FocusState.Keyboard);
        }
    }

    private void OnRetryCrop(object sender, RoutedEventArgs e)
    {
        Show(_time);
        PreviewSurface.Focus(FocusState.Keyboard);
    }

    private void OnResetCrop(object sender, RoutedEventArgs e)
    {
        _draft = null;
        DrawCrop();
        PreviewSurface.Focus(FocusState.Keyboard);
    }

    private void OnAbandonCrop(object sender, RoutedEventArgs e) => SetCropping(false);

    private void OnApplyCrop(object sender, RoutedEventArgs e)
    {
        if (_session is not { } session) return;
        var canvas = new PixelRect(0, 0, session.Edit.Source.Width, session.Edit.Source.Height);
        var crop = _draft == canvas ? null : _draft;
        if (session.Edit.Crop != crop)
        {
            _restoreFit = false;
            _restorePan = null;
            _ = session.UpdateAsync(session.Edit with { Crop = crop }, session.Limit);
        }
        SetCropping(false);
    }

    private void DrawCrop()
    {
        if (!_cropping || _session is not { Edit.Source: var source }) return;
        var pixels = _draft ?? new PixelRect(0, 0, source.Width, source.Height);
        CropReadout.Text = AppText.Format("TrimCropSize", pixels.Width, pixels.Height, pixels.X, pixels.Y);
        AutomationProperties.SetName(PreviewSurface, AppText.Format("TrimCropSelection", CropReadout.Text));
        CropLayer.Children.Clear();
        if (_frame is null) return;
        var layout = CropLayout;
        var rect = layout.Bounds(_draft);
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
        if (e.Key == VirtualKey.Enter)
        {
            OnApplyCrop(sender, e);
            e.Handled = true;
            return;
        }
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
        Announce(CropReadout);
        e.Handled = true;
    }

    private CapturedFrame? FrameForOutput =>
        _closed || _committing || _confirming || _cropping || _frameCopy is not null || _annotating ? null : _frame;

    private void RefreshFrameActions()
    {
        FrameMenuButton.IsEnabled = _session is not null && !_closed && !_committing && !_confirming && !_cropping;
        AnnotateFrameButton.IsEnabled = ExportFrameButton.IsEnabled = FrameForOutput is not null;
        // A measurement can replace the displayed preview without any further user input.
        CopyFrameButton.IsEnabled = ExportFrameButton.IsEnabled && _session is { IsMeasuring: false };
    }

    private void OnCopyFrameShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        // Ctrl+C copies straight away instead of opening the Frame menu.
        args.Handled = true;
        OnCopyFrame(sender, new RoutedEventArgs());
    }

    private async void OnAnnotateFrame(object sender, RoutedEventArgs e)
    {
        if (FrameForOutput is not { } frame || Application.Current is not App app) return;
        StopPlayback();
        ClearFailure();
        _annotating = true;
        RefreshActions();
        SetStatus(AppText.Get("TrimPrepare"));
        var opened = false;
        string? error = null;
        try
        {
            using var image = await VideoEditorInput.PrepareAnnotationAsync(frame,
                App.Services.GetRequiredService<ScreenshotTemporaryFileStore>(), _closing.Token);
            _closing.Token.ThrowIfCancellationRequested();
            // The editor has its own copy of the frame, so this GIF stays free to edit meanwhile.
            var shown = app.AnnotateFrameAsync(image, "GIF frame", _ =>
            {
                opened = true;
                _annotating = false;
                RefreshActions();
            });
            if (!await shown) error = AppText.Get("TrimHandoffLoad");
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested) { }
        catch (Exception ex)
        {
            CrashDiagnostics.Log("GifFrameAnnotation", ex, handled: true);
            error = AppText.Get("TrimHandoffOpen");
        }
        finally
        {
            _annotating = false;
            if (!_closed)
            {
                RefreshActions();
                if (opened || error is not null)
                {
                    Activate();
                    FrameMenuButton.Focus(FocusState.Programmatic);
                }
                if (error is not null) SetStatus(error);
                else if (opened) SetStatus(AppText.Get("TrimBackGif"));
            }
        }
    }

    private static async Task WriteFramePngAsync(CapturedFrame frame, IRandomAccessStream stream, CancellationToken token)
    {
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        token.ThrowIfCancellationRequested();
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)frame.Width, (uint)frame.Height, 96, 96, frame.BgraPixels);
        await encoder.FlushAsync().AsTask(token);
    }

    private async void OnCopyFrame(object sender, RoutedEventArgs e)
    {
        if (!CopyFrameButton.IsEnabled || FrameForOutput is not { } frame || FitFlyout.IsOpen) return;
        StopPlayback();
        ClearFailure();
        _closeAfterCopy = false;
        using var copy = _frameCopy = new CancellationTokenSource();
        RefreshActions();
        try
        {
            var request = ClipboardService.BeginCopy();
            using var stream = new InMemoryRandomAccessStream();
            await Task.Run(() => WriteFramePngAsync(frame, stream, copy.Token), copy.Token);
            copy.Token.ThrowIfCancellationRequested();
            stream.Seek(0);
            await ClipboardService.SetBitmapContentAsync(stream, copy.Token, request: request);
            copy.Token.ThrowIfCancellationRequested();
            HasCopiedFrame = true;
            SetStatus(AppText.Get("TrimFrameCopied"));
            // The status line is announced already.
            CopyToast.Show(AppText.Get("TrimCopiedFrame"), announce: false);
        }
        catch (OperationCanceledException) when (copy.IsCancellationRequested) { return; }
        catch (Exception ex)
        {
            if (!copy.IsCancellationRequested)
                SetStatus(ex.HResult == ClipboardPublisher.ClipboardBusy
                    ? AppText.Get("HandoffClipBusy")
                    : AppText.Get("TrimHandoffCopy"));
            return;
        }
        finally
        {
            _frameCopy = null;
            if (!_closed) RefreshFrameActions();
        }
        if (_closeAfterCopy && !_closed) Close();
    }

    private async void OnExportFrame(object sender, RoutedEventArgs e)
    {
        if (FrameForOutput is not { } frame) return;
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
                await WriteFramePngAsync(frame, stream, token);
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
            Fail(AppText.Format("TrimFrameExportError", ex.Message), () => OnExportFrame(sender, e));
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
        _frameCopy?.Cancel();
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
            Fail(AppText.Format("TrimGifSaveError", ex.Message), () => _ = SaveAsync());
            return;
        }
        _committing = false;
        Finish(output);
    }

    private async void OnDeleteGif(object sender, RoutedEventArgs e)
    {
        if (_filePath is null || _committing || _confirming || _closed) return;
        _frameCopy?.Cancel();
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
            SpeedCombo.IsDropDownOpen || FinalHoldCombo.IsDropDownOpen || FitFlyout.IsOpen || e.OriginalSource is TextBox) return;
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

    // Keep the editor open through Flush. If copying fails, leave the error visible for retry.
    private bool DeferCloseForCopy()
    {
        if (_frameCopy is not { IsCancellationRequested: false }) return false;
        _closeAfterCopy = true;
        return true;
    }

    private void Finish(string? path, bool discarded = false)
    {
        if (_finished || _committing || _confirming || _closed || DeferCloseForCopy()) return;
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
            else App.ShowMessageNotification(AppText.Format("TrimReleaseFailure", ex.Message));
        }
        finally
        {
            _closing.Dispose();
            _inputReleased.TrySetResult();
        }
    }
}
