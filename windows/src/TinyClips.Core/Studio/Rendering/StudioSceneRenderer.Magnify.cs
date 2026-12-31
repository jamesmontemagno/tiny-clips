using System.Numerics;
using TinyClips.Core.Capture;
using Vortice;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace TinyClips.Core.Studio.Rendering;

public sealed partial class StudioSceneRenderer
{
    private ID2D1Bitmap1? _lensPicture;
    private ID3D11ShaderResourceView? _lensInput;
    private ID3D11VertexShader? _lensTriangle;
    private ID3D11PixelShader? _lensShader;
    private ID3D11Buffer? _lensConstants;
    private ID3D11SamplerState? _lensSampler;
    private ID3D11BlendState? _lensBlend;

    private readonly record struct LensConstants(Vector4 Geometry, Vector4 Options);

    /// <summary>
    /// Copies what the lenses magnify: the picture before any annotation, a spotlight included.
    /// Called with no Direct2D draw open.
    /// </summary>
    private void PrepareLensSource(ID2D1Bitmap1 picture, int width, int height)
    {
        if (_lensPicture is null || _lensPicture.PixelSize.Width != width || _lensPicture.PixelSize.Height != height)
        {
            _lensPicture?.Dispose();
            _lensPicture = null;
            _lensInput?.Dispose();
            using var texture = ScRgbToSdrConverter.CreateTarget(_d3dDevice, (uint)width, (uint)height);
            using var surface = texture.QueryInterface<IDXGISurface>();
            _lensInput = _d3dDevice.CreateShaderResourceView(texture);
            _lensPicture = _context.CreateBitmapFromDxgiSurface(surface,
                new BitmapProperties1(picture.PixelFormat, 96, 96, BitmapOptions.Target));
        }

        // Refresh once per clip and frame, before drawing ANY lens: overlapping lenses cannot recurse.
        _lensPicture.CopyFromBitmap(new System.Drawing.Point(0, 0), picture, new System.Drawing.Rectangle(0, 0, width, height)).CheckError();
        if (_annotations.Exists(a => a.Kind == StudioAnnotationKinds.Redact)) RedactLensSource(_lensPicture, width, height);
    }

    private void DrawLenses(ID2D1Bitmap1 picture, ID3D11Texture2D target, int width, int height, bool sourceReady = false)
    {
        if (!sourceReady) PrepareLensSource(picture, width, height);
        _lensTriangle ??= _d3dDevice.CreateVertexShader(ScRgbToSdrShaders.VertexShader.ToArray());
        _lensShader ??= _d3dDevice.CreatePixelShader(StudioMagnifyShaders.PixelShader.ToArray());
        _lensConstants ??= _d3dDevice.CreateBuffer(new BufferDescription(32, BindFlags.ConstantBuffer, ResourceUsage.Default));
        _lensSampler ??= _d3dDevice.CreateSamplerState(SamplerDescription.LinearClamp);
        _lensBlend ??= _d3dDevice.CreateBlendState(Vortice.Direct3D11.BlendDescription.AlphaBlend);

        using var output = _d3dDevice.CreateRenderTargetView(target);
        var context = _d3dContext;
        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.IASetInputLayout(null);
        context.VSSetShader(_lensTriangle);
        context.GSSetShader(null);
        context.HSSetShader(null);
        context.DSSetShader(null);
        context.PSSetShader(_lensShader);
        context.PSSetConstantBuffer(0, _lensConstants);
        context.PSSetSampler(0, _lensSampler);
        context.RSSetState(null);
        context.OMSetBlendState(_lensBlend);
        context.OMSetDepthStencilState(null);
        context.OMSetRenderTargets(output);
        context.PSSetShaderResource(0, _lensInput!);
        try
        {
            foreach (var lens in _annotations)
            {
                if (lens.Kind != StudioAnnotationKinds.Magnify) continue;
                var center = ToVector(lens.Anchor);
                var reach = (float)lens.Radius * 1.16f + 0.5f;
                var left = Math.Max(0, MathF.Floor(center.X - reach));
                var top = Math.Max(0, MathF.Floor(center.Y - reach));
                var right = Math.Min(width, MathF.Ceiling(center.X + reach));
                var bottom = Math.Min(height, MathF.Ceiling(center.Y + reach));
                if (right <= left || bottom <= top) continue;
                var constants = new LensConstants(new(center, (float)lens.Radius, (float)lens.Lens.Zoom),
                    new(lens.Lens.GlassOptics ? 1 : 0, (float)lens.Opacity, 1f / width, 1f / height));
                context.UpdateSubresource(in constants, _lensConstants);
                context.RSSetViewport(new Viewport(left, top, right - left, bottom - top));
                context.Draw(3, 0);
            }
        }
        finally
        {
            context.PSSetShaderResource(0, null!);
            context.OMSetRenderTargets((ID3D11RenderTargetView)null!);
        }
    }

    /// <summary>
    /// Covers solid areas before effects can read them, then restores solids above those effects.
    /// </summary>
    private void RedactLensSource(ID2D1Bitmap1 lensPicture, int width, int height)
    {
        _context.Target = lensPicture;
        var began = false;
        try
        {
            _context.BeginDraw();
            began = true;
            _context.Transform = Matrix3x2.Identity;
            for (var pass = 0; pass < 3; pass++)
            {
                foreach (var area in _annotations)
                {
                    if (area.Kind != StudioAnnotationKinds.Redact) continue;
                    var isSolid = area.RedactStyle == StudioRedactStyle.Solid || !(area.RedactAmount > 0);
                    var drawSolids = pass != 1;
                    if (isSolid != drawSolids) continue;
                    var r = area.Rect;
                    // Pad fractional and rotated edges so every touched source texel is covered.
                    var bounds = new StudioFrameRect(r.X - 2, r.Y - 2, r.Width + 4, r.Height + 4);
                    DrawRedaction(area with { Opacity = 1, Rect = bounds }, lensPicture, width, height, ref began, opaqueFill: true);
                }
            }
            _context.EndDraw().CheckError();
            began = false;
        }
        finally
        {
            if (began)
            {
                EndDrawQuietly();
            }

            _context.Target = null;
        }
    }

    private void DisposeLenses()
    {
        _lensPicture?.Dispose();
        _lensInput?.Dispose();
        _lensBlend?.Dispose();
        _lensSampler?.Dispose();
        _lensConstants?.Dispose();
        _lensShader?.Dispose();
        _lensTriangle?.Dispose();
    }
}