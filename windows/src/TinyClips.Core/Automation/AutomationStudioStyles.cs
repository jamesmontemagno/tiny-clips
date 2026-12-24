using System.Text.Json.Nodes;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Automation;

/// <summary>What studio.style.apply did: the project it produces, and which sections took.</summary>
public sealed record AutomationStyleApplyOutcome(
    StudioProject Project, IReadOnlyList<StudioStyleSection> Applied, IReadOnlyList<StudioStyleSkip> Skipped);

/// <summary>The studio.style.* agent commands' JSON, validation and catalog rules, free of any window.</summary>
public static class AutomationStudioStyles
{
    private static readonly string[] StyleParts = ["canvas", "screen", "camera", "clicks", "pointer", "captions"];

    private static readonly Dictionary<string, string[]> MarkDefaultColors = new(StringComparer.Ordinal)
    {
        ["arrow"] = ["fill"],
        ["line"] = ["fill"],
        ["pointer"] = ["fill"],
        ["shape"] = ["fill", "shapeFill"],
        ["callout"] = ["fill", "textColor"],
        ["text"] = ["fill", "textColor"],
    };

    private static readonly Dictionary<string, string[]> MarkDefaultOpacities = new(StringComparer.Ordinal)
    {
        ["pointer"] = ["fillOpacity"],
        ["shape"] = ["shapeFillOpacity"],
        ["text"] = ["fillOpacity"],
    };

    public static void RequireKeys(JsonObject parameters, params string[] allowed)
    {
        foreach (var key in parameters.Select(item => item.Key))
        {
            if (!allowed.Contains(key, StringComparer.Ordinal))
            {
                throw Invalid($"{key} is not a parameter of this command.");
            }
        }
    }

    // -- Catalog ----------------------------------------------------------------------------

    public static JsonObject List(StudioStyleCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        Reload(catalog);
        var defaultId = catalog.DefaultStyle?.Id;
        var items = new JsonArray();
        foreach (var saved in catalog.Styles)
        {
            var item = new JsonObject { ["styleId"] = saved.IdText, ["name"] = saved.Name };
            if (saved.Description is { } description)
            {
                item["description"] = description;
            }

            item["isDefault"] = saved.Id == defaultId;
            items.Add(item);
        }

        return new JsonObject { ["styles"] = items };
    }

    public static JsonObject Get(StudioStyleCatalog catalog, string styleId)
    {
        var saved = Require(catalog, styleId);
        var file = JsonNode.Parse(StudioStyleFile.Write(saved.Name, saved.Description, saved.Style))!.AsObject();
        file["styleId"] = saved.IdText;
        file["isDefault"] = saved.Id == catalog.DefaultStyle?.Id;
        return file;
    }

    public static StudioSavedStyle Require(StudioStyleCatalog catalog, string styleId)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        Reload(catalog);
        return catalog.Find(styleId) ?? throw new AutomationException(AutomationErrorCodes.NotFound, "No Studio style with that ID.");
    }

    /// <summary>Where studio.style.save takes the style from: exactly one of style, projectId and screenshotStyleId.</summary>
    public static string SaveSource(JsonObject parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var sources = new[] { "style", "projectId", "screenshotStyleId" }.Where(key => parameters[key] is not null).ToArray();
        return sources.Length == 1 ? sources[0] : throw Invalid("Pass exactly one of style, projectId, or screenshotStyleId.");
    }

    public static string RequiredName(JsonObject parameters)
    {
        var name = parameters["name"] is JsonValue value && value.TryGetValue(out string? text) ? text?.Trim() : null;
        return name is { Length: > 0 } && StudioStyleFile.NameProblem(name) is null
            ? name
            : throw Invalid($"name must be 1 to {StudioStyleFile.MaxNameLength} characters on one line.");
    }

    public static string? OptionalDescription(JsonObject parameters)
    {
        if (parameters["description"] is null)
        {
            return null;
        }

        var text = parameters["description"] is JsonValue value && value.TryGetValue(out string? description) ? description : throw Invalid("description must be text.");
        return text.Length <= StudioStyleFile.MaxDescriptionLength
            ? (text.Trim().Length == 0 ? null : text)
            : throw Invalid($"description must be at most {StudioStyleFile.MaxDescriptionLength} characters.");
    }

    public static bool OptionalReplace(JsonObject parameters) =>
        parameters["replace"] is null ? false
            : parameters["replace"] is JsonValue value && value.TryGetValue(out bool replace) ? replace
            : throw Invalid("replace must be true or false.");

    /// <summary>A style from the parts of the style parameter: canvas, screen, camera, clicks, pointer and captions.</summary>
    public static StudioStyle StyleFromParts(string name, JsonObject? parts)
    {
        if (parts is null)
        {
            throw Invalid("style must be an object.");
        }

        foreach (var key in parts.Select(item => item.Key))
        {
            if (!StyleParts.Contains(key, StringComparer.Ordinal))
            {
                throw Invalid($"style.{key} is not part of a style. Use canvas, screen, camera, clicks, pointer, or captions.");
            }
        }

        if (parts["canvas"] is JsonObject canvas && canvas["markDefaults"] is JsonObject marks)
            ValidateMarkGradients(marks);

        var file = new JsonObject
        {
            ["format"] = StudioStyleFile.FormatName,
            ["version"] = StudioStyleFile.CurrentVersion,
            ["name"] = name,
        };
        foreach (var (key, value) in parts)
        {
            file[key] = value?.DeepClone();
        }

        try
        {
            return StudioStyleFile.Read(file.ToJsonString()).Style;
        }
        catch (StudioStyleInvalidException ex)
        {
            throw Invalid(ex.Field.Length == 0 ? ex.Message : $"{ex.Field}: {ex.Message}");
        }
    }

    /// <summary>The look of a project: the first recording's for a timeline, and the project's own otherwise.</summary>
    public static StudioStyle CaptureStyle(StudioProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return StudioStyleDraft.Normalize(new StudioEditorModel(project).CurrentStyle);
    }

    /// <summary>Saves a style under a name. An existing name needs <paramref name="replace"/>, and keeps its id and description when none is given.</summary>
    public static (StudioSavedStyle Saved, bool Replaced) Save(
        StudioStyleCatalog catalog, string name, string? description, StudioStyle style, bool replace)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(style);
        Reload(catalog);
        var existing = catalog.FindByName(name);
        if (existing is not null && !replace)
        {
            throw new AutomationException(AutomationErrorCodes.Conflict,
                "A Studio style with that name already exists. Pass replace true to replace it.");
        }

        try
        {
            return existing is null
                ? (catalog.Create(name, style, description), false)
                : (catalog.Edit(existing.Id, name, description, style), true);
        }
        catch (StudioStyleCatalogException ex)
        {
            throw Map(ex);
        }
    }

    public static void Delete(StudioStyleCatalog catalog, string styleId)
    {
        var saved = Require(catalog, styleId);
        try
        {
            catalog.Delete(saved.Id);
        }
        catch (StudioStyleCatalogException ex)
        {
            throw Map(ex);
        }
    }

    public static JsonObject SaveResult(StudioSavedStyle saved, bool replaced, StudioStyleFromScreenshotReport? report = null)
    {
        var result = new JsonObject { ["styleId"] = saved.IdText, ["name"] = saved.Name, ["replaced"] = replaced };
        if (report is not null)
        {
            result["exact"] = Strings(report.Exact);
            result["approximate"] = Strings(report.Approximate);
            result["skipped"] = Strings(report.Skipped);
            result["notBroughtOver"] = Strings(report.NotBroughtOver);
        }

        return result;
    }

    public static JsonObject DeleteResult(string styleId) => new() { ["styleId"] = styleId, ["deleted"] = true };

    // -- Apply ------------------------------------------------------------------------------

    /// <summary>The sections a request names, or every section but the frame when it names none.</summary>
    public static IReadOnlyList<StudioStyleSection> ParseSections(JsonNode? value)
    {
        if (value is null)
        {
            return StudioStyleSections.Default;
        }

        var names = value is JsonArray array ? array : throw SectionsInvalid();
        if (names.Count == 0)
        {
            throw SectionsInvalid();
        }

        var chosen = new HashSet<StudioStyleSection>();
        foreach (var item in names)
        {
            if (item is not JsonValue text || !text.TryGetValue(out string? name) || !StudioStyleSections.TryParse(name, out var section))
            {
                throw SectionsInvalid();
            }

            chosen.Add(section);
        }

        return StudioStyleSections.All.Where(chosen.Contains).ToArray();
    }

    /// <summary>
    /// Copies the style into the project. A timeline that is not one recording shares only its canvas,
    /// so only the project-wide sections are applied and the others are reported as skipped.
    /// </summary>
    public static AutomationStyleApplyOutcome Apply(StudioProject project, StudioStyle style, IReadOnlyList<StudioStyleSection> sections)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(style);
        ArgumentNullException.ThrowIfNull(sections);
        var wide = sections.Where(StudioStyleSections.IsProjectWide).ToArray();
        var single = project.SchemaVersion == 1 || StudioTimelineProjection.SingleRecording(project) is not null;
        var take = single ? sections : wide;
        IReadOnlyList<StudioStyleSection> applied;
        List<StudioStyleSkip> skipped;
        StudioProject updated;
        if (project.SchemaVersion == 1 || !single)
        {
            // Version 1 keeps every section on the project itself, and a canvas needs no editor model.
            var application = StudioStyleApplier.Apply(project, style, take);
            updated = application.Project;
            applied = application.Applied;
            skipped = application.Skipped.ToList();
        }
        else
        {
            var model = new StudioEditorModel(project);
            var result = model.ApplyStyle(style, take);
            updated = model.Manifest;
            applied = result.Applied;
            skipped = result.Skipped.ToList();
        }

        if (!single)
        {
            skipped.AddRange(sections.Where(section => !StudioStyleSections.IsProjectWide(section))
                .Select(section => new StudioStyleSkip(section, StudioStyleSkipReasons.MultiClip)));
        }

        var changed = !StudioEditableState.From(project).ContentEquals(StudioEditableState.From(updated));
        return new AutomationStyleApplyOutcome(
            changed ? updated : project,
            StudioStyleSections.All.Where(applied.Contains).ToArray(),
            skipped.OrderBy(skip => (int)skip.Section).ToArray());
    }

    public static JsonObject ApplyResult(StudioProject saved, AutomationStyleApplyOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(outcome);
        return new JsonObject
        {
            ["projectId"] = saved.Id,
            ["applied"] = Strings(outcome.Applied.Select(StudioStyleSections.Name)),
            ["skipped"] = new JsonArray(outcome.Skipped.Select(skip => (JsonNode)new JsonObject
            {
                ["section"] = StudioStyleSections.Name(skip.Section),
                ["reason"] = skip.Reason,
            }).ToArray()),
            ["modifiedAt"] = AutomationStudioTimeline.ModifiedAt(saved),
            ["revision"] = AutomationStudioTimeline.Revision(saved),
        };
    }

    private static void ValidateMarkGradients(JsonObject marks)
    {
        foreach (var (kind, node) in marks)
        {
            if (node is not JsonObject values) continue;
            var hasStroke = kind is "arrow" or "line" or "shape";
            AnnotationGradient.ReadInput(values, "strokeGradient", $"canvas.markDefaults.{kind}", hasStroke, Invalid, canClear: true);
            AnnotationGradient.ReadInput(values, "fillGradient", $"canvas.markDefaults.{kind}", kind == "shape", Invalid, canClear: true);
            if (!hasStroke || values["style"] is not { } style) continue;
            if (style is not JsonValue preset || !preset.TryGetValue(out string? name) || StrokeGradients.Parse(name) is null)
                throw Invalid($"canvas.markDefaults.{kind}.style must be lagoon, berry or sunrise.");
        }
    }

    // -- canvas.markDefaults in studio.project.edit -------------------------------------------

    /// <summary>
    /// Checks <c>canvas.markDefaults</c> in a patch: the known kinds hold <c>#RRGGBB</c> colors and 0 to 1
    /// opacities, and fadeIn and fadeOut 0 to 3 seconds, or null to clear one value. Unknown kinds and properties pass through like the rest of the canvas.
    /// </summary>
    public static void ValidateMarkDefaults(JsonObject patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        if (patch["canvas"] is not JsonObject canvas || !canvas.ContainsKey("markDefaults"))
        {
            return;
        }

        var marks = canvas["markDefaults"] as JsonObject ?? throw Invalid("canvas.markDefaults must be an object.");
        ValidateMarkGradients(marks);
        foreach (var (kind, colors) in MarkDefaultColors)
        {
            if (!marks.ContainsKey(kind))
            {
                continue;
            }

            var values = marks[kind] as JsonObject ?? throw Invalid($"canvas.markDefaults.{kind} must be an object.");
            foreach (var key in colors.Where(values.ContainsKey))
            {
                if (values[key] is not null
                    && !(values[key] is JsonValue color && color.TryGetValue(out string? text) && StudioMarkDefaults.NormalizeColor(text) is not null))
                {
                    throw Invalid($"canvas.markDefaults.{kind}.{key} must be a color like #RRGGBB.");
                }
            }

            foreach (var key in (MarkDefaultOpacities.GetValueOrDefault(kind) ?? []).Where(values.ContainsKey))
            {
                if (values[key] is not null
                    && !(values[key] is JsonValue opacity && opacity.TryGetValue(out double number) && double.IsFinite(number) && number is >= 0 and <= 1))
                {
                    throw Invalid($"canvas.markDefaults.{kind}.{key} must be a number from 0 to 1.");
                }
            }

            if (kind == "callout" && values.ContainsKey("calloutShape") && values["calloutShape"] is { } shape
                && !(shape is JsonValue shapeValue && shapeValue.TryGetValue(out string? shapeText) && shapeText is "rectangle" or "oval" or "thought"))
            {
                throw Invalid("canvas.markDefaults.callout.calloutShape must be rectangle, oval or thought.");
            }
        }

        foreach (var key in new[] { "fadeIn", "fadeOut" }.Where(marks.ContainsKey))
        {
            if (marks[key] is not null
                && !(marks[key] is JsonValue fade && fade.GetValueKind() == System.Text.Json.JsonValueKind.Number && fade.TryGetValue(out double seconds)
                    && double.IsFinite(seconds) && seconds is >= 0 and <= StudioAnnotationFade.MaximumSeconds))
            {
                throw Invalid($"canvas.markDefaults.{key} must be a number from 0 to 3.");
            }
        }
    }

    /// <summary>A kind sent as an empty object is cleared, where the generic merge would leave it as it was.</summary>
    public static void ClearEmptyMarkDefaults(JsonObject patch, JsonObject target)
    {
        if (patch["canvas"] is not JsonObject { } canvasPatch || canvasPatch["markDefaults"] is not JsonObject marks
            || target["canvas"] is not JsonObject canvas || canvas["markDefaults"] is not JsonObject current)
        {
            return;
        }

        foreach (var kind in MarkDefaultColors.Keys)
        {
            if (marks[kind] is JsonObject { Count: 0 })
            {
                current.Remove(kind);
            }
        }
    }

    // -- Errors -----------------------------------------------------------------------------

    public static AutomationException Map(StudioStyleCatalogException ex) => ex.Error switch
    {
        StudioStyleCatalogError.Invalid => Invalid(ex.Message),
        StudioStyleCatalogError.NameInUse or StudioStyleCatalogError.Changed => new(AutomationErrorCodes.Conflict, ex.Message),
        StudioStyleCatalogError.NotFound => new(AutomationErrorCodes.NotFound, "No Studio style with that ID."),
        _ => new(AutomationErrorCodes.Internal, ex.Message),
    };

    private static void Reload(StudioStyleCatalog catalog)
    {
        catalog.Reload();
        if (catalog.LoadError is { } error)
        {
            throw new AutomationException(AutomationErrorCodes.Internal, error);
        }
    }

    private static JsonArray Strings(IEnumerable<string> values) => new(values.Select(value => (JsonNode)JsonValue.Create(value)!).ToArray());

    private static AutomationException SectionsInvalid() => Invalid(
        $"sections must list one or more of: {string.Join(", ", StudioStyleSections.All.Select(StudioStyleSections.Name))}.");

    private static AutomationException Invalid(string message) => new(AutomationErrorCodes.InvalidParams, message);
}
