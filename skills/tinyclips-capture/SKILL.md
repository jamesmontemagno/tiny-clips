---
name: tinyclips-capture
description: Capture screens, windows, regions, or scrolling screenshots with Tiny Clips; run OCR or annotate screenshots. Use for screenshot and screen-text tasks.
---

# Screenshots with Tiny Clips

Needs scopes `capture` (and `edit` to annotate). If a command returns `unauthorized` or `automation_disabled`, follow the tinyclips-setup skill.

- List targets: `tinyclips capture.targets kind=all`; IDs are valid for this app session only.
- Whole screen: `tinyclips capture.screenshot mode=screen`.
- Region: choose a display and provide `displayId` plus `region: {x,y,width,height}` in display-local physical pixels from its top-left, using `--params` JSON. Window-only: choose a `windowId` from `capture.targets` with `mode=window`. Window area: use `mode=windowArea` with that `windowId` to capture a fixed, display-clipped screen crop that can include visible overlays; the response reports its display and pixel rectangle. These commands do not show pickers.
- OCR: call `capture.ocr` with `mode=screen|region|window` and the matching target parameters. It returns recognized text without changing the clipboard.
- Scrolling screenshot: call `capture.scrolling.start` with the target parameters, scroll the target using your own browser or UI tools, then call `capture.scrolling.stop`. Poll `capture.scrolling.status` if needed. Tiny Clips does not inject scrolling input. `capture.scrolling.cancel` discards the capture and requires in-app approval.
- Annotate or redact: call `editor.annotate` with the screenshot `path` and a list of typed annotations (rectangle, ellipse, arrow, line, pen, text, callout, number, emoji, redact, pointer, magnify). `bounds` and `points` use source-image pixels from the top left. A `callout` combines nonblank `text`, body `bounds`, and exactly one pointer tip in `points`; its height grows to fit wrapped text and must remain inside the image. Use `calloutShape: "rectangle"` (default) or `"oval"` for a pointed tail, `"thought"` for a dotted trail, or `type: "text"` without `calloutShape` for ordinary text. Optional `pointerWidth`, `cornerRadius`, and `padding` are pixel sizes. Use `redactionStyle: "solid"` for passwords, keys, and other secrets; `blur` and `pixelate` come in `light`, `medium`, and `heavy` levels and `light` can stay readable. It saves a new capture; the source is unchanged and no editor window opens. A `pointer` draws a cursor in `bounds` (`pointerStyle` `arrow` tip near the top left, `hand` fingertip near the top center-left, `text` I-beam centered); place the bounds so the tip lands on the target.
- Highlight a detail: pass `type: "magnify"` with square, in-image `bounds` centered on the detail. `zoom` is 1–5 (default 2); `glassOptics` defaults to `true`. Use `false` for a plain circle and shadow. Lenses sit below other markup and mask redactions before magnifying.
- To involve the user in a visual selection or manual editing, open the interactive app UI separately with `tinyclips app.open window=library` or `tinyclips editor.open path="<file>"`.
- Keep autonomous capture/annotation headless; do not open editors merely to inspect the saved image. On macOS, reopening the same screenshot reuses its editor. `tinyclips editor.list` reports screenshot editors and whether each can close safely; `tinyclips editor.closeAll` closes only safe ones and reports the rest. Leave unsaved work for the user to review; there is no force-discard option. These cleanup commands are not available on Windows and do not close Studio or trimmers.

Errors: `permission_required` means Screen Recording permission is missing. Ask the user to grant it in System Settings or Windows privacy settings; never try to bypass it.
