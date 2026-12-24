---
name: tinyclips-capture
description: Capture screens, windows, regions, or scrolling screenshots with Tiny Clips; run OCR or annotate screenshots. Use for screenshot and screen-text tasks.
---

# Screenshots with Tiny Clips

Needs `capture` to capture and discover targets, `edit` to annotate, and `export` only to send saved image pixels. If a command returns `unauthorized` or `automation_disabled`, follow the tinyclips-setup skill. Prefer the connected `tinyclips_*` MCP tools; CLI equivalents below use the same arguments. Check live support with `tinyclips_status` (`tinyclips status`), not tool presence alone.

## Capture, redact, then optionally inspect

1. Capture using a fresh target and keep the returned saved `path`. Ordinary capture results remain metadata-only; never attach pixels automatically.
2. If the task involves sensitive content, ask before sending pixels to the agent/client, which may forward them to its model provider. A local MCP server does **not** make model processing local. Prefer a saved redacted copy: apply solid redactions with a margin using `editor.annotate`, then use its **new returned path**, never the original or an unsaved editor buffer.
3. Only for a task that calls for visual inspection/sharing, use `tinyclips_library_preview` with `{"path":"<saved or redacted path>","maxDimension":1600}`. CLI: `tinyclips library.preview path="<saved path>" maxDimension=1600` returns base64 JSON instead of an MCP image block. Needs `export`; do not recapture or change permissions if denied.
4. The preview never upscales. Its longest edge is at most 2048 px and PNG data at most 2 MiB; complex images may be reduced further. Convert coordinates with `sourceX = previewX / scaleX` and `sourceY = previewY / scaleY`. These are oriented saved-image pixels, not screen coordinates; apply any separate capture/display transform before UI input.

## Capture and edit commands

- List targets: `tinyclips capture.targets kind=all`; IDs are valid for this app session only.
- Whole screen: `tinyclips capture.screenshot mode=screen`.
- Region: choose a display and provide `displayId` plus `region: {x,y,width,height}` in display-local physical pixels from its top-left, using `--params` JSON. Window-only: choose a `windowId` from `capture.targets` with `mode=window`. Window area: use `mode=windowArea` with that `windowId` to capture a fixed, display-clipped screen crop that can include visible overlays; the response reports its display and pixel rectangle. These commands do not show pickers.
- OCR: call `capture.ocr` with `mode=screen|region|window` and the matching target parameters. It returns recognized text without changing the clipboard.
- Scrolling screenshot: call `capture.scrolling.start` with the target parameters, scroll the target using your own browser or UI tools, then call `capture.scrolling.stop`. Poll `capture.scrolling.status` if needed. Tiny Clips does not inject scrolling input. `capture.scrolling.cancel` discards the capture and requires in-app approval.
- Annotate or redact: call `editor.annotate` with the screenshot `path` and a list of typed annotations (rectangle, ellipse, star, triangle, diamond, polygon, heart, checkmark, xmark, arrow, line, pen, text, callout, number, emoji, redact, pointer, magnify). `bounds` and `points` use source-image pixels from the top left. For a gradient shape stroke, arrow or line, use `style: "lagoon"`, `"berry"` or `"sunrise"`; `color` still supplies alpha (`#AARRGGBB`) and `fillColor` stays independent. Shapes fill their `bounds`; use `starPoints`/`starInnerRatio` for a star, `polygonSides` for a polygon, and `cornerRadius` to round a rectangle. `checkmark` and `xmark` are never filled. A `callout` combines nonblank `text`, body `bounds`, and exactly one pointer tip in `points`; its height grows to fit wrapped text and must remain inside the image. Use `calloutShape: "rectangle"` (default) or `"oval"` for a pointed tail, `"thought"` for a dotted trail, or `type: "text"` without `calloutShape` for ordinary text. Optional `pointerWidth`, `cornerRadius`, and `padding` are pixel sizes. Use `redactionStyle: "solid"` for passwords, keys, and other secrets; `blur` and `pixelate` come in `light`, `medium`, and `heavy` levels and `light` can stay readable. It saves a new capture; the source is unchanged and no editor window opens. A `pointer` draws a cursor in `bounds` (`pointerStyle` `arrow` tip near the top left, `hand` fingertip near the top center-left, `text` I-beam centered); place the bounds so the tip lands on the target.
- Highlight a detail: pass `type: "magnify"` with square, in-image `bounds` centered on the detail. `zoom` is 1–5 (default 2); `glassOptics` defaults to `true`. Use `false` for a plain circle and shadow. Lenses sit below other markup and mask redactions before magnifying.
- Screenshot looks: `screenshot.style.list` / `screenshot.style.get` (`read`) show the saved styles used by the screenshot editor; `screenshot.style.save` (`edit`) creates one from a palette. They never change an already saved image. To carry a look into a video, use the tinyclips-studio skill's Styles workflow.
- To involve the user in a visual selection or manual editing, open the interactive app UI separately with `tinyclips app.open window=library` or `tinyclips editor.open path="<file>"`.
- Pick Color, Measure, QR and barcode results, Pin to Screen and Freeze before selecting are in-app only. Read pixels from a saved capture with `library.preview` and text with `capture.ocr` instead.
- Keep autonomous capture/annotation headless; do not open editors merely to inspect the saved image. On macOS, reopening the same screenshot reuses its editor. `tinyclips editor.list` reports screenshot editors and whether each can close safely; `tinyclips editor.closeAll` closes only safe ones and reports the rest. Leave unsaved work for the user to review; there is no force-discard option. These cleanup commands are not available on Windows and do not close Studio or trimmers.

Errors: `permission_required` means Screen Recording permission is missing. Ask the user to grant it in System Settings or Windows privacy settings; never try to bypass it.
