using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TinyClips.Cli.Tests;

public class ContractTests
{
    [Theory]
    [InlineData("""{"width":1080,"height":1920}""", true)]
    [InlineData("null", true)]
    [InlineData("""{"width":641,"height":480}""", false)]
    [InlineData("""{"width":16384}""", false)]
    [InlineData("\"1080p\"", false)]
    public void CanvasSizePatchesAllowEvenDimensionsOrSourceSizing(string size, bool valid)
    {
        var args = JsonNode.Parse("""{"projectId":"p","expectedRevision":"rev","expectedModifiedAt":"now","patch":{"canvas":{"size":SIZE}}}""".Replace("SIZE", size))!.AsObject();
        Assert.Equal(valid, Contract.Validate(Contract.Current.Find("studio.project.edit")!, args) is null);
    }

    [Fact]
    public void EveryCommandUsesADeclaredScopeAndAUniqueName()
    {
        var contract = Contract.Current;
        Assert.NotEmpty(contract.Commands);
        Assert.Equal(contract.Commands.Count, contract.Commands.Select(c => c.Name).Distinct().Count());
        foreach (var command in contract.Commands)
        {
            Assert.True(contract.Scopes.ContainsKey(command.Scope), $"{command.Name} uses unknown scope {command.Scope}");
            Assert.All(command.AdditionalScopes, scope => Assert.True(contract.Scopes.ContainsKey(scope)));
            Assert.Matches("^[a-z]+(?:\\.[a-zA-Z]+)+$", command.Name);
            Assert.Matches("^[a-zA-Z0-9_-]{1,64}$", Contract.ToolName(command.Name));
            Assert.Equal(command, contract.FromToolName(Contract.ToolName(command.Name)));
        }
    }

    [Fact]
    public void SensitiveScopesAreDeleteAndDiscard() =>
        Assert.Equal(["delete", "discard"], Contract.Current.SensitiveScopes.Order());

    [Fact]
    public void EveryCommandHasATitleAndBelongsToADeclaredToolset()
    {
        var contract = Contract.Current;
        var toolsets = contract.Toolsets.Select(t => t.Id).ToArray();
        Assert.Equal("core", toolsets[0]);
        Assert.Equal(toolsets.Length, toolsets.Distinct().Count());
        Assert.All(toolsets, id => Assert.Matches("^[a-z]+(?:-[a-z]+)*$", id));
        Assert.All(contract.Toolsets, t => Assert.False(string.IsNullOrWhiteSpace(t.Title) || string.IsNullOrWhiteSpace(t.Description)));
        foreach (var command in contract.Commands)
        {
            Assert.False(string.IsNullOrWhiteSpace(command.Title), $"{command.Name} has no title");
            Assert.True(command.Title!.Length <= 40, $"{command.Name} title is too long");
            Assert.Contains(command.Toolset, toolsets);
            Assert.False(command.Idempotent && command.Scope == "read", $"{command.Name} is read-only; idempotent is implied");
            Assert.False(command.Idempotent && contract.IsSensitive(command), $"{command.Name} is sensitive and cannot be idempotent");
        }
        Assert.Equal(contract.Commands.Count, contract.Commands.Select(c => c.Title).Distinct().Count());
        Assert.All(toolsets, id => Assert.Contains(contract.Commands, c => c.Toolset == id));
    }

    [Fact]
    public void PlatformSpecificCommandsAreMacOSOnly()
    {
        var contract = Contract.Current;
        var notificationCommands = new[]
        {
            "notifications.status",
            "notifications.requestPermission",
            "notifications.openSettings",
        };

        foreach (var name in notificationCommands)
        {
            Assert.Equal(["macos"], contract.Find(name)!.Platforms);
            Assert.DoesNotContain(
                name,
                contract.CommandsForPlatform("windows").Select(command => command.Name));
            Assert.Contains(
                name,
                contract.CommandsForPlatform("macos").Select(command => command.Name));
        }
    }

    [Theory]
    [InlineData("editor.list")]
    [InlineData("editor.closeAll")]
    public void ScreenshotEditorCleanupIsAvailableOnBothPlatforms(string name)
    {
        Assert.Empty(Contract.Current.Find(name)!.Platforms);
        Assert.Contains(name, Contract.Current.CommandsForPlatform("windows").Select(command => command.Name));
        Assert.Contains(name, Contract.Current.CommandsForPlatform("macos").Select(command => command.Name));
    }

    [Theory]
    [InlineData("notifications.status", "read")]
    [InlineData("notifications.requestPermission", "settings")]
    [InlineData("notifications.openSettings", "settings")]
    [InlineData("editor.list", "read")]
    [InlineData("editor.closeAll", "edit")]
    public void NotificationCommandsUseLeastPrivilegeAndExposeParameterlessTools(string name, string scope)
    {
        var command = Contract.Current.Find(name)!;
        Assert.Equal(scope, command.Scope);
        Assert.Empty(command.Params);
        Assert.Null(Contract.Validate(command, new JsonObject()));
        Assert.Equal(command, Contract.Current.FromToolName(Contract.ToolName(name)));
        Assert.Equal("missing_scope", FakeApp.Decide(Contract.Current, true, ["capture"], name));
        Assert.Equal("allow", FakeApp.Decide(Contract.Current, true, [scope], name));
    }

    [Fact]
    public void PolicyOrderInTheDocsMatchesTheSharedFixtures()
    {
        var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "AutomationFixtures", "policy.json")))!;
        foreach (var testCase in fixture["cases"]!.AsArray())
        {
            var scopes = testCase!["scopes"]?.AsArray().Select(s => s!.GetValue<string>()).ToArray();
            var decision = FakeApp.Decide(Contract.Current, testCase["enabled"]!.GetValue<bool>(), scopes, testCase["command"]!.GetValue<string>());
            Assert.True(testCase["decision"]!.GetValue<string>() == decision, $"{testCase["name"]}: expected {testCase["decision"]}, got {decision}");
        }
    }

    [Fact]
    public void InputSchemasMarkRequiredParams()
    {
        var schema = Contract.InputSchema(Contract.Current.Find("editor.open")!);
        var required = Assert.Single(schema["required"]!.AsArray());
        Assert.Equal("path", required!.GetValue<string>());
        Assert.Equal("boolean", schema["properties"]!["studio"]!["type"]!.GetValue<string>());
        Assert.Contains("standard", schema["properties"]!["resultFormat"]!["enum"]!.AsArray()
            .Select(item => item!.GetValue<string>()));
        Assert.False(schema["additionalProperties"]!.GetValue<bool>());
    }

    [Fact]
    public void WindowAreaIsOptInOnlyForScreenshotAndRecordingCommands()
    {
        var contract = Contract.Current;
        foreach (var name in new[] { "capture.screenshot", "recording.startVideo", "recording.startGif" })
        {
            Assert.Contains("windowArea", contract.Find(name)!.Params["mode"].Enum!);
        }

        Assert.DoesNotContain("windowArea", contract.Find("capture.ocr")!.Params["mode"].Enum!);
        Assert.DoesNotContain("windowArea", contract.Find("capture.scrolling.start")!.Params["mode"].Enum!);
    }

    [Fact]
    public void GuideNavigationSchemaIsOptionalAndSharedAcrossPlatforms()
    {
        var command = Contract.Current.Find("app.open")!;
        var schema = Contract.InputSchema(command);
        Assert.Equal("read", command.Scope);
        Assert.Equal(["window"], schema["required"]!.AsArray().Select(item => item!.GetValue<string>()));
        Assert.Equal(["capture", "editor", "recording", "studio", "library", "agents", "help"],
            schema["properties"]!["guideTopic"]!["enum"]!.AsArray().Select(item => item!.GetValue<string>()));
        Assert.Null(command.Params["guideTopic"].Default);
        Assert.Contains(command, Contract.Current.CommandsForPlatform("macos"));
        Assert.Contains(command, Contract.Current.CommandsForPlatform("windows"));
    }

    [Fact]
    public void TimelineTransitionsValidateKindsAndTokensOnBothPlatforms()
    {
        var contract = Contract.Current;
        var command = contract.Find("studio.timeline.transition")!;
        Assert.Equal("edit", command.Scope);
        Assert.Contains(command, contract.CommandsForPlatform("macos"));
        Assert.Contains(command, contract.CommandsForPlatform("windows"));
        var args = new JsonObject { ["projectId"] = "p", ["clipId"] = "b", ["expectedModifiedAt"] = "now", ["expectedRevision"] = "r" };
        foreach (var kind in new[] { "cut", "fadeThroughBlack", "fadeThroughWhite", "crossDissolve" })
        {
            args["kind"] = kind;
            Assert.Null(Contract.Validate(command, args));
        }
        args["kind"] = "unsupported";
        Assert.NotNull(Contract.Validate(command, args));
        args["kind"] = "cut";
        args.Remove("expectedRevision");
        Assert.NotNull(Contract.Validate(command, args));
    }

    [Fact]
    public void TimelineAudioCanEditButCannotSelectMediaOrActivateAMicrophone()
    {
        var command = Contract.Current.Find("studio.timeline.audio")!;
        var args = JsonNode.Parse("""{"projectId":"p","clipId":"a","expectedModifiedAt":"now","expectedRevision":"r","silences":[{"start":1,"end":2}]}""")!.AsObject();
        Assert.Null(Contract.Validate(command, args));
        var properties = Contract.InputSchema(command)["properties"]!.AsObject();
        Assert.False(properties.ContainsKey("microphone"));
        Assert.False(properties.ContainsKey("path"));
        args["path"] = "recording.wav";
        Assert.NotNull(Contract.Validate(command, args));
        args.Remove("path");
        args.Remove("expectedRevision");
        Assert.NotNull(Contract.Validate(command, args));
    }

    [Fact]
    public void InputSchemaIncludesNestedAnnotationShape()
    {
        var schema = Contract.InputSchema(Contract.Current.Find("editor.annotate")!);
        Assert.Equal("array", schema["properties"]!["annotations"]!["type"]!.GetValue<string>());
        Assert.Contains("type", schema["properties"]!["annotations"]!["items"]!["required"]!.AsArray()
            .Select(item => item!.GetValue<string>()));
    }

    [Theory]
    [InlineData("editor.annotate", "tinyclips_editor_annotate")]
    [InlineData("screenshot.style.save", "tinyclips_screenshot_style_save")]
    public void ScreenshotGradientsAreValidatedAndAdvertisedOnBothPlatforms(string operation, string toolName)
    {
        var command = Contract.Current.Find(operation)!;
        var args = JsonNode.Parse(operation == "editor.annotate"
            ? """{"path":"test.png","annotations":[{"type":"heart","bounds":{"x":1,"y":1,"width":40,"height":40},"style":"berry"}]}"""
            : """{"name":"Sunrise","style":{"marks":{"style":"sunrise"}}}""")!.AsObject();
        Assert.Null(Contract.Validate(command, args));
        var mark = args["annotations"]?[0] ?? args["style"]!["marks"]!;
        mark["strokeGradient"] = JsonNode.Parse("""{"start":"#112233","end":"#AABBCC","angle":32.5}""");
        mark["fillGradient"] = JsonNode.Parse("""{"start":"#FF0000","end":"#0000FF"}""");
        Assert.Null(Contract.Validate(command, args));
        mark["fillGradient"]!["angle"] = 361.0;
        Assert.Contains("fillGradient.angle", Contract.Validate(command, args));
        mark["fillGradient"]!["angle"] = null;
        mark["strokeGradient"]!.AsObject().Remove("end");
        Assert.Contains("strokeGradient.end", Contract.Validate(command, args));
        mark["strokeGradient"]!["end"] = "#AABBCC";
        Assert.Null(Contract.Validate(command, args));
        mark["style"] = "unknown";
        Assert.NotNull(Contract.Validate(command, args));
        foreach (var platform in new[] { "macos", "windows" })
        {
            var tool = McpServer.ListTools(platform).Single(item => item.Name == toolName);
            Assert.True(JsonNode.DeepEquals(Contract.InputSchema(command), JsonNode.Parse(tool.InputSchema.GetRawText())));
        }
    }

    [Fact]
    public void ImageOverlaysRequireAnImagePathAndOnlyAppearanceCanBeSaved()
    {
        var annotate = Contract.Current.Find("editor.annotate")!;
        var save = Contract.Current.Find("screenshot.style.save")!;
        var args = JsonNode.Parse("""
            {"path":"shot.png","annotations":[{"type":"image","imagePath":"logo.png","bounds":{"x":0,"y":4,"width":40,"height":20},
              "rotationDegrees":-15,"opacity":0.4,"cornerRadius":6,"dropShadow":{"enabled":true,"offsetX":-4,"opacity":0.7}}]}
            """)!.AsObject();
        var mark = args["annotations"]![0]!.AsObject();
        Assert.Null(Contract.Validate(annotate, args));
        var style = JsonNode.Parse("""{"name":"Logo","style":{"marks":{}}}""")!.AsObject();
        var appearance = new JsonObject { ["opacity"] = .4, ["cornerRadius"] = 6d, ["dropShadow"] = mark["dropShadow"]!.DeepClone() };
        style["style"]!["marks"]!["image"] = appearance;
        Assert.Null(Contract.Validate(save, style));
        foreach (var key in new[] { "imagePath", "bounds", "rotationDegrees" })
        {
            appearance[key] = mark[key]!.DeepClone();
            Assert.Contains(key, Contract.Validate(save, style));
            appearance.Remove(key);
        }
        appearance["opacity"] = -0.1;
        Assert.Contains("image.opacity", Contract.Validate(save, style));
        appearance.Remove("opacity");
        mark["opacity"] = 1.1;
        Assert.Contains("opacity", Contract.Validate(annotate, args));
        mark.Remove("opacity");
        appearance["dropShadow"]!["opacity"] = 1.1;
        Assert.Contains("dropShadow.opacity", Contract.Validate(save, style));
        mark["shadow"] = true;
        Assert.Contains("shadow", Contract.Validate(annotate, args));
        mark.Remove("shadow");
        mark["cornerRadius"] = 101d;
        Assert.Contains("cornerRadius", Contract.Validate(annotate, args));
        mark.Remove("cornerRadius");
        mark["type"] = "pointer";
        Assert.Contains("imagePath", Contract.Validate(annotate, args));
        mark["type"] = "image";
        mark["bounds"]!["width"] = 0d;
        Assert.Contains("bounds.width", Contract.Validate(annotate, args));
        mark.Remove("imagePath");
        Assert.Contains("imagePath", Contract.Validate(annotate, args));
    }

    [Fact]
    public void ScreenshotCalloutIsExposedInCliAndMcpSchemas()
    {
        var command = Contract.Current.Find("editor.annotate")!;
        Assert.Equal("edit", command.Scope);
        var schema = Contract.InputSchema(command);
        var properties = schema["properties"]!["annotations"]!["items"]!["properties"]!;
        Assert.Contains("callout", properties["type"]!["enum"]!.AsArray().Select(value => value!.GetValue<string>()));
        Assert.Equal(["rectangle", "oval", "thought"], properties["calloutShape"]!["enum"]!.AsArray().Select(value => value!.GetValue<string>()));
        foreach (var name in new[] { "pointerWidth", "cornerRadius", "padding" })
        {
            Assert.Equal("number", properties[name]!["type"]!.GetValue<string>());
            Assert.Equal(0, properties[name]!["minimum"]!.GetValue<int>());
            Assert.Equal(500, properties[name]!["maximum"]!.GetValue<int>());
        }
        foreach (var platform in new[] { "macos", "windows" })
        {
            var tool = McpServer.ListTools(platform).Single(item => item.Name == "tinyclips_editor_annotate");
            Assert.True(JsonNode.DeepEquals(schema, JsonNode.Parse(tool.InputSchema.GetRawText())));
        }
    }

    [Fact]
    public void RecordingDeviceChoicesAreOptionalWithoutDefaultsAndNeedOnlyRecordingScope()
    {
        var command = Contract.Current.Find("recording.startVideo")!;
        var schema = Contract.InputSchema(command);
        foreach (var device in new[] { "microphone", "camera" })
        {
            Assert.Equal("boolean", schema["properties"]![device]!["type"]!.GetValue<string>());
            Assert.False(command.Params[device].Required);
            Assert.Null(command.Params[device].Default);
        }
        Assert.Null(Contract.Validate(command, new JsonObject()));
        Assert.Equal("allow", FakeApp.Decide(Contract.Current, true, ["record"], command.Name));
    }

    [Fact]
    public void MediaEditCommandsRequirePathAndRange()
    {
        var contract = Contract.Current;
        Assert.Equal("edit", contract.Find("editor.trim")!.Scope);
        Assert.Equal("edit", contract.Find("editor.saveFrame")!.Scope);

        var trim = Contract.InputSchema(contract.Find("editor.trim")!);
        var required = trim["required"]!.AsArray().Select(parameter => parameter!.GetValue<string>()).ToArray();
        Assert.Equal(["end", "path", "start"], required.Order());
        Assert.Equal("boolean", trim["properties"]!["removeAudio"]!["type"]!.GetValue<string>());

        var frame = Contract.InputSchema(contract.Find("editor.saveFrame")!);
        Assert.Equal("integer", frame["properties"]!["frame"]!["type"]!.GetValue<string>());
        Assert.Equal("number", frame["properties"]!["time"]!["type"]!.GetValue<string>());
    }

    [Fact]
    public void StudioCommandsExposeReadEditSuggestAndExportOperations()
    {
        var contract = Contract.Current;
        Assert.Equal("read", contract.Find("studio.projects.list")!.Scope);
        var open = contract.Find("studio.project.open")!;
        Assert.Equal("edit", open.Scope);
        Assert.Equal(["projectId"], Contract.InputSchema(open)["required"]!.AsArray()
            .Select(parameter => parameter!.GetValue<string>()));
        Assert.Contains("Missing required", Contract.Validate(open, new JsonObject()));
        Assert.Null(Contract.Validate(open, new JsonObject { ["projectId"] = "project" }));
        Assert.Contains(open, contract.CommandsForPlatform("macos"));
        Assert.Contains(open, contract.CommandsForPlatform("windows"));
        foreach (var (name, scope) in new[] { ("studio.project.openFolder", "read"), ("studio.project.delete", "delete") })
        {
            var command = contract.Find(name)!;
            Assert.Equal(scope, command.Scope);
            Assert.Equal(["projectId"], Contract.InputSchema(command)["required"]!.AsArray()
                .Select(parameter => parameter!.GetValue<string>()));
        }
        Assert.Equal("read", contract.Find("studio.project.get")!.Scope);
        var copy = contract.Find("studio.project.saveCopy")!;
        Assert.Equal("export", copy.Scope);
        Assert.Contains(copy, contract.CommandsForPlatform("macos"));
        Assert.Contains(copy, contract.CommandsForPlatform("windows"));
        Assert.Equal(["folderName", "projectId"], Contract.InputSchema(copy)["required"]!.AsArray()
            .Select(parameter => parameter!.GetValue<string>()).Order());
        Assert.Equal("edit", contract.Find("studio.project.edit")!.Scope);
        Assert.Equal("read", contract.Find("studio.zoom.suggest")!.Scope);
        Assert.Equal("read", contract.Find("studio.export.options")!.Scope);
        Assert.Equal("export", contract.Find("studio.export")!.Scope);
        var audioExport = contract.Find("studio.export.audio")!;
        Assert.Equal("export", audioExport.Scope);
        Assert.Contains(audioExport, contract.CommandsForPlatform("macos"));
        Assert.Contains(audioExport, contract.CommandsForPlatform("windows"));
        Assert.Equal(["outputPath", "projectId"], Contract.InputSchema(audioExport)["required"]!.AsArray()
            .Select(parameter => parameter!.GetValue<string>()).Order());
        var frameExport = contract.Find("studio.export.frame")!;
        Assert.Equal("export", frameExport.Scope);
        Assert.Contains(frameExport, contract.CommandsForPlatform("macos"));
        Assert.Contains(frameExport, contract.CommandsForPlatform("windows"));
        Assert.Equal(["outputPath", "projectId", "time"], Contract.InputSchema(frameExport)["required"]!.AsArray()
            .Select(parameter => parameter!.GetValue<string>()).Order());
        Assert.Equal("read", contract.Find("studio.captions.check")!.Scope);
        Assert.Equal("edit", contract.Find("studio.captions.import")!.Scope);
        Assert.Equal("edit", contract.Find("studio.captions.fix")!.Scope);
        Assert.Equal("export", contract.Find("studio.captions.export")!.Scope);
        Assert.Equal("read", contract.Find("studio.captions.models")!.Scope);
        Assert.Equal("edit", contract.Find("studio.captions.generate")!.Scope);
        var generate = Contract.InputSchema(contract.Find("studio.captions.generate")!);
        Assert.Equal("string", generate["properties"]!["language"]!["type"]!.GetValue<string>());
        Assert.Contains("AppleSpeech", generate["properties"]!["model"]!["enum"]!.AsArray().Select(static value => value!.GetValue<string>()));

        var edit = Contract.InputSchema(contract.Find("studio.project.edit")!);
        Assert.Contains("expectedModifiedAt", edit["required"]!.AsArray()
            .Select(parameter => parameter!.GetValue<string>()));
        Assert.Contains("expectedRevision", edit["required"]!.AsArray()
            .Select(parameter => parameter!.GetValue<string>()));
        Assert.Contains("patch", edit["required"]!.AsArray()
            .Select(parameter => parameter!.GetValue<string>()));
        Assert.False(edit["properties"]!["patch"]!["additionalProperties"]!.GetValue<bool>());
        Assert.Equal("object", edit["properties"]!["patch"]!["properties"]!["captions"]!["type"]!.GetValue<string>());
        var annotations = edit["properties"]!["patch"]!["properties"]!["overlays"]!["properties"]!["annotations"]!;
        Assert.Equal("number", annotations["items"]!["properties"]!["rotation"]!["type"]!.GetValue<string>());
        Contract.Validate(contract.Find("studio.project.edit")!, JsonNode.Parse("""
            {"projectId":"p","expectedModifiedAt":"now","expectedRevision":"rev","patch":{"overlays":{"annotations":[{"kind":"emoji","text":"Hi","rotation":45,"scale":1.5}]}}}
            """)!.AsObject());
    }

    [Fact]
    public void StudioClickEffectsValidateAndReachBothMcpSchemas()
    {
        var command = Contract.Current.Find("studio.project.edit")!;
        var args = JsonNode.Parse("""
            {"projectId":"p","expectedModifiedAt":"now","expectedRevision":"rev","patch":{"overlays":{
              "cursor":{"size":1.5,"clickBounce":true,"clickBounceStyle":"press","clickBounceAmount":0.5},
              "clicks":{"enabled":true,"style":"target","color":"#2288FF","size":60,"strokeWidth":4,"opacity":0.7,"duration":0.5}
            }}}
            """)!.AsObject();
        Assert.Null(Contract.Validate(command, args));
        var overlays = args["patch"]!["overlays"]!;
        overlays["clicks"]!["duration"] = 0d;
        Assert.Contains("duration", Contract.Validate(command, args));
        overlays["clicks"]!["duration"] = 0.5;
        overlays["cursor"]!["clickBounce"] = "yes";
        Assert.Contains("clickBounce", Contract.Validate(command, args));
        overlays["cursor"]!["clickBounce"] = true;
        overlays["cursor"]!["clickBounceStyle"] = "swirl";
        Assert.Contains("clickBounceStyle", Contract.Validate(command, args));
        overlays["cursor"]!["clickBounceStyle"] = "spring";
        overlays["cursor"]!["clickBounceAmount"] = 0.9;
        Assert.Contains("clickBounceAmount", Contract.Validate(command, args));
        overlays["cursor"]!["clickBounceAmount"] = 0.5;
        overlays["clicks"]!["style"] = "sparkle";
        Assert.Contains("style", Contract.Validate(command, args));
        overlays["clicks"]!["style"] = "confetti";
        Assert.Null(Contract.Validate(command, args));
        foreach (var platform in new[] { "macos", "windows" })
        {
            var tool = McpServer.ListTools(platform).Single(item => item.Name == "tinyclips_studio_project_edit");
            var fields = JsonNode.Parse(tool.InputSchema.GetRawText())!["properties"]!["patch"]!["properties"]!["overlays"]!["properties"]!;
            Assert.Equal("boolean", fields["cursor"]!["properties"]!["clickBounce"]!["type"]!.GetValue<string>());
            Assert.Equal(12, fields["clicks"]!["properties"]!["strokeWidth"]!["maximum"]!.GetValue<int>());
            Assert.Equal(
                new[] { "ring", "ripple", "pulse", "target", "burst", "confetti" },
                fields["clicks"]!["properties"]!["style"]!["enum"]!.AsArray().Select(item => item!.GetValue<string>()));
            Assert.Equal(new[] { "pop", "press", "spring" }, fields["cursor"]!["properties"]!["clickBounceStyle"]!["enum"]!.AsArray().Select(item => item!.GetValue<string>()));
            Assert.Equal(0.8, fields["cursor"]!["properties"]!["clickBounceAmount"]!["maximum"]!.GetValue<double>());
        }
    }

    [Fact]
    public void StudioLensPatchReachesBothMcpSchemasAndValidatesTheDiameterUnit()
    {
        var command = Contract.Current.Find("studio.project.edit")!;
        var patch = JsonNode.Parse("""
            {"projectId":"p","expectedModifiedAt":"now","expectedRevision":"rev","patch":{"overlays":{"annotations":[
              {"kind":"magnify","start":1,"end":4,"zoom":3,"diameter":0.5,"glassOptics":false},
              {"kind":"future","extra":42}
            ]}}}
            """)!.AsObject();
        Assert.Null(Contract.Validate(command, patch));
        patch["patch"]!["overlays"]!["annotations"]![0]!["diameter"] = 50d;
        Assert.Contains("diameter", Contract.Validate(command, patch));
        foreach (var platform in new[] { "macos", "windows" })
        {
            var tool = McpServer.ListTools(platform).Single(item => item.Name == "tinyclips_studio_project_edit");
            Assert.True(JsonNode.DeepEquals(Contract.InputSchema(command), JsonNode.Parse(tool.InputSchema.GetRawText())));
        }
    }

    [Fact]
    public void StudioProjectEditExposesImageAndVideoAnnotationFieldsInBothMcpSchemas()
    {
        var command = Contract.Current.Find("studio.project.edit")!;
        var patch = JsonNode.Parse("""
            {"projectId":"p","expectedModifiedAt":"now","expectedRevision":"rev","patch":{"overlays":{"annotations":[
              {"id":"logo","kind":"image","attach":"frame","start":1,"end":4,"x":0.5,"y":0.5,"width":0.25,"height":0.1,
               "mediaSourceId":"source","mediaOpacity":0.8,"cornerRadius":0.02,"shadow":true,"rotation":15},
              {"id":"clip","kind":"video","attach":"screen","start":1,"end":4,"x":0.5,"y":0.5,"width":0.25,"height":0.1,
               "mediaSourceId":"video-source","mediaOpacity":1,"mediaStart":0.5,"mediaLoop":true}
            ]}}}
            """)!.AsObject();
        Assert.Null(Contract.Validate(command, patch));

        var item = Contract.InputSchema(command)["properties"]!["patch"]!["properties"]!["overlays"]!
            ["properties"]!["annotations"]!["items"]!["properties"]!;
        foreach (var name in new[] { "mediaSourceId", "mediaOpacity", "mediaStart", "mediaLoop", "width", "height", "cornerRadius" })
        {
            Assert.NotNull(item[name]);
        }
        Assert.Contains("image", item["kind"]!["description"]!.GetValue<string>());
        Assert.Contains("video", item["kind"]!["description"]!.GetValue<string>());

        foreach (var platform in new[] { "macos", "windows" })
        {
            var tool = McpServer.ListTools(platform).Single(item => item.Name == "tinyclips_studio_project_edit");
            Assert.True(JsonNode.DeepEquals(Contract.InputSchema(command), JsonNode.Parse(tool.InputSchema.GetRawText())));
        }
    }

    [Fact]
    public void StudioLineAndPointerAnnotationsValidateAndReachBothMcpSchemas()
    {
        var command = Contract.Current.Find("studio.project.edit")!;
        var patch = JsonNode.Parse("""
            {"projectId":"p","expectedModifiedAt":"now","expectedRevision":"rev","patch":{"overlays":{"annotations":[
              {"kind":"line","start":1,"end":4,"x":0.2,"y":0.3,"offsetX":0.1,"offsetY":-0.1,"fillOpacity":0.5,"rotation":30},
              {"kind":"pointer","start":1,"end":4,"x":0.5,"y":0.5,"pointerStyle":"hand","shadow":true,"fillOpacity":0.8}
            ]}}}
            """)!.AsObject();
        Assert.Null(Contract.Validate(command, patch));
        patch["patch"]!["overlays"]!["annotations"]![1]!["pointerStyle"] = "future";
        Assert.Contains("pointerStyle", Contract.Validate(command, patch));
        foreach (var platform in new[] { "macos", "windows" })
        {
            var tool = McpServer.ListTools(platform).Single(item => item.Name == "tinyclips_studio_project_edit");
            var item = JsonNode.Parse(tool.InputSchema.GetRawText())!["properties"]!["patch"]!["properties"]!["overlays"]!["properties"]!["annotations"]!["items"]!["properties"]!;
            Assert.Equal(["arrow", "hand", "text"], item["pointerStyle"]!["enum"]!.AsArray().Select(style => style!.GetValue<string>()));
        }
    }

    [Fact]
    public void StudioCalloutShapeValidatesAndReachesBothMcpSchemas()
    {
        var command = Contract.Current.Find("studio.project.edit")!;
        var patch = JsonNode.Parse("""
            {"projectId":"p","expectedModifiedAt":"now","expectedRevision":"rev","patch":{"overlays":{"annotations":[
              {"kind":"callout","start":1,"end":4,"text":"Hi","calloutShape":"thought"}
            ]}}}
            """)!.AsObject();
        Assert.Null(Contract.Validate(command, patch));
        patch["patch"]!["overlays"]!["annotations"]![0]!["calloutShape"] = "hexagon";
        Assert.Contains("calloutShape", Contract.Validate(command, patch));
        foreach (var platform in new[] { "macos", "windows" })
        {
            var tool = McpServer.ListTools(platform).Single(item => item.Name == "tinyclips_studio_project_edit");
            var item = JsonNode.Parse(tool.InputSchema.GetRawText())!["properties"]!["patch"]!["properties"]!["overlays"]!["properties"]!["annotations"]!["items"]!["properties"]!;
            Assert.Equal(["rectangle", "oval", "thought"], item["calloutShape"]!["enum"]!.AsArray().Select(shape => shape!.GetValue<string>()));
        }
    }

    [Fact]
    public void StudioEditsAcceptCurvedArrowsAndRejectInvalidBends()
    {
        var command = Contract.Current.Find("studio.project.edit")!;
        var patch = JsonNode.Parse("""
            {"projectId":"p","expectedModifiedAt":"now","expectedRevision":"rev","patch":{"overlays":{"annotations":[
              {"kind":"arrow","style":"berry","arrowBend":-0.35}
            ]}}}
            """)!.AsObject();
        Assert.Null(Contract.Validate(command, patch));
        patch["patch"]!["overlays"]!["annotations"]![0]!["arrowBend"] = 1.1;
        Assert.Contains("arrowBend", Contract.Validate(command, patch));
    }

    [Fact]
    public void StudioAnnotationFadesValidateAndReachBothMcpSchemas()
    {
        var command = Contract.Current.Find("studio.project.edit")!;
        var patch = JsonNode.Parse("""
            {"projectId":"p","expectedModifiedAt":"now","expectedRevision":"rev","patch":{"overlays":{"annotations":[
              {"kind":"text","start":1,"end":4,"text":"Hi","fadeIn":0.5,"fadeOut":3}
            ]}}}
            """)!.AsObject();
        Assert.Null(Contract.Validate(command, patch));
        patch["patch"]!["overlays"]!["annotations"]![0]!["fadeIn"] = 3.5;
        Assert.Contains("fadeIn", Contract.Validate(command, patch));
        patch["patch"]!["overlays"]!["annotations"]![0]!["fadeIn"] = 0.5;
        patch["patch"]!["overlays"]!["annotations"]![0]!["fadeOut"] = "slow";
        Assert.Contains("fadeOut", Contract.Validate(command, patch));
        foreach (var platform in new[] { "macos", "windows" })
        {
            var tool = McpServer.ListTools(platform).Single(item => item.Name == "tinyclips_studio_project_edit");
            var item = JsonNode.Parse(tool.InputSchema.GetRawText())!["properties"]!["patch"]!["properties"]!["overlays"]!["properties"]!["annotations"]!["items"]!["properties"]!;
            foreach (var name in new[] { "fadeIn", "fadeOut" })
            {
                Assert.Equal("number", (string?)item[name]!["type"]);
                Assert.Equal(3, (double)item[name]!["maximum"]!);
            }
        }
    }

    [Fact]
    public void StudioPlanCommandsNeedOptimisticTokensAndRecordingNeedsEdit()
    {
        var contract = Contract.Current;
        foreach (var name in new[] { "studio.plan.edit", "studio.plan.take.select", "studio.plan.take.delete", "studio.plan.segment.record", "studio.plan.segment.import" })
        {
            var command = contract.Find(name)!;
            var required = Contract.InputSchema(command)["required"]!.AsArray().Select(parameter => parameter!.GetValue<string>()).ToArray();
            Assert.Contains("projectId", required);
            Assert.Contains("expectedModifiedAt", required);
            Assert.Contains("expectedRevision", required);
            Assert.Contains(command, contract.CommandsForPlatform("macos"));
            Assert.Contains(command, contract.CommandsForPlatform("windows"));
        }

        var record = contract.Find("studio.plan.segment.record")!;
        Assert.Equal("missing_scope", FakeApp.Decide(contract, true, ["record"], record.Name));
        Assert.Equal("allow", FakeApp.Decide(contract, true, ["record", "edit"], record.Name));
        Assert.Equal("approve", FakeApp.Decide(contract, true, ["delete"], "studio.plan.take.delete"));
        Assert.Null(InputRequired(contract.Find("studio.plan.create")!));
    }

    [Fact]
    public void StudioStyleCommandsHaveLeastPrivilegeScopesAndTokensOnApply()
    {
        var contract = Contract.Current;
        var scopes = new Dictionary<string, string>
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
        foreach (var (name, scope) in scopes)
        {
            var command = contract.Find(name)!;
            Assert.Equal(scope, command.Scope);
            Assert.Contains(command, contract.CommandsForPlatform("macos"));
            Assert.Contains(command, contract.CommandsForPlatform("windows"));
        }

        var required = Contract.InputSchema(contract.Find("studio.style.apply")!)["required"]!.AsArray().Select(parameter => parameter!.GetValue<string>()).ToArray();
        Assert.Contains("projectId", required);
        Assert.Contains("styleId", required);
        Assert.Contains("expectedModifiedAt", required);
        Assert.Contains("expectedRevision", required);
        Assert.Equal("approve", FakeApp.Decide(contract, true, ["delete"], "studio.style.delete"));
        Assert.Equal("approve", FakeApp.Decide(contract, true, ["delete"], "screenshot.style.delete"));
        Assert.Equal("missing_scope", FakeApp.Decide(contract, true, ["edit"], "studio.style.delete"));
    }

    [Theory]
    [InlineData("""{"projectId":"p","expectedModifiedAt":"t","expectedRevision":"r","styleId":"s","sections":["background","marks"]}""", null)]
    [InlineData("""{"projectId":"p","expectedModifiedAt":"t","expectedRevision":"r","styleId":"s","sections":["clicks","pointer"]}""", null)]
    [InlineData("""{"projectId":"p","expectedModifiedAt":"t","expectedRevision":"r","styleId":"s","sections":["lighting"]}""", "one of")]
    [InlineData("""{"projectId":"p","styleId":"s"}""", "Missing required")]
    public void StudioStyleApplyValidatesSections(string json, string? expected)
    {
        var problem = Contract.Validate(Contract.Current.Find("studio.style.apply")!, JsonNode.Parse(json)!.AsObject());
        if (expected is null) Assert.Null(problem);
        else Assert.Contains(expected, problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void StudioStylePointerValidatesAndReachesBothMcpSchemas()
    {
        var save = Contract.Current.Find("studio.style.save")!;
        var args = JsonNode.Parse("""
            {"name":"Pointer","style":{"pointer":{"size":1.5,"smoothing":0.8,"hideWhenIdle":true,"idleDelay":3,
              "clickBounce":true,"clickBounceStyle":"spring","clickBounceAmount":0.6}}}
            """)!.AsObject();
        Assert.Null(Contract.Validate(save, args));
        var pointer = args["style"]!["pointer"]!;
        pointer["clickBounceStyle"] = "wobble";
        Assert.Contains("clickBounceStyle", Contract.Validate(save, args));
        pointer["clickBounceStyle"] = "press";
        pointer["size"] = 20d;
        Assert.Contains("size", Contract.Validate(save, args));
        pointer["size"] = 1d;
        pointer["idleDelay"] = 0.1;
        Assert.Contains("idleDelay", Contract.Validate(save, args));
        pointer["idleDelay"] = 2d;
        Assert.Null(Contract.Validate(save, args));

        var sections = new[] { "background", "frame", "screen", "camera", "marks", "clicks", "pointer", "captions" };
        foreach (var platform in new[] { "macos", "windows" })
        {
            var tools = McpServer.ListTools(platform);
            var apply = JsonNode.Parse(tools.Single(item => item.Name == "tinyclips_studio_style_apply").InputSchema.GetRawText())!;
            Assert.Equal(sections, apply["properties"]!["sections"]!["items"]!["enum"]!.AsArray().Select(item => item!.GetValue<string>()));
            var saved = JsonNode.Parse(tools.Single(item => item.Name == "tinyclips_studio_style_save").InputSchema.GetRawText())!;
            var fields = saved["properties"]!["style"]!["properties"]!["pointer"]!["properties"]!;
            Assert.Equal(["pop", "press", "spring"], fields["clickBounceStyle"]!["enum"]!.AsArray().Select(item => item!.GetValue<string>()));
            Assert.Equal((0.25, 10d), (fields["size"]!["minimum"]!.GetValue<double>(), fields["size"]!["maximum"]!.GetValue<double>()));
            Assert.Equal(0.8, fields["clickBounceAmount"]!["maximum"]!.GetValue<double>());
            Assert.Equal("boolean", fields["hideWhenIdle"]!["type"]!.GetValue<string>());
        }
    }

    [Theory]
    [InlineData("""{"name":"Docs","style":{"canvas":{"backdrop":"gradient","primary":"#0B1F3A","secondary":"#1D4ED8","padding":48,"corners":12,"shadow":16},"marks":{"ink":"#F97316","width":4}}}""", null)]
    [InlineData("""{"name":"Docs","style":{"canvas":{"backdrop":"sparkle"}}}""", "one of")]
    [InlineData("""{"name":"Docs","style":{"canvas":{"padding":500}}}""", "at most")]
    [InlineData("""{"name":"Docs"}""", "Missing required")]
    public void ScreenshotStyleSaveValidatesPalette(string json, string? expected)
    {
        var problem = Contract.Validate(Contract.Current.Find("screenshot.style.save")!, JsonNode.Parse(json)!.AsObject());
        if (expected is null) Assert.Null(problem);
        else Assert.Contains(expected, problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void StudioProjectEditAcceptsMarkDefaultsInCanvas()
    {
        var command = Contract.Current.Find("studio.project.edit")!;
        var patch = new JsonObject
        {
            ["projectId"] = "p",
            ["expectedModifiedAt"] = "t",
            ["expectedRevision"] = "r",
            ["patch"] = new JsonObject { ["canvas"] = new JsonObject { ["markDefaults"] = new JsonObject { ["arrow"] = new JsonObject { ["fill"] = "#FF0000" } } } },
        };
        Assert.Null(Contract.Validate(command, patch));
    }

    [Fact]
    public void StudioPlanWindowHintsAreDocumentedAsPreservedButIgnored()
    {
        var schema = Contract.InputSchema(Contract.Current.Find("studio.plan.edit")!);
        var window = schema["properties"]!["ops"]!["items"]!["properties"]!["capture"]!["properties"]!["window"]!;

        Assert.Contains("preserved but ignored", window["description"]!.GetValue<string>());
        Assert.Equal("string", window["properties"]!["appName"]!["type"]!.GetValue<string>());
        Assert.Equal("string", window["properties"]!["titleContains"]!["type"]!.GetValue<string>());
    }

    private static JsonNode? InputRequired(CommandSpec command) => Contract.InputSchema(command)["required"];

    [Theory]
    [InlineData("""[{"op":"add","title":"Intro","script":"Hi","layout":"bubble"}]""", null)]
    [InlineData("""[]""", "at least 1")]
    [InlineData("""[{"op":"rename","segmentId":"s"}]""", "one of")]
    [InlineData("""[{"op":"move","segmentId":"s","index":-1}]""", "at least")]
    [InlineData("""[{"op":"update","segmentId":"s","colour":"red"}]""", "colour")]
    [InlineData("""[{"op":"update","segmentId":"s","clear":["takes"]}]""", "one of")]
    [InlineData("""[{"op":"update","segmentId":"s","capture":{"mode":"region","region":{"x":0,"y":0,"width":1.5,"height":1}}}]""", "at most")]
    [InlineData("""[{"op":"update","segmentId":"s","capture":{"mode":"window","window":{"appName":"Code","titleContains":"tiny"}},"recording":{"microphone":true,"camera":false}}]""", null)]
    [InlineData("""[{"op":"update","segmentId":"s","capture":{"display":{"index":0}}}]""", "Missing required")]
    [InlineData("""[{"op":"setInclusion","segmentId":"s","inclusion":"hide"}]""", "one of")]
    public void PlanEditValidatesOperations(string ops, string? expected)
    {
        var parameters = new JsonObject
        {
            ["projectId"] = "p",
            ["expectedModifiedAt"] = "now",
            ["expectedRevision"] = "rev",
            ["ops"] = JsonNode.Parse(ops),
        };
        var problem = Contract.Validate(Contract.Current.Find("studio.plan.edit")!, parameters);
        if (expected is null) Assert.Null(problem);
        else Assert.Contains(expected, problem);
    }

    [Theory]
    [InlineData("""{"path":"shot.png","annotations":[]}""", "at least 1")]
    [InlineData("""{"path":"shot.png","annotations":[{"type":"magnify","bounds":{"x":0,"y":20,"width":80,"height":80},"zoom":2.5,"glassOptics":false}]}""", null)]
    [InlineData("""{"path":"shot.png","annotations":[{"type":"magnify","bounds":{"x":0,"y":20,"width":80,"height":80},"zoom":5.1}]}""", "at most")]
    [InlineData("""{"path":"shot.png","annotations":[{"type":"unknown","bounds":{"x":0,"y":0,"width":5,"height":5}}]}""", "one of")]
    [InlineData("""{"path":"shot.png","annotations":[{"type":"rectangle","bounds":{"x":0,"y":0,"width":0,"height":5}}]}""", null)]
    [InlineData("""{"path":"shot.png","annotations":[{"type":"rectangle","bounds":{"x":0,"width":5,"height":5}}]}""", "Missing required")]
    [InlineData("""{"path":"shot.png","annotations":[{"type":"callout","bounds":{"x":20,"y":20,"width":100,"height":30},"points":[{"x":10,"y":100}],"text":"Hello","pointerWidth":24,"cornerRadius":6,"padding":8}]}""", null)]
    [InlineData("""{"path":"shot.png","annotations":[{"type":"callout","bounds":{"x":20,"y":20,"width":100,"height":30},"calloutShape":"star"}]}""", "calloutShape")]
    [InlineData("""{"path":"shot.png","annotations":[{"type":"callout","bounds":{"x":20,"y":20,"width":100,"height":30},"pointerWidth":-1}]}""", "at least")]
    [InlineData("""{"path":"shot.png","annotations":[{"type":"callout","bounds":{"x":20,"y":20,"width":100,"height":30},"padding":501}]}""", "at most")]
    public void ValidateChecksNestedSchemas(string json, string? expected)
    {
        var problem = Contract.Validate(
            Contract.Current.Find("editor.annotate")!,
            JsonNode.Parse(json)!.AsObject());
        if (expected is null) Assert.Null(problem);
        else Assert.Contains(expected, problem);
    }

    [Theory]
    [InlineData("library.list", "{\"limit\":5,\"kind\":\"gif\"}", null)]
    [InlineData("library.list", "{\"limit\":1.5}", "integer")]
    [InlineData("library.list", "{\"kind\":\"pdf\"}", "one of")]
    [InlineData("studio.export", "{\"projectId\":\"p\",\"outputPath\":\"a.mp4\",\"resolution\":\"8k\"}", "one of")]
    [InlineData("studio.export", "{\"projectId\":\"p\",\"outputPath\":\"a.mp4\",\"quality\":\"nice\"}", "one of")]
    [InlineData("studio.export", "{\"projectId\":\"p\",\"outputPath\":\"a.mp4\",\"resolution\":\"1080p\",\"quality\":\"high\"}", null)]
    [InlineData("studio.export", "{\"projectId\":\"p\",\"outputPath\":\"a.mp4\",\"resolution\":\"source\"}", null)]
    [InlineData("studio.export", "{\"projectId\":\"p\",\"outputPath\":\"a.mp4\",\"resolution\":\"maximum\"}", "one of")]
    [InlineData("studio.export", "{\"projectId\":\"p\",\"outputPath\":\"a.mp4\",\"segmentId\":\"intro\",\"includeNarration\":true,\"captions\":false}", null)]
    [InlineData("studio.export", "{\"projectId\":\"p\",\"outputPath\":\"a.mp4\",\"segmentId\":\"intro\",\"captions\":\"no\"}", "true or false")]
    [InlineData("studio.export", "{\"projectId\":\"p\",\"outputPath\":\"a.mp4\",\"segmentId\":2}", "string")]
    [InlineData("studio.export.options", "{\"projectId\":\"p\",\"resolution\":\"720p\"}", null)]
    [InlineData("studio.export.audio", "{\"projectId\":\"p\",\"outputPath\":\"a.m4a\",\"quality\":\"best\"}", null)]
    [InlineData("studio.export.audio", "{\"projectId\":\"p\",\"outputPath\":\"a.wav\"}", null)]
    [InlineData("studio.export.audio", "{\"projectId\":\"p\",\"outputPath\":\"a.mp3\",\"quality\":\"loud\"}", "one of")]
    [InlineData("studio.export.audio", "{\"projectId\":\"p\",\"outputPath\":\"a.m4a\",\"resolution\":\"1080p\"}", "Unknown parameter")]
    [InlineData("studio.export.audio", "{\"projectId\":\"p\"}", "Missing required")]
    [InlineData("studio.export.frame", "{\"projectId\":\"p\",\"outputPath\":\"f.png\",\"time\":1.5}", null)]
    [InlineData("studio.export.frame", "{\"projectId\":\"p\",\"outputPath\":\"f.png\"}", "Missing required")]
    [InlineData("studio.export.frame", "{\"projectId\":\"p\",\"outputPath\":\"f.png\",\"time\":-1}", "at least 0")]
    [InlineData("studio.export.frame", "{\"projectId\":\"p\",\"outputPath\":\"f.png\",\"time\":\"1\"}", "must be number")]
    [InlineData("studio.highlight.set", "{\"projectId\":\"p\",\"expectedModifiedAt\":\"m\",\"expectedRevision\":\"r\",\"start\":1,\"end\":2}", null)]
    [InlineData("studio.highlight.set", "{\"projectId\":\"p\",\"expectedModifiedAt\":\"m\",\"expectedRevision\":\"r\",\"start\":-1}", "at least 0")]
    [InlineData("studio.highlight.delete", "{\"projectId\":\"p\",\"expectedModifiedAt\":\"m\",\"expectedRevision\":\"r\"}", "Missing required")]
    [InlineData("studio.highlight.export", "{\"projectId\":\"p\",\"id\":\"h\",\"outputPath\":\"a.gif\",\"maxBytes\":200000,\"priority\":\"smoothMotion\"}", null)]
    [InlineData("studio.highlight.export", "{\"projectId\":\"p\",\"id\":\"h\",\"outputPath\":\"a.gif\",\"priority\":\"tiny\"}", "one of")]
    [InlineData("studio.highlight.export", "{\"projectId\":\"p\",\"id\":\"h\",\"outputPath\":\"a.gif\",\"maxBytes\":1.5}", "integer")]
    [InlineData("studio.highlight.export", "{\"projectId\":\"p\",\"id\":\"h\",\"outputPath\":\"a.gif\",\"maxBytes\":99999}", "at least")]
    [InlineData("editor.open", "{}", "Missing required")]
    [InlineData("app.status", "{\"extra\":1}", "Unknown parameter")]
    [InlineData("app.open", "{\"window\":\"guide\",\"guideTopic\":\"studio\"}", null)]
    [InlineData("app.open", "{\"window\":\"guide\"}", null)]
    [InlineData("app.open", "{\"window\":\"guide\",\"guideTopic\":\"unknown\"}", "one of")]
    [InlineData("app.open", "{\"window\":\"guide\",\"guideTopic\":1}", "string")]
    [InlineData("app.open", "{\"window\":\"guide\",\"guideTopic\":null}", "string")]
    [InlineData("app.open", "{\"window\":\"settings\",\"guideTopic\":\"studio\"}", "only when")]
    [InlineData("app.open", "{\"window\":\"library\",\"guideTopic\":\"studio\"}", "only when")]
    [InlineData("recording.startVideo", "{\"studio\":\"yes\"}", "true or false")]
    [InlineData("recording.startVideo", "{\"microphone\":false,\"camera\":false,\"studio\":true}", null)]
    [InlineData("recording.startVideo", "{\"microphone\":true,\"camera\":true}", null)]
    [InlineData("recording.startVideo", "{\"microphone\":\"false\"}", "true or false")]
    [InlineData("recording.startVideo", "{\"camera\":1}", "true or false")]
    [InlineData("studio.project.edit", "{\"projectId\":\"p\",\"expectedModifiedAt\":\"now\",\"expectedRevision\":\"rev\",\"patch\":{\"sources\":{}}}", "Unknown parameter")]
    public void ValidateChecksTypesEnumsAndUnknownKeys(string command, string json, string? expected)
    {
        var problem = Contract.Validate(Contract.Current.Find(command)!, JsonNode.Parse(json)!.AsObject());
        if (expected is null) Assert.Null(problem);
        else Assert.Contains(expected, problem);
    }
}
