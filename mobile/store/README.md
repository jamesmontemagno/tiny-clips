# Tiny Clips mobile store kit

English (US) artwork and listing copy for the still-image editor. These are **store uploads**, not resources shipped inside the app. Upload each screenshot set in filename order.

![Tiny Clips: Mark up and redact. A curved arrow points to a magnified gate number on a cruise ticket.](google/feature.png)

## App Store Connect

| Slot | Pixels | Files |
| --- | ---: | --- |
| iPhone, Dynamic Island (medium) | 1206 × 2622 | [4 screenshots](apple/iphone/) |
| iPhone, Dynamic Island (large) | 1320 × 2868 | [4 screenshots](apple/iphone-large/) |
| iPhone Duo, outer portrait | 1398 × 2034 | [4 screenshots](apple/iphone-duo-outer/) |
| iPhone Duo, inner landscape | 2853 × 2007 | [4 screenshots](apple/iphone-duo-inner/) |
| iPad, 13-inch landscape | 2752 × 2064 | [4 screenshots](apple/ipad/) |

App Store Connect gets the opaque 1024 × 1024 [app icon](../src/TinyClips.Mobile/Resources/appicon.png) from the build. Use the matching inner and outer sets for iPhone Duo. [Apple requires Duo screenshots](https://developer.apple.com/help/app-store-connect/reference/app-information/screenshot-specifications/) starting April 2027 for apps built with the iOS 27.1 SDK or newer.

## Google Play

| Slot | Pixels | Files |
| --- | ---: | --- |
| Store icon | 512 × 512 | [32-bit PNG](google/icon.png) |
| Feature graphic | 1024 × 500 | [24-bit PNG](google/feature.png) |
| Phone | 1080 × 1920 | [4 screenshots](google/phone/) |
| 7-inch tablet | 1920 × 1080 | [4 screenshots](google/tablet-7/) |
| 10-inch tablet | 2560 × 1440 | [4 screenshots](google/tablet-10/) |

Use the **uncaptioned** Android tablet images, not the promotional composites, for [Play's large-screen slots](https://support.google.com/googleplay/android-developer/answer/9866151?hl=en).

### Alt text

| Asset | Description |
| --- | --- |
| Icon | Four white focus brackets around a white dot on a blue square. |
| Feature graphic | Tiny Clips: Mark up and redact. A curved arrow points to a magnified gate number on a cruise ticket. |
| 01 Mark up screenshots | A curved red arrow points to a magnifying lens over gate B2 on a sunset cruise ticket. |
| 02 Mask private details | In the dark editor, solid black masks cover a guest's email and entry code on a check-in pass. |
| 03 Number each step | A coastal map has a drawn route, three numbered stops and a Start here callout. Stop 2 is selected. |
| 04 Frame your photos (phone) | An italic Riviera title sits above a lighthouse in a photo with rounded corners and a pearlescent background. |
| 04 Frame your photos (iPad and 7-inch tablet) | A lighthouse photo framed in Prism Bloom sits beside 11 background thumbnails and a plus button to add your own. |
| 04 Frame your photos (10-inch tablet) | A blue-to-teal gradient frames a lighthouse. Both colors, the angle and 12 presets are beside the photo. |

## Listing copy

**App name (both):** Tiny Clips: Screenshot Editor

**Apple subtitle:** Mark up photos & hide details

**Apple keywords:** redact,magnify,arrow,callout,annotate,draw,number,crop,spotlight,privacy,blur,background

**Play short description:** Draw arrows, magnify details and redact text in photos and screenshots offline

### Full description (both)

Show someone where to tap, explain a route or hide a code before you send a screenshot. Tiny Clips edits photos and screenshots on your device, without an account.

Point to a detail with a curved arrow or a magnifying lens. Draw, add a callout or number the steps. Frame your photo with a color, a two-color gradient, a built-in background or your own picture. Adjust the crop, corners, padding and shadow. On a tablet, keep tools, colors and layers in view while you work.

Search for text in an image and review suggested redactions. Use solid masks for secrets. Text recognition can miss things, and blur or pixelation can leave details readable. Check the finished image before sharing.

Start without a draft in Quick Edit. Save a draft whenever you want to keep your layers and automatically save further edits. Drafts retain the original, including hidden details. Export a flattened PNG, JPEG or WebP without the original metadata. Your source image stays untouched.

## Privacy before distribution

Publish and check the [privacy policy](https://tinyclips.app/privacy.html) and [terms](https://tinyclips.app/terms.html) linked from mobile Settings. The [signed builds](../README.md#store-builds-and-beta-delivery) send managed crash reports by default. Editing works offline, but do **not** describe these builds as collecting no data. Verify the Sentry scrubbers, the immediate **Send crash reports** opt-out and the final package before answering either store's questions.

- **Apple App Privacy:** The reporting-enabled main app declares **Diagnostics → Crash Data** for **App Functionality**, not linked to the user or used for tracking. The Share Extension collects none. App Privacy answers cover the **whole app record**: keep the [macOS disclosures](../../docs/app-store-connect-metadata.md#privacy--app-privacy-nutrition-labels), including Performance Data and Other Diagnostic Data, when adding iOS.
- **Google Play Data safety:** Account for **App info and performance → Crash logs** sent to Sentry over HTTPS to diagnose crashes. Users can turn collection off. Check the current [service provider and sharing definitions](https://support.google.com/googleplay/android-developer/answer/10787469) against the shipping build and provider terms. Editing and text recognition are local; image sharing is user-initiated.

## Refreshing the kit

The artwork shows the running Release app, not a mock interface. The medium and large iPhone posters scale the same iPhone 17 capture proportionally. For iPhone Duo, capture the same edit on the outer display, then unfold the simulator to capture the inner display with its tool rail and inspector. The iPad Pro and both Android tablets use their own landscape layouts. The travel examples are fictional; the lighthouse is generated artwork. The headline typeface is [Bricolage Grotesque](https://fonts.google.com/specimen/Bricolage+Grotesque).

Capture without personal data or notifications. In order: point an arrow at a lens; select Redact in dark mode with two solid masks; select the second numbered marker on a route; show a framed image with a title on phones, the image gallery on iPad and the 7-inch tablet, or the gradient presets on the 10-inch tablet. Keep native controls visible. Save opaque RGB JPEGs without location metadata. From the repo root on macOS, run `python3 mobile/ci/check_artwork.py` and inspect the images at thumbnail and full size.
