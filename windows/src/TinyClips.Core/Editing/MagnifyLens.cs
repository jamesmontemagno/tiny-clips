using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Foundation;

namespace TinyClips.Core.Editing;

public readonly record struct MagnifyLens(double Zoom, bool GlassOptics)
{
    public static MagnifyLens Default => new(2, true);
    public const double MinimumZoom = 1;
    public const double MaximumZoom = 5;
    public const double DefaultSizePercent = 30;

    public static Rect Place(Point center, double percent, double imageWidth, double imageHeight)
    {
        var side = Math.Max(1, Math.Min(imageWidth, imageHeight) * Math.Clamp(percent, 5, 100) / 100);
        return new Rect(Math.Clamp(center.X, 0, imageWidth) - side / 2,
            Math.Clamp(center.Y, 0, imageHeight) - side / 2, side, side);
    }

    public static Rect VisualBounds(Rect bounds)
    {
        var margin = Math.Ceiling(bounds.Width * 0.08);
        return new Rect(bounds.X - margin, bounds.Y - margin, bounds.Width + 2 * margin, bounds.Width + 2 * margin);
    }

    /// <summary>
    /// The source pixels the lens reads, clamped to the image. Empty (zero width or height) when the
    /// lens lies entirely outside it, for example past an applied crop with only its rim showing.
    /// All three channels bend inwards; one additional source pixel covers bilinear filtering.
    /// </summary>
    public Rect SampleRegion(Rect bounds, int imageWidth, int imageHeight)
    {
        var cx = bounds.X + bounds.Width / 2;
        var cy = bounds.Y + bounds.Height / 2;
        var reach = bounds.Width / (2 * Zoom) + 1;
        var left = Math.Clamp(Math.Floor(cx - reach), 0, Math.Max(0, imageWidth));
        var top = Math.Clamp(Math.Floor(cy - reach), 0, Math.Max(0, imageHeight));
        return new Rect(left, top, Math.Max(0, Math.Min(imageWidth, Math.Ceiling(cx + reach)) - left),
            Math.Max(0, Math.Min(imageHeight, Math.Ceiling(cy + reach)) - top));
    }

    internal (float Scale, float Fringe) Sampling(float radius)
    {
        var edge = GlassOptics ? Math.Clamp((radius - 0.76f) / 0.24f, 0, 1) : 0;
        var bend = edge * edge;
        return ((1 - 0.095f * bend) / (float)Zoom, 0.009f * bend / (float)Zoom);
    }

    /// <summary>Consumes a private copy of SampleRegion in premultiplied BGRA. The result covers VisualBounds.</summary>
    public byte[] Render(byte[] regionPixels, Rect region, Rect bounds, IReadOnlyList<Rect> redactions,
        int side, CancellationToken cancellationToken)
    {
        var width = (int)region.Width;
        var height = (int)region.Height;
        // Mask whole source pixels before any interpolation, even when a redaction comes after the lens.
        foreach (var mask in redactions)
        {
            var x = Math.Max(0, (int)Math.Floor(mask.Left - region.X));
            var end = Math.Min(width, (int)Math.Ceiling(mask.Right - region.X));
            if (end <= x) continue;
            var bottom = Math.Min(height, (int)Math.Ceiling(mask.Bottom - region.Y));
            for (var y = Math.Max(0, (int)Math.Floor(mask.Top - region.Y)); y < bottom; y++)
                MemoryMarshal.Cast<byte, uint>(regionPixels.AsSpan((y * width + x) * 4, (end - x) * 4)).Fill(0xff000000);
        }

        var output = new byte[checked(side * side * 4)];
        var radius = (float)bounds.Width / 2;
        var center = new Vector2((float)(bounds.X - region.X) + radius, (float)(bounds.Y - region.Y) + radius);
        var step = (float)(VisualBounds(bounds).Width / side);
        var rimWidth = Math.Max(1.25f, radius * 0.012f);
        var lens = this;

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void RenderRow(int y)
        {
            for (var x = 0; x < side; x++)
            {
                var offset = new Vector2(x + 0.5f - side / 2f, y + 0.5f - side / 2f) * step;
                var r = offset.Length() / radius;
                var inset = (1 - r) * radius;
                var coverage = Math.Clamp(0.5f + inset / step, 0, 1);
                var color = Vector4.Zero;
                if (coverage > 0)
                {
                    var (scale, fringe) = lens.Sampling(r);
                    color = Sample(regionPixels, width, height, center + offset * scale);
                    if (fringe > 0)
                    {
                        color.X = Math.Min(color.W, Sample(regionPixels, width, height, center + offset * (scale - fringe)).X);
                        color.Z = Math.Min(color.W, Sample(regionPixels, width, height, center + offset * (scale + fringe)).Z);

                        var light = -(0.6f * offset.X + 0.8f * offset.Y) / radius;
                        var bevel = (0.24f * light - 0.10f) * Math.Clamp((r - 0.90f) / 0.10f, 0, 1);
                        var shade = bevel > 0 ? new Vector4(255) : new Vector4(44, 27, 18, 255);
                        color = Vector4.Lerp(color, shade, Math.Abs(bevel));
                        var glint = Math.Max(0, 1 - Math.Abs(inset / rimWidth - 0.65f));
                        color = Vector4.Lerp(color, new Vector4(255, 250, 245, 255), glint * (0.42f + 0.4f * Math.Abs(light)));
                    }
                    color *= coverage;
                }
                if (coverage < 1)
                {
                    var shadow = Math.Clamp((1.16f - r) / 0.16f, 0, 1);
                    color.W += 255 * (1 - coverage) * (0.28f + 0.12f * offset.Y / radius) * shadow * shadow;
                }
                var i = (y * side + x) * 4;
                output[i] = (byte)(color.X + 0.5f);
                output[i + 1] = (byte)(color.Y + 0.5f);
                output[i + 2] = (byte)(color.Z + 0.5f);
                output[i + 3] = (byte)(color.W + 0.5f);
            }
        }
        Parallel.For(0, side, new ParallelOptions { CancellationToken = cancellationToken }, RenderRow);
        return output;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static Vector4 Sample(byte[] pixels, int width, int height, Vector2 position)
    {
        if (position.X < 0 || position.Y < 0 || position.X >= width || position.Y >= height) return Vector4.Zero;
        var x = Math.Max(0, position.X - 0.5f);
        var y = Math.Max(0, position.Y - 0.5f);
        var x0 = (int)x;
        var y0 = (int)y;
        var x1 = Math.Min(x0 + 1, width - 1);
        var y1 = Math.Min(y0 + 1, height - 1);
        Vector4 At(int col, int row)
        {
            var i = (row * width + col) * 4;
            return new Vector4(pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]);
        }
        return Vector4.Lerp(Vector4.Lerp(At(x0, y0), At(x1, y0), x - x0),
            Vector4.Lerp(At(x0, y1), At(x1, y1), x - x0), y - y0);
    }
}
