using TinyClips.Core.Studio.Rendering;

namespace TinyClips.Core.Studio;

/// <summary>An annotation of the sample, as the video draws it. <see cref="Box"/> is set for a callout and a text box.</summary>
public sealed record StudioStyleSampleMark(StudioResolvedAnnotation Resolved, StudioAnnotationBox? Box);

/// <summary>A caption of the sample: its look on the sample's canvas and where its text starts.</summary>
public sealed record StudioStyleSampleCaption(StudioCaptionStyle Style, string Text, StudioCaptionPosition Position);

/// <summary>Everything the sample of a style draws, in the pixels of its canvas.</summary>
/// <param name="Background">The background of the draft. None is black.</param>
/// <param name="Screen">The screen card, or null if the layout has none.</param>
/// <param name="Camera">The camera bubble, or null if the layout has none. It is a placeholder.</param>
public sealed record StudioStyleSampleGeometry(
    double CanvasWidth,
    double CanvasHeight,
    StudioStyleBackground Background,
    StudioResolvedScreen? Screen,
    StudioResolvedCamera? Camera,
    string CameraBorderColor,
    StudioStyleSampleMark? Arrow,
    StudioStyleSampleMark? Callout,
    StudioStyleSampleMark? Text,
    StudioStyleSampleMark? Shape,
    StudioStyleSampleMark? Line,
    StudioStyleSampleMark? Pointer,
    IReadOnlyList<StudioClickPrimitive> ClickPrimitives,
    string ClickColor,
    double ClickOpacity,
    StudioStyleSampleCaption Caption);

/// <summary>
/// Works out where the sample of a Studio style puts everything. The canvas, screen card and camera
/// come from <see cref="StudioLayoutResolver"/> on an in-memory project with the style's values, the
/// marks from <see cref="StudioAnnotationGeometry"/>, so a sample cannot disagree with the video.
/// </summary>
public static class StudioStyleSampleLayout
{
    public const int SampleScreenWidth = 1920;
    public const int SampleScreenHeight = 1080;
    public const string CaptionText = "This is how captions look";
    public const string CalloutText = "Callout";
    public const string TextBoxText = "Text";

    private const double Duration = 10;
    private const double Time = 5;
    private const double ClickTime = 5;

    /// <summary>The sample of <paramref name="style"/>. <paramref name="measureBox"/> places a callout or text box; null uses DirectWrite.</summary>
    public static StudioStyleSampleGeometry Compute(
        StudioStyle style,
        Func<StudioResolvedAnnotation, double, double, StudioAnnotationBox>? measureBox = null)
    {
        ArgumentNullException.ThrowIfNull(style);
        measureBox ??= (resolved, width, height) => StudioAnnotationTextMeasure.LayoutBox(resolved, width, height);

        var project = StudioStyleApplier.Apply(Project(), style, StudioStyleSections.All).Project;
        var size = StudioCanvasMath.NaturalSize(project);
        double width = size.Width, height = size.Height;
        var frame = StudioLayoutResolver.Resolve(project, Time, width, height);

        StudioStyleSampleMark? Mark(string kind, double x, double y, double markWidth = 0.2, double markHeight = 0.15, bool box = false, StudioAnnotationAttach attach = StudioAnnotationAttach.Screen)
        {
            var annotation = new StudioAnnotation
            {
                Id = kind,
                Kind = kind,
                Attach = frame.Screen is null ? StudioAnnotationAttach.Frame : attach,
                Start = 0,
                End = Duration,
                X = x,
                Y = y,
                Width = markWidth,
                Height = markHeight,
                Text = box ? (kind == StudioAnnotationKinds.Callout ? CalloutText : TextBoxText) : string.Empty,
                Shadow = kind == StudioAnnotationKinds.Pointer,
                Style = kind switch
                {
                    StudioAnnotationKinds.Callout => StudioAnnotationStyle.Dark,
                    StudioAnnotationKinds.Text => StudioAnnotationStyle.White,
                    _ => StudioAnnotationStyle.Red,
                },
            };
            annotation = project.Canvas.MarkDefaults?.ApplyTo(annotation) ?? annotation;
            if (!StudioAnnotationGeometry.TryResolve(annotation, 0, frame, Time, width, height, out var resolved))
            {
                return null;
            }

            return new StudioStyleSampleMark(resolved, box ? measureBox(resolved, width, height) : null);
        }

        var clicks = ClickEffect(project, frame.Screen);
        var overlay = project.Overlays.Captions;
        return new StudioStyleSampleGeometry(
            width,
            height,
            style.Canvas.Background,
            frame.Screen,
            frame.Camera,
            style.Camera.BorderColor,
            Mark(StudioAnnotationKinds.Arrow, 0.62, 0.38),
            Mark(StudioAnnotationKinds.Callout, 0.3, 0.72, box: true),
            Mark(StudioAnnotationKinds.Text, 0.5, 0.12, box: true, attach: StudioAnnotationAttach.Frame),
            Mark(StudioAnnotationKinds.Rectangle, 0.72, 0.62, 0.2, 0.18),
            Mark(StudioAnnotationKinds.Line, 0.2, 0.3),
            Mark(StudioAnnotationKinds.Pointer, 0.82, 0.24),
            clicks,
            style.Clicks.Color,
            style.Clicks.Opacity,
            new StudioStyleSampleCaption(StudioCaptionStyle.For(overlay, width, height), CaptionText, overlay.Position));
    }

    private static StudioProject Project() => new()
    {
        Sources = new StudioSources
        {
            Screen = new StudioScreenSource { Width = SampleScreenWidth, Height = SampleScreenHeight, Duration = Duration },
            Camera = new StudioCameraSource { Width = 1280, Height = 720, Duration = Duration },
        },
    };

    // Section 6.7 of the project format: the click effect of the style, at the progress that shows it best, at the middle of the screen's picture.
    private static IReadOnlyList<StudioClickPrimitive> ClickEffect(StudioProject project, StudioResolvedScreen? screen)
    {
        if (screen is not { } shown || shown.Source.Width <= 0)
        {
            return [];
        }

        var overlay = project.Overlays.Clicks;
        var k = shown.Rect.Width / (shown.Source.Width * SampleScreenWidth);
        var primitives = new List<StudioClickPrimitive>();
        StudioClickEffects.Append(
            primitives,
            overlay.Style,
            shown.Rect.X + (shown.Rect.Width * 0.46),
            shown.Rect.Y + (shown.Rect.Height * 0.52),
            overlay.Size * k,
            overlay.StrokeWidth * k,
            overlay.Opacity,
            StudioClickEffects.GetPreviewProgress(overlay.Style),
            ClickTime);
        return primitives;
    }
}
