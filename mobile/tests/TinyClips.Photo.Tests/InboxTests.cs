using TinyClips.Mobile;

namespace TinyClips.Photo.Tests;

public sealed class InboxTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("tinyclips-");
    private Inbox Inbox => new(root.FullName);

    public void Dispose() => root.Delete(recursive: true);

    [Fact]
    public void OnlyTheLatestArrivalOpensOnceEvenIfDecodingFails()
    {
        Inbox.Store(new MemoryStream([1]), autoOpen: true);
        File.SetLastWriteTimeUtc(Assert.Single(Inbox.Pending()), DateTime.UtcNow.AddMinutes(-1));
        Inbox.Store(new MemoryStream([2]), autoOpen: true);
        var path = Assert.IsType<string>(Inbox.TakeArrival());
        Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(path));
        Assert.Throws<InvalidDataException>(() => PhotoAsset.Decode(File.ReadAllBytes(path)));
        Assert.Null(Inbox.TakeArrival());
        Assert.Equal(new byte[] { 1, 2 }, Inbox.Pending().Select(p => File.ReadAllBytes(p).Single()));
    }

    [Fact]
    public void DeferredAndPreUpgradeCopiesRequireAnExplicitOpen()
    {
        File.WriteAllBytes(Path.Combine(root.FullName, "legacy.image"), [1]);
        Inbox.Store(new MemoryStream([2]), autoOpen: false);
        Assert.Null(Inbox.TakeArrival());
        Inbox.Store(new MemoryStream([3]), autoOpen: true);
        File.Delete(Assert.IsType<string>(Inbox.TakeArrival()));
        Assert.Null(Inbox.TakeArrival());
        Assert.Equal(new byte[] { 1, 2 }, Inbox.Pending().Select(p => File.ReadAllBytes(p).Single()).Order());
    }

    [Fact]
    public void ConcurrentDeliveriesToTheSameInboxKeepEveryCopy()
    {
        Parallel.For(0, 8, i => Inbox.Store(new MemoryStream([(byte)i]), autoOpen: true));
        Assert.NotNull(Inbox.TakeArrival());
        Assert.Null(Inbox.TakeArrival());
        Assert.Equal(Enumerable.Range(0, 8), Inbox.Pending().Select(p => (int)File.ReadAllBytes(p).Single()).Order());
    }

    [Fact]
    public void FailedTransfersNeverPublishAndBothKindsOfCopyCountTowardTheLimit()
    {
        Assert.Throws<InvalidDataException>(() => Inbox.Store(Stream.Null, autoOpen: true));
        Assert.Empty(Inbox.Pending());
        for (byte i = 0; i < 8; i++) Inbox.Store(new MemoryStream([i]), autoOpen: i % 2 == 0);
        Assert.Throws<IOException>(() => Inbox.Store(new MemoryStream([9]), autoOpen: true));
        Assert.Equal(Enumerable.Range(0, 8), Inbox.Pending().Select(p => (int)File.ReadAllBytes(p).Single()).Order());
    }
}
