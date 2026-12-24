# Tiny Clips Studio styles

A Studio style is a named, reusable **look** for Studio videos: how the picture is framed, colored and
decorated, never what it contains. Both apps read and write the same portable file, so a style exported
on one platform imports on the other. Section numbers refer to
[studio-project-format.md](studio-project-format.md).

A style never holds media, crops, captions text, the project resolution, or whether something is on
(`overlays.clicks.enabled`, `overlays.captions.enabled`, `overlays.cursor.enabled`, `overlays.branding`). It does not depend on a
screenshot style: **New from screenshot style** in Settings copies values once.

## What a style holds

Every part is optional in a file. A missing part or property takes the project default (section 2).

| Part | Properties | Same as project.json |
|---|---|---|
| `canvas` | `aspect`, `padding`, `background` (`style` of `none`, `solid` or `gradient`, `primary`, `secondary`, `gradientDirectionDegrees`), `markDefaults` | `canvas` |
| `screen` | `cornerRadius`, `shadow` | `screen` |
| `camera` | `shape`, `cornerRadius`, `mirror`, `borderWidth`, `borderColor`, `shadow`, `cutout` | `camera` |
| `clicks` | `color`, `size`, `strokeWidth`, `opacity`, `duration`, `style` | `overlays.clicks` without `enabled` |
| `pointer` | `size`, `smoothing`, `hideWhenIdle`, `idleDelay`, `clickBounce`, `clickBounceStyle`, `clickBounceAmount` | `overlays.cursor` without `enabled` |
| `captions` | `size`, `position`, `appearance` | `overlays.captions` without `enabled` |

Values use the clamps and defaults of the project format, and both apps enforce them everywhere a
style is read, imported, saved or applied (a value that is not a finite number takes the default):

| Value | Range |
|---|---|
| `canvas.padding` | 0 to 0.4 |
| `canvas.background.gradientDirectionDegrees` | 0 to 360 |
| `screen.cornerRadius` | 0 to 0.2 |
| `screen.shadow`, `camera.shadow` | 0 to 1 |
| `camera.cornerRadius` | 0 to 0.5 |
| `camera.borderWidth` | 0 to 0.02 |
| `clicks.size` | 10 to 200 |
| `clicks.strokeWidth` | 1 to 12 |
| `clicks.opacity` | 0.1 to 1 |
| `clicks.duration` | 0.1 to 2 |
| `clicks.style` | `ring` (default), `ripple`, `pulse`, `target`, `burst` or `confetti`; anything else reads as `ring` |
| `pointer.size` | 0.25 to 10 (25% to 1000%), default 1 |
| `pointer.smoothing` | 0 to 1, default 0.5 |
| `pointer.hideWhenIdle` | `true` or `false`, default `false` |
| `pointer.idleDelay` | 0.5 to 10 seconds, default 2 |
| `pointer.clickBounce` | `true` or `false`, default `false` |
| `pointer.clickBounceStyle` | `pop` (default), `press` or `spring`; anything else reads as `pop` |
| `pointer.clickBounceAmount` | 0.1 to 0.8, default 0.35 |

`clicks.style` is the highlight drawn at each click (section 6.7 of the project format). `pulse` and
`confetti` draw no stroke, so a style that uses either keeps `strokeWidth` but it has no effect there.
It is written only when it is not `ring`.

`pointer` is the pointer Studio draws over a recording made without one (section 6.11 of the project
format): its size, how much its movement is smoothed, whether it fades while it rests and after how
long, and whether it bounces on each recorded click, how (`pop` grows and eases back, `press` shrinks
and eases back, `spring` overshoots, dips under its size and settles) and by how much. Whether the
pointer is drawn (`overlays.cursor.enabled`) stays with the project. The style keeps `idleDelay` and
the bounce style and amount while `hideWhenIdle` or `clickBounce` is off, as a project does. Unlike
`clicks.style`, every `pointer` property is written, defaults included.

Fixtures: [`style-file.json`](../shared/studio/fixtures/styles/style-file.json).

**Never kept in a style:** `canvas.size`,
`canvas.background.image` (an image background becomes `solid`, or `gradient` when it has a
`secondary`, and `preset` is cleared), `screen.crop`, `camera.crop`, and `background.preset` (always
written as absent). Unknown properties are ignored.

### `canvas.markDefaults`

Colors and fades the Annotate tools give a **new** annotation. It is also a property of a project's `canvas`
(section 3), so a project keeps the values after a style is applied.

```json
"markDefaults": {
  "arrow":   { "fill": "#F97316" },
  "line":    { "style": "lagoon" },
  "pointer": { "fill": "#FFFFFF", "fillOpacity": 0.9 },
  "shape":   { "fill": "#F97316", "shapeFill": "#FFD500", "shapeFillOpacity": 0.38 },
  "callout": { "fill": "#0B1F3A", "textColor": "#FFFFFF", "calloutShape": "oval" },
  "text":    { "fill": "#0B1F3A", "textColor": "#FFFFFF", "fillOpacity": 0.9 },
  "fadeIn":  0.5,
  "fadeOut": 0.5
}
```

- Colors are `#RRGGBB` (read in either case, written in uppercase). Anything else, including a color
  with alpha or the wrong JSON type, reads as not set.
- `shapeFillOpacity`, `fillOpacity` (of a `text` or a `pointer`) are 0 to 1, clamped. Not set means the
  annotation defaults (0.35 and 1); a value of the wrong JSON type reads as not set.
- `callout.calloutShape` is `rectangle`, `oval` or `thought`: the shape a new callout starts with, as
  the screenshot editor's **Callout style** (project format section 6.10). Anything else reads as not set,
  which is `rectangle`. Writers keep an explicit `rectangle` as it is.
- `fadeIn` and `fadeOut` are numbers of seconds, clamped 0 to 3, beside the kind objects: the fades
  (project format section 6.10) every new annotation but a redaction starts with, whatever its kind.
  0, not set or the wrong JSON type is no fade, and writers omit it. In the style editor and the
  annotation inspector a switched-on fade with no length here gets 0.5 seconds.
- `markDefaults` and each kind value (`arrow`, `line`, `pointer`, `shape`, `callout`, `text`) must be
  objects to contribute values. A non-object or `null` at either level reads as unset, as does a known
  property with the wrong JSON type. These malformed values do not reject a project or style file.
- Each kind object and each property is optional. An absent or empty value means today's built-in
  style: red arrows and shapes, a dark callout, a white text box, a white pointer. Writers omit empty
  objects, and omit `markDefaults` itself when nothing is set.
- `arrow`, `line` and `shape` can set `style` to `lagoon`, `berry` or `sunrise` instead of `fill`.
  A valid `fill` takes precedence. Otherwise the new annotation uses that preset with no custom
  `fill`. Unknown presets and wrong types read as unset. A line with neither a color nor a gradient
  inherits the arrow's ink; setting either on the line overrides inheritance.
- `arrow`, `line` and `shape` also accept `strokeGradient`, overriding `fill` and `style`.
  `shape.fillGradient` replaces the interior RGB (`shapeFill`), not `shapeFillOpacity`.
  For either use e.g. `{ "start": "#123456", "end": "#FF7812", "angle": 90 }`. Both
  stops must be `#RRGGBB`. Angle is clockwise before annotation rotation (0 to 360 degrees;
  0 right, 90 down). Omit it or use null to follow the mark's diagonal or tail to tip.
  Malformed gradients read as unset. See [project format](studio-project-format.md) for the axis.
- When an annotation is **added** (a tool, a key, or an agent that adds through the editor model):
  `arrow` for an arrow; `line` (or `arrow` when it has none) for a line; `pointer` for a mouse pointer,
  where `fill` is the cursor's fill and `fillOpacity` its opacity; `shape` for rectangle, ellipse, star,
  triangle, diamond, polygon and heart; only the stroke for checkmark and xmark;
  `callout` for a callout, with `calloutShape`; `text` for a text box. Set properties become the new
  annotation's `fill`, `style`, `strokeGradient`, `textColor`, `shapeFill`, `fillGradient`,
  `shapeFillOpacity`, `fillOpacity` and `calloutShape`.
  Redactions, emoji and lenses ignore the colors. `fadeIn` and `fadeOut` become the new annotation's own
  for every kind but a redaction, emoji, lenses, images and videos included. Existing annotations, duplicates and pasted annotations are
  never changed. Editing `style` on an annotation clears its custom colors, as it does today.
- Unknown properties survive a save (section 2).

## The portable file

One UTF-8 JSON file named `<name>.tinyclips-style.json`, at most 1 MB.

```json
{
  "format": "tinyclips-studio-style",
  "version": 1,
  "name": "Product docs",
  "description": "Navy gradient, orange marks.",
  "canvas": {
    "aspect": "auto",
    "padding": 0.06,
    "background": { "style": "gradient", "primary": "#0B1F3A", "secondary": "#1D4ED8", "gradientDirectionDegrees": 45 },
    "markDefaults": { "arrow": { "fill": "#F97316" } }
  },
  "screen": { "cornerRadius": 0.02, "shadow": 0.5 },
  "camera": { "shape": "circle", "borderWidth": 0.004, "borderColor": "#FFFFFF" },
  "clicks": { "color": "#F97316", "size": 40, "strokeWidth": 3, "opacity": 0.85, "duration": 0.45, "style": "ripple" },
  "pointer": { "size": 1.5, "smoothing": 0.5, "hideWhenIdle": false, "idleDelay": 2, "clickBounce": true, "clickBounceStyle": "spring", "clickBounceAmount": 0.35 },
  "captions": { "size": "medium", "position": "bottom", "appearance": "contrastPanel" }
}
```

| Property | Rules |
|---|---|
| `format` | Required. Must be `tinyclips-studio-style`. |
| `version` | Required. Must be `1`. A larger value is rejected as "made by a newer version of Tiny Clips". |
| `name` | Required, 1 to 100 characters after trimming, one line (no control characters). |
| `description` | Optional, at most 500 characters. |
| `canvas`, `screen`, `camera`, `clicks`, `pointer`, `captions` | Optional objects, read with the rules of section 2: missing properties take defaults, an unrecognized enumeration reads as its default, `null` counts as missing, unknown properties are ignored. A file without `pointer`, such as one written before styles held it, gives the built-in pointer; an app that predates `pointer` ignores it. |

Readers are strict about what would change the meaning and tolerant of the rest:

- A wrong `format`, a `version` other than 1, an invalid `name`, a file over 1 MB, or a property of the
  wrong JSON type rejects the whole file with a message naming the field, except malformed values
  inside `canvas.markDefaults`, which read as unset as described above.
- Writers write every part with every property in the order above (`clicks.style` only when it is not
  `ring`; every `pointer` property, defaults included), two-space indentation, `\n` line
  endings, `markDefaults` only when something is set, and no properties outside the table.
- Fixtures: [`shared/studio/fixtures/styles/style-file.json`](../shared/studio/fixtures/styles/style-file.json).

## Local styles

Each app keeps one catalog of local styles. The file is not shared between platforms; use the portable
file to move a style.

| Platform | File |
|---|---|
| Windows | `%LOCALAPPDATA%\TinyClips\StudioStyles.json` |
| macOS | `~/Library/Application Support/<app folder>/StudioStyles.json` (inside the container for the App Store build), next to `ScreenshotLooks.json` |

```json
{ "version": 1, "styles": [ { "id": "6f1d…", "name": "Product docs", "description": "…", "style": { "canvas": {}, "screen": {}, "camera": {}, "clicks": {}, "pointer": {}, "captions": {} } } ] }
```

- `id` is a GUID in lowercase `D` format, assigned when the style is created and never changed by a
  rename. Names are unique ignoring case and are 1 to 100 characters on one line.
- Every write validates the whole list, writes a temporary file and replaces the catalog atomically. If
  the file on disk differs from what the app last read, the write fails with "Saved Studio styles have
  changed. Reopen Styles and try again." An unreadable, newer or invalid file is never repaired by
  writing.
- The default for new recordings is a setting, `studioDefaultStyleId`, holding one of these ids. With no
  default, or a style that no longer exists, new recordings start from the built-in look. Deleting the
  default style clears the setting.

  Releases before Studio styles kept one "default look" in the `studioDefaultLook` setting: the
  `canvas`, `screen` and `camera` objects as they appear in project.json. The first launch that finds
  one reads it as a style file of those parts and saves it as a style named "Default look" (or the next
  free name, such as "Default look 2"). The style carries the Mouse Clicks settings' video click ring
  look, because the old look had none and new projects took theirs from those settings. Its `pointer`
  is the built-in one. It becomes the
  default unless a default is already set, which is never changed. The old setting is then cleared. Text
  that is not a look is dropped. If the saved styles cannot be written, the old look is kept and tried
  again at the next launch.

## Applying a style

Applying copies values into a project; the project keeps no reference to the style. Renaming or
deleting the style, or opening the project where the style does not exist, changes nothing.

Apply works in **sections**. Without a choice, every section except `frame` is applied.

| Section | Writes | Notes |
|---|---|---|
| `background` | `canvas.background` `style`, `primary`, `secondary`, `gradientDirectionDegrees`; `preset` cleared | Skipped with reason `image` when the project's background style is `image`. A `background.image` file name that is kept for switching back is never touched. |
| `frame` | `canvas.aspect`, `canvas.padding` | Never `canvas.size`. |
| `screen` | `screen.cornerRadius`, `screen.shadow` | `screen.crop` stays. |
| `camera` | every camera style property | `camera.crop` stays. |
| `marks` | `canvas.markDefaults`, replaced by the style's (cleared when the style has none) | Existing annotations are untouched. |
| `clicks` | `overlays.clicks` `color`, `size`, `strokeWidth`, `opacity`, `duration`, `style` (a style without one makes the project's `ring`) | `enabled` stays. |
| `pointer` | `overlays.cursor` `size`, `smoothing`, `hideWhenIdle`, `idleDelay`, `clickBounce`, `clickBounceStyle`, `clickBounceAmount` | `enabled` stays, so applying never shows or hides the pointer. |
| `captions` | `overlays.captions` `size`, `position`, `appearance` | `enabled` and every cue stay. |

Apply is one undoable edit that is saved with the project. It never changes sources, scenes, zooms,
edits, audio, annotations, captions cues, exports or the layout of a scene. In a multi-clip project
(section 16) `canvas` sections apply project-wide, and the others go through the same path as the
inspector's controls for them.

The result reports `applied` (section names, in the order of the table) and `skipped`
(`{ "section", "reason" }`). Fixtures:
[`shared/studio/fixtures/styles/apply.json`](../shared/studio/fixtures/styles/apply.json).

## Start from screenshot style

A screenshot style is a per-machine recipe for the screenshot editor. **New from screenshot style** in
**Settings → Styles → Studio** (the Studio editor's Styles menu has no such entry) makes a Studio style
draft from one. The draft starts as the built-in Studio style, then every value
that maps is overwritten. Nothing is linked afterwards.

The mapping reads a small set of swatches from the screenshot style (a platform adapter; a screenshot
color is ARGB, with alpha), then maps them with the rules below. Fixtures:
[`shared/studio/fixtures/styles/from-screenshot.json`](../shared/studio/fixtures/styles/from-screenshot.json).

| Studio value | From | Rule | Bucket |
|---|---|---|---|
| `canvas.background` | canvas backdrop | Solid: `solid` with the color. Gradient: `gradient` from the primary to the secondary at the same direction (same convention: 0 is left to right, 90 top to bottom). Both colors must have alpha 255. | Exact |
| `canvas.aspect` | frame preset | Original is `auto`; Square, 4:3, 16:9, 3:4 and 9:16 map to the matching enumeration. | Exact |
| `canvas.markDefaults.arrow` | arrow ink | `strokeGradient` for a custom gradient, `style` for a preset, otherwise ink RGB as `fill`. | Exact |
| `canvas.markDefaults.line` | line ink | Same rules as arrow ink. | Exact |
| `canvas.markDefaults.pointer` | mouse pointer | `fill` is the RGB of the pointer's fill and `fillOpacity` is its opacity, clamped 0 to 1 and rounded to two decimals. The outline and shadow are not brought over. | Exact |
| `canvas.markDefaults.shape` | rectangle | Outline follows the arrow rules. Copy `fillGradient` if present. Keep `shapeFill` and `shapeFillOpacity` (RGB and alpha/255) for a gradient or nontransparent fill. | Exact |
| `canvas.markDefaults.callout` | rectangle callout label | `fill` is the box fill and `textColor` the label's text color, only when the box fill's alpha is above 0. | Exact |
| `canvas.markDefaults.text` | plain text label | Same as callout, and `fillOpacity` is the box fill's alpha/255. | Exact |
| `canvas.padding` | padding in pixels | `round(px / 1080, 4)`, clamped 0 to 0.4. | Approximate |
| `screen.cornerRadius` | corners in pixels | `round(px / 1080, 4)`, clamped 0 to 0.2. | Approximate |
| `screen.shadow` | shadow in pixels | `round(px / 40, 2)`, clamped 0 to 1. | Approximate |

Pixel values use a reference canvas short side of 1080 pixels and a screenshot shadow of up to 40
pixels. They are a starting point to tune in the style editor. Rounding is half away from zero.
Opacities are rounded to two decimals. Colors are written as `#RRGGBB` in uppercase.

**Not brought over**, always reported: `strokeWidths`, `outlines`, `fonts`, `counters`, `pointers`
(the pointer's shapes, outline and shadow), `pens`, `lens`, `emoji`, `redaction`. Reported only when they
apply, with the Studio default kept: `backgroundNone` (a screenshot's transparent backdrop is not
Studio's black), `backgroundKeep`, `backgroundTranslucent` (any backdrop color with alpha below 255),
`calloutNoBox`, `textNoBox`. A screenshot style holds no callout shape (the shape is chosen as a
callout is drawn), so `calloutShape` is not set and a new callout starts as a rectangle.

The result lists `exact`, `approximate` and `skipped` as the keys `background`, `aspect`, `arrow`,
`line`, `pointer`, `shape`, `callout`, `text` (exact), `padding`, `corners`, `shadow` (approximate), and
the conditional reasons above (skipped), in the order of this paragraph.

## The sample

The style editor shows a drawn illustration, not the video renderer: a backdrop, a screen card with a
sample window, a placeholder camera bubble, one arrow, line, mouse pointer, callout, text box and shape
in the draft's mark colors (the callout in its shape), a click ring and a caption line, in the draft's
aspect. Positions and sizes come from
`StudioLayoutResolver` on a throwaway project with a 1920 by 1080 screen and a camera, and from the
annotation geometry of section 6.10. Only the fills and strokes are platform drawing. Camera cutout and
the `pointer` part are not drawn. The sample says it is an illustration.

## Edge cases both apps follow

- **Colors.** Style-file colors outside `markDefaults` read `#RRGGBB` or `#RRGGBBAA` and drop the
  alpha; an invalid one takes the default. `markDefaults` colors are `#RRGGBB` only, and anything else,
  including a wrong JSON type, reads as unset. A wrong JSON type elsewhere in a style file is rejected,
  including a wrong enum type, but an unknown enum string reads as the default.
- **`background.secondary`.** An explicit `null` means no secondary color; a missing key reads as the
  default `#2EE0BF`. An image background in a file becomes `gradient` when a secondary color exists
  and `solid` otherwise.
- **Marks.** The `marks` section replaces `canvas.markDefaults` as a whole, so properties the project
  had that a style cannot hold are dropped. They survive an ordinary project save.
- **Background.** Applying `background` always clears `canvas.background.preset`, so a project with a
  preset counts as changed on its first apply.
- **Multi-clip projects.** `background`, `frame` and `marks` are project-wide. `screen`, `camera`,
  `clicks`, `pointer` and `captions` go to the selected clip, as the inspector controls do. An agent's apply
  reports those five as skipped with reason `multiClip`, which the core does not decide.
- **Finished captions.** While a finished-caption track is active, `captions` writes the track's own
  overlay (size, position, appearance), keeps its `enabled` and unknown properties, and leaves the
  root `overlays.captions` alone.
- **`applied`.** It lists every section that was processed, whether or not a value changed; skipped
  sections are not in it. Nothing is added to the undo history when no value changes.
- **New projects.** A new recording applies all eight sections, `frame` and `pointer` included. The click
  overlay's `enabled` still comes from the settings, and the pointer's `enabled` is never taken from a
  style. A missing or unreadable catalog means the built-in look.
- **Pointer.** A style saved from a project carries its pointer look even when the project's pointer is
  off. **New from screenshot style** maps nothing to `pointer`, so the draft keeps the built-in pointer.
- **Catalog.** Ids are read in either case and written lowercase. Names in the file must already be
  trimmed. Replacing a style keeps its id. Deleting the default style clears the setting in the same
  write. A leading UTF-8 byte order mark is ignored when reading a file.
- **Descriptions.** A description is trimmed before its 500-character limit is checked.

## Agents

`studio.style.*` and `screenshot.style.*` commands are described in
[agent-integration.md](agent-integration.md#styles). `studio.style.get` returns every part of this
file, including `pointer`; `studio.style.save` accepts the same parts in `style`; and
`studio.style.apply` takes the section names of the apply table, with `pointer` reported as skipped
with reason `multiClip` on a multi-clip project like the other clip sections.
