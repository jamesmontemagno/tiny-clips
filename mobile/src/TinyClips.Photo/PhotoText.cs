using System.Globalization;
using System.Text;
using SkiaSharp.HarfBuzz;

namespace TinyClips.Photo;

public static class PhotoText
{
    // WebAssembly has no access to the user's installed fonts.
    public static SKTypeface? PackagedFace { get; set; }

    public static AnnotationSnapshot Place(AnnotationSnapshot mark, PointD center, PixelRect visible)
    {
        if (mark.Tool == EditTool.Text)
        {
            var b = MeasurePlain(mark).Bounds;
            return mark with { Bounds = PhotoTools.Centered(center, b.Width, b.Height) };
        }
        var mutable = PhotoTools.Mutable(mark);
        if (!CalloutLayout.TryPlace(mutable, new(center.X - visible.X, center.Y - visible.Y),
            visible.Width, visible.Height, Measure, NaturalWidth(mutable))) throw new TextFitException();
        return ScreenshotCropFrame.Translate(mutable.CaptureSnapshot(), visible.X, visible.Y);
    }

    public static AnnotationSnapshot Edit(AnnotationSnapshot before, AnnotationSnapshot after, PhotoScene scene)
    {
        var v = scene.Visible;
        var local = ScreenshotCropFrame.Translate(after, -v.X, -v.Y);
        var mark = PhotoTools.Mutable(local);
        // Reflow around the user's edited body and tip, in the visible frame used by new placement.
        var anchor = before with { Bounds = local.Bounds, Points = local.Points, Rotation = local.Rotation };
        RectD? area = scene.Expands ? new(-v.Width, -v.Height, v.Width * 3, v.Height * 3) : null;
        if (!CalloutLayout.TryFinishEdit(mark, anchor, mark.TextShape, v.Width, v.Height,
            Measure, label => label.Bounds = MeasurePlain(label.CaptureSnapshot()).Bounds, NaturalWidth, area))
            throw new TextFitException();
        return ScreenshotCropFrame.Translate(mark.CaptureSnapshot(), v.X, v.Y);
    }

    public static AnnotationSnapshot MeasurePlain(AnnotationSnapshot mark)
    {
        using var text = new Typesetter(mark);
        var lines = text.Lines(double.PositiveInfinity);
        double width = Math.Max(1, Math.Ceiling(lines.Max(l => l.Width)));
        return mark with { Bounds = mark.Bounds with { Width = width, Height = Math.Ceiling(lines.Count * text.LineHeight) } };
    }

    private static double NaturalWidth(ScreenshotAnnotation mark) => MeasurePlain(mark.CaptureSnapshot()).Bounds.Width;

    private static CalloutMeasurement? Measure(ScreenshotAnnotation mark, double width)
    {
        var textWidth = CalloutGeometry.TextArea(new(0, 0, width, width), mark.CalloutShape, mark.TextBoxStyle).Width;
        if (textWidth < 1) return null;
        using var text = new Typesetter(mark.CaptureSnapshot());
        var lines = text.Lines(textWidth);
        var widest = lines.Max(l => l.Width);
        if (widest > textWidth + .01) return null;
        return new(Math.Max(mark.CalloutMinimumHeight, Math.Ceiling(CalloutGeometry.BodyExtent(
            text.LineHeight * lines.Count, mark.CalloutShape, mark.TextBoxStyle))), default,
            lines.Count > mark.Text.Split('\n').Length, widest, lines.Count);
    }

    internal static AnnotationSnapshot FitCallout(AnnotationSnapshot mark)
    {
        var measure = Measure(PhotoTools.Mutable(mark), mark.Bounds.Width) ?? throw new TextFitException();
        return mark with { Bounds = mark.Bounds with { Height = measure.Height }, UsesCalloutSoftWrap = measure.UsesSoftWrap };
    }

    internal static void Draw(SKCanvas canvas, AnnotationSnapshot mark, RectD area, bool fit = false)
    {
        using var text = new Typesetter(mark);
        var lines = text.Lines(mark.Tool == EditTool.Callout ? area.Width : double.PositiveInfinity);
        var width = lines.Max(l => l.Width);
        var height = text.LineHeight * lines.Count;
        float scale = fit ? (float)Math.Min(area.Width / Math.Max(1, width), area.Height / height) : 1;
        using var restore = new SKAutoCanvasRestore(canvas);
        canvas.Translate((float)area.Center.X, (float)area.Center.Y);
        canvas.Scale(scale);
        var y = -height / 2 + text.Baseline;
        using var paint = new SKPaint { Color = mark.Color.Skia(), IsAntialias = true, StrokeWidth = (float)(mark.FontSize / 18) };
        foreach (var line in lines)
        {
            var x = mark.Tool == EditTool.Text ? (float)(-area.Width / 2) : -line.Width / 2;
            if (mark.Underline) canvas.DrawLine(x, y + paint.StrokeWidth, x + line.Width, y + paint.StrokeWidth, paint);
            if (mark.Strikethrough) canvas.DrawLine(x, y - text.LineHeight / 4, x + line.Width, y - text.LineHeight / 4, paint);
            foreach (var run in line.Runs)
            {
                canvas.DrawShapedText(run.Font.Shaper, run.Text, x, y, SKTextAlign.Left, run.Font.Font, paint);
                x += run.Width;
            }
            y += text.LineHeight;
        }
    }

    private sealed class Face(SKTypeface face, float size) : IDisposable
    {
        public SKFont Font { get; } = new(face, size) { Subpixel = true, LinearMetrics = true };
        public SKShaper Shaper { get; } = new(face);
        public void Dispose()
        {
            Shaper.Dispose();
            Font.Dispose();
            if (face != PackagedFace) face.Dispose();
        }
    }

    private sealed record Run(Face Font, string Text, float Width);
    private sealed record Line(List<Run> Runs, float Width);

    private sealed class Typesetter : IDisposable
    {
        private readonly AnnotationSnapshot mark;
        private readonly List<Face> fonts = [];
        public float LineHeight { get; }
        public float Baseline { get; }

        public Typesetter(AnnotationSnapshot mark)
        {
            this.mark = mark;
            var style = mark.Bold ? mark.Italic ? SKFontStyle.BoldItalic : SKFontStyle.Bold : mark.Italic ? SKFontStyle.Italic : SKFontStyle.Normal;
            var family = mark.FontFamily;
            if (OperatingSystem.IsIOS() || OperatingSystem.IsMacOS())
                family = family switch { "sans-serif" => "Helvetica Neue", "serif" => "Georgia", "monospace" => "Menlo", _ => family };
            var face = PackagedFace ?? SKTypeface.FromFamilyName(family, style) ?? SKTypeface.Default;
            var font = new Face(face, (float)mark.FontSize);
            if (PackagedFace is not null)
            {
                font.Font.Embolden = mark.Bold;
                font.Font.SkewX = mark.Italic ? -.22f : 0;
            }
            fonts.Add(font);
            var metrics = font.Font.Metrics;
            LineHeight = Math.Max((float)mark.FontSize * 1.22f, metrics.Descent - metrics.Ascent);
            Baseline = (LineHeight - metrics.Ascent - metrics.Descent) / 2;
        }

        private Face Resolve(Rune scalar)
        {
            foreach (var face in fonts)
                if (face.Font.GetGlyph(scalar.Value) != 0) return face;
            if (SKFontManager.Default.MatchCharacter(scalar.Value) is not { } fallback) return fonts[0];
            var next = new Face(fallback, (float)mark.FontSize);
            fonts.Add(next);
            return next;
        }

        private Line Shape(string s)
        {
            List<Run> runs = [];
            int start = 0;
            Face? last = null;
            void Flush(int end)
            {
                if (last is null) return;
                var text = s[start..end];
                runs.Add(new(last, text, last.Shaper.Shape(text, last.Font).Width));
            }
            foreach (var i in StringInfo.ParseCombiningCharacters(s))
            {
                var face = Resolve(Rune.GetRuneAt(s, i));
                if (last == face) continue;
                Flush(i);
                last = face;
                start = i;
            }
            Flush(s.Length);
            return new(runs, runs.Sum(r => r.Width));
        }

        public List<Line> Lines(double width)
        {
            List<Line> result = [];
            foreach (var paragraph in mark.Text.ReplaceLineEndings("\n").Split('\n'))
            {
                var line = Shape(paragraph);
                if (line.Width <= width || paragraph.Length == 0) { result.Add(line); continue; }
                int[] edges = [.. StringInfo.ParseCombiningCharacters(paragraph), paragraph.Length];
                for (var start = 0; start < edges.Length - 1;)
                {
                    int end = start + 1, limit = edges.Length;
                    while (end + 1 < limit)
                    {
                        var i = (limit + end) / 2;
                        if (Shape(paragraph[edges[start]..edges[i]]).Width <= width) end = i;
                        else limit = i;
                    }
                    if (end < edges.Length - 1)
                        for (var i = end; i > start; i--)
                            if (char.IsWhiteSpace(paragraph[edges[i]])) { end = i; break; }
                    result.Add(Shape(paragraph[edges[start]..edges[end]].TrimEnd()));
                    start = end;
                    while (start < edges.Length - 1 && char.IsWhiteSpace(paragraph[edges[start]])) start++;
                }
            }
            return result;
        }

        public void Dispose() { foreach (var font in fonts) font.Dispose(); }
    }
}

public sealed class TextFitException() : Exception("The text does not fit.");
