---
name: tinyclips-studio
description: Inspect, edit, suggest zooms for, and export Tiny Clips Studio projects without driving timeline UI. Use for agent-assisted video polish.
---

# Edit a Tiny Clips Studio project

Prefer connected MCP tools; replace dots with underscores and prepend `tinyclips_` to the CLI command names below. Check `tinyclips_status` (`tinyclips status`) for live command support. If setup fails, use tinyclips-setup. Needs `read` to inspect, `edit` to change a project, `export` to export, and both `record` and `edit` for an inserted take.

## Safe editing loop

1. Discover with `studio.projects.list` and use a returned `projectId`. Do not guess IDs or project-file paths. Inspect `isReadable`; unreadable projects cannot be edited.
2. Read `studio.project.get`; for multi-clip work also read `studio.timeline.get`, or `studio.plan.get` for planned videos. Preserve `modifiedAt` and opaque `revision`.
3. Send both `expectedModifiedAt` and `expectedRevision` on mutations. Refresh them after each successful edit. Objects merge, but supplied arrays replace whole arrays: preserve entries you are not changing. On `conflict`, re-read and reconcile; never overwrite or retry blindly.
4. Keep time domains explicit: source seconds for clip trims, silences, and annotations; edited project seconds for insertion and narration placement. Use normalized positions for Studio annotations, not screenshot pixels. Global annotation/caption/zoom edits are not supported on multi-clip projects; use their supported timeline operations.
5. Inspect the result. Read `studio.export.options`, then export to a **new** MP4 directly inside `settings.get key=videoFolder`. Never overwrite sources or save inside project/source folders. For a long render, start it with `studio.export.start` and poll `studio.export.status` until the job is `succeeded`, `failed`, or `cancelled` instead of holding one `studio.export` request open. `studio.project.saveCopy` exports a portable snapshot, not an ongoing linked destination.

## Load details only for the workflow needed

- [Single-source editing, annotations, captions, and export](references/workflows.md#single-source-editing-annotations-captions-and-export): patch examples, pointer bounce and click rings, solid redactions, lenses, caption timing/model-download consent, export sizes and deadlines.
- [Assemble clips](references/workflows.md#assemble-clips): imports, transitions, audio, narration limits, muted image and video overlays, and recording into a timeline.
- [Plan a video](references/workflows.md#plan-a-video): segments, takes, and templates. Use `studio.plan.template.list`, then `studio.plan.template.get` to inspect the chosen template before creating or modifying a plan.
- [Highlights](references/workflows.md#highlights): name a range of the finished video and export it as an MP4 or a GIF fitted under a byte limit.
- [Styles](references/workflows.md#styles): list, create and apply Studio styles, and start one from a screenshot style, so a video and its screenshots share brand colors.

Do not delete a project, take, template, or style unless explicitly requested; these need `delete` and in-app approval. Removing a timeline clip is not source deletion. Narration recording/import is UI-only. Never enable devices or download speech models without the user's appropriate consent. Follow tinyclips-record-demo for capture/status/stop and leave someone else's recording alone.
