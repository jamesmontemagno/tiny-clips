using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace TinyClips.Core.Capture;

/// <summary>
/// GPU counterpart of <see cref="ScRgbConverter"/>: one full-screen pixel-shader pass that turns an
/// FP16 scRGB capture texture into a same-size premultiplied sRGB BGRA8 texture, so recordings of HDR
/// displays look like the screenshot path. Used on the WGC frame-pool thread of the shared,
/// multithread-protected device; every pass takes the device lock and sets all of its own state,
/// because other sessions and Direct2D use the same immediate context.
/// </summary>
internal sealed class ScRgbToSdrConverter : IDisposable
{
    private readonly ID3D11Device _device;
    private readonly ID3D11Multithread _multithread;
    private readonly ID3D11VertexShader _vertexShader;
    private readonly ID3D11PixelShader _pixelShader;
    private readonly ID3D11Buffer _constants;
    private float _appliedScale = float.NaN;
    private float _sdrWhiteScale = 1f;

    private ID3D11Texture2D? _rtvTexture;
    private ID3D11RenderTargetView? _rtv;
    private ID3D11Texture2D? _sourceCopy;

    public ScRgbToSdrConverter(ID3D11Device device)
    {
        _device = device;
        try
        {
            _multithread = device.QueryInterface<ID3D11Multithread>();
            _vertexShader = device.CreateVertexShader(ScRgbToSdrShaders.VertexShader.ToArray());
            _pixelShader = device.CreatePixelShader(ScRgbToSdrShaders.PixelShader.ToArray());
            _constants = device.CreateBuffer(new BufferDescription(16, BindFlags.ConstantBuffer, ResourceUsage.Default));
        }
        catch
        {
            DisposeResources();
            throw;
        }
    }

    /// <summary>The display's SDR white level as a multiple of 80 nits. Read on the next <see cref="Convert"/>.</summary>
    public float SdrWhiteScale
    {
        get => Volatile.Read(ref _sdrWhiteScale);
        set => Volatile.Write(ref _sdrWhiteScale, value > 0 && float.IsFinite(value) ? value : 1f);
    }

    /// <summary>
    /// Renders <paramref name="source"/> (R16G16B16A16_FLOAT) into <paramref name="target"/>
    /// (B8G8R8A8_UNORM, render-target bindable). Both must be the same size.
    /// </summary>
    public void Convert(ID3D11DeviceContext context, ID3D11Texture2D source, ID3D11Texture2D target)
    {
        var desc = source.Description;
        _multithread.Enter();
        try
        {
            var scale = SdrWhiteScale;
            if (scale != _appliedScale)
            {
                var constants = new Constants { InverseSdrWhiteScale = 1f / scale };
                context.UpdateSubresource(in constants, _constants);
                _appliedScale = scale;
            }

            // WGC surfaces are normally shader-readable; copy to one that is if this one isn't.
            var readable = source;
            if ((desc.BindFlags & BindFlags.ShaderResource) == 0)
            {
                readable = EnsureSourceCopy(desc);
                context.CopyResource(readable, source);
            }

            using var srv = _device.CreateShaderResourceView(readable);
            var rtv = EnsureRenderTargetView(target);

            context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            context.IASetInputLayout(null);
            context.VSSetShader(_vertexShader);
            context.GSSetShader(null);
            context.HSSetShader(null);
            context.DSSetShader(null);
            context.PSSetShader(_pixelShader);
            context.PSSetConstantBuffer(0, _constants);
            context.PSSetShaderResource(0, srv);
            context.RSSetState(null);
            context.RSSetViewport(new Viewport(0, 0, desc.Width, desc.Height));
            context.OMSetBlendState(null);
            context.OMSetDepthStencilState(null);
            context.OMSetRenderTargets(rtv);
            context.Draw(3, 0);

            // Unbind so later copies and Direct2D can use both textures without hazards.
            context.PSSetShaderResource(0, null!);
            context.OMSetRenderTargets((ID3D11RenderTargetView)null!);
        }
        finally
        {
            _multithread.Leave();
        }
    }

    private ID3D11RenderTargetView EnsureRenderTargetView(ID3D11Texture2D target)
    {
        if (_rtv is null || !ReferenceEquals(_rtvTexture, target))
        {
            _rtv?.Dispose();
            _rtv = null;
            _rtv = _device.CreateRenderTargetView(target);
            _rtvTexture = target;
        }

        return _rtv;
    }

    private ID3D11Texture2D EnsureSourceCopy(Texture2DDescription desc)
    {
        if (_sourceCopy is null || _sourceCopy.Description.Width != desc.Width || _sourceCopy.Description.Height != desc.Height)
        {
            _sourceCopy?.Dispose();
            _sourceCopy = null;
            _sourceCopy = _device.CreateTexture2D(new Texture2DDescription
            {
                Width = desc.Width,
                Height = desc.Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.R16G16B16A16_Float,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource,
            });
        }

        return _sourceCopy;
    }

    /// <summary>Creates a BGRA8 texture the converter can render into and Direct2D can read.</summary>
    internal static ID3D11Texture2D CreateTarget(ID3D11Device device, uint width, uint height) =>
        device.CreateTexture2D(new Texture2DDescription
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
        });

    public void Dispose() => DisposeResources();

    private void DisposeResources()
    {
        _rtv?.Dispose();
        _rtv = null;
        _rtvTexture = null;
        _sourceCopy?.Dispose();
        _sourceCopy = null;
        _constants?.Dispose();
        _pixelShader?.Dispose();
        _vertexShader?.Dispose();
        _multithread?.Dispose();
    }

    // Constant buffers are sized in 16-byte registers.
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Size = 16)]
    private struct Constants
    {
        public float InverseSdrWhiteScale;
    }
}
