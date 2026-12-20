namespace TinyClips.Core.Capture;

/// <summary>One recording's audio and video writers run independently. Either can request a stop, once.</summary>
internal sealed class EncoderWriteMonitor
{
    private const int FailureLimit = 3;
    private int _videoFailures;
    private int _audioFailures;
    private int _failed;
    private int _wroteVideo;

    public bool Failed => Volatile.Read(ref _failed) != 0;

    /// <summary>Whether a video frame has reached the encoder, so the file has something to show.</summary>
    public bool HasWrittenVideo => Volatile.Read(ref _wroteVideo) != 0;

    public void VideoWritten()
    {
        Volatile.Write(ref _wroteVideo, 1);
        Interlocked.Exchange(ref _videoFailures, 0);
    }

    public void AudioWritten() => Interlocked.Exchange(ref _audioFailures, 0);

    public bool VideoWriteFailed() => Interlocked.Increment(ref _videoFailures) == FailureLimit && TryFail();

    public bool AudioWriteFailed() => Interlocked.Increment(ref _audioFailures) == FailureLimit && TryFail();

    public bool TryFail() => Interlocked.Exchange(ref _failed, 1) == 0;
}
