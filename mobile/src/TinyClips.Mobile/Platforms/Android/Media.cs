using Android.Content;
using Android.Graphics;
using Android.Provider;
using FileProvider = AndroidX.Core.Content.FileProvider;
using Path = System.IO.Path;
using Uri = Android.Net.Uri;

namespace TinyClips.Mobile;

internal static partial class Media
{
    private static MainActivity Activity => Platform.CurrentActivity as MainActivity ?? throw new NotSupportedException();
    private static Context Context => Android.App.Application.Context;
    private static ContentResolver Resolver => Context.ContentResolver!;
    private static ClipboardManager Clipboard => (ClipboardManager)Context.GetSystemService(Context.ClipboardService)!;
    private static readonly string[] Types = ["image/png", "image/jpeg", "image/webp", "image/heic", "image/heif"];
    public static string PrivateFolder(string name) => Directory.CreateDirectory(Path.Combine(Context.NoBackupFilesDir!.AbsolutePath, name)).FullName;
    private static string HandoffFolder(string name) => Directory.CreateDirectory(Path.Combine(FileSystem.CacheDirectory, name)).FullName;
    private static Uri FileUri(string path) => FileProvider.GetUriForFile(Context, Context.PackageName + ".images", new Java.IO.File(path))
        ?? throw new IOException("File grant unavailable.");

    public static Stream ReadImageUri(Uri uri)
    {
        if (uri.Scheme != "content" || !Types.Contains(Resolver.GetType(uri))) throw new InvalidDataException();
        return Resolver.OpenInputStream(uri) ?? throw new IOException("Content unavailable.");
    }

    private static async Task<byte[]?> Pick(string action, long budget)
    {
        if (action == "Camera") return await Capture();
        Uri? uri;
        if (action == "Paste")
        {
            var clip = Clipboard.PrimaryClip;
            uri = clip?.ItemCount > 0 ? clip.GetItemAt(0)?.Uri : null;
            if (uri == null) return null;
        }
        else
        {
            bool picker = action == "Photos" && OperatingSystem.IsAndroidVersionAtLeast(33);
            using var intent = new Intent(picker ? "android.provider.action.PICK_IMAGES" : Intent.ActionOpenDocument);
            intent.SetType("image/*");
            if (!picker)
            {
                intent.AddCategory(Intent.CategoryOpenable);
                intent.PutExtra(Intent.ExtraMimeTypes, Types);
            }
            using var result = await Activity.Pick(intent);
            if (result.ResultCode != (int)Android.App.Result.Ok) return null;
            uri = result.Data?.Data ?? throw new InvalidDataException();
        }
        return await Task.Run(async () =>
        {
            using var stream = ReadImageUri(uri);
            return await PhotoAsset.ReadAsync(stream);
        });
    }

    private static async Task<byte[]?> Capture()
    {
        var path = Path.Combine(HandoffFolder("Camera"), FileName("jpeg"));
        var uri = FileUri(path);
        var access = ActivityFlags.GrantWriteUriPermission | ActivityFlags.GrantReadUriPermission;
        try
        {
            using var intent = new Intent(MediaStore.ActionImageCapture);
            intent.PutExtra(MediaStore.ExtraOutput, uri);
            intent.ClipData = ClipData.NewRawUri("Tiny Clips", uri);
            intent.AddFlags(access);
            using var result = await Activity.Pick(intent);
            if (result.ResultCode != (int)Android.App.Result.Ok) return null;
            using var file = File.OpenRead(path);
            return await PhotoAsset.ReadAsync(file);
        }
        finally { Context.RevokeUriPermission(uri, access); File.Delete(path); }
    }

    private sealed class HeifHeader : Java.Lang.Object, ImageDecoder.IOnHeaderDecodedListener
    {
        public void OnHeaderDecoded(ImageDecoder decoder, ImageDecoder.ImageInfo info, ImageDecoder.Source source)
        {
            if (info.IsAnimated || info.MimeType is not ("image/heic" or "image/heif")) throw new Java.Lang.IllegalArgumentException();
            decoder.Allocator = ImageDecoderAllocator.Software;
            decoder.SetTargetColorSpace(ColorSpace.Get(ColorSpace.Named.Srgb!));
        }
    }

    private static byte[] DecodeHeif(byte[] data, long budget)
    {
        using var options = new BitmapFactory.Options { InJustDecodeBounds = true };
        BitmapFactory.DecodeByteArray(data, 0, data.Length, options);
        PhotoAsset.CheckSize(options.OutWidth, options.OutHeight, budget);
        using var buffer = Java.Nio.ByteBuffer.Wrap(data);
        using var source = ImageDecoder.CreateSource(buffer!);
        using var header = new HeifHeader();
        using var upright = ImageDecoder.DecodeBitmap(source, header);
        PhotoAsset.CheckSize(upright.Width, upright.Height, budget);
        using var output = new MemoryStream();
        if (!upright.Compress(Bitmap.CompressFormat.Png!, 100, output)) throw new InvalidDataException();
        return output.ToArray();
    }

    private static async Task Write(Uri target, byte[] bytes)
    {
        if (target.Scheme != "content") throw new InvalidDataException();
        using var output = Resolver.OpenOutputStream(target, "w") ?? throw new IOException();
        await output.WriteAsync(bytes);
        await output.FlushAsync();
    }

    private static async Task SavePhoto(byte[] data, string name, string mime)
    {
        using var values = new ContentValues();
        values.Put(MediaStore.IMediaColumns.DisplayName, name);
        values.Put(MediaStore.IMediaColumns.MimeType, mime);
        values.Put(MediaStore.IMediaColumns.IsPending, 1);
        var target = Resolver.Insert(MediaStore.Images.Media.ExternalContentUri!, values) ?? throw new IOException();
        bool published = false;
        try
        {
            await Write(target, data);
            values.Clear();
            values.Put(MediaStore.IMediaColumns.IsPending, 0);
            if (Resolver.Update(target, values, null, null) != 1) throw new IOException();
            published = true;
        }
        finally { if (!published) Resolver.Delete(target, null, null); }
    }

    private static void Copy(ClipData clip)
    {
        var extras = new Android.OS.PersistableBundle();
        extras.PutBoolean("android.content.extra.IS_SENSITIVE", true);
        clip.Description!.Extras = extras;
        Clipboard.PrimaryClip = clip;
    }

    public static void CopyText(string text) => Copy(ClipData.NewPlainText("Tiny Clips", text)!);

    public static async Task<bool> Send(string destination, byte[] data, string extension)
    {
        var name = FileName(extension);
        string mime = "image/" + extension;
        if (destination == "Photos") { await SavePhoto(data, name, mime); return true; }
        if (destination == "Files")
        {
            using var intent = new Intent(Intent.ActionCreateDocument);
            intent.SetType(mime);
            intent.PutExtra(Intent.ExtraTitle, name);
            intent.AddCategory(Intent.CategoryOpenable);
            using var result = await Activity.Pick(intent);
            if (result.ResultCode != (int)Android.App.Result.Ok) return false;
            await Write(result.Data?.Data ?? throw new IOException(), data);
            return true;
        }
        CleanHandoffs();
        string path = Path.Combine(HandoffFolder("Export"), name);
        bool handedOff = false;
        try
        {
            await File.WriteAllBytesAsync(path, data);
            using var uri = FileUri(path);
            using var clip = ClipData.NewUri(Resolver, "Tiny Clips", uri)!;
            if (destination == "Copy") Copy(clip);
            else if (destination == "Share")
            {
                using var send = new Intent(Intent.ActionSend);
                send.SetType(mime);
                send.PutExtra(Intent.ExtraStream, uri);
                send.ClipData = clip;
                send.AddFlags(ActivityFlags.GrantReadUriPermission);
                Activity.StartActivity(Intent.CreateChooser(send, (string?)null)!);
            }
            else throw new NotSupportedException();
            handedOff = true;
            return destination == "Copy";
        }
        finally { if (!handedOff) File.Delete(path); }
    }
}
