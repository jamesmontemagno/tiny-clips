using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using TinyClips.App.Controls;
using TinyClips.App.ScreenshotEditor;
using TinyClips.Core.Capture;
using TinyClips.Core.Editing;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace TinyClips.App;

internal enum ScreenshotEditorLoadOutcome
{
    Loaded,
    Failed,
    Closed,
}

/// <summary>
/// Screenshot editor shell with annotation parity to the macOS app: crop plus rectangle, ellipse,
/// arrow, line, freehand draw, text, numbered badges and redaction. This window owns only
/// window-level concerns — HWND/file-picker interop, clipboard/save coordination, lifecycle, and
/// top-level command wiring. All editing state and logic lives in <see cref="EditorController"/>,
/// and the toolbar/inspector/canvas UI lives in the <c>ScreenshotEditor</c> UserControls.
/// </summary>
public sealed partial class ScreenshotEditorWindow : Window
{
    // The initial size keeps the full tool rail, inspector, and a useful canvas visible. Smaller
    // displays clamp to their work area; the minimum still permits a compact usable editor.
    private const int DefaultWidthDip = 1280;
    private const int DefaultHeightDip = 900;
    private const int MinimumWidthDip  = 760;
    private const int MinimumHeightDip = 520;

    private string _filePath;
    private readonly EditorController _controller;
    private readonly WindowChromeController _chromeController;
    private string _activeSavePath;
    private CapturedFrame? _initialFrame;
    private readonly Task<string>? _pendingSave;
    private readonly bool _isTemporarySource;
    private readonly ScreenshotTemporaryFileLease? _temporaryLease;
    private readonly TaskCompletionSource<ScreenshotEditorLoadOutcome> _initialLoad =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly WindowOpenTrace? _openTrace;

    // Discard-changes-on-close tracking (parity with macOS's hasUnsavedChanges exit
    // confirmation). EditorController.IsDirty is the source of truth for annotation/crop-apply
    // and export-style edits (it is only set at genuine committed-mutation call sites, so it isn't confused by
    // transient drag previews, async redaction-preview refreshes, or self-cancelling
    // add-then-undo sequences); _hasPendingCropSelection separately tracks an in-progress crop
    // rectangle that hasn't been applied yet, since that never becomes an annotation. Combined,
    // HasUnsavedChanges below decides whether closing needs to be guarded.
    private bool _hasPendingCropSelection;
    private bool _closeConfirmed;
    private bool _isClosePromptOpen;
    private bool _isAppWindowCloseHandling;
    private bool _isDeletingSource;
    private bool _isClosed;
    private int _outputScalePercent = 100;
    private bool _isOutputBusy;
    // Whether the current output is Save or Save As rather than Copy or Pin; only read while _isOutputBusy.
    private bool _isOutputSaving;
    private bool _isChoosingBackground;
    private long _loadRequest;
    private bool _initialLoadQueued;
    private bool _initialLoadStarted;
    private int _frameReads;
    private TaskCompletionSource? _frameReadsDrained;

    public ScreenshotEditorWindow(string filePath)
        : this(filePath, initialFrame: null, pendingSave: null, temporaryLease: null,
            isTemporarySource: false, WindowOpenTrace.Start(WindowOpenKind.ScreenshotEditor))
    {
    }

    /// <summary>
    /// Opens the editor straight from captured pixels while the file is still being encoded and
    /// written by <paramref name="pendingSave"/>. The editor becomes file-backed (Save, Reset,
    /// Open folder) as soon as that task yields the final path.
    /// </summary>
    public ScreenshotEditorWindow(CapturedFrame frame, Task<string> pendingSave)
        : this(string.Empty, frame, pendingSave, temporaryLease: null,
            isTemporarySource: false, WindowOpenTrace.Start(WindowOpenKind.ScreenshotEditor))
    {
    }

    internal ScreenshotEditorWindow(CapturedFrame frame, Task<string> pendingFile, ScreenshotTemporaryFileLease temporaryLease)
        : this(string.Empty, frame, pendingFile, temporaryLease,
            isTemporarySource: true, WindowOpenTrace.Start(WindowOpenKind.ScreenshotEditor))
    {
    }

    internal ScreenshotEditorWindow(string filePath, ScreenshotTemporaryFileLease temporaryLease)
        : this(filePath, initialFrame: null, pendingSave: null, temporaryLease,
            isTemporarySource: true, WindowOpenTrace.Start(WindowOpenKind.ScreenshotEditor))
    {
    }

    private ScreenshotEditorWindow(string filePath, CapturedFrame? initialFrame, Task<string>? pendingSave,
        ScreenshotTemporaryFileLease? temporaryLease, bool isTemporarySource, WindowOpenTrace? openTrace)
    {
        _openTrace = openTrace;
        _openTrace?.Mark(WindowOpenMilestone.ConstructorEntered);
        using var construction = _openTrace?.Measure(WindowOpenPhase.ConstructorBody);
        _filePath = filePath;
        _activeSavePath = isTemporarySource ? string.Empty : filePath;
        _initialFrame = initialFrame;
        _pendingSave = pendingSave;
        _temporaryLease = temporaryLease;
        _isTemporarySource = isTemporarySource;

        using (_openTrace?.Measure(WindowOpenPhase.Xaml))
        {
            InitializeComponent();
            Title = AppText.Get("EditorWindowTitle");
            WindowCaptureVisibility.Register(this);
        }
        DeleteScreenshotButton.IsEnabled = !isTemporarySource;
        OpenSaveFolderButton.IsEnabled = !isTemporarySource;

        WindowOpenDiagnostics.Observe(this, RootGrid, _openTrace);
        ICaptureSettings settings;
        using (_openTrace?.Measure(WindowOpenPhase.ControllerAndBindings))
        {
            settings = App.Services.GetRequiredService<ICaptureSettings>();
            ScreenshotLookTools? defaults = null;
            try
            {
                defaults = settings.ReadScreenshotEditorToolDefaults();
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                ShowOutputWarning(AppText.Format("ShotToolsDefaultSettingsError", ex.Message));
            }
            _controller = new EditorController(
                DispatcherQueue, settings.ScreenshotEditorDefaultTool, settings.ScreenshotEditorShapeDefaults, defaults);
            _controller.ShapeKindPreferenceChanged += (_, kind) =>
                settings.ScreenshotEditorShapeDefaults = settings.ScreenshotEditorShapeDefaults with { Kind = kind };
            _controller.DefaultToolsEdited += (_, edit) =>
            {
                try
                {
                    settings.RememberScreenshotEditorToolDefaults(edit.Before, edit.After);
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    ShowOutputWarning(AppText.Format("ShotRememberDefaultsFailed", ex.Message));
                }
            };
            Toolbar.Attach(_controller);
            Toolbar.ImageRequested += OnImageRequested;
            Inspector.Attach(_controller);
            LooksPicker.Attach(_controller);
            LooksPicker.ManageStylesRequested += (_, id) =>
                (Application.Current as App)?.OpenSettingsWindow(Settings.SettingsSectionKind.Styles, focusStyles: true, styleId: id);
            Inspector.ApplyCropRequested += OnApplyCrop;
            Inspector.SelectAllCropRequested += (_, _) => Canvas.SelectAllCrop();
            Canvas.ApplyCropRequested += OnApplyCrop;
            Inspector.TextActionRequested += (_, _) => Canvas.InvokeTextAction();
            Inspector.BackgroundImageRequested += OnChooseBackgroundImage;
            Inspector.GalleryImageRequested += async (_, item) => await ChooseBackgroundImageAsync(item.ImagePath);
            Inspector.SensitiveTextRequested += (_, phraseSearch) => ShowSensitiveTextReview(phraseSearch);
            _controller.ToolChanged += (_, _) => { if (SensitiveTextFlyout.IsOpen) SensitiveTextFlyout.Hide(); };
            Canvas.Attach(_controller, settings);

            _controller.ImageChanged += OnControllerImageChanged;
            _controller.ReplacementControlsChanged += (_, _) => UpdateCommandButtonStates();
            _controller.ReplacementSourceChanged += OnReplacementSourceChanged;
            _controller.DocumentChanged += OnSensitiveTextDocumentChanged;
            _controller.DocumentChanged += (_, _) => UpdateCommandButtonStates();
            _controller.SelectionChanged += (_, _) => UpdateCommandButtonStates();
            _controller.AnnotationsStructureChanged += (_, _) => UpdateCommandButtonStates();
            // Padding, corner radius, shadow and frame presets change the exported frame size without
            // touching the source bitmap, so the advertised output resolution has to follow them too.
            _controller.BackgroundChanged += OnControllerImageChanged;
            Canvas.CropSelectionAvailabilityChanged += (_, available) =>
            {
                Inspector.SetCropSelectionAvailable(available);
                _hasPendingCropSelection = available;
            };
            UpdateCommandButtonStates();
        }

        using (_openTrace?.Measure(WindowOpenPhase.ChromeAndPlacement))
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            AppWindowPlacement.CenterInCurrentWorkAreaAtDipSize(
                AppWindow, hwnd, DefaultWidthDip, DefaultHeightDip);

            // WindowChromeController owns: icon-on-activation, DIP minimum enforcement, XamlRoot
            // scale tracking, and cleanup of all three on Closed. The Closed subscription here is
            // additive; both this controller's cleanup and the existing OnClosed handler below run.
            _chromeController = new WindowChromeController(this, RootGrid, MinimumWidthDip, MinimumHeightDip);
        }

        using (_openTrace?.Measure(WindowOpenPhase.ThemeAndSubscriptions))
        {
            RootGrid.RequestedTheme = settings.Theme switch
            {
                AppTheme.Light => ElementTheme.Light,
                AppTheme.Dark => ElementTheme.Dark,
                _ => ElementTheme.Default,
            };

            RootGrid.KeyDown += OnRootKeyDown;
            RootGrid.KeyUp += OnRootKeyUp;
            Activated += OnActivated;
            Closed += OnClosed;
            AppWindow.Closing += OnAppWindowClosing;
        }

        _openTrace?.Mark(WindowOpenMilestone.ConstructorCompleted);
    }

    internal Task<ScreenshotEditorLoadOutcome> InitialLoad => _initialLoad.Task;
    internal event Action<Exception>? ImageLoadFailed;
    internal event Action? PermanentSaveCompleted;
    internal bool HasImageLoadFailure { get; private set; }
    internal bool IsVideoFrame { get; init; }
    /// <summary>The Save As name for an unsaved frame from another editor.</summary>
    internal string FrameName { get; init; } = "Video frame";
    internal bool HasUnsavedVideoFrame => IsVideoFrame && (HasUnsavedChanges || _isOutputBusy);
    internal Task DrainFrameReadsAsync()
    {
        if (_frameReads == 0) return Task.CompletedTask;
        _frameReadsDrained ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
        return _frameReadsDrained.Task;
    }

    internal bool HasUnsavedUnbackedScreenshot =>
        string.IsNullOrEmpty(_activeSavePath) &&
        (_isTemporarySource || (_initialFrame is not null && _pendingSave?.IsFaulted == true));
    internal bool IsClosed => _isClosed;
    internal bool HasPermanentSave => !string.IsNullOrEmpty(_activeSavePath);
    internal string? PermanentSavePath => HasPermanentSave ? _activeSavePath : null;

    internal bool ShowOutputWarning(string message)
    {
        if (_isClosed) return false;
        ScreenshotOutputStatus.Message = message;
        AutomationProperties.SetName(ScreenshotOutputStatus, message);
        ScreenshotOutputStatus.IsOpen = true;
        var peer = FrameworkElementAutomationPeer.FromElement(ScreenshotOutputStatus)
            ?? FrameworkElementAutomationPeer.CreatePeerForElement(ScreenshotOutputStatus);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        return true;
    }

    internal void CloseAfterOpenFailure()
    {
        _closeConfirmed = true;
        Close();
    }

    private void OnControllerImageChanged(object? sender, EventArgs e)
    {
        UpdateOutputResolutionText();
        UpdateCommandButtonStates();
    }

    private void UpdateCommandButtonStates()
    {
        if (_isClosed) return;
        UpdateReplacementControls();
        UndoButton.IsEnabled = !_isOutputBusy && _controller.CanUndo;
        RedoButton.IsEnabled = !_isOutputBusy && _controller.CanRedo;
        ResetButton.IsEnabled = !_isOutputBusy && _controller.CanReset;
        DuplicateButton.IsEnabled = CanDuplicateAnnotation;
        DeleteButton.IsEnabled = _controller.CanDeleteSelected;
        PinButton.IsEnabled = !_isOutputBusy && _controller.CanPublish;
    }

    /// <summary>
    /// Uses the renderer's shared frame truncation/scale rounding so the advertised size matches
    /// Copy and Save, including padding and frame presets.
    /// </summary>
    private void UpdateOutputResolutionText()
    {
        // The slider raises ValueChanged while InitializeComponent builds the flyout, which is
        // before the controller field is assigned, so it and the controls are checked before use.
        if (_controller is null || ImageSizeText is null || OutputScaleButton is null)
        {
            return;
        }

        if (_controller.Bitmap is null)
        {
            ImageSizeText.Text = string.Empty;
            AutomationProperties.SetName(OutputScaleButton, AppText.Get("EditorResolution"));
            return;
        }

        var frame = _controller.GetExportFrameLayout();
        var size = ScreenshotExportSize.Create(frame.FrameSize, _outputScalePercent);
        var outputWidth = size.Width;
        var outputHeight = size.Height;
        ImageSizeText.Text = $"{outputWidth} × {outputHeight} px";
        AutomationProperties.SetName(OutputScaleButton, AppText.Format("EditorResolutionPixels", outputWidth, outputHeight));
    }

    private void OnOutputScaleChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        var scalePercent = (int)Math.Round(e.NewValue);
        if (_outputScalePercent != scalePercent)
        {
            _outputScalePercent = scalePercent;
            _controller?.NotifyExportSettingsEdited();
        }
        if (OutputScaleValueText is not null)
        {
            OutputScaleValueText.Text = $"{_outputScalePercent}%";
        }

        UpdateOutputResolutionText();
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        _previewSession?.Cancel();
        _initialFrame = null;
        // The native window holds its Activated, Closed and Closing handlers, and they hold this
        // window: left on, every closed editor stayed in memory and slowed each later full GC.
        Activated -= OnActivated;
        Closed -= OnClosed;
        AppWindow.Closing -= OnAppWindowClosing;
        RootGrid.KeyDown -= OnRootKeyDown;
        RootGrid.KeyUp -= OnRootKeyUp;
        _initialLoad.TrySetResult(ScreenshotEditorLoadOutcome.Closed);
        _temporaryLease?.Dispose();
        EndSensitiveTextReview();
        LooksPicker.Detach();
        _controller.Dispose();
        UpdateOutputResolutionText();
    }

    /// <summary>
    /// Guards the ✕ button, Alt+F4, and system close — anything that raises the AppWindow's
    /// Closing event — the same way Esc is guarded when it closes the editor.
    /// </summary>
    private async void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (IsPreviewBusy)
        {
            args.Cancel = true;
            _previewSession?.Cancel();
            return;
        }
        if (IsVideoFrame && _isOutputBusy)
        {
            args.Cancel = true;
            return;
        }
        var hasOpenBackgroundColorDialog = Inspector.HasOpenBackgroundColorDialog;
        if (_closeConfirmed || (!hasOpenBackgroundColorDialog && !HasUnsavedChanges))
        {
            return;
        }

        args.Cancel = true;
        if (_isAppWindowCloseHandling)
        {
            return;
        }

        _isAppWindowCloseHandling = true;
        try
        {
            if (hasOpenBackgroundColorDialog)
            {
                await Inspector.DismissBackgroundColorDialogAsync();
            }

            if (!HasUnsavedChanges || await ShowDiscardChangesDialogAsync())
            {
                _closeConfirmed = true;
                Close();
            }
        }
        finally
        {
            _isAppWindowCloseHandling = false;
        }
    }

    private bool HasUnsavedChanges =>
        _controller.IsDirty || _hasPendingCropSelection || HasUnsavedUnbackedScreenshot;

    private Task<bool> ShowDiscardChangesDialogAsync() => ShowClosePromptAsync(EditorEscapePrompt.DiscardChanges);

    /// <summary>
    /// Every close path (Esc, the title-bar X) asks through here, so a
    /// second prompt is never stacked on one that is already showing.
    /// </summary>
    private async Task<bool> ShowClosePromptAsync(EditorEscapePrompt prompt)
    {
        if (_isClosePromptOpen)
        {
            return false;
        }

        _isClosePromptOpen = true;
        try
        {
            if (prompt == EditorEscapePrompt.DiscardChanges && HasUnsavedUnbackedScreenshot)
            {
                var dialog = new ContentDialog
                {
                    Title = AppText.Get("EditorUnsavedTitle"),
                    Content = AppText.Get("EditorUnsavedMessage"),
                    PrimaryButtonText = AppText.Get("EditorDiscardUnsaved"),
                    CloseButtonText = AppText.Get("EditorKeepEditing"),
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = RootGrid.XamlRoot,
                    RequestedTheme = RootGrid.RequestedTheme,
                };
                AutomationProperties.SetAutomationId(dialog, "EditorUnsavedScreenshotCloseDialog");
                return await dialog.ShowAsync() == ContentDialogResult.Primary;
            }
            return await EditorEscapeConfirmation.ConfirmAsync(RootGrid, prompt, EditorEscapeSurface.ScreenshotEditor);
        }
        finally
        {
            _isClosePromptOpen = false;
        }
    }

    private void OnEscapeKey(KeyRoutedEventArgs e)
    {
        var action = EditorEscape.ResolveEditorAction(
            IsTextInputSource(e.OriginalSource), _hasPendingCropSelection, _controller.SelectedAnnotation is not null);
        if (action == ScreenshotEditorEscapeAction.LeaveToTextInput)
        {
            return;
        }

        e.Handled = true;
        if (e.KeyStatus.WasKeyDown || _isClosed || _isOutputBusy || _isDeletingSource || _isClosePromptOpen)
        {
            return;
        }

        if (Canvas.IsDraggingCrop)
        {
            Canvas.CancelActiveInteraction();
            return;
        }

        if (action == ScreenshotEditorEscapeAction.ClearCropSelection)
        {
            Canvas.ClearCropSelection();
            return;
        }

        // Esc ends a reframe without changing the applied crop; it never removes the crop.
        if (_controller.Tool == EditTool.Crop && _controller.HasAppliedCrop)
        {
            _controller.SetTool(EditTool.Select);
            return;
        }

        if (action == ScreenshotEditorEscapeAction.ClearAnnotationSelection)
        {
            Canvas.CancelActiveInteraction();
            _controller.Select(null);
            return;
        }

        _ = CloseFromEscapeAsync();
    }

    private async Task CloseFromEscapeAsync()
    {
        var confirmOnEscape = App.Services.GetRequiredService<ICaptureSettings>().ConfirmEditorEscape;
        var closePrompt = EditorEscape.ResolveScreenshotPrompt(
            confirmOnEscape, HasUnsavedChanges, HasUnsavedUnbackedScreenshot);
        if (closePrompt is { } prompt &&
            !await ShowClosePromptAsync(prompt))
        {
            return;
        }

        if (_isClosed)
        {
            return;
        }

        _closeConfirmed = true;
        Close();
    }

    // -- Load -------------------------------------------------------------------------------

    private async void OnChooseBackgroundImage(object? sender, EventArgs e) =>
        await ChooseBackgroundImageAsync();

    private async Task ChooseBackgroundImageAsync(string? imagePath = null)
    {
        if (_isClosed || _isChoosingBackground || _isDeletingSource || _isClosePromptOpen || !_controller.CanExport) return;
        _isChoosingBackground = true;
        var token = _controller.BeginBackgroundSelection();
        Inspector.SetBackgroundSelectionBusy(true);
        try
        {
            if (imagePath is null)
            {
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
                foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".webp" })
                    picker.FileTypeFilter.Add(extension);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
                var file = await picker.PickSingleFileAsync();
                imagePath = file?.Path;
            }
            token.ThrowIfCancellationRequested();
            if (imagePath is not null) await _controller.ImportBackgroundAsync(imagePath, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Reset, another style, or closure superseded the staged selection.
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Background image selection failed: {ex}");
            if (!_isClosed && !token.IsCancellationRequested)
                App.ShowMessageNotification(AppText.Format("ShotLoadBackground", ex.Message));
        }
        finally
        {
            _controller.CancelBackgroundSelection();
            _isChoosingBackground = false;
            if (!_isClosed) Inspector.SetBackgroundSelectionBusy(false);
        }
    }

    private async Task LoadAsync()
    {
        if (_isClosed) return;
        _initialLoadStarted = true;
        var request = ++_loadRequest;
        if (IsVideoFrame) _frameReads++;
        using var loading = _openTrace?.Measure(WindowOpenPhase.ContentLoad);
        try
        {
            if (_initialFrame is { } frame)
            {
                // Fast path: show the captured pixels immediately; the file is still being written.
                await _controller.LoadCapturedFrameAsync(frame);
                if (_isClosed || request != _loadRequest) return;
                CaptureFlowTrace.Mark("editor: image visible (from memory)");
                _openTrace?.Mark(WindowOpenMilestone.ContentReady);
                _initialLoad.TrySetResult(ScreenshotEditorLoadOutcome.Loaded);
                if (string.IsNullOrEmpty(_filePath))
                {
                    _ = BindToPendingSaveAsync();
                }
                return;
            }

            using var readLease = _temporaryLease?.Retain();
            await _controller.LoadAsync(_filePath);
            if (_isClosed || request != _loadRequest) return;
            CaptureFlowTrace.Mark("editor: image visible (from file)");
            _openTrace?.Mark(WindowOpenMilestone.ContentReady);
            _initialLoad.TrySetResult(ScreenshotEditorLoadOutcome.Loaded);
        }
        catch (Exception ex)
        {
            if (_isClosed || request != _loadRequest) return;
            _openTrace?.Mark(WindowOpenMilestone.ContentFailed);
            System.Diagnostics.Debug.WriteLine($"Editor load failed: {ex}");
            HasImageLoadFailure = true;
            _initialLoad.TrySetResult(ScreenshotEditorLoadOutcome.Failed);
            ImageLoadFailed?.Invoke(ex);
            if (!IsVideoFrame) App.ShowImageLoadFailureNotification(System.IO.Path.GetFileName(_filePath));
            _closeConfirmed = true;
            Close();
        }
        finally
        {
            if (IsVideoFrame && --_frameReads == 0) _frameReadsDrained?.TrySetResult();
        }
    }

    private async Task BindToPendingSaveAsync()
    {
        if (_pendingSave is null)
        {
            return;
        }

        try
        {
            var path = await _pendingSave;
            if (_isClosed) return;
            _filePath = path;
            if (_controller.HasReplacement)
            {
                _replacementFiles.Protect(path);
                _initialFrame = null;
            }
            else if (!_isTemporarySource && !HasPermanentSave) _activeSavePath = path;
            UpdateCommandButtonStates();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Background screenshot save failed: {ex}");
            if (!_isClosed && !_controller.HasReplacement)
                ShowOutputWarning(AppText.Get("EditorPrepareFailed"));
        }
    }

    /// <summary>Save/Open-folder need the file path; wait for the background save when it's still running.</summary>
    private async Task<bool> EnsureFileBackingAsync()
    {
        if (!string.IsNullOrEmpty(_activeSavePath))
        {
            return true;
        }

        if (_pendingSave is null || _controller.HasReplacement)
        {
            return false;
        }

        try
        {
            var path = await _pendingSave;
            if (!_isClosed && !_isTemporarySource && !_controller.HasReplacement && !HasPermanentSave)
            {
                _filePath = path;
                _activeSavePath = path;
            }
        }
        catch
        {
            // Already reported by BindToPendingSaveAsync.
        }

        return !string.IsNullOrEmpty(_activeSavePath);
    }

    // -- Keyboard shortcuts -------------------------------------------------------------------

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (IsPreviewBusy)
        {
            if (EditorEscapeConfirmation.IsUnmodifiedEscape(e))
            {
                e.Handled = true;
                _previewSession?.Cancel();
            }
            return;
        }
        // Native flyout owns Escape, Space/Enter and review keyboard navigation.
        if (_isSensitiveTextReviewOpen || LooksPicker.IsOpen) return;
        if (EditorEscapeConfirmation.IsUnmodifiedEscape(e))
        {
            OnEscapeKey(e);
            return;
        }

        var ctrl = Microsoft.UI.Input.InputKeyboardSource
            .GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

        if (ctrl && (e.Key == Windows.System.VirtualKey.Add || (int)e.Key == 187))
        {
            Canvas.ZoomIn();
            e.Handled = true;
            return;
        }

        if (ctrl && (e.Key == Windows.System.VirtualKey.Subtract || (int)e.Key == 189))
        {
            Canvas.ZoomOut();
            e.Handled = true;
            return;
        }

        if (ctrl && (e.Key == Windows.System.VirtualKey.Number0 || e.Key == Windows.System.VirtualKey.NumberPad0))
        {
            Canvas.Fit();
            e.Handled = true;
            return;
        }

        var shift = Microsoft.UI.Input.InputKeyboardSource
            .GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (ctrl && shift && e.Key == Windows.System.VirtualKey.W)
        {
            e.Handled = true;
            if (!e.KeyStatus.WasKeyDown) OnCloseAllEditors(this, new RoutedEventArgs());
            return;
        }

        if (ctrl && (e.Key == Windows.System.VirtualKey.Z || e.Key == Windows.System.VirtualKey.Y))
        {
            if (IsTextInputSource(e.OriginalSource)) return;
            if (e.Key == Windows.System.VirtualKey.Y || shift)
                OnRedo(this, new RoutedEventArgs());
            else
                OnUndo(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Windows.System.VirtualKey.S && !IsTextInputSource(e.OriginalSource))
        {
            if (shift) OnSaveCopy(this, new RoutedEventArgs());
            else OnSave(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Windows.System.VirtualKey.C)
        {
            if (IsTextInputSource(e.OriginalSource))
            {
                return;
            }

            OnCopy(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        // Typing in an inspector text field (e.g. the custom emoji box) must not trigger
        // single-letter tool hotkeys, Space panning, or Delete-selected-annotation.
        if (IsTextInputSource(e.OriginalSource))
        {
            return;
        }

        var alt = Microsoft.UI.Input.InputKeyboardSource
            .GetKeyStateForCurrentThread(Windows.System.VirtualKey.Menu)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (ctrl && !shift && !alt && e.Key == Windows.System.VirtualKey.D)
        {
            if (!e.KeyStatus.WasKeyDown) DuplicateAnnotation();
            e.Handled = true;
            return;
        }

        if (Canvas.HandleAnnotationKey(e.OriginalSource, e.Key, ctrl, shift, alt, e.KeyStatus.WasKeyDown))
        {
            e.Handled = true;
            return;
        }

        if (!ctrl && e.Key == Windows.System.VirtualKey.Space)
        {
            Canvas.SetSpacePressed(true);
            e.Handled = true;
            return;
        }

        if (e.Key is Windows.System.VirtualKey.Delete or Windows.System.VirtualKey.Back && _controller.SelectedAnnotation is not null)
        {
            OnDeleteSelected(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        if (e.Key == Windows.System.VirtualKey.S && !ctrl && !alt)
        {
            if (_controller.Tool is EditTool.Rectangle or EditTool.Ellipse or EditTool.Shape)
                Toolbar.ShowShapeFlyout();
            else
                _controller.SelectShapeTool(_controller.LastShapeKind);
            e.Handled = true;
            return;
        }

        var tool = e.Key switch
        {
            Windows.System.VirtualKey.V => EditTool.Select,
            Windows.System.VirtualKey.G => EditTool.Background,
            Windows.System.VirtualKey.C => EditTool.Crop,
            Windows.System.VirtualKey.R => EditTool.Rectangle,
            Windows.System.VirtualKey.O => EditTool.Ellipse,
            Windows.System.VirtualKey.A => EditTool.Arrow,
            Windows.System.VirtualKey.L => EditTool.Line,
            Windows.System.VirtualKey.D => EditTool.Pen,
            Windows.System.VirtualKey.T => EditTool.Text,
            Windows.System.VirtualKey.N => EditTool.Counter,
            Windows.System.VirtualKey.E => EditTool.Emoji,
            Windows.System.VirtualKey.P => EditTool.Pointer,
            Windows.System.VirtualKey.B => EditTool.Redact,
            Windows.System.VirtualKey.M when !ctrl && !alt => EditTool.Magnify,
            _ => (EditTool?)null,
        };
        if (tool is { } t)
        {
            _controller.SetTool(t, rememberShape: false);
            e.Handled = true;
        }
    }

    private static bool IsTextInputSource(object originalSource) => originalSource is TextBox;

    private void OnRootKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (_isSensitiveTextReviewOpen || LooksPicker.IsOpen) return;
        if (e.Key == Windows.System.VirtualKey.Space)
        {
            Canvas.SetSpacePressed(false);
            e.Handled = true;
        }
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            Canvas.SetSpacePressed(false);
            return;
        }

        if (_initialLoadQueued || _initialLoadStarted || _isClosed)
        {
            return;
        }

        _initialLoadQueued = true;
        if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _initialLoadQueued = false;
            if (!_isClosed && !_initialLoadStarted)
            {
                _ = LoadAsync();
            }
        }))
        {
            _initialLoadQueued = false;
            _ = LoadAsync();
        }
    }

    private async void OnUndo(object sender, RoutedEventArgs e)
    {
        if (IsPreviewBusy || _isOutputBusy || !_controller.CanUndo)
        {
            return;
        }

        // Cancel any in-flight drag/move on the canvas before the controller mutates its
        // annotation list — otherwise a redaction mid-move (or mid-draw) can keep tracking the
        // pointer against an annotation Undo just removed, leaving a "ghost" that redraws itself
        // on the next pointer move even though it no longer exists in Annotations.
        Canvas.CancelActiveInteraction();
        UndoButton.IsEnabled = false;
        try
        {
            await _controller.UndoAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Undo failed: {ex}");
            ShowOutputWarning(AppText.Get("EditorUndoFailed"));
        }
        finally
        {
            UpdateCommandButtonStates();
        }
    }

    private void OnDeleteSelected(object sender, RoutedEventArgs e)
    {
        // See OnUndo: Delete removes SelectedAnnotation from the controller's list, so any local
        // drag/move interaction targeting it must be cancelled first.
        Canvas.CancelActiveInteraction();
        _controller.DeleteSelected();
    }

    private bool CanDuplicateAnnotation => !_isClosed && !IsPreviewBusy && !_isOutputBusy
        && !_isDeletingSource && !_isChoosingBackground && !_isClosePromptOpen
        && _controller.CanDuplicateSelected;

    private void OnDuplicateSelected(object sender, RoutedEventArgs e) => DuplicateAnnotation();

    private void DuplicateAnnotation()
    {
        if (CanDuplicateAnnotation && !_isSensitiveTextReviewOpen && !LooksPicker.IsOpen
            && !Inspector.HasOpenBackgroundColorDialog)
        {
            _controller.DuplicateSelected();
        }
    }

    private async void OnRedo(object sender, RoutedEventArgs e)
    {
        if (IsPreviewBusy || _isOutputBusy || !_controller.CanRedo) return;
        Canvas.CancelActiveInteraction();
        RedoButton.IsEnabled = false;
        try
        {
            await _controller.RedoAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Redo failed: {ex}");
            ShowOutputWarning(AppText.Get("EditorRedoFailed"));
        }
        finally
        {
            UpdateCommandButtonStates();
        }
    }

    private void OnReset(object sender, RoutedEventArgs e)
    {
        if (!IsPreviewBusy && !_isOutputBusy && _controller.CanReset)
        {
            _ = LoadAsync();
        }
    }

    // -- Crop -------------------------------------------------------------------------------

    private async void OnApplyCrop(object? sender, EventArgs e)
    {
        if (!Canvas.TryGetCropDraft(out var draft))
        {
            return;
        }

        try
        {
            await _controller.ApplyCropAsync(draft);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Crop failed: {ex}");
        }
    }

    // -- Output ---------------------------------------------------------------------------

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        if (!TryBeginOutput(saving: true)) return;
        try
        {
            if (_controller.HasReplacement)
            {
                await SaveReplacementAsync(saveAs: false);
                return;
            }
            var createNew = _isTemporarySource && string.IsNullOrEmpty(_activeSavePath);
            if (!createNew && !await EnsureFileBackingAsync())
            {
                if (_initialFrame is null) return;
                createNew = true;
            }
            if (_isClosed) return;
            var path = createNew
                ? App.Services.GetRequiredService<IClipStorageService>().GenerateFilePath(CaptureType.Screenshot)
                : _activeSavePath;
            await SaveToPathAsync(path, updateActiveSavePath: true, createNew: createNew);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Save failed: {ex}");
            if (!_isClosed) ShowOutputWarning(AppText.Get("EditorSaveAsHint"));
        }
        finally
        {
            _isOutputBusy = false;
            UpdateCommandButtonStates();
        }
    }

    private async void OnSaveCopy(object sender, RoutedEventArgs e)
    {
        if (!TryBeginOutput(saving: true)) return;
        try
        {
            if (_controller.HasReplacement)
            {
                await SaveReplacementAsync(saveAs: true);
                return;
            }
            if (!_isTemporarySource) await EnsureFileBackingAsync();
            if (_isClosed) return;
            var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
            picker.FileTypeChoices.Add(AppText.Format("EditorImageType", "PNG"), new[] { ".png" });
            picker.FileTypeChoices.Add(AppText.Format("EditorImageType", "JPEG"), new[] { ".jpg" });
            picker.FileTypeChoices.Add(AppText.Format("EditorImageType", "WebP"), new[] { ".webp" });
            var extensionSource = string.IsNullOrEmpty(_activeSavePath) ? _filePath : _activeSavePath;
            if (string.IsNullOrEmpty(extensionSource))
                extensionSource = "." + App.Services.GetRequiredService<IClipStorageService>().FileExtensionFor(CaptureType.Screenshot);
            picker.DefaultFileExtension = System.IO.Path.GetExtension(extensionSource).ToLowerInvariant() switch
            {
                ".jpg" or ".jpeg" => ".jpg",
                ".webp" => ".webp",
                _ => ".png",
            };
            picker.SuggestedFileName = (string.IsNullOrEmpty(_activeSavePath)
                ? IsVideoFrame ? FrameName : "Screenshot"
                : System.IO.Path.GetFileNameWithoutExtension(_activeSavePath)) + " (edited)";

            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            var file = await picker.PickSaveFileAsync();
            if (file is not null && !_isClosed)
            {
                await SaveToPathAsync(file.Path, updateActiveSavePath: true);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Save picker failed: {ex}");
            if (!_isClosed) ShowOutputWarning(AppText.Get("EditorSaveAsFailed"));
        }
        finally
        {
            _isOutputBusy = false;
            UpdateCommandButtonStates();
        }
    }

    // Coalesce repeated clicks/shortcuts instead of queuing obsolete snapshots or competing writes.
    private bool TryBeginOutput(bool saving = false)
    {
        if (_isClosed || IsPreviewBusy || _isOutputBusy || _isDeletingSource || !_controller.CanPublish)
        {
            if (!IsPreviewBusy && !_isClosed && _controller.NeedsPrivacyReview) ReviewButton.Focus(FocusState.Programmatic);
            return false;
        }
        _isOutputBusy = true;
        _isOutputSaving = saving;
        UpdateCommandButtonStates();
        return true;
    }

    private async Task<bool> SaveToPathAsync(string path, bool updateActiveSavePath, bool createNew = false)
    {
        if (_isClosed || IsPreviewBusy || !_controller.CanPublish) return false;
        try
        {
            VideoEditorInput.RequirePermanentOutput(path);
        }
        catch (System.IO.IOException ex)
        {
            if (!_isClosed) ShowOutputWarning(ex.Message);
            return false;
        }

        using var snapshot = _controller.CaptureRenderSnapshot(_outputScalePercent);
        var quality = App.Services.GetRequiredService<ICaptureSettings>().JpegQuality;
        var savedPath = await EncodeToFileAsync(path, snapshot, quality, createNew);
        if (savedPath is null) return false;
        var sameDocument = !_isClosed && _controller.IsSameDocument(snapshot.Revision);
        if (sameDocument)
        {
            if (updateActiveSavePath)
            {
                _activeSavePath = savedPath;
                OpenSaveFolderButton.IsEnabled = true;
                PermanentSaveCompleted?.Invoke();
            }

            if (_controller.MarkSaved(snapshot.Revision))
            {
                UpdateCommandButtonStates();
            }
        }

        if (sameDocument || _isTemporarySource)
        {
            if (_isTemporarySource || !string.Equals(savedPath, _filePath, StringComparison.OrdinalIgnoreCase))
                App.Services.GetRequiredService<IRecentCaptureService>().Record(savedPath, CaptureType.Screenshot);
            App.ShowSaveNotification(savedPath);
        }
        return true;
    }

    private async void OnOpenSaveFolder(object sender, RoutedEventArgs e)
    {
        if (_isTemporarySource && string.IsNullOrEmpty(_activeSavePath)) return;
        if (!await EnsureFileBackingAsync())
        {
            return;
        }

        var folder = System.IO.Path.GetDirectoryName(_activeSavePath);
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = folder,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to open save folder: {ex}");
        }
    }

    private bool CanDeleteSource => !_isClosed && !_controller.HasReplacement && !IsPreviewBusy
        && !_isTemporarySource && !_isDeletingSource && !_isOutputBusy;

    private async void OnDeleteScreenshot(object sender, RoutedEventArgs e)
    {
        if (!CanDeleteSource || !await EnsureFileBackingAsync() || !CanDeleteSource)
        {
            return;
        }

        if (!await ShowDeleteScreenshotDialogAsync())
        {
            return;
        }
        if (!CanDeleteSource) return;

        _isDeletingSource = true;
        DeleteScreenshotButton.IsEnabled = false;
        try
        {
            File.Delete(_filePath);
            App.Services.GetRequiredService<IRecentCaptureService>().Remove(_filePath);
            _closeConfirmed = true;
            Close();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Delete screenshot failed: {ex}");
            await ShowDeleteFailureDialogAsync(ex);
            DeleteScreenshotButton.IsEnabled = true;
            _isDeletingSource = false;
        }
    }

    private async Task<bool> ShowDeleteScreenshotDialogAsync()
    {
        var filename = System.IO.Path.GetFileName(_filePath);
        var hasSavedCopy = !string.Equals(_activeSavePath, _filePath, StringComparison.OrdinalIgnoreCase);
        var copyName = System.IO.Path.GetFileName(_activeSavePath);
        var content = (HasUnsavedChanges, hasSavedCopy) switch
        {
            (true, true) => AppText.Format("EditorDeleteFileEditsKeepCopy", filename, copyName),
            (false, true) => AppText.Format("EditorDeleteFileKeepCopy", filename, copyName),
            (true, false) => AppText.Format("EditorDeleteFileEdits", filename),
            _ => AppText.Format("EditorDeleteFile", filename),
        };

        var dialog = new ContentDialog
        {
            Title = AppText.Get("EditorDeleteFileTitle"),
            Content = content,
            PrimaryButtonText = AppText.Get("EditorDeleteFileButton"),
            CloseButtonText = AppText.Get("EditorCancel"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(dialog, "EditorDeleteScreenshotDialog");
        dialog.PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"];

        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async Task ShowDeleteFailureDialogAsync(Exception error)
    {
        var dialog = new ContentDialog
        {
            Title = AppText.Get("EditorDeleteErrorTitle"),
            Content = AppText.Format("EditorDeleteError", System.IO.Path.GetFileName(_filePath), error.Message),
            CloseButtonText = AppText.Get("EditorOK"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme,
        };

        await dialog.ShowAsync();
    }

    private async void OnCopy(object sender, RoutedEventArgs e)
    {
        if (!TryBeginOutput()) return;
        CancellationToken token = default;
        try
        {
            var request = ClipboardService.BeginCopy();
            using var snapshot = _controller.CaptureRenderSnapshot(_outputScalePercent);
            token = snapshot.DocumentCancellation;
            using var rendered = await _controller.RenderToBitmapAsync(snapshot, token);
            using var stream = await ClipboardService.EncodeBitmapAsync(rendered, token);
            if (_controller.IsCurrent(snapshot.Revision))
            {
                await ClipboardService.SetBitmapContentAsync(stream, token, () =>
                {
                    if (_isClosed || !_controller.CanPublish || !_controller.IsCurrent(snapshot.Revision))
                        throw new InvalidOperationException("The screenshot changed before clipboard copying finished.");
                }, request);
                if (!_isClosed) CopyFeedback.Show(CopyButton);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Replacement or closure canceled the snapshot before clipboard publication.
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Copy failed: {ex}");
            if (!_isClosed) ShowOutputWarning(AppText.Get("EditorCopyRetry"));
        }
        finally
        {
            _isOutputBusy = false;
            UpdateCommandButtonStates();
        }
    }

    private async void OnPin(object sender, RoutedEventArgs e)
    {
        if (!TryBeginOutput()) return;
        CancellationToken token = default;
        try
        {
            using var snapshot = _controller.CaptureRenderSnapshot();
            token = snapshot.DocumentCancellation;
            using var rendered = await _controller.RenderToBitmapAsync(snapshot, token);
            bool CanPublishPin() => !_isClosed && _controller.CanPublish
                && _controller.IsCurrent(snapshot.Revision, token);

            var published = CanPublishPin() && await ((App)Application.Current).PinScreenshotAsync(
                rendered, AppText.Get("EditorEditedScreenshot"), CanPublishPin, token);
            if (!published && !_isClosed && !token.IsCancellationRequested)
            {
                ShowOutputWarning(AppText.Get("EditorPinRetry"));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Replacement or closure canceled the pin before publication.
        }
        catch (Exception ex) when (ex is COMException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            CrashDiagnostics.Log("Pin edited screenshot", ex, handled: true);
            if (!_isClosed) ShowOutputWarning(AppText.Get("EditorPinError"));
        }
        finally
        {
            _isOutputBusy = false;
            UpdateCommandButtonStates();
        }
    }

    private async Task<string?> EncodeToFileAsync(string path, EditorRenderSnapshot snapshot, double quality, bool createNew)
    {
        var token = snapshot.DocumentCancellation;
        try
        {
            using var rendered = await _controller.RenderToBitmapAsync(snapshot, token);
            if (_controller.HasReplacement)
            {
                return await _replacementFiles.WriteAsync(path, createNew,
                    (stage, cancellation) => Task.Run(() => EncodeBitmapToFileAsync(path, stage, rendered, quality, cancellation), cancellation),
                    () => !_isClosed && _controller.CanPublish && _controller.IsCurrent(snapshot.Revision), token);
            }
            if (createNew)
            {
                return await Task.Run(() => ScreenshotExportFile.WriteNewAsync(path,
                    (temporaryPath, cancellation) => EncodeBitmapToFileAsync(path, temporaryPath, rendered, quality, cancellation),
                    token), token);
            }
            await Task.Run(() => ScreenshotExportFile.WriteAsync(path,
                (temporaryPath, cancellation) => EncodeBitmapToFileAsync(path, temporaryPath, rendered, quality, cancellation),
                token), token);
            return path;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Save failed: {ex}");
            if (!_isClosed) ShowOutputWarning(_controller.HasReplacement
                ? AppText.Format("EditorSaveCopyError", ex.Message)
                : AppText.Get("EditorSaveRetry"));
            return null;
        }
    }

    internal static async Task EncodeBitmapToFileAsync(
        string path, string temporaryPath, SoftwareBitmap bitmap, double quality, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
        {
            var pixels = new byte[checked(bitmap.PixelWidth * bitmap.PixelHeight * 4)];
            bitmap.CopyToBuffer(pixels.AsBuffer());
            var encoded = WebpImageEncoder.Encode(pixels, bitmap.PixelWidth, bitmap.PixelHeight, 100, quality);
            await System.IO.File.WriteAllBytesAsync(temporaryPath, encoded, token);
        }
        else
        {
            var isPng = path.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
            var encoderId = isPng ? BitmapEncoder.PngEncoderId : BitmapEncoder.JpegEncoderId;

            var folder = await StorageFolder.GetFolderFromPathAsync(System.IO.Path.GetDirectoryName(temporaryPath)!);
            token.ThrowIfCancellationRequested();
            var file = await folder.CreateFileAsync(System.IO.Path.GetFileName(temporaryPath), CreationCollisionOption.FailIfExists);
            using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
            var encoder = await BitmapEncoder.CreateAsync(encoderId, stream);

            SoftwareBitmap toEncode = bitmap;
            SoftwareBitmap? converted = null;
            try
            {
                if (!isPng && bitmap.BitmapAlphaMode != BitmapAlphaMode.Ignore)
                {
                    converted = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
                    toEncode = converted;
                }

                encoder.SetSoftwareBitmap(toEncode);
                await encoder.FlushAsync();
            }
            finally
            {
                // Dispose the converted copy even if encoder creation/SetSoftwareBitmap/FlushAsync
                // throws above — otherwise a failed encode leaks the native SoftwareBitmap.
                converted?.Dispose();
            }
        }
    }
}
