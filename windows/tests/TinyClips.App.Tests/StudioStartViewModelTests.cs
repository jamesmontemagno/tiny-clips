using TinyClips.App.Models.Studio;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Studio;
using TinyClips.Core.Tests;

namespace TinyClips.App.Tests;

/// <summary>What the Studio start chooser (#593) offers besides Record now, and how importing a template from it ends.</summary>
public sealed class StudioStartViewModelTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "TinyClipsAppTests", Guid.NewGuid().ToString("N"));
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 7, 9, 0, 0, TimeSpan.Zero));
    private readonly StudioProjectStore _projects;
    private readonly StudioPlanTemplateStore _templates;

    public StudioStartViewModelTests()
    {
        Directory.CreateDirectory(BuiltInFolder);
        _projects = new StudioProjectStore(Path.Combine(_directory, "Projects"), _time);
        _templates = new StudioPlanTemplateStore(BuiltInFolder, Path.Combine(_directory, "Local"));
    }

    private string BuiltInFolder => Path.Combine(_directory, "BuiltIn");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public async Task OnlyTemplatesThatCanBeRead_AreOffered_EachSayingWhatItIs()
    {
        WriteTemplate(BuiltInFolder, "tutorial", Template("Tutorial", "Teach one thing.", "Intro", "Steps", "Wrap"));
        File.WriteAllText(Path.Combine(BuiltInFolder, "broken" + StudioPlanTemplate.FileExtension), "{ not json");
        WriteTemplate(Path.Combine(_directory, "Local"), "standup", Template("Standup", null, "Update"));
        var chooser = new StudioStartViewModel(_templates, _projects);

        await chooser.LoadAsync();

        Assert.True(chooser.IsLoaded);
        Assert.True(chooser.HasTemplates);
        Assert.Collection(
            chooser.Templates,
            builtIn =>
            {
                Assert.Equal("builtin:tutorial", builtIn.Id);
                Assert.True(builtIn.HasDescription);
                Assert.Equal("Built-in · 3 segments", builtIn.Detail);
                Assert.Equal("Tutorial, built-in template, 3 segments", builtIn.AccessibleName);
                Assert.Equal("StudioStartTemplate_builtin_tutorial", builtIn.AutomationId);
            },
            own =>
            {
                Assert.Equal("standup", own.Id);
                Assert.False(own.HasDescription);
                Assert.Equal("1 segment", own.Detail);
                Assert.Equal("Standup, your template, 1 segment", own.AccessibleName);
            });
    }

    [Fact]
    public async Task PlansToContinue_AreTheNewestTen_AndTheCardSaysHowManyThereAre()
    {
        var chooser = new StudioStartViewModel(_templates, _projects);
        await chooser.LoadAsync();
        Assert.False(chooser.HasPlans);
        Assert.Equal(string.Empty, chooser.ContinueSummary);

        var only = _projects.CreatePlannedProject("Launch video", null, "1.0").Id;
        await chooser.LoadAsync();
        var plan = Assert.Single(chooser.Plans);
        Assert.Equal(only, plan.ProjectId);
        Assert.Equal("1 segment to record", plan.Detail.Split(" · ")[0]);
        Assert.StartsWith("Launch video, 1 segment to record, last worked on ", plan.AccessibleName, StringComparison.Ordinal);
        Assert.Equal("Pick up “Launch video” where you left off.", chooser.ContinueSummary);

        var ids = new List<string> { only };
        for (var i = 1; i <= StudioStartViewModel.MaxPlans; i++)
        {
            _time.Advance(TimeSpan.FromMinutes(1));
            ids.Add(_projects.CreatePlannedProject($"Plan {i}", null, "1.0").Id);
        }

        await chooser.LoadAsync();

        ids.Reverse();
        Assert.Equal(ids.Take(StudioStartViewModel.MaxPlans), chooser.Plans.Select(item => item.ProjectId));
        Assert.Equal("10 planned projects still have segments to record.", chooser.ContinueSummary);
    }

    [Fact]
    public async Task BuiltInVisibility_UpdatesThePickerAndCanBeRestoredAfterReopening()
    {
        WriteTemplate(BuiltInFolder, "tutorial", Template("Tutorial", null, "Intro", "Steps"));
        WriteTemplate(Path.Combine(_directory, "Local"), "mine", Template("Mine", null, "Demo"));
        var chooser = new StudioStartViewModel(_templates, _projects);
        await chooser.LoadAsync();

        Assert.True((await chooser.SetTemplateHiddenAsync("builtin:tutorial", true)).Succeeded);
        Assert.Equal(new[] { "mine" }, chooser.Templates.Select(item => item.Id));
        Assert.True(Assert.Single(chooser.BuiltInTemplates).IsHidden);

        var reopened = new StudioStartViewModel(_templates, _projects);
        await reopened.LoadAsync();
        Assert.Equal(new[] { "mine" }, reopened.Templates.Select(item => item.Id));
        Assert.True((await reopened.SetTemplateHiddenAsync("builtin:tutorial", false)).Succeeded);
        Assert.Equal(new[] { "builtin:tutorial", "mine" }, reopened.Templates.Select(item => item.Id));
    }

    [Fact]
    public async Task ImportingATemplate_SaysWhatWasntRecognized_AsksBeforeReplacingOne_AndRefusesAFileThatIsNoTemplate()
    {
        var chooser = new StudioStartViewModel(_templates, _projects);
        var lenient = WriteTemplate(_directory, "lenient", """
            {
              "format": "tinyclips-plan-template",
              "version": 1,
              "name": "Lenient",
              "segments": [ { "title": "Unknown layout", "layout": "pictureInPicture" } ]
            }
            """);

        var imported = await chooser.ImportAsync(lenient, replace: false);
        Assert.Equal(StudioStartImportStatus.Imported, imported.Status);
        Assert.Equal("Lenient", _templates.Get(imported.TemplateId!).Template.Name);
        Assert.Equal("One setting in “Lenient” wasn't recognized, so its segment uses the default instead.", imported.Message);

        var again = await chooser.ImportAsync(lenient, replace: false);
        Assert.Equal(StudioStartImportStatus.Exists, again.Status);
        Assert.Null(again.TemplateId);
        Assert.Equal($"You already have a template named “{imported.TemplateId}”. Replace it with this one?", again.Message);

        var replaced = await chooser.ImportAsync(lenient, replace: true);
        Assert.Equal(StudioStartImportStatus.Imported, replaced.Status);
        Assert.Equal(imported.TemplateId, replaced.TemplateId);

        var notATemplate = WriteTemplate(_directory, "settings", """{ "format": "something-else", "version": 1 }""");
        var refused = await chooser.ImportAsync(notATemplate, replace: false);
        Assert.Equal(StudioStartImportStatus.Failed, refused.Status);
        Assert.StartsWith("This file can't be used as a template. ", refused.Message, StringComparison.Ordinal);

        var missing = await chooser.ImportAsync(Path.Combine(_directory, "gone" + StudioPlanTemplate.FileExtension), replace: false);
        Assert.Equal(StudioStartImportStatus.Failed, missing.Status);
        Assert.StartsWith("Tiny Clips couldn't import the template. ", missing.Message, StringComparison.Ordinal);

        await chooser.LoadAsync();
        Assert.Equal([imported.TemplateId], chooser.Templates.Select(item => item.Id));
    }

    private static string Template(string name, string? description, params string[] segments)
    {
        var titles = string.Join(", ", segments.Select(title => $$"""{ "title": "{{title}}" }"""));
        var about = description is null ? string.Empty : $"\"description\": \"{description}\", ";
        return $$"""{ "format": "tinyclips-plan-template", "version": 1, "name": "{{name}}", {{about}}"segments": [ {{titles}} ] }""";
    }

    private static string WriteTemplate(string folder, string stem, string json)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, stem + StudioPlanTemplate.FileExtension);
        File.WriteAllText(path, json);
        return path;
    }
}
