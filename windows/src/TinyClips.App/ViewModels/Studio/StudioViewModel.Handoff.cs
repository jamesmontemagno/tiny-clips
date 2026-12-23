using TinyClips.Core.Editing;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using TinyClips.Core.Studio.Rendering;

namespace TinyClips.App.ViewModels.Studio;

// Handing the finished video to the other editors: the frame at the playhead, drawn as an
// export draws it, for the screenshot editor, the clipboard or a PNG; and a range of it for the
// GIF editor. Each works on a snapshot, so edits made meanwhile do not change what was handed on.
public sealed partial class StudioViewModel
{
    private bool _isPreparingHandoff;

    /// <summary>Whether the frame at the playhead can be drawn, or a GIF made, just now.</summary>
    public bool CanUseFinishedFrames => _session.CanExport && !_isPreparingHandoff;

    /// <summary>What the Frame menu does, or why it cannot now.</summary>
    public string FrameActionsToolTip => _session.Model is { IsPlanOnly: true }
        ? "Record a segment of the plan to use its frames"
        : "Annotate, copy or save the frame at the playhead";

    /// <summary>Where the playhead is in the finished video, in seconds.</summary>
    public double FinishedPlayhead => _session.ProjectPlayhead;

    /// <summary>
    /// The frame at the playhead as the export draws it, as a PNG. Null, after saying why in the
    /// message bar, when it cannot be drawn; null without a word when it was cancelled.
    /// </summary>
    public async Task<byte[]?> RenderFrameAtPlayheadAsync(CancellationToken token)
    {
        if (BeginHandoff() is not { } snapshot) return null;
        try
        {
            return await snapshot.RenderStillAsync(Math.Clamp(_session.ProjectPlayhead, 0, snapshot.Duration), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return null;
        }
        catch (StudioProjectInvalidException ex)
        {
            ShowError(ex.Message);
            return null;
        }
        catch (Exception ex)
        {
            ShowError($"The frame couldn't be drawn: {ex.Message}");
            return null;
        }
        finally
        {
            EndHandoff();
        }
    }

    /// <summary>
    /// The finished video over <paramref name="range"/>, silent and at 1x, for the GIF editor,
    /// at the GIF frame rate and width of Settings. Null, after saying why, when it cannot be made.
    /// </summary>
    public async Task<GifEditorSource?> PrepareGifAsync(StudioGifRange range, CancellationToken token)
    {
        if (BeginHandoff() is not { } snapshot) return null;
        try
        {
            return await StudioGifInput.PrepareAsync(snapshot, range, _settings.GifFrameRate, _settings.GifMaxWidth,
                StudioGifInput.SuggestedName(ClipName), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return null;
        }
        catch (StudioProjectInvalidException ex)
        {
            ShowError(ex.Message);
            return null;
        }
        catch (Exception ex)
        {
            ShowError($"The GIF couldn't be prepared: {ex.Message}");
            return null;
        }
        finally
        {
            EndHandoff();
        }
    }

    private StudioKitSnapshot? BeginHandoff()
    {
        if (_isPreparingHandoff) return null;
        CommitTypedPlanText();
        CommitCaptionText();
        Pause();
        if (_session.CaptureDemoKit() is not { } snapshot)
        {
            ShowError(_session.Model is { IsPlanOnly: true }
                ? "Record a segment of the plan first."
                : "Studio is busy. Try again when it finishes.");
            return null;
        }

        _isPreparingHandoff = true;
        OnPropertyChanged(nameof(CanUseFinishedFrames));
        OnPropertyChanged(nameof(CanMakeHighlightGif));
        return snapshot;
    }

    private void EndHandoff()
    {
        _isPreparingHandoff = false;
        if (_session.IsClosed) return;
        OnPropertyChanged(nameof(CanUseFinishedFrames));
        OnPropertyChanged(nameof(CanMakeHighlightGif));
    }
}
