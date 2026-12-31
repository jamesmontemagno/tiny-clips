using System.Numerics;
using Vortice;
using Vortice.Direct2D1;

namespace TinyClips.Core.Studio.Rendering;

/// <summary>A spotlight: everything but its opening tinted, over the screen and the camera and under every other annotation (section 6.10).</summary>
public sealed partial class StudioSceneRenderer
{
    /// <summary>
    /// The foreground a spotlight that leaves the background alone tints: the screen card and the
    /// camera as they are drawn, less the camera's decorative border.
    /// </summary>
    private readonly record struct SpotlightMask(
        bool HasScreen,
        StudioFrameRect ScreenRect,
        double ScreenRadius,
        bool HasCamera,
        StudioFrameRect CameraRect,
        double CameraRadius,
        StudioCameraShape CameraShape,
        double CameraBorderWidth);

    private void DrawSpotlight(in StudioResolvedAnnotation spotlight, int width, int height, in SpotlightMask mask)
    {
        var alpha = (float)(Math.Clamp(spotlight.SpotlightOpacity, 0, 1) * Math.Clamp(spotlight.Opacity, 0, 1));
        var rect = spotlight.Rect;
        if (!(alpha > 0) || !(rect.Width > 0) || !(rect.Height > 0)) return;
        if (!spotlight.SpotlightIncludeBackground && !mask.HasScreen && !mask.HasCamera) return;

        var canvas = new RawRectF(0, 0, width, height);
        var left = (float)rect.X;
        var top = (float)rect.Y;
        var right = (float)(rect.X + rect.Width);
        var bottom = (float)(rect.Y + rect.Height);
        using var outer = _factory.CreateRectangleGeometry(canvas);
        using ID2D1Geometry opening = spotlight.SpotlightShape == StudioSpotlightShape.Ellipse
            ? _factory.CreateEllipseGeometry(new Ellipse(new Vector2((left + right) / 2, (top + bottom) / 2), (right - left) / 2, (bottom - top) / 2))
            : _factory.CreateRectangleGeometry(new RawRectF(left, top, right, bottom));
        // Even-odd: the canvas is filled once and the opening twice, so the opening stays clear.
        using var tint = _factory.CreateGeometryGroup(FillMode.Alternate, [outer, opening]);

        var transform = _context.Transform;
        _context.Transform = Matrix3x2.Identity;
        var foreground = spotlight.SpotlightIncludeBackground ? null : CreateSpotlightForeground(mask);
        try
        {
            if (foreground is not null)
            {
                _context.PushLayer(new LayerParameters1
                {
                    ContentBounds = canvas,
                    GeometricMask = foreground.Mask,
                    MaskAntialiasMode = AntialiasMode.PerPrimitive,
                    MaskTransform = Matrix3x2.Identity,
                    Opacity = 1,
                    OpacityBrush = null,
                    LayerOptions = LayerOptions1.None,
                }, null!);
            }

            try
            {
                _brush.Color = ParseColor(spotlight.SpotlightColor, Black);
                _brush.Opacity = alpha;
                _context.FillGeometry(tint, _brush);
            }
            finally
            {
                _brush.Opacity = 1;
                if (foreground is not null) _context.PopLayer();
            }
        }
        finally
        {
            foreground?.Dispose();
            _context.Transform = transform;
        }
    }

    /// <summary>The union of the visible screen card and camera, each in its own shape, so where they overlap is tinted once.</summary>
    private SpotlightForeground CreateSpotlightForeground(in SpotlightMask mask)
    {
        var parts = new List<ID2D1Geometry>(2);
        if (mask.HasScreen)
        {
            var card = mask.ScreenRect;
            var cardRect = new RawRectF((float)card.X, (float)card.Y, (float)(card.X + card.Width), (float)(card.Y + card.Height));
            var radius = (float)Math.Max(0, Math.Min(mask.ScreenRadius, Math.Min(card.Width, card.Height) / 2));
            parts.Add(radius > 0
                ? _factory.CreateRoundedRectangleGeometry(new RoundedRectangle(cardRect, radius, radius))
                : _factory.CreateRectangleGeometry(cardRect));
        }

        if (mask.HasCamera)
        {
            var camera = mask.CameraRect;
            var x = (float)camera.X;
            var y = (float)camera.Y;
            var w = (float)camera.Width;
            var h = (float)camera.Height;
            switch (mask.CameraShape)
            {
                case StudioCameraShape.Circle:
                    parts.Add(_factory.CreateEllipseGeometry(new Ellipse(new Vector2(x + (w / 2), y + (h / 2)), w / 2, h / 2)));
                    break;
                case StudioCameraShape.Squircle:
                    // The cached squircle is shared; the transformed geometry only refers to it.
                    parts.Add(_factory.CreateTransformedGeometry(GetSquircle(w, h), Matrix3x2.CreateTranslation(x, y)));
                    break;
                case StudioCameraShape.RoundedRectangle when mask.CameraRadius > 0:
                    var r = (float)Math.Min(mask.CameraRadius, Math.Min(w, h) / 2);
                    parts.Add(_factory.CreateRoundedRectangleGeometry(new RoundedRectangle(new RawRectF(x, y, x + w, y + h), r, r)));
                    break;
                default:
                    parts.Add(_factory.CreateRectangleGeometry(new RawRectF(x, y, x + w, y + h)));
                    break;
            }
        }

        var group = _factory.CreateGeometryGroup(FillMode.Winding, parts.ToArray());
        if (!mask.HasCamera || !(mask.CameraBorderWidth > 0))
        {
            return new SpotlightForeground(parts, group, null);
        }

        // The border is drawn over the camera; keep it as bright as it is drawn, as on the Mac.
        try
        {
            using var outline = CreateCameraBorderOutline(mask, out var stroke);
            using var ring = _factory.CreatePathGeometry();
            using (var sink = ring.Open())
            {
                outline.Widen(stroke, sink);
                sink.Close();
            }

            var carved = _factory.CreatePathGeometry();
            try
            {
                using (var sink = carved.Open())
                {
                    group.CombineWithGeometry(ring, CombineMode.Exclude, sink);
                    sink.Close();
                }
            }
            catch
            {
                carved.Dispose();
                throw;
            }

            return new SpotlightForeground(parts, group, carved);
        }
        catch
        {
            group.Dispose();
            foreach (var part in parts) part.Dispose();
            throw;
        }
    }

    /// <summary>The centerline <see cref="DrawCameraBorder"/> strokes, in canvas pixels.</summary>
    private ID2D1Geometry CreateCameraBorderOutline(in SpotlightMask mask, out float stroke)
    {
        stroke = (float)Math.Max(1, mask.CameraBorderWidth);
        var inset = stroke / 2;
        var rect = mask.CameraRect;
        var w = Math.Max(0, (float)rect.Width - stroke);
        var h = Math.Max(0, (float)rect.Height - stroke);
        var at = Matrix3x2.CreateTranslation((float)rect.X + inset, (float)rect.Y + inset);
        switch (mask.CameraShape)
        {
            case StudioCameraShape.Circle:
                using (var ellipse = _factory.CreateEllipseGeometry(new Ellipse(new Vector2(w / 2, h / 2), w / 2, h / 2)))
                    return _factory.CreateTransformedGeometry(ellipse, at);
            case StudioCameraShape.Squircle:
                // The cached squircle is shared; the transformed geometry only refers to it.
                return _factory.CreateTransformedGeometry(GetSquircle(w, h), at);
            case StudioCameraShape.RoundedRectangle when mask.CameraRadius - inset > 0:
                var r = (float)Math.Min(mask.CameraRadius - inset, Math.Min(w, h) / 2);
                using (var rounded = _factory.CreateRoundedRectangleGeometry(new RoundedRectangle(new RawRectF(0, 0, w, h), r, r)))
                    return _factory.CreateTransformedGeometry(rounded, at);
            default:
                using (var square = _factory.CreateRectangleGeometry(new RawRectF(0, 0, w, h)))
                    return _factory.CreateTransformedGeometry(square, at);
        }
    }

    private sealed class SpotlightForeground(List<ID2D1Geometry> parts, ID2D1GeometryGroup group, ID2D1PathGeometry? carved) : IDisposable
    {
        public ID2D1Geometry Mask => (ID2D1Geometry?)carved ?? group;

        public void Dispose()
        {
            carved?.Dispose();
            group.Dispose();
            foreach (var part in parts) part.Dispose();
        }
    }
}