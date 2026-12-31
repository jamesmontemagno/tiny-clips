# Tiny Clips automation contract

`commands.json` is the one contract the macOS app, the Windows app, the `tinyclips` CLI, and its MCP server share. `fixtures/policy.json` holds the expected permission decisions; `mac/TinyClipsTests` and `windows/tests/TinyClips.Core.Tests` both load it.

See [docs/agent-integration.md](../../docs/agent-integration.md) for the protocol, security model, and setup.

The optional root `features` list defines parameter-extension identifiers; apps advertise only
implemented extensions in `session.hello.features`. `library.query.v1` covers Library filename/date
filters and best-effort keyset pagination. The bridge preflights those new arguments and
`library.preview` without adding a readiness dependency to legacy commands. `studio.voiceCleanup.v1`
covers the `voiceCleanup` and `systemCleanup` arguments of `studio.timeline.audio` on macOS and Windows.

The root `resultSchemas` map describes verified core result shapes by command name, including
`session.hello`. The CLI catalog and modern MCP tools publish success-or-error output schemas;
legacy protocols retain text-only results. Native parsers tolerate this additive metadata.
The root `toolsets` map groups commands for MCP clients. Each entry has a `title` and `description`,
and every command names exactly one `toolset` and has a short display `title`. `tinyclips mcp --toolsets`
lists only the chosen toolsets (`core` is always on), and MCP tools use the command `title`. A command
may set `"idempotent": true` when repeating it with the same parameters has no further effect; MCP
reports that as `idempotentHint`. Put a new command in the toolset an agent would turn on for that
work. These fields don't affect scopes or app behavior, and both apps' parsers ignore them.
The root `lifecycles` map describes the stateful flows agents poll: `recording` (`recording.status`),
`scrollingCapture` (`capture.scrolling.status`), and `studioExport` (`studio.export.status`). Each
lifecycle names its status command, its `initial`, `states` and optional `terminal` states, the error
a command returns from any other state (`rejectedWith`), and its `transitions`. A transition is moved
by a `command` or by an app `event` such as a countdown elapsing, and an optional `platforms` limits it.
Its `to` lists the states status can report once the command returns or the event happens. For example,
`recording.stop` returns during `processing` on macOS; Windows can already be `idle` if saving finished.
Both apps drive their recording phase through one lifecycle type whose tests check it against this map, and the
CLI tests check that each lifecycle's states, commands, and status schema agree with the rest of the contract.
For preview, the MCP bridge projects metadata from the wire schema by removing `data`, and sends
the bounded PNG as one image block instead. `library.preview` requires `export`, reads only a
saved allowed screenshot (64 MiB/64 megapixels maximum), never mutates it, never upscales, and
caps PNG output at 2 MiB / 2048 px. Recheck authorization before delivering image bytes.

[`fixtures/library-query.json`](fixtures/library-query.json) runs against both native query
helpers; [`fixtures/results.json`](fixtures/results.json) records platform-specific core shapes
for schema checks. Do not normalize existing result fields just to satisfy a schema:
for example, Library reveal/copy/delete return paths on macOS and booleans on Windows.
See the [Library workflow](../../skills/tinyclips-library/SKILL.md) for cursor limitations,
timestamp semantics, and explicit consent before sending screenshot pixels to a model.

Before adding or changing Agent coverage for an app capability, decide whether agent access is safe and meaningfully useful. Do not expose every UI action automatically. If the value or safety is ambiguous, ask the user before adding it. If coverage is clearly warranted or explicitly requested, add or update commands in `commands.json`, implement and advertise them on each platform where the feature exists (otherwise return `not_supported`), and add a policy case if it introduces a new scope. Preserve pairing, scopes, sensitive-action approvals, and platform permissions; update CLI/MCP coverage, relevant Skills, the integration guide, and [`../agent/CHANGELOG.md`](../agent/CHANGELOG.md) as needed. If safe agent access is not feasible, explain it and get user direction instead of silently omitting or bypassing it.

Keyboard shortcut configuration is an agreed exception on both platforms: bindings remain
UI-only and are not exposed through `settings.get`, `settings.set`, CLI, or MCP. Agents use
capture and recording commands directly without reserving or changing the user's keyboard
bindings. An unassigned Stop Recording shortcut does not disable `recording.stop`.
Studio Recording has a separate optional UI shortcut, unassigned by default. Agents continue
to start editable recordings with `recording.startVideo studio=true`; no shortcut is required.

New native Studio recordings use v4. As with v1, `studio.project.get` exposes the recording's
effective settings at the top level, `studio.project.edit` accepts source edits, and zoom and
caption commands target that recording. Keep the returned revision: it covers the whole
manifest, not the mirrored settings. See [single-recording limits](../../docs/agent-integration.md#assemble-a-studio-timeline)
before using these commands on an edited timeline.

On single-source Studio projects, `studio.project.edit` accepts `kind: "magnify"` in `patch.overlays.annotations`. Preserve the rest of the array, use clip-source seconds and normalized positions, and give `diameter` as a share of the shorter frame side, not screenshot pixels. Existing scope and revision checks apply. Global annotation edits remain unsupported on multi-clip timelines.

On macOS and Windows, `studio.timeline.*` assembles a sequential lane without driving its editor.
The CLI and MCP use the contract's `platforms` field; check `session.hello.commands` for live support.
`studio.timeline.get` is read-only (including on v1). Import/insert/move/split/trim/transition/remove need `edit`;
`studio.timeline.record` needs `record` **and** its `additionalScopes: ["edit"]`. Agents cannot use
the import command to read arbitrary files. Import and recording recheck access and both optimistic
concurrency tokens at commit. Removing a clip never deletes source media. See the
[timeline command reference](../../docs/agent-integration.md#assemble-a-studio-timeline).
`studio.timeline.audio` needs `edit` and both tokens. It edits original clip mutes, gain and silences,
or moves, trims, mutes, adjusts or removes an existing narration, and with `studio.voiceCleanup.v1`
sets on-device voice cleanup without changing media. Recording and importing
narration are UI-only. Discovery returns narration IDs and timing without offering access to input devices or files.
Studio music is UI-only: discovery leaves music clips out and `studio.timeline.audio` answers `not_found` for them.
Finished-video caption generation, import, review and output selection are also UI-only. Existing
`studio.captions.*` operations remain source-scoped. `studio.export` respects the selected track
and returns `conflict` if it would draw finished captions that need review after an audio change.
`studio.annotation.media.add` needs `edit` and both tokens. It copies an image or video, under the
same path rules as `studio.timeline.import`, into the project as a muted, timed annotation on one clip,
and rechecks access, both tokens and the file before it commits. Wrong formats are refused, not converted.
Audible overlays are not available to agents. See the
[overlay command reference](../../docs/agent-integration.md#add-an-image-or-video-overlay).
On a single-source project, `studio.project.edit` can later change or remove the annotation while
preserving the whole `overlays.annotations` array and its `mediaSourceId`; multi-clip media
annotations are edited in Studio.

`studio.plan.*` plans a Studio video as an ordered list of segments, each recorded or imported as
takes, on macOS and Windows. Reading a plan or its templates needs `read`; planning, choosing a
take, importing a take, and saving or importing a template need `edit`. Deleting a take or a saved
template needs `delete` and in-app approval; exporting a template needs `export`.
`studio.plan.segment.record` needs `record` **and** `edit`, like `studio.timeline.record`. A
segment's capture intent is for the in-app guided recorder; agents pass their own target from
`capture.targets`. Window recordings in the guided recorder always ask the user to choose;
legacy window-name hints are retained but ignored. See [Plan a Studio video](../../docs/agent-integration.md#plan-a-studio-video).

The `recentCapturesLimit` automation setting controls how many saved captures and Studio drafts
the macOS menu bar and Windows tray Recent popover displays. It is readable and writable on both
platforms, defaults to 10, and accepts whole numbers from 5 through 30. The apps retain up to 30
captures so lowering the setting does not discard hidden recent history.

`app.open window=guide` opens the offline illustrated Guide on either platform. Optional
`guideTopic` selects `capture`, `editor`, `recording`, `studio`, `library`, `agents`, or `help`,
including in an already-open Guide. It is valid only with `window=guide`; invalid topics,
null, and use with another window return `invalid_params` before a window changes.
Omission preserves the current selection, or defaults to Capture for a new window.
Guide results retain `opened: "guide"` and add `guideTopic` with the selected topic.
This read-scoped navigation does not start captures or change settings.

Autonomous capture commands use ephemeral target IDs from `capture.targets`; refresh them after app restarts. Region rectangles are display-local physical pixels with a top-left origin. For screenshots and video/GIF recordings, `mode=windowArea` opts into a fixed crop of the selected window's visible bounds on the display with the largest overlap. The crop is clipped to that display and does not follow the window; unrelated windows and overlays inside the bounds may appear. `mode=window` captures only the selected window for screenshots and recordings on both platforms. Separate dialogs or menus may be omitted. On Windows, if a window area's display changes before a recording starts, the start fails with `conflict` instead of recording a shifted region. `windowArea` is not accepted for OCR or scrolling capture. Window-area results report `windowArea: {displayId, region, fixed, clipped}`, with `region` in display-local physical pixels. Annotation bounds and point lists are source-image pixels from the top left. `editor.annotate`, `editor.trim`, and `editor.saveFrame` always save a new library item and must not overwrite or delete their source. Media times are seconds from the start; GIF frame indexes are zero-based. Optimistic Studio edits that lose a race return `conflict`, not `busy`.

For `editor.annotate`, shapes (`rectangle`, `ellipse`, `star`, `triangle`, `diamond`, `polygon`, `heart`, `checkmark`, `xmark`) fill their `bounds`. `starPoints` (4–12, default 5) and `starInnerRatio` (0.2–0.9, default 0.45) are exclusive to `star`, `polygonSides` (5–12, default 6) to `polygon`, and `cornerRadius` rounds a rectangle (default 0, clamped to half its shorter side). `checkmark` and `xmark` are open strokes and ignore `fillColor`. Outlines match [`shared/screenshot/fixtures/shapes`](../screenshot/fixtures/shapes/shapes.json).

For shapes, arrows and lines, `editor.annotate`, `screenshot.style.save`/`.get` (`marks`), Studio annotations and `canvas.markDefaults` (`arrow`, `line`, `shape`) accept `strokeGradient`. Closed shapes also accept `fillGradient`. Both take `start` and `end` (`#RRGGBB`) and optional `angle` (0–360 degrees clockwise before mark rotation). Omit the angle to follow the diagonal or tail to tip. Explicit gradients override the corresponding solid RGB and stroke preset, not opacity. `style` (`lagoon`, `berry`, `sunrise`) remains a shortcut for stroke gradients. Studio `fill` overrides that preset, not an explicit `strokeGradient`. Use `null` to remove an override in a defaults patch.

For `editor.annotate`, `magnify` uses square in-image `bounds` at least one pixel wide. Their center is the focus. Optional `zoom` (1–5, default 2) and `glassOptics` (boolean, default `true`) are exclusive to `magnify`. The lens samples the source, not other annotations, and applies all redactions as drawn (blurred, pixelated, or solid) before sampling. No additional scope is required.

For `editor.annotate`, `image` requires `imagePath` and positive `bounds` fully inside the screenshot before rotation. Use an absolute path to a regular still PNG, JPEG or WebP directly in a configured capture folder or on the Library/Recent allowlist. Links and arbitrary paths are rejected. Limit each file to 128 MiB; distinct overlays share a 32-megapixel budget and must fit the device's image limits. A repeated source is decoded once. Unavailable or invalid inputs fail the whole edit before publishing a copy. No picker, clipboard, implicit capture or open draft is involved.

An image fills its bounds after orientation correction. `rotationDegrees` rotates clockwise about the center (−180 to 180, default 0); overflow is clipped. `cornerRadius` is 0–100 px (default 0, rendered at most half the shorter side). `dropShadow` accepts `enabled` (default false), `blur` (0–100 px, default 4), `opacity` (0–1, default 0.35) and `offsetX`/`offsetY` (−100 to 100 px, default 2 each, positive right/down). Top-level `opacity` (0–1, default 1) fades the image and its shadow together. `shadow` remains pointer-only. `screenshot.style.save` and `.get` use `style.marks.image` for `opacity`, `cornerRadius` and `dropShadow` only, never source, bounds or rotation.

For `editor.annotate`, a `callout` requires nonblank `text`, body `bounds`, and exactly one `points` entry for the pointer tip. Optional `calloutShape` is `rectangle` (default), `oval`, or `thought`; use `type: "text"` for no callout. Height is a minimum: the body grows to fit wrapped text. The body, outline, and tail or dots must fit inside the image or the command returns `invalid_params`. Optional `pointerWidth`, `cornerRadius` (rectangle only), and `padding` default to 24, 6, and 8 image pixels (range 0–500). Explicit colors and outline width override the [shape's starter theme](../../docs/agent-integration.md). Callout `lineWidth` accepts 0–200 pixels and `fontSize` 1–1000 (default 28). The existing `screenshotEditorDefaultTool` value `callout` opens Text with the Rectangle callout.

`recording.startVideo` and `recording.startGif` use the same screen/region/window/windowArea target parameters, saved recording settings, and bypass interactive pickers and setup UI. Agent-started recordings save without opening a trimmer. Scrolling capture is a start/status/stop/cancel lifecycle; the agent performs the scrolling with its own UI tools, and Tiny Clips only captures and stitches frames.

The interactive screenshot save preference is UI-only. `capture.screenshot` and
`capture.scrolling.stop` always produce persistent files. Changes to the existing screenshot
clipboard or editor settings return `conflict` if they would disable the last screenshot output.

Tiny Clips 3 adds interactive features that are intentionally not Agent commands or settings,
on both platforms: Precision Tools (Pick Color, Measure, QR and barcode results), Pin to Screen,
Freeze before selecting, the recording setup's microphone and GIF length menus, Mark moment and
Clear all marks, chapter review, Demo Kit, and the trimmer's Continue in Studio,
Annotate This Frame and Make GIF from Selection. The GIF editor's Fit to size and crop controls,
and the video editor's Sharp text and Smooth motion quality modes, are also UI-only. `editor.trim`
can choose a video's or GIF's output time range with `start` and `end`, but does not apply those
editor adjustments. Marked moments stay readable in `studio.project.get`; Studio highlights have
their own `studio.highlight.*` commands. See the [integration guide](../../docs/agent-integration.md)
for the agent alternatives before adding coverage for any of them.

Video/Studio starts on macOS and Windows additionally accept optional `microphone` and `camera` booleans. Omitted values use saved preferences; `false` prevents device capture for this recording only. `true` requires both the saved device opt-in and existing OS permission, otherwise `permission_required`; no permission prompt or preference write occurs. Choices survive countdown, Studio fallback, and restart, with authorization rechecked before capture starts again. `recording.status` reports effective capture as `microphone` and `camera`; Windows also returns these fields in the start response. macOS schedules startup/countdown asynchronously, so poll status; its optional `error: {code, message}` reports startup/device failures and clears at the next recording setup or restart. It also reports an agent-started take that stopped by itself because its file stopped accepting frames. Its device booleans reflect running sessions, so are false during countdown and startup until a session runs. While a take is paused, `camera` is false until its session runs again, but `microphone` stays true: the microphone stays on and its audio is discarded until the take resumes. System audio is unchanged. GIFs use neither device.

On macOS, resume and restart recheck device opt-ins and OS access for agent-controlled video takes, whether requested from the panel or an agent. If this check fails, the take is preserved and a paused take stays paused.

`editor.open resultFormat=standard` returns `opened: true`, `path` (the absolute file path), and `editor` (the editor kind) on both platforms. Omission retains the original platform-specific result.

On macOS, `editor.open` reuses an already open screenshot editor for the same file. On macOS and Windows, `editor.list` (`read`) lists screenshot sessions with `id`, `path`, `canCloseSafely`, and an optional `reason`. `editor.closeAll` (`edit`) closes only safe screenshot sessions without prompting, returning `closed` IDs and `remaining` session objects. Reasons are `unsavedChanges`, `unsavedCapture`, `saving`, `notReady`, and `busy`. No force-discard option exists; frames grabbed from a video, Studio, and video/GIF trimmers are excluded. On Windows, `path` is `null` while a screenshot exists only as an unsaved temporary file, so temporary paths are never reported.

Style command scopes are consistent across the local Studio and screenshot style catalogs:

| Commands | Scope | Behavior |
|---|---|---|
| `studio.style.list`, `studio.style.get`, `screenshot.style.list`, `screenshot.style.get` | `read` | List or read saved styles. |
| `studio.style.save`, `screenshot.style.save`, `studio.style.apply` | `edit` | Create or replace a style, or apply a Studio style to a project. |
| `studio.style.delete`, `screenshot.style.delete` | `delete` | Delete a style; each deletion requires in-app approval. |

Saving under an existing name returns `conflict` unless `replace: true` is supplied. Replacing a
customized screenshot style also replaces its per-tool settings with the palette. Applying a Studio
style is a project edit; it does not require a separate in-app approval. See the [style command
reference](../../docs/agent-integration.md#styles) for parameters and behavior.

Studio automation uses `studio.projects.list` and `studio.project.get` for discovery, `studio.project.open` to open a project by ID, `studio.project.edit` for validated atomic patches to editable fields, including `overlays.captions` to draw captions into the picture, `studio.zoom.suggest` for read-only proposals, `studio.captions.check`, `studio.captions.fix`, and `studio.captions.import` for captions, `studio.captions.export` for new SRT and WebVTT files, `studio.captions.models` and `studio.captions.generate` for making captions on the device, `studio.export.options` for the resolutions and qualities on offer, `studio.export` for unattended MP4 rendering, `studio.export.audio` for the project's sound alone as a new M4A or WAV file (MP3 on Windows only), and `studio.export.frame` for one finished frame as a new PNG. `studio.highlight.list`, `studio.highlight.set` and `studio.highlight.delete` read and change highlights, named ranges of the finished video in finished-video seconds, and `studio.highlight.export` renders one as a new MP4, or as a GIF of up to 30 seconds fitted under a byte limit. On macOS and Windows, `studio.project.saveCopy` uses export scope to create a portable, unlinked project snapshot in a new folder directly inside the configured video folder, copying imported videos without changing their originals. Project edits use an `expectedModifiedAt` concurrency check, preserve source/identity/bookkeeping fields, and apply to an open editor through its undo history. Studio exports must target a new MP4 directly in the configured video folder. Their `resolution` and `quality` default to the choices last made in Studio's Export popup, which agents can read and set as the `studioExportResolution` and `studioExportQuality` settings. The read-only `studioProjectFolder` setting reports where Studio's Save Project and Save Project As start: a folder chosen in Settings, or `Studio` inside the video folder when default folders are enabled or no custom folder is chosen. Turning default folders off restores the saved custom choice. It does not move drafts, source recordings, exports, or `studio.project.saveCopy` snapshots.
