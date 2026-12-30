---
name: bump-swift-version
description: Bump the Tiny Clips macOS app version, or both macOS and Windows, using the shared PowerShell script.
argument-hint: "[version] (e.g., 1.9.0)"
user-invocable: true
---

# Bump Tiny Clips App Versions

From the repository root, use PowerShell 7 on macOS or Windows:

```powershell
pwsh -NoProfile -File ./scripts/bump-app-version.ps1 3.1.0
```

Use `-Platform Mac` for a Swift-only bump, including `/bump-swift-version`,
or `-Platform Windows` for a Windows-only bump. Use `X.Y.Z`; Mac-only also
accepts `X.Y`. The script validates all selected version fields before writing
and preserves file formatting.

Verify the diff:

- macOS: both Info plists' `CFBundleShortVersionString` and all four Xcode
  `MARKETING_VERSION` settings use the requested version.
- Windows: the app project uses `X.Y.Z`, and the direct and Store MSIX
  manifests use `X.Y.Z.0`. The nightly package is not changed.

Follow the repository's validation instructions for the selected platforms.
Only commit, open a PR, or tag a release when requested.
