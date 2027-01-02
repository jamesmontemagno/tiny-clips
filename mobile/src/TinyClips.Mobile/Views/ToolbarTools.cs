using TinyClips.Core.Editing;

namespace TinyClips.Mobile;

internal static class ToolbarTools
{
    internal static readonly EditTool[] Drawing = [EditTool.Arrow, EditTool.Line, EditTool.Pen, EditTool.Shape, EditTool.Text,
        EditTool.Callout, EditTool.Counter,
#if !BROWSER
        EditTool.Emoji,
#endif
        EditTool.Pointer, EditTool.Image];
    internal static readonly EditTool[] Focus = [EditTool.Redact, EditTool.Spotlight, EditTool.Magnify];
    internal static readonly EditTool[] All = [.. Drawing, .. Focus];
    internal static readonly EditTool[] Compact = [EditTool.Arrow, EditTool.Pen, EditTool.Text, EditTool.Redact];

    internal static bool IsWide(double width, double height, bool editing = false) => width >= 740 && (height >= 440 || editing);
    internal static bool HasRail(double width, double height, bool wide) => wide || width > height && width >= 560;

#if !BROWSER
    internal static EditTool[] Defaults => [.. Compact, .. All.Except(Compact)];

    internal static EditTool[] Read(string? saved)
    {
        if (saved == null) return Defaults;
        if (saved.Length == 0) return [];
        var tools = new List<EditTool>();
        foreach (var id in saved.Split(','))
        {
            if (Enum.TryParse<EditTool>(id, out var tool) && tool.ToString() == id && All.Contains(tool) && !tools.Contains(tool))
                tools.Add(tool);
            else System.Diagnostics.Trace.TraceWarning("Ignoring an unknown or duplicate toolbar tool.");
        }
        return tools.Count == 0 ? Defaults : [.. tools];
    }

    internal static (int Columns, int Count) Fit(double width, double height, bool rail, bool wide, int count)
    {
        // Reserve the dock margins and material insets, then Select, Crop and Tools.
        int slots = (int)Math.Floor((rail ? height - 86 : width - 30) / 48);
        // The rail width sets the canvas inset. Hide rows, not columns, so shortcut edits never reframe the photo.
        int columns = wide && slots < All.Length + 3 ? 2 : 1;
        return (columns, Math.Clamp(slots * columns - 3, 0, count));
    }
#endif
}
