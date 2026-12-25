using System.Reflection;
using TinyClips.Core.Automation;

namespace TinyClips.Core.Tests;

public sealed class AutomationContractTests
{
    [Theory]
    [InlineData("capture")]
    [InlineData("editor")]
    [InlineData("recording")]
    [InlineData("studio")]
    [InlineData("library")]
    [InlineData("agents")]
    [InlineData("help")]
    public void GuideTopicsAreOptionalAndValidatedBeforeOpening(string topic)
    {
        Assert.True(AutomationContract.Default.TryGetCommand("app.open", out var command));
        Assert.Equal("read", command.Scope);
        var supplied = new System.Text.Json.Nodes.JsonObject { ["window"] = "guide", ["guideTopic"] = topic };
        Assert.True(AutomationHost.TryValidateParams(command, supplied, out var validated, out _));
        Assert.Equal(topic, validated["guideTopic"]!.GetValue<string>());
        supplied.Remove("guideTopic");
        Assert.True(AutomationHost.TryValidateParams(command, supplied, out var omitted, out _));
        Assert.False(omitted.ContainsKey("guideTopic"));
    }

    [Theory]
    [InlineData("""{"window":"settings","guideTopic":"studio"}""")]
    [InlineData("""{"window":"library","guideTopic":"studio"}""")]
    [InlineData("""{"window":"guide","guideTopic":"unknown"}""")]
    [InlineData("""{"window":"guide","guideTopic":"Studio"}""")]
    [InlineData("""{"window":"guide","guideTopic":1}""")]
    [InlineData("""{"window":"guide","guideTopic":null}""")]
    public void GuideTopicsRejectInvalidValuesAndOtherWindows(string json)
    {
        Assert.True(AutomationContract.Default.TryGetCommand("app.open", out var command));
        Assert.False(AutomationHost.TryValidateParams(command,
            System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject(), out _, out var error));
        Assert.Contains("guideTopic", error);
    }

    [Fact]
    public void EmbeddedContract_Loads()
    {
        var contract = AutomationContract.Default;
        Assert.Equal(1, contract.ProtocolVersion);
        Assert.NotEmpty(contract.Commands);
        Assert.Equal(
            [AutomationSessionCommands.Hello, AutomationSessionCommands.Pair, AutomationSessionCommands.PairStatus],
            contract.SessionCommands);
    }

    [Fact]
    public void SensitiveScopes_AreDeleteAndDiscard()
    {
        var contract = AutomationContract.Default;
        Assert.Equal(["delete", "discard"], contract.SensitiveScopes.Order());
        Assert.All(contract.SensitiveScopes, scope => Assert.True(contract.Scopes.ContainsKey(scope)));
    }

    [Fact]
    public void UploadScope_IsRetired()
    {
        var contract = AutomationContract.Default;
        Assert.Contains("upload", contract.RetiredScopes);
        Assert.False(contract.Scopes.ContainsKey("upload"));
        Assert.False(contract.TryGetCommand("library.upload", out _));
    }

    [Fact]
    public void EveryCommand_UsesAKnownScope_AndHasAUniqueName()
    {
        var contract = AutomationContract.Default;
        Assert.All(contract.Commands, command => Assert.True(contract.Scopes.ContainsKey(command.Scope), command.Name));
        Assert.Equal(contract.Commands.Count, contract.Commands.Select(c => c.Name).Distinct().Count());
        Assert.DoesNotContain(contract.Commands, c => contract.IsSessionCommand(c.Name));
    }

    [Fact]
    public void DestructiveCommands_NeedSensitiveScopes()
    {
        var contract = AutomationContract.Default;
        foreach (var name in new[] { "library.delete", "recording.discard", "recording.restart", "studio.plan.take.delete", "studio.plan.template.delete" })
        {
            Assert.True(contract.TryGetCommand(name, out var command), name);
            Assert.True(contract.IsSensitiveScope(command.Scope), name);
        }
    }

    [Fact]
    public void TargetedRecordingAndScrollingCommands_HaveExpectedScopesAndTargets()
    {
        var contract = AutomationContract.Default;
        foreach (var name in new[] { "recording.startVideo", "recording.startGif", "capture.scrolling.start" })
        {
            Assert.True(contract.TryGetCommand(name, out var command), name);
            Assert.Contains(command.Scope, new[] { "record", "capture" });
            Assert.Contains("screen", command.Parameters["mode"].AllowedValues!);
            Assert.Contains("region", command.Parameters["mode"].AllowedValues!);
            Assert.Contains("window", command.Parameters["mode"].AllowedValues!);
            Assert.Contains("displayId", command.Parameters.Keys);
            Assert.Contains("windowId", command.Parameters.Keys);
            Assert.Contains("region", command.Parameters.Keys);
        }

        Assert.True(contract.TryGetCommand("capture.scrolling.cancel", out var cancel));
        Assert.Equal("discard", cancel.Scope);
        Assert.True(contract.IsSensitiveScope(cancel.Scope));
    }

    [Fact]
    public void VideoDeviceOverridesPreserveOmissionAndValidateBooleanValues()
    {
        Assert.True(AutomationContract.Default.TryGetCommand("recording.startVideo", out var video));
        Assert.Equal("record", video.Scope);
        Assert.True(AutomationHost.TryValidateParams(video, null, out var omitted, out _));
        Assert.False(omitted.ContainsKey("microphone"));
        Assert.False(omitted.ContainsKey("camera"));

        var choices = System.Text.Json.Nodes.JsonNode.Parse("""{"microphone":false,"camera":true,"studio":true}""")!.AsObject();
        Assert.True(AutomationHost.TryValidateParams(video, choices, out var validated, out _));
        Assert.False(validated["microphone"]!.GetValue<bool>());
        Assert.True(validated["camera"]!.GetValue<bool>());
        choices["camera"] = "true";
        Assert.False(AutomationHost.TryValidateParams(video, choices, out _, out var error));
        Assert.Contains("camera", error);
    }

    [Fact]
    public void StudioCommands_HaveExpectedScopesAndOptimisticEditParameters()
    {
        var contract = AutomationContract.Default;
        Assert.True(contract.TryGetCommand("studio.projects.list", out var list));
        Assert.Equal("read", list.Scope);
        Assert.Contains("isReadable", list.Description);
        Assert.Contains("studio.project.delete", list.Description);
        Assert.True(contract.TryGetCommand("studio.project.delete", out var delete));
        Assert.Equal("delete", delete.Scope);
        Assert.True(delete.Parameters["projectId"].Required);
        Assert.True(contract.TryGetCommand("studio.project.open", out var open));
        Assert.Equal("edit", open.Scope);
        Assert.True(open.Parameters["projectId"].Required);
        Assert.True(contract.TryGetCommand("studio.project.get", out var get));
        Assert.Equal("read", get.Scope);
        Assert.True(contract.TryGetCommand("studio.project.saveCopy", out var copy));
        Assert.Equal("export", copy.Scope);
        Assert.True(copy.Parameters["projectId"].Required);
        Assert.True(copy.Parameters["folderName"].Required);
        Assert.True(contract.TryGetCommand("studio.project.edit", out var edit));
        Assert.Equal("edit", edit.Scope);
        Assert.True(edit.Parameters["projectId"].Required);
        Assert.True(edit.Parameters["expectedModifiedAt"].Required);
        Assert.True(edit.Parameters["expectedRevision"].Required);
        Assert.True(edit.Parameters["patch"].Required);
        Assert.True(contract.TryGetCommand("studio.zoom.suggest", out var suggest));
        Assert.Equal("read", suggest.Scope);
        Assert.True(contract.TryGetCommand("studio.export.options", out var exportOptions));
        Assert.Equal("read", exportOptions.Scope);
        Assert.True(contract.TryGetCommand("studio.export", out var export));
        Assert.Equal("export", export.Scope);
        Assert.True(export.Parameters["outputPath"].Required);
        Assert.True(contract.TryGetCommand("studio.export.audio", out var audioExport));
        Assert.Equal("export", audioExport.Scope);
        Assert.True(audioExport.Parameters["projectId"].Required);
        Assert.True(audioExport.Parameters["outputPath"].Required);
        Assert.False(audioExport.Parameters["quality"].Required);
        Assert.True(contract.TryGetCommand("studio.export.frame", out var frameExport));
        Assert.Equal("export", frameExport.Scope);
        Assert.True(frameExport.Parameters["projectId"].Required);
        Assert.True(frameExport.Parameters["outputPath"].Required);
        Assert.True(frameExport.Parameters["time"].Required);
        Assert.True(contract.TryGetCommand("studio.captions.check", out var captionCheck));
        Assert.Equal("read", captionCheck.Scope);
        Assert.True(contract.TryGetCommand("studio.captions.import", out var captionImport));
        Assert.Equal("edit", captionImport.Scope);
        Assert.True(captionImport.Parameters["text"].Required);
        Assert.True(captionImport.Parameters["expectedRevision"].Required);
        Assert.False(captionImport.Parameters["timing"].Required);
        Assert.True(contract.TryGetCommand("studio.captions.fix", out var captionFix));
        Assert.Equal("edit", captionFix.Scope);
        Assert.True(captionFix.Parameters["expectedModifiedAt"].Required);
        Assert.True(contract.TryGetCommand("studio.captions.export", out var captionExport));
        Assert.Equal("export", captionExport.Scope);
        Assert.True(captionExport.Parameters["outputPath"].Required);
        Assert.True(contract.TryGetCommand("studio.captions.models", out var captionModels));
        Assert.Equal("read", captionModels.Scope);
        Assert.True(contract.TryGetCommand("studio.captions.generate", out var captionGenerate));
        Assert.Equal("edit", captionGenerate.Scope);
        Assert.True(captionGenerate.Parameters["expectedRevision"].Required);
        Assert.False(captionGenerate.Parameters["model"].Required);
        Assert.False(captionGenerate.Parameters["allowModelDownload"].Required);
        Assert.False(captionGenerate.Parameters["language"].Required);
    }

    [Fact]
    public void StudioPlanCommands_HaveExpectedScopesAndOptimisticEditParameters()
    {
        var contract = AutomationContract.Default;
        var scopes = new Dictionary<string, string>
        {
            ["studio.plan.get"] = "read",
            ["studio.plan.next"] = "read",
            ["studio.plan.create"] = "edit",
            ["studio.plan.edit"] = "edit",
            ["studio.plan.take.select"] = "edit",
            ["studio.plan.take.delete"] = "delete",
            ["studio.plan.segment.record"] = "record",
            ["studio.plan.segment.import"] = "edit",
            ["studio.plan.template.list"] = "read",
            ["studio.plan.template.get"] = "read",
            ["studio.plan.template.save"] = "edit",
            ["studio.plan.template.import"] = "edit",
            ["studio.plan.template.export"] = "export",
            ["studio.plan.template.delete"] = "delete",
        };
        foreach (var (name, scope) in scopes)
        {
            Assert.True(contract.TryGetCommand(name, out var command), name);
            Assert.Equal(scope, command.Scope);
        }

        var styleScopes = new Dictionary<string, string>
        {
            ["studio.style.list"] = "read",
            ["studio.style.get"] = "read",
            ["studio.style.save"] = "edit",
            ["studio.style.apply"] = "edit",
            ["studio.style.delete"] = "delete",
            ["screenshot.style.list"] = "read",
            ["screenshot.style.get"] = "read",
            ["screenshot.style.save"] = "edit",
            ["screenshot.style.delete"] = "delete",
        };
        foreach (var (name, scope) in styleScopes)
        {
            Assert.True(contract.TryGetCommand(name, out var command), name);
            Assert.Equal(scope, command.Scope);
        }

        Assert.True(contract.TryGetCommand("studio.style.apply", out var apply));
        Assert.True(apply.Parameters["expectedModifiedAt"].Required);
        Assert.True(apply.Parameters["expectedRevision"].Required);

        Assert.True(contract.TryGetCommand("studio.plan.segment.record", out var record));
        Assert.Equal(["edit"], record.AdditionalScopes);
        Assert.Contains("windowArea", record.Parameters["mode"].AllowedValues!);
        Assert.DoesNotContain("projectTime", record.Parameters.Keys);

        foreach (var name in new[] { "studio.plan.edit", "studio.plan.take.select", "studio.plan.take.delete", "studio.plan.segment.record", "studio.plan.segment.import" })
        {
            Assert.True(contract.TryGetCommand(name, out var command), name);
            Assert.True(command.Parameters["projectId"].Required, name);
            Assert.True(command.Parameters["expectedModifiedAt"].Required, name);
            Assert.True(command.Parameters["expectedRevision"].Required, name);
        }

        // Creating a new planned project has no project to check against yet.
        Assert.True(contract.TryGetCommand("studio.plan.create", out var create));
        Assert.All(create.Parameters.Values, parameter => Assert.False(parameter.Required));
        Assert.True(contract.TryGetCommand("studio.plan.edit", out var edit));
        Assert.Equal("array", edit.Parameters["ops"].Type);
    }

    [Fact]
    public void MediaEditCommands_UseEditScopeAndRequiredRange()
    {
        var contract = AutomationContract.Default;
        Assert.True(contract.TryGetCommand("editor.trim", out var trim));
        Assert.Equal("edit", trim.Scope);
        Assert.True(trim.Parameters["path"].Required);
        Assert.True(trim.Parameters["start"].Required);
        Assert.True(trim.Parameters["end"].Required);
        Assert.False(trim.Parameters["removeAudio"].Required);
        Assert.True(contract.TryGetCommand("editor.saveFrame", out var saveFrame));
        Assert.Equal("edit", saveFrame.Scope);
        Assert.True(saveFrame.Parameters["path"].Required);
        Assert.False(saveFrame.Parameters["time"].Required);
        Assert.False(saveFrame.Parameters["frame"].Required);
        Assert.True(contract.Errors.ContainsKey(AutomationErrorCodes.Conflict));
    }

    [Fact]
    public void ErrorCodes_ContainEveryConstant()
    {
        var contract = AutomationContract.Default;
        var constants = typeof(AutomationErrorCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(f => (string)f.GetValue(null)!)
            .ToHashSet();
        Assert.True(constants.SetEquals(contract.Errors.Keys));
        Assert.DoesNotContain("pro_required", contract.Errors.Keys);
    }

    [Fact]
    public void Parameters_CarryTypesEnumsAndDefaults()
    {
        var contract = AutomationContract.Default;
        Assert.True(contract.TryGetCommand("capture.screenshot", out var screenshot));
        var mode = screenshot.Parameters["mode"];
        Assert.Equal("string", mode.Type);
        Assert.Contains("screen", mode.AllowedValues!);
        Assert.Equal("screen", mode.DefaultValue!.Value.GetString());

        Assert.True(contract.TryGetCommand("editor.open", out var editor));
        Assert.True(editor.Parameters["path"].Required);
        Assert.Equal("legacy", editor.Parameters["resultFormat"].DefaultValue!.Value.GetString());
        Assert.Contains("standard", editor.Parameters["resultFormat"].AllowedValues!);
    }

    [Fact]
    public void ValidateParams_FillsDefaults_AndRejectsBadValues()
    {
        var contract = AutomationContract.Default;
        Assert.True(contract.TryGetCommand("library.list", out var list));

        Assert.True(AutomationHost.TryValidateParams(list, null, out var filled, out _));
        Assert.Equal(20, filled["limit"]!.GetValue<int>());
        Assert.Equal("all", filled["kind"]!.GetValue<string>());

        Assert.False(AutomationHost.TryValidateParams(
            list, new System.Text.Json.Nodes.JsonObject { ["kind"] = "audio" }, out _, out var error));
        Assert.Contains("kind", error);

        Assert.False(AutomationHost.TryValidateParams(
            list, new System.Text.Json.Nodes.JsonObject { ["limit"] = "ten" }, out _, out _));

        foreach (var key in new[] { "query", "since", "before", "cursor" })
        {
            Assert.False(AutomationHost.TryValidateParams(
                list, new System.Text.Json.Nodes.JsonObject { [key] = null }, out _, out error));
            Assert.Contains(key, error);
        }
        Assert.True(AutomationHost.TryValidateParams(
            list, new System.Text.Json.Nodes.JsonObject { ["kind"] = null }, out filled, out _));
        Assert.Equal("all", filled["kind"]!.GetValue<string>());

        Assert.True(contract.TryGetCommand("library.delete", out var delete));
        Assert.False(AutomationHost.TryValidateParams(delete, new System.Text.Json.Nodes.JsonObject(), out _, out error));
        Assert.Contains("path", error);

        Assert.True(contract.TryGetCommand("studio.style.apply", out var applyStyle));
        Assert.False(AutomationHost.TryValidateParams(
            applyStyle, new System.Text.Json.Nodes.JsonObject { ["unexpected"] = true }, out _, out error));
        Assert.Contains("unexpected", error);

        Assert.True(contract.TryGetCommand("screenshot.style.save", out var saveScreenshotStyle));
        Assert.False(AutomationHost.TryValidateParams(
            saveScreenshotStyle, new System.Text.Json.Nodes.JsonObject { ["unexpected"] = true }, out _, out error));
        Assert.Contains("unexpected", error);
    }
}
