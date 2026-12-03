using TinyClips.Core.Capture;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace TinyClips.Tools.HdrCaptureCheck;

/// <summary>
/// A window with no browser involved that fills itself with the page's gray 64 through a flip-model
/// swap chain, either FP16 scRGB (what Chromium switches to for wide-gamut content) or plain BGRA8.
/// Shows that the washed-out 8-bit capture comes from Windows.Graphics.Capture, not from Chromium.
/// </summary>
internal static class SwapChainWindow
{
    public const string Fp16Case = "fp16window";
    public const string Bgra8Case = "bgra8window";

    /// <summary>Opens the window on a thread of its own and returns its handle once it presents.</summary>
    public static Task<nint> OpenAsync(string name)
    {
        var opened = new TaskCompletionSource<nint>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                Run(name, opened);
            }
            catch (Exception ex)
            {
                opened.TrySetException(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return opened.Task;
    }

    private static void Run(string name, TaskCompletionSource<nint> opened)
    {
        var fp16 = name == Fp16Case;
        D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, [FeatureLevel.Level_11_0], out var device).CheckError();
        using var _ = device;
        using var dxgiDevice = device!.QueryInterface<IDXGIDevice>();
        using var adapter = dxgiDevice.GetAdapter();
        using var factory = adapter.GetParent<IDXGIFactory2>();

        using var form = new Form
        {
            Text = $"HDR Capture Repro [{name}]",
            Width = 800,
            Height = 500,
            StartPosition = FormStartPosition.CenterScreen,
        };
        form.Show();

        using var chain = factory.CreateSwapChainForHwnd(device, form.Handle, new SwapChainDescription1
        {
            Format = fp16 ? Format.R16G16B16A16_Float : Format.B8G8R8A8_UNorm,
            BufferCount = 2,
            BufferUsage = Usage.RenderTargetOutput,
            SampleDescription = new SampleDescription(1, 0),
            SwapEffect = SwapEffect.FlipDiscard,
            AlphaMode = AlphaMode.Ignore,
        });
        using (var chain3 = chain.QueryInterface<IDXGISwapChain3>())
        {
            chain3.SetColorSpace1(fp16 ? ColorSpaceType.RgbFullG10NoneP709 : ColorSpaceType.RgbFullG22NoneP709);
        }

        // scRGB is linear with SDR white at the SDR white scale of the display the window is on;
        // BGRA8 is plain sRGB.
        var sdrWhiteScale = HdrCaptureFormat.SdrWhiteScaleFor(CaptureTarget.Window(form.Handle)) ?? 1f;
        var gray = fp16 ? SrgbToLinear(64 / 255f) * sdrWhiteScale : 64 / 255f;
        var color = new Color4(gray, gray, gray, 1);

        using var timer = new System.Windows.Forms.Timer { Interval = 16 };
        var presented = false;
        timer.Tick += (_, _) =>
        {
            using (var back = chain.GetBuffer<ID3D11Texture2D>(0))
            using (var view = device.CreateRenderTargetView(back))
            {
                device.ImmediateContext.ClearRenderTargetView(view, color);
            }

            chain.Present(1, PresentFlags.None);
            if (!presented)
            {
                presented = true;
                opened.TrySetResult(form.Handle);
            }
        };
        timer.Start();
        Application.Run(form);
    }

    private static float SrgbToLinear(float v) => v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
}
