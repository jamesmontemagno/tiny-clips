# Retina Display & HiDPI Capture

This document explains how TinyClips handles Retina (HiDPI) displays across screenshot, video, and GIF capture — the problems we encountered and the solutions we landed on.

## Background: Points vs Pixels on macOS

macOS uses a **point-based coordinate system** for window layout. On a standard (1×) display, 1 point = 1 pixel. On a Retina (2×) display, 1 point = 2×2 pixels = 4 physical pixels. The ratio is exposed as `NSScreen.backingScaleFactor`.

| Concept | Example (2× Retina) |
|---------|---------------------|
| Point dimensions | 150 × 200 pt |
| Pixel dimensions | 300 × 400 px |
| Scale factor | 2.0 |

All AppKit/SwiftUI layout, `NSScreen.frame`, `NSWindow.frame`, and `SCWindow.frame` are in **point coordinates**. Pixel coordinates only matter when configuring capture output buffers and writing image/video files.

## Pinned screenshots

At **1:1**, a pin maps each image pixel to one backing pixel on the current display. Large
images scroll at native size instead of shrinking to fit.

TinyClips always excludes pinned screenshots from its capture filters. With **Include Tiny Clips in
capture** enabled, a live macOS display stream includes only the eligible TinyClips windows known
when the stream starts. ScreenCaptureKit's application-exclusion filter takes explicit window
exceptions; TinyClips uses that list so that a pin opened after recording starts stays out of the
stream. Other new TinyClips windows won't enter that running stream either. Windows applies capture
exclusion to each pin's window instead.

## ScreenCaptureKit Coordinate Spaces

`SCStreamConfiguration` has four key properties:

| Property | Unit | Purpose |
|----------|------|---------|
| `sourceRect` | **Points** | Region of the display to capture (in display-local coordinates, Y-down) |
| `width` | **Pixels** | Width of the output image/video buffer |
| `height` | **Pixels** | Height of the output image/video buffer |
| `scalesToFit` | Boolean | How `sourceRect` maps to the output buffer |

### `scalesToFit` behavior

- **`false`** — The framework captures at the display's native pixel density. If `sourceRect` is 150×200 pt on a 2× display, and `width`/`height` are 300×400 px, you get a 1:1 native-resolution capture. The output buffer is filled with the exact pixels that exist on screen. If the output dimensions don't match the native pixel count, the capture is **clipped or padded** rather than resampled.

- **`true`** — The framework captures `sourceRect` and **resamples** it to fill the output buffer dimensions. This guarantees the entire output buffer is filled with content (no blank space), but the capture may be upscaled or downscaled.

### Critical difference: `SCScreenshotManager` vs `SCStream`

| API | Best `scalesToFit` | Why |
|-----|-------------------|-----|
| `SCScreenshotManager.captureImage()` | **`false`** | Native pixel capture. With `true`, we observed 1× rasterization upscaled to 2× — causing blur. |
| `SCStream` (video/GIF) | **`true`** | Streaming requires the buffer to be completely filled every frame. With `false`, window/screen captures can produce blank margins when the sourceRect doesn't perfectly align with the output buffer grid. |

This difference is the core of our solution.

## CaptureRegion: The Shared Model

All capture modes start with a `CaptureRegion` struct:

```swift
struct CaptureRegion: Sendable {
    let sourceRect: CGRect    // Always in POINTS (display-local, Y-down)
    let displayID: CGDirectDisplayID
    let scaleFactor: CGFloat  // Screen's backingScaleFactor

    var pixelWidth: Int {
        max(1, Int((sourceRect.width * scaleFactor).rounded()))
    }

    var pixelHeight: Int {
        max(1, Int((sourceRect.height * scaleFactor).rounded()))
    }
}
```

**Key invariants:**
- `sourceRect` is always in point coordinates — never multiply by scale factor.
- `scaleFactor` starts as the `NSScreen.backingScaleFactor` where the region was selected, but is **provisional** — it is replaced by ScreenCaptureKit's authoritative value at capture time (see below).
- `sourceRect` is always **snapped to whole device pixels** via `pixelAligned()` before capture.
- `pixelWidth` / `pixelHeight` are derived computed properties using consistent `.rounded()` rounding.

### `sourceRect` cropping resamples — capture full, then crop

The **Screenshot Region** shortcut without a countdown and **Freeze before selecting** with
a countdown take native display images before activating the selector. The overlay, magnifier
and final crop use the same display ID, content bounds and ScreenCaptureKit scale. Snapping
can use current window boundaries but never substitutes live pixels for the frozen crop.
Before cropping, the selected display must still exist at its original position and size,
even if a smaller screen or window area would fit inside the frozen image.
The crop is detached from the full image before delivery so recovery cannot retain unrelated pixels.

**`SCStreamConfiguration.sourceRect` is not a lossless crop.** Even with a perfectly pixel-aligned rect, a buffer size that exactly matches `size × pointPixelScale`, and `scalesToFit = false`, ScreenCaptureKit still runs the frame through a resampling transform.

Measured on a 2× display, capturing an identical 800 × 602 px region four ways (reproducible byte-for-byte across runs):

| Path | Sharpness (mean gradient) | Match vs. truth |
|------|--------------------------|-----------------|
| Fractional `sourceRect`, rounded buffer | 5.031 | size mismatch |
| Pixel-aligned `sourceRect` | 4.992 | 86.2% pixels identical |
| Pixel-aligned, `scalesToFit = true` | 4.992 | 86.2% pixels identical |
| **Full-display capture + `CGImage.cropping(to:)`** | **5.242** | ground truth |

The `sourceRect` path loses roughly 5% of gradient energy and changes ~14% of pixels. `scalesToFit` makes no difference at all — both variants produced identical images. This is the actual cause of soft region screenshots.

Window screenshots were unaffected because `SCContentFilter(desktopIndependentWindow:)` re-renders the window's own layer tree into the requested buffer instead of resampling the composited display. They still get pixel-aligned dimensions so the output size is predictable, but sharpness was never the issue there.

So `ScreenshotCapture.captureImage(region:)` captures the **entire display** at native resolution and then crops with `CGImage.cropping(to:)`, which is a pure pixel copy. The extra cost is one full-display buffer (~21 MB at 2880 × 1800) held briefly, which is fine for a one-shot screenshot. Video and GIF still use `sourceRect` because per-frame full-display capture would be far too expensive.

### `pointPixelScale`, not `backingScaleFactor`

`NSScreen.backingScaleFactor` describes the render framebuffer; `SCContentFilter.pointPixelScale` is what ScreenCaptureKit will actually hand back. `CaptureRegion.resolvingPixelScale(from:)` adopts the filter's value and re-snaps to that grid, so the buffer request can never disagree with the source. On a normal Retina display the two agree and the call is a no-op.

Note that macOS's own `screencapture` (⇧⌘4) and ScreenCaptureKit can disagree on output size for **scaled** display modes. Example from a MacBook Air with a 2560 × 1600 panel:

| Value | Result |
|-------|--------|
| Physical panel | 2560 × 1600 px |
| `NSScreen.frame` | 1440 × 900 pt |
| `pointPixelScale` / `backingScaleFactor` | 2.0 (they agree) |
| ScreenCaptureKit output | 2880 × 1800 px (the framebuffer) |
| Built-in `screencapture` output | 2560 × 1600 px (the panel) |

macOS renders the UI at 2× into a 2880 × 1800 framebuffer, then the display engine scales that down to the 2560 × 1600 panel. TinyClips captures the framebuffer, so its screenshots are *larger and carry more detail* than the built-in tool's. This size difference is expected and is not a quality problem.

### Clipboard image density

Saved PNG, JPEG, and WebP screenshots include resolution metadata derived from ScreenCaptureKit's
authoritative point-to-pixel scale (72 DPI at 1×, 144 DPI at 2×). Clipboard copies publish both PNG
and TIFF representations with the same logical point size. This keeps a 2× capture sharp while
preventing apps that honor image density from inserting it at twice its on-screen dimensions.

### Pixel alignment

Region selections come from raw mouse coordinates, so `sourceRect` is almost always fractional in point space. A `minX` of `412.3 pt` on a 2× display lands at pixel `824.6`, and a fractional size such as `100.25 pt → 201 px` implies an effective scale of 2.005 rather than 2.0. That produced off-by-one output dimensions and a size readout that disagreed with the saved file.

`CaptureCoordinateMath.pixelAlignedRect(_:scaleFactor:)` converts the rect into pixel space, rounds all four edges to integers, and converts back to points. `CaptureRegion.pixelAligned()` wraps it and is idempotent, a no-op on 1× displays with integral rects, and clamps to a minimum of one device pixel. It is applied at every region creation site (`RegionSelector`, `CaptureRegion.fullScreen`, `CaptureManager.captureRegion(for:)`) and again after the scale is resolved at capture time.

The resulting invariant is that `sourceRect.origin × scaleFactor` and `sourceRect.size × scaleFactor` are always exact integers, so region dimensions are predictable and the crop lands on whole pixels.

### Keyboard region selection

The region overlay's virtual crosshair and keyboard selection use integer, display-local
ScreenCaptureKit pixel edges. Arrow keys move one such edge; Shift+Arrow moves ten. Space anchors
the first corner. Press Space again or click to set the second corner. Escape cancels. The
coordinate readout uses capture pixels, not necessarily panel pixels in scaled display modes.
Keyboard edges map directly back to the capture point grid and do not pass through the mouse
boundary heuristic, which maps the last pointer pixel to the outer display edge. Clicking without
moving the pointer preserves any arrow-key adjustments to the crosshair.

**Command** slows the pointer. A cursor warp can only land on a whole AppKit point, so the
picker keeps the remaining capture-pixel offset for that display and scale. Clicks and the
first keyboard action use the same adjusted location, even while the picker waits for pixel
coordinates. If a live magnifier resolves a different capture scale during a drag, the picker
converts the anchor, pointer, corner and rectangle edges together. Frozen selection starts
with the capture scale already known.

During a drag, **Space** moves the displayed rectangle. Releasing Space or the mouse button
does not fit the rounded dimensions to the aspect ratio again. The two magnifiers avoid
each other and the selected corners; only the primary is shown if both cannot fit.

Keyboard selections, mouse drags, and snapped regions complete immediately by default. Turn on
**Confirm region selection** in Settings → Capture Behavior to review the region and press
Return to confirm. The setting does not affect capture output preferences, countdowns, or Agent
Control, whose region commands already accept exact physical-pixel rectangles.

### How regions are created

| Source | Origin | Y direction |
|--------|--------|-------------|
| Region selector drag | View → window → screen → display-local | Converted to Y-down |
| Full screen | `(0, 0, screen.frame.width, screen.frame.height)` | Already display-local |
| Window only | Window backing surface | No display offset in the stream; pointer coordinates use the live window bounds |
| Window area | Visible window bounds clipped to the display with largest overlap | Fixed display-local region; overlays inside the area remain visible |

## Screenshot Capture

```
User selects 150×200 pt region on 2× display
→ sourceRect = (x, y, 150, 200) in points, snapped to whole device pixels
→ scaleFactor resolved from SCContentFilter.pointPixelScale
→ SCStreamConfiguration: sourceRect = the full display, width/height = full display in pixels,
  scalesToFit = false
→ SCScreenshotManager.captureImage() → CGImage(2880×1800)
→ CaptureCoordinateMath.cropPixelRect(...) → CGImage.cropping(to:) → CGImage(300×400)
→ Saved as PNG/JPEG at 72 DPI (standard)
```

The crop rect is clamped to the captured image. If it ends up empty — the display geometry changed between selection and capture — `captureImage(region:)` throws `CaptureError.regionCropFailed` rather than falling back to the full frame, which would otherwise save or OCR the entire desktop.

### Why `scalesToFit = false` for screenshots

Because the request now covers the whole display, `scalesToFit` should be a no-op — but `true` still invites a resample when the buffer size and source disagree by a rounding step. `false` tells the framework to pull pixels directly from the display's backing store at native resolution. (For the old `sourceRect` crop path, `scalesToFit` made no measurable difference at all; both settings produced byte-identical, equally soft output.)

### Window screenshots

Window screenshots use `SCContentFilter(desktopIndependentWindow:)` which captures the window's own backing store. The scale factor is determined by finding which screen most overlaps the window:

```swift
let sourceRect = CaptureCoordinateMath.pixelAlignedRect(
    CGRect(origin: .zero, size: window.frame.size),
    scaleFactor: scaleFactor
)
config.sourceRect = sourceRect                                          // points
config.width  = Int((sourceRect.width * scaleFactor).rounded())         // pixels
config.height = Int((sourceRect.height * scaleFactor).rounded())        // pixels
config.scalesToFit = false
```

### Window recordings

**Window only** uses a desktop-independent window filter for video, GIF, and Studio. At start or
restart the app checks that the selected window and its owner are still available. The output
uses the full window size and the filter's pixel scale. The stream leaves `sourceRect` unset,
ignores shadows and display clipping, and follows the window without recording other windows.
Pointer and click positions are relative to the window at the time of the event, not at Stop.

### Window-area capture

Window area is distinct from isolated window capture: it selects the display with the
largest overlap, clips the visible window bounds to that display, and captures that fixed
display-local region from the live screen after the picker closes. The crop can contain unrelated
windows, menus, or other visible overlays inside its bounds, and does not move if the selected
window moves. The same geometry is used for Window-area video/GIF recording.

### No custom DPI metadata

We intentionally save screenshots at standard 72 DPI (the CGImage default). Writing `72 × scaleFactor` DPI was considered but removed because:
- It made `NSImage.size` report point dimensions instead of pixel dimensions, confusing the editor's display logic.
- macOS Preview and other viewers already handle Retina screenshots correctly.
- The pixel data itself is the full native resolution — DPI metadata only affects how viewers interpret the "intended display size."

## Video Capture

```
User selects 150×200 pt region on 2× display
→ sourceRect = (x, y, 150, 200) in points
→ pixelWidth = 300, pixelHeight = 400
→ SCStreamConfiguration: sourceRect=(x,y,150,200), width=300, height=400, scalesToFit=true
→ SCStream delivers CMSampleBuffers at 300×400
→ AVAssetWriter configured with width=300, height=400
→ Saved as .mp4 (H.264)
```

### Why `scalesToFit = true` for video

`SCStream` delivers frames continuously. With `scalesToFit = false`, we encountered blank margins/padding in the output when capturing full screens or windows. This happens because the sourceRect-to-buffer mapping is strict: any sub-pixel misalignment or rounding difference leaves unfilled regions in the buffer. `scalesToFit = true` ensures the entire source region is resampled to exactly fill the output buffer, eliminating blank space.

For video, the resampling is acceptable because:
- The output is already at full pixel resolution (300×400 for a 150×200 pt region on 2×).
- Any resampling is a near-identity transform (source and destination are nearly the same size).
- Video compression (H.264) introduces its own artifacts that dwarf any sub-pixel resampling.

### AVAssetWriter dimensions

The `AVAssetWriter` video input is configured with `region.pixelWidth` and `region.pixelHeight` — the same computed properties used by `SCStreamConfiguration`. This ensures the SCStream output buffer dimensions exactly match what the writer expects.

## GIF Capture

```
User selects 150×200 pt region on 2× display
→ sourceRect = (x, y, 150, 200) in points
→ pixelWidth = 300, pixelHeight = 400
→ SCStreamConfiguration: sourceRect=(x,y,150,200), width=300, height=400, scalesToFit=true
→ SCStream delivers CGImage frames at 300×400
→ Frames optionally downscaled to maxWidth (default 640px)
→ Saved as .gif via ImageIO
```

GIF uses `scalesToFit = true` for the same reasons as video — the SCStream needs to fill the buffer completely. The `maxWidth` setting independently controls final GIF dimensions for file size management.

## Editor Display: Preventing Upscale Blur

The screenshot editor displays the captured image in a resizable window. Without capping, a 300×400 pixel image on a 2× display would be scaled to fill a ~700×500 pt editor window — a 2.3× upscale that visibly blurs the image.

The `displaySize(in:)` method caps the display to native pixel mapping:

```swift
let screenScale = NSScreen.main?.backingScaleFactor ?? 2.0
let maxWidth = min(containerSize.width * 0.95, imagePixelSize.width / screenScale)
let maxHeight = min(containerSize.height * 0.95, imagePixelSize.height / screenScale)
```

On a 2× display, a 300×400 px image displays at most 150×200 **points** — exactly 1:1 pixel mapping where each image pixel maps to exactly one physical display pixel. The image appears sharp at its native size rather than being stretched to fill the window.

## Region Selector Labels

During region selection, the dimension label adapts to the display:

- **Retina (scale ≠ 1×):** `150 × 200 pt · 300 × 400 px` — shows both point size (what you're dragging on screen) and pixel size (what you'll get in the file).
- **Standard (scale = 1×):** `150 × 200` — no distinction needed since points = pixels.

Press **M** before or during a region drag to toggle a magnified pixel grid and the snapped,
half-open crop edge. The picker excludes itself and the pointer from the preview, preserves the
capture's application exclusions, and keeps eligible Tiny Clips windows when inclusion is enabled.
While enabled, it streams the full display at native resolution at a limited frame rate and copies only
the small sample around the pointer: a small `sourceRect` would resample those pixels. The selected
scale comes from the stream's `pointPixelScale`; the stream stops when toggled off or the picker
loses focus. Screenshots and recordings capture the live desktop later, so their content may
have changed since the preview. Video and GIF retain their existing resampling/encoder behavior.

## Summary Table

| Aspect | Screenshot | Video | GIF |
|--------|-----------|-------|-----|
| `sourceRect` | Points | Points | Points |
| `width`/`height` | Pixels via `pixelWidth`/`pixelHeight` | Pixels via `pixelWidth`/`pixelHeight` | Pixels via `pixelWidth`/`pixelHeight` |
| `scalesToFit` | `false` | `true` | `true` |
| API | `SCScreenshotManager` | `SCStream` | `SCStream` |
| Output resolution | Native pixel (e.g. 300×400) | Native pixel (e.g. 300×400) | Native pixel, optionally capped by `maxWidth` |
| DPI metadata | 72 (default) | N/A (video) | N/A (GIF) |
| Editor display | Capped at 1:1 pixel mapping | AVPlayer (native) | AVPlayer (native) |

## Pitfalls We Avoided

1. **Putting pixel coordinates in `sourceRect`** — Causes the capture region to be offset and oversized. ScreenCaptureKit expects points.

2. **Using `scalesToFit = true` for screenshots** — `SCScreenshotManager` rasterizes at 1× then upscales, producing blurry captures on Retina.

3. **Using `scalesToFit = false` for video/GIF streams** — `SCStream` leaves blank margins when the sourceRect doesn't perfectly tile into the pixel grid.

4. **Inconsistent pixel rounding** — Using `Int()` truncation in some places and `.rounded()` in others could produce 1px differences between SCStream config and AVAssetWriter config. Now all pixel dimensions use `.rounded()` via `CaptureRegion.pixelWidth`/`pixelHeight`.

5. **Writing custom DPI to screenshots** — Setting 144 DPI on a 2× capture makes `NSImage.size` return point dimensions, which confused the editor's display sizing and didn't help external viewers.

6. **Upscaling small captures in the editor** — Scaling a 300×400 px image to fill a 700×500 pt window (1400×1000 backing pixels) causes visible blur. Capping at `pixelSize / scaleFactor` ensures 1:1 pixel display.
