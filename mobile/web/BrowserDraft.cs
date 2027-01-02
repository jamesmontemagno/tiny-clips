using System.Globalization;
using System.Runtime.InteropServices.JavaScript;

namespace TinyClips.Mobile;

internal sealed partial class BrowserDraft(string id, int serial, DraftFile? file)
{
    public string Id => id;
    public DraftFile? File => file;
    private string? initialName;
    private string? previewVersion;
    public static BrowserDraft New(string? name) => new(Guid.NewGuid().ToString(), 0, null) { initialName = name };

    [JSImport("watch", "drafts")] internal static partial void Watch(
        [JSMarshalAs<JSType.Function<JSType.String, JSType.Boolean>>] Action<string?, bool> refresh);
    [JSImport("isCurrent", "drafts")] private static partial Task<bool> IsCurrent(string id, int serial);
    [JSImport("list", "drafts")] private static partial Task<JSObject> ListFiles();
    [JSImport("newImages", "drafts")] private static partial JSObject NewImages();
    [JSImport("load", "drafts")] private static partial Task<JSObject?> Load(string id, int serial, string[] keys);
    [JSImport("hidePreview", "drafts")] private static partial Task<bool> HidePreview(string id, int serial, string? version);
    [JSImport("save", "drafts")] private static partial Task<bool> Save(string id, int serial, string version, byte[] manifest,
        string[] keys, JSObject added, byte[]? preview, [JSMarshalAs<JSType.Function<JSType.Boolean>>] Func<bool> canPreview);
    [JSImport("publish", "drafts")] private static partial void Publish(string id, string version, bool preview);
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
            int serial = entry.GetPropertyAsInt32("serial");
            try
            {
                using var manifest = Bytes(entry, "manifest");
                var file = DraftFile.Read(manifest);
                var draft = new BrowserDraft(key, serial, file) { previewVersion = entry.GetPropertyAsString("version") };
                entries.Add((draft, file.Replacement ? null : entry.GetPropertyAsByteArray("preview")));
            }
            catch (Exception e) when (IsUserError(e))
            {
                System.Diagnostics.Trace.TraceWarning("Unreadable draft: {0}", e.GetType().Name);
                entries.Add((new(key, serial, null), null));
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

    public Task<bool> IsCurrent() => IsCurrent(id, serial);

    public async Task<bool> Save(PhotoSession session, Func<PhotoScene, byte[]> renderPreview)
    {
        // Hide the old preview immediately, then coalesce edits before encoding on single-threaded WASM.
        if (file is { Replacement: false } && !await HidePreview(id, serial, previewVersion)) return false;
        if (file != null) await Task.Delay(180);
        var scene = session.Scene;
        var next = DraftFile.Create(scene, session.Revision, session.HasReplacement || file is { Replacement: true }, file?.Name ?? initialName);
        var previous = file?.AssetIds().ToHashSet();
        using var added = NewImages();
        foreach (var asset in scene.Assets)
            if (previous?.Contains(asset.Id) != true)
                added.SetProperty(asset.Id.ToString(), Encode(stream => DraftFile.WriteAsset(stream, asset)));
        var preview = next.Replacement ? null : renderPreview(scene);
        var version = Guid.NewGuid().ToString("N");
        if (!await Save(id, serial, version, Encode(next.Write), Keys(next), added, preview, () => session.Revision == next.Revision))
            return false;
        serial++;
        previewVersion = version;
        file = next;
        return true;
    }

    public void Publish(long revision) => Publish(id, previewVersion!, file is { Replacement: false } && file.Revision == revision);
    public Task<bool> Rename(string name) => Rename(id, serial, Encode((file! with { Name = name }).Write));
    public Task<bool> Delete() => Remove(id, serial);
}
