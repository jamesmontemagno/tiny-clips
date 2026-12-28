# DPI & Coordinates on Windows

Tiny Clips for Windows captures pixels, but Windows describes most UI geometry in
**device-independent pixels (DIPs)**. Getting crisp captures on high-DPI and mixed-DPI
multi-monitor setups requires being deliberate about which coordinate space each value is in.
This is the Windows analogue of the macOS *points vs. pixels* / retina capture document.

## The two coordinate spaces

| Space | Unit | Where it shows up |
| --- | --- | --- |
| **Physical / pixels** | Raw device pixels | `Windows.Graphics.Capture` frames, `HMONITOR` bounds from `GetMonitorInfo`, the BGRA buffers we encode |
| **Logical / DIPs** | 1 DIP = 1/96 inch | WinUI layout, `AppWindow`/`DisplayArea` positions, pointer events, `RasterizationScale` |

The conversion factor is the monitor's **scale factor** (`RasterizationScale`, e.g. `1.0`,
`1.25`, `1.5`, `2.0`). On a 150% display, a 100‑DIP overlay is 150 physical pixels wide.

> **Rule of thumb:** capture buffers and Win32 cursor positions use **physical pixels**.
> WinUI layout and routed pointer events use **DIPs**. Convert only at the boundary.

## Per-monitor DPI awareness

The app runs **Per-Monitor-V2** DPI aware (the WinUI 3 default). Consequences:

- Each monitor can have a different scale factor; a window's effective scale changes when it
  moves between monitors (`AppWindow`/`XamlRoot` `RasterizationScale` updates).
- `DisplayArea.GetFrom...` returns **physical-pixel** `WorkArea`/`OuterBounds` rectangles. We use
  these to place full-screen overlays (region select, screen/window pickers) so they line up
  exactly with the capture, then size their *content* in DIPs via the window's rasterization scale.
- Graphics.Capture always delivers **physical** frames at the monitor's true resolution,
  independent of scale factor — so screenshots are pixel-perfect regardless of display scaling.

## Pinned screenshots

Pinned screenshots use **1:1** to map each image pixel to one pixel on the current display. The
image's WinUI size is its pixel size divided by the current rasterization scale. Moving the pin
between displays refits the viewport to the new work area, even when the scales match. Images
larger than the work area scroll without resampling.

## Region capture

The floating capture picker and recording setup panels remeasure their XAML content when
`XamlRoot.RasterizationScale` changes and resize their native windows in physical pixels.
The picker also rebuilds its rounded clipping region at the new scale. Work-area clamping
waits until the user drops the panel so they can drag across the monitor boundary.

Graphics.Capture targets a whole monitor (or window); a *region* is the monitor frame cropped
to a sub-rectangle. The pipeline:

1. The borderless region-select overlay covers the monitor using its **physical** `OuterBounds`.
   Its client area fills those bounds so WinUI pointer coordinates and the backdrop share the same origin.
2. A mouse press uses its event position, converted once to the nearest physical pixel using
   `RasterizationScale`. Mouse moves and cursor warps use integer desktop pixels minus the
   monitor origin. Converting those pixels to DIPs and back can sample a neighboring pixel.
   Touch and pen retain fractional positions: pixel sampling floors them and crop boundaries
   round independently. The crop is a half-open, monitor-relative `PixelRect`.
3. `ContinuousCaptureSession` / `ScreenCaptureService` crop the BGRA frame to that `PixelRect`
   honouring the frame's `RowPitch` (stride ≥ width × 4; never assume they're equal).

Because the crop is computed in pixels against a pixel frame, no rounding drift accumulates.
Keyboard selection stores its virtual crosshair, anchor, and completed rectangle directly as
integer display-local capture-pixel edges (`0...frame width/height`). Arrow movement never converts
an edge to DIPs and back through the mouse boundary rule, so the penultimate-to-outer-edge step
remains exactly one pixel. The overlay converts those stored edges to DIPs only when drawing;
coordinate readout and the magnifier use the same integer edge, and the final `PixelRect` goes
directly to the existing crop pipeline. Before completion, the selector checks that the original
monitor bounds, DPI, overlay size, and available frozen frame still agree. A changed display
geometry cancels the selection rather than reinterpreting it on a new pixel grid.
Pressing **M** toggles a pixel-grid magnifier sampled from the undimmed frozen monitor frame, with
the snapped crop edge and selected pixels marked. The last display pixel can be included by
placing the edge at the outer boundary. The overlay never samples itself. A countdown after
selection or a recording can capture content that changed after that frozen preview.

For the **Screenshot region** shortcut without a countdown, or a countdown with **Freeze before
selecting**, all eligible displays must supply a valid backdrop before the overlays activate.
Snapping uses current bounds, converted to monitor-local coordinates, but the crop uses only
the chosen monitor's original pixels. A missing frame or changed geometry cancels the request
instead of switching to live capture.

With **Freeze before selecting**, capture starts on every monitor after the countdown.
Tiny Clips then shows a transparent,
capture-excluded helper on each display without taking focus. This triggers composition on
idle desktops. The helpers close before the picker opens. Frozen Screen and Window area
captures also require the full backdrop to match the selected monitor's physical dimensions,
even when a smaller crop would still fit.

The virtual crosshair initially follows the cursor on the active eligible overlay (or starts
at that overlay's center if the cursor is unavailable). Genuine mouse movement transfers the
crosshair, display-local coordinates, magnifier, and keyboard-input routing to the hovered overlay
until the first corner or mouse drag starts. Anchored selections, active drags, and completed
regions stay on their original monitor. Arrows move the real cursor to the crosshair. **Ctrl**
slows the pointer using cursor warps; releasing it or leaving the picker restores the cursor
across all overlays. Mouse-up keeps the last adjusted position. Touch and pen use the release
event instead. No global mouse hook or additional input permission is used.

During a drag, the coordinate readout, crosshair and magnifier follow the fitted corner, not
the raw pointer. **Space** translates the displayed rectangle without fitting its rounded
dimensions a second time on release. Both magnifiers stay clear of each other and the selected
corners; only the primary is shown if both cannot fit.

Pressing **S** turns on snapping. It resets after each selection.
`RegionSelectController` snapshots the z-ordered top-level
windows (`WindowEnumerator`, UI thread) and `RegionSnapProbe` walks that window's UI Automation
control view on a background MTA thread with short connection and transaction timeouts. Pointer
requests are coalesced, but each processed position is probed again to discover nested content
and recover from incomplete results. The overlay is excluded, so UIA's `ElementFromPoint` is
not used. UIA bounding rectangles are
physical virtual-desktop pixels in this Per-Monitor-V2 process; `RegionSnapGeometry` resolves the
container chain under the cursor (window, client area, panes, documents, groups) and the
highlight is clipped to the hovered monitor with `ToMonitorLocal`. Only a manually stepped level
is retained while the pointer remains inside it and it stays in the hierarchy. Enter commits the
highlighted monitor's region and backdrop even when another overlay has keyboard focus. The
descent prefers children that have children, because Chromium places a window-sized leaf pane first.
Apps that expose no
UIA layout (for example Electron without accessibility) snap to the whole window. macOS finds
areas from each window's visible edges instead (`RegionSnapPixelAnalysis`), with no Accessibility
permission.

Video/GIF sessions first intersect the requested rectangle with the initial WGC item in physical
pixels, then crop the resulting width/height down to even encoder dimensions. Negative origins
reduce the intersection rather than moving the rectangle; empty or sub-2-pixel intersections
fail explicitly instead of inventing a 2x2 image. Both recording paths use `CaptureOutputGeometry`.
The video performance report records `Requested`, `Clipped`, and `Encoded` rectangles and
adjustment flags. A window target ignores a monitor-relative region and uses its own WGC size.
Video and GIF click-overlay origins use that clipped rectangle plus the monitor's desktop origin,
not the raw requested rectangle, including on monitors with negative desktop coordinates.
The headless recording benchmark establishes Per-Monitor-V2 awareness before querying monitors;
its requested dimensions are pixels, never scaled a second time.

## Window capture

`CreateForWindow` captures the window's visible frame (including its title bar), not just its
client area or `GetWindowRect`'s invisible resize borders. We do **not** apply a region crop to
window targets — the window item is already scoped to the content. The window's own DPI may
differ from the monitor it's on; the captured frame reflects the window's pixels.

**Window area** is a separate, opt-in target. It snapshots the selected window's visible-frame
bounds in physical desktop pixels, chooses the display with the largest overlap, clips the bounds
to that display, and captures the resulting display-local `PixelRect` from a monitor target. The
rectangle is fixed when selected: overlays and unrelated content visible inside it may appear, and
moving the window does not move the recording crop. Ordinary Window-only capture remains the
isolated `CreateForWindow` path.

Studio samples `DWMWA_EXTENDED_FRAME_BOUNDS` at each cursor observation and mouse-down, in
physical desktop pixels, matching `GetCursorPos` and the low-level mouse hook under Per-Monitor-V2
awareness. It maps through the latest WGC content/surface dimensions and the actual encoder
destination: even-dimension trailing-pixel crops, CPU integer letterboxing, GPU fractional
letterboxing, or the GPU's crop fallback if its scaling blit failed. Saved samples already contain
normalized encoded-frame coordinates; later window moves never change earlier events. DPI is
not multiplied into these coordinates; the initial window DPI is saved only as capture metadata.

Until the first frame, while bounds disagree with WGC during resize, or when the HWND is hidden,
minimized, cloaked or gone, Studio omits clicks and cursor samples (zoom focus retains the last
valid cursor position rather than inventing a position for unavailable content).
Surface-clipped pixels during frame-pool growth and pixels outside the visible frame are likewise
not targets. Click timestamps still use the shared recording clock, excluding preparation and
pauses. Studio collects data independently of its initial click-visual preference. Ordinary
video/GIF window click overlays remain unchanged.

## Practical checklist

- Convert pointer/DIP values to pixels with the *correct* monitor's scale, not the primary's.
- Read monitor bounds from `DisplayArea` (pixels) for overlay placement; don't hand-roll from DIPs.
- Respect `RowPitch` when cropping or copying frame buffers.
- Re-query scale on `XamlRoot.Changed` if an overlay can move between monitors mid-gesture.
- Keep saved images at native pixel size; only the optional *scale* setting downsamples on save.

The live webcam preview is sized in physical pixels relative to the capture bounds. Move the
hidden preview to the target display before applying that size, and update the native clipping
region when the window size changes. To check this on mixed-DPI displays, record the 150%
secondary display with a circular webcam preview. Verify that the circle fits its corner at the
start, then drag it onto the other display and release; it should snap back at its original size.
The saved video uses a separate compositor, not the live preview window.

## Screenshot-editor output

The editor uses `ScreenshotExportSize` for both its accessible output-resolution label and
Save/Copy. It truncates the logical export frame to integer pixels, then applies midpoint-to-even
scale rounding with a one-pixel minimum. Padding, aspect-ratio frames, and image alignment are
part of that frame; monitor rasterization scale is not. Crop pre-baking always uses native image
dimensions and excludes export backgrounds, padding, corners, and shadows.

The screenshot editor also accepts a still PNG, JPEG, or WebP background of up to
32 million decoded pixels, also limited on each axis by the graphics device's maximum
bitmap size. Unsupported dimensions are rejected before decoding or changing the background.
It keeps the decoded image in memory for that editor rather
than rereading the original path for preview or export. Fill (the default) centers and
crops the image to cover the entire export frame; Fit centers the whole image and leaves
unused space transparent. Source alpha is preserved. Both paths use
`ScreenshotBackgroundLayout` in frame pixels; the preview alone scales those bounds into
its layout coordinates. JPEG output keeps the existing alpha-conversion behavior and
cannot preserve transparent gaps.

Switching to another background style retains the selected image until the editor closes.
Remove selects Transparent and releases it; Reset also clears the background while retaining
output scale, padding, frame, alignment, corners, and shadow settings. Cancelled or failed
imports leave the previous background untouched. Background imports are staged and canceled
on source replacement or closure. Render snapshots lease background pixels as well as
screenshot pixels, so replacement/removal cannot dispose an image still used by an export.
Image backgrounds are not persisted across editor sessions.

The UI thread captures immutable annotation/style data and a lease on the immutable source
image. Workers record list-order Win2D composition at 96 DPI and replay it directly into one
final-size render target. At 100% there is no subsequent resample; other scales do not create an
intermediate full-size bitmap. Each export has one explicit target pixel readback instead of the
previous flatten-readback/upload/resample-readback sequence. Effects can still use internal GPU
surfaces. The source upload is lazy, worker-owned, and reused until the image or shared device
changes.

Rendering/readback, redaction processing, PNG/JPEG encoding, JPEG alpha conversion, and WebP
encoding run off the UI thread. Clipboard output remains a PNG bitmap data package with the
existing flush contract; publication and XAML preview creation happen on the UI thread only.
Redaction requests are deduplicated/canceled and validated again after the XAML pixel copy.
Document replacement and closure cancel pending work, while source leases prevent premature
disposal. Cancellation is cooperative: in-flight native work drains before its lease is released.
Edits and undo invalidate pending preview/clipboard results. Saving a snapshot can
finish while editing continues, but it clears dirty state only if its revision is still current.
Output clicks/shortcuts during another output operation are coalesced, not queued; save staging
preserves the prior destination on cancellation or encoding failure.

Deterministic Core tests cover frame/scale dimensions, deep annotation snapshots, styling/order
retention, revision/dirty behavior, late-worker ownership, and staged-save cancellation/failure.
They do not establish native visual fidelity or UI latency. The pipeline implementation and
deterministic tests are only part of issue #406; the issue must remain open until the required
native runtime checks and before/after responsiveness comparison are completed and recorded.
Neither architecture's native UI/fidelity checks have been performed for this implementation.

To complete #406, use disposable synthetic images on **native x64 and native ARM64** to check
PNG/JPEG/WebP output, transparent
pixels, rotated/text/emoji/redaction ordering, backgrounds/frames/corners/shadows, crop, rapid
style/geometry changes, undo, repeated output, Reset, and closure. Inspect clipboard PNG output
only with consent. Compare UI-thread traces before/after separately from deterministic tests;
do not infer responsiveness or a speedup from the reduced explicit operation count.

## Known limitations

- Capturing a region that **spans two monitors with different scale factors** is not supported;
  the region is constrained to the monitor under the start of the drag (matching the macOS app).
- Encoder dimensions stay fixed during an active recording; resized window content (including
  physical size changes on a DPI transition) is fitted into that frame.
