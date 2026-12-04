using System.Runtime.InteropServices;
using TinyClips.Core.Capture;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics;

namespace TinyClips.Core.Tests;

[CollectionDefinition("HDR capture override", DisableParallelization = true)]
public sealed class HdrCaptureOverrideCollection;

/// <summary>
/// HDR recordings (issue #728) convert FP16 frames to SDR with a pixel shader. The CPU converter
/// that fixed screenshots (#718) is the reference; the shader runs on the WARP software
/// rasterizer here so the test needs no GPU.
/// </summary>
[Collection("HDR capture override")]
public sealed class ScRgbToSdrConverterTests
{
    private const int Width = 64;
    private const int Height = 8;

    [Theory]
    [InlineData(1.0f)]
    [InlineData(2.7f)]
    [InlineData(6.0f)]
    public void Shader_MatchesTheCpuConverter(float sdrWhiteScale)
    {
        var pixels = TestPixels(sdrWhiteScale);
        var expected = new byte[Width * Height * 4];
        ScRgbConverter.ConvertRow(MemoryMarshal.AsBytes(pixels.AsSpan()), expected, ScRgbConverter.BuildLookup(sdrWhiteScale), sdrWhiteScale);

        var actual = ConvertOnWarp(pixels, sdrWhiteScale);

        for (var i = 0; i < expected.Length; i++)
        {
            Assert.True(
                Math.Abs(expected[i] - actual[i]) <= 1,
                $"pixel {i / 4} channel {i % 4}: CPU {expected[i]}, shader {actual[i]} at SDR white {sdrWhiteScale}");
        }
    }

    [Fact]
    public void Shader_UndoesTheWashedOutGrayFromTheIssue()
    {
        // #404040 page background on a 216-nit SDR white display (see ScRgbConverterTests).
        var pixels = new Half[Width * Height * 4];
        for (var p = 0; p < Width * Height; p++)
        {
            pixels[p * 4] = pixels[p * 4 + 1] = pixels[p * 4 + 2] = (Half)0.1384f;
            pixels[p * 4 + 3] = Half.One;
        }

        var bgra = ConvertOnWarp(pixels, 2.70f);

        Assert.Equal(new byte[] { 64, 64, 64, 255 }, bgra[..4]);
    }

    [Theory]
    [InlineData(false, 1f, null, "None", 1f)]
    [InlineData(false, 1f, 2.5f, "SwitchToFp16", 2.5f)]
    [InlineData(true, 2.5f, 2.5f, "None", 2.5f)]
    [InlineData(true, 2.5f, 3.0f, "UpdateScale", 3.0f)]
    [InlineData(true, 2.5f, null, "SwitchToBgra8", 1f)]
    [InlineData(true, 1f, null, "SwitchToBgra8", 1f)]
    public void Tracker_FollowsTheDisplay(bool poolIsFp16, float current, float? queried, string expected, float expectedScale)
    {
        var decision = HdrCapturePipeline.Decide(poolIsFp16, current, queried, out var scale);

        Assert.Equal(expected, decision.ToString());
        Assert.Equal(expectedScale, scale);
    }

    [Fact]
    public void Pipeline_SwapsThePoolFormatWhenTheDisplayLeavesAndReentersHdr()
    {
        float? displayScale = 2.7f;
        HdrCapturePipeline.ScaleQueryOverride = _ => displayScale;
        try
        {
            using var device = CreateWarpDevice();
            var winrtDevice = WgcInterop.CreateDirect3DDevice(device) ?? throw new InvalidOperationException("No WinRT device for WARP.");
            var perf = new RecordingPerformanceMonitor("test", Width, Height, 30);
            var size = new SizeInt32 { Width = Width, Height = Height };
            using var hdr = new HdrCapturePipeline(CaptureTarget.Monitor(0), device, perf, "test");
            using var pool = hdr.CreatePool(winrtDevice, size);
            Assert.Equal("fp16", perf.CaptureFormat);

            displayScale = null;
            hdr.Poll();
            Assert.False(hdr.IsFp16);
            Assert.True(hdr.NeedsFormatChange);
            hdr.Recreate(pool, winrtDevice, size);
            Assert.False(hdr.NeedsFormatChange);
            Assert.Equal("bgra8", perf.CaptureFormat);

            displayScale = 3f;
            hdr.Poll();
            Assert.True(hdr.NeedsFormatChange);
            hdr.Recreate(pool, winrtDevice, size);
            Assert.False(hdr.NeedsFormatChange);
            Assert.Equal("fp16", perf.CaptureFormat);
            Assert.Equal(3f, perf.HdrSdrWhiteScale);
        }
        finally
        {
            HdrCapturePipeline.ScaleQueryOverride = null;
        }
    }

    [Fact]
    public void Pipeline_FailedTargetAllocationFallsBackTo8BitForGood()
    {
        HdrCapturePipeline.ScaleQueryOverride = _ => 2.7f;
        try
        {
            using var device = CreateWarpDevice();
            var perf = new RecordingPerformanceMonitor("test", Width, Height, 30);
            using var hdr = new HdrCapturePipeline(CaptureTarget.Monitor(0), device, perf, "test");
            Assert.True(hdr.IsFp16);

            // Larger than any D3D11 texture, so allocation fails.
            Assert.Null(hdr.TryCreateTarget(device, 100_000, 100_000));
            Assert.False(hdr.IsFp16);

            hdr.Poll();
            Assert.False(hdr.IsFp16);
        }
        finally
        {
            HdrCapturePipeline.ScaleQueryOverride = null;
        }
    }

    private static Half[] TestPixels(float sdrWhiteScale)
    {
        var random = new Random(728);
        var alphas = new[] { 1f, 0.75f, 0.5f, 0.25f, 0.01f, 0f, 2f, -0.5f, float.NaN, float.PositiveInfinity };
        var pixels = new Half[Width * Height * 4];
        for (var p = 0; p < Width * Height; p++)
        {
            var alpha = alphas[p % alphas.Length];
            var premultiply = alpha is > 0 and < 1 ? alpha : 1f;
            for (var c = 0; c < 3; c++)
            {
                // Mostly SDR range, plus wide-gamut negatives and highlights above SDR white.
                var linear = (float)(random.NextDouble() * 1.4 - 0.2) * sdrWhiteScale;
                pixels[p * 4 + c] = (Half)(linear * premultiply);
            }

            pixels[p * 4 + 3] = (Half)alpha;
        }

        pixels[0] = Half.NaN;          // NaN colour in an opaque pixel
        pixels[4] = (Half)(10f * sdrWhiteScale); // highlight far above white
        return pixels;
    }

    private static ID3D11Device CreateWarpDevice()
    {
        D3D11.D3D11CreateDevice(
            null,
            DriverType.Warp,
            DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_0],
            out var device).CheckError();
        return device!;
    }

    private static byte[] ConvertOnWarp(Half[] pixels, float sdrWhiteScale)
    {
        using (var device = CreateWarpDevice())
        {
            var context = device!.ImmediateContext;
            var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            ID3D11Texture2D source;
            try
            {
                source = device.CreateTexture2D(
                    new Texture2DDescription
                    {
                        Width = Width,
                        Height = Height,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = Format.R16G16B16A16_Float,
                        SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Default,
                        BindFlags = BindFlags.ShaderResource,
                    },
                    new SubresourceData(handle.AddrOfPinnedObject(), Width * 8));
            }
            finally
            {
                handle.Free();
            }

            using (source)
            using (var target = ScRgbToSdrConverter.CreateTarget(device, Width, Height))
            using (var staging = device.CreateTexture2D(new Texture2DDescription
            {
                Width = Width,
                Height = Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                CPUAccessFlags = CpuAccessFlags.Read,
            }))
            using (var converter = new ScRgbToSdrConverter(device) { SdrWhiteScale = sdrWhiteScale })
            {
                converter.Convert(context, source, target);
                context.CopyResource(staging, target);
                var mapped = context.Map(staging, 0, MapMode.Read);
                try
                {
                    var result = new byte[Width * Height * 4];
                    for (var y = 0; y < Height; y++)
                    {
                        Marshal.Copy(mapped.DataPointer + (nint)(y * mapped.RowPitch), result, y * Width * 4, Width * 4);
                    }

                    return result;
                }
                finally
                {
                    context.Unmap(staging, 0);
                }
            }
        }
    }
}
