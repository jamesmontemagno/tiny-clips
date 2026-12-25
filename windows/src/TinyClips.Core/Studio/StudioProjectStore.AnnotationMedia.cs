using System.Security.Cryptography;

namespace TinyClips.Core.Studio;

/// <summary>
/// An image or a video copied into a project's staging folder for an annotation, with the timeline
/// it is to be added to. Commit through <see cref="Edit"/>; Dispose abandons the copy.
/// </summary>
public sealed class StudioPreparedAnnotationMedia : IDisposable
{
    internal StudioPreparedAnnotationMedia(StudioPreparedTimelineEdit edit, StudioOverlaySource source)
    {
        Edit = edit;
        Source = source;
    }

    /// <summary>The staged edit: its base is the project as a timeline, without the new media registered.</summary>
    public StudioPreparedTimelineEdit Edit { get; }

    /// <summary>What the copied file is, under a new id, for the annotation to register.</summary>
    public StudioOverlaySource Source { get; }

    public void Dispose() => Edit.Dispose();
}

public sealed partial class StudioProjectStore
{
    /// <summary>
    /// Copies the file at <paramref name="path"/>, while it is still the file <paramref name="expected"/>
    /// describes, into <paramref name="destination"/>'s staging folder, and checks it as the Studio
    /// editor's Image or Video tool does. A single recording gets its timeline first. Content the
    /// project already holds under the same name is shared rather than copied again. Nothing is
    /// published until the edit is committed, and nothing is left behind when it is not.
    /// </summary>
    /// <exception cref="InvalidDataException">The file is not an image or a video Studio can add.</exception>
    /// <exception cref="StudioMediaFileChangedException">The file changed after it was approved.</exception>
    public Task<StudioPreparedAnnotationMedia> StageAnnotationMediaAsync(
        StudioProject destination, string path, StudioOverlaySourceKind kind, StudioMediaFileIdentity expected,
        CancellationToken token) =>
        StageAnnotationMediaAsync(destination, path, kind, expected, token, null);

    // Tests stand in for the importers, which need Windows media and image decoders.
    internal Task<StudioPreparedAnnotationMedia> StageAnnotationMediaAsync(
        StudioProject destination, string path, StudioOverlaySourceKind kind, StudioMediaFileIdentity expected,
        CancellationToken token, Func<string, string, CancellationToken, StudioOverlaySource>? import)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(expected);
        if (kind is not (StudioOverlaySourceKind.Image or StudioOverlaySourceKind.Video))
            throw new ArgumentOutOfRangeException(nameof(kind));
        token.ThrowIfCancellationRequested();
        ValidateProjectId(destination.Id);
        var snapshot = CloneProject(destination);
        import ??= kind == StudioOverlaySourceKind.Video
            ? StudioAnnotationVideoImporter.Import
            : (copy, staging, _) => StudioAnnotationImageImporter.Import(copy, staging);
        return Task.Run(() =>
        {
            StudioOverlaySource? source = null;
            var edit = StageTimeline(snapshot, [], token, stageOverlay: (staging, directory) =>
                source = StageAnnotationFile(path, kind, expected, staging, directory, import, token));
            return new StudioPreparedAnnotationMedia(edit, source!);
        }, token);
    }

    private static StudioOverlaySource StageAnnotationFile(string path, StudioOverlaySourceKind kind,
        StudioMediaFileIdentity expected, string staging, string directory,
        Func<string, string, CancellationToken, StudioOverlaySource> import, CancellationToken token)
    {
        var limit = kind == StudioOverlaySourceKind.Video
            ? StudioAnnotationVideoImporter.MaximumFileBytes
            : StudioAnnotationImageImporter.MaximumFileBytes;
        if (new FileInfo(path).Length > limit)
        {
            throw new InvalidDataException(kind == StudioOverlaySourceKind.Video
                ? "The video must be smaller than 2 GB."
                : "The image must be smaller than 128 MB.");
        }

        // The checks and the copy read a private copy, taken while the file was the approved one.
        var copy = StageMediaFile(path, staging, token, expected);
        StudioOverlaySource source;
        try
        {
            source = import(copy, staging, token);
        }
        finally
        {
            File.Delete(copy);
        }

        if (source.Kind != kind || StudioMediaFileIdentity.Capture(path) != expected)
        {
            throw source.Kind != kind
                ? new InvalidDataException("The file is not the kind of media that was asked for.")
                : new StudioMediaFileChangedException();
        }

        var staged = Path.Combine(staging, source.File);
        var held = Path.Combine(directory, source.File);
        if (File.Exists(held) || Directory.Exists(held))
        {
            if (StudioProjectFolder.IsLink(held) || !File.Exists(held) || !SameContent(held, staged))
            {
                throw new IOException("The project already has a different file with the added media's name.");
            }

            File.Delete(staged);
        }

        return source;
    }

    private static bool SameContent(string first, string second)
    {
        using var a = File.OpenRead(first);
        using var b = File.OpenRead(second);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(SHA256.HashData(a), SHA256.HashData(b));
    }
}
