using System.Text.Json.Nodes;
using TinyClips.Core.Automation;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

/// <summary>The studio.plan.* agent commands' JSON and validation (#593).</summary>
public sealed class AutomationStudioPlanTests
{
    private static readonly string PlanFixtures = Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "plan");

    private static StudioProject Fixture(string name) =>
        StudioProjectJson.ReadProject(File.ReadAllText(Path.Combine(PlanFixtures, name)));

    // Intro is recorded with take 2 active and take 1 kept; demo is excluded; wrap is not recorded.
    private static StudioProject Stash() => Fixture("planned-with-stash.json");

    // Context and steps to record; expected has no status of its own.
    private static StudioProject PlanOnly() => Fixture("plan-only.json");

    private static StudioPlanTemplate NoTemplate(string id) => throw new StudioPlanTemplateNotFoundException(id);

    private static JsonNode Ops(string json) => JsonNode.Parse(json)!;

    [Fact]
    public void Describe_ReportsEachSegmentWithItsTakesClipsAndWhatIsLeftToRecord()
    {
        var plan = AutomationStudioPlan.Describe(Stash());

        Assert.True((bool)plan["planned"]!);
        Assert.False((bool)plan["planOnly"]!);
        Assert.Equal("wrap", (string)plan["nextSegmentId"]!);
        Assert.Equal(1, (int)plan["openSegmentCount"]!);
        Assert.NotNull(plan["revision"]);
        var segments = plan["segments"]!.AsArray();
        Assert.Equal(["intro", "demo", "wrap"], segments.Select(segment => (string)segment!["segmentId"]!));
        Assert.Equal(["recorded", "excluded", "notRecorded"], segments.Select(segment => (string)segment!["status"]!));
        var intro = segments[0]!;
        Assert.Equal("take-intro-2", (string)intro["activeTakeId"]!);
        Assert.Equal(["intro-2-clip"], intro["clipIds"]!.AsArray().Select(id => (string)id!));
        var takes = intro["takes"]!.AsArray();
        Assert.Equal([true, false], takes.Select(take => (bool)take!["stashed"]!));
        Assert.Equal(["intro-2-source"], takes[1]!["sourceIds"]!.AsArray().Select(id => (string)id!));
        // An excluded segment's only take is kept but not on the timeline.
        Assert.True((bool)segments[1]!["takes"]![0]!["stashed"]!);
        Assert.Empty(segments[2]!["takes"]!.AsArray());
    }

    [Fact]
    public void Describe_AProjectWithoutAPlan_SaysSo()
    {
        var unplanned = Stash() with { Plan = null };

        var plan = AutomationStudioPlan.Describe(unplanned);
        var next = AutomationStudioPlan.DescribeNext(unplanned);

        Assert.False((bool)plan["planned"]!);
        Assert.Null(plan["nextSegmentId"]);
        Assert.Empty(plan["segments"]!.AsArray());
        Assert.Null(next["segment"]);
        Assert.Equal(0, (int)next["openSegmentCount"]!);
        var error = Assert.Throws<AutomationException>(() =>
            AutomationStudioPlan.ApplyOps(unplanned, Ops("""[{"op":"add","title":"A"}]"""), NoTemplate, out _));
        Assert.Equal(AutomationErrorCodes.InvalidParams, error.Code);
        Assert.Equal(AutomationStudioPlan.NoPlanMessage, error.Message);
    }

    [Fact]
    public void ApplyOps_RunsEachOperationInOrder_AndNamesTheSegmentsItAdded()
    {
        var template = new StudioPlanTemplate
        {
            Name = "Outro",
            Segments = [new StudioPlanTemplateSegment { Title = "Thanks" }, new StudioPlanTemplateSegment { Title = "Links" }],
        };
        var ops = Ops("""
            [
              { "op": "add", "index": 0, "title": "Hook", "script": "Say hi", "recording": { "camera": true },
                "capture": { "mode": "region", "region": { "x": 0, "y": 0, "width": 0.5, "height": 1 } } },
              { "op": "update", "segmentId": "context", "notes": "Keep it short", "layout": "bubble" },
              { "op": "move", "segmentId": "steps", "index": 0 },
              { "op": "setInclusion", "segmentId": "expected", "inclusion": "skip" },
              { "op": "applyTemplate", "templateId": "local-outro" }
            ]
            """);

        var edited = AutomationStudioPlan.ApplyOps(PlanOnly(), ops,
            id => id == "local-outro" ? template : NoTemplate(id), out var added);

        var segments = edited.Plan!.Segments;
        Assert.Equal(3, added.Length);
        Assert.Equal(["steps", added[0], "context", "expected", added[1], added[2]], segments.Select(segment => segment.Id));
        var hook = segments[1];
        Assert.Equal("Hook", hook.Title);
        Assert.Equal("Say hi", hook.Script);
        Assert.True(hook.Recording!.Camera);
        Assert.Equal(StudioCaptureMode.Region, hook.Capture!.Mode);
        Assert.Equal(0.5, hook.Capture.Region!.Width);
        Assert.Equal("Keep it short", segments[2].Notes);
        Assert.Equal(StudioSegmentStatus.Skipped, segments[3].Status);
        Assert.Equal(["Thanks", "Links"], segments.TakeLast(2).Select(segment => segment.Title));
        // Nothing was saved: the original project is unchanged.
        Assert.Equal(3, PlanOnly().Plan!.Segments.Length);
    }

    [Fact]
    public void ApplyOps_CameraCaptureKeepsNoTarget()
    {
        var edited = AutomationStudioPlan.ApplyOps(PlanOnly(), Ops("""
            [
              { "op": "add", "title": "Talking head",
                "capture": { "mode": "camera", "display": { "name": "Studio Display" }, "region": { "x": 0, "y": 0, "width": 0.5, "height": 1 } } }
            ]
            """), NoTemplate, out var added);

        var capture = edited.Plan!.Segments.Single(segment => segment.Id == added[0]).Capture!;
        Assert.Equal(StudioCaptureMode.Camera, capture.Mode);
        Assert.Null(capture.Display);
        Assert.Null(capture.Window);
        Assert.Null(capture.Region);
    }

    [Fact]
    public void ApplyOps_UpdateCanClearAField_ButNotSetAndClearTheSameOne()
    {
        var withScript = AutomationStudioPlan.ApplyOps(PlanOnly(),
            Ops("""[{"op":"update","segmentId":"context","script":"Line one","notes":"Note"}]"""), NoTemplate, out _);

        var cleared = AutomationStudioPlan.ApplyOps(withScript,
            Ops("""[{"op":"update","segmentId":"context","clear":["script"]}]"""), NoTemplate, out var added);

        var context = cleared.Plan!.Segments[0];
        Assert.Null(context.Script);
        Assert.Equal("Note", context.Notes);
        Assert.Empty(added);
        var error = Assert.Throws<AutomationException>(() => AutomationStudioPlan.ApplyOps(withScript,
            Ops("""[{"op":"update","segmentId":"context","script":"New","clear":["script"]}]"""), NoTemplate, out _));
        Assert.Equal("ops[0] can't both set and clear script.", error.Message);
    }

    [Theory]
    [InlineData("""[]""", "ops must be an array with at least one operation.")]
    [InlineData("""{"op":"add"}""", "ops must be an array with at least one operation.")]
    [InlineData("""["add"]""", "ops[0] must be an object.")]
    [InlineData("""[{"title":"A"}]""", "ops[0] needs an op.")]
    [InlineData("""[{"op":"rename","segmentId":"context"}]""", "ops[0] must be add, update, move, remove, setInclusion, or applyTemplate.")]
    [InlineData("""[{"op":"add","title":"A","colour":"red"}]""", "ops[0] has an unknown or null field: colour.")]
    [InlineData("""[{"op":"add","title":"A","notes":null}]""", "ops[0] has an unknown or null field: notes.")]
    [InlineData("""[{"op":"remove","segmentId":"context","index":1}]""", "ops[0] index doesn't apply to remove.")]
    [InlineData("""[{"op":"move","segmentId":"context"}]""", "ops[0] needs an index.")]
    [InlineData("""[{"op":"move","segmentId":"context","index":-1}]""", "ops[0] index must be a whole number of 0 or more.")]
    [InlineData("""[{"op":"move","segmentId":"context","index":1.5}]""", "ops[0] index must be a whole number of 0 or more.")]
    [InlineData("""[{"op":"setInclusion","segmentId":"context","inclusion":"maybe"}]""", "ops[0] inclusion must be include, skip, or exclude.")]
    [InlineData("""[{"op":"add","title":"A","layout":"grid"}]""", "ops[0] layout must be screen, bubble, sideBySide, or camera.")]
    [InlineData("""[{"op":"add","title":"A","capture":{"mode":"region","region":{"x":0,"y":0,"width":2,"height":1}}}]""", "ops[0] capture.region.width must be a number from 0 to 1.")]
    [InlineData("""[{"op":"add","title":"A","recording":{"camera":"yes"}}]""", "ops[0] camera must be true or false.")]
    [InlineData("""[{"op":"update","segmentId":"context","clear":["title"]}]""", "ops[0] clear can name notes, script, capture, recording, or layout.")]
    [InlineData("""[{"op":"add","title":"A"},{"op":"remove"}]""", "ops[1] needs a segmentId.")]
    public void ApplyOps_RejectsAMalformedOperation(string ops, string message)
    {
        var error = Assert.Throws<AutomationException>(() => AutomationStudioPlan.ApplyOps(PlanOnly(), Ops(ops), NoTemplate, out _));

        Assert.Equal(AutomationErrorCodes.InvalidParams, error.Code);
        Assert.Equal(message, error.Message);
    }

    [Theory]
    [InlineData("""[{"op":"remove","segmentId":"missing"}]""")]
    [InlineData("""[{"op":"applyTemplate","templateId":"missing"}]""")]
    public void ApplyOps_AnUnknownSegmentOrTemplate_IsNotFound(string ops)
    {
        var error = Assert.Throws<AutomationException>(() => AutomationStudioPlan.ApplyOps(PlanOnly(), Ops(ops), NoTemplate, out _));

        Assert.Equal(AutomationErrorCodes.NotFound, error.Code);
    }

    [Fact]
    public void TemplateFromPlan_NeedsANameOfAReasonableLength()
    {
        foreach (var name in new[] { "", "  ", new string('a', StudioPlanTemplate.MaxNameLength + 1) })
        {
            var error = Assert.Throws<AutomationException>(() => AutomationStudioPlan.TemplateFromPlan(Stash(), name, null));
            Assert.Equal(AutomationErrorCodes.InvalidParams, error.Code);
        }
    }

    [Fact]
    public void TemplateFromPlan_KeepsEachSegmentsIntent_AndNeedsASegment()
    {
        var template = AutomationStudioPlan.TemplateFromPlan(PlanOnly(), " Bug report ", "Repro steps");

        Assert.Equal("Bug report", template.Name);
        Assert.Equal(["Context", "Steps to reproduce", "Expected vs. actual"], template.Segments.Select(segment => segment.Title));
        var empty = PlanOnly() with { Plan = PlanOnly().Plan! with { Segments = [] } };
        var error = Assert.Throws<AutomationException>(() => AutomationStudioPlan.TemplateFromPlan(empty, "Empty", null));
        Assert.Equal("Add a segment to the plan before saving it as a template.", error.Message);
    }

    [Fact]
    public void TemplateExportPath_IsANewPlanFileDirectlyInsideTheVideoFolder()
    {
        var videos = Directory.CreateTempSubdirectory("tinyclips-plan-export-").FullName;
        try
        {
            var path = Path.Combine(videos, "demo" + StudioPlanTemplate.FileExtension);
            Assert.Equal(path, AutomationStudioPlan.TemplateExportPath(path, videos + Path.DirectorySeparatorChar));

            foreach (var invalid in new[]
            {
                null,
                "demo" + StudioPlanTemplate.FileExtension,
                Path.Combine(videos, "demo.json"),
                Path.Combine(videos, StudioPlanTemplate.FileExtension),
                Path.Combine(videos, "nested", "demo" + StudioPlanTemplate.FileExtension),
                Path.Combine(Path.GetDirectoryName(videos)!, "demo" + StudioPlanTemplate.FileExtension),
                @"\\?\" + path,
            })
            {
                var error = Assert.Throws<AutomationException>(() => AutomationStudioPlan.TemplateExportPath(invalid, videos));
                Assert.Equal(AutomationErrorCodes.InvalidParams, error.Code);
            }

            File.WriteAllText(path, "{}");
            Assert.Equal(AutomationErrorCodes.Conflict,
                Assert.Throws<AutomationException>(() => AutomationStudioPlan.TemplateExportPath(path, videos)).Code);
        }
        finally
        {
            Directory.Delete(videos, recursive: true);
        }
    }
}
