using System.Globalization;
using TinyClips.App.ScreenshotEditor;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio;
using Windows.UI;

namespace TinyClips.App.Models.Studio;

/// <summary>
/// One background the Studio inspector offers. These extend the screenshot editor's solid and
/// gradient presets: a project stores the preset's id and its colors as <c>#RRGGBB</c>, and both
/// have to mean the same on Windows and on the Mac.
/// </summary>
public sealed class StudioSwatch
{
    /// <summary>The background a new project starts with, and the one "Show background" brings back.</summary>
    public const string DefaultPresetId = "ocean";

    private StudioSwatch(BackgroundPreset preset)
    {
        Id = preset.Id;
        Label = preset.Label;
        Style = preset.Style == ExportBackgroundStyle.Gradient ? StudioBackgroundStyle.Gradient : StudioBackgroundStyle.Solid;
        Primary = preset.Primary;
        Secondary = Style == StudioBackgroundStyle.Gradient ? preset.Secondary : null;
    }

    /// <summary>The screenshot editor's solids followed by the additional Studio colors.</summary>
    public static IReadOnlyList<StudioSwatch> Solid { get; } = Create(EditorController.SolidPresets.Concat(
    new BackgroundPreset[]
    {
        new("ivory", "Ivory", ExportBackgroundStyle.Solid, Color.FromArgb(255, 247, 242, 230), null),
        new("sand", "Sand", ExportBackgroundStyle.Solid, Color.FromArgb(255, 222, 200, 163), null),
        new("rose", "Rose", ExportBackgroundStyle.Solid, Color.FromArgb(255, 232, 158, 176), null),
        new("terracotta", "Terracotta", ExportBackgroundStyle.Solid, Color.FromArgb(255, 191, 105, 79), null),
        new("sage", "Sage", ExportBackgroundStyle.Solid, Color.FromArgb(255, 157, 181, 154), null),
        new("olive", "Olive", ExportBackgroundStyle.Solid, Color.FromArgb(255, 117, 130, 70), null),
        new("navy", "Navy", ExportBackgroundStyle.Solid, Color.FromArgb(255, 31, 48, 82), null),
        new("cobalt", "Cobalt", ExportBackgroundStyle.Solid, Color.FromArgb(255, 57, 89, 199), null),
    }), ExportBackgroundStyle.Solid);

    /// <summary>The screenshot editor's gradients followed by the additional Studio colors.</summary>
    public static IReadOnlyList<StudioSwatch> Gradient { get; } = Create(EditorController.GradientPresets.Concat(
    new BackgroundPreset[]
    {
        new("dawn", "Dawn", ExportBackgroundStyle.Gradient, Color.FromArgb(255, 250, 213, 165), Color.FromArgb(255, 220, 160, 190)),
        new("dusk", "Dusk", ExportBackgroundStyle.Gradient, Color.FromArgb(255, 71, 65, 122), Color.FromArgb(255, 216, 123, 142)),
        new("meadow", "Meadow", ExportBackgroundStyle.Gradient, Color.FromArgb(255, 201, 223, 145), Color.FromArgb(255, 70, 158, 146)),
        new("tide", "Tide", ExportBackgroundStyle.Gradient, Color.FromArgb(255, 26, 79, 110), Color.FromArgb(255, 129, 207, 207)),
        new("lavender", "Lavender", ExportBackgroundStyle.Gradient, Color.FromArgb(255, 216, 203, 240), Color.FromArgb(255, 133, 146, 210)),
        new("copper", "Copper", ExportBackgroundStyle.Gradient, Color.FromArgb(255, 107, 62, 52), Color.FromArgb(255, 225, 167, 105)),
        new("arctic", "Arctic", ExportBackgroundStyle.Gradient, Color.FromArgb(255, 229, 242, 247), Color.FromArgb(255, 156, 185, 204)),
        new("berry", "Berry", ExportBackgroundStyle.Gradient, Color.FromArgb(255, 83, 37, 92), Color.FromArgb(255, 207, 92, 139)),
    }), ExportBackgroundStyle.Gradient);

    public string Id { get; }

    public string Label { get; }

    public StudioBackgroundStyle Style { get; }

    public Color Primary { get; }

    public Color? Secondary { get; }

    public string PrimaryHex => ToHex(Primary);

    public string? SecondaryHex => Secondary is { } color ? ToHex(color) : null;

    /// <summary>What a screen reader calls the swatch, such as "Ocean background".</summary>
    public string AccessibleName => $"{Label} background";

    public static StudioSwatch? Find(string? presetId) =>
        presetId is null
            ? null
            : Solid.Concat(Gradient).FirstOrDefault(swatch => string.Equals(swatch.Id, presetId, StringComparison.Ordinal));

    private static StudioSwatch[] Create(IEnumerable<BackgroundPreset> presets, ExportBackgroundStyle style) =>
        presets.Where(preset => preset.Style == style).Select(preset => new StudioSwatch(preset)).ToArray();

    private static string ToHex(Color color) =>
        string.Create(CultureInfo.InvariantCulture, $"#{color.R:X2}{color.G:X2}{color.B:X2}");
}
