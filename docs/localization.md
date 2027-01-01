# Localizing Tiny Clips

This is an **internal migration**, not a claim that the apps are fully translated.
Keep incomplete builds on the integration branch. Do not publish a language just
because the corresponding resources compile: OS matching can select it automatically.

In Settings > General > Language choose System or a language in its own spelling.
Quit from the menu bar or tray and reopen to apply it. Closing the settings window
does not restart the app. Resetting settings returns the choice to System. Changing
the UI language does not change transcription, OCR, existing projects or Agent Control.
On Mac, System uses the current locale. An override changes the language and
script, not the user's region or formatting preferences. The selected catalog
language still determines plural forms. System-owned dialogs and Store content
may follow different preferences.

The [mobile editor](../mobile/README.md) follows the system UI language. The native app,
iOS share extension and browser proof share [Editor.resx and its eight translations](../mobile/src/TinyClips.Mobile/Resources/Strings).
Use `L` for stable keys, `Format` for arguments and `Name` for enum labels; never dispatch
on a translated label. Keep the [iOS usage descriptions](../mobile/src/TinyClips.Mobile/Platforms/iOS/Resources)
in sync with the app plist and declare the supported languages in both iOS bundles.
The same PR check validates these resources, placeholders, bundle languages, permissions
and direct key references. Check computed keys, native dialogs and large text on-device.

## Changing a message

1. Check the [glossary](../shared/localization/glossary.md) and the corresponding
   feature in the other app. Use a stable, feature-specific key. Share translations
   only when meaning and context agree. Explain ambiguous terms and placeholders
   with a catalog comment. Do not concatenate translated sentence fragments.
2. On Mac edit [AppStrings.xcstrings](../mac/TinyClips/AppStrings.xcstrings) in
   Xcode. This separate, manually managed table lets SwiftUI and AppKit use the
   selected bundle, even when it differs from the system. Use `Text(L10n.text("GeneralLanguage"))`
   or `L10n.format("SettingsWindowTitle", displayName)`. For a privacy prompt
   change both English plists and [InfoPlist.xcstrings](../mac/TinyClips/InfoPlist.xcstrings).
3. On Windows edit `Resources.resw` in every [Strings](../windows/src/TinyClips.App/Strings)
   folder. `<TextBlock x:Uid="GeneralHeading" />` takes `GeneralHeading.Text`.
   For an attached property use `GeneralLanguagePicker.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name`.
   For dynamic text use `AppText.Format("SettingsWindowTitle", displayName)`.
   Do not put `x:Uid` properties over live bindings. Keep WinUI resource lookup in
   App, not Core. The test harness uses the English resources without loading WinUI.
   Never put `x:Uid` on a root `Window`: WinUI cannot assign `Window.Title` from
   resources and the window fails to open in every language. Set
   `Title = AppText.Get("PickerCaptureWindow.Title")` after `InitializeComponent`.
4. Update **all** [locales](../shared/localization/locales.json) in the same PR.
   Preserve the meaning of controls, shortcut keys, thresholds, deletion warnings,
   consent, billing and restore language. `%@` and `%ld` are not interchangeable.
   Use positional arguments such as `%2$ld` and `%1$@` when reordering printf
   arguments. Preserve `{0}`, `{1:N2}` etc. on Windows. Format display values
   regionally; keep wire formats and saved values invariant.
   For a count use `L10n.count("StudioSegments", count)` with `%ld` in each
   String Catalog plural variation. On Windows `AppText.Count("StudioSegments", count)`
   selects the `One`, `Many` or `Other` key suffix from the matched resource
   language. Supply `{0}` in each variant, even when forms are identical.
   For grouped whole numbers use `{0:N0}` in all variants.
5. Check search and keyboard focus, including nested settings. Confirm accessible
   feedback and labels even when text is hidden. Avoid fixed-width labels; check
   expanded text, large fonts, multiple DPI settings, German and Japanese.

Run from the repository root with Python 3.10+ (standard library only):

```text
python scripts/check_localization.py --base origin/main
python -m unittest discover -s scripts -p test_localization.py
python scripts/check_localization.py --inventory
```

The PR check compares each platform against its own English resources and the
base revision. It compares occurrences of common literal UI patterns per file,
so moving an old literal to a different file is a migration opportunity. It also
checks resource references, formatting and XAML conflicts. It is not a proof of
translation quality. Review computed strings, error paths, helper arguments,
embedded data, artwork, settings keywords and custom drawing manually.

If an English edit genuinely needs no change in a particular translation,
add a new line to the key's Mac catalog comment or to the matching Windows
language's `<comment>`, for example `reviewed-unchanged[de]: German already uses sentence case`.
Use one line per reviewed language and explain the reason in review. Only notes
new since the PR base count. A note cannot waive a missing or invalid translation.

Use language-neutral values for IDs, tags, action dispatch and serialization.
Do not translate filenames, paths, user data, captured text, captions or commands.
For a literal technical label that must not change, document the reason and
add the exact filename and property or call to `INVARIANTS` in the checker.
Do not exempt a file, an entire control, or sentences containing the label.

## Review and release

AI-assisted drafts require maintainer review. Do not send private code, captures,
keys, account data or user input to translation services. To propose a correction,
open a PR against the native resources or report the language, platform, screen,
current wording and proposed replacement. Include context, not private content.

Before public rollout run `python scripts/check_localization.py --release` to
find remaining literal candidates without the PR baseline. Resolve them and
review legitimate invariants, then check every language in both installed apps,
including the offline language switch, return to System, reset, localized
search, save and error paths, and VoiceOver/Narrator. Verify direct and Store
variants including the Mac privacy messages and Windows PRI contents. Release all
eight languages together only when every affected flow passes review.

For a new language, add its mapping to the locale list, both language pickers,
Xcode known regions and both catalogs, the Windows resource folder, count rules,
glossary and tests. Check native matching with regional preferences and fallback
to English. Verify delivery in the actual Store packages, not just the source tree.
