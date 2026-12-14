using System.Text.Json;

namespace TinyClips.App.Models;

public sealed record BackgroundGalleryItem(string Id, string Name, string StudioFileName)
{
    private static string DirectoryPath => Path.Combine(AppContext.BaseDirectory, "Backgrounds");
    public string ImagePath => Path.Combine(DirectoryPath, "images", Id + ".jpg");
    public string ThumbnailPath => Path.Combine(DirectoryPath, "thumbnails", Id + ".jpg");

    private static readonly Lazy<IReadOnlyList<BackgroundGalleryItem>> Catalog = new(() =>
    {
        using var stream = File.OpenRead(Path.Combine(DirectoryPath, "catalog.json"));
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.EnumerateArray().Select(item => new BackgroundGalleryItem(
            item.GetProperty("id").GetString() ?? throw new InvalidDataException("A background ID is missing."),
            item.GetProperty("name").GetString() ?? throw new InvalidDataException("A background name is missing."),
            item.GetProperty("studioFileName").GetString() ?? throw new InvalidDataException("A background content name is missing.")
        )).ToArray();
    });

    public static IReadOnlyList<BackgroundGalleryItem> Load() => Catalog.Value;
}
