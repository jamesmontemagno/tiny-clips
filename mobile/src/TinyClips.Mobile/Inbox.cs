namespace TinyClips.Mobile;

// Linked into the share extension, which never loads the renderer or a draft.
internal static class Inbox
{
    private const int Limit = 128 * 1024 * 1024;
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

    public static string Folder => Protect(Path.Combine(Foundation.NSFileManager.DefaultManager
        .GetContainerUrl("group.com.refractored.tinyclips.mobile")?.Path
        ?? throw new IOException("App Group unavailable."), "Incoming"));
#else
    public static string Folder => Media.PrivateFolder("Incoming");
#endif

    public static string[] Pending() => Directory.GetFiles(Folder, "*.image").OrderBy(File.GetLastWriteTimeUtc).ToArray();

    public static void Store(Stream source)
    {
        string folder = Folder;
        using var gate = File.Open(Path.Combine(folder, "lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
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
                    if (target.Length + read > Limit) throw new InvalidDataException("Image too large.");
                    target.Write(buffer, 0, read);
                }
                if (target.Length == 0) throw new InvalidDataException("Empty image.");
                target.Flush(flushToDisk: true);
            }
            File.Move(staging, Path.Combine(folder, $"{Guid.NewGuid():N}.image"));
        }
        finally { File.Delete(staging); }
    }
}
