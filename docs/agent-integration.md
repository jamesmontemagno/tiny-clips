# Agent integration (CLI, MCP, Skills)

Tiny Clips can be driven by AI agents and scripts on macOS and Windows. Every interface goes through one command layer inside the running app:

```
agent ── tinyclips CLI ───────────┐
agent ── tinyclips mcp (stdio) ───┼── local socket / named pipe ──> app automation host ──> policy ──> app services
skills/ (workflow guidance) ──────┘
```

- **Contract:** [`shared/automation/commands.json`](../shared/automation/commands.json) lists every command, its scope, and its parameters. Both apps, the CLI, and the MCP server read the same file.
- **CLI + MCP:** [`agent/`](../agent/README.md) — the `TinyClips` .NET 10 tool (`dnx TinyClips`, or `dotnet tool install -g TinyClips`); `tinyclips mcp` starts the MCP server.
- **Skills:** [`skills/`](../skills) teach agents common workflows. Skills are guidance only; the app enforces permissions.
- **Agent Plugin:** The [repository-root plugin](agent-plugin.md) packages the MCP server and Skills as a portable [Agent Plugin](https://agent-plugins.org/).

## Set up your agent

Use a Tiny Clips release that includes **Agent Control**, running on the same Mac or Windows PC as your agent. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) for the commands below. Your agent needs either terminal access or support for a local stdio MCP server. Tiny Clips provides capture tools, not an AI model; bring your own agent.

1. Turn on Agent Control from the macOS menu bar or Windows tray, or open **Settings → Agent Control** and turn on **Allow agents to control Tiny Clips**. If it has never been enabled, turning it on from the menu or tray opens Settings to the setup instructions. Leave the app running.
2. **Recommended: install the Agent Plugin.** It bundles the MCP server and workflow Skills, so no separate MCP configuration or global CLI installation is needed. In VS Code, run **Chat: Install Plugin from Source** and enter:
   ```text
   https://github.com/jamesmontemagno/tiny-clips.git
   ```
   See [plugin installation](#install-the-agent-plugin) for Copilot CLI and other clients. If your agent does not support plugins, use the [manual MCP setup](#connect-an-mcp-capable-agent) instead.
3. Pair from the same OS account your agent uses:
   ```sh
   dnx TinyClips --yes -- pair --name "My agent"
   ```
   Tiny Clips shows the requested permissions as checkboxes. By default the CLI asks for `read`, `capture`, `record`, `edit`, and `export`. Uncheck anything you don't want to grant, or check more, then approve. You can change them later in Settings without pairing again.
4. Verify the connection and discover a capture target in Terminal or PowerShell:
   ```sh
   dnx TinyClips --yes -- status
   dnx TinyClips --yes -- capture.targets kind=windows
   ```
5. Start a fresh agent session and ask it to take and inspect its first screenshot using a returned window ID. The equivalent terminal command is:
   ```sh
   dnx TinyClips --yes -- capture.screenshot mode=window windowId=<returned-window-id>
   ```
   The result includes the saved path and image dimensions. Do not paste the angle-bracket placeholder literally. Saved screenshot settings determine PNG, JPEG, or WebP output.

For scripts and terminal use, optionally install the standalone CLI with `dotnet tool install -g TinyClips`, then use `tinyclips` in place of `dnx TinyClips --yes --`. Update an existing global tool with `dotnet tool update -g TinyClips`. CLI and MCP use the same saved pairing token. Keep it private; never include it in prompts, screenshots, issues, or source control.

### Connect an MCP-capable agent

**Registry alternative.** If your client supports installing local NuGet servers from the official MCP Registry, look for `io.github.jamesmontemagno/tinyclips` after a Registry-enabled stable release. You'll still need the .NET 10 SDK and Tiny Clips running locally on macOS or Windows with Agent Control enabled. Pair as above using the same OS account as your client. The listing doesn't install the desktop app. Its server offers the workflow Skills to clients that support [MCP Skills](#mcp-prompts-and-skills); for other clients, use the Agent Plugin for Skills.

**Manual alternative.** If you haven't installed the plugin or the Registry listing, install the .NET 10 SDK and pair as above, then add a **local stdio** server to your agent's MCP settings:

```json
{
  "mcpServers": {
    "tinyclips": {
      "command": "dotnet",
      "args": ["dnx", "TinyClips@<plugin-version>", "--verbosity", "quiet", "--yes", "--", "mcp"]
    }
  }
}
```

This is a generic configuration example, not a universal configuration file: the settings location and surrounding JSON vary by agent. If you installed the global tool, use `"command": "tinyclips"` and `"args": ["mcp"]` instead. Restart or reload the agent's MCP connection after adding it.

Use `dotnet dnx` rather than the Windows `dnx.cmd` wrapper, and keep `--verbosity quiet` so initial NuGet restore messages do not corrupt MCP's JSON-RPC stdout stream.

Replace `<plugin-version>` above with the exact `TinyClips@<version>` pin from the installed plugin's `mcp.json`; the placeholder is not executable. An unversioned `dnx TinyClips` can reuse an older cached CLI and omit newer commands. For matching terminal commands, use `dnx TinyClips@<version> --yes -- ...` with that same version. The plugin updates its pin with each release; after `copilot plugin update tinyclips` (or your client's plugin refresh), restart the MCP connection or start a fresh session. Updating a global tool alone does not update the plugin's pin.

The launch preserves your configured NuGet sources. If the pinned version is absent from a proxy/feed, resolution fails rather than downgrading: wait for that feed to mirror the release or deliberately select an approved source. Missing `studio.plan.*` tools can indicate an old CLI/plugin, but also check the running app's advertised commands; plugin updates do not upgrade the app.

The MCP process must run as the same OS account and environment used for pairing. A remote/container agent cannot automatically reach the app on your desktop. `tinyclips mcp` speaks JSON-RPC over stdin/stdout; let the MCP client launch it rather than leaving it running in a terminal.

The server uses the official [MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk) for protocol handling. Tiny Clips still enforces pairing, scopes, and sensitive-action approvals in the app; using the SDK does not grant additional access.

### Choose MCP toolsets

By default `tinyclips mcp` lists every tool for your platform, 92 on Windows. The names, descriptions, and input schemas an agent sees take about 20K tokens of its context. To give the agent a smaller, focused list, choose toolsets when the server starts, with `--toolsets` or the `TINYCLIPS_MCP_TOOLSETS` environment variable:

| Toolset | Tools |
|---|---|
| `core` | App status and windows, settings, macOS notification permissions, and capture targets. Always enabled. |
| `capture` | Screenshots, OCR, and scrolling captures. |
| `record` | Video and GIF recordings: start, pause, restart, stop, discard, and status. |
| `library` | Find, preview, reveal, copy, export, and delete saved captures. |
| `editor` | Annotate screenshots, trim videos and GIFs, save frames, and manage screenshot editors. |
| `styles` | Saved screenshot and Studio styles. |
| `studio` | Studio projects: timeline, recording, overlays, audio, captions, highlights, zooms, and exports. |
| `studio-plan` | Studio recording plans, takes, and plan templates. |

Pass a comma-separated list, `essentials`, or `all` (the default). `essentials` is `capture`, `record`, `library`, and `editor`: 33 tools in about 5K tokens, for agents that take and share captures but don't edit Studio projects. You can combine it, as in `essentials,studio`. For example, add `"--toolsets", "essentials"` after `"mcp"` in `args`, or set `"env": { "TINYCLIPS_MCP_TOOLSETS": "capture,library" }`. With only `capture`, the server lists 14 tools in about 1.5K tokens. `tinyclips_status`, `tinyclips_doctor`, and `tinyclips_pair` are always listed. `studio` and `studio-plan` also list `recording.stop` and `recording.status` from `record`, because they stop and check a Studio take.

Add `--read-only` (or set `TINYCLIPS_MCP_READ_ONLY` to `on`) to list only tools that don't change Tiny Clips or your files: the `read` commands and `library.preview`. Read-only mode also hides `tinyclips_pair` and the prompts that change things.

The choice is fixed for the server process, as MCP expects; restart the MCP connection to change it. A tool that isn't listed returns the same protocol error as an unknown tool. Toolsets and read-only mode only change what the agent sees; they don't grant or remove access. Pairing scopes still decide what the app allows, so to enforce read-only access, pair with only `read`.

### Pair from an MCP client

`tinyclips_pair` asks Tiny Clips for the scopes the agent passes, such as `{"scopes":["read","capture"]}`, and waits while you approve or decline the request in the app. It then saves the token to the same pairing config as `tinyclips pair`, replacing any saved pairing, and never returns the token. The approval shows the MCP client's name, or the agent's optional `clientName`, shortened to 100 characters. Because it replaces the saved pairing, the tool is marked destructive, so clients usually ask before calling it. It returns `invalid_config` when the server has `TINYCLIPS_TOKEN` set, because that token overrides any saved pairing, including one from `tinyclips pair`. To pair, replace or remove the token in the server's configuration, then restart the MCP connection. Read-only mode hides it.

### MCP prompts and Skills

The server offers prompts that start a workflow with its Skill attached: `setup`, `screenshot`, `record-demo`, `find-capture`, and `polish-studio-project`. Clients that support MCP prompts usually show them as slash commands. A prompt is listed only when its toolset is enabled; read-only mode keeps `setup` and `find-capture`.

For clients that support the MCP Skills extension (`io.modelcontextprotocol/skills`), the server also serves the [workflow Skills](#add-workflow-skills) as `skill://<name>/SKILL.md` resources, with their reference files, and names them in its instructions. It serves only the Skills for enabled toolsets. The Agent Plugin installs the same Skills as files, so its `mcp.json` sets `TINYCLIPS_MCP_SKILLS` to `off`. Use `--skills off` or that variable to turn them off elsewhere. The C# SDK marks its Skills support experimental.

### MCP progress and tool details

When a client asks for progress on a tool call, long media commands (the ones with the [two-hour deadline](#transport)) report progress every 10 seconds while the app works, so the client knows the call is still running. `tinyclips_studio_export` goes further: if the app supports [export jobs](#studio-projects) and the token has `read`, it runs the export as a job and reports progress from 0 to 1. Cancelling the call cancels the job, and no file is left. Without a progress request, or with an older app, the export runs as one request as before.

Every tool has a display `title`. Tool annotations mark `readOnlyHint` for the `read` commands and `library.preview`, `destructiveHint` for commands that ask you to approve them in Tiny Clips (and for `tinyclips_pair`), and `idempotentHint` for commands that have no further effect when repeated. All tools set `openWorldHint` to `false`, because they act only on this computer. The server also reports its title, description, website, and icon.

### Install the Agent Plugin

For **VS Code**, run **Chat: Install Plugin from Source** and enter:

```text
https://github.com/jamesmontemagno/tiny-clips.git
```

Confirm the plugin is enabled in **Chat: Open Customizations → Plugins**, then start a fresh session. VS Code downloads the plugin; you do not need to clone the repository yourself or register a marketplace. The manifest, MCP configuration, and Skills live at the repository root. See the [VS Code installation steps](agent-plugin.md#vs-code).

For **GitHub Copilot CLI**, the repository's `.github/copilot/settings.json` registers the Tiny Clips marketplace while you work in this repository. It does not auto-install or enable the local-app MCP server; install it explicitly after configuring Tiny Clips. In other repositories, register the marketplace and install the plugin:

```sh
copilot plugin marketplace add jamesmontemagno/tiny-clips
copilot plugin install tinyclips@tinyclips
```

Direct repository installs are deprecated and will stop being supported in a future Copilot CLI release. The marketplace follows the latest published stable release and is advanced by a PR only after NuGet publication. Update or uninstall the marketplace install with `copilot plugin update tinyclips` or `copilot plugin uninstall tinyclips`; restart MCP or start a fresh session after an update. VS Code also discovers CLI-installed plugins. Other Agent Plugins-compatible clients may have their own install flow.

The plugin adds the `tinyclips` MCP server (launched with `dotnet dnx`) and all Skills below, so you can skip the manual MCP and Skills setup. You still need the .NET 10 SDK, Agent Control turned on, and a one-time pairing (`tinyclips pair` if installed, or `dnx TinyClips --yes -- pair`) before the tools work. See the [plugin installation guide](agent-plugin.md) for its prerequisites and install details.

### Add workflow Skills

The [`skills/`](../skills) folder contains `tinyclips-setup`, `tinyclips-capture`, `tinyclips-record-demo`, `tinyclips-library`, and `tinyclips-studio`. Copy the relevant Skill folders (including `SKILL.md` and any `references/` directory) into the directory supported by your agent, such as a repository's `.github/skills/` or `~/.claude/skills/` for Claude Code. Follow your client's Skill discovery rules. Skills supply workflow guidance; they do not install the CLI, configure MCP, or approve access. Clients that support MCP Skills get them from the MCP server instead; see [MCP prompts and Skills](#mcp-prompts-and-skills).

## Prompts to try

Give these to an agent with Tiny Clips CLI or MCP access. Tell it which app or project you mean and review the result before sharing it.

**Capture and annotate**
> Use Tiny Clips to discover the Copilot window, capture it, inspect the image, draw an arrow toward Create PR, and add an eyes emoji. Save a new annotated copy without changing the original, then show me the result.

**Read text from a region**
> Use Tiny Clips to discover my displays, capture the relevant screen to locate the error message, and run OCR on that region. Return the text without changing my clipboard. Use display-local physical-pixel coordinates, not guessed desktop coordinates.

**Record a demo**
> Use Tiny Clips to record a 10-second demo of my browser window with my saved audio and camera settings. Wait for any configured countdown, stop and save it, then show me the result. Do not discard or delete anything.

**Capture a long page**
> Use Tiny Clips to start a scrolling screenshot of my browser window. Use your browser or desktop tools to scroll the page, check the captured-frame count, then stop and save the stitched image. Inspect the result for missing or duplicated content.

**Plan a video**
> Use Tiny Clips to create a Studio plan from the built-in Tutorial template, retitle the steps for setting up billing, and add a short script to each. Then record the next segment from my browser window. Don't delete any takes.

**Polish a Studio project**
> Inspect my latest Tiny Clips Studio project, suggest zooms from click events, preserve manual zooms, adjust the canvas padding, and export a new MP4 into my configured video folder. Use the current revision for edits; re-read and reconcile if the project changes. Do not overwrite any file.

**Brand a project**
> Use Tiny Clips to list my screenshot styles, start a Studio style from "Product docs", then apply its background, screen, camera and mark colors to my latest Studio project. Use the current revision, keep any image background, and tell me what carried over.

**Find recent clips**
> List my ten most recent Tiny Clips screenshots and reveal the one I choose. Do not delete anything.

An agent needs its own browser/desktop tools to click, type, or scroll in other apps; Tiny Clips does not provide those actions. On macOS, Agent Control does not require a supporter tip. OS permissions still apply, and sensitive commands still ask for approval.

For scrolling screenshots on both platforms, scroll gradually with overlapping content. Stitching
keeps the lower viewport overlap until the final frame so bottom-floating controls are not repeated;
large jumps without enough clear overlap are skipped. Agent-started captures use the same stitcher
as interactive captures, with no additional command or setting.

The interactive screenshot **Save file to disk** preference is UI-only. On both platforms,
`capture.screenshot` and `capture.scrolling.stop` always save a persistent screenshot, even when
interactive saving is off. Existing `settings.set` changes to `copyScreenshotToClipboard` or
`showScreenshotEditor` return `conflict` without changing the setting if they would disable the
last screenshot output. Enable another output before retrying.

The floating screenshot preview, its timeout, and its drag, pin, and dismiss actions are
UI-only on macOS and Windows. Agent captures do not show a preview, and no preview or
temporary screenshot path is exposed through Agent Control. Use existing capture, editor,
and library commands for persistent files instead.

Supporter plans are intentionally not available to agents, on either platform: spending money needs a person, and the store's purchase dialog is theirs to confirm. No command buys a plan or reports supporter status.

Keyboard shortcut configuration is also intentionally UI-only on both platforms. Assign, clear,
or reset bindings in Settings (or Screenshot, Record Video, Studio Recording, and Record GIF in onboarding); `settings.get`
and `settings.set`, the CLI, and MCP do not expose shortcut bindings. This is a deliberate exception
to agent coverage: agents already invoke capture and recording commands directly and do not need
to reserve or change the user's system-wide keys. Configuring a Stop Recording binding does not
change the availability or permissions of `recording.stop`.

On macOS, press Space to start an interactive region selection and press Space again or click
to finish. **Confirm region selection** adds a Return step for keyboard selections, drags, and
snapped regions. This preference and **Show region capture instructions** are UI-only.
Turning instructions off hides visual hints, coordinates, and
dimensions without changing selection controls or accessibility guidance. Agents
already specify region rectangles in capture pixels through the existing capture and recording
commands, so neither the interactive keys nor these preferences are Agent settings or commands.

**Precision Tools** (Pick Color with its HEX, RGB and HSL copy and nearby shades, Measure with
copyable dimensions, and QR code or barcode results), **Pin to Screen**, and **Freeze before
selecting** (`screenshotFreezeBeforeSelecting`) are interactive on both platforms. No Agent
command picks a color, measures, decodes a code, or pins a capture, and these preferences are not
Agent settings. Agent captures never use the interactive picker, so they never freeze the screen
first. Use `capture.screenshot` for pixels, `capture.ocr` for text, and `library.preview` to look
at a saved screenshot.

Recording setup's microphone menu and its GIF length menu (5 s, 10 s, or Manual up to the area's
limit) are interactive too. `recording.startVideo` and the Studio
record commands take only `microphone: true|false` for one take and record from the microphone
chosen in Tiny Clips; agents cannot list or choose input devices. `recording.startGif` has no
length: an agent GIF runs until `recording.stop` or its capacity (see [Targeted recording and scrolling capture](#targeted-recording-and-scrolling-capture)).

`showMouseClickVisualsInVideo` and `showMouseClickVisualsInGif` draw click rings into ordinary
videos and GIFs. A Studio recording never has rings drawn into its video: Studio records the clicks
as events and draws them while editing and exporting. `studioShowClickHighlights`, the **Click
highlights** toggle in Studio recording setup, only decides whether a new Studio project starts with
`overlays.clicks.enabled` on, including for Studio recordings an agent starts. Until it is set, it
follows `showMouseClickVisualsInVideo`. Change a project's click visuals with `studio.project.edit`
(`overlays.clicks`).

## Troubleshooting setup

| Problem | Recovery |
|---|---|
| `dotnet`, `dnx`, or `tinyclips` is not found | Install the .NET 10 SDK/tool, reopen the terminal or agent so it picks up PATH, and confirm the global .NET tools directory is on PATH. |
| Cannot connect | Start Tiny Clips and enable Agent Control. Check the listening status and endpoint in Settings. Local access does not bridge to a remote machine or container. |
| `unauthorized` or revoked access | Run `tinyclips pair` again as the same OS account/environment used by the agent and approve it in Tiny Clips. |
| `missing_scope` | Grant the scope to that agent in **Settings → Agent Control → Paired Agents → Permissions** (it applies immediately), or pair again requesting it with `--scopes`. |
| `permission_required` | Ask the user to grant the relevant OS screen/audio/camera permission. Recording also requires the user's saved Tiny Clips opt-in for each enabled device. On macOS, follow System Settings → Privacy & Security and restart Tiny Clips if required. |
| `not_supported` | Check your app's version and feature availability. |
| MCP connects but calls fail | Verify the server runs locally under the same account, can find the CLI/SDK, and shares the pairing configuration. Restart or reload the MCP connection. |
| Studio edit returns `conflict` | Read the project again and reconcile changes with its latest `modifiedAt` and `revision`; do not blindly resend the old patch. |

Change what an individual agent may do with **Permissions**, or revoke it, in **Settings → Agent Control → Paired Agents**. Turn Agent Control off to stop all connections. **Activity → Open Audit Log** shows local request history.

`recentCapturesLimit` is available through `settings.get` and `settings.set` on both platforms
with the `read` and `settings` scopes, respectively. It controls the configured number of saved
captures and Studio drafts shown in the macOS menu-bar or Windows tray Recent popover. In either app,
use **Settings → General → Recent captures to show**. The value defaults to 10 and accepts whole
numbers from 5 through 30. `library.copy`, `editor.open`,
`library.reveal`, `library.delete`, and the Studio open/reveal/delete commands continue to use
their existing scopes; changing the visual quick-action layout does not grant an agent any
additional permissions.

### Open a feature's Guide

The in-app Guide is an offline, illustrated handbook on both platforms. With the `read`
scope, open it directly to a topic for the user:

```sh
dnx TinyClips --yes -- app.open window=guide guideTopic=studio
```

Topics are `capture`, `editor`, `recording`, `studio`, `library`, `agents`, and `help`.
Help includes the user's current shortcut reference. The MCP equivalent is
`tinyclips_app_open` with `{"window":"guide","guideTopic":"studio"}`.
This selects the topic even if the Guide is already open and returns
`{"opened":"guide","guideTopic":"studio"}`. Omit `guideTopic` to keep the current
selection (Capture in a newly opened Guide). Invalid values or a topic supplied for
another window return `invalid_params`. The Guide is read-only: opening a topic
does not start that feature or change its settings.

## Security model

1. **Off by default.** Turn on **Settings → Agent control → Allow agents to control Tiny Clips**. The local listener exists only while enabled; when off, clients cannot connect.
2. **Pairing.** A client calls `session.pair` with a name and the scopes it wants; `tinyclips pair` and the MCP `tinyclips_pair` tool both do this. The app shows an approval prompt listing every scope, with the requested ones pre-checked; you choose the scopes actually granted (at least one). If you approve, the client receives a token once (`session.pairStatus`), and `scopes` reports what you granted, which can differ from the request. The app stores only a SHA-256 hash of the token. Change a client's scopes or revoke it any time in Settings; scope changes keep the token and take effect on the next request, and a sensitive action approved after its scope was removed still fails with `missing_scope`.
3. **Scopes.** `read`, `capture`, `record`, `edit`, `export`, `settings` run unattended once granted. Capture targets, regions, OCR, annotations, video/GIF recording, and scrolling captures use structured commands; they do not depend on a human-operated picker or simulated mouse input.
4. **Sensitive scopes.** `delete` and `discard` (discarding or restarting a recording, discarding unsaved work) always show an in-app approval prompt, even when granted. No answer within 120 seconds returns `approval_denied`. A pending sensitive-action approval is dismissed when its client disconnects. The former `upload` scope and `library.upload` command were removed with in-app uploading; pairing requests from older clients that include `upload` pair without it, and `library.export` copies a capture into a configured capture folder instead.
5. **No bypasses.** OS permissions (Screen Recording, Microphone, Camera) and platform-specific feature availability still apply. Commands return `permission_required` when an OS permission is missing.
6. **Visibility.** The menu bar / tray menu shows when agent control is on, and **Turn off agent control** stops it immediately. Every command is written to an audit log (`automation-audit.jsonl` next to the app's settings).

Studio's **Show keyboard shortcuts** option is interactive and off for each new take. Agents cannot enable it, request Input Monitoring, or continue shortcut capture by restarting a take. Labels a person has already recorded are ordinary text annotations in the Studio project, not a separate input log.

## Transport

| Platform | Endpoint |
|---|---|
| macOS (direct) | Unix socket `~/Library/Application Support/TinyClips/automation.sock` |
| macOS (App Store) | Unix socket `~/Library/Containers/com.refractored.tinyclips/Data/tinyclips-automation.sock` |
| Windows | Named pipe `\\.\pipe\TinyClips.Automation.<UserName>` (current-user ACL) |
| macOS (Tiny Clips - Nightly) | Unix socket `~/Library/Application Support/TinyClips Nightly/automation.sock` |
| Windows (Tiny Clips - Nightly) | Named pipe `\\.\pipe\TinyClips.Nightly.Automation.<UserName>` (current-user ACL) |

`TINYCLIPS_AUTOMATION_ENDPOINT` selects a single endpoint for the CLI. Without an override, the CLI tries the standard endpoints of the release app before sending a request; it never falls back to a nightly. `TINYCLIPS_AGENT_CONFIG` overrides the pairing configuration file; relative paths are resolved from the CLI's working directory.

The CLI and MCP server wait up to 150 seconds for ordinary requests and two hours for long media operations: Studio export, portable project copy, caption generation, `editor.trim`, and timeline import/insert/split/trim (the first clip edit may copy an external original). Set `TINYCLIPS_REQUEST_TIMEOUT_SECONDS` in the CLI or MCP server's environment to override the deadline, or set it to `0` for no deadline. Explicit caller cancellation still applies.

Framing is one UTF-8 JSON object per line (`\n`). A connection may send several requests; responses come back in order. On Windows, at most 16 requests may be queued per connection; exceeding that limit closes the connection.

```json
{"id":"1","token":"<token>","command":"capture.screenshot","params":{"mode":"screen"}}
{"id":"1","ok":true,"result":{"path":"/Users/me/Desktop/TinyClips 2026-11-01.png"}}
{"id":"2","ok":false,"error":{"code":"missing_scope","message":"This client was not granted the record scope."}}
```

### Use a nightly app with the CLI

[Tiny Clips - Nightly](../README.md#nightly-builds) is a separate app with its own endpoint, Agent Control setting, and pairings, so a plain `tinyclips` command keeps talking to the release app. The protocol is unchanged, and the nightly still reports the `direct` build in `session.hello`. To drive a nightly instead, point the CLI at its endpoint and give it a pairing of its own. Pairing writes the saved token, and sharing the release app's file would replace that token:

```sh
# macOS
export TINYCLIPS_AUTOMATION_ENDPOINT="$HOME/Library/Application Support/TinyClips Nightly/automation.sock"
export TINYCLIPS_AGENT_CONFIG="$HOME/.config/tinyclips/agent-nightly.json"
tinyclips pair --name "My agent (nightly)"
tinyclips status
```

```powershell
# Windows
$env:TINYCLIPS_AUTOMATION_ENDPOINT = "\\.\pipe\TinyClips.Nightly.Automation.$env:USERNAME"
$env:TINYCLIPS_AGENT_CONFIG = "$env:APPDATA\TinyClips\agent-nightly.json"
tinyclips pair --name "My agent (nightly)"
tinyclips status
```

Turn on Agent Control in the nightly's own **Settings → Agent Control** first. Set `TINYCLIPS_TOKEN` instead of `TINYCLIPS_AGENT_CONFIG` if you keep the token elsewhere. For an MCP client, set the same variables in the server's `env` block. Nightly CLI builds (`dotnet tool install -g TinyClips --prerelease`) work with release and nightly apps alike.

### Session commands

| Command | Params | Result |
|---|---|---|
| `session.hello` | – | `app`, `version`, `platform` (`macos`/`windows`), `build` (`direct`/`store`), `protocolVersion`, `automationEnabled`, `commands` (supported names), optional `features` (implemented parameter extensions) |
| `session.pair` | `clientName`, `scopes[]` | `pairingId` |
| `session.pairStatus` | `pairingId` | `status` (`pending`/`approved`/`denied`), and when approved `token`, `scopes` |

### Capability diagnostics and MCP results

`tinyclips status` / `tinyclips_status` returns hello. `tinyclips commands` is the offline, local-platform catalog; `tinyclips commands --supported` intersects it with the running app's advertised commands and fails explicitly if unavailable or disabled. Missing optional features in older apps mean the extension is unconfirmed, not that established commands are unavailable.

`tinyclips doctor [--command <contract-command>]` / `tinyclips_doctor` reports CLI/app versions, effective endpoint/config/token **sources** (not credentials or raw config), reachability, command differences and required scopes. It only probes hello and read-scoped `app.status`. Current grants and OS permissions remain `unknown`; saved pairing scopes are not current authorization. With a non-read command selected, missing read scope alone does not block readiness. No selected command is executed. Exit 0 means these advisory checks passed, 1 means invalid arguments, and 2 means an explicit readiness blocker. Malformed configs/handshakes are errors, never fabricated support. An absent endpoint cannot distinguish a closed app from disabled Agent Control.

MCP tools remain stable for the local platform and the server's launch options regardless of app readiness. From protocol 2025-06-18 onward, the server adds `structuredContent` alongside existing JSON text. Object results are unchanged; scalar/array results are wrapped as `{"result":...}` only in structured content. Legacy protocols omit structured results and output schemas. Precise schemas cover hello, diagnostics, app status, targets, screenshot capture, recording status and Library commands; other commands remain without output schemas. Schemas accommodate `{error:{code,message}}` tool failures (`isError: true`). Unknown tool names remain protocol errors.

### Library queries and saved screenshot previews

`library.list` (`read`) retains `items` and adds optional `nextCursor`. Parameters:

- `limit`: 1-500, default 20; `kind`: `all`, `screenshot`, `video`, or `gif`.
- `query`: literal case-insensitive filename substring with Unicode NFC normalization and locale-independent lowercasing; not full paths, regex, wildcards, or OCR.
- `since` inclusive and `before` exclusive: ISO-8601 timestamps with timezone and up to seven fractional-second digits, compared at that precision. Invalid, impossible or reversed/equal intervals fail. `createdAt` retains platform semantics: creation on macOS, last-write on Windows.
- `cursor`: opaque bounded continuation token. Keep filters unchanged; page size may change. Missing `nextCursor` means the end.
- Omit unused filters; `null` for `query`, `since`, `before`, or `cursor` returns `invalid_params`.

```sh
tinyclips library.list kind=screenshot query=demo since=2026-01-01T00:00:00Z limit=20
tinyclips library.list kind=screenshot query=demo since=2026-01-01T00:00:00Z limit=20 cursor="<returned nextCursor>"
```

Repeat with each returned cursor until absent. Ordering is timestamp descending with ordinal path ties. Pages are best effort: deletions are skipped, newer additions appear on a fresh traversal, and renamed/retimed items can repeat or be missed. Tokens are not snapshots or access grants. Changed filters/invalid tokens return `invalid_params`; changed Library roots return `conflict`. Begin a new traversal deliberately. The CLI/MCP checks hello's `library.query.v1` before sending new query arguments, refusing older apps instead of silently ignoring filters. Existing calls, including recording stop, do not gain a required preflight.

`library.preview` / `tinyclips_library_preview` needs `export` (not just `read` or `capture`) and an explicit saved screenshot `path`. Optional `maxDimension` is 256-2048, default 1600. It uses the native Library/recent allowlist, validates the opened regular file, and rejects links/escapes, arbitrary paths, videos, animated images and unsaved editor buffers. Input is limited to 64 MiB and 64 megapixels. Missing native decode support returns `not_supported`; invalid options/types, inaccessible files, and decode failures return explicit errors.

The app applies orientation, never upscales, and freshly encodes PNG without source metadata. Encoded PNG is at most **2 MiB before base64**, with additional downscaling as needed. Responses report `path`, `mimeType`, `sourceWidth`, `sourceHeight`, `width`, `height`, `scaleX`, `scaleY`, `downscaled`, `byteLength`, and CLI/wire `data` (base64). Convert preview coordinates to oriented source pixels with `sourceX = previewX / scaleX` and `sourceY = previewY / scaleY`; screen coordinates need an additional capture/display transform.

MCP emits exactly one image block plus metadata text/structured content; it removes `data` from both metadata and the projected MCP schema. Large responses do not raise the 1 MiB request-line limit. Preview does not create files, capture, change clipboard/settings, or increment capture analytics; source data and ordinary capture metadata-only results remain unchanged.

Only request pixels when the user's task calls for inspection/sharing. Ask first for sensitive content and prefer a saved solid-redacted copy returned by `editor.annotate`, never its original. Pixels reach the connected client and may be sent to its model provider: local transport does not promise local model processing. Denial is not permission to recapture or bypass access.

### macOS notification permissions

`notifications.status` (`read` scope) returns `status` (`notDetermined`, `denied`, `authorized`, `provisional`, `ephemeral`, or `unknown`), `alertsEnabled` (whether macOS currently allows alert presentation), and `canRequest`. `alertsEnabled` does not guarantee delivery; macOS may still adjust delivery based on alert style, Focus, or other system choices. This is system permission, separate from the `showSaveNotifications` preference available through `settings.get` / `settings.set`.

With the `settings` scope, `notifications.requestPermission` requests permission only if macOS has not yet asked. The user must answer the macOS prompt; agents cannot grant permission. It returns the same status fields on success or `permission_required` otherwise. `notifications.openSettings` opens macOS notification settings so the user can restore denied permission or adjust alerts. These commands do not change the after-save preference or override Focus, quiet delivery, or other system choices.

```sh
tinyclips notifications.status
tinyclips notifications.requestPermission
tinyclips notifications.openSettings
```

The corresponding MCP tools are `tinyclips_notifications_status`, `tinyclips_notifications_requestPermission`, and `tinyclips_notifications_openSettings`. Windows does not advertise these macOS-only commands and returns `not_supported`.

### Autonomous capture and annotation

**Redact → Find sensitive text** and **Find name or phrase** run locally in the interactive screenshot editor on both platforms. Agent Control, the CLI and MCP cannot request suggestions, retrieve matched text or approve results. Use `editor.annotate` with known bounds and `redactionStyle: "solid"` instead.

`capture.targets` lists display and visible-window targets. IDs are opaque and valid only for the current app session; refresh the list before using an ID after a restart. Display-relative regions use physical pixels with `(0,0)` at that display's top-left. `capture.screenshot` accepts `mode=window` for window-only capture or `mode=windowArea` for a fixed crop of the window's visible bounds on the display with the largest overlap. Window area is clipped to that display, does not follow later window movement, and can include unrelated overlays inside the bounds; its result includes `windowArea: {displayId, region, fixed, clipped}`. OCR remains limited to screen, region, and window-only targets. No picker is shown, and OCR returns recognized text without changing the clipboard.

`editor.annotate` accepts a screenshot path and typed annotation objects for shapes, arrows, lines, pen strokes, text, numbered callouts, emoji, redactions, pointers, magnifying lenses, and spotlights. Bounds and points use source-image pixels from the top-left. It renders to a new library capture and never overwrites the source. It does not open the interactive editor. Redactions accept `redactionLevel` (`light`, `medium`, or `heavy`) and `redactionStyle` (`blur`, `pixelate`, or `solid`). Blur and pixelate are built from the image, so use `solid` for passwords, keys, and other secrets; `light` can stay readable. A `pointer` draws an editable cursor inside its `bounds`, which need a width and height: `pointerStyle` is `arrow` (default; its tip sits 8% across and 4% down the bounds), `hand` (the fingertip, 36% across and 4% down), or `text` (an I-beam centered in the bounds). Size the bounds so the tip lands on the target. `fillColor` defaults to white, `color` is the stroke and defaults to black, `lineWidth` defaults to 2, `opacity` (0 to 1) defaults to 1, and `shadow` (default `true`) adds a soft drop shadow. `pointerStyle` and `shadow` are pointer-only. Images also accept `opacity`. Pointers never change how screenshots are captured.

On either platform, use `style: "lagoon"`, `"berry"` or `"sunrise"` for a shape outline, arrow or line, or supply a `strokeGradient` to override the preset. Closed shapes can also have a separate `fillGradient`. Both accept two `#RRGGBB` colors and an optional `angle` in clockwise degrees (0 to 360; 0 left to right, 90 top to bottom). Missing or null angle follows the shape diagonal or the stroke from the first point to the second. Each gradient replaces only the RGB of its paint: `color` for the stroke, `fillColor` for the interior. Alpha (`#AARRGGBB`) is preserved; a gradient without a color is opaque. Unsupported kinds, invalid colors, out-of-range angles and unknown presets return `invalid_params`.

```json
{"type":"heart","bounds":{"x":24,"y":24,"width":120,"height":120},"lineWidth":6,
 "strokeGradient":{"start":"#6027B9","end":"#C51D63","angle":0},
 "fillGradient":{"start":"#FF896E","end":"#FFDF54","angle":90},"fillColor":"#CCFFFFFF"}
```

Shapes are the types `rectangle`, `ellipse`, `star`, `triangle`, `diamond`, `polygon`, `heart`, `checkmark`, and `xmark`. Each fills its `bounds`, outlined in `color` at `lineWidth`; closed shapes accept an optional `fillColor`, while `checkmark` and `xmark` are open strokes and are never filled. `cornerRadius` (image pixels, default 0) rounds a rectangle, clamped to half its shorter side. A `star` takes `starPoints` (4 to 12, default 5) and `starInnerRatio` (0.2 to 0.9, default 0.45; lower is pointier), and a `polygon` takes `polygonSides` (5 to 12, default 6); these fields are rejected on other types. Stars and polygons point straight up. For example, this draws a gold five-pointed star:

```json
{"type": "star", "bounds": {"x": 40, "y": 40, "width": 120, "height": 120}, "color": "#FFD60A", "fillColor": "#66FFD60A", "lineWidth": 4}
```

To highlight a detail on either platform, add a `magnify` annotation. Its square `bounds` must fit inside the image and be at least one pixel wide. The center is the focus; the width is the lens diameter. `zoom` is a factor from 1 to 5 (default 2). Set `glassOptics` to `false` to remove rim refraction and color fringing while keeping the shadow. Both fields are exclusive to `magnify`. Other markup appears above the lenses. Each lens samples only screenshot pixels, with every redaction applied exactly as the screenshot shows it (blurred, pixelated, or solid) before magnifying, regardless of annotation order. For example, this lens focuses on pixel (300, 200):

```json
{"type": "magnify", "bounds": {"x": 200, "y": 100, "width": 200, "height": 200}, "zoom": 2.5, "glassOptics": true}
```

To draw attention to one area, add a `spotlight`. Its `bounds` are the clear opening, in image pixels inside the image with a positive width and height. Everything outside the opening is tinted with `spotlightColor` (`#RRGGBB`, default `#000000`) at `spotlightOpacity` (0 to 1, default 0.6). `spotlightShape` is `rectangle` (default) or `ellipse`. With `spotlightIncludeBackground` `true` (default) the tint covers the whole output, including any background padding; with `false` it covers only the screenshot, so a decorative background or border stays bright. Other markup, lenses and redactions appear above the tint, and lenses still magnify the untinted screenshot. A spotlight is not a redaction: use `redact` to hide anything. A request may contain at most one spotlight; a second one, or an invalid shape, color, opacity, or boolean, rejects the whole request without saving. These fields are rejected on other types. For example:

```json
{"type": "spotlight", "bounds": {"x": 120, "y": 80, "width": 400, "height": 220}, "spotlightShape": "ellipse", "spotlightOpacity": 0.7}
```

To overlay a logo or another screenshot, pass `type: "image"` to `editor.annotate` (`edit` scope). Choose a saved still PNG, JPEG or WebP directly in a configured capture folder or from the Library/Recent list. Supply its absolute `imagePath`; links, arbitrary files and clipboard contents aren't accepted. Each file must be at most 128 MiB and fit the device's image limits. Distinct overlays share a 32-megapixel budget; reuse the same path to place an image multiple times.

```sh
tinyclips call editor.annotate --params '{"path":"/Users/me/Pictures/TinyClips/Screen.png","annotations":[{"type":"image","imagePath":"/Users/me/Pictures/TinyClips/Logo.png","bounds":{"x":32,"y":24,"width":160,"height":80},"rotationDegrees":-10,"opacity":0.8,"cornerRadius":12,"dropShadow":{"enabled":true,"offsetX":-2,"offsetY":4}}]}'
```

After orientation correction, the overlay fills the exact positive `bounds` you give in source pixels. Keep that rectangle inside the screenshot. `rotationDegrees` rotates it clockwise about its center (−180 to 180, default 0); overflow is clipped. `cornerRadius` is 0–100 px (default 0), capped when drawn at half the shorter side. `dropShadow` is black and off by default. Set `enabled: true` to use it; `blur` is 0–100 px (default 4), `opacity` is 0–1 (default 0.35), and `offsetX` and `offsetY` are −100 to 100 px (default 2 each, positive right/down). Top-level `opacity` (0–1, default 1) fades the image and its shadow together without changing `dropShadow.opacity`. If any input fails, no copy is published. Success returns a new path; neither input changes. The command never invokes a picker, takes another screenshot or edits a draft.

Annotation selection and right-click deselection are interactive-editor-only; agents specify annotation styles directly.

The screenshot editor puts callouts under **Text**. For automation, use `type: "text"` for no callout and `type: "callout"` for a bubble. Give a callout nonblank `text`, body `bounds`, and exactly one tip in `points`, in source-image pixels. `bounds.height` is a minimum; wrapped text can grow the body. The resulting body, outline, and pointer must fit inside the image or the command returns `invalid_params`.

Optional `calloutShape` selects `rectangle` (default), `oval`, or `thought`. The rectangle and oval start as a solid red fill (`#E5342E`) with white text and no visible outline, and have a pointed tail. A thought bubble is a white cloud with a trail of dots, dark text (`#202124`), and a 3 px red outline (`#E5342E`). Explicit `fillColor`, `textColor`, outline `color`, and `lineWidth` override these defaults. `pointerWidth`, `cornerRadius` (rectangle only), and `padding` are image pixels from 0 to 500, defaulting to 24, 6, and 8. `lineWidth` accepts 0–200 and `fontSize` accepts 1–1000 (default 28). An agent callout keeps the width you give it and wraps its text inside; only callouts made in the editor size themselves to their text. For example:

```json
{
  "path": "/path/to/screenshot.png",
  "annotations": [{
    "type": "callout",
    "calloutShape": "thought",
    "bounds": { "x": 80, "y": 40, "width": 220, "height": 50 },
    "points": [{ "x": 180, "y": 260 }],
    "text": "Start here"
  }]
}
```

On macOS and Windows, **Replace Image** is available only in the screenshot editor. A person must review the whole image before copying or saving because existing masks may no longer cover sensitive content. Agent Control cannot replace the image, confirm the review, or export the open draft. `editor.annotate` reads the saved file, not the draft.

Studio annotation Copy/Paste is also UI-only. It transfers one annotation through the system clipboard between clips or editor windows; Agent Control does not read or write that clipboard. Existing direct annotation editing commands are unchanged.

### Screenshot editor windows on macOS

Use headless capture and annotation commands for autonomous work. `editor.open` explicitly brings up UI for a person; reopening the same screenshot reuses its existing editor without losing edits. Different screenshots keep separate windows in the same application.

To open an MP4 or MOV from the Clips Library directly in Studio, use `tinyclips editor.open path="<file>" studio=true`. This needs `edit`. For videos outside the library, use **Open With → Tiny Clips** in Finder or File Explorer.

For scripts and MCP calls, pass `resultFormat=standard` to get `{"opened":true,"path":"<absolute path>","editor":"studio"}` on either OS. Omit it for compatibility with older apps and clients: the legacy `opened` field is a path on macOS and a boolean on Windows.

`editor.list` needs `read` and returns `{"editors":[...]}`. Each screenshot session has `id`, `path`, and `canCloseSafely`, plus `reason` when unsafe: `unsavedChanges`, `unsavedCapture`, `saving`, `notReady`, or `busy`. On Windows, `path` is `null` while the screenshot exists only as an unsaved temporary file (for example, with **Save file to disk** off).

`editor.closeAll` needs `edit` and takes no parameters. It closes only sessions that can close without saving or discarding work, and never shows a prompt. It returns `{"closed":["session-id"],"remaining":[...]}`, where remaining objects have the same shape as `editor.list`. Remaining windows are a partial outcome, not a claim that everything closed. A new editor opened during cleanup is not included in that cleanup's targets, but is included in `remaining`. Review unsafe windows with the user; no force-discard option exists.

These commands cover screenshot editors only, not frames grabbed from a video, Studio, or video/GIF trimmers. They work on macOS and Windows. The interactive **Close All Screenshot Editors** action (macOS: menu bar, ⌥⌘W; Windows: the editor's **More** menu, Ctrl+Shift+W) additionally offers normal unsaved-work confirmations, one window at a time, and Cancel stops the operation.

The `screenshotEditorDefaultTool` setting picks the tool selected when the interactive screenshot editor opens: `move`, `background`, `crop`, `rectangle`, `ellipse`, `shape`, `arrow`, `line`, `pen`, `text`, `number`, `emoji`, `redact`, `pointer`, or `magnify`. The existing `callout` value opens **Text** with **Rectangle** selected. The value `shape` opens **Shape** with the last shape used. The built-in default is `background` on macOS and Windows. This setting has no effect on `editor.annotate`.

### Trimming and frames

`editor.trim` takes a video or GIF `path` plus `start` and `end` in seconds and saves a trimmed copy; an `end` past the media length is clamped. Pass `removeAudio: true` to drop a video's audio. GIFs keep each frame overlapping the range, and the result reports the actual `start`, `end`, and `frameCount`. `editor.saveFrame` saves a single still image from a video at `time` seconds, or from a GIF at `time` or a zero-based `frame` index. Windows saves frames as PNG; macOS uses the configured screenshot format. Both commands need the `edit` scope, add a new library item, never overwrite or delete the source, and do not open a trimmer window.

### Targeted recording and scrolling capture

On macOS, if the selected window is no longer available at recording start or restart, `recording.status` reports `not_found` instead of recording the display. Refresh `capture.targets` and select the window again. Scrolling screenshots still stitch the window's visible, display-clipped area.

`recording.startVideo` and `recording.startGif` accept the same target parameters as `capture.screenshot`, including explicit `mode=windowArea`. They start against the chosen screen, display region, window-only target, or fixed window area without opening a picker or recording setup window, and use saved recording settings, including any configured countdown. On both platforms, `mode=window` follows the selected window and excludes unrelated windows. Use `mode=windowArea` if you need separate menus or dialogs visible over it. Window-area start results include the resolved display-local physical-pixel rectangle and whether it was clipped. On Windows, if the window area's display changes before the recording starts, the start fails with `conflict`; refresh `capture.targets` and start again. `recording.status` reports progress; `recording.stop` saves the result without opening a trimmer. GIF takes started by agents run until `recording.stop` or their capacity (at most 900 frames and 1/16 of memory up to 1 GiB), and then stop by themselves as if stopped, so poll `recording.status` rather than assuming the take is still recording. `studio: true` on `recording.startVideo` creates a Studio recording.

On **macOS and Windows**, `recording.startVideo` also accepts optional `microphone` and `camera` booleans, including with `studio: true`. Omit either to use its saved preference, or set it to `false` to prevent that device from being captured in this take (not just mute the export). Only `record` scope is needed; saved preferences are never changed. `true` is allowed only when the user has already enabled that device in Tiny Clips **and** the OS has already granted device access; otherwise the command returns `permission_required`, without requesting permission. This also applies when omitted options resolve to an enabled saved preference; macOS permissions that have not yet been determined must be granted by the user first. Access and opt-in are checked again after the countdown and on restart. `recording.status` includes effective `microphone` and `camera` capture booleans, so a failed device start is not reported as enabled. Windows includes these booleans in its start response too. macOS preserves its asynchronous startup/countdown: `started: true` accepts the start request, not a guarantee that device startup has finished. Poll status for effective capture and check its optional `error: {code, message}` for permission or device failures after acceptance; the error clears at the next recording setup or restart. If an agent-started take's file stops accepting frames, the take stops by itself and `error` says so. macOS device booleans reflect running sessions, so are false during countdown and startup until a session runs. While a take is paused, `camera` is false until its session runs again, but `microphone` stays true: the microphone stays on and its audio is discarded until the take resumes. System audio is unchanged; disabling the microphone alone does not guarantee a silent video. GIFs capture neither device and do not accept these options.

On macOS and Windows, `stopped: true` acknowledges the stop request, not a successful save. After stopping an agent-started video or Studio recording, poll `recording.status` until `state` is `idle` and check `error`. A Studio project save failure is reported even if the screen recording was saved as a regular video. If Tiny Clips kept a separate camera file, the message distinguishes the video save folder from temporary storage without giving local paths. Windows records a separate camera file only in Studio. On macOS, recovery notes can also describe where an unfinished screen file was kept.

`recording.status` follows the `recording` lifecycle in the contract's root `lifecycles` map. A take moves from `idle` through an optional `countdown` to `recording` and `paused`, then to `processing` while it is saved, and back to `idle`. Starts and `recording.restart` return while the recorder is still starting: until it runs, status reports `idle` with `busy: true`, so poll for `recording` rather than assuming it. `recording.stop`, `recording.togglePause`, `recording.restart` and `recording.discard` need a take that is recording or paused, and return `busy` otherwise; on macOS, `recording.discard` can also cancel the countdown of a `studio.plan.segment.record` take. A take can also move by itself: a countdown elapses, a GIF reaches its capacity, or a failure ends the take.

After `recording.stop`, wait for `idle` with `busy: false`, not for a `processing` sample. macOS returns while processing begins; on Windows, saving may have finished before the command returns.

```sh
tinyclips recording.startVideo mode=window windowId=<returned-window-id> microphone=false camera=false
tinyclips recording.startVideo studio=true microphone=false camera=false
```

The MCP tool `tinyclips_recording_startVideo` accepts the same boolean arguments. Do not use `settings.set` to enable a device as a workaround for missing user consent. On macOS, if a device opt-in or permission has been withdrawn, resuming an agent-controlled take leaves it paused, and restart refuses before discarding it. Stop can still save the existing take.

For long pages, call `capture.scrolling.start` with a target, scroll the page with the agent's own browser or UI tools, and call `capture.scrolling.stop` to save the stitched screenshot directly. Tiny Clips only captures and stitches frames; it does not send scroll input. `capture.scrolling.status` reports `state` (`idle`, `capturing`, or `stopping` while the image is stitched and saved), `active` (true while capturing or stopping), `stopping`, and the frame count; it follows the `scrollingCapture` lifecycle in the contract. `capture.scrolling.cancel` discards the in-progress image and requires the sensitive `discard` approval. Once a stop has begun, cancel returns `busy` and the image is saved. If the user stops the capture from its panel, or it reaches its frame limit, the image is saved to the Library and a later `capture.scrolling.stop` returns `busy`.

### Studio projects

Studio commands work on both platforms. `studio.projects.list` discovers stored projects, including drafts made from existing videos (`isDraft: true`, `isFlat: true`) that also appear in Library → Studio → Projects and Settings → Studio → Drafts. It also includes unreadable Library entries with their `projectId` and `isReadable: false`; these have no metadata from the damaged project file, but can still be passed to `studio.project.delete`. Readable entries have `isReadable: true`; a draft saved by recording a take for another project also has `takeOf: { projectId, name }` naming that project (the most recently used one when several share the take), and `studio.project.get` returns their project JSON, including `modifiedAt`, timeline, look, and audio settings. Project IDs come from that list and are not filesystem paths. With `edit` scope, `studio.project.open` opens a stored project by ID or brings its existing Studio editor forward.

On macOS and Windows, `studio.project.saveCopy` needs `export` and writes a portable snapshot, including source recordings, into a new `folderName` directly in the configured video folder. Imported videos are copied into the snapshot without moving or changing the originals. It returns `folderPath` and `projectFile`, never replaces an existing destination, and does not link the copy for subsequent saves. An open editor must be ready and its pending changes are saved first.

Library → Studio → Projects has folder and trash buttons for each row. `studio.project.openFolder projectId=<id>` (`read`) opens the separately saved project folder when available, otherwise the working folder. `studio.project.delete projectId=<id>` (`delete`, always requires in-app approval) permanently removes only the Library copy and its managed recordings and edits. Finish recording and close the editor first. Exported videos, imported originals and separately saved project folders are not deleted.

The read-only `studioProjectFolder` setting (`settings.get key=studioProjectFolder`) is where Studio's **Save Project** and **Save Project As** start: the folder chosen in Settings → Files & Saving, or `Studio` inside the video folder when default folders are enabled or no custom folder is chosen. Turning default folders off restores the saved custom choice. A project already linked to a saved folder keeps saving there. Agents cannot change it, and it does not affect drafts, source recordings, project discovery, cleanup, exports, or `studio.project.saveCopy`, which still writes to the video folder.

`studioRevealAfterFirstSave` is a boolean available through `settings.get` and `settings.set` on both platforms. It defaults to `false`. When enabled, Studio selects the project file in Finder or File Explorer after its first successful interactive save. Later saves (including Save As), saves from the close prompt, and `studio.project.saveCopy` do not open a file browser.

`studio.project.edit` accepts a partial `patch` with any of `canvas`, `screen`, `camera`, `scenes`, `zooms`, `edits`, `audio`, `overlays`, and `captions`. Object values merge recursively; arrays replace their whole field. Send both the current project's `modifiedAt` as `expectedModifiedAt` and the opaque `revision` returned by `studio.project.get` as `expectedRevision`. Identity, name, source recordings, cleanup pinning, and export bookkeeping are protected. Edits to an open Studio window use its undo history; edits to a closed project are saved directly. A stale revision is rejected, so fetch the project again before retrying.

New Studio recordings and new plans start in v4. Recordings still support single-source editing, zoom suggestions and source captions, just like v1. `studio.project.get` includes the timeline and shows the recording's effective settings at the top level. Patch those fields, not `timeline` or `mediaSources`. Edits go to the recording's clip, except `canvas` which applies to the project. The revision covers the **whole project**.

Moments a person marked while recording are in the `studio.project.get` JSON as `sources.screen.moments` (and each `mediaSources[].sources.screen.moments`): sorted times in seconds on that source recording. A v1 draft made with the video trimmer's **Continue in Studio** carries the marks from that ordinary recording the same way. Agents can read them, for example to place zooms or annotations, but cannot add, move or clear them: `studio.project.edit` never changes source recordings, neither app offers **Mark moment** during a take an agent started, and **Clear all marks** and jumping between marks are editor actions. See section 9 of [`studio-project-format.md`](studio-project-format.md#9-defaults-for-a-new-project).

For example, `{"canvas":{"size":{"width":1920,"height":1080},"aspect":"auto"}}` sets the whole project's base frame to Full HD without modifying any take. Each dimension must be an even integer from 2 to 8192. Set `size` to `null` to return to source-based sizing. New projects start at Full HD; older projects keep their existing frame until edited. Export resolution can still downscale this canvas.

On a single-source project, `studio.project.edit` can change `overlays.annotations` on both platforms. Lenses draw below all other markup; within each group the last item is on top. Both preview and export place annotations over the camera and under the badge and captions. Read the current array and send the whole list back with your change:

```json
{
  "overlays": {
    "annotations": [
      { "id": "lens", "kind": "magnify", "attach": "screen", "start": 55.2, "end": 58.2, "x": 0.71, "y": 0.22, "zoom": 2.5, "diameter": 0.3, "glassOptics": true },
      { "id": "upgrade-arrow", "kind": "arrow", "attach": "screen", "start": 55.2, "end": 58.2, "x": 0.71, "y": 0.22, "offsetX": -0.25, "offsetY": 0.2, "style": "red", "size": "medium" },
      { "id": "underline", "kind": "line", "attach": "screen", "start": 55.2, "end": 58.2, "x": 0.6, "y": 0.3, "offsetX": 0.2, "offsetY": 0, "fill": "#FFD60A", "size": "small" },
      { "id": "click-here", "kind": "pointer", "attach": "screen", "start": 55.2, "end": 58.2, "x": 0.71, "y": 0.22, "pointerStyle": "hand", "shadow": true },
      { "id": "billing-note", "kind": "callout", "attach": "screen", "start": 55.2, "end": 58.2, "x": 0.1, "y": 0.3, "offsetX": 0.2, "offsetY": 0.15, "text": "Billing lives here now", "style": "dark" },
      { "id": "title", "kind": "text", "attach": "frame", "start": 50, "end": 60, "x": 0.5, "y": 0.9, "text": "Upgrading your plan", "style": "white", "size": "large", "fadeIn": 0.5, "fadeOut": 0.5 },
      { "id": "plan-box", "kind": "rectangle", "attach": "screen", "start": 55.2, "end": 58.2, "x": 0.71, "y": 0.22, "width": 0.18, "height": 0.08, "cornerRadius": 0.01, "shapeFill": "#FFD60A", "shapeFillOpacity": 0.3 },
      { "id": "hide-email", "kind": "redact", "attach": "screen", "start": 40, "end": 60, "x": 0.85, "y": 0.06, "width": 0.2, "height": 0.04, "redactStyle": "solid", "style": "dark" },
      { "id": "done", "kind": "emoji", "attach": "screen", "start": 58.2, "end": 60, "x": 0.8, "y": 0.3, "text": "🎉", "size": "large", "shadow": true }
    ]
  }
}
```

- `start` and `end` are seconds on the source recording. Without an `end` an annotation is never shown.
- `fadeIn` and `fadeOut` (seconds, 0 to 3; omit or 0 for none) ease an annotation in from invisible after `start` and out before `end`, like the title above. When together they are longer than the annotation, both shrink in proportion to fit. A `redact` never fades, so what it hides is never seen. `canvas.markDefaults.fadeIn` and `fadeOut` give the fades that annotations added in Studio start with; an annotation you send through `studio.project.edit` has exactly the fades you send.
- With `attach` `screen`, `x` and `y` are normalized in the screen recording, like a zoom's focus: the annotation follows zooms and crops, keeps its size, and is hidden while that point is out of view. With `frame` they are normalized in the canvas, and it stays where it is.
- `x`, `y` are what an arrow or a callout points at, where a line starts, the hotspot of a pointer, or the center of a text box, an emoji, a shape, or a redaction. `offsetX`, `offsetY` are in canvas short sides and place an arrow's or a line's other end or a callout's box. Text, pointers, emoji, and the area kinds ignore them.
- A `line` is a straight stroke from `x`, `y` to that other end, in `fill` (or the style's color), as thick as an arrow's shaft for `size` and `scale`, with round ends and no head. It is not drawn at zero length. `fillOpacity` (0 to 1, default 1) fades the whole line.
- A `callout` is a box that points at `x`, `y`, and `calloutShape` (`rectangle`, the default, `oval`, or `thought`) picks the shape the way the screenshot editor's **Callout style** does: a rounded box with a pointed tail, an ellipse with a tail, or a cloud with a trail of dots. `calloutShape` is ignored by every other kind (`text` is the same box with no tail), and `fill` and `textColor` color every shape. `calloutShape` is also what a new callout starts with in `canvas.markDefaults.callout`.
- A `pointer` draws the mouse cursor of the screenshot editor's Pointer tool. `pointerStyle` is `arrow` (default), `hand`, or `text`; `x`, `y` is its hotspot (the arrow's tip, the hand's fingertip, or the I-beam's center). It is `size` and `scale` big (small, medium, large is 3.5%, 5%, 7.5% of the canvas's shorter side), filled with `fill` (default white) and outlined in `textColor` (default black); `style` does not change it. `fillOpacity` (0 to 1, default 1) fades the whole cursor and `shadow` `true` adds a soft drop shadow. Both are the same on macOS and Windows.
- An `emoji` draws its `text` in color, with no box, at `size` and `scale`; `shadow` `true` adds a soft drop shadow. `style` and the colors do not change it, and the emoji art is each platform's own.
- `magnify` centers a live lens at `x`, `y`, including any visible camera and click rings. Its optional fields are `zoom` (1–5, default 2), `diameter` (0.05–1 of the shorter video-frame side, default 0.3) and `glassOptics` (default `true`; `false` keeps a plain circle with a shadow). Lenses sample the picture with redactions applied (blurred, pixelated, or solid), but not spotlight tint, other lenses, captions, or other annotations. Native editors also support lenses on multi-clip timelines; as with other annotations, global Agent edits there return `not_supported`.
- `spotlight` keeps the area `x`, `y`, `width`, `height` clear and tints everything outside it, like a stage light. `spotlightShape` is `rectangle` (default) or `ellipse`, `spotlightColor` is the `#RRGGBB` tint (default `#000000`), `spotlightOpacity` is 0 to 1 (default 0.6), and `spotlightIncludeBackground` `false` tints only the screen and camera, leaving the background and padding as they are (default `true`, the whole frame). Fades work as for other kinds; `rotation`, `style`, `size` and `scale` are ignored. Only one spotlight shows at a time: spotlights on one clip may touch end to start but must not overlap in time, and `studio.project.edit` rejects a patch whose spotlights overlap without changing the project. Lenses, other annotations, captions and branding stay above the tint. Native editors also support spotlights on multi-clip timelines; Agent edits there return `not_supported` as for other annotations.
- All kinds except `magnify` and `spotlight` use `rotation`, clockwise degrees about its resolved `x`, `y` anchor; omitted rotation is zero. For example, `"rotation":45` turns an emoji, shape, or redaction diagonally. Resize areas with `width`/`height`; resize arrows, lines, pointers, callouts, text, or emoji with `scale` (multiply arrow/line/callout offsets too to reproduce the uniform preview resize). The same properties are available through the shared CLI and MCP `studio.project.edit` tool.
- The shapes (`rectangle`, `ellipse`, `star`, `triangle`, `diamond`, `polygon`, `heart`, `checkmark`, and `xmark`) and `redact` cover an area `width` by `height`, normalized like `x` and `y`. With `attach` `screen` the area grows with a zoom, so it keeps covering the same part of the recording, and it shows while any of it is in view. A shape is an outline in the style's color; `cornerRadius` (canvas short sides, 0 to 0.5) rounds a rectangle, a `star` takes `starPoints` (4 to 12, default 5) and `starInnerRatio` (0.2 to 0.9, default 0.45), a `polygon` takes `polygonSides` (5 to 12, default 6), and `shapeFill` (`#RRGGBB`) with `shapeFillOpacity` (0 to 1, default 0.35) fills the inside of a closed shape. `checkmark` and `xmark` are open strokes and are never filled. Older app versions keep the newer shapes in a project but do not draw them.
- A `redact` hides what is under it: `redactStyle` is `blur`, `pixelate`, or `solid` (filled with the style's color), and `redactLevel` is `light`, `medium`, or `heavy`. Use `solid` for passwords, keys, and other secrets: blur and pixelate can leave large text readable. Put a redaction on `screen` so it stays on what it hides through zooms, and give it a margin around the secret.
- Arrows accept `arrowBend` from −1 to 1: the midpoint's signed distance from the chord divided by its length. Positive bends left from tail to tip, negative bends right, and zero or omission draws a straight arrow. Rotation turns the whole curve. Other kinds ignore it.
- `style` offers solids (`red`, `blue`, `yellow`, `white`, `dark`), gradients (`lagoon`, `berry`, `sunrise`) and outlines (`sticker`, `neon`). Effects apply to arrows, lines, shape strokes and text/callout backgrounds. Remove a custom `fill` and any `strokeGradient` to use the effect. `size` is `small`, `medium`, or `large`.
- On a shape, arrow or line, `strokeGradient` overrides `fill` and `style`. On a closed shape, `fillGradient` replaces `shapeFill` but keeps `shapeFillOpacity` (default 0.35). Both take e.g. `{"start":"#FF6600","end":"#FFF080","angle":135}`. Omit `angle` or use null for the diagonal or tail-to-tip; otherwise use 0–360 clockwise degrees **before** `rotation`.
- Keep any entry you do not understand as it is: a `kind` this version does not draw is stored and left out of the picture.
- On a single-source project, an image or video returned by `studio.project.get` can be moved, resized, rotated, retimed, restyled, or removed through this same annotation array. Preserve its `mediaSourceId` and the rest of the array; the registry itself is read-only to `studio.project.edit`. For images, `mediaOpacity`, `cornerRadius`, `shadow`, `rotation`, `width` and `height` control appearance. Videos additionally use `mediaStart` and `mediaLoop`; they remain silent. On multi-clip projects, use Studio to edit or remove media annotations.
- `fill` and `textColor` are `#RRGGBB` and stand in for the colors of `style`, and `scale`, 0.5 to 3, multiplies `size`. Leave them out for the style's look. A `text` box also takes `fillOpacity` (0 to 1, default 1) to let the picture show through its box while the text stays solid; a `pointer` or a `line` takes it to fade the whole mark. It is rejected on other kinds.
- On single-source projects, the Annotate panel and preview edit this same list. Agents can patch text, emoji, shadow, style, colors, fill opacity, size, area, corners, fill, redaction style and strength, what it is attached to, position, timing, fades, and drawing order within each group. To delete an item, leave it out. Give an annotation a stable `id`: an open editor keeps its selection on an annotation by its `id` through an edit.

The full rules are in section 6.10 of [`studio-project-format.md`](studio-project-format.md).

Studio's Speed slider on both platforms offers 0.25x through 8x in 0.25x steps. Agents use `studio.project.edit` with `patch.edits.speed`, an array of `{ "start", "end", "rate" }` entries in source seconds. A rate of 1 keeps the range editable at normal speed, including after saving and reopening. Existing custom rates remain unchanged until edited; agents are not limited to the slider's steps.

`studio.zoom.suggest` returns proposed automatic zooms without changing the project. To apply them, combine the suggestions with the project's manual zooms and send the resulting `zooms` array through `studio.project.edit`; suggested automatic zooms are replaced, not accumulated.

`studio.captions.check` reports readability and timing problems without changing anything, naming each cue by its place in time order. `studio.captions.fix` makes the safe fixes as one edit and reports what is left. To give a caption that is too short or too fast more time, it uses free time after or before it, borrows spare time from its neighbors, or joins it to a neighbor, as section 15.6 of the [project format](studio-project-format.md) describes; joining removes a cue, so get the project again before naming a cue by its place. `studio.captions.import` replaces the cues with those of SRT or WebVTT `text`, which you pass in rather than a path; set `timing` to `editedVideo` when its times count from the edited video, such as a file made from an exported video. Both edits take `expectedModifiedAt` and `expectedRevision`, like `studio.project.edit`, and return the new `revision`. To correct a caption, use `studio.project.edit` to replace `captions.cues`, emptying the `words` of what you change. Splitting, merging, and retiming cues, which the Captions panel offers on both platforms, have no commands of their own: replace `captions.cues` the same way, following section 15.5 of the [project format](studio-project-format.md). `studio.captions.export` writes the captions the video has, timed to the edited video, to a new `.srt` or `.vtt` directly inside the configured video-save folder, and the extension chooses the format. It never overwrites a file. Captions in cut or sped-up parts of the video are left out, because those parts have no sound.

To draw captions into the picture, set `overlays.captions` through `studio.project.edit`: `enabled`, `size` (`small`, `medium`, `large`), `position` (`bottom`, `top`), and `appearance` (`classicOutline`, `contrastPanel`, `boldImpact`, `cleanShadow`). The next `studio.export` then has them in its picture, on either platform. Viewers cannot turn them off, so export a file with `studio.captions.export` as well when that matters.

For a single recording, send this `patch` to `studio.project.edit` with the current revision and modification time. The two objects merge independently:

```json
{"overlays":{"cursor":{"size":1.5,"clickBounce":true,"clickBounceStyle":"spring","clickBounceAmount":0.5},"clicks":{"enabled":true,"style":"ripple","color":"#0088FF","size":60,"strokeWidth":4,"opacity":0.8,"duration":0.5}}}
```

- `cursor` affects only pointers recorded separately from the video. Use `enabled`, `size` (0.25–10, i.e. 25% to 1000%, default 1), `smoothing` (0 as recorded to 1, default 0.5), `hideWhenIdle` (default `false`), `idleDelay` (0.5–10 seconds, default 2) and `clickBounce` (default `false`). A size of 1 is as large on screen as the pointer was when recorded, including a larger pointer size set in the system's accessibility settings. Bounce briefly enlarges or shrinks the pointer around its hotspot, even when click highlights are off. `clickBounceStyle` is `pop` (default; grows and eases back), `press` (shrinks and eases back) or `spring` (overshoots, dips under its size and settles), and `clickBounceAmount` (0.1–0.8, default 0.35) is how far the size changes, as a fraction of it. Omit either for its default. See [§6.11](studio-project-format.md#611-the-pointer).
- `clicks` affects the highlights at recorded clicks. Use `enabled`, `style` (`ring` default, `ripple`, `pulse`, `target`, `burst` or `confetti`; omit for `ring`), `color` (`#RRGGBB`), `size` (10–200 points across), `strokeWidth` (1–12 points; `pulse` and `confetti` do not use it), `opacity` (0.1–1) and `duration` (0.1–2 seconds). Neither setting creates new click events. Multi-clip global overlay edits return `not_supported`; edit individual clips in the Pointer inspector. See [§6.7](studio-project-format.md#67-drawing-rules).

`studio.captions.generate` makes a project's captions from its recording's sound, on this computer, replacing the ones it has as one edit, and returns how many it made and the language it heard. It takes `expectedModifiedAt` and `expectedRevision`, and it can take a long time. `studio.captions.models` lists the speech models with their sizes, which are installed, and which is selected. `model` chooses one; without it, the selected model is used. On a Mac the only one is `AppleSpeech`, the speech recognition built into macOS, listed with its `languages`. It does not detect the language, so pass `language` as a BCP 47 tag, or it listens for the system's. Macs need macOS 26 or later and hardware that supports it. Any other Mac does not advertise either command and answers `not_supported`, though it can still import captions, and Windows answers `invalid_params` for `AppleSpeech`. When it hears no speech, it answers `internal` and leaves the captions as they were: try another `language` on a Mac, or another `model` on Windows. A model that is not on the computer is an `invalid_params` error unless `allowModelDownload` is true, because the download can be gigabytes, so ask before setting it.

`studio.export` requires an explicit MP4 path directly inside the configured video-save folder. It never overwrites an existing file or writes inside the project/source folders. A successful export is added to the library and linked back to its Studio project.

`studio.export` takes an optional `resolution` (`source`, `2160p`, `1440p`, `1080p`, `720p`, or `480p`) and `quality` (`best`, `high`, `standard`, or `small`). A video keeps the shape of its canvas, fits inside the named frame turned to match the canvas, and is never scaled up, so check the `width` and `height` it reports. It also reports the video `codec` it wrote (`h264` or `hevc`): the `videoCodec` setting, except that a Mac without a usable HEVC encoder for that size writes H.264 instead. `source` is the canvas at its own size, which can be larger than 4K; past 4K, the largest size the PC or Mac can encode varies, and a size it cannot encode fails with an error suggesting 4K or smaller. Omitted or null values use the choices last made in Studio's Export popup, which start at `1080p` and `high`; agents can read and set them as the `studioExportResolution` and `studioExportQuality` settings. `studio.export.options` is the read-only view of the same popup: the resolutions offered for a project with their sizes, and each quality's video bitrate and estimated file size at the chosen resolution.

`studio.export` holds its request open until the render ends. To export without blocking, call `studio.export.start` with the same parameters. It makes the same checks, so a bad path, a plan with nothing recorded, or captions that need review fail at once with the same errors. It then returns a job with `jobId`, `projectId`, `outputPath`, `state: "running"`, `progress`, and `cancelRequested`. Poll `studio.export.status` with the `jobId` (`read` scope). `progress` runs from 0 to 1, and the job ends `succeeded` with `result` (what `studio.export` would have returned), `failed` with `error: {code, message}`, or `cancelled`. `studio.export.cancel` (`export` scope) asks a running job to stop: the job stays `running` with `cancelRequested: true` until the render stops, then becomes `cancelled`, and nothing is left at `outputPath`. Cancelling a finished job changes nothing. One agent export job runs at a time; while one runs, `studio.export.start` returns `busy`. Jobs last until Tiny Clips quits, and the 20 newest finished jobs are kept; an unknown or forgotten `jobId` is `not_found`. While a job renders, its project cannot be deleted. Quitting cancels a running background job and waits for its temporary files to be removed. The states and their moves are the `studioExport` lifecycle in the contract.

```sh
tinyclips studio.export.start projectId=<id> outputPath=~/Movies/TinyClips/demo.mp4 resolution=1080p
tinyclips studio.export.status jobId=<returned-job-id>
```

`studio.export.audio` writes only the sound of a Studio project, the same mix and length a full `studio.export` has: original audio, narration, volume, mutes and silences, voice cleanup, cuts, speed changes and transitions. Its `outputPath` follows the same rules as a video's: a new file directly inside the configured video-save folder, never overwriting and never inside the project/source folders. The extension chooses the format: `.m4a` (AAC) or `.wav` (16-bit PCM, lossless) on both platforms, and `.mp3` on Windows only; a Mac answers `not_supported` for `.mp3` because macOS has no MP3 encoder. Every file is 48 kHz stereo. `quality` (`small`, `standard`, `high`, `best`) is 96, 128, 160 or 192 kbps for M4A and 128, 192, 256 or 320 kbps for MP3. Omitted or null, it uses the choice last made in Studio's **Export Audio**, which starts at `high`; WAV ignores it. The result reports `path`, `format`, `quality` and `bitrate` (both null for WAV), `durationSeconds`, `sampleRate` and `channels`. An audio file is not added to the project's export list or to the Library, so it does not count as exporting a draft. A plan with nothing recorded yet, or a project with no sound at all, is `invalid_params`. Finished captions are not part of the sound, so they never make an audio export a `conflict`. Plan steps and Highlights have no audio export.

`studio.export.frame` saves one frame of a Studio project's finished video as a PNG, drawn as `studio.export` draws it: background, zooms, camera, annotations with their fades, pointer and click effects, and finished captions shown in the picture. `time` is required: seconds into the finished video, from 0 up to its length, where the length itself is the last frame. `outputPath` is a new `.png` directly inside the configured video-save folder, under the same rules as a video's: it never overwrites and is never inside the project/source folders. The PNG is the canvas at its own size, at most 3840 pixels on its long side and never scaled up; the result reports `path`, `time`, `width` and `height`. A frame is not added to the project's export list, the Library or recent captures. A plan with nothing recorded yet, or a `time` past the end, is `invalid_params`; finished captions that need review are a `conflict`, as for `studio.export`. Use it for a thumbnail or a still for docs.

#### Assemble a Studio timeline

Check `session.hello.commands` before using `studio.timeline.*` on macOS or Windows: older app versions may not support assembly. For MCP, replace dots with underscores and prepend `tinyclips_` (for example `tinyclips_studio_timeline_import`).

Run `tinyclips studio.timeline.get projectId=<id>` with `read` scope. Its `clips` are in playback order and have stable `clipId`, `sourceId`, source bounds and `projectStart`/`projectEnd` in edited output seconds. `sources` includes recording vs. flat-video kind, dimensions, duration and available layer metadata. Looking at a single-source project does not upgrade it.

Every mutation takes `projectId`, `expectedModifiedAt` and `expectedRevision`. Use `modifiedAt` and `revision` from `studio.timeline.get` or `project.modifiedAt` and `revision` from the last edit. Edits are atomic and undoable in an open editor. On `conflict`, read the current timeline and reconcile IDs and times; do not blindly retry.

| Command | Additional parameters | Effect |
|---|---|---|
| `studio.timeline.import` | `path`, optional `mode`, `projectTime` | Copy a regular MP4/MOV directly in a configured capture folder or returned by `library.list`. Default `mode=library` imports a linked single recording (v1 or eligible v4) with its current edits, camera and events. Other linked timelines return `not_supported`. Choose `mode=file` to import the rendered video as a flat clip, with no separate camera or events. Both modes have the same path restrictions. For files elsewhere, use Studio's file picker. |
| `studio.timeline.insert` | `clipId`, optional `projectTime` | Duplicate the clip with its edits and a new ID, sharing its source. |
| `studio.timeline.move` | `clipId`, `index` | Reorder to the zero-based **final** index. |
| `studio.timeline.split` | `clipId`, `sourceTime` | Split at a playable point in the clip, in **source** seconds. The left clip keeps its ID. |
| `studio.timeline.trim` | `clipId`, `sourceStart`, `sourceEnd` | Narrow the clip to a playable source interval; source files are unchanged. |
| `studio.timeline.transition` | `clipId`, `kind` | Set the join **into** this clip from its predecessor: `cut` (default), `fadeThroughBlack`, `fadeThroughWhite`, or `crossDissolve`. The first clip has no join. |
| `studio.timeline.audio` | `clipId`, audio edits | Edit an existing video clip or narration. See below. No file, device or source-registry access. |
| `studio.timeline.remove` | `clipId` | Remove a video clip, not its source. Refuses the final clip. No discard/delete approval is implied. |
| `studio.timeline.record` | Optional `projectTime` and the usual recording target and device choices | Record a native segment for the specified destination. Requires **both `record` and `edit`**; the other mutations need `edit` only. |

`projectTime` is in **edited output seconds**. Omit it to append, use the incoming clip's `projectStart` to insert before it, or insert inside a clip to split it and insert in one edit. Clips meet with a cut unless a transition is set. Color fades do not move the clips; a cross-dissolve overlaps their pictures and audio by up to 0.5 seconds. Inside that overlap, insertion targets the incoming clip. Read `studio.timeline.get` again after a join or trim changes timing: each clip includes its stored `transitionIn`, and active effects include `transitionStart` and `transitionEnd` in project seconds.

```sh
tinyclips call studio.timeline.import --params '{"projectId":"<id>","expectedModifiedAt":"<timestamp>","expectedRevision":"<revision>","path":"/Users/me/Movies/Part 2.mp4","projectTime":5.25}'
tinyclips call studio.timeline.transition --params '{"projectId":"<id>","expectedModifiedAt":"<latest-timestamp>","expectedRevision":"<latest-revision>","clipId":"<incoming-clip-id>","kind":"crossDissolve"}'
```

`studio.timeline.record` uses the `recording.startVideo` capture path, saved opt-ins, OS permissions and countdown. `started: true` is not an insertion receipt. Use `recording.status`, `recording.togglePause` and `recording.stop` as usual; restart/discard still require sensitive approval. After stopping, wait for processing to finish, inspect `recording.status.error` and `recording.status.studioTake`, then read the timeline again. `studioTake: { takeProjectId, inserted }` names the finished take's separate Studio draft and whether the destination received its copy; like `error`, it stays until the next capture starts. If access or the destination revision changed, the destination is unchanged and a successfully finalized take remains a separate Studio draft. A successful insert does not delete the original draft: the inserted source reports it as `takeProjectId` in `studio.timeline.get`, and `studio.projects.list` reports the draft's `takeOf`. Both are read-only links. Each project keeps its own media, and removing the draft remains a separate `studio.project.delete` with its usual approval.

When `studio.timeline.audio` is advertised, `studio.timeline.get` includes `clips[].audio` (effective mute, volume and silences), `audioSources` (IDs and durations), and `audioClips` (narration IDs, names, timing, mute and volume). Use the same `projectId`, `expectedModifiedAt`, `expectedRevision` and `clipId` as other edits. Both kinds accept `muted` and `volume` (0–1). For a video, `silences` replaces the whole array of `{start, end}` in **original source seconds**; `[]` clears it. Each silence affects only that clip. For a narration, use `projectStart` in **edited video seconds** and `sourceStart`/`sourceEnd` in its audio file, or `remove: true` alone. Removal keeps the media. The reported `projectEnd` can exceed `duration`: that tail is not played. Discovery and whole-clip gain/mute never upgrade a single recording. Adding a silence upgrades v1 and v2 projects to v3; v4 projects stay at v4. Only the user in Studio can record or import narration. Music (see [project format §18.2](studio-project-format.md#182-music)) is UI-only: `audioClips` leaves it out, and `studio.timeline.audio` answers `not_found` for a music clip ID. Original recordings and existing captions are **not redacted** by a mute.

On macOS and Windows, when `session.hello.features` includes `studio.voiceCleanup.v1`, `studio.timeline.audio` also accepts on-device voice cleanup. `voiceCleanup` applies to a video clip's microphone track or to a narration; `systemCleanup` applies to a video clip's computer audio, or to its single mixed track, and is never applied unless you set it. Each is a partial `{reduceNoise, noiseStrength, levelVoice, levelStrength}` object (strengths 0–1); omitted fields keep their current values. `studio.timeline.get` reports `clips[].audio.voiceCleanup`, `clips[].audio.systemCleanup` and `audioClips[].voiceCleanup` once set. Cleanup changes only the mix, never source files or takes, and finished captions then need review in Studio. The CLI and MCP bridge refuse these fields for apps that do not advertise the feature.

```bash
tinyclips call studio.timeline.audio --params '{"projectId":"<id>","expectedModifiedAt":"<timestamp>","expectedRevision":"<revision>","clipId":"<video-clip-id>","voiceCleanup":{"reduceNoise":true,"noiseStrength":0.6,"levelVoice":true}}'
```

```bash
tinyclips call studio.timeline.audio --params '{"projectId":"<id>","expectedModifiedAt":"<timestamp>","expectedRevision":"<revision>","clipId":"<video-clip-id>","silences":[{"start":2.5,"end":4}]}'
```

A v4 timeline qualifies as a single recording only with one full-range clip of its sole owned native recording and no plan, narration, original-audio silences or finished caption track. Trim, cuts and speed in `edits` are fine. For all other timelines, including v2 and v3, `studio.project.edit` can patch only `canvas`. `studio.zoom.suggest` and source caption operations (check, import, fix, generate and caption-file export) return `not_supported` rather than guessing which clip to edit. `studio.export` renders the assembled movie and its mix; see [project format §18](studio-project-format.md#18-narration-and-original-audio-silences-v3).

[Finished captions](studio-project-format.md#19-finished-captions-v4) are reviewed and applied **in Studio**, not through `studio.captions.*`. `studio.export` respects the saved output choice. An active finished track suppresses all clip captions even in gaps or with drawing off. If an audio edit or take change would make the movie draw stale text, export returns `conflict` before writing a movie. Have the user review or regenerate in Studio, or explicitly export one movie there without captions. There is no unattended override.

#### Add an image or video overlay

When `session.hello.commands` lists `studio.annotation.media.add`, an agent with `edit` scope can put a logo, screenshot or short clip on a Studio clip as a timed annotation. It takes the usual `projectId`, `expectedModifiedAt` and `expectedRevision`, a `clipId` from `studio.timeline.get`, `kind` (`image` or `video`) and `path`. The path rules are those of `studio.timeline.import`: a regular file, not a link, directly in a configured capture folder or returned by `library.list`. Files elsewhere need the Studio editor's **Image** or **Video** tool.

| `kind` | Files | Notes |
|---|---|---|
| `image` | PNG, JPEG, WebP; HEIC/HEIF on macOS only. Under 128 MB and 32 megapixels | Shows for 3 seconds unless `end` is given. |
| `video` | MP4, M4V, MOV up to 2 GB and 4096 pixels on the longer side | Unless `end` is given, shows for as long as it plays from `mediaStart` on the clip's edited clock, up to the clip's end. `mediaStart` (seconds into the file, before its last 0.1 s) and `mediaLoop` (play again instead of holding the last frame) are video-only. |

Tiny Clips decodes the file before copying it into the project, so a damaged file or one in the wrong format for `kind` returns `invalid_params` and changes nothing. Files are never converted. `start` and `end` are the clip's **source** seconds, like other annotations: `start` defaults to the clip's `sourceStart`, and the overlay must last at least 0.1 s inside the clip. `attach` is `frame` (the default, placed in the canvas) or `screen` (placed in the recording, so it moves with zooms). `x` and `y` are the center (0 to 1, default 0.5). `width` (0.01 to 1, default 0.25) is a share of the canvas or screen width; the height keeps the file's shape, and the width shrinks when the height would not fit. `opacity` defaults to 1.

The result has `annotationId`, the new `sourceId` (an image already in the project shares its file), `kind`, the `start` and `end` used, and the new `modifiedAt` and `revision`. The edit is one undo step in an open editor. A project below [format version 4](studio-project-format.md) is updated to it, so older app versions can no longer open the project. If the project or the file changes while the file is copied, or access is withdrawn, the result is `conflict` or `missing_scope` and the copy is removed.

Overlays play **without sound**: an agent cannot add audible media, and a video's own sound never reaches the edited mix or its captions. Moving, retiming or removing an overlay afterwards uses `studio.project.edit` on a single recording; on other timelines, use Studio.

```sh
tinyclips call studio.annotation.media.add --params '{"projectId":"<id>","expectedModifiedAt":"<timestamp>","expectedRevision":"<revision>","clipId":"<clip-id>","kind":"image","path":"/Users/me/Pictures/TinyClips/Logo.png","x":0.9,"y":0.1,"width":0.15}'
```

#### Plan a Studio video

A plan is an ordered list of segments, each with a `title` and optional `notes`, `script`, `layout`, and capture and recording intents. Segments are recorded or imported in any order, and each one keeps its takes. Check `session.hello.commands` for `studio.plan.get` first: older app versions don't have plans. The model is in [project format §17](studio-project-format.md#17-plans), and templates in [`studio-plan-template-format.md`](studio-plan-template-format.md).

| Command | Scope | Effect |
|---|---|---|
| `studio.plan.get`, `studio.plan.next` | `read` | Read the plan, or just the first segment still to record (`null` when none is left). A project without a plan reports `planned: false`. |
| `studio.plan.create` | `edit` | Without `projectId`, create a Library project with nothing recorded yet, from `templateId` or with one blank segment. With `projectId` and both tokens, plan an existing timeline: each run of clips from one source becomes a recorded segment. |
| `studio.plan.edit` | `edit` | Apply `ops` in order as one atomic, undoable edit: `add`, `update` (with `clear` to remove fields), `move`, `remove` (keeps media), `setInclusion` (`include`, `skip`, `exclude`), and `applyTemplate`. |
| `studio.plan.segment.import` | `edit` | Import an MP4/MOV as a new take of `segmentId`, with the path rules and modes of `studio.timeline.import`. |
| `studio.plan.segment.record` | `record` and `edit` | Record a new take of `segmentId`, like `studio.timeline.record`. |
| `studio.plan.take.select` | `edit` | Make another take of the segment active. |
| `studio.plan.take.delete` | `delete` | Permanently delete a take and the recordings only it uses. Always asks for in-app approval and clears an open editor's undo history. |
| `studio.plan.template.list`, `studio.plan.template.get` | `read` | List built-in and saved templates, or read one as its `.tinyclips-plan.json` content. |
| `studio.plan.template.save`, `studio.plan.template.import` | `edit` | Save a project's plan, or the text of a template file (not a path), as a template on this computer. A name in use is a `conflict` unless `replace` is true. |
| `studio.plan.template.export` | `export` | Write a template to a new `.tinyclips-plan.json` directly inside the configured video folder. |
| `studio.plan.template.delete` | `delete` | Delete a saved template; built-in ones can't be deleted. Always asks for in-app approval. |

Every command that changes a project takes `projectId`, `expectedModifiedAt` and `expectedRevision`, like the timeline commands, and returns the plan with the new `modifiedAt` and `revision`. A take that lands becomes the segment's active take on the timeline; earlier takes stay with the segment, stashed off the timeline, until you select or delete them. Skipping or excluding a segment takes its clips off the timeline without deleting anything, and including it again puts its active take back.

A segment's `capture` intent (a display by name or index, a window, a normalized region, or `camera` for the camera and microphone alone) is for the guided recorder in the app, which always confirms the devices with the user before it records. Window recordings always ask the user to choose a window; legacy `capture.window` app-name and title hints are retained but ignored. Agents aren't given a resolved target: pass `mode`, `displayId`, `windowId` or `region` from `capture.targets` to `studio.plan.segment.record`. That command never opens the camera-only recorder: for a segment whose capture is `camera` it still records the target you pass, and an agent that wants a camera-only take can import one with `studio.plan.segment.import`. The segment's `recording` intent supplies the microphone and camera defaults for that take only, and still needs the user's existing device opt-in and OS permission. After `recording.stop`, wait for `recording.status` to be idle; its `studioTake` is `{ takeProjectId, inserted, segmentId, takeId }`. A take that couldn't be inserted stays a separate Library draft.

A project with nothing recorded yet reports `planOnly: true`. `studio.export` refuses it with `invalid_params` until a segment has a take.

To send one step on its own, pass `segmentId` to `studio.export`. It renders only that included, recorded segment's active take, with the transitions between its own clips but none into or out of other steps, so the movie starts at the step's first frame and includes all of it, even where the full movie dissolves into the next step. The project, its timeline and its export list are not changed, and the movie is not linked to the project. Private notes, scripts, other takes and paths never reach the movie. Narration that overlaps the step is left out unless `includeNarration` is `true`. Finished captions were reviewed for the whole movie, not the step, so a step that would draw them returns `conflict` unless you pass `captions: false`. `captions: false` always leaves finished captions out of that movie only, even when they are already reviewed for the step. Only a person can review a step's captions, in Studio's **Export step**. A segment that is unknown, not recorded, skipped or excluded is `invalid_params`, and `includeNarration` or `captions` without `segmentId` is `invalid_params`. The result also reports `segmentId` and the `narration` clip IDs it included. See [project format §17.7](studio-project-format.md#177-exporting-a-step). The app's "how do you want to start?" chooser and its `studioAskHowToStart` setting are UI-only; agent commands never see the chooser.

**Plan → Chapters** and **Demo Kit** are interactive on both platforms, with no commands of their own. Highlights, a project's own and each recorded step's, have commands: see [Studio highlights](#studio-highlights). Chapter review only copies text. To list chapter times, take each included, recorded segment's first clip (`clipIds` in `studio.plan.get`) and its `projectStart` in `studio.timeline.get` ([§17.6](studio-project-format.md#176-reviewing-chapters)). A Demo Kit needs a person to choose and review its files; agents can export the full movie or one step with `studio.export`, a highlight as an MP4 or GIF with `studio.highlight.export`, and subtitles with `studio.captions.export` instead.

In the video trimmer, **Continue in Studio**, **Annotate This Frame** and **Make GIF from Selection** are interactive, as are the GIF editor's and Studio's **Annotate this frame** and Studio's **Make GIF…**. Their agent equivalents are `editor.open` with `studio: true` for a Library video, `editor.saveFrame` followed by `editor.annotate` for a video frame, `studio.export.frame` for a finished Studio frame, and `studio.highlight.set` followed by `studio.highlight.export` to a `.gif` for a range of a Studio project. No command turns part of a trimmer video into a GIF. The GIF editor's **Fit to size** and crop controls, and the video editor's **Sharp text** and **Smooth motion** quality modes, are also intentionally UI-only. `editor.trim` can still choose a video's or GIF's output time range with `start` and `end`; it does not apply those fit, crop, or quality adjustments.

The built-ins are `builtin:basic-video` (camera-only Intro and Outro, with an ask-when-recording Demo Recording), `builtin:tutorial` and `builtin:feature-announcement`. Hiding a built-in in the app changes only the local pickers; `studio.plan.template.list` and `studio.plan.template.get` still expose it. Template Hide/Restore, collapsing the editor controls or the timeline, and the plan's width are UI-only preferences, not project edits or Agent commands.

```sh
tinyclips call studio.plan.create --params '{"templateId":"builtin:tutorial","name":"Billing walkthrough"}'
tinyclips call studio.plan.next --params '{"projectId":"<id>"}'
tinyclips call studio.plan.segment.import --params '{"projectId":"<id>","expectedModifiedAt":"<timestamp>","expectedRevision":"<revision>","segmentId":"<segment-id>","path":"/Users/me/Movies/Intro.mp4"}'
```

`studio.plan.create` and `studio.plan.segment.import` can copy large recordings, so the CLI and MCP give them the two-hour media deadline that `studio.timeline.import` has.

#### Studio highlights

A highlight is a named range of a Studio project's finished video, kept for a GIF, a short video or a Demo Kit. A project's own highlights sit on Studio's Highlights lane and are tagged A, B, C in the order they were added; a recorded plan step's own highlights carry its `segmentId` and the `takeId` they were marked on. Every time is in **finished-video seconds**, after cuts and speed changes, as `studio.export` plays the movie. Check `session.hello.commands` for these commands first; older app versions don't have them. The model is in [project format §20](studio-project-format.md#20-project-highlights-v4).

| Command | Scope | Effect |
|---|---|---|
| `studio.highlight.list` | `read` | The project's `schemaVersion`, finished `duration`, and `highlights` with `id`, `name`, `tag`, `segmentId`, `takeId`, `start`, `end`, `duration` and `needsReview`. Reading never upgrades a project. |
| `studio.highlight.set` | `edit` | Add a highlight, or change the one named by `id`. Returns its `id`, `name`, `start`, `end`, the project's `schemaVersion`, and the new `modifiedAt` and `revision`. |
| `studio.highlight.delete` | `edit` | Remove the highlight named by `id` (and `segmentId` for a step's). The picture, sound and chapters do not change. |
| `studio.highlight.export` | `export` | Render a highlight to a new `.mp4` or `.gif` directly inside the configured video folder. |

`studio.highlight.set` and `studio.highlight.delete` take `projectId`, `expectedModifiedAt` and `expectedRevision`, like the timeline commands, and each is one undo step in an open editor. Without `id`, `set` adds a highlight: give both `start` and `end`, or neither for the first scene of the video capped at 30 seconds (with `segmentId`, the first scene of that step). `name` defaults to Highlight and the next free number. With `id`, omitted `name`, `start` and `end` keep their values. `end` must be after `start` and at most the video's length; a step's range must be inside the step. An In at a cut belongs to the part after it and an Out to the part before it. A project highlight added to a project below [format version 4](studio-project-format.md) updates it to version 4, so older app versions can no longer open it; a single recording first becomes a one-clip timeline, copying in a video it plays from elsewhere, which is why the CLI and MCP give `set` the two-hour media deadline. A step highlight never changes the version.

A highlight **needs review** when its clip is gone, its In or Out is in a cut, its Out is not after its In, or, for a step's, its take is no longer the active one. `list` reports it with `needsReview: true` and null `start`, `end` and `duration`. Give it both `start` and `end` with `set` before exporting it; `export` answers `conflict` until then.

`studio.highlight.export` chooses the format by the extension of `outputPath`, which follows the rules of `studio.export`: a new file directly inside the configured video-save folder, never overwriting and never inside the project or source folders.

- `.mp4` renders the finished picture and sound of the range at any length, with `resolution` and `quality` as `studio.export` takes them.
- `.gif` renders a silent, looping GIF of up to 30 seconds at 15 frames per second and at most 640 pixels on its long side. It is fitted under `maxBytes` (100,000 to 100,000,000; 10,000,000 when omitted) as the GIF editor's **Fit to size** and Demo Kit fit theirs: `priority` `sharpText` (the default) gives up frames before colors, and `smoothMotion` colors before frames. A GIF that cannot fit is `invalid_params`.

The result has `projectId`, `path`, `format`, `start`, `end`, `durationSeconds`, `width`, `height` and `bytes`. The file is not added to the project's export list or the Library. Finished captions that need review are a `conflict`, as for `studio.export`. The CLI and MCP give `export` the two-hour media deadline.

```sh
tinyclips call studio.highlight.set --params '{"projectId":"<id>","expectedModifiedAt":"<timestamp>","expectedRevision":"<revision>","name":"Open the picker","start":12.5,"end":19}'
tinyclips call studio.highlight.export --params '{"projectId":"<id>","id":"<highlight-id>","outputPath":"/Users/me/Movies/Picker.gif","maxBytes":5000000}'
```

#### Styles

Tiny Clips keeps two lists of local styles, in **Settings → Styles**: one for the screenshot editor and one for Studio. Agents can list, read, create, replace and delete both, and apply a Studio style to a project. The catalogs belong to one computer and one platform, so a `styleId` is not portable, but a style's content is: copy it between computers with `studio.style.get` and `studio.style.save`.

| Command | Scope | Effect |
|---|---|---|
| `studio.style.list`, `studio.style.get` | `read` | List saved Studio styles (`styleId`, `name`, `description`, `isDefault`), or read one as the content of its `.tinyclips-style.json` file. |
| `studio.style.save` | `edit` | Save a Studio style from exactly one of `style` (the parts of a style file), `projectId` (that project's current look) or `screenshotStyleId` (brought over as far as it maps, with `exact`, `approximate` and `skipped` lists). The same name is a `conflict` unless `replace` is true. |
| `studio.style.apply` | `edit` | Copy a style's values into a project as one undoable edit, with the revision tokens of `studio.project.edit`. `sections` picks from `background`, `frame`, `screen`, `camera`, `marks`, `clicks`, `pointer` and `captions`; without it every section except `frame` is applied. Returns `applied` and `skipped`. |
| `studio.style.delete` | `delete` | Delete a saved Studio style. Always asks for in-app approval. Projects that used it are unchanged. |
| `screenshot.style.list`, `screenshot.style.get` | `read` | List saved screenshot styles (`styleId`, `name`, `customized`), or read one as the palette `screenshot.style.save` accepts. |
| `screenshot.style.save` | `edit` | Create or replace a screenshot style from a palette. |
| `screenshot.style.delete` | `delete` | Delete a saved screenshot style. Always asks for in-app approval. |

A Studio style holds how a video looks, never what it contains: the background colors and direction, framing (`aspect`, `padding`), screen card and camera styling, click-ring and caption looks, the `pointer` Studio draws (size, smoothing, hide when idle and its delay, and bounce on click with its style and amount; whether the pointer is shown stays with each project), and `canvas.markDefaults`, the colors the Annotate tools give a **new** annotation (arrow, line, mouse pointer, shape, callout and text box, and the shape a new callout starts with) and the `fadeIn` and `fadeOut` seconds it starts with. It never holds crops, the project size, an image background, captions text or an on/off switch. The format is in [studio-style-format.md](studio-style-format.md), and `studio.project.edit` accepts `canvas.markDefaults` too.

Applying copies values, so a project keeps looking the same on a computer without the style and after the style is renamed or deleted. `studio.style.apply` never replaces an image background (it reports `background` as skipped with reason `image`), and on a multi-clip project it applies only `background`, `frame` and `marks`; the other sections are reported as skipped with reason `multiClip`, as `studio.project.edit` allows only canvas changes there.

For new Studio arrows, lines and shapes, set `canvas.markDefaults.<kind>.style` to `lagoon`, `berry` or `sunrise`. Unlike screenshot ink, a Studio `fill` overrides the preset: patch `{"canvas":{"markDefaults":{"shape":{"fill":null,"style":"berry"}}}}` to replace a solid default without changing the interior or any existing mark. Use `strokeGradient` and `fillGradient` here just as on a Studio annotation. Explicit gradients win over solids and presets; clear them with `null` when changing back. When patching a gradient, supply both stops; to reset a previous angle send `angle: null`. A line without a `strokeGradient`, `fill` or `style` inherits the arrow's ink. `studio.style.save` with `screenshotStyleId` copies the arrow, line and rectangle gradients to these defaults.

Screenshot palettes also accept `marks.strokeGradient` and `marks.fillGradient` with the same fields as `editor.annotate`. They use the alpha of `ink` and `fill` respectively (here, alpha comes **last**). Without a solid `fill`, `fillGradient` is opaque.

Use `style.marks.image` to save or retrieve only `opacity`, `cornerRadius` and `dropShadow` with the same ranges and defaults as `editor.annotate`. A disabled shadow retains its other settings. Image files, bounds and rotation are not style properties and are not copied into Studio.

A screenshot style palette has a `canvas` (`backdrop`, `primary`, `secondary`, `direction`, `padding`, `corners`, `shadow`, `frame`) and `marks` (`ink`, `style`, `width`, `fill`, `outline`, `outlineWidth`, `numeral`, and `text` with `foreground`, `boxFill`, `boxBorder`). `marks.style` takes the same three gradients as `editor.annotate`, keeping the alpha of `ink`; pen, badge, text and outline colors stay solid. Saving starts from the built-in style, then applies the palette to the canvas and to every mark tool, keeping each tool's own geometry and typography. Canvas colors are `#RRGGBB` and mark colors `#RRGGBB` or `#RRGGBBAA`. Without `backdrop` the style stays a gradient and any `primary`, `secondary` or `direction` you send replaces just that value; an explicit `solid` needs `primary`, an explicit `gradient` needs both colors, and `none` and `keep` ignore colors. `fill: null` clears the shape fill, while `text.foreground`, `boxFill` and `boxBorder` left out or `null` stay automatic, so a saved style cannot ask for no text box. `customized` is true for a style tuned per tool in Settings; `screenshot.style.get` then returns only the closest palette, and replacing it discards the per-tool settings, which is why replacing needs `replace: true`. Screenshot styles never hold images or paths, and apply to an editor only from inside the app.

```sh
tinyclips call studio.style.save --params '{"name":"Product docs","screenshotStyleId":"<id>"}'
tinyclips call studio.style.apply --params '{"projectId":"<id>","expectedModifiedAt":"<timestamp>","expectedRevision":"<revision>","styleId":"<id>","sections":["background","screen","camera","marks"]}'
tinyclips call screenshot.style.save --params '{"name":"Docs","style":{"canvas":{"backdrop":"gradient","primary":"#0B1F3A","secondary":"#1D4ED8","padding":48,"corners":12,"shadow":16},"marks":{"ink":"#F97316","width":4,"image":{"opacity":0.8,"cornerRadius":12,"dropShadow":{"enabled":true}}}}}'
```

### Policy order

1. `session.hello` is allowed without a token while the listener is available.
2. Agent control off → no local listener; clients cannot connect.
3. `session.pair` / `session.pairStatus` → allowed without a token.
4. Missing or unknown token → `unauthorized`.
5. Command not in the contract → `unknown_command`.
6. Command scope or one of its required `additionalScopes` not granted → `missing_scope`.
7. Scope is sensitive → ask the user in the app (`approval_denied` if declined); otherwise run.

[`shared/automation/fixtures/policy.json`](../shared/automation/fixtures/policy.json) holds the expected decisions, and both platforms test against it.
