using TinyClips.Core.Studio.Transcription;

namespace TinyClips.Core.Studio.Editing;

/// <summary>What to listen to, independently of which captions are currently in the picture.</summary>
public enum StudioCaptionInput
{
    SelectedRecording,
    FinishedVideo,
}

/// <summary>What came of importing a caption file.</summary>
/// <param name="Count">How many cues were imported, into the recording or into review.</param>
/// <param name="Skipped">How many blocks of the file could not be used.</param>
public readonly record struct StudioCaptionImportResult(int Count, int Skipped);

/// <summary>How generating captions ended.</summary>
public enum StudioCaptionGenerationOutcome
{
    /// <summary>It could not start: the project cannot be edited just now, or it is already running.</summary>
    NotStarted,
    Generated,

    /// <summary>Nobody was heard speaking. The captions are as they were.</summary>
    NoSpeech,
    Cancelled,
    Failed,

    /// <summary>The proposal is ready to compare. Nothing has been put in the project.</summary>
    ReadyForReview,
}

/// <summary>What came of generating captions.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="Count">How many cues were heard, when it worked.</param>
/// <param name="Message">Why it failed, for the user.</param>
public readonly record struct StudioCaptionGenerationResult(StudioCaptionGenerationOutcome Outcome, int Count = 0, string? Message = null);

// Captions. One cue can be selected for its text to be edited. That is apart from the timeline's
// selection: captions have no lane. Selecting one lets go of a selected zoom, cut, or speed change,
// so that Delete does not take away something that is no longer on show. An index is a cue's place
// in EditingCaptions.Cues, and it lasts for as long as that list does: undo, redo, and an edit
// from elsewhere each make another list, and let go of the selection.
public sealed partial class StudioEditorSession
{
    private int? _selectedCaptionIndex;
    private StudioCaptionCue[]? _selectedCaptionList;
    private readonly IStudioCaptionGenerator? _captionGenerator;
    private CancellationTokenSource? _captionCancellation;
    private Task _captionGeneration = Task.CompletedTask;
    private int _captionGenerationNumber;

    /// <summary>Flush text still in the inspector before checking a job's target on the editor thread.</summary>
    public event Action? CaptionTextCommitRequested;

    /// <summary>Clip captions use recording seconds; finished captions use the project clock.</summary>
    public double CaptionPlayhead => Model?.UsesFinishedCaptions == true ? ProjectPlayhead : Playhead;

    /// <summary>The cue whose text the inspector shows, or null.</summary>
    public int? SelectedCaptionIndex =>
        _selectedCaptionIndex is { } index
        && Model is { } model
        && _selectedCaptionList is { } list
        && ReferenceEquals(model.EditingCaptions.Cues, list)
        && index >= 0
        && index < list.Length
            ? index
            : null;

    public StudioCaptionCue? SelectedCaption => SelectedCaptionIndex is { } index ? _selectedCaptionList![index] : null;

    /// <summary>The captions the video has, in output time, as the files and the drawn captions get them.</summary>
    public StudioResolvedCaption[] GetResolvedCaptions() =>
        Model is { IsPlanOnly: false } model
            ? StudioCaptionResolver.Resolve(model.UsesFinishedCaptions ? model.Manifest : model.Project)
            : [];

    /// <summary>What the checks find in the captions now.</summary>
    public StudioCaptionFinding[] CheckCaptions() =>
        Model is { } model ? StudioCaptionQuality.Check(model.EditingCaptions.Cues, model.CaptionDuration) : [];

    /// <summary>
    /// Selects a cue and moves the playhead to where it starts, or lets go with null. False when
    /// there is no such cue.
    /// </summary>
    public bool SelectCaption(int? index)
    {
        if (Model is not { } model)
        {
            return false;
        }

        var cues = model.EditingCaptions.Cues;
        if (index is not { } place || place < 0 || place >= cues.Length)
        {
            _selectedCaptionIndex = null;
            _selectedCaptionList = null;
            RaiseChanged(StudioEditorChanges.Selection);
            return false;
        }

        _selectedCaptionIndex = place;
        _selectedCaptionList = cues;
        SelectNothing();
        RaiseChanged(StudioEditorChanges.Selection);
        if (model.UsesFinishedCaptions)
        {
            ScrubProject(cues[place].Start);
        }
        else
        {
            Scrub(cues[place].Start);
        }
        return true;
    }

    public void SetCaptionsDrawn(bool isDrawn) => Edit(model => model.SetCaptionsDrawn(isDrawn));

    public void SetCaptionSize(StudioCaptionSize size) => Edit(model => model.SetCaptionSize(size));

    public void SetCaptionPosition(StudioCaptionPosition position) => Edit(model => model.SetCaptionPosition(position));

    public void SetCaptionAppearance(StudioCaptionAppearance appearance) => Edit(model => model.SetCaptionAppearance(appearance));

    /// <summary>Changes what the selected cue says. It stays selected.</summary>
    public void SetSelectedCaptionText(string text)
    {
        if (SelectedCaptionIndex is not { } index)
        {
            return;
        }

        Edit(model =>
        {
            if (model.SetCaptionText(index, text))
            {
                _selectedCaptionList = model.EditingCaptions.Cues;
            }
        });
    }

    /// <summary>Takes the selected cue out.</summary>
    public void RemoveSelectedCaption()
    {
        if (SelectedCaptionIndex is { } index)
        {
            _selectedCaptionIndex = null;
            _selectedCaptionList = null;
            Edit(model => model.RemoveCaption(index));
        }
    }

    /// <summary>Whether the selected cue can be split: at the playhead, or in its middle when the playhead is not inside it.</summary>
    public bool CanSplitSelectedCaption => IsEditable && SelectedCaption is { } cue && StudioCaptionEditing.GetSplitTime(cue, CaptionPlayhead) is not null;

    /// <summary>Whether the selected cue has one after it to be put together with.</summary>
    public bool CanMergeSelectedCaption =>
        IsEditable
        && SelectedCaptionIndex is { } index
        && Model is { } model
        && StudioCaptionEditing.CanMergeWithNext(model.EditingCaptions.Cues, index);

    /// <summary>
    /// Splits the selected cue at the playhead, or in its middle when the playhead is not inside
    /// it, and selects the second part.
    /// </summary>
    /// <returns>False when it could not be split.</returns>
    public bool SplitSelectedCaptionAtPlayhead()
    {
        if (!IsEditable || SelectedCaption is not { } cue || StudioCaptionEditing.GetSplitTime(cue, CaptionPlayhead) is not { } time)
        {
            return false;
        }

        return EditSelectedCaption((model, index) => model.SplitCaption(index, time));
    }

    /// <summary>Puts the selected cue together with the one after it, and selects what they make.</summary>
    /// <returns>False when there is none after it.</returns>
    public bool MergeSelectedCaptionWithNext() => EditSelectedCaption(static (model, index) => model.MergeCaptionWithNext(index));

    /// <summary>
    /// Moves one end to <paramref name="sourceTime"/> on the active caption clock, or as near as it can go.
    /// It stays selected, and the playhead stays where it is.
    /// </summary>
    /// <returns>False when nothing changed.</returns>
    public bool RetimeSelectedCaption(StudioCaptionEdge edge, double sourceTime) =>
        EditSelectedCaption((model, index) => model.RetimeCaption(index, edge, sourceTime));

    // An edit to the selected cue that says where it is afterwards, and keeps it selected there.
    private bool EditSelectedCaption(Func<StudioEditorModel, int, int?> change)
    {
        if (SelectedCaptionIndex is not { } index)
        {
            return false;
        }

        int? moved = null;
        Edit(model =>
        {
            moved = change(model, index);
            if (moved is not null)
            {
                _selectedCaptionIndex = moved;
                _selectedCaptionList = model.EditingCaptions.Cues;
            }
        });
        return moved is not null;
    }

    public bool CanImportCaptions => IsEditable && !IsInGesture && !IsGeneratingCaptions
        && FinishedCaptionDraft is null && Model is { IsPlanOnly: false, ProjectDuration: > 0 };

    private bool CanStartCaptions(StudioCaptionInput input) =>
        CanImportCaptions && (input == StudioCaptionInput.FinishedVideo
            || (input == StudioCaptionInput.SelectedRecording && Model?.UsesFinishedCaptions == false));

    public StudioCaptionImportResult? ImportCaptions(string text, StudioCaptionTiming timing) =>
        ImportCaptions(text, timing, StudioCaptionInput.SelectedRecording);

    /// <summary>Source imports are one edit. Finished subtitles go to review, never into a clip.</summary>
    public StudioCaptionImportResult? ImportCaptions(string text, StudioCaptionTiming timing, StudioCaptionInput input)
    {
        if (!CanStartCaptions(input) || Model is not { } model || _paths is not { } paths)
        {
            return null;
        }

        _captionGenerationNumber++; // Invalidate any earlier file picker still waiting for an answer.
        var target = CaptionTarget.Capture(model, input, paths);
        return ImportCaptions(target, target.Read(text, timing));
    }

    /// <summary>The picker and file read may both outlive the edit that requested them.</summary>
    public async Task<StudioCaptionImportResult?> ImportCaptionFileAsync(
        Func<Task<string?>> chooseFile, StudioCaptionTiming timing, StudioCaptionInput input)
    {
        ArgumentNullException.ThrowIfNull(chooseFile);
        if (!CanStartCaptions(input) || Model is not { } model || _paths is not { } paths)
        {
            return null;
        }

        var target = CaptionTarget.Capture(model, input, paths);
        var generation = ++_captionGenerationNumber;
        if (await chooseFile() is not { } path || _isClosed || generation != _captionGenerationNumber)
        {
            return null;
        }

        var contents = await Task.Run(() => target.Read(StudioCaptionFiles.ReadFile(path), timing), _lifetime.Token);
        if (_isClosed || generation != _captionGenerationNumber || !CanStartCaptions(input)) return null;
        CaptionTextCommitRequested?.Invoke();
        if (generation != _captionGenerationNumber || !CanStartCaptions(input) || !target.IsCurrent(model, paths))
        {
            throw new InvalidOperationException(CaptionTarget.ChangedMessage);
        }

        return ImportCaptions(target, contents);
    }

    private StudioCaptionImportResult ImportCaptions(CaptionTarget target, StudioCaptionFileContents contents)
    {
        if (contents.Cues.Length > 0 && target.IsFinished)
        {
            OpenCaptionReview(target, null, contents.Cues);
            RaiseChanged(StudioEditorChanges.Captions);
        }
        else if (contents.Cues.Length > 0)
        {
            _selectedCaptionIndex = null;
            _selectedCaptionList = null;
            Edit(editing => editing.ReplaceCaptions(contents.Cues));
        }

        return new StudioCaptionImportResult(contents.Cues.Length, contents.SkippedBlocks);
    }

    /// <summary>Makes the safe fixes as one edit, and says how many things changed.</summary>
    public int FixCaptions()
    {
        var applied = 0;
        _selectedCaptionIndex = null;
        _selectedCaptionList = null;
        Edit(model => applied = model.FixCaptions());
        return applied;
    }

    // Source cues survive changes to the cut. A finished proposal is tied to the entire mix.

    /// <summary>True while captions are being generated.</summary>
    public bool IsGeneratingCaptions { get; private set; }

    /// <summary>How far generating captions is. Means nothing unless <see cref="IsGeneratingCaptions"/>.</summary>
    public StudioCaptionProgress CaptionGenerationProgress { get; private set; }

    /// <summary>Whether this session can generate captions now.</summary>
    public bool CanGenerateCaptions => CanImportCaptions && _captionGenerator is not null;

    /// <summary>Whether the model is on this computer. A model that is not is downloaded first.</summary>
    public bool IsCaptionModelInstalled(StudioCaptionModel model) => _captionGenerator?.IsModelInstalled(model) ?? false;

    public Task<StudioCaptionGenerationResult> GenerateCaptionsAsync(StudioCaptionModel model) =>
        GenerateCaptionsAsync(model, StudioCaptionInput.SelectedRecording);

    /// <summary>
    /// Hears a recording (one edit) or the entire cut (a proposal only). The caller has already
    /// asked about any download the model needs.
    /// </summary>
    public Task<StudioCaptionGenerationResult> GenerateCaptionsAsync(StudioCaptionModel model, StudioCaptionInput input)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (_captionGenerator is null || !CanStartCaptions(input) || Model is not { } editor || _paths is not { } paths)
        {
            return Task.FromResult(new StudioCaptionGenerationResult(StudioCaptionGenerationOutcome.NotStarted));
        }

        try
        {
            var target = CaptionTarget.Capture(editor, input, paths);
            var recording = target.ClipId is { } id
                ? StudioTimelineProjection.PathsForClip(editor.Manifest, paths, id)
                : paths;
            var snapshot = target.IsFinished ? Detach(target.Project) : target.Project;
            var task = GenerateCaptionsCoreAsync(_captionGenerator, snapshot, recording, model, target);
            _captionGeneration = task;
            return task;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Task.FromResult(new StudioCaptionGenerationResult(
                StudioCaptionGenerationOutcome.Failed, 0, $"Captions could not be generated: {ex.Message}"));
        }
    }

    /// <summary>
    /// Whether generating was asked to stop and has not yet. Speech recognition stops between
    /// stretches of work, so this can last for seconds, and longer with a large model.
    /// </summary>
    public bool IsStoppingCaptionGeneration { get; private set; }

    /// <summary>Stops generating captions. The captions stay as they were.</summary>
    public void CancelCaptionGeneration()
    {
        if (_captionCancellation is not { } cancellation || IsStoppingCaptionGeneration)
        {
            return;
        }

        IsStoppingCaptionGeneration = true;
        cancellation.Cancel();
        RaiseChanged(StudioEditorChanges.Captions);
    }

    private async Task<StudioCaptionGenerationResult> GenerateCaptionsCoreAsync(
        IStudioCaptionGenerator generator,
        StudioProject project,
        StudioProjectPaths paths,
        StudioCaptionModel model,
        CaptionTarget target)
    {
        using var cancellation = new CancellationTokenSource();
        var generation = ++_captionGenerationNumber;
        _captionCancellation = cancellation;
        IsGeneratingCaptions = true;
        CaptionGenerationProgress = default;
        RaiseChanged(StudioEditorChanges.All);

        StudioGeneratedCaptions? heard = null;
        var result = new StudioCaptionGenerationResult(StudioCaptionGenerationOutcome.Cancelled);
        try
        {
            var progress = new CaptionProgressRelay(this, generation);
            heard = await (target.IsFinished
                ? generator.GenerateFinishedAsync(project, paths, model, progress, cancellation.Token)
                : generator.GenerateAsync(project, paths, model, progress, cancellation.Token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (StudioCaptionException ex)
        {
            result = new StudioCaptionGenerationResult(StudioCaptionGenerationOutcome.Failed, 0, ex.Message);
        }
        catch (Exception ex)
        {
            result = new StudioCaptionGenerationResult(StudioCaptionGenerationOutcome.Failed, 0, $"Captions could not be generated: {ex.Message}");
        }

        await PostAsync(() =>
        {
            if (generation != _captionGenerationNumber || !ReferenceEquals(_captionCancellation, cancellation))
            {
                result = new(StudioCaptionGenerationOutcome.Cancelled);
                return;
            }

            try
            {
                if (!_isClosed && !cancellation.IsCancellationRequested && IsEditable)
                {
                    CaptionTextCommitRequested?.Invoke();
                }

                if (_isClosed || cancellation.IsCancellationRequested)
                {
                    result = new(StudioCaptionGenerationOutcome.Cancelled);
                }
                else if (heard is not null)
                {
                    if (heard.Cues.Length == 0)
                    {
                        result = new(StudioCaptionGenerationOutcome.NoSpeech, 0, StudioGeneratedCaptions.NoSpeechMessage);
                    }
                    else if (!IsEditable || IsInGesture || Model is not { } editor || _paths is null
                        || !target.IsCurrent(editor, _paths))
                    {
                        result = new(StudioCaptionGenerationOutcome.Failed, 0, CaptionTarget.ChangedMessage);
                    }
                    else if (target.IsFinished)
                    {
                        OpenCaptionReview(target, heard.Language, heard.Cues);
                        result = new(StudioCaptionGenerationOutcome.ReadyForReview, heard.Cues.Length);
                    }
                    else
                    {
                        _selectedCaptionIndex = null;
                        _selectedCaptionList = null;
                        Edit(editing => editing.SetGeneratedCaptions(heard.Language, heard.Cues));
                        result = new(StudioCaptionGenerationOutcome.Generated, heard.Cues.Length);
                    }
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result = new(StudioCaptionGenerationOutcome.Failed, 0, $"Captions could not be generated: {ex.Message}");
            }
            finally
            {
                _captionCancellation = null;
                IsGeneratingCaptions = false;
                IsStoppingCaptionGeneration = false;
                if (!_isClosed) RaiseChanged(StudioEditorChanges.All);
            }
        }).ConfigureAwait(false);
        return result;
    }

    private void ApplyCaptionProgress(int generation, StudioCaptionProgress progress)
    {
        if (generation == _captionGenerationNumber && IsGeneratingCaptions && !_isClosed)
        {
            CaptionGenerationProgress = progress;
            RaiseChanged(StudioEditorChanges.Captions);
        }
    }

    // Progress comes from the work's own thread and is put on the session's, with no more than
    // one report waiting: a model's download says a lot more than a screen can show.
    private sealed class CaptionProgressRelay(StudioEditorSession session, int generation) : IProgress<StudioCaptionProgress>
    {
        private readonly object _gate = new();
        private StudioCaptionProgress _latest;
        private bool _isPosted;

        public void Report(StudioCaptionProgress value)
        {
            lock (_gate)
            {
                _latest = value;
                if (_isPosted)
                {
                    return;
                }

                _isPosted = true;
            }

            session._post(() =>
            {
                StudioCaptionProgress latest;
                lock (_gate)
                {
                    _isPosted = false;
                    latest = _latest;
                }

                session.ApplyCaptionProgress(generation, latest);
            });
        }
    }
}
