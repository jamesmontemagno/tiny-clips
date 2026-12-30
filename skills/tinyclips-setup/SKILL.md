---
name: tinyclips-setup
description: Connect an agent to the Tiny Clips screen capture app on macOS or Windows. Use when a tinyclips command or MCP tool returns not_running, automation_disabled, or unauthorized, or before first use.
---

# Connect to Tiny Clips

1. Prefer the connected MCP tools: `tinyclips_status` returns live `commands` and optional `features`; `tinyclips_doctor` checks connection and authenticated read access. CLI equivalents are `tinyclips status` and `tinyclips doctor --command library.preview` (substitute the intended command, or omit `--command`).
   - `not_running`: the app may be closed OR Agent Control may be off. Ask the user to check both. Do not try to start it with elevated rights.
   - `automationEnabled: false` or `automation_disabled`: ask the user to turn on **Settings → Agent control → Allow agents to control Tiny Clips**. You cannot turn it on yourself.
2. Pair only when needed. With MCP, call `tinyclips_pair` with `{"scopes":["read","capture"]}`; from a terminal, run `tinyclips pair --name "<your agent name>" --scopes read,capture`. Both wait for the user and save the token for later calls; never ask for or print it. If `tinyclips_pair` returns `invalid_config`, the server has `TINYCLIPS_TOKEN` set, which overrides any saved pairing; ask the user to replace or remove that token in the MCP server's configuration and restart the MCP connection.
   Request task-specific scopes: `read` for Library metadata; `read,capture` for discovery and screenshots; add `edit` for redaction and `export` only when sharing pixels or exporting files. Recording needs `record`; inserting a take into Studio also needs `edit`.
   The user approves the prompt in Tiny Clips and may grant fewer scopes. Pairing results are historical; permissions can change later. Doctor deliberately reports current grants and device permissions as `unknown`.
   Add `delete` or `discard` only when the task needs them; those commands still ask the user every time.
3. Confirm with `tinyclips_doctor` or `tinyclips doctor`. It probes read-scoped `app.status`, not the intended capture/export/mutation. A `missing_scope` read probe is not a revoked token and does not prove that other commands are unusable. `ready: true` means selected checks passed, not that every scope or device is authorized. A malformed pairing config is reported explicitly; never print its contents or a token.

`tinyclips commands` is the offline local catalog. `tinyclips commands --supported` intersects it with the running app's advertised commands. MCP tools stay listed even if the app is closed, older, or unpaired. Check `tinyclips_status.commands`, not tool presence alone. For filtered/paged Library queries, also require `features` to contain `library.query.v1`; an absent feature is unconfirmed support, not permission to drop filters.

To show the user the illustrated setup walkthrough, use
`tinyclips app.open window=guide guideTopic=agents` with `read` scope.
Other topics are `capture`, `editor`, `recording`, `studio`, `library`, and `help`;
Help shows current shortcuts. The result reports the selected `guideTopic`.
This also selects a topic in an already-open Guide. Omit the topic to keep its
selection; never supply `guideTopic` for Settings or Library. Guide navigation is
read-only and cannot enable Agent Control or approve pairing.

On macOS, check system notification permission with `tinyclips notifications.status`; it is separate from the `showSaveNotifications` preference. If `canRequest` is true and the agent has the `settings` scope, use `tinyclips notifications.requestPermission` and let the user answer macOS. For denied permission or disabled alerts, use `tinyclips notifications.openSettings` so the user can change TinyClips notification settings. Never claim to grant permission or bypass quiet delivery/Focus. These commands are not supported on Windows.

`unauthorized` after pairing can mean a revoked client or the wrong token/account/config; diagnose before pairing again. `missing_scope` means the user hasn't granted that scope: tell the user why it's needed and ask them to enable it under Settings → Agent Control → Paired Agents → Permissions (or re-pair with the extra scope).

Install the .NET 10 SDK for `dotnet tool install -g TinyClips`, or prefix commands with `dnx TinyClips --yes --`. Keep the app running; pair from the same OS account/environment as the agent. See the [integration guide](https://github.com/jamesmontemagno/tiny-clips/blob/main/docs/agent-integration.md) for setup and troubleshooting.

MCP: run `tinyclips mcp` or use the plugin's `dotnet dnx TinyClips@<plugin-version> --verbosity quiet --yes -- mcp` as a stdio server, replacing the placeholder with the exact version in the installed plugin's `mcp.json`. Quiet restore keeps NuGet messages off JSON-RPC stdout; `dotnet dnx` also avoids the Windows `.cmd` wrapper. Ordinary contract commands map to `tinyclips_*` tools; `tinyclips_status`, `tinyclips_doctor`, and `tinyclips_pair` are bridge conveniences.

If a tool you need isn't listed, first read the server's instructions: it names the toolsets that are not enabled, and says when it runs in read-only mode. Ask the user to add the toolset to `--toolsets` or `TINYCLIPS_MCP_TOOLSETS` (or remove `--read-only`) and restart the MCP connection.

If newer tools are missing, update the plugin (`copilot plugin update tinyclips` for Copilot CLI), then restart its MCP connection or start a fresh session. Use the matching `TinyClips@<version>` pin for terminal commands too: unversioned `dnx` can reuse an older cached CLI. Preserve configured NuGet feeds. If the pinned release is unavailable in a proxy/feed, report the resolution failure and wait for synchronization or ask the user to select an approved source; do not silently downgrade or clear user caches. Also check the running app's supported commands, since updating the plugin does not update the app.
