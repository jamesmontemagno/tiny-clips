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
        return string.Join(" · ", parts);
    }
}
