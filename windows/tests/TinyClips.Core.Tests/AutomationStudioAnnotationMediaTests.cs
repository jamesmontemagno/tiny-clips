using System.Text.Json.Nodes;
using TinyClips.Core.Automation;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

public sealed class AutomationStudioAnnotationMediaTests
{
    private static readonly StudioOverlaySource Logo = new() { Id = "logo", File = "annotation-0123456789abcdef.png", Width = 40, Height = 10 };

    private static readonly StudioOverlaySource Clip = new()
    {
        Id = "clip", Kind = StudioOverlaySourceKind.Video, File = "annotation-fedcba9876543210.mp4", Width = 32, Height = 64, Duration = 2,
    };

    // native-clip plays source 1 to 9 of a 1920 x 1080 recording; flat-clip plays 0 to 5 of a portrait video.
    private static StudioProject Project() => StudioProjectJson.ReadProject(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "timeline", "two-clips-native-flat.json")));

    private static JsonObject Args(string json) => JsonNode.Parse(json)!.AsObject();

    private static StudioAnnotation Added(StudioProject project, string clipId) =>
        Assert.Single(project.Timeline!.Clips.Single(clip => clip.Id == clipId).Overlays!.Annotations);

    [Fact]
    public void ImageIsAddedAsTheEditorAddsOneThenPlacedSizedAndTimed()
    {
        var project = Project();
        var request = AutomationStudioAnnotationMedia.Parse(project, Args("""
            {"projectId":"p","expectedModifiedAt":"m","expectedRevision":"r","clipId":"native-clip","kind":"image",
             "path":"/Captures/logo.png","start":2,"end":4.5,"x":0.2,"y":0.8,"width":0.5,"opacity":0.4}
            """));
        var (built, annotation) = AutomationStudioAnnotationMedia.Build(project, request, Logo);

        Assert.Equal(StudioOverlaySource.MinimumSchemaVersion, built.SchemaVersion);
        Assert.Same(Logo, Assert.Single(built.OverlaySources!));
        var added = Added(built, "native-clip");
        Assert.Equal(annotation, added);
        Assert.Equal(StudioAnnotationKinds.Image, added.Kind);
        Assert.Equal("logo", added.MediaSourceId);
        Assert.Equal(StudioAnnotationAttach.Frame, added.Attach);
        Assert.Equal((2, 4.5), (added.Start, added.End));
        Assert.Equal((0.2, 0.8), (added.X, added.Y));
        Assert.Equal(0.5, added.Width, 9);
        var model = new StudioEditorModel(built);
        model.SelectClip("native-clip");
        var canvas = StudioCanvasMath.NaturalSize(model.Project);
        Assert.Equal(10.0 / 40 * canvas.Width / canvas.Height, model.MediaHeightPerWidth(0)!.Value, 9);
        Assert.Equal(0.5 * model.MediaHeightPerWidth(0)!.Value, added.Height, 9);
        Assert.Equal(0.4, added.MediaOpacity!.Value, 9);
        Assert.Empty(built.Timeline!.Clips.Single(clip => clip.Id == "flat-clip").Overlays?.Annotations ?? []);

        var result = AutomationStudioAnnotationMedia.Result(built, request, annotation);
        Assert.Equal(["projectId", "clipId", "annotationId", "sourceId", "kind", "start", "end", "modifiedAt", "revision"],
            result.Select(item => item.Key));
        Assert.Equal(added.Id, (string)result["annotationId"]!);
        Assert.Equal("logo", (string)result["sourceId"]!);
        Assert.Equal(AutomationStudioTimeline.Revision(built), (string)result["revision"]!);
        Assert.DoesNotContain("/Captures", result.ToJsonString());
    }

    [Fact]
    public void VideoOnTheScreenKeepsItsShapeAndDefaultsToItsLengthOnTheClip()
    {
        var project = Project();
        var request = AutomationStudioAnnotationMedia.Parse(project, Args("""
            {"projectId":"p","expectedModifiedAt":"m","expectedRevision":"r","clipId":"flat-clip","kind":"video",
             "path":"/Captures/clip.mp4","attach":"screen","width":1,"mediaStart":0.5,"mediaLoop":true}
            """));
        Assert.Equal(0, request.Start);
        var (built, _) = AutomationStudioAnnotationMedia.Build(project, request, Clip);

        var added = Added(built, "flat-clip");
        Assert.Equal(StudioAnnotationKinds.Video, added.Kind);
        Assert.Equal(StudioAnnotationAttach.Screen, added.Attach);
        Assert.Equal(Clip, Assert.Single(built.OverlaySources!));
        Assert.Equal(StudioOverlaySource.MinimumSchemaVersion, built.SchemaVersion);
        Assert.Equal(0.5, added.MediaStart!.Value, 9);
        Assert.True(added.MediaLoop);
        // It lasts while the rest of the video, from half a second in, plays.
        Assert.Equal(0, added.Start);
        Assert.Equal(1.5, added.End, 9);
        Assert.Null(added.MediaOpacity);
        // The portrait screen source is 1080 x 1920; as wide as it can be, the video is as tall as the screen.
        var model = new StudioEditorModel(built);
        model.SelectClip("flat-clip");
        var ratio = model.MediaHeightPerWidth(0)!.Value;
        Assert.Equal(64.0 / 32 * 1080 / 1920, ratio, 9);
        Assert.Equal(Math.Min(1, 1 / ratio), added.Width, 9);
        Assert.Equal(added.Width * ratio, added.Height, 9);
    }

    [Fact]
    public void ClipsOfALegacyRecordingAreTheOnesTimelineDiscoveryReports()
    {
        var legacy = StudioProjectJson.ReadProject("""
            { "id": "p", "sources": { "screen": { "width": 640, "height": 480, "duration": 8 } } }
            """);
        var paths = new StudioProjectPaths("p", ".", "project.json", "screen.mp4", null, "events.json", "poster.jpg");
        var clipId = (string)AutomationStudioTimeline.Describe(legacy, paths)["clips"]![0]!["clipId"]!;
        var request = AutomationStudioAnnotationMedia.Parse(legacy, new JsonObject
        {
            ["projectId"] = "p", ["expectedModifiedAt"] = "m", ["expectedRevision"] = "r",
            ["clipId"] = clipId, ["kind"] = "image", ["path"] = "/Captures/logo.png",
        });
        Assert.Equal((0, null, 0.5, 0.5, AutomationStudioAnnotationMedia.DefaultWidth),
            (request.Start, request.End, request.X, request.Y, request.Width));

        var (built, _) = AutomationStudioAnnotationMedia.Build(StudioTimelineEditing.ToTimelineProject(legacy), request, Logo);
        var added = Added(built, clipId);
        Assert.Equal(StudioEditorModel.NewAnnotationDuration, added.End - added.Start, 9);
        Assert.Equal(AutomationStudioAnnotationMedia.DefaultWidth, added.Width, 9);
    }

    [Theory]
    [InlineData("""{"clipId":"missing","kind":"image"}""", "not_found")]
    [InlineData("""{"clipId":"native-clip","kind":"gif"}""", "invalid_params")]
    [InlineData("""{"clipId":"native-clip","kind":"image","color":"red"}""", "invalid_params")]
    [InlineData("""{"clipId":"native-clip","kind":"image","mediaStart":0}""", "invalid_params")]
    [InlineData("""{"clipId":"native-clip","kind":"image","mediaLoop":false}""", "invalid_params")]
    [InlineData("""{"clipId":"native-clip","kind":"video","mediaLoop":1}""", "invalid_params")]
    [InlineData("""{"clipId":"native-clip","kind":"video","mediaStart":-1}""", "invalid_params")]
    [InlineData("""{"clipId":"native-clip","kind":"image","start":0.5}""", "invalid_params")]
    [InlineData("""{"clipId":"native-clip","kind":"image","start":8.95}""", "invalid_params")]
    [InlineData("""{"clipId":"native-clip","kind":"image","start":2,"end":2.05}""", "invalid_params")]
    [InlineData("""{"clipId":"native-clip","kind":"image","end":9.5}""", "invalid_params")]
    [InlineData("""{"clipId":"native-clip","kind":"image","x":1.5}""", "invalid_params")]
    [InlineData("""{"clipId":"native-clip","kind":"image","width":0}""", "invalid_params")]
    [InlineData("""{"clipId":"native-clip","kind":"image","opacity":"half"}""", "invalid_params")]
    [InlineData("""{"clipId":"native-clip","kind":"image","attach":"window"}""", "invalid_params")]
    public void RequestsAreCheckedAgainstTheClipBeforeAnyCopy(string json, string code)
    {
        var parameters = Args(json);
        parameters["projectId"] = "p";
        parameters["expectedModifiedAt"] = "m";
        parameters["expectedRevision"] = "r";
        parameters["path"] = "/Captures/media.png";
        var error = Assert.Throws<AutomationException>(() => AutomationStudioAnnotationMedia.Parse(Project(), parameters));
        Assert.Equal(code, error.Code);
        if (code == "not_found") Assert.Equal("No timeline clip with ID missing.", error.Message);
    }

    [Fact]
    public void ClipEdgesAreAllowed()
    {
        var request = AutomationStudioAnnotationMedia.Parse(Project(), Args("""
            {"projectId":"p","expectedModifiedAt":"m","expectedRevision":"r","clipId":"native-clip","kind":"image",
             "path":"/Captures/logo.png","start":8.9,"end":9}
            """));
        var (built, _) = AutomationStudioAnnotationMedia.Build(Project(), request, Logo);
        var added = Added(built, "native-clip");
        Assert.Equal(8.9, added.Start, 9);
        Assert.Equal(9, added.End, 9);
    }

    [Fact]
    public void VideoMustStartBeforeItsLastTenthOfASecond()
    {
        var parameters = Args("""
            {"projectId":"p","expectedModifiedAt":"m","expectedRevision":"r","clipId":"native-clip","kind":"video",
             "path":"/Captures/clip.mp4","mediaStart":1.95}
            """);
        var late = AutomationStudioAnnotationMedia.Parse(Project(), parameters);
        Assert.Equal("invalid_params", Assert.Throws<AutomationException>(() =>
            AutomationStudioAnnotationMedia.Build(Project(), late, Clip)).Code);
        Assert.Equal("invalid_params", Assert.Throws<AutomationException>(() =>
            AutomationStudioAnnotationMedia.Build(Project(), late with { MediaStart = null }, Logo)).Code);
        parameters["mediaStart"] = 1.9;
        var (built, _) = AutomationStudioAnnotationMedia.Build(Project(), AutomationStudioAnnotationMedia.Parse(Project(), parameters), Clip);
        Assert.Equal(1.9, Added(built, "native-clip").MediaStart!.Value, 9);
    }

    [Fact]
    public void OnlyRegularFilesOfTheRightKindInACaptureFolderOrTheLibraryAreEligible()
    {
        var root = Directory.CreateTempSubdirectory("tinyclips-annotation-media-");
        try
        {
            // The real path, as the temporary folder may be behind a link (as /var is on macOS).
            var real = StudioExportTarget.ResolvePath(root.FullName);
            var library = Directory.CreateDirectory(Path.Combine(real, "library")).FullName;
            var image = Path.Combine(library, "Logo.PNG");
            var video = Path.Combine(library, "Clip.m4v");
            var outside = Path.Combine(real, "Elsewhere.png");
            File.WriteAllBytes(image, [0]);
            File.WriteAllBytes(video, [0]);
            File.WriteAllBytes(outside, [0]);
            Assert.Equal(image, AutomationStudioAnnotationMedia.ResolvePath(image, StudioOverlaySourceKind.Image, [library], []));
            Assert.Equal(video, AutomationStudioAnnotationMedia.ResolvePath(video, StudioOverlaySourceKind.Video, [library], []));
            Assert.Equal(outside, AutomationStudioAnnotationMedia.ResolvePath(outside, StudioOverlaySourceKind.Image, [library], [outside]));

            var refused = Assert.Throws<AutomationException>(() =>
                AutomationStudioAnnotationMedia.ResolvePath(outside, StudioOverlaySourceKind.Image, [library], []));
            Assert.Equal("not_found", refused.Code);
            Assert.Equal("Choose a regular image directly in a configured capture folder or the Clips Library.", refused.Message);
            Assert.Equal("not_found", Assert.Throws<AutomationException>(() => AutomationStudioAnnotationMedia.ResolvePath(
                Path.Combine(library, "Missing.png"), StudioOverlaySourceKind.Image, [library], [])).Code);
            Assert.Equal("not_found", Assert.Throws<AutomationException>(() => AutomationStudioAnnotationMedia.ResolvePath(
                Path.Combine(library, "Nested", "Logo.png"), StudioOverlaySourceKind.Image, [library], [])).Code);
            Assert.Equal("invalid_params", Assert.Throws<AutomationException>(() =>
                AutomationStudioAnnotationMedia.ResolvePath(video, StudioOverlaySourceKind.Image, [library], [])).Code);
            Assert.Equal("invalid_params", Assert.Throws<AutomationException>(() =>
                AutomationStudioAnnotationMedia.ResolvePath(image, StudioOverlaySourceKind.Video, [library], [])).Code);
            Assert.Equal("invalid_params", Assert.Throws<AutomationException>(() =>
                AutomationStudioAnnotationMedia.ResolvePath("Logo.png", StudioOverlaySourceKind.Image, [library], [])).Code);
            Assert.Equal("invalid_params", Assert.Throws<AutomationException>(() =>
                AutomationStudioAnnotationMedia.ResolvePath(Path.ChangeExtension(image, ".gif"), StudioOverlaySourceKind.Image, [library], [])).Code);

            var link = Path.Combine(library, "Linked.png");
            try
            {
                File.CreateSymbolicLink(link, outside);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Assert.Skip($"This account may not make a symbolic link, so there is none to refuse: {ex.Message}");
            }
            Assert.Equal("not_found", Assert.Throws<AutomationException>(() =>
                AutomationStudioAnnotationMedia.ResolvePath(link, StudioOverlaySourceKind.Image, [library], [link])).Code);
        }
        finally { root.Delete(recursive: true); }
    }
}

public sealed class StudioAnnotationMediaStoreTests : StudioProjectFolderTestBase
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Media(string name, string content = "media")
    {
        var path = Path.Combine(Outside, name);
        File.WriteAllText(path, content);
        return path;
    }

    // Stands in for the video importer, which needs Media Foundation: copies under a content name.
    private static Func<string, string, CancellationToken, StudioOverlaySource> FakeVideo(double duration = 2, Action? during = null) =>
        (copy, staging, _) =>
        {
            during?.Invoke();
            var name = "annotation-" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(copy)))[..16] + ".mp4";
            File.Copy(copy, Path.Combine(staging, name));
            return new() { Id = Guid.NewGuid().ToString("D"), Kind = StudioOverlaySourceKind.Video, File = name, Width = 32, Height = 64, Duration = duration };
        };

    private static AutomationAnnotationMediaRequest Request(StudioProject project, string kind, string path, double? mediaStart = null)
    {
        var parameters = new JsonObject
        {
            ["projectId"] = project.Id, ["expectedModifiedAt"] = "m", ["expectedRevision"] = "r",
            ["clipId"] = StudioTimelineEditing.ToTimelineProject(project).Timeline!.Clips[0].Id, ["kind"] = kind, ["path"] = path,
        };
        if (mediaStart is { } start) parameters["mediaStart"] = start;
        return AutomationStudioAnnotationMedia.Parse(project, parameters);
    }

    private string[] AddedFiles(string projectId) =>
        Names(Store.GetPaths(projectId).ProjectDirectory).Where(name => name.StartsWith("annotation-", StringComparison.Ordinal)
            || name.StartsWith(".import-", StringComparison.Ordinal)).ToArray();

    [Fact]
    public async Task ImageGivesALegacyRecordingItsTimelineAndIsInstalledWithTheManifestThatNamesIt()
    {
        var project = Store.Load(MakeProject(camera: false));
        using var bitmap = new SkiaSharp.SKBitmap(40, 10);
        bitmap.Erase(SkiaSharp.SKColors.Orange);
        using var encoded = SkiaSharp.SKImage.FromBitmap(bitmap).Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        var path = Path.Combine(Outside, "Logo.png");
        File.WriteAllBytes(path, encoded.ToArray());
        var request = Request(project, "image", path);

        using var prepared = await Store.StageAnnotationMediaAsync(project, path, StudioOverlaySourceKind.Image,
            StudioMediaFileIdentity.Capture(path), Token);
        Assert.Equal((40, 10), (prepared.Source.Width, prepared.Source.Height));
        Assert.DoesNotContain(AddedFiles(project.Id), name => name.StartsWith("annotation-", StringComparison.Ordinal));
        var (proposal, annotation) = AutomationStudioAnnotationMedia.Build(prepared.Edit.BaseProject, request, prepared.Source);
        var saved = prepared.Edit.Commit(proposal, Token);

        var loaded = Store.Load(project.Id);
        Assert.Equal(StudioOverlaySource.MinimumSchemaVersion, loaded.SchemaVersion);
        var registered = Assert.Single(loaded.OverlaySources!);
        Assert.Equal(prepared.Source.Id, registered.Id);
        Assert.True(prepared.Source.IsSameMedia(registered));
        Assert.Equal(annotation.Id, Assert.Single(loaded.Timeline!.Clips[0].Overlays!.Annotations).Id);
        Assert.Equal([prepared.Source.File], AddedFiles(project.Id));
        Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(Path.Combine(Store.GetPaths(project.Id).ProjectDirectory, prepared.Source.File)));
        Assert.Equal(AutomationStudioTimeline.Revision(loaded), (string)AutomationStudioAnnotationMedia.Result(saved, request, annotation)["revision"]!);
    }

    [Fact]
    public async Task VideoIsRegisteredWithItsLength()
    {
        var project = Store.Load(MakeProject(camera: false));
        var path = Media("Clip.mp4");
        using var prepared = await Store.StageAnnotationMediaAsync(project, path, StudioOverlaySourceKind.Video,
            StudioMediaFileIdentity.Capture(path), Token, FakeVideo());
        var request = Request(project, "video", path, mediaStart: 0.5);
        var (proposal, annotation) = AutomationStudioAnnotationMedia.Build(prepared.Edit.BaseProject, request, prepared.Source);
        prepared.Edit.Commit(proposal, Token);

        var loaded = Store.Load(project.Id);
        var source = Assert.Single(loaded.OverlaySources!);
        Assert.Equal((StudioOverlaySourceKind.Video, 2.0), (source.Kind, source.Duration));
        var added = Assert.Single(loaded.Timeline!.Clips[0].Overlays!.Annotations);
        Assert.Equal((annotation.Id, source.Id, 0.5), (added.Id, added.MediaSourceId, added.MediaStart!.Value));
        Assert.Equal([source.File], AddedFiles(project.Id));
    }

    [Fact]
    public async Task AStaleProjectRefusesTheEditAndLeavesNoFileBehind()
    {
        var project = Store.Load(MakeProject(camera: false));
        var path = Media("Clip.mp4");
        var prepared = await Store.StageAnnotationMediaAsync(project, path, StudioOverlaySourceKind.Video,
            StudioMediaFileIdentity.Capture(path), Token, FakeVideo());
        var (proposal, _) = AutomationStudioAnnotationMedia.Build(prepared.Edit.BaseProject, Request(project, "video", path), prepared.Source);
        var manifest = Store.GetPaths(project).ProjectJsonPath;
        File.AppendAllText(manifest, " ");
        var changed = File.ReadAllBytes(manifest);

        Assert.Throws<StudioProjectStaleException>(() => prepared.Edit.Commit(proposal, Token));
        prepared.Dispose();
        Assert.Equal(changed, File.ReadAllBytes(manifest));
        Assert.Empty(AddedFiles(project.Id));
        Assert.Equal(1, Store.Load(project.Id).SchemaVersion);
    }

    [Fact]
    public async Task AVideoStartTooLateIsRefusedAfterProbingAndLeavesNoFileBehind()
    {
        var project = Store.Load(MakeProject(camera: false));
        var path = Media("Clip.mp4");
        using (var prepared = await Store.StageAnnotationMediaAsync(project, path, StudioOverlaySourceKind.Video,
            StudioMediaFileIdentity.Capture(path), Token, FakeVideo(duration: 1)))
        {
            Assert.Equal("invalid_params", Assert.Throws<AutomationException>(() => AutomationStudioAnnotationMedia.Build(
                prepared.Edit.BaseProject, Request(project, "video", path, mediaStart: 0.95), prepared.Source)).Code);
        }
        Assert.Empty(AddedFiles(project.Id));
        Assert.Equal(1, Store.Load(project.Id).SchemaVersion);
    }

    [Fact]
    public async Task AFileReplacedBeforeOrChangedDuringStagingIsRefused()
    {
        var project = Store.Load(MakeProject(camera: false));
        var path = Media("Clip.mp4");
        var expected = StudioMediaFileIdentity.Capture(path);
        await Assert.ThrowsAsync<StudioMediaFileChangedException>(() => Store.StageAnnotationMediaAsync(project, path,
            StudioOverlaySourceKind.Video, expected, Token, FakeVideo(during: () => File.AppendAllText(path, "more"))));
        Assert.Empty(AddedFiles(project.Id));

        expected = StudioMediaFileIdentity.Capture(path);
        var time = File.GetLastWriteTimeUtc(path);
        File.Move(path, path + ".original");
        File.WriteAllText(path, "mediamore");
        File.SetLastWriteTimeUtc(path, time);
        var imports = 0;
        await Assert.ThrowsAsync<StudioMediaFileChangedException>(() => Store.StageAnnotationMediaAsync(project, path,
            StudioOverlaySourceKind.Video, expected, Token, FakeVideo(during: () => imports++)));
        Assert.Equal(0, imports);
        Assert.Empty(AddedFiles(project.Id));
        Assert.Equal(1, Store.Load(project.Id).SchemaVersion);
    }
}
