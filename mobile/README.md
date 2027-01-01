# Tiny Clips photo editor

Source preview for **iPhone and iPad (iOS/iPadOS 16+)** and **Android phones and tablets (Android 10+)**. This is a local editor for still images, not a mobile screen recorder. There is no store build, account, sync, upload or mobile Agent Control. Access to personal media, OCR and privacy approval is intentionally through the UI only. Desktop capture, Studio and Agent APIs are unchanged.

## Try an edit

1. Choose **Open image** for an editable draft or **Quick Edit** for no draft. Pick from Photos or Files, take a photo, or paste an image. You can also share one image to Tiny Clips from another app. Open the shared image from the library and choose a mode; it won't replace a work in progress.
2. Crop, draw, or open **Tools** for shapes, callouts, numbered steps, emoji, pointers, images, a spotlight and magnifiers. Drag the middle arrow handle to bend it. A crop hides marks without stretching or deleting them. Pinch to pan/zoom; **Fit** toggles actual size. Use **Layers** and **Adjust** for numeric positions, sizes and nudges instead of dragging. The phone dock becomes a rail with a side inspector in wide windows.
3. In **More**, choose a background/frame, save a named style, replace the source, or **Find and redact text**. Review each match or search for a phrase; applying the approved masks is one undo step. Switching styles doesn't repaint existing marks unless you choose Restyle. Styles do not contain image files, paths, or text annotations.
4. **Export** a flattened copy to Photos or Files, copy a PNG, or open the system share sheet. PNG at 100% is the default. JPEG (with a matte) and WebP, quality and scale are available. Choose Files if Photos doesn't accept the selected encoding. Opening the share sheet does not confirm delivery.

## What stays on the device

- **Drafts are not redacted copies.** From the first committed edit, Tiny Clips saves a versioned manifest, the source with its hidden pixels, and any image layers and backdrop. Reopen, rename or delete from the library. Delete removes the draft, not the original or any exports. Drafts and styles live in app-private, backup-excluded storage; iOS uses Complete Data Protection. No separate biometric lock. There is no persistent undo, OCR text, search history or review approval.
- **Quick Edit** keeps the edit in memory, with no draft or thumbnail. Closing an undelivered edit prompts before discard. Process termination can lose it. Shared inputs wait in a private, bounded inbox until opened or discarded. The iOS extension acknowledges receipt; open the app yourself. Android camera output is temporary. Android shares and clipboard copies grant read access to a flattened cache file; files older than a day are removed at the next launch or handoff. iOS removes handoff files when the picker or share sheet finishes and cleans up on launch. Copies already delivered to another app are outside Tiny Clips' control.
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

Use `-c Release` to test a trimmed build. On the iOS simulator also pass `-p:TrimMode=partial`; the simulator otherwise copies assemblies without trimming them. For signed iOS devices, provision `com.refractored.tinyclips.mobile` **and** `com.refractored.tinyclips.mobile.share` for the same team, with `group.com.refractored.tinyclips.mobile` and the Data Protection capability in both profiles. The app embeds the [share extension](src/TinyClips.Share/). On Android, use the system Photo Picker on API 33+ or the document picker, and the camera app via a scoped content URI. There is no broad storage permission or `INTERNET` permission.

MAUI owns the controls. UIKit supplies SF Symbols, native menus and sheets, **Liquid Glass** on iOS/iPadOS 26+, and system material on earlier versions. Android uses **Material 3**, native sheets and menus, and a Shiny color picker. SkiaSharp and HarfBuzz draw the artwork, selection handles, thumbnails, review and output. The app and extension follow the [system UI language](../docs/localization.md); font availability and OCR languages vary by device.

## Browser experiment

The [Shiny WebAssembly host](web/) links the same editor views and renderer. It is isolated from native restore and needs the additional `wasm-tools` workload. Serve the published static files over HTTP, not `file://`:

```sh
dotnet publish mobile/web -c Release
python3 -m http.server 8000 --bind 127.0.0.1 --directory mobile/web/bin/Release/net11.0-browser/publish/wwwroot
```

Open <http://127.0.0.1:8000>. Choose a local PNG/JPEG/WebP and **Download** before closing the tab. No backend, upload, draft storage, device OCR, incoming shares, named styles or offline background gallery. The browser doesn't confirm download completion. The beta backend copies a raster canvas; it cannot use installed fonts. Artwork uses bundled Open Sans, with unsupported characters rejected rather than exported as missing glyphs. Emoji and font selection are native-only. See the [font license](src/TinyClips.Mobile/Resources/Fonts/LICENSE.txt). Browser-specific SkiaSharp and HarfBuzz native packages match the WebAssembly linker and do not change the native or Windows dependencies.

## Video: proposal only

Keep the first video workflow local and single-clip: open MP4/MOV, scrub and play at 1x, select In and exclusive Out, optionally remove audio, and export a **new** MP4. Send a full-resolution frame to the photo editor without changing the trim selection. Reuse [source-time trim rules](../windows/src/TinyClips.Core/Editing/VideoTrimSelection.cs); evaluate Shiny playback, AVFoundation and Android Media3 Transformer. Verify orientation, variable frame rates, sound sync, cancellation and actual removal of trimmed samples before enabling export. No video dependencies, speed changes, GIFs, recording, Studio or multi-clip timeline in this preview.
