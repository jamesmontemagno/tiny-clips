using System.Text;
using System.Text.Json;
using TinyClips.Core.Models;
using TinyClips.Core.Services;

namespace TinyClips.Core.Studio;

/// <summary>What <see cref="StudioLegacyLook.Migrate"/> did.</summary>
public enum StudioLegacyLookOutcome
{
    /// <summary>There was no old default look.</summary>
    None,

    /// <summary>The old look is now a saved style.</summary>
    Migrated,

    /// <summary>The old text was not a look, so it was dropped.</summary>
    Discarded,

    /// <summary>The saved styles could not be written. The old look is kept for the next start.</summary>
    Deferred,
}

/// <summary>
/// Brings the single default look that releases before Studio styles kept in settings into the saved
/// styles, once. It held the <c>canvas</c>, <c>screen</c> and <c>camera</c> objects with the shape they
/// have in project.json, so it is read as a style file of those parts.
/// </summary>
public static class StudioLegacyLook
{
    public const string StyleName = "Default look";

    /// <summary>
    /// The style an old look describes, or null when the text is not a look. The old look had no click
    /// rings: new projects took theirs from Mouse Clicks settings, so the style keeps those.
    /// </summary>
    public static StudioStyle? ReadStyle(string? text, MouseClickOverlayStyle clicks)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                writer.WriteString("format", StudioStyleFile.FormatName);
                writer.WriteNumber("version", StudioStyleFile.CurrentVersion);
                writer.WriteString("name", StyleName);
                CopyPart(root, "canvas", writer);
                CopyPart(root, "screen", writer);
                CopyPart(root, "camera", writer);
                writer.WriteEndObject();
            }

            var style = StudioStyleFile.Read(Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length)).Style;
            return StudioStyleDraft.Normalize(style with
            {
                Clicks = new StudioStyleClicks
                {
                    Color = clicks.ColorHex,
                    Size = clicks.Size,
                    StrokeWidth = clicks.StrokeWidth,
                    Opacity = clicks.Opacity,
                    Duration = clicks.DurationSeconds,
                },
            });
        }
        catch (Exception ex) when (ex is JsonException or StudioStyleInvalidException)
        {
            return null;
        }
    }

    /// <summary>
    /// Saves a valid old default look as a style named "Default look" (or the next free name) and clears
    /// it from settings. The style becomes the default for new recordings unless one is already set.
    /// Safe to call at every start: with nothing left to migrate it does nothing.
    /// </summary>
    public static StudioLegacyLookOutcome Migrate(StudioStyleCatalog catalog, ICaptureSettings settings)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(settings);
        if (string.IsNullOrWhiteSpace(settings.LegacyStudioDefaultLook))
        {
            return StudioLegacyLookOutcome.None;
        }

        var style = ReadStyle(settings.LegacyStudioDefaultLook, settings.MouseClickOverlayStyleFor(CaptureType.Video));
        if (style is null)
        {
            settings.LegacyStudioDefaultLook = null;
            return StudioLegacyLookOutcome.Discarded;
        }

        try
        {
            var name = StudioStyleDraft.SuggestName(StyleName, catalog.Styles.Select(saved => saved.Name));
            var saved = catalog.Create(name, style);
            if (catalog.DefaultStyle is null)
            {
                try
                {
                    catalog.SetDefault(saved.Id);
                }
                catch (StudioStyleCatalogException)
                {
                    // The style is saved; the person can make it the default in Settings.
                }
            }
        }
        catch (StudioStyleCatalogException)
        {
            return StudioLegacyLookOutcome.Deferred;
        }

        settings.LegacyStudioDefaultLook = null;
        return StudioLegacyLookOutcome.Migrated;
    }

    private static void CopyPart(JsonElement root, string name, Utf8JsonWriter writer)
    {
        if (root.TryGetProperty(name, out var part))
        {
            writer.WritePropertyName(name);
            part.WriteTo(writer);
        }
    }
}
