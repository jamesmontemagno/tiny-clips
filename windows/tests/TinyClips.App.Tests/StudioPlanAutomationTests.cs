using System.Text.Json.Nodes;
using TinyClips.App;
using TinyClips.Core.Automation;
using TinyClips.Core.Studio;

namespace TinyClips.App.Tests;

/// <summary>The studio.plan.* agent commands (#593) against a real project store, without an open editor.</summary>
public sealed class StudioPlanAutomationTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("tinyclips-agent-plan-");
    private readonly StudioProjectStore _store;
    private readonly AutomationClientStore _clients;
    private readonly StudioPlanTemplateStore _templates;
    private readonly string _library;
    private readonly string _videos;
    private readonly string _video;
    private readonly string _flatId;
    private readonly AutomationClient _client;
    private readonly string _token;

    public StudioPlanAutomationTests()
    {
        _library = _root.CreateSubdirectory("Library").FullName;
        _videos = _root.CreateSubdirectory("Videos").FullName;
        var builtIn = _root.CreateSubdirectory("BuiltIn").FullName;
        File.WriteAllText(Path.Combine(builtIn, "tutorial" + StudioPlanTemplate.FileExtension),
            """{ "format": "tinyclips-plan-template", "version": 1, "name": "Tutorial", "segments": [ { "title": "Intro" }, { "title": "Steps", "script": "First, open the app." } ] }""");
        _templates = new StudioPlanTemplateStore(builtIn, Path.Combine(_root.FullName, "Templates"));
        _store = new StudioProjectStore(Path.Combine(_root.FullName, "Projects"));
        _clients = new AutomationClientStore(Path.Combine(_root.FullName, "clients.json"));
        (_client, _token) = _clients.Add("Plan tests", new[] { "read", "edit", "record", "export", "delete" });
        _video = Path.Combine(_library, "portrait.mp4");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Timeline", "flat.mp4"), _video);
        _flatId = _store.GetOrCreateFlatProject(_video, new StudioRecordingSourceInfo(32, 64, 1, 60), "test").Id;
    }

    private const string Tutorial = StudioPlanTemplateStore.BuiltInPrefix + "tutorial";

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public async Task PlanningARecording_ThenImportingTakes_KeepsEachTakeAndDeletesOnlyTheOneAsked()
    {
        var plan = await Run("studio.plan.create", Tokens(await Run("studio.plan.get", Id(_flatId))));
        Assert.False((bool)plan["created"]!);
        var recorded = Assert.Single(plan["segments"]!.AsArray())!;
        Assert.Equal("recorded", (string)recorded["status"]!);
        Assert.Equal(AutomationErrorCodes.InvalidParams, (await Fails("studio.plan.create", Tokens(plan))).Code);

        var edit = Tokens(plan);
        edit["ops"] = JsonNode.Parse("""[{ "op": "add", "title": "Outro", "script": "Thanks for watching" }]""");
        plan = await Run("studio.plan.edit", edit);
        var outro = (string)Assert.Single(plan["addedSegmentIds"]!.AsArray())!;
        Assert.Equal(outro, (string)(await Run("studio.plan.next", Id(_flatId)))["segment"]!["segmentId"]!);

        var first = await Import(plan, outro);
        var firstTake = (string)first["takeId"]!;
        Assert.Equal(0, (int)first["openSegmentCount"]!);
        var second = await Import(first, outro);
        var secondTake = (string)second["takeId"]!;
        var segment = Segment(second, outro);
        Assert.Equal(secondTake, (string)segment["activeTakeId"]!);
        Assert.Equal(new[] { "imported", "imported" }, segment["takes"]!.AsArray().Select(take => (string)take!["origin"]!));

        var select = Tokens(second);
        select["segmentId"] = outro;
        select["takeId"] = firstTake;
        var selected = await Run("studio.plan.take.select", select);
        Assert.Equal(firstTake, (string)Segment(selected, outro)["activeTakeId"]!);
        var secondSources = Segment(selected, outro)["takes"]![1]!["sourceIds"]!.AsArray().Select(id => (string)id!).ToArray();
        var directory = _store.GetPaths(_flatId).ProjectDirectory;
        var secondFiles = _store.Load(_flatId).MediaSources!.Where(source => secondSources.Contains(source.Id))
            .Select(source => Path.Combine(directory, source.Sources.Screen.File)).ToArray();
        Assert.All(secondFiles, file => Assert.True(File.Exists(file)));

        var delete = Tokens(selected);
        delete["segmentId"] = outro;
        delete["takeId"] = secondTake;
        using (_store.AcquireProjectUse(_flatId))
        {
            Assert.Equal(AutomationErrorCodes.Conflict, (await Fails("studio.plan.take.delete", delete)).Code);
            Assert.All(secondFiles, file => Assert.True(File.Exists(file)));
        }
        var deleted = await Run("studio.plan.take.delete", delete);

        Assert.Equal(secondSources, deleted["removedSourceIds"]!.AsArray().Select(id => (string)id!));
        Assert.Equal(new[] { firstTake }, Segment(deleted, outro)["takes"]!.AsArray().Select(take => (string)take!["takeId"]!));
        Assert.All(secondFiles, file => Assert.False(File.Exists(file)));
        Assert.DoesNotContain(_store.Load(_flatId).MediaSources!, source => secondSources.Contains(source.Id));
        delete = Tokens(deleted);
        delete["segmentId"] = outro;
        delete["takeId"] = secondTake;
        Assert.Equal(AutomationErrorCodes.NotFound, (await Fails("studio.plan.take.delete", delete)).Code);
    }

    [Fact]
    public async Task APlanFromATemplate_StartsWithNothingRecorded_UntilASegmentIsImported()
    {
        var templates = TemplateService();
        var create = Request("studio.plan.create", new JsonObject { ["templateId"] = Tutorial, ["name"] = "Launch" });
        Assert.True(StudioPlanTemplateAutomation.Handles(create));
        Assert.False(StudioPlanTemplateAutomation.Handles(Request("studio.plan.create", Id(_flatId))));

        var plan = templates.Execute(create).AsObject();

        Assert.True((bool)plan["created"]!);
        Assert.True((bool)plan["planOnly"]!);
        var id = (string)plan["projectId"]!;
        Assert.Equal("Launch", _store.Load(id).Name);
        var segments = plan["segments"]!.AsArray();
        Assert.Equal(new[] { "Intro", "Steps" }, segments.Select(segment => (string)segment!["title"]!));
        Assert.Equal("First, open the app.", (string)segments[1]!["script"]!);

        var imported = await Import(plan, (string)segments[0]!["segmentId"]!);
        Assert.False((bool)imported["planOnly"]!);
        Assert.Equal((string)segments[1]!["segmentId"]!, (string)imported["nextSegmentId"]!);
        Assert.Single(_store.Load(id).Timeline!.Clips);

        var tokens = Tokens(plan);
        tokens.Remove("projectId");
        Assert.Equal(AutomationErrorCodes.InvalidParams, Fails(() => templates.Execute(Request("studio.plan.create", tokens))).Code);
        Assert.Equal(AutomationErrorCodes.NotFound,
            Fails(() => templates.Execute(Request("studio.plan.create", new JsonObject { ["templateId"] = "missing" }))).Code);
    }

    [Fact]
    public async Task AProjectWithoutAPlan_ReportsThat_AndRefusesPlanEdits()
    {
        var plan = await Run("studio.plan.get", Id(_flatId));
        Assert.False((bool)plan["planned"]!);
        Assert.Null((await Run("studio.plan.next", Id(_flatId)))["segment"]);

        var edit = Tokens(plan);
        edit["ops"] = JsonNode.Parse("""[{ "op": "add", "title": "Outro" }]""");
        var import = Tokens(plan);
        import["segmentId"] = "segment";
        import["path"] = _video;

        Assert.Equal(AutomationStudioPlan.NoPlanMessage, (await Fails("studio.plan.edit", edit)).Message);
        Assert.Equal(AutomationErrorCodes.InvalidParams, (await Fails("studio.plan.segment.import", import)).Code);
        Assert.Equal(1, _store.Load(_flatId).SchemaVersion);
        Assert.Equal(AutomationErrorCodes.NotFound, (await Fails("studio.plan.get", Id(Guid.NewGuid().ToString()))).Code);
    }

    [Fact]
    public async Task AnUnknownSegmentOrTake_IsNotFound()
    {
        var plan = await Run("studio.plan.create", Tokens(await Run("studio.plan.get", Id(_flatId))));
        var segmentId = (string)plan["segments"]![0]!["segmentId"]!;

        var unknownSegment = Tokens(plan);
        unknownSegment["segmentId"] = "missing";
        unknownSegment["path"] = _video;
        var unknownTake = Tokens(plan);
        unknownTake["segmentId"] = segmentId;
        unknownTake["takeId"] = "missing";

        Assert.Equal(AutomationErrorCodes.NotFound, (await Fails("studio.plan.segment.import", unknownSegment)).Code);
        Assert.Equal(AutomationErrorCodes.NotFound, (await Fails("studio.plan.take.select", unknownTake)).Code);
        Assert.Equal(AutomationErrorCodes.NotFound, (await Fails("studio.plan.take.delete", unknownTake)).Code);
        Assert.Single(_store.Load(_flatId).MediaSources!);
    }

    [Fact]
    public async Task Templates_CanBeSavedFromAPlan_ImportedExportedAndDeleted_ButBuiltInsStay()
    {
        var templates = TemplateService();
        var plan = await Run("studio.plan.create", Tokens(await Run("studio.plan.get", Id(_flatId))));
        var save = Request("studio.plan.template.save", new JsonObject { ["projectId"] = _flatId, ["name"] = " My walkthrough " });

        var saved = templates.Execute(save);
        var id = (string)saved["templateId"]!;
        Assert.Equal("My walkthrough", (string)saved["name"]!);
        Assert.Equal(AutomationErrorCodes.Conflict, Fails(() => templates.Execute(save)).Code);
        save.Parameters["replace"] = true;
        Assert.Equal(id, (string)templates.Execute(save)["templateId"]!);

        var imported = templates.Execute(Request("studio.plan.template.import", new JsonObject
        {
            ["text"] = """{ "format": "tinyclips-plan-template", "version": 1, "name": "Standup", "segments": [ { "title": "Yesterday" } ] }""",
        }));
        Assert.Equal("Standup", (string)imported["name"]!);
        Assert.Empty(imported["warnings"]!.AsArray());
        Assert.Equal(AutomationErrorCodes.InvalidParams, Fails(() => templates.Execute(
            Request("studio.plan.template.import", new JsonObject { ["text"] = "{ not json" }))).Code);

        var listed = templates.Execute(Request("studio.plan.template.list", new JsonObject())).AsObject()["templates"]!.AsArray();
        Assert.Contains(listed, item => (string)item!["templateId"]! == Tutorial && (bool)item["builtIn"]!);
        Assert.Contains(listed, item => (string)item!["templateId"]! == id && !(bool)item["builtIn"]!
            && (int)item["segmentCount"]! == plan["segments"]!.AsArray().Count);
        var got = templates.Execute(Request("studio.plan.template.get", new JsonObject { ["templateId"] = Tutorial }));
        Assert.True((bool)got["builtIn"]!);
        Assert.Equal("Tutorial", (string)got["template"]!["name"]!);

        var path = Path.Combine(_videos, "walkthrough" + StudioPlanTemplate.FileExtension);
        var export = Request("studio.plan.template.export", new JsonObject { ["templateId"] = id, ["outputPath"] = path });
        Assert.Equal(path, (string)templates.Execute(export)["path"]!);
        Assert.Equal("My walkthrough", StudioPlanTemplateJson.Read(File.ReadAllText(path)).Template.Name);
        Assert.Equal(AutomationErrorCodes.Conflict, Fails(() => templates.Execute(export)).Code);
        export.Parameters["outputPath"] = Path.Combine(_library, "walkthrough" + StudioPlanTemplate.FileExtension);
        Assert.Equal(AutomationErrorCodes.InvalidParams, Fails(() => templates.Execute(export)).Code);

        Assert.Equal(AutomationErrorCodes.InvalidParams, Fails(() => templates.Execute(
            Request("studio.plan.template.delete", new JsonObject { ["templateId"] = Tutorial }))).Code);
        var delete = Request("studio.plan.template.delete", new JsonObject { ["templateId"] = id });
        Assert.True((bool)templates.Execute(delete)["deleted"]!);
        Assert.Equal(AutomationErrorCodes.NotFound, Fails(() => templates.Execute(delete)).Code);
        Assert.Equal(AutomationErrorCodes.NotFound, Fails(() => templates.Execute(
            Request("studio.plan.template.get", new JsonObject { ["templateId"] = id }))).Code);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task DeletingATakeThroughTheHost_AsksTheUserFirst_AndStillStopsAClientThatLostTheScope()
    {
        var plan = await Run("studio.plan.create", Tokens(await Run("studio.plan.get", Id(_flatId))));
        var segmentId = (string)plan["segments"]![0]!["segmentId"]!;
        var takeId = (string)plan["segments"]![0]!["takes"]![0]!["takeId"]!;
        var handler = new HostAdapter(Service());
        var host = new AutomationHost(AutomationContract.Default, _clients, null, handler, handler, () => true);
        var delete = Tokens(plan);
        delete["segmentId"] = segmentId;
        delete["takeId"] = takeId;

        var response = await host.HandleAsync(new AutomationRequest
        {
            Command = "studio.plan.take.delete", Token = _token, Params = delete,
        }, TestContext.Current.CancellationToken);

        Assert.True(response.Ok, response.Error?.Message);
        Assert.Equal(1, handler.Approvals);
        Assert.Empty(Segment(response.Result!, segmentId)["takes"]!.AsArray());
        var request = Request("studio.plan.take.delete", delete);
        request.RequireAccess(true, _clients);
        var (limited, _) = _clients.Add("Read only", new[] { "read" });
        Assert.Throws<AutomationException>(() =>
            new TimelineRequest("studio.plan.take.delete", limited.Id, limited.Name, delete).RequireAccess(true, _clients));
        Assert.Throws<AutomationException>(() => request.RequireAccess(false, _clients));
    }

    [Fact]
    public void TemplateCommandsRecheckAccessBeforeChangingAnything()
    {
        var (limited, _) = _clients.Add("Read only", new[] { "read" });
        var request = new TimelineRequest("studio.plan.template.import", limited.Id, limited.Name,
            new JsonObject { ["text"] = """{ "format": "tinyclips-plan-template", "version": 1, "name": "Blocked", "segments": [] }""" });

        Assert.Throws<AutomationException>(() => TemplateService().Execute(request));
        Assert.DoesNotContain(_templates.List(), template => template.Name == "Blocked");
    }

    private async Task<JsonObject> Import(JsonNode plan, string segmentId)
    {
        var args = Tokens(plan);
        args["segmentId"] = segmentId;
        args["path"] = _video;
        var result = await Run("studio.plan.segment.import", args);
        Assert.Equal("recorded", (string)Segment(result, segmentId)["status"]!);
        return result;
    }

    private static JsonNode Segment(JsonNode plan, string segmentId) =>
        plan["segments"]!.AsArray().Single(segment => (string)segment!["segmentId"]! == segmentId)!;

    private async Task<JsonObject> Run(string command, JsonObject args) =>
        (await Service().ExecuteAsync(Request(command, args), null, TestContext.Current.CancellationToken)).AsObject();

    private Task<AutomationException> Fails(string command, JsonObject args) =>
        Assert.ThrowsAsync<AutomationException>(() => Run(command, args));

    private static AutomationException Fails(Func<JsonNode> run) => Assert.Throws<AutomationException>(() => run());

    private TimelineRequest Request(string command, JsonObject args) => new(command, _client.Id, _client.Name, args);

    private StudioTimelineAutomation Service() => new(_store, _ => null,
        path => AutomationStudioTimeline.ResolveImportPath(path, new[] { _library }, Array.Empty<string>()),
        request => request.RequireAccess(true, _clients), id => _templates.Get(id).Template);

    private StudioPlanTemplateAutomation TemplateService() => new(_store, _templates, _ => null, () => _videos, "test",
        request => request.RequireAccess(true, _clients));

    private static JsonObject Id(string projectId) => new() { ["projectId"] = projectId };

    private static JsonObject Tokens(JsonNode plan) => new()
    {
        ["projectId"] = (string)plan["projectId"]!,
        ["expectedModifiedAt"] = (string)plan["modifiedAt"]!,
        ["expectedRevision"] = (string)plan["revision"]!,
    };

    private sealed class HostAdapter(StudioTimelineAutomation timeline) : IAutomationCommandHandler, IAutomationApprovalPrompt
    {
        public int Approvals { get; private set; }
        public string AppVersion => "test";
        public string BuildFlavor => "direct";
        public IReadOnlyCollection<string> SupportedCommands { get; } = new[] { "studio.plan.take.delete" };
        public async Task<JsonNode?> ExecuteAsync(AutomationCommandContext context, CancellationToken cancellationToken) =>
            await timeline.ExecuteAsync(TimelineRequest.From(context), null, cancellationToken);
        public Task<IReadOnlyList<string>?> RequestPairingApprovalAsync(AutomationPairingRequest request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The test client is already paired.");
        public Task<bool> RequestCommandApprovalAsync(AutomationCommandContext context, CancellationToken cancellationToken)
        {
            Approvals++;
            return Task.FromResult(true);
        }
    }
}
