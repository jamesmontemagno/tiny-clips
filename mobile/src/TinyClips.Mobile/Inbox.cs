namespace TinyClips.Mobile;

// Linked into the share extension, which never loads the renderer or a draft.
internal sealed class Inbox(string folder)
{
    private const int MaximumBytes = Photo.PhotoAsset.MaximumBytes;
    private const string Fresh = ".new.image";
#if IOS
    public static string Protect(string path)
    {
        Directory.CreateDirectory(path);
        var manager = Foundation.NSFileManager.DefaultManager;
        if (!manager.SetAttributes(new Foundation.NSFileAttributes { ProtectionKey = Foundation.NSFileProtection.Complete }, path)
            || Foundation.NSFileManager.SetSkipBackupAttribute(path, true) != null)
            throw new IOException("Private directory unavailable.");
        return path;
    }

    public static Inbox Current => new(Protect(Path.Combine(Foundation.NSFileManager.DefaultManager
        .GetContainerUrl("group.com.refractored.tinyclips")?.Path
        ?? throw new IOException("App Group unavailable."), "Incoming")));
#elif ANDROID
    public static Inbox Current => new(Media.PrivateFolder("Incoming"));
#endif

    public string[] Pending() => Directory.GetFiles(folder, "*.image").OrderBy(File.GetLastWriteTimeUtc).ToArray();

    // Consume the one-shot markers before decoding. Older arrivals and failed opens
    // stay in the inbox, but activating the app again must not retry them.
    public string? TakeArrival()
    {
        string? latest = null;
        foreach (var path in Pending().Where(p => p.EndsWith(Fresh, StringComparison.Ordinal)))
        {
            latest = path[..^Fresh.Length] + ".image";
            File.Move(path, latest);
        }
        return latest;
    }

    // Current creates a new inbox per delivery. Queue local writers across instances.
    private static readonly Lock Writers = new();

    public void Store(Stream source, bool autoOpen)
    {
        if (source.CanSeek && source.Length > MaximumBytes) throw new InvalidDataException("Image too large.");
        using var writer = Writers.EnterScope();
#if IOS
        using var gate = Media.OpenGate(folder);
        Media.LockGate(gate, Media.GateMode.Exclusive);
#else
        using var gate = File.Open(Path.Combine(folder, "lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
#endif
        if (Directory.EnumerateFiles(folder, "*.image").Count() >= 8)
            throw new IOException("Open or discard the pending images first.");
        string staging = Path.Combine(folder, "incoming.tmp");
        try
        {
            using (var target = File.Create(staging))
            {
                var buffer = new byte[65536];
                int read;
                while ((read = source.Read(buffer)) != 0)
                {
                    if (target.Length + read > MaximumBytes) throw new InvalidDataException("Image too large.");
                    target.Write(buffer, 0, read);
                }
                if (target.Length == 0) throw new InvalidDataException("Empty image.");
                target.Flush(flushToDisk: true);
            }
            File.Move(staging, Path.Combine(folder, Guid.NewGuid().ToString("N") + (autoOpen ? Fresh : ".image")));
        }
        finally { File.Delete(staging); }
    }
}
