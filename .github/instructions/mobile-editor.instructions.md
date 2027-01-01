---
description: "Use for the MAUI still-image editor, iOS Share Extension, Shiny Web preview, shared screenshot code and backgrounds, or mobile store CI."
applyTo: "mobile/**, shared/screenshot/**, shared/backgrounds/**, .github/workflows/mobile.yml"
---

# Tiny Clips mobile editor

Start with the [mobile guide](../../mobile/README.md). This is an offline photo and screenshot editor, not a screen recorder or Studio. Video is a proposal. Access to personal media, on-device OCR and privacy approval stays in the UI, not Agent Control.

## Put the change in the right project

- Reuse the [shared geometry, palettes and fixtures](../../shared/screenshot/README.md) and [background catalog](../../shared/backgrounds/catalog.json). Windows Core links `TinyClips.Editing/*.cs` against WinRT types; mobile uses the portable equivalents. Keep platform-specific conversions out of the linked sources. Use the documented fixture generator, not hand-edited expected coordinates.
- [TinyClips.Photo](../../mobile/src/TinyClips.Photo/) owns immutable scenes, history, draft storage and SkiaSharp rendering. Store marks in upright source pixels; transform crop, frame, zoom and display density at the canvas/render boundary. Enforce the [byte and pixel budgets](../../mobile/src/TinyClips.Photo/PhotoAsset.cs) before decoding, including overlays and backgrounds.
- [TinyClips.Mobile](../../mobile/src/TinyClips.Mobile/) owns MAUI controls and platform services. [Shiny Web](../../mobile/web/TinyClips.Browser.csproj) links `Views/*.cs`, strings and backgrounds. Isolate native APIs in platform partials or behind `IOS`, `ANDROID` or `!BROWSER`. Browser Skia/HarfBuzz versions must match the WASM linker, not necessarily the native versions.
- The [Share Extension](../../mobile/src/TinyClips.Share/) links the [inbox](../../mobile/src/TinyClips.Mobile/Inbox.cs), entitlements and resources, not the renderer or drafts. Queue a share once; refresh on activation without replacing the current edit. Keep Android URI grants scoped and the image provider private. No broad storage or network permissions.

## Privacy and persistence

- In [PhotoRenderer](../../mobile/src/TinyClips.Photo/PhotoRenderer.cs), crop and apply solid masks **before** filtering, scaling or lens sampling. Invalidate cached source pixels and lenses immediately, then paint solid masks over final markup too. Blur and pixelation are not secure removal. OCR receives the visible source with **all** redactions solid.
- Route commits and undo/redo through [PhotoSession](../../mobile/src/TinyClips.Photo/PhotoScene.cs). A replaced source needs fresh review after a privacy change or reopening. Follow [Export](../../mobile/src/TinyClips.Mobile/Views/EditorPage.Output.cs): check `ForOutput(revision)` before encoding and again before delivery. Export fresh pixels, never original metadata or editor chrome. Opening a share sheet is not proof of delivery.
- Drafts contain unredacted originals. Preserve [atomic saves](../../mobile/src/TinyClips.Photo/DraftLibrary.cs), [retry on failure](../../mobile/src/TinyClips.Mobile/EditorPage.Draft.cs), backup exclusion and app-switcher privacy. No draft or thumbnail in Quick Edit, no thumbnail for a replacement draft, no persisted OCR or approval. Browser edits stay in memory. Never log user content or credentials.

## Controls and gestures

- Reuse [Ui](../../mobile/src/TinyClips.Mobile/Views/Ui.cs) and [Panel](../../mobile/src/TinyClips.Mobile/Views/Panel.cs). Put controls **inside** [UIKit Liquid Glass](../../mobile/src/TinyClips.Mobile/Platforms/iOS/Glass.cs) on iOS/iPadOS 26+ for adaptive contrast; use system material on older OS versions. Prefer native sheets, pickers and sharing; keep Android Material 3. Skia draws the artwork, not the app controls.
- Adapt to window and artwork dimensions, not device names. Respect safe areas and keyboard resize; preserve tool, selection and zoom on rotation or unfolding. On phones use the floating dock. On larger screens put quick settings above Layers or alongside them below the artwork. With no selection, changing ink sets up the next mark without creating a draft or undo step.
- In [PhotoCanvas](../../mobile/src/TinyClips.Mobile/Views/PhotoCanvas.cs), preview pointer samples and coalesce redraws. Commit once on release, not per sample. In Adjust / More settings, **stage movement and styling together**: Apply is one undo step; Cancel or dismissal discards both. A queued color change must not cancel a drag of the same layer. Keep vertical drags on the preview, not the sheet.
- Selecting a layer reveals it without zooming in. Shapes start proportional without Shift; allow free resize when unlocked. Keep the four-way move handle, numeric controls and 48-unit touch targets. Give icon buttons accessible names and selected states, not color alone. Follow the [localization rules](localization.instructions.md) for all nine languages.

## Shiny Web interop

- Register JS imports before `runMain()` in [main.js](../../mobile/web/wwwroot/main.js). Decorate initial controls **after** it resolves: a MAUI `Loaded` callback can precede creation of the DOM handler. Keep the localized startup error and reload action in the [entry page](../../mobile/web/wwwroot/index.html), independent of WASM.
- Only a user-activated Paste button may read the clipboard. Shortcut/menu paste uses event files on Welcome, never during another edit or dialog. In [Media.Import](../../mobile/web/Program.cs) guard the read through decode, not the error dialog: its DOM can close before its MAUI task completes. Test an immediate retry. Requesting a browser download is not delivery; preserve the discard warning.

## Verify the affected paths

- **Engine:** `dotnet test mobile/tests/TinyClips.Photo.Tests -c Release` needs no MAUI workload. Compare images differing **only** behind a solid mask or outside the crop; exports, lenses, thumbnails and OCR input must agree. See [pixel tests](../../mobile/tests/TinyClips.Photo.Tests/PhotoSceneTests.cs) and [draft recovery tests](../../mobile/tests/TinyClips.Photo.Tests/DraftLibraryTests.cs). Validate affected desktop consumers of shared code/fixtures too.
- **Hosts:** Follow [global.json](../../global.json) and the [mobile workflow](../workflows/mobile.yml) for workload pins and Release commands. Set `MobileTarget` before restore to limit it to one native framework. For shared edits, test trimmed iOS (`-p:TrimMode=partial` on the simulator) and Android Release. For browser-linked code/assets, [publish and serve over HTTP](../../mobile/README.md#browser-experiment); verify a local download. The website repo owns `/web/` deployment.
- **UI:** Use synthetic media on a dedicated device or simulator. Exercise compact and tablet layouts, both orientations, light/dark, large text, keyboard focus and VoiceOver/TalkBack. Try a color change followed by an immediate vertical drag, Cancel and one-step Undo. Inspect exported pixels; report which checks actually ran.
- **Packaging:** Both native apps use `com.refractored.tinyclips`. Keep the `.share` extension, `group.com.refractored.tinyclips` inbox and Android `.images` authority in sync. Run [check_package.py](../../mobile/ci/check_package.py) on built packages. If iOS sharing changes, test Photos through the extension to the inbox. Only the simulator may skip provisioning; device builds need distinct profiles and matching versions, team, App Group and Complete Data Protection.
- **Delivery:** Follow the [store kit](../../mobile/store/README.md) and [beta setup](../../mobile/README.md#store-builds-and-beta-delivery). Keep PR checks credential-free. Signing requires manual dispatch on `main` and protected environment approval. TestFlight and Play internal testing are separate opt-ins. Never use real signing keys, upload or deploy to test a change.
