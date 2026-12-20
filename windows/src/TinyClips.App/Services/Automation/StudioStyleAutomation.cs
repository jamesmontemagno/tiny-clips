using System.Text.Json.Nodes;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Automation;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio;

namespace TinyClips.App;

/// <summary>
/// The studio.style.* commands but apply, and the screenshot.style.* commands. They work on the style
/// catalogs, never on an existing project, so they need no revision tokens or editor lease.
/// </summary>
internal sealed class StudioStyleAutomation(
    IStudioProjectStore store, StudioStyleCatalog studioStyles, ScreenshotLookCatalog screenshotStyles,
    Func<string, StudioViewModel?> editorFor, Action<TimelineRequest> checkAccess)
{
    /// <summary>Whether <see cref="Execute"/> runs a command; studio.style.apply edits a project's timeline.</summary>
    internal static bool Handles(TimelineRequest request) =>
        request.Command is "studio.style.list" or "studio.style.get" or "studio.style.save" or "studio.style.delete"
            or "screenshot.style.list" or "screenshot.style.get" or "screenshot.style.save" or "screenshot.style.delete";

    internal JsonNode Execute(TimelineRequest request)
    {
        checkAccess(request);
        var parameters = request.Parameters;
        switch (request.Command)
        {
            case "studio.style.list":
                AutomationStudioStyles.RequireKeys(parameters);
                return AutomationStudioStyles.List(studioStyles);
            case "studio.style.get":
                AutomationStudioStyles.RequireKeys(parameters, "styleId");
                return AutomationStudioStyles.Get(studioStyles, request.RequiredString("styleId"));
            case "studio.style.save":
                return SaveStudioStyle(request);
            case "studio.style.delete":
            {
                AutomationStudioStyles.RequireKeys(parameters, "styleId");
                var saved = AutomationStudioStyles.Require(studioStyles, request.RequiredString("styleId"));
                AutomationStudioStyles.Delete(studioStyles, saved.IdText);
                return AutomationStudioStyles.DeleteResult(saved.IdText);
            }
            case "screenshot.style.list":
                AutomationStudioStyles.RequireKeys(parameters);
                return AutomationScreenshotStyles.List(screenshotStyles);
            case "screenshot.style.get":
                AutomationStudioStyles.RequireKeys(parameters, "styleId");
                return AutomationScreenshotStyles.Get(screenshotStyles, request.RequiredString("styleId"));
            case "screenshot.style.save":
                return AutomationScreenshotStyles.Save(screenshotStyles, parameters);
            case "screenshot.style.delete":
                AutomationStudioStyles.RequireKeys(parameters, "styleId");
                return AutomationScreenshotStyles.Delete(screenshotStyles, request.RequiredString("styleId"));
            default:
                throw new AutomationException(AutomationErrorCodes.NotSupported, $"{request.Command} is not a style command.");
        }
    }

    private JsonNode SaveStudioStyle(TimelineRequest request)
    {
        var parameters = request.Parameters;
        AutomationStudioStyles.RequireKeys(parameters, "name", "description", "replace", "style", "projectId", "screenshotStyleId");
        var source = AutomationStudioStyles.SaveSource(parameters);
        var name = AutomationStudioStyles.RequiredName(parameters);
        var description = AutomationStudioStyles.OptionalDescription(parameters);
        var replace = AutomationStudioStyles.OptionalReplace(parameters);
        StudioStyle style;
        StudioStyleFromScreenshotReport? report = null;
        switch (source)
        {
            case "style":
                style = AutomationStudioStyles.StyleFromParts(name, parameters["style"] as JsonObject);
                break;
            case "projectId":
            {
                var projectId = request.RequiredString("projectId");
                style = AutomationStudioStyles.CaptureStyle(StudioTimelineAutomation.ReadProject(projectId, store, editorFor(projectId)));
                break;
            }
            default:
            {
                var look = ScreenshotLookFor(request.RequiredString("screenshotStyleId"));
                var mapped = StudioStyleFromScreenshot.FromScreenshotLook(look.Style);
                style = mapped.Style;
                report = mapped.Report;
                break;
            }
        }

        var (saved, replaced) = AutomationStudioStyles.Save(studioStyles, name, description, style, replace);
        return AutomationStudioStyles.SaveResult(saved, replaced, report);
    }

    private ScreenshotLook ScreenshotLookFor(string styleId)
    {
        var id = AutomationScreenshotStyles.Get(screenshotStyles, styleId)["styleId"]!.GetValue<string>();
        return screenshotStyles.Looks.First(look => string.Equals(look.Id.ToString("D"), id, StringComparison.OrdinalIgnoreCase));
    }
}
