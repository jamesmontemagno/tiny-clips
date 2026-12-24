---
name: tinyclips-record-demo
description: Record a screen demo video, GIF, or Studio project with Tiny Clips, then trim or edit it. Use when the user wants a screen recording, demo, or GIF of a workflow.
---

# Record a demo

Needs `record` to record, `read` for status, `capture` for target discovery, `edit` to edit or insert Studio takes, and `discard` to throw a take away. Prefer connected MCP tools; `tinyclips_status` (`tinyclips status`) returns live `commands` and optional `features`. The listed tools alone do not prove app support.

1. `tinyclips recording.status` must be `idle`; otherwise ask before stopping the current recording.
2. Start:
   - Video: `tinyclips recording.startVideo`
   - Studio project (zooms, backgrounds, cursor effects): `tinyclips recording.startVideo studio=true`
   - Another take for an existing project:    check for `studio.timeline.record` in `tinyclips_status.commands` (CLI: `tinyclips status`). Use `studio.timeline.get` first, then pass `projectId`, `expectedModifiedAt`, `expectedRevision` and optionally `projectTime` (edited output seconds; omitted means append). Needs **both `record` and `edit`**. Use the same target/device options as a video start, not a second recording workflow.
   - A segment of a planned Studio project: use `studio.plan.next` (or `studio.plan.get`) for the `segmentId` and tokens, then `studio.plan.segment.record` with them and a target from `capture.targets`. Needs **both `record` and `edit`**. The segment's recording intent sets the microphone and camera defaults for this take only; pass `microphone` or `camera` to override them.
   - GIF: `tinyclips recording.startGif` (keep GIFs short: a take stops by itself at its frame and memory limit, so check `recording.status` before calling stop)
   To target autonomously, pass the same `mode`, `displayId`, `windowId`, and `region` parameters used by `capture.screenshot` (use `tinyclips call ... --params '<JSON>'`). Use `mode=window` for isolated window content on both platforms or `mode=windowArea` for a fixed, display-clipped crop that can include visible overlays; the start response reports the resolved rectangle. Targeted recording skips the picker and setup window, and uses saved recording settings, including any configured countdown. Refresh IDs from `capture.targets` first.
   On macOS and Windows, add `microphone=false camera=false` to video or Studio starts for a screen-only take; this prevents source capture without changing saved preferences or needing `settings` scope. Omitted values use saved choices. `true` requires the user's existing Tiny Clips device opt-in AND already-granted OS device permission; do not enable saved settings or request consent as a workaround. Check effective `microphone`/`camera` in recording status (also in Windows start results). macOS schedules startup/countdown asynchronously; `started: true` alone does not confirm device startup. Poll status and inspect its optional `error` for startup/device failures. System audio is separate and unchanged. GIFs capture neither device. Agents cannot choose the microphone device, a GIF length, or mark moments during a take; those are in-app recording controls.
3. Perform or wait for the demo steps. Poll `tinyclips recording.status` instead of sleeping blindly.
4. Pause/resume with `tinyclips recording.togglePause`; finish with `tinyclips recording.stop`. On macOS, a `permission_required` response to resume or restart leaves the current take intact. Agent-started recordings save directly without opening a trimmer.
5. Wait for `recording.status` to be idle and not busy and inspect its optional `error`. Prefer a returned capture path or Studio take/project ID. If none is provided, require `library.query.v1` and query `library.list kind=video since=<start-time-with-timezone>` (or `kind=gif`), paging as needed and checking candidate names/timestamps. A newest `limit=1` item is **not** a recording correlation ID; concurrent captures or unrelated imports can be newer. Ask when candidates remain ambiguous.
   For a take recorded into a project, wait until `recording.status` is idle and not busy; check its optional `error`, then read `studio.timeline.get` again. The destination is checked again before insertion. A conflicting finished recording remains a separate draft; never discard it to resolve a conflict. For a plan segment, `studioTake` also reports `segmentId` and `takeId`; read `studio.plan.get` to see the new active take.
6. Trim without a window: `tinyclips call editor.trim --params '{"path":"<file>","start":1.5,"end":8}'` (video or GIF; add `"removeAudio":true` for silent video). This selects the output time range, not a crop or fit adjustment. Save a still: `tinyclips call editor.saveFrame --params '{"path":"<file>","time":3.2}'` (GIFs also accept `"frame":<index>`). Both need scope `edit` and save new files; the original stays. To edit interactively, use `tinyclips editor.open path="<file>"`; add `studio=true` to open a library MP4 or MOV directly in Studio. GIF editor Fit to size and crop controls, and video editor Sharp text and Smooth motion quality modes, are UI-only.

For a machine-readable `editor.open` result, pass `resultFormat=standard`: `opened` is a boolean and `path` is the opened file on either OS.

Restarting (`recording.restart`) or discarding (`recording.discard`) deletes the take. The app asks the user to approve them; if they decline you get `approval_denied`. Don't retry.

A lost connection/timeout after start, stop, or an edit can mean it already happened. Inspect status or project state before any further mutation; never retry blindly. Existing stop calls do not require a separate capability preflight, so failure of diagnostics must not stop you from saving an already-owned take.
