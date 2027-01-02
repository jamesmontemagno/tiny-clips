using System.Globalization;
using System.Runtime.InteropServices.JavaScript;

namespace TinyClips.Mobile;

internal sealed partial class BrowserDraft(string id, int serial, DraftFile? file)
{
    public string Id => id;
    public DraftFile? File => file;
    private string? initialName;
    public static BrowserDraft New(string? name) => new(Guid.NewGuid().ToString(), 0, null) { initialName = name };

    [JSImport("watch", "drafts")] internal static partial void Watch([JSMarshalAs<JSType.Function>] Action refresh);
    [JSImport("list", "drafts")] private static partial Task<JSObject> ListFiles();
    [JSImport("newImages", "drafts")] private static partial JSObject NewImages();
    [JSImport("load", "drafts")] private static partial Task<JSObject?> Load(string id, int serial, string[] keys);
    [JSImport("hidePreview", "drafts")] private static partial Task<bool> HidePreview(string id, int serial);
    [JSImport("save", "drafts")] private static partial Task<bool> Save(string id, int serial, byte[] manifest, string[] keys, JSObject added, byte[]? preview);
    [JSImport("rename", "drafts")] private static partial Task<bool> Rename(string id, int serial, byte[] manifest);
    [JSImport("remove", "drafts")] private static partial Task<bool> Remove(string id, int serial);

    public static async Task<IReadOnlyList<(BrowserDraft Draft, byte[]? Preview)>> List()
    {
        using var files = await ListFiles();
        var entries = new List<(BrowserDraft Draft, byte[]? Preview)>();
        for (int i = 0; i < files.GetPropertyAsInt32("length"); i++)
        {
            using var entry = files.GetPropertyAsJSObject(i.ToString(CultureInfo.InvariantCulture))!;
            string key = entry.GetPropertyAsString("id") ?? throw new InvalidDataException("Missing draft ID.");
            int version = entry.GetPropertyAsInt32("serial");
            try
            {
                using var manifest = Bytes(entry, "manifest");
                var draft = DraftFile.Read(manifest);
                entries.Add((new(key, version, draft), draft.Replacement ? null : entry.GetPropertyAsByteArray("preview")));
            }
            catch (Exception e) when (IsUserError(e))
            {
                System.Diagnostics.Trace.TraceWarning("Unreadable draft: {0}", e.GetType().Name);
                entries.Add((new(key, version, null), null));
            }
        }
        return entries.OrderByDescending(e => e.Draft.File?.Edited).ToArray();
    }

    private static Stream Bytes(JSObject data, string key) => new MemoryStream(
        data.GetPropertyAsByteArray(key) ?? throw new InvalidDataException("Missing draft data."), writable: false);

    private static byte[] Encode(Action<Stream> write)
    {
        using var bytes = new MemoryStream();
        write(bytes);
        return bytes.ToArray();
    }

    private static string[] Keys(DraftFile draft) => [.. draft.AssetIds().Select(key => key.ToString())];

    public async Task<PhotoSession?> Open()
    {
        if (file == null) throw new InvalidDataException("Unreadable draft.");
        using var images = await Load(id, serial, Keys(file));
        return images == null ? null : file.Open(key => Bytes(images, key.ToString()));
    }

    public async Task<bool> Save(PhotoScene scene, long revision, bool replacement)
    {
        // A failed or interrupted save must not leave a pre-redaction preview in the gallery.
        if (file is { Replacement: false } && !await HidePreview(id, serial)) return false;
        var next = DraftFile.Create(scene, revision, replacement || file is { Replacement: true }, file?.Name ?? initialName);
        var previous = file?.AssetIds().ToHashSet();
        using var added = NewImages();
        foreach (var asset in scene.Assets)
            if (previous?.Contains(asset.Id) != true)
                added.SetProperty(asset.Id.ToString(), Encode(stream => DraftFile.WriteAsset(stream, asset)));
        var preview = next.Replacement ? null : PhotoRenderer.Thumbnail(scene);
        if (!await Save(id, serial, Encode(next.Write), Keys(next), added, preview)) return false;
        serial++;
        file = next;
        return true;
    }

    public Task<bool> Rename(string name) => Rename(id, serial, Encode((file! with { Name = name }).Write));
    public Task<bool> Delete() => Remove(id, serial);
}
