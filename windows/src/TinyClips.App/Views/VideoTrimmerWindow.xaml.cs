using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using TinyClips.App.Controls;
using TinyClips.App.Controls.Studio;
using TinyClips.App.Services.Studio;
using TinyClips.Core.Editing;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using TinyClips.Core.Studio.Rendering;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Editing;
using Windows.Media.Playback;
using Windows.Media.Transcoding;
using Windows.Storage;
using Windows.System;

namespace TinyClips.App;

/// <summary>
/// Trims a saved recording. One In and one Out on the source clock choose what to keep; the footer
/// describes the MP4 that the primary button will write. The original is never modified: edits are
/// saved as a new, uniquely named copy, and a failed save keeps the window, selection and original
/// so the user can retry. Preview speed only changes playback here; the saved video plays at 1x.
/// </summary>
public sealed partial class VideoTrimmerWindow : Window
{
    // Minimum dimensions chosen to keep the trim bar, marks, and footer legible.
    private const int MinimumWidthDip = 720;
    private const int MinimumHeightDip = 620;

    private static readonly double[] PreviewSpeeds = [0.25, 0.5, 0.75, 1, 1.25, 1.5, 2, 3, 4];

    private readonly string _filePath;
    private readonly string _destinationFolder;
    private readonly VideoFrameCopyOperation _frameCopy = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _seekTimer;
    private readonly WindowChromeController _chromeController;

    private double _duration;
    private double _start;
    private double _end;
    private double _position;
    private double _frameDuration = VideoTrimRange.FallbackFrameDuration;
    private double _previewSpeed = 1.0;
    private bool _hasVideoTrack;
    private bool _hasAudioTrack;
    private bool _ready;
    private bool _suppressToggle;
    private bool _isDeletingSource;
    private bool _isEscapePromptOpen;
    private bool _isClosed;
    private bool _isSaving;
    private int _exportsInFlight;
    private bool _isDeletePromptOpen;
    private bool _isOpeningStudio;
    private CancellationTokenSource? _preparing;
    private Window? _child;
    private Task _editorOperation = Task.CompletedTask;
    private bool _closingWithoutResult;
    private string? _savedCopyPath;
    private StudioMediaFileIdentity? _loadedSource;
    private StudioTrimmerDraft? _committedDraft;
    private readonly CancellationTokenSource _lifetime = new();
    private double? _pendingSeek;
    private bool _seeking;
    private VideoTrimLimit _lastLimit;
    private CancellationTokenSource? _peaksCancellation;
    private readonly IReadOnlyList<double> _recordingMoments;
    // Moments marked while recording, each on a frame this video shows. Editing only.
    private IReadOnlyList<double> _moments = [];

    /// <param name="recordingMoments">Moments marked while recording, for jumping the playhead and for Continue in Studio's draft.</param>
    public VideoTrimmerWindow(string filePath, IReadOnlyList<double>? recordingMoments = null)
    {
        _filePath = filePath;
        _recordingMoments = recordingMoments ?? [];

        InitializeComponent();
        Title = AppText.Get("TrimVideoWindow.Title");
        WindowCaptureVisibility.Register(this);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppTitleBar.Subtitle = $"{Path.GetFileName(filePath)} · {AppText.Get("TrimSaved")}";
        AutomationProperties.SetHelpText(AppTitleBar, AppTitleBar.Subtitle);
        AppWindowPlacement.CenterInCurrentWorkAreaAtDipSize(
            AppWindow, WinRT.Interop.WindowNative.GetWindowHandle(this), 1040, 820);
        StudioGlyphRow.Attach(EditTools, allowIconOnly: true);
        StudioGlyphRow.Attach(Marks, allowIconOnly: true);

        // WindowChromeController owns: icon-on-activation, DIP minimum enforcement, XamlRoot
        // scale tracking, and cleanup of all three on Closed.
        _chromeController = new WindowChromeController(this, RootGrid, MinimumWidthDip, MinimumHeightDip);

        var settings = App.Services.GetRequiredService<ICaptureSettings>();
        RootGrid.RequestedTheme = settings.Theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };

        _destinationFolder = DescribeFolder(App.Services.GetRequiredService<IClipStorageService>().OutputDirectory(CaptureType.Video));
        BuildSpeedMenu();

        TrimBar.ValueFormatter = fraction => VideoTrimRange.FormatTime(fraction * _duration);
        InValue.ValueRequested += (_, seconds) => SetIn(seconds, announce: true);
        OutValue.ValueRequested += (_, seconds) => SetOut(seconds, announce: true);

        // Scrubbing can ask for many positions per frame; only the latest one is sent to the player.
        _seekTimer = DispatcherQueue.CreateTimer();
        _seekTimer.Interval = TimeSpan.FromMilliseconds(33);
        _seekTimer.IsRepeating = false;
        _seekTimer.Tick += (_, _) => FlushSeek();

        RootGrid.KeyDown += OnRootKeyDown;
        Closed += OnWindowClosed;
        Activated += (_, args) =>
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated && _child is not null)
                DispatcherQueue.TryEnqueue(FocusChild);
        };
        AppWindow.Closing += (_, args) =>
        {
            if (_closingWithoutResult || !IsCommitting) return;
            args.Cancel = true;
            if (_preparing is not null) _preparing.Cancel();
            else FocusChild();
        };
        UpdateEditState();
        _ = LoadAsync();
    }

    /// <summary>Raised once on a user close, with the new copy's path or null to keep the original.</summary>
    public event EventHandler<string?>? Completed;

    /// <summary>
    /// Raised instead of <see cref="Completed"/> when the user deletes the source recording, so the
    /// caller skips all save handling for the file that no longer exists.
    /// </summary>
    public event EventHandler? Discarded;

    internal event EventHandler<Window>? ContinuedInStudio;

    private VideoTrimSnapshot Snapshot() =>
        VideoTrimSnapshot.Create(_duration, _start, _end, RemoveAudioCheck.IsChecked == true, _hasAudioTrack);

    private bool IsBusy => _isClosed || _closingWithoutResult || IsCommitting;

    internal bool HasReturningAction => _preparing is not null || _child is not null;

    internal bool IsEditingVideo(string path) =>
        HasReturningAction && string.Equals(_filePath, path, StringComparison.OrdinalIgnoreCase);

    private bool CanReadFrame => _ready && _hasVideoTrack && _pendingSeek is null && !_seeking &&
        !IsBusy && !_frameCopy.IsBusy && Player.MediaPlayer is not null;

    /// <summary>These actions retain the recording and veto closing or replacing the trimmer.</summary>
    public bool IsCommitting => _isSaving || _isOpeningStudio || HasReturningAction ||
        _isDeletingSource || _isDeletePromptOpen || _isEscapePromptOpen || _exportsInFlight != 0;

    // -- Loading --------------------------------------------------------------

    private async Task LoadAsync()
    {
        try
        {
            try
            {
                _loadedSource = await Task.Run(() => StudioMediaFileIdentity.Capture(_filePath));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.WriteLine($"Video identity unavailable for Studio: {ex.Message}");
            }
            var file = await StorageFile.GetFileFromPathAsync(_filePath);
            var clip = await MediaClip.CreateFromFileAsync(file);
            _duration = clip.OriginalDuration.TotalSeconds;
            _start = 0;
            _end = _duration;
            _hasAudioTrack = clip.EmbeddedAudioTracks.Count > 0;
            try
            {
                var properties = clip.GetVideoEncodingProperties();
                _hasVideoTrack = properties is { Width: > 0, Height: > 0 };
                var rate = properties.FrameRate;
                _frameDuration = VideoTrimRange.FrameDuration(rate.Numerator, rate.Denominator);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Video trimmer frame rate unavailable: {ex.Message}");
            }

            if (_isClosed)
            {
                return;
            }

            Player.SetMediaPlayer(CreatePlayer(file));
            _ready = _duration > 0;
            TrimBar.KeyboardStep = _duration > 0 ? Math.Min(1, _frameDuration / _duration) : 0.01;
            ShowMoments();
            UpdateEditState();
            UpdatePosition(0);
            StartWaveform();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Video trimmer load failed: {ex}");
            if (!_isClosed)
            {
                SetStatus(AppText.Get("TrimReadFailure"));
            }
        }
    }

    private MediaPlayer CreatePlayer(StorageFile file)
    {
        var player = new MediaPlayer { Source = MediaSource.CreateFromStorageFile(file) };
        player.PlaybackRate = _previewSpeed;
        player.IsMuted = RemoveAudioCheck.IsChecked == true;
        player.PlaybackSession.PositionChanged += OnPositionChanged;
        player.PlaybackSession.PlaybackStateChanged += OnPlaybackStateChanged;
        player.PlaybackSession.SeekCompleted += OnSeekCompleted;
        return player;
    }

    private void StartWaveform()
    {
        if (!_hasAudioTrack) return;

        ShowWaveformStatus(AppText.Get("TrimReadingAudio"));
        _peaksCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _peaksCancellation = cancellation;
        _ = LoadWaveformAsync(cancellation);
    }

    private async Task LoadWaveformAsync(CancellationTokenSource cancellation)
    {
        try
        {
            var peaks = await StudioSourceAudioPeaks.ReadAsync(_filePath, _duration, cancellation.Token);
            if (_isClosed || !ReferenceEquals(_peaksCancellation, cancellation))
            {
                return;
            }

            TrimBar.SetWaveform(peaks.Envelope(2048));
            ShowWaveformStatus(null);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Video trimmer waveform failed: {ex.Message}");
            if (!_isClosed && ReferenceEquals(_peaksCancellation, cancellation))
            {
                ShowWaveformStatus(AppText.Get("TrimWaveformUnavailable"));
            }
        }
    }

    private void ShowWaveformStatus(string? text)
    {
        WaveformStatus.Text = text ?? string.Empty;
        WaveformStatus.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    // -- Edit state -----------------------------------------------------------

    /// <summary>Refreshes every label and enabled state from one snapshot of the selection.</summary>
    private void UpdateEditState()
    {
        var snapshot = Snapshot();
        TrimBar.StartFraction = _duration > 0 ? _start / _duration : 0;
        TrimBar.EndFraction = _duration > 0 ? _end / _duration : 1;
        TrimBar.IsWaveformSubdued = snapshot.RemoveAudio;

        InLabel.Text = VideoTrimRange.FormatTime(_start);
        OutLabel.Text = VideoTrimRange.FormatTime(_end);
        var minimum = VideoTrimRange.MinimumLength(_duration);
        InValue.Update(0, Math.Max(0, _end - minimum), _start, _frameDuration, 1, VideoTrimRange.FormatTime(_start));
        OutValue.Update(Math.Min(_duration, _start + minimum), _duration, _end, _frameDuration, 1, VideoTrimRange.FormatTime(_end));
        SelectionLabel.Text = AppText.Format("TrimSelected", VideoTrimRange.FormatLength(snapshot.SelectionLength));

        var done = snapshot.Action == VideoTrimAction.Done;
        var audio = snapshot.Audio switch
        {
            VideoTrimAudio.Included => AppText.Get("TrimAudioIncluded"),
            VideoTrimAudio.Removed => AppText.Get("TrimAudioRemoved"),
            _ => AppText.Get("TrimNoAudio"),
        };
        ResultSummary.Text = done
            ? $"MP4 · {VideoTrimRange.FormatLength(snapshot.Duration)} · {AppText.Get("TrimAlreadySaved")}"
            : $"MP4 · {VideoTrimRange.FormatLength(snapshot.OutputDuration)} · 1x · {audio}";
        OriginalPolicy.Text = done ? AppText.Get("TrimNoDuplicate") : AppText.Format("TrimNewFile", _destinationFolder);
        ToolTipService.SetToolTip(OriginalPolicy, OriginalPolicy.Text);
        PrimaryLabel.Text = _isSaving ? AppText.Get("TrimSavingProgress") : done ? AppText.Get("TrimDone") : AppText.Get("TrimSaveCopy");
        PrimaryLabel.Glyph = done ? "\uE73E" : StudioGlyphs.SaveRecording;
        AutomationProperties.SetName(PrimaryButton, PrimaryLabel.Text);
        ToolTipService.SetToolTip(PrimaryButton, done ? AppText.Get("TrimDoneHelp") : AppText.Get("TrimSaveCopyHelp"));
        AutomationProperties.SetHelpText(PrimaryButton, $"{ResultSummary.Text}. {OriginalPolicy.Text}");

        var idle = _ready && !IsBusy;
        PrimaryButton.IsEnabled = idle;
        PrimaryButton.Visibility = _preparing is null ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.Visibility = _preparing is null ? Visibility.Collapsed : Visibility.Visible;
        ResetButton.IsEnabled = idle && (snapshot.IsEdited || _previewSpeed != 1);
        var noAudio = _ready && !_hasAudioTrack;
        RemoveAudioCheck.IsEnabled = idle && _hasAudioTrack;
        RemoveAudioCheck.Visibility = noAudio ? Visibility.Collapsed : Visibility.Visible;
        NoAudio.Visibility = noAudio ? Visibility.Visible : Visibility.Collapsed;
        SetInButton.IsEnabled = idle;
        SetOutButton.IsEnabled = idle;
        InValue.IsEnabled = idle;
        OutValue.IsEnabled = idle;
        TrimBar.IsEnabled = idle;
        PlayToggle.IsEnabled = PrevFrameButton.IsEnabled = NextFrameButton.IsEnabled = idle;
        PreviousMomentButton.IsEnabled = NextMomentButton.IsEnabled = idle;
        SpeedButton.IsEnabled = FrameMenuButton.IsEnabled = RetryButton.IsEnabled = idle;
        SelectionMenuButton.IsEnabled = idle;
        DeleteVideoButton.IsEnabled = idle;
        OpenInStudioButton.IsEnabled = idle && !_frameCopy.IsBusy;
        var studioHelp = $"{StudioDraftNote.Text} {AppText.Get("TrimStudioHelp")}"
            + (_previewSpeed == 1 ? "" : $" {AppText.Get("TrimStudioSpeed")}");
        ToolTipService.SetToolTip(OpenInStudioButton, studioHelp);
        AutomationProperties.SetHelpText(OpenInStudioButton, studioHelp);
        UpdateFrameActions();
        var problem = _ready ? VideoEditorInput.SelectionProblem(_start, _end, _duration) : null;
        GifLimitReason.Text = problem ?? string.Empty;
        GifLimitReason.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetHelpText(MakeGifButton, problem ?? AppText.Get("TrimMakeGifHelp"));
        AutomationProperties.SetHelpText(SelectionMenuButton, problem ?? AppText.Get("TrimSelectHelp"));
        SavingRing.IsActive = _isSaving || _preparing is not null;
        AutomationProperties.SetName(SavingRing, _preparing is null ? AppText.Get("TrimSaving") : AppText.Get("TrimPreparing"));
        SavingRing.Visibility = SavingRing.IsActive ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateFrameActions()
    {
        var canRead = CanReadFrame;
        CopyFrameButton.IsEnabled = canRead;
        ExportFrameButton.IsEnabled = canRead;
        AnnotateFrameButton.IsEnabled = canRead;
        MakeGifButton.IsEnabled = canRead && VideoEditorInput.SelectionProblem(_start, _end, _duration) is null;
    }

    private void SetIn(double seconds, bool announce)
    {
        if (!_ready || IsCommitting)
        {
            return;
        }

        var mark = VideoTrimRange.ClampStart(seconds, _end, _duration);
        _start = mark.Seconds;
        UpdateEditState();
        Report(mark.Limit, announce ? AppText.Format("TrimInSet", VideoTrimRange.FormatTime(_start)) : null);
    }

    private void SetOut(double seconds, bool announce)
    {
        if (!_ready || IsCommitting)
        {
            return;
        }

        var mark = VideoTrimRange.ClampEnd(seconds, _start, _duration);
        _end = mark.Seconds;
        UpdateEditState();
        Report(mark.Limit, announce ? AppText.Format("TrimOutSet", VideoTrimRange.FormatTime(_end)) : null);
    }

    /// <summary>Announces a committed mark, and a limit once each time it is first reached.</summary>
    private void Report(VideoTrimLimit limit, string? committed)
    {
        var limitText = limit switch
        {
            VideoTrimLimit.SourceStart => AppText.Get("TrimSourceStart"),
            VideoTrimLimit.SourceEnd => AppText.Get("TrimSourceEnd"),
            VideoTrimLimit.MinimumLength =>
                AppText.Format("TrimMinimumLength", VideoTrimRange.FormatLength(VideoTrimRange.MinimumLength(_duration))),
            _ => null,
        };

        if (limitText is not null)
        {
            if (committed is not null || limit != _lastLimit)
            {
                SetStatus(committed is null ? limitText : $"{committed} {limitText}");
                _lastLimit = limit;
            }
        }
        else
        {
            if (_lastLimit != VideoTrimLimit.None) ClearStatus();
            if (committed is not null) Announce($"{committed} {SelectionLabel.Text}.");
        }
    }

    private void OnSetIn(object sender, RoutedEventArgs e) => MarkIn();

    private void OnSetOut(object sender, RoutedEventArgs e) => MarkOut();

    private void MarkIn()
    {
        if (_ready && !IsBusy)
        {
            StopPlayback();
            SetIn(_position, announce: true);
        }
    }

    private void MarkOut()
    {
        if (_ready && !IsBusy)
        {
            StopPlayback();
            SetOut(_position, announce: true);
        }
    }

    private void OnResetEdits(object sender, RoutedEventArgs e)
    {
        if (!_ready || IsBusy)
        {
            return;
        }

        _start = 0;
        _end = _duration;
        RemoveAudioCheck.IsChecked = false;
        SetPreviewSpeed(1);
        UpdateEditState();
        ClearStatus();
        Announce(_hasAudioTrack
            ? AppText.Get("TrimResetWithAudio")
            : AppText.Get("TrimResetAnnouncement"));
    }

    private void OnRemoveAudioChanged(object sender, RoutedEventArgs e)
    {
        var remove = RemoveAudioCheck.IsChecked == true;
        if (Player.MediaPlayer is { } player)
        {
            player.IsMuted = remove;
        }

        UpdateEditState();
        if (_ready)
        {
            Announce(remove ? AppText.Get("TrimWillMute") : AppText.Get("TrimWithAudio"));
        }
    }

    private void OnGoToIn(object sender, RoutedEventArgs e) => SeekFromUser(_start);

    private void OnGoToOut(object sender, RoutedEventArgs e) => SeekFromUser(_end);

    private void OnClearIn(object sender, RoutedEventArgs e) => SetIn(0, announce: true);

    private void OnClearOut(object sender, RoutedEventArgs e) => SetOut(_duration, announce: true);

    // -- Trim bar -------------------------------------------------------------

    private void OnTrimStartChanged(object sender, double fraction)
    {
        if (_ready && !IsCommitting)
        {
            SetIn(fraction * _duration, announce: false);
            SeekFromUser(_start);
        }
    }

    private void OnTrimEndChanged(object sender, double fraction)
    {
        if (_ready && !IsCommitting)
        {
            SetOut(fraction * _duration, announce: false);
            SeekFromUser(_end);
        }
    }

    private void OnTrimRangeChanged(object sender, (double Start, double End) range)
    {
        if (!_ready || IsCommitting)
        {
            return;
        }

        var length = _end - _start;
        _start = Math.Clamp(range.Start * _duration, 0, Math.Max(0, _duration - length));
        _end = Math.Min(_duration, _start + length);
        if (_lastLimit != VideoTrimLimit.None) ClearStatus();
        UpdateEditState();
        SeekFromUser(_start);
    }

    private void OnTrimSeek(object sender, double fraction)
    {
        if (_ready)
        {
            SeekFromUser(fraction * _duration);
        }
    }

    // -- Playhead -------------------------------------------------------------

    /// <summary>Moves the playhead at once and sends the newest position to the player shortly after.</summary>
    private void SeekFromUser(double seconds)
    {
        if (!_ready || _isOpeningStudio || HasReturningAction)
        {
            return;
        }

        StopPlayback();
        _pendingSeek = Math.Clamp(seconds, 0, _duration);
        UpdatePosition(_pendingSeek.Value);
        if (!_seekTimer.IsRunning)
        {
            UpdateFrameActions();
            _seekTimer.Start();
        }
    }

    private void FlushSeek()
    {
        _seekTimer.Stop();
        if (_pendingSeek is not { } target)
        {
            return;
        }

        _pendingSeek = null;
        if (Player.MediaPlayer?.PlaybackSession is { } session)
            SeekPlayer(session, target);
    }

    private void SeekPlayer(MediaPlaybackSession session, double seconds)
    {
        // SeekCompleted doesn't identify the request. Keep just one seek in flight so an
        // earlier completion can't re-enable frame actions during a later scrub.
        if (_seeking)
        {
            _pendingSeek = seconds;
            return;
        }

        var target = TimeSpan.FromTicks(StudioRenderingMath.SecondsToMfTicks(seconds));
        if (session.Position != target)
        {
            _seeking = session.CanSeek;
            session.Position = target;
        }
        UpdateFrameActions();
    }

    private void OnSeekCompleted(MediaPlaybackSession sender, object args)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isClosed || !_seeking || sender != Player.MediaPlayer?.PlaybackSession) return;
            _seeking = false;
            if (_pendingSeek is not null) FlushSeek();
            else UpdateFrameActions();
        });
    }

    // -- Marked moments -------------------------------------------------------

    private void ShowMoments()
    {
        _moments = RecordingMoments.Playable(_recordingMoments, _duration, _frameDuration);
        TrimBar.SetMoments(_moments.Select(moment => moment / _duration).ToArray());
        MomentControls.Visibility = _moments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var count = AppText.Count("TrimMarks", _moments.Count);
        ToolTipService.SetToolTip(MomentFlag, count);
        AutomationProperties.SetName(MomentControls, count);
    }

    private void OnPreviousMoment(object sender, RoutedEventArgs e) => JumpToMoment(forward: false);

    private void OnNextMoment(object sender, RoutedEventArgs e) => JumpToMoment(forward: true);

    /// <summary>Moves only the playhead. In, Out, preview speed and sound stay as they are.</summary>
    private void JumpToMoment(bool forward)
    {
        // The same busy rule as the transport buttons, for the keys too.
        if (!_ready || !NextMomentButton.IsEnabled || _moments.Count == 0)
        {
            return;
        }

        // Playback updates the playhead a moment late; start from where the video really is,
        // unless a seek the user asked for has not landed yet.
        if (_pendingSeek is null && !_seeking && Player.MediaPlayer is not null)
        {
            PauseAtFrame();
        }
        else
        {
            StopPlayback();
        }

        var index = forward ? RecordingMoments.Next(_moments, _position) : RecordingMoments.Previous(_moments, _position);
        if (index is not { } found)
        {
            Announce(forward ? AppText.Get("TrimNoLater") : AppText.Get("TrimNoEarlier"));
            return;
        }

        SeekFromUser(_moments[found]);
        Announce(RecordingMoments.Announcement(found, _moments.Count, _moments[found]));
    }

    private void OnPrevFrame(object sender, RoutedEventArgs e) => StepFrame(-1);

    private void OnNextFrame(object sender, RoutedEventArgs e) => StepFrame(1);

    private void StepFrame(int direction)
    {
        if (_ready && !_isSaving)
        {
            SeekFromUser(VideoTrimRange.StepFrame(_position, _frameDuration, direction, _duration));
        }
    }

    private void OnPositionChanged(MediaPlaybackSession sender, object args)
    {
        var position = sender.Position.TotalSeconds;
        var playing = sender.PlaybackState == MediaPlaybackState.Playing;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isClosed || _isOpeningStudio || HasReturningAction || _pendingSeek is not null ||
                _seeking || sender != Player.MediaPlayer?.PlaybackSession)
            {
                return;
            }

            // Playback stops at Out, which is exclusive.
            if (playing && _ready && position >= _end)
            {
                Player.MediaPlayer?.Pause();
                if (Player.MediaPlayer?.PlaybackSession is { } session)
                {
                    SeekPlayer(session, _end);
                }

                UpdatePosition(_end);
                return;
            }

            UpdatePosition(position);
        });
    }

    private void UpdatePosition(double seconds)
    {
        _position = Math.Clamp(seconds, 0, Math.Max(0, _duration));
        PositionLabel.Text = $"{VideoTrimRange.FormatTime(_position)} / {VideoTrimRange.FormatTime(_duration)}";
        if (_duration > 0)
        {
            TrimBar.PlayheadFraction = _position / _duration;
        }
    }

    // -- Play / pause ---------------------------------------------------------

    private void OnPlayToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressToggle)
        {
            return;
        }

        if (PlayToggle.IsChecked == true)
        {
            StartPlayback();
        }
        else
        {
            StopPlayback();
        }
    }

    private void TogglePlayback()
    {
        if (Player.MediaPlayer?.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
        {
            StopPlayback();
        }
        else
        {
            StartPlayback();
        }
    }

    /// <summary>Plays the selection: from the playhead when it is inside, otherwise from In.</summary>
    private void StartPlayback()
    {
        if (!_ready || IsCommitting || Player.MediaPlayer is not { } player)
        {
            SyncPlayToggle(false);
            return;
        }

        FlushSeek();
        var from = VideoTrimRange.PlaybackStart(_position, _start, _end);
        if (Math.Abs(from - _position) > VideoTrimRange.Tolerance)
        {
            SeekPlayer(player.PlaybackSession, from);
            UpdatePosition(from);
        }

        player.Play();
    }

    private void OnPlaybackStateChanged(MediaPlaybackSession sender, object args)
    {
        var playing = sender.PlaybackState == MediaPlaybackState.Playing;
        DispatcherQueue.TryEnqueue(() => SyncPlayToggle(playing));
    }

    private void SyncPlayToggle(bool playing)
    {
        if (_isClosed)
        {
            return;
        }

        _suppressToggle = true;
        PlayToggle.IsChecked = playing;
        PlayIcon.Glyph = playing ? "\uE769" : "\uE768"; // Pause : Play
        var name = playing ? AppText.Get("TrimPause") : AppText.Get("TrimPlaySelection");
        AutomationProperties.SetName(PlayToggle, name);
        ToolTipService.SetToolTip(PlayToggle, AppText.Format("TrimSpace", name));
        _suppressToggle = false;
    }

    private void StopPlayback() => Player.MediaPlayer?.Pause();

    // -- Preview speed --------------------------------------------------------

    private void BuildSpeedMenu()
    {
        foreach (var speed in PreviewSpeeds)
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = FormatSpeed(speed),
                GroupName = "VideoPreviewSpeed",
                IsChecked = speed == 1,
                Tag = speed,
            };
            AutomationProperties.SetAutomationId(item, $"VideoPreviewSpeed{FormatSpeed(speed)}");
            item.Click += (_, _) => SetPreviewSpeed(speed);
            SpeedMenu.Items.Add(item);
        }
    }

    private void SetPreviewSpeed(double speed)
    {
        if (_isOpeningStudio || HasReturningAction) return;
        _previewSpeed = speed;
        foreach (var item in SpeedMenu.Items)
        {
            if (item is RadioMenuFlyoutItem { Tag: double value } radio)
            {
                radio.IsChecked = value == speed;
            }
        }

        SpeedButton.Content = FormatSpeed(speed);
        AutomationProperties.SetName(SpeedButton, AppText.Format("TrimPreviewSpeed", FormatSpeed(speed)));
        if (Player.MediaPlayer is { } player)
        {
            player.PlaybackRate = speed;
        }

        UpdateEditState();
    }

    private static string FormatSpeed(double speed) =>
        speed.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "x";

    // -- Keyboard -------------------------------------------------------------

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (HasReturningAction)
        {
            if (EditorEscapeConfirmation.IsUnmodifiedEscape(e))
            {
                e.Handled = true;
                _preparing?.Cancel();
            }
            return;
        }

        if (IsBusy || e.OriginalSource is TextBox or ComboBox or Slider)
        {
            return;
        }

        if (EditorEscapeConfirmation.IsUnmodifiedEscape(e))
        {
            e.Handled = true;
            _ = CloseFromEscapeAsync();
            return;
        }

        if (HasModifier())
        {
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.I:
                MarkIn();
                break;
            case VirtualKey.O:
                MarkOut();
                break;
            case VirtualKey.Space when e.OriginalSource is not ButtonBase:
                if (_ready && !IsBusy)
                {
                    TogglePlayback();
                }

                break;
            case VirtualKey.Left:
                StepFrame(-1);
                break;
            case VirtualKey.Right:
                StepFrame(1);
                break;
            case VirtualKey.Up when _moments.Count > 0:
                JumpToMoment(forward: false);
                break;
            case VirtualKey.Down when _moments.Count > 0:
                JumpToMoment(forward: true);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private static bool HasModifier()
    {
        static bool Down(VirtualKey key) =>
            Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

        return Down(VirtualKey.Control) || Down(VirtualKey.Shift) || Down(VirtualKey.Menu) ||
            Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows);
    }

    // -- Closing --------------------------------------------------------------

    private async Task CloseFromEscapeAsync()
    {
        if (IsBusy)
        {
            return;
        }

        var confirmOnEscape = App.Services.GetRequiredService<ICaptureSettings>().ConfirmEditorEscape;
        if (EditorEscape.ResolvePrompt(confirmOnEscape, Snapshot().IsEdited) is { } prompt)
        {
            StopPlayback();
            _isEscapePromptOpen = true;
            bool confirmed;
            try
            {
                confirmed = await EditorEscapeConfirmation.ConfirmAsync(RootGrid, prompt, EditorEscapeSurface.VideoTrimmer);
            }
            finally
            {
                _isEscapePromptOpen = false;
            }

            if (!confirmed || IsBusy)
            {
                return;
            }
        }

        Close();
    }

    private void OnCancelPreparation(object sender, RoutedEventArgs e) => _preparing?.Cancel();

    /// <summary>Replacement, deletion and transfer to Studio are not a request to keep the original.</summary>
    internal void CloseWithoutCompletion()
    {
        _closingWithoutResult = true;
        Close();
    }

    // -- Saving ---------------------------------------------------------------

    private void OnPrimary(object sender, RoutedEventArgs e) => _ = SaveAsync();

    private void OnRetrySave(object sender, RoutedEventArgs e) => _ = SaveAsync();

    private async Task SaveAsync()
    {
        if (!_ready || IsBusy || _frameCopy.IsBusy)
        {
            return;
        }

        // One snapshot drives both the label the user pressed and the file that gets written.
        var snapshot = Snapshot();
        if (snapshot.Action == VideoTrimAction.Done)
        {
            Close();
            return;
        }

        StopPlayback();
        FlushSeek();
        SaveErrorBar.IsOpen = false;
        _isSaving = true;
        UpdateEditState();
        ClearStatus();
        Announce(AppText.Get("TrimSavingCopy"));

        VideoTrimSaveResult result;
        try
        {
            result = await RenderCopyAsync(snapshot);
        }
        finally
        {
            _isSaving = false;
        }

        if (_isClosed)
        {
            return;
        }

        if (result.Path is { } path)
        {
            _savedCopyPath = path;
            Close();
            return;
        }

        UpdateEditState();
        SaveErrorBar.Message = AppText.Format("TrimVideoError", result.Error ?? string.Empty);
        SaveErrorBar.IsOpen = true;
    }

    private readonly record struct VideoTrimSaveResult(string? Path, string? Error);

    /// <summary>
    /// Writes the snapshot to a new, uniquely named MP4 and confirms it landed. On any failure only
    /// this attempt's partial file is removed; the source is never touched.
    /// </summary>
    private async Task<VideoTrimSaveResult> RenderCopyAsync(VideoTrimSnapshot snapshot)
    {
        StorageFile? outFile = null;
        try
        {
            StorageFile file;
            try
            {
                file = await StorageFile.GetFileFromPathAsync(_filePath);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return new(null, AppText.Get("TrimSourceMissing"));
            }

            var clip = await MediaClip.CreateFromFileAsync(file);
            clip.TrimTimeFromStart = TimeSpan.FromSeconds(snapshot.Start);
            clip.TrimTimeFromEnd = TimeSpan.FromSeconds(Math.Max(0, clip.OriginalDuration.TotalSeconds - snapshot.End));
            var composition = new MediaComposition();
            composition.Clips.Add(clip);

            var storage = App.Services.GetRequiredService<IClipStorageService>();
            var outputPath = storage.GenerateFilePath(CaptureType.Video, ".mp4", snapshot.FileNameSuffix);
            var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(outputPath)!);
            outFile = await folder.CreateFileAsync(Path.GetFileName(outputPath), CreationCollisionOption.GenerateUniqueName);

            // MediaComposition has no retiming, so the saved video is always 1x, whatever the preview speed.
            var profile = composition.CreateDefaultEncodingProfile();
            if (snapshot.RemoveAudio)
            {
                profile.Audio = null;
            }

            var failure = await composition.RenderToFileAsync(outFile, MediaTrimmingPreference.Precise, profile);
            if (failure != TranscodeFailureReason.None)
            {
                await DeletePartialAsync(outFile);
                return new(null, failure switch
                {
                    TranscodeFailureReason.CodecNotFound => AppText.Get("TrimNoCodec"),
                    TranscodeFailureReason.InvalidProfile => AppText.Get("TrimFormatError"),
                    _ => AppText.Get("TrimEncodingError"),
                });
            }

            var properties = await outFile.GetBasicPropertiesAsync();
            if (properties.Size == 0 || !File.Exists(outFile.Path))
            {
                await DeletePartialAsync(outFile);
                return new(null, AppText.Get("TrimEmptyFile"));
            }

            return new(outFile.Path, null);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Video trim failed: {ex}");
            if (outFile is not null)
            {
                await DeletePartialAsync(outFile);
            }

            return new(null, ex switch
            {
                UnauthorizedAccessException => AppText.Format("TrimAccessDenied", _destinationFolder),
                IOException io when (io.HResult & 0xFFFF) is 0x70 or 0x27 => AppText.Get("TrimNoSpace"),
                IOException io => AppText.Format("TrimWriteError", io.Message),
                _ => AppText.Format("TrimEncodingDetail", ex.Message),
            });
        }
    }

    private static async Task DeletePartialAsync(StorageFile file)
    {
        try
        {
            await file.DeleteAsync(StorageDeleteOption.PermanentDelete);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Could not remove a partial trim: {ex.Message}");
        }
    }

    // -- Frame actions (always at the playhead; never save the video) ---------

    private async void OnCopyFrame(object sender, RoutedEventArgs e)
    {
        if (!CanReadFrame)
        {
            return;
        }

        var position = PauseAtFrame();
        _exportsInFlight++;
        UpdateEditState();
        SetStatus(AppText.Get("TrimCopying"));
        try
        {
            var request = ClipboardService.BeginCopy();
            var copied = await _frameCopy.CopyAsync(
                position,
                CaptureFrameAsync,
                (bitmap, token) => ClipboardService.EncodeBitmapAsync(bitmap, token),
                (stream, token) => ClipboardService.SetBitmapContentAsync(stream, token, request: request));
            if (!_isClosed)
            {
                SetStatus(copied ? AppText.Get("TrimFrameCopied") : AppText.Get("TrimCopyCanceled"));
                // The status line is announced already.
                if (copied) CopyToast.Show(AppText.Get("TrimCopiedFrame"), announce: false);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Video frame copy failed: {ex}");
            if (!_isClosed)
            {
                SetStatus(AppText.Get("TrimCopyFailed"));
                App.ShowClipboardFailureNotification(Path.GetFileName(_filePath));
            }
        }
        finally
        {
            _exportsInFlight--;
            if (!_isClosed)
            {
                UpdateEditState();
            }
        }
    }

    private async Task<SoftwareBitmap> CaptureFrameAsync(TimeSpan position)
    {
        var identity = _loadedSource ?? throw new IOException("Reopen the recording to verify its source.");
        var frame = await VideoEditorInput.ReadFrameAsync(identity, position, _lifetime.Token);
        return SoftwareBitmap.CreateCopyFromBuffer(frame.BgraPixels.AsBuffer(), BitmapPixelFormat.Bgra8,
            frame.Width, frame.Height, BitmapAlphaMode.Premultiplied);
    }

    private TimeSpan PauseAtFrame()
    {
        StopPlayback();
        var position = Player.MediaPlayer.PlaybackSession.Position;
        UpdatePosition(position.TotalSeconds);
        return position;
    }

    private async void OnExportFrame(object sender, RoutedEventArgs e)
    {
        if (!CanReadFrame)
        {
            return;
        }

        var position = PauseAtFrame();
        _exportsInFlight++;
        UpdateEditState();
        string? outputPath = null;

        try
        {
            using var bitmap = await CaptureFrameAsync(position);

            var storage = App.Services.GetRequiredService<IClipStorageService>();
            outputPath = storage.GenerateFilePath(CaptureType.Screenshot, ".png", "(frame)");
            var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(outputPath)!);
            var outFile = await folder.CreateFileAsync(Path.GetFileName(outputPath), CreationCollisionOption.GenerateUniqueName);

            using (var outStream = await outFile.OpenAsync(FileAccessMode.ReadWrite))
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, outStream);
                encoder.SetSoftwareBitmap(bitmap);
                await encoder.FlushAsync();
            }

            App.ShowSaveNotification(outFile.Path);
            if (!_isClosed)
            {
                SetStatus(AppText.Format("TrimFrameSaved", outFile.Name));
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Video frame export failed: {ex}");
            App.ShowSaveFailureNotification(Path.GetFileName(outputPath ?? "video frame export"));
            if (!_isClosed)
            {
                SetStatus(AppText.Get("TrimFrameSaveFailed"));
            }
        }
        finally
        {
            _exportsInFlight--;
            if (!_isClosed)
            {
                UpdateEditState();
            }
        }
    }

    private void Announce(string message)
    {
        // The title bar remains in the automation tree when the status row is collapsed.
        var peer = FrameworkElementAutomationPeer.FromElement(AppTitleBar)
            ?? FrameworkElementAutomationPeer.CreatePeerForElement(AppTitleBar);
        peer?.RaiseNotificationEvent(AutomationNotificationKind.Other,
            AutomationNotificationProcessing.MostRecent, message, "VideoTrimmer");
    }

    private void ClearStatus()
    {
        _lastLimit = VideoTrimLimit.None;
        StatusText.Visibility = Visibility.Collapsed;
        StatusText.Text = string.Empty;
    }

    private void SetStatus(string message)
    {
        _lastLimit = VideoTrimLimit.None;
        StatusText.Visibility = Visibility.Visible;
        StatusText.Text = message;
        var peer = FrameworkElementAutomationPeer.FromElement(StatusText)
            ?? FrameworkElementAutomationPeer.CreatePeerForElement(StatusText);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    // -- Editors that return to this trimmer ----------------------------------

    private void OnAnnotateFrame(object sender, RoutedEventArgs e) => StartEditor(makeGif: false);
    private void OnMakeGif(object sender, RoutedEventArgs e) => StartEditor(makeGif: true);

    private void StartEditor(bool makeGif)
    {
        if (!CanReadFrame || Application.Current is not App app) return;
        if (_loadedSource is not { } identity)
        {
            SetStatus(AppText.Get("TrimVerifyFailure"));
            return;
        }
        if (makeGif && VideoEditorInput.SelectionProblem(_start, _end, _duration) is { } problem)
        {
            SetStatus(problem);
            return;
        }
        _editorOperation = RunEditorAsync(app, identity, makeGif);
    }

    private async Task RunEditorAsync(App app, StudioMediaFileIdentity identity, bool makeGif)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _preparing = request;
        string? error = null;
        try
        {
            var position = PauseAtFrame();
            var (start, end, duration) = (_start, _end, _duration);
            var settings = App.Services.GetRequiredService<ICaptureSettings>();
            var (rate, width) = (settings.GifFrameRate, settings.GifMaxWidth);
            UpdateEditState();
            SetStatus(makeGif ? AppText.Get("TrimSilentGif") : AppText.Get("TrimPrepareEsc"));
            CancelButton.Focus(FocusState.Programmatic);

            Task closed;
            if (makeGif)
            {
                GifEditorSource? source = await VideoEditorInput.PrepareGifAsync(
                    identity, start, end, duration, rate, width, request.Token);
                try
                {
                    request.Token.ThrowIfCancellationRequested();
                    if (!App.OpenGifSelection(source, out var gif))
                        throw new InvalidOperationException("The GIF editor couldn't open.");
                    source = null;
                    _child = gif;
                    closed = gif.InputReleased;
                }
                finally
                {
                    if (source is not null) await source.DisposeAsync();
                }
            }
            else
            {
                using var image = await VideoEditorInput.PrepareAnnotationAsync(identity, position,
                    App.Services.GetRequiredService<ScreenshotTemporaryFileStore>(), request.Token);
                request.Token.ThrowIfCancellationRequested();
                var dismissed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _child = app.OpenFrameAnnotation(image, () => dismissed.TrySetResult())
                    ?? throw new InvalidOperationException("The screenshot editor couldn't open.");
                closed = dismissed.Task;
            }

            _preparing = null;
            UpdateEditState();
            SetStatus(makeGif ? AppText.Get("TrimCloseGifEditor") : AppText.Get("TrimCloseFrame"));
            await closed;
            if (_child is ScreenshotEditorWindow editor)
            {
                await editor.DrainFrameReadsAsync();
                if (editor.HasImageLoadFailure)
                    error = AppText.Get("TrimHandoffLoad");
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            // Announce cancellation once focus returns to the trimmer.
        }
        catch (Exception ex)
        {
            CrashDiagnostics.Log("VideoEditorInput", ex, handled: true);
            error = makeGif ? AppText.Get("TrimOpenSelection")
                            : AppText.Get("TrimOpenFrame");
        }
        finally
        {
            _preparing = null;
            _child = null;
            if (!_isClosed && !_closingWithoutResult)
            {
                ClearStatus();
                UpdateEditState();
                Activate();
                (makeGif ? SelectionMenuButton : FrameMenuButton).Focus(FocusState.Keyboard);
                if (error is not null) SetStatus(error);
                else Announce(request.IsCancellationRequested
                    ? AppText.Get("TrimPreparationCanceled")
                    : AppText.Get("TrimReturnSelection"));
            }
        }
    }

    internal void FocusChild()
    {
        if (_isClosed || _closingWithoutResult) return;
        if (_child is ScreenshotEditorWindow { IsClosed: false } or GifTrimmerWindow { IsClosed: false })
            _child.Activate();
    }

    internal Task BeginExit()
    {
        _closingWithoutResult = true;
        _preparing?.Cancel();
        return _editorOperation;
    }

    // -- Studio ---------------------------------------------------------------

    private async void OnOpenInStudio(object sender, RoutedEventArgs e)
    {
        if (!_ready || IsBusy || _frameCopy.IsBusy || Application.Current is not App app)
        {
            return;
        }

        if (_loadedSource is null)
        {
            SetStatus(AppText.Get("TrimStudioVerify"));
            return;
        }

        _isOpeningStudio = true;
        try
        {
            var session = Player.MediaPlayer?.PlaybackSession;
            var wasPlaying = session?.PlaybackState == MediaPlaybackState.Playing;
            StopPlayback();
            if (wasPlaying && session is not null && _pendingSeek is null)
                UpdatePosition(session.Position.TotalSeconds);
            FlushSeek();
            var handoff = new StudioTrimmerHandoff(_filePath, _loadedSource, Snapshot(), _position, _frameDuration, _previewSpeed)
            {
                Moments = _moments,
            };
            if (_committedDraft?.HasSelection(handoff) == false) _committedDraft = null;
            UpdateEditState();
            SetStatus(_previewSpeed == 1 ? AppText.Get("TrimOpeningStudio") : AppText.Get("TrimStudioSpeed"));
            var editor = await app.StudioWindows().ContinueTrimmerAsync(
                handoff, _committedDraft, ChooseStudioDraftAsync, draft => _committedDraft = draft, _lifetime.Token);
            if (_isClosed) return;
            if (editor is null)
            {
                ClearStatus();
                Announce(AppText.Get("TrimSelectionKept"));
                return;
            }

            ContinuedInStudio?.Invoke(this, editor);
            _isOpeningStudio = false;
            CloseWithoutCompletion();
        }
        catch (OperationCanceledException) when (_isClosed)
        {
            // The app is closing.
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Studio handoff failed: {ex}");
            if (!_isClosed)
            {
                SetStatus(_committedDraft is { } draft
                    ? AppText.Format("TrimDraftRetry", draft.Project.Name, ex.Message)
                    : AppText.Format("TrimContinueFailure", ex.Message));
            }
        }
        finally
        {
            _isOpeningStudio = false;
            if (!_isClosed)
            {
                UpdateEditState();
                OpenInStudioButton.Focus(FocusState.Programmatic);
            }
        }
    }

    private async Task<StudioTrimmerChoice> ChooseStudioDraftAsync(string name, CancellationToken token)
    {
        var choice = StudioTrimmerChoice.Cancel;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var panel = new StackPanel { Spacing = 8, MaxWidth = 340, RequestedTheme = RootGrid.RequestedTheme };
        var flyout = new Flyout { Content = panel, Placement = FlyoutPlacementMode.TopEdgeAlignedLeft };
        var detail = AppText.Format("TrimDraftChoice", name);
        panel.Children.Add(new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap });
        Button AddChoice(string label, StudioTrimmerChoice result)
        {
            var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(button, label);
            AutomationProperties.SetAutomationId(button, $"StudioTrimmer{result}");
            button.Click += (_, _) => { choice = result; flyout.Hide(); };
            panel.Children.Add(button);
            return button;
        }

        var create = AddChoice(AppText.Get("TrimDraftNew"), StudioTrimmerChoice.NewDraft);
        AutomationProperties.SetHelpText(create, detail);
        AddChoice(AppText.Get("TrimDraftOpen"), StudioTrimmerChoice.OpenExisting);
        AddChoice(AppText.Get("TrimCancel"), StudioTrimmerChoice.Cancel);
        flyout.Opened += (_, _) => create.Focus(FocusState.Keyboard);
        flyout.Closed += (_, _) => closed.TrySetResult();
        flyout.ShowAt(OpenInStudioButton);
        await closed.Task.WaitAsync(token);
        return choice;
    }

    // -- Delete original ------------------------------------------------------

    /// <summary>
    /// Deletes the saved recording after a confirmation that names it, then closes without raising
    /// <see cref="Completed"/>, so the deleted clip is never copied, revealed, or announced as saved.
    /// </summary>
    private async void OnDeleteVideo(object sender, RoutedEventArgs e)
    {
        if (IsBusy)
        {
            return;
        }

        StopPlayback();
        _isDeletePromptOpen = true;
        _frameCopy.Cancel();
        UpdateEditState();
        bool confirmed;
        try
        {
            confirmed = await EditorSourceDeletion.ConfirmAsync(RootGrid, _filePath, CaptureType.Video);
        }
        finally
        {
            _isDeletePromptOpen = false;
        }

        if (!confirmed || _isClosed)
        {
            if (!_isClosed)
            {
                UpdateEditState();
                DeleteVideoButton.Focus(FocusState.Programmatic);
            }

            return;
        }

        // Every path that raises Completed stays disabled until the delete resolves.
        _isDeletingSource = true;
        UpdateEditState();
        await _frameCopy.WhenIdle;
        if (_isClosed)
        {
            return;
        }

        // The media player and waveform reader hold the MP4; release them before deleting the file.
        _peaksCancellation?.Cancel();
        ReleasePlayer();

        var error = await EditorSourceDeletion.TryDeleteAsync(_filePath);
        if (error is not null)
        {
            await RestorePlayerAsync();
            await EditorSourceDeletion.ShowFailureAsync(RootGrid, _filePath, error);
            _isDeletingSource = false;
            UpdateEditState();
            DeleteVideoButton.Focus(FocusState.Programmatic);
            return;
        }

        Discarded?.Invoke(this, EventArgs.Empty);
        CloseWithoutCompletion();
    }

    private void OnWindowClosed(object sender, WindowEventArgs e)
    {
        if (_isClosed) return;
        // X, Done, confirmed Escape and a saved copy all report here, before the app's Closed
        // handler awaits this window's follow-up. A canceled close never reaches this point.
        var reportResult = !IsBusy;
        _isClosed = true;
        _lifetime.Cancel();
        _seekTimer.Stop();
        _peaksCancellation?.Cancel();
        _frameCopy.Close();
        ReleasePlayer();
        if (reportResult) Completed?.Invoke(this, _savedCopyPath);
    }

    /// <summary>
    /// Re-attaches a media player to the existing source after <see cref="ReleasePlayer"/>, keeping
    /// the current selection and speed. Used when a delete attempt fails and the window stays open.
    /// </summary>
    private async Task RestorePlayerAsync()
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(_filePath);
            Player.SetMediaPlayer(CreatePlayer(file));
            SeekFromUser(_position);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Video preview restore failed: {ex}");
        }
    }

    /// <summary>Detaches and disposes the media player. Safe to call more than once.</summary>
    private void ReleasePlayer()
    {
        var player = Player.MediaPlayer;
        if (player is null)
        {
            return;
        }

        player.Pause();
        _seeking = false;
        if (player.PlaybackSession is { } session)
        {
            session.PositionChanged -= OnPositionChanged;
            session.PlaybackStateChanged -= OnPlaybackStateChanged;
            session.SeekCompleted -= OnSeekCompleted;
        }

        Player.SetMediaPlayer(null);
        player.Dispose();
    }

    /// <summary>"Videos / Tiny Clips" style wording for a folder: its parent and its own name.</summary>
    private static string DescribeFolder(string path)
    {
        try
        {
            var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var name = Path.GetFileName(trimmed);
            var parent = Path.GetFileName(Path.GetDirectoryName(trimmed) ?? string.Empty);
            return string.IsNullOrEmpty(parent) ? (string.IsNullOrEmpty(name) ? trimmed : name) : $"{parent} / {name}";
        }
        catch (ArgumentException)
        {
            return path;
        }
    }
}
