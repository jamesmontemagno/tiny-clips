using System.Collections.Immutable;
using System.Numerics;
using TinyClips.Core.Capture;
#if WINDOWS
using Windows.Foundation;
#endif

namespace TinyClips.Core.Editing;

public enum ReplacementPlacement { FitAndCenter, KeepPixels }
public enum MarkOverflow { None, Partial, Outside }

/// <summary>A proposal in applied-frame pixels, not a mutation of the edit. A disjoint crop
/// can be previewed against the whole image, but cannot be applied.</summary>
public sealed record ScreenshotReplacement(int Width, int Height, PixelRect? Crop,
    bool IsCropClipped, bool IsCropEmpty, ImmutableArray<AnnotationSnapshot> Marks)
{
    public PixelRect Frame => ScreenshotCropFrame.Resolve(Crop, Width, Height);

    public static ScreenshotReplacement Map(int oldWidth, int oldHeight, PixelRect? oldCrop,
        IEnumerable<AnnotationSnapshot> marks, int width, int height, ReplacementPlacement placement)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(oldWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(oldHeight);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var fit = placement == ReplacementPlacement.FitAndCenter;
        var scale = fit ? Math.Min((double)width / oldWidth, (double)height / oldHeight) : 1;
        var x = fit ? (width - oldWidth * scale) / 2 : 0;
        var y = fit ? (height - oldHeight * scale) / 2 : 0;
        PixelRect? crop = null;
        bool clipped = false, empty = false;
        if (oldCrop is { } old)
        {
            // Marks arrive relative to the applied crop, not the original screenshot. Round
            // the two edges independently, retaining subpixel offsets for the marks themselves.
            x += old.X * scale;
            y += old.Y * scale;
            static int Edge(double n) => (int)Math.Round(n, MidpointRounding.AwayFromZero);
            var left = Edge(x);
            var top = Edge(y);
            var right = Edge(x + old.Width * scale);
            var bottom = Edge(y + old.Height * scale);
            clipped = left < 0 || top < 0 || right > width || bottom > height;
            empty = Math.Min(width, right) <= Math.Max(0, left) || Math.Min(height, bottom) <= Math.Max(0, top);
            if (!empty)
            {
                crop = ScreenshotCropFrame.Normalize(new PixelRect(left, top, right - left, bottom - top), width, height);
                x -= crop?.X ?? 0;
                y -= crop?.Y ?? 0;
            }
        }
        return new(width, height, crop, clipped, empty, [.. marks.Select(mark => Transform(mark, scale, x, y))]);
    }

    private static AnnotationSnapshot Transform(AnnotationSnapshot mark, double scale, double x, double y)
    {
        if (scale == 1 && x == 0 && y == 0) return mark;
        var b = mark.Bounds;
        var moved = mark with
        {
            Bounds = new Rect(b.X * scale + x, b.Y * scale + y, b.Width * scale, b.Height * scale),
            Points = mark.Points.IsDefaultOrEmpty ? mark.Points : [.. mark.Points.Select(p =>
                new Vector2((float)(p.X * scale + x), (float)(p.Y * scale + y)))],
        };
        if (scale == 1) return moved;
        if (mark.Tool == EditTool.Image)
        {
            var appearance = mark.ImageAppearance;
            var shadow = appearance.DropShadow;
            return moved with
            {
                ImageAppearance = appearance with
                {
                    CornerRadius = Math.Min(100, appearance.CornerRadius * scale),
                    DropShadow = shadow with
                    {
                        Blur = Math.Min(100, shadow.Blur * scale),
                        OffsetX = Math.Clamp(shadow.OffsetX * scale, -100, 100),
                        OffsetY = Math.Clamp(shadow.OffsetY * scale, -100, 100),
                    },
                },
            };
        }
        var box = mark.TextBoxStyle;
        var ink = mark.CalloutInk;
        return moved with
        {
            Thickness = mark.Thickness * scale,
            OutlineWidth = mark.OutlineWidth * scale,
            CornerRadius = mark.CornerRadius * scale,
            SizeScale = mark.SizeScale * scale,
            FontSize = mark.FontSize * scale,
            TextBoxStyle = box with { BorderWidth = box.BorderWidth * scale, Padding = box.Padding * scale, CornerRadius = box.CornerRadius * scale },
            PointerWidth = mark.PointerWidth * scale,
            CalloutMinimumHeight = mark.CalloutMinimumHeight * scale,
            CalloutInk = new(ink.Left * scale, ink.Right * scale, ink.Top * scale),
            Pointer = mark.Pointer is not { } pointer ? null : pointer with
            {
                StrokeWidth = pointer.StrokeWidth * scale,
                Shadow = pointer.Shadow with
                {
                    Blur = pointer.Shadow.Blur * scale,
                    OffsetX = pointer.Shadow.OffsetX * scale,
                    OffsetY = pointer.Shadow.OffsetY * scale,
                },
            },
        };
    }

    public static MarkOverflow Overflow(AnnotationSnapshot mark, PixelRect frame)
    {
        var b = ScreenshotCropFrame.VisualBounds(mark);
        if (b.Right <= 0 || b.Bottom <= 0 || b.Left >= frame.Width || b.Top >= frame.Height)
            return MarkOverflow.Outside;
        // Path coordinates are floats. Don't flag their rounding noise at the exact edge.
        const double tolerance = 0.001;
        return b.Left < -tolerance || b.Top < -tolerance || b.Right > frame.Width + tolerance || b.Bottom > frame.Height + tolerance
            ? MarkOverflow.Partial : MarkOverflow.None;
    }

    public ScreenshotReplacement BringIntoFrame(int index) => this with
    {
        Marks = Marks.SetItem(index, BringIntoFrame(Marks[index], Frame)),
    };

    public static AnnotationSnapshot BringIntoFrame(AnnotationSnapshot mark, PixelRect frame)
    {
        var b = ScreenshotCropFrame.VisualBounds(mark);
        if (b.Width > frame.Width || b.Height > frame.Height)
            return Transform(mark, 1, frame.Width / 2d - b.Center.X, frame.Height / 2d - b.Center.Y);
        return Transform(mark, 1, Math.Clamp(b.Left, 0, frame.Width - b.Width) - b.Left,
            Math.Clamp(b.Top, 0, frame.Height - b.Height) - b.Top);
    }
}

/// <summary>Approval is never an undoable property. Once invalidated, returning to a previously
/// approved set of masks does not restore approval. Ordinary marks (including callouts) are irrelevant.</summary>
public sealed class ScreenshotPrivacyReview
{
    private readonly record struct PrivacyMark(EditTool Tool, Rect Bounds, RedactionLevel Level,
        RedactionStyle Style, MagnifyLens Lens, ScreenshotBackgroundPixels? Image, double Rotation, double Radius, double Opacity);
    private PrivacyMark[]? _approved;
    private PixelRect? _approvedCrop;
    public bool HasReplacement { get; private set; }
    public bool IsRequired => HasReplacement && _approved is null;

    public void SourceChanged()
    {
        HasReplacement = true;
        _approved = null;
    }

    private static IEnumerable<PrivacyMark> PrivacyMarks(IEnumerable<AnnotationSnapshot> marks) =>
        marks.Where(a => a.Tool is EditTool.Redact or EditTool.Magnify or EditTool.Image)
            .Select(a => new PrivacyMark(a.Tool, a.Bounds, a.Redaction, a.RedactStyle, a.Lens,
                a.ImagePixels, a.Rotation, a.ImageAppearance.CornerRadius, a.ImageAppearance.Opacity));

    public void Observe(PixelRect? crop, IEnumerable<AnnotationSnapshot> marks)
    {
        if (_approved is not null && (_approvedCrop != crop || !_approved.SequenceEqual(PrivacyMarks(marks))))
            _approved = null;
    }

    public void Confirm(PixelRect? crop, IEnumerable<AnnotationSnapshot> marks)
    {
        _approvedCrop = crop;
        _approved = [.. PrivacyMarks(marks)];
    }
}
