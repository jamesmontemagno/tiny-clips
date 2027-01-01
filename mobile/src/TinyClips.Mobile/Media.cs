namespace TinyClips.Mobile;

internal static partial class Media
{
    public static DraftLibrary Library => new(PrivateFolder("Drafts"));

    public static async Task<PhotoAsset?> Import(Page page, long budget = PhotoAsset.MaximumPixels, bool? quick = null)
    {
        var title = L(quick == true ? "Quick" : quick == false ? "New" : "ChooseImage");
        var detail = quick.HasValue ? L(quick.Value ? "QuickHint" : "DraftHint") : null;
        var action = await Panel.Menu(page, title, detail, "Photos", "Files", "Camera", "Paste");
        if (action == null) return null;
        var data = await Pick(action, budget);
        if (data == null)
        {
            if (action == "Paste") await page.DisplayAlertAsync(L(action), L("EmptyClipboard"), L("Ok"));
            return null;
        }
        return await Decode(data, budget);
    }

    public static Task<PhotoAsset> Decode(byte[] data, long budget = PhotoAsset.MaximumPixels) => Task.Run(() =>
    {
        if (data.Length > PhotoAsset.MaximumBytes) throw new PhotoLimitException();
        if (data.Length >= 12 && data.AsSpan(4, 4).SequenceEqual("ftyp"u8))
            data = DecodeHeif(data, budget);
        return PhotoAsset.Decode(data, budget);
    });

    public static string FileName(string extension) => $"Tiny Clips-{Guid.NewGuid():N}.{extension}";

    public static void CleanHandoffs()
    {
        foreach (var folder in new[] { "Camera", "Export" })
        {
            foreach (var file in Directory.EnumerateFiles(HandoffFolder(folder)))
            {
                // Android consumers can open the read grant after the chooser closes.
                if (OperatingSystem.IsAndroid() && folder == "Export" && File.GetLastWriteTimeUtc(file) >= DateTime.UtcNow.AddDays(-1)) continue;
                File.Delete(file);
            }
        }
    }
}
