using System.Text.Json.Nodes;
using TinyClips.App;
using TinyClips.Core.Automation;
using TinyClips.Core.Studio;

namespace TinyClips.App.Tests;

public sealed class StudioTimelineAutomationTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("tinyclips-agent-timeline-");
    private readonly StudioProjectStore _store;
    private readonly AutomationClientStore _clients;
    private readonly string _library;
    private readonly string _video;
    private readonly string _id;
    private readonly AutomationClient _client;
    private readonly string _token;

    public StudioTimelineAutomationTests()
    {
        _library = _root.CreateSubdirectory("Library").FullName;
        _store = new StudioProjectStore(Path.Combine(_root.FullName, "Projects"));
        _clients = new AutomationClientStore(Path.Combine(_root.FullName, "clients.json"));
        (_client, _token) = _clients.Add("Timeline tests", ["read", "edit", "record"]);
        _video = Path.Combine(_library, "portrait.mp4");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Timeline", "flat.mp4"), _video);
        _id = _store.GetOrCreateFlatProject(_video, new StudioRecordingSourceInfo(32, 64, 1, 60), "test").Id;
    }

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void AnnotationPatchKeepsTwoGradientsAndAllowsClearingOne()
    {
        var patch = JsonNode.Parse("""
            {"overlays":{"annotations":[{"kind":"star","start":0,"end":0.5,"style":"lagoon",
              "strokeGradient":{"start":"#123456","end":"#654321","angle":360},
              "fillGradient":{"start":"#FFFF00","end":"#123456","angle":null}}]}}
            """)!.AsObject();
        var project = StudioTimelineAutomation.PatchProject(_store.Load(_id), patch);
        var item = Assert.Single(project.Overlays.Annotations);
        Assert.Equal(360d, item.StrokeGradient!.Angle);
        Assert.Null(item.FillGradient!.Angle);
        Assert.Equal(0.35, item.ShapeFillOpacity);
        patch["overlays"]!["annotations"]![0]!["strokeGradient"] = null;
        var after = Assert.Single(StudioTimelineAutomation.PatchProject(project, patch).Overlays.Annotations);
        Assert.Null(after.StrokeGradient);
        Assert.Equal(StudioAnnotationStyle.Lagoon, after.Style);
        Assert.Equal(item.FillGradient, after.FillGradient);
    }

    [Fact]
    public void MarkGradientPatchReplacesAngleWithAutoWithoutDisturbingTheOtherPaint()
    {
        static JsonObject Patch(string shape) => new()
        {
            ["canvas"] = new JsonObject { ["markDefaults"] = new JsonObject { ["shape"] = JsonNode.Parse(shape) } },
        };
        var project = StudioTimelineAutomation.PatchProject(_store.Load(_id), Patch("""
            {"strokeGradient":{"start":"#123456","end":"#654321","angle":90},
             "fillGradient":{"start":"#FFFFFF","end":"#ABCDEF","angle":180}}
            """));
        var changed = StudioTimelineAutomation.PatchProject(project, Patch("""{"strokeGradient":{"start":"#FF0000","end":"#0000FF"}}"""));
        var shape = changed.Canvas.MarkDefaults!.Shape!;
        Assert.Equal("#FF0000", shape.StrokeGradient!.Start);
        Assert.Null(shape.StrokeGradient.Angle);
        Assert.Equal(project.Canvas.MarkDefaults!.Shape!.FillGradient, shape.FillGradient);
        var cleared = StudioTimelineAutomation.PatchProject(changed, Patch("""{"fillGradient":null}"""));
        Assert.Null(cleared.Canvas.MarkDefaults!.Shape!.FillGradient);
        Assert.Equal(shape.StrokeGradient, cleared.Canvas.MarkDefaults.Shape.StrokeGradient);
    }

    [Fact]
    public async Task RecordingEditsUseTheClipAndTheWholeManifestRevision()
    {
        var draft = _store.Load(CreateTake(_store.Load(_id)));
        var source = Assert.Single(draft.MediaSources!);
        var sources = source.Sources with { Events = "clicks.json" };
        File.WriteAllText(_store.GetPaths(draft with { Sources = sources }).EventsPath,
            StudioProjectJson.WriteEvents(new() { Clicks = [new() { T = 0.5, X = 0.3, Y = 0.4 }] }));
        var clip = Assert.Single(draft.Timeline!.Clips) with
        {
            Audio = new() { Muted = true },
            Edits = new() { TrimStart = 0.25 },
            Camera = null,
        };
        _store.Save(draft with
        {
            MediaSources = [source with { Sources = sources }],
            Timeline = draft.Timeline with { Clips = [clip] },
        });
        var current = _store.Load(draft.Id);
        var read = StudioTimelineAutomation.ProjectResult(current);
        Assert.Equal(4, read["project"]!["schemaVersion"]!.GetValue<int>());
        Assert.True(read["project"]!["audio"]!["muted"]!.GetValue<bool>());
        Assert.Equal(0.25, read["project"]!["edits"]!["trimStart"]!.GetValue<double>());
        Assert.Equal(AutomationStudioTimeline.Revision(current), read["revision"]!.GetValue<string>());
        var suggestions = StudioTimelineAutomation.SuggestZooms(current, _store);
        Assert.Equal(1, suggestions["count"]!.GetValue<int>());

        var args = new JsonObject
        {
            ["projectId"] = draft.Id,
            ["expectedModifiedAt"] = read["project"]!["modifiedAt"]!.DeepClone(),
            ["expectedRevision"] = read["revision"]!.DeepClone(),
            ["patch"] = JsonNode.Parse("""{"canvas":{"padding":0.12},"audio":{"volume":0.4},"edits":{"trimEnd":0.9}}"""),
        };
        args["patch"]!["zooms"] = suggestions["suggestions"]!.DeepClone();
        args["patch"]!["overlays"] = JsonNode.Parse("""{"cursor":{"clickBounce":true,"clickBounceStyle":"spring","clickBounceAmount":0.6},"clicks":{"style":"confetti","color":"#22AA00","duration":0.9}}""");
        foreach (var bad in new[]
        {
            """{"cursor":{"clickBounce":1}}""", """{"clicks":{"duration":-1}}""", """{"clicks":{"color":"red"}}""",
            """{"cursor":{"clickBounceStyle":"swirl"}}""", """{"cursor":{"clickBounceStyle":2}}""",
            """{"cursor":{"clickBounceAmount":0.05}}""", """{"cursor":{"clickBounceAmount":0.9}}""", """{"cursor":{"clickBounceAmount":"big"}}""",
            """{"clicks":{"style":"sparkle"}}""", """{"clicks":{"style":true}}""",
        })
        {
            Assert.Equal("invalid_params", Assert.Throws<AutomationException>(() =>
                StudioTimelineAutomation.PatchProject(current, new() { ["overlays"] = JsonNode.Parse(bad) })).Code);
        }
        var service = Service();
        var request = new TimelineRequest("studio.project.edit", _client.Id, _client.Name, args);
        var token = TestContext.Current.CancellationToken;
        var result = await service.ExecuteAsync(request, null, token);
        var saved = _store.Load(draft.Id);
        var edited = Assert.Single(saved.Timeline!.Clips);
        Assert.Equal(4, saved.SchemaVersion);
        Assert.Equal(clip.Id, edited.Id);
        Assert.Equal(clip.SourceId, edited.SourceId);
        Assert.Equal(0.12, saved.Canvas.Padding);
        Assert.Equal(0.25, edited.Edits.TrimStart);
        Assert.Equal(0.9, edited.Edits.TrimEnd);
        Assert.True(edited.Audio!.Muted);
        Assert.Equal(0.4, edited.Audio.Volume);
        Assert.True(edited.Overlays!.Cursor.ClickBounce);
        Assert.Equal(StudioClickBounceStyle.Spring, edited.Overlays.Cursor.ClickBounceStyle);
        Assert.Equal(0.6, edited.Overlays.Cursor.ClickBounceAmount);
        Assert.Equal(StudioClickStyle.Confetti, edited.Overlays.Clicks.Style);
        Assert.Equal("#22AA00", edited.Overlays.Clicks.Color);
        Assert.Equal(0.9, edited.Overlays.Clicks.Duration);
        Assert.Null(edited.Camera);
        Assert.Equal(0.3, Assert.Single(edited.Zooms!).Focus.X);
        Assert.Empty(saved.Zooms);
        Assert.False(saved.Audio.Muted);
        Assert.Equal(0.4, result["project"]!["audio"]!["volume"]!.GetValue<double>());
        Assert.Equal(AutomationStudioTimeline.Revision(saved), result["revision"]!.GetValue<string>());
        args["expectedModifiedAt"] = AutomationStudioTimeline.ModifiedAt(saved);
        var stale = await Assert.ThrowsAsync<AutomationException>(() => service.ExecuteAsync(request, null, token));
        Assert.Equal("conflict", stale.Code);
    }

    [Fact]
    public void RecordingEditsKeepImageOverlaysAndTheirRegistry()
    {
        var draft = _store.Load(CreateTake(_store.Load(_id)));
        var source = Assert.Single(draft.MediaSources!);
        var sources = source.Sources with { Events = "clicks.json" };
        File.WriteAllText(_store.GetPaths(draft with { Sources = sources }).EventsPath,
            StudioProjectJson.WriteEvents(new() { Clicks = [new() { T = 0.5, X = 0.3, Y = 0.4 }] }));
        var image = new StudioOverlaySource
        {
            Id = "logo", Kind = StudioOverlaySourceKind.Image, File = "annotation-logo.png", Width = 40, Height = 10,
        };
        var badge = new StudioAnnotation
        {
            Id = "badge", Kind = StudioAnnotationKinds.Image, MediaSourceId = image.Id, Attach = StudioAnnotationAttach.Frame,
            Start = 0, End = 0.5, X = 0.5, Y = 0.5, Width = 0.25, Height = 0.1,
        };
        var clip = Assert.Single(draft.Timeline!.Clips);
        var project = draft with
        {
            MediaSources = [source with { Sources = sources }],
            OverlaySources = [image],
            Timeline = draft.Timeline with
            {
                Clips = [clip with { Overlays = (clip.Overlays ?? draft.Overlays) with { Annotations = [badge] } }],
            },
        };
        Assert.NotNull(StudioTimelineProjection.SingleRecording(project));

        var patched = StudioTimelineAutomation.PatchProject(project, new()
        {
            ["zooms"] = new JsonArray(),
            ["overlays"] = JsonNode.Parse("""{"cursor":{"clickBounce":true}}"""),
        });
        Assert.Equal(4, patched.SchemaVersion);
        Assert.Equal("logo", Assert.Single(patched.OverlaySources!).Id);
        var edited = Assert.Single(patched.Timeline!.Clips);
        Assert.Empty(edited.Zooms!);
        Assert.True(edited.Overlays!.Cursor.ClickBounce);
        Assert.Equal("logo", Assert.Single(edited.Overlays.Annotations).MediaSourceId);
        Assert.Equal("logo", StudioTimelineAutomation.ProjectNode(patched)["overlaySources"]![0]!["id"]!.GetValue<string>());
        Assert.Equal(1, StudioTimelineAutomation.SuggestZooms(project, _store)["count"]!.GetValue<int>());
    }

    [Fact]
    public async Task AnnotationMediaRequestsAreCheckedBeforeAnythingIsCopied()
    {
        var outside = Path.Combine(_root.FullName, "Logo.png");
        File.WriteAllBytes(outside, [0]);
        var timeline = new StudioTimelineAutomation(_store, _ => null,
            path => AutomationStudioTimeline.ResolveImportPath(path, [_library], []),
            request => request.RequireAccess(true, _clients),
            resolveAnnotationMediaPath: (path, kind) => AutomationStudioAnnotationMedia.ResolvePath(path, kind, [_library], []));
        var token = TestContext.Current.CancellationToken;
        var lane = await timeline.ExecuteAsync(new("studio.timeline.get", _client.Id, _client.Name, new JsonObject { ["projectId"] = _id }), null, token);
        var args = Tokens(lane);
        args["clipId"] = lane["clips"]![0]!["clipId"]!.DeepClone();
        args["kind"] = "image";
        args["path"] = outside;
        async Task<AutomationException> Refused(StudioTimelineAutomation service, Action<JsonObject> change)
        {
            var parameters = (JsonObject)args.DeepClone();
            change(parameters);
            return await Assert.ThrowsAsync<AutomationException>(() => service.ExecuteAsync(
                new(AutomationStudioAnnotationMedia.Command, _client.Id, _client.Name, parameters), null, token));
        }

        var elsewhere = await Refused(timeline, _ => { });
        Assert.Equal("not_found", elsewhere.Code);
        Assert.DoesNotContain(_root.FullName, elsewhere.Message);
        Assert.Equal("not_found", (await Refused(timeline, parameters => parameters["clipId"] = "missing")).Code);
        Assert.Equal("invalid_params", (await Refused(timeline, parameters => parameters["mediaLoop"] = true)).Code);
        Assert.Equal("invalid_params", (await Refused(timeline, parameters => parameters["path"] = Path.ChangeExtension(outside, ".mov"))).Code);
        Assert.Equal("conflict", (await Refused(timeline, parameters => parameters["expectedRevision"] = "stale")).Code);
        Assert.Equal("not_supported", (await Refused(Service(), _ => { })).Code);

        var unchanged = _store.Load(_id);
        Assert.Equal(1, unchanged.SchemaVersion);
        Assert.Null(unchanged.OverlaySources);
        Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(_store.GetPaths(unchanged).ProjectDirectory),
            entry => Path.GetFileName(entry).StartsWith("annotation-", StringComparison.Ordinal)
                || Path.GetFileName(entry).StartsWith(".import-", StringComparison.Ordinal));
    }

    [Fact]
    public void RecordingCaptionsRespectTrimAndNeverTargetAnAssembly()
    {
        var project = _store.Load(CreateTake(_store.Load(_id)));
        var clip = Assert.Single(project.Timeline!.Clips) with { Edits = new() { TrimStart = 0.25 } };
        project = project with { Timeline = project.Timeline with { Clips = [clip] } };
        var source = StudioTimelineAutomation.RequireRecording(project);
        var contents = StudioCaptionFiles.Read("1\n00:00:00,100 --> 00:00:00,500\nHello\n",
            StudioCaptionTiming.EditedVideo, StudioTimeMap.FromProject(source));
        var saved = _store.Save(StudioTimelineAutomation.WithRecordingCaptions(project, new() { Cues = contents.Cues }));
        Assert.Empty(saved.Captions.Cues);
        Assert.Equal(0.35, Assert.Single(saved.Timeline!.Clips[0].Captions!.Cues).Start, 6);
        Assert.Equal("Hello", StudioTimelineAutomation.ProjectNode(saved)["captions"]!["cues"]![0]!["text"]!.GetValue<string>());
        Assert.Equal(0.1, Assert.Single(StudioCaptionResolver.Resolve(StudioTimelineAutomation.RequireRecording(saved))).Start, 6);

        var assembly = saved with { Timeline = new() { Clips = [clip, clip with { Id = "second" }] } };
        Assert.Equal("not_supported", Assert.Throws<AutomationException>(() =>
            StudioTimelineAutomation.WithRecordingCaptions(assembly, new())).Code);
        Assert.Equal("not_supported", Assert.Throws<AutomationException>(() =>
            StudioTimelineAutomation.SuggestZooms(assembly, _store)).Code);
        Assert.Equal("not_supported", Assert.Throws<AutomationException>(() =>
            StudioTimelineAutomation.PatchProject(assembly, new() { ["zooms"] = new JsonArray() })).Code);
        Assert.Equal("invalid_params", Assert.Throws<AutomationException>(() =>
            StudioTimelineAutomation.PatchProject(saved, new() { ["timeline"] = new JsonObject() })).Code);
    }

    [Fact]
    public async Task PairedClientImportsAndEditsWithFreshTokensWithoutChangingTheOriginal()
    {
        var timeline = Service();
        var handler = new HostAdapter(timeline);
        var host = new AutomationHost(AutomationContract.Default, _clients, null, handler, handler, () => true);
        Task<AutomationResponse> Call(string command, JsonObject parameters) => host.HandleAsync(new AutomationRequest
        {
            Command = command, Token = _token, Params = parameters,
        }, TestContext.Current.CancellationToken);

        var read = (await Call("studio.timeline.get", new JsonObject { ["projectId"] = _id })).Result!;
        Assert.Equal(1, _store.Load(_id).SchemaVersion);
        var args = Tokens(read);
        args["path"] = _video;
        var imported = await Call("studio.timeline.import", args);
        Assert.True(imported.Ok, imported.Error?.Message);
        Assert.Equal(2, imported.Result!["project"]!["timeline"]!["clips"]!.AsArray().Count);
        Assert.Equal("conflict", (await Call("studio.timeline.import", args)).Error?.Code);

        File.Delete(_video);
        var lane = (await Call("studio.timeline.get", new JsonObject { ["projectId"] = _id })).Result!;
        var join = Tokens(lane);
        join["clipId"] = (string)lane["clips"]![1]!["clipId"]!;
        join["kind"] = "crossDissolve";
        var edited = await Call("studio.timeline.transition", join);
        Assert.True(edited.Ok, edited.Error?.Message);
        var saved = _store.Load(_id);
        Assert.Equal(StudioClipTransition.CrossDissolve, saved.Timeline!.Clips[1].TransitionIn);
        Assert.All(saved.MediaSources!, source =>
            Assert.True(File.Exists(Path.Combine(_store.GetPaths(_id).ProjectDirectory, source.Sources.Screen.File))));
    }

    [Fact]
    public async Task LinkedTimelineRequiresExplicitFileModeToImportItsRenderedVideo()
    {
        var timeline = Service();
        var project = _store.Load(_id);
        var take = CreateTake(project);
        var token = TestContext.Current.CancellationToken;
        using (var staged = await _store.StageTimelineAsync(_store.Load(take), [new(_video)], token))
            staged.Commit(staged.ProposedProject, token);
        var exported = Path.Combine(_library, "linked-export.mp4");
        File.Copy(_video, exported);
        _store.RecordExport(take, exported);

        var args = Tokens(AutomationStudioTimeline.Describe(project, _store.GetPaths(project)));
        args["path"] = exported;
        var request = new TimelineRequest("studio.timeline.import", _client.Id, _client.Name, args);
        var error = await Assert.ThrowsAsync<AutomationException>(() => timeline.ExecuteAsync(request, null, token));
        Assert.Equal("not_supported", error.Code);
        Assert.Equal(1, _store.Load(_id).SchemaVersion);

        args["mode"] = "file";
        await timeline.ExecuteAsync(request, null, token);
        var saved = _store.Load(_id);
        var imported = Assert.Single(saved.Timeline!.Clips, clip => clip.Name == "linked-export");
        var source = Assert.Single(saved.MediaSources!, media => media.Id == imported.SourceId);
        Assert.Equal(StudioMediaSourceKind.FlatVideo, source.Kind);
        Assert.False(source.Sources.Screen.External);
    }

    [Fact]
    public async Task LosingPermissionAtCommitRollsBackStagedMedia()
    {
        var count = 0;
        var timeline = Service(() =>
        {
            if (++count == 2) _clients.UpdateScopes(_client.Id, ["read"]);
        });
        var project = _store.Load(_id);
        var args = Tokens(AutomationStudioTimeline.Describe(project, _store.GetPaths(project)));
        args["path"] = _video;
        var path = _store.GetPaths(project).ProjectDirectory;
        var before = Directory.GetFileSystemEntries(path).Order().ToArray();
        var error = await Assert.ThrowsAsync<AutomationException>(() =>
            timeline.ExecuteAsync(new("studio.timeline.import", _client.Id, _client.Name, args), null, TestContext.Current.CancellationToken));
        Assert.Equal("missing_scope", error.Code);
        Assert.Equal(before, Directory.GetFileSystemEntries(path).Order());
        Assert.Equal(AutomationStudioTimeline.Revision(project), AutomationStudioTimeline.Revision(_store.Load(_id)));
        Assert.True(File.Exists(_video));
    }

    [Fact]
    public async Task CompletedTakeRequiresOriginalRevisionAndBothLiveGrants()
    {
        var timeline = Service();
        var project = _store.Load(_id);
        var args = Tokens(AutomationStudioTimeline.Describe(project, _store.GetPaths(project)));
        var request = new TimelineRequest("studio.timeline.record", _client.Id, _client.Name, args);
        timeline.ValidateRecordingStart(request, TestContext.Current.CancellationToken);
        var draft = CreateTake(project);
        _clients.UpdateScopes(_client.Id, ["record"]);
        var denied = await Assert.ThrowsAsync<AutomationException>(() => timeline.ExecuteAsync(request, draft, CancellationToken.None));
        Assert.Equal("missing_scope", denied.Code);
        _clients.UpdateScopes(_client.Id, ["record", "edit"]);
        _store.Save(project with { Name = "User's latest edit" });
        var stale = await Assert.ThrowsAsync<AutomationException>(() => timeline.ExecuteAsync(request, draft, CancellationToken.None));
        Assert.Equal("conflict", stale.Code);
        Assert.True(_store.Exists(draft));
        Assert.Equal(1, _store.Load(_id).SchemaVersion);
        Assert.Equal("User's latest edit", _store.Load(_id).Name);
    }

    [Fact]
    public async Task FinishedTakeInsertsAtProjectTimeAndSurvivesDeletionOfTheSeparateDraft()
    {
        var timeline = Service();
        var project = _store.Load(_id);
        var args = Tokens(AutomationStudioTimeline.Describe(project, _store.GetPaths(project)));
        args["projectTime"] = 0.5;
        var request = new TimelineRequest("studio.timeline.record", _client.Id, _client.Name, args);
        timeline.ValidateRecordingStart(request, TestContext.Current.CancellationToken);
        var draft = CreateTake(project);
        Assert.Equal(4, _store.Load(draft).SchemaVersion);
        await timeline.ExecuteAsync(request, draft, TestContext.Current.CancellationToken);
        _store.Delete(draft);
        File.Delete(_video);
        var saved = _store.Load(_id);
        Assert.Equal(2, saved.SchemaVersion);
        var clips = saved.Timeline!.Clips;
        Assert.Equal(3, clips.Length);
        Assert.Equal(clips[0].SourceId, clips[2].SourceId);
        Assert.Equal(0.5, clips[0].SourceEnd);
        Assert.Equal(0.5, clips[2].SourceStart);
        Assert.Equal("Completed take", clips[1].Name);
        var take = Assert.Single(saved.MediaSources!, source => source.Id == clips[1].SourceId);
        Assert.Equal(StudioMediaSourceKind.NativeRecording, take.Kind);
        Assert.True(File.Exists(Path.Combine(_store.GetPaths(saved).ProjectDirectory, take.Sources.Screen.File)));
    }

    [Fact]
    public async Task FirstHighlightCopiesASingleRecordingInAndEachChangeChecksItsTokens()
    {
        var handler = new HostAdapter(Service());
        var host = new AutomationHost(AutomationContract.Default, _clients, null, handler, handler, () => true);
        async Task<JsonNode> Call(string command, JsonObject parameters)
        {
            var response = await host.HandleAsync(new AutomationRequest { Command = command, Token = _token, Params = parameters },
                TestContext.Current.CancellationToken);
            return response.Ok ? response.Result! : throw new AutomationException(response.Error!.Code, response.Error.Message);
        }
        async Task<string> Fails(string command, JsonObject parameters) =>
            (await Assert.ThrowsAsync<AutomationException>(() => Call(command, parameters))).Code;

        var empty = await Call("studio.highlight.list", new JsonObject { ["projectId"] = _id });
        Assert.Equal((1, 1d), ((int)empty["schemaVersion"]!, (double)empty["duration"]!));
        Assert.Empty(empty["highlights"]!.AsArray());
        Assert.Equal("invalid_params", await Fails("studio.highlight.set", With(Tokens(empty), ("start", 0.2))));
        Assert.Equal("invalid_params", await Fails("studio.highlight.set", With(Tokens(empty), ("start", 0.2), ("end", 5.0))));
        Assert.Equal("not_found", await Fails("studio.highlight.set", With(Tokens(empty), ("id", "missing"))));
        Assert.Equal(1, _store.Load(_id).SchemaVersion);

        var added = await Call("studio.highlight.set", Tokens(empty));
        Assert.Equal((4, "Highlight 1", 0d, 1d), ((int)added["schemaVersion"]!, (string)added["name"]!,
            Math.Round((double)added["start"]!, 6), Math.Round((double)added["end"]!, 6)));
        var saved = _store.Load(_id);
        var source = Assert.Single(saved.MediaSources!);
        Assert.False(source.Sources.Screen.External);
        Assert.True(File.Exists(Path.Combine(_store.GetPaths(saved).ProjectDirectory, source.Sources.Screen.File)));
        Assert.True(File.Exists(_video));
        Assert.Equal(AutomationStudioTimeline.Revision(saved), (string)added["revision"]!);

        var id = (string)added["id"]!;
        var changed = await Call("studio.highlight.set", With(Tokens(added), ("id", id), ("name", "Intro"), ("start", 0.25)));
        Assert.Equal(("Intro", 0.25, 1d), ((string)changed["name"]!, Math.Round((double)changed["start"]!, 6), Math.Round((double)changed["end"]!, 6)));
        Assert.Equal("conflict", await Fails("studio.highlight.set", With(Tokens(added), ("id", id), ("name", "Stale"))));

        var listed = await Call("studio.highlight.list", new JsonObject { ["projectId"] = _id });
        var item = Assert.Single(listed["highlights"]!.AsArray())!;
        Assert.Equal(("A", false, 0.75), ((string)item["tag"]!, (bool)item["needsReview"]!, Math.Round((double)item["duration"]!, 6)));
        Assert.Equal("not_found", await Fails("studio.highlight.delete", With(Tokens(listed), ("id", "missing"))));
        var deleted = await Call("studio.highlight.delete", With(Tokens(listed), ("id", id)));
        Assert.Equal((id, (string?)null), ((string)deleted["id"]!, (string?)deleted["segmentId"]));
        Assert.Null(_store.Load(_id).Highlights);
    }

    private static JsonObject With(JsonObject parameters, params (string Key, JsonNode? Value)[] values)
    {
        var copy = parameters.DeepClone().AsObject();
        foreach (var (key, value) in values)
            copy[key] = value;
        return copy;
    }

    private string CreateTake(StudioProject project)
    {
        var draft = _store.BeginRecording();
        File.Copy(_video, draft.ScreenPath);
        var screen = project.Sources.Screen;
        _store.CompleteRecording(draft.ProjectId, new StudioProjectCreationRequest(
            "Completed take", new(screen.Width, screen.Height, screen.Duration, screen.FrameRate),
            null, StudioAnchor.BottomRight, new(), false, "test"));
        return draft.ProjectId;
    }

    private StudioTimelineAutomation Service(Action? beforeCheck = null) => new(_store, _ => null,
        path => AutomationStudioTimeline.ResolveImportPath(path, [_library], []),
        request => { beforeCheck?.Invoke(); request.RequireAccess(true, _clients); });

    private JsonObject Tokens(JsonNode lane) => new()
    {
        ["projectId"] = _id, ["expectedModifiedAt"] = (string)lane["modifiedAt"]!, ["expectedRevision"] = (string)lane["revision"]!,
    };

    private sealed class HostAdapter(StudioTimelineAutomation timeline) : IAutomationCommandHandler, IAutomationApprovalPrompt
    {
        public string AppVersion => "test";
        public string BuildFlavor => "direct";
        public IReadOnlyCollection<string> SupportedCommands => ["studio.timeline.get", "studio.timeline.import", "studio.timeline.transition",
            AutomationStudioHighlights.ListCommand, AutomationStudioHighlights.SetCommand, AutomationStudioHighlights.DeleteCommand];
        public async Task<JsonNode?> ExecuteAsync(AutomationCommandContext context, CancellationToken cancellationToken) =>
            await timeline.ExecuteAsync(TimelineRequest.From(context), null, cancellationToken);
        public Task<IReadOnlyList<string>?> RequestPairingApprovalAsync(AutomationPairingRequest request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The test client is already paired.");
        public Task<bool> RequestCommandApprovalAsync(AutomationCommandContext context, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Timeline edits are not sensitive actions.");
    }

    public sealed class StudioTimelineOpenEditorAutomationTests : StudioViewModelTestBase
    {
        [Fact]
        public async Task EditorLeaseAndExternalEditReturnDifferentActionableErrors()
        {
            var id = CreateProject(camera: false);
            var editor = await OpenAsync(id);
            try
            {
                var service = new StudioTimelineAutomation(Projects, _ => editor, path => path, _ => { });
                var token = TestContext.Current.CancellationToken;
                var args = new JsonObject { ["projectId"] = id };
                var lane = await service.ExecuteAsync(new("studio.timeline.get", "test", "test", args), null, token);
                args["expectedModifiedAt"] = lane["modifiedAt"]!.DeepClone();
                args["expectedRevision"] = lane["revision"]!.DeepClone();
                args["clipId"] = lane["clips"]![0]!["clipId"]!.DeepClone();
                args["sourceTime"] = 2;
                var split = new TimelineRequest("studio.timeline.split", "test", "test", args);
                using (var held = editor.BeginTimelineChange().Lease)
                {
                    Assert.NotNull(held);
                    var busy = await Assert.ThrowsAsync<AutomationException>(() => service.ExecuteAsync(split, null, token));
                    Assert.Equal("busy", busy.Code);
                }

                var saved = Projects.Load(id);
                Projects.Save(saved with { Audio = saved.Audio with { Muted = true } });
                var stale = await Assert.ThrowsAsync<AutomationException>(() => service.ExecuteAsync(split, null, token));
                Assert.Equal("conflict", stale.Code);
                Assert.Null(Projects.Load(id).Timeline);
                Assert.True(Projects.Load(id).Audio.Muted);
            }
            finally { await CloseAsync(editor); }
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task LinkedImportUsesCurrentCaptionAndRefusesAChangeDuringStaging(bool native, bool changeDuringStaging)
        {
            var destination = CreateProject(camera: false);
            var source = native ? CreateNativeRecording() : CreateProject(camera: false);
            var recording = Projects.Load(source);
            var captions = new StudioCaptions
            {
                Cues = [new() { Id = "cue", Start = 0, End = 0.25, Text = "Saved" }],
            };
            Projects.Save(recording.Timeline is { } sourceLane
                ? recording with { Timeline = sourceLane with { Clips = [sourceLane.Clips[0] with { Captions = captions }] } }
                : recording with { Captions = captions });
            Directory.CreateDirectory(VideosFolder);
            var export = Path.Combine(VideosFolder, "linked-export.mp4");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Timeline", "flat.mp4"), export);
            File.Copy(export, Projects.GetPaths(source).ScreenPath, overwrite: true);
            Projects.RecordExport(source, export);
            var editor = await OpenAsync(source);
            try
            {
                editor.SelectCaptionRow(0);
                editor.SetPendingCaptionText("Typed before import");
                Assert.Equal(native ? 4 : 1, editor.SnapshotForTimelineImport()!.SchemaVersion);
                var checks = 0;
                var service = new StudioTimelineAutomation(Projects, id => id == source ? editor : null, path => path, _ =>
                {
                    if (++checks == 2 && changeDuringStaging)
                        editor.SetPendingCaptionText("Changed while importing");
                });
                var project = Projects.Load(destination);
                var lane = AutomationStudioTimeline.Describe(project, Projects.GetPaths(project));
                var args = new JsonObject
                {
                    ["projectId"] = destination, ["path"] = export,
                    ["expectedModifiedAt"] = lane["modifiedAt"]!.DeepClone(), ["expectedRevision"] = lane["revision"]!.DeepClone(),
                };
                var import = service.ExecuteAsync(new("studio.timeline.import", "test", "test", args), null, TestContext.Current.CancellationToken);
                if (changeDuringStaging)
                {
                    Assert.Equal("conflict", (await Assert.ThrowsAsync<AutomationException>(() => import)).Code);
                    Assert.Null(Projects.Load(destination).Timeline);
                }
                else
                {
                    await import;
                    var saved = Projects.Load(destination);
                    Assert.Equal(2, saved.SchemaVersion);
                    var added = saved.Timeline!.Clips[1];
                    Assert.Equal("Typed before import", Assert.Single(added.Captions!.Cues).Text);
                }
                Assert.False(editor.CanUndo);
                Assert.Equal("Saved", Assert.Single(editor.Project!.Captions.Cues).Text);
            }
            finally { await CloseAsync(editor); }
        }

        [Fact]
        public async Task HighlightSetInAnOpenEditorIsOneUndoStep()
        {
            var id = CreateProject(camera: false);
            var view = await OpenAsync(id);
            try
            {
                var service = new StudioTimelineAutomation(Projects, _ => view, path => path, _ => { });
                var token = TestContext.Current.CancellationToken;
                var read = await service.ExecuteAsync(
                    new(AutomationStudioHighlights.ListCommand, "test", "test", new JsonObject { ["projectId"] = id }), null, token);
                var args = new JsonObject
                {
                    ["projectId"] = id, ["expectedModifiedAt"] = read["modifiedAt"]!.DeepClone(),
                    ["expectedRevision"] = read["revision"]!.DeepClone(), ["name"] = "Agent", ["start"] = 1, ["end"] = 4,
                };
                var result = await service.ExecuteAsync(new(AutomationStudioHighlights.SetCommand, "test", "test", args), null, token);
                Pump();

                var saved = Projects.Load(id);
                Assert.Equal(4, saved.SchemaVersion);
                var highlight = Assert.Single(saved.Highlights!);
                Assert.Equal(((string)result["id"]!, "Agent"), (highlight.Id, highlight.Name));
                Assert.Equal(AutomationStudioTimeline.Revision(saved), (string)result["revision"]!);
                Assert.Equal("Agent", Assert.Single(view.Highlights).Name);

                view.Undo();
                Pump();
                Assert.False(view.CanUndo);
                Assert.Equal(1, view.Manifest!.SchemaVersion);
                Assert.Empty(view.Highlights);
            }
            finally { await CloseAsync(view); }
        }

        [Fact]
        public async Task AnnotationMediaAddedInAnOpenEditorIsOneUndoStep()
        {
            var id = CreateProject(camera: false);
            var view = await OpenAsync(id);
            try
            {
                var service = new StudioTimelineAutomation(Projects, _ => view, path => path, _ => { },
                    resolveAnnotationMediaPath: (path, _) => path);
                var token = TestContext.Current.CancellationToken;
                var args = new JsonObject { ["projectId"] = id };
                var lane = await service.ExecuteAsync(new("studio.timeline.get", "test", "test", args), null, token);
                args["expectedModifiedAt"] = lane["modifiedAt"]!.DeepClone();
                args["expectedRevision"] = lane["revision"]!.DeepClone();
                args["clipId"] = lane["clips"]![0]!["clipId"]!.DeepClone();
                args["kind"] = "video";
                args["path"] = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Timeline", "flat.mp4");
                args["mediaLoop"] = true;
                var result = await service.ExecuteAsync(new(AutomationStudioAnnotationMedia.Command, "test", "test", args), null, token);
                Pump();

                var saved = Projects.Load(id);
                Assert.Equal(StudioOverlaySource.MinimumSchemaVersion, saved.SchemaVersion);
                var source = Assert.Single(saved.OverlaySources!);
                Assert.Equal((StudioOverlaySourceKind.Video, 32, 64), (source.Kind, source.Width, source.Height));
                var added = Assert.Single(saved.Timeline!.Clips[0].Overlays!.Annotations);
                Assert.Equal(added.Id, (string)result["annotationId"]!);
                Assert.Equal(source.Id, (string)result["sourceId"]!);
                Assert.True(added.MediaLoop);
                Assert.Equal(AutomationStudioTimeline.Revision(saved), (string)result["revision"]!);
                Assert.True(File.Exists(Path.Combine(Projects.GetPaths(saved).ProjectDirectory, source.File)));

                view.Undo();
                Pump();
                Assert.False(view.CanUndo);
                Assert.Null(view.Manifest!.OverlaySources);
                view.Redo();
                Pump();
                Assert.Equal(source.Id, Assert.Single(view.Manifest!.OverlaySources!).Id);
            }
            finally { await CloseAsync(view); }
        }

        [Fact]
        public async Task ImportIntoOpenEditorUsesOneUndoStepAndRedoRestoresOwnedMedia()
        {
            var id = CreateProject(camera: false);
            var view = await OpenAsync(id);
            try
            {
                var service = new StudioTimelineAutomation(Projects, _ => view, path => path, _ => { });
                var token = TestContext.Current.CancellationToken;
                var args = new JsonObject { ["projectId"] = id };
                var lane = await service.ExecuteAsync(new("studio.timeline.get", "test", "test", args), null, token);
                args["expectedModifiedAt"] = lane["modifiedAt"]!.DeepClone();
                args["expectedRevision"] = lane["revision"]!.DeepClone();
                args["path"] = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Timeline", "flat.mp4");
                await service.ExecuteAsync(new("studio.timeline.import", "test", "test", args), null, token);
                Pump();
                Assert.Equal(2, view.Manifest!.Timeline!.Clips.Length);
                Assert.Equal(2, Projects.Load(id).Timeline!.Clips.Length);
                view.Undo();
                Pump();
                Assert.False(view.CanUndo);
                Assert.Null(view.Manifest!.Timeline);
                view.Redo();
                Pump();
                Assert.Equal(2, view.Manifest!.Timeline!.Clips.Length);
            }
            finally { await CloseAsync(view); }
            Assert.Equal(2, Projects.Load(id).Timeline!.Clips.Length);
        }
    }
}
