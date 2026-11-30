namespace TinyClips.Core.Capture;

/// <summary>A requested device could not be started for a planned take.</summary>
public sealed class RecordingDeviceStartException : InvalidOperationException
{
    public RecordingDeviceStartException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
