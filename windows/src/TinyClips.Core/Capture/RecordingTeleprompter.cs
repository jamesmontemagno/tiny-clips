namespace TinyClips.Core.Capture;

/// <summary>What the teleprompter scrolls while a video records.</summary>
public static class RecordingTeleprompter
{
    /// <summary>Adds a blank line before the transcript without changing the saved text.</summary>
    public static string DisplayText(string text) => "\n" + text;

    /// <summary>
    /// A plan segment's script, shown whether or not the teleprompter setting is on, or else the
    /// saved transcript when that setting is on. Null when there is nothing to show.
    /// </summary>
    public static string? Resolve(string? script, bool globalEnabled, string? savedTranscript)
    {
        var text = !string.IsNullOrWhiteSpace(script) ? script : globalEnabled ? savedTranscript : null;
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }
}
