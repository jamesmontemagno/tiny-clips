using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Tests;

namespace TinyClips.App.Tests;

public sealed class SavedClipNotificationTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("TinyClipsToast-");
    private readonly ManualTimeProvider _clock = new();
    private readonly SavedClipNotifications _toasts;
    private readonly List<(string Path, CaptureType Type)> _copies = [];
    private readonly List<string> _saves = [];
    private readonly List<string> _shares = [];
    private readonly List<string> _messages = [];

    public SavedClipNotificationTests() => _toasts = new(_clock, _messages.Add);
    public void Dispose() => _folder.Delete(recursive: true);

    private string CreateFile(string name)
    {
        var path = Path.Combine(_folder.FullName, name);
        File.WriteAllText(path, name);
        return path;
    }

    private Task InvokeAsync(string action, string id, SavedClipNotifications? toasts = null) =>
        (toasts ?? _toasts).InvokeAsync(action, id,
            (path, type) => { _copies.Add((path, type)); return Task.CompletedTask; },
            path => { _saves.Add(path); return Task.CompletedTask; },
            _shares.Add);

    [Theory]
    [InlineData("image.png", CaptureType.Screenshot)]
    [InlineData("image.JPG", CaptureType.Screenshot)]
    [InlineData("image.jpeg", CaptureType.Screenshot)]
    [InlineData("image.webp", CaptureType.Screenshot)]
    [InlineData("capture & sound.MP4", CaptureType.Video)]
    [InlineData("animation.gif", CaptureType.Gif)]
    public async Task CopyUsesThatToastsFileAndTypeWithoutAnAutomaticCopyPreference(string name, CaptureType type)
    {
        var path = CreateFile(name);
        var id = _toasts.Register(path)!.Id;
        var newer = _toasts.Register(CreateFile("newer.mp4"))!;
        Assert.True(Guid.TryParseExact(id, "N", out _));
        Assert.NotEqual(id, newer.Id);
        Assert.Empty(_copies);

        await InvokeAsync(SavedClipNotifications.Copy, id);
        Assert.Equal((path, type), Assert.Single(_copies));
        Assert.Empty(_saves);
        Assert.Empty(_shares);
    }

    [Fact]
    public async Task OnlyKnownActionsCanConsumeAnIssuedIdAndOnlyOnce()
    {
        var path = CreateFile("clip.mp4");
        var save = _toasts.Register(path)!;
        var share = _toasts.Register(CreateFile("share.gif"))!;
        Assert.NotEqual(save.Id, share.Id);
        Assert.Null(_toasts.Register(CreateFile("unrelated.txt")));
        Assert.Null(_toasts.Register(Path.Combine(TinyClipsTemporaryFiles.DirectoryPath, "Screenshots", "temp.png")));

        await InvokeAsync(SavedClipNotifications.Copy, path);
        await InvokeAsync("openStudioProject", share.Id);
        await InvokeAsync("unknown", save.Id);
        Assert.Empty(_messages);
        await InvokeAsync(SavedClipNotifications.Share, share.Id);
        await InvokeAsync(SavedClipNotifications.SaveAs, save.Id);
        await InvokeAsync(SavedClipNotifications.Copy, share.Id);
        Assert.Equal(share.Path, Assert.Single(_shares));
        Assert.Equal(path, Assert.Single(_saves));
        Assert.Empty(_copies);
        Assert.Contains("expired", Assert.Single(_messages));
    }

    [Fact]
    public async Task ReusingADeletedCapturesPathRetiresTheOldNotification()
    {
        var old = _toasts.Register(CreateFile("fixed.mp4"))!;
        File.Delete(old.Path);
        var replacement = _toasts.Register(CreateFile("fixed.mp4"))!;
        await InvokeAsync(SavedClipNotifications.Copy, old.Id);
        Assert.Empty(_copies);
        Assert.Contains("expired", Assert.Single(_messages));
        await InvokeAsync(SavedClipNotifications.Copy, replacement.Id);
        Assert.Equal((replacement.Path, CaptureType.Video), Assert.Single(_copies));
    }

    [Fact]
    public async Task EvictionExpiryAndColdLaunchReportStaleActionsWithoutFallingBackToAnotherClip()
    {
        var path = CreateFile("clip.png");
        var first = _toasts.Register(path)!;
        for (var i = 0; i < SavedClipNotifications.Capacity - 1; i++) _toasts.Register(CreateFile($"{i}.png"));
        var recent = _toasts.Register(CreateFile("another.png"))!;
        await InvokeAsync(SavedClipNotifications.Copy, first.Id);
        await InvokeAsync(SavedClipNotifications.Share, recent.Id, new SavedClipNotifications(_clock, _messages.Add));
        _clock.Advance(TimeSpan.FromDays(1));
        await InvokeAsync(SavedClipNotifications.SaveAs, recent.Id);

        Assert.Equal(3, _messages.Count);
        Assert.All(_messages, message => Assert.Contains("expired", message));
        Assert.Empty(_copies);
        Assert.Empty(_saves);
        Assert.Empty(_shares);
    }

    [Fact]
    public async Task FileMovedOrWrittenIntoTheSavedPathIsNotTheNotifiedClip()
    {
        var moved = _toasts.Register(CreateFile("moved.mp4"))!;
        var other = CreateFile("a longer replacement.mp4");
        File.Delete(moved.Path);
        File.Move(other, moved.Path);
        var rewritten = _toasts.Register(CreateFile("rewritten.png"))!;
        File.WriteAllText(rewritten.Path, "different contents");

        await Assert.ThrowsAsync<FileNotFoundException>(() => InvokeAsync(SavedClipNotifications.Copy, moved.Id));
        await Assert.ThrowsAsync<FileNotFoundException>(() => InvokeAsync(SavedClipNotifications.Share, rewritten.Id));
        Assert.Empty(_copies);
        Assert.Empty(_shares);
    }

    [Fact]
    public async Task ExistingDestinationChangedAfterThePickerIsPreservedAndTheCopyIsNumbered()
    {
        var source = CreateFile("original.gif");
        var target = CreateFile("existing.gif");
        await _toasts.SaveCopyAsync(source, () => Task.FromResult<string?>(target), _ =>
        {
            File.WriteAllText(target, "changed by another app");
            return Task.FromResult<bool?>(true);
        }, TestContext.Current.CancellationToken);

        Assert.Equal("changed by another app", File.ReadAllText(target));
        Assert.Equal("original.gif", File.ReadAllText(Path.Combine(_folder.FullName, "existing 2.gif")));
        Assert.Contains("existing 2.gif", Assert.Single(_messages));
    }

    [Fact]
    public async Task DeletedClipNeverReachesTheClipboard()
    {
        var clip = _toasts.Register(CreateFile("removed.mp4"))!;
        File.Delete(clip.Path);
        await Assert.ThrowsAsync<FileNotFoundException>(() => InvokeAsync(SavedClipNotifications.Copy, clip.Id));
        Assert.Empty(_copies);
    }

    [Fact]
    public async Task SaveAsRepicksAfterCloudWarningAndCopiesTheWholeFileOnlyToTheConfirmedDestination()
    {
        var source = CreateFile("original.mp4");
        var rejected = CreateFile("cloud.mp4");
        var target = CreateFile("chosen.mp4");
        var previous = _toasts.Register(target)!;
        var choices = new Queue<string>([rejected, target]);
        var confirmations = new Queue<bool>([false, true]);
        await _toasts.SaveCopyAsync(source,
            () => Task.FromResult<string?>(choices.Dequeue()),
            _ => Task.FromResult<bool?>(confirmations.Dequeue()), TestContext.Current.CancellationToken);

        Assert.Equal("original.mp4", File.ReadAllText(source));
        Assert.Equal("cloud.mp4", File.ReadAllText(rejected));
        Assert.Equal("original.mp4", File.ReadAllText(target));
        Assert.Equal(3, _folder.GetFiles().Length);
        await InvokeAsync(SavedClipNotifications.Copy, previous.Id);
        Assert.Empty(_copies);
        Assert.Contains("expired", Assert.Single(_messages));
    }

    [Fact]
    public async Task FileAppearingAfterThePickerIsPreservedAndTheActualCopyNameIsReported()
    {
        var source = CreateFile("original.mp4");
        var target = Path.Combine(_folder.FullName, "chosen.mp4");
        await _toasts.SaveCopyAsync(source, () => Task.FromResult<string?>(target), _ =>
        {
            File.WriteAllText(target, "another file");
            return Task.FromResult<bool?>(true);
        }, TestContext.Current.CancellationToken);

        Assert.Equal("another file", File.ReadAllText(target));
        Assert.Equal("original.mp4", File.ReadAllText(Path.Combine(_folder.FullName, "chosen 2.mp4")));
        Assert.Contains("chosen 2.mp4", Assert.Single(_messages));
        Assert.True(_toasts.TryBeginExit());
    }

    [Fact]
    public async Task ExitDoesNotWaitForThePickerOrAllowALateWrite()
    {
        var picker = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var copy = _toasts.SaveCopyAsync(CreateFile("source.png"), () => picker.Task,
            _ => throw new InvalidOperationException("Exiting"), TestContext.Current.CancellationToken);
        Assert.True(_toasts.TryBeginExit());
        picker.SetResult(Path.Combine(_folder.FullName, "copy.png"));
        await copy;
        Assert.Single(_folder.GetFiles());
    }

    [Fact]
    public async Task SaveAsCancellationOrSourceLossLeavesExistingDestinationIntact()
    {
        var source = CreateFile("original.gif");
        var target = CreateFile("existing.gif");
        Task<string?> PickAsync() => Task.FromResult<string?>(target);
        var token = TestContext.Current.CancellationToken;

        await _toasts.SaveCopyAsync(source, () => Task.FromResult<string?>(null),
            _ => throw new InvalidOperationException("Picker canceled"), token);
        await _toasts.SaveCopyAsync(source, PickAsync, _ => Task.FromResult<bool?>(null), token);
        Assert.Equal("existing.gif", File.ReadAllText(target));
        await Assert.ThrowsAsync<FileNotFoundException>(() => _toasts.SaveCopyAsync(source, PickAsync,
            _ => { File.Delete(source); return Task.FromResult<bool?>(true); }, token));
        Assert.Equal("existing.gif", File.ReadAllText(target));
        Assert.Single(_folder.GetFiles());
    }

    [Fact]
    public async Task SaveAsCannotOverwriteTheSourceChangeFormatsOrWriteToPrivateTemp()
    {
        var source = CreateFile("source.png");
        foreach (var target in new[] { source, Path.ChangeExtension(source, ".mp4"),
                     Path.Combine(TinyClipsTemporaryFiles.DirectoryPath, "Screenshots", "copy.png") })
        {
            await Assert.ThrowsAsync<IOException>(() => _toasts.SaveCopyAsync(source,
                () => Task.FromResult<string?>(target), _ => throw new InvalidOperationException("Invalid destination"),
                TestContext.Current.CancellationToken));
        }
        Assert.Equal("source.png", File.ReadAllText(source));
        Assert.Single(_folder.GetFiles());
    }
}
