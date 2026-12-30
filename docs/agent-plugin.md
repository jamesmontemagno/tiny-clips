# Tiny Clips Agent Plugin

A portable [Agent Plugin](https://agent-plugins.org/) (spec 1.0.0) that connects AI agents to the Tiny Clips app on macOS and Windows.

| Component | What it adds |
|---|---|
| `mcp.json` | The `tinyclips` stdio MCP server, launched with `dotnet dnx TinyClips@<plugin-version> --verbosity quiet --yes -- mcp`. It sets `TINYCLIPS_MCP_SKILLS` to `off`, because the plugin installs the Skills as files. |
| `skills/` | `tinyclips-setup`, `tinyclips-capture`, `tinyclips-record-demo`, `tinyclips-library`, `tinyclips-studio` |

## Before you install

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) so `dnx` is available.
2. In Tiny Clips, open **Settings → Agent Control** and turn on **Allow agents to control Tiny Clips**.
3. Pair once with `dnx TinyClips --yes -- pair` and approve the request in the app.

## Install

### VS Code

1. Run **Chat: Install Plugin from Source** from the Command Palette.
2. Enter the repository URL:
   ```text
   https://github.com/jamesmontemagno/tiny-clips.git
   ```
3. Confirm `tinyclips` is enabled in **Chat: Open Customizations → Plugins**, then start a fresh session and check its Skills and MCP tools.

VS Code downloads the plugin; you do not need to clone the repository yourself or register a marketplace. The portable manifest ([`plugin.json`](../plugin.json)), MCP configuration ([`mcp.json`](../mcp.json)), and [`skills/`](../skills) are at the repository root so direct URL installation can discover the complete plugin.

For local development, you can enter the absolute path to the repository root instead. See [VS Code's plugin installation guide](https://code.visualstudio.com/docs/agent-customization/agent-plugins).

### GitHub Copilot CLI

When you use Copilot CLI in this repository, `.github/copilot/settings.json` makes the Tiny Clips marketplace available. It does not install or enable the plugin automatically: Tiny Clips requires the local app, Agent Control, and pairing, so opt in explicitly. In other repositories, register the marketplace once first:

```sh
copilot plugin marketplace add jamesmontemagno/tiny-clips
copilot plugin install tinyclips@tinyclips
```

Direct repository installs are deprecated and will stop being supported in a future Copilot CLI release. Use the marketplace commands above. To update or remove the marketplace install later:

```sh
copilot plugin update tinyclips
copilot plugin uninstall tinyclips
```

For another Agent Plugins-compatible client, use that client's plugin install flow. If your agent doesn't support plugins yet, follow the manual MCP and Skills setup in the [agent integration guide](agent-integration.md).

The plugin uses the same permissions as the CLI. Tiny Clips enforces scopes and asks before deleting or discarding anything.

Use `tinyclips_status` for live commands/features and `tinyclips_doctor` for read-only readiness
diagnostics. If the tools aren't paired yet, the agent can call `tinyclips_pair` and you approve it in Tiny Clips. The tool list stays stable when the app is closed, unpaired, or older; updating the
plugin does not update the app or grant permissions. Doctor cannot verify every scope/device.
Library filtering/pagination requires the app's `library.query.v1`; the bridge refuses unsupported
requests rather than dropping filters. Studio voice cleanup likewise requires `studio.voiceCleanup.v1`. Modern MCP clients receive structured JSON alongside
existing text; older protocols retain text-only results.

The plugin lists every Tiny Clips tool. To give the agent fewer tools, set `TINYCLIPS_MCP_TOOLSETS` (for example `capture,library`) or `TINYCLIPS_MCP_READ_ONLY=on` in the environment your client launches MCP servers with, if it passes your environment through, or use the [manual MCP setup](agent-integration.md#choose-mcp-toolsets) with `--toolsets`.

Screenshot pixels are **opt-in** through `tinyclips_library_preview` with `export` scope.
Capturing or listing does not attach images. Ask before sharing sensitive content and use a
saved redacted copy: the client can send pixels to its model provider even though MCP is local.
The five Skills retain their public names; Studio's entry point now loads detailed workflows
from its bundled relative `references/` directory. Copy the whole Skill folder when installing
manually, not just its entry file.

The `dotnet dnx` form works without launching a Windows `.cmd` wrapper. Quiet restore is required to keep NuGet installation messages off MCP's JSON-RPC stdout stream.

The marketplace source is pinned by commit SHA. The initial 0.4.0 entry uses the reviewed version-sync commit that added the matching `dnx` pin; after merge, a bootstrap workflow opens a small PR to move that pin onto a commit reachable from the default branch. Later stable releases use their release tag and exact commit SHA. The release workflow opens a marketplace update PR only after publishing the matching NuGet package; prereleases do not move the stable marketplace. Run `copilot plugin update tinyclips` to update an existing install, then restart its MCP connection or start a fresh agent session. For manual MCP setup or matching terminal commands, copy the version from the current repository `mcp.json`. An unversioned `dnx TinyClips` is not a reliable update check.

Configured NuGet feeds are not overridden. If your proxy/feed has not mirrored the pinned release, wait for synchronization or deliberately configure an approved source. Do not silently substitute an older package. Updating the global `tinyclips` tool does not change the plugin's pinned CLI or upgrade the desktop app.

VS Code's direct **Install Plugin from Source** flow uses the repository's default branch rather than the release-pinned marketplace entry. For Copilot CLI, prefer the marketplace install when you need the latest stable published plugin; use direct source installation as a compatibility fallback or for development.
