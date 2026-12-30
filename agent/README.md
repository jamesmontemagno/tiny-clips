# Tiny Clips CLI, MCP server, and Skills

<!-- mcp-name: io.github.jamesmontemagno/tinyclips -->

Lets scripts and AI agents control Tiny Clips on macOS and Windows. Ships as the `TinyClips` .NET 10 tool on NuGet. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) for the `dnx` and `dotnet tool` commands below, and keep Tiny Clips running with **Settings → Agent control** turned on. See the [setup guide, example prompts, and security model](../docs/agent-integration.md).

## Run

```bash
dnx TinyClips status                  # no install needed
dotnet tool install -g TinyClips      # or install the `tinyclips` command

tinyclips pair --name "My agent"      # approve the prompt in Tiny Clips
tinyclips capture.targets kind=all    # enumerate displays and visible windows
tinyclips capture.screenshot mode=screen
```

`tinyclips commands` is an offline catalog of commands, scopes, descriptions, JSON `inputSchema`, and an `outputSchema` for covered core workflows. `tinyclips commands --supported` returns the same shape filtered by the running app's advertised commands. `tinyclips doctor [--command library.preview]` diagnoses the connection and authenticated read access without executing the selected command, pairing, changing settings, or printing credentials. Grants and device permissions remain explicitly unknown; `ready: true` is not a guarantee of authorization. Results print as JSON; exit code 1 is a usage error and 2 is an app error or a doctor readiness blocker.

Library queries support literal filename `query`, timezone-qualified inclusive `since` / exclusive `before`, and an opaque `cursor`. Keep filters unchanged and consume `nextCursor` until absent; pages are best effort, not snapshots. The bridge checks `library.query.v1` in live hello features before sending these new arguments. Legacy calls do not gain a mandatory preflight.

`tinyclips library.preview path="<saved screenshot>" maxDimension=1600` explicitly requests PNG pixels with `export` scope. It never captures, modifies the file, reads unsaved editor buffers, or attaches images to ordinary capture responses. Inputs are limited to 64 MiB/64 megapixels; the longest edge is at most 2048 px and PNG data at most 2 MiB. CLI JSON includes base64; MCP returns one image plus metadata. Ask before sending sensitive content and use a saved redacted copy: a local MCP client may forward pixels to its model provider.

For unattended targeting, refresh `capture.targets` and pass a returned `windowId`, or pass a `displayId` with a region object:

```bash
tinyclips call capture.screenshot --params '{"mode":"region","displayId":"...","region":{"x":0,"y":0,"width":640,"height":480}}'
```

Region coordinates are display-local physical pixels from the top left. `capture.ocr` accepts the same target parameters and returns text without opening a picker or changing the clipboard. `editor.annotate` accepts typed annotations in source-image pixel coordinates and saves a new capture without opening the editor or overwriting its input. `editor.trim` (video or GIF, `start`/`end` seconds, optional `removeAudio`) and `editor.saveFrame` (video `time`, or GIF `time`/`frame`) also save new library items and leave the source untouched.

For macOS or Windows video/Studio recording, `tinyclips recording.startVideo microphone=false camera=false` prevents microphone/camera source capture for that take with `record` scope alone. Omitted options retain saved choices; `true` requires both the user's existing Tiny Clips device opt-in and OS permission (`permission_required` otherwise, without prompting). Preferences and system audio are unchanged. `recording.status` returns effective `microphone`/`camera` booleans; Windows also includes them in the start result. macOS accepts startup asynchronously, so poll status and check its optional `error` for startup/device failures. MCP exposes the same options on `tinyclips_recording_startVideo`.

Studio workflows can list/read projects, open a stored project by ID, atomically patch editable settings and timeline data with the observed `modifiedAt` and opaque revision token, request non-mutating zoom suggestions, and export a new MP4 into the configured video folder. See the [Studio skill](../skills/tinyclips-studio/SKILL.md) and [integration guide](../docs/agent-integration.md#studio-projects) for safe patch and export usage.

CLI and MCP requests normally time out after 150 seconds; `studio.export` and `editor.trim` default to two hours. Set `TINYCLIPS_REQUEST_TIMEOUT_SECONDS` for a different deadline, or `0` for no request deadline. Caller cancellation still stops the request.

## MCP

In a client that supports official MCP Registry listings for local NuGet servers, look for `io.github.jamesmontemagno/tinyclips` after a Registry-enabled stable release. The listing installs only the MCP server, not the desktop app. Its server offers the workflow Skills to clients that support MCP Skills. Install the .NET 10 SDK and pair from the same OS account as the local client. Use the plugin below for Skills in other clients, or use the manual configuration if your client can't install from the listing.

The package is also an MCP server (`tinyclips mcp`, stdio):

```json
{ "mcpServers": { "tinyclips": { "command": "dotnet", "args": ["dnx", "TinyClips@<plugin-version>", "--verbosity", "quiet", "--yes", "--", "mcp"] } } }
```

Each platform contract command becomes a `tinyclips_<domain>_<verb>` tool, plus `tinyclips_status` (hello), `tinyclips_doctor` (diagnostics), and `tinyclips_pair` (pairing approved in the app; the token is saved, never returned). The tool list stays stable when the app is closed, older, or unpaired; inspect live hello `commands` and optional `features`. The MCP server and CLI share the saved token.

Options, fixed for the server process (each also has an environment variable for an MCP `env` block):

- `--toolsets capture,library` (`TINYCLIPS_MCP_TOOLSETS`) lists only those toolsets: `core` (always on), `capture`, `record`, `library`, `editor`, `styles`, `studio`, `studio-plan`, `essentials` (capture, record, library, and editor), or `all` (default). Each command's toolset is in `commands.json` and `tinyclips commands`.
- `--read-only` (`TINYCLIPS_MCP_READ_ONLY=on`) lists only `read` tools and `library.preview`. It isn't access control; pairing scopes still decide what the app allows.
- `--skills off` (`TINYCLIPS_MCP_SKILLS=off`) stops serving the workflow Skills through the MCP Skills extension. The plugin turns them off because it installs them as files.

The server also offers prompts (`setup`, `screenshot`, `record-demo`, `find-capture`, `polish-studio-project`) with their Skill attached. Tools carry titles and read-only, destructive, and idempotent annotations. Long media commands report progress to clients that ask for it, and `tinyclips_studio_export` then runs as a cancellable app export job. See [Choose MCP toolsets](../docs/agent-integration.md#choose-mcp-toolsets).

On MCP protocols from 2025-06-18 onward, JSON-object results also appear in `structuredContent`, with legacy JSON text retained. Legacy scalar/array results keep their text and are wrapped as `{"result":...}` only in structured content. Older protocols retain text-only results and omit `outputSchema`. Core output schemas include error envelopes; remaining commands do not publish placeholder schemas. Preview text/structured content contain metadata only, never a duplicate base64 field.

`dotnet dnx` avoids the Windows `dnx.cmd` wrapper, and quiet restore keeps NuGet text out of MCP's stdout. MCP uses the official [`modelcontextprotocol/csharp-sdk`](https://github.com/modelcontextprotocol/csharp-sdk), through its `ModelContextProtocol` package and the experimental `ModelContextProtocol.Extensions.Skills` package. The SDK owns stdio framing, lifecycle, version negotiation (through protocol 2026-07-28), request cancellation, and protocol errors. Tiny Clips supplies contract-driven tools and forwards calls to the app; SDK logs go to stderr, never protocol stdout.

The plugin pins `TinyClips@<plugin-version>` to prevent an older cached CLI from supplying outdated tools. For manual setup, replace `<plugin-version>` with the exact pin in the installed plugin's `mcp.json`; the placeholder is not executable. Update the plugin with `copilot plugin update tinyclips`, then restart its MCP connection or start a fresh agent session. Unversioned standalone `dnx` commands above are convenient but do not guarantee a new release; use the same explicit pin when you need matching commands. Configured NuGet feeds are preserved. If a proxy has not mirrored the pinned version, wait for it to synchronize or deliberately configure an approved source; do not downgrade silently or clear all caches.

## Skills

The [repository-root Agent Plugin](../docs/agent-plugin.md) bundles this MCP server with portable SKILL.md workflows (setup, capture, Studio editing, record a demo, library). GitHub Copilot CLI can install it from the Tiny Clips marketplace:

```sh
copilot plugin marketplace add jamesmontemagno/tiny-clips
copilot plugin install tinyclips@tinyclips
```

In VS Code, run **Chat: Install Plugin from Source** and enter `https://github.com/jamesmontemagno/tiny-clips.git`. No manual clone is needed. VS Code also discovers CLI-installed plugins. See the [VS Code install instructions](../docs/agent-plugin.md#vs-code).

Other clients that support Agent Plugins have their own install flows. Alternatively, copy folders from [`skills/`](https://github.com/jamesmontemagno/tiny-clips/tree/main/skills) into your agent's skills folder (for example `.github/skills/` or `~/.claude/skills/`). See the [integration guide](../docs/agent-integration.md#install-the-agent-plugin).

## Develop

```bash
dotnet test agent/TinyClips.Agent.slnx
dotnet pack agent/src/TinyClips.Cli/TinyClips.Cli.csproj -c Release -o out
dnx TinyClips --yes --source out -- status
```

The command contract is embedded from `shared/automation/commands.json`. Tests run the CLI and MCP server against a fake app that follows the shared policy fixtures.

### Package smoke tests

After packing into a fresh `agent/out` directory, run these separate tests (they are intentionally not part of the ordinary unit-test solution):

```bash
# macOS / Linux
TINYCLIPS_PACKAGE_DIRECTORY="$PWD/agent/out" dotnet test agent/tests/TinyClips.Package.Tests/TinyClips.Package.Tests.csproj -c Release
```

```powershell
# Windows
$env:TINYCLIPS_PACKAGE_DIRECTORY = (Resolve-Path agent/out).Path
dotnet test agent/tests/TinyClips.Package.Tests/TinyClips.Package.Tests.csproj -c Release
```

They inspect the actual `.nupkg`, install it into an isolated tool directory, and launch both that tool and the plugin's `dotnet dnx` command. They verify the embedded command schemas, pairing, scoped commands, and real stdin/stdout sessions using the official SDK client, with both legacy initialization and the SDK's current protocol. A fake app uses Unix sockets or Windows named pipes. Restore uses only the local package feed and isolated caches, not an already-published package or your saved pairing. These are transport/package checks, not permission-dependent screen-capture or UI tests.

### CI and NuGet releases

[`agent-build.yml`](../.github/workflows/agent-build.yml) packs the candidate once on Linux, then builds, tests, and runs smoke tests against that same package on Linux, Windows, Apple silicon macOS, and Intel macOS. Relevant PRs and pushes to `main`/`develop` run these jobs; manual dispatch always runs them. The stable **Agent CLI result** check succeeds on an intentional skip but fails on failed detection or validation. Agent/plugin Markdown is included because it ships in the package or supplies workflow Skills.

[`agent-release.yml`](../.github/workflows/agent-release.yml) publishes only on **`agent-v<version>` tags**, independently of the macOS and Windows app tags. Before tagging, run `node agent/scripts/bump-version.mjs <version>` to synchronize `PackageVersion` in the CLI project, the root [`plugin.json`](../plugin.json), both versions in `agent/src/TinyClips.Cli/.mcp/server.json`, and the `TinyClips@<version>` launch pin in [`mcp.json`](../mcp.json). The marketplace intentionally stays pinned to the latest published stable release; its one-time 0.4.0 bootstrap pin is refreshed onto a commit reachable from the default branch, and after NuGet publication the release workflow opens a PR to advance the source to the new release tag and commit. Do not bump the marketplace to an unpublished version. The tag must match the committed Agent package metadata and the marketplace must remain pinned to a published-compatible source; CI and tag scripts reject drift. The release reuses the full CI matrix, publishes the tested Linux `.nupkg`, and attaches that package and a portable plugin ZIP to a separate GitHub release. Prerelease tags such as `agent-v0.2.0-preview.1` create prereleases but do not move the stable marketplace pin. Merging a PR alone does not publish.

The Release Hub's Agent tab can run `node agent/scripts/bump-version.mjs <version>` on an isolated release branch and open a version-bump PR. After merging it, update your local `main` and use the separately confirmed **Publish tag** action. The release workflow then opens a second PR to move the marketplace to the newly published stable version. The script can also be run manually from the repository root.

Configure [NuGet.org Trusted Publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing) with:

| Setting | Value |
|---|---|
| Repository owner | `jamesmontemagno` |
| Repository | `tiny-clips` |
| Workflow file | **`agent-release.yml`** (filename only) |
| Environment | Leave empty; the publishing job does not use one |
| NuGet user / policy owner | `jamesmontemagno` |
| Package pattern | `TinyClips` |
| Allowed publishing scopes | New packages and new versions (the first release creates the package) |

The workflow uses `NuGet/login@v1` to obtain a short-lived key immediately before pushing; no stored NuGet API key is needed. Protect agent release tags and require reviewed workflow changes. After the workflow is merged and the NuGet policy is configured, push a tag such as `agent-v0.1.0` on the reviewed commit to publish. This documentation does not itself create or push a release tag.

After NuGet publication on a stable Agent tag, the **Publish to the official MCP Registry** job waits for the matching public package README and publishes its version-matched listing using GitHub Actions OIDC. It does not publish prereleases or nightlies. If only the Registry job fails, rerun that job from the same Actions run; the NuGet package, GitHub release, and marketplace update do not depend on it. A rerun accepts an identical active entry, but changed metadata or a missing ownership marker in an already published package requires a new Agent version. Verify the listing in the [official MCP Registry](https://registry.modelcontextprotocol.io/) by searching for `io.github.jamesmontemagno/tinyclips` and checking the version. Downstream client catalogs may update independently.

## Changelog

Record user-visible Agent CLI, MCP, plugin, and shared automation contract changes under `## Unreleased` in [`CHANGELOG.md`](CHANGELOG.md). Use the release workflow to turn those notes into an `agent-v<version>` release; do not mix Agent-only notes into the macOS or Windows app changelogs.
