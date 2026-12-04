namespace TinyClips.Core.Capture;

/// <summary>What kind of UI an element in a snap hierarchy is, mapped from UI Automation control types.</summary>
public enum RegionSnapRole
{
    Other,
    Window,
    TitleBar,
    MenuBar,
    Tab,
    ToolBar,
    Document,
    Pane,
    Group,
    List,
    Tree,
    Table,
}

/// <summary>One candidate area in a snap hierarchy. <see cref="Bounds"/> is in virtual-desktop physical pixels.</summary>
public readonly record struct RegionSnapElement(PixelRect Bounds, RegionSnapRole Role);

/// <summary>
/// The areas the user can snap to at one pointer position, ordered innermost first. The last
/// level is always the whole window.
/// </summary>
public sealed record RegionSnapTarget(IReadOnlyList<RegionSnapElement> Levels, int DefaultLevel)
{
    public int WindowLevel => Levels.Count - 1;
}

/// <summary>
/// Pure logic for snapping region selection to app content. Every rectangle is in physical pixels;
/// DIP conversion happens in the overlay windows.
/// </summary>
public static class RegionSnapGeometry
{
    /// <summary>Areas smaller than this in either dimension are too small to be worth snapping to.</summary>
    public const int MinimumLevelSizePx = 24;

    /// <summary>The default target must be at least this wide so it is not a button or label.</summary>
    public const int MinimumDefaultWidthPx = 64;

    /// <summary>The default target must be at least this tall so it is not a button or label.</summary>
    public const int MinimumDefaultHeightPx = 48;

    /// <summary>Levels whose edges are all within this distance are treated as the same area.</summary>
    public const int DuplicateTolerancePx = 2;

    public static bool ActiveAfterKeyDown(bool active, bool isRepeat) => isRepeat ? active : !active;

    /// <summary>
    /// Builds the snap hierarchy at a point. <paramref name="innermostFirst"/> is the element chain
    /// under the pointer from the deepest element outwards. Elements are clipped to the window,
    /// dropped when they no longer contain the point or are too small, and near-duplicates are
    /// merged. Returns null when the point is outside the window. With <paramref name="nonClient"/>
    /// (title bar or frame) only the whole window is offered.
    /// </summary>
    public static RegionSnapTarget? Resolve(
        IReadOnlyList<RegionSnapElement> innermostFirst,
        PixelRect window,
        int x,
        int y,
        bool nonClient)
    {
        if (!WindowPickerGeometry.Contains(window, x, y))
        {
            return null;
        }

        var windowLevel = new RegionSnapElement(window, RegionSnapRole.Window);
        if (nonClient)
        {
            return new RegionSnapTarget([windowLevel], 0);
        }

        var levels = new List<RegionSnapElement>(innermostFirst.Count + 1);
        foreach (var element in innermostFirst)
        {
            if (WindowPickerGeometry.Intersect(element.Bounds, window) is not { } clipped
                || !WindowPickerGeometry.Contains(clipped, x, y)
                || clipped.Width < MinimumLevelSizePx
                || clipped.Height < MinimumLevelSizePx
                || NearlyEqual(clipped, window))
            {
                continue;
            }

            if (levels.Count > 0 && NearlyEqual(levels[^1].Bounds, clipped))
            {
                // Keep the inner bounds but the more meaningful role, e.g. a Document inside a
                // Pane of the same size reads as the document.
                if (!IsContainer(levels[^1].Role) && IsContainer(element.Role))
                {
                    levels[^1] = levels[^1] with { Role = element.Role };
                }

                continue;
            }

            levels.Add(element with { Bounds = clipped });
        }

        levels.Add(windowLevel);
        return new RegionSnapTarget(levels, DefaultLevel(levels));
    }

    /// <summary>
    /// Picks the level highlighted first: the innermost sizeable container (document, pane, list…).
    /// Title bars, menu bars and tab strips act as window chrome, so pointing at them (or at
    /// anything inside them) selects the whole window.
    /// </summary>
    public static int DefaultLevel(IReadOnlyList<RegionSnapElement> levels)
    {
        var window = levels.Count - 1;
        for (var i = 0; i < window; i++)
        {
            var level = levels[i];
            if (IsChrome(level.Role))
            {
                return window;
            }

            if (IsContainer(level.Role)
                && level.Bounds.Width >= MinimumDefaultWidthPx
                && level.Bounds.Height >= MinimumDefaultHeightPx)
            {
                return i;
            }
        }

        return Math.Max(0, window);
    }

    /// <summary>
    /// Keeps the user's level while the pointer stays within the same area: returns the index of
    /// <paramref name="previous"/> in the new hierarchy, or the default level when it is not there.
    /// </summary>
    public static int Retain(RegionSnapTarget target, PixelRect? previous)
    {
        if (previous is { } bounds)
        {
            for (var i = 0; i < target.Levels.Count; i++)
            {
                if (target.Levels[i].Bounds == bounds)
                {
                    return i;
                }
            }
        }

        return target.DefaultLevel;
    }

    /// <summary>Moves outwards (positive <paramref name="delta"/>) or inwards, clamped to the hierarchy.</summary>
    public static int Step(int level, int delta, int count) =>
        count <= 0 ? -1 : Math.Clamp(level + delta, 0, count - 1);

    public static bool IsContainer(RegionSnapRole role) => role is
        RegionSnapRole.Document or RegionSnapRole.Pane or RegionSnapRole.Group
        or RegionSnapRole.List or RegionSnapRole.Tree or RegionSnapRole.Table;

    public static bool IsChrome(RegionSnapRole role) => role is
        RegionSnapRole.TitleBar or RegionSnapRole.MenuBar or RegionSnapRole.Tab;

    /// <summary>Short spoken/visible name for a level, e.g. "Document".</summary>
    public static string Describe(RegionSnapRole role) => role switch
    {
        RegionSnapRole.Window => "Window",
        RegionSnapRole.TitleBar => "Title bar",
        RegionSnapRole.MenuBar => "Menu bar",
        RegionSnapRole.Tab => "Tabs",
        RegionSnapRole.ToolBar => "Toolbar",
        RegionSnapRole.Document => "Document",
        RegionSnapRole.Pane => "Pane",
        RegionSnapRole.Group => "Group",
        RegionSnapRole.List => "List",
        RegionSnapRole.Tree => "Tree",
        RegionSnapRole.Table => "Table",
        _ => "Area",
    };

    private static bool NearlyEqual(PixelRect a, PixelRect b) =>
        Math.Abs(a.X - b.X) <= DuplicateTolerancePx
        && Math.Abs(a.Y - b.Y) <= DuplicateTolerancePx
        && Math.Abs((a.X + a.Width) - (b.X + b.Width)) <= DuplicateTolerancePx
        && Math.Abs((a.Y + a.Height) - (b.Y + b.Height)) <= DuplicateTolerancePx;
}
