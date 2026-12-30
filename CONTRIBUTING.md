# Contributing to TinyClips

Thank you for your interest in contributing to TinyClips! This guide covers everything you need to get started.

## Table of Contents

- [Requirements](#requirements)
- [Bumping the app version](#bumping-the-app-version)
- [Project Setup](#project-setup)
- [Project Structure](#project-structure)
- [Development Tips](#development-tips)
- [Contribution Workflow](#contribution-workflow)
- [Pull Request Guidelines](#pull-request-guidelines)
- [Code Style](#code-style)
- [Reporting Bugs](#reporting-bugs)

---

## Requirements

For Windows development, follow [windows/README.md](windows/README.md). Repository .NET builds
use the stable .NET 11 SDK selected by [global.json](global.json). The Agent CLI still targets
.NET 10: install .NET 10 alongside .NET 11 to run its tests and packaged-tool checks. The SDK
pin does not change the Agent's end-user runtime requirement.

For macOS application development:

- **macOS 15.0 (Sequoia)** or later
- **Xcode 16.0** or later
- No Apple Developer account is needed to run locally; see
  [Set up local signing](#5-set-up-local-signing-macos) to keep Screen Recording permission
  across rebuilds

## Bumping the app version

From the repository root, run this on macOS or Windows with PowerShell 7:

```powershell
pwsh -NoProfile -File ./scripts/bump-app-version.ps1 3.1.0
```

This updates both macOS app variants and the Windows app project and release
manifests (MSIX versions end in `.0`). Add `-Platform Mac` or `-Platform Windows`
to update just one platform. Nightly package versions, build numbers, release
tags, and published update feeds are not changed.

---

## Project Setup

### 1. Fork and clone the repository

```bash
git clone https://github.com/<your-username>/tiny-clips.git
cd tiny-clips
```

### 2. Open the project in Xcode

```bash
open mac/TinyClips.xcodeproj
```

### 3. Add the Sparkle dependency (direct distribution target only)

Sparkle is **not** committed to the repository and must be added via Xcode:

1. Go to **File → Add Package Dependencies…**
2. Enter URL: `https://github.com/sparkle-project/Sparkle`
3. Select **Up to Next Major Version** from `2.8.1`
4. Add the `Sparkle` framework to the **`TinyClips`** target only (not `TinyClipsMAS`)

See [docs/sparkle-setup.md](docs/sparkle-setup.md) for full details.

### 4. Select a scheme and run

| Scheme | Description |
|--------|-------------|
| `TinyClips` | Direct distribution — non-sandboxed, Sparkle-enabled |
| `TinyClipsMAS` | Mac App Store — sandboxed, no Sparkle |

Press **⌘R** to build and run the selected scheme.

### 5. Set up local signing (macOS)

```bash
scripts/setup-dev.sh
```

macOS remembers Screen Recording permission for an app's code signature. Ad-hoc signed builds get
a new signature on every rebuild, so the permission is lost each time and old TinyClips entries
pile up in System Settings. The script creates a self-signed **TinyClips Local Dev** certificate in
your login keychain; `scripts/run-macos.sh` signs with it when it exists, so the permission you
grant once survives rebuilds. The certificate only signs local builds and is not trusted for
anything else, so creating it needs no password.

- `scripts/setup-dev.sh --reset-permissions` clears stale Screen Recording entries for TinyClips
  builds, so the next launch asks again.
- `scripts/setup-dev.sh --remove` deletes the certificate.

To build in Xcode with it, set **Signing Certificate** to *TinyClips Local Dev* for the
`TinyClips` target, or pass `CODE_SIGN_IDENTITY="TinyClips Local Dev" CODE_SIGN_STYLE=Manual`
to `xcodebuild`.

On Windows, run the same script from Git Bash: it checks the prerequisites in
[windows/README.md](windows/README.md#requirements) and changes nothing.

### Run buttons in the GitHub Copilot app

Review and accept the repository configuration in `.github/github-app.yml` when the
GitHub Copilot app prompts you. Its manual scripts provide these run buttons:

| Button | Host | Behavior |
|--------|------|----------|
| Run macOS | macOS with Xcode | Builds the direct-distribution Debug app, signed with the local certificate from `scripts/setup-dev.sh` or else ad hoc, then opens it. |
| Run Windows (x64) | Windows x64 | Builds and launches the Debug app with package identity. |
| Run Windows (ARM64) | Windows ARM64 | Builds and launches the Debug app with package identity. |

Choose the button matching your host; these commands do not run the other OS's app
remotely. They run against the current session's checkout and do not run automatically
when a session is created. The macOS build output stays in the ignored
`.build/copilot-macos/` directory inside that checkout. TinyClips appears in the macOS
menu bar or Windows system tray, not as a main window. Platform prerequisites and
capture permissions still apply; see [Windows build and run](windows/README.md#build--run)
for Windows setup.

Before using **Run macOS**, finish any recording, save your work, and quit any
running direct-distribution TinyClips copy, including an installed copy. The button
checks before building and again before launching and reports an error if one is
running; it never force-quits the app or silently reuses an older process.

### Platform-aware CI

Pull requests and pushes to `main` or `develop` always run lightweight change
detection so checks can report a successful skip without leaving required checks
pending. Platform build/test jobs only allocate macOS or Windows runners when their
inputs change:

- macOS: files under `mac/`, shared Studio and screenshot fixtures, screenshot sensitive-text
  rules, shared automation contracts/fixtures,
  or `.github/workflows/build.yml`.
- Windows: files under `windows/src/` or `windows/tests/`, top-level Windows MSBuild
  properties/targets and solutions, the direct-package validation script, shared
  Studio and screenshot fixtures, screenshot sensitive-text rules, shared automation
  contracts/fixtures, root .NET/NuGet/MSBuild
  configuration, or `.github/workflows/windows-build.yml`.

Markdown-only changes do not trigger either platform's builds. Documentation,
Copilot app configuration, extensions, and standalone tooling outside those inputs
also skip platform builds. Manually dispatching **Build** or **Windows Build** forces
its platform's builds and tests. **Build** also offers `validate_release_archives`:
enable it to archive both macOS variants in Release for Apple silicon and Intel,
without code signing. Use this to validate optimizer or archive-only failures;
ordinary PR checks remain Debug-only. Existing app release/tag workflows are unchanged.

The separate **Agent CLI** workflow validates `agent/`, the root plugin manifest,
MCP configuration, `skills/`, plugin documentation and license, shared
automation inputs, root .NET/NuGet/MSBuild configuration, and its build/release
workflows on Linux, Windows, Apple silicon macOS, and Intel macOS. It includes
Markdown under agent/plugin paths because the NuGet README and Skills ship to users.
Unrelated docs still skip these jobs. Its **Agent CLI result** check reports a
successful skip only after successful change detection. It tests the actual
NuGet-installed tool and the plugin's MCP launch command, without driving a real
app or requiring capture permissions. See [agent development and releases](agent/README.md#ci-and-nuget-releases)
for local smoke commands and the `agent-release.yml` NuGet Trusted Publishing setup.

The Windows direct-build matrix always expands to report both required architecture
checks. With no Windows changes, its entries run only a build-decision check on
Ubuntu; checkout, .NET setup, restore, and packaging are skipped. Failed or invalid
change detection fails those checks instead of reporting a successful skip.

Ordinary **Build** and **Windows Build** runs cancel superseded runs for the same
pull request, independently per workflow. Non-pull-request runs use unique
concurrency groups, so a later documentation-only push cannot cancel an earlier
push that still needs platform validation. This does not cancel release, Store
publishing, or launch-smoke workflows.

The Windows test job caches only NuGet packages in a job-local directory, not build
outputs or the runner's preinstalled package cache. Its key includes the runner
OS/architecture, resolved .NET SDK version, target architecture, and dependency
inputs. Exact-key restores avoid carrying obsolete packages into new dependency
sets, and both test-project restores still run on hits. Direct x64/ARM64 and Store
builds use normal NuGet restore without caching: measured cache transfer overhead
outweighed their restore savings. These changes target turnaround time and runner
capacity, not dollar savings on standard hosted runners in this public repo.

### Agentic workflow maintenance

The source for the weekly feature-parity workflow is
`.github/workflows/weekly-feature-parity.md`; its `.lock.yml` is generated. Use
the gh-aw version pinned in `.github/workflows/copilot-setup-steps.yml` and
commit the regenerated lock file after changing the source. Check the installed
version with `gh aw version`.

The checked-in `.github/aw/actions-lock.json` pins the setup action even when
SSO blocks tag resolution. Use the canonical repository schedule seed when
compiling so the generated schedule is the same in forks:

```bash
gh aw compile weekly-feature-parity --strict --validate \
  --schedule-seed jamesmontemagno/tiny-clips
```

When upgrading gh-aw, verify the new `github/gh-aw-actions` release commit and
update the action cache and setup action pin together. Do not manually dispatch
the parity workflow as a smoke test: it can create real issues.

### Building without code signing (CI / headless)

```bash
# Direct distribution
xcodebuild build -project mac/TinyClips.xcodeproj -scheme TinyClips -configuration Debug \
  CODE_SIGN_IDENTITY="" CODE_SIGNING_REQUIRED=NO CODE_SIGNING_ALLOWED=NO

# Mac App Store variant
xcodebuild build -project mac/TinyClips.xcodeproj -scheme TinyClipsMAS -configuration Debug \
  CODE_SIGN_IDENTITY="" CODE_SIGNING_REQUIRED=NO CODE_SIGNING_ALLOWED=NO
```

### Running macOS unit tests

The `TinyClipsTests` target covers deterministic capture math, settings, hotkey,
filename, and analytics behavior without requiring capture permissions or hardware:

```bash
xcodebuild test -project mac/TinyClips.xcodeproj -scheme TinyClips -configuration Debug \
  CODE_SIGN_IDENTITY="" CODE_SIGNING_REQUIRED=NO CODE_SIGNING_ALLOWED=NO
```

### Permissions

TinyClips requires **Screen Recording** permission at runtime. On first launch, macOS will prompt you to grant access in **System Settings → Privacy & Security → Screen Recording**.

The macOS welcome wizard offers launch at login followed by separate Screenshots, Videos,
and GIFs cards for editor/trimmer, save-immediately, and clipboard preferences, plus editable
Screenshot/Record Video/Studio Recording/Record GIF shortcuts. Explicit changes apply immediately and remain
if setup is skipped; only Screenshot is assigned by default, and opening or revisiting setup
preserves saved choices. Optional Stop Recording and other global shortcuts belong in Settings,
not onboarding. Turning off an
editor or trimmer keeps saving enabled. Countdown and save-notification preferences remain
in Settings. The wizard opens at 460 × 390 points and remains resizable, with scrollable content.
The final page illustrates the menu bar camera icon used to open Tiny Clips.
Notification authorization is separate from the save-notification preference. Only the
direct-distribution wizard includes automatic updates; the Mac App Store variant does not.

---

## Project Structure

```
mac/TinyClips/
├── TinyClipsApp.swift          # App entry point, MenuBarExtra, CaptureManager
├── Models/
│   ├── CaptureSettings.swift   # @AppStorage settings model and shared types
│   └── ClipItem.swift          # Model for saved clips
├── Capture/
│   ├── RegionSelector.swift    # Fullscreen overlay for region selection
│   ├── ScreenshotCapture.swift # SCScreenshotManager → PNG
│   ├── VideoRecorder.swift     # SCStream → AVAssetWriter → MP4
│   └── GifWriter.swift         # SCStream → CGImageDestination → GIF
├── Studio/                     # Tiny Clips Studio: project format, store, layout engine, editor model
│   └── Rendering/              # Core Image compositor, AVFoundation composition, preview, export
├── Services/
│   ├── SaveService.swift       # File saving, clipboard, Finder, notifications
│   ├── PermissionManager.swift # Screen recording permission handling
│   ├── SparkleController.swift # Sparkle auto-update integration
│   ├── StoreService.swift      # StoreKit subscription management
│   └── ProManager.swift        # Pro feature gating (MAS only)
└── Views/
    ├── SettingsView.swift       # Settings window
    ├── ClipsManagerWindow.swift # Clips Library window
    ├── VideoTrimmerWindow.swift # Post-recording trim editor
    ├── CapturePickerPanel.swift # Floating mode/countdown picker
    ├── ScreenPickerWindow.swift # Multi-display screen picker
    ├── RegionIndicatorPanel.swift # Red region outline overlay
    ├── StartRecordingPanel.swift  # Floating record panel
    ├── StopRecordingPanel.swift   # Floating stop panel
    ├── Studio/                    # Studio editor window, view model, and views
    └── ...
docs/                           # Additional setup guides
```

Two build targets share one codebase. Use `#if APPSTORE` compilation conditions for any Mac App Store–specific behavior and `#if canImport(Sparkle)` to guard Sparkle imports.

---

## Development Tips

### Architecture overview

- **Menu bar app** using SwiftUI `MenuBarExtra` with no Dock icon (`LSUIElement = true`).
- **Mixed SwiftUI + AppKit**: SwiftUI for the menu, settings, and Clips Library; AppKit `NSWindow`/`NSPanel` subclasses for capture-time overlays.
- The `MenuBarExtra` dropdown explicitly uses `.labelStyle(.titleAndIcon)` so its action icons and recent-capture thumbnails stay visible. macOS 27 hides menu images by default; [Apple's release notes](https://developer.apple.com/documentation/macos-release-notes/macos-27-release-notes) document this SwiftUI opt-in. Keep the style scoped to the dropdown, not other app menus or the status bar label.
- **`CaptureManager`** (in `TinyClipsApp.swift`) is the central coordinator that owns recorders and capture window lifecycles.
- Singleton services: `CaptureSettings.shared`, `SaveService.shared`, `PermissionManager.shared`, `SparkleController.shared`.

### Key conventions

- Use `ObservableObject` / `@Published` / `@StateObject` — **not** the `@Observable` macro.
- Use `@AppStorage` for all user preferences (see `CaptureSettings.swift`).
- Mark all UI-facing classes `@MainActor`. Use `@unchecked Sendable` + `DispatchQueue` for off-main-thread capture classes.
- Use `// MARK: -` comments for section organization within files.
- Single `CaptureError` enum conforming to `LocalizedError`; surface errors via `SaveService.shared.showError()`.

### Accessibility

Accessibility is treated as a release gate. When adding or changing UI:

- Add explicit `.accessibilityLabel`, `.accessibilityHint`, and `.accessibilityValue` on icon-only buttons, custom controls, toggles, and stateful elements.
- Ensure custom controls have keyboard alternatives (default/cancel shortcuts, `Esc` cancel paths).
- Validate both `TinyClips` and `TinyClipsMAS` schemes with VoiceOver and keyboard-only navigation.

### Capture flows

1. **Screenshot:** permission → picker (region/screen/window + countdown) → optional screen picker for multi-display → optional region indicator → capture → outputs. Save to disk, copy to clipboard, and open the editor are independent, and at least one stays on. With saving off, the image is an app-private temporary file that is deleted when the editor closes, and leftovers are swept at startup. It never enters the Library or Recent. If no output succeeds, the user is offered recovery. Follow [.github/instructions/screenshot-outputs.instructions.md](.github/instructions/screenshot-outputs.instructions.md) when changing this flow.
2. **Video/GIF:** permission → picker → optional region indicator → start panel → optional countdown → record → stop panel → optional trimmer → save.
3. **Video for Studio** (started with **Studio Recording…** in the menu bar menu. `CaptureManager.startVideoRecording(forStudio:)` carries the recording intent to the recorder, and **Record Video…** never sets it): as video, but the screen and camera are written as separate tracks into a project folder with the click and cursor data, and the Studio editor opens instead of the trimmer. Nothing is rendered until export.

### Tiny Clips Studio

- Studio is available to everyone. Record Video and its shortcut remain ordinary recordings; use **Studio Recording…** explicitly. On upgrade, users who had switched Studio off get automatic cleanup disabled by setting both retention limits to zero, preserving their existing projects and recordings.
- Existing users see What's New once per content revision. New installs get onboarding instead. Bump `CaptureSettings.whatsNewContentRevision` when replacing the release highlights in `Views/WhatsNewWindow.swift`; app version changes alone do not replay them.
- The project format is shared with the Windows app and specified in [docs/studio-project-format.md](docs/studio-project-format.md). The fixtures in `shared/studio/fixtures/` are run by both platforms' tests, so change the spec, the fixtures, and both implementations together.
- Files directly inside `Studio/` use Foundation only (no AppKit, AVFoundation, or SwiftUI) so their logic is covered by plain unit tests. Rendering lives in `Studio/Rendering/` and UI in `Views/Studio/`.
- The editor's inspector shows one panel at a time, chosen from a rail. `Studio/StudioInspectorPanel.swift` lists the panels; a control that edits something new goes in the panel it belongs to, and whatever selects that thing calls `StudioViewModel.showInspectorPanel(_:)`. The Windows brief for the same arrangement is [windows/docs/studio-inspector-rail.md](windows/docs/studio-inspector-rail.md).
- Sliders and drags change the project many times per gesture. Route each change through the gesture fast path, so that only the inspector and preview follow it. The timeline, autosave and undo step are handled once, on release. Follow [.github/instructions/studio-live-edits.instructions.md](.github/instructions/studio-live-edits.instructions.md) on both platforms.

---

## Contribution Workflow

1. **Check existing issues** — search open issues before opening a new one or starting work.
2. **Open or claim an issue** — comment on the issue you intend to work on so others know it's in progress.
3. **Create a feature branch** off `main`:
   ```bash
   git checkout -b feature/short-description
   ```
4. **Make your changes** following the code style guidelines below.
5. **Run unit tests and build both schemes** to confirm nothing is broken:
   ```bash
   xcodebuild test -project mac/TinyClips.xcodeproj -scheme TinyClips -configuration Debug \
     CODE_SIGN_IDENTITY="" CODE_SIGNING_REQUIRED=NO CODE_SIGNING_ALLOWED=NO

   xcodebuild build -project mac/TinyClips.xcodeproj -scheme TinyClips -configuration Debug \
     CODE_SIGN_IDENTITY="" CODE_SIGNING_REQUIRED=NO CODE_SIGNING_ALLOWED=NO

   xcodebuild build -project mac/TinyClips.xcodeproj -scheme TinyClipsMAS -configuration Debug \
     CODE_SIGN_IDENTITY="" CODE_SIGNING_REQUIRED=NO CODE_SIGNING_ALLOWED=NO
   ```
6. **Push your branch** and open a pull request against `main`.

---

## Pull Request Guidelines

- **Localize UI changes in the same PR** — include all eight translations alongside English, including nonvisual feedback. See [localization and community corrections](docs/localization.md).
- **One concern per PR** — keep pull requests focused on a single feature, fix, or improvement.
- **Descriptive title** — use a short, imperative sentence (e.g., "Add countdown timer to GIF picker").
- **Fill in the PR description** — explain *what* changed and *why*. Link the related issue with `Closes #123`.
- **Both schemes must build** — the CI workflow builds both `TinyClips` and `TinyClipsMAS`; ensure your changes compile under both.
- **No Sparkle in `TinyClipsMAS`** — guard any Sparkle references with `#if canImport(Sparkle)` or `#if !APPSTORE`.
- **Update the changelog** — add an entry under the appropriate section (`Added`, `Improved`, `Changed`, or `Fixed`) in `CHANGELOG.md` for mac/shared changes, `windows/CHANGELOG.md` for Windows changes, or `agent/CHANGELOG.md` for Agent CLI, MCP, plugin, or shared automation contract changes.
- **Accessibility** — if your change affects any UI, verify it works with VoiceOver and keyboard-only navigation.
- **Small, incremental commits** — prefer clear, atomic commits with descriptive messages.

---

## Code Style

- **Swift 5**, targeting macOS 15.0+.
- Follow the existing file and naming conventions — see the `// MARK: -` section organization in existing files as a reference.
- Keep SwiftUI views defined as `private struct` inside their window/panel file.
- Use `popover(item:)` over `popover(isPresented:)` for data-dependent popovers.
- Prefer closures/callbacks for inter-component communication — no `NotificationCenter` posting.
- Use `withCheckedContinuation` / `withCheckedThrowingContinuation` to bridge callback APIs to `async/await`.
- Output file names follow the pattern `TinyClips yyyy-MM-dd 'at' HH.mm.ss.{ext}`.

---

## Reporting Bugs

Please use the **[bug report template](.github/ISSUE_TEMPLATE/bug_report.yml)** when opening a new issue. Include:

- macOS version
- TinyClips version
- Steps to reproduce
- Expected vs. actual behavior
- Any relevant logs or screenshots

---

*Thank you for helping make TinyClips better!*
