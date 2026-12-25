# GIF editor timing and file size limits

Opening an existing GIF retains each frame's delay. Preview, elapsed/selected
duration, trimmed export and click/branding overlays use the same ordered timing
data instead of the first frame's delay or an average. Start and end frames are
inclusive, including a single-frame selection.

Speed scales each delay independently. The editor applies the existing minimum
(10 ms on macOS, 20 ms on Windows) before rounding cumulative frame boundaries
to GIF centiseconds. For example, 100/500/200 ms at 2x becomes 50/250/100 ms,
not three equal intervals. The preview shows the first frame immediately,
then waits for each displayed frame's delay. Stopping, seeking or changing
speed invalidates queued old ticks.
Closing the trimmer stops playback. Actual presentation can still be delayed by
the main run loop; this is not a real-time playback guarantee.

Use **Preview Loop Join** to play up to the last second into the first second
once, without moving In or Out. It uses the timing and frames of the current
**Edited** or **Fitted** preview. Use **Final Frame Hold** to add 0.5, 1 or 2 seconds
after applying output speed. It is off by default. The added time is included in
the duration and saved GIF, even if only one frame is selected. The join preview
plays the full added hold before wrapping; it doesn't replay it at the end of
the preview. Stop the preview or seek to return to normal playback controls.

File-backed editors read the GIF control blocks directly, retaining the difference
between a missing delay and a zero delay. Missing delays use 100 ms except for
macOS Clips Manager (80 ms). The macOS ImageIO overlay import prefers unclamped
then clamped metadata and uses the same fallback for nonfinite values. Decoding
reconstructs the canvas before the first selected frame, including transparent
patches and restore-background/restore-previous disposal. Crop uses integer
edges in that upright canvas, before any width limit or scaling. During Crop,
playback, trim and Save give way to the image. Arrow keys move the selection;
hold Option on macOS or Shift on Windows to resize. Return/Enter applies, and
Esc cancels and returns to the same preview. On macOS, **Frame** saves or copies
the displayed frame. **Save All Source Frames** saves individual images from
the entire input, ignoring trim, crop and fitting. This action is unavailable
for video selections.

## File size limit (native editors only)

With fitting **Off**, macOS **Save a Copy** writes a new `(trimmed)` GIF beside
an original opened from Recent or Clips Library, or saved immediately after
recording. An unsaved take stays in memory until saved or explicitly discarded.
**Save GIF** uses the suggested name for that first save or a video selection.
If a name is taken, the editor adds a number instead of replacing the original
or an earlier edit. Only the trash button followed by **Delete Original**
removes the source, never the proposed output. Windows writes a new GIF in
the GIF save folder and keeps deletion separate under **Original**.

Choose **Under 1, 2, 5 or 10 MB** or a custom decimal limit (1 KB = 1,000 bytes;
1 MB = 1,000,000 bytes). An unchanged, infinitely looping input with matching
timing may be reused byte for byte. Otherwise the fitter merges identical holds
and tries up to nine combinations of 100%, 80% and 60% dimensions with full,
12 or 8 motion samples per second. **Sharp text** tries thinning before scaling;
**Smooth motion** tries scaling first. Every attempt starts from source pixels.
No upscaling, automatic trim or speed change: endpoints and pauses stay, skipped
time belongs to the preceding image, and holds longer than the GIF delay field
are split. A single frame is valid.

With **File size limit** on, a cancellable background job measures finalized
bytes, not an estimate. It verifies the winning GIF's decode, canvas, loop and
delays. Only then does **Preview only** offer **Edited** and **Fitted** at the
same instant. **Zoom** fits the preview to the window or shows one image pixel
per physical display pixel at **1:1**. Neither control changes the output.
The trim range counts selected source frames. Beside **Save fitted copy**,
check the fitted dimensions, frame count, duration and **File size** in bytes,
KB or MB. Hover over the size for the exact byte count, also available to
screen readers. Save writes only that measured GIF, strictly below the limit,
to a unique new file. A material edit, including changing the final frame hold,
invalidates the result immediately and measures again. The fitter never removes
the hold to make a GIF fit. If none fit, the smallest attempt and how far it missed
are shown; use **Adjust** to crop, shorten the range, raise the limit or turn it off.
No candidate is sent to Recent, Library, clipboard or notifications. There is
no change to Agent Control or recording limits; reviewing the join and setting
a hold are native editor controls.

### Selection input for video actions

`GifEditorSource.video` → `CaptureManager.openGifSelection` (macOS) and
`GifEditorSource.FromVideo` → `App.OpenGifSelection` (Windows) accept upright
full-color `CGImage` or premultiplied BGRA `CapturedFrame` pixels. Supply pixel
dimensions, strictly increasing relative presentation times starting at zero,
the exact exclusive end including the last hold, and a suggested filename.
Provide a replayable indexed reader that observes task/token cancellation and a
cleanup callback or `IAsyncDisposable` lease. Reads are serialized, may repeat
and can seek backwards. Transfer ownership only on acceptance; the editor waits
for active reads before cleanup. It starts at 1x with no audio, video URL or
video completion callback. Cancel leaves the initiating selection alone. Video
extraction and its UI are separate from the editor.

## Captured take timing and limits

Captured GIFs record each frame's own timing (`Capture/GifTakeLimits.swift`,
shared semantics with Windows' `GifTakeLimits.cs`). The take clock starts when
the stream starts (or at the first frame, if earlier), runs on the host clock and
excludes pauses. It ends at a frozen boundary: where Stop was pressed, or the
preset/capacity end, whichever comes first. Finishing work after that never
lengthens the GIF.

ScreenCaptureKit is asked for the whole-number GIF frame rate. A gate admits at
most one frame per cadence slot before the boundary, decided before Core Image
conversion. Frames near their slot are stamped on the cadence; late frames
(for example after a still screen) keep their real active time. Delays come from
cumulative start times rounded to centiseconds and differenced, so they add up to
the take; anything shorter than 20 ms folds into the previous frame because
browsers play 0-10 ms delays as 100 ms. The last kept frame is held to the
boundary.

Capacity is at most 900 frames and at most 1/16 of physical memory, capped at
1 GiB, of 64-byte-aligned BGRA frames. This bounds retained frames, not peak
memory. The Record panel offers Manual, 5 s and 10 s; a preset that needs more
slots than fit is unavailable and explained, and Record is rechecked against the
stream's resolved geometry. Reaching a preset or capacity calls the normal Stop
path once, so the trimmer, saving, overlays and Agent status behave exactly as a
manual stop.

Frame count and delay count must match. Undecodable frames and failed image
transforms are errors, not omitted frames. The macOS recording writer processes
one downscaled frame at a time and finalizes a sibling temporary file before
replacing the destination. Editor saves only publish new files.
Failures are surfaced through the existing error UI; a failed encode must not
overwrite the original. Timing storage adds only numeric arrays, not copies of
decoded images. Infinite looping and existing native controls are unchanged.

## Regression coverage and qualification

`mac/TinyClipsTests/GifTimingTests.swift` exercises the production timing value:
unequal delays, inclusive/single-frame ranges, all existing speed choices,
per-frame minimums, source offsets, constant capture timing, metadata defaults
and invalid frame alignment.

`GifTakeLimitsTests.swift` covers capacity, the frame gate, cumulative delays and
labels.

`GifTrimmerTimingTests.swift` exercises actual ImageIO import/export, selected
frames, downscaling, branding, errors and frame identity. It and Windows'
`GifEditorTests` and `GifEditorSessionTests` cover disposal, replay, candidate
ordering, strict byte boundaries, stale results and staged publication. A native-display test
checks click overlays after a long frame (explicitly skipped without a display).
Its injected scheduler
also checks the production trimmer's delay choices, loop boundaries, speed/seek
changes and suppression of stale callbacks. Hold tests check preview timing,
fitted result invalidation, and reopened variable-delay and single-frame files.
These deterministic callback tests do not establish actual display cadence.

Both test files are registered in the existing Xcode XCTest target; the timing
source is included in both the direct and Mac App Store app targets. On macOS:

```sh
xcodebuild test -project mac/TinyClips.xcodeproj -scheme TinyClips \
  -configuration Debug -only-testing:TinyClipsTests/GifTimingTests \
  -only-testing:TinyClipsTests/GifTrimmerTimingTests \
  CODE_SIGN_IDENTITY="" CODE_SIGNING_REQUIRED=NO CODE_SIGNING_ALLOWED=NO
```

The existing build workflow additionally builds the app and MAS variant.
Linux can compile/run the Foundation-only timing tests, but cannot qualify
ImageIO, SwiftUI/AppKit, native builds, clipboard, VoiceOver or rendered playback.

Before native qualification, use a synthetic numbered/color-coded GIF with
100/500/200 ms delays. Open through both library and recent-item paths; preview
full/middle/single-frame ranges at 0.5x/1x/2x, seek while playing, stop/restart and
close during a queued tick. Reopen exports and inspect individual frame delays
and dimensions. Exercise a normal capture with click and branding overlays,
including a click after an intentionally long source frame. Test export failure
without losing the prior output. Check keyboard/VoiceOver controls and duration
labels. Measure memory and open/preview responsiveness separately on identical
fixtures before claiming performance gains. Windows playback of exports is a
separate interchange check, not implied by macOS component results.
