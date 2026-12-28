using TinyClips.Core.Capture;
using TinyClips.Core.Studio.Preview;

namespace TinyClips.Core.Studio.Editing;

public sealed partial class StudioEditorSession
{
    private bool _voiceCleanupPreviewPending;
    private bool _audioClipGainGestureChanged;
    private StudioTimelinePreview? _narrationPreview;
    private Task _audioTask = Task.CompletedTask;
    private readonly List<(string Key, StudioSourceAudioPeaks Peaks)> _sourcePeaksCache = [];
    private readonly List<Task> _sourcePeaksTasks = [];

    public Task<StudioSourceAudioPeaks> ReadOriginalAudioPeaksAsync(CancellationToken cancellationToken)
    {
        _sourcePeaksTasks.RemoveAll(task => task.IsCompleted);
        var task = ReadOriginalAudioPeaksCoreAsync(cancellationToken);
        _sourcePeaksTasks.Add(task);
        return task;
    }

    private async Task<StudioSourceAudioPeaks> ReadOriginalAudioPeaksCoreAsync(CancellationToken cancellationToken)
    {
        var project = Project ?? throw new InvalidOperationException("The project is not open.");
        var paths = _paths ?? throw new InvalidOperationException("The project is not open.");
        var path = SelectedClipId is { } id
            ? StudioTimelineProjection.PathsForClip(Model!.Manifest, paths, id).ScreenPath
            : paths.ScreenPath;
        var duration = project.Sources.Screen.Duration;
        var info = new FileInfo(path);
        var key = $"{path}:{duration}:{info.Length}:{info.LastWriteTimeUtc.Ticks}";
        if (_sourcePeaksCache.FirstOrDefault(entry => entry.Key == key).Peaks is { } cached) return cached;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        var peaks = await Task.Run(() => StudioSourceAudioPeaks.Read(path, duration, linked.Token), linked.Token);
        linked.Token.ThrowIfCancellationRequested();
        if (_sourcePeaksCache.Count >= 4) _sourcePeaksCache.RemoveAt(0);
        _sourcePeaksCache.Add((key, peaks));
        return peaks;
    }

    public bool CanAddNarration => CanAddClips && _preview is not null && ProjectPlayhead < ProjectDuration;
    /// <summary>Music goes after the music already there, so the playhead need not be before the end.</summary>
    public bool CanAddMusic => CanAddClips && _preview is not null && ProjectDuration > 0;
    public event Action<int>? NarrationCountingDown;

    /// <summary>
    /// Adds a music file after the last music, or plays it in place of <paramref name="replaceId"/>'s
    /// file, as one undoable edit. False if the picker was dismissed.
    /// </summary>
    public Task<bool> PickAndImportMusicAsync(Func<Task<string?>> chooseFile, string? replaceId, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(chooseFile);
        var task = AddMusicAsync(chooseFile, replaceId, token);
        _audioTask = task;
        return task;
    }

    private async Task<bool> AddMusicAsync(Func<Task<string?>> chooseFile, string? replaceId, CancellationToken cancel)
    {
        if (!CanAddMusic || _timelineStore is not StudioProjectStore store)
            throw new InvalidOperationException("Add music to a playable video.");
        var change = BeginTimelineChange();
        using var lease = change.Lease ?? throw new InvalidOperationException(change.Message);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancel);
        var token = lifetime.Token;
        var playhead = ProjectPlayhead;
        var path = await chooseFile();
        if (path is null) return false;
        token.ThrowIfCancellationRequested();
        using var prepared = await store.StageMusicAsync(lease.BaseProject, path, Path.GetFileNameWithoutExtension(path), playhead, replaceId, token);
        var outcome = CommitTimelineChange(lease, prepared.ProposedProject, proposal => prepared.Commit(proposal, token));
        if (!outcome.Succeeded) throw new InvalidOperationException(outcome.Message);
        return true;
    }

    public void EditMusicFades(string id, double? fadeIn = null, double? fadeOut = null) =>
        Edit(model => model.AdoptManifest(StudioTimelineSound.EditMusic(model.Manifest, id, fadeIn, fadeOut)), false);

    public Task<float[]> ReadNarrationPeaksAsync(StudioNarrationSource source)
    {
        var directory = _paths?.ProjectDirectory ?? throw new InvalidOperationException("The project is not open.");
        var token = _lifetime.Token;
        return Task.Run(() => StudioNarrationMedia.ReadPeaks(source, directory, token), token);
    }

    public void EditNarration(string id, bool? muted = null, double? volume = null, double? projectStart = null,
        double? sourceStart = null, double? sourceEnd = null, bool remove = false) =>
        Edit(model => model.AdoptManifest(StudioTimelineSound.Edit(model.Manifest, id, muted, volume,
            projectStart: projectStart, sourceStart: sourceStart, sourceEnd: sourceEnd, remove: remove)), false);

    public void SetAudioClipGain(string id, double volume)
    {
        if (!IsEditable || Model is not { } model) return;
        if (!model.IsGroupingEdits)
        {
            EditNarration(id, volume: volume);
            return;
        }
        if (!model.ApplyAudioClipGainSample(id, volume)) return;
        _audioClipGainGestureChanged = true;
        PublishGestureSample(StudioEditorChanges.AudioClipGain);
    }

    public void SetVoiceCleanup(bool system, string? narrationId, StudioVoiceCleanup settings)
    {
        if (!IsEditable || Model is not { } model) return;
        if (!model.IsGroupingEdits)
        {
            Edit(edit => edit.SetVoiceCleanup(system, narrationId, settings));
            return;
        }
        if (!model.SetVoiceCleanup(system, narrationId, settings)) return;
        if (!_geometryDragChanged)
        {
            CancelScheduledSave();
            _geometryDragChanged = true;
        }
        _hasUnsavedEdits = true;
        _voiceCleanupPreviewPending = true;
        // Audio pulls the latest settings as it fills each PCM block.
        if (_preview is IStudioTimelineAudioSettings timeline) timeline.UpdateAudioSettings(model.Manifest);
        if (_preview is StudioPreviewEngine single) single.UpdateVoiceCleanup(model.Manifest);
        RaiseChanged(StudioEditorChanges.VoiceCleanup);
    }

    public Task SetSilencesAsync(StudioTimeRange[] ranges)
    {
        if (SelectedClipId is { } id)
        {
            Edit(model => model.AdoptManifest(StudioTimelineSound.Edit(model.Manifest, id, silences: ranges)), false);
            return Task.CompletedTask;
        }
        return _audioTask = UpgradeForSilenceAsync(ranges);
    }

    private async Task UpgradeForSilenceAsync(StudioTimeRange[] ranges)
    {
        var store = _timelineStore ?? throw new InvalidOperationException("This project cannot be upgraded.");
        var change = BeginTimelineChange();
        using var lease = change.Lease ?? throw new InvalidOperationException(change.Message);
        var token = _lifetime.Token;
        using var edit = await store.StageTimelineAsync(lease.BaseProject, [], token);
        var basis = edit.BaseProject;
        var result = StudioTimelineSound.Edit(basis, basis.Timeline!.Clips[0].Id, silences: ranges);
        var outcome = CommitTimelineChange(lease, result, proposal => edit.Commit(proposal, token));
        if (!outcome.Succeeded) throw new InvalidOperationException(outcome.Message);
    }

    public Task ImportNarrationAsync(string path, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return PickAndImportNarrationAsync(() => Task.FromResult<string?>(path), token);
    }

    /// <summary>Holds the paused playhead while the user chooses a file. False if the picker was dismissed.</summary>
    public Task<bool> PickAndImportNarrationAsync(Func<Task<string?>> chooseFile, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(chooseFile);
        var task = AddNarrationAsync(chooseFile, null, null, CancellationToken.None, token);
        _audioTask = task;
        return task;
    }

    public Task RecordNarrationAsync(string microphoneId, Action<StudioNarrationLevel> progress,
        Func<Task<bool>> requestPermission, CancellationToken stop, CancellationToken cancel) =>
        _audioTask = AddNarrationAsync(null, microphoneId, progress, stop, cancel, requestPermission);

    private async Task<bool> AddNarrationAsync(Func<Task<string?>>? chooseFile, string? microphoneId, Action<StudioNarrationLevel>? progress,
        CancellationToken stop, CancellationToken cancel, Func<Task<bool>>? requestPermission = null)
    {
        if (!CanAddNarration || _timelineStore is not StudioProjectStore store)
            throw new InvalidOperationException("Move the playhead before the end of a playable video.");
        var change = BeginTimelineChange();
        using var lease = change.Lease ?? throw new InvalidOperationException(change.Message);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancel);
        var token = lifetime.Token;
        var start = ProjectPlayhead;
        DirectoryInfo? temporary = null;
        try
        {
            string path, name;
            if (chooseFile is not null)
            {
                var picked = await chooseFile();
                if (picked is null) return false;
                path = picked;
                name = Path.GetFileNameWithoutExtension(path);
            }
            else
            {
                if (!await requestPermission!())
                    throw new UnauthorizedAccessException("Allow microphone access in Windows privacy settings, then try again.");
                token.ThrowIfCancellationRequested();
                temporary = Directory.CreateTempSubdirectory("tinyclips-voice-");
                path = Path.Combine(temporary.FullName, "take.wav");
                name = $"Narration {(lease.BaseProject.Timeline?.AudioSources?.Length ?? 0) + 1}";
                await CaptureNarrationAsync(lease.BaseProject, path, start, microphoneId!, progress!, stop, token);
            }
            token.ThrowIfCancellationRequested();
            using var prepared = await store.StageNarrationAsync(lease.BaseProject, path, name, start, token);
            var outcome = CommitTimelineChange(lease, prepared.ProposedProject, proposal => prepared.Commit(proposal, token));
            if (!outcome.Succeeded) throw new InvalidOperationException(outcome.Message);
            ScrubProject(start);
            return true;
        }
        finally
        {
            if (temporary is not null)
            {
                File.Delete(Path.Combine(temporary.FullName, "take.wav"));
                temporary.Delete();
            }
        }
    }

    private async Task CaptureNarrationAsync(StudioProject project, string path, double start, string deviceId,
        Action<StudioNarrationLevel> progress, CancellationToken stop, CancellationToken token)
    {
        var duration = ProjectDuration - start;
        var selected = SelectedClipId;
        var original = Playhead;
        var limit = _settings.MicrophoneLimiterEnabled;
        // A v1 preview uses source time. Play the actual edited picture on a silent project clock
        // for all versions without upgrading the document or changing its saved mutes.
        await using var preview = await StudioTimelinePreview.OpenAsync(project, _paths!, new() { ForceMuted = true }, token, initialPosition: start);
        token.ThrowIfCancellationRequested();
        string? failure = null;
        preview.Failed += (_, e) => Volatile.Write(ref failure, e.Message);
        _narrationPreview = preview;
        RaiseChanged(StudioEditorChanges.Preview);
        try
        {
            await Task.Run(async () =>
            {
                using var mic = new AudioCaptureService(false, true, deviceId, limit);
                await StudioNarrationRecorder.WriteAsync(mic, path, duration,
                    seconds => PostAsync(() =>
                    {
                        token.ThrowIfCancellationRequested();
                        if (Volatile.Read(ref failure) is { } message) throw new IOException(message);
                        NarrationCountingDown?.Invoke(seconds);
                    }).WaitAsync(token),
                    clock => preview.PlayForNarration(start, clock),
                    level =>
                    {
                        if (Volatile.Read(ref failure) is { } message) throw new IOException(message);
                        _post(() =>
                        {
                            if (_isClosed || _narrationPreview != preview || Model is not { } model) return;
                            if (model.IsTimeline) ShowProjectPosition(model, start + level.Seconds, null);
                            else Playhead = model.GetSourceTime(start + level.Seconds);
                            progress(level);
                            RaiseChanged(StudioEditorChanges.Playback);
                        });
                    }, stop, token).ConfigureAwait(false);
            }, token);
            if (Volatile.Read(ref failure) is { } message) throw new IOException(message);
        }
        finally
        {
            preview.Pause();
            _narrationPreview = null;
            if (!_isClosed)
            {
                if (selected is not null) FollowClip(selected);
                Seek(original);
                RaiseChanged(StudioEditorChanges.Preview | StudioEditorChanges.Playback);
            }
        }
    }
}
