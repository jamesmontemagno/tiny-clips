using System.Collections.Immutable;
using System.Text.Json;

namespace TinyClips.Photo;

public sealed record DraftLayer(Guid Id, AnnotationSnapshot Mark, Guid? Asset);
public sealed record DraftFile(int Version, long Revision, DateTimeOffset Edited, string? Name, bool Replacement,
    Guid Source, Guid? Backdrop, PixelRect? Crop, ScreenshotLookStyle Style, DraftLayer[] Layers, string? GalleryId = null)
{
    private const int MaxManifestBytes = 32 * 1024 * 1024;

    public static DraftFile Create(PhotoScene scene, long revision, bool replacement, string? name)
    {
        if (scene.RemainingPixels < 0 || scene.Layers.Length > 1000) throw new PhotoLimitException();
        return Validate(new(1, revision, DateTimeOffset.UtcNow, name, replacement, scene.Source.Id, scene.Backdrop?.Id,
            scene.Crop, scene.Style, [.. scene.Layers.Select(l => new DraftLayer(l.Id, l.Mark, l.Image?.Id))], scene.GalleryId));
    }

    public IEnumerable<Guid> AssetIds() => Layers.Select(l => l.Asset).Append(Source).Append(Backdrop).OfType<Guid>().Distinct();

    public void Write(Stream stream)
    {
        JsonSerializer.Serialize(stream, this, DraftJson.Default.DraftFile);
        if (stream.Length > MaxManifestBytes) throw new PhotoLimitException();
    }

    public static void WriteAsset(Stream stream, PhotoAsset asset)
    {
        using var pixels = asset.Bitmap();
        if (!pixels.Encode(stream, SKEncodedImageFormat.Png, 100)) throw new IOException("Could not store image.");
    }

    public static DraftFile Read(Stream stream)
    {
        if (stream.Length > MaxManifestBytes) throw new InvalidDataException("Draft too large.");
        return Validate(JsonSerializer.Deserialize(stream, DraftJson.Default.DraftFile));
    }

    private static DraftFile Validate(DraftFile? file)
    {
        if (file is not { Version: 1, Revision: > 0, Style.IsValid: true, Layers.Length: <= 1000 }
            || file.Source == Guid.Empty || file.Layers.Any(l => l is null || !Valid(l))
            || file.Layers.DistinctBy(l => l.Id).Count() != file.Layers.Length
            || file.Layers.Count(l => l.Mark.Tool == EditTool.Spotlight) > 1
            || (file.Style.Canvas.Backdrop == LookBackdrop.Keep) != file.Backdrop.HasValue
            || (file.GalleryId != null && !file.Backdrop.HasValue))
            throw new InvalidDataException("Unreadable draft.");
        return file;
    }

    private static bool Valid(DraftLayer layer)
    {
        var m = layer.Mark;
        return layer.Id != Guid.Empty && m.ImagePixels is null && (m.Tool == EditTool.Image) == layer.Asset.HasValue
            && Enum.IsDefined(m.Tool) && m.Tool is not (EditTool.Crop or EditTool.Select or EditTool.Background)
            && Enum.IsDefined(m.RedactStyle) && Enum.IsDefined(m.Shape) && Enum.IsDefined(m.CalloutShape)
            && m.ImageAppearance is not null && !m.Points.IsDefault && m.Points.All(p => float.IsFinite(p.X) && float.IsFinite(p.Y))
            && m.Tool switch
            {
                EditTool.Line or EditTool.Arrow => m.Points.Length == 2,
                EditTool.Pen => !m.Points.IsEmpty,
                EditTool.Callout => m.Points.Length == 1,
                _ => m.Bounds.Width > 0 && m.Bounds.Height > 0,
            };
    }

    public PhotoSession Open(Func<Guid, Stream> openAsset)
    {
        var images = new Dictionary<Guid, PhotoAsset>();
        long remaining = PhotoAsset.MaximumPixels;
        PhotoAsset Get(Guid key)
        {
            if (images.TryGetValue(key, out var cached)) return cached;
            using var stream = openAsset(key);
            var asset = PhotoAsset.Decode(stream, key, remaining);
            remaining -= (long)asset.Width * asset.Height;
            return images[key] = asset;
        }
        var source = Get(Source);
        if (Crop != ScreenshotCropFrame.Normalize(Crop, source.Width, source.Height))
            throw new InvalidDataException("Invalid crop.");
        var layers = Layers.Select(l => new Layer(l.Id, l.Mark, l.Asset is { } key ? Get(key) : null)).ToImmutableArray();
        return new(new(source, layers, Style, Crop, Backdrop is { } backdrop ? Get(backdrop) : null, GalleryId), Replacement, Revision);
    }
}
