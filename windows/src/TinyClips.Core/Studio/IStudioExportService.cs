using TinyClips.Core.Models;
using TinyClips.Core.Studio.Rendering;

namespace TinyClips.Core.Studio;

/// <summary>
/// The sizes Studio renders at when no export resolution is chosen: the editor's canvas, posters,
/// and an export that names none. The resolutions an export can be given are in <see cref="StudioExportPresets"/>.
/// </summary>
public static class StudioExportLimits
{
    /// <summary>The longest side of the editor's canvas, and of an export that names no resolution, in pixels. Larger canvases are scaled down.</summary>
    public const double LongSide = 3840;

    /// <summary>The longest side of a project's poster image, in pixels.</summary>
    public const double PosterLongSide = 640;

    /// <summary>The pixel size <paramref name="project"/> is laid out at in the editor, and exports at when no resolution is named.</summary>
    public static StudioSize GetExportSize(StudioProject project) =>
        StudioCanvasMath.ExportSize(StudioCanvasMath.NaturalSize(project), LongSide);
}

/// <summary>Renders Studio projects to files. Calls may come from any thread.</summary>
public interface IStudioExportService
{
    /// <summary>
    /// Renders the project to an MP4 at <paramref name="outputPath"/>, replacing a file that is
    /// already there once the new one is complete. <paramref name="progress"/> receives values
    /// from 0 to 1, and reaches 1 only when the file is in place. <paramref name="choice"/> is the
    /// size and quality to make it at.
    /// </summary>
    /// <exception cref="OperationCanceledException">
    /// The export was cancelled. A cancelled or failed export leaves nothing new at
    /// <paramref name="outputPath"/>, and does not touch a file that was there before.
    /// </exception>
    Task ExportAsync(
        StudioProject project,
        StudioEvents events,
        StudioProjectPaths paths,
        string outputPath,
        VideoCodec codec,
        StudioExportChoice choice,
        IProgress<double>? progress,
        CancellationToken cancellationToken);

    /// <summary>
    /// Writes the project's poster image to <see cref="StudioProjectPaths.PosterPath"/>: the first
    /// frame of the exported video, no larger than <see cref="StudioExportLimits.PosterLongSide"/>.
    /// </summary>
    Task WritePosterAsync(
        StudioProject project,
        StudioEvents events,
        StudioProjectPaths paths,
        CancellationToken cancellationToken);

    /// <summary>
    /// Writes only the sound of the project to <paramref name="outputPath"/>, a new .m4a, .mp3
    /// or .wav file; its extension chooses the format (<see cref="StudioAudioExporter"/>). It
    /// never replaces a file. <paramref name="progress"/> reaches 1 only when the file is in place.
    /// </summary>
    Task<StudioAudioExportResult> ExportAudioAsync(
        StudioProject project,
        StudioProjectPaths paths,
        string outputPath,
        StudioExportQuality quality,
        IProgress<double>? progress,
        CancellationToken cancellationToken) =>
        new StudioAudioExporter().ExportAsync(project, paths, outputPath, quality, progress, cancellationToken);
}
