# TinyClips for Windows — Packaging & Distribution

This folder holds the artifacts for shipping TinyClips via **direct MSIX / winget** and the
**Microsoft Store**. The app is a packaged (MSIX, identity-bearing) WinUI 3 app, which is what
enables toast notifications, startup tasks, and Store distribution.

## Prerequisites

- Windows App Development CLI (`winapp`): `winget install Microsoft.winappcli`
- Windows App SDK + Windows SDK (restored by `dotnet restore` / `dotnet publish`)
- A code-signing certificate (dev: self-signed; release: trusted CA or Store-signed)

## 1. Build a signed MSIX (direct distribution)

```pwsh
# From repo root
$packageDir = (Resolve-Path .).Path + "\artifacts\windows\"

dotnet build windows\src\TinyClips.App\TinyClips.App.csproj -c Release `
  -p:Platform=x64 -p:RuntimeIdentifier=win-x64 `
  -p:TinyClipsDirectReleaseBuild=true `
  -p:EnableMsixTooling=true -p:GenerateAppxPackageOnBuild=true `
  -p:AppxPackageDir=$packageDir -p:AppxBundle=Never `
  -p:UapAppxPackageBuildMode=SideloadOnly -p:AppxPackageSigningEnabled=false

.\windows\packaging\Assert-DirectPackage.ps1 `
  -MsixPath <path-to-x64.msix> -Architecture x64
```

Repeat with `Platform=ARM64`, `RuntimeIdentifier=win-arm64`, and
`Assert-DirectPackage.ps1 -Architecture arm64`. Sign the resulting packages before distribution.
Attach the signed `.msix` files to a GitHub Release (e.g. `v1.0.0`). The automated release
workflow also generates architecture-specific `.appinstaller` files for auto-updating direct installs.

### Automated Windows release workflow

`.github/workflows/windows-release.yml` runs for tags like `v1.0.1-windows` and maps them to
MSIX/winget versions like `1.0.1.0`. It builds x64 + ARM64 as self-contained MSIX
packages, signs them with Azure Artifact Signing, runs WACK, computes winget hashes, generates a
versioned winget manifest artifact, and creates the GitHub Release. The generated App Installer
configuration is published only as standalone `.appinstaller` release assets; neither direct nor
Store packages embed it.

Direct and Microsoft Store release builds embed the public DSN from the
`SENTRY_DSN_WINDOWS` Actions secret. Both workflows upload the app and core PDBs for x64
and ARM64 to `tiny-clips-windows` with `SENTRY_AUTH_TOKEN` and wait for processing before
distribution. The Store workflow uses symbols verified against the actual Store bundle.
WinGet reuses the direct release MSIX files and needs no separate upload.

#### Direct install auto-updates

Each versioned Windows release publishes `TinyClips-x64.appinstaller` and
`TinyClips-arm64.appinstaller` beside the signed MSIX files. Installing through the `.appinstaller`
opts that install into Windows App Installer updates and lets new users install the current version
without knowing its versioned asset URL. Windows checks in the background approximately every eight
hours and also checks on launch when 24 hours have passed since the previous launch check.

The MSIX itself must not embed the App Installer configuration (`uap13:AutoUpdate`). With it
embedded, Windows validates the package on first launch and that first process crashed activating
WinUI (`CLASS_E_CLASSNOTAVAILABLE`, exit code `0xC0000409`) on x64 and ARM64; the second launch
worked. This failed winget validation for 1.8.0 (microsoft/winget-pkgs#442954).
`Assert-DirectPackage.ps1` rejects packages that embed it. Installs made by double-clicking the
MSIX, `Add-AppxPackage`, or winget therefore do not receive App Installer updates; they update
through `winget upgrade` or the in-app update check.

The App Installer files use a dedicated rolling GitHub
Release at `windows-latest`. Its stable App Installer URLs do not change when a new version tag is
published:

```text
https://github.com/jamesmontemagno/tiny-clips/releases/download/windows-latest/TinyClips-x64.appinstaller
```

ARM64 uses the corresponding `TinyClips-arm64.appinstaller` filename. Each rolling App Installer
file references the signed MSIX on its immutable, versioned Windows release URL. The workflow creates
that versioned release before promoting the update metadata, refuses to replace a newer installer
with an older rerun, and verifies the uploaded files. The rolling release is explicitly not marked
as the repository's latest release, avoiding collisions with interleaved macOS releases. Its
`windows-latest` git tag and generated source archives identify the commit that first created the
channel; only the `.appinstaller` assets represent current channel state.

Direct packages are self-contained, bundling the .NET runtime and the Windows App SDK runtime, so a
clean machine needs no separate .NET or Windows App Runtime installation. `winget` and App Installer
install the same direct MSIX and operate on the same package family, so either can advance its
installed version; only installs made through the `.appinstaller` update automatically.

#### Direct release runtime model

Direct GitHub Release and winget artifacts use the `TinyClipsDirectReleaseBuild=true` profile:

| MSBuild property | Direct release effect |
|---|---|
| `PublishAot=false` | Direct releases run on CoreCLR, the same code path as the Store flavor. NativeAOT shipped in 1.8.0 and 1.8.1 and failed at runtime in the screenshot editor, recording setup, and Clips Library; the build did not flag any of it. |
| `SelfContained=true` | Bundles the .NET 11 runtime, so no machine-installed .NET runtime is used. |
| `WindowsAppSDKSelfContained=true` | Includes WinUI 3 and Windows App SDK runtime files inside the MSIX instead of declaring `Microsoft.WindowsAppRuntime` as a framework dependency. |
| `PublishTrimmed=false` | Trimming is off: WinUI 3, H.NotifyIcon, and NAudio rely on reflection that trimming breaks. |

Build and package in one MSBuild invocation. Splitting `dotnet publish` from packaging can lose the
embedded registration-free WinRT `activatableClass` metadata and cause `REGDB_E_CLASSNOTREG` on a
clean machine.

By default, `Assert-DirectPackage.ps1` validates current x64/ARM64 builds and requires:

- `TinyClips.App.exe` and `coreclr.dll` built for the requested architecture;
- bundled `TinyClips.App.dll`, `coreclr.dll`, `hostfxr.dll`, and `hostpolicy.dll`;
- a self-contained `net11.0` runtime configuration and a stable .NET 11.0 CoreCLR payload;
- architecture-matching `libSkiaSharp.dll`, native Whisper libraries, and the bundled Studio segmentation model;
- bundled `Microsoft.WindowsAppRuntime.dll` and `Microsoft.UI.Xaml.dll`;
- no `Microsoft.WindowsAppRuntime` framework dependency;
- no embedded App Installer configuration (`uap13:AutoUpdate` or an `.appinstaller` file); and
- embedded registration-free WinRT activation metadata.

For an already-published release, use `-ExpectedDotNetVersion Auto -RequireCurrentPayloads:$false`.
This derives the expected runtime from the package's TFM, then still requires a stable matching
included framework and matching CoreCLR major/minor version. An explicit version such as
`-ExpectedDotNetVersion 10.0` pins that expectation instead. Historical releases need not contain
today's Skia, Whisper or Studio segmentation payloads; Skia's architecture is still checked when
present. Core runtime/WinUI files, architecture, self-containment, activation metadata and
App Installer exclusions remain mandatory. NativeAOT and framework-dependent packages remain
unsupported by this CoreCLR validator.

Sandbox and launch smoke use this historical mode only for `Source=Release`; current builds and
the release-producing workflow keep the strict defaults. WinGet submission also validates
downloaded published releases in historical mode.

Run the package regression checks against an x64 current-build MSIX and the published
`TinyClips-1.8.2-x64.msix` (no install, signing or Sandbox launch):

```powershell
pwsh -NoProfile -File .github\tests\WindowsDirectPackage.Tests.ps1 `
  -CurrentMsixPath <current-net11.msix> -HistoricalMsixPath <TinyClips-1.8.2-x64.msix>
```

The x64 package is about **105 MiB compressed / 285 MiB expanded** at 1.8.2. For comparison, the
NativeAOT 1.8.1 package was about 35 MiB and the framework-dependent 1.7.5 package about 22 MiB.
Bundling the untrimmed .NET runtime and its ReadyToRun images accounts for most of the growth, in
exchange for clean-machine installation and the same runtime behavior as the Store flavor.

#### Verifying locally in Windows Sandbox (recommended before every release)

```pwsh
.\windows\packaging\sandbox\Invoke-SandboxValidation.ps1 -Source Build -Version 1.8.2     # working tree
.\windows\packaging\sandbox\Invoke-SandboxValidation.ps1 -Source Release -Version 1.8.2   # published tag
```

This starts an **offline** fresh Sandbox, installs no .NET or Windows App Runtime prerequisites,
installs the MSIX, launches it exactly like winget's harness, clicks through onboarding, and
requires the process to stay alive. See [`sandbox/README.md`](sandbox/README.md). Sandbox is
x64-only; for ARM64 run the *Windows Launch Smoke* workflow (`source=release`,
`windows-11-arm` runner).

#### ARM64 build-storage pilot

The *Windows Launch Smoke* workflow has an opt-in `use_local_nvme` input, defaulting to
`false`. It applies only to `source=build` on the `windows-11-arm` matrix leg. Release-mode
smoke tests, x64 jobs, and the normal CI/release/Store workflows are unchanged.

When enabled, a step **before checkout** initializes an unused RAW local NVMe disk as a
ReFS-backed Windows **Dev Drive** at `D:` and replaces the empty workspace with a junction.
This follows the [upstream Dev Drive enhancement](https://github.com/crutkas/t3code/commit/28dcb43a90840abe042a24e4b089b160a5baedb4);
the original pilot used NTFS. Build files, `TEMP`/`TMP`, NuGet packages,
and NuGet's HTTP cache then use that disk. If no suitable disk exists or `D:` is occupied,
the step warns and keeps the default storage. A non-empty or redirected workspace is an
error; setup never recursively deletes the workspace or changes Defender settings. This
is for disposable GitHub-hosted ARM64 runners only, not local machines or self-hosted runners.

To benchmark a branch containing this workflow, dispatch the same commit with storage
disabled and enabled:

```powershell
$branch = "your-pilot-branch"
gh workflow run windows-launch-smoke.yml --ref $branch -f source=build -f asset_version=2.0.0 -f wait_seconds=60 -f use_local_nvme=false
gh workflow run windows-launch-smoke.yml --ref $branch -f source=build -f asset_version=2.0.0 -f wait_seconds=60 -f use_local_nvme=true
```

Repeat several pairs without moving the branch, keeping all other inputs and cache
conditions the same. Compare the ARM64 job's total duration (including NVMe setup) and its
checkout and **Build and package MSIX from this branch** step durations. **Describe runner**
logs `local-nvme-dev-drive` and the cache paths, and the setup step reports the volume's
filesystem, so a fallback is not mistaken for a Dev Drive result. Both runs must still pass
the package verification, launch, and editor smoke checks.
Installed packages in `C:\Program Files\WindowsApps` and deliberate smoke-test waits remain
unchanged; do not expect the pnpm speedup from the
[reference change](https://github.com/crutkas/t3code/commit/199de70c0872c34aa65d49177a431832556a20b3)
to predict .NET build gains.

Run the storage setup's mocked safety checks locally (no real disk operations):

```powershell
pwsh -NoProfile -File .github\tests\WindowsArmNvme.Tests.ps1
```

##### Initial hosted measurements (2026-10-20)

These initial NTFS measurements predate the Dev Drive enhancement. Both runs used commit
`dfb9934a2af3ead03b69ff79e961211ae3a01f75`, `source=build`,
`asset_version=2.0.0`, `wait_seconds=60`, and .NET SDK `10.0.402`. The only dispatch-input
difference was `use_local_nvme`.

| ARM64 metric | [Default storage](https://github.com/jamesmontemagno/tiny-clips/actions/runs/39472796355) | [Local NVMe](https://github.com/jamesmontemagno/tiny-clips/actions/runs/39473916727) |
| --- | --- | --- |
| Build and package step | 3m41s | 2m39s |
| Total job, including setup and cleanup, excluding queue | 6m39s | 6m13s |
| NVMe setup | Skipped | 17s |
| .NET SDK setup | 3s | 32s |
| Checkout | 10s | 10s |

Build/package duration was **62s shorter (28%)**, and the whole ARM64 job was **26s shorter
(6.5%)** in this pair. The enabled run selected a 220 GiB `Microsoft NVMe Direct Disk v2`,
logged `Build storage: local-nvme`, and confirmed the temporary/NuGet paths on `D:`.
Both architectures passed package verification, signing, installation, launch, and editor
single-instance checks in both runs.

This is **one exploratory pair, not an isolated estimate of the storage effect**. GitHub
assigned different `windows-11-vs2026-arm64` image versions: `20261018.189.1` for default
storage and `20261013.183.4` for NVMe. The baseline already had the selected SDK/runtime;
the NVMe run downloaded and installed them, accounting for much of its extra setup time.
Keep the pilot opt-in and repeat measurements on comparable images/cache states before
making it a default or claiming a repeatable speedup.

##### ReFS Dev Drive retest (2026-10-20)

After adapting upstream commit `28dcb43a90840abe042a24e4b089b160a5baedb4`, the following
runs used the same Tiny Clips commit `0e8a3a05008a6e99146940be9d1248844916c48d` and the
same build/version/wait inputs as above. The baseline was repeated once on ARM64 only
to try to obtain a matching runner image.

| ARM64 metric | [Default, attempt 1](https://github.com/jamesmontemagno/tiny-clips/actions/runs/39481560505/attempts/1) | [Default, attempt 2](https://github.com/jamesmontemagno/tiny-clips/actions/runs/39481560505/attempts/2) | [ReFS Dev Drive](https://github.com/jamesmontemagno/tiny-clips/actions/runs/39482988768) |
| --- | --- | --- | --- |
| Build and package step | 4m11s | 3m38s | 3m06s |
| Total job, including setup and cleanup, excluding queue | 8m07s | 7m24s | 6m08s |
| NVMe setup | Skipped | Skipped | 14s |
| .NET SDK setup | 43s | 44s | 3s |
| Checkout | 12s | 11s | 9s |
| ARM runner image version | `20261013.183.4` | `20261013.183.4` | `20261018.189.1` |

All three ARM64 executions passed, as did both full runs' x64 legs. The enabled run
reported `FileSystemType: ReFS`, `FileSystemLabel: DevDrive`, and
`Build storage: local-nvme-dev-drive`; temporary files and NuGet caches were on `D:`.
Package verification, signing, installation, app launch, and editor single-instance
checks all passed.

In these observations, Dev Drive build/package time was **32-65s shorter** and total
job time **76-119s shorter** than the two baselines. These are not isolated storage
effect estimates: both baselines received the older image and downloaded SDK
`10.0.402`/runtime `10.0.13`; the Dev Drive image had them installed already. The repeat
did not achieve matching images, and the two baseline build times themselves varied by
33s. There is also no controlled evidence here that ReFS improves on the previous NTFS
pilot. Keep the optimization opt-in pending more comparable measurements.

#### Verifying on a real clean machine

On a normal Windows 11 machine, direct MSIX and winget installation should not prompt for or install
.NET 11 Desktop Runtime or Windows App Runtime. A pass is the app process running with the tray icon
present. The winget installer manifest intentionally has no runtime `PackageDependencies`.

Required repository secrets:

- `AZURE_CLIENT_ID`
- `AZURE_TENANT_ID`
- `AZURE_SUBSCRIPTION_ID`
- `AZURE_ARTIFACT_SIGNING_ENDPOINT` (for example, `https://wus2.codesigning.azure.net/`)
- `AZURE_ARTIFACT_SIGNING_ACCOUNT_NAME` (for example, `Refractored`)
- `AZURE_ARTIFACT_SIGNING_CERTIFICATE_PROFILE_NAME` (for example, `tinyclips-release`)

The Azure identity must have the **Artifact Signing Certificate Profile Signer** role on the
certificate profile.

### Nightly builds

`.github/workflows/nightly.yml` publishes **Tiny Clips - Nightly**, a second package that installs
beside the release app. It builds `windows/src/TinyClips.App/Package.Nightly.appxmanifest`
(`-p:TinyClipsNightlyBuild=true`) instead of `Package.appxmanifest`. The identity is
`Refractored.TinyClips.Nightly`, with the same publisher and signing as the release package, so it
has its own package family, local data, startup task, and Agent Control pipe. The build is the
direct release profile (self-contained, CoreCLR) with the commit stamped in; the project rejects
combining it with `TinyClipsStoreBuild`.

Nightly versions are `yyyy.Mdd.Hmm.0` (for example `2026.520.800.0` for 08:00 on May 20th), so
each build is higher than the last. The workflow publishes only when files that ship in the
Windows app changed since the last nightly (`scripts/nightly/detect_changes.py`); a manual run can
set `force`. It then:

1. Builds and validates (`Assert-DirectPackage.ps1`) the x64 and ARM64 packages, uploads their
   App and Core portable PDBs to Sentry, then signs the packages and runs WACK.
2. Creates the immutable `windows-nightly-<yyyyMMddHHmm>-<sha7>` release with the MSIX files and
   the commits since the last nightly. The newest 10 of these are kept.
3. Promotes `TinyClips-Nightly-x64.appinstaller` and `TinyClips-Nightly-arm64.appinstaller` to the
   rolling `windows-nightly` release, refusing a downgrade and verifying the uploaded files, then
   records the built commit in `nightly.json`. A failed run records nothing, so the next night
   tries again.

Download the [x64](https://github.com/jamesmontemagno/tiny-clips/releases/download/windows-nightly/TinyClips-Nightly-x64.appinstaller)
or [ARM64](https://github.com/jamesmontemagno/tiny-clips/releases/download/windows-nightly/TinyClips-Nightly-arm64.appinstaller)
App Installer file, then double-click the downloaded file to install.

Nightlies update only through App Installer. They are not submitted to winget or the Store.
In **Settings → About**, **Check for updates** queries the registered App Installer feed. When an
update is available, **Update now** installs it from that feed with
`PackageManager.AddPackageByAppInstallerFileAsync`. The app registers for restart, so Windows closes
and reopens it. Checks wait for any capture to finish, and installs also wait until editors and
Studio are closed. **Get Nightly installer** opens the Nightly release page for a manual update
or to set up automatic updates if the app was installed from a standalone MSIX. The job runs in
the `windows-nightly` GitHub environment, whose federated credential on the Azure signing identity has the subject
`repo:jamesmontemagno/tiny-clips:environment:windows-nightly`. A run from a branch other than the
default branch publishes the same releases with a `-test` suffix (`windows-nightly-test`) so the
workflow can be tried without touching the real channel.

## 2. Publish to winget

The three-file manifest in this folder (`*.yaml`) is the winget submission. After a signed
release exists:

1. Fill in the installer manifest:
   - `InstallerUrl` → the Release asset URL
   - `InstallerSha256` → `winget hash <path-to.msix>`
   - `SignatureSha256` → `winget hash --msix <path-to.msix>`
   - `PackageFamilyName` → from `Get-AppxPackage Refractored.TinyClips | Select PackageFamilyName`
2. Validate: `winget validate --manifest windows/packaging/winget`
3. Test locally: `winget install --manifest windows/packaging/winget`
4. Submit a PR to [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs) (or use
   `wingetcreate submit`). This can be automated in CI on each tagged release.

The locale manifest already includes:
- `PrivacyUrl: https://tinyclips.app/privacy.html`

> ⚠️ Requires the maintainer's GitHub account; the signed MSIX + hashes can only be produced
> from a release build with the real signing certificate.

## 3. Microsoft Store

1. Reserve the app name **Tiny Clips** in Partner Center.
2. Associate the app identity (`winapp` can pull the Store identity to override the dev
   `Package.appxmanifest` `Identity`).
3. Build the Store-configuration MSIX (Store handles signing) and upload via Partner Center
   or `winapp` Store submission.
4. Build with the Store flavor flag so Store-only distribution behavior is enabled while the
   direct self-contained profile stays disabled:
   `dotnet build windows\src\TinyClips.App\TinyClips.App.csproj -c Release -p:Platform=x64 -p:TinyClipsStoreBuild=true -p:TinyClipsDirectReleaseBuild=false -p:PublishAot=false -p:SelfContained=false -p:WindowsAppSDKSelfContained=false`
   (the Store workflow creates the x64 + ARM64 upload bundle).
5. Complete the listing metadata, privacy, and screen-recording capability declarations.
   - Privacy policy URL: `https://tinyclips.app/privacy.html`

### Crash-report symbols

The **Windows Store Publish** workflow enables PDB generation and includes `.appxsym` symbol
archives in the x64 + ARM64 `.msixupload` sent to Partner Center by `msstore publish`. The
symbol archives travel inside the Store upload, not just as a separate GitHub artifact.
The workflow locates the Visual Studio C++ tools and passes their installation root to
MSBuild so that `mspdbcmf.exe` can be found; missing symbol prerequisites fail the build.

Before saving the upload artifact and again before submission, the workflow runs:

```pwsh
.\windows\packaging\Assert-StoreUpload.ps1 -UploadPath <path-to.msixupload>
```

This check requires both x64 and ARM64 packages and the matching `TinyClips.App.pdb` and
`TinyClips.Core.pdb` symbols. Missing or mismatched symbols stop publication rather than
silently producing a Store submission without app symbols. The checks do not submit anything
to Partner Center and can also be run against a downloaded `windows-store-package` artifact.

Store bundle resource indexing can emit `PRI249` for the `TINYCLIPS-PLAN` qualifier in the
three bundled `.tinyclips-plan.json` filenames. This is an intentional, narrowly accepted
packaging warning, not a compiler/analyzer suppression: the names are part of the shared
template format, and the files are loaded directly rather than through resource lookup.
The .NET 11 migration upload was inspected to confirm all three templates match the source
bytes in **both** architecture payloads. Keep that payload check when changing resource
indexing or template packaging; do not rename the shared files just to silence the warning.

Submit the complete `.msixupload`, not just its `.msixbundle`, to retain symbols for
[Partner Center crash analytics](https://learn.microsoft.com/windows/msix/package/packaging-uwp-apps).
Previously submitted releases without symbols are not repaired by rebuilding a later version.

> ⚠️ Requires a Partner Center account; cannot be completed from the repo alone.

## Capabilities

The current feature set (Graphics.Capture, toast notifications, file save to
Pictures/Videos) runs under `runFullTrust` with package identity — no extra manifest
capabilities are required. The `microphone` device capability is already declared in
`Package.appxmanifest` to support audio recording.
