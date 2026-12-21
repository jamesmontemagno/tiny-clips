using System.Reflection;
using System.Xml.Linq;
using TinyClips.App.Services.Studio;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;
using TinyClips.Core.Tests;

namespace TinyClips.App.Tests;

/// <summary>
/// File associations and notification activation in the package manifests.
/// </summary>
public sealed class StudioProjectFileTypeTests
{
    private static readonly XNamespace Uap = "http://schemas.microsoft.com/appx/manifest/uap/windows10";

    public static TheoryData<string> Manifests => ["Package.appxmanifest", "Package.Store.appxmanifest", "Package.Nightly.appxmanifest"];

    private static readonly XNamespace Foundation = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";

    [Theory]
    [MemberData(nameof(Manifests))]
    public void PackageRoutesToastActionsToTheAppNotificationActivator(string manifest)
    {
        XNamespace desktop = "http://schemas.microsoft.com/appx/manifest/desktop/windows10";
        XNamespace com = "http://schemas.microsoft.com/appx/manifest/com/windows10";
        var package = Read(manifest);
        var activation = Assert.Single(package.Descendants(desktop + "ToastNotificationActivation"));
        Assert.Equal("windows.toastNotificationActivation", activation.Parent?.Attribute("Category")?.Value);
        var server = Assert.Single(package.Descendants(com + "ExeServer"));
        Assert.Equal("windows.comServer", server.Parent?.Parent?.Attribute("Category")?.Value);
        Assert.Equal("TinyClips.App.exe", server.Attribute("Executable")?.Value);
        Assert.Equal("----AppNotificationActivated:", server.Attribute("Arguments")?.Value);
        var id = activation.Attribute("ToastActivatorCLSID")?.Value;
        Assert.True(Guid.TryParse(id, out _));
        Assert.Equal(id, server.Element(com + "Class")?.Attribute("Id")?.Value);
    }

    [Fact]
    public void NightlyPackage_DisplaysTheNightlyNameInWindows()
    {
        XNamespace startup = "http://schemas.microsoft.com/appx/manifest/uap/windows10/5";
        const string expected = "Tiny Clips - Nightly";
        var nightly = Read("Package.Nightly.appxmanifest");

        Assert.Equal(expected, nightly.Root!.Element(Foundation + "Properties")!.Element(Foundation + "DisplayName")?.Value);
        Assert.Equal(expected, nightly.Descendants(Uap + "VisualElements").Single().Attribute("DisplayName")?.Value);
        Assert.Equal(expected, nightly.Descendants(startup + "StartupTask").Single().Attribute("DisplayName")?.Value);
    }

    [Fact]
    public void NightlyPackage_InstallsBesideTheRelease_ButIsSignedAsIt()
    {
        var release = Read("Package.appxmanifest").Root!.Element(Foundation + "Identity")!;
        var nightly = Read("Package.Nightly.appxmanifest").Root!.Element(Foundation + "Identity")!;

        // A different name is what lets both packages be installed; the same publisher is what lets
        // the release certificate profile sign it.
        Assert.Equal("Refractored.TinyClips.Nightly", nightly.Attribute("Name")?.Value);
        Assert.NotEqual(release.Attribute("Name")?.Value, nightly.Attribute("Name")?.Value);
        Assert.Equal(release.Attribute("Publisher")?.Value, nightly.Attribute("Publisher")?.Value);
    }

    [Theory]
    [MemberData(nameof(Manifests))]
    public void BothFlavoursOfThePackage_RegisterStudioProjectsAndVideosBesideThePictures(string manifest)
    {
        var associations = Read(manifest).Descendants(Uap + "FileTypeAssociation")
            .Select(association => (
                Name: association.Attribute("Name")?.Value,
                Display: association.Element(Uap + "DisplayName")?.Value,
                Types: association.Descendants(Uap + "FileType").Select(type => type.Value).ToArray()))
            .ToList();

        Assert.Equal(["image", "tinyclipsproject", "tinyclipsvideo"], associations.Select(association => association.Name));
        Assert.Equal("Tiny Clips project", associations[1].Display);
        Assert.Equal([StudioProjectFolder.ProjectFileExtension], associations[1].Types);

        // The pictures are as they were, and are the ones the app takes for pictures.
        Assert.Equal("Tiny Clips Image", associations[0].Display);
        Assert.Equal(ActivatedFile.ImageExtensions, associations[0].Types);
        Assert.Equal("Tiny Clips Studio Video", associations[2].Display);
        Assert.Equal(ActivatedFile.VideoExtensions, associations[2].Types);

        // Each association is an extension of its own, of the kind that opens files.
        Assert.All(
            Read(manifest).Descendants(Uap + "FileTypeAssociation"),
            association => Assert.Equal("windows.fileTypeAssociation", association.Parent?.Attribute("Category")?.Value));
    }

    [Theory]
    [InlineData(@"D:\Saved\My Demo\My Demo.tinyclips", "StudioProject")]
    [InlineData(@"D:\Saved\My Demo\MY DEMO.TINYCLIPS", "StudioProject")]
    [InlineData(@"D:\Pictures\shot.png", "Image")]
    [InlineData(@"D:\Pictures\shot.JPG", "Image")]
    [InlineData(@"D:\Pictures\shot.jpeg", "Image")]
    [InlineData(@"D:\Pictures\shot.webp", "Image")]
    [InlineData(@"D:\Saved\My Demo\screen.mp4", "StudioVideo")]
    [InlineData(@"D:\Saved\My Demo\Screen.MOV", "StudioVideo")]
    [InlineData(@"D:\Saved\My Demo\screen.mp4.txt", "None")]
    [InlineData(@"D:\Saved\My Demo\project.json", "None")]
    [InlineData(@"D:\Saved\My Demo.tinyclips\screen.mp4", "StudioVideo")]
    [InlineData(@"D:\Saved\tinyclips", "None")]
    [InlineData("", "None")]
    [InlineData(null, "None")]
    public void AFileIsToldByItsExtension(string? path, string kind)
    {
        Assert.Equal(kind, ActivatedFile.KindOf(path).ToString());
    }

    [Fact]
    public void OfTheFilesHandedOver_TheFirstTheAppHasAnEditorFor_IsOpened()
    {
        Assert.Equal(
            (ActivatedFileKind.StudioProject, @"D:\b.tinyclips"),
            ActivatedFile.FirstSupported([null, @"D:\a.txt", @"D:\b.tinyclips", @"D:\c.png"]));
        Assert.Equal(
            (ActivatedFileKind.Image, @"D:\c.png"),
            ActivatedFile.FirstSupported([@"D:\c.png", @"D:\b.tinyclips"]));
        Assert.Equal(
            (ActivatedFileKind.StudioVideo, @"D:\My Video.MP4"),
            ActivatedFile.FirstSupported([null, @"D:\a.txt", @"D:\My Video.MP4", @"D:\b.tinyclips"]));
        Assert.Null(ActivatedFile.FirstSupported([@"D:\a.txt", null]));
        Assert.Null(ActivatedFile.FirstSupported([]));
    }

    private static XDocument Read(string manifest)
    {
        using var stream = typeof(StudioProjectFileTypeTests).Assembly.GetManifestResourceStream("PackageManifest." + manifest)
            ?? throw new InvalidOperationException($"{manifest} is not in the test assembly. The project file puts it there.");
        return XDocument.Load(stream);
    }
}

/// <summary>
/// The Studio projects in the tray's recent captures list are read off the thread that asks
/// and mixed in with saved captures by date. The popup itself cannot be pictured.
/// </summary>
public sealed class StudioRecentDraftsTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "TinyClipsAppTests", Guid.NewGuid().ToString("N"));
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 7, 9, 0, 0, TimeSpan.Zero));
    private readonly StudioProjectStore _projects;
    private readonly IStudioProjectStore _store;

    public StudioRecentDraftsTests()
    {
        _projects = new StudioProjectStore(Path.Combine(_directory, "Projects"), _time);
        _store = DispatchProxy.Create<IStudioProjectStore, CountingStore>();
        ((CountingStore)_store).Inner = _projects;
    }

    private int Listings => ((CountingStore)_store).CallsTo(nameof(IStudioProjectStore.ListSummaries));

    [Fact]
    public async Task NothingIsListed_UntilTheProjectsWereRead_AndTheReadIsNotOnTheThreadThatAsks()
    {
        var draft = Record("A draft");
        var drafts = new StudioRecentDrafts(_store);
        var changes = 0;
        drafts.Changed += (_, _) => changes++;

        // Built before anything was read: the popup does not wait for the disk.
        Assert.Empty(drafts.Projects);
        Assert.Empty(drafts.EntriesFor([], 5));
        Assert.Equal(0, Listings);

        // The store keeps its first list until the test lets go of it. The call comes back
        // all the same: the store is read on another thread than the one that asked.
        var counting = (CountingStore)_store;
        counting.HoldTheFirstListOfProjects();
        var read = drafts.ReloadAsync();
        Assert.False(read.IsCompleted);
        Assert.True(counting.FirstListWasRead.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Empty(drafts.Projects);
        counting.HandOverTheFirstListOfProjects();
        await read.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(1, Listings);
        Assert.Equal([draft], drafts.Projects.Select(project => project.Id));
        Assert.Equal([$"studio:{draft}"], drafts.EntriesFor([], 5).Select(entry => entry.Id));
        Assert.Equal(1, changes);

        // Read again and found the same: nobody is told.
        await drafts.ReloadAsync();
        Assert.Equal(2, Listings);
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task DraftsAreMixedInWithTheSavedCapturesByDate_FiveLinesInAll_AndAnExportedProjectIsNotOneOfThem()
    {
        var start = _time.GetUtcNow();
        var oldest = Record("Oldest draft");
        _time.Advance(TimeSpan.FromHours(2));
        var exported = Record("Exported");
        var video = Path.Combine(_directory, "exported.mp4");
        File.WriteAllText(video, "a video");
        _projects.RecordExport(exported, video);
        _time.Advance(TimeSpan.FromHours(2));
        var newest = Record("Newest draft");
        var lost = Record("Lost its recording");
        File.Delete(_projects.GetPaths(lost).ScreenPath);
        RecentCapture[] captures =
        [
            new(@"D:\c5.png", CaptureType.Screenshot, start.AddHours(5)),
            new(video, CaptureType.Video, start.AddHours(3)),
            new(@"D:\c1.gif", CaptureType.Gif, start.AddHours(1)),
            new(@"D:\c0.png", CaptureType.Screenshot, start.AddHours(-1)),
            new(@"D:\c-2.png", CaptureType.Screenshot, start.AddHours(-2)),
        ];
        var drafts = new StudioRecentDrafts(_store);
        await drafts.ReloadAsync();

        var entries = drafts.EntriesFor(captures, 5);

        // The exported project is in the list as its video, which opens it; a project whose
        // recording is gone has nothing to open.
        Assert.Equal(
            ["capture:D:\\c5.png", $"studio:{newest}", $"capture:{video}", "capture:D:\\c1.gif", $"studio:{oldest}"],
            entries.Select(entry => entry.Id));
        Assert.Equal(4, drafts.Projects.Count);
        Assert.Equal(2, drafts.EntriesFor(captures, 2).Count);
    }

    [Fact]
    public async Task AskedForWhileARead_IsUnderWay_ItReadsOnceMore_SoThatTheLastRequestIsNotLost()
    {
        Record("A draft");
        var counting = (CountingStore)_store;
        var drafts = new StudioRecentDrafts(_store);
        counting.HoldTheFirstListOfProjects();

        var first = drafts.ReloadAsync();
        Assert.True(counting.FirstListWasRead.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

        // A draft is recorded while the first read has its list already, and the popup asks again.
        var later = Record("Recorded meanwhile");
        var second = drafts.ReloadAsync();
        Assert.Same(first, second);
        counting.HandOverTheFirstListOfProjects();
        await first.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(2, Listings);
        Assert.Contains(later, drafts.Projects.Select(project => project.Id));
    }

    [Fact]
    public async Task PeriodicProbeReusesInFlightDraftListing()
    {
        Record("Draft");
        var counting = (CountingStore)_store;
        counting.HoldTheFirstListOfProjects();
        var drafts = new StudioRecentDrafts(_store);
        var read = drafts.ReloadAsync();
        Assert.True(counting.FirstListWasRead.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        for (var index = 0; index < 100; index++)
        {
            Assert.Same(read, drafts.ReloadAsync(invalidate: false));
        }

        counting.HandOverTheFirstListOfProjects();
        await read.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(1, Listings);
        Assert.Single(drafts.Projects);
    }

    [Fact]
    public void AnEditorThatHasReadItsProject_IsAReasonToReadTheListsAgain_WhileItsProjectIsOpen()
    {
        // The lists are read when a window opens, a moment before its editor writes down
        // that the project was opened: read then, they have the project where it was.
        var tracker = new StudioProjectTracker();
        var changes = 0;
        tracker.Changed += (_, _) => changes++;

        tracker.MarkRead("a");
        Assert.Equal(0, changes);

        tracker.MarkOpened("a");
        tracker.MarkRead("a");
        Assert.Equal(2, changes);

        tracker.MarkClosed("a");
        tracker.MarkRead("a");
        Assert.Equal(3, changes);
    }

    /// <summary>A finished recording that was never exported, as the recorder leaves it.</summary>
    private string Record(string name)
    {
        var paths = _projects.BeginRecording();
        _projects.CompleteRecording(paths.ProjectId, new StudioProjectCreationRequest(
            name,
            new StudioRecordingSourceInfo(1920, 1080, 10),
            null,
            StudioAnchor.BottomRight,
            new StudioClickOverlay(),
            false,
            "1.9.0"));
        File.WriteAllBytes(paths.ScreenPath, [1, 2, 3]);
        return paths.ProjectId;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A temp folder that stays behind fails no test.
        }
    }

}
