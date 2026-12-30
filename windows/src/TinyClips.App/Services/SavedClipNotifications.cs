using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using TinyClips.Core.Editing;
using TinyClips.Core.Models;
using TinyClips.Core.Services;

namespace TinyClips.App;

/// <summary>Only a saved toast issued by this process can identify a file for an action.</summary>
internal sealed class SavedClipNotifications(TimeProvider clock, Action<string> notify)
{
    public const string ActionArgument = "action";
    public const string IdArgument = "savedClipId";
    public const string Copy = "copySavedClip";
    public const string SaveAs = "saveClipAs";
    public const string Share = "shareSavedClip";
    internal const int Capacity = 32;
    private readonly List<Clip> _pending = [];
    private int _activeCopies;
    private bool _isExiting;

    internal sealed record Clip(string Id, string Path, CaptureType Type, DateTimeOffset Expires, FileVersion Version);

    // A file moved or rewritten into a clip's path is a different version, so an old toast can't act on it.
    internal sealed record FileVersion(DateTime Created, DateTime Modified, long Length)
    {
        public static FileVersion? Read(string path)
        {
            var file = new FileInfo(path);
            return file.Exists ? new(file.CreationTimeUtc, file.LastWriteTimeUtc, file.Length) : null;
        }
    }

    public AppNotification Build(string path, string? detail = null)
    {
        var builder = new AppNotificationBuilder()
            .AddText(AppText.Get("NoticeSavedToTinyClips"))
            .AddText(Path.GetFileName(path));
        if (!string.IsNullOrEmpty(detail))
        {
            builder.AddText(detail);
        }

        if (Register(path) is not { } clip) return builder.BuildNotification();

        AppNotificationButton Button(string label, string action) =>
            new AppNotificationButton(label).AddArgument(ActionArgument, action).AddArgument(IdArgument, clip.Id);

        var notification = builder
            .AddButton(Button(AppText.Get("NoticeCopy"), Copy))
            .AddButton(Button(AppText.Get("NoticeSaveAsWindows"), SaveAs))
            .AddButton(Button(AppText.Get("NoticeShare"), Share))
            .BuildNotification();
        notification.Expiration = clip.Expires;
        return notification;
    }

    // A fixed naming template can reuse the path of a deleted clip, even after the
    // notification preference is turned off. Never let the old toast act on its replacement.
    public void Retire(string path)
    {
        lock (_pending)
        {
            _pending.RemoveAll(item => item.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        }
    }

    internal Clip? Register(string path)
    {
        if (!Path.IsPathFullyQualified(path) || ClipLibraryService.CaptureTypeFor(path) is not { } type)
            return null;
        path = Path.GetFullPath(path);
        if (IsTemporary(path) || FileVersion.Read(path) is not { } version) return null;

        lock (_pending)
        {
            var now = clock.GetUtcNow();
            _pending.RemoveAll(item => item.Expires <= now || item.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (_pending.Count == Capacity) _pending.RemoveAt(0);
            var clip = new Clip(Guid.NewGuid().ToString("N"), path, type, now.AddDays(1), version);
            _pending.Add(clip);
            return clip;
        }
    }

    public async Task InvokeAsync(string action, string id, Func<string, CaptureType, Task> copy,
        Func<string, Task> saveAs, Action<string> share)
    {
        if (action is not (Copy or SaveAs or Share) || id is not { Length: 32 } || !Guid.TryParseExact(id, "N", out _))
            return;

        // A button dismisses the toast. Consume its ID before awaiting any UI or file access.
        Clip? clip;
        lock (_pending)
        {
            clip = _pending.Find(item => item.Id == id);
            if (clip is not null) _pending.Remove(clip);
        }

        if (clip is null || clip.Expires <= clock.GetUtcNow())
        {
            notify(AppText.Get("NoticeExpired"));
            return;
        }
        if (await Task.Run(() => FileVersion.Read(clip.Path)) != clip.Version)
            throw new FileNotFoundException(AppText.Get("NoticeClipUnavailable"));
        if (_isExiting) return;

        switch (action)
        {
            case Copy: await copy(clip.Path, clip.Type); break;
            case SaveAs: await saveAs(clip.Path); break;
            case Share: share(clip.Path); break;
        }
    }

    // UI thread: a picker or warning must not hold up exit, but a staged write must finish
    // before the tray's explicit process termination.
    public bool TryBeginExit()
    {
        if (_activeCopies != 0) return false;
        _isExiting = true;
        return true;
    }

    internal async Task SaveCopyAsync(string source, Func<Task<string?>> pick,
        Func<string, Task<bool?>> confirmFolder, CancellationToken cancellationToken = default)
    {
        while (!_isExiting && await pick() is { } selected)
        {
            if (_isExiting) return;
            var destination = Path.GetFullPath(selected);
            if (IsTemporary(destination) || destination.Equals(source, StringComparison.OrdinalIgnoreCase)
                || !Path.GetExtension(destination).Equals(Path.GetExtension(source), StringComparison.OrdinalIgnoreCase))
                throw new IOException(AppText.Get("NoticeChoosePermanentFile"));

            // The picker's overwrite confirmation covers only this version of an existing file.
            var confirmed = FileVersion.Read(destination);
            switch (await confirmFolder(Path.GetDirectoryName(destination)!))
            {
                case null: return;
                case false: continue;
            }

            if (_isExiting) return;
            _activeCopies++;
            try
            {
                if (confirmed is not null && await ScreenshotExportFile.TryReplaceAsync(destination, CopyAsync,
                        () => FileVersion.Read(destination) == confirmed, cancellationToken))
                {
                    Retire(destination);
                }
                else
                {
                    // Nothing to replace, or the file changed after it was confirmed: keep it.
                    var actual = await ScreenshotExportFile.WriteNewAsync(destination, CopyAsync, cancellationToken);
                    if (actual != destination) notify(AppText.Format("NoticeCopySavedAs", Path.GetFileName(actual)));
                }
            }
            finally
            {
                _activeCopies--;
            }
            return;
        }

        async Task CopyAsync(string staged, CancellationToken token)
        {
            await using var input = new FileStream(source, FileMode.Open, FileAccess.Read,
                FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 81920, FileOptions.Asynchronous);
            await input.CopyToAsync(output, token).ConfigureAwait(false);
        }
    }

    private static bool IsTemporary(string fullPath) => fullPath.StartsWith(
        TinyClipsTemporaryFiles.DirectoryPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
