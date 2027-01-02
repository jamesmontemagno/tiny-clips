# Tiny Clips photo editor

Source preview for **iPhone and iPad (iOS/iPadOS 16+)** and **Android phones and tablets (Android 10+)**. This is a local editor for still images, not a mobile screen recorder. There is no public store release, account, cloud sync, image upload service or mobile Agent Control. Access to personal media, OCR and privacy approval is intentionally through the UI only. Desktop capture, Studio and Agent APIs are unchanged.

## Try an edit

1. Choose **Open image** for an editable draft or **Quick Edit** to start without a draft. Pick from Photos or Files, take a photo, paste an image or [start in another app](#edit-a-shared-image).
2. Crop, draw, or open **Tools** for shapes, callouts, numbered steps, emoji, pointers, images, a spotlight and magnifiers. Drag the middle arrow handle to bend it. A crop hides marks without stretching or deleting them. Pinch to pan/zoom; **Fit** toggles actual size. **Layers** keeps your zoom and only pans if the selected mark is offscreen.
3. Open **Background** in **More** or the inspector. Pick a transparent frame, one of 12 desktop solids or 12 gradients, or **Image** for 11 bundled backgrounds. The **+** tile lets you bring your own image; opening the gallery alone doesn't replace the background. Tap a color or either gradient stop to customize it. Tune direction, padding, corners, shadow and placement in the preview. **Apply** makes one undoable edit; **Cancel** keeps the previous frame.
4. In **More**, save a named style, replace the source, or **Find and redact text**. Review each match or search for a phrase; applying the approved masks is one undo step. Switching styles doesn't repaint existing marks unless you choose Restyle. Styles do not contain image files, paths, or text annotations.
5. **Export** a flattened copy to Photos or Files, copy a PNG, or open the system share sheet. PNG at 100% is the default. JPEG (with a matte) and WebP, quality and scale are available. Choose Files if Photos doesn't accept the selected encoding. Opening the share sheet does not confirm delivery.

On tablets and in wide browser windows, a rail exposes the drawing and focus tools. The collapsible inspector puts common settings such as ink and stroke width above **Layers**. With no selection, they set up the next mark without adding an undo step. For landscape or square artwork in a tall window the inspector moves underneath. Quick settings and backgrounds are on the left, layers on the right.

Choose **More settings** (**Adjust** on the floating phone dock) to fine-tune a layer. Drag the layer or its four-way move handle in the preview, or use **Position** for precise sizes, coordinates and nudges. **Apply** keeps the position and style as one undo step. **Cancel** discards both. Tap a color chip for the system color picker on iOS or the spectrum, hex and opacity controls on Android and web.

Pen, arrow, line and shape strokes range from 1 to 256 source pixels. The slider gives thin strokes more room; tap the number to enter an exact width. **Expand canvas to fit annotations** makes room for wide strokes even on tiny images, including strokes enlarged beyond the picker range by **Scale to fit and center** when replacing the image. The canvas can grow by one image width or height per side, plus the painted edge. A mark moved, bent or rotated farther out can still be clipped. Cropping or turning expansion off clips marks at the image edge.

Shapes start with equal width and height. Drag inside the outline to move, or use the corners to resize. Turn off **Lock aspect ratio** in the inspector (or the shape chooser or **Adjust** on phones) to draw or resize freely. Turn it back on to keep the current shape’s proportions on resize. This choice lasts for the current edit, independently of rotation snapping and the image overlay’s aspect lock.

## Mobile settings

Tap the **gear** in the library or open **More → Settings** while editing. Check the installed version and build, open the [privacy policy](https://tinyclips.app/privacy.html) or [terms of use](https://tinyclips.app/terms.html) in your browser, or change these device preferences:

- **Toolbar shortcuts** previews the annotations that fit. Tap a name to put it first, use the arrows to move it one place, or tap × to keep it only in **Tools**. The same order adapts as you rotate, resize or unfold. On tablets, hiding shortcuts shortens the rail without changing its width, so the photo stays in place at the same zoom. **Select**, **Crop** and **Tools** stay pinned even if you hide every shortcut. **Apply** saves the order without editing the photo; **Cancel** drops your changes. **Restore default shortcuts** puts Arrow, Pen, Text and Redact first.
- **Send crash reports** is on by default in configured Release builds of the full app. Switching it off stops new reports immediately, including after relaunch. It doesn't delete reports already sent. Debug and unconfigured builds show the switch off and unavailable. Neither the iOS share sheet nor the web editor sends reports.

Only a terminating .NET exception triggers a report. Sentry receives exception types, managed stack frames and symbol IDs, SDK metadata and the app and OS versions. No images, edits, OCR text, exception messages, file paths, user or device identifiers, attachments, native crash dumps, sessions, logs, replays or performance traces. Sentry sees the IP address of the HTTPS connection. Both projects are configured not to store the IP or derived location in reports. Editing and recognition still work offline. Debug symbols come from the build system, not the device.

## Edit a shared image

- **iPhone or iPad: Photos → Share → Tiny Clips.** One photo opens in Quick Edit inside the share sheet. Draw with the pen, add an arrow, choose an ink color, or drag a solid black redaction. Undo and redo are available. The same 32 MP input limit applies here. Quick Edit reduces images over 4 MP to fit the share sheet's memory budget. Check the dimensions in **Export** before saving a flattened PNG to Photos or Files or copying it to the local clipboard. The original stays untouched.
- **Continue in Tiny Clips** is the only share-sheet action that puts a copy in the private inbox. iOS doesn't let a Photos Share Extension launch its app. Open Tiny Clips yourself to edit the flattened PNG at the displayed size. Marks already on it can't be moved or undone there. Cancelling the sheet or exporting elsewhere doesn't queue a copy.
- **iOS: Open in Tiny Clips** (or **Open With → Tiny Clips** in Files) and **Android: Share → Tiny Clips** open one image in the full editor at the original resolution, up to 32 MP. Use this route instead of the iOS share sheet if you need the full toolset or full size. Availability depends on the sending app. Tiny Clips reads the file and exports a new copy; it never edits the original in place.

The full app automatically opens the latest new arrival in **Quick Edit** without a draft or thumbnail. If an edit is opening or already on screen, Tiny Clips queues the image and tells you when the editor is visible. From the library, **Open shared image** lets you open a waiting copy with or without a draft, or discard it. Earlier arrivals, old inbox entries and images that failed to open aren't retried automatically on launch.

## What stays on the device

- **Drafts are not redacted copies.** With **Open image**, saving starts on the first committed edit. Tiny Clips saves a versioned manifest, the source with its hidden pixels, and any image layers and backdrop. Reopen, rename or delete from the library. Delete removes the draft, not the original or any exports. Drafts and styles live in app-private, backup-excluded storage; iOS uses Complete Data Protection. If a first save fails and Tiny Clips cannot delete the temporary files, it warns you that hidden pixels may remain. Opening the draft list retries deletion. If it is still blocked, choose **Retry** to try again or **Close** to access your other drafts. Unfinished drafts are never shown. No separate biometric lock. There is no persistent undo, OCR text, search history or review approval.
- **Quick Edit** in the full app stays in memory with no draft or thumbnail unless you choose **More → Save draft**, even before the first mark. Back offers to keep edited layers even after you export a copy. Saving keeps the live session, including undo and zoom, and enables autosave for this image only. Cancel or a failed save leaves the edit open. If the draft is too large, remove unnecessary layers and retry. The 32 MiB limit for the draft manifest includes pen paths and other layer data; image files are stored separately. Until saved, the edit can be lost if the app quits. The iOS Photos share sheet never saves drafts.
- **Shared files.** Incoming copies for the full editor stay in the private, backup-excluded inbox only until opened or discarded. These can include the original pixels and metadata. Android camera output is temporary. Android shares and clipboard copies grant read access to a flattened cache file; files older than a day are removed at the next launch or handoff. iOS removes app-owned Open In copies even if import fails. The app and Photos extension remove temporary exports when the picker or share sheet finishes. Each cleans up interrupted exports the next time it opens. The extension skips cleanup if another Files picker is still using its export folder. Copies already delivered to another app are outside Tiny Clips' control.
- **Use solid redaction for secrets.** Blur and pixelation are visual effects, not secure removal. Cropping and solid masking precede filtering and lens sampling; solid masks also cover the final markup. Apple Vision and the bundled Latin-script ML Kit model on Android scan the visible source with all redactions blacked out. Recognition can miss or misplace text. Inspect the whole image, including overlays and lenses, before sharing. Replacing the source requires fresh approval before output; privacy-relevant changes and reopening revoke it. Replacement drafts have no thumbnail.
- Outputs are newly encoded pixels without the original metadata, GPS, embedded previews, layers, editor handles or OS materials. Input: still PNG, JPEG, WebP, or HEIC/HEIF if the platform decoder supports it. Limits: 128 MiB per input, 32 million pixels across distinct assets and separately for output, 16,383 pixels per edge, 1,000 layers, up to 60 undo steps and 8 pending shares. Use a smaller input or lower the output scale if necessary.

## Build and test

From the repository root, use the [.NET SDK in global.json](../global.json). The [portable engine](src/TinyClips.Photo/) references the [shared screenshot helpers](../shared/screenshot/README.md), not Windows Core. The tests replay desktop fixtures and exercise protected rendering, OCR geometry, replacement and draft recovery, without a MAUI workload.

```sh
dotnet test mobile/tests/TinyClips.Photo.Tests -c Release
python3 scripts/check_localization.py --base origin/main
```

For the [native app](src/TinyClips.Mobile/), install the .NET 11 `maui-ios` and `maui-android` workloads with their matching Xcode, JDK and Android SDK. Examples on Apple silicon:

```sh
dotnet build mobile/src/TinyClips.Mobile -f net11.0-ios -p:RuntimeIdentifier=iossimulator-arm64
dotnet build mobile/src/TinyClips.Mobile -f net11.0-android -p:RuntimeIdentifier=android-arm64 -p:EmbedAssembliesIntoApk=true
```

Use `-c Release` to test a trimmed build. On the iOS simulator also pass `-p:TrimMode=partial`; the simulator otherwise copies assemblies without trimming them. [Simulator builds](src/Directory.Build.targets) use ad hoc signing and keep the app and extension entitlements without requiring an Apple certificate or profile.

Both mobile apps use `com.refractored.tinyclips`. The embedded [iOS Share Extension](src/TinyClips.Share/) uses `com.refractored.tinyclips.share`. Both Apple targets need `group.com.refractored.tinyclips` for the incoming image inbox and Complete Data Protection. On Android, the system Photo Picker (API 33+) or document picker supplies the image. The camera and outbound shares use the private `com.refractored.tinyclips.images` provider with per-URI grants. No broad storage permission is needed. Only reporting-enabled Release packages request `INTERNET`; the [network policy](src/TinyClips.Mobile/Platforms/Android/Resources/xml/crash_network.xml) prohibits cleartext and trusts system certificates only for the Sentry ingest host. The [manifest overlay](src/TinyClips.Mobile/Platforms/Android/CrashReporting.xml) removes the bundled OCR library's transport backends and upload jobs. The crash switch stops reports, not the OS permission.

If you installed an early preview with the `.mobile` suffix, this is a **separate installation**. Drafts, styles and pending shares do not migrate. Export any edits you need from the old app before removing it; a flattened export cannot restore editable layers.

The iOS share sheet uses UIKit, ImageIO and Core Graphics without MAUI or SkiaSharp. In the full editor, MAUI owns the controls. UIKit supplies SF Symbols, native menus and sheets, **Liquid Glass** on iOS/iPadOS 26+, and system material on earlier versions. The [floating controls](src/TinyClips.Mobile/Platforms/iOS/Glass.cs) live inside the material so their symbols and labels can follow the glass appearance as you pan over light and dark images. Android uses **Material 3**, native sheets and menus, and a Shiny color picker. SkiaSharp and HarfBuzz draw the artwork, selection handles, thumbnails, review and output. The app and extension follow the [system UI language](../docs/localization.md); font availability and OCR languages vary by device.

## Store builds and beta delivery

The [Mobile editor workflow](../.github/workflows/mobile.yml) checks relevant PRs and pushes to `main` and `develop` without credentials. It tests the photo engine, shortcut order and outgoing crash envelope and checks the [store kit](store/README.md). Each native build runs first without a DSN, then with a placeholder public key. The [package checks](ci/check_package.py) inspect both trimmed iOS bundles, entitlements and privacy manifests and the unsigned Android bundle, permissions, image provider and network policy. The [symbol check](ci/sentry_symbols.py) matches debug IDs without uploading. Shiny publishes to a temporary directory **without deploying it**. Set `MobileTarget` before restore to select one native platform. Keep the workload pin in sync with the SDK, Xcode and Android toolchain.

### One-time setup

In GitHub **Settings → Environments**, restrict `mobile-ios` and `mobile-android` to the **main branch only** (no tags), require reviewer approval and disable admin bypass. These rules live in GitHub, not in the workflow. Each release job waits for its own approval; the owner can approve their own dispatch.

Use **Actions secrets**, never plain variables. Repository secrets resolve in these jobs, but are also available to other eligible workflows **without** environment approval. Prefer environment secrets of the same names; they take precedence. To restrict an existing credential, re-enter it in the matching environment, check other consumers and remove the repository copy. `gh secret list` and `gh secret list --env mobile-ios` (or `mobile-android`) show names, not values or validity.

| Environment | Secret | Value |
| --- | --- | --- |
| Both | `SENTRY_AUTH_TOKEN` | CI-only token authorized to upload debug files to the two mobile projects. Never include it in a build. |
| `mobile-ios` | `SENTRY_DSN_IOS` | Public HTTPS DSN for `refractored-llc/tiny-clips-ios` |
| | `APPLE_IOS_APPSTORE_CERTIFICATE_P12` | Base64 of a `.p12` with one valid distribution certificate and its private key |
| | `APPLE_IOS_APPSTORE_CERTIFICATE_PASSWORD` | Password for the `.p12` |
| | `APPLE_REFRACTORED_ISSUER_ID` | App Store Connect team API issuer ID |
| | `APPLE_REFRACTORED_KEY_ID` | ID of the team API key |
| | `APPLE_REFRACTORED_P8_KEY` | Contents of the `.p8` in PKCS#8 PEM form, including header and footer; **not** base64-wrapped |
| `mobile-android` | `SENTRY_DSN_ANDROID` | Public HTTPS DSN for `refractored-llc/tiny-clips-android` |
| | `ANDROID_PLAYSTORE_KEYSTORE` | Base64 of the Android upload keystore (`.jks` or PKCS#12) |
| | `ANDROID_PLAYSTORE_KEYSTORE_PASSWORD` | Keystore password |
| | `ANDROID_PLAYSTORE_KEY_ALIAS` | Upload key alias, not a debug key |
| | `ANDROID_PLAYSTORE_KEY_PASSWORD` | Private key password; set it even if identical to the keystore password |
| | `GOOGLE_PLAY_SERVICE_ACCOUNT_JSON` | **Only for Play upload**: service account key as raw JSON |

- **Apple:** The [Mac App Store app](../docs/app-store-variant-setup.md) already uses `com.refractored.tinyclips`. [Add iOS to that app record](https://developer.apple.com/help/app-store-connect/create-an-app-record/add-platforms/) on the same team instead of creating another listing. Register `com.refractored.tinyclips.share`, assign the shared App Group and enable Complete Data Protection for both IDs. Check existing Mac profiles after changing capabilities. Generate one active `IOS_APP_STORE` profile per ID for the same certificate. The API key needs access to read profiles and, for TestFlight, upload builds. CI selects the imported distribution identity by fingerprint and downloads **both** iOS profiles by bundle ID. It does not read `APPLE_IOS_APPSTORE_PROFILE` or use a macOS profile. It verifies the packaged IDs, profile UUIDs, team, entitlements and versions. Fill in TestFlight **Test Information** (primary locale, beta description and feedback email) before upload. Answer export-compliance questions in App Store Connect.
- **Google:** Create the Play Console app for `com.refractored.tinyclips`, enable Play App Signing and back up the upload key. For a new listing, run a sign-only build and upload the first `.aab` to internal testing **manually**. Complete the required setup and tester list in Play Console. Enable the Google Play Android Developer API and grant the service account access to release to testing tracks for this app only, not production.
- **Sentry:** Keep IP scrubbing, data scrubbing, default scrubbers and removal rules for `user.geo.**`, `user.**`, `request.**` and `contexts.device.**` enabled on **both** projects. Verify these server-side settings before distribution; the SDK cannot control what a server infers from a connection. Only the public DSN goes in the main app. The [project](src/TinyClips.Mobile/TinyClips.Mobile.csproj) validates the host and platform-specific project ID. Coordinate any host or project change with the Android policy, package checks and workflow.

### Run a release

1. In **Actions → Mobile editor → Run workflow**, select `main`. Enter `base_version` as `major.minor.patch` (default `1.0.0`). Both stores and the Share Extension use build number `100 + github.run_number`. Dispatch a **new run** to get a new build number after an upload; a rerun reuses it.
2. Leave all checkboxes off to validate and download `mobile-store-assets`. For signed downloads, enable `build_release` and select `ios`, `android` or `both`. After validation and environment approval, each selected job rebuilds with its real DSN, signs and verifies the package. **Even sign-only jobs upload symbols to Sentry** before making the signed artifacts available: matched portable PDBs for Mobile, Photo and Editing, plus the main app dSYM on iOS. No source bundles or extension symbols. A failed symbol check or upload blocks that platform's distribution. The signed `TinyClips-iOS-…` (`.ipa`), `TinyClips-Android-…` (`.aab`) and listing kit expire after 14 days.
3. To distribute to testers, explicitly select `upload_testflight` and/or `upload_play_internal` on the same dispatch. TestFlight waits for processing; tester access follows App Store Connect settings. Play releases to the **internal** track only. Each platform runs independently after validation; check the store before retrying if only one upload succeeded.

Signing and uploads default to **off**. The workflow does not change listing metadata, submit for App Review, promote to production or publish the website. Before distributing a reporting-enabled build, publish the approved policy and terms and verify the [store disclosures](store/README.md#privacy-before-distribution). Test the switch, sharing and redacted exports on signed devices. Supply a support URL and complete each store's content and compliance declarations.

## Browser experiment

The [Shiny WebAssembly host](web/) links the same editor views and renderer. It is isolated from native restore and needs the additional `wasm-tools` workload. Serve the published static files over HTTP, not `file://`:

```sh
dotnet publish mobile/web -c Release
python3 -m http.server 8000 --bind 127.0.0.1 --directory mobile/web/bin/Release/net11.0-browser/publish/wwwroot
```

Open <http://127.0.0.1:8000> or try the [hosted editor](https://tinyclips.app/web/). The capture mark shows progress as the editor downloads and stays still if you prefer reduced motion. The editor follows your browser's preferred languages, falling back to English. A localized reload action lives in the entry page so it works even if the runtime or its catalogs fail to load.

On the start screen, **Open image** or paste a PNG, JPEG or WebP with **⌘V** or **Ctrl+V**. Only pressing **Paste image** requests clipboard access, which requires a secure context (HTTPS or loopback) and browser support. If blocked, use the shortcut or open a file. Pasting won't replace an active edit. Use Tab to move through controls and Escape to cancel a dialog. Shiny reserves touch pinches for the app; use browser keyboard zoom to enlarge the interface.

Opening or pasting keeps your work in memory. **Save draft** asks for confirmation and an optional name. Only then do edits to that image, including undo and redo, save automatically. **Checking…** means the editor is verifying that your version is still in the browser. Wait for **Saved** before closing the tab. If storage is blocked or full, retry or download a copy. If Tiny Clips can't hide an older preview in storage or in other open galleries, it warns you. Close other tabs showing the gallery, allow site storage, then retry or delete the draft. If another tab changed or deleted the draft, retry offers to save a separate draft rather than overwrite it. Competing edits can hide the preview. Open the saved version and edit it to get a new preview.

**Drafts in this browser** lists saved edits newest first. Open a preview to keep editing; use **More** to rename or delete it. Drafts use this site's IndexedDB in the current browser profile. They keep the **full source pixels, including anything cropped or redacted**, editable layers, image assets and background. Only the edited result is previewed. A random draft ID and version markers in local storage keep outdated previews out of other windows. These markers contain no name, image or edits. A replaced source has no preview and needs fresh approval on reopening. Undo history and review approval aren't saved. Anyone using this profile can open the drafts. Clearing site data, ending private browsing or the browser reclaiming space can erase them.

**Export → Download** creates a flattened image, not an editable backup. After the first download request per page load, a dismissible invitation opens the Mac and Windows install options in a new tab only if you follow the link. It sends no image or referrer. Browsers don't confirm download completion, so unsaved edits still get a discard warning. There is no backend, upload, sync, Agent access, device OCR, incoming share support or named styles. The beta backend copies a raster canvas; it cannot use installed fonts. Artwork uses bundled Open Sans, with unsupported characters rejected rather than exported as missing glyphs. Emoji and font selection are native-only. See the [font license](src/TinyClips.Mobile/Resources/Fonts/LICENSE.txt). Browser-specific SkiaSharp and HarfBuzz native packages match the WebAssembly linker and do not change the native or Windows dependencies.

## Video: proposal only

Keep the first video workflow local and single-clip: open MP4/MOV, scrub and play at 1x, select In and exclusive Out, optionally remove audio, and export a **new** MP4. Send a full-resolution frame to the photo editor without changing the trim selection. Reuse [source-time trim rules](../windows/src/TinyClips.Core/Editing/VideoTrimSelection.cs); evaluate Shiny playback, AVFoundation and Android Media3 Transformer. Verify orientation, variable frame rates, sound sync, cancellation and actual removal of trimmed samples before enabling export. No video dependencies, speed changes, GIFs, recording, Studio or multi-clip timeline in this preview.
