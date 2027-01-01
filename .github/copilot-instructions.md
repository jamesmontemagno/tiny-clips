# TinyClips - Agent Instructions

Tiny Clips has three app surfaces:
- macOS in `mac/` (SwiftUI + AppKit)
- Windows in `windows/` (WinUI 3 + Windows App SDK)
- Mobile in `mobile/` (.NET MAUI on iOS/iPadOS and Android), with a Shiny WebAssembly editor preview in `mobile/web/`

If the requested platforms are unclear, ask (for desktop: macOS, Windows or both). A mobile request does not imply changes to either desktop app.

## Start Here

- For mac architecture, capture flows, and contribution workflow, read [CONTRIBUTING.md](../CONTRIBUTING.md).
- For Windows app status, structure, and commands, read [windows/README.md](../windows/README.md).
- For mobile, Shiny or shared editor work, read the [mobile editor instructions](instructions/mobile-editor.instructions.md) and [mobile guide](../mobile/README.md).
- For agent control, read the [shared automation contract](../shared/automation/README.md) and [agent integration guide](../docs/agent-integration.md).
- For deeper platform details, link to docs instead of re-embedding:
  - [docs/retina-display-capture.md](../docs/retina-display-capture.md)
  - [windows/docs/dpi-and-coordinates.md](../windows/docs/dpi-and-coordinates.md)
  - [windows/docs/gpu-recording-pipeline.md](../windows/docs/gpu-recording-pipeline.md)
  - [docs/app-store-variant-setup.md](../docs/app-store-variant-setup.md)
  - [windows/packaging/README.md](../windows/packaging/README.md)

## Platform Routing

- If a request touches only `mac/**`, follow mac conventions and build mac schemes.
- If a request touches only `windows/**`, follow WinUI conventions and build/test Windows projects.
- For `mobile/**`, validate the affected hosts. MAUI views also compile in Shiny; mobile media, OCR and privacy approval are UI-only. Recording and Studio are desktop features.
- For shared changes, validate every affected consumer. [Screenshot helpers and fixtures](../shared/screenshot/README.md) are not mobile-only: Windows links the C# sources and macOS also consumes the fixtures.

Do not mix platform-specific implementation patterns:
- mac: Swift/SwiftUI/AppKit, `#if APPSTORE`, `#if canImport(Sparkle)`
- windows: C#/XAML/WinUI 3, `TinyClipsStoreBuild` MSBuild property for Store flavor
- mobile: C# MAUI controls and platform partials; portable SkiaSharp rendering, not Win2D or AppKit

## Localization (all apps)

Read [localization.instructions.md](instructions/localization.instructions.md) before changing
app-owned text. In the same PR, update the native English resources and **all eight**
translations, including search terms, help, accessibility, errors and notifications.
Never use translated labels as identifiers or translate user data, persisted values or
Agent responses. Check corresponding features on the other platforms for equivalent wording.

## Agent API Coverage

- Do not assume that every new or changed app capability belongs in Agent Control or the Agent CLI. First evaluate whether agent access is safe, meaningful, and likely to help an autonomous agent; consider security, least-privilege scopes, approvals, OS permissions, platform support, and whether UI-only configuration is intentional.
- If the value or safety is ambiguous, ask the user whether to add Agent API coverage instead of silently exposing or omitting it. This is especially important for destructive, purchase, account, or permission-sensitive actions.
- When Agent API coverage is explicitly requested or clearly warranted, add or update commands and schemas in `shared/automation/commands.json`, then implement and advertise them in the macOS and Windows automation handlers wherever the feature exists. Do not invent cross-platform feature parity: an unsupported platform must return `not_supported` and must not advertise the command.
- Ensure the shared CLI and MCP server expose the capability with the correct schema only when it belongs in the Agent API. Update relevant Skills, `docs/agent-integration.md`, and examples when workflows change; test the contract, platform behavior, errors, and CLI/MCP exposure as appropriate.
- Preserve opt-in Agent Control, pairing, least-privilege scopes, sensitive-action approvals, audit logging, path restrictions, OS permissions, and Pro/Store requirements. Never bypass these protections to make a feature autonomous.
- If a capability cannot be safely or meaningfully exposed, explain the limitation and get user direction rather than silently omitting or bypassing agent support.
- If the Agent CLI, MCP server, plugin, or shared automation contract changes, update `agent/CHANGELOG.md` under `## Unreleased` with the user-visible CLI/plugin/MCP/contract change.

## Build and Validate

### macOS (always validate both schemes for mac changes)

Run both Debug builds below once as a final validation pass after all macOS app source and build configuration edits are complete, rather than after each change. If a Swift or Xcode project edit lands after that pass, the earlier success no longer validates the final state; rerun both schemes before finishing.

```bash
xcodebuild test -project mac/TinyClips.xcodeproj -scheme TinyClips -configuration Debug \
  CODE_SIGN_IDENTITY="" CODE_SIGNING_REQUIRED=NO CODE_SIGNING_ALLOWED=NO
xcodebuild build -project mac/TinyClips.xcodeproj -scheme TinyClips -configuration Debug \
  CODE_SIGN_IDENTITY="" CODE_SIGNING_REQUIRED=NO CODE_SIGNING_ALLOWED=NO
xcodebuild build -project mac/TinyClips.xcodeproj -scheme TinyClipsMAS -configuration Debug \
  CODE_SIGN_IDENTITY="" CODE_SIGNING_REQUIRED=NO CODE_SIGNING_ALLOWED=NO
```

- mac unit tests cover deterministic logic only; do not add permission, hardware, or UI dependencies.
- If sandbox blocks `xcodebuild` (for example `Operation not permitted` or SwiftPM write errors), rerun unsandboxed.

### Windows (required for `windows/**` changes)

```powershell
dotnet restore windows/TinyClips.Windows.sln
dotnet build windows/src/TinyClips.App/TinyClips.App.csproj -c Debug -p:Platform=x64
dotnet test windows/tests/TinyClips.Core.Tests/TinyClips.Core.Tests.csproj -c Debug
```

- WinUI 3 does not support `AnyCPU`; use `-p:Platform=x64` or `-p:Platform=ARM64`.

## Critical Conventions

### macOS

- Keep MAS-only logic inside `#if APPSTORE`.
- Never include Sparkle in MAS builds; guard Sparkle usage with `#if canImport(Sparkle)`.
- Use `ObservableObject` / `@Published` / `@StateObject` and `@AppStorage` patterns used by existing code.
- Follow targeted instruction files when they apply:
  - `.github/instructions/mac-settings-ui.instructions.md`
  - `.github/instructions/capture-windows.instructions.md`
  - `.github/instructions/mas-storekit.instructions.md`
  - `.github/instructions/screenshot-outputs.instructions.md`

### Windows

- Organize UI code by responsibility:
  - Models in `Models`
  - ViewModels in `ViewModels`
  - Windows/pages in `Views`
  - Reusable controls in `Controls`
  - Group related classes into appropriate feature folders
- Keep UI app concerns in `windows/src/TinyClips.App` and reusable/domain logic in `windows/src/TinyClips.Core`.
- Follow DPI-safe coordinate handling from [windows/docs/dpi-and-coordinates.md](../windows/docs/dpi-and-coordinates.md).
- Preserve tray-first behavior (no main window at startup) unless explicitly requested.
- Keep global hotkey defaults aligned with Windows conventions documented in [windows/README.md](../windows/README.md).
- Prefer compact flyout-based filtering for the Windows Clips Library, inspired by the macOS app, while keeping grid and list presentations polished and action buttons well organized.

### Desktop: screenshot outputs

- Screenshot save, clipboard, and editor outputs are independent; at least one must stay on. With saving off, the capture is a temporary file and must not reach the Library, Recent, notifications, reveal, or uploads. Count analytics only after an output succeeds. Before changing anything after capture, read `.github/instructions/screenshot-outputs.instructions.md`.

### Desktop: Studio live edits

- A Studio slider, preview drag, or lane drag must not take the full edit path on every pointer sample. On Windows that path refreshes every binding with `OnPropertyChanged(string.Empty)`; on macOS it runs `edit` / `editAndSelect`. Use the gesture fast path, refresh the preview at most once per frame, and save once on release. Pass raw canvas deltas to the shared annotation geometry. Before changing Studio editing UI, read `.github/instructions/studio-live-edits.instructions.md`.

## PR Checklist

- Run `python scripts/check_localization.py --base origin/main` for app copy or resource
  changes. Report languages, layout and accessibility checks, and explain invariant text.
- Build/test each affected platform. For the mobile engine, start with `dotnet test mobile/tests/TinyClips.Photo.Tests -c Release`; see the [mobile validation checklist](instructions/mobile-editor.instructions.md#verify-the-affected-paths) for native and browser checks.
- Update changelog for the affected platform:
  - root [CHANGELOG.md](../CHANGELOG.md) for mac, mobile, Shiny or shared changes
  - [windows/CHANGELOG.md](../windows/CHANGELOG.md) for Windows app changes
  - [agent/CHANGELOG.md](../agent/CHANGELOG.md) for Agent CLI, MCP, plugin, or shared automation contract changes
- Preserve accessibility quality gates:
  - mac: VoiceOver + keyboard for affected flows
  - windows: keyboard navigation and accessible names for new/changed controls
  - mobile/web: VoiceOver/TalkBack, large text, touch targets and browser keyboard focus
- For any new or changed capability, decide whether Agent API coverage is warranted. Confirm it when added, ask the user when ambiguous, and document intentional UI-only or unsupported behavior.
