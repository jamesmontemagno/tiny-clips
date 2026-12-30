---
description: "Localize every changed app-owned message on macOS and Windows."
applyTo: "mac/TinyClips/**/*.swift, mac/TinyClips/*.plist, mac/TinyClips/*.xcstrings, windows/src/**/*.cs, windows/src/**/*.xaml, windows/src/**/*.resw, windows/src/**/*.appxmanifest, shared/localization/**"
---

# Localization

- In **the same PR**, add or update English, Spanish, French, German, Brazilian
  Portuguese, Italian, Japanese, Simplified Chinese and Korean in each affected app.
  Read [the workflow](../../docs/localization.md) and [glossary](../../shared/localization/glossary.md).
- Include icon-only names, values, announcements, tooltips, keyboard hints, search,
  notifications, permissions, errors and recovery, in-app Guide, What's New and
  purchase/approval text. Review both distribution variants and the counterpart app.
- Mac: use `L10n.text` / `L10n.format` with manually managed keys in
  `AppStrings.xcstrings`, including in independent AppKit hosts. Localize privacy
  messages in `InfoPlist.xcstrings`. Keep search IDs independent of visible labels.
- WinUI: use `x:Uid` for static properties, `AppText.Get` / `AppText.Format` in code,
  `ms-resource:` in manifests. Do not override bindings in resources. For searchable
  settings, keep `x:Name`, parent names and navigation tags stable. Never put `x:Uid`
  on a root `Window`; set `Title` with `AppText` after `InitializeComponent`.
- Translate complete messages, not sentence fragments. Preserve argument indexes,
  types and shortcuts. Use locale-aware counts and regional formatting.
  Never translate user content, stored keys, identifiers, file formats, automation
  responses, URLs, command tokens, brand names or store-supplied prices.
- Run `python scripts/check_localization.py --base origin/main` and the relevant
  platform tests. Inspect German expansion and Japanese glyphs, keyboard focus,
  VoiceOver/Narrator and secondary windows. Report what was and wasn't verified.
