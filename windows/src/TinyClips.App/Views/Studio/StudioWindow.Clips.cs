using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TinyClips.App.Controls.Studio;
using TinyClips.App.Services.Studio;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.App.Views.Studio;

// Videos that are added to the timeline: chosen as files, picked from the Clips Library, recorded
// as another segment, or dropped on the clip row. The strip says which and where; the questions
// and the system's pickers are here, and the view model does the adding as one edit.
public sealed partial class StudioWindow
{
    // Ends a question, a take or the copying of a video when the window closes for good.
    private readonly CancellationTokenSource _clipsLifetime = new();

    private void ConnectClipStrip()
    {
        var strip = _timeline.ClipStrip;
        strip.AddRequested += OnClipAddRequested;
        strip.CanRecordSegment = CanRecordSegment;
        ViewModel.AddNarrationRequested += OnAddNarration;
        ViewModel.AddMusicRequested += OnAddMusic;
        ViewModel.AddImageOverlayRequested += OnAddImageOverlay;
        ViewModel.AddVideoOverlayRequested += OnAddVideoOverlay;
    }

    private async void OnAddImageOverlay(object? sender, EventArgs e)
    {
        if (_isClosed || _isPromptOpen || !ViewModel.CanAddAnnotation) return;
        _isPromptOpen = true;
        try
        {
            if (await StudioWindowService.PickImageOverlayAsync(this) is { } path)
            {
                await ViewModel.AddImageOverlayAsync(path, _clipsLifetime.Token);
            }
        }
        catch (OperationCanceledException) when (_clipsLifetime.IsCancellationRequested)
        {
            // The window closed while the image was being added.
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException)
        {
            ViewModel.ShowError($"Could not open the image: {ex.Message}");
        }
        finally
        {
            _isPromptOpen = false;
            if (!_isClosed) RequestFocus(FocusRequest.Opened);
        }
    }

    private async void OnAddVideoOverlay(object? sender, EventArgs e)
    {
        if (_isClosed || _isPromptOpen || !ViewModel.CanAddAnnotation) return;
        _isPromptOpen = true;
        try
        {
            if (await StudioWindowService.PickVideoOverlayAsync(this) is { } path)
            {
                await ViewModel.AddVideoOverlayAsync(path, _clipsLifetime.Token);
            }
        }
        catch (OperationCanceledException) when (_clipsLifetime.IsCancellationRequested)
        {
            // The window closed while the video was being checked or copied.
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException)
        {
            ViewModel.ShowError($"Could not open the video: {ex.Message}");
        }
        finally
        {
            _isPromptOpen = false;
            if (!_isClosed) RequestFocus(FocusRequest.Opened);
        }
    }

    private async void OnAddNarration(TinyClips.Core.Services.AudioInputDevice? input)
    {
        if (_isClosed || _isPromptOpen || !ViewModel.CanAddNarration) return;
        var token = _clipsLifetime.Token;
        try
        {
            async Task<string?> PickFile()
            {
                _isPromptOpen = true;
                try { return await StudioWindowService.PickNarrationAsync(this); }
                finally { _isPromptOpen = false; }
            }
            await ViewModel.AddNarrationAsync(input is null ? PickFile : null, input, token);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException)
        {
            ViewModel.ShowError($"Could not open the spoken recording: {ex.Message}");
        }
        finally
        {
            if (!_isClosed) RequestFocus(FocusRequest.Opened);
        }
    }

    private async void OnAddMusic(string? replaceId)
    {
        if (_isClosed || _isPromptOpen || !ViewModel.CanAddMusic) return;
        try
        {
            async Task<string?> PickFile()
            {
                _isPromptOpen = true;
                try { return await StudioWindowService.PickMusicAsync(this); }
                finally { _isPromptOpen = false; }
            }
            await ViewModel.AddMusicAsync(PickFile, replaceId, _clipsLifetime.Token);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException)
        {
            ViewModel.ShowError($"Could not open the music file: {ex.Message}");
        }
        finally
        {
            if (!_isClosed) RequestFocus(FocusRequest.Opened);
        }
    }

    private void OnClipAddRequested(object? sender, StudioClipAddRequest request) => _ = AddClipsAsync(request);

    // Never fails: a video that cannot be added is said so in the message bar, and the timeline
    // is as it was. A question that was not answered is not an error.
    private async Task AddClipsAsync(StudioClipAddRequest request)
    {
        if (_isClosed || _isPromptOpen || !ViewModel.CanAddClips)
        {
            return;
        }

        try
        {
            StudioProject? take = null;
            var outcome = await ViewModel.AddClipsAsync(
                async token =>
                {
                    var imports = await AcquireClipsAsync(request.Source, request.Paths, null, token);
                    take = imports.FirstOrDefault(import => import.IsRecordedTake)?.Recording;
                    return imports;
                },
                request.Placement,
                _clipsLifetime.Token);

            // Only once the take is on the timeline: not when it was cancelled, failed or came too late.
            if (outcome.Succeeded && take is not null)
            {
                ShowTakeNotice(take);
            }
        }
        catch (ObjectDisposedException)
        {
            // The window closed under the question.
        }
    }

    /// <summary>
    /// Records a take of a plan segment, or brings one in from files, dropped files or the Clips
    /// Library, and makes it the segment's newest take on the timeline. Never fails: what cannot
    /// be added is said in the message bar, as it is for clips.
    /// </summary>
    private async Task AddSegmentTakeAsync(
        string segmentId,
        StudioClipAddSource source,
        IReadOnlyList<string>? paths = null)
    {
        if (_isClosed || _isPromptOpen || !ViewModel.CanAddClips)
        {
            return;
        }

        var origin = source == StudioClipAddSource.Recording ? StudioTakeOrigin.Recorded : StudioTakeOrigin.Imported;
        List<string> cameraTakeFiles = [];
        try
        {
            StudioProject? take = null;
            var outcome = await ViewModel.LandTakeAsync(
                async (segment, token) =>
                {
                    var imports = await AcquireClipsAsync(source, paths, segment, token);
                    take = imports.FirstOrDefault(import => import.IsRecordedTake)?.Recording;
                    cameraTakeFiles.AddRange(imports
                        .Select(import => import.VideoPath)
                        .Where(StudioCameraTakeFiles.IsTakeFile));
                    return imports;
                },
                segmentId,
                origin,
                _clipsLifetime.Token);

            if (outcome.Succeeded)
            {
                // The project holds its own copy now. A take that did not land stays for a while, so
                // it can be found if it mattered.
                foreach (var file in cameraTakeFiles)
                {
                    StudioCameraTakeFiles.Delete(file);
                }
            }

            if (outcome.Succeeded && take is not null)
            {
                ShowTakeNotice(take);
            }
        }
        catch (ObjectDisposedException)
        {
            // The window closed under the question.
        }
    }

    private async Task<IReadOnlyList<StudioTimelineImport>> AcquireClipsAsync(
        StudioClipAddSource source,
        IReadOnlyList<string>? paths,
        StudioSegmentRecordingRequest? segment,
        CancellationToken cancellationToken)
    {
        if (source == StudioClipAddSource.Dropped)
        {
            return await StudioWindowService.CaptureFileImportsAsync(paths ?? [], cancellationToken);
        }

        // The window is not asked anything else while the question is open, and the focus
        // returns to where it was when it is answered.
        _isPromptOpen = true;
        var focused = FocusManager.GetFocusedElement(RootGrid.XamlRoot) as Control;
        try
        {
            switch (source)
            {
                case StudioClipAddSource.Files:
                    var chosen = await _projects.ChooseVideoFilesAsync(this);
                    return await StudioWindowService.CaptureFileImportsAsync(chosen, cancellationToken);

                case StudioClipAddSource.Library:
                    return Single(await _projects.ChooseLibraryVideoAsync(this, ViewModel, cancellationToken));

                default:
                    return Single(await _projects.RecordSegmentAsync(this, ViewModel, segment, cancellationToken));
            }
        }
        finally
        {
            _isPromptOpen = false;
            if (!_isClosed && _isActive)
            {
                focused?.Focus(FocusState.Programmatic);
            }
        }
    }

    private static IReadOnlyList<StudioTimelineImport> Single(StudioTimelineImport? import) =>
        import is null ? Array.Empty<StudioTimelineImport>() : new[] { import };
}
