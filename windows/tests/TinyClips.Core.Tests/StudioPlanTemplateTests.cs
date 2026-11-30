using System.Text;
using System.Text.Json;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

public sealed class StudioPlanTemplateTests : IDisposable
{
    private static readonly string TemplateFixtures = Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "plan", "templates");
    private static readonly string BuiltInFolder = Path.Combine(AppContext.BaseDirectory, "StudioTemplates");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "TinyClipsTemplateTests", Guid.NewGuid().ToString("N"));

    public StudioPlanTemplateTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string LocalFolder => Path.Combine(_root, "Local");

    private StudioPlanTemplateStore NewStore() => new(BuiltInFolder, LocalFolder);

    public static TheoryData<string> TemplateCases()
    {
        var data = new TheoryData<string>();
        foreach (var item in Cases().EnumerateArray())
        {
            data.Add(item.GetProperty("file").GetString()!);
        }

        return data;
    }

    public static TheoryData<string> BuiltInFiles()
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.EnumerateFiles(BuiltInFolder, "*" + StudioPlanTemplate.FileExtension).Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetFileName(file));
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(TemplateCases))]
    public void SharedTemplateCasesMatch(string file)
    {
        var expected = Cases().EnumerateArray().Single(item => item.GetProperty("file").GetString() == file);
        var json = File.ReadAllText(Path.Combine(TemplateFixtures, file));

        switch (expected.GetProperty("result").GetString())
        {
            case "valid":
                var read = StudioPlanTemplateJson.Read(json);
                Assert.Equal(expected.GetProperty("name").GetString(), read.Template.Name);
                var segments = expected.GetProperty("segments").EnumerateArray().ToArray();
                Assert.Equal(segments.Length, read.Template.Segments.Count);
                for (var i = 0; i < segments.Length; i++)
                {
                    var segment = read.Template.Segments[i];
                    Assert.Equal(segments[i].GetProperty("title").GetString(), segment.Title);
                    Assert.Equal(segments[i].GetProperty("captureMode").GetString(), StudioCaptureModeJsonConverter.Format(segment.Capture?.Mode ?? StudioCaptureMode.Ask));
                    var layout = segments[i].GetProperty("layout");
                    Assert.Equal(layout.ValueKind == JsonValueKind.Null ? null : layout.GetString(), segment.Layout is { } value ? StudioOptionalLayoutJsonConverter.Format(value) : null);
                }

                Assert.Equal(expected.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()!), read.Warnings);
                break;
            case var result:
                var error = Assert.Throws<StudioPlanTemplateInvalidException>(() => StudioPlanTemplateJson.Read(json));
                Assert.Equal(expected.GetProperty("errorField").GetString(), error.Field);
                Assert.Equal(result == "newerVersion", error.IsNewerVersion);
                break;
        }
    }

    [Theory]
    [MemberData(nameof(BuiltInFiles))]
    public void BuiltInTemplatesAreValid_WithoutWarnings_AndSurviveARewrite(string file)
    {
        var read = StudioPlanTemplateJson.Read(File.ReadAllText(Path.Combine(BuiltInFolder, file)));

        Assert.Empty(read.Warnings);
        var written = StudioPlanTemplateJson.Write(read.Template);
        Assert.Equal(written, StudioPlanTemplateJson.Write(StudioPlanTemplateJson.Read(written).Template));
        Assert.Empty(StudioPlanTemplateJson.Read(written).Warnings);
    }

    [Fact]
    public void ValuesThatWerentRecognized_AreToldInOneSentence_AndATemplateWithoutAnySaysNothing()
    {
        var lenient = StudioPlanTemplateJson.Read(File.ReadAllText(Path.Combine(TemplateFixtures, "warnings.tinyclips-plan.json")));
        var builtIn = NewStore().Get("builtin:tutorial");

        Assert.Equal("3 settings in “Lenient” weren't recognized, so their segments use the defaults instead.", lenient.WarningMessage);
        Assert.Equal("One setting in “Demo” wasn't recognized, so its segment uses the default instead.", StudioPlanTemplateReadResult.DescribeWarnings("Demo", 1));
        Assert.Null(builtIn.WarningMessage);
    }

    [Fact]
    public void BuiltInsAreListedFirst_InTheOfferedOrder_ThenLocalTemplatesByName()
    {
        var store = NewStore();
        store.Save(new StudioPlanTemplate { Name = "Zebra", Segments = [new() { Title = "One" }] });
        store.Save(new StudioPlanTemplate { Name = "apple", Segments = [new() { Title = "One" }, new() { Title = "Two" }] });

        var list = store.List();

        Assert.Equal(
            ["builtin:basic-video", "builtin:tutorial", "builtin:feature-announcement", "apple", "Zebra"],
            list.Select(info => info.Id));
        Assert.All(list.Take(3), info => Assert.True(info.IsBuiltIn));
        Assert.Equal(("apple", 2, false, (string?)null), (list[3].Name, list[3].SegmentCount, list[3].IsBuiltIn, list[3].Error));
        Assert.Equal(["Intro", "Demo Recording", "Outro"], store.Get("builtin:basic-video").Template.Segments.Select(segment => segment.Title));
    }

    [Fact]
    public void BasicVideoUsesCameraForIntroAndOutro_AndAsksForTheDemo()
    {
        var segments = NewStore().Get("builtin:basic-video").Template.CreateSegments();

        Assert.Equal(
            [StudioCaptureMode.Camera, StudioCaptureMode.Ask, StudioCaptureMode.Camera],
            segments.Select(segment => segment.Capture?.Mode ?? StudioCaptureMode.Ask));
        Assert.Equal(
            [StudioLayout.Camera, (StudioLayout?)null, StudioLayout.Camera],
            segments.Select(segment => segment.Layout));
    }

    [Fact]
    public void HidingBuiltIns_PersistsAndRestoresWithoutChangingTemplatesOrPlans()
    {
        var store = NewStore();
        var before = StudioPlanTemplateJson.Write(store.Get("builtin:basic-video").Template);
        var plan = store.Get("builtin:basic-video").Template.CreateSegments();
        var local = store.Save(store.Get("builtin:basic-video").Template);
        store.SetHidden("builtin:basic-video", true);
        store.SetHidden("builtin:tutorial", true);

        var reopened = NewStore();
        Assert.True(reopened.List().Single(info => info.Id == "builtin:basic-video").IsHidden);
        Assert.False(reopened.List().Single(info => info.Id == local).IsHidden);
        Assert.Equal(before, StudioPlanTemplateJson.Write(reopened.Get("builtin:basic-video").Template));
        Assert.Equal(["Intro", "Demo Recording", "Outro"], plan.Select(segment => segment.Title));
        reopened.SetHidden("builtin:basic-video", false);
        reopened.SetHidden("builtin:basic-video", false);
        Assert.False(NewStore().List().Single(info => info.Id == "builtin:basic-video").IsHidden);
        Assert.True(NewStore().List().Single(info => info.Id == "builtin:tutorial").IsHidden);
        Assert.Throws<InvalidOperationException>(() => store.SetHidden(local, true));
        Assert.Throws<StudioPlanTemplateNotFoundException>(() => store.SetHidden("builtin:../outside", true));
    }

    [Fact]
    public void HidingReportsStorageFailures_WithoutHidingTheTemplate()
    {
        Directory.CreateDirectory(LocalFolder);
        File.WriteAllText(Path.Combine(LocalFolder, "HiddenBuiltIns"), "not a directory");
        var store = NewStore();

        Assert.Throws<IOException>(() => store.SetHidden("builtin:basic-video", true));
        Assert.False(store.List().Single(info => info.Id == "builtin:basic-video").IsHidden);
    }

    [Fact]
    public void WritingKeepsOnlyTemplateFields_TrimsTitles_AndEndsWithANewline()
    {
        var read = StudioPlanTemplateJson.Read(File.ReadAllText(Path.Combine(TemplateFixtures, "valid.tinyclips-plan.json")));

        var written = StudioPlanTemplateJson.Write(read.Template);

        Assert.DoesNotContain("futureField", written);
        Assert.DoesNotContain("ignored-id", written);
        Assert.DoesNotContain("\"status\"", written);
        Assert.DoesNotContain("\r", written);
        Assert.Contains("\n  \"name\": \"Weekly update\",\n", written);
        Assert.Contains("\"title\": \"Highlights\"", written);
        Assert.EndsWith("}\n", written);
        Assert.Equal(written, StudioPlanTemplateJson.Write(StudioPlanTemplateJson.Read(written).Template));

        var first = StudioPlanTemplateJson.Read(written).Template.Segments[0];
        Assert.Equal(("Studio Display", 1), (first.Capture!.Display!.Name, first.Capture.Display.Index));
        Assert.Equal((true, "Podcast Mic", false, true, "FaceTime HD Camera"),
            (first.Recording!.Microphone, first.Recording.MicrophoneDevice, first.Recording.SystemAudio, first.Recording.Camera, first.Recording.CameraDevice));
    }

    [Fact]
    public void APlanSavedAsATemplate_KeepsItsIntent_AndAppliesAsNewSegments()
    {
        var longTitle = string.Concat(Enumerable.Repeat("👍🏽", 130));
        var plan = new StudioPlan
        {
            Segments =
            [
                new StudioPlanSegment
                {
                    Id = "a", Title = "  ", Notes = "", Script = "Say hello.", Status = StudioSegmentStatus.Recorded, ActiveTakeId = "t",
                    Recording = new StudioPlanRecording(), Layout = StudioLayout.Bubble,
                    Takes = [new StudioPlanTake { Id = "t", Name = "Take 1", SourceIds = ["src"] }],
                },
                new StudioPlanSegment { Id = "b", Title = longTitle, Capture = new StudioPlanCapture { Mode = StudioCaptureMode.Window }, Recording = new StudioPlanRecording { Camera = false } },
            ],
        };

        var template = StudioPlanTemplate.FromPlan(" Mine ", " ", plan);

        Assert.Equal(("Mine", (string?)null), (template.Name, template.Description));
        Assert.Equal(StudioPlanTemplate.UntitledSegment, template.Segments[0].Title);
        Assert.Equal((null, "Say hello.", null, StudioLayout.Bubble), (template.Segments[0].Notes, template.Segments[0].Script, template.Segments[0].Recording, template.Segments[0].Layout));
        Assert.Equal(string.Concat(Enumerable.Repeat("👍🏽", 120)), template.Segments[1].Title);
        Assert.Equal(StudioCaptureMode.Window, template.Segments[1].Capture!.Mode);

        var next = 0;
        var applied = StudioPlanTemplateJson.Read(StudioPlanTemplateJson.Write(template)).Template.CreateSegments(() => $"id-{next++}");

        Assert.Equal(["id-0", "id-1"], applied.Select(segment => segment.Id));
        Assert.All(applied, segment => Assert.Equal(StudioSegmentStatus.NotRecorded, segment.Status));
        Assert.All(applied, segment => Assert.Empty(segment.Takes));
        Assert.All(applied, segment => Assert.Null(segment.ActiveTakeId));
        Assert.False(applied[1].Recording!.Camera);
        Assert.Equal(36, StudioPlanTemplate.FromPlan("x", null, plan).CreateSegments()[0].Id.Length);
    }

    [Fact]
    public void APlanThatBreaksATemplateRule_IsNotWritten_AndTheFieldIsNamed()
    {
        var tooMany = new StudioPlan { Segments = Enumerable.Range(0, 51).Select(i => new StudioPlanSegment { Id = $"s{i}", Title = $"S{i}" }).ToArray() };
        var longNotes = new StudioPlan { Segments = [new StudioPlanSegment { Id = "s", Title = "S", Notes = new string('n', 4001) }] };

        Assert.Equal("segments", Assert.Throws<StudioPlanTemplateInvalidException>(() => StudioPlanTemplateJson.Write(StudioPlanTemplate.FromPlan("x", null, tooMany))).Field);
        Assert.Equal("segments[0].notes", Assert.Throws<StudioPlanTemplateInvalidException>(() => StudioPlanTemplateJson.Write(StudioPlanTemplate.FromPlan("x", null, longNotes))).Field);
        Assert.Equal("segments", Assert.Throws<StudioPlanTemplateInvalidException>(() => StudioPlanTemplateJson.Write(StudioPlanTemplate.FromPlan("x", null, new StudioPlan()))).Field);
    }

    [Theory]
    [InlineData("type mismatch", """{"format":"tinyclips-plan-template","version":1,"name":"N","segments":[{"title":"T","notes":5}]}""", "segments[0].notes")]
    [InlineData("bad boolean", """{"format":"tinyclips-plan-template","version":1,"name":"N","segments":[{"title":"T","recording":{"camera":"yes"}}]}""", "segments[0].recording.camera")]
    [InlineData("negative display", """{"format":"tinyclips-plan-template","version":1,"name":"N","segments":[{"title":"T","capture":{"display":{"index":-1}}}]}""", "segments[0].capture.display.index")]
    [InlineData("blank name", """{"format":"tinyclips-plan-template","version":1,"name":"  ","segments":[{"title":"T"}]}""", "name")]
    [InlineData("not an object", """[1]""", "")]
    [InlineData("not JSON", """{"format":""", "")]
    [InlineData("version zero", """{"format":"tinyclips-plan-template","version":0,"name":"N","segments":[{"title":"T"}]}""", "version")]
    public void TemplatesThatBreakTheRules_AreRejected_NamingTheField(string because, string json, string field)
    {
        var error = Assert.Throws<StudioPlanTemplateInvalidException>(() => StudioPlanTemplateJson.Read(json));

        Assert.True(field == error.Field, $"{because}: expected '{field}', got '{error.Field}'.");
        Assert.False(error.IsNewerVersion);
    }

    [Fact]
    public void ATemplateLargerThanOneMegabyte_IsRejected_InTextAndOnDisk()
    {
        var json = """{"format":"tinyclips-plan-template","version":1,"name":"N","segments":[{"title":"T"}]}""" + new string(' ', StudioPlanTemplate.MaxFileBytes);
        Directory.CreateDirectory(LocalFolder);
        File.WriteAllText(Path.Combine(LocalFolder, "Huge" + StudioPlanTemplate.FileExtension), json);

        Assert.Equal(string.Empty, Assert.Throws<StudioPlanTemplateInvalidException>(() => StudioPlanTemplateJson.Read(json)).Field);
        var store = NewStore();
        Assert.Throws<StudioPlanTemplateInvalidException>(() => store.Get("Huge"));
        Assert.NotNull(store.List().Single(info => info.Id == "Huge").Error);
    }

    [Theory]
    [InlineData("Bug report", "Bug report")]
    [InlineData("  a/b:c*?  ", "abc")]
    [InlineData("Release 2.0 — notes!", "Release 20  notes")]
    [InlineData("???", "Template")]
    [InlineData("", "Template")]
    [InlineData("con", "con_")]
    [InlineData("LPT9", "LPT9_")]
    [InlineData("Cafe\u0301 ²", "Café")]
    [InlineData("日本語のデモ", "日本語のデモ")]
    public void FileStemsKeepLettersDigitsSpacesHyphensAndUnderscores(string name, string stem) =>
        Assert.Equal(stem, StudioPlanTemplateStore.FileStem(name));

    [Fact]
    public void FileStemsAreCutTo80Characters_AndTrimmedAgain()
    {
        Assert.Equal(new string('x', 80), StudioPlanTemplateStore.FileStem(new string('x', 100)));
        Assert.Equal(new string('x', 79), StudioPlanTemplateStore.FileStem(new string('x', 79) + " y"));
        Assert.Equal(string.Concat(Enumerable.Repeat("𝒜", 80)), StudioPlanTemplateStore.FileStem(string.Concat(Enumerable.Repeat("𝒜", 90))));
    }

    [Fact]
    public void SavingOverAnExistingTemplate_NeedsReplace()
    {
        var store = NewStore();
        var first = new StudioPlanTemplate { Name = "Weekly", Segments = [new() { Title = "Old" }] };
        var second = new StudioPlanTemplate { Name = "weekly", Segments = [new() { Title = "New" }] };

        Assert.Equal("Weekly", store.Save(first));
        Assert.Equal("weekly", Assert.Throws<StudioPlanTemplateExistsException>(() => store.Save(second)).Id);
        Assert.Equal("Old", store.Get("Weekly").Template.Segments[0].Title);

        store.Save(second, replace: true);

        Assert.Equal("New", store.Get("Weekly").Template.Segments[0].Title);
        Assert.Single(Directory.EnumerateFiles(LocalFolder));
    }

    [Fact]
    public void ABuiltInExportsImportsAsALocalCopy_AndCanNotBeDeleted()
    {
        var store = NewStore();
        var exported = Path.Combine(_root, "Out", "basic.tinyclips-plan.json");

        store.Export("builtin:basic-video", exported);
        var (id, warnings) = store.Import(exported);

        Assert.Equal(("Basic video", 0), (id, warnings.Count));
        Assert.Equal(StudioPlanTemplateJson.Write(store.Get("builtin:basic-video").Template), File.ReadAllText(Path.Combine(LocalFolder, "Basic video" + StudioPlanTemplate.FileExtension)));
        Assert.Throws<StudioPlanTemplateExistsException>(() => store.Import(exported));
        Assert.Throws<IOException>(() => store.Export("builtin:basic-video", exported));
        store.Export("Basic video", exported, replace: true);

        Assert.Throws<InvalidOperationException>(() => store.Delete("builtin:basic-video"));
        store.Delete("Basic video");
        Assert.Throws<StudioPlanTemplateNotFoundException>(() => store.Get("Basic video"));
        Assert.True(File.Exists(Path.Combine(BuiltInFolder, "basic-video" + StudioPlanTemplate.FileExtension)));
    }

    [Fact]
    public void ImportReportsWarnings_AndRejectsInvalidFilesWithoutSavingThem()
    {
        var store = NewStore();

        var (id, warnings) = store.Import(Path.Combine(TemplateFixtures, "warnings.tinyclips-plan.json"));

        Assert.Equal("Lenient", id);
        Assert.Equal(3, warnings.Count);
        Assert.Empty(StudioPlanTemplateJson.Read(File.ReadAllText(Path.Combine(LocalFolder, "Lenient" + StudioPlanTemplate.FileExtension))).Warnings);
        Assert.Throws<StudioPlanTemplateInvalidException>(() => store.Import(Path.Combine(TemplateFixtures, "missing-title.tinyclips-plan.json")));
        Assert.Single(Directory.EnumerateFiles(LocalFolder));
    }

    [Theory]
    [InlineData("..\\secret")]
    [InlineData("../secret")]
    [InlineData("sub\\secret")]
    [InlineData("builtin:..\\Local\\secret")]
    [InlineData("builtin:")]
    [InlineData("..")]
    [InlineData("")]
    public void IdsThatLeaveTheirFolder_AreNotFound(string id)
    {
        File.WriteAllText(Path.Combine(_root, "secret" + StudioPlanTemplate.FileExtension), StudioPlanTemplateJson.Write(new StudioPlanTemplate { Name = "S", Segments = [new() { Title = "T" }] }));
        Directory.CreateDirectory(Path.Combine(LocalFolder, "sub"));
        File.Copy(Path.Combine(_root, "secret" + StudioPlanTemplate.FileExtension), Path.Combine(LocalFolder, "sub", "secret" + StudioPlanTemplate.FileExtension));
        var store = NewStore();

        Assert.Throws<StudioPlanTemplateNotFoundException>(() => store.Get(id));
        if (!StudioPlanTemplateStore.IsBuiltIn(id))
        {
            Assert.Throws<StudioPlanTemplateNotFoundException>(() => store.Delete(id));
        }

        Assert.True(File.Exists(Path.Combine(_root, "secret" + StudioPlanTemplate.FileExtension)));
        Assert.True(File.Exists(Path.Combine(LocalFolder, "sub", "secret" + StudioPlanTemplate.FileExtension)));
    }

    [Fact]
    public void AnUnreadableLocalTemplate_IsListedWithItsError_AndCanBeDeleted()
    {
        Directory.CreateDirectory(LocalFolder);
        File.WriteAllBytes(Path.Combine(LocalFolder, "Broken" + StudioPlanTemplate.FileExtension), [0xFF, 0xFE, 0x00]);
        var store = NewStore();

        var broken = store.List().Single(info => info.Id == "Broken");

        Assert.Equal(("Broken", 0, false), (broken.Name, broken.SegmentCount, broken.IsBuiltIn));
        Assert.False(string.IsNullOrEmpty(broken.Error));
        store.Delete("Broken");
        Assert.DoesNotContain(store.List(), info => info.Id == "Broken");
    }

    [Fact]
    public void AMissingLocalFolder_ListsOnlyTheBuiltIns()
    {
        var store = NewStore();

        store.SetHidden("builtin:basic-video", false);
        Assert.Equal(3, store.List().Count);
        Assert.False(Directory.Exists(LocalFolder));
    }

    private static JsonElement Cases()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(TemplateFixtures, "cases.json")));
        return document.RootElement.GetProperty("cases").Clone();
    }
}
