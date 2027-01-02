using System.Runtime.InteropServices;

namespace TinyClips.Photo;

public sealed record PhotoOutput(SKEncodedImageFormat Format = SKEncodedImageFormat.Png, int Percent = 100, int Quality = 95,
    InkColor? Matte = null)
{
    public string Extension => Format switch
    {
        SKEncodedImageFormat.Png => "png", SKEncodedImageFormat.Jpeg => "jpeg", SKEncodedImageFormat.Webp => "webp",
        _ => throw new ArgumentOutOfRangeException(nameof(Format)),
    };
}

/// <summary>One renderer per canvas or output job. Cached pixels belong to exactly one protected source.</summary>
public sealed class PhotoRenderer : IDisposable
{
    private const int ThumbnailEdge = 420;
    private static readonly SKSamplingOptions Linear = new(SKFilterMode.Linear);
    private PhotoAsset? source;
    private PixelRect visible;
    private AnnotationSnapshot[] masks = [];
    private SKBitmap? protectedPixels;
    private readonly Dictionary<Guid, (AnnotationSnapshot Mark, SKBitmap Pixels)> lenses = [];

    public static byte[] Encode(PhotoScene scene, PhotoOutput options, CancellationToken token = default)
    {
        if (options.Format == SKEncodedImageFormat.Jpeg && options.Matte is not { A: 255 })
            throw new ArgumentException("JPEG needs an opaque matte.", nameof(options));
        var layout = scene.Layout();
        var size = ScreenshotExportSize.Create(layout.FrameSize, options.Percent);
        using var renderer = new PhotoRenderer();
        return renderer.Render(scene, layout, size.Width, size.Height, options, token);
    }

    public static byte[] Thumbnail(PhotoScene scene, int edge = ThumbnailEdge, CancellationToken token = default)
    {
        using var renderer = new PhotoRenderer();
        return renderer.RenderThumbnail(scene, edge, token);
    }

    public byte[] RenderThumbnail(PhotoScene scene, int edge = ThumbnailEdge, CancellationToken token = default)
    {
        var layout = scene.Layout();
        var size = layout.FrameSize;
        var scale = Math.Min(1, edge / Math.Max(size.Width, size.Height));
        return Render(scene, layout, Math.Max(1, (int)Math.Round(size.Width * scale)),
            Math.Max(1, (int)Math.Round(size.Height * scale)), new(), token);
    }

    private byte[] Render(PhotoScene scene, ExportFrameLayout layout, int width, int height,
        PhotoOutput options, CancellationToken token)
    {
        PhotoAsset.CheckSize(width, height);
        token.ThrowIfCancellationRequested();
        using var surface = SKSurface.Create(new SKImageInfo(width, height)) ?? throw new PhotoLimitException();
        var scale = (float)(width / layout.FrameSize.Width);
        surface.Canvas.Clear(options.Matte?.Skia() ?? SKColors.Transparent);
        surface.Canvas.Scale(scale, (float)(height / layout.FrameSize.Height));
        Draw(surface.Canvas, scene, layout, scale, token: token);
        token.ThrowIfCancellationRequested();
        using var image = surface.Snapshot();
        using var data = image.Encode(options.Format, options.Quality) ?? throw new InvalidDataException("Encoding failed.");
        return data.ToArray();
    }

    public void Draw(SKCanvas canvas, PhotoScene scene, ExportFrameLayout layout, double scale,
        bool interactive = false, CancellationToken token = default)
    {
        var pixels = PrepareSource(scene, token);
        var style = scene.Style.Canvas;
        var frame = SKRect.Create((float)layout.FrameSize.Width, (float)layout.FrameSize.Height);
        var image = layout.ImageBounds.Skia();
        using var restore = new SKAutoCanvasRestore(canvas);
        canvas.ClipRect(frame);
        DrawBackdrop(canvas, scene, layout.FrameSize, frame);
        using var clip = new SKRoundRect(image, (float)style.Corners);
        if (style.Shadow > 0)
        {
            using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, (float)style.Shadow);
            using var paint = new SKPaint { IsAntialias = true, Color = new SKColor(0, 0, 0, 105), MaskFilter = blur };
            canvas.DrawRoundRect(clip, paint);
        }
        var light = scene.Layers.FirstOrDefault(l => l.Mark.Tool == EditTool.Spotlight)?.Mark;
        // SrcATop must see the source alpha, not the backdrop, shadow or JPEG matte.
        var isolate = light is { Spotlight.IncludeBackground: false };
        if (isolate) canvas.SaveLayer(image, null);
        using (new SKAutoCanvasRestore(canvas))
        {
            canvas.ClipRoundRect(clip, antialias: style.Corners > 0);
            canvas.DrawBitmap(pixels, image, Linear);
        }
        if (light != null) DrawSpotlight(canvas, light, frame, image);
        if (isolate) canvas.Restore();

        if (!scene.Expands) canvas.ClipRoundRect(clip, antialias: style.Corners > 0);
        canvas.Translate(image.Left - visible.X, image.Top - visible.Y);
        foreach (var layer in scene.Layers.Where(l => l.Mark.Tool == EditTool.Magnify))
        {
            token.ThrowIfCancellationRequested();
            if (!canvas.QuickReject(MagnifyLens.VisualBounds(layer.Mark.Bounds).Skia()))
                DrawLens(canvas, pixels, layer, scale, interactive, token);
        }
        foreach (var layer in scene.Layers)
        {
            token.ThrowIfCancellationRequested();
            if (layer.Mark.Tool is not (EditTool.Spotlight or EditTool.Magnify or EditTool.Redact))
                MarkRenderer.Draw(canvas, layer);
        }
        // Solid masks also win over inserted images, lenses and text, regardless of z-order.
        canvas.ClipRect(scene.Image.Skia());
        DrawSolids(canvas, masks);
    }

    private static void DrawBackdrop(SKCanvas canvas, PhotoScene scene, SizeD size, SKRect frame)
    {
        var style = scene.Style.Canvas;
        if (scene.Backdrop is { } backdrop)
        {
            using var bitmap = backdrop.Bitmap();
            var bounds = ScreenshotBackgroundLayout.Create(backdrop.Width, backdrop.Height, size, style.Frame.Placement);
            canvas.DrawBitmap(bitmap, bounds.Skia(), Linear);
        }
        else if (style.Primary is { } primary)
        {
            using var shader = style.Secondary is { } end ? MarkRenderer.Gradient(new(primary, end, style.Direction), frame) : null;
            using var paint = new SKPaint { Color = shader is null ? primary.Skia() : SKColors.White, Shader = shader };
            canvas.DrawRect(frame, paint);
        }
    }

    private void DrawSpotlight(SKCanvas canvas, AnnotationSnapshot m, SKRect frame, SKRect image)
    {
        var bounds = ScreenshotCropFrame.Translate(m.Bounds, -visible.X, -visible.Y);
        if (!SpotlightGeometry.IsVisible(bounds, visible.Width, visible.Height)) return;
        using var restore = new SKAutoCanvasRestore(canvas);
        var style = m.Spotlight.Sanitized();
        var opening = bounds.Skia();
        opening.Offset(image.Left, image.Top);
        using var builder = new SKPathBuilder();
        if (style.Shape == SpotlightShape.Ellipse) builder.AddOval(opening);
        else builder.AddRect(opening);
        using var path = builder.Detach();
        canvas.ClipPath(path, SKClipOperation.Difference, antialias: true);
        using var paint = new SKPaint { Color = style.Color.Skia().WithAlpha(MarkRenderer.Alpha(style.Opacity)),
            BlendMode = style.IncludeBackground ? SKBlendMode.SrcOver : SKBlendMode.SrcATop };
        canvas.DrawRect(frame, paint);
    }

    private SKBitmap PrepareSource(PhotoScene scene, CancellationToken token)
    {
        var current = scene.Layers.Where(l => l.Mark.Tool == EditTool.Redact).Select(l => l.Mark);
        if (protectedPixels is not null && source == scene.Source && visible == scene.Visible && masks.SequenceEqual(current))
            return protectedPixels;
        ClearLenses();
        protectedPixels?.Dispose();
        protectedPixels = null;
        visible = scene.Visible;
        source = scene.Source;
        masks = [.. current];
        if (masks.Length == 0) return protectedPixels = scene.Source.Bitmap(visible);
        using var original = scene.Source.Bitmap(visible);
        var result = original.Copy() ?? throw new PhotoLimitException();
        try
        {
            using var canvas = new SKCanvas(result);
            canvas.Translate(-visible.X, -visible.Y);
            DrawSolids(canvas, masks);
            foreach (var soft in masks.Where(m => m.RedactStyle != RedactionStyle.Solid))
            {
                token.ThrowIfCancellationRequested();
                Filter(canvas, result, soft, visible);
            }
            DrawSolids(canvas, masks);
            result.SetImmutable();
            return protectedPixels = result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    public static byte[] RecognitionInput(PhotoScene scene)
    {
        // OCR must not attempt to recover text obscured even by a non-secure effect.
        var redacted = scene with { Layers = [.. scene.Layers.Where(l => l.Mark.Tool == EditTool.Redact)
            .Select(l => l with { Mark = l.Mark with { RedactStyle = RedactionStyle.Solid } })] };
        using var renderer = new PhotoRenderer();
        var source = renderer.PrepareSource(redacted, default);
        using var data = source.Encode(SKEncodedImageFormat.Png, 100) ?? throw new InvalidDataException("Encoding failed.");
        return data.ToArray();
    }

    private static SKRect Cover(RectD b) => new((float)Math.Floor(b.Left), (float)Math.Floor(b.Top),
        (float)Math.Ceiling(b.Right), (float)Math.Ceiling(b.Bottom));

    private static void DrawSolids(SKCanvas canvas, AnnotationSnapshot[] masks)
    {
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = false };
        foreach (var mask in masks)
            if (mask.RedactStyle == RedactionStyle.Solid) canvas.DrawRect(Cover(mask.Bounds), paint);
    }

    private static void Filter(SKCanvas canvas, SKBitmap source, AnnotationSnapshot mask, PixelRect crop)
    {
        var box = Cover(mask.Bounds);
        if (!box.IntersectsWith(SKRect.Create(crop.X, crop.Y, crop.Width, crop.Height))) return;
        box.Intersect(SKRect.Create(crop.X, crop.Y, crop.Width, crop.Height));
        var from = box;
        from.Offset(-crop.X, -crop.Y);
        var strength = mask.Redaction switch { RedactionLevel.Light => 8, RedactionLevel.Medium => 16, _ => 32 };
        var pixelate = mask.RedactStyle == RedactionStyle.Pixelate;
        var factor = pixelate ? strength : 1;
        var w = Math.Max(1, (int)box.Width / factor);
        var h = Math.Max(1, (int)box.Height / factor);
        using var buffer = new SKBitmap(w, h);
        using (var sample = new SKCanvas(buffer)) sample.DrawBitmap(source, from, SKRect.Create(w, h), Linear);
        using var restore = new SKAutoCanvasRestore(canvas);
        canvas.ClipRect(box);
        using var blur = pixelate ? null : SKImageFilter.CreateBlur(strength, strength, SKShaderTileMode.Clamp);
        using var paint = new SKPaint { ImageFilter = blur, BlendMode = SKBlendMode.Src };
        canvas.DrawBitmap(buffer, box, new SKSamplingOptions(SKFilterMode.Nearest), paint);
    }

    private void DrawLens(SKCanvas canvas, SKBitmap sourcePixels, Layer layer, double scale, bool interactive, CancellationToken token)
    {
        var mark = layer.Mark;
        var target = MagnifyLens.VisualBounds(mark.Bounds);
        var side = Math.Max(1, (int)Math.Ceiling(target.Width * Math.Min(1, scale)));
        if (interactive) side = Math.Min(side, OperatingSystem.IsBrowser() ? 128 : 256);
        PhotoAsset.CheckSize(side, side);
        if (!lenses.TryGetValue(layer.Id, out var cached) || cached.Mark != mark || cached.Pixels.Width != side)
        {
            if (lenses.Remove(layer.Id, out var old)) old.Pixels.Dispose();
            if (lenses.Values.Sum(x => (long)x.Pixels.Width * x.Pixels.Height) + (long)side * side > 4_000_000)
                ClearLenses();
            var bounds = ScreenshotCropFrame.Translate(mark.Bounds, -visible.X, -visible.Y);
            var region = mark.Lens.SampleRegion(bounds, visible.Width, visible.Height);
            var stride = (int)region.Width * 4;
            var bytes = new byte[stride * (int)region.Height];
            for (int y = 0; stride > 0 && y < (int)region.Height; y++)
                Marshal.Copy(sourcePixels.GetPixels() + ((int)region.Top + y) * sourcePixels.RowBytes + (int)region.Left * 4,
                    bytes, stride * y, stride);
            var result = mark.Lens.Render(bytes, region, bounds, side, token);
            lenses[layer.Id] = cached = (mark, PhotoAsset.Borrow(result, side, new(0, 0, side, side)));
        }
        canvas.DrawBitmap(cached.Pixels, target.Skia(), Linear);
    }

    private void ClearLenses()
    {
        foreach (var lens in lenses.Values) lens.Pixels.Dispose();
        lenses.Clear();
    }

    public void Dispose()
    {
        ClearLenses();
        protectedPixels?.Dispose();
        protectedPixels = null;
        source = null;
    }
}
