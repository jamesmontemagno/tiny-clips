namespace TinyClips.Core.Studio;

/// <summary>One line of the "What will change" list in the Studio Styles menu.</summary>
/// <param name="Differs">Whether applying the section would change the project's look.</param>
/// <param name="Skipped">Why the section can not be applied (see <see cref="StudioStyleSkipReasons"/>), or null.</param>
/// <param name="IsOnByDefault">Whether its toggle starts on.</param>
public sealed record StudioStyleChange(
    StudioStyleSection Section,
    string Title,
    bool Differs,
    string? Skipped,
    bool IsOnByDefault,
    string Summary);

/// <summary>The saved style a project's look stands for, for the Styles button's name.</summary>
/// <param name="Style">The style, or null when the look is none of the saved styles.</param>
/// <param name="IsModified">Whether the look has moved away from <paramref name="Style"/> since it was chosen.</param>
public sealed record StudioStyleStatus(StudioSavedStyle? Style, bool IsModified);

/// <summary>Compares what a project looks like with a saved style, one section at a time. Never changes anything.</summary>
public static class StudioStyleChanges
{
    public const string AlreadyMatches = "Already matches";
    public const string SkippedImage = "Skipped: this project uses an image";

    public static string Title(StudioStyleSection section) => section switch
    {
        StudioStyleSection.Background => "Background",
        StudioStyleSection.Frame => "Frame",
        StudioStyleSection.Screen => "Screen card",
        StudioStyleSection.Camera => "Camera",
        StudioStyleSection.Marks => "New marks",
        StudioStyleSection.Clicks => "Click highlights",
        StudioStyleSection.Pointer => "Pointer",
        StudioStyleSection.Captions => "Captions",
        _ => throw new ArgumentOutOfRangeException(nameof(section)),
    };

    /// <param name="current">The project's look now.</param>
    /// <param name="chosen">The saved style.</param>
    /// <param name="hasImageBackground">Whether the project's background is an image.</param>
    public static IReadOnlyList<StudioStyleChange> Compare(StudioStyle current, StudioStyle chosen, bool hasImageBackground)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(chosen);
        var rows = new List<StudioStyleChange>();
        foreach (var section in StudioStyleSections.All)
        {
            var differs = Differs(current, chosen, section);
            var skipped = section == StudioStyleSection.Background && hasImageBackground ? StudioStyleSkipReasons.Image : null;
            var summary = skipped is not null ? SkippedImage : differs ? "Will change" : AlreadyMatches;
            rows.Add(new StudioStyleChange(
                section,
                Title(section),
                differs && skipped is null,
                skipped,
                StudioStyleSections.Default.Contains(section),
                summary));
        }

        return rows;
    }

    /// <summary>The sections a toggle starts on: the default ones that are not skipped.</summary>
    public static IReadOnlyList<StudioStyleSection> DefaultSelection(IEnumerable<StudioStyleChange> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return [.. rows.Where(row => row.IsOnByDefault && row.Skipped is null).Select(row => row.Section)];
    }

    /// <summary>
    /// Whether applying <paramref name="chosen"/> as it is applied by default would change nothing:
    /// no section that is on by default and not skipped differs. The Frame is not compared, as it is
    /// not part of a plain apply.
    /// </summary>
    public static bool Matches(StudioStyle current, StudioStyle chosen, bool hasImageBackground) =>
        !Compare(current, chosen, hasImageBackground).Any(row => row.Differs && row.IsOnByDefault);

    /// <summary>
    /// The saved style the project's look stands for. The style the user applied or saved last
    /// (<paramref name="chosenId"/>) while it is in <paramref name="styles"/>, with whether the look has since
    /// moved away from it. Without one, the first saved style the look matches, never modified. Else none.
    /// </summary>
    public static StudioStyleStatus Status(
        StudioStyle current,
        IEnumerable<StudioSavedStyle> styles,
        Guid? chosenId,
        bool hasImageBackground)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(styles);
        var list = styles as IReadOnlyList<StudioSavedStyle> ?? [.. styles];
        if (chosenId is { } id && list.FirstOrDefault(saved => saved.Id == id) is { } chosen)
        {
            return new StudioStyleStatus(chosen, !Matches(current, chosen.Style, hasImageBackground));
        }

        var match = list.FirstOrDefault(saved => Matches(current, saved.Style, hasImageBackground));
        return new StudioStyleStatus(match, false);
    }

    /// <summary>
    /// Whether the project has several clips. Ask the <paramref name="manifest"/>, not the editor's
    /// <c>Project</c>: that is the selected clip's single-source projection and never has a timeline.
    /// </summary>
    public static bool IsMultiClip(StudioProject? manifest) => manifest?.Timeline is { Clips.Length: > 1 };

    /// <summary>The note under the list for a project of several clips, or null for one clip.</summary>
    public static string? ClipNote(bool isMultiClip) => isMultiClip
        ? "Screen card, Camera, Click highlights, Pointer and Captions apply to the selected clip. Background, Frame and New marks apply to the whole project."
        : null;

    /// <summary>What applying did, in a sentence for the flyout's status line.</summary>
    public static string DescribeResult(StudioStyleApplyResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var applied = result.Applied.Count == 0 ? "Nothing was applied." : "Applied: " + string.Join(", ", result.Applied.Select(Title)) + ".";
        if (result.Skipped.Count == 0)
        {
            return applied;
        }

        var skipped = string.Join(", ", result.Skipped.Select(skip => $"{Title(skip.Section)} ({SkipText(skip.Reason)})"));
        return $"{applied} Skipped: {skipped}.";
    }

    private static string SkipText(string reason) => reason switch
    {
        StudioStyleSkipReasons.Image => "this project uses an image",
        StudioStyleSkipReasons.MultiClip => "applies to the whole project",
        _ => reason,
    };

    private static bool Differs(StudioStyle current, StudioStyle chosen, StudioStyleSection section)
    {
        var baseline = new StudioStyle();
        return !Only(baseline, current, section).ContentEquals(Only(baseline, chosen, section));
    }

    // A style with the built-in look everywhere but in one section.
    private static StudioStyle Only(StudioStyle baseline, StudioStyle source, StudioStyleSection section) => section switch
    {
        StudioStyleSection.Background => baseline with { Canvas = baseline.Canvas with { Background = source.Canvas.Background } },
        StudioStyleSection.Frame => baseline with { Canvas = baseline.Canvas with { Aspect = source.Canvas.Aspect, Padding = source.Canvas.Padding } },
        StudioStyleSection.Screen => baseline with { Screen = source.Screen },
        StudioStyleSection.Camera => baseline with { Camera = source.Camera },
        StudioStyleSection.Marks => baseline with { Canvas = baseline.Canvas with { MarkDefaults = source.Canvas.MarkDefaults } },
        StudioStyleSection.Clicks => baseline with { Clicks = source.Clicks },
        StudioStyleSection.Pointer => baseline with { Pointer = source.Pointer },
        StudioStyleSection.Captions => baseline with { Captions = source.Captions },
        _ => throw new ArgumentOutOfRangeException(nameof(section)),
    };
}
