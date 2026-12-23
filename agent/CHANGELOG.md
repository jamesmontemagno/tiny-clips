# Agent CLI Changelog

All notable changes to the Tiny Clips Agent CLI, MCP server, Agent Plugin, and shared automation contract are documented here.

## Unreleased

### Changed
- Windows now rejects unknown parameters for `studio.style.*` and `screenshot.style.*` commands instead of silently ignoring them, matching macOS validation.
- `studio.project.edit` now documents how agents can edit image and video annotations on single-source projects, including preserving `mediaSourceId` and updating opacity, timing, looping and geometry. It clarifies that the source registry is read-only and multi-clip media annotations are edited in Studio. The shared CLI and MCP schemas expose these fields on both platforms.
- `studio.project.get` and `studio.plan.get` descriptions now say where agents can read marked recording moments (`sources.screen.moments` and `mediaSources[].sources.screen.moments`) and saved Highlights (`plan.segments[].highlights` in `studio.project.get`); `studio.plan.get` does not list Highlights. The integration guide, contract README and Studio Skill now document Tiny Clips 3 features that stay interactive on macOS and Windows: Precision Tools, Pin to Screen, Freeze before selecting, microphone and GIF length menus, Mark moment and Clear all marks, Highlights, chapter review, Demo Kit, and the trimmer's Continue in Studio, Annotate This Frame and Make GIF from Selection, with their agent alternatives. They also explain that `showMouseClickVisualsInVideo` only seeds a new Studio project's click highlights. The Studio Skill now lists the 0.25–10 pointer size range, click and bounce styles, and `calloutShape`. Description-only: no commands, parameters, schemas or scopes changed.
- Clarified that the floating screenshot preview and its settings are UI-only on macOS and Windows. Agent captures still save persistent files without showing the preview or exposing temporary paths. Use `library.preview` to inspect a saved screenshot. No CLI, MCP, plugin, or automation contract changes. (#860)
- `studio.project.edit` on macOS and Windows exposes `overlays.cursor` (`enabled`, `size`, `smoothing`, `hideWhenIdle`, `idleDelay`, `clickBounce`, `clickBounceStyle` of `pop`, `press` or `spring`, and `clickBounceAmount` from 0.1 to 0.8) and `overlays.clicks` (`style` of `ring`, `ripple`, `pulse`, `target`, `burst` or `confetti`, color, size, stroke width, opacity, duration and visibility) through CLI and MCP. Pointer `size` accepts 0.25 to 10. Pointer controls require a separately recorded pointer. Same `edit` scope and revision checks.
- Clarified that **Replace Image** and its privacy review are UI-only on macOS and Windows. Agents cannot replace, approve, or export an open screenshot draft. `editor.annotate` still works from a saved image. No CLI, MCP, plugin, or automation contract changes. (#837)
- Clarified that **Find name or phrase** is interactive only on macOS and Windows. Agents cannot submit a search phrase or read its matches. To cover known regions, use `editor.annotate` with source-image pixel bounds and `redactionStyle: "solid"`. No commands, parameters, or scopes changed. (#838)
- New Studio recordings use v4 on macOS and Windows. `studio.project.get` and `studio.project.edit`, zoom suggestions and source captions still work on a single native take. Edits preserve the timeline and use the full project's revision. No new scopes or parameters.
- `studio.export` honors the Studio v4 finished-caption track. If it would draw captions that need review after an audio change, it returns `conflict` instead of exporting stale text. Caption commands still target source recordings.
- `recording.startGif` takes are no longer silently truncated on macOS or Windows: each runs until `recording.stop` or until it reaches its GIF capacity (at most 900 frames and 1/16 of memory up to 1 GiB), when it stops by itself exactly as if stopped. A take too large for even one frame fails to start with an error. No parameters changed; agents still cannot choose the app's 5 s or 10 s lengths.

### Added
- `studio.project.edit` accepts `fadeIn` and `fadeOut` on Studio annotations on macOS and Windows: seconds (0 to 3) over which an annotation eases in after `start` and out before `end`. When they add up to more than the annotation's length, both shrink to fit. They are ignored on `redact`, and `studio.project.get` returns them. `canvas.markDefaults.fadeIn` and `fadeOut` set the fades new annotations made in Studio start with, and Studio styles carry them in their `marks` section through `studio.style.get`, `studio.style.save` and `studio.style.apply`. The CLI and MCP schemas expose both. Same `edit` scope and revision checks.
- `settings.get` and `settings.set` accept `studioShowClickHighlights` on macOS and Windows: whether a new Studio project, including one from an agent's Studio recording, starts with click highlights on. It is the **Click highlights** toggle in Studio recording setup and never draws rings into a video. Until it is set, it follows `showMouseClickVisualsInVideo`, which no longer seeds Studio projects once it is.
- Studio styles carry a `pointer` part on macOS and Windows: the look of the pointer Studio draws (`overlays.cursor` without `enabled`: `size` 0.25 to 10, `smoothing` 0 to 1, `hideWhenIdle`, `idleDelay` 0.5 to 10, `clickBounce`, `clickBounceStyle` of `pop`, `press` or `spring`, and `clickBounceAmount` 0.1 to 0.8). `studio.style.get` returns it, `studio.style.save` accepts it in `style` (with these ranges in the CLI and MCP schema) and captures it from `projectId`, and `studio.style.apply` takes a `pointer` section, applied by default and reported as skipped with reason `multiClip` on a multi-clip project. Applying never turns the pointer on or off. Style files stay version 1; older apps ignore the part.
- `studio.timeline.audio` accepts `voiceCleanup` (a clip's microphone or a narration) and `systemCleanup` (a clip's computer or mixed audio), partial `{reduceNoise, noiseStrength, levelVoice, levelStrength}` objects for on-device Studio voice cleanup on macOS and Windows. `studio.timeline.get` reports them. The CLI and MCP bridge refuse these fields for apps that do not advertise `studio.voiceCleanup.v1`. Same `edit` scope and revision checks. (#855)
- `studio.annotation.media.add` adds a muted image or video annotation to one Studio clip on macOS and Windows, as one undoable edit. It needs `edit` scope and both revision tokens, and takes `clipId`, `kind` (`image` or `video`), `path`, and optional `start`, `end`, `attach`, `x`, `y`, `width`, `opacity`, `mediaStart` and `mediaLoop`. `path` follows the `studio.timeline.import` rules: a regular file directly in a configured capture folder or from `library.list`. Images are PNG, JPEG or WebP (HEIC/HEIF on macOS too); videos are MP4, M4V or MOV. Unsupported or damaged files are refused, never converted. The file is copied into the project, which moves to Studio format v4, and access, tokens and the file are checked again before the edit commits. Audible overlays are not available. The CLI and MCP give it the two-hour media deadline. (#857)
- `studio.project.edit` accepts the `line` and `pointer` annotation kinds on macOS and Windows, with `pointerStyle` (`arrow`, `hand` or `text`) for pointers, `calloutShape` (`rectangle`, `oval` or `thought`) for callouts, and `fillOpacity` on `text`, `pointer` and `line`. `shadow` also applies to pointers. Same `edit` scope and revision checks.
- `studio.export` takes an optional `segmentId` to render one included, recorded plan step as its own MP4, without transitions into or out of other steps and without changing the project or its export list. `includeNarration` adds narration that overlaps the step. `captions: false` leaves out finished captions, which otherwise return `conflict` because they were reviewed for the whole movie. Same `export` scope. (#842)
- `studio.style.list`, `studio.style.get`, `studio.style.save`, `studio.style.apply` and `studio.style.delete` manage Studio styles and apply one to a project in a single undoable edit. `studio.style.save` can start from a project's current look or from a screenshot style. `studio.style.apply` applies the `background`, `frame`, `screen`, `camera`, `marks`, `clicks`, `pointer` and `captions` sections you choose and reports what it skipped. `delete` needs the `delete` scope and in-app approval.
- `screenshot.style.list`, `screenshot.style.get`, `screenshot.style.save` and `screenshot.style.delete` manage saved screenshot styles from a palette of canvas and mark colors. `delete` needs the `delete` scope and in-app approval.
- `studio.project.edit` accepts `canvas.markDefaults`, the colors new Studio annotations start with, including `line`, `pointer` (`fill`, `fillOpacity`) and the `calloutShape` of new callouts. Studio styles carry the click highlight `style` in their `clicks` section.
- Stable Agent releases publish Tiny Clips to the official MCP Registry as `io.github.jamesmontemagno/tinyclips`. The listing installs the local macOS and Windows MCP server from NuGet; existing Agent Control and pairing requirements still apply.

## 0.6.0 - 2026-12-17

### Added
- `editor.annotate` accepts the new screenshot shapes `star`, `triangle`, `diamond`, `polygon`, `heart`, `checkmark`, and `xmark` on macOS and Windows, alongside `rectangle` and `ellipse`. Stars take `starPoints` (4–12) and `starInnerRatio` (0.2–0.9), polygons take `polygonSides` (5–12), and rectangles now accept `cornerRadius`. `screenshotEditorDefaultTool` accepts `shape`.
- `studio.project.edit` accepts the same shapes as timed Studio annotations, with `starPoints`, `starInnerRatio`, and `polygonSides`. Checkmarks and x marks are open strokes and ignore `shapeFill`.
- `studio.project.edit` accepts `fillOpacity` (0–1, clamped when drawn) on `text` annotations to make the box behind the text see-through on macOS and Windows. It is rejected on other kinds and when it isn't a number.

## 0.5.0 - 2026-12-15

### Added
- Nightly prereleases of the CLI on NuGet.org (`dotnet tool install -g TinyClips --prerelease`, versions like `X.Y.Z-nightly.yyyyMMddHHmm`), published only when the CLI, MCP server, plugin, or contract changed. The `agent-nightly` release links the newest one. The contract is unchanged; to drive a Tiny Clips Nightly app, set `TINYCLIPS_AUTOMATION_ENDPOINT` and a pairing of its own, as described in the [agent integration guide](../docs/agent-integration.md#use-a-nightly-app-with-the-cli). (#790)
- Live `commands --supported` and read-only `doctor [--command ...]` / `tinyclips_doctor` diagnostics, without exposing credentials or claiming unknown grants/device permissions.
- Library filename/date filters (dates compared to 100 ns; `null` filters rejected) and best-effort cursor pagination on both apps, with `library.query.v1` capability preflight to prevent older apps silently ignoring new arguments.
- Explicit `library.preview` / `tinyclips_library_preview` for bounded saved-screenshot PNGs with `export` scope. Capture/list results remain metadata-only; MCP sends one image plus scale metadata, while CLI returns base64 JSON.
- Structured MCP results and core output schemas, preserving existing text and legacy-protocol compatibility.
- `studio.project.edit` supports timed `magnify` annotations on single-source macOS and Windows projects, with `zoom`, `diameter` (share of the shorter frame side), and `glassOptics`. Multi-clip annotation editing remains native-only.
- `editor.annotate` supports `magnify` on macOS and Windows through the CLI and MCP. Give a lens square bounds in image pixels, a `zoom` factor (1–5), and optional `glassOptics`. `magnify` is also a screenshot editor default-tool choice.
- On macOS and Windows, `studio.timeline.get` includes original audio and narrations. `studio.timeline.audio` edits mutes, volume, original-audio silences and narration timing, or removes narration from the mix. It requires `edit` and both revision tokens. Recording and importing narration remain user actions in Studio.

### Changed
- Updated all five Skills for live discovery, least-privilege diagnostics, pagination, consent-aware redacted previews, recording correlation, and progressive Studio references including template inspection. Manual launch examples use the installed plugin's version pin instead of stale sample versions.
- Clarified that the renamed macOS **Confirm region selection** setting applies only to interactive selections. CLI and MCP capture and recording commands still use explicit pixel rectangles without waiting for Return. (#771)
- On macOS, `recording.status` keeps reporting `microphone: true` while a video recording is paused. The microphone now stays on through a pause, with its audio discarded, because restarting it after a long pause could break the recording; `camera` is still false while paused. If a recording's file stops accepting frames, the recording now stops by itself, and an agent-started take reports it in the status `error`. No command, parameter, or scope changed.

### Fixed
- On macOS and Windows, `recording.status.error` reports screen and Studio save failures, even when the screen video was kept separately. It distinguishes a saved camera video from a temporary camera file without revealing local paths. On Windows, only Studio records a separate camera file, and an automatic stop now reports `processing` during recovery instead of returning `idle` before the result is ready. (#796)
- On macOS, Agent Control stays responsive while a recording save error is open. After `recording.stop`, CLI and MCP callers can poll `recording.status` until `state` is `idle` and check `error` for failures saving an agent-started video or Studio recording. Writer errors and recovery notes omit local file paths. (#778)

## 0.4.1 - 2026-12-09

### Fixed
- The Agent Plugin now pins its matching TinyClips CLI version for `dnx` instead of reusing an older cached release. The MCP launch pin, CLI package, and MCP registry versions are synchronized by the version-bump script and checked before releases; the marketplace independently stays pinned to the latest published plugin. Configured NuGet feeds remain unchanged; a missing pinned version fails resolution instead of silently running an older CLI.
- The marketplace now points to the latest published stable plugin by commit SHA; a bootstrap workflow refreshes its initial pin onto the default branch, and future stable releases use their release tag and exact commit SHA. The Agent release workflow opens its marketplace update PR only after NuGet publication, and repository settings register the marketplace for Copilot CLI without auto-installing or enabling its local-app MCP server.

## 0.4.0 - 2026-12-08

### Added
- `editor.annotate` supports rectangle, oval, and thought-bubble screenshot callouts on macOS and Windows. Set `calloutShape` on a `callout` annotation; omitting it gives a rectangle. Rectangle and oval default to a solid red fill (`#E5342E`) with white text; a thought bubble is a white cloud with a red outline and dark text. Explicit colors still override. The `callout` default-tool setting opens Text with Rectangle selected.
- Fourteen `studio.plan.*` commands plan a Studio video and record it segment by segment. `studio.plan.get`, `studio.plan.next`, `studio.plan.template.list` and `studio.plan.template.get` need `read`. `studio.plan.create` (blank, from a template, or for an existing project), `studio.plan.edit` (ordered `add`, `update`, `move`, `remove`, `setInclusion` and `applyTemplate` ops), `studio.plan.take.select`, `studio.plan.segment.import`, `studio.plan.template.save` and `studio.plan.template.import` need `edit`. `studio.plan.segment.record` needs `record` and `edit`. `studio.plan.template.export` needs `export`. `studio.plan.take.delete` and `studio.plan.template.delete` need `delete` and in-app approval. Every project change takes the read tokens and is one undo step in an open editor; built-in templates are read-only.
  - After a segment recording, `recording.status` reports `studioTake` with `segmentId` and `takeId`. `studio.export` refuses a plan with nothing recorded.
  - The CLI and MCP expose the commands from the shared contract. `studio.plan.create` and `studio.plan.segment.import` get the CLI's 2-hour media deadline because they can copy media; `studio.plan.segment.record` keeps the normal request deadline, like `studio.timeline.record`.
  - The **How do you want to start?** question and its **Ask how to start Studio** setting are UI-only; `recording.startVideo` with `studio: true` still starts directly.
  - A segment's `capture.mode` accepts `camera` (in `studio.plan.edit` ops and in templates): the in-app guided recorder records only the camera and microphone after the user confirms the devices, and display, window and region are ignored. It lands as a plain video take on macOS and Windows. `studio.plan.segment.record` never opens that recorder; it records the target the agent passes, and an agent can attach a camera take with `studio.plan.segment.import`. There is no new command or scope. An older reader treats `camera` as `ask`.
- `studio.timeline.transition` sets or clears a join using the incoming clip's ID and the current revision. `studio.timeline.get` reports the transition and its effective time range. The CLI and MCP expose the same choices as Studio.
- On macOS and Windows, the CLI and MCP can inspect a Studio timeline, import a Library video or recording, duplicate, move, split, trim or remove a clip, and record another take at a project position. Timeline edits use the open editor's undo history and require the revision the agent read. Recording into a project needs both `record` and `edit`.
- `editor.annotate` accepts `type: "pointer"` for an editable cursor annotation with `pointerStyle` (`arrow`, `hand`, `text`), `fillColor`, stroke `color`, `lineWidth`, `opacity`, and `shadow`. `screenshotEditorDefaultTool` accepts `pointer`.
- `capture.screenshot`, `recording.startVideo`, and `recording.startGif` support explicit `mode=windowArea` for a fixed, display-clipped screen region matching a window's visible bounds. Results include the resolved display-local rectangle; OCR and scrolling targets remain unchanged. On Windows, a window-area recording start fails with `conflict` if the display changed after the target was resolved. macOS `mode=window` recordings continue to record the window's display region and can include overlays.
- Added a dedicated Agent CLI changelog and release-note workflow.

### Changed
- Clarified that keyboard-driven region selection, mouse-drag confirmation, and the instruction-visibility preference are UI-only. Agent capture and recording commands continue to accept explicit region rectangles; no Agent API, CLI, or MCP behavior changed.
- The Basic video template now uses camera-only capture and layout for its Intro and Outro. Guided window recordings always ask the user to choose a window; existing `capture.window` hints remain in plans but are ignored. Agent recordings still use the target explicitly passed to `studio.plan.segment.record`.
- `studio.plan.segment.record` shows the segment's script in the teleprompter for that recording even when the teleprompter setting is off, matching in-app plan recordings. No new scope is required.
- `studio.project.get` and `studio.project.edit` expose the project-wide `canvas.size` in pixels through the existing CLI and MCP tools. New projects default to 1920 × 1080; `null` restores source sizing. No new scope is required.
- The Studio built-in template catalog is now `builtin:basic-video` (Intro, Demo Recording, Outro), `builtin:tutorial` and `builtin:feature-announcement`. Hiding or restoring built-ins affects only the app's pickers, not agent listing or access. Template visibility, collapsing editor controls and the timeline, and the plan pane width remain UI-only, with no new commands or scopes.
- Studio annotation copy/paste is UI-only; Agent Control does not access the system clipboard, and existing direct annotation-editing commands are unchanged.
- On macOS and Windows, `studio.timeline.get` sources report `takeProjectId` for a recorded take, `studio.projects.list` entries report `takeOf { projectId, name }` for the take's separate draft, and after a `studio.timeline.record` take finishes `recording.status` reports `studioTake { takeProjectId, inserted }`. These read-only links add no scopes or delete authority.
- Clarified that screenshot annotation selection and right-click deselection are interactive-editor-only; agents specify annotation styles directly.
- The interactive screenshot save preference remains UI-only; agent screenshot and scrolling-capture commands continue to save persistent files. Screenshot clipboard/editor setting changes that would leave no output return `conflict`.
- Contributor instructions now require Agent API coverage to be evaluated case by case, not added automatically to every app capability.

### Removed
- The `library.upload` command and the `upload` scope were removed from the contract, CLI, and MCP server along with in-app uploading. New `library.export` (scope `export`) copies a saved capture to a new file directly inside a configured screenshot, video, or GIF folder, keeping its extension and never overwriting; it returns `path` and `outputPath`. The contract lists `upload` under new `retiredScopes`: apps pair older clients that still request it without that scope, and `tinyclips pair --scopes` warns and drops it. Sensitive scopes are now `delete` and `discard`.

## 0.3.0 - 2026-11-22

### Added
- Added `studio.project.open`, `studio.project.openFolder`, `studio.project.delete`, and `studio.project.saveCopy` workflows for discovering, opening, organizing, deleting, and copying portable Studio projects.
- Studio project discovery now identifies readable and unreadable Library entries, including IDs for damaged projects that agents can safely target for deletion.
- Added `app.open window=guide guideTopic=...` for opening or switching the in-app Guide to Capture, Editor, Recording, Studio, Library, Agents, or Help.
- `editor.open` now supports opening MP4 and MOV files in Studio and a cross-platform standard result format.
- Video and Studio recording starts accept per-take `microphone` and `camera` choices that require the user's existing opt-in and OS permission.
- Recording status now reports effective microphone and camera capture, including macOS startup errors for asynchronous device setup.
- Studio project edits now cover project speed ranges and the Agent release workflow now supports an isolated version-bump pull request before tag publication.

### Changed
- Agent CLI and MCP requests use the longer two-hour media deadline for Studio portable project copies as well as exports and trims.
- Shortcut configuration remains UI-only; capture and recording agents continue to use direct commands without reserving or changing system-wide keys.

## 0.2.0 - 2026-11-15

### Added
- Added macOS-only `notifications.status`, `notifications.requestPermission`, and `notifications.openSettings` commands that preserve user notification and OS permission choices.
- Added macOS-only `editor.list` and `editor.closeAll` commands for reviewing open screenshot editors and closing only sessions with no unsaved work.
- Added Studio caption commands for checks, safe fixes, SRT/WebVTT import and export, and on-device speech model discovery and generation.
- Added `studio.export.options` and resolution/quality choices for unattended Studio exports, plus the `studioExportResolution` and `studioExportQuality` settings.
- Expanded Studio project edits to cover annotations and export-safe caption settings.
- The CLI and MCP server now advertise only commands supported on the current platform.

### Changed
- Pairing now presents the requested scopes as checkboxes and can be revised in Settings without re-pairing.
- Agent Plugin setup now recommends Copilot CLI and VS Code plugin installation and retains a manual MCP path for other agents.
- Scope changes take effect immediately, and removed scopes invalidate pending sensitive requests.
- Shared automation documentation and SDK tooling now treat Pro gating as a non-agent feature; supporter purchase remains user-controlled.

## 0.1.0 - 2026-11-03

### Added
- Added the cross-platform .NET 10 Agent CLI and stdio MCP server, packaged as the `TinyClips` NuGet tool for `dnx` and global-tool installation.
- Added opt-in pairing, scoped permissions, local audit logging, token storage, app-specific approval, and revoke support for Agent Control.
- Added CLI and MCP commands for status, pairing, capture targets and screenshots, OCR, targeted video/GIF recording, scrolling captures, screenshot and media editing, library access, settings, and Studio projects.
- Added the repository-root Agent Plugin with setup, capture, recording, library, and Studio Skills.
- Added shared contract-driven schemas, fake-app policy tests, package smoke tests, and a cross-platform Agent CLI CI matrix for Linux, Windows, macOS Apple silicon, and macOS Intel.
- Added the separate `agent-v*` release workflow with NuGet Trusted Publishing and portable plugin packaging.
