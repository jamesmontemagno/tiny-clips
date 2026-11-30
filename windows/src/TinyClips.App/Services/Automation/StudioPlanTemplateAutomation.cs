using System.IO;
using System.Text.Json.Nodes;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Automation;
using TinyClips.Core.Studio;

namespace TinyClips.App;

/// <summary>
/// The studio.plan.template.* agent commands, and studio.plan.create for a new project. None of them
/// changes an existing project, so unlike timeline edits they need no revision tokens or editor lease.
/// </summary>
internal sealed class StudioPlanTemplateAutomation(
    IStudioProjectStore store, StudioPlanTemplateStore templates, Func<string, StudioViewModel?> editorFor,
    Func<string> videoFolder, string appVersion, Action<TimelineRequest> checkAccess)
{
    /// <summary>Whether <see cref="Execute"/> runs a command; other plan commands edit a project's timeline.</summary>
    internal static bool Handles(TimelineRequest request) =>
        request.Command.StartsWith("studio.plan.template.", StringComparison.Ordinal)
        || (request.Command == "studio.plan.create" && request.Parameters["projectId"] is null);

    internal JsonNode Execute(TimelineRequest request)
    {
        checkAccess(request);
        var parameters = request.Parameters;
        try
        {
            switch (request.Command)
            {
                case "studio.plan.template.list":
                    return AutomationStudioPlan.TemplateList(templates.List());
                case "studio.plan.template.get":
                {
                    var templateId = request.RequiredString("templateId");
                    return AutomationStudioPlan.TemplateContent(templateId, templates.Get(templateId));
                }
                case "studio.plan.template.save":
                {
                    var projectId = request.ProjectId;
                    var project = StudioTimelineAutomation.ReadProject(projectId, store, editorFor(projectId));
                    var template = AutomationStudioPlan.TemplateFromPlan(
                        project, request.RequiredString("name"), parameters["description"]?.GetValue<string>());
                    var templateId = templates.Save(template, Replace(parameters));
                    return new JsonObject { ["templateId"] = templateId, ["name"] = template.Name };
                }
                case "studio.plan.template.import":
                {
                    var (templateId, name, warnings) = templates.ImportText(request.RequiredString("text"), Replace(parameters));
                    return new JsonObject
                    {
                        ["templateId"] = templateId,
                        ["name"] = name,
                        ["warnings"] = AutomationStudioPlan.Strings(warnings),
                    };
                }
                case "studio.plan.template.export":
                {
                    var templateId = request.RequiredString("templateId");
                    var path = AutomationStudioPlan.TemplateExportPath(parameters["outputPath"]?.GetValue<string>(), videoFolder());
                    try
                    {
                        templates.Export(templateId, path);
                    }
                    catch (IOException) when (File.Exists(path))
                    {
                        throw ExportExists();
                    }
                    return new JsonObject { ["templateId"] = templateId, ["path"] = path };
                }
                case "studio.plan.template.delete":
                {
                    var templateId = request.RequiredString("templateId");
                    if (StudioPlanTemplateStore.IsBuiltIn(templateId))
                    {
                        throw new AutomationException(AutomationErrorCodes.InvalidParams, "Built-in templates can't be deleted.");
                    }
                    templates.Delete(templateId);
                    return new JsonObject { ["templateId"] = templateId, ["deleted"] = true };
                }
                case "studio.plan.create":
                {
                    if (parameters["expectedModifiedAt"] is not null || parameters["expectedRevision"] is not null)
                    {
                        throw new AutomationException(AutomationErrorCodes.InvalidParams,
                            "expectedModifiedAt and expectedRevision are only used with projectId.");
                    }
                    var templateId = parameters["templateId"]?.GetValue<string>();
                    var template = templateId is null ? null : templates.Get(templateId).Template;
                    var project = store.CreatePlannedProject(parameters["name"]?.GetValue<string>() ?? string.Empty, template, appVersion);
                    var result = AutomationStudioPlan.Describe(project);
                    result["created"] = true;
                    return result;
                }
                default:
                    throw new AutomationException(AutomationErrorCodes.NotSupported, $"{request.Command} is not a plan template command.");
            }
        }
        catch (Exception ex) when (ex is StudioPlanTemplateNotFoundException or FileNotFoundException)
        {
            throw new AutomationException(AutomationErrorCodes.NotFound, "No plan template with that ID.");
        }
        catch (StudioPlanTemplateExistsException)
        {
            throw new AutomationException(AutomationErrorCodes.Conflict,
                "A template with that name already exists. Pass replace true to replace it.");
        }
        catch (Exception ex) when (ex is StudioPlanTemplateInvalidException or StudioProjectInvalidException)
        {
            throw new AutomationException(AutomationErrorCodes.InvalidParams, ex.Message);
        }
    }

    private static bool Replace(JsonObject parameters) => parameters["replace"]?.GetValue<bool>() ?? false;

    private static AutomationException ExportExists() =>
        new(AutomationErrorCodes.Conflict, "The export destination already exists; choose a new filename.");
}
