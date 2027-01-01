using System.Globalization;
#if WINDOWS
using Windows.Foundation;
using Windows.UI;
#endif

namespace TinyClips.Core.Editing;

public enum SpotlightShape
{
    Rectangle,
    Ellipse,
}

/// <summary>
/// A spotlight keeps its opening (the annotation bounds, in image pixels) clear and tints everything
/// outside it: the whole output canvas with <see cref="IncludeBackground"/>, otherwise only the
/// screenshot's visible image area. It is a presentation effect, not a redaction.
/// </summary>
public readonly record struct SpotlightStyle(SpotlightShape Shape, Color Color, double Opacity, bool IncludeBackground)
{
    public const double DefaultOpacity = 0.6;
    public static readonly Color DefaultColor = Color.FromArgb(255, 0, 0, 0);
    public static SpotlightStyle Default => new(SpotlightShape.Rectangle, DefaultColor, DefaultOpacity, true);

    /// <summary>An opaque tint and an opacity in 0..1; a non-finite opacity reads as the default.</summary>
    public SpotlightStyle Sanitized() => this with
    {
        Shape = Enum.IsDefined(Shape) ? Shape : SpotlightShape.Rectangle,
        Color = Color.FromArgb(255, Color.R, Color.G, Color.B),
        Opacity = double.IsFinite(Opacity) ? Math.Clamp(Opacity, 0, 1) : DefaultOpacity,
    };

    public static bool TryParseShape(string? value, out SpotlightShape shape)
    {
        shape = value == "ellipse" ? SpotlightShape.Ellipse : SpotlightShape.Rectangle;
        return value is "rectangle" or "ellipse";
    }

    public static string ShapeId(SpotlightShape shape) => shape == SpotlightShape.Ellipse ? "ellipse" : "rectangle";

    /// <summary>Parses <c>#RRGGBB</c> in either case.</summary>
    public static bool TryParseColor(string? value, out Color color)
    {
        color = DefaultColor;
        if (value is not { Length: 7 } || value[0] != '#'
            || !uint.TryParse(value.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var raw))
        {
            return false;
        }
        color = Color.FromArgb(255, (byte)(raw >> 16), (byte)(raw >> 8), (byte)raw);
        return true;
    }

    public static string FormatColor(Color color) =>
        string.Create(CultureInfo.InvariantCulture, $"#{color.R:X2}{color.G:X2}{color.B:X2}");
}

/// <summary>Pure spotlight coverage and blending, shared by preview, export and tests.</summary>
public static class SpotlightGeometry
{
    /// <summary>The opening in output pixels for an image drawn at <paramref name="imageRect"/>.</summary>
    public static Rect OpeningInOutput(Rect openingImagePixels, Rect imageRect, double scale)
    {
        var opening = ScreenshotAnnotationHitTest.NormalizeBounds(openingImagePixels);
        return new Rect(
            imageRect.X + opening.X * scale,
            imageRect.Y + opening.Y * scale,
            Math.Max(0, opening.Width * scale),
            Math.Max(0, opening.Height * scale));
    }

    /// <summary>Whether the tint covers <paramref name="point"/>, in output pixels.</summary>
    public static bool IsDimmed(Point point, Size canvas, Rect imageRect, Rect openingPixels, SpotlightShape shape,
        bool includeBackground, double imageCornerRadius = 0)
    {
        if (point.X < 0 || point.Y < 0 || point.X >= canvas.Width || point.Y >= canvas.Height) return false;
        if (!includeBackground && !InRoundedRect(point, imageRect, imageCornerRadius)) return false;
        return !InOpening(point, openingPixels, shape);
    }

    public static bool InOpening(Point point, Rect opening, SpotlightShape shape)
    {
        if (opening.Width <= 0 || opening.Height <= 0) return false;
        if (shape == SpotlightShape.Ellipse)
        {
            var rx = opening.Width / 2;
            var ry = opening.Height / 2;
            var dx = (point.X - (opening.X + rx)) / rx;
            var dy = (point.Y - (opening.Y + ry)) / ry;
            return dx * dx + dy * dy <= 1;
        }
        return point.X >= opening.X && point.X < opening.X + opening.Width
            && point.Y >= opening.Y && point.Y < opening.Y + opening.Height;
    }

    private static bool InRoundedRect(Point point, Rect rect, double radius)
    {
        if (point.X < rect.X || point.Y < rect.Y || point.X >= rect.X + rect.Width || point.Y >= rect.Y + rect.Height)
        {
            return false;
        }
        var r = Math.Clamp(radius, 0, Math.Min(rect.Width, rect.Height) / 2);
        if (r <= 0) return true;
        var cx = Math.Clamp(point.X, rect.X + r, rect.X + rect.Width - r);
        var cy = Math.Clamp(point.Y, rect.Y + r, rect.Y + rect.Height - r);
        var dx = point.X - cx;
        var dy = point.Y - cy;
        return dx * dx + dy * dy <= r * r;
    }

    /// <summary>Source-over of the tint at <paramref name="opacity"/>, rounding half up per 8-bit channel.</summary>
    public static Color Blend(Color source, Color tint, double opacity)
    {
        var a = double.IsFinite(opacity) ? Math.Clamp(opacity, 0, 1) : SpotlightStyle.DefaultOpacity;
        static byte Mix(byte s, byte t, double a) => (byte)Math.Clamp(Math.Floor(s * (1 - a) + t * a + 0.5), 0, 255);
        return Color.FromArgb(source.A, Mix(source.R, tint.R, a), Mix(source.G, tint.G, a), Mix(source.B, tint.B, a));
    }

    /// <summary>Spotlights draw first, below every other annotation; the rest keep their order.</summary>
    public static IEnumerable<T> InDrawOrder<T>(IEnumerable<T> annotations, Func<T, EditTool> tool)
    {
        var items = annotations as IReadOnlyCollection<T> ?? annotations.ToArray();
        return items.Where(a => tool(a) == EditTool.Spotlight).Concat(items.Where(a => tool(a) != EditTool.Spotlight));
    }

    /// <summary>
    /// Whether a spotlight draws at all: its opening must keep some area inside the
    /// <paramref name="imageWidth"/> × <paramref name="imageHeight"/> image (or applied crop).
    /// An empty opening, or one a crop removed, tints nothing.
    /// </summary>
    public static bool IsVisible(Rect bounds, double imageWidth, double imageHeight)
    {
        var visible = ClampToImage(bounds, imageWidth, imageHeight);
        return visible.Width > 0 && visible.Height > 0;
    }

    /// <summary>
    /// A premultiplied BGRA layer of <paramref name="tint"/> that keeps each source pixel's alpha, so a
    /// tint that leaves the background alone never paints over a transparent screenshot pixel. Null
    /// when every source pixel is opaque and a plain fill is equivalent.
    /// </summary>
    public static byte[]? AlphaMaskedTint(ReadOnlySpan<byte> premultipliedBgra, Color tint)
    {
        var opaque = true;
        for (var i = 3; i < premultipliedBgra.Length; i += 4)
        {
            if (premultipliedBgra[i] != 255)
            {
                opaque = false;
                break;
            }
        }
        if (opaque) return null;

        var layer = new byte[premultipliedBgra.Length - premultipliedBgra.Length % 4];
        for (var i = 0; i + 3 < layer.Length; i += 4)
        {
            var a = premultipliedBgra[i + 3];
            layer[i] = (byte)((tint.B * a + 127) / 255);
            layer[i + 1] = (byte)((tint.G * a + 127) / 255);
            layer[i + 2] = (byte)((tint.R * a + 127) / 255);
            layer[i + 3] = a;
        }
        return layer;
    }

    /// <summary>Clamps an opening to the image; empty when it lies entirely outside.</summary>
    public static Rect ClampToImage(Rect bounds, double imageWidth, double imageHeight)
    {
        var b = ScreenshotAnnotationHitTest.NormalizeBounds(bounds);
        var left = Math.Clamp(b.X, 0, Math.Max(0, imageWidth));
        var top = Math.Clamp(b.Y, 0, Math.Max(0, imageHeight));
        var right = Math.Clamp(b.X + b.Width, 0, Math.Max(0, imageWidth));
        var bottom = Math.Clamp(b.Y + b.Height, 0, Math.Max(0, imageHeight));
        return new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }
}
