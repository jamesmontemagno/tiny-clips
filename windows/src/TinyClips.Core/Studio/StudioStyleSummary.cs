namespace TinyClips.Core.Studio;

/// <summary>The quiet line under a saved Studio style's name when it has no description of its own.</summary>
public static class StudioStyleSummary
{
    public static string Describe(StudioStyle style)
    {
        var canvas = style.Canvas;
        var parts = new List<string>
        {
            canvas.Background.Style switch
            {
                StudioBackgroundStyle.Solid => "Solid background",
                StudioBackgroundStyle.Gradient => "Gradient background",
                StudioBackgroundStyle.Image => "Image background",
                _ => "No background",
            },
        };
        if (canvas.Aspect != StudioCanvasAspect.Auto) parts.Add(StudioEditorModel.GetAspectName(canvas.Aspect));
        parts.Add($"{StudioEditorModel.GetShapeName(style.Camera.Shape)} camera");
        if (Pointer(style.Pointer) is { } pointer) parts.Add(pointer);
        return string.Join(" · ", parts);
    }

    // Named only when it is not the built-in pointer: "150% pointer", "Bouncing pointer" or "150% bouncing pointer".
    private static string? Pointer(StudioStylePointer pointer)
    {
        var resized = pointer.Size != StudioStyleDefaults.Cursor.Size;
        if (!resized && !pointer.ClickBounce) return null;
        var size = resized ? StudioPointerSizeScale.Format(pointer.Size) + " " : string.Empty;
        return pointer.ClickBounce ? (resized ? size + "bouncing pointer" : "Bouncing pointer") : size + "pointer";
    }
}
