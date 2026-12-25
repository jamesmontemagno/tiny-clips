using System.Text.Json;

namespace TinyClips.Core.Studio;

/// <summary>
/// How loud the video's sound is (section 7 of the project format). Muting is not part of it: a
/// muted project has no sound at all, whatever its volume.
/// </summary>
public static class StudioSound
{
    internal static double[] TrackGains(StudioScreenSource screen, StudioAudio audio, int count)
        => TrackLabels(screen, count).Select(label => label switch
        {
            "system" => Volume(audio.SystemVolume),
            "microphone" => Volume(audio.MicrophoneVolume),
            _ => 1,
        }).ToArray();

    public static string?[]? RegisteredTrackLabels(StudioScreenSource screen) =>
        screen.ExtensionData.TryGetValue("audioTracks", out var labels) && labels.ValueKind == JsonValueKind.Array
            ? labels.EnumerateArray().Select(label => label.ValueKind == JsonValueKind.String ? label.GetString() : null).ToArray()
            : null;

    internal static string?[] TrackLabels(StudioScreenSource screen, int count) =>
        RegisteredTrackLabels(screen) is { } labels && labels.Length == count ? labels : new string?[count];

    internal static StudioVoiceCleanup? CleanupForTrack(StudioAudio audio, string? label) =>
        label == "microphone" ? audio.Cleanup?.Microphone : audio.Cleanup?.System;

    internal static bool HasVoiceCleanup(StudioAudio audio) =>
        !audio.Muted && (audio.Cleanup?.Microphone?.IsActive == true || audio.Cleanup?.System?.IsActive == true);

    /// <summary>A stored volume as it is used: between 0 and 1, and 1 when it is not a number.</summary>
    public static double Volume(double stored) =>
        double.IsNaN(stored) ? 1 : Math.Min(1, Math.Max(0, stored));

    /// <summary>
    /// What the sound of the video is multiplied by (<c>audio.volume</c>), from 0 (silent) to 1
    /// (as recorded). The preview and the export both take it from here.
    /// </summary>
    public static double Volume(StudioAudio audio)
    {
        ArgumentNullException.ThrowIfNull(audio);
        return Volume(audio.Volume);
    }
}
