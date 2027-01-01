using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TinyClips.Photo;

public sealed record DraftInfo(Guid Id, string? Name, DateTimeOffset Edited, bool Review, string? Thumbnail, bool Unreadable = false);
internal sealed record DraftLayer(Guid Id, AnnotationSnapshot Mark, Guid? Asset);
internal sealed record DraftFile(int Version, long Revision, DateTimeOffset Edited, string? Name, bool Replacement,
    Guid Source, Guid? Backdrop, PixelRect? Crop, ScreenshotLookStyle Style, DraftLayer[] Layers, string? GalleryId = null);

public sealed record PhotoLook(Guid Id, string Name, ScreenshotLookStyle Style, int? DefaultSide = null);

[JsonSourceGenerationOptions(IncludeFields = true, IgnoreReadOnlyProperties = true, UseStringEnumConverter = true,
    RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true)]
[JsonSerializable(typeof(DraftFile))]
[JsonSerializable(typeof(PhotoLook[]))]
internal partial class DraftJson : JsonSerializerContext;

/// <summary>Single writer. The manifest rename publishes an entire revision; asset files are immutable.</summary>
public sealed class DraftLibrary(string root)
{
    private const string Manifest = "draft.json";
    private const int MaxManifestBytes = 32 * 1024 * 1024;
    private string Folder(Guid id) => Path.Combine(root, id.ToString("N"));
    private static string AssetPath(string folder, Guid id) => Path.Combine(folder, $"{id:N}.png");
    private static string Thumbnail(string folder, long revision) => Path.Combine(folder, $"preview-{revision}.png");
    private string StylesPath => Path.Combine(root, "styles.json");

    private static void Write(string path, Action<Stream> body)
    {
        string temporary = path + ".pending";
        try
        {
            using (var stream = File.Create(temporary))
            {
                body(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private static void Publish(string folder, DraftFile file) => Write(Path.Combine(folder, Manifest), stream =>
    {
        JsonSerializer.Serialize(stream, file, DraftJson.Default.DraftFile);
        if (stream.Length > MaxManifestBytes) throw new PhotoLimitException();
    });

    private static DraftFile Read(string folder)
    {
        using var stream = File.OpenRead(Path.Combine(folder, Manifest));
        if (stream.Length > MaxManifestBytes) throw new InvalidDataException("Draft too large.");
        var file = JsonSerializer.Deserialize(stream, DraftJson.Default.DraftFile);
        if (file is not { Version: 1, Revision: > 0, Style.IsValid: true, Layers.Length: <= 1000 }
            || file.Source == Guid.Empty || file.Layers.Any(l => l is null || !Valid(l))
            || file.Layers.DistinctBy(l => l.Id).Count() != file.Layers.Length
            || file.Layers.Count(l => l.Mark.Tool == EditTool.Spotlight) > 1
            || !ValidBackdrop(file))
            throw new InvalidDataException("Unreadable draft.");
        return file;
    }

    private static bool ValidBackdrop(DraftFile file) =>
        (file.Style.Canvas.Backdrop == LookBackdrop.Keep) == file.Backdrop.HasValue &&
        (file.GalleryId == null || file.Backdrop.HasValue);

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

    private static void Prune(string folder, DraftFile file)
    {
        var keep = file.Layers.Select(l => l.Asset).Append(file.Source).Append(file.Backdrop)
            .OfType<Guid>().Select(id => AssetPath(folder, id)).ToHashSet();
        if (keep.Any(path => !File.Exists(path))) throw new InvalidDataException("Missing image.");
        if (!file.Replacement) keep.Add(Thumbnail(folder, file.Revision));
        foreach (var path in Directory.EnumerateFiles(folder, "*.png"))
            if (!keep.Contains(path)) File.Delete(path);
        foreach (var path in Directory.EnumerateFiles(folder, "*.pending")) File.Delete(path);
    }

    public IReadOnlyList<DraftInfo> List()
    {
        var result = new List<DraftInfo>();
        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out var id)) continue;
            try
            {
                var file = Read(folder);
                Prune(folder, file);
                var preview = Thumbnail(folder, file.Revision);
                result.Add(new(id, file.Name, file.Edited, file.Replacement,
                    !file.Replacement && File.Exists(preview) ? preview : null));
            }
            catch (Exception e) when (e is JsonException or IOException or InvalidDataException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("Unreadable draft: {0}", e.GetType().Name);
                result.Add(new(id, null, Directory.GetLastWriteTimeUtc(folder), false, null, Unreadable: true));
            }
        }
        return result.OrderByDescending(d => d.Edited).ToArray();
    }

    public void Save(Guid id, PhotoScene scene, long revision, bool replacement)
    {
        if (scene.RemainingPixels < 0 || scene.Layers.Length > 1000) throw new PhotoLimitException();
        string folder = Folder(id);
        Directory.CreateDirectory(folder);
        var previous = File.Exists(Path.Combine(folder, Manifest)) ? Read(folder) : null;
        if (revision < 1 || previous?.Revision > revision) throw new InvalidDataException("Stale draft.");
        if (previous is not null) File.Delete(Thumbnail(folder, previous.Revision));
        var file = new DraftFile(1, revision, DateTimeOffset.UtcNow, previous?.Name,
            replacement || previous is { Replacement: true }, scene.Source.Id, scene.Backdrop?.Id,
            scene.Crop, scene.Style, [.. scene.Layers.Select(l => new DraftLayer(l.Id, l.Mark, l.Image?.Id))], scene.GalleryId);
        if (!scene.Style.IsValid || !ValidBackdrop(file) || file.Layers.Any(l => !Valid(l)))
            throw new InvalidDataException("Invalid draft.");
        foreach (var asset in scene.Assets)
        {
            var path = AssetPath(folder, asset.Id);
            if (!File.Exists(path)) Write(path, stream =>
            {
                using var pixels = asset.Bitmap();
                if (!pixels.Encode(stream, SKEncodedImageFormat.Png, 100)) throw new IOException("Could not store image.");
            });
        }
        Publish(folder, file);
        Prune(folder, file);
        if (!file.Replacement)
            Write(Thumbnail(folder, revision), stream => stream.Write(PhotoRenderer.Thumbnail(scene)));
    }

    public PhotoSession Open(Guid id)
    {
        var folder = Folder(id);
        var file = Read(folder);
        var images = new Dictionary<Guid, PhotoAsset>();
        long remaining = PhotoAsset.MaximumPixels;
        PhotoAsset Get(Guid key)
        {
            if (images.TryGetValue(key, out var cached)) return cached;
            using var stream = File.OpenRead(AssetPath(folder, key));
            var asset = PhotoAsset.Decode(stream, key, remaining);
            remaining -= (long)asset.Width * asset.Height;
            return images[key] = asset;
        }
        var source = Get(file.Source);
        if (file.Crop != ScreenshotCropFrame.Normalize(file.Crop, source.Width, source.Height))
            throw new InvalidDataException("Invalid crop.");
        var layers = file.Layers.Select(l => new Layer(l.Id, l.Mark, l.Asset is { } key ? Get(key) : null)).ToImmutableArray();
        return new(new(source, layers, file.Style, file.Crop, file.Backdrop is { } backdrop ? Get(backdrop) : null, file.GalleryId),
            file.Replacement, file.Revision);
    }

    public void Rename(Guid id, string name)
    {
        var folder = Folder(id);
        Publish(folder, Read(folder) with { Name = name.Trim() });
    }

    public void Delete(Guid id) => Directory.Delete(Folder(id), recursive: true);

    public PhotoLook[] LoadStyles()
    {
        if (!File.Exists(StylesPath)) return [];
        using var stream = File.OpenRead(StylesPath);
        var looks = JsonSerializer.Deserialize(stream, DraftJson.Default.PhotoLookArray);
        if (looks == null || looks.Any(l => l is not { Style.IsValid: true })) throw new InvalidDataException("Invalid styles.");
        return looks;
    }

    public void SaveStyles(PhotoLook[] looks)
    {
        if (looks.Any(l => !l.Style.IsValid)) throw new InvalidDataException("Invalid style.");
        Write(StylesPath, stream => JsonSerializer.Serialize(stream, looks, DraftJson.Default.PhotoLookArray));
    }
}
