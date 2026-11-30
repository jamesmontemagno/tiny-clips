using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using TinyClips.App.Models.Studio;
using TinyClips.Core.Studio;

namespace TinyClips.App.ViewModels.Studio;

/// <summary>How importing a template file from the Studio start chooser ended.</summary>
public enum StudioStartImportStatus
{
    Imported,

    /// <summary>One of the user's templates already has the file name; importing again with replace overwrites it.</summary>
    Exists,

    Failed,
}

/// <param name="TemplateId">The imported template, when <see cref="Status"/> is <see cref="StudioStartImportStatus.Imported"/>.</param>
/// <param name="Message">What to tell the user: why it failed, that it would replace a template, or the values it didn't recognize.</param>
public sealed record StudioStartImportOutcome(StudioStartImportStatus Status, string? TemplateId, string? Message);

/// <summary>
/// What the Studio start chooser offers besides Record now: the templates that can be read, and
/// the planned projects that still have a segment to record, newest first.
/// </summary>
public sealed partial class StudioStartViewModel : ObservableObject
{
    /// <summary>The most planned projects the chooser lists. The Library has the rest.</summary>
    public const int MaxPlans = 10;

    private readonly StudioPlanTemplateStore _templates;
    private readonly IStudioProjectStore _projects;

    private bool _isLoaded;

    public bool IsLoaded
    {
        get => _isLoaded;
        private set => SetProperty(ref _isLoaded, value);
    }

    public StudioStartViewModel(StudioPlanTemplateStore templates, IStudioProjectStore projects)
    {
        _templates = templates;
        _projects = projects;
    }

    public ObservableCollection<StudioStartTemplateItem> Templates { get; } = [];

    public IReadOnlyList<StudioPlanTemplateInfo> BuiltInTemplates { get; private set; } = [];

    public ObservableCollection<StudioStartPlanItem> Plans { get; } = [];

    public bool HasPlans => Plans.Count > 0;

    public bool HasTemplates => Templates.Count > 0;

    /// <summary>What the Continue card says under its title.</summary>
    public string ContinueSummary => Plans.Count switch
    {
        0 => string.Empty,
        1 => $"Pick up “{Plans[0].Name}” where you left off.",
        var count => $"{count} planned projects still have segments to record.",
    };

    /// <summary>
    /// Reads the templates and the planned projects off the UI thread: listing projects sizes
    /// their folders. What cannot be read is left out rather than stopping the chooser.
    /// </summary>
    public async Task LoadAsync()
    {
        var (templates, plans) = await Task.Run(() => (ReadTemplates(), ReadPlans()));

        BuiltInTemplates = templates.Where(info => info.IsBuiltIn).ToArray();
        Templates.Clear();
        foreach (var template in templates.Where(info => info.Error is null && !info.IsHidden))
        {
            Templates.Add(new StudioStartTemplateItem(template.Id, template.Name, template.Description, template.SegmentCount, template.IsBuiltIn));
        }

        Plans.Clear();
        foreach (var plan in plans)
        {
            Plans.Add(plan);
        }

        OnPropertyChanged(nameof(HasTemplates));
        OnPropertyChanged(nameof(HasPlans));
        OnPropertyChanged(nameof(ContinueSummary));
        IsLoaded = true;
    }

    /// <summary>Saves the template file at <paramref name="path"/> as one of the user's templates.</summary>
    public async Task<StudioStartImportOutcome> ImportAsync(string path, bool replace)
    {
        try
        {
            return await Task.Run(() =>
            {
                var (id, warnings) = _templates.Import(path, replace);
                var name = _templates.Get(id).Template.Name;
                return new StudioStartImportOutcome(
                    StudioStartImportStatus.Imported, id, StudioPlanTemplateReadResult.DescribeWarnings(name, warnings.Count));
            });
        }
        catch (StudioPlanTemplateExistsException ex)
        {
            return new StudioStartImportOutcome(
                StudioStartImportStatus.Exists, null, $"You already have a template named “{ex.Id}”. Replace it with this one?");
        }
        catch (StudioPlanTemplateInvalidException ex)
        {
            return new StudioStartImportOutcome(
                StudioStartImportStatus.Failed, null, $"This file can't be used as a template. {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or StudioPlanTemplateNotFoundException)
        {
            return new StudioStartImportOutcome(
                StudioStartImportStatus.Failed, null, $"Tiny Clips couldn't import the template. {ex.Message}");
        }
    }

    public async Task<StudioPlanTemplateOutcome> SetTemplateHiddenAsync(string id, bool hidden)
    {
        try
        {
            await Task.Run(() => _templates.SetHidden(id, hidden));
            await LoadAsync();
            return StudioPlanTemplateOutcome.Done(hidden ? "Template hidden." : "Template restored.", id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or InvalidOperationException or StudioPlanTemplateNotFoundException)
        {
            return StudioPlanTemplateOutcome.Failed($"Tiny Clips couldn't change template visibility. {ex.Message}");
        }
    }

    private IReadOnlyList<StudioPlanTemplateInfo> ReadTemplates()
    {
        try
        {
            return _templates.List();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Studio templates could not be listed: {ex}");
            return [];
        }
    }

    private StudioStartPlanItem[] ReadPlans()
    {
        try
        {
            return StudioProjectSummary.ContinuablePlans(_projects.ListSummaries())
                .Take(MaxPlans)
                .Select(StudioStartPlanItem.From)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Planned Studio projects could not be listed: {ex}");
            return [];
        }
    }
}
