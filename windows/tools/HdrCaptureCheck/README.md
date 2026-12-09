# HdrCaptureCheck

End-to-end check for washed-out screenshots on Windows displays in HDR mode (issue #718).

On an HDR display, Windows composes the desktop in scRGB, where SDR content sits at
`SDR white level / 80 nits` (2.70 at 216 nits). A Windows.Graphics.Capture frame pool in
`B8G8R8A8UIntNormalized` normally divides that back out, but not for a Chromium window (Chrome,
Edge) that is showing wide-gamut or HDR content: such a window presents through an FP16 swap
chain, and its 8-bit capture is clamped instead. Every tone comes out brightened by the SDR
white factor in linear light, and everything above about gray 164 clips to white.
`ScreenCaptureService` therefore captures FP16 on HDR displays and converts with
`ScRgbConverter`.

The tool opens `hdr-capture-repro.html` in a new browser window once per case, captures the
window twice and counts the page's `#404040` background (gray 64):

| Column | Capture |
| --- | --- |
| 8-bit WGC | a plain `B8G8R8A8` frame pool, what `ScreenCaptureService` did before the fix |
| ScreenCaptureService | the real service |

64 means correct. Washed out is gray 64 brightened by the display's SDR white scale in linear light:
104 at 216 nits, about 90 at 160 nits. The tool works out that gray from the display's setting. At
80 nits (scale 1.0) the bug cannot be seen, so the run ends `INCONCLUSIVE`.

Two cases open no browser. `fp16window` is a window of the tool itself that presents gray 64
through an `R16G16B16A16_FLOAT` swap chain in scRGB, as Chromium does for wide-gamut content;
`bgra8window` presents the same gray through a `B8G8R8A8_UNORM` swap chain. The FP16 window
washes out in the 8-bit capture too, so the bug is in Windows.Graphics.Capture, not in Chromium.

## Needs

- Windows 11 with a display in HDR mode (**Settings → System → Display → Use HDR**, or
  Win+Alt+B). Without one the tool prints a note and exits with 2.
- Chrome or Edge for the browser cases. Firefox is not affected and does not reproduce.
  `--cases fp16window,bgra8window` needs no browser.
- A desktop session: browser windows open and close during the run.

## Build and run

From the repository root. The tool is not in `TinyClips.Windows.slnx`.

```powershell
dotnet build windows\tools\HdrCaptureCheck\HdrCaptureCheck.csproj -c Debug -p:Platform=x64
windows\tools\HdrCaptureCheck\bin\x64\Debug\net11.0-windows10.0.26100.0\win-x64\HdrCaptureCheck.exe
windows\tools\HdrCaptureCheck\bin\x64\Debug\net11.0-windows10.0.26100.0\win-x64\HdrCaptureCheck.exe --browser msedge
```

| Option | |
| --- | --- |
| `--browser chrome\|msedge` | browser to open the page in (default `chrome`) |
| `--cases a,b` | cases to run (default `none,p3img,hdrimg,p3canvas,fp16window,bgra8window`; also `webgpu`, `p3css`) |
| `--demo` | show the bug instead of checking it (below) |
| `--record` | check the recording sessions instead (issue #728, below) |

Exit codes: 0 when every `ScreenCaptureService` capture kept gray 64 and at least one case washed
out the old 8-bit capture, 1 when a `ScreenCaptureService` capture did not keep gray 64, and 2 for a
usage error, no display in HDR mode, or no case that reproduced the bug (`INCONCLUSIVE`). A case whose
window is on an SDR display is skipped, and a trigger that did not wash out the old capture (WebGPU
unavailable, for example) is marked `not triggered`. A case whose page never showed in the window is
skipped. A capture that throws fails that case only. Only windows the tool opened are captured and
closed.

Example output on a display at 216 nits SDR white:

```text
case         SDR white  8-bit WGC                    ScreenCaptureService            ms
none         2.70       OK (64:915101 104:16)        OK (64:915111 104:16)         2143
p3img        2.70       WASHED OUT (64:2 104:905576) OK (64:906541 104:16)         2410
hdrimg       2.70       WASHED OUT (64:2 104:905572) OK (64:905581 104:16)         2407
p3canvas     2.70       WASHED OUT (64:2 104:905576) OK (64:905585 104:53)         2403
fp16window   2.70       WASHED OUT (64:4 104:361390) OK (64:361390 104:0)            40
bgra8window  2.70       OK (64:361388 104:2)         OK (64:361390 104:0)            43
PASS: every ScreenCaptureService capture kept gray 64.
```

The browser cases take about two seconds because the window capture waits for a second frame,
and a static page does not present one; the swap chain windows present every frame.

## Record

`--record` checks the recording sessions (issue #728) against the two swap chain windows. Each
window is recorded for about two seconds by `ContinuousCaptureSession` (CPU video, GIF and
scrolling capture) and by `GpuCaptureSession` (GPU video), and the last frame of each must keep
gray 64. On an HDR display both sessions capture FP16 and convert to SDR on the GPU with
`ScRgbToSdrConverter`. Exit codes: 0 when every session kept gray 64, 1 when one did not, 2 when
no display is in HDR mode.

Expected output on a display at 216 nits SDR white (pixel counts depend on the window size):

```text
case         SDR white  session  result
fp16window   2.70       cpu      OK (64:361390 104:0)
fp16window   2.70       gpu      OK (64:361390 104:0)
bgra8window  2.70       cpu      OK (64:361390 104:0)
bgra8window  2.70       gpu      OK (64:361390 104:0)
PASS: every recording session kept gray 64.
```

## Demo

```powershell
windows\tools\HdrCaptureCheck\bin\x64\Debug\net11.0-windows10.0.26100.0\win-x64\HdrCaptureCheck.exe --demo
```

Opens the two swap chain windows, which look the same on screen, and a viewer. **Capture both
windows** captures each with an 8-bit frame pool and with `ScreenCaptureService` and shows the four
results side by side with the gray they read: 104 (washed out) for the FP16 window's 8-bit
capture, 64 for the rest. Useful for showing the bug, or recording it for a bug report. Closing
the viewer closes the test windows. No browser needed.

## Manual repro

Open `hdr-capture-repro.html` in Chrome or Edge on a Windows display in HDR mode. Take a
screenshot with any tool built on Windows.Graphics.Capture (an unfixed build of Tiny Clips, for
example) with no trigger, then with **P3 image** on, and drop each screenshot on the page's
analyser. A trigger in a background tab of the same window keeps the whole window affected until
that tab is closed.

| Trigger | Chrome | Edge | Firefox |
| --- | --- | --- | --- |
| none | OK | OK | OK |
| CSS `color(display-p3 …)` | OK | OK | OK |
| `<img>` tagged Display P3 (cICP) | washed out | washed out | OK |
| `<img>` tagged BT.2020 PQ (cICP) | washed out | washed out | OK |
| 2D canvas, `colorSpace: 'display-p3'` | washed out | washed out | OK |
| WebGPU `rgba16float`, extended tone mapping | washed out | washed out | OK |

Measured with Chrome 158.0.8127.107, Edge 158.0.4370.45 and Firefox 161.0.1 on Windows 11 26H2.
macOS (Chrome 158, MacBook Pro XDR display) is not affected.
