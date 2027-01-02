using System.Text.Json.Nodes;
using SkiaSharp;

namespace TinyClips.Photo.Tests;

public sealed class DraftLibraryTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("tinyclips-");
    private readonly Guid id = Guid.NewGuid();
    private DraftLibrary Library => new(root.FullName);
    private string FileInDraft(string name) => Path.Combine(root.FullName, id.ToString("N"), name);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => root.Delete(recursive: true);

    [Fact]
    public void ReopenPreservesPixelsPathsStyleAndAssetIdentityButNotHistoryOrApproval()
    {
        var session = new PhotoSession(PhotoSceneTests.Protected(SKColors.White));
        var scene = session.Scene;
        var arrow = PhotoTools.Template(scene, EditTool.Arrow) with { Arrow = ArrowShapeOptions.Tapered with { Bend = -.2 } };
        var image = PhotoSceneTests.Source(SKColors.Green);
        var overlay = Layer.Create(PhotoTools.Template(scene, EditTool.Image) with { Bounds = new(130, 40, 30, 20) }, image);
        session.Commit(scene.Put(overlay).Duplicate(overlay, out _).Put(Layer.Create(PhotoTools.Segment(arrow, new(34, 53), new(96, 61), false))));
        Library.Save(id, session.Scene, session.Revision, session.HasReplacement);
        Library.Rename(id, "Edited");
        var reopened = Library.Open(id);
        Assert.False(reopened.CanUndo);
        Assert.Equal(scene.Style, reopened.Scene.Style);
        Assert.Same(reopened.Scene.Layers[4].Image, reopened.Scene.Layers[5].Image);
        Assert.Equal(PhotoRenderer.Encode(session.Scene, new(), Token), PhotoRenderer.Encode(reopened.Scene, new(), Token));
        var oldPreview = Assert.Single(Library.List()).Thumbnail!;
        Assert.Equal(PhotoRenderer.Thumbnail(session.Scene, token: Token), File.ReadAllBytes(oldPreview));

        session.Commit(session.Scene.Replace(image, session.Scene.Propose(image, ReplacementPlacement.KeepPixels)));
        session.Approve(session.Revision);
        Library.Save(id, session.Scene, session.Revision, session.HasReplacement);
        var entry = Assert.Single(Library.List());
        Assert.Equal("Edited", entry.Name);
        Assert.Null(entry.Thumbnail);
        Assert.False(File.Exists(oldPreview));
        Assert.True(Library.Open(id).NeedsReview);
        Assert.False(File.Exists(FileInDraft($"{scene.Source.Id:N}.png")));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(256)]
    public void NewPhotosInheritPaintAndExplicitWidthsButNotAutomaticSizes(int width)
    {
        var large = PhotoScene.Open(PhotoSceneTests.Source(SKColors.White, 1200, 1000));
        var arrow = PhotoTools.Template(large, EditTool.Arrow) with { Color = Color.Black, Thickness = width };
        var label = PhotoTools.Template(large, EditTool.Callout) with { Color = Color.Black };
        var tools = PhotoTools.Remember(PhotoTools.Remember(large.Style.Tools, arrow, 1000), label, 1000);
        var style = large.Style with { Tools = tools };
        Library.SaveStyles([new(Guid.Empty, "", style, 1000), new(id, "Notes", style)]);
        var saved = Library.LoadStyles();
        var source = PhotoSceneTests.Source(SKColors.White);
        var small = PhotoScene.Open(source, saved[0]).Style.Tools;
        var expected = PhotoTools.DefaultStyle(source).Tools;
        Assert.Equal(width, small.Strokes.Arrow.Width);
        Assert.Equal(expected.Strokes.Pen.Width, small.Strokes.Pen.Width);
        Assert.Equal(expected.PointerSize, small.PointerSize);
        Assert.Equal(Color.Black, small.Labels.Rectangle.Color);
        Assert.Equal(expected.Labels.Rectangle.Size, small.Labels.Rectangle.Size);
        Assert.Equal(expected.Labels.Rectangle.Box.Padding, small.Labels.Rectangle.Box.Padding);
        Assert.Equal(style, saved[1].Style);
    }

    [Fact]
    public void GallerySelectionSurvivesReopeningButOlderImageDraftsDontNeedACatalogEntry()
    {
        var edit = new PhotoBackgroundEdit(PhotoSceneTests.Protected(SKColors.White));
        edit.Use(PhotoSceneTests.Source(SKColors.Green), "jade-glass");
        Library.Save(id, edit.Preview, 1, false);
        var saved = Library.Open(id).Scene;
        Assert.Equal("jade-glass", saved.GalleryId);
        using var export = SKBitmap.Decode(PhotoRenderer.Encode(saved, new(), Token));
        Assert.Equal(saved.Visible.Width + 96, export.Width);

        var path = FileInDraft("draft.json");
        var older = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        older.Remove("GalleryId");
        File.WriteAllText(path, older.ToJsonString());
        var restored = Library.Open(id).Scene;
        Assert.Null(restored.GalleryId);
        Assert.Equal(PhotoRenderer.Encode(saved, new(), Token), PhotoRenderer.Encode(restored, new(), Token));
        edit.Use(PhotoSceneTests.Source(SKColors.Red));
        Assert.Null(edit.Preview.GalleryId);
        edit.Select(LookBackdrop.None);
        Assert.Throws<InvalidDataException>(() => Library.Save(id, edit.Preview with { GalleryId = "jade-glass" }, 2, false));
        Assert.NotNull(Library.Open(id).Scene.Backdrop);
    }

    [Fact]
    public void FailedFirstThumbnailLeavesNothingBehindAndUntouchedImageCanRetry()
    {
        var scene = PhotoScene.Open(PhotoSceneTests.Source(SKColors.White));
        var pending = Path.Combine(root.FullName, $"{id:N}.pending");
        Directory.CreateDirectory(Path.Combine(pending, "preview-1.png"));
        var writer = Library;
        var error = Record.Exception(() => writer.Save(id, scene, 1, false));
        Assert.True(error is IOException or UnauthorizedAccessException);
        Assert.False(writer.CleanupDeferred);
        Assert.Empty(root.EnumerateFileSystemInfos());

        Library.Save(id, scene, 1, false);
        Assert.NotNull(Assert.Single(Library.List()).Thumbnail);
        var reopened = Library.Open(id);
        Assert.Empty(reopened.Scene.Layers);
        Assert.Equal(PhotoRenderer.Encode(scene, new(), Token), PhotoRenderer.Encode(reopened.Scene, new(), Token));
    }

    [Fact]
    public void RecoveryRemovesOnlyAbandonedDraftStagingDirectories()
    {
        var pending = root.CreateSubdirectory($"{id:N}.pending");
        File.WriteAllText(Path.Combine(pending.FullName, "draft.json"), "{}");
        var other = root.CreateSubdirectory("other.pending");
        Assert.Empty(Library.List());
        Assert.False(Directory.Exists(pending.FullName));
        Assert.True(Directory.Exists(other.FullName));
    }

    [Fact]
    public void BlockedStagingCleanupKeepsHealthyDraftsVisibleAndRetriesOnNextScan()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows() && Environment.UserName == "root", "Root bypasses directory permissions.");
        Library.Save(id, PhotoScene.Open(PhotoSceneTests.Source(SKColors.White)), 1, false);
        var failedId = Guid.NewGuid();
        var scene = PhotoSceneTests.Protected(SKColors.Red);
        var pending = root.CreateSubdirectory($"{failedId:N}.pending").FullName;
        var file = Path.Combine(pending, $"{scene.Source.Id:N}.png");
        using (var stream = File.Create(file)) DraftFile.WriteAsset(stream, scene.Source);
        Directory.CreateDirectory(Path.Combine(pending, "preview-1.png"));
        var blocked = OperatingSystem.IsWindows() ? file : pending;
        var attributes = File.GetAttributes(blocked);
        File.SetAttributes(blocked, attributes | FileAttributes.ReadOnly);
        var scan = Library;
        try
        {
            var writer = Library;
            var error = Record.Exception(() => writer.Save(failedId, scene, 1, false));
            Assert.True(error is IOException or UnauthorizedAccessException);
            Assert.True(File.Exists(file));
            Assert.True(writer.CleanupDeferred);

            var healthy = Assert.Single(scan.List());
            Assert.True(scan.CleanupDeferred);
            Assert.Equal(id, healthy.Id);
            Assert.NotNull(healthy.Thumbnail);
            Assert.True(File.Exists(file));
        }
        finally { File.SetAttributes(blocked, attributes); }
        Assert.Equal(id, Assert.Single(scan.List()).Id);
        Assert.False(scan.CleanupDeferred);
        Assert.False(Directory.Exists(pending));
    }

    [Fact]
    public void WideLineKeepsItsPixelWidthAndToolStyleAfterUndoRedoAndReopening()
    {
        var scene = PhotoScene.Open(PhotoSceneTests.Source(SKColors.White, 960, 540));
        var session = new PhotoSession(scene, revision: 1);
        var line = PhotoTools.Template(scene, EditTool.Line) with { Color = Color.Black, Thickness = 256 };
        var layer = Layer.Create(PhotoTools.Segment(line, new(200, 270), new(760, 270), false));
        var tools = PhotoTools.Remember(scene.Style.Tools, layer.Mark, 540);
        session.Commit(scene.Put(layer) with { Style = scene.Style with { Tools = tools } });
        Library.Save(id, session.Scene, session.Revision, session.HasReplacement);
        session.Undo();
        Assert.Same(scene, session.Scene);
        session.Redo();
        Library.Save(id, session.Scene, session.Revision, session.HasReplacement);
        var reopened = Library.Open(id);
        Assert.Equal(256, PhotoTools.Template(reopened.Scene, EditTool.Line).Thickness);
        Assert.Equal(layer.Id, Assert.Single(reopened.Scene.Layers).Id);
        using var output = SKBitmap.Decode(PhotoRenderer.Encode(reopened.ForOutput(reopened.Revision), new(), Token));
        Assert.Equal(256, Enumerable.Range(0, output.Height).Count(y => output.GetPixel(480, y) == SKColors.Black));
    }

    [Fact]
    public void InterruptedPublishPreservesLastRevisionHidesOldThumbnailAndCanRetry()
    {
        var scene = PhotoSceneTests.Protected(SKColors.Black);
        Library.Save(id, scene, 1, false);
        var obstruction = Directory.CreateDirectory(FileInDraft("draft.json.pending"));
        var next = scene with { Crop = new(30, 30, 40, 90) };
        var error = Record.Exception(() => Library.Save(id, next, 2, false));
        Assert.True(error is IOException or UnauthorizedAccessException);
        obstruction.Delete();
        Assert.Null(Assert.Single(Library.List()).Thumbnail);
        Assert.Equal(scene.Crop, Library.Open(id).Scene.Crop);
        Library.Save(id, next, 2, false);
        Assert.Throws<InvalidDataException>(() => Library.Save(id, scene, 1, false));
        Assert.Equal(next.Crop, Library.Open(id).Scene.Crop);
        Assert.NotNull(Assert.Single(Library.List()).Thumbnail);
    }

    [Fact]
    public void UnknownAndIncompleteManifestsCannotExposeThumbnailsOrDeleteExternalFiles()
    {
        Library.Save(id, PhotoSceneTests.Protected(SKColors.White), 1, false);
        var external = Path.Combine(root.FullName, "export.png");
        File.Copy(Assert.Single(Library.List()).Thumbnail!, external);
        var path = FileInDraft("draft.json");
        var broken = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        broken["Version"] = 92;
        File.WriteAllText(path, broken.ToJsonString());
        Assert.Throws<InvalidDataException>(() => Library.Open(id));
        Assert.True(Assert.Single(Library.List()).Unreadable);
        broken["Version"] = 1;
        broken.Remove("Replacement");
        File.WriteAllText(path, broken.ToJsonString());
        Assert.Null(Assert.Single(Library.List()).Thumbnail);
        Library.Delete(id);
        Assert.Empty(Library.List());
        Assert.True(File.Exists(external));
    }
}
