---
name: tinyclips-library
description: Find, open, copy, export, or delete Tiny Clips captures. Use when the user asks about recent screenshots, recordings, GIFs, or sharing them.
---

# Manage captures

Prefer the connected MCP tools (`tinyclips_library_list`, `tinyclips_library_preview`, etc.); the CLI examples use the same parameter names. Start with `tinyclips_status` or `tinyclips status` for live support. Metadata needs `read`; a metadata grant does not grant screenshot pixels.

## Find older captures

Require `library.query.v1` in the status `features` before adding `query`, `since`, `before`, or `cursor`. The bridge refuses older apps rather than silently ignoring filters.

```text
tinyclips library.list kind=screenshot query=demo since=2026-01-01T00:00:00Z before=2026-02-01T00:00:00Z limit=20
```

Keep all filters unchanged. If a result has `nextCursor`, call again with that exact token:

```text
tinyclips library.list kind=screenshot query=demo since=2026-01-01T00:00:00Z before=2026-02-01T00:00:00Z limit=20 cursor="<nextCursor>"
```

Process each page and repeat until `nextCursor` is absent (or the requested item is found). Do not infer completion from an empty name match or decode/edit the cursor. Page size can change (1-500; default 20). `query` is a literal, Unicode-normalized, case-insensitive filename substring, not a wildcard or OCR search. Dates require a timezone: `since` inclusive, `before` exclusive. Library `createdAt` means creation on macOS and last-write on Windows.

Pages are best effort, not a snapshot. Equal timestamps have deterministic path ordering; deletions are skipped, newer insertions require a fresh traversal, and renamed/retimed items can repeat or be missed. Changed filters give `invalid_params`; changed folders give `conflict`. Restart explicitly instead of dropping a filter.

## Act on a returned path

- List: `tinyclips library.list limit=20 kind=all|screenshot|video|gif` (newest first, needs `read`).
- To add a Library video to an existing Studio project, use `studio.timeline.import` with its returned path and the destination's revision tokens. Keep the default `library` mode to retain a linked recording's editable layers. See the tinyclips-studio Skill.
- Show in Finder/Explorer: `tinyclips library.reveal path="<file>"`.
- Open the clips library window: `tinyclips app.open window=library`.
- Screenshot editors (macOS and Windows): `tinyclips editor.list` (needs `read`) lists open sessions and close-safety reasons. `tinyclips editor.closeAll` (needs `edit`) closes only saved, unchanged screenshots and reports remaining sessions for user review; it never prompts or discards work. It excludes video frames, Studio, and trimmers. On Windows, `path` is null for an unsaved temporary screenshot.
- Copy to clipboard: `tinyclips library.copy path="<file>"` (needs `export`).
- Inspect pixels: `tinyclips_library_preview` with `{"path":"<saved screenshot>","maxDimension":1600}` (needs `export`). Only do this when the task calls for sharing/inspection; ask first for sensitive content and prefer a saved solid-redacted copy. Pixels reach the connected client and may reach its model provider. This is separate from listing or capture; no unsaved editor content, videos, or GIFs are previewed. PNG is bounded to 2 MiB and a maximum 2048 px edge, with actual `scaleX`/`scaleY` returned. CLI `tinyclips library.preview` returns the explicitly requested base64 in JSON.
- Delete: `tinyclips library.delete path="<file>"` (needs `delete`; moves to Trash/Recycle Bin after the user approves).
- Export a copy: `tinyclips library.export path="<file>" outputPath="<new file>"` (needs `export`). `outputPath` must be a new file directly inside the configured screenshot, video, or GIF folder with the same extension; existing files are never overwritten. Tiny Clips does not upload; to share online, export into a folder the user syncs or point them to the file.

Only delete files the user explicitly asked about. Settings: `tinyclips settings.get` lists the settings agents can read and change; change them with `tinyclips settings.set key=<key> value=<value>` (needs `settings`). `recentCapturesLimit` is an integer from 5 through 30 and controls the menu/tray Recent popover count without discarding retained history.
