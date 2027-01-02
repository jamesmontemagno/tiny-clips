using System.Text.Json;
using System.Text.Json.Serialization;

namespace TinyClips.Photo;

public sealed record DraftInfo(Guid Id, string? Name, DateTimeOffset Edited, bool Review, string? Thumbnail, bool Unreadable = false);

public sealed record PhotoLook(Guid Id, string Name, ScreenshotLookStyle Style, int? DefaultSide = null);

[JsonSourceGenerationOptions(IncludeFields = true, IgnoreReadOnlyProperties = true, UseStringEnumConverter = true,
    RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true)]
[JsonSerializable(typeof(DraftFile))]
[JsonSerializable(typeof(PhotoLook[]))]
internal partial class DraftJson : JsonSerializerContext;

/// <summary>Single writer. Publish the whole directory on first save, then replace the manifest over immutable assets.</summary>
public sealed class DraftLibrary(string root)
{
    // Media opens a fresh library per operation. Recovery must not prune another instance's active write.
    private static readonly Lock Publication = new();
    private const string Manifest = "draft.json";
    private string Folder(Guid id) => Path.Combine(root, id.ToString("N"));
    private static string AssetPath(string folder, Guid id) => Path.Combine(folder, $"{id:N}.png");
    private static string Thumbnail(string folder, long revision) => Path.Combine(folder, $"preview-{revision}.png");
    private string StylesPath => Path.Combine(root, "styles.json");

    /// <summary>The last save or library scan could not remove an unpublished draft.</summary>
    public bool CleanupDeferred { get; private set; }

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

    private static void Publish(string folder, DraftFile file) => Write(Path.Combine(folder, Manifest), file.Write);

    private static DraftFile Read(string folder)
    {
        using var stream = File.OpenRead(Path.Combine(folder, Manifest));
        return DraftFile.Read(stream);
    }

    private static void Prune(string folder, DraftFile file)
    {
        var keep = file.AssetIds().Select(id => AssetPath(folder, id)).ToHashSet();
        if (keep.Any(path => !File.Exists(path))) throw new InvalidDataException("Missing image.");
        if (!file.Replacement) keep.Add(Thumbnail(folder, file.Revision));
        foreach (var path in Directory.EnumerateFiles(folder, "*.png"))
            if (!keep.Contains(path)) File.Delete(path);
        foreach (var path in Directory.EnumerateFiles(folder, "*.pending")) File.Delete(path);
    }

    private void RemoveStaging(string folder)
    {
        try { Directory.Delete(folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            CleanupDeferred = true;
            System.Diagnostics.Trace.TraceWarning("Draft cleanup deferred: {0}", e.GetType().Name);
        }
    }

    public IReadOnlyList<DraftInfo> List()
    {
        using var scope = Publication.EnterScope();
        CleanupDeferred = false;
        var result = new List<DraftInfo>();
        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out var id))
            {
                if (Path.GetExtension(folder) == ".pending" && Guid.TryParseExact(Path.GetFileNameWithoutExtension(folder), "N", out _))
                    RemoveStaging(folder);
                continue;
            }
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
        using var scope = Publication.EnterScope();
        CleanupDeferred = false;
        string folder = Folder(id);
        var previous = File.Exists(Path.Combine(folder, Manifest)) ? Read(folder) : null;
        if (revision < 1 || previous?.Revision > revision) throw new InvalidDataException("Stale draft.");
        if (previous is not null) File.Delete(Thumbnail(folder, previous.Revision));
        var file = DraftFile.Create(scene, revision, replacement || previous is { Replacement: true }, previous?.Name);
        if (previous is not null)
        {
            SaveRevision(folder, scene, file);
            return;
        }

        string pending = folder + ".pending";
        Directory.CreateDirectory(pending);
        bool published = false;
        try
        {
            SaveRevision(pending, scene, file);
            Directory.Move(pending, folder);
            published = true;
        }
        finally
        {
            // Directory.Exists also returns false when access is denied.
            if (!published) RemoveStaging(pending);
        }
    }

    private static void SaveRevision(string folder, PhotoScene scene, DraftFile file)
    {
        foreach (var asset in scene.Assets)
        {
            var path = AssetPath(folder, asset.Id);
            if (!File.Exists(path)) Write(path, stream => DraftFile.WriteAsset(stream, asset));
        }
        Publish(folder, file);
        Prune(folder, file);
        if (!file.Replacement)
            Write(Thumbnail(folder, file.Revision), stream => stream.Write(PhotoRenderer.Thumbnail(scene)));
    }

    public PhotoSession Open(Guid id)
    {
        var folder = Folder(id);
        return Read(folder).Open(key => File.OpenRead(AssetPath(folder, key)));
    }

    public void Rename(Guid id, string name)
    {
        using var scope = Publication.EnterScope();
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
