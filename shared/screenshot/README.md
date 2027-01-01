# Tiny Clips screenshot editor code and fixtures

[**TinyClips.Editing**](TinyClips.Editing/) shares C# screenshot geometry, history,
layout, [annotation and background palettes](TinyClips.Editing/ScreenshotPalette.cs),
still-image decoding and sensitive-text rules. Windows Core links its top-level
sources to keep WinRT types and assembly identity; Studio gradient conversions stay
in Windows Core. The portable `net11.0` project uses the types in `Portable/` instead.
The [mobile editor](../../mobile/README.md) uses the portable assembly and a Skia renderer.
No MAUI or WinUI workload is needed to run the C# fixture, recognition and history cases
against the portable types: `dotnet test mobile/tests/TinyClips.Photo.Tests`.

All native editors load `sensitive-text-patterns.json` for the on-device OCR review. Rules are in priority
order; `valueGroup`, when present, selects the value without the label. IP, phone and payment
card candidates also pass platform validators (including Luhn for cards). Both matcher suites
read the hand-written `sensitive-text-cases.json` for exact text and category expectations.
The card rules try a four-by-four number before a separate expiry or security-code field.
The phone rule skips dates and the standard 4–6–5 Amex layout, but other card-shaped
numbers that fail Luhn may still be formatted phone numbers.

`shared/screenshot/fixtures/` contains JSON golden files for the annotation geometry the screenshot editors share. The same files are loaded by `mac/TinyClipsTests` and `windows/tests/TinyClips.Core.Tests` so the Swift and C# implementations draw the same shapes. The design notes are in [`docs/screenshot-annotation-strokes-research.md`](../../docs/screenshot-annotation-strokes-research.md).

## Formats

- `fixtures/arrow/{classic,tapered}.json`: one preset each (its values in `preset`, which must match that preset by name) and `cases`. `fixtures/arrow/bent.json` covers the same cases for an arrow bent with its handle, without a `preset`. Each case has a `start` and `end` point (y-down), a stroke `width` in source-image pixels, the shape (`bend`, `startWidthScale`, `endWidthScale`, `headScale`), a tail `startCap`, a head corner `join`, a `scale` (the caller's units per image pixel), and the `expected` arrow: the curve's `control` point, the bend `handle`, and the outline `points` in order, to fill as one polygon with the nonzero rule. `bend` is the curve midpoint's offset from the chord midpoint as a fraction of the chord length; positive bows left of travel.
- `fixtures/arrow/options.json`: the same format without a preset, covering caps, corners, bends, widths, a clamped head, and a zero-length arrow (no points).
- `fixtures/line/line.json`: a `start`, an `end`, a `width`, a `startCap` and `endCap`, and a `scale`, with the `expected` outline points of the straight line, to fill as one polygon. Lines are filled outlines like arrows so each end can take its own cap and the body can carry an outline.
- `fixtures/pen/pen.json`: freehand `points` (image pixels) and a stroke `width`, with the `expected` outline points to fill as one polygon. The algorithm is a port of perfect-freehand (MIT) with fixed options; see the generator for them. Renderers draw quadratic curves through each pair of outline points' midpoints so the edge stays smooth.
- `fixtures/arrow/handle.json`: a `start`, an `end`, and a dragged `handle` point, with the `expected` bend, clamped to -1...1.
- `fixtures/alignment/rectangle.json`: rectangle `bounds`, a stroke `width`, an `alignment` (`center`, `inside`, or `outside`), and a `join` (`miter`, `round`, or `bevel`), with the `expected` stroke ring: the `outer` rectangle, its `outerJoin` and `cornerSize` (the corner radius or bevel cut), and the always-sharp `inner` rectangle. Renderers fill the outer outline minus the inner rectangle.
- `fixtures/alignment/ellipse.json`: ellipse `bounds`, a `width`, and an `alignment`, with the `expected` ellipse to stroke at the plain width. Only the Windows live preview uses this approximation; renderers that can clip draw a doubled stroke clipped to the shape, so macOS does not load this file.
- `fixtures/pointer/pointer.json`: pointer silhouettes and hotspots in top-left, unit-square coordinates for the arrow, pointing hand, and text I-beam.
- `fixtures/magnify/lens.json`: at a fraction of the lens radius, multiply the destination offset from the center by `scale` to sample the source. Red and blue use `scale + fringe` and `scale - fringe`. The center and the entire plain lens use exactly `1 / zoom`. Both editors apply redactions before sampling, regardless of where the lens sits in the annotation order.
- `fixtures/spotlight/spotlight.json` (hand-written; the generator does not manage it): `blend` gives a `source` color, `tint`, `opacity` and the `expected` source-over result, rounded half up per 8-bit channel. Each case has an output `canvas` size, the screenshot's `image` rect in it, the normalized `opening` in image space and the same in output pixels (`openingPixels`), a `shape` (`rectangle` or `ellipse`), and `includeBackground`. Each sample is a pixel center and whether it is `dimmed`: outside the opening and inside the whole canvas with the background included, or inside the image without it.
- `fixtures/shapes/shapes.json`: Shape tool outlines. Each case has a `kind` (`rectangle`, `ellipse`, `star`, `triangle`, `diamond`, `polygon`, `heart`, `checkmark`, or `xmark`), `bounds` in source-image pixels, and optional `cornerRadius`, `starPoints`, `starInnerRatio`, and `polygonSides`. `expected` has the resolved parameters (clamped and rounded as described by `ranges`), whether the outline is `closed` and `fillable`, and either `subpaths` (polygons; open ones are stroked only), a heart's `start` and cubic `curves`, or a rectangle or ellipse `rect` (a rectangle's `cornerRadius` is clamped to half its shorter side). Every outline is a unit-box shape stretched to its bounds; stars and polygons start straight up and turn clockwise. Inside and outside stroke alignment for closed shapes other than rectangles is a doubled stroke clipped to, or outside, the outline.
- `fixtures/callout/attachment.json`: the edge and clockwise base points for a callout pointer attached to a rounded body, in source-image pixels. A null result means the pointer is suppressed.
- `fixtures/callout/cloud.json`: the thought-bubble cloud for a body rectangle, as clockwise circular `arcs` (y-down; `center`, `radius`, `start` and positive `sweep` in radians, and the `end` point where the next arc starts). Puffs of uneven size sit between valley points spaced along a superellipse inside the body. `textFactor` is the centered share of the body that stays inside the cloud for text.

## Regenerating

Run from the repository root:

```bash
python3 -B shared/screenshot/tools/generate_fixtures.py
```

To verify the checked-in files are current and that there are no stray fixtures:

```bash
python3 -B shared/screenshot/tools/generate_fixtures.py --check
```

The generator is a stdlib-only reference implementation. Its output is deterministic: two-space JSON, stable key order, full double-precision values, LF line endings, and a trailing newline. When the geometry changes, change the generator and both platforms together, then regenerate the files rather than editing expected values by hand.
