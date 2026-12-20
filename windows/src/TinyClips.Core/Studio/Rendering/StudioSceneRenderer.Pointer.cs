using System.Numerics;
using Vortice;
using Vortice.Direct2D1;
using D2DAlphaMode = Vortice.DCommon.AlphaMode;
using D2DInterpolationMode = Vortice.Direct2D1.InterpolationMode;

namespace TinyClips.Core.Studio.Rendering;

// Section 6.11 of the project format: the pointer of a recording made without it. It is part of
// the screen layer, drawn over the click rings and clipped to the screen's card like them.
public sealed partial class StudioSceneRenderer
{
    // More pointer images than any one recording should have; past it the cache starts again.
    private const int MostPointerImages = 64;

    // Each pointer image decoded once, by the shape it came from. Null when it does not decode.
    private readonly Dictionary<StudioCursorShape, ID2D1Bitmap1?> _pointerImages = new(ReferenceEqualityComparer.Instance);

    private void DrawPointer(StudioProject project, StudioEvents events, double time, StudioResolvedScreen screen, StudioFrameRect card)
    {
        if (!StudioRenderingMath.TryComputePointerRect(project, events, time, screen, out var state, out var shape, out var place)
            || PointerImage(shape!) is not { } image
            || !(place.Width > 0) || !(place.Height > 0))
        {
            return;
        }

        var target = new RawRectF((float)place.X, (float)place.Y, (float)(place.X + place.Width), (float)(place.Y + place.Height));
        var cardRect = new RawRectF((float)card.X, (float)card.Y, (float)(card.X + card.Width), (float)(card.Y + card.Height));
        var radius = (float)Math.Min(screen.CornerRadius, Math.Min(card.Width, card.Height) / 2);

        // Inside the card and clear of its rounded corners, the pointer needs no clip at all.
        var inset = Math.Max(0, radius);
        var clear = target.Left >= cardRect.Left + inset && target.Top >= cardRect.Top + inset
            && target.Right <= cardRect.Right - inset && target.Bottom <= cardRect.Bottom - inset;
        if (!clear && (target.Right <= cardRect.Left || target.Left >= cardRect.Right || target.Bottom <= cardRect.Top || target.Top >= cardRect.Bottom))
        {
            return;
        }

        ID2D1RoundedRectangleGeometry? mask = null;
        var clipped = false;
        try
        {
            if (!clear && radius > 0)
            {
                mask = _factory.CreateRoundedRectangleGeometry(new RoundedRectangle(cardRect, radius, radius));
                var parameters = new LayerParameters1
                {
                    ContentBounds = new RawRectF(Math.Max(target.Left, cardRect.Left), Math.Max(target.Top, cardRect.Top), Math.Min(target.Right, cardRect.Right), Math.Min(target.Bottom, cardRect.Bottom)),
                    GeometricMask = mask,
                    MaskAntialiasMode = AntialiasMode.PerPrimitive,
                    MaskTransform = Matrix3x2.Identity,
                    Opacity = 1,
                    OpacityBrush = null,
                    LayerOptions = LayerOptions1.None,
                };
                _context.PushLayer(parameters, null!);
            }
            else if (!clear)
            {
                _context.PushAxisAlignedClip(cardRect, AntialiasMode.Aliased);
                clipped = true;
            }

            _context.DrawBitmap(image, target, (float)Math.Clamp(state.Opacity, 0, 1), D2DInterpolationMode.HighQualityCubic, null, null);
        }
        finally
        {
            if (mask is not null)
            {
                _context.PopLayer();
                mask.Dispose();
            }
            else if (clipped)
            {
                _context.PopAxisAlignedClip();
            }
        }
    }

    private ID2D1Bitmap1? PointerImage(StudioCursorShape shape)
    {
        if (_pointerImages.TryGetValue(shape, out var known))
        {
            return known;
        }

        if (_pointerImages.Count >= MostPointerImages)
        {
            DisposePointerImages();
        }

        ID2D1Bitmap1? image = null;
        if (StudioCursorImage.TryDecodePng(shape.Image, out var pixels, out var width, out var height))
        {
            image = CreateBitmap(pixels, width, height, D2DAlphaMode.Premultiplied);
        }

        _pointerImages[shape] = image;
        return image;
    }

    private void DisposePointerImages()
    {
        foreach (var image in _pointerImages.Values)
        {
            image?.Dispose();
        }

        _pointerImages.Clear();
    }
}
