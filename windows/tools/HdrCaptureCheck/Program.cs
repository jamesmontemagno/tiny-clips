// HdrCaptureCheck: end-to-end check for washed-out captures on HDR displays (issue #718).
//
// For each case (no trigger, then each wide-gamut/HDR trigger) it opens hdr-capture-repro.html in a
// new browser window, captures that window twice and counts the page's #404040 background:
//   8-bit WGC        a plain B8G8R8A8 frame pool, what ScreenCaptureService did before the fix
//   ScreenCapture    the real ScreenCaptureService
// 64 = correct. Washed out = scRGB clamped instead of divided by SDR white: 104 at 216 nits, in
// general the gray 64 brightened by the display's SDR white scale in linear light.
//
// The cases fp16window and bgra8window open no browser: a window of this tool presents gray 64
// through an FP16 scRGB or a BGRA8 swap chain. The FP16 one washes out in the 8-bit capture too,
// so the bug is in Windows.Graphics.Capture, and Chromium only hits it by switching to FP16.
//
// --demo opens those two windows and a viewer with a Capture button instead of running the check.
//
// --record (issue #728) records each swap chain window for about 2 s with the CPU capture session
// (CPU video, GIF and scrolling capture) and the GPU capture session (GPU video) and checks that
// both keep gray 64. Exit codes as below, with 2 when no display is in HDR mode.
//
// Exit codes: 0 every ScreenCaptureService capture correct and the old path washed out at least once,
// 1 at least one ScreenCaptureService capture washed out or unreadable, 2 usage error, no display in
// HDR mode, or the bug did not reproduce (nothing was tested).
// A case on a display that is not in HDR mode is skipped. A trigger that should wash out the old
// capture but did not (WebGPU unavailable, for example) is reported as not triggered.
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using TinyClips.Core.Capture;
using TinyClips.Tools.HdrCaptureCheck;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.DirectX;

SetProcessDpiAwarenessContext(-4); // per-monitor v2, like the app

var browser = "chrome";
var demo = false;
var record = false;
var cases = new List<string> { "none", "p3img", "hdrimg", "p3canvas", SwapChainWindow.Fp16Case, SwapChainWindow.Bgra8Case };
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--browser" when i + 1 < args.Length: browser = args[++i]; break;
        case "--demo": demo = true; break;
        case "--record": record = true; break;
        case "--cases" when i + 1 < args.Length: cases = [.. args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries)]; break;
        default:
            Console.Error.WriteLine("Usage: HdrCaptureCheck [--browser chrome|msedge] [--cases none,p3img,hdrimg,p3canvas,webgpu,p3css,fp16window,bgra8window] | --demo | --record");
            return 2;
    }
}

var page = Path.Combine(AppContext.BaseDirectory, "hdr-capture-repro.html");
if (!File.Exists(page))
{
    Console.Error.WriteLine($"Missing {page}.");
    return 2;
}

var pageUri = new Uri(page).AbsoluteUri;
var service = new ScreenCaptureService();

// --demo: the two swap chain windows plus a viewer that shows their captures side by side, for
// showing or recording the bug. Nothing is checked; closing the viewer ends the run.
if (demo)
{
    var fp16Window = await SwapChainWindow.OpenAsync(SwapChainWindow.Fp16Case);
    var bgra8Window = await SwapChainWindow.OpenAsync(SwapChainWindow.Bgra8Case);
    await DemoViewer.RunAsync(fp16Window, bgra8Window, CaptureBgra8, service);
    PostMessage(fp16Window, WmClose, 0, 0);
    PostMessage(bgra8Window, WmClose, 0, 0);
    return 0;
}

// --record: the recording sessions (issue #728). Each swap chain window is captured by the CPU
// session (CPU video, GIF and scrolling capture) and the GPU session (GPU video) for about 2 s;
// both must read back gray 64.
if (record)
{
    var recordFailures = 0;
    var recordedHdr = false;
    Console.WriteLine($"{"case",-12} {"SDR white",-10} {"session",-8} result");
    foreach (var name in new[] { SwapChainWindow.Fp16Case, SwapChainWindow.Bgra8Case })
    {
        var hwnd = await SwapChainWindow.OpenAsync(name);
        try
        {
            await Task.Delay(1000);
            var target = CaptureTarget.Window(hwnd);
            var scale = HdrCaptureFormat.SdrWhiteScaleFor(target);
            if (scale is null)
            {
                Console.WriteLine($"{name,-12} {"SDR",-10} skipped: the window is not on a display in HDR mode");
                continue;
            }

            recordedHdr = true;
            var white = scale.Value.ToString("0.00", CultureInfo.InvariantCulture);
            var washedGray = WashedOutGray(scale.Value);
            foreach (var (label, capture) in new (string, Func<Task<byte[]?>>)[]
            {
                ("cpu", () => RecordCpuAsync(target)),
                ("gpu", () => RecordGpuAsync(target)),
            })
            {
                byte[]? pixels = null;
                string result;
                try
                {
                    pixels = await capture();
                    result = pixels is null ? "no frame" : Measure(pixels, washedGray);
                }
                catch (Exception ex)
                {
                    result = $"failed: {ex.GetType().Name}: {ex.Message}";
                }

                if (pixels is null || MeasureCounts(pixels, washedGray).Verdict != "OK")
                {
                    recordFailures++;
                }

                Console.WriteLine($"{name,-12} {white,-10} {label,-8} {result}");
            }
        }
        finally
        {
            PostMessage(hwnd, WmClose, 0, 0);
            await Task.Delay(500);
        }
    }

    if (!recordedHdr)
    {
        Console.WriteLine("No display in HDR mode: nothing to check. Turn on Use HDR (Win+Alt+B) and run again.");
        return 2;
    }

    Console.WriteLine(recordFailures == 0 ? "PASS: every recording session kept gray 64." : $"FAIL: {recordFailures} recording session(s) washed out or unreadable.");
    return recordFailures == 0 ? 0 : 1;
}
var failures = 0;
var reproduced = 0;
var sawHdr = false;

Console.WriteLine($"{"case",-12} {"SDR white",-10} {"8-bit WGC",-28} {"ScreenCaptureService",-28} {"ms",5}");
foreach (var name in cases)
{
    var ownWindow = name is SwapChainWindow.Fp16Case or SwapChainWindow.Bgra8Case;
    // A token in the page title marks the window this run opened, so no other window is captured or closed.
    var title = ownWindow ? null : $"HDR Capture Repro [{name}] {Guid.NewGuid():N}";
    var hwnd = title is null
        ? await SwapChainWindow.OpenAsync(name)
        : await OpenPageAsync(browser, pageUri, name, title);
    if (hwnd == 0)
    {
        Console.WriteLine($"{name,-12} window did not appear");
        failures++;
        continue;
    }

    try
    {
        await Task.Delay(1500); // let the trigger decode and the window present
        var target = CaptureTarget.Window(hwnd);
        var scale = HdrCaptureFormat.SdrWhiteScaleFor(target);
        if (scale is null)
        {
            Console.WriteLine($"{name,-12} {"SDR",-10} skipped: the window is not on a display in HDR mode");
            continue;
        }

        sawHdr = true;
        var washedGray = WashedOutGray(scale.Value);
        // A cold browser start can take a few seconds to draw the page; until then neither gray shows.
        var beforePixels = CaptureBgra8(hwnd);
        for (var attempt = 0; attempt < 3 && MeasureCounts(beforePixels, washedGray).Verdict == "unclear"; attempt++)
        {
            await Task.Delay(1000);
            beforePixels = CaptureBgra8(hwnd);
        }

        var before = Measure(beforePixels, washedGray);
        var shouldWashOut = name is not ("none" or "p3css" or SwapChainWindow.Bgra8Case);
        var baseline = MeasureCounts(beforePixels, washedGray).Verdict;
        if (baseline == "unclear")
        {
            // The page never showed (the browser was slow or put it elsewhere): nothing to judge.
            Console.WriteLine($"{name,-12} {scale.Value.ToString("0.00", CultureInfo.InvariantCulture),-10} {before,-28} skipped: the page did not show in the window");
            continue;
        }

        if (baseline == "WASHED OUT")
        {
            reproduced++;
        }

        var timer = Stopwatch.StartNew();
        var afterPixels = (await service.CaptureAsync(target)).BgraPixels;
        timer.Stop();
        var after = Measure(afterPixels, washedGray);
        if (MeasureCounts(afterPixels, washedGray).Verdict != "OK")
        {
            failures++;
        }

        var white = scale.Value.ToString("0.00", CultureInfo.InvariantCulture);
        var note = shouldWashOut && baseline != "WASHED OUT" ? "  not triggered" : string.Empty;
        Console.WriteLine($"{name,-12} {white,-10} {before,-28} {after,-28} {timer.ElapsedMilliseconds,5}{note}");
    }
    catch (Exception ex)
    {
        // A capture that throws (no frame before the timeout, for example) fails this case only.
        Console.WriteLine($"{name,-12} capture failed: {ex.GetType().Name}: {ex.Message}");
        failures++;
    }
    finally
    {
        if (title is null || WindowTitle(hwnd).StartsWith(title, StringComparison.Ordinal))
        {
            PostMessage(hwnd, WmClose, 0, 0);
            await Task.Delay(800);
        }
    }
}

if (!sawHdr)
{
    Console.WriteLine("No display in HDR mode: nothing to check. Turn on Use HDR (Win+Alt+B) and run again.");
    return 2;
}

if (failures == 0 && reproduced == 0)
{
    Console.WriteLine("INCONCLUSIVE: no case washed out the old 8-bit capture, so the fix was not exercised.");
    return 2;
}

Console.WriteLine(failures == 0 ? "PASS: every ScreenCaptureService capture kept gray 64." : $"FAIL: {failures} case(s) washed out or unreadable.");
return failures == 0 ? 0 : 1;

// The gray the #404040 field reads in a washed-out capture: gray 64 brightened by the SDR white scale
// in linear light and clamped. At 80 nits (scale 1.0) it stays 64 and the bug cannot be seen.
static byte WashedOutGray(float sdrWhiteScale)
{
    var linear = 64 / 255.0 <= 0.04045 ? 64 / 255.0 / 12.92 : Math.Pow(((64 / 255.0) + 0.055) / 1.055, 2.4);
    return ScRgbConverter.EncodeSrgb(linear * sdrWhiteScale);
}

static (int Gray64, int Washed, string Verdict) MeasureCounts(byte[] bgra, byte washedGray)
{
    int n64 = 0, nWashed = 0;
    for (var i = 0; i < bgra.Length; i += 4)
    {
        if (bgra[i] == bgra[i + 1] && bgra[i] == bgra[i + 2])
        {
            if (bgra[i] == 64) n64++;
            else if (bgra[i] == washedGray) nWashed++;
        }
    }

    var verdict = n64 > 4 * nWashed && n64 > 1000 ? "OK" : nWashed > 4 * n64 && nWashed > 1000 ? "WASHED OUT" : "unclear";
    return (n64, nWashed, verdict);
}

static string Measure(byte[] bgra, byte washedGray)
{
    var (n64, nWashed, verdict) = MeasureCounts(bgra, washedGray);
    return $"{verdict} (64:{n64} {washedGray}:{nWashed})";
}

// The capture ScreenCaptureService made before the fix: an 8-bit frame pool, read as-is.
static byte[] CaptureBgra8(nint hwnd)
{
    var (d3d, device) = WgcInterop.GetSharedDevice();
    var item = WgcInterop.CreateCaptureItemForWindow(hwnd);
    using var pool = Windows.Graphics.Capture.Direct3D11CaptureFramePool.CreateFreeThreaded(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
    using var session = pool.CreateCaptureSession(item);
    WgcInterop.TryConfigureSession(session, includeCursor: false);
    using var arrived = new ManualResetEventSlim();
    byte[]? pixels = null;
    pool.FrameArrived += (p, _) =>
    {
        using var frame = p.TryGetNextFrame();
        if (frame is null || pixels is not null) return;
        using var texture = WgcInterop.GetTextureFromFrame(frame);
        var desc = texture.Description;
        using var staging = d3d.CreateTexture2D(new Texture2DDescription
        {
            Width = desc.Width, Height = desc.Height, MipLevels = 1, ArraySize = 1, Format = desc.Format,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read,
        });
        var context = d3d.ImmediateContext;
        context.CopyResource(staging, texture);
        var mapped = context.Map(staging, 0, MapMode.Read);
        var rowBytes = (int)desc.Width * 4;
        var result = new byte[rowBytes * (int)desc.Height];
        for (var row = 0; row < desc.Height; row++)
        {
            Marshal.Copy(mapped.DataPointer + (row * (int)mapped.RowPitch), result, row * rowBytes, rowBytes);
        }

        context.Unmap(staging, 0);
        pixels = result;
        arrived.Set();
    };
    session.StartCapture();
    return arrived.Wait(4000) && pixels is not null ? pixels : throw new TimeoutException("No 8-bit frame arrived.");
}

static async Task<byte[]?> RecordCpuAsync(CaptureTarget target)
{
    using var session = new ContinuousCaptureSession(target, null, 30, includeCursor: false);
    byte[]? latest = null;
    session.FrameArrived += frame => Volatile.Write(ref latest, (byte[])frame.BgraPixels.Clone());
    session.Start();
    await Task.Delay(2000);
    session.Stop();
    return Volatile.Read(ref latest);
}

static async Task<byte[]?> RecordGpuAsync(CaptureTarget target)
{
    using var session = new GpuCaptureSession(target, null, 30, includeCursor: false);
    session.Initialize();
    session.Start();
    await Task.Delay(2000);
    var pixels = session.ReadLatestFrame();
    session.Stop();
    return pixels;
}

static async Task<nint> OpenPageAsync(string browser, string pageUri, string trigger, string title)
{
    // The page appends what follows the slash in its URL fragment to its title (see hdr-capture-repro.html).
    var token = title[(title.LastIndexOf(' ') + 1)..];
    Process.Start(new ProcessStartInfo($"{browser}.exe", $"--new-window \"{pageUri}#{trigger}/{token}\"") { UseShellExecute = true });
    for (var attempt = 0; attempt < 60; attempt++)
    {
        await Task.Delay(250);
        var found = FindWindows(title).FirstOrDefault();
        if (found != 0)
        {
            return found;
        }
    }

    return 0;
}

static List<nint> FindWindows(string titlePrefix)
{
    var found = new List<nint>();
    EnumWindows((h, _) =>
    {
        if (IsWindowVisible(h) && WindowTitle(h).StartsWith(titlePrefix, StringComparison.Ordinal))
        {
            found.Add(h);
        }

        return true;
    }, 0);
    return found;
}

static string WindowTitle(nint hwnd)
{
    var title = new StringBuilder(256);
    GetWindowText(hwnd, title, title.Capacity);
    return title.ToString();
}

static partial class Program
{
    private const uint WmClose = 0x0010;

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(nint value);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(nint hwnd, uint message, nint wParam, nint lParam);
}
