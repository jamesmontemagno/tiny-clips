using TinyClips.Core.Services;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using TinyClips.Core.Studio.Rendering;

namespace TinyClips.App.ViewModels.Studio;

public sealed partial class StudioViewModel
{
    internal IAudioDeviceService? Microphones { get; set; }
    internal Func<StudioViewModel, AudioInputDevice, CancellationToken, Task>? RecordNarration { get; set; }
    internal event Action<AudioInputDevice?>? AddNarrationRequested;
    internal void RequestNarration(AudioInputDevice? device) => AddNarrationRequested?.Invoke(device);
    internal string MicrophoneId => _settings.SelectedMicrophoneId;

    private CancellationTokenSource? _audioCancel;
    private CancellationTokenSource? _audioStop;
    private CancellationTokenSource? _audioTakeCancel;
    private bool _retryNarration;
    private string? _voiceId;
    private string? _silenceClipId;
    private int? _silenceIndex;
    public bool CanAddNarration => _session.CanAddNarration && !IsAddingClips && !IsAddingNarration;
    public bool CanAddMusic => _session.CanAddMusic && !IsAddingClips && !IsAddingNarration;
    public bool CanAddSilence => IsEditable && (IsTimeline || CanAddClips) && !IsPlanOnly && Playhead < SourceDuration;
    public bool IsAddingNarration => _audioCancel is not null;
    /// <summary>A chosen narration or music file is being copied in. Its progress shows in the Audio panel.</summary>
    public bool IsImportingAudio { get; private set; }
    /// <summary>The floating card is for microphone takes, which need Stop, Retry and a level.</summary>
    public bool ShowsNarrationStatus => IsAddingNarration && !IsImportingAudio && NarrationStatus.Length > 0;
    public bool IsRecordingNarration { get; private set; }
    public string NarrationStatus { get; private set; } = string.Empty;
    public string NarrationElapsed { get; private set; } = string.Empty;
    public double NarrationLevel { get; private set; }
    public bool IsSilenceLaneShown => IsLaneShown(StudioTimelineLane.Silence);
    /// <summary>Every narration and music clip, in the order they were added.</summary>
    public StudioAudioClip[] AudioClips => _session.Model?.Manifest.Timeline?.AudioClips ?? [];
    public StudioAudioClip[] Narrations => AudioClips.Where(clip => clip.Music is null).ToArray();
    public StudioAudioClip[] MusicClips => AudioClips.Where(clip => clip.Music is not null).ToArray();
    public StudioTimeRange[] Silences => Project?.Audio.Silences ?? [];
    public StudioAudioClip? SelectedAudioClip => AudioClips.FirstOrDefault(clip => clip.Id == _voiceId);
    public StudioAudioClip? SelectedNarration => SelectedAudioClip is { Music: null } clip ? clip : null;
    public StudioAudioClip? SelectedMusic => SelectedAudioClip is { Music: not null } clip ? clip : null;
    public int? SelectedSilenceIndex => _silenceClipId == SelectedClipId && _silenceIndex < Silences.Length ? _silenceIndex : null;
    public bool HasSelectedSound => InspectorPanel == StudioInspectorPanel.Audio && (SelectedAudioClip != null || SelectedSilenceIndex.HasValue);
    internal StudioNarrationSource SourceOf(StudioAudioClip clip) => _session.Model!.Manifest.Timeline!.AudioSources!.First(s => s.Id == clip.SourceId);
    internal static string NarrationTitle(StudioAudioClip clip) =>
        string.IsNullOrEmpty(clip.Name)
            ? clip.Music is null ? AppText.Get("InspectorAudioClipHeading.Text") : AppText.Get("StudioSpeechMusic")
            : clip.Name;

    internal void SelectSound(string? voiceId = null, int? silence = null)
    {
        _session.SelectNothing();
        ShowInspectorPanel(StudioInspectorPanel.Audio);
        SetSoundSelection(voiceId, silence);
    }

    private void SetSoundSelection(string? voiceId, int? silence)
    {
        _silenceClipId = silence.HasValue ? SelectedClipId : null;
        _silenceIndex = silence;
        _voiceId = voiceId;
        OnPropertyChanged(string.Empty);
        OnPropertyChanged(nameof(HasSelectedSound));
    }

    public bool NarrationMuted
    {
        get => SelectedAudioClip?.Muted == true;
        set { if (SelectedAudioClip is { } clip && value != clip.Muted) EditVoice(clip.Id, muted: value); }
    }

    public double NarrationVolume
    {
        get => SelectedAudioClip?.Volume ?? 1;
        set
        {
            if (!IsEditable || SelectedAudioClip is not { } clip || !IsRequest(value, clip.Volume)) return;
            try { _session.SetAudioClipGain(clip.Id, value); }
            catch (StudioProjectInvalidException ex) { ShowError(ex.Message); RaiseAudioClipGainChanges(); }
        }
    }

    public string NarrationVolumeText => StudioEditorText.GetPercentText(NarrationVolume);

    private void RaiseAudioClipGainChanges()
    {
        OnPropertyChanged(nameof(NarrationVolume));
        OnPropertyChanged(nameof(NarrationVolumeText));
    }

    internal event Action<string?>? AddMusicRequested;

    /// <summary>Asks the window for a music file to add, or to play in place of the selected music's file.</summary>
    public void RequestMusic() => AddMusicRequested?.Invoke(null);
    public void RequestReplaceMusic() { if (SelectedMusic is { } clip) AddMusicRequested?.Invoke(clip.Id); }

    internal async Task AddMusicAsync(Func<Task<string?>> chooseFile, string? replaceId, CancellationToken token)
    {
        if (!CanAddMusic) { ShowError(AppText.Get("SoundVMVideoRequired")); return; }
        Pause();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            var path = await chooseFile();
            if (path is null || _session.IsClosed) return;
            cancel.Token.ThrowIfCancellationRequested();
            if (!CanAddMusic) { ShowError(AppText.Get("SoundVMEditorBusy")); return; }
            CommitCaptionText();
            _audioCancel = cancel;
            ShowAudioImportStatus(replaceId is null ? AppText.Get("SoundVMAddingMusic") : AppText.Get("SoundVMReplacingMusic"));
            var before = AudioClips.Select(clip => clip.Id).ToHashSet(StringComparer.Ordinal);
            await _session.ImportMusicAsync(path, replaceId, cancel.Token);
            if (_session.IsClosed) return;
            var clip = replaceId is null ? AudioClips.LastOrDefault(item => !before.Contains(item.Id)) : AudioClips.FirstOrDefault(item => item.Id == replaceId);
            if (clip is null) return;
            SelectSound(voiceId: clip.Id);
            Announce(replaceId is null
                ? AppText.Format("SoundVMMusicAdded", StudioEditorModel.FormatTime(clip.ProjectStart))
                : AppText.Get("SoundVMMusicReplaced"),
                "StudioAudio", StudioAnnouncementKind.Information);
        }
        catch (OperationCanceledException ex) when (cancel.IsCancellationRequested || ex.CancellationToken.IsCancellationRequested || _session.IsClosed) { }
        catch (Exception ex) when (IsAudioError(ex)) { ShowError(AppText.Format("SoundVMMusicFailed", ex.Message)); }
        finally
        {
            if (_audioCancel == cancel)
            {
                _audioCancel = null;
                IsImportingAudio = false;
                OnPropertyChanged(string.Empty);
            }
        }
    }

    private async Task<string?> PickAudioWithStatusAsync(Func<Task<string?>> chooseFile, string status, CancellationToken token)
    {
        var path = await chooseFile();
        token.ThrowIfCancellationRequested();
        if (path is not null) ShowAudioImportStatus(status);
        return path;
    }

    private void ShowAudioImportStatus(string status)
    {
        NarrationStatus = status;
        IsImportingAudio = true;
        OnPropertyChanged(nameof(NarrationStatus));
        OnPropertyChanged(nameof(IsImportingAudio));
        OnPropertyChanged(nameof(ShowsNarrationStatus));
    }

    internal void EditMusicFades(string id, double? fadeIn = null, double? fadeOut = null)
    {
        if (!IsEditable) return;
        if (fadeIn is { } a && !double.IsFinite(a) || fadeOut is { } b && !double.IsFinite(b))
        {
            ShowError(AppText.Get("SoundVMFadeSeconds"));
            OnPropertyChanged(string.Empty);
            return;
        }
        try { _session.EditMusicFades(id, fadeIn, fadeOut); }
        catch (StudioProjectInvalidException ex) { ShowError(ex.Message); OnPropertyChanged(string.Empty); }
    }

    private static readonly StudioVoiceCleanup DefaultCleanup = new();
    private string?[]? CleanupTracks
    {
        get
        {
            if (Project is not { } project || OriginalAudioPeaks is { TrackCount: 0 }) return [];
            var labels = StudioSound.RegisteredTrackLabels(project.Sources.Screen);
            return OriginalAudioPeaks is { } peaks && labels?.Length != peaks.TrackCount ? null : labels;
        }
    }
    public bool ShowVoiceCleanup => SelectedMusic is null && (SelectedNarration is not null || CleanupTracks?.Contains("microphone") == true);
    public bool ShowComputerCleanup => SelectedAudioClip is null && (CleanupTracks?.Any(track => track != "microphone") ?? true);
    public bool IsCleanupEnabled => IsEditable && !(SelectedNarration?.Muted ?? IsMuted);
    public string VoiceCleanupLabel => SelectedNarration is null ? AppText.Get("DeviceSetupMicrophone.Text") : AppText.Get("InspectorAudioClipHeading.Text");
    public string ComputerCleanupLabel => CleanupTracks?.Contains("system") == true ? AppText.Get("SoundVMCleanComputer") : AppText.Get("SoundVMCleanRecording");
    public bool ShowMixedCleanupNote => CleanupTracks?.Any(track => track is not ("microphone" or "system")) ?? true;
    public bool ShowCleanup => ShowVoiceCleanup || ShowComputerCleanup;
    public string VoiceNoiseName => SelectedNarration is null ? AppText.Get("SoundVMMicNoise") : AppText.Get("SoundVMNarrationNoise");
    public string VoiceLevelName => SelectedNarration is null ? AppText.Get("SoundVMMicLevel") : AppText.Get("SoundVMNarrationLevel");

    private StudioVoiceCleanup VoiceCleanup(bool system) =>
        (system ? Project?.Audio.Cleanup?.System
            : SelectedNarration is { } narration ? narration.Cleanup : Project?.Audio.Cleanup?.Microphone) ?? DefaultCleanup;

    public bool VoiceReduceNoise { get => VoiceCleanup(false).ReduceNoise; set => EditCleanup(false, current => current with { ReduceNoise = value }); }
    public bool VoiceLevel { get => VoiceCleanup(false).LevelVoice; set => EditCleanup(false, current => current with { LevelVoice = value }); }
    public double VoiceNoiseStrength { get => VoiceCleanup(false).NoiseStrength; set => EditCleanup(false, current => current with { NoiseStrength = value }); }
    public double VoiceLevelStrength { get => VoiceCleanup(false).LevelStrength; set => EditCleanup(false, current => current with { LevelStrength = value }); }
    public string VoiceNoiseStrengthText => StudioEditorText.GetPercentText(VoiceNoiseStrength);
    public string VoiceLevelStrengthText => StudioEditorText.GetPercentText(VoiceLevelStrength);
    public bool ComputerReduceNoise { get => VoiceCleanup(true).ReduceNoise; set => EditCleanup(true, current => current with { ReduceNoise = value }); }
    public bool ComputerLevel { get => VoiceCleanup(true).LevelVoice; set => EditCleanup(true, current => current with { LevelVoice = value }); }
    public double ComputerNoiseStrength { get => VoiceCleanup(true).NoiseStrength; set => EditCleanup(true, current => current with { NoiseStrength = value }); }
    public double ComputerLevelStrength { get => VoiceCleanup(true).LevelStrength; set => EditCleanup(true, current => current with { LevelStrength = value }); }
    public string ComputerNoiseStrengthText => StudioEditorText.GetPercentText(ComputerNoiseStrength);
    public string ComputerLevelStrengthText => StudioEditorText.GetPercentText(ComputerLevelStrength);

    private void EditCleanup(bool system, Func<StudioVoiceCleanup, StudioVoiceCleanup> edit)
    {
        if (!IsCleanupEnabled || !(system ? ShowComputerCleanup : ShowVoiceCleanup)) return;
        var current = VoiceCleanup(system);
        var next = edit(current);
        if (next == current) return;
        try { _session.SetVoiceCleanup(system, SelectedNarration?.Id, next); }
        catch (StudioProjectInvalidException ex) { ShowError(ex.Message); }
    }

    private void RaiseVoiceCleanupChanges()
    {
        OnPropertyChanged(nameof(VoiceNoiseStrength));
        OnPropertyChanged(nameof(VoiceLevelStrength));
        OnPropertyChanged(nameof(VoiceNoiseStrengthText));
        OnPropertyChanged(nameof(VoiceLevelStrengthText));
        OnPropertyChanged(nameof(ComputerNoiseStrength));
        OnPropertyChanged(nameof(ComputerLevelStrength));
        OnPropertyChanged(nameof(ComputerNoiseStrengthText));
        OnPropertyChanged(nameof(ComputerLevelStrengthText));
    }

    internal void EditVoice(string id, bool? muted = null, double? start = null,
        double? audioIn = null, double? audioOut = null, bool remove = false)
    {
        if (!IsEditable) return;
        try
        {
            var music = AudioClips.Any(clip => clip.Id == id && clip.Music is not null);
            _session.EditNarration(id, muted, projectStart: start, sourceStart: audioIn, sourceEnd: audioOut, remove: remove);
            if (remove)
            {
                SelectSound();
                Announce(music ? AppText.Get("SoundVMMusicRemoved") : AppText.Get("SoundVMNarrationRemoved"), "StudioAudio", StudioAnnouncementKind.Information);
            }
        }
        catch (StudioProjectInvalidException ex) { ShowError(ex.Message); OnPropertyChanged(string.Empty); }
    }

    public void AddSilence()
    {
        if (!CanAddSilence) return;
        Pause();
        _ = SetSilencesAsync([.. Silences, StudioTimelineSound.SilenceAt(Playhead, SourceDuration)], Silences.Length);
    }

    internal void EditSilence(int index, StudioLaneBlockPart part, double time)
    {
        if (!IsEditable || index < 0 || index >= Silences.Length) return;
        if (!double.IsFinite(time))
        {
            ShowError(AppText.Get("SoundVMSilenceSeconds"));
            return;
        }
        var old = Silences[index];
        var (start, end) = StudioTimelineSound.SilenceTiming(old, part, time, SourceDuration);
        if (old.Start == start && old.End == end) return;
        var ranges = Silences.ToArray();
        ranges[index] = old with { Start = start, End = end };
        _ = SetSilencesAsync(ranges, index);
    }

    internal void RemoveSilence(int index)
    {
        if (IsEditable && index >= 0 && index < Silences.Length)
            _ = SetSilencesAsync([.. Silences.Where((_, i) => i != index)], null);
    }

    public void RemoveSelectedSound()
    {
        if (SelectedAudioClip is { } voice) EditVoice(voice.Id, remove: true);
        else if (SelectedSilenceIndex is { } index) RemoveSilence(index);
    }

    private async Task SetSilencesAsync(StudioTimeRange[] ranges, int? index)
    {
        CommitCaptionText();
        try
        {
            await _session.SetSilencesAsync(ranges);
            if (!_session.IsClosed && !IsInGesture) SelectSound(silence: index);
        }
        catch (OperationCanceledException) when (_session.IsClosed) { }
        catch (Exception ex) when (IsAudioError(ex)) { ShowError(ex.Message); OnPropertyChanged(string.Empty); }
    }

    internal async Task AddNarrationAsync(Func<Task<string?>>? chooseFile, AudioInputDevice? device, CancellationToken token)
    {
        if (!CanAddNarration) { ShowError(AppText.Get("SoundVMMovePlayhead")); return; }
        CommitCaptionText();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        _audioCancel = cancel;
        NarrationStatus = device is null ? string.Empty : AppText.Get("SoundVMPreparingMic");
        OnPropertyChanged(string.Empty);
        try
        {
            if (device is null)
            {
                if (!await _session.PickAndImportNarrationAsync(
                    () => PickAudioWithStatusAsync(chooseFile!, AppText.Get("SoundVMImportingNarration"), cancel.Token), cancel.Token)) return;
            }
            else if (RecordNarration is { } record)
            {
                _session.NarrationCountingDown += ShowCountdown;
                try
                {
                    do
                    {
                        cancel.Token.ThrowIfCancellationRequested();
                        using var take = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);
                        using var stop = new CancellationTokenSource();
                        _audioTakeCancel = take;
                        _audioStop = stop;
                        _retryNarration = false;
                        NarrationLevel = 0;
                        NarrationElapsed = string.Empty;
                        try { await record(this, device, take.Token); }
                        catch (OperationCanceledException) when (_retryNarration && !cancel.IsCancellationRequested && !_session.IsClosed) { }
                        finally { _audioTakeCancel = _audioStop = null; }
                    } while (_retryNarration);
                }
                finally { _session.NarrationCountingDown -= ShowCountdown; }
            }
            else throw new InvalidOperationException(AppText.Get("SoundVMMicUnavailable"));
            if (!_session.IsClosed)
            {
                SelectSound(voiceId: Narrations[^1].Id);
                Announce(AppText.Get("SoundVMNarrationAdded"), "StudioAudio", StudioAnnouncementKind.Information);
            }
        }
        catch (OperationCanceledException ex) when (cancel.IsCancellationRequested || ex.CancellationToken.IsCancellationRequested || _session.IsClosed)
        {
            if (!_session.IsClosed) Announce(AppText.Get("SoundVMNarrationCanceled"), "StudioAudio", StudioAnnouncementKind.Information);
        }
        catch (Exception ex) when (IsAudioError(ex)) { ShowError(AppText.Format("SoundVMNarrationFailed", ex.Message)); }
        finally
        {
            _audioCancel = _audioStop = _audioTakeCancel = null;
            _retryNarration = false;
            IsRecordingNarration = false;
            IsImportingAudio = false;
            OnPropertyChanged(string.Empty);
        }
    }

    private void ShowCountdown(int seconds)
    {
        IsRecordingNarration = false;
        NarrationStatus = AppText.Format("SoundVMRecordingStarts", seconds);
        OnPropertyChanged(nameof(IsRecordingNarration));
        OnPropertyChanged(nameof(NarrationLevel));
        OnPropertyChanged(nameof(NarrationElapsed));
        OnPropertyChanged(nameof(NarrationStatus));
        Announce(NarrationStatus, "StudioAudio", StudioAnnouncementKind.Information);
    }

    internal Task RecordNarrationAsync(AudioInputDevice input, Func<Task<bool>> permission, CancellationToken cancel) =>
        _session.RecordNarrationAsync(input.Id, level => ReportNarrationProgress(input, level, cancel),
            permission, _audioStop!.Token, cancel);

    internal void ReportNarrationProgress(AudioInputDevice input, StudioNarrationLevel level, CancellationToken cancel)
    {
        if (cancel.IsCancellationRequested || _audioStop?.IsCancellationRequested != false) return;
        NarrationElapsed = StudioEditorModel.FormatTime(level.Seconds);
        NarrationLevel = level.Peak;
        OnPropertyChanged(nameof(NarrationElapsed));
        OnPropertyChanged(nameof(NarrationLevel));
        if (!IsRecordingNarration)
        {
            IsRecordingNarration = true;
            NarrationStatus = AppText.Format("SoundVMRecordingNarration", input.Name);
            OnPropertyChanged(nameof(NarrationStatus));
            OnPropertyChanged(nameof(IsRecordingNarration));
            Announce(AppText.Get("SoundVMRecordingHelp"), "StudioAudio", StudioAnnouncementKind.Information);
        }
    }

    public void StopNarration()
    {
        if (!IsRecordingNarration) return;
        _audioStop?.Cancel();
        IsRecordingNarration = false;
        NarrationStatus = AppText.Get("SoundVMSavingNarration");
        OnPropertyChanged(nameof(NarrationStatus));
        OnPropertyChanged(nameof(IsRecordingNarration));
    }

    public void CancelNarration() => _audioCancel?.Cancel();

    public void RetryNarration()
    {
        if (!IsRecordingNarration || _audioTakeCancel is null) return;
        _retryNarration = true;
        IsRecordingNarration = false;
        NarrationStatus = AppText.Get("SoundVMRestartingNarration");
        OnPropertyChanged(nameof(IsRecordingNarration));
        OnPropertyChanged(nameof(NarrationStatus));
        _audioTakeCancel.Cancel();
    }

    private static bool IsAudioError(Exception ex) => ex is StudioProjectInvalidException or StudioProjectFolderException
        or StudioExportException or IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException
        or NotSupportedException or InvalidOperationException or System.Runtime.InteropServices.COMException or SharpGen.Runtime.SharpGenException;

    private StudioAudioClip[]? _packed;
    private double _packedDuration;
    private bool _narrationLayoutHeld;
    private List<List<StudioAudioClip>> _rows = [];

    // Keep a dragged item on the same lane until the pointer releases it.
    // Narration rows come first, then music rows from MusicRowStart, so neither kind shares a lane.
    internal IReadOnlyList<List<StudioAudioClip>> NarrationRows
    {
        get
        {
            var clips = AudioClips;
            var duration = ProjectDuration;
            if (_packed == clips && _packedDuration == duration && (!_narrationLayoutHeld || IsInGesture)) return _rows;
            _narrationLayoutHeld = IsInGesture && _packed is not null && _packedDuration == duration && _packed.Length == clips.Length;
            _packed = clips;
            _packedDuration = duration;
            if (_narrationLayoutHeld)
            {
                var byId = clips.ToDictionary(clip => clip.Id);
                _rows = _rows.Select(row => row.Select(clip => byId[clip.Id]).ToList()).ToList();
                return _rows;
            }
            List<List<StudioAudioClip>> Pack(IEnumerable<StudioAudioClip> items)
            {
                const double adjacencyTolerance = 1e-9;
                var rows = new List<List<StudioAudioClip>>();
                foreach (var clip in items.Where(clip => clip.ProjectStart < duration).OrderBy(clip => clip.ProjectStart))
                {
                    var row = rows.FirstOrDefault(row => row[^1].ProjectEnd - clip.ProjectStart <= adjacencyTolerance);
                    if (row is null) rows.Add([clip]);
                    else row.Add(clip);
                }
                return rows;
            }
            _rows = Pack(clips.Where(clip => clip.Music is null));
            _musicRowStart = _rows.Count;
            _rows.AddRange(Pack(clips.Where(clip => clip.Music is not null)));
            return _rows;
        }
    }

    private int _musicRowStart;

    /// <summary>The first of <see cref="NarrationRows"/> that holds music.</summary>
    internal int MusicRowStart
    {
        get
        {
            _ = NarrationRows;
            return _musicRowStart;
        }
    }

    internal Dictionary<string, float[]> NarrationPeaks { get; } = [];
    internal StudioSourceAudioPeaks? OriginalAudioPeaks { get; private set; }
    private string? _originalAudioKey;
    private CancellationTokenSource? _originalAudioCancel;

    internal void LoadOriginalAudioPeaks()
    {
        var source = Project?.Sources.Screen;
        var key = source is null || IsPlanOnly ? null : $"{source.File}:{source.Duration}";
        if (_originalAudioKey == key || _session.IsClosed) return;
        _originalAudioKey = key;
        _originalAudioCancel?.Cancel();
        OriginalAudioPeaks = null;
        RaiseCleanupTrackChanges();
        if (key is null) return;
        var cancel = new CancellationTokenSource();
        _originalAudioCancel = cancel;
        _ = LoadOriginalAudioPeaksAsync(key, cancel);
    }

    private async Task LoadOriginalAudioPeaksAsync(string key, CancellationTokenSource cancel)
    {
        try
        {
            var peaks = await _session.ReadOriginalAudioPeaksAsync(cancel.Token);
            if (cancel.IsCancellationRequested || _session.IsClosed || _originalAudioKey != key) return;
            OriginalAudioPeaks = peaks;
            OnPropertyChanged(nameof(OriginalAudioPeaks));
            RaiseCleanupTrackChanges();
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested || _session.IsClosed) { }
        catch (Exception ex) when (IsAudioError(ex))
        {
            if (!cancel.IsCancellationRequested && !_session.IsClosed && _originalAudioKey == key)
                ShowError(AppText.Format("SoundVMWaveformFailed", ex.Message));
        }
        finally
        {
            if (ReferenceEquals(_originalAudioCancel, cancel)) _originalAudioCancel = null;
            cancel.Dispose();
        }
    }

    private void RaiseCleanupTrackChanges()
    {
        OnPropertyChanged(nameof(ShowCleanup));
        OnPropertyChanged(nameof(ShowVoiceCleanup));
        OnPropertyChanged(nameof(ShowComputerCleanup));
        OnPropertyChanged(nameof(ComputerCleanupLabel));
        OnPropertyChanged(nameof(ShowMixedCleanupNote));
    }

    private bool _loadingPeaks;

    internal async Task LoadNarrationPeaksAsync()
    {
        if (_loadingPeaks || _session.IsClosed) return;
        _loadingPeaks = true;
        try
        {
            while (!_session.IsClosed && AudioClips.FirstOrDefault(c => !NarrationPeaks.ContainsKey(c.SourceId)) is { } clip)
            {
                NarrationPeaks[clip.SourceId] = await _session.ReadNarrationPeaksAsync(SourceOf(clip));
                OnPropertyChanged(nameof(NarrationPeaks));
            }
        }
        catch (OperationCanceledException) when (_session.IsClosed) { }
        catch (Exception ex) when (IsAudioError(ex)) { ShowError(AppText.Format("SoundVMNarrationReadFailed", ex.Message)); }
        finally { _loadingPeaks = false; }
    }
}
