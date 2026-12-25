using TinyClips.Core.Models;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.App.ViewModels.Studio;

// Export audio: only the sound of the project, as M4A, MP3 or WAV. It is a file beside the
// project, so it is not added to the project's exports, the Clips Library or the recent captures.
public sealed partial class StudioViewModel
{
    private string? _audioExportedPath;

    /// <summary>
    /// Asks for the format and quality, and answers whether to go on. The choices are read from
    /// the options it is given. Without one, the saved choice is used without asking.
    /// </summary>
    public Func<StudioAudioExportOptionsModel, Task<bool>>? ChooseAudioExportOptions { get; set; }

    /// <summary>Asks where to write the audio: the folder and filename to offer, and the format. Null when nowhere was chosen.</summary>
    public Func<string, string, StudioAudioExportFormat, Task<string?>>? ChooseAudioExportFile { get; set; }

    /// <summary>Whether something in the project can be heard: a clip, the recording or narration that is not muted.</summary>
    public bool HasExportableSound => _session.Model?.Manifest is { } project && StudioAudioExportPresets.HasSound(project);

    public bool CanExportAudio => _session.CanExport && HasExportableSound;

    /// <summary>What Export audio does, or why it cannot now.</summary>
    public string ExportAudioToolTip => _session.Model switch
    {
        { IsPlanOnly: true } => "Record a segment of the plan before exporting audio",
        { } when !HasExportableSound => StudioAudioExportPresets.NoSoundMessage,
        _ => "Save only the sound as M4A, MP3 or WAV, with narration and every edit",
    };

    /// <summary>What the export overlay says while a file is being written.</summary>
    public string ExportingText =>
        _exportFlow is { Phase: StudioExportPhase.Rendering, Kind: StudioExportKind.Audio } ? "Exporting audio…" : "Exporting…";

    /// <summary>Whether the bar that says where the audio went is open. Its close button turns it off.</summary>
    public bool IsAudioExportedOpen
    {
        get => _audioExportedPath is not null;
        set
        {
            if (!value && _audioExportedPath is not null)
            {
                _audioExportedPath = null;
                RaiseAudioExported();
            }
        }
    }

    public string? AudioExportedPath => _audioExportedPath;

    public string AudioExportedMessage => _audioExportedPath is { } path ? $"Saved {Path.GetFileName(path)}" : string.Empty;

    /// <summary>
    /// Asks for the format and quality, then for the filename and folder, and writes only the
    /// sound: what the video would have, with narration and every edit.
    /// </summary>
    public async Task<StudioExportOutcome> ExportAudioAsync()
    {
        CommitCaptionText();
        if (!_exportFlow.IsIdle || !CanExportAudio) return StudioExportOutcome.NotStarted;
        string path;
        StudioExportQuality quality;
        _exportFlow.TryBeginChoosing(StudioExportKind.Audio);
        try
        {
            try
            {
                Pause();
                if (_session.Model?.Manifest is not { } project) return StudioExportOutcome.NotStarted;
                var options = StudioAudioExportPresets.CreateOptions(project, _settings.StudioAudioExportFormat, _settings.StudioAudioExportQuality);
                if (ChooseAudioExportOptions is { } ask && !await ask(options)) return StudioExportOutcome.Cancelled;
                if (!CanExportAudio) return StudioExportOutcome.NotStarted;
                _settings.StudioAudioExportFormat = options.Format;
                _settings.StudioAudioExportQuality = options.Quality;
                quality = options.Quality;

                var saved = SavedProjectFile;
                var folder = saved is not null ? Path.GetDirectoryName(saved)! : _storage.OutputDirectory(CaptureType.Video);
                if (saved is not null && !Directory.Exists(folder))
                {
                    ShowExportError("The project folder is unavailable. Choose another folder for this export.");
                    folder = _storage.OutputDirectory(CaptureType.Video);
                }

                if (ChooseAudioExportFile is null)
                {
                    throw new InvalidOperationException("The Studio audio export file picker is not available.");
                }

                var filename = StudioProjectFolder.FolderName(ClipName) + StudioAudioExportPresets.Extension(options.Format);
                if (await ChooseAudioExportFile(folder, filename, options.Format) is not { } chosen) return StudioExportOutcome.Cancelled;
                if (!CanExportAudio) return StudioExportOutcome.NotStarted;
                path = chosen;
            }
            catch (Exception ex)
            {
                ShowExportError($"The export destination could not be chosen: {ex.Message}");
                return StudioExportOutcome.Failed;
            }

            IsAudioExportedOpen = false;
            _exportFlow.TryBeginRendering();
            OnPropertyChanged(nameof(ExportingText));
            var wasExporting = _session.IsExporting;
            var export = _session.ExportAudioAsync(path, quality);
            if (!wasExporting && _session.IsExporting)
            {
                Announce("Audio export started.", "StudioExportStarted", StudioAnnouncementKind.Information);
            }

            // Finishing is said by the bar that shows where the audio went, and a failure by the bar
            // that shows it.
            var outcome = await export;
            _exportFlow.Finish();
            if (!_session.IsClosed)
            {
                OnPropertyChanged(nameof(ExportingText));
                if (outcome == StudioExportOutcome.Cancelled)
                {
                    Announce("Export cancelled.", "StudioExportCancelled", StudioAnnouncementKind.Stopped);
                }
            }

            return outcome;
        }
        finally
        {
            _exportFlow.Finish();
        }
    }

    private void OnSessionAudioExported(object? sender, StudioExportedEventArgs e)
    {
        if (_session.IsClosed) return;
        ClearExportError();
        _audioExportedPath = e.Path;
        RaiseAudioExported();
    }

    private void RaiseAudioExported()
    {
        OnPropertyChanged(nameof(IsAudioExportedOpen));
        OnPropertyChanged(nameof(AudioExportedPath));
        OnPropertyChanged(nameof(AudioExportedMessage));
    }
}
