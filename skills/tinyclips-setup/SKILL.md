---
name: tinyclips-setup
description: Connect an agent to the Tiny Clips screen capture app on macOS or Windows. Use when a tinyclips command or MCP tool returns not_running, automation_disabled, or unauthorized, or before first use.
---

# Connect to Tiny Clips

1. Check the app: `tinyclips status`.
   - `not_running`: ask the user to open Tiny Clips. Do not try to start it with elevated rights.
   - `automationEnabled: false` or `automation_disabled`: ask the user to turn on **Settings → Agent control → Allow agents to control Tiny Clips**. You cannot turn it on yourself.
2. Pair once: `tinyclips pair --name "<your agent name>" --scopes read,capture,record,edit,export`.
   The user approves the prompt in Tiny Clips and may grant different scopes than requested; use the `scopes` returned by pairing. Request only the scopes the task needs.
   Add `delete` or `discard` only when the task needs them; those commands still ask the user every time.
3. Confirm: `tinyclips app.status`.

To show the user the illustrated setup walkthrough, use
`tinyclips app.open window=guide guideTopic=agents` with `read` scope.
Other topics are `capture`, `editor`, `recording`, `studio`, `library`, and `help`;
Help shows current shortcuts. The result reports the selected `guideTopic`.
This also selects a topic in an already-open Guide. Omit the topic to keep its
selection; never supply `guideTopic` for Settings or Library. Guide navigation is
read-only and cannot enable Agent Control or approve pairing.

On macOS, check system notification permission with `tinyclips notifications.status`; it is separate from the `showSaveNotifications` preference. If `canRequest` is true and the agent has the `settings` scope, use `tinyclips notifications.requestPermission` and let the user answer macOS. For denied permission or disabled alerts, use `tinyclips notifications.openSettings` so the user can change TinyClips notification settings. Never claim to grant permission or bypass quiet delivery/Focus. These commands are not supported on Windows.

`unauthorized` after pairing means the client was revoked; pair again. `missing_scope` means the user hasn't granted that scope: tell the user why it's needed and ask them to enable it under Settings → Agent Control → Paired Agents → Permissions (or re-pair with the extra scope).

Install the .NET 10 SDK for `dotnet tool install -g TinyClips`, or prefix commands with `dnx TinyClips --yes --`. Keep the app running; pair from the same OS account/environment as the agent. See `docs/agent-integration.md` for setup and troubleshooting.

MCP: run `tinyclips mcp` or use the plugin's `dotnet dnx TinyClips@<plugin-version> --verbosity quiet --yes -- mcp` as a stdio server, replacing the placeholder with the exact version in the installed plugin's `mcp.json`. Quiet restore keeps NuGet messages off JSON-RPC stdout; `dotnet dnx` also avoids the Windows `.cmd` wrapper. The `tinyclips_*` tools match the CLI commands one to one.

If newer tools are missing, update the plugin (`copilot plugin update tinyclips` for Copilot CLI), then restart its MCP connection or start a fresh session. Use the matching `TinyClips@<version>` pin for terminal commands too: unversioned `dnx` can reuse an older cached CLI. Preserve configured NuGet feeds. If the pinned release is unavailable in a proxy/feed, report the resolution failure and wait for synchronization or ask the user to select an approved source; do not silently downgrade or clear user caches. Also check the running app's supported commands, since updating the plugin does not update the app.
