using System.Text.Json.Nodes;
using TinyClips.Core.Editing;

namespace TinyClips.Core.Automation;

/// <summary>The screenshot.style.* agent commands over the screenshot style catalog, free of any window.</summary>
public static class AutomationScreenshotStyles
{
    public static JsonObject List(ScreenshotLookCatalog catalog)
    {
        Reload(catalog);
        var items = new JsonArray();
        foreach (var look in catalog.Looks)
        {
            items.Add(new JsonObject
            {
                ["styleId"] = Id(look),
                ["name"] = look.Name,
                ["customized"] = ScreenshotStylePalette.IsCustomized(look.Style),
            });
        }

        return new JsonObject { ["styles"] = items };
    }

    public static JsonObject Get(ScreenshotLookCatalog catalog, string styleId)
    {
        var look = Require(catalog, styleId);
        return new JsonObject
        {
            ["styleId"] = Id(look),
            ["name"] = look.Name,
            ["customized"] = ScreenshotStylePalette.IsCustomized(look.Style),
            ["style"] = ScreenshotStylePalette.Project(look.Style),
        };
    }

    /// <summary>
    /// Saves the palette in <c>style</c> over the built-in tool defaults. A name in use needs replace true,
    /// which also discards the per-tool settings of a customized style.
    /// </summary>
    public static JsonObject Save(ScreenshotLookCatalog catalog, JsonObject parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        AutomationStudioStyles.RequireKeys(parameters, "name", "replace", "style");
        var name = AutomationStudioStyles.RequiredName(parameters);
        if (string.Equals(name, "Custom", StringComparison.OrdinalIgnoreCase))
        {
            throw new AutomationException(AutomationErrorCodes.InvalidParams, "name can't be Custom.");
        }

        var palette = parameters["style"] as JsonObject
            ?? throw new AutomationException(AutomationErrorCodes.InvalidParams, "style must be an object with canvas and marks.");
        var replace = AutomationStudioStyles.OptionalReplace(parameters);
        ScreenshotLookStyle style;
        try
        {
            style = ScreenshotStylePalette.Expand(palette);
        }
        catch (ScreenshotStylePaletteException ex)
        {
            throw new AutomationException(AutomationErrorCodes.InvalidParams, ex.Message);
        }

        Reload(catalog);
        var existing = catalog.Looks.FirstOrDefault(look => string.Equals(look.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null && !replace)
        {
            var detail = ScreenshotStylePalette.IsCustomized(existing.Style)
                ? " It has per-tool settings, and replacing it discards them."
                : string.Empty;
            throw new AutomationException(AutomationErrorCodes.Conflict,
                $"A screenshot style with that name already exists. Pass replace true to replace it.{detail}");
        }

        try
        {
            if (existing is null)
            {
                var created = catalog.Create(name, style);
                return Saved(created, false);
            }

            catalog.SaveEdit(existing, name, style);
            return Saved(existing with { Name = name }, true);
        }
        catch (InvalidDataException ex)
        {
            throw new AutomationException(AutomationErrorCodes.Conflict, ex.Message);
        }
    }

    public static JsonObject Delete(ScreenshotLookCatalog catalog, string styleId)
    {
        var look = Require(catalog, styleId);
        try
        {
            catalog.Delete(look);
        }
        catch (InvalidDataException ex)
        {
            throw new AutomationException(AutomationErrorCodes.Conflict, ex.Message);
        }

        return new JsonObject { ["styleId"] = Id(look), ["deleted"] = true };
    }

    private static JsonObject Saved(ScreenshotLook look, bool replaced) =>
        new() { ["styleId"] = Id(look), ["name"] = look.Name, ["replaced"] = replaced };

    private static ScreenshotLook Require(ScreenshotLookCatalog catalog, string styleId)
    {
        Reload(catalog);
        return Guid.TryParse(styleId?.Trim(), out var id) && catalog.Looks.FirstOrDefault(look => look.Id == id) is { } found
            ? found
            : throw new AutomationException(AutomationErrorCodes.NotFound, "No screenshot style with that ID.");
    }

    private static void Reload(ScreenshotLookCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        try
        {
            catalog.Reload();
        }
        catch (InvalidDataException ex)
        {
            throw new AutomationException(AutomationErrorCodes.Internal, ex.Message);
        }
    }

    private static string Id(ScreenshotLook look) => look.Id.ToString("D");
}
