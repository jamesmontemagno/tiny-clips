# Tiny Clips Studio project format (v1–v4)

This is the contract between the macOS and Windows implementations of Tiny Clips Studio: the files a project is made of, every field in them, and the math that turns a project into a frame layout. The design it serves is in [plans/video-studio-plan.md](../plans/video-studio-plan.md).

Both platforms implement sections 5 to 8 and the rules of sections 15.2 and 15.3 as pure functions, and both test suites run the shared fixtures in `shared/studio/fixtures/`. If the two implementations disagree, this document decides which one is wrong.

## 1. Files

```
<projects root>/<project id>/
  project.json   required
  events.json    optional: cursor, click, and camera-corner data
  screen.mp4     the screen source (absent for flat projects, see section 10)
  camera.mp4     optional
  poster.jpg     optional thumbnail
```

- Projects root on Windows: the app's local data folder, then `TinyClips\Projects`. For the installed (packaged) app that is `%LOCALAPPDATA%\Packages\<package family>\LocalState\TinyClips\Projects`; for an unpackaged run it is `%LOCALAPPDATA%\TinyClips\Projects`. On macOS: `Application Support/TinyClips/Projects`.
- The project id is a lowercase UUID in hyphenated form, such as `3f0013cf-ba10-4453-af91-792b7882dae6`.
- **The folder name is the id.** A store ignores any folder whose name is not such a UUID, and never builds a path from an id it has not validated. When `project.json` holds a different `id`, the folder name wins.
- `sources.screen.file` (unless `external` is true), `sources.camera.file`, and `sources.events` are file names inside the project folder. A value containing a path separator makes the project invalid. A `background.image` containing one is treated as missing.

## 2. Conventions

- UTF-8 JSON with camelCase property names. Writers emit indented JSON.
- **Unknown properties survive a save.** Every object type keeps the properties it does not recognize and writes them back unchanged.
- **Missing properties take their default.** A reader never fails because an optional property is absent. A missing timestamp reads as `1970-01-01T00:00:00Z`.
- **Required properties** have no default: `id`, `sources.screen.width`, `sources.screen.height`, `sources.screen.duration`, and, when `sources.camera` is present, its `width`, `height`, and `duration`. A project missing one of these is invalid and is not opened. So is one where a `width` or `height` is not an integer of at least 1, or a `duration` is negative.
- **`null` counts as missing** unless the property's type below says "or null". So a `null` optional property takes its default, and a `null` required property makes the project invalid. A `null` element inside an array is dropped.
- A reader refuses to open a project whose `schemaVersion` is greater than the version it supports.
- Enumerations are camelCase strings. An unrecognized value reads as the field's default.
- Times are seconds as finite doubles. Unless stated otherwise they are **source time**: seconds on the pause-adjusted recording timeline, where 0 is the first screen frame.
- Timestamps are ISO 8601 UTC with a `Z` suffix, written to whole seconds (`2026-10-02T22:41:00Z`). Readers accept fractional seconds.
- **What no writer writes.** Tiny Clips writes whole numbers without a fraction or an exponent, and timestamps as above. Until a project could be saved as a folder (section 14) none ever went from a Mac to a Windows PC or back, so the two readers were not made to agree on anything else, and they do not:
  - A whole number written with a fraction (`"bytes": 12.0`): the Mac reads the number, and Windows calls the project invalid. A number that is not whole, or a value of another type, makes the project invalid on both.
  - A timestamp with an offset in place of `Z` and no fractional seconds (`2026-10-02T22:41:00+02:00`): Windows reads the time, and the Mac reads the timestamp as missing. Text that is no date at all reads as missing on the Mac and makes the project invalid on Windows. A timestamp that is not a string makes the project invalid on both.

  None of these lets cleanup delete a project it would otherwise keep: an invalid project is never cleaned up, and neither is one whose `lastOpenedAt` reads as missing (section 12).
- Colors are `#RRGGBB` in uppercase. Readers also accept lowercase and `#RRGGBBAA`.
- A `Rect` is `{ "x", "y", "width", "height" }`. A normalized rect uses 0 to 1 with the origin at the top-left of the frame it describes, x to the right, y down.
- "Canvas short side" means `min(W, H)` of the canvas being rendered.

## 3. project.json

Defaults apply when a property is missing. Clamps are applied when the value is used, not when it is read, so an out-of-range value round-trips unchanged.

### Root

| Property | Type | Default | Notes |
|---|---|---|---|
| `schemaVersion` | int | 1 | Version 1 is the single-source format. Version 2 adds `mediaSources` and `timeline`; version 3 adds narration and original-audio silences (§18); version 4 adds optional finished captions (§19) and image and video annotations with `overlaySources` (§6.10), and is the starting format for new native Studio recordings and new plans. Marked moments (§9) are optional source metadata and do not require a version upgrade. Readers refuse versions above the highest one they support. |
| `id` | string | | Lowercase UUID |
| `name` | string | `""` | Display name |
| `createdAt`, `modifiedAt`, `lastOpenedAt` | timestamp | | |
| `app` | object | | `{ "platform": "windows" or "macos", "version": "1.9.0" }`, the app that created the project |
| `keepSources` | bool | false | Pins the project against automatic cleanup. Set by "Keep this project" in the editor, written at once, and not one of the editor's undoable edits |
| `sources` | Sources | | |
| `overlaySources` | `OverlaySource[]` | `[]` | Owned image and video files used by image and video annotations. Entries are `{ "id", "kind", "file", "width", "height", "duration", "hasAudio" }`. `kind` is `image` (the default, omitted by writers) or `video`; a reader refuses any other value. IDs are unique in the project, dimensions are the upright decoded pixel dimensions, and `file` is a plain project-relative name. A `video` entry also has `duration`, the playable seconds of its first video track (finite and above 0), and `hasAudio`, whether the file has a sound track (default `false`, omitted when false). Several entries may name the same file. A non-empty registry, like any `image` or `video` annotation, requires `schemaVersion` 4 (§6.10). |
| `canvas` | Canvas | | |
| `screen` | ScreenStyle | | |
| `camera` | CameraStyle | | |
| `scenes` | Scene[] | one default scene | See normalization in section 6.1 |
| `zooms` | Zoom[] | `[]` | See section 6.8 |
| `edits` | Edits | | |
| `audio` | Audio | | |
| `overlays` | Overlays | | |
| `captions` | Captions | | See section 15 |
| `highlights` | Highlight[] | `[]` | Named ranges of the finished video, v4 only (section 20). Writers omit an empty list. |
| `exports` | Export[] | `[]` | |

### Sources

| Property | Type | Default | Notes |
|---|---|---|---|
| `screen.file` | string | `"screen.mp4"` | Relative to the project folder, or an absolute path when `external` is true |
| `screen.width`, `screen.height` | int | | Pixels of the picture. Not the coded size: a 1080-line HEVC file is coded as 1088 rows |
| `screen.frameRate` | number | 30 | The rate the recording was made at. It sets the frame step in the editor and the frame rate of an export. See the note below |
| `screen.duration` | number | | Seconds |
| `screen.moments` | number[] | absent | Editor-only bookmarks in source seconds, e.g. `[1.25, 5.8]`. See section 9. |
| `screen.external` | bool | false | True for flat projects |
| `screen.audioTracks` | string[] or null | null | What each sound track of the screen file holds, in the file's order: `system` (the computer's sound), `microphone`, or `mixed` (both in one track). Null means it is not known. Section 7 says what it is used for |
| `camera` | object or null | null | Null when there is no camera track |
| `camera.file` | string | `"camera.mp4"` | |
| `camera.width`, `camera.height` | int | | |
| `camera.duration` | number | | |
| `camera.startOffset` | number | 0 | Source time of the camera's first frame. May be negative |
| `events` | string or null | null | `"events.json"` when present |

A recording's frames are not always evenly spaced. The macOS recorder writes a frame only when something on screen changed, and either recorder can drop frames under load. The frame rate a media library reads from the file is then an average, below the rate the recording was made at and on macOS often far below it. `screen.frameRate` is therefore the configured rate, written by the recorder. A reader shows each source frame from the instant it starts until the next one starts.

### Canvas

| Property | Type | Default | Clamp | Notes |
|---|---|---|---|---|
| `aspect` | enum | `auto` | | `auto`, `square`, `landscape4x3`, `landscape16x9`, `portrait3x4`, `portrait9x16` |
| `size` | object or null | absent | | Project base frame `{ "width": 1920, "height": 1080 }` in pixels. Both dimensions must be even integers from 2 through 8192. Absent or null uses the source-based sizing below. |
| `padding` | number | 0.06 | 0 to 0.4 | Fraction of the canvas short side |
| `background.style` | enum | `gradient` | | `none`, `solid`, `gradient`, `image` |
| `background.preset` | string or null | `"ocean"` | | Informational; the colors below are what is drawn |
| `background.primary` | color | `#2687E8` | | |
| `background.secondary` | color or null | `#2EE0BF` | | |
| `background.gradientDirectionDegrees` | number | 45 | 0 to 360 | Direction from primary to secondary in frame pixel space; 0 is left to right and 90 is top to bottom |
| `background.image` | string or null | null | | File name relative to the project folder |
| `markDefaults` | object | absent | | Colors for **new** annotations: optional `arrow`, `line`, `pointer`, `shape`, `callout` and `text` objects of `#RRGGBB` colors and opacities, a gradient `style` for arrows, lines and shape strokes, the `calloutShape` a new callout starts with, and the `fadeIn` and `fadeOut` seconds every new annotation but a redaction starts with. A non-object `markDefaults` or kind value, or a known property of the wrong type, reads as unset; it does not invalidate the project. Absent means the built-in styles. See [studio-style-format.md](studio-style-format.md#canvasmarkdefaults) |

Background drawing: `none` is black. `solid` fills with `primary`. `gradient` uses `gradientDirectionDegrees` from `primary` to `secondary`, matching the screenshot editors. `image` is aspect-filled and falls back to `primary` if the file is missing.

The Studio inspector copies a chosen image into the project folder as `background-<hash>.<png|jpg|webp>`, where `<hash>` is the first 16 lowercase hex digits of the file's SHA-256. Only still PNG, JPEG, and WebP images of 32 megapixels or less are accepted. Choosing the same image again reuses the copy, and a replaced image stays in the folder so Undo can return to it. Switching between `solid` and `gradient` keeps `background.image`; choosing a preset clears it.

### ScreenStyle

| Property | Type | Default | Clamp | Notes |
|---|---|---|---|---|
| `cornerRadius` | number | 0.02 | 0 to 0.2 | Fraction of the canvas short side |
| `shadow` | number | 0.5 | 0 to 1 | Intensity |
| `crop` | Rect or null | null | | Normalized, in the screen frame. See valid crops below |

### CameraStyle

| Property | Type | Default | Clamp | Notes |
|---|---|---|---|---|
| `shape` | enum | `circle` | | `circle`, `roundedRectangle`, `squircle`, `rectangle`. Applies to the bubble layout |
| `cornerRadius` | number | 0.12 | 0 to 0.5 | Fraction of the bubble's short side, used by `roundedRectangle` |
| `mirror` | bool | true | | Flip horizontally |
| `borderWidth` | number | 0 | 0 to 0.02 | Fraction of the canvas short side |
| `borderColor` | color | `#FFFFFF` | | |
| `shadow` | number | 0.35 | 0 to 1 | Intensity |
| `crop` | Rect or null | null | | Normalized, in the camera frame |
| `cutout` | enum | `none` | | What happens to everything in the camera picture that is not a person: `none` keeps it, `blur` blurs it, `remove` takes it away. See the drawing rules in section 6.7 |

A crop is **valid** when `x >= 0`, `y >= 0`, `width >= 0.05`, `height >= 0.05`, `x + width <= 1`, and `y + height <= 1` (allow 1e-9 of slack on the upper bounds). An invalid crop is treated as null.

### Scene

| Property | Type | Default | Clamp | Notes |
|---|---|---|---|---|
| `start` | number | 0 | | Source time |
| `layout` | enum | `bubble` | | `screen`, `bubble`, `sideBySide`, `camera`. Without a camera source every layout resolves as `screen` (section 6.1) |
| `bubble.anchor` | enum | `bottomRight` | | `topLeft`, `topRight`, `bottomLeft`, `bottomRight` |
| `bubble.size` | number | 0.24 | 0.08 to 0.6 | Fraction of the canvas short side |
| `bubble.offsetX`, `bubble.offsetY` | number | 0 | | Fractions of canvas width and height, added to the anchored position |
| `split.cameraSide` | enum | `trailing` | | `leading` is left or top, `trailing` is right or bottom |
| `split.cameraFraction` | number | 0.3 | 0.15 to 0.6 | |
| `transition.kind` | enum | `cut` | | `cut`, `morph`. How this scene is entered (section 6.9). The first scene's is ignored |
| `transition.duration` | number | 0.35 | 0 to 2 | Seconds a `morph` takes |

### Zoom

| Property | Type | Default | Clamp | Notes |
|---|---|---|---|---|
| `start`, `end` | number | 0 | | Source time. See normalization in section 6.8 |
| `scale` | number | 2 | 1 to 5 | How much the screen is magnified inside its card |
| `focus.mode` | enum | `point` | | `point` looks at one place. `cursor` follows the pointer |
| `focus.x`, `focus.y` | number | 0.5 | 0 to 1 | Normalized in the screen frame, like a click. Where a `point` zoom looks, and where a `cursor` zoom looks when the recording has no cursor samples |
| `easeIn`, `easeOut` | number | 0.5 | 0 to 3 | Seconds spent moving in at the start and back out at the end |
| `origin` | enum | `manual` | | `manual` or `auto`. `auto` marks a suggestion (section 8) that has not been edited since it was made |

### Edits

| Property | Type | Default | Notes |
|---|---|---|---|
| `trimStart` | number | 0 | |
| `trimEnd` | number or null | null | Null means the end of the screen source |
| `cuts` | `{ "start", "end" }[]` | `[]` | Ranges removed from the output |
| `speed` | `{ "start", "end", "rate" }[]` | `[]` | Ranges played faster or slower. `rate` is how many seconds of the recording pass in one second of video: 2 is twice as fast, 0.5 half as fast. Section 7 says which entries count |

### Audio, Overlays, Export

| Property | Type | Default | Notes |
|---|---|---|---|
| `audio.muted` | bool | false | Silence the original recording, not narration (§18) |
| `audio.volume` | number | 1 | How loud the video's sound is, from 0 (silent) to 1 (as recorded). Clamped to that range when used. It is on top of the two below: see section 7 |
| `audio.systemVolume`, `audio.microphoneVolume` | number | 1 | How loud the sound tracks of that kind are in the video, from 0 (silent) to 1 (as recorded). Clamped to that range when used. See section 7 |
| `audio.cleanup` | object | absent | On-device Reduce noise and Level voice for `microphone` and `system` tracks. See section 18.1 |
| `overlays.clicks.enabled` | bool | true | |
| `overlays.clicks.style` | enum | `ring` | `ring`, `ripple`, `pulse`, `target`, `burst` or `confetti`: how a click is drawn (§6.7). Anything else reads as `ring`. Optional in v4; omitted when `ring` |
| `overlays.clicks.color` | color | `#0A84FF` | |
| `overlays.clicks.size` | number | 40 | Diameter in points of the captured screen |
| `overlays.clicks.strokeWidth` | number | 3 | Points. Not used by `pulse` and `confetti` |
| `overlays.clicks.opacity` | number | 0.85 | |
| `overlays.clicks.duration` | number | 0.45 | Seconds |
| `overlays.cursor.enabled` | bool | true | Draw the pointer. Only a recording whose video was made without the pointer (section 4, `capture.cursorInVideo`) has one for Studio to draw; for any other recording the `cursor` settings do nothing |
| `overlays.cursor.size` | number | 1 | Multiplier of the pointer's recorded size (§6.11). 1 is as large as the pointer was on screen. Clamped to 0.25 to 10 when used |
| `overlays.cursor.clickBounce` | bool | false | Briefly change the pointer's size on each click, independently of click highlights. Optional in every schema version; omitted when off |
| `overlays.cursor.clickBounceStyle` | enum | `pop` | `pop`, `press` or `spring`: how the pointer's size changes on a click (§6.11). Anything else reads as `pop`. Optional in every schema version; omitted when `pop` |
| `overlays.cursor.clickBounceAmount` | number | 0.35 | How far the size changes, 0.1 to 0.8 when used (§6.11). Optional in every schema version; omitted when 0.35 |
| `overlays.cursor.smoothing` | number | 0.5 | How much the pointer's movement is smoothed, from 0 (as recorded) to 1. Clamped to that range when used. Section 6.11 |
| `overlays.cursor.hideWhenIdle` | bool | false | Fade the pointer out while it rests |
| `overlays.cursor.idleDelay` | number | 2 | Seconds a pointer rests before it fades. Clamped to 0.5 to 10 when used |
| `overlays.branding` | bool | false | |
| `overlays.annotations` | Annotation[] | `[]` | Timed lenses and markup over the picture. Lenses are below other annotations. See below and section 6.10 |
| `overlays.captions.enabled` | bool | false | Draw the captions into the video (section 15.4) |
| `overlays.captions.size` | enum | `medium` | `small`, `medium`, `large` |
| `overlays.captions.position` | enum | `bottom` | `bottom`, `top` |
| `overlays.captions.appearance` | enum | `classicOutline` | `classicOutline`, `contrastPanel`, `boldImpact`, `cleanShadow` |
| `exports[].path` | string | | Absolute path of a rendered video |
| `exports[].exportedAt` | timestamp | | |
| `exports[].bytes` | int or null | null | How large the video file was when it was exported, in bytes. Left out, or null, when that is not known; 0 or less is read the same way. Section 12 says what it is used for |

### Annotation

When you turn on **Show keyboard shortcuts** in Studio recording setup, the app monitors system-wide shortcut key-downs for that take, including an interactive restart. It ignores ordinary typing and includes Esc, Return/Enter, Tab, arrows and function keys even without a modifier. macOS requires Input Monitoring and skips key-downs during Secure Event Input. Recording still works if the permission is denied. Windows checks the foreground keyboard layout to exclude text-producing AltGr combinations while keeping non-text shortcuts. Review the annotations before exporting or sharing a project.

On macOS, use **Open Input Monitoring Settings** if permission is off. Setup checks again when Tiny Clips becomes active or the setup panel receives keyboard focus; if macOS asks you to quit and reopen the app, enable shortcuts again in the new setup. On Windows, shortcut capture is limited to input delivered to the recording app's desktop session; it does not capture input on the Windows secure desktop. It does not detect password fields in ordinary apps. Neither platform offers a mode to capture typed text.

The recorder saves only display labels and their playable ranges as existing `timeline.clips[].overlays.annotations` text boxes attached to the canvas. A label ends at the next label, after 1.5 seconds, or at the screen track's end, whichever comes first. You can move, restyle, retime, or delete it in the Annotations lane. Paused input is not captured. No raw key codes, typed-text stream, or shortcut entries are written to `events.json`. The format is unchanged, and ordinary video and GIF recordings never burn in these labels.

| Property | Type | Default | Clamp | Notes |
|---|---|---|---|---|
| `id` | string | `""` | | Names the annotation for an editor between edits. It has no effect on the picture |
| `kind` | string | `arrow` | | `arrow`, `line`, `pointer`, `callout`, `text`, `rectangle`, `ellipse`, `star`, `triangle`, `diamond`, `polygon`, `heart`, `checkmark`, `xmark`, `redact`, `emoji`, `magnify`, `spotlight`, `image`, or `video`. **A kind the reader does not know is kept as it is and not drawn.** This is the one enumeration that does not read as its default: a later kind drawn and saved as an arrow would be lost. A reader from before `line` and `pointer` keeps them and does not draw them |
| `attach` | enum | `screen` | | `screen`: `x` and `y` are normalized in the screen frame, like a click. `frame`: they are normalized in the canvas |
| `start`, `end` | number | 0 | | Source time. Shown while `start <= t < end`, so without an `end` it is never shown |
| `fadeIn`, `fadeOut` | number | 0 | 0 to 3 | Seconds of source time over which the annotation fades in after `start` and out before `end` (section 6.10, **Fades**). 0, a negative number or anything but a number is no fade, and writers omit it. A `redact` never fades and keeps them as they are. An annotation made in the editor or by an agent starts with none unless `canvas.markDefaults` has fades. Fades need no version of their own: any project may carry them, and a reader that does not know them draws the annotation without them |
| `x`, `y` | number | 0.5 | 0 to 1 | What an arrow or a callout points at, where a line starts, the hotspot of a pointer, the center of a text box or an emoji, or the center of a shape, redaction, lens, spotlight, image, or video |
| `offsetX`, `offsetY` | number | -0.12, 0.12 | -1 to 1 | In canvas short sides, from `x`, `y`. Where an arrow's or a line's other end is, or the center of a callout's box. Text, pointer, emoji, and the area kinds do not use them |
| `width`, `height` | number | 0.2, 0.15 | 0 to 1 | The size of a shape, redaction, spotlight opening, image, or video, normalized like `x` and `y`: in the screen frame for `screen`, in the canvas for `frame`. Other kinds do not use them. Image and video resize gestures preserve the source pixel aspect ratio |
| `cornerRadius` | number | 0 | 0 to 0.5 | A rectangle's, image's, or video's corner radius, in canvas short sides. Other kinds do not use it |
| `starPoints` | integer | 5 | 4 to 12, rounded | A star's number of points. Other kinds do not use it; it is omitted when not set |
| `starInnerRatio` | number | 0.45 | 0.2 to 0.9 | A star's inner radius as a fraction of its outer radius; lower is pointier. Other kinds do not use it |
| `polygonSides` | integer | 6 | 5 to 12, rounded | A polygon's number of sides. Other kinds do not use it |
| `shapeFill` | string | `""` | | `#RRGGBB` fills the inside of a closed shape (every shape but `checkmark` and `xmark`), in either case. Anything else, an empty text included, leaves the inside empty |
| `shapeFillOpacity` | number | 0.35 | 0 to 1 | How opaque `shapeFill` is |
| `redactStyle` | enum | `blur` | | `blur`, `pixelate`, or `solid`. Only a redaction uses it |
| `redactLevel` | enum | `medium` | | `light`, `medium`, or `heavy`: how strongly `blur` and `pixelate` hide. Only a redaction uses it |
| `text` | string | `""` | | What a callout or a text box says, with `\n` for a new line, or an emoji's emoji. With nothing but white space it is not drawn. An arrow, a line, and a pointer do not use it |
| `shadow` | boolean | false | | A soft drop shadow under an emoji, a pointer, an image, or a video. Anything but `true` reads as false. Other kinds do not use it. A pointer made in the editor starts with it `true` |
| `pointerStyle` | enum | `arrow` | | `pointer` only: `arrow`, `hand`, or `text`, the three cursors of the screenshot editor's Pointer tool (section 6.10). Anything else, a non-string included, reads as `arrow`. Omitted when `arrow`. Other kinds do not use it |
| `calloutShape` | enum | `rectangle` | | `callout` only: `rectangle`, `oval`, or `thought`, the screenshot editor's **Callout style** shapes (section 6.10). Anything else, a non-string included, reads as `rectangle`. Omitted when `rectangle`, and dropped from every other kind when a project is saved. In the editor, **Callout style** None is a `text` box and the others are a `callout` of that shape; changing it keeps the text and the colors |
| `mediaSourceId` | string or null | null | | `image` and `video` only: ID in the root `overlaySources` registry, of an entry of the same `kind` |
| `mediaOpacity` | number | 1 | 0 to 1 | `image` and `video` only: opacity multiplied by attachment visibility. Writers omit the default 1 |
| `mediaStart` | number | 0 | 0 to below the source's `duration` | `video` only: the second of the video that plays first (section 6.10). Writers omit 0 |
| `mediaLoop` | boolean | false | | `video` only: `true` plays the video again from `mediaStart` when it ends; anything else holds its last frame. Writers omit false |
| `mediaMuted`, `mediaVolume` | boolean, number | true, 1 | volume 0 to 1 | `video` only, reserved for overlay sound (section 6.10). This version plays every video silently, does not write them, and keeps them as they are |
| `rotation` | number | 0 | normalized to (-180, 180] when drawn | Clockwise degrees about the resolved `x`, `y` anchor, after layout. Ignored for `magnify` and `spotlight` |
| `zoom` | number | 2 | 1 to 5 | `magnify` only: factor relative to the composed picture |
| `diameter` | number | 0.3 | 0.05 to 1 | `magnify` only: fraction of the shorter **canvas** side for either attachment |
| `glassOptics` | bool | true | | `magnify` only: refraction, color fringe and highlight at the rim. Both modes have a soft shadow |
| `spotlightShape` | enum | `rectangle` | | `spotlight` only: `rectangle` or `ellipse`, the shape of the clear opening. Anything else reads as `rectangle`. Omitted when `rectangle` |
| `spotlightColor` | string | `#000000` | | `spotlight` only: `#RRGGBB` tint laid outside the opening, in either case. Anything else reads as `#000000`. Omitted when `#000000` |
| `spotlightOpacity` | number | 0.6 | 0 to 1 | `spotlight` only: how opaque the tint is. Anything but a finite number reads as 0.6. Omitted when 0.6 |
| `spotlightIncludeBackground` | bool | true | | `spotlight` only: `true` tints the whole canvas outside the opening; `false` tints only the screen and camera. Anything but `false` reads as true. Omitted when true |
| `style` | enum | `red` | | Solid, gradient or outlined preset (section 6.10) |
| `strokeGradient` | object | absent | | `{start, end, angle?}` overrides the stroke of shapes, arrows and lines (section 6.10) |
| `fillGradient` | object | absent | | Independent gradient inside a closed shape (section 6.10) |
| `arrowBend` | number | 0 | −1 to 1 | Signed midpoint displacement relative to the arrow length; omitted at zero, ignored on other kinds |
| `size` | enum | `medium` | | `small`, `medium`, or `large` (section 6.10) |
| `fill` | string | `""` | | `#RRGGBB` in place of the style's fill, in either case. Anything else, an empty text included, leaves the style's. A pointer has no style: its fill is white when this is empty |
| `textColor` | string | `""` | | `#RRGGBB` in place of the style's text color, in the same way. An arrow and a line do not use it. A pointer's outline: black when this is empty |
| `fillOpacity` | number | 1 | 0 to 1 | `text`: how opaque the box's fill is, and the text stays opaque. `pointer` and `line`: how opaque the whole mark is, on top of `opacity`. Omitted when not set, and other kinds do not use it |
| `scale` | number | 1 | 0.5 to 3 | What `size` is multiplied by |

### Studio annotation clipboard interchange

Studio's **Copy Annotation** / **Paste Annotation** controls (Command-C/V on macOS, Ctrl-C/V on Windows outside text fields) transfer one selected annotation between clips, projects, and open windows. Image and video annotations are not clipboard-transferable because their project-owned media is not embedded; Duplicate remains available within the project. This does not change the project schema or convert v1 projects to v2. The custom clipboard type on both platforms is `com.tinyclips.studio.annotation.v1`; plain text is not treated as annotation JSON.

The UTF-8 JSON envelope is `{ "version": 1, "annotation": <Annotation>, "outputDurationSeconds": <number> }`, bounded to 1 MiB. It contains the complete transferable Annotation fields above, preserving extension properties but no source paths/media. Version 1 accepts supported annotation kinds and enum values, finite numeric values, `end > start`, and positive finite `outputDurationSeconds`. It preserves values outside the renderer's documented clamps, including a negative start, just as project files do. The three lens fields are optional so earlier clipboard payloads remain valid, and so are `pointerStyle` (a string `arrow`, `hand` or `text` when present), `calloutShape` (a string `rectangle`, `oval` or `thought` when present), and `fadeIn` and `fadeOut` (finite numbers when present, written back only when above 0 like in a project file). Missing required fields, unsupported types, and malformed custom data fail explicitly without editing a project.

Copy computes the remaining playback duration through the selected clip's section 7 time map: `sourceToOutput(end) - sourceToOutput(start)`. Paste starts on the destination playhead's displayed kept frame and preserves that duration in destination output time, clamping to the clip's edited end before converting back to source seconds. A range ending exactly at a cut keeps the preceding kept edge. If the minimum editable annotation duration cannot fit, Paste reports no room instead of moving earlier. Joins retain their normal clip-local blending behavior.

Paste preserves normalized geometry and screen/frame attachment exactly, generates a fresh ID, and appends at the top of its layer group as one undoable edit. It never nudges or converts screen attachment when the destination lacks a visible screen. Existing not-drawn rules still apply. Duplicate remains a separate operation with its original timing and positional nudge. Clipboard access is UI-only; cross-device clipboard synchronization is not guaranteed.

### Captions

| Property | Type | Default | Notes |
|---|---|---|---|
| `captions.language` | string or null | null | The language of the cues as a BCP 47 tag, such as `en` or `pt-BR`. Left out when it is not known |
| `captions.cues` | Cue[] | `[]` | In any order |
| `cues[].id` | string | `""` | A lowercase UUID that tells a cue apart while it is edited. Nothing else depends on it |
| `cues[].start`, `cues[].end` | number | 0 | Source time |
| `cues[].text` | string | `""` | One or more lines, separated by `\n` |
| `cues[].words` | Word[] | `[]` | When each word is said. Whoever changes `text` empties this, because the words no longer match it |
| `words[].start`, `words[].end` | number | 0 | Source time |
| `words[].text` | string | `""` | One word |

## 4. events.json

```json
{
  "schemaVersion": 1,
  "capture": { "width": 3440, "height": 1440, "scale": 1.0, "kind": "display", "cursorInVideo": false },
  "clicks": [ { "t": 1.234, "x": 0.41, "y": 0.77, "button": "left" } ],
  "cursor": [ { "t": 0.0, "x": 0.5, "y": 0.5, "shape": "1" } ],
  "cursorShapes": [ { "id": "1", "image": "iVBORw0KGgo...", "width": 17, "height": 23, "hotX": 4, "hotY": 4 } ],
  "cameraCorners": [ { "t": 0.0, "corner": "bottomRight" } ],
  "markers": []
}
```

- `capture.width` and `capture.height` are the captured rectangle in pixels. `scale` is pixels per point. `kind` is `display`, `region`, or `window`.
- `capture.cursorInVideo` is false when the screen video was recorded without the pointer, so that Studio draws it (section 6.11). Missing, `null`, or anything but `false` means the pointer is in the video, as in every recording made before this field existed: those keep looking exactly as they were recorded, and Studio draws no pointer over them. A Studio recording writes `false` exactly when the platform really left the pointer out of the video (on Windows that needs `GraphicsCaptureSession.IsCursorCaptureEnabled`). If it then recorded no pointer shape, no pointer is drawn. An ordinary video recording always keeps the pointer in its video. An app that does not know this field shows such a recording without a pointer.
- Points are normalized to the captured rectangle at record time. Clicks outside it are not recorded. Cursor samples may fall outside 0 to 1 when the pointer leaves the rectangle.
- Clicks and cursor samples from before the first screen frame, or from while the recording was paused, are not recorded, because no moment in the video corresponds to them.
- `clicks[].button` is `left`, `right`, `middle`, or `other`.
- `cursor` holds at most 60 samples per second, sorted by `t`, with consecutive duplicates removed. Samples are steps (section 6.7).
- `cursor[].shape` is the `id` of the pointer image in `cursorShapes` from that sample on. `cursor[].hidden` is true while the system hid the pointer, or, in a Windows window capture, while the pointer is off the window and cannot be placed on it. macOS reports neither and writes no `hidden`; its pointer off a captured window keeps moving outside 0 to 1, where the screen card clips it. A sample is a duplicate of the one before only when its `x`, `y`, `shape` and `hidden` are all the same. Both are optional and only recordings with `cursorInVideo` false write them.
- `cursorShapes` lists each pointer image the recording saw once. `id` is a short string unique in the file. `image` is a base64 PNG with straight alpha, at whatever pixel size the system drew the pointer or larger. Windows reads its own pointers at 256 pixels or more from the cursor files of the user's pointer scheme, so a pointer Studio draws larger stays sharp. `width` and `height` are the image's size in points of the captured screen, and `hotX` and `hotY` the hotspot in points from the image's top left: the point the pointer is at. These are the size the system drew the pointer at, so a pointer the user enlarged in the system's accessibility settings is stored enlarged (on Windows, the system pointer size's `CursorBaseSize` pixels divided by the display's scale; on macOS the Pointer size setting times the cursor's size). Pixels that the system draws by inverting the screen (some Windows text pointers) are stored as opaque black.
- `cameraCorners` uses the bubble anchor names.
- `markers` holds changes of layout made while recording, as `{ "t": 12.3, "layout": "sideBySide" }` with the layout names of a scene. An entry of any other shape is ignored. Section 9.1 says what they become. No recorder writes them yet.
- Section 2 applies here too: unknown properties survive, missing or `null` properties take their default (`scale` 1, `kind` `display`, empty lists), and a `schemaVersion` above 1 is refused.
- A project with no `events.json` file has no events. Reading it gives the defaults rather than an error.

## 5. Canvas size

The **natural canvas size** is the output size before any export scaling.

New Studio projects, including empty plans and projects started from a video, have a `canvas.size` of 1920 × 1080. This belongs to the project, not the first take or a saved style. With `aspect: "auto"`, the natural size is exactly `canvas.size`; cropping or changing clips does not resize it. For an explicit aspect, keep the base frame's long edge and compute the other dimension from the requested ratio, rounding to an even pixel. Picking a canvas size in the editor sets the aspect to Auto. Source videos keep their recorded resolution, and the screen layer aspect-fits within the frame.

Existing projects with no `canvas.size` keep this source-based calculation:

```
sw = screen.width  * (crop.width  if the screen crop is valid, else 1)
sh = screen.height * (crop.height if the screen crop is valid, else 1)

target aspect a:
  auto            sw / sh
  square          1
  landscape4x3    4 / 3
  landscape16x9   16 / 9
  portrait3x4     3 / 4
  portrait9x16    9 / 16

if aspect is auto:        W = sw,      H = sh
else if sw / sh >= a:     W = sw,      H = sw / a
else:                     W = sh * a,  H = sh

W = even(W), H = even(H)
even(v) = max(2, 2 * round(v / 2))    round = half away from zero
```

Rounding must be half away from zero on both platforms. In C# that is `Math.Round(x, MidpointRounding.AwayFromZero)`; Swift's `rounded()` already behaves this way.

**Export size** for a limit `L` on the long side (0 means no limit):

```
s = 1 if L <= 0, else min(1, L / max(W, H))
exportW = even(W * s), exportH = even(H * s)
```

The layout resolver accepts any `(W, H)` and is scale invariant: doubling the canvas doubles every output length.

## 6. Layout resolution

Inputs: a project, its events, a source time `t`, and a canvas size `(W, H)`. Output: a resolved frame (section 6.6). All arithmetic is in doubles with no rounding. Of the events only the cursor samples are used, and only by a zoom that follows the pointer (section 6.8); a project without events resolves as one with none.

`W` and `H` are positive doubles. They need not be integers, and they need not match the natural canvas aspect: a preview resolves at whatever size its view happens to be.

### 6.1 Scene selection

Normalize scenes before use: replace any negative `start` with 0, sort by `start` ascending (stable), keep only the last scene among those sharing a `start`, and treat the first scene's `start` as 0. An empty list becomes one default scene.

The active scene is the last one whose `start <= t`. For `t < 0` it is the first. Sections 6.2 to 6.5 lay out the active scene. Just after a scene starts, the layers may still be on their way from the scene before (section 6.9).

The **effective layout** is the scene's layout, except that a project with no camera source always resolves as `screen`.

### 6.2 Shared quantities

```
m   = min(W, H)
p   = clamp(canvas.padding, 0, 0.4) * m
A   = Rect(p, p, W - 2p, H - 2p)                      content area
as  = sw / sh                                         screen content aspect (section 5)
cw  = camera.width  * (crop.width  if the camera crop is valid, else 1)
ch  = camera.height * (crop.height if the camera crop is valid, else 1)
ac  = cw / ch                                         camera content aspect
Rs  = clamp(screen.cornerRadius, 0, 0.2) * m          card radius in pixels

fit(a, R):                                            largest rect of aspect a centered in R
  if R.width / R.height > a:  h = R.height, w = h * a
  else:                       w = R.width,  h = w / a
  return Rect(R.x + (R.width - w) / 2, R.y + (R.height - h) / 2, w, h)
```

### 6.3 Layouts

**`screen`**: `screenRect = fit(as, A)`. No camera.

**`bubble`**: `screenRect = fit(as, A)`, and the camera is placed against a canvas corner.

```
d = clamp(bubble.size, 0.08, 0.6) * m
if shape is circle or squircle:   bw = d, bh = d
else:                             bh = d, bw = d * clamp(ac, 0.5, 2)
if bw > 0.9 * W:                  bh = bh * (0.9 * W / bw), bw = 0.9 * W

g = 0.03 * m
x = g            for a Left anchor      x = W - g - bw   for a Right anchor
y = g            for a Top anchor       y = H - g - bh   for a Bottom anchor
x = x + bubble.offsetX * W
y = y + bubble.offsetY * H
x = clamp(x, 0, W - bw)
y = clamp(y, 0, H - bh)
cameraRect = Rect(x, y, bw, bh)
```

**`sideBySide`**: the two cards form one group centered in the content area. The canvas is split horizontally when `W >= H` and stacked vertically otherwise.

```
gap = 0.02 * m
f   = clamp(split.cameraFraction, 0.15, 0.6)

horizontal (W >= H):
  camW = f * (A.width - gap)
  s    = fit(as, Rect(0, 0, A.width - gap - camW, A.height))     only s.width and s.height are used
  x0   = A.x + (A.width - (s.width + gap + camW)) / 2
  y0   = A.y + (A.height - s.height) / 2
  trailing:  screenRect = Rect(x0, y0, s.width, s.height)
             cameraRect = Rect(x0 + s.width + gap, y0, camW, s.height)
  leading:   cameraRect = Rect(x0, y0, camW, s.height)
             screenRect = Rect(x0 + camW + gap, y0, s.width, s.height)

vertical (W < H):
  camH = f * (A.height - gap)
  s    = fit(as, Rect(0, 0, A.width, A.height - gap - camH))
  x0   = A.x + (A.width - s.width) / 2
  y0   = A.y + (A.height - (s.height + gap + camH)) / 2
  trailing:  screenRect = Rect(x0, y0, s.width, s.height)
             cameraRect = Rect(x0, y0 + s.height + gap, s.width, camH)
  leading:   cameraRect = Rect(x0, y0, s.width, camH)
             screenRect = Rect(x0, y0 + camH + gap, s.width, s.height)
```

**`camera`**: `cameraRect = A`. No screen.

### 6.4 Source rectangles

- Screen: the zoom window at `t` (section 6.8). When no zoom is active that is the valid screen crop, or `Rect(0, 0, 1, 1)`.
- Camera: the camera content is aspect-filled into `cameraRect`, centered.

```
c  = the valid camera crop, or Rect(0, 0, 1, 1)
ad = cameraRect.width / cameraRect.height
if ac > ad:   k = ad / ac,  source = Rect(c.x + c.width * (1 - k) / 2, c.y, c.width * k, c.height)
else:         k = ac / ad,  source = Rect(c.x, c.y + c.height * (1 - k) / 2, c.width, c.height * k)
```

### 6.5 Styling values

```
screen cornerRadius = min(Rs, min(screenRect.width, screenRect.height) / 2)

camera in the bubble layout, by camera.shape:
  circle             shape circle,            cornerRadius = min(bw, bh) / 2
  squircle           shape squircle,          cornerRadius = min(bw, bh) / 2
  roundedRectangle   shape roundedRectangle,  cornerRadius = clamp(camera.cornerRadius, 0, 0.5) * min(bw, bh)
  rectangle          shape rectangle,         cornerRadius = 0

camera in the sideBySide and camera layouts:
  cornerRadius = min(Rs, min(cameraRect.width, cameraRect.height) / 2)
  shape        = roundedRectangle if cornerRadius > 0, else rectangle

shadow for intensity s = clamp(value, 0, 1):
  blur = s * 0.04 * m,  offsetY = s * 0.012 * m,  opacity = s * 0.5

camera borderWidth = clamp(camera.borderWidth, 0, 0.02) * m
```

A squircle is drawn as the superellipse `|x/a|^5 + |y/b|^5 = 1` inscribed in the bubble rect.

Camera timing: `tc = t - camera.startOffset`. The camera is `visible` when `0 <= tc <= camera.duration`, and `sourceTime = clamp(tc, 0, camera.duration)`. Visibility never changes the geometry.

Draw order: background, screen shadow, screen, click effects (clipped to the screen card), the pointer (section 6.11, clipped to the screen card), camera shadow, camera, camera border, branding.

### 6.6 Resolved frame

```json
{
  "sceneIndex": 0,
  "layout": "bubble",
  "screen": {
    "rect": { "x": 0, "y": 0, "width": 0, "height": 0 },
    "source": { "x": 0, "y": 0, "width": 1, "height": 1 },
    "cornerRadius": 0,
    "shadow": { "blur": 0, "offsetY": 0, "opacity": 0 },
    "opacity": 1
  },
  "camera": {
    "rect": { "x": 0, "y": 0, "width": 0, "height": 0 },
    "source": { "x": 0, "y": 0, "width": 1, "height": 1 },
    "shape": "circle",
    "cornerRadius": 0,
    "mirror": true,
    "borderWidth": 0,
    "shadow": { "blur": 0, "offsetY": 0, "opacity": 0 },
    "sourceTime": 0,
    "visible": true,
    "opacity": 1
  }
}
```

`screen` is null in the `camera` layout. `camera` is null when the effective layout is `screen`. `sceneIndex` indexes the normalized scene list, and `layout` is the effective layout. `opacity` is 1, and a layer the layout does not have is null, except while a scene is being entered with a morph (section 6.9). A renderer draws the layers the frame has and does not go by `layout`.

### 6.7 Drawing rules

These are not covered by fixtures, because they describe pixels rather than geometry. Both renderers follow them so an export looks the same on either platform.

- **Color.** Colors are sRGB. Gradients are interpolated, and layers are blended, on the encoded (gamma) values, as the screenshot editors do. Screen pixels are not color-converted. The frame is opaque: a background color with alpha is that color over black.
- **Shadow.** The layer's shape, moved down by `offsetY`, is blurred with a Gaussian whose standard deviation is `blur` pixels, then drawn in black at `opacity` under the layer. A renderer may limit the blur; Direct2D stops at 250 pixels, which no canvas up to 3840 pixels reaches.
- **Layer edges.** A renderer may move a layer's edges to the nearest whole pixel before drawing.
- **Camera border.** A stroke of `borderWidth` pixels (at least 1 when the width is above 0) drawn inside the camera shape, in `camera.borderColor`.
- **Click effects.** A click at time `tc` is drawn while `0 <= t - tc <= overlays.clicks.duration`, with `p = (t - tc) / duration`. `overlays.clicks.style` says what is drawn. Every style is drawn in `overlays.clicks.color`, clipped to the screen card, and is built from the same shared numbers:

  ```
  k        = capture.scale * (sources.screen.width / capture.width) * (screenRect.width / (source.width * sources.screen.width))
  D        = max(0, overlays.clicks.size) * k           the diameter
  S        = max(0, overlays.clicks.strokeWidth) * k    the stroke
  A        = clamp(overlays.clicks.opacity, 0, 1)
  center C = screenRect origin + ((click - source origin) / source size) * screenRect size
  eo(x)    = 1 - (1 - x)^3
  ```

  `k` is canvas pixels per point of the captured screen. `source` is the resolved screen source rect. When `capture.width` is missing or 0 the ratio `sources.screen.width / capture.width` is 1. A click whose center falls outside the visible source rect is not drawn. A style is a list of primitives, in canvas pixels, drawn in order, each with its own `alpha`:

  - `Ring(cx, cy, radius, stroke, alpha)`: a circle whose stroke is centered on `radius`.
  - `Disc(cx, cy, radius, alpha)`: a filled circle.
  - `Line(x1, y1, x2, y2, stroke, alpha)`: a straight stroke with a round cap at both ends.
  - `Chip(cx, cy, width, height, rotation, alpha, hue)`: a filled rectangle centered on `(cx, cy)`, turned clockwise on the screen by `rotation` radians (y points down). It is drawn in the click color with its HSV hue turned by `hue` degrees, keeping saturation and value, so a grey click color stays grey.

  A primitive whose `alpha` is 1e-12 or less, or any of whose numbers is not finite, is skipped, and so is a stroked primitive (`Ring`, `Line`) whose `stroke` is 0 or less. The area a click can touch is the union of its primitives' reach, plus 1 pixel, which a renderer clips to the screen card.

  | `style` | Primitives, for `0 <= p <= 1` |
  |---|---|
  | `ring` | `Ring(C, D/2 + D*0.58*p, S, (1 - p)*A)`. The only style older apps know |
  | `ripple` | for `i` in 0, 1, 2 with `q = (p - 0.2*i) / 0.6`, when `0 <= q <= 1`: `Ring(C, D*(0.15 + 0.7*eo(q)), S*(1 - 0.5*q), (1 - q)*A*(1 - 0.25*i))` |
  | `pulse` | `Disc(C, D*0.5*(0.4 + 0.8*eo(p)), (1 - p)*A*0.55)`. Does not use the stroke |
  | `target` | with `R = D*0.5*(1.5 - 0.9*eo(p))` and `a = (1 - p*p)*A`: `Ring(C, R, S, a)`; four `Line`s at `theta = i*90°` for `i` in 0 to 3, along `(cos theta, sin theta)` from the distance `R + S` to `R + S + D*0.16` from `C`, stroke `S`, alpha `a`; and `Disc(C, max(S*1.25, D*0.05), A*min(1, 4*p)*(1 - p))` |
  | `burst` | with `e = eo(p)`, `rin = D*0.5*(0.3 + 0.9*e)` and `rout = rin + D*0.28*(1 - p)`: eight `Line`s at `theta = i*45°` for `i` in 0 to 7, from `rin` to `rout` along `(cos theta, sin theta)`, stroke `S`, alpha `(1 - p)*A` |
  | `confetti` | 14 `Chip`s, see below. Does not use the stroke |

  The ease `eo` is computed by multiplying, `1 - (1 - x)*(1 - x)*(1 - x)`, so that every platform gets the same bits.

  **Confetti.** The pieces come from the time of the click, so they are the same in every frame and in every app:

  ```
  seed      = uint32 of round-half-away-from-zero(tc * 1000), with tc below 0 read as 0
  hash(x)   = lowbias32 on uint32, wrapping:  x ^= x >> 16;  x *= 0x7feb352d;  x ^= x >> 15;  x *= 0x846ca68b;  x ^= x >> 16
  rnd(j, n) = hash(seed ^ ((j*8 + n + 1) * 0x9E3779B9 mod 2^32)) / 4294967296        in [0, 1)
  for j in 0 ... 13:
    angle = 2*pi * (j + rnd(j, 0)) / 14
    dist  = D * (0.5 + 0.9*rnd(j, 1))
    side  = D * 0.14 * (0.7 + 0.9*rnd(j, 2))
    rot0  = 2*pi * rnd(j, 3)
    spin  = (rnd(j, 4) * 2 - 1) * 10
    Chip(cx = C.x + cos(angle)*dist*eo(p),
         cy = C.y + sin(angle)*dist*eo(p) + D*0.8*p*p,
         width = side, height = side*0.5, rotation = rot0 + spin*p,
         alpha = (1 - p*p)*A, hue = (j mod 6) * 60)
  ```

  So the pieces fly out from `C`, spinning, and then fall. A zoom enlarges every size and distance with the picture, because `D`, `S` and `C` come from the resolved source rect.

  The fixtures in `clicks/` give the primitives of each style at several values of `p`, and the numbers behind the confetti.
- **Opacity.** A layer whose `opacity` is below 1 is put together by itself first, with everything that belongs to it: its shadow, its picture, its border, and for the screen its click effects and pointer. The whole is then laid on the frame that much see-through. So a card that fades does not show its own shadow through itself, and its border and its click effects fade with it. A layer whose `opacity` is 0 is not drawn.
- **Person cutout.** With `camera.cutout` set to `blur` or `remove`, the renderer finds the people in each camera frame. How it does that is the platform's own and is not specified, so the edge of a person is not the same pixel for pixel on two platforms. macOS uses the Vision framework. Windows runs a segmentation model with the machine learning API that is part of Windows, and lays the 256 by 256 picture it gets back over the camera frame with a cubic filter.
  - `blur`: everything but the people is blurred with a Gaussian whose standard deviation is 2 percent of the longer side of the camera frame, in camera pixels, before the frame is cropped, mirrored, and scaled into the layer. The layer is otherwise drawn as always.
  - `remove`: everything but the people is transparent, so the layer shows what is under it there. The shape still clips the layer. The layer has no shadow and no border, because those belong to a frame that is no longer there.
  - A renderer that cannot find people draws the layer as with `none`. On Windows that is the case while the app does not have the model's file. When finding them fails for one frame, that frame is drawn as with `none`.
- **Cursor samples** are steps, not line segments: at time `t` the pointer is at the latest sample at or before `t`. That is why a resting pointer needs no repeated samples.

### 6.8 Zoom

A zoom magnifies the screen inside its card. For as long as it lasts, the screen's source rectangle is a smaller one, the zoom window. The card, the camera, and the canvas do not move, and the natural canvas size does not change. The `camera` layout shows no screen, so a zoom does nothing there.

```
base = the valid screen crop, or Rect(0, 0, 1, 1)
```

**Normalization.** Before use, in this order:

1. Replace a negative `start` with 0.
2. Drop every zoom with `end <= start`.
3. Sort by `start` ascending (stable), and keep only the last zoom among those sharing a `start`.
4. Where a zoom starts before the one before it ends, the earlier one ends there: `earlier.end = later.start`.

Normalized zooms do not overlap. A zoom is **chained** to the one before it when its `start` equals that zoom's `end` exactly. An editor that wants two zooms chained stores the same number in both.

The **active zoom** at `t` is the one with `start <= t < end`. With no active zoom the window is `base`.

**The window a zoom holds** at time `t`:

```
s        = clamp(scale, 1, 5)
w        = base.width  / s
h        = base.height / s
(fx, fy) = the focus at t (below)
x        = max(base.x, min(fx - w / 2, base.x + base.width  - w))
y        = max(base.y, min(fy - h / 2, base.y + base.height - h))
held(zoom, t) = Rect(x, y, w, h)
```

The window is centered on the focus and pushed back inside `base` where it would stick out. The lower bound is applied last, so it wins if rounding puts the upper bound below it.

**Focus.** For `point`, `(clamp(focus.x, 0, 1), clamp(focus.y, 0, 1))`. For `cursor`, the pointer's mean position over the second centered on `t`:

```
samples = events.cursor sorted by t (stable), each x and y clamped to 0..1
none:     use the point focus

a = t - 0.5,  b = t + 0.5
sample i lasts from from_i to until_i:
  from_i  = samples[i].t,      or minus infinity for the first sample
  until_i = samples[i + 1].t,  or plus infinity for the last sample
fx = sum over i of samples[i].x * max(0, min(b, until_i) - max(a, from_i))
fy = the same with y
```

The second is one long, so the sum is the mean. Before the first sample the pointer counts as being at the first sample, and after the last one at the last.

**Moving in and out.**

```
in   = clamp(easeIn, 0, 3)
out  = clamp(easeOut, 0, 3), or 0 when the next zoom is chained to this one
d    = end - start
if in + out > d:   f = d / (in + out),  in = in * f,  out = out * f

from(t)       = held(previous zoom, t) when this zoom is chained to it, otherwise base
ease(u)       = u * u * (3 - 2 * u)
lerp(A, B, k) = A + (B - A) * k        for x, y, width, and height separately

if t < start + in:        window = lerp(from(t), held(zoom, t), ease((t - start) / in))
else if t > end - out:    window = lerp(base,    held(zoom, t), ease((end - t) / out))
else:                     window = held(zoom, t)
```

A zoom with `easeIn` 0 cuts in, and one with `easeOut` 0 cuts out. Between two chained zooms the window moves straight from the first place to the second and does not open out in between.

Nothing else changes for a zoom. The click effects follow by themselves, because their size and position are already computed from the resolved source rectangle (section 6.7).

### 6.9 Scene transitions

A scene whose `transition.kind` is `morph` is entered by moving the layers from where the scene before had them to where this scene has them. A scene whose kind is `cut` is entered at once, and so is the first scene whatever it says.

```
i = the index of the active scene (section 6.1), with i >= 1 and kind morph
d = min(clamp(transition.duration, 0, 2), start of scene i + 1 - start of scene i)
    the last scene has no scene after it and no such limit

the layers are moving while d > 0 and start_i <= t < start_i + d
k = ease((t - start_i) / d)                       ease as in section 6.8

F = the frame sections 6.2 to 6.5 give for scene i - 1 at time t      where the layers come from
G = the frame they give for scene i at time t                         where they are going
```

F and G are worked out for the same `t`, so they have the same zoom window and the same camera timing. A move is never longer than its scene, so the scene before has always finished its own move by the time the next one begins: F is a scene at rest.

A layer that F and G both have (the screen, or the camera):

```
rect           lerp(F.rect, G.rect, k)            x, y, width, and height separately
cornerRadius   rF + (rG - rF) * k                 rF and rG are the corner radii in F and G
opacity        1

screen source  the zoom window, as in F and G
camera source  section 6.4 again, for the rect the camera now has
camera shape   the shape F and G share, or roundedRectangle when they differ

when the camera's shapes differ, a squircle's radius counts as
               0.22 * min(rect.width, rect.height)        of its own rect, in F or in G
```

Shadows, the camera's border, its mirroring, and its timing do not depend on the scene, so they are the same in F and G and stay as they are. Working the camera's source out again for each rect keeps its picture cropped to its card and never stretched.

A camera that changes shape moves as a rounded rectangle, and its outline does not jump at either end. A circle is a rounded rectangle whose radius is half its side, which is the radius it resolves to. A squircle resolves to that radius too, but is drawn without one, and reaches further into the corners of its box than a circle: the rounded rectangle that reaches as far has a radius of 0.22 of the side, so that is what a squircle counts as when it turns into another shape or another shape turns into it. Between two squircles the shape stays a squircle and the radius is not drawn.

A layer that only F has stays exactly as it is in F, with `opacity` `1 - k`. A layer that only G has is exactly as it is in G, with `opacity` `k`.

`sceneIndex` and `layout` are those of scene `i`, also while the layers move. So while the `camera` layout is being entered the frame still has a screen, fading out.

### 6.10 Annotations

Annotations are drawn over the camera and under the badge. Draw the `spotlight` first, then `magnify` entries, then all other kinds. Within each group the last entry in the array is on top. Preview hit testing and layer reordering respect these groups. They are not part of the resolved frame of section 6.6: they are worked out from it, for the same `t` and canvas.

Layout below is in unrotated canvas coordinates. `rotation` then turns the complete annotation clockwise about its resolved anchor, including an arrow's or a line's tail, a callout's box and pointer, a mouse pointer's whole cursor, and an emoji's shadow (a mouse pointer's shadow keeps its offset on the screen: see **Mouse pointer**). Omitted rotation is zero, so older projects keep their appearance. The selection outline and grips use the same transform. Corner grips resize areas in their local axes, holding the opposite corner fixed; holding Shift while dragging a shape's corner (any kind except `redact`) keeps its sides equal on the canvas, for a square, circle or regular star, and turns off center snapping for that drag. The equal side is at least the smallest area and at most the largest that `width` and `height` can both store (the canvas's short side, or for `screen` areas the recording's), so it stays square. For arrows, lines, callouts, text, mouse pointers and emoji they uniformly change `scale` about the anchor (and multiply an arrow's, line's or callout's offsets by the same factor). All kinds except `magnify` and `spotlight` have a rotation grip and a keyboard-accessible Rotation slider. Emoji use one Size slider; a legacy `size` preset is still honored without a second control.

A rotated blur or pixelation keeps the underlying image stationary: its sample region is the whole-pixel, canvas-clipped bounding rectangle of the rotated area, and the filtered pixels are composited through only the rotated coverage mask. The pixels themselves are not rotated. An unrotated redaction keeps the sampling rules below.

```
W, H = the canvas
m    = min(W, H)

style     fill     text
red       #FF453A  #FFFFFF
blue      #0A84FF  #FFFFFF
yellow    #FFD60A  #1C1C1E
white     #FFFFFF  #1C1C1E
dark      #1C1C1E  #FFFFFF
lagoon    #3547D4  #FFFFFF  gradient to #007968
berry     #6027B9  #FFFFFF  gradient to #C51D63
sunrise   #FF896E  #192441  gradient to #FFDF54
sticker   #5842B7  #FFFFFF  rim #FFFFFF
neon      #BCF643  #192441  rim #192441

size      font       stroke
small     m * 0.028  m * 0.006
medium    m * 0.036  m * 0.009
large     m * 0.05   m * 0.013

font   = size's font * clamp(scale, 0.5, 3)
stroke = size's stroke * clamp(scale, 0.5, 3)
fill   = the annotation's fill when it is #RRGGBB, otherwise the style's
text   = the annotation's textColor when it is #RRGGBB, otherwise the style's
```

A color with an alpha is not one of these and leaves the style's, so a box and its pointer never show through one another.

**Which are drawn.** An annotation is drawn at `t` when all of these hold:

- its `kind` is one this section describes;
- `start <= t < end`;
- for a `callout`, `text`, or `emoji`, `text` has a character in it other than white space (below);
- it has an anchor (below), and its opacity is above 0.

That opacity is the one before fades (below). A fade can bring an annotation to nothing at its very `start` or `end`, but it is still resolved there, so an editor can still find and select it.

A frame is judged at an instant inside it, not exactly at its start: Windows uses the frame's middle, and macOS a tenth of a millisecond of output time after its start, so a clock rounded to ticks cannot put it a hair early. Either way an annotation whose `start` or `end` falls on a frame boundary starts or stops with that frame. Adding or pasting one at the playhead starts it where the frame in view starts, on the project's frames in a timeline, never after the playhead.

White space here is exactly U+0009 to U+000D, U+0020, U+0085, U+00A0, U+1680, U+2000 to U+200B, U+2028, U+2029, U+202F, U+205F, and U+3000. A reader goes by this list and not by its platform's own idea of white space, because those differ: one of them counts U+200B and the other does not.

**Anchor and opacity.**

```
p = (clamp(x, 0, 1), clamp(y, 0, 1))

attach frame:
  anchor  = (p.x * W, p.y * H)
  opacity = 1

attach screen:
  needs a resolved screen with source.width > 0 and source.height > 0,
  and source.x <= p.x <= source.x + source.width, and the same for y
  anchor  = screen.rect origin + ((p - source origin) / source size) * screen.rect size
  opacity = screen.opacity
```

So a `screen` annotation follows a zoom, a crop, and a scene moving into place, and is not drawn while its point is out of view, or in the `camera` layout. Its size does not change with a zoom, because every size below comes from the canvas. It is not clipped to the screen card, and neither is a `frame` annotation clipped to anything but the canvas.

**Fades.** `fadeIn` and `fadeOut` multiply that opacity, with the ease of a zoom (section 6.8):

```
fin, fout = fadeIn, fadeOut, each 0 when it is not a finite number, then clamped 0 to 3
d = end - start
if fin + fout > d:  fin, fout = fin * d / (fin + fout), fout * d / (fin + fout)
ease(u) = u * u * (3 - 2 * u)
k = 1
if fin  > 0 and t < start + fin:  k = min(k, ease((t - start) / fin))
if fout > 0 and t > end - fout:   k = min(k, ease((end - t) / fout))
opacity = opacity * k                    (a redact keeps k = 1)
```

Like `start` and `end`, they are in source seconds at the same `t`, so a sped-up range plays a fade faster. The result is the opacity every part of the annotation is drawn with: its fill, stroke, text, shadow, a lens, and an image or video on top of `mediaOpacity`, and a pointer or line on top of `fillOpacity`. A redaction never fades, so what it hides is never seen, even for one frame. Fixtures: [`shared/studio/fixtures/annotations/fades.json`](../shared/studio/fixtures/annotations/fades.json).

In the editor, **Fade in** and **Fade out** are switches with a length each, from 0.1 to 3 seconds; switching one on gives it 0.5 seconds unless `canvas.markDefaults` has a length for it. Redactions do not show them. While playback is paused, the editor draws the selected annotation without its fades, so it can be seen while it is edited; playback and every export fade it.

```
offset = (clamp(offsetX, -1, 1) * m, clamp(offsetY, -1, 1) * m)
```

**Preset effects.** Without a custom `fill`, gradients run from tail to tip on arrows and lines, or diagonally from top left to bottom right across a shape or text/callout box. An outline adds a contrasting rim (35% of stroke width or 11% of font size). A shape's interior fill and the text color remain independent. Redactions never receive either effect. Older readers treat an unrecognized style as `red` and ignore `arrowBend`.

**Custom gradients (v1 through v4).** `strokeGradient` replaces `fill` and any preset effect
on a shape outline, arrow body or line. `fillGradient` replaces `shapeFill` only on a closed
shape, keeping `shapeFillOpacity` (default 0.35). Both are optional and independent.
For example, a heart can have these fields:

```json
"strokeGradient": { "start": "#6027B9", "end": "#C51D63", "angle": 0 },
"fillGradient": { "start": "#FF896E", "end": "#FFDF54", "angle": 90 },
"shapeFillOpacity": 0.8
```

Both stops are `#RRGGBB`. Missing or null `angle` uses the preset axis (shape diagonal or
stroke tail to tip). An explicit angle is 0 to 360 degrees clockwise in local pixels **before**
annotation rotation: 0 left to right, 90 top to bottom. For unit direction `d = (cos θ, sin θ)`
the endpoints are `center ± d × (|d.x| × width + |d.y| × height) / 2`. Use the shape's rect
or the rectangle between the stroke endpoints, with each stroke extent at least the stroke
thickness. Extend the end colors outside that span. Ignore a malformed gradient as a whole.

**New-mark gradients.** Under `canvas.markDefaults`, `arrow`, `line` and `shape` accept
`strokeGradient` and `shape` also accepts `fillGradient`. Without `strokeGradient`, a valid
`fill` overrides `style` (`lagoon`, `berry` or `sunrise`). A line without any of the three
inherits the arrow's ink. A checkmark or X mark takes only the shape outline. Defaults never
change existing marks. In v4 each added mark keeps its own gradients on its timeline clip.
These are optional fields, not a schema upgrade.

**Arrow.** With `arrowBend = b`, the quadratic Bézier control point is the chord midpoint plus `2b × (dy, −dx)`, where `(dx, dy) = anchor − tail` in canvas pixels before rotation. The draggable handle is halfway along the curve at `t = 0.5`. Nonzero bends and preset effects use the screenshot editor's round-ended filled arrow outline, with a tangent-aligned head sized relative to stroke width rather than a fixed pixel minimum. Straight, solid arrows retain the original geometry:

```
tail      = anchor + offset
length    = |tail - anchor|                     not drawn when this is 0
direction = (tail - anchor) / length
head      = min(stroke * 3.2, length)
hasShaft  = head < length
headBase  = anchor + direction * head
halfWidth = head * 0.62
```

With `hasShaft`, a straight line of width `stroke` runs from `tail`, where it has a round cap, into the head. Without it the arrow is its head alone. The head is a filled triangle from `anchor` to `headBase ± halfWidth` at right angles to `direction`. Both are in the style's fill.

**Line.** A `line` is an arrow's shaft all the way, with no head. It resolves like an arrow (`tail = anchor + offset`, `length = |tail - anchor|`, not drawn when this is 0, `stroke` from the table above), but its stroke is a straight segment of width `stroke` from `anchor` to `tail` with a **round cap at both ends**, in `fill` (the style's fill when `fill` is empty). The resolved fixtures give `headBase = anchor`, `halfWidth = 0`, `hasShaft = true`. `fillOpacity`, 0 to 1 and 1 when omitted, multiplies the annotation's opacity for the whole stroke, which is put together by itself and laid on the frame as one (section 6.7). `textColor` and `text` are not used. A line has the arrow's grips: the one at `anchor` moves the start, the one at `tail` moves the other end, and the body moves `x`, `y` with the other end following. Dragging to a length under 0.02 of `m` is refused. A line is hit within `max(7 px, 1.5 * stroke)` of the segment, the same strip as an arrow's, so a thin line stays easy to take hold of. `rotation` turns the whole line about `anchor`.

**Mouse pointer.** A `pointer` is the screenshot editor's Pointer tool and uses its outlines (`PointerGeometry` on Windows, the shared pointer outlines on macOS). `x`, `y` is the **hotspot**, the pixel the pointer points to, so a `screen` pointer follows a zoom like a click. It has no text and no offset; a blank `text` does not stop it being drawn.

```
side    = m * share * clamp(scale, 0.5, 3)        share: small 0.035, medium 0.05, large 0.075
unit    = the style's outline, below, in the unit square
hotspot = the style's hotspot, below, in the unit square
corner  = anchor + (unit - hotspot) * side        unturned canvas coordinates
width   = side * 0.04                             the outline's width
fill    = the annotation's fill when it is #RRGGBB, otherwise #FFFFFF
outline = the annotation's textColor when it is #RRGGBB, otherwise #000000
```

`style` is not used by a pointer. `pointerStyle` picks the cursor, and anything else than the three reads as `arrow`:

| `pointerStyle` | hotspot | outline, in the unit square, in this order |
|---|---|---|
| `arrow` | (0.08, 0.04) | (0.08, 0.04) (0.08, 0.84) (0.29, 0.64) (0.45, 0.96) (0.59, 0.89) (0.42, 0.58) (0.72, 0.58) |
| `hand` | (0.36, 0.04) | (0.36, 0.04) (0.46, 0.04) (0.46, 0.40) (0.55, 0.36) (0.63, 0.40) (0.70, 0.38) (0.81, 0.45) (0.81, 0.72) (0.70, 0.96) (0.35, 0.96) (0.25, 0.74) (0.12, 0.62) (0.13, 0.52) (0.20, 0.48) (0.36, 0.61) |
| `text` | (0.5, 0.5) | (0.24, 0.04) (0.76, 0.04) (0.76, 0.16) (0.58, 0.16) (0.58, 0.84) (0.76, 0.84) (0.76, 0.96) (0.24, 0.96) (0.24, 0.84) (0.42, 0.84) (0.42, 0.16) (0.24, 0.16) |

The corners are a closed polygon. It is filled with `fill`, then its edge is stroked with `outline` at `width`, centered on the edge, with round joins and no dashes. `rotation` turns the polygon clockwise about `anchor` (the hotspot). `fillOpacity`, clamped to 0 to 1 and 1 when omitted, multiplies the annotation's opacity for the whole cursor, so the fill, its outline and its shadow fade as one; at 0 nothing is drawn. With `shadow` true it has a drop shadow: the same polygon (fill and outline) in black at opacity 0.35, blurred with a standard deviation of `width`, and moved by `(width, width)` **on the screen**, down and right, whichever way the pointer is turned (before the turn that offset is `rotate(-rotation) * (width, width)`). The shadow is under the cursor and never changes what is hit. An annotation made in the editor starts with `shadow` true, as the screenshot editor's pointer does, and one without the field has none.

A pointer is hit inside the box that holds its turned outline, which is `bounds = (min, max)` of the unit outline's corners, placed as the corners are. Its corner grips scale about the anchor (they change `scale`, so the hotspot stays where it is), the rotation grip changes `rotation`, and there is no second end: a drag of the body moves `x`, `y`.

**Callout and text box.** A box holds the text, centered line by line. Text is in the platform's system font, semibold or bold, at `font` pixels, and wraps at `maxTextWidth`. How wide and tall it comes out is the platform's, so a box is not the same size on two platforms to the pixel.

```
center       = anchor + offset for a callout, anchor for text
padX         = font * 0.7
padY         = font * 0.45
radius       = font * 0.4
maxTextWidth = max(font, W * 0.7 - 2 * padX)

(tw, th)     = the measured size of the text
box.width    = tw + 2 * padX
box.height   = th + 2 * padY
box.x        = max(0, min(center.x - box.width / 2,  W - box.width))
box.y        = max(0, min(center.y - box.height / 2, H - box.height))
textRect     = (box.x + padX, box.y + padY, tw, th)
```

The box is pushed back inside the canvas where it would stick out. The lower bound is applied last, so its top and left stay in view when it is larger than the canvas. It is filled with the style's fill, with corners of `radius`, and the text is in the style's text color. A text box's fill is drawn at `clamp(fillOpacity, 0, 1)` of its alpha, and not at all at 0; omitted, it is 1. A callout's box and pointer are always opaque. The fixtures give each box's resolved `fillOpacity`, 1 when it is not listed.

**A callout's pointer** is a filled triangle in the style's fill, from the box to `anchor`. It is left out when `anchor` is inside the box or on its edge.

```
dx = max(box.x - anchor.x, anchor.x - (box.x + box.width),  0)
dy = max(box.y - anchor.y, anchor.y - (box.y + box.height), 0)

dy >= dx: the top edge when anchor.y < box.y, otherwise the bottom edge
  half = min(font * 0.45, max(0, box.width / 2 - radius))
  cx   = max(box.x + radius + half, min(anchor.x, box.x + box.width - radius - half))
  base = (cx - half, edge) and (cx + half, edge)

otherwise: the left edge when anchor.x < box.x, otherwise the right edge
  half = min(font * 0.45, max(0, box.height / 2 - radius))
  cy   = max(box.y + radius + half, min(anchor.y, box.y + box.height - radius - half))
  base = (edge, cy - half) and (edge, cy + half)
```

**Oval and thought bubble.** `calloutShape` of a `callout` swaps the rounded box for the screenshot editor's shapes, with the same geometry (`CalloutGeometry` and `ThoughtCloudGeometry` in the Windows app, the `callout` fixtures in `shared/screenshot/fixtures/`). A text box (`kind` `text`) is always a rectangle. The shape's body is the box above with the text kept to a smaller share of it, and `textRect` is centered in the body:

```
factor       = 1 for rectangle, 1 / sqrt(2) for oval, 0.56 for thought
maxTextWidth = max(font, W * 0.7 * factor - 2 * padX)

body.width   = (tw + 2 * padX) / factor
body.height  = (th + 2 * padY) / factor
body.x, y    = placed and pushed inside the canvas as the box above is
textRect     = (body.x + (body.width - tw) / 2, body.y + (body.height - th) / 2, tw, th)
pointerWidth = font * 0.9      (2 * the half base above)
```

`box` in the fixtures is the body, and it is what a click on the callout hits, except that an oval is hit inside its ellipse. The tail exists when `distance = hypot((anchor.x - cx) / (body.width / 2), (anchor.y - cy) / (body.height / 2))` is more than 1, with `(cx, cy)` the body's center, and `pointerWidth` is above 0. The fill (and its opacity) is that of a rectangle callout, and `radius` is not used. A callout of any shape is always opaque, and the whole shape and the text turn about `anchor` with `rotation`.

- **Oval.** One outline: the ellipse of `body` with the arc that faces `anchor` cut out and replaced by two lines to `anchor`. With `rx = body.width / 2`, `ry = body.height / 2`, `a = atan2((anchor.y - cy) / ry, (anchor.x - cx) / rx)`, `tangent = hypot(rx * sin(a), ry * cos(a))`, `delta = min(PI / 3, asin(min(1, pointerWidth / (2 * tangent))), acos(1 / distance))`, the ellipse is drawn clockwise from the angle `a + delta` to `a + 2 * PI - delta` (parameter angles, so the point is `(cx + rx * cos(t), cy + ry * sin(t))`), then lines to `anchor` and back to the start. The fixtures' `tailBase` is those two points on the ellipse, start first.
- **Thought bubble.** The cloud of the screenshot editor, which is `ThoughtCloudGeometry.Build(body)` (the puffs of `cloud.json`), filled together with up to three dots toward `anchor`. With `boundary = (cx, cy) + (anchor - (cx, cy)) / distance`, `gap` the length from `boundary` to `anchor`, and `r = min(pointerWidth / 2, gap * 0.14)`, the dots are circles at `boundary + (anchor - boundary) * f` of radius `r` for `f = 0.22`, `0.66 * r` for `f = 0.55` and `0.40 * r` for `f = 1 - 0.40 * r / gap`, in that order. The fixtures' `dots` are those circles.

A thought bubble's dots are separate outlines, so the spaces between them are not hit.

**Opacity and drawing.** An annotation below an opacity of 1 is put together by itself and laid on the frame that much see-through, so its parts do not show through one another (section 6.7). A renderer may let a pointer or a shaft run a pixel or more into the shape it joins, so no seam shows, and may move a box to whole pixels.

**Magnify.** A lens uses the point anchor and opacity above. Its diameter is `clamp(diameter, 0.05, 1) * m`, independent of the screen's crop, zoom and aspect. Its rim grip resizes around the anchor. It is clipped at the canvas edge, never rotated, and ignores `width`, `height`, `scale`, `size`, `style` and `shadow`.

Each frame, take the visible picture (background, screen, clicks and camera) before any annotations. In the lens input only, draw every active redaction at full opacity, keeping its style and rotation and extending coverage slightly to protect antialiased edge pixels. Apply opaque solid covers before blur and pixelate can sample their pixels, then restore those covers above the effects. Every lens reads this same protected picture, never another lens. For an offset `d` from the center, sample at `anchor + d / zoom`; glass bends the samples inward in the outer 24% of the radius only. See the [sampling fixture](../shared/screenshot/fixtures/magnify/lens.json) and [shared GPU shader](../shared/studio/StudioMagnify.hlsl). Composite the lens and shadow with the resolved opacity, draw other annotations normally, then branding and captions. At a dissolve, compose both clips independently before blending.

**Spotlight.** A `spotlight` keeps an opening clear and tints the picture around it, to draw the eye to one place. It is a presentation effect, not a redaction: even at full opacity, use `redact` to hide anything. Its opening is an area: it resolves its `rect`, `anchor` and opacity exactly as the areas below do, in either attachment, and is not drawn when either side is 0 or, for `screen`, when none of it is in view, so a clipped opening never darkens the whole frame. It is never rotated and ignores `rotation`, `scale`, `size`, `style`, `fill`, `textColor` and `shadow`. Fades apply as for other kinds. In the editor it starts attached to the frame, as a rectangle in black at 0.6 that includes the background.

```
shape   = spotlightShape when it is ellipse, otherwise rectangle
tint    = spotlightColor when it is #RRGGBB, otherwise #000000
alpha   = clamp(spotlightOpacity, 0, 1), 0.6 when it is not a finite number
covered = the canvas                                 when spotlightIncludeBackground is not false
          the union of the visible screen and camera   when it is false
          (each through its own mask: rounded corners, bubble shape, crop)
tint (covered - opening) with tint at alpha * opacity, source-over, once
```

The opening is `rect` for a rectangle or the ellipse inside it. The tint is laid over the visible picture (background, screen, clicks and camera) before any other annotation, so lenses, other annotations, captions and branding stay bright above it, and lenses still read the untinted safe picture. Where the screen and camera overlap they are tinted once. A spotlight at 0 opacity is still resolved, so an editor can select it, and draws nothing. The fixtures give its `rect`, `anchor`, `opacity`, and the resolved `spotlightShape`, `spotlightColor` (in capitals), `spotlightOpacity` and `spotlightIncludeBackground`.

**One spotlight at a time.** Only one spotlight is drawn at `t`: the first active one in the array. Editors and agents keep spotlights on one clip from overlapping in time: two overlap when `a.start < b.end` and `b.start < a.end`, so one may end exactly where the next starts. Adding, retiming, duplicating or pasting one that would overlap is refused with a message, and the earlier edit is kept; `studio.project.edit` rejects such a patch without changing the project. At a dissolve each clip is composed with its own spotlight before blending. Fixtures: [`shared/studio/fixtures/annotations/spotlight.json`](../shared/studio/fixtures/annotations/spotlight.json). A reader older than `spotlight` keeps it with its fields and does not draw it.

**Areas: shapes and redact.** The shapes are `rectangle`, `ellipse`, `star`, `triangle`, `diamond`, `polygon`, `heart`, `checkmark`, and `xmark`. These cover an area instead of pointing at a place. They follow the rules above for which are drawn, except that they have no text, and they have this area in place of an anchor:

```
c  = (clamp(x, 0, 1), clamp(y, 0, 1))
s  = (clamp(width, 0, 1), clamp(height, 0, 1))    not drawn when either is 0
lo = c - s / 2
hi = c + s / 2

attach frame:
  rect    = (lo.x * W, lo.y * H, s.x * W, s.y * H)
  opacity = 1

attach screen:
  needs a resolved screen with source.width > 0 and source.height > 0,
  and lo.x < source.x + source.width and hi.x > source.x, and the same for y
  rect origin = screen.rect origin + ((lo - source origin) / source size) * screen.rect size
  rect size   = (s / source size) * screen.rect size
  opacity     = screen.opacity
```

So a `screen` area grows and moves with a zoom, unlike the sizes of the other kinds, because it covers a part of the recording. It is drawn while any of it is in view, and is not clipped to the screen card. Everything is clipped to the canvas.

When the editor adds a shape, it starts with equal sides in canvas pixels, normally 15% of the shorter visible side. The editor converts that length to separate `width` and `height` shares at the playhead. This is not an aspect lock: resizing, saved dimensions, and the file defaults for omitted dimensions are unchanged. Redactions keep their rectangular starting area.

A **rectangle** is an outline of width `stroke` in the fill color, centered on the edge of `rect`, with corners of `radius = min(clamp(cornerRadius, 0, 0.5) * m, rect.width / 2, rect.height / 2)`. An **ellipse** is the same outline of the ellipse inside `rect`. The other shapes are the same outline of the screenshot editor's unit-box outlines stretched to `rect`, as given by the [shape fixture](../shared/screenshot/fixtures/shapes/shapes.json): a `star` with `starPoints` points and `starInnerRatio`, a regular `polygon` with `polygonSides` sides, a `triangle`, a `diamond`, and a `heart`. A `checkmark` and an `xmark` are open strokes with round caps and joins, and are never filled. When `shapeFill` is `#RRGGBB`, the inside of a closed shape is first filled with it at `clamp(shapeFillOpacity, 0, 1)`; otherwise it is left empty. `textColor` is not used. A reader older than these shapes keeps them and does not draw them.

A **redaction** hides what is under `rect`: everything drawn before it in this frame, from the background up to the annotations below it in the list. It has no outline.

```
level     blur sigma   pixel cell
light     m * 0.006    m * 0.008
medium    m * 0.012    m * 0.016
heavy     m * 0.022    m * 0.028
```

- `blur`: a Gaussian blur with that standard deviation of the picture inside `rect`, reading no pixel outside it (its edge pixels are extended), laid over `rect`.
- `pixelate`: `rect` divided into square cells of that side, starting at its top left. Each cell is filled with one color, the average of the picture under the part of the cell inside `rect`. A renderer may get the average from its own downscaling filter, so cells may differ a little in color between platforms.
- `solid`: `rect` filled with the fill color. Only this one is sure to hide text: a light blur or large text can stay readable.

The fixtures give each area's `rect`, its `anchor` as the center of `rect`, and `redactAmount`: the sigma for `blur`, the cell for `pixelate`, and 0 for `solid`. A shape also gives `stroke`, `radius` (0 for every shape but a rectangle), `shapeFill` (in capitals, or `""`, always `""` for a checkmark or an xmark), and the clamped `shapeFillOpacity`; a star gives its resolved `starPoints` and `starInnerRatio` and a polygon its `polygonSides`.

**Emoji.** An `emoji` draws its `text` in color, in the platform's color emoji font (Segoe UI Emoji on Windows, Apple Color Emoji on macOS), so the art differs between platforms. It has no box, does not wrap, and draws a `\n` as a new line. `style`, `fill`, and `textColor` do not change it.

```
size      emoji font
small     m * 0.06
medium    m * 0.09
large     m * 0.13

font     = size's emoji font * clamp(scale, 0.5, 3)
(tw, th) = the measured size of the text at font
textRect.x = max(0, min(anchor.x - tw / 2, W - tw))
textRect.y = max(0, min(anchor.y - th / 2, H - th))
```

With `shadow` true it has a drop shadow: black at 45 percent, moved down by `font * 0.04`, blurred with a standard deviation of `font * 0.06`. The fixtures give `font`, `textRect`, and `shadow` for each emoji.

**Image.** An `image` names one still image with `mediaSourceId`, which must match exactly one root `overlaySources[].id`. The registry's `file` is a project-owned plain filename; `width` and `height` record its upright pixel dimensions. Both apps copy chosen files into the working project before adding the annotation, and portable project saves include each registered image. macOS accepts PNG, JPEG, HEIC/HEIF, and WebP; Windows accepts PNG, JPEG, and WebP. Imports are limited to 32 megapixels and 128 MiB and reject animated or damaged images. The image is drawn inside its resolved area with its original alpha, `mediaOpacity`, `cornerRadius`, `rotation`, and optional soft shadow. The shadow is the area's rounded shape, also under transparent pixels, never a filled card. It is a still image, not an animated or timed media source.

**Video.** A `video` names one video file with `mediaSourceId`, which must match an `overlaySources` entry whose `kind` is `video`. Its first video track is drawn upright, as the track's transform says, exactly where and how an image is: scaled to fill the resolved area, with `mediaOpacity`, `cornerRadius`, `rotation`, and the same optional shadow. Both apps copy the chosen file into the working project before adding the annotation, and portable saves include it. Both accept MP4 (`.mp4`, `.m4v`) and QuickTime (`.mov`) files whose first video track the platform can decode; H.264 plays on both. Imports are limited to 2 GiB and 4096 pixels on the longer side and reject files without a decodable video track.

A video plays at its own speed on the edited clock of the clip that shows it. At a source time `t` in `[start, end)`, the frame drawn is the one at `mediaStart + e` seconds into the video, where

```
e = max(0, s0 - start) + (out(t) - out(max(start, s0)))
```

`s0` is the clip's first kept source second, its trimmed start, and `out` is the clip's own source-to-output map (section 7). A cut inside the video's span therefore skips screen time but not video, a speed change does not change how fast the video plays, and the source time before `s0` counts as played, so a video split between two clips, trimmed, or exported as a step (section 17.7) continues where it would have been. When `mediaStart + e` reaches the source's `duration`, a video with `mediaLoop` plays again from `mediaStart`: it shows `mediaStart + (e mod (duration - mediaStart))`. Otherwise its last frame holds until `end`. A loop shorter than 0.1 seconds holds instead. The frame shown is the latest one that starts at or before that time. A frame whose clip is not playing, such as one outside the visible part of a dissolve, does not move the clock. The shared fixture `shared/studio/fixtures/overlays/video-clock.json` holds worked cases.

**Sound.** This version draws only a video's picture. A video adds nothing to the edited mix, the Sound lane, caption review or the `mix1` fingerprint (section 19.1), whatever its source's `hasAudio` says. `mediaMuted` (default `true`) and `mediaVolume` (default 1, 0 to 1) are reserved in version 4 for overlay sound; writers in this version omit them and readers keep them as they are. A project that turns overlay sound on must also define how it enters `mix1`.

Image and video annotations and a non-empty `overlaySources` registry require **v4**, wherever the annotation is: on the root, a timeline clip or a stashed take's clip. Readers through v3 would preserve the annotation as an unknown kind without drawing it, and their portable copies would leave its file behind, so those readers must refuse the project instead. An `image` must name an `image` source and a `video` a `video` source, and a video's `mediaStart` must be finite and below its source's `duration`. Adding an image or a video upgrades a v2 or v3 project to v4 in the same undoable edit, without asking. A v1 project first becomes a one-clip timeline, staged and copied as in section 16, and the conversion, the registry entry and the annotation are one undo step. Undo restores the previous version and registry. Importing a recording whose clip has image or video annotations copies their files into the destination under new registry IDs, points the annotations at the copies, and upgrades the destination to v4. The annotation clipboard carries neither kind, because it carries no media.

`width` and `height` use the same normalized frame/screen coordinates as other areas. On insertion and corner drags, the apps preserve the source's pixel aspect ratio; programmatic project edits may set either dimension independently. Missing or unreadable media is not drawn. A reader that does not know `image` preserves the annotation and registry as data and does not draw the annotation.

Fixtures cover everything here but the measuring of text, which each case gives as `textSize`, and the pixels of a redaction or an emoji.

### 6.11 The pointer

A recording whose `events.capture.cursorInVideo` is `false` has a screen video without the pointer, and Studio draws the pointer from the events instead. That lets the editor smooth its movement, draw it larger, and hide it while it rests. Every other recording, including every one made before this section existed, draws no pointer here, so it looks exactly as it did. Like the zoom focus, everything below is in source time and normalized screen-frame coordinates, and is a pure function of the project, the events and `t`, so a frame looks the same however it is reached: by playing, seeking, or exporting.

```
o = overlays.cursor with its defaults (section 3)
nothing is drawn unless events.capture.cursorInVideo is false, o.enabled is not false,
  and events.cursor has a sample

samples = events.cursor, null entries dropped, stable-sorted by t. x and y are NOT clamped
clicks  = events.clicks, null entries dropped, stable-sorted by t
current = the latest sample with sample.t <= t, or the first sample when t is before all of them
nothing is drawn when current.hidden is true, current.shape is missing,
  or no entry of events.cursorShapes has that id
h = 0.3 * clamp(o.smoothing, 0, 1)                  smoothing radius in seconds
```

**Smoothing.** The pointer is the step function of section 6.7 averaged under a triangle `h` seconds to each side of `t`. A jump therefore becomes a glide that starts `h` early, is halfway at the sample and lands `h` late, with no lag on average. With `h` 0 it is the step function itself.

```
F(u) = 0 for u <= -1,  (u + 1)^2 / 2 for -1 < u <= 0,  1 - (1 - u)^2 / 2 for 0 < u < 1,  1 for u >= 1
sample i lasts from from_i to until_i, as for the zoom focus (section 6.8):
  from_i  = samples[i].t,      or minus infinity for the first sample (F gives 0)
  until_i = samples[i + 1].t,  or plus infinity for the last sample (F gives 1)
S(t) = sum over i of samples[i].(x, y) * (F((until_i - t) / h) - F((from_i - t) / h))      when h > 0
S(t) = current.(x, y)                                                                     when h = 0
```

**Clicks pin the pointer.** So that click highlights stay under the pointer, the smoothed pointer is pulled onto each click while it happens:

```
P(t) = S(t)
when h > 0, for each click c at index j:
  r = min(h, (c.t - clicks[j - 1].t) / 2, (clicks[j + 1].t - c.t) / 2)    a missing neighbour does not limit r
  if r > 0 and |t - c.t| < r:
    P(t) = P(t) + ease(1 - |t - c.t| / r) * (c.(x, y) - S(c.t))           ease of section 6.8
```

At a click's own time the pointer is exactly on the click. The pulls of two clicks never overlap, so this holds for every click whose time differs from its neighbours'.

**Hiding while idle.** With `o.hideWhenIdle` true:

```
idle = clamp(o.idleDelay, 0.5, 10)
a pointer is active at each sample's t and each click's t
visible = the union over those times a of [a - h, a + h + idle]
d       = the distance from t to visible (0 inside it)
opacity = 1 - clamp(d / 0.25, 0, 1)
```

So a resting pointer fades out over 0.25 s once it has been still for `idle`, and fades back in over the 0.25 s before its glide to the next position starts. Otherwise `opacity` is 1. Nothing is drawn while it is 0.

**Click bounce.** When `o.clickBounce` is true the pointer's size changes around the hotspot on each click, by `a = clamp(o.clickBounceAmount, 0.1, 0.8)` (0.35 when missing) in the way `o.clickBounceStyle` says. This uses source time even when speed changes. Double clicks overlap without multiplying the effect. `overlays.clicks.enabled` only controls the click highlights.

All three click-bounce properties are optional in every schema version. Missing or `null` values use their defaults; their presence does not upgrade a project.

```
for each click with d = t - click.t:
pop, press   active when 0 <= d < 0.3
               pulse = d / 0.1 if d < 0.1, otherwise (0.3 - d) / 0.2
               v     = ease(max(pulses over the active clicks))
               pop:   bounce = 1 + a * v          (a of 0.35 is the bounce of every earlier version)
               press: bounce = 1 - a * v
spring       active when 0 <= d < 0.6
               m(d)  = ease(d / 0.08) if d < 0.08, otherwise exp(-7 * (d - 0.08)) * cos(2*pi * 2.5 * (d - 0.08))
               take the active click whose |m| is the largest
               bounce = 1 + a * m                 it overshoots, dips a little under 1, and settles
bounce = 1 when o.clickBounce is false or no click is active
```

**Drawing.** With `shape` the entry of `cursorShapes` named by `current.shape`, and `k` the canvas pixels per point of the click highlights (section 6.7), the pointer is drawn as large on the screen as it was when recorded. `shape.width` and `shape.height` are the points the system drew it at, so `k` alone gives that size and no further enlargement is added for large desktops.

```
s      = k * clamp(o.size, 0.25, 10) * bounce
center = screenRect origin + ((P(t) - source origin) / source size) * screenRect size
rect   = Rect(center.x - shape.hotX * s, center.y - shape.hotY * s, shape.width * s, shape.height * s)
```

Size 10 (1000%) is the largest. A pointer that large may reach past the screen card; it is clipped to the card like any other, and its hotspot stays on `center`.
The image is drawn into `rect` with a high-quality filter at `opacity`, after the click effects, clipped to the screen card, and belongs to the screen layer for the opacity rule of section 6.7. A zoom enlarges it with the picture, as it would a pointer in the video. A frame without a screen layer draws no pointer. A zoom that follows the pointer (section 6.8) and zoom suggestions (section 8) keep using the recorded samples, not `P(t)`.

The fixtures in `cursor/` give `x`, `y` (`P(t)`), `shape`, `opacity` and `rect` for each case, or `null` when nothing is drawn.

## 7. Time map

The time map converts between source time and output time. It covers the trim, the cuts, and speed.

```
D     = sources.screen.duration
start = clamp(edits.trimStart, 0, D)
end   = clamp(edits.trimEnd if not null else D, start, D)

cuts: clamp each to [start, end], drop those with end <= start,
      sort by start, merge any that overlap or touch
kept: [start, end] minus the cuts, as ordered segments [s_i, e_i) with e_i > s_i

speed: drop an entry whose rate is not a finite number above 0
       rate = clamp(rate, 0.25, 8)
       drop it when end <= start, or when rate is 1
       sort by start, then by end; entries equal in both keep the order of the file
       then in that order: an entry that starts before the end of the last entry kept
       starts at that end instead, and is dropped when that leaves end <= start

pieces: each kept segment, divided at every start and end of a speed entry that lies
        strictly inside it. A part has the rate of the speed entry that contains its
        start, or 1. Neighbouring parts of one segment with the same rate are one piece.
        The pieces in order are [a_k, b_k) with rate r_k and b_k > a_k.

d_k   = (b_k - a_k) / r_k                         the output time piece k takes
c_k   = d_0 + d_1 + ... + d_(k-1), added in that order
outputDuration = c_last + d_last, and 0 with no pieces

sourceToOutput(t):
  t <  a_0                 0
  a_k <= t < b_k           c_k + (t - a_k) / r_k
  b_k <= t < a_(k+1)       c_(k+1)                (inside a cut: the next kept frame)
  t >= b_last              outputDuration
  no pieces                0

outputToSource(u):   u is clamped to [0, outputDuration]
  c_k <= u < c_k + d_k     a_k + (u - c_k) * r_k
  u == outputDuration      b_last
  no pieces                start
```

Without speed entries the pieces are the kept segments, each with rate 1.

Speed entries are not clamped to the trim. Which of two overlapping entries counts is decided by where they are in the recording, so the rate at a source time is the same wherever the trim and the cuts are. An entry counts only where video is kept.

Everything else stays in source time. A zoom, a move between scenes, and a click effect inside a faster piece therefore pass faster in the video, as the picture does.

Editors retain a stored range at rate 1 so the Speed slider can pass through normal speed without losing its selection, and the range remains editable after reopening. Such a range has no effect on the time map above.

**Sound.** The video has the recording's sound only in pieces with rate 1. For the output time of a piece with another rate it is silent.

Where the video has sound, the sound tracks of the screen file are added together, each at its gain. A track's gain is two numbers multiplied: the gain of what the track holds, and `audio.volume`. Each is clamped to 0 to 1 before they are multiplied.

`sources.screen.audioTracks` says what each track holds. A `system` track has the gain `audio.systemVolume` and a `microphone` track the gain `audio.microphoneVolume`. Every other track has the gain 1: a `mixed` track, a track named by any other word, and every track when the list is missing or does not have one entry for each sound track in the file.

`audio.volume` is the volume of the whole video: it is in the gain of every track, a `mixed` one too. That is the same as adding the tracks together at the gains of what they hold and multiplying the sum by `audio.volume`. No gain is above 1, so the video is never louder than the recording, and a reader needs no limiter for it.

With `audio.muted` a single recording has no sound at all, whatever the three volumes are. On a timeline, these fields control each video's original sound, not its neighbors or narration (§18). A rendered video with sound has one mixed track: players that use only the first track would otherwise omit part of the mix.

Both editors have one **Volume** slider for `audio.volume`, from 0% to 100%, under Mute, and it is switched off while Mute is on. The macOS editor also has **System audio** and **Microphone**, for `audio.systemVolume` and `audio.microphoneVolume`, when the recording has those tracks apart. A reader from before `audio.volume` keeps it as a property it does not recognize (section 2) and plays and exports the sound as recorded.

The macOS recorder writes the computer's sound and the microphone as two tracks and lists them, the computer's first. The Windows recorder mixes them into one track while recording and lists nothing, so there `audio.systemVolume` and `audio.microphoneVolume` change nothing and `audio.volume` is the only volume there is. When a recording from a Mac is used on a v2 timeline, Windows preview and export mix its sound tracks at their labeled gains before applying clip volume and the incoming or outgoing dissolve. Do not rely on separate-track gains in the Windows v1 playback or export path.

## 8. Zoom suggestions

Suggestions are zooms worked out from the clicks of a recording. They are a pure function of the project and its events, and they are only ever a proposal: the editor adds them as zooms with `origin` `auto`, and the user keeps, changes, or deletes them.

```
scale = 2    lead = 0.6    hold = 1.5    join = 4    inset = 0.15    shortest = 0.3

base   = the valid screen crop, or Rect(0, 0, 1, 1)
D      = sources.screen.duration
clicks = events.clicks sorted by t (stable), keeping those with 0 <= t <= D
         whose point is inside base, edges included

groups = []
for each click c:
    g = the last group, if there is one
    if g exists and c.t - g.last <= join:
        w     = the window a point zoom of this scale at g.focus holds (section 6.8)
        inner = Rect(w.x + inset * w.width, w.y + inset * w.height,
                     (1 - 2 * inset) * w.width, (1 - 2 * inset) * w.height)
        if c is inside inner, edges included:
            g.last = c.t                                      the same place: stay
        else:
            g.end = max(c.t - lead, (g.last + c.t) / 2)       another place, soon after: move there
            add the group { start: g.end, focus: (c.x, c.y), last: c.t }
    else:
        add the group { start: max(0, c.t - lead), focus: (c.x, c.y), last: c.t }

a group that was not given an end:   end = min(D, last + hold)
```

Each group with `end - start >= shortest` becomes one suggestion, in order:

```json
{ "start": 2.4, "end": 4.5, "scale": 2, "focus": { "mode": "point", "x": 0.2, "y": 0.3 }, "easeIn": 0.5, "easeOut": 0.5, "origin": "auto" }
```

A group that follows another within `join` starts exactly where that one ends, so the two zooms are chained and the picture moves from one place to the next. Groups further apart never touch, because `join` is longer than `lead + hold`.

**Manual zooms win.** Take the project's zooms whose `origin` is not `auto` and normalize them by themselves (section 6.8). A suggestion that overlaps one of them (`suggestion.start < manual.end` and `manual.start < suggestion.end`) is dropped.

**Applying suggestions** replaces the project's `auto` zooms with the new list and leaves every other zoom as it is stored. A zoom stops being `auto` the first time the user changes it.

A recording without clicks gets no suggestions.

## 9. Defaults for a new project

Both recorders finish a native Studio capture as a **v4 timeline without finished captions**. Register the owned screen, optional camera and successfully saved events once as `nativeRecording` (`source-{projectId}`). The sole clip (`clip-{projectId}`) spans `[0, screen.duration)` with the recording's initial trim, scenes and other editable layers. The root keeps the same source metadata and initial defaults. This is the single-source mapping in section 16, not a second copy of the media. Events still use their own v1 format.

Opening or saving an older project does not change its version. Edits that need a newer version upgrade it as part of that undoable edit: narration and silences (§18), finished captions (§19) and image annotations (§6.10). New plans start in v4, like new recordings; a plan saved in v2 by an earlier version stays v2 until an edit needs more. Opening a flat video or continuing from the trimmer still creates a v1 draft. Recording another take creates a separate v4 draft, but importing its layers follows the destination's normal timeline rules, not the draft's version, except that image annotations it brings upgrade the destination to v4.

**Marked moments.** During interactive Studio recording, **Mark moment** (M in the recording controls) notes the screen clock after the first written frame, excluding pauses. Ignore attempts before that frame or while paused. Store the marks in `sources.screen.moments` with the source, including the registry copy in `mediaSources[].sources.screen.moments`. Omit the key for an unmarked recording. Sort nonnegative times, clamp late marks to `max(0, duration - 1/frameRate)` and coalesce marks within 0.01 s of the last retained mark. Marks are not `events.markers`, annotations or chapters and never appear in exported media. Marking is interactive only: neither app offers **Mark moment** for a recording an agent started. Agents can read the marks from the manifest that `studio.project.get` returns, but `studio.project.edit` cannot add, move or clear them because it never changes `sources`.

An ordinary video recording's marks are not saved with the video; they reach Studio only through the trimmer's **Continue in Studio** (§10). Its draft's source is the full take, so the marks keep their recording times and go through the same normalization into the v1 draft's `sources.screen.moments`, without a version upgrade. The trimmer's selection only becomes the draft's trim, so it hides marks outside it without dropping them. Omit the key when the take has no marks. **Open in Studio**, Library and recent-capture actions, timeline imports of a video file and **Open existing project unchanged** carry no marks.

The editor uses the registry entry for each clip on the active timeline. Show only marks in its kept half-open source intervals; trimming or cutting hides a mark without erasing it. A mark at a split goes with the second clip. Position the selected clip's flags in source time. For navigation, add each clip's project start to its source-to-output time, accounting for cuts, speed and joins, then sort by project time. Keep the owning clip selected even in an overlap. A v1 single recording uses its own `sources.screen.moments` the same way, as one clip starting at project time 0. Converting it to a timeline copies the marks into its registry entry. Importing a marked take retains this optional source metadata without forcing an older timeline to upgrade: readers that do not recognize it can preserve it without affecting playback. **Clear all marks** in the marks menu removes `moments` from the top-level source and from every `mediaSources` entry as one undoable edit, whether or not a trim or cut currently hides the mark, and Undo restores them. In a v1 project it removes the top-level `moments` and keeps the version.

When importing a take or a linked recording, keep the actual manifest for revision checks. In addition to v1, a v4 project can supply a single recording's layers only if it has one owned native source and one clip spanning that entire source, no plan, no narration sources or clips, no original-audio silences and no finished track (even an inactive one). Resolve the clip's overrides and defaults, preserving its editable trim, cuts and speed. Never save that source-only view over the original project.

- Canvas `auto`, padding 0.06, background gradient `ocean` (`#2687E8` to `#2EE0BF`).
- Screen `cornerRadius` 0.02, `shadow` 0.5. Camera `circle`, mirrored, `shadow` 0.35.
- One scene at 0: `bubble` at the corner the recording used, size 0.24, when there is a camera; otherwise `screen`.
- `trimStart = max(0, camera.startOffset)` with a camera, otherwise 0. If the camera started at or after the end of a short screen recording, keep the screen untrimmed rather than creating an unplayable clip.
- Click overlay values and branding come from the app's settings at the moment the project is created. `overlays.clicks.enabled` is the **Click highlights** toggle in Studio recording setup, remembered as the Studio setting `studioShowClickHighlights`; until it is first chosen, it follows the video click-visuals setting (`showMouseClickVisualsInVideo`). The toggle only decides whether the project starts with click highlights on: a Studio recording never draws rings into its video, and Studio draws them from the events instead (§6.7).
- When the user has made a Studio style the default (`studioDefaultStyleId`), it replaces the first two bullets and the click overlay values, and its pointer look, caption look and `canvas.markDefaults` are applied too, all eight sections (background, frame, screen, camera, marks, clicks, pointer, captions) of [studio-style-format.md](studio-style-format.md). The click overlay's `enabled` still comes from the settings, and the pointer section never sets `overlays.cursor.enabled`. A style never carries a crop, because a crop belongs to one recording. With no default, or one that no longer exists, the built-in values above apply.

The classic look, matching a recording made without Studio, is background `none`, padding 0, screen `cornerRadius` 0, and screen `shadow` 0.

### 9.1 Scenes from the recording

With a camera, what was changed while recording becomes scenes, so that a new project shows what the recording showed. Without a camera there is the one `screen` scene.

The changes are the entries of `events.cameraCorners`, each of which moves the bubble to a corner, and of `events.markers`, each of which changes the layout. No version of Tiny Clips writes `markers`: choosing a layout while recording was taken out of the plan. A reader applies them all the same, so a file that has them is read as this section says. They are taken in the order of their `t`. At the same `t` a corner comes before a marker, and two of the same kind keep the order of their list. An entry whose `t` is not a number is left out.

Starting with the one scene at 0, each change is made to a copy of the last scene. A corner other than the one the bubble is in sets `bubble.anchor` and sets both bubble offsets to 0, because the offsets are from the corner the bubble was in. A marker sets `layout`. Then the first of these that applies decides what happens:

1. The copy has the same layout as the last scene and its bubble in the same place (anchor and offsets): nothing happens.
2. The change is a corner and the layout of the last scene is not `bubble`, so no bubble is showing: the last scene becomes the copy, keeping its own start and transition. The corner then counts from when a bubble shows again.
3. `t` is less than 0.3 s after the start of the last scene: the last scene becomes the copy, keeping its own start and transition. If it then has the same layout as the scene before it and its bubble in the same place, it is removed.
4. `t` is later than 0.3 s before the end of the recording: nothing happens, because the scene would not last 0.3 s.
5. The copy becomes a new scene that starts at `t` and is entered by moving: its `transition` is `morph` with `duration` 0.35.

0.3 s is the shortest scene the editor makes, and a `morph` of 0.35 s is how the editor enters a scene it has split off. The scenes can be changed or deleted in the editor like any others.

## 10. Flat projects

An ordinary video opens as a flat project: one picture layer, with `camera` and `events` null. Camera layouts are unavailable, so every scene resolves as `screen`. Dimensions describe the upright picture; preview and export apply the source's rotation metadata before layout and cropping.

**Open in Studio** checks export links first, then reuses the matching import. A new import on Windows or direct-distribution macOS normally references the video (`sources.screen.external` is true and `file` is its absolute path). Keep that file in place. The Mac App Store build keeps an owned copy and a local source identity record for matching. Saving a portable project copies the video into the folder.

**Continue in Studio** is an interactive trimmer action. It creates a v1 draft with `sources.mediaKind` set to `flatVideo`, the full source duration, the exact source interval `[edits.trimStart, edits.trimEnd)`, `audio.muted` set from **Remove audio** and the moments marked while recording in `sources.screen.moments` (§9). No movie is rendered. The paused source position is used once, not written to the project: before In use In, and at or after Out use the last kept frame.

- Windows preview speed stays local. macOS can write one `edits.speed` range over the selection. With recorded or unknown sound and no explicit mute, the default is 1x with sound; the other choice keeps the selected rate and silences the source only while that rate applies (§7). A rate that makes the selection too short is not offered.
- A saved video with no match follows the normal import ownership rules. For an existing import or linked export, the user can open the project unchanged and leave the trimmer open, cancel, or make a separate draft. That draft owns a copy of the full video, not the original project's layers, edits or links. A confirmed unsaved macOS take also becomes an owned copy, including excluded footage and audio. Neither case records an import receipt, temporary path, export link or saved-folder destination.
- The store rechecks the source and match before committing. The trimmer closes only after the draft is saved and the preview seeks successfully. If preview fails, the same selection can retry the committed draft.

**Keep as Draft** keeps edits in the app-managed project store (`Application Support/TinyClips/Projects/<id>/project.json` on macOS, under the app's local-data directory on Windows). Settings → Studio → Drafts lists projects without exports and projects whose exports are all missing, including flat projects. The recent-captures menu omits drafts that reference an external video to avoid duplicating the original. Agents can discover committed drafts through `studio.projects.list` and read their edits with `studio.project.get`; they cannot transfer a live trimmer selection.

## 11. Export links

Each export adds `{ path, exportedAt, bytes }` to `exports`, where `bytes` is the size of the video file at that moment and is left out when it cannot be read. The project store indexes the paths, compared case-insensitively, so the Clips Library can find the project for a video. That link goes by the path alone. **Export Audio** (and `studio.export.audio`) writes a sound-only M4A, WAV or, on Windows, MP3 file that is not an export in this sense: like a step export (section 17.7), it adds no entry and leaves a draft a draft.

- Exporting to a path the project already lists replaces that entry instead of adding a second one.
- A path belongs to one project. Recording an export removes the same path from every other project, because the file there has been overwritten.
- Renaming or moving an exported video in Tiny Clips updates the `path` of its entry and leaves the rest of it. Tiny Clips does that whether Studio is switched on or off. Deleting the video leaves the entry where it is, whether it was deleted in Tiny Clips or outside it: a video that comes back, from the Recycle Bin or with the drive it is on, is linked again. What a missing video means for its project is in section 12.
- The same move operation updates matching flat projects' external source paths, including videos with no export link, preserving the project's identity and edits.

## 12. Cleanup

- A project is **eligible** for automatic cleanup when at least one of its exported videos is still where it was saved, `keepSources` is false, it is not a flat project, and its `lastOpenedAt` is not `1970-01-01T00:00:00Z`. That is what a missing `lastOpenedAt` reads as (section 2): it says nothing about when the project was opened, and would make it the oldest there is. Opening the project writes the time.
- An exported video is **still where it was saved** when a file, and not a folder, is at the `path` of its entry and, where the entry has `bytes` of 1 or more, the file is that many bytes long. A file of another size, larger or smaller, is another video that has taken the name, or the same one changed since. Either way it is not what the project exported, and counting it would let cleanup delete a project that holds the only copy of its recording. An entry without `bytes`, or with `bytes` of 0 or less, goes by the path alone.
- A project that is open in Studio, or still being recorded, is never deleted. The app passes those ids to every cleanup.
- **Age rule**: an eligible project is deleted when `lastOpenedAt` is more than 30 days old. The number of days is a setting; 0 disables the rule.
- **Size rule**: applied after the age rule. When the eligible projects that remain total more than 10 GB (10 × 1024³ bytes), they are deleted in ascending `lastOpenedAt` order, ties broken by id, until their total is at or under the cap or only the last in that order is left. That one, the project opened most recently, is never deleted by this rule: it is what was just worked on, and where it is over the cap by itself the rule would otherwise delete it the moment its editor closed. Only eligible projects are counted. A draft, a pinned project and a flat project are never removed, so counting them would only use the room up: with more drafts than the cap allows, every exported project would lose its sources the moment it was exported. An eligible project that is open counts and is not the one that goes. The cap is a setting; 0 disables the rule.
- A draft (no exports) is never deleted automatically. Neither is a project whose exported videos are all gone: it holds the only copy of the recording, as a draft does, and is listed with the drafts. A video on a drive that is not connected, or in a folder the app may not read, counts as gone for as long as that lasts.
- A flat project is never automatically deleted, including when its external video is unavailable. A disconnected drive or temporary access failure must not delete saved edits. Restore the video at its saved path to reopen it; projects can be deleted explicitly.
- A folder with no `project.json` is a recording that never finished. It is deleted once it is more than 24 hours old, unless both cleanup limits are 0.
- A folder whose `project.json` cannot be read (for example, it was written by a newer version) is left alone. It is listed with the drafts, where its screen recording can be saved as an ordinary video and the folder deleted.
- Cleanup deletes the whole project folder. The exported video is untouched, and opening it in Studio later creates a flat project.
- A folder that cannot be deleted because a file is in use is skipped and tried again next time. One failure does not stop the rest.
- Cleanup runs shortly after app launch, each time an editor window closes, and when asked for in Settings. When both cleanup limits are 0, no project or unfinished recording folder is deleted automatically.
- **Settings → Studio** shows total storage for all listed projects, including unreadable ones. When a storage limit is set, it also shows the eligible bytes that count toward that limit and the remaining, excluded bytes. The limit guides cleanup, not whether a project can be saved.

## 13. Fixtures

`shared/studio/fixtures/` holds JSON files loaded by both test suites.

Layout fixtures, in `layout/`:

```json
{
  "description": "what this case covers",
  "project": { },
  "naturalCanvas": { "width": 1920, "height": 1080 },
  "cases": [
    { "time": 0, "canvas": { "width": 1920, "height": 1080 }, "expected": { } }
  ]
}
```

`project` is a complete `project.json`, `naturalCanvas` is the expected result of section 5, and each `expected` is a resolved frame from section 6.6. The `zoom-*.json` files cover section 6.8 and the `scene-morph-*.json` files section 6.9. A fixture may also have an `events` member holding an `events.json`; the layout is then resolved with those events. Without the member there are no events.

Zoom suggestion fixtures, in `autozoom/`:

```json
{
  "description": "what this case covers",
  "project": { },
  "events": { },
  "expected": { "zooms": [ ] }
}
```

`expected.zooms` is the list of suggestions from section 8 for that project and those events, after the ones that overlap a manual zoom have been dropped. It does not include the project's other zooms.

Annotation fixtures, in `annotations/`, cover section 6.10:

```json
{
  "description": "what this case covers",
  "project": { },
  "cases": [
    {
      "time": 1,
      "canvas": { "width": 1920, "height": 1080 },
      "textSize": { "width": 300, "height": 40 },
      "expected": [
        { "index": 0, "kind": "arrow", "opacity": 1, "fill": "#FF453A", "textColor": "#FFFFFF",
          "anchor": { "x": 0, "y": 0 }, "stroke": 0, "tail": { "x": 0, "y": 0 }, "headBase": { "x": 0, "y": 0 }, "halfWidth": 0, "hasShaft": true },
        { "index": 1, "kind": "callout", "opacity": 1, "fill": "#1C1C1E", "textColor": "#FFFFFF",
          "anchor": { "x": 0, "y": 0 }, "font": 0, "maxTextWidth": 0, "radius": 0,
          "box": { }, "textRect": { }, "pointer": [ { "x": 0, "y": 0 }, { "x": 0, "y": 0 } ] }
      ]
    }
  ]
}
```

`expected` lists what is drawn at that time, bottom first. `index` is the annotation's place in the list after `null` elements are dropped. `pointer` is the two base points, or null. `textSize` stands in for measuring the text. A callout of the `oval` or `thought` `calloutShape` in `callout-shapes.json` has `calloutShape` (omitted for `rectangle`), no `pointer`, and, when its tail is drawn, `tailBase` (an oval's two points on the ellipse) or `dots` (a thought bubble's circles, each with `x`, `y` and `r`); `box` is the body and `textRect` the centered text of the section above.

A `line` entry has the arrow's `stroke`, `tail`, `headBase` (the anchor), `halfWidth` (0) and `hasShaft` (true), and also `fillOpacity` and `rotation` (normalized degrees) and `turnedTail`, the tail after `rotation` about the anchor, clockwise on the canvas (y down). A `pointer` entry has `pointerStyle`, `side`, `stroke` (the outline's width), `shadow`, `fillOpacity`, `rotation`, `bounds` (the box that holds the unturned outline), `corners` (the outline's corners on the canvas, unturned, in order) and `turnedCorners` (after `rotation` about the anchor). `fill` and `textColor` are a pointer's fill and outline. Entries whose kind a reader does not know (`pointer-3d` in `pointer.json`) are left out of `expected`, like every kind that is not drawn.

Time map fixtures, in `timemap/`:

```json
{
  "description": "what this case covers",
  "sourceDuration": 20,
  "edits": { "trimStart": 2, "trimEnd": 18, "cuts": [ { "start": 5, "end": 7 } ] },
  "expected": {
    "outputDuration": 14,
    "segments": [ { "start": 2, "end": 5 }, { "start": 7, "end": 18 } ],
    "pieces": [ { "start": 2, "end": 5, "rate": 1 }, { "start": 7, "end": 18, "rate": 1 } ],
    "sourceToOutput": [ { "source": 6, "output": 3 } ],
    "outputToSource": [ { "output": 3, "source": 7 } ]
  }
}
```

`segments` are the kept segments of section 7 and `pieces` its pieces. The `speed-*.json` files cover speed.

Canvas fixtures, in `canvas/`:

```json
{
  "description": "what this case covers",
  "cases": [
    { "natural": { "width": 3440, "height": 1440 }, "limit": 1920, "expected": { "width": 1920, "height": 804 } }
  ]
}
```

Each case is the export size of section 5 for a natural canvas size and a long-side limit.

Pointer fixtures, in `cursor/`, cover section 6.11:

```json
{
  "description": "what this case covers",
  "project": { },
  "events": { },
  "cases": [
    { "time": 1, "canvas": { "width": 1920, "height": 1080 },
      "expected": { "x": 0.4, "y": 0.3, "shape": "1", "opacity": 1, "rect": { "x": 764, "y": 320, "width": 17, "height": 23 } } }
  ]
}
```

`expected` is `null` when no pointer is drawn. `click-bounce-*.json` cover the bounce of section 6.11 (press, spring, the amount and its limits, an unknown style) in the same format: the pointer's `rect` carries the scale.

Click effect fixtures, in `clicks/`, cover section 6.7:

- `effects.json`: the primitives each style draws, in canvas pixels and in draw order, for given inputs: `style`, `clickTime` (seconds; confetti's seed), `center`, `diameter` (D), `strokeWidth` (S), `opacity` (A) and `progress` (p). Compare numbers with the stated `tolerance`.
- `confetti-random.json`: `hashes` (lowbias32), `random` (rnd for seeds 0, 1234 and 4294967295), `seedOfTime` and `hues` (the click color with its hue turned).
- `in-a-frame-<style>.json`: a `project` and `events` with clicks, and for each case a `time` and `canvas` size the `primitives` the clicks draw then, so the scale `k`, the center and the visible-source rule are covered too.

Recording fixtures, in `recording/`:

```json
{
  "description": "what this case covers",
  "duration": 20,
  "first": { },
  "cameraCorners": [ { "t": 0, "corner": "bottomRight" }, { "t": 5, "corner": "topLeft" } ],
  "markers": [ { "t": 9, "layout": "camera" } ],
  "expected": [ { }, { }, { } ]
}
```

`first` is the scene a new project starts with, `duration` the length of the recording, and `expected` the scenes of section 9.1 for those corners and markers. Every scene is written out in full.

Tests compare every number with an absolute tolerance of 1e-6. Strings, booleans, and whether `screen` or `camera` is null are compared exactly.

Fixtures only sit on a decision boundary (a rounding midpoint, or either side of a comparison) when the inputs make the outcome exact in double arithmetic. That keeps them independent of the order in which an implementation multiplies and divides.

Project files, in `folder/`: the `.tinyclips` file of a project saved as a folder (section 14), as an app really wrote it, byte for byte. These are not generated and have no expected values: a test puts a few bytes under the names the file gives, opens the folder, and holds what was read against the file. `saved-on-macos-1.9.0.tinyclips` is from a folder the macOS app saved on 7 October 2026. Only the Windows tests load it so far.

Caption fixtures, in `captions/`: a source duration, edits, `captions`, the `expected` captions of section 15.2, `at` queries with the index of the caption showing at an output time (`null` for none), and the `srt` and `vtt` text of section 15.3. In `captionfiles/`: the `text` of a file, the `expected` cues, and how many blocks are `skipped`. Text there is compared exactly.

## 14. A project saved as a folder

A project lives in the projects root (section 1), which no one is meant to look into. To keep a project elsewhere, or take it to another computer, the editor saves a copy of it as a folder:

```
<any folder>/My Demo/
  My Demo.tinyclips   the project's metadata: required
  screen.mp4          required
  camera.mp4          when the project has a camera
  events.json         when the project has one
  poster.jpg          when the project has one
  <background.image>  when the project has one
  <overlaySources[].file>  each image or video annotation file in the registry
```

- **The `.tinyclips` file is `project.json` under another name**: the same JSON, every rule of sections 2 and 3, unknown properties included. It is named after its folder. It is the one file of the folder that says what the others are, and it is what the system opens the app with.
- **It has no `exports`.** The list is written empty. A path of an exported video belongs to the computer it was written on and has its user's name in it.
- **The recordings keep the names the project gives them** (`sources.screen.file`, `sources.camera.file`, `sources.events`), beside the `.tinyclips` file, in no subfolder.
- A referenced video must be copied into the folder. Timeline copies include the media registries, source captions, stashed takes and any applied finished captions, **not** review drafts, temporary mixes or speech models. Neither silences nor corrected captions redact the original files or transcripts.

**A saved project** is a folder with exactly one `.tinyclips` file in it. An entry whose name starts with a dot is not counted: a Mac writes `._My Demo.tinyclips` beside the file on a volume that is not its own, such as the stick a project is carried to a PC on.

**Save and Save As.** The folder is a snapshot as of the moment it is saved. The project stays in the projects root and is edited there; internal autosave never writes to the external folder. First Save asks where to put the folder. Subsequent explicit Save updates that same saved project without asking again. Save As asks for a new name/location and makes the successful result the destination for future Save commands.

The association is stored locally as `saved-project.json` inside the internal project folder, keyed implicitly by the internal project id. It records the exact external `.tinyclips` filename and, on sandboxed macOS, a security-scoped folder bookmark. This filename is reserved without regard to case: an asset with any case variant prevents reading or writing the local association. It survives restarting the app, is removed with the internal project, and is never included in a portable snapshot. No portable schema change is required.

**Updating a linked saved project.** Save stages project files and commits metadata last, with rollback on failure. Only validated project-owned files may be updated: exported videos, unrelated files, and unrelated subfolders are preserved. Only names owned by the previous saved project can be backed up and replaced; late collisions at new asset names fail without replacing the unrelated entry. Links are not followed for writes. A missing or inaccessible target is reported; Save As can select another destination.

**Save As replacement.** Saving to a different existing folder replaces it, with everything in it, only after confirmation and only when all of this holds:

- The folder is a saved project, and its `.tinyclips` file reads as a project (section 2).
- Every other entry in it is a file, not a folder and not a link, and is either something a save writes or something a system leaves in a folder by itself:
  - what a save writes: the names that `.tinyclips` file gives (`sources.screen.file`, `sources.camera.file`, `sources.events` or `events.json` when it names none, `background.image`, every `overlaySources[].file`) and `poster.jpg`;
  - what a system leaves: `.DS_Store`, `Thumbs.db`, `desktop.ini`, and any name that starts with `._`.
- Names are compared without regard to case.

Anything else is left exactly as it is and the Save As replacement is refused. Windows names the entry that does not belong; macOS asks the user to choose another name. So a project file copied into a folder of other things does not make that folder replaceable. Both platforms enforce this rule.

**Opening.** Opening a `.tinyclips` file, or a saved project's folder, makes a new project in the projects root and opens that:

- The file is read as a project by the rules of section 2. One that is invalid, or has a `schemaVersion` above the reader's, is refused, and so is a flat project.
- The screen file must be beside it, and the camera file when `sources.camera` is not null. Without them the file is refused: a `.tinyclips` file by itself is not a project.
- A file name is followed only when it is a plain name (section 1). A screen, camera, or events name with a path separator makes the project invalid, as in section 1; a `background.image` with one is treated as missing. So a `.tinyclips` file cannot make the app copy a file from outside its folder.
- The new project gets an id of its own. Opening the same file twice makes two projects.
- Its `exports` are empty whatever the file says, so it is a draft on this computer (section 12) and cleanup does not remove it until it has been exported here.
- Opening itself only reads the original folder. The new internal draft remembers its exact source `.tinyclips` file as its saved destination, so a later explicit Save updates that original; internal autosave does not.

**Video export destinations.** Every Studio export command, including Export from the close prompt, asks for an MP4 filename and folder. The default is the folder containing the linked `.tinyclips` file, or the configured video-save folder for an unsaved project. Cancelling the picker starts no render and keeps the editor open. An existing output requires native overwrite confirmation; staged rendering preserves the previous file on failure/cancellation. A late filename collision is reported rather than silently renaming or overwriting without consent. Project data and source recordings cannot be export targets. Export bookkeeping records the actual selected final path only after commit.

Overwrite approval captures native file identity and the filesystem's metadata-change version as well as size and modification time. Replacing a file or editing it in place cannot preserve approval merely by restoring its modification time. Windows resolves ancestor junctions/symbolic links for both selected and protected paths before checking source protection, and tracks the resolved output location through commit.

A `.tinyclips` file larger than 16 MB is refused unread; one a writer wrote is a few kilobytes.

**Between a Mac and a PC.** Section 2 lists what the two readers take differently, and none of it is something a writer writes. A folder saved on one is meant to open on the other. What has been tried, as of 7 October 2026:

- A folder the macOS app saved was opened by the Windows store, from its file and from its folder, and saved again as a folder: the only value that differs in the project file is the `id`. Since 8 October the Windows file has one property more, `audio.volume` at 1, which a Mac of 1.9.0 does not write; nothing the Mac wrote is dropped or changed. Its project file is the fixture `folder/saved-on-macos-1.9.0.tinyclips` (section 13). The same project was exported by the Windows exporter and held against the Mac's export; `windows/docs/studio-project-folders.md` has what agreed and what did not.
- The Windows app has the commands for both since the night of 7 October: built and unit tested, and the editor's part run in the real window by the window check. The app itself was not started, so no folder has been saved or opened by a person there, and the folder from the Mac has been opened by the store only. `windows/docs/studio-project-folders.md` has what was run and what was not.
- A folder saved on Windows has not been opened on a Mac.

## 15. Captions

### 15.1 What a project holds

**Selected recording** (the default) uses `captions.cues` in section 3. Their times are source time, so a trim, a cut, or a speed change never calls for a new transcription. What a video shows is worked out from the cues and the time map by section 15.2. A file and a drawn caption both come from there. **Finished video** uses the same resolver with a different clock and a separate track (§19).

A Studio style carries only the caption look (`size`, `position`, `appearance` of `overlays.captions`), never cues. `captions` and `overlays.captions` are undone and redone with the other edits, and go with a project saved as a folder. A reader from before captions keeps both as properties it does not recognize (section 2) and shows no captions.

### 15.2 From cues to captions

```
clean(text): lines end at \r\n, \r, or \n. Every line without the white space around
             it, leaving out blank lines, joined by \n.

words of a cue: drop a word whose start or end is not finite, whose end < start, or
                whose text is only white space. Sort by start, then by end; words equal
                in both keep the order of the file.

cues: drop a cue whose start or end is not finite, whose end <= start, or whose
      clean(text) is empty. Sort by start, then by end; cues equal in both keep the
      order of the file.

parts: for each cue, for each piece k of the time map (section 7) with r_k == 1, in order:
    s = max(cue.start, a_k)
    e = min(cue.end, b_k)
    text = clean(cue.text)
    next piece if e <= s
    if the cue has words:
        kept = its words with a_k <= (word.start + word.end) / 2 < b_k
        next piece if kept is empty
        if kept is not all of its words:
            text = the text of each kept word, without the white space around it,
                   joined by one space
            s = max(a_k, kept[first].start)
            e = min(b_k, kept[last].end)
    next piece if e - s < 0.1
    part: start = c_k + (s - a_k), end = c_k + (e - a_k), text

captions: sort the parts by start, then by end; parts equal in both keep the order above.
    In that order, when the caption before this part ends after this part starts:
        its end = this part's start
        drop it if it now lasts less than 0.1
    Add this part.
```

What follows from that:

- **A piece at another rate has no captions**, faster or slower, because it has no sound (section 7).
- **A cut takes the words said in it.** A word stays or goes by where its middle is, and each side of the cut covers only the words it keeps.
- **A cue without words cannot be divided**, so it is clipped, and each side of a cut shows all of its text. That is what an imported or edited cue is.
- **One caption shows at a time.** A caption ends where the next starts. At output time `u` the caption showing is the one with `start <= u < end`, or none.
- **Mute changes nothing.** A muted video still has its captions.

### 15.3 SRT and WebVTT

**Writing.** Both are UTF-8 with no byte order mark, lines end with `\n`, and the file ends with one. A time is rounded to whole milliseconds with `floor(seconds * 1000 + 0.5)`, and hours take at least two digits.

```
1                                  WEBVTT
00:00:01,000 --> 00:00:02,500
First line                         00:00:01.000 --> 00:00:02.500
Second line                        First line
                                   Second line
2
00:00:03,000 --> 00:00:04,000      00:00:03.000 --> 00:00:04.000
Third line                         Third line
```

An SRT with no captions is empty, and a WebVTT is only its first line. A WebVTT writes `&`, `<`, and `>` in its text as `&amp;`, `&lt;`, and `&gt;`. An SRT writes its text as it is.

**Reading.** A leading byte order mark is ignored, and lines end at `\r\n`, `\r`, or `\n`. Lines of only white space divide the text into blocks. It is a WebVTT when its first block's first line is `WEBVTT`, or starts with that and a space or a tab. Otherwise it is read as an SRT, which has no sign of its own.

- In a WebVTT the first block is the header, and a block whose first line is, or starts with and a space or a tab, `NOTE`, `STYLE`, or `REGION` is not a cue. Neither is counted as skipped.
- The timing is the first line of a block, or the second after a number or a name. It is `[hours:]minutes:seconds` with a `.` or a `,` before one to three digits of fraction, `-->`, and another time. A fraction of fewer than three digits is filled with zeros on the right, so `.5` is 500 ms. Anything after the second time, such as WebVTT cue settings, is ignored.
- The lines after the timing are the text. An SRT loses its tags (`b`, `i`, `u`, `s`, `font`, in any case) and its `{\...}` overrides. A WebVTT loses everything shaped like a tag (`<v Sam>`, `</c>`, `<00:00:03.500>`), and then `&lt;`, `&gt;`, `&nbsp;`, `&lrm;`, `&rlm;`, and last `&amp;` become what they stand for. An SRT has no way to write a literal tag, so `<now>` stays. The result is `clean`ed.
- A block with no timing, with an end at or before its start, or with no text left is skipped and counted, so the app can say so.

Times read this way are taken as source time. Each cue gets a new `id` and no `words`. The cues stay in the order of the file; section 15.2 sorts them when it uses them.

### 15.4 Drawing

With `overlays.captions.enabled`, a frame at output time `u` has the caption showing at `u` drawn over everything else, on the canvas: after the camera and the branding, not moved by a zoom or a scene, and not part of any layer that fades. These rules are not covered by fixtures, because they describe pixels. Both renderers follow them so an export looks alike on either platform, but each lays text out with its own system, so lines may wrap at different words.

`unit = canvas short side / 288`. All sizes below are in units, so captions look the same at 720p and 4K and stay in proportion on a portrait canvas.

| `size` | Text height |
|---|---|
| `small` | 14 |
| `medium` | 18 |
| `large` | 24 |

- **Font.** The platform's system sans-serif, regular weight unless the appearance below says bold.
- **Lines.** The text is centered on the canvas. It keeps its own lines, and a line wider than 90 percent of the canvas wraps between words.
- **Position.** With `bottom`, the bottom of the last line is 12 above the bottom of the canvas. With `top`, the top of the first line is 12 below the top of the canvas. Text too tall for the canvas keeps its first line on it.
- **Paints.** An outline reaches that far outside the letters, under them. A shadow is the letters and their outline in the shadow's color, moved by that much. One panel lies behind all the lines. A paint that is not solid is laid on as one sheet, so it does not darken where letters overlap.

| `appearance` | Text | Outline | Shadow | Panel |
|---|---|---|---|---|
| `classicOutline` | `#FFFFFF` | `#000000`, 1.2 wide | none | none |
| `contrastPanel` | `#FFFFFF` | none | none | `#000000` at 60 percent behind the lines, reaching 4 past them |
| `boldImpact` | `#FFD700`, bold | `#000000`, 2.4 wide | `#000000`, 1.2 down and right | none |
| `cleanShadow` | `#F5F5F5` | `#000000` at 50 percent, 0.6 wide | `#000000` at 50 percent, 1.5 down and right | none |

### 15.5 Importing and editing

**Importing** replaces `captions.cues` with the cues of a file, in the order of section 15.2, and sets `captions.language` to null, as one undoable edit. Other properties of `captions` stay. A file has one of two timings, which the person importing it chooses:

- **Timed to the recording:** its times are source time, as section 15.3 reads them. This is the default.
- **Timed to the edited video:** its times are output time, such as a file made from an exported video or by section 15.3 itself. Each time `u` becomes `outputToSource(u)` (section 7). A cue whose end is then at or before its start is dropped and counted as skipped. What falls in a piece at another rate maps there, and section 15.2 then shows none of it.

Reading back what section 15.3 wrote, timed to the edited video, gives the same captions to within the rounding of a millisecond.

**Editing a cue's text** stores `clean(text)`. When that equals `clean` of what it held, nothing changes. Otherwise its `words` are emptied, because they no longer match. An edit that leaves no text keeps the cue, which then shows nothing and which a check reports as empty.

An editor may also offer these, each as one undoable edit that keeps the cues in the order of section 15.2. They are optional: a reader only sees the cues they leave.

- **Moving a start or an end** keeps the cue at least 0.1 seconds long, its start at or after 0, and its end at or before the recording's end. Its `words` are emptied when one of them no longer falls inside it.
- **Splitting a cue at a time** needs each part to be at least 0.1 seconds long. When the cue's `words` spell its text, the text is split before the first word whose middle is at or after the time; otherwise it is split between the words that leave the share of the text before the time closest to the share of the cue's time. The first part keeps the cue's `id`, the second gets a new one, and each keeps the `words` that fall inside it.
- **Merging a cue with the next one in time** makes one cue from the start of the earlier to the end of the later, with the `id` of the first and their texts joined by a space. It keeps both cues' `words` only when each cue's `words` spell its text.

### 15.6 Checks and safe fixes

Checks look at cues in the order of section 15.2, in source time, against a recording of length `D`. A finding names a cue by its place in that order, from 0. They are limits for reading, not rules of the format: a project with findings is valid.

```
shortest = 0.7 seconds      longest line = 42 characters
most lines = 2              fastest = 20 characters a second
most moved = 0.5 seconds

A character is a Unicode code point. count(text) leaves out white space.

tidy(text): lines end at \r\n, \r, or \n. In every line each run of white space becomes
            one space and the white space around it goes. Blank lines go. Joined by \n.

wanted(cue, text): the seconds the cue should last. Its length, or 1 when that is under
                   shortest, or count(text) / fastest when that is more than either.

balance(words, n): n groups of neighbouring words.
    n <= 1: all of them in one group. As many words as n or fewer: each in its own group.
    Otherwise for each group g from 1 to n - 1, from the first word not yet in a group:
        target = length of the remaining words joined by spaces / (n - g + 1)
        for each candidate end, leaving at least n - g words for the groups after it:
            score = |length of the group's words joined by spaces - target| - bonus
            bonus = 6 when its last word ends in . ! ?, 3 when in , ; :, otherwise 0
        take the lowest score, the earliest of equals.
    The last group has what is left.

wrap(text): null when tidy(text) has no words, or a word longer than the longest line.
    The first of balance(words, 1), balance(words, 2) whose lines all fit the longest
    line, joined by \n. Null when neither does.

split(text): null with fewer than two words, or a word longer than the longest line.
    From n = max(2, ceil(length of the words joined by spaces / (longest line * most lines)))
    to min(64, number of words): the first balance(words, n) for which wrap of every group
    is not null gives those wraps as the parts. Null when none does.

timing(start, end, parts): each part lasts its share of end - start, by max(1, count(part)).
    Parts follow each other from start. The last ends at end.

hard(cue): it lasts less than shortest, or count(text) / its length is more than fastest.

enough(text): max(shortest, count(text) / fastest) + 0.001. The least time that reads, and
              a millisecond so rounding cannot leave a cue just short.

A neighbour is the cue just before or just after in order. One whose end is not after its
start, either not finite, or whose text is empty gives nothing.

spare(cue): min(most moved, max(0, its length - enough(text))), or 0 for a neighbour that
            gives nothing.

room(cue): the seconds it can take after its end and before its start.
    after:  for the last cue D - end. Otherwise 0 when the next cue gives nothing or starts
            before this one ends, else min(D, next start + spare(next)) - end.
    before: for the first cue min(most moved, start). Otherwise 0 when the cue before gives
            nothing or ends after this one starts, else
            min(most moved, start - (that cue's end - spare(that cue))).
    Each is at least 0.

join(a, b): null unless neither gives nothing, b starts 0 to most moved after a ends,
    wrap(a's text + " " + b's text) is not null, and b's end - a's start is at least
    enough of that wrap. Otherwise a cue with a's id, from a's start to b's end, with that
    wrap as its text. Its words are a's and then b's when each has words that spell its
    text, as merging does in section 15.5, and none otherwise.

join order: the cue before and this one, then this one and the cue after. The other way
    round when the cue before's text ends in . ! or ?, or there is no cue before.
```

| Check, in this order for each cue | Found when | Can be fixed when |
|---|---|---|
| `invalidTiming` | `end <= start`, or either is not finite. No other check looks at this cue, and it is not "the cue before" the next one | Never |
| `overlap` | It starts before the cue before it ends | It starts at least `shortest` after that cue starts |
| `empty` | `tidy(text)` is empty. The checks below do not look at this cue | Always |
| `whitespace` | `tidy(text)` is not `text` | Always |
| `longLine` | A line of `tidy(text)` is longer than the longest line | `wrap` is not null, or `split` is not null and each of its parts would last at least `shortest` |
| `tooManyLines` | `tidy(text)` has more than the most lines | The same |
| `shortDuration` | It lasts less than `shortest` | `start + wanted` is at or before the next cue's start and at or before `D`; or `after + before` of its `room` is at least `enough - length`; or a pair in its `join order` has a `join`. Each looks at the cues as they are, with `tidy(text)` |
| `readingSpeed` | `count(tidy(text)) / length` is more than `fastest` | The same |

**The safe fixes** run in this order on all the cues, and each thing one changes counts as one fix:

1. Remove every cue whose `tidy(text)` is empty.
2. Set every cue's text to `tidy(text)`. Its `words` stay: the words are the same.
3. From the second cue on, when a cue overlaps the one before it and starts at least `shortest` after it, end the one before where this one starts.
4. For each cue with a line too long or too many lines: when `wrap` is not null, that is its text, and its `words` stay. Otherwise, when `split` is not null and each part would last at least `shortest`, it becomes those parts at their `timing`. The first keeps the cue's `id`, the others get new ones, and none has `words`.
5. For each cue with a length above 0, when `wanted` is more than its length and `start + wanted` is at or before the next cue's start and at or before `D`, it ends at `start + wanted`.
6. **Borrow.** For each cue, in order, that gives something and is still `hard`: let `more = enough(text) - length`. When `after + before` of its `room` is at least `more`, it ends `min(more, after)` later and starts what is left of `more` earlier. A next cue it now ends after starts where it ends, and a cue before it now starts before ends where it starts.
7. **Join.** For each cue, in order, that gives something and is still `hard`: the first pair in its `join order` that has a `join` becomes that one cue. This step then carries on from the cue after it.

Borrowing never moves a cue's start more than `most moved` earlier, and takes from a neighbour only what it can spare and still read. Joining puts a fragment such as the end of a sentence with the words it belongs to.

Fixes are one undoable edit. What they could not fix is what the checks find afterwards.

A summary names the findings by count, in the order of the table, joined by `, `:

| Check | One | More |
|---|---|---|
| `invalidTiming` | `1 invalid time` | `2 invalid times` |
| `overlap` | `1 overlap` | `2 overlaps` |
| `empty` | `1 empty caption` | `2 empty captions` |
| `whitespace` | `1 with extra space` | `2 with extra space` |
| `longLine` | `1 long line` | `2 long lines` |
| `tooManyLines` | `1 with too many lines` | `2 with too many lines` |
| `shortDuration` | `1 too short` | `2 too short` |
| `readingSpeed` | `1 too fast to read` | `2 too fast to read` |

### 15.7 Generating

**Generating** replaces `captions.cues` with what speech recognition heard, and sets `captions.language` to the language it heard, or null if it does not say, as one undoable edit. Other properties of `captions` stay. A cue's times, and those of its `words`, are source time, so generating listens to the whole recording, including what is cut, muted, or trimmed away, and an edit made while it runs is kept. Recognition breaks its cues at word boundaries, at most 84 characters long, and then the safe fixes of section 15.6 are made. A recording in which nothing is heard is an error and leaves the captions as they were, and so does stopping.

In **Selected recording**, recognition reads the selected clip’s original screen file, not other clips or added narration. Windows mixes all the file’s audio tracks. macOS prefers labeled microphone tracks and otherwise uses all tracks. Both ignore playback gains and silences. The platforms use different speech engines, so the same sound need not produce identical cues.

## 16. Multi-clip projects (v2)

Version 2 adds one ordered primary video lane. Joins default to cuts; only an explicit cross-dissolve overlaps adjacent clips. A v1 reader refuses a v2 project rather than opening a partial edit. Current readers leave v1 projects in v1 when opening them; converting one to the v2 representation is an explicit edit, not an open-time migration.

The existing root `sources`, `screen`, `camera`, `scenes`, `zooms`, `edits`, `audio`, `overlays`, and `captions` remain required-compatible fields. They are the legacy single-source view and are not the authority for a v2 timeline. V2 adds:

| Property | Type | Notes |
|---|---|---|
| `mediaSources` | `MediaSource[]` | Non-empty source registry. IDs are stable and unique within the project. |
| `timeline` | `Timeline` | The ordered primary lane. |
| `timeline.clips` | `TimelineClip[]` | Non-empty and ordered as played. Each clip and each source has a stable, project-unique ID. |

A `MediaSource` is `{ "id", "kind", "sources" }`. `kind` is `nativeRecording` or `flatVideo`; `sources` uses the existing `Sources` shape (screen file metadata, optional camera media, optional events file). Media source file names follow section 1 and are copied into the destination project when imported. `sources.screen.rotationDegrees` is optional and defaults to 0; it records clockwise display rotation metadata in degrees without changing the coded dimensions. A flat video does not have recoverable camera, cursor, click, or recording-event data.

A `TimelineClip` contains `{ "id", "sourceId", "name", "sourceStart", "sourceEnd", "edits" }` and may include clip-specific `screen`, `camera`, `scenes`, `zooms`, `audio`, `overlays`, and `captions`. These optional fields use the matching v1 shapes and defaults. Missing clip-specific fields inherit the corresponding project-level default. A native source keeps its separate camera, audio track description, and events in its source registry entry; edits and user-visible native layers remain in the clip payload. A split creates a new clip ID, keeps the same source, and preserves each side's applicable native layers and edits. It does not duplicate or delete media.

`sourceStart`, `sourceEnd`, and all times inside the clip's `edits` and native layers are source time for the referenced media. The clip's selected source interval is half-open `[sourceStart, sourceEnd)`. Its `edits.trimStart` and `edits.trimEnd` are clamped to that interval; cuts and speed ranges are interpreted by section 7. A clip with no playable time is invalid. An annotation, including one attached to the canvas (`frame`), belongs to that clip. Splitting through a visible annotation keeps it on both halves in source time; this does not create a project-wide overlay.

`timeline.clips[].transitionIn` is an optional string on the **incoming** clip. It moves with that clip and is ignored while first. A split keeps it on the left half and makes a cut into the right half. New and duplicated clips start with a cut. For adjacent clips with edited output lengths `A` and `B`, Studio renders:

| Value | Picture and sound | Placement |
|---|---|---|
| `cut` (default, also for missing/null/unknown) | Switch directly to the incoming clip. | The incoming clip starts at the outgoing clip's end. |
| `fadeThroughBlack`, `fadeThroughWhite` | Fade the finished outgoing picture linearly to the named color, then from that color into the finished incoming picture. Audio is unchanged. | Same as a cut; each half of the fade lasts `min(0.25, A/2, B/2)` output seconds. The color is solid at the join. |
| `crossDissolve` | Play both clips' edited pictures and sound simultaneously, linearly blending from outgoing to incoming. Composite each clip's own camera, redactions, annotations and any selected **clip** captions before blending. Finished captions are drawn once **after** blending (§19). | The incoming clip starts `min(0.5, A/2, B/2)` seconds before the outgoing clip ends. Subtract this overlap once from the total duration. |

Project time is the clip's project start plus its section-7 time map. At the incoming clip's start, including the start of a dissolve, project transport and insertion target the incoming clip; clip-local editing can still address either visible source. The project end maps to the final clip's final source time. Trimming, reordering, and changing speed recalculate join bounds. No middle clip ever needs both neighbors on screen at once.

The project canvas and default style stay stable across all clips. A source of a different size or orientation is fitted into that canvas; it must not stretch the picture or change export dimensions at a clip boundary. Per-clip style/layer values override defaults only for that clip. Export and preview must use the same mapping and cut/speed rules.

When converting a flat v1 destination, preserve the root `sources.screen` display dimensions and output frame rate used for its canvas. The registry entry describes the actual file (coded dimensions and rotation); both can point to the same owned copy. Both apps record `mediaSources[].recordingBackgroundImage` as a plain project-relative filename when they snapshot a recording with a custom background asset. Include that asset in portable saves without replacing the destination's project-wide background. Keep media referenced by the registry even if its last clip is removed: undo or a later insertion may still need it.

`mediaSources[].takeProjectId` is an optional project ID string. Both apps write it only on a source added by recording a take for this project (Record Another Segment, or `studio.timeline.record`), naming the separate Studio draft that recording was saved as. The source still owns its own copy of the media; the referenced draft is never modified, and it may be deleted, renamed, or missing without affecting this project. Readers ignore an invalid or self-referencing value. Imported files, Library videos and dropped videos never get one. Library listings use it in reverse to label that draft as a take for this project (the most recently used referencing project when several do) and to explain on delete that each side keeps its own copy. Deleting either project never deletes the other.

`shared/studio/fixtures/timeline/` contains cross-platform v2 examples. v1 fixtures and behavior remain unchanged; events files continue to use their existing event schema version independently of the project version.

Agents discover a lane through [`studio.timeline.get`](agent-integration.md#assemble-a-studio-timeline), not by patching `mediaSources` or `timeline` JSON. Discovery may present stable clip/source IDs for a v1 project without writing a v2 manifest. Mutations require the current revision; inserting an imported or recorded clip inside another clip splits and inserts as one edit. A lane removal keeps the source registry and never removes the final clip. In a planned project (section 17), a lane removal may remove the final clip; the timeline is then empty.

## 17. Plans

A v2 project may carry a **plan**: an ordered list of segments that are written before they are recorded, then recorded or imported one at a time, possibly several times. Without a root `plan` a project behaves exactly as section 16 describes. Agents read and change a plan through [`studio.plan.*`](agent-integration.md#plan-a-studio-video), not by patching JSON. Reusable plans are templates, in [studio-plan-template-format.md](studio-plan-template-format.md).

### 17.1 Shape

| Property | Type | Notes |
|---|---|---|
| `plan` | `Plan` | Optional root object. Requires schema 2 or later. |
| `plan.segments` | `Segment[]` | Ordered as they play. May be empty. |
| `timeline.clips[].segmentId` | string | Optional. The segment the clip belongs to. |
| `timeline.clips[].takeId` | string | Optional. The take of that segment the clip came from. |

A **Segment** is:

| Property | Type | Notes |
|---|---|---|
| `id` | string | Required, non-empty, unique among all segments of the project. |
| `title` | string | Required, may be empty. Readers show "Untitled segment" for an empty title. |
| `notes` | string | Optional. Private guidance; never rendered. |
| `script` | string | Optional. Shown in the teleprompter while this segment is recorded instead of the global transcript, even when the teleprompter setting is off. The reader scrolls automatically if the script does not fit. Its playback and speed controls are UI-only and do not change the plan or recording defaults. |
| `status` | string | `notRecorded`, `recorded`, `skipped`, or `excluded`. Missing, null or unknown reads as `notRecorded`. |
| `capture` | `CaptureIntent` | Optional. What to record. Missing means "ask". |
| `recording` | `RecordingIntent` | Optional. Session-only device overrides. |
| `layout` | string | Optional. `screen`, `bubble`, `sideBySide` or `camera`. Applied to a take's clips when it lands; later edits to the clips win. |
| `takes` | `Take[]` | Every take recorded or imported for this segment, oldest first. |
| `activeTakeId` | string | Optional. The take that plays (or would play) for this segment. |

A **CaptureIntent** is `{ "mode", "display"?, "window"?, "region"? }`. `mode` is `screen`, `window`, `region`, `camera` or `ask` (missing or unknown reads as `ask`, so an app from before `camera` shows a camera-only segment as "ask when recording" and saves it as such if it rewrites the plan). `camera` records only the camera and the microphone, with no screen, and `display`, `window` and `region` are not kept with it. The app always confirms the camera and microphone with the user before it records, even when `recording` names devices. A camera-only take is a plain video take: an MP4 of the camera and microphone, imported as the segment's take, not a Studio draft. `display` is `{ "name"?, "index"? }`, a display matched first by name, then by zero-based index. `window` is `{ "appName"?, "titleContains"? }`; these legacy hints are preserved but ignored by the guided recorder, which always asks the user to choose a window. `region` is `{ "x", "y", "width", "height" }`, normalized to the chosen display (0…1, width and height above 0). An intent never stores window handles, display IDs or any other value that is only valid while one app session runs. When a named display cannot be matched, the app says it is unavailable and asks the user to choose; it never silently substitutes another target.

A **RecordingIntent** is `{ "microphone"?, "microphoneDevice"?, "systemAudio"?, "camera"?, "cameraDevice"? }`. The booleans turn a source on or off for this segment's recordings; null or missing keeps the current setting. The device values are display-name hints, matched case-insensitively and exactly, then by unique substring. Overrides apply only to that recording session; they are never written to the app's settings. A platform that cannot honour an override says so before recording instead of ignoring it.

A **Take** is:

| Property | Type | Notes |
|---|---|---|
| `id` | string | Required, non-empty, unique among all takes of the project. |
| `name` | string | Shown to the user, such as "Take 2". |
| `createdAt` | timestamp | When it was recorded or imported. |
| `origin` | string | `recorded` or `imported`. Unknown reads as `imported`. |
| `sourceIds` | string[] | The `mediaSources` the take's media came from, in recorded order. |
| `clips` | `TimelineClip[]` | The **stash**: the take's own clips, with their edits, while the take is not on the timeline. Absent while it is. |

A media source referenced only by a stash, or by nothing, is still part of the project and is never pruned. Recorded takes keep the `mediaSources[].takeProjectId` behaviour of section 16.

### 17.2 Invariants

- `recorded`: `activeTakeId` names one of the segment's takes, at least one timeline clip carries this `segmentId` and that `takeId`, and that take has no stash.
- `notRecorded`: no `activeTakeId`, no timeline clips.
- `skipped`, `excluded`: no timeline clips. `activeTakeId` may name a take whose clips are stashed. Including the segment again restores the stash; a take without a stash gets one new clip covering the whole of its first source.
- In a planned project every timeline clip carries a `segmentId` and `takeId`. Each segment's clips form one contiguous run, and runs appear in plan order.
- Export and preview play the timeline only. A segment that is not recorded adds nothing: no filler, title card or gap.

Duplicate segment IDs, duplicate take IDs, a take ID equal to a segment ID, a stashed clip with the same ID as a timeline clip or a media source, or a segment, take or stashed clip without an ID make the project invalid; reconciliation does not repair them. An ID that is only whitespace counts as missing.

### 17.3 Relaxed v2 rules

When `plan` is present, `mediaSources` and `timeline.clips` may be empty or omitted, and root `sources` may be omitted or have zero size while the timeline has no clips. Writers write `mediaSources: []` and `timeline: { "clips": [] }`. Such a project has no preview and cannot be exported; it is listed as **Planned**. When the first take lands, the root `sources` become that take's first source's `sources`, setting the frame rate but not replacing the project's canvas size. Only a source-sized project takes its frame dimensions from that first source.

A project can have media but no timeline clips, for example when every recorded segment is excluded. Editors treat "the timeline is empty" as a state of its own, not only as "nothing recorded yet", so that undo can cross it.

### 17.4 Reconciliation on open

Readers reconcile a planned project after reading it and after every timeline edit. The result depends only on the input, so both platforms produce the same project. In order:

1. Group the timeline clips into consecutive **runs** by `segmentId` (an untagged clip has the empty segment ID).
2. An untagged run becomes a new segment with ID `segment-{firstClipId}`, title from the first clip's `name`, status `recorded`.
3. A run whose `segmentId` is unknown recreates that segment with that ID and the first clip's name as its title. When that ID is already a take's ID, the segment gets the ID `segment-{firstClipId}` instead, and later runs tagged with the same unknown ID are treated as runs of that segment.
4. A run of a segment that already had an earlier run becomes a new segment with ID `segment-{firstClipId}` and the same title, notes, script, capture, recording and layout. Its only take is `take-{firstClipId}`, with the origin of the take (anywhere in the project) the run's first clip was tagged with (`imported` when there is none), the name "Take 1", the project's `modifiedAt` as `createdAt`, and the run's distinct source IDs.
5. Within any other run, the first clip `takeId` that names a take of that segment wins. Otherwise the first non-empty `takeId` not used anywhere in the project is recreated with that ID; otherwise a take `take-{firstClipId}` is created. A created take has origin `imported`, the name "Take N" (one more than the highest N of the segment's takes named "Take N", or 1), and the run's distinct source IDs. Created takes are appended to the segment's takes and get the project's `modifiedAt` as `createdAt`. Every clip of the run is retagged with the winning take. A generated segment or take ID that is already used gets `-2`, `-3`, … appended.
6. A take that is now on the timeline loses its stash. Stashed clips that reference an unknown media source, or whose source range is empty or outside the source, are dropped; a stash left empty is removed. The remaining stashed clips are tagged with their segment and take.
7. A segment with a run becomes `recorded`, with `activeTakeId` set to its run's take.
8. A `recorded` or `notRecorded` segment without a run becomes (or stays) `notRecorded`; `activeTakeId` is cleared and its takes are kept.
9. An `activeTakeId` that names no take of its segment is cleared; a `skipped` or `excluded` segment keeps its status.
10. Order: let R be the segments with runs, in timeline order. Every other segment is anchored to the nearest segment before it in the original plan order that has a run. The new order is the unanchored segments in their original order, then each segment of R followed by the segments anchored to it, in their original order.

### 17.5 Editing rules

- Split and duplicate keep `segmentId` and `takeId`. A duplicated clip ID is new; it stays in the same run.
- Moving a clip is limited to its own segment's run. Segments are reordered as a whole in the plan.
- Inserting, importing or recording a clip at a time inside another segment's run snaps to the end of that run and creates a new segment there; no segment is split.
- Removing a segment's last clip makes it `notRecorded` and keeps its takes.
- Skipping or excluding a recorded segment stashes the active take's clips; including it again restores them.
- Selecting another take stashes the active take's clips and restores the selected take's stash, or creates one full-length clip.
- A finished recording becomes a new take that is the segment's active take, and the previous active take is stashed. A cancelled or failed recording writes no take and changes nothing.
- Removing a segment keeps every media source. Deleting a take's media is a separate action that asks for confirmation; it removes the take, and its media sources when nothing else references them. Their files are deleted, so this cannot be undone and it clears the editor's undo history.
- Each of the others is one undo step.

`shared/studio/fixtures/plan/` holds cross-platform examples: a planned project with stashed takes, a plan-only project, reconciliation cases (each a `project` and the `expected` segments and clip tags), invalid projects, and template files.

### 17.6 Reviewing chapters

On Windows and macOS, **Plan → Chapters** opens **Review chapters**, which uses the first clip of each included, recorded run on the edited timeline. The start of an incoming dissolve is the chapter boundary; a color fade leaves the boundary at the cut. Jump buttons use the exact edited starts. Only the displayed and copied times are rounded to milliseconds.

Review the suggested public titles or leave individual labels out. Replace blank or file-like labels, and combine wording and omit a label if two times display the same. **Copy chapters** copies exactly the preview, one `[HH:]MM:SS[.fff] Title` line per included row. It does not copy notes, scripts, capture hints, take names, or paths. The review draft is temporary: changes to the cut or working titles refresh it, and closing it discards it. Chapter review does not modify the project, affect exports, or add an Agent command.

### 17.7 Exporting a step

On Windows and macOS, a segment's **Export step…** action (and `studio.export` with a `segmentId`) renders one step as its own MP4. The step is eligible when the segment is `recorded`, its `activeTakeId` names one of its takes, and the timeline holds a non-empty run of clips tagged with that segment and take. Both apps build the same temporary **step project** from the saved project and render it like any other project. It is never saved, and the export is not listed in `exports` (section 11), does not change the poster and adds no undo step.

1. **Clips.** The step project's lane is that run, in order, with every clip's edits, styles, scenes, zooms, annotations, redactions, audio settings, silences and clip captions. The first clip's `transitionIn` becomes `cut`. Joins inside the run are unchanged; the last clip has no next clip. So the step shows no picture or sound of another step, even where the full movie dissolves or fades into it.
2. **Clock.** Let `O` be the full timeline's project start of the run's first clip (the start of an incoming dissolve), and `D` the step project's duration by section 16. A full-movie time `t` in the step is `t - O`. The step plays all of its edited output: a 3-second step that dissolves into the next over 0.5 s exports 3 s, although the next chapter (section 17.6) starts at 2.5 s.
3. **Narration.** Narration is left out unless chosen, and music (section 18.2) always is. A chosen narration clip is used when `projectStart < O + D` and `projectEnd > O`. It is placed at `max(0, projectStart - O)`, its `sourceStart` advances by `max(0, O - projectStart)`, and its `sourceEnd` is at most `sourceStart + D - (new projectStart)`. Volume and mute are kept. Only the chosen clips' sources stay in `audioSources`.
4. **What is left out.** The step project has no `plan` (so no notes, scripts, capture or recording intents, takes, inactive takes or stashes) and no `exports`. `mediaSources` keeps only the sources the run's clips use, with no `takeProjectId`. Other root fields are unchanged.
5. **Finished captions.** When the timeline has a finished track, keep its `active` flag, language and overlay, and slice its cues to `[O, O + D)`. A cue without words keeps `max(start, O) - O` to `min(end, O + D) - O`, or is dropped when that is empty. A cue with words keeps the words whose middle is in `[O, O + D)`, and is dropped when none are kept. When only some are kept, its text becomes those words joined by single spaces and its interval is `max(O, first kept start)` to `min(O + D, last kept end)`. Otherwise its interval is clipped as above. Both intervals then move by `-O`. Kept words move by `-O` and are clamped to `[0, D]`. The full movie's `reviewedMix` stays, so the sliced track is stale (section 19): the step's `mix1` differs from the full movie's.
6. **Review.** An active, drawn finished track is used only after the user listens to the step project's mix and marks it reviewed for this step. The app then sets the step project's `reviewedMix` to that mix's fingerprint for this export only. Otherwise the step exports only with an explicit **Export without captions**. The saved project's `reviewedMix` never changes. Clip captions behave as in a full export.

The shared fixture [segment-export.json](../shared/studio/fixtures/plan/segment-export.json) gives each step's expected clips, joins, `O`, `D`, narration, sliced cues and `mix1`.

### 17.8 Saving highlights

A recorded segment can have named Highlights. They show on the editor's Highlights lane (section 20) with the other highlights, tagged with their step number, and are edited there; the step's **Export step…** picks the entire step or one of its highlights. The optional `plan.segments[].highlights` array is omitted when empty. An entry has this shape:

```json
{
  "id": "highlight-picker",
  "name": "Open the new picker",
  "takeId": "take-demo-2",
  "in": { "clipId": "clip-demo-a", "sourceTime": 1.5 },
  "out": { "clipId": "clip-demo-a", "sourceTime": 6.5 }
}
```

IDs must be distinct within a segment. IDs and names must be nonblank; source times are finite nonnegative seconds. A highlight stores neither absolute movie time nor raw media. Resolve its endpoints on the current standalone step's timeline, on the named clips and only when its take is active. In is inclusive; Out is exclusive. At a cut the In anchor belongs to the kept piece after the cut, and the Out anchor belongs to the piece before it. On the Highlights lane and in the Agent API a step highlight is shown in finished-video time: its step range plus the step's `O` (section 17.7).

A different active take (even at the same length), a missing or cut-away anchor, or an empty or reversed resolved range needs review. Keep the saved highlight and ask for new bounds before using it. Switching back or undoing can restore a valid range. An edit to an earlier step does not shift the highlighted action. Creating, changing or removing a highlight does not edit the picture, audio, chapter list or full export. Highlights do not travel in plan templates. `studio.plan.get` does not list them; `studio.highlight.list`, `set`, `delete` and `export` (section 20) take a `segmentId` to address a step highlight.

`shared/studio/fixtures/plan/highlights.json` covers valid and invalid entries and unknown-property preservation.

The excerpt uses the same composed picture and edited mix as the standalone preview. Standalone export applies the same narration and finished-caption review rules as Export Step. Cropping is performed in the step's edited output time, not on source media.

### 17.9 Exporting a Demo Kit

**Demo Kit** is an opt-in local export for a release announcement. The ordinary Studio export still defaults to a single MP4. A kit can contain any combination of:

- The finished MP4.
- A reviewed subtitle file from the full edit.
- A silent GIF from the standalone step, a project highlight or a step highlight, fitted to the chosen byte limit.
- A PNG of the selected frame from the full composition, including effects, annotations and redactions.
- The reviewed public chapter text from section 17.6.

The kit writes only the selected output files. It does not copy the project, sources, unused takes, scripts, notes, or capture paths, and it does not need an account or publish anything. Review what is visible in the composition and what appears in subtitle and chapter previews before exporting.

Local presets remember output preferences, not project content, selections, paths or review approvals. A changed take or invalid Highlight requires reviewing the affected selection again. Finished captions that were not reviewed against the step are omitted from the silent macOS GIF preview and export. An edit made during encoding invalidates the pending output before it is published. Choose a destination outside the working and linked project folders. A failed GIF does not require exporting an already-saved MP4 again. Each output reports its own result, and retries never replace previously saved files. Kit setup and review are interactive; the Agent API's existing full-movie and standalone-step export options are unchanged.

## 18. Narration and original-audio silences (v3)

V3 uses the v2 video timeline and optional plan. Adding narration or a silence upgrades an older project to at least v3 as part of that undoable edit, not on open, save or a volume change. It never lowers v4 to v3. Older readers refuse it: ignoring a silence would play sound the editor meant to omit. Event and plan-template versions do not change.

- `timeline.audioSources` (default `[]`): `{ id, file, duration }`. Each file is an owned 48 kHz, 16-bit stereo PCM WAV with a unique plain name `narration-<letters, digits or hyphens>.wav`, not a link. Its duration is positive. Portable saves include the whole registry, including media retained after removing a clip.
- `timeline.audioClips` (default `[]`): `{ id, sourceId, name?, projectStart?, sourceStart?, sourceEnd, volume?, muted? }`. IDs of narration sources and clips are distinct from each other and from video sources and clips (including stashes). The name defaults to empty, starts to 0, volume to 1 and mute to false. Require finite numbers, `0 <= sourceStart < sourceEnd <= duration`, `projectStart >= 0` and `0 <= volume <= 1`.
- `timeline.clips[].audio.silences` (default `[]`): `{ start, end }` intervals in **source seconds**, with `0 <= start < end <=` the original recording's duration. They belong to a video clip, including when stashed, never to the root audio defaults. Splitting or trimming may leave intervals outside a clip's current bounds; keep them. All original tracks of that clip are silent in the union of `[start, end)`. Other clips, including the other side of a dissolve, are unaffected.

At edited project time `t` in `[projectStart, projectStart + sourceEnd - sourceStart)`, an unmuted narration plays its source at `sourceStart + t - projectStart` at its own volume. Add all such contributions to the edited original sound. Narration never inherits the video clip's mute, volume, speed or dissolve. Editing the video does not move narration. The video alone sets the duration: trim playback at its end but preserve unplayed material, including when a planned timeline temporarily has no video. The shared example is [narration.json](../shared/studio/fixtures/timeline/narration.json).

The editor snaps new silence timings to tenths of a second. It can still reach the exact end of a recording, and moving a range preserves its length. This is a UI increment, not a format restriction: readers, undo, and Agent Control retain precise intervals.

**A silence is not a deletion.** It affects preview and rendered audio, not source files, existing captions or portable project copies. Share a rendered video rather than a project to withhold original speech; review captions separately.

### 18.1 Voice cleanup

A video clip's `audio.cleanup` (default absent) holds `{ microphone?, system? }`; a narration's `cleanup` (default absent) holds one cleanup object. Each cleanup object is `{ reduceNoise, noiseStrength, levelVoice, levelStrength }`, defaulting to `false`, `0.5`, `false`, `0.5`. Strengths are finite numbers in `0...1`; readers refuse others. Writers omit an absent cleanup but keep the strengths of an effect that is off, so turning it back on restores them. Unknown properties are preserved. Cleanup needs no version of its own: v1 root audio, v2+ clip audio, stashed takes and narration may all carry it. Like volume, readers that do not know it play the sound uncleaned.

- `microphone` applies to tracks labeled `microphone`. `system` applies to tracks labeled `system` and to a `mixed` or unlabeled track, which may hold the computer's sound. The editor never cleans computer audio unless the user turns on an effect for it.
- Cleanup happens only in the mix, before clip and track gains, in preview, export and finished-caption review alike. It never changes source recordings, narration files or stashed takes. Muted clips and narrations, non-1x pieces and silences have no sound to clean.
- **Reduce noise** is short-time spectral subtraction (512-sample frames, 128-sample hop, square-root Hann windows, about 8 ms latency on macOS and 11 ms on Windows at 48 kHz). Each bin's noise floor follows the minimum of its power averaged over about 80 ms, rising 80 dB/s for the first quarter second of audible input and 3 dB/s after that. Digital silence does not seed the estimate. Resolved voiced harmonics take their floor from nearby bins; isolated tonal peaks get only brief onset protection so steady whine can still be learned. The gain is `max(floor, sqrt(1 − 1.5 · (1 + 2s) · noise / power))` with `floor` from −6 dB at strength `s = 0` to −24 dB at `s = 1`, opening at once for onsets and closing gently, then smoothed across neighboring bins.
- **Level voice** follows a 50 ms loudness on all channels together. It learns the room from the first 200 ms of meaningful input before allowing boosts above −55 dBFS and 8 dB above the quietest recent level. It moves the gain toward −20 dBFS, at most +18 dB or −10 dB, scaled by strength (30 ms down, 400 ms up). Loud inputs can be reduced during learning; pauses and room noise otherwise hold the gain. A limiter then keeps peaks under −1 dBFS.
- Processing restarts where a clip, narration or effect changes. Results are deterministic for a given start and need no analysis of the rest of the recording. The exact samples may differ between platforms; the fingerprint below depends only on the settings.

### 18.2 Music

Background music is a narration clip (section 18) with an extra `music` object: `{ fadeIn, fadeOut }`, each in edited-video seconds and defaulting to 0, which is no fade. Both must be finite and at least 0; readers refuse others. Unknown properties inside it are preserved, and writers omit `music` on narration. Its source is an ordinary `audioSources` entry and `narration-*.wav` file. Music needs no version of its own: a reader that does not know `music` keeps it as an unknown property and plays the clip as narration without fades.

- **Fades.** Let the clip play for `L = max(0, min(projectEnd, videoDuration) - projectStart)`. When `fadeIn + fadeOut > L`, both shrink in proportion to `L / (fadeIn + fadeOut)`; the stored values stay. At project time `t` the clip's gain is its volume times the smaller of `(t - projectStart) / fadeIn` and `(end - t) / fadeOut` (each only when its fade is over 0), clamped to `0...1`, where `end = min(projectEnd, videoDuration)`. So a fade out finishes where the clip or the video ends. Music that overlaps other music with fades crossfades; the editor stacks overlapping music in extra Music rows.
- **Adding music.** The editor's **Add Music** imports a WAV, M4A, AAC or MP3 file as one music clip at volume 0.25, playing its whole file. The first starts at 0:00; each next one starts where the music that ends last ends, so several songs play back to back. When that is at or past the video end, it starts at the playhead, or 0:00 when the playhead is at the end. Music is moved, trimmed, muted, removed and leveled like narration. **Replace** plays all of another file in place of a clip's file from the same start with the same volume, mute and fades; the old source stays in `audioSources` for Undo.
- Music has no voice cleanup in the editor, and a standalone step (section 17.7) leaves it out. The Agent API does not list or edit music clips: `studio.timeline.get` omits them from `audioClips`, and `studio.timeline.audio` returns `not_found` for their IDs.
- The volume slider for music or narration remixes the existing preview while dragged. The full editor refresh, caption-review update, undo step, and autosave happen on release.

The shared example is [music.json](../shared/studio/fixtures/timeline/music.json).

## 19. Finished captions (v4)

V4 requires a `timeline` and **allows one optional** `timeline.finishedCaptions` object, forbidden in v1–v3. V4 is also the version that may hold image annotations (§6.10). The active video lane, media registry, plan and narration follow sections 16–18, including the empty-lane exception for plans. An absent or null track means the project uses source captions; writers omit the key. Do not invent a reviewed track, empty cues or a mix fingerprint for a new recording. A present track belongs to the entire edit, not a clip, chapter or take. An empty object is invalid: even after deleting its last cue, a reviewed track must retain `active` and `reviewedMix`.

| Property | Type | Meaning |
|---|---|---|
| `active` | required bool | `true` selects this track instead of **all** clip captions. `false` keeps it for later and uses the original clip settings. |
| `language` | string or null | BCP 47 tag if known. |
| `cues` | Cue[], default `[]` | Section 3 cues and optional words in **edited project seconds**, not source seconds. Require finite times, `0 <= start < end` for cues and `0 <= start <= end` for words. Retain corrections past the end of a shortened cut. |
| `overlay` | object | Same fields and defaults as `overlays.captions`, but independent. Drawing starts off. Regeneration retains this object, including its enabled setting. |
| `reviewedMix` | required string | `mix1:` followed by 64 lowercase hexadecimal digits, as defined below. |

**Review and Apply.** Listen locally to the pre-encode movie mix, not a rendered movie or the selected source: keep silent time in place, remove cuts, apply clip/track gains, mutes, the union of original silences, voice cleanup (section 18.1) and dissolve ramps. Non-1x pieces silence only the original. Add all overlapping narrations on the project clock and stop at picture end. **Subtitles → Import for Finished Video** accepts SRT or WebVTT on that clock, without a recognizer. Unlike a recording's “edited video” import, it does not map back through edits.

Review never writes a track. Only **Apply** (or **Replace finished captions**) selects the proposal, after checking that the target and mix are still current. Readers through v3 cannot open v4, even without captions. Warn before upgrading older projects, not when adding a first track to v4. For v1, review a temporary one-clip timeline using the authorized original. Confirm conversion and any required private media copy, stage it as in section 16, then recheck the mix before publishing. Failure or cancellation rolls back the staged edit. One Undo restores the prior version, captions and output selection, so a new recording stays v4 without a track. Do not rewrite source defaults, overrides or stashes.

**Resolution and review status.** Resolve active finished cues by section 15.2 against one identity interval `[0, video duration)` at 1x. Use that result for section 15.3 files and section 15.4 drawing, once over the final picture, including fades and dissolves. Never fill a gap with source text, including when drawing is off. Turning drawing off does not affect subtitle files. Switching back to clip captions warns that they may contain muted words.

Compare `reviewedMix` with the current mix on open, committed edits, undo/redo and export, not per frame. An empty planned lane or a mismatch requires review. Keep the text editable but suppress stale drawing and block finished subtitle files. **Mark reviewed** updates the fingerprint without replacing text. Applying a new draft or undoing back to the reviewed mix also clears the warning. **Export without captions** disables drawing for that movie alone, keeping the finished track selected so neither track draws. Unattended `studio.export` returns `conflict` if it would draw stale captions. Nothing automatically retranscribes.

### 19.1 `mix1` fingerprint

Hash the following byte stream with SHA-256, then prepend `mix1:` to the lowercase hex digest. Counts are unsigned 32-bit integers, strings are a byte count followed by UTF-8, flags are one byte (0 or 1), and numbers are IEEE 754 binary64 with either zero encoded as positive zero. All multibyte numbers and counts are little-endian. No separators, padding, JSON, paths, timestamps or prefix bytes enter the hash.

1. Video duration, then active video clip count. For each clip in playback order: `sourceId`, `takeId` (empty if absent), project start and end including any overlap, mute flag, track count, each effective track gain, then the piece count from section 7. Use the registered `audioTracks` in order, or one mixed track if absent or empty. Gains are zero when muted, otherwise clamped clip volume times clamped volume for the labeled track (1 for an unlabeled track).
2. Within that clip, for each kept piece: source start, source end, rate, then the count and source start/end pairs of its original-sound intervals. Use no intervals for muted or non-1x pieces. Otherwise subtract the union of the precise, unrounded silences from the piece and list the remaining intervals in time order.
3. Count the narration clips starting before video end. For each in stored order: `sourceId`, project start, source start, `min(sourceEnd, sourceStart + (videoDuration - projectStart))`, mute flag and volume (zero if muted).
4. Only when at least one cleanup entry exists: the entry count, then the entries. A video clip contributes an entry for each track whose effective cleanup (section 18.1) has an effect on, unless the clip is muted: byte 0, clip index in playback order, track index. An unmuted narration counted in item 3 contributes one: byte 1, its index in item 3. Video entries come in clip then track order, before narration entries in stored order. Each entry continues with the `reduceNoise` and `levelVoice` flags, then `noiseStrength` if noise reduction is on and `levelStrength` if leveling is on.
5. Only when an unmuted music clip (section 18.2) counted in item 3 has a fade in or out over 0 after shrinking: byte 2, the count of such clips, then for each in item-3 order its index in item 3, its effective fade in and its effective fade out.

Without cleanup, item 4 is absent and the hash is unchanged, so turning every effect off, or back to the reviewed strengths, returns to the reviewed mix. Likewise music without fades hashes as the narration an older reader sees, and [music.json](../shared/studio/fixtures/timeline/music.json) gives `mix1:8beee932ff3285f9bfa287c9f7c92ca59f2a1f001ff6fa1b6faa7abce942d569`. The strength of an effect that is off and cleanup on a track the clip does not have do not count. [voice-cleanup.json](../shared/studio/fixtures/timeline/voice-cleanup.json) contains its expected `reviewedMix`.

The registry IDs identify media independently of where a project was saved. An equal-length retake changes the hash. Unused takes, chapter text, selection, styling, color fades, narration beyond the picture, and image and video annotations, which are silent (section 6.10), do not. Shared vectors: [finished-captions.json](../shared/studio/fixtures/timeline/finished-captions.json) contains its expected `reviewedMix`; [narration.json](../shared/studio/fixtures/timeline/narration.json) gives `mix1:45c64658fff3417e9997152f42efa59ea923e52aa3fbec9e8fa8cc259d659dfd`.

## 20. Project highlights (v4)

A v4 project may name ranges of its finished video in a root `highlights` array: a moment to share as a GIF or a short video, or to put in a Demo Kit (section 17.9). They belong to the whole edit, not to a plan step or a take; a recorded step's own highlights stay in section 17.8. Writers omit an empty list. Any entry in a v1–v3 project makes it invalid, as finished captions do (section 19).

```json
"highlights": [
  {
    "id": "highlight-3f2c",
    "name": "Open the new picker",
    "in": { "clipId": "clip-a", "sourceTime": 1.5 },
    "out": { "clipId": "clip-b", "sourceTime": 2.25 }
  }
]
```

- `id` and `name` are nonblank strings. IDs are distinct among the project's highlights; a step highlight may reuse one.
- `in` and `out` are required anchors. `clipId` is a nonblank string and `sourceTime` finite nonnegative seconds of that clip's recording.
- Unknown properties of a highlight and of its anchors survive a save. The array keeps the order the highlights were added in; the editor tags them A, B, C… in that order and step highlights with their step's number.

**Resolving.** An anchor resolves on the full timeline (section 16) to finished-video time, by the rules of section 17.8: the clip must be on `timeline.clips` (a stashed clip does not count). In is inclusive: its source time must be in a kept piece `[start, end)` of the clip's time map (section 7). Out is exclusive: in `(start, end]`. The time is the clip's project start, plus the output length of the pieces before, plus `(sourceTime − piece start) / rate`, at most the clip's project end. A missing clip, an anchor in a cut or outside the clip's kept range, or an Out that is not after In **needs review**: the highlight is kept, and the editor and agents ask for new bounds before using it.

**Marking.** A finished-video time `T` becomes an anchor on the clip that plays then. In takes the last clip whose project start is at most `T`, Out the last clip whose project start is before `T`, so in a dissolve both go to the incoming clip. Within the clip, In takes the first piece that ends after `T` and Out the first that ends at or after `T`, and the source time is the piece's start plus `(T − the piece's project start) × rate`, kept inside the piece. So at a cut In belongs to the piece after it and Out to the piece before it, as in section 17.8.

**The default range.** A new highlight that is not given a range, and **Make GIF…** with no highlight selected, use the scene under the playhead, capped at 30 seconds of finished video. With the scene from `S` to `E` and the playhead at `P`, all in finished-video time, the range is `start = max(S, min(P, E − 30))` and `end = min(E, start + 30)`. A clip without camera scenes has one scene covering it. A range shorter than one frame uses the clip instead.

**Upgrading.** Adding the first highlight to a v1–v3 project upgrades it to v4 in the same undoable edit. The editor first says once, “Adding a highlight upgrades this project to version 4. Older versions of Tiny Clips won’t open it.” A v1 project becomes a one-clip timeline first (section 16). `studio.highlight.set` upgrades without asking, as `studio.annotation.media.add` does, and returns the new `schemaVersion`.

**Editor visibility.** The Highlights lane above the trim bar starts hidden on macOS and Windows. Use the highlighter button in the Studio header to show or hide it. This choice belongs to the editor window; it does not edit the project or change the Agent API.

**Rendering.** A highlight renders the finished picture of `[start, end)`: cuts inside it are left out, speed applies, and joins, transitions, annotations and finished captions draw as in the full export. A GIF is silent and at most 30 seconds long, and goes through the GIF editor (or, for agents and the Demo Kit, the same byte-limit fitting). A video has no length limit. Creating, changing or removing a highlight does not edit the picture, sound, chapters or full export.

Agents read and change highlights with `studio.highlight.list`, `studio.highlight.set`, `studio.highlight.delete` and `studio.highlight.export` ([agent integration](agent-integration.md#studio-highlights)), in finished-video seconds. [project-highlights.json](../shared/studio/fixtures/timeline/project-highlights.json) has valid and invalid entries, unknown properties to keep, the resolved range of each entry across a cut, a speed change and two clips, anchors marked at a cut and at a join, and default ranges.
