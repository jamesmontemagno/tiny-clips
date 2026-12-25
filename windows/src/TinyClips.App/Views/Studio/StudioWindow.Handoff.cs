using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TinyClips.App.Controls.Studio;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Editing;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using Windows.Storage.Streams;

namespace TinyClips.App.Views.Studio;

// The finished video handed to the other editors: the frame at the playhead to the screenshot
// editor, the clipboard or a PNG, and a part of it to the GIF editor. Each editor works on its
// own copy and comes back here when it closes.
public sealed partial class StudioWindow
{
    private CancellationTokenSource? _handoff;
    private readonly List<GifTrimmerWindow> _gifChildren = [];

    private void OnFrameActionRequested(object? sender, StudioFrameAction action) => _ = RunFrameActionAsync(action, collapsed: false);

    private void OnCollapsedAnnotateFrameClick(object sender, RoutedEventArgs e) => _ = RunFrameActionAsync(StudioFrameAction.Annotate, collapsed: true);

    private void OnCollapsedCopyFrameClick(object sender, RoutedEventArgs e) => _ = RunFrameActionAsync(StudioFrameAction.Copy, collapsed: true);

    private void OnCollapsedSaveFrameClick(object sender, RoutedEventArgs e) => _ = RunFrameActionAsync(StudioFrameAction.Save, collapsed: true);

    private void FocusFrameMenu(bool collapsed)
    {
        if (collapsed) CollapsedFrameMenuButton.Focus(FocusState.Programmatic);
        else _timeline.FocusFrameMenu();
    }

    private async Task RunFrameActionAsync(StudioFrameAction action, bool collapsed)
    {
        if (_isClosed || _isPromptOpen || _handoff is not null) return;
        using var request = new CancellationTokenSource();
        _handoff = request;
        // A copy asked for now goes before any copy asked for while the frame is drawn.
        var copy = action == StudioFrameAction.Copy ? ClipboardService.BeginCopy() : (long?)null;
        var cameBack = false;
        try
        {
            Announce("Drawing the frame.", "StudioFramePreparing", AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent);
            if (await ViewModel.RenderFrameAtPlayheadAsync(request.Token) is not { } png || _isClosed) return;
            switch (action)
            {
                case StudioFrameAction.Copy:
                    await CopyFrameAsync(png, copy!.Value, request.Token);
                    break;
                case StudioFrameAction.Save:
                    await SaveFrameAsync(png, request.Token);
                    break;
                default:
                    cameBack = await AnnotateFrameAsync(png, request);
                    break;
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_handoff, request)) _handoff = null;
            if (cameBack && !_isClosed)
            {
                Activate();
                FocusFrameMenu(collapsed);
                Announce("Back to Studio.", "StudioHandoffReturned", AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent);
            }
        }
    }

    private async Task CopyFrameAsync(byte[] png, long copy, CancellationToken token)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(png.AsBuffer()).AsTask(token);
            stream.Seek(0);
            await ClipboardService.SetBitmapContentAsync(stream, token, request: copy);
            if (!_isClosed) FrameCopiedToast.Show("Frame copied");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            ViewModel.ShowError(ex.HResult == ClipboardPublisher.ClipboardBusy
                ? "The clipboard is busy. Try Copy frame again."
                : "The frame couldn't be copied to the clipboard. Try Copy frame again.");
        }
    }

    private async Task SaveFrameAsync(byte[] png, CancellationToken token)
    {
        var storage = App.Services.GetRequiredService<IClipStorageService>();
        string? path = null;
        try
        {
            path = storage.GenerateFilePath(CaptureType.Screenshot, ".png", "(frame)");
            var saved = await ScreenshotExportFile.WriteNewAsync(path,
                (stage, cancel) => File.WriteAllBytesAsync(stage, png, cancel), token);
            App.ShowSaveNotification(saved);
            Announce($"Frame saved as {Path.GetFileName(saved)}.", "StudioFrameSaved",
                AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            CrashDiagnostics.Log("StudioFrameSave", ex, handled: true);
            App.ShowSaveFailureNotification(Path.GetFileName(path ?? "Studio frame.png"));
            if (!_isClosed) ViewModel.ShowError($"The frame couldn't be saved: {ex.Message}");
        }
    }

    /// <summary>Opens the frame in the screenshot editor, and returns true when that editor has closed again.</summary>
    private async Task<bool> AnnotateFrameAsync(byte[] png, CancellationTokenSource request)
    {
        if (Application.Current is not App app) return false;
        try
        {
            using var image = await VideoEditorInput.PrepareAnnotationAsync(png,
                App.Services.GetRequiredService<ScreenshotTemporaryFileStore>(), request.Token);
            request.Token.ThrowIfCancellationRequested();
            // The editor has its own copy of the frame, so Studio is free to edit meanwhile.
            var shown = await app.AnnotateFrameAsync(image, "Studio frame", _ =>
            {
                if (ReferenceEquals(_handoff, request)) _handoff = null;
            });
            if (!shown && !_isClosed) ViewModel.ShowError("The frame couldn't be loaded. Try Annotate this frame again.");
            return true;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            CrashDiagnostics.Log("StudioFrameAnnotation", ex, handled: true);
            if (!_isClosed) ViewModel.ShowError("The frame couldn't be opened in the screenshot editor. Try again.");
            return false;
        }
    }

    // Make GIF and highlight videos: the selected highlight, or a new one of the scene at the
    // playhead, goes to the GIF editor or to a movie of its own.

    private void OnMakeGifMenuClick(object sender, RoutedEventArgs e) =>
        _ = MakeHighlightGifAsync(() => ExportButton.Focus(FocusState.Programmatic));

    private void OnExportHighlightMenuClick(object sender, RoutedEventArgs e) => _ = ViewModel.ExportSelectedHighlightAsync();

    private void OnHighlightActionRequested(object? sender, StudioHighlightAction action)
    {
        if (action == StudioHighlightAction.ExportVideo)
        {
            _ = ViewModel.ExportSelectedHighlightAsync();
            return;
        }

        // From the bar, the focus comes back to its Make GIF; from a band's menu, to the lane.
        var fromBar = FocusManager.GetFocusedElement(RootGrid.XamlRoot) is DependencyObject focused
            && IsWithin(focused, _timeline.MakeHighlightGifTarget);
        _ = MakeHighlightGifAsync(() => fromBar
            ? _timeline.MakeHighlightGifTarget.Focus(FocusState.Programmatic)
            : _timeline.FocusHighlightLane());
    }

    private static bool IsWithin(DependencyObject element, DependencyObject ancestor)
    {
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor)) return true;
        }

        return false;
    }

    // The collapsed bar's Highlights menu: each highlight to go to, then what can be done with the selected one.
    private void OnCollapsedHighlightsOpening(object? sender, object e)
    {
        var menu = CollapsedHighlightsMenu;
        menu.Items.Clear();
        var selected = ViewModel.SelectedHighlight;
        foreach (var highlight in ViewModel.Highlights)
        {
            var text = highlight.Range is { } range
                ? $"{highlight.Tag}  {highlight.Name}  ({StudioEditorModel.FormatTime(range.Start)}–{StudioEditorModel.FormatTime(range.End)})"
                : $"{highlight.Tag}  {highlight.Name}  (needs review)";
            var item = new ToggleMenuFlyoutItem
            {
                Text = text,
                IsChecked = selected is not null && highlight.Is(selected.Id, selected.SegmentId),
            };
            AutomationProperties.SetName(item, StudioViewModel.DescribeHighlight(highlight));
            item.Click += (_, _) => ViewModel.SelectAndShowHighlight(highlight);
            menu.Items.Add(item);
        }

        if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(CollapsedItem("Highlight at playhead", "StudioCollapsedAddHighlightItem", StudioGlyphs.Highlight,
            ViewModel.CanAddHighlight, () => _ = ViewModel.AddHighlightAtPlayheadAsync(), "Shift+I"));
        menu.Items.Add(CollapsedItem("Play highlight", "StudioCollapsedPlayHighlightItem", "\uE768",
            ViewModel.IsSelectedHighlightResolved, ViewModel.PlaySelectedHighlight));
        menu.Items.Add(CollapsedItem("Loop highlight", "StudioCollapsedLoopHighlightItem", "\uE8EE",
            ViewModel.IsSelectedHighlightResolved, ViewModel.LoopSelectedHighlight, "L"));
        menu.Items.Add(CollapsedItem("Make GIF…", "StudioCollapsedMakeGifItem", "\uE91B", ViewModel.CanMakeHighlightGif,
            () => _ = MakeHighlightGifAsync(() => CollapsedHighlightsButton.Focus(FocusState.Programmatic))));

        static MenuFlyoutItem CollapsedItem(string text, string id, string glyph, bool isEnabled, Action click, string? keys = null)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = isEnabled };
            if (keys is not null) item.KeyboardAcceleratorTextOverride = keys;
            AutomationProperties.SetAutomationId(item, id);
            item.Click += (_, _) => click();
            return item;
        }
    }

    private async Task MakeHighlightGifAsync(Func<bool> focusBack)
    {
        if (_isClosed || _isPromptOpen || _handoff is not null || !ViewModel.CanUseFinishedFrames) return;
        ViewModel.Pause();
        if (await ViewModel.PrepareHighlightGifRangeAsync() is not { } range || _isClosed) return;
        if (_handoff is not null) return;

        using var request = new CancellationTokenSource();
        _handoff = request;
        GifEditorSource? source = null;
        GifTrimmerWindow? gif = null;
        try
        {
            Announce("Preparing the GIF.", "StudioGifPreparing", AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent);
            source = await ViewModel.PrepareGifAsync(range, request.Token);
            if (source is null || _isClosed) return;
            if (!App.OpenGifSelection(source, out gif))
            {
                ViewModel.ShowError("The GIF editor couldn't open.");
                return;
            }
            source = null;
            _gifChildren.Add(gif);
            _handoff = null;
            await gif.InputReleased;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            CrashDiagnostics.Log("StudioMakeGif", ex, handled: true);
            if (!_isClosed) ViewModel.ShowError($"The GIF editor couldn't open: {ex.Message}");
        }
        finally
        {
            if (source is not null) await source.DisposeAsync();
            if (ReferenceEquals(_handoff, request)) _handoff = null;
            if (gif is not null)
            {
                _gifChildren.Remove(gif);
                if (!_isClosed)
                {
                    Activate();
                    if (!focusBack()) ExportButton.Focus(FocusState.Programmatic);
                    Announce("Back to Studio.", "StudioHandoffReturned", AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent);
                }
            }
        }
    }
    /// <summary>
    /// A GIF editor opened from here reads the project's recordings until it closes, so the
    /// project stays open until then. Brings that editor forward and answers true when there is one.
    /// </summary>
    private bool FocusOpenGifEditor()
    {
        _handoff?.Cancel();
        if (_gifChildren.LastOrDefault(child => !child.IsClosed) is not { } gif) return false;
        gif.Activate();
        ViewModel.ShowError("Close the GIF editor first. It is still using this project's recordings.");
        return true;
    }
}
