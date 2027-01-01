# Tiny Clips

[![Build](https://github.com/jamesmontemagno/tiny-clips/actions/workflows/build.yml/badge.svg)](https://github.com/jamesmontemagno/tiny-clips/actions/workflows/build.yml)
[![Release](https://github.com/jamesmontemagno/tiny-clips/actions/workflows/release.yml/badge.svg)](https://github.com/jamesmontemagno/tiny-clips/actions/workflows/release.yml)
[![GitHub release](https://img.shields.io/github/v/release/jamesmontemagno/tiny-clips?style=flat-square)](https://github.com/jamesmontemagno/tiny-clips/releases/latest)
![macOS](https://img.shields.io/badge/macOS-15.0+-blue?style=flat-square&logo=apple)
![Windows](https://img.shields.io/badge/Windows-11-0078D6?style=flat-square&logo=windows11)
[![License: MIT](https://img.shields.io/github/license/jamesmontemagno/tiny-clips?style=flat-square)](LICENSE)

A lightweight menu-bar (macOS) and system-tray (Windows) app for capturing screenshots (PNG),
video (MP4), and animated GIFs of a selected screen region — on **macOS** and **Windows**.

The [mobile photo editor](mobile/README.md) is a separate, source-only preview for iPhone,
iPad and Android. It edits existing images without screen recording or Studio. It also has
an optional Shiny WebAssembly proof of concept. The features and downloads below are for desktop.

![tiny-clips-promo (1)](https://github.com/user-attachments/assets/0afc2c8a-a83b-4703-9873-b4fb0c315c06)


## Features

- **Screenshot** — Select a region, screen, or window and capture a PNG screenshot. In Screenshot settings, choose when the floating preview appears: **When no editor opens** (default), **Always**, or **Never**.
- **Precision Tools** — **Pick Color** copies HEX and shows nearby shades with copy actions for HEX, RGB and HSL. Measure a region or read QR codes and barcodes locally. Results are interactive only, not saved as clips or exposed to agents.
- **Floating screenshot preview** — Drag the thumbnail into another app, or copy, annotate, pin, or close it. Reveal a saved screenshot in Finder or use **Save As** to export an unsaved copy without adding it to Library or Recent. For keyboard access, choose a thumbnail under **Focus Screenshot Preview** in the menu bar. Set the timeout or turn the preview off under **Settings → Screenshot**.
- **Screenshot editor** — Choose **Save** for Save and Save As. Use **More** to open the folder, pin the edited image, replace the image or delete the original screenshot.
- **Video Recording** — Record to MP4 with hardware-accelerated H.264 encoding
- **GIF Recording** — Record a screen region as an animated GIF
- **GIF editor** — Trim by frame, change output speed, or crop the whole loop. **Preview Loop Join** plays the end into the start without changing the trim, and **Final Frame Hold** keeps the last image visible longer. Saving edits creates a new copy and keeps the original. Set a **File Size Limit** in KB or MB to fit a copy strictly below it. Compare **Edited** and **Fitted** at **1:1** without changing the file you save. **File size** shows the fitted result; hover for the exact byte count. Fitting is off by default and available in the native editors only. [Timing, fitting and save behavior](docs/macos-gif-timing.md)
- **Capture Picker** — Choose **Region**, **Screen**, or **Window** before any capture. **Window** (W) captures only the selected window. Its menu also offers **Window area** for a fixed screen crop that includes visible overlays. When asked which display to capture, use the screen previews to recognize the one you want. The previews aren't saved.
- **Editor & Trimmers** — Post-capture screenshot editor plus video and GIF trimmers. In the editor, choose **Magnify** and click a detail to highlight it with a circular lens. Drag to move it, pull its rim handle to resize, and adjust **Zoom**, **Size**, or **Glass optics** in the inspector. Unlike view zoom, the lens stays in the saved or copied image. The video trimmer shows a compact waveform, sets In and Out with **I** and **O**, and states what the save produces before you press it. Saved recordings get a new copy with the original kept; failed saves stay open with **Retry**.
- **[Screenshot Styles](#screenshot-styles)** — Preview and save canvas and markup settings, then switch styles without repainting existing marks.
- **[Studio Styles](#studio-styles)** — Save a video's background, frame, screen, camera, click and caption looks, and the colors new annotations get, then apply them to any project.
- **Menu Bar / Tray App** — Lives in the macOS menu bar or Windows system tray with no Dock/taskbar icon
- **Region Selection** — Drag to select any portion of a screen; press **M** to toggle a pixel-grid magnifier, or **S** to snap to the pane, web content, or window under the pointer (scroll or **↑**/**↓** for a larger or smaller area). On macOS, areas are found from the window's visible edges, with no extra permission. Snapping resets after each selection.
  Turn off **Show region capture instructions** in Settings → Capture Behavior to hide hints, coordinates, and dimensions while keeping the crosshair, selection border, and magnifier. Instructions are on by default.
- **Global Hotkeys** — Quick capture from anywhere
- **Microphone Input Check** — On macOS and Windows, video, Studio, and camera-only setup
  show live input levels when the microphone is enabled. Speak before recording to check
  the selected input. Quiet input and permission/device problems have separate messages;
  hover for the full status. Preview audio is not saved or played back, and monitoring stops
  before recording or when setup closes. This preflight feedback is UI-only, not an Agent API.
- **Configurable** — Save location, clipboard, reveal-in-Finder/Explorer, GIF quality, trimmer toggles, and more
- **Illustrated Guide** — Open Guide from the menu bar or tray for offline feature overviews and practical steps in **Capture**, **Editor**, **Recording**, **Studio**, **Library**, **Agents**, and **Help** tabs. Theme-aware drawings explain the workflows; Help shows your current shortcuts. Each topic scrolls separately, with links to the full website documentation.

> macOS uses Sparkle for auto-updates. On Windows, installs made through the `.appinstaller` update automatically with MSIX App Installer, **winget** installs update with `winget upgrade`, and Microsoft Store installs update through the Store.

## Agent Plugin

Connect an AI agent to Tiny Clips on macOS or Windows with bundled MCP tools and workflow Skills. In VS Code, run **Chat: Install Plugin from Source** and enter:

```text
https://github.com/jamesmontemagno/tiny-clips.git
```

No manual clone is required for VS Code. In this repository, Copilot CLI reads the shared repository settings to register the Tiny Clips marketplace. Install the plugin explicitly; in other repositories, register the marketplace first:

```sh
copilot plugin marketplace add jamesmontemagno/tiny-clips
copilot plugin install tinyclips@tinyclips
```

Install the .NET 10 SDK, enable **Settings → Agent Control** in Tiny Clips, then pair once with `dnx TinyClips --yes -- pair` and approve in the app. See the [plugin installation guide](docs/agent-plugin.md) and [agent integration guide](docs/agent-integration.md) for setup, permissions, and examples.

## macOS

### Requirements

- macOS 15.0 (Sequoia) or later
- Xcode 16.0 or later (to build from source)

### Installation

**Homebrew**

```bash
brew tap jamesmontemagno/tiny-clips https://github.com/jamesmontemagno/tiny-clips
brew trust jamesmontemagno/tiny-clips 2>/dev/null || true
brew install --cask tiny-clips
```

The `brew trust` line is only needed on Homebrew versions that require trust for non-official taps; it safely no-ops elsewhere.

**Download**

Download the latest release from the [Releases](https://github.com/jamesmontemagno/tiny-clips/releases) page.

**Build from Source**

1. Clone the repository:
   ```bash
   git clone https://github.com/jamesmontemagno/tiny-clips.git
   cd tiny-clips
   ```
2. Open in Xcode:
   ```bash
   open mac/TinyClips.xcodeproj
   ```
3. Add the Sparkle package dependency (see [Sparkle Setup](#sparkle-setup))
4. Build and run (⌘R)

### Permissions

TinyClips requires **Screen Recording** permission. On first launch, macOS will prompt you to grant access. After granting, restart the app.

### Keyboard Shortcuts

| Action | Shortcut |
|--------|----------|
| Screenshot | ⌃⌥⌘5 |
| Record Video | Not set by default; configure in Settings → Keyboard Shortcuts |
| Record GIF | Not set by default; configure in Settings → Keyboard Shortcuts |
| Screenshot Region (no picker) | Not set by default; configure in Settings → Keyboard Shortcuts |
| Screenshot Window (no picker) | Not set by default; configure in Settings → Keyboard Shortcuts |
| Screenshot Screen (no picker) | Not set by default; configure in Settings → Keyboard Shortcuts |
| Copy Text from Region | Not set by default; configure in Settings → Keyboard Shortcuts |
| Picker: Region / Screen / Window | R / S / W |
| Region selection: Move 1 / 10 pixels | Arrows / Shift+Arrows |
| Region selection: Start / finish | Space / Space or click |
| Region selection: Confirm (when **Confirm region selection** is on) | Return |
| Region selection: Nudge corner while dragging / slow pointer | Arrows, Shift+Arrows / hold Command |
| Region selection: Move region / lock ratio / from center, while dragging | hold Space / Shift / C |
| Region selection: Ratio Shift locks to | 1–5 (1:1, 16:9, 9:16, 4:3, 3:2) |
| Region selection: Magnify | M |
| Picker: Cancel | Esc |
| Screenshot editor: Close | Esc / ⌘W |
| Stop Recording | Not set by default; optional, active only during recording |
| Settings | ⌘, |

Only Screenshot has a global binding by default. Existing saved bindings are preserved.
Settings groups editable global shortcuts into Screenshots, Recording, and Text recognition,
with separate fixed-shortcut references for the editors, Studio, Clips Library, and navigation.
Onboarding offers only Screenshot, Record Video, and Record GIF; all actions remain available
from the menu bar and capture controls without a keyboard binding.

## Windows

A native **WinUI 3 / Windows App SDK** port lives under [`/windows`](windows/README.md).

### Requirements

- Windows 11 **22H2 (build 22621)** or later
- [.NET 11 SDK](https://dotnet.microsoft.com/) selected by `global.json` and Windows SDK `10.0.26100` (to build from source)

### Installation

**winget** — Tiny Clips is published in the [winget community repository](https://github.com/microsoft/winget-pkgs), so you can install it from any Windows 11 terminal:

```powershell
winget install Refractored.TinyClips
```

Keep it up to date with:

```powershell
winget upgrade Refractored.TinyClips
```

A Microsoft Store listing (with optional Pro add-ons) is planned.

**Build from Source**

WinUI 3 requires an explicit platform (`x64` or `ARM64`; `AnyCPU` is not supported).

```powershell
dotnet restore windows/TinyClips.Windows.slnx
dotnet run --project windows/src/TinyClips.App/TinyClips.App.csproj -c Debug -p:Platform=x64
```

See the [Windows README](windows/README.md) for full build, layout, and CI details.

### Keyboard Shortcuts

| Action | Shortcut |
|--------|----------|
| Screenshot | Ctrl+Shift+5 |
| Screenshot Region (no picker) | Not set by default; configure in Settings → Keyboard Shortcuts |
| Screenshot Window (no picker) | Not set by default; configure in Settings → Keyboard Shortcuts |
| Screenshot Screen (no picker) | Not set by default; configure in Settings → Keyboard Shortcuts |
| Record Video | Not set by default; configure in Settings → Keyboard Shortcuts |
| Record GIF | Not set by default; configure in Settings → Keyboard Shortcuts |
| Recognize Text | Not set by default; configure in Settings → Keyboard Shortcuts |
| Picker: Region / Screen / Window | R / S / W |
| Region selection: Move / set corners / capture | Arrows / Shift+Arrows / Space / Enter |
| Region selection: Nudge corner while dragging / slow pointer | Arrows, Shift+Arrows / hold Ctrl |
| Region selection: Move region / lock ratio / from center, while dragging | hold Space / Shift / C |
| Region selection: Ratio Shift locks to | 1–5 (1:1, 16:9, 9:16, 4:3, 3:2) |
| Region selection: Magnify | M |
| Picker: Cancel | Esc |
| Stop Recording | Not set by default; optional, active only during recording |

Only Screenshot has a global binding by default. Edit or clear any global shortcut, including
Stop Recording, in **Settings → Keyboard Shortcuts**. Existing saved bindings are preserved.
The same categorized layout separates global shortcuts from fixed window-only references.
Onboarding offers only Screenshot, Record Video, and Record GIF.

## Capturing a menu or tooltip

On macOS or Windows, assign **Screenshot Region** in shortcut settings and turn off the
screenshot countdown. Hover over the item you want highlighted, press the shortcut, then
drag around the menu on the frozen screen. Only this shortcut freezes immediately before selection.
You can move to another eligible display before starting the crop. Use **M** to magnify,
arrows and **Space** to set corners, or **Esc** to cancel. If region confirmation is on,
press **Return** or **Enter** to finish.

The shortcut skips the picker and omits the pointer. **S** snaps to current window or pane
boundaries, which may have moved. The crop still uses the frozen pixels. If the highlight
doesn't match, drag to select instead. Only the selected area goes to your usual screenshot outputs.
If a shortcut changes a menu's contents, try a different modifier combination.

With a countdown, both the shortcut and picker normally let you select first, then count down
and capture. Turn on **Freeze before selecting** in the countdown dropdown or Screenshot
settings to count down first, freeze, then select a region, screen, or window area. This option
is off by default and does not apply to Window only, Scrolling, video, or GIF captures.

## Finding sensitive text in screenshots

On macOS and Windows, choose **Redact → Find sensitive text** to scan the applied crop on
your device. It suggests email addresses, formatted phone numbers, IPv4/IPv6 addresses,
likely payment card numbers, and common API keys or tokens. Use **Find name or phrase**
for specific text. Approve matches individually or choose **Approve all remaining**;
dismissed matches stay excluded. Choose **Apply redactions** on macOS or **Apply approved
redactions** on Windows to mask only approved matches in solid black in one undoable step. OCR and pattern matching can miss text, so
inspect the entire image before copying or saving. Suggestions are only available in the editor.

Both apps use the same matching rules, but the operating systems can recognize different text
or split it into different lines. macOS Vision can provide bounds for the matched text;
Windows OCR provides whole-word bounds, so a Windows mask can also cover adjacent characters
in the same word. Windows requires an installed OCR language.

## Replacing an image while editing

On macOS or Windows, finish any text or crop edit, then choose **Replace Image**. Pick a
local image or capture a region, screen, window only, or window area. A replacement capture
goes straight to the preview, not to your usual screenshot outputs.

**Scale to fit and center** moves and scales your marks and applied crop together without
stretching them. **Keep pixel sizes and positions** measures from the top left instead.
Check the preview for a clipped crop or marks outside the frame. Use **Bring into frame**
for individual marks, even after applying. **Cancel** leaves the edit alone; **Apply** is
one undoable change. Only marks in the open edit stay editable, not pixels already flattened
into either input.

Review the **whole** replacement before copying or saving, even if there are no masks.
Sensitive fields can move. Adjust or add masks, optionally run **Find sensitive text** again,
then choose **Review privacy** and confirm after inspecting the flattened preview.
Changing the image, inserted images, masks, crop, or magnifiers requires another review, including Undo
and Redo; moving an ordinary callout does not. Only a person in the editor can confirm.
**Save** first asks for a new flattened file and then updates that copy. **Save As** creates
another copy. Neither input is overwritten.

## Add an image to a screenshot

Open **Image** beside Emoji and choose **Choose Image…** (PNG, JPEG or WebP),
**From Clipboard**, or **Take Screenshot…**. A new region, window or screen capture goes
straight into the draft without saving a separate screenshot or changing the clipboard.
Repeat to add more images. Each starts selected in the center of the current crop.

Drag the image to move it or a corner to resize it freely. Hold **Shift** while resizing
to restore the original proportions, even after stretching. Drag the rotation handle
with **Shift** to snap to 15° increments. In the inspector, adjust **Image opacity** or
round the corners. Turn on **Drop shadow** to adjust blur, shadow opacity and offsets.
Image opacity fades the image and shadow together.

On macOS, focus the image on the canvas. **Return** selects the next image and
**Shift+Return** selects the previous one. Use the arrow keys to move or **Option**
with the arrows to resize. Hold **Shift** for 10-pixel steps. VoiceOver offers the
same selection, movement and sizing actions.

## Duplicate an annotation

Select a mark in the screenshot editor, then choose **Duplicate Annotation** on macOS or
**Duplicate** beside **Delete** on Windows. You can also press **⌘D** on macOS or **Ctrl+D**
on Windows. The editor selects the copy and places it slightly away from the original when
there's room. A duplicate numbered badge takes the next number. Undo removes the copy in
one step. A screenshot can have only one spotlight, so Spotlight can't be duplicated.

## Screenshot Styles

Create, edit, rename and delete styles in **Settings → Styles → Screenshot**. From a screenshot,
choose **Styles → Manage styles…** to open the same settings. **New style** always starts with
built-in defaults, not the open screenshot. Use the editor’s tool controls and a live sample:
for example, give *Product docs* tapered orange arrows, thin navy rectangles and boxed text.
Each shape and each callout has independent settings. Canvas includes framing and alignment;
the other tools remember their own appearance, including lens and pointer sizes, the starting
emoji and how to redact new marks. Use **Solid** for secrets: blur and pixelation can leave text readable.

**Save style** updates the list, not open screenshots. **Cancel** discards the draft.

Each screenshot editor starts at **Default**. With no annotation selected, changes to tool
settings such as stroke width, fill and color are remembered for the next screenshot. Choosing
**Default** again reloads those tool settings without changing the canvas. Edits to existing
marks and canvas formatting are not saved to Default. Choose **Custom** to keep the current
values without remembering future changes.

Choosing a named style changes the canvas and future marks, not the current tool, selection,
crop or existing markup. Finish a pending crop or text edit before switching. **Modified**
means your working defaults or canvas differ from the saved style. Choose it again to reload.
Changes to named styles in the editor stay local; deleting the style keeps your current values.

For Image, styles remember only opacity, corners and shadow, never the image or its rotation.
**Restyle existing markup (N)** applies those settings and other tools’ current colors and stroke widths,
including local tweaks, only to the **N** marks that would change. It preserves text layout,
numbering and geometry, and skips redactions, lenses, pointers and emoji. Restyling and a canvas
change each take one Undo.

Named styles and Default tool settings are stored locally, never screenshot content, background
images or paths. Default tool settings are only changed in the interactive editor, not by Agent Control.
An image background stays in its own editor: **Keep backdrop** leaves the current background
alone, and applying any style over an image keeps that image. Padding (including zero), corners
and shadow still apply. Screenshot styles don't affect capture settings or Studio projects; to carry one
into a video, see Studio Styles.

## Studio Styles

**Settings → Styles → Studio** keeps a separate list for videos, because a video needs different
things from a screenshot: a backdrop and frame, a rounded screen card, camera styling, click rings,
the pointer Studio draws, and caption looks, and the colors and fades the Annotate tools give a **new** arrow, shape, callout or text.
A style never holds your recording, crops, captions text or an image background.

In the Studio editor, open **Styles** in the toolbar, after Undo and Redo. It names the style the project's look
matches, and says when you've changed the look since. Choose a style to apply it in one Undo. It leaves
existing annotations and an image background alone, and copies the values into the project, so it looks the
same on another computer and after you rename or delete the style. **Choose what to apply** picks sections
(background, frame, screen, camera, annotation colors, clicks, pointer and captions) and shows which will change.
**Save current look as style** captures the open project's look. **Manage styles** opens Settings → Styles,
where you can also make a style the default for new recordings.

**New from screenshot style** is a one-time copy that brings over as much as it can: the backdrop,
frame shape, and arrow, shape, callout and text colors exactly; padding, corners and shadow scaled
from pixels. Stroke widths, outlines, fonts, badges, pens and redactions don't carry over, and the
screenshot style isn't changed or linked afterward. Agents can list, create, apply and delete styles
for both editors; see the [agent guide](docs/agent-integration.md#styles).

## Nightly Builds

Look for the green Tiny Clips icon on macOS and Windows to distinguish Nightly from the release app.

Tiny Clips - Nightly is a separate app built from `main` that updates itself, for trying changes before they ship. It installs next to Tiny Clips and keeps its own settings, permissions, Agent Control pairing, and captures (`TinyClips Nightly` folders, or `TinyClips Nightly` under Pictures and Videos on Windows). Expect rough edges; use the release app for work you can't redo.

A nightly is published only when something that ships in that app or package changed since its last nightly. Runs at 08:00 UTC skip a platform whose app, build, and packaging files are untouched, and documentation or changelog changes alone never produce one. Every macOS and Windows build also has its own release with the commits since the previous one, and the newest 10 of each are kept. Agent CLI nightlies stay on NuGet.org.

| | Install | Updates |
|---|---|---|
| macOS | [TinyClips-Nightly.zip](https://github.com/jamesmontemagno/tiny-clips/releases/download/mac-nightly/TinyClips-Nightly.zip), then move **Tiny Clips - Nightly** to Applications. macOS asks again for Screen Recording, camera, microphone, and accessibility access because it's a different app. | Sparkle, from the `mac-nightly` release feed. |
| Windows | Download the [x64](https://github.com/jamesmontemagno/tiny-clips/releases/download/windows-nightly/TinyClips-Nightly-x64.appinstaller) or [ARM64](https://github.com/jamesmontemagno/tiny-clips/releases/download/windows-nightly/TinyClips-Nightly-arm64.appinstaller) App Installer file, then double-click it to install. | App Installer checks in the background and when the app starts. winget and the Microsoft Store carry release builds only. |
| Agent CLI | `dotnet tool install -g TinyClips --prerelease` | `dotnet tool update -g TinyClips --prerelease`, or run one with `dnx TinyClips@<version>`. Versions look like `X.Y.Z-nightly.yyyyMMddHHmm`. |

Nightlies are Developer ID signed and notarized on macOS and signed with Azure Artifact Signing on Windows, like the release builds. **Settings → About** shows the commit a nightly was built from, and bug reports from it name the commit. To point the Agent CLI at a nightly, see [Use a nightly app with the CLI](docs/agent-integration.md#use-a-nightly-app-with-the-cli).

Desktop nightly builds upload debug symbols to Sentry before publishing: dSYMs from the macOS archive and portable PDBs for the Windows x64 and ARM64 packages.

## Usage

1. Click the Tiny Clips icon in the menu bar (macOS) or system tray (Windows)
2. Choose **Screenshot**, **Record Video**, or **Record GIF**
3. Choose **Region**, **Screen**, or **Window** in the capture picker (with an optional countdown)
4. For region recordings, confirm audio/mic options in the floating **Record** panel
5. Click the floating **Stop** button when done (or use a stop shortcut you have configured)

To edit an existing MP4 or MOV in Studio, right-click it in Finder or File Explorer and choose **Open With → Tiny Clips**. On Windows, choose **Just once** if prompted. Tiny Clips opens the video in Studio without changing your default player.

In the video trimmer, press **I** and **O** or drag the handles below the picture to set In and Out. **Play** (Space) resumes within the selection or starts at In. On macOS, **Selection → Play from In** always restarts it. **Remove audio** mutes the preview and the edited MP4. **No audio** means the recording has no sound track; a missing waveform alone doesn’t mean it’s silent.

Above the picture, **Frame → Annotate This Frame** opens the frame at the playhead in the screenshot editor at its original resolution, even outside the selection. Copy or save there to keep the image. **Selection → Make GIF from Selection** opens the GIF editor from In up to, but not including, Out. Select up to 30 seconds (900 frames). The GIF starts silent at 1x, using your GIF frame rate (up to 30 fps) and maximum width without enlarging the video.

Both commands are available in the native trimmer only, including the **Trim** menu on macOS. Press **Esc** to cancel preparation. Close the editor to return to the same paused video, marks, speed and audio settings. Neither command saves or discards the recording.

The footer shows the movie save result. On Windows, **Preview speed** leaves the MP4 at 1x. On macOS, **Output speed** changes the movie’s length and retimes its sound; at other speeds only the preview is muted. **Save a Copy** keeps the original. For an unsaved Mac recording, turn on **Also keep full recording** to save both the edit and the full take.

Beside the movie result, **Continue in Studio** saves an editable draft, not an MP4. Studio opens paused on the same frame, or the nearest frame inside the selection. Drag the trim handles to bring footage back, or turn off **Mute** in **Audio** to restore sound. Moments you marked while recording come along to the flag menu; one outside the selection shows when you extend the trim. The video is one layer: a camera already in the picture can't be moved separately.

If a project already uses the video, open it unchanged and keep the trimmer open, or start a **new draft** with its own copy of the full video. On macOS, keeping an unsaved take in Studio also copies the entire recording, including trimmed-out footage and audio, into the draft. It doesn't save a separate movie.

Windows preview speed stays in the trimmer. On macOS, if you changed output speed, you can keep sound at 1x or use the selected speed with silent original audio. Go back and save in the trimmer instead for sound at the selected speed.

Use the recording settings menu to select a microphone for video or Studio, or to show keyboard shortcuts for one Studio take. During a Studio recording, choose **Mark Moment** (`M` with the controls focused). Use the flag menu to jump back to a moment. These bookmarks stay in the v4 project, not in exported media.

One recording starts with its name beside **Clip** and **Add Clip**, above the trim bar, waveform and any populated lanes. **Clip → Split Clip at Playhead** divides the recording into two clips; **Split Scene** changes the camera layout without splitting the clip. Use **Add Clip** or drop a video before or after the clip name. **Show Track** reveals the full clip strip and project playhead; Studio shows them automatically with multiple clips, a plan or narration.

In **Annotate**, select an arrow and drag its middle handle or use **Curve**. Zero straightens it. **Rotation** turns a mark in degrees. Arrows, lines, shapes, text and callouts offer solid, gradient and outlined styles. Choosing a custom ink color replaces the preset effect.

In **Pointer**, tune click highlights and, for a separately recorded cursor, adjust its size, smoothing, idle visibility and bounce on click. Use **Export → Demo Kit** to save a set of deliverables, **Export → Export Audio** to save just the sound, with narration and every edit, as M4A or WAV (and MP3 on Windows), or **Export → Make GIF…** to open a highlight of up to 30 seconds in the GIF editor (**Export Highlight Video…** saves one of any length). **Frame** beside the frame steps annotates, copies or saves the finished frame at the playhead; the GIF editor's **Frame** menu can annotate its displayed frame too. **Open Studio Folder** in the capture folder menu opens the project save location, not the internal draft store.

**Highlights** name the parts of the finished video worth sharing. They appear as lettered bands on the Highlights lane above the trim bar. Drag across the lane, press **Shift-I** and **Shift-O** at the playhead, or use **+** to add one at the playhead, from the trim range, a chapter or a moment; a new one covers the scene at the playhead, up to 30 seconds. Bands and their ends snap to the playhead, trim edges, cuts, scene changes, moments, chapters and other highlights (hold Option to drag freely). The highlight bar under the transport renames the selected one, sets exact In and Out times, plays it once or on a loop (**L**), and makes a GIF or video of it. **Make GIF…** with nothing selected adds a highlight for the scene at the playhead first. A plan step's highlights carry its number and show **Needs review** with **Fix** when a retake moves their bounds. The first highlight upgrades the project to [format v4](docs/studio-project-format.md#20-project-highlights-v4) after asking. Agents use `studio.highlight.*`.

In a narrow planned window, choose **Plan** or an inspector panel on the right to switch between them. **Both Panes** keeps both open. Widen the window to restore the panes you left open. **Plan → Chapters** reviews and copies timestamps; it does not embed chapters. Collapse the timeline to keep just playback, frame steps and time. These layout choices are local to the editor, not project edits or Agent Control commands.

To narrate an edit, position the playhead and choose **Audio → Add Narration** in the inspector on the right. The picture stays paused for a 3-second countdown (Esc to cancel), then plays silently while you record from that exact position. Importing a spoken recording places it at the playhead without a countdown. Move and trim overlapping narrations on the project timeline. In **Audio**, mute each independently or add silences to the selected clip’s **Original audio**. Narration stays in place when the video is edited; silences follow the footage. These new edits require [Studio project format v3](docs/studio-project-format.md#18-narration-and-original-audio-silences-v3).

To score an edit, choose **Audio → Add Music** and pick a WAV, M4A, AAC or MP3 file. The first song starts at the beginning of the video, and each next one starts where the last one ends, so a 10-minute video can take two 5-minute songs back to back. Music starts at 25% volume and appears on its own **Music** rows. Move, trim, mute or remove each track separately; in **Audio**, set its volume, add a fade in and fade out, or **Replace music** with another file that keeps the same start, volume and fades. Fades end where the song or the video ends, and overlapping faded tracks crossfade. Music plays in preview, exports and **Finished video** captions, but not in a standalone step export. Agents can't add or edit music. Earlier versions of Tiny Clips play music as narration without fades.

The timeline shows up to three narration and clip-edit lanes together. Hover over a lane’s icon on the left for its name. Scroll up or down to reach the other lanes; the clip strip, playhead and trim bar stay put. Drag a silence or annotation to see its timing, then release to apply it. Silence edits snap to 0.1 seconds.

For precise timing, use **Timeline zoom** beside the clip strip, or **Command–minus/plus** (**Ctrl** on Windows). Zoom in to as little as two seconds of detail. Pinch or hold Command (Windows: Ctrl) and scroll over a track to zoom at the pointer. **Fit timeline** (Command–0 or Ctrl+0) restores the full view.

When zoomed in, roll the wheel over the bottom trim bar to move left or right without seeking. Over the lanes, scroll vertically to switch rows or Shift-scroll to pan. Horizontal scrolling and the arrows by **Timeline zoom** also pan. Drag the playhead to scrub; hold it at either edge to keep moving through the recording. Playback follows the playhead until you pan away; play or seek to resume following. Narration uses project time; other lanes and trim use the selected clip’s original time. The clip strip and project scrubber stay at overview scale. Unlike the **Zoom** button, timeline zoom changes only your view, not the video, saved project or export.

In **Captions → Generate Captions**, **Selected recording** still listens to the original, even to words you muted. Choose **Finished video** to caption what viewers will hear across the whole edit, including narration. For example, if you silence “Click Delete” and narrate “Click Save,” only the replacement goes to speech recognition. Audio stays on your computer. Choose a language on a supported Mac (Apple Speech, macOS 26 or later) or a Whisper model on Windows. **Subtitles → Import for Finished Video** opens an SRT or WebVTT file timed to the whole edit, even without speech recognition.

Compare the draft with your existing text, replay a passage and correct it. **Keep current** discards the draft. **Apply** selects a separate finished track. At the top of **Captions**, check which track is active and turn on **Show in video** to include it in the preview and permanently in the exported movie. It starts off. Use **Subtitles** to export a separate SRT or WebVTT file either way. Clip captions stay hidden until you switch back. If the audio changes, check the timing and **Mark reviewed**, regenerate, or **Export without captions** for just that movie. Portable projects still contain original recordings and captions.

New Studio recordings start in [project format v4](docs/studio-project-format.md#19-finished-captions-v4) without a finished track, so the first **Apply** needs no upgrade. Apps that support only v3 or earlier cannot open these recordings. On older projects, Studio asks before upgrading and, if needed, copying a referenced video into the project. Undo restores the previous version and captions.

On macOS, opening the same unchanged video from Finder or Clips Library returns to the same draft. The Mac App Store build keeps its own copy so it can reopen the draft after access to the original ends.

## Settings

| Option | Description |
|--------|-------------|
| Save Directory | Where captures are saved (default: Pictures/TinyClips) |
| Screenshot outputs | Save to disk, copy to clipboard, and open the editor independently; at least one must remain on. Saving defaults to on. |
| Pin to screen | Float one or more screenshots from the editor, Recent captures, or Clips Library. Right-click or press Space for pin actions; press Esc to close. Use **Pinned screenshots** in the menu bar or tray to re-enable interaction after turning on click-through. Pins are excluded from Tiny Clips captures, disappear on quit, and are UI-only (not available through Agent Control). Pinning doesn't save the screenshot or change your output settings. |
| Copy to Clipboard | Auto-copy captures to clipboard |
| Show notification after save | Choose **Copy** for a full screenshot or recording file, **Save As** for a separate copy, or **Share** for the system share picker. On macOS, expand the notification’s options to see these actions. |
| Reveal in Finder / Explorer | Reveal the saved file after capture |
| GIF Frame Rate | 5–30 fps (default: 10) |
| GIF Max Width | 320–1920 px (default: 640) |
| Video Frame Rate | 24, 30, or 60 fps |
| Open Trimmer | Show trim editor after recording |

When screenshot saving is off, an interactive screenshot can still be copied or opened in the
editor without being added to the saved captures. Use **Save** or **Save As** in the editor to
keep it as a file. Video and GIF saving are unchanged.

On macOS, unsaved screenshots use an app-private `TinyClips-Screenshots` temporary
directory, not the capture folder. Closing the editor or releasing its temporary
lease deletes the source. **Keep for Recovery** retains it for the current app
session; after restarting, it is eligible for the startup cleanup of files older
than 24 hours. Settings → Files & Saving also offers a temporary-file purge, preserving
open editors and current-session recovery files. Legacy video/GIF processing
cleanup still avoids capture folders; saved user files are not cleanup targets.

## Sparkle Setup (macOS)

Sparkle must be added manually via Xcode:

1. Open `mac/TinyClips.xcodeproj` in Xcode
2. Go to **File → Add Package Dependencies...**
3. Enter URL: `https://github.com/sparkle-project/Sparkle`
4. Select version rule: **Up to Next Major Version** from `2.8.1`
5. Add the `Sparkle` framework to the `TinyClips` target

See [docs/sparkle-setup.md](docs/sparkle-setup.md) for full setup including key generation.

## App Store / Store Variants

- **macOS:** to ship both a direct (Sparkle, non-sandbox) build and a Mac App Store (sandboxed, no Sparkle) build from one codebase, see [docs/app-store-variant-setup.md](docs/app-store-variant-setup.md).
- **Windows:** the WinUI 3 app targets a free **winget**/direct build now and a Microsoft Store listing later; see [`/plans/windows-winui3-port-plan.md`](plans/windows-winui3-port-plan.md).

## Architecture

**macOS**

```
ScreenCaptureKit (SCStream / SCScreenshotManager)
       │
       ├── ScreenshotCapture → CGImageDestination → PNG
       ├── VideoRecorder → AVAssetWriter → MP4
       └── GifWriter → CGImageDestination → GIF
```

**Windows**

```
Windows.Graphics.Capture (Direct3D11CaptureFramePool)
       │
       ├── ScreenshotService → BitmapEncoder → PNG/JPEG
       ├── VideoRecordingService → Media Foundation → H.264 MP4
       └── GifRecordingService → BitmapEncoder → GIF
```

See [CONTRIBUTING.md](CONTRIBUTING.md) and the [Windows README](windows/README.md) for component-level detail.

## License

MIT License. See [LICENSE](LICENSE) for details.

## Contributing

Contributions are welcome! Please feel free to submit a [Pull Request](https://github.com/jamesmontemagno/tiny-clips/pulls).

Found a bug or have a feature request? [Open an issue](https://github.com/jamesmontemagno/tiny-clips/issues/new).

## Project Canvas

The [TinyClips Team Load canvas](.github/extensions/tinyclips-team-load/README.md) shows what each teammate and the Copilot coding agent is working on across the app, website, and marketing repositories, so new work goes to whoever has room. Every person has a load meter and a profile with their momentum and assigned work. A Momentum chart tracks daily commits, PRs, and issues over 7 (default), 30, or 90 days and is cached for an hour. Unowned issues can be assigned to a person or Copilot, and an issue that already has an owner can have assignees added or removed. Open `tinyclips-team-load` in a Copilot host with project canvas support. The people and repositories you track are chosen in the canvas and saved in your Copilot home, not the repository.

## Release Tagging Helpers

Create one or both release tags by selecting platforms (`--mac`, `--windows`):

```powershell
pwsh -File scripts/create-release-tags.ps1 v1.0.8 -Mac -Windows -Push
# creates: v1.0.8-mac and v1.0.8-windows
```

```bash
scripts/create-release-tags.sh v1.0.8 --mac --windows --push
# creates: v1.0.8-mac and v1.0.8-windows
```

Copilot extension tool is also available in this repo:

```text
release_tagging_create_tags version=v1.0.8 mac=true windows=true push=true
```
