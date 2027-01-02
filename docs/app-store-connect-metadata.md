# TinyClips — App Store Connect Submission Info

Use this file as the source of truth when filling App Store Connect for the Mac App Store build (`TinyClipsMAS`).

## App Identity

- **App Name:** TinyClips
- **Bundle ID:** `com.refractored.tinyclips`
- **Platform:** macOS
- **Primary Category:** Developer Tools
- **Secondary Category:** Productivity (optional)

## Versioning

- **Version:** `3.0.0`
- **Build Number:** increment each upload (`CURRENT_PROJECT_VERSION`)
- **What’s New:** Summarize the user-facing changes from the [macOS changelog](../CHANGELOG.md).

## Localized Metadata (en-US)

### Subtitle
Screenshots, video & GIFs

### Promotional Text
New in 3.0: Caption your finished videos, turn highlights into GIFs, and pin screenshots to your screen. Every feature is free.

### Description
Tiny Clips lives in your Mac menu bar. Capture a screenshot, record a walkthrough, or make a GIF, then edit and share it without switching apps.

Capture what you need

- Capture a region, window, or screen with configurable shortcuts, or stitch a scrolling screenshot of a long page.
- Record with microphone, system audio, or a camera overlay. Trim videos and GIFs, and fit GIFs to a file size limit.
- Drag a screenshot from its floating preview, pin it above other windows, or find it again in the Clips Library.

Annotate and redact

- Explain what's on screen with arrows, numbered steps, callouts, and magnifiers. Save reusable styles and adjust the crop without losing your edits.
- Find likely sensitive text on your Mac and review what to redact. Pick screen colors, measure areas, and read QR codes and barcodes.

Make polished videos in Studio

- Edit multiple clips, add zooms and image or video overlays, and clean up narration. Export a highlight as a short video or GIF, or use Demo Kit to save a video, GIF, still image, subtitles, and chapter timestamps together.
- Generate captions from the finished edit, including narration, with no audio upload. Automatic generation requires a supported Mac running macOS 26 or later. You can also import SRT or WebVTT, edit the captions, and include them in the video or export a separate subtitle file.

Automate with Agent Control

Connect a compatible AI assistant through MCP or use the Tiny Clips command-line tool in scripts. Take screenshots, record demos, edit Studio projects, and export clips. Agent Control is off by default: turn it on in Settings, pair locally, and choose which permissions to grant.

Every feature is free. Optional supporter purchases help fund independent development and add a Supporter badge in Settings. They don't unlock any features.

### Keywords (100 chars max, comma-separated)
screenshot,screen recorder,gif,annotate,video editor,ocr,redact,color picker,menu bar,capture

## URLs

- **Support URL:** `https://github.com/jamesmontemagno/tiny-clips/issues`
- **Marketing URL:** `https://github.com/jamesmontemagno/tiny-clips`
- **Privacy Policy URL:**
  - Required for App Store submission.
  - Add a hosted privacy policy page and paste the final URL here.

## App Review Information

- **Contact First Name:** `James`
- **Contact Last Name:** `Montemagno`
- **Contact Email:** `your-support-email@example.com`
- **Contact Phone:** `your-phone-number`
- **Review Notes (recommended):**

```text
Tiny Clips is a menu bar utility (LSUIElement) with no Dock icon. Use the menu bar icon to take a screenshot, record a video or GIF, or start a Studio recording.

Studio can generate captions on a supported Mac running macOS 26 or later, or import an SRT or WebVTT file. Caption generation processes audio on the Mac.

Permissions requested:
- Screen Recording: required to capture screen content.
- Microphone: used when the user enables microphone recording or records narration.
- Camera: used when the user enables camera recording.

Agent Control is off by default. To use it, enable it in Settings and approve a local pairing and its requested permissions.

No Tiny Clips account is required. Optional monthly, yearly, and one-time supporter purchases add a Supporter badge in Settings. All features are free without a purchase.
```

## Content Rights & Compliance

### Export Compliance
- **Uses encryption:** Yes (standard Apple platform crypto / HTTPS)
- If prompted, select the standard exemption for apps using only exempt encryption.

### Content Rights
- Confirm you own or are licensed for all app assets (icon, screenshots, text).

### Advertising Identifier
- **IDFA used:** No

## Age Rating (suggested answers)

- **Unrestricted Web Access:** No
- **Gambling/Contests:** No
- **Medical/Treatment:** No
- **Mature/Sexual Content:** No
- **Violence/Horror:** No

Expected result: low age rating suitable for general productivity/developer utility.

## Privacy / App Privacy (Nutrition Labels)

Tiny Clips sends diagnostic reports to Sentry by default. Users can turn them off in
**Settings → About → Privacy → Send diagnostic reports**. Reports include crash stack
traces, error types and codes, recording and Studio export failure stages, app and OS
versions, and sampled startup times. They do not include capture content, full file
paths, account or device identifiers, stored IP addresses, or IP-derived location.

For Sentry reporting, use the [Apple App Privacy definitions](https://developer.apple.com/app-store/app-privacy-details/):

- **Data Collection:** `Yes`
- **Diagnostics:** `Crash Data`, `Performance Data`, and `Other Diagnostic Data`
- **Purpose:** `App Functionality` (diagnose crashes and improve reliability and performance)
- **Linked to the user:** `No`
- **Used for tracking:** `No`

App Privacy answers cover all platforms on this app record. When adding iOS,
include the [mobile disclosures](../mobile/store/README.md#privacy-before-distribution)
without removing the macOS diagnostics above. Before submitting, verify the
[public policy](https://tinyclips.app/privacy.html) and store answers against the
shipping builds, including third-party collection.

## Entitlements & Capability Notes (MAS)

Current MAS entitlements include:
- App Sandbox
- Pictures read/write
- Movies read/write
- Audio input (microphone)
- User-selected file read/write
- App-scope bookmarks

These support capture output and user-selected save folders in sandbox mode.

## Screenshot & Media Checklist (Mac App Store)

Prepare these before submission:

- **macOS screenshots:** at least one, up to ten
- Show key flows:
  1. Menu bar capture menu
  2. Region selection overlay
  3. Screenshot result/editor
  4. Video recording flow (start/stop panel)
  5. GIF/trimmer flow
  6. Settings (General + capture options)

Optional but recommended:
- App preview video (if available)

## Pre-Submission QA Checklist

- [ ] Build and archive `TinyClipsMAS`
- [ ] Confirm sandboxed save works for defaults and custom folder bookmarks
- [ ] Confirm screenshot/video/GIF capture works on clean machine
- [ ] Confirm microphone toggle behavior and permission prompts
- [ ] Confirm no Sparkle UI/actions in MAS build
- [ ] Verify app name, subtitle, description, and keywords are final
- [ ] Upload final screenshots
- [ ] Add privacy policy URL
- [ ] Fill App Review contact details
- [ ] Submit for review
