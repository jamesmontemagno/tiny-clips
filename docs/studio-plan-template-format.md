# Tiny Clips Studio plan templates

A plan template is a reusable list of Studio segments, without any media. Applying a template to a new or empty project creates its plan (section 17 of [studio-project-format.md](studio-project-format.md)); saving a plan as a template keeps only the fields below. Both apps read and write the same files, so a template exported on one platform imports on the other.

## Files

A template is one UTF-8 JSON file named `<name>.tinyclips-plan.json`, at most 1 MB.

```json
{
  "format": "tinyclips-plan-template",
  "version": 1,
  "name": "Bug report",
  "description": "Show a problem so someone else can reproduce it.",
  "segments": [
    {
      "title": "Steps to reproduce",
      "notes": "Start from a clean state.",
      "script": "Here's how to make it happen.",
      "capture": { "mode": "screen" },
      "recording": { "microphone": true },
      "layout": "screen"
    }
  ]
}
```

| Property | Type | Rules |
|---|---|---|
| `format` | string | Required. Must be `tinyclips-plan-template`. |
| `version` | integer | Required. Must be `1`. A larger value is rejected as "made by a newer version of Tiny Clips". |
| `name` | string | Required, 1 to 100 characters after trimming. |
| `description` | string | Optional, at most 500 characters. |
| `segments` | array | Required, 1 to 50 segments. |
| `segments[].title` | string | Required, 1 to 120 characters after trimming. |
| `segments[].notes` | string | Optional, at most 4,000 characters. |
| `segments[].script` | string | Optional, at most 20,000 characters. |
| `segments[].capture` | object | Optional. Same shape as a project segment's `capture`. |
| `segments[].recording` | object | Optional. Same shape as a project segment's `recording`. Device hints are at most 200 characters. |
| `segments[].layout` | string | Optional. `screen`, `bubble`, `sideBySide` or `camera`. |

Readers are tolerant of what they can safely ignore and strict about what would change the meaning:

- Unknown properties, and project-only properties such as `id`, `status`, `takes` and `activeTakeId`, are ignored.
- An unknown `capture.mode` reads as `ask`, an unknown `layout` as no layout, and a region outside 0…1 or with no area is dropped. Each of these is reported as a warning, and the template still imports. `capture.mode` is `ask`, `screen`, `window`, `region` or `camera`; an app from before `camera` was added reads it as an unknown mode and so as `ask`.
- Anything else that breaks the rules above rejects the whole file, with a message naming the field.

Writers write only the properties in the table, omitting empty optional values, with two-space indentation and `\n` line endings.

Applying a template gives each segment a new ID and the status `notRecorded`. A platform that cannot honour a segment's capture or recording intent (for example a recording override the platform does not support) shows it as unavailable on that segment; it does not change the template.

Saving a plan as a template trims each title, uses `Untitled segment` for an empty one, and shortens titles to 120 characters. Empty notes, scripts and recording overrides are left out. A plan that still breaks a rule above (no segments, more than 50, or notes, a script or a device hint that is too long) is not saved, and the message names the field.

## Built-in and local templates

Three built-in templates ship with both apps from [`shared/studio/templates/`](../shared/studio/templates/): **Basic video**, **Tutorial** and **Feature announcement**. Their IDs are `builtin:basic-video`, `builtin:tutorial` and `builtin:feature-announcement`. Basic video uses camera-only capture and layout for **Intro** and **Outro**; **Demo Recording** asks what to capture and uses the project layout. No devices are forced. Built-ins are read-only; duplicating one makes a local copy.

Hide or restore a built-in from **Built-in templates** in the start chooser or **Templates → Manage templates** in the editor. Hidden templates leave the pickers but remain in Manage templates, including when all built-ins are hidden. Hiding never deletes bundled files, local copies or existing project segments. It is a local UI preference: Agent Control still lists and can use all three built-ins, without a hide/restore command.

Local templates live in one folder per user:

| Platform | Folder |
|---|---|
| Windows | `%LOCALAPPDATA%\TinyClips\StudioTemplates\` |
| macOS | `~/Library/Application Support/TinyClips/StudioTemplates/` (inside the container for the App Store build) |

Visibility preferences are marker files under `HiddenBuiltIns/<built-in file stem>.hidden` in this local folder. Restoring a template removes its marker; template exports do not include these preferences.

A local template's ID is its file stem. Saving a template whose name matches an existing local template's file name replaces it only when the user (or an approved agent request) says so. File names are made from the template name: it is normalized to Unicode NFC, characters other than letters (general category L), decimal digits (Nd), spaces, `-` and `_` are removed, the result is trimmed and cut to 80 characters (Unicode scalar values), and an empty result becomes `Template`. A name Windows reserves for devices (`CON`, `PRN`, `AUX`, `NUL`, `COM1`–`COM9`, `LPT1`–`LPT9`, in any case) gets a trailing `_`. Names that differ only in case share a file name.

Fixtures in [`shared/studio/fixtures/plan/templates/`](../shared/studio/fixtures/plan/templates/) are read by both apps' tests.
