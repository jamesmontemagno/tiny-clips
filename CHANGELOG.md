# Changelog

All notable changes to this project will be documented in this file.

## Unreleased

### Added
- **[Keep a mobile Quick Edit](mobile/README.md#what-stays-on-the-device):** Choose **More → Save draft** or save when leaving the editor. Keep editing the same layers, with autosave from then on. Drafts keep the complete image, including cropped and redacted details. If the first save fails and leaves temporary files behind, Tiny Clips warns you and retries deletion when you return to the draft list. The iOS Photos share sheet still doesn’t save drafts.
- **Wider strokes:** Draw arrows, lines, pen strokes and shapes up to 256 px wide in the mobile and web editors. Tap the width to enter an exact value.
- **Android:** The launcher icon keeps all four corners visible, including on themed icons. The status and navigation bars follow the library, editor and sheets in light and dark mode, including on Android 10.
- **[Web editor drafts](mobile/README.md#browser-experiment):** Choose **Save draft** once to autosave edits to that image. Reopen, rename or delete it in **Drafts in this browser**. Drafts keep editable layers and the original pixels, even under redactions. Without a draft, edits stay in memory. Download a flattened copy to share. Nothing is uploaded.
- **Studio drag guide:** While you drag the start or end of an annotation, cut, zoom, speed change, scene, silence, highlight or narration clip, or a trim handle, a vertical line marks that edge through every timeline row and the trim bar. Line it up with the waveform or other blocks. Narration and music rows show the line at the same moment in the finished video. Moving a whole block shows the line at its start. (#932)

## v3.1.0.0-mac - 2027-01-01

### Added
- **[Mobile Settings](mobile/README.md#mobile-settings):** Tap the library gear or choose **More → Settings** without leaving your photo. Pick and reorder the annotations that fit on the toolbar, see the app version, and open the privacy policy and terms. Configured iPhone, iPad and Android releases send managed crash reports by default. Turn off **Send crash reports** at any time. Photos, edits and recognized text are never included.
- **[Edit a shared image](mobile/README.md#edit-a-shared-image):** On iPhone and iPad, draw, add arrows or cover sensitive areas right in the Photos share sheet. Save or copy a flattened PNG, or continue in Tiny Clips. For the full editor at the original resolution, use **Open in Tiny Clips** on iOS or **Share** on Android. These open without a draft and never replace an edit in progress.
- **[Web photo editor](https://tinyclips.app/web/):** Paste a screenshot with **Paste image**, ⌘V or Ctrl+V. The Tiny Clips capture mark shows loading progress and respects reduced motion. After the first download request, a dismissible link offers the Mac and Windows apps without leaving your edit.
- **[Mobile photo editor preview](mobile/README.md):** Mark up photos and screenshots, review on-device redaction suggestions, and export a new copy on iPhone, iPad or Android. Choose a private editable draft or Quick Edit without a draft. On tablets and in the Shiny browser preview, keep quick settings and layers beside the photo or below it in portrait. Draw and resize proportional shapes without Shift. Move a layer while fine-tuning it without jumping to a close-up; apply or cancel both changes together. Frame images with desktop solids and gradients, built-in artwork or your own picture. Includes [store artwork](mobile/store/README.md) and a manual build workflow for TestFlight and Google Play internal testing. Both mobile apps use `com.refractored.tinyclips`. If you tested the earlier `.mobile` build, export your edits before removing it: drafts do not migrate. Neither the mobile app nor the browser preview is part of the desktop download.
- **Diagnostic reporting:** In Settings → About → Privacy, turn off **Send diagnostic reports** to stop Sentry reporting. Reports include error types and codes, stack traces, the step of a recording or Studio export that failed, app and OS versions, and sampled time until Tiny Clips is ready to use, not error messages, file paths, captures, or account and device IDs. Sentry is configured not to store client IPs in events. Xcode Cloud, Sparkle release, and nightly archives upload dSYMs for symbolication before distribution.
- **Duplicate screenshot annotations:** Select a mark and choose **Duplicate Annotation** or press **⌘D**. The copy keeps the original appearance, gets the next number for numbered badges, and can be undone in one step. Spotlight remains limited to one per screenshot.
- **Spotlight** in the screenshot editor and Studio draws the eye to one area: drag a rectangle or ellipse (hold Shift for a square or circle) and everything outside it is dimmed. Choose the shape, tint color and opacity (black at 60% to start) in the inspector, and turn off **Include background** to dim only the screenshot or the screen and camera while a decorative background or border stays bright. Arrows, text and other markup stay bright above it, and lenses still magnify the undimmed picture. A screenshot has one spotlight; in Studio, spotlights on a clip can follow one another but not overlap in time. It is not a redaction. Agents can add one with `editor.annotate` and `studio.project.edit`.
- **Image annotations:** Add a file, clipboard image or fresh screenshot to the screenshot editor. Move, resize and rotate it, or hold Shift while dragging a corner to restore its original proportions. Select, move and resize images with the keyboard or VoiceOver. Screenshot Styles remember image opacity, rounded corners and drop shadow settings.
- **Language preview:** choose System or a preferred interface language in General settings, then quit and reopen Tiny Clips. The app keeps your regional formatting preferences and sizes the Settings sidebar to fit translated page names and the search hint. Spanish, French, German, Brazilian Portuguese, Italian, Japanese, Simplified Chinese and Korean are in progress; some screens still use English. Studio caption times keep the same format (for example, `1:05.3`) in every language.

### Changed
- Set the macOS app version to 3.1.0. A shared PowerShell script now keeps both macOS variants and the Windows release versions in sync.
- **New 3D app icon:** The extruded focus-bracket icon from the Tiny Clips 3 launch video replaces the flat icon, in the same blue as the Windows app. The menu bar icon and the 32 px and smaller sizes stay flat so they remain sharp. Insiders builds get a green 3D icon. Regenerate every macOS and Windows icon with `python shared/app_icons.py`.

### Added
- **Add Music in Studio:** In **Audio**, choose **Add Music** to play a song under the whole video. Each new song starts where the last one ends, so two 5-minute songs fill a 10-minute video. Every track sits on a **Music** row where you can move, trim, mute or remove it, and **Audio** sets its volume (25% to start), fade in and fade out, or replaces its file. Volume updates the mix as you drag, and each drag is one undo step. Overlapping faded tracks crossfade, and finished captions ask for review after a volume or fade change. Step exports leave music out, and agents don't see it. Earlier versions play music as narration without fades.
- **Rate Tiny Clips** opens the review page from the menu bar in the Mac App Store build. Once the page opens from either the menu or the automatic prompt, the menu item disappears and Tiny Clips won't ask again. macOS does not report whether a review was submitted.

### Changed
- Studio's Audio inspector groups **Narration** and **Music…** under **Add**, with **Select track** below once tracks exist. Audio file pickers open as sheets on the Studio window.
- The Studio Highlights lane starts hidden. Use the highlighter button in the top toolbar to show or hide it without changing your highlights.
- **Agent Control setup:** Settings now explains that you can ask your agent to pair and approve its request in Tiny Clips, and that manual MCP setups can add `"--toolsets", "essentials"` to give the agent fewer tools. The manual MCP step no longer says workflow Skills need the plugin, because the MCP server now offers them to agents that support MCP Skills. These notes describe the next Agent release.

### Fixed
- macOS region and window pickers respond to the first click, even when the selection overlay isn't the active window.
- Adjacent narration and music clips in Studio no longer jump to a separate row because of tiny timing rounding errors. Clips that actually overlap still use separate rows. (#915)
- The macOS screenshot editor opens taller so all annotation tools fit without scrolling at the default size. Starting another capture no longer raises an existing editor over the capture target.
- macOS diagnostics strip unrecognized error types even from nested errors, include Studio recording finalization failures, and time startup before early app initialization.
- Fixed a macOS crash when a gradient angle edit finished after an annotation's gradient was cleared in the screenshot editor or Studio.
- Clicking the screenshot canvas no longer briefly dims the **Image** annotation button on macOS.
- After changing a selected emoji in the macOS screenshot editor, the next sticker uses the emoji shown in the picker.
- Long Agent Control setup commands wrap within Settings and the Guide without changing the copied command.
- A magnifier over a blur or pixelate redaction now shows the blurred or pixelated pixels instead of a black block, in the screenshot editor and Studio. Overlapping effects respect solid covers, and Studio magnifiers protect rotated redaction edges.

## v3.0.0.0-mac - 2026-12-27

Try the new editors with the [Tiny Clips 3 Mac walkthrough](docs/tinyclips3-macos-testing.md).

### Added
- **Custom gradients:** In the screenshot editor and Studio, start with Lagoon, Berry, or Sunrise, choose both colors, swap them, and set an angle or follow the mark automatically. Shape outlines and fills can use different gradients. Arrows and lines support the same stroke controls. Save them in a style or bring them into Studio with **New from Screenshot Style**.
- **Studio annotations:** Bend an arrow with its middle handle or the Curve slider. Try three gradients and two outlined presets alongside the solid colors. New shapes start with equal sides, so hearts and stars aren't stretched and ellipses start as circles. Rotation now shows degrees instead of a percentage, caption imports and exports share a **Subtitles** menu, and the timeline button is now **Zoom**.
- **Voice cleanup in Studio** adds **Reduce noise** and **Level voice** to each clip's microphone and to narration, each with its own strength, to lower fan hum and even out a quiet voice. Cleanup learns room noise without treating silence or the start of a voice as the room. It runs on your Mac in preview and export, never changes your recordings or takes, and leaves computer audio alone unless you turn it on under **Also clean computer audio**. Finished captions ask for review after a change and stop asking when you turn it back. Agents can set it with `studio.timeline.audio`. (#855)
- **Image annotations in Studio** let you add a portable image to the Annotations lane, place and resize it on the canvas or screen, and adjust rotation, opacity, corners, shadow and timing. Adding one updates the project to the current Studio format, so earlier versions of the app can't open it.
- **Video annotations in Studio** play an MP4 or QuickTime clip on top of your recording, picture-in-picture. Place, resize and rotate it like an image, choose the second it starts from, and hold its last frame or loop it when it ends. It plays at its own speed through cuts and speed changes, appears in previews, exports, Highlights, steps and Demo Kit, and is copied into the project so it travels with it. Video annotations play without sound for now. Agents can add image and video annotations from a capture folder or the Clips Library with `studio.annotation.media.add`.
- **Floating screenshot preview** stacks up to three recent screenshots without taking focus. Drag a thumbnail into another app, copy, annotate, reveal a saved file, or export an unsaved screenshot with **Save As**. Pin a preview to keep it on screen, or choose one under **Focus Screenshot Preview** in the menu bar for keyboard access. In Screenshot settings, choose **When no editor opens** (default), **Always**, or **Never**, and set the timeout.
- **Pin to Screen** keeps screenshots from the editor, Recent Captures, or Clips Library floating above other windows. Right-click or press Space for zoom, size, opacity, copy, and editor actions. Use **Pinned Screenshots** in the menu bar to recover a click-through pin. Pins are excluded from Tiny Clips captures and clear when you quit.
- **Redact → Find sensitive text** now suggests likely payment cards and common API keys or tokens on-device, alongside email addresses, phone numbers and IP addresses. Approve suggestions individually or all remaining; nothing is redacted until you apply.
- **Precision Tools → Pick Color** copies HEX and shows nearby shades. Copy HEX, RGB and HSL separately or together. Measure the screen to see the size, aspect ratio and a to-scale diagram, then copy any value on its own: width, height, area, diagonal, position, region or edges, plus point sizes on scaled displays. Or browse QR and barcode results. Decoding is local and opening a link requires confirmation.
- **Pointer** in Studio keeps the cursor legible on larger displays. Drag the size slider from 25% to 1000%, and adjust smoothing and idle fading. **Bounce on click** has Pop, Press and Spring styles and a bounce size from 10% to 80%. Click highlights come in six styles: Ring, Ripple, Pulse, Target, Burst and Confetti, with their own color, size, opacity and duration. Recordings keep the pointer at your Accessibility pointer size, so 100% matches what you saw. Agents can edit these effects too. Older recordings with the pointer already in the picture keep that pointer.
- **Click highlights in Studio** returns to Studio recording setup as the pointer-rays button. It only decides whether the new Studio project starts with click highlights on; nothing is drawn into the recording, and Studio still captures every click so you can turn highlights on later. Tiny Clips remembers the choice for the next Studio recording and starts from your video click setting until you first change it. Agents can read and set it as `studioShowClickHighlights`.
- Studio annotations add a **Line** and a **Mouse pointer** (arrow, hand or I-beam, with outline, opacity and shadow). **Text** and **Callout** share one **Text** menu, and a selected text mark has a **Callout style** choice: None, Rectangle, Oval or Thought, as in the screenshot editor. Studio Styles also hold the colors for new lines and pointers and the shape new callouts start with. These are part of the v4 project format.
- Studio annotations can **Fade in** and **Fade out**. Turn either on in the Annotate inspector and set its length from 0.1 to 3 seconds; it starts at 0.5 seconds. Redactions never fade, so what they hide stays hidden. Studio Styles can give new annotations fades, and agents can set them too. Older versions of Tiny Clips show these annotations without fading.
- **Export → Export Audio…** in Studio saves just the sound of your video as M4A or lossless WAV, with narration, volume, cleanup, cuts and speed changes exactly as the video plays. Choose Small, Standard, High or Best for M4A and see the estimated size before you save. Audio files are not added to the Library, and agents can export them too.
- **Annotate This Frame** joins **Copy Frame** and **Save Frame as Image** in the GIF editor's **Frame** menu and the Trim menu. It opens the displayed frame in the screenshot editor and brings the GIF editor back when you close it.
- A **Frame** menu in Studio's transport row, also in the **Studio** menu in the menu bar, annotates, copies or saves the finished frame at the playhead, drawn as the export draws it with background, zooms, camera, annotations, pointer and captions. Saved frames go to your screenshot folder, and closing the screenshot editor brings Studio back. Agents can save a finished frame with `studio.export.frame`.
- **Highlights** in Studio name the parts of your finished video worth sharing. A **Highlights** lane above the trim bar shows each one as a lettered band. Drag across the lane, press **⇧I** and **⇧O** at the playhead, or choose **+** to add one at the playhead, from the trim range, from a chapter or around a marked moment; a new one covers the scene at the playhead, up to 30 seconds. Drag a band or its ends, which snap to nearby edits (hold Option to drag freely). The highlight bar under the transport renames it, sets exact In and Out times, plays it once or on a loop (**L**), and makes a GIF or a video of it. Cuts inside a highlight are left out and speed changes apply. The first highlight upgrades a project to the v4 format after asking, and a single recording becomes a one-clip timeline. Agents can list, set, delete and export highlights with `studio.highlight.*`.
- **Export → Make GIF…** in Studio opens the selected highlight, or a new one for the scene at the playhead, in the GIF editor, up to 30 seconds, silent at 1x, at your GIF frame rate and maximum width. **Export Highlight Video…** saves a highlight of any length as an MP4. Esc cancels while it prepares, and Studio comes back when you save or cancel the GIF.
- **Clear All Marks** in Studio's marked-moments menu removes every mark from the project in one Undo.
- **Search settings** from the field at the top of the Settings sidebar, or press ⌘F. Type a word such as "delete" or "microphone" to list matching settings with their tab and group, including the Clips Library's own settings. Choose a result to go to its tab, open its group if it is collapsed, and briefly highlight the setting. Common synonyms ("trash", "hotkey", "fps") and small typos still find a match, and the closest matches are shown when nothing matches every word. (#872)
- **Show keyboard shortcuts** in Studio recording setup adds editable shortcut labels for one take, including standalone function keys. It is off by default and needs macOS Input Monitoring. Regular typing is not captured; review or remove labels in Annotations before exporting.
- In the GIF editor, **Preview Loop Join** plays the end into the start without changing the trim. **Final Frame Hold** adds time to the last frame in the preview and saved copy. File Size Limit remeasures the edit without dropping the hold.
- **Mark Moment** or **M** in the recording panel bookmarks the current frame without pausing. Studio saves marks in v4 projects and lets you jump between them after reopening. Ordinary video marks stay in the trimmer, where **Previous Moment**, **Next Moment** and the arrow keys move just the playhead, and carry into the Studio draft when you choose **Continue in Studio**. Studio shows them on a single recording too, and marks outside the trimmer's selection come back when you widen the trim. Marks never appear in exports. (#836)
- **Demo Kit** in Studio makes a local set of release files: choose a finished MP4, reviewed subtitles, a size-limited step or Highlight GIF, a PNG from the final composition, and reviewed public chapters. Remember the output choices without saving private content or destinations, and retry failed items without replacing saved files. Regular MP4 export is unchanged. (#844)
- A recorded Studio step keeps its own named **Highlights**, tagged with the step's number on the Highlights lane and listed in the step's **Highlights** menu, where **New Highlight** adds one at the start of the step. **Export Step** offers the entire step or one of its highlights, without changing the main edit. Earlier steps can change without moving the highlighted action; a new take or a removed boundary asks for review, and **Fix** proposes new bounds. (#843)
- The screenshot editor's **Default** style remembers annotation settings such as stroke width, fill and color for the next screenshot. Edits to selected marks, canvas formatting and named styles don't change those defaults.
- **Export Step** in a Studio plan segment's menu previews one recorded step on its own and saves it as a new MP4, for example as a support reply. It keeps that step's own transitions, framing, annotations and redactions, with no picture or sound of the steps around it, and plays all of the step even where the full movie dissolves into the next one. Choose any overlapping narration after previewing it. Finished captions are used only after you mark them reviewed for that step; otherwise export the step without captions. It saves to a new file, never over an existing movie. Your project, its timeline and its export list don't change, and notes, scripts and other takes are never included. Agents can do the same with `studio.export` and `segmentId`. (#842)
- **Studio Styles**: save a video's look in **Settings → Styles → Studio**, then apply it from the Studio editor's **Styles** menu in the toolbar in one Undo. **Manage styles…** opens Settings. A style holds the background, framing, screen card, camera, click highlights, pointer and captions look, and the colors new annotations start with, and it travels with the project. The pointer look covers size, smoothing, hiding when idle and bounce on click; whether the pointer shows stays with each project. **New from screenshot style**, in Settings, brings over the backdrop, frame shape and mark colors and scales padding, corners and shadow. Import and export `.tinyclips-style.json`. Settings → Screenshot → Styles moved to **Settings → Styles → Screenshot**. A Studio look you saved earlier with **Save as Default Look** becomes a style named **Default look** the first time Tiny Clips opens, and stays the default for new recordings unless you have already chosen one. It keeps your current Mouse Clicks ring look.
- **Replace Image** in an open screenshot editor keeps your marks editable over a file or fresh capture. Preview their placement, bring stray marks into frame, and review the whole image for moved sensitive fields before copying or saving a new flattened file.
- In the screenshot editor, **Redact → Find name or phrase** searches the applied crop on your Mac. Review each match with lenses temporarily hidden, then cover only approved matches in black in one undoable step. OCR can miss text, including phrases split across lines.
- **Annotate This Frame** opens the picture at the playhead in the screenshot editor. **Make GIF from Selection** opens up to 30 seconds in the GIF editor, silent at 1x. Close either editor to return to the same paused video without losing your edits or saving an unsaved take.
- **Caption finished video** in Studio listens to the whole edit, including replacement narration. Review, replay and correct a draft or import SRT/WebVTT before applying it. The separate finished track keeps your original captions and warns when audio changes. New Studio recordings start in v4 without a finished track. Apps that only support v3 or earlier cannot open them. Studio asks before upgrading an older project on Apply.
- **Continue in Studio** opens your video selection at the playhead with editable trim and mute, without exporting first. Keep sound at 1x or use your chosen speed with silent original audio. You can keep a full unsaved take in Studio or start a separate draft without changing an existing project.
- **Screenshot Styles** remember the canvas and each tool, shape and callout separately. Choose **Manage styles…** in the editor to open **Settings → Styles → Screenshot**, the only place to create, edit, rename or delete a style. Try the editor’s controls on a live sample. Switching styles affects future marks; **Restyle existing markup** changes eligible colors and stroke widths in one Undo.
- **Plan → Chapters** in Studio jumps to recorded steps and lets you review and copy timestamps and public titles. Chapters are not embedded in the video.
- Choose **Copy**, **Save As…**, or **Share…** from a saved capture’s notification. Copy puts the full screenshot or the entire recording file on the clipboard, even when automatic copying is off. Clicking the notification still reveals the capture in Finder. (#858)
- Turn on **Freeze before selecting** in Screenshot settings or the countdown menu to freeze the displays when the centered countdown ends, then select a region, screen, or window area. Off by default. If the selected display moves or changes size, the capture cancels rather than saving the wrong area.
- **GIF recordings have a clear end.** The GIF Record panel adds a length menu: **5 s**, **10 s**, or **Manual · up to N s**, where N is how long this area fits at the current GIF frame rate (at most 900 frames, and at most 1/16 of memory up to 1 GiB). A length that doesn't fit is unavailable, and the panel says why before you record. 5 s and 10 s stop on their own, excluding pauses, and Manual stops at its limit. The stop panel shows the time left, VoiceOver announces the last 3 seconds and the end, and the GIF then finishes exactly as if you had pressed Stop. Agent GIFs keep running until stopped, with the same limit as Manual.
- **File Size Limit** in the GIF editor fits a copy under 1, 2, 5, or 10 MB or a custom KB/MB limit. Crop the whole loop, choose **Sharp text** or **Smooth motion**, and compare **Edited** and **Fitted** at **1:1**. **Save Fitted Copy** writes the exact fitted GIF without replacing the original. With fitting off, **Save a Copy** keeps the original and every earlier edit, whether you open a GIF from Recent, Clips Library, or immediately after saving a recording. **Save GIF** creates the first file for an unsaved take or video selection.
- In the macOS region picker, arrows move the pointer before a drag or nudge the corner during a drag by one capture pixel (Shift: ten). Hold **Command** to slow the pointer. On Retina displays, switching to the keyboard keeps the exact pixel you aimed at. Set **Slow pointer speed** in **Settings → Capture Behavior** (5–50%, default 12%). This is UI-only.
- While dragging a region on macOS, hold **Space** to move it without resizing, even at the screen edge, **Shift** to lock the ratio, and **C** to draw from the center. Press **1**–**5** to pick 1:1, 16:9, 9:16, 4:3 or 3:2; the choice is remembered. Space shows both corners in separate magnifiers when there's room. A dragged region can now be as small as 2 × 2 capture pixels. This is UI-only.

### Changed
- Region picker shortcut hints use smaller text to cover less of the screen.
- Settings groups pages under **Capture**, **Recording & Editing**, and **Files & Activity**. Find the watermark in **Capture Behavior**, shortcuts in **Keyboard Shortcuts**, and local counts in **Capture Stats**. Search still recognizes the old names, and pressing Return opens the top result.
- Sliders in the Mac screenshot editor no longer show tick marks. Their increments and value labels stay the same.
- Drag the six-dot grip to move the capture picker, recording controls, scrolling capture bar, or camera-only panels. Video, GIF, and Studio screen recording controls stay where you put them when you start or restart a take.
- **Window** (W) now records only the selected window in video, GIF, and Studio. To include menus or other windows in a fixed screen crop, choose **Window area** from the arrow beside Window.
- The screenshot editor puts tools in a narrow rail beside collapsible options. Click a tool to open its options, or press **Control-Command-S** to show or hide them. The properties panes in the screenshot editor and Studio are 15% narrower, leaving more room for the canvas. **Styles** takes less space in both editors, and Studio's **Export** menu now fills the height of the button.
- Screenshot color swatches recognize saved styles in dark mode. Click highlights stay aligned in downscaled GIFs saved without the trimmer.
- Hover over or click the info icon beside GIF length for recording limits. Click the countdown badge or press Esc to cancel.
- **What's New in 3.0** illustrates how to jump from the video trimmer to the screenshot editor, GIF editor, or Studio without exporting first.
- Deleting clips from the Clips Library now moves them to the Trash, so you can restore them, instead of deleting them for good. The confirmation has a **Don't ask again** box for when you delete often; checking it and choosing **Move to Trash** turns off **Always confirm delete** in Clips Library Settings, which turns it back on. Recent Captures in the menu bar use the same confirmation. In the Clips Library, **⌘⌫** moves the selected clips, or the highlighted one, to the Trash when you aren't typing. Studio projects always ask, because deleting one removes its recordings and edits for good. (#871)
- Copy buttons now confirm a successful copy. For about 1.5 seconds the icon turns into a checkmark, or the label reads **Copied**, and VoiceOver announces it. This applies to the Clips Library, Recent Captures, the screenshot preview and editor, pins, the video and GIF editors, Studio, Precision Tools and Settings. Copies made from a menu or shortcut show a brief **Copied** note. The screenshot preview shows the checkmark before it closes. (#873) Pins explain how to restore interaction before enabling click-through, and stay on their current screen when focused.
- The screenshot editor groups Save and Save As under **Save**. **More** (an icon-only …) contains Open Folder, Pin to Screen, Replace Image and Delete Screenshot. **Styles** is in the toolbar, and Save shows a menu chevron.
- The screenshot editor's emoji quick picks double to 48, grouped by use: reactions, pointing hands, faces, status markers such as ❗ and 🛑, and callout and work emoji such as 🎯, 📌, 🔍, 💬, 🐛 and 🔒. The emoji picker still offers everything else.
- Open the Studio save folder from **Open Capture Folder**. Studio has a **Styles** menu in the toolbar and an accent **Export** menu with **Demo Kit**. Dragging trim handles now shows the frame at the handle while you drag, without rebuilding the edit on every move.
- **Settings → Styles** lists screenshot and Studio styles the same way, with a preview and a one-line summary for each. Screenshot styles can now be renamed and duplicated.
- Studio recording setup no longer has a click-highlight toggle, because Studio never draws rings into the video. Turn them on in the Pointer inspector. Mark Moment now matches the other recording buttons in height.
- Recording settings now include microphone selection and Studio's one-take keyboard shortcuts. GIF limits count down in step with the recording clock.
- Set the macOS app version to **3.0.0** for direct and Mac App Store builds.
- In the menu bar, **Clips Library** now sits above the capture folder command, and **Precision Tools** takes its former spot.
- The video trimmer was redesigned. A compact waveform shows the recorded sound. **I** and **O** set In and Out at the playhead, and **Space** plays the selection. The footer states the result before you save, including the MP4 length, **Output speed** (now exact presets from 0.5x to 2x), whether audio is included, and what happens to the original. One primary button matches the result:
  - **Done** for an unchanged saved recording.
  - **Save a Copy** for an edited one, which keeps the original.
  - **Save Recording**, **Save Selection Only**, **Save Edited Video Only**, or **Save Both** for an unsaved take. To save both, turn on **Also keep full recording**.

  **Frame** and **Selection** above the picture lead with **Annotate This Frame** and **Make GIF from Selection**. **Delete Original…** is separate and asks first. **Play from In** restarts the selection. **No audio** replaces **Remove audio** only when there’s no audio track. The muted-preview warning stays visible when the MP4 will have retimed sound. **Continue in Studio** sits beside the movie result and saves an editable draft, not an MP4.
- The GIF editor gives the picture more room, especially in **Crop**. **Frame** saves or copies the displayed frame or saves all source frames. The trash button asks before deleting an original; **Discard…** asks before discarding an unsaved GIF. When comparing **Edited** and **Fitted**, the dimensions, frame count and **File size** beside Save describe the fitted copy. Hover over the size for the exact byte count.
- Captured GIFs now keep each frame's real timing, so a still screen or a pause no longer makes the GIF shorter or faster than the recording, and a 5 s take plays for 5 s.
- Studio shows a single recording by name beside **Clip** and **Add Clip**. **Show Track** opens the full strip; it opens automatically for plans, narration or multiple clips. Narrow windows switch between **Plan** and the inspector unless you choose **Both Panes**. Collapsing the timeline keeps playback, frame steps and time.
- In Studio, **Background** shows Style, Padding and matching presets first. **Captions** shows the active track and **Show in video** above the transcript, separate from **Export subtitles**. **Split Scene** and **Add Zoom Effect** now say what they edit.
- With the countdown off, the **Screenshot Region** shortcut now freezes the screen before you select so you can capture menus and tooltips. Snap and magnify still work on frozen selections. (#825)
- Settings has dedicated **Capture Behavior** and **Files & Saving** pages. Temporary files and their purge action are in **Files & Saving**; **Reset all settings** stays in **General**. Saved preferences and Agent Control are unchanged.
- **Crop in the macOS screenshot editor can now be changed later.** Applying a crop keeps the full screenshot, so you can open Crop again to widen, move, or remove it (Select All, then Apply). Annotations stay editable, and marks outside the crop are hidden rather than deleted. Undo steps through crops and edits in the order you made them. Copy and Save use the last applied crop, and **Expand canvas to fit annotations** is off while a crop is applied, without changing the setting.

### Fixed
- Dragged recording controls, capture bars, and camera-only panels return to the same place on their display after its resolution, scaling, or Dock changes, or after displays are rearranged, and stay fully visible. If that display is disconnected, they use their usual spot instead. They also refit when displays change while they are open. Camera-only panels now remember only where you dragged them, not where they were placed automatically or moved to make room for the teleprompter.
- **Pin to Screen** no longer crashes the Mac app when opened from the screenshot editor, Recent Captures, or the Clips Library.
- Scroll up or down with a mouse wheel to browse **Recent Captures** in the Mac menu bar, even over a thumbnail's action buttons.
- Pressing Esc during a screenshot or recording countdown cancels the capture immediately, without an editor confirmation prompt.
- Floating screenshot previews fit the whole image without zooming in or cropping it.
- Studio runs one export at a time. A step or highlight export no longer starts while the Export or Export Audio popover is open.
- Agent exports protect the Studio project and its takes from deletion and storage cleanup until rendering ends. Cancelling an export or quitting Tiny Clips removes the unfinished movie.
- Agent Control waits for video and GIF recorders to start before reporting `recording` or accepting Pause and Stop.
- Screenshot previews stay anchored to the display where each capture was taken; adding or closing a preview no longer moves previews on other displays.
- GIF exports keep every source frame while enforcing the minimum frame delay required for reliable playback.
- Studio project round trips preserve unknown Highlight and anchor fields, normalize callout shapes across current and stashed clips, and apply the documented lenient defaults to malformed optional style fields.
- Screenshot and Studio style settings now handle unreadable files and save failures without losing the current selection or crashing.
- Saving a trimmed copy of a saved video no longer deletes the original or replaces an earlier export with the same name. New files always get a unique name.
- A failed video trimmer save now stays in the trimmer with your selection and a **Retry** button, and never reports success. If saving both fails after the full recording is saved, it says so and retries only the edit.
- Closing an unsaved recording with Esc, the close button, or Command-W now always asks before discarding it, even with Esc confirmation turned off. **Keep Editing** is the default.
- macOS nightlies no longer fail the exported app's identity check because its internal bundle name differs from the nightly display name.
- Sparkle no longer checks for updates during a capture, and a check that is loading when a capture starts stops before showing or downloading anything. Automatic updates no longer install and relaunch Tiny Clips during a capture or while an editor or Studio is open; they wait until you finish.
- A new Studio plan, blank or from a template, now starts in the current project format (v4), like a new recording. Applying finished captions or adding an image to a plan you just made no longer asks to upgrade it. Plans made by earlier versions are upgraded only when an edit needs it, as before.
- The region magnifier on macOS keeps up with the pointer. Its crosshair and pixel box no longer flicker ahead of the image, and it no longer flashes **Loading magnifier…** while you move quickly.
- The region picker no longer crashes on macOS 27 after a few seconds of moving the pointer with the magnifier on.

## v2.5.1-mac - 2026-12-16

### Added
- **More shapes in the screenshot editor and Studio.** The screenshot editor's Rectangle and Circle tools are now one **Shape** button. Its menu adds a star (adjustable points and pointiness), triangle, diamond, polygon (adjustable sides), heart, checkmark, and X mark. Rectangles can have rounded corners. Closed shapes support fill, opacity, and stroke position; checkmarks and X marks are open strokes and are never filled. **Default editor tool** in Screenshot settings keeps Rectangle and Circle and adds **Last shape used**. Studio's annotation tools add the same shapes to videos. Agents can draw them with `editor.annotate` (`starPoints`, `starInnerRatio`, `polygonSides`, and `cornerRadius` on rectangles) and edit them in Studio projects with `studio.project.edit`.

### Changed
- macOS Studio's Annotate panel now has one **Shapes** tile in place of separate Rectangle and Ellipse tiles. Its popover lists all nine shapes, and H and E still add a rectangle and an ellipse.
- In macOS Studio, hold Shift while dragging a shape's corner on the preview to make it a perfect shape, such as a square, circle, or regular star, as when drawing in the screenshot editor. The opposite corner stays put. Redactions resize freely. This is UI-only.
- In the macOS screenshot editor, hold Shift while dragging a selected rectangle, ellipse, or shape's corner to make it a perfect shape, as when drawing it. The opposite corner stays put; a rotated shape grows about its center. Without Shift, a rotated shape's corner follows the pointer, so one made perfect can be stretched again. This is UI-only.
- In macOS Studio, clicking the preview away from the selected annotation, including the camera or the space around the picture, deselects it. Esc now deselects a selected annotation first, then closes the editor on the next press, as in the screenshot editor.
- **Tiny Clips - Nightly** now uses that name in macOS and in the app, with a green app icon including in the menu bar when idle. The recording indicator stays red.
- Studio text boxes have a **Fill opacity** slider in the Annotate inspector, so footage can show through the box behind a title while the text stays solid. Callouts stay opaque. Agents can set it with `studio.project.edit` (`fillOpacity`, 0–1, on `text` only); older versions keep it and draw the box opaque.

### Fixed
- In macOS Studio, dragging annotation sliders or preview handles now updates the annotation without recalculating the timeline on every move.
- In macOS Studio, dragging a rotated text, emoji, arrow end, or callout box on the preview now follows the pointer instead of moving the wrong way. The other end of a rotated arrow or callout stays put, and center guides also appear for rotated annotations.
- In macOS Studio, an annotation added or pasted at the playhead now appears on the frame in view instead of sometimes one frame later, including in clips that were split, trimmed, cut, or sped up. An annotation that starts or ends exactly on a frame now also starts or ends on that frame in the preview and in exports.
- In the screenshot editor, clicking blank space with a drawing tool or pressing Esc deselects the annotation without closing the editor. New annotations are still selected automatically.
- On macOS, if the screen recording or Studio project fails to save, Tiny Clips keeps the finished webcam video and tells you where to find it. Webcam videos saved to the video folder also appear in Recent Captures. (#796)
- **Settings → Studio** now shows how much project storage counts toward the cleanup limit and how much is excluded. **Clean Up Now** explains why it can leave more than the limit on disk. This is a display change only; cleanup rules are unchanged. (#797)

## v2.5.0.0-mac - 2026-12-15

### Added
- **Tiny Clips Nightly (macOS).** A separate app built from `main` that updates itself through Sparkle, for trying changes before they ship. It installs next to Tiny Clips and keeps its own settings, captures, Studio projects, and Agent Control pairing; macOS asks again for permissions because it's a different app. A new nightly is published only when something that ships in the app changed. Download it from the [`mac-nightly` release](https://github.com/jamesmontemagno/tiny-clips/releases/tag/mac-nightly). **Settings → About** shows the commit it was built from. This is UI-only and isn't available through Agent Control. (#790)
- Studio's bottom clip trim bar shows original audio, with gaps for muted or silenced portions, on macOS and Windows. This visualization is UI-only.
- Agent Control supports filename/date-filtered Library pagination and explicitly requested saved-screenshot previews with `export` scope. Previews are bounded, preserve source files, and never attach automatically to captures; live capability metadata lets agents detect support.
- Studio and the screenshot editor include an offline gallery of eleven square image backdrops: sculpted paper, silk, dunes, glass, mountain mist, stone, petals, glacial water, linen, pearl, and aurora. Choose **None / Solid / Gradient / Image** using the style dropdown; only **Image** shows the gallery, with an outlined custom-image tile first. Both platforms share the collection. Studio copies selections into the project for portable saves and exports. Gallery selection is UI-only.
- The multi-display picker shows a snapshot of each display so you can see which screen to capture. Previews are not saved and are not available through Agent Control.
- Studio's **How do you want to start?** window has **Open a Studio project**, which opens a project you saved from Studio, the same as **Open Project…**. This is UI-only.
- Studio narration has a **Retry** button, and camera-only takes have **Start over**. Both discard only the current unsaved take, keep the same devices and starting position, and repeat the countdown. These controls are UI-only.
- **Region snapping inside apps (macOS).** Press **S** in the region selector to snap to a pane, web page, sidebar, or other area under the pointer, not just the whole window. Scroll or press **↑**/**↓** to pick a larger or smaller area; a label shows its type and size. Pointing at a title bar or tab strip still selects the whole window. TinyClips finds these areas from the window's visible edges and borders, so both the direct download and the App Store version snap inside apps with no extra permission. This is UI-only and isn't available through Agent Control. (#765)
- Zoom Studio’s timeline with the compact slider, pinch or Command-plus/minus. Scroll over the bottom trim bar to pan, or drag the playhead to either edge to keep scrubbing. The **Fit timeline** icon (Command-0) restores the full view. Navigation changes only your view, not the video or Agent Control edits.
- Studio backgrounds can now use a picture. Choose **Image** in the Background style control (**None · Solid · Gradient · Image**) and choose a gallery backdrop or use the first tile to pick a still PNG, JPEG, or WebP of up to 32 megapixels. Studio copies the image into the project, fills the canvas with it, and includes it in exports and saved project folders. The action is undoable. **Save as Default Look** keeps the background colors but not the image, which stays with its project. This is UI-only and isn't available through Agent Control.
- Studio’s **Annotate → Magnify** adds a timed lens over the live video. Pin it to the screen or frame, adjust zoom and diameter, and switch between glass and plain optics. It stays editable on each clip and appears in the export.
- **Magnify** highlights screenshot details with movable, resizable lenses. Click the image to place a lens, then drag it; its magnified contents follow the pointer smoothly. With canvas focus, use **Return** to place a lens at the image center and **Option–Left/Right** to cycle through lenses. VoiceOver offers the same actions. Adjust zoom or turn off glass optics for a plain lens. Saved and copied images include the lenses, which mask redacted pixels. Also available through Agent Control.
- Record microphone narration from the Studio playhead after a cancelable 3-second countdown, or import a spoken recording there without waiting. Move, trim, mix and mute overlapping narrations, and silence passages of the original audio without cutting the picture. Using either new edit upgrades the project to v3; older apps will not open it. Editable copies retain the original sound.
- Pre-recording setup shows a slim live microphone level bar beside the microphone control for video, Studio, and camera-only takes. Speak to check the selected input before recording; hover the bar for status, where quiet input and permission/device problems have separate messages. Preview audio is not saved, and the microphone is released before recording starts. This feedback is UI-only.
- Camera-only takes now close setup and open the recording window and teleprompter immediately after **Record**, then run the configured countdown over the live preview. Recording and script scrolling begin only after the countdown; preparation audio and video are not saved. **Discard** cancels without keeping a take, and **Start over** repeats this flow. The teleprompter remains visible during setup. (#782)

### Changed
- Selected Studio narration labels fade to reveal their waveform, except in increased-contrast modes where labels remain fully visible. macOS narration recording uses compact icon controls, and camera-only recording shows the segment name beneath the timer and controls on both platforms. These changes are UI-only.
- Bumped Tiny Clips for macOS to 2.5.0 for both the direct download and Mac App Store builds.
- Applying a solid, gradient, or image backdrop in the screenshot editor adds 48 px padding when padding is zero, so the background is visible. Existing nonzero padding is preserved.
- On macOS, press **Space** to start a region, then press **Space** again or click to capture it without pressing Return. To review keyboard selections, mouse drags, and snapped regions first, turn on **Confirm region selection** in Settings → General → Capture. The renamed setting keeps your previous choice. (#771)
- In the macOS screenshot editor, **Crop** now shows handles on all four corners and sides right away. Drag an edge or corner to trim without scaling the image, or draw a selection. Start in the margin to select the full width or height in one drag, stopping at the image edges. With the crop area focused, Option–Left or Option–Up trims one pixel. This is an editor-only change. (#764)
- With a capture picker open, choosing another capture from the menu bar or its hotkey (Screenshot, Record Video, Studio Recording, Record GIF, a direct screenshot mode, or Copy Text from Region) now closes that picker and starts the new capture instead of being ignored. Only the open picker's own menu item stays disabled. This is UI-only; Agent Control still reports a busy picker.
- Studio shows up to three narration and editing lanes at once, each with an icon on the left. Scroll for more without moving the clip strip or trim bar. Silence and annotation drags show their timing and apply on release; silence controls use tenths of a second.
- Studio’s timeline uses one fewer row. **Add Clip** sits left of the clips, and a lone clip fills the strip. **Clip** sits beside **Add Zoom**; edit buttons switch to icons with tooltips when their names won’t fit. Find **Add Narration** in the **Audio** inspector.
- Repository .NET builds now select stable SDK 11.0.101. The Windows app targets .NET 11; the Agent CLI remains a .NET 10 tool, with both SDKs installed in Agent CI.
- What's New highlights Studio Plan Mode, multi-clip timelines, and the new screenshot drawing and annotation tools in Tiny Clips 2.4.

### Fixed
- Closing a macOS screenshot editor now frees its memory. Before, each closed editor kept its window and decoded image, about 35 MB for a full Retina screenshot, until Tiny Clips quit.
- macOS screen recordings skip microphone samples in an unexpected format. Tiny Clips warns if the mismatch persists or leaves the recording without microphone audio, or if the microphone track is much longer than the recording. (#789)
- Delete in macOS Studio removes the selected timeline element rather than a previously focused plan segment.
- Starting Studio microphone narration on macOS waits for the video preview to be ready instead of crashing while preparing playback.
- If saving a macOS recording fails at Stop, Tiny Clips releases the video writer before checking the unfinished file and closes the processing bar before showing the error. Agent Control stays responsive while the message is open, and `recording.status` reports writer failures for agent-started videos without revealing local file paths. (#778)
- Studio prepares narration playback before the countdown; macOS also removes the extra scheduled start delay. Countdown audio is discarded, without automatically trimming intentional pauses.
- Studio's Fade Through Black and Fade Through White transitions use separate video tracks at the join so playback can fade smoothly into the second clip. Clip timing and audio are unchanged.
- The floating recording bar keeps the full elapsed time visible for recordings over 10 minutes. After 59:59 it shows hours, such as `1:00:00`.
- Studio no longer lags when you move or resize zooms, cuts, speed changes, or scene starts on the timeline. Blocks follow the pointer and show their timing; the project, preview, and playhead update once on release, as one undo step.
- Worked around a Swift 6.2.3 optimizer crash in screenshot editor window attachment that prevented optimized macOS release archives from building, without changing editor behavior.
- Pausing a macOS video recording no longer stops the microphone and starts it again on resume. After a long pause, restarting a USB microphone could break the recording's file, so nothing after the resume was saved and the whole recording was lost at Stop. The microphone now stays on while a recording is paused and its audio is discarded, so the Mac's microphone indicator stays lit until the recording ends. Agent `recording.status` keeps `microphone` true while paused.
- If a macOS recording's video file stops accepting frames, Tiny Clips stops the recording and says so right away, instead of running on with nothing being saved. A webcam overlay that can no longer be written is reported when it fails, and the screen recording continues. Microphone audio that arrives without usable timing is left out and reported, instead of being written over earlier audio.
- A macOS recording that cannot be finished is no longer deleted. The unfinished file moves to the video save folder with “(unfinished)” in its name, and the message says where it is. The file is incomplete, so it may need a video repair tool to open.
- Messages about a macOS recording or webcam overlay that could not be saved now appear after the screen, microphone and camera have stopped. Before, the message appeared first, and whatever had not stopped yet kept running until it was dismissed.

## v2.4.0.0-mac - 2026-12-08

### Added
- Studio offers eight more solid and eight more gradient backgrounds on macOS and Windows. macOS Studio also includes Slate, matching Windows; both palettes fill two rows of ten. These are editor presets, not new Agent Control commands.
- **Show region capture instructions** in General settings is on by default. Turn it off to hide region-selection hints, coordinates, dimensions, and snap labels while keeping the crosshair, selection border, magnifier, accessibility guidance, and error messages. This visual preference is UI-only.
- Region selection now supports precise keyboard control: use the arrow keys to move one capture pixel, Shift+Arrow for ten, Space to set each corner, and Return to capture. Short, step-by-step hints guide starting, finishing, and capturing the region. A live coordinate and size readout works with the pixel magnifier. Mouse drags still capture immediately by default; turn on **Confirm region selection after dragging** in Settings → General → Capture to review them first. This interaction and setting remain UI-only; post-selection nudging and edge resizing are not included (#738).
- In the macOS screenshot editor, drawing an annotation past the edge of the screenshot now grows the canvas on that side to fit it, so arrows, shapes, text, callouts, and other annotations stay whole without adjusting **Padding** first (#720). Only the sides an annotation crosses grow, padding that already fits is reused, and transparent backgrounds stay transparent. Blur and redaction still stay on the image. Turn it off with **Expand canvas to fit annotations** under the Padding slider. This setting is UI-only and not part of Agent Control.
- In the screenshot editor, **Text → Callout** turns new or existing text into a rectangle, an oval, or a thought-bubble cloud. Callouts start in your annotation color, and four style chips (**Solid**, **Outline**, **Dark**, **Light**) change the look in one click. A callout sizes itself to its text and wraps only at your line breaks, at about 60% of the image width, or after you drag it narrower. Drag the tail or trail of dots to aim it, round a rectangle all the way to a pill, or choose **None** to remove the callout without retyping. Shape changes support Undo and keep custom colors. Fill, outline, padding, corner radius, and pointer size sit under **Fill and outline**.
- Added shared screenshot callout pointer-attachment and thought-cloud geometry and fixtures for macOS and Windows.
- macOS warns before saving or exporting into a folder synced by OneDrive, Dropbox, Google Drive, iCloud Drive, or Box, because syncing can lock files while Tiny Clips writes them and make the save fail. The warning appears only for a location you just chose—Studio video and caption exports, Save Project and Save Project As, and the capture and Studio project folder choosers in Settings. Choose **Choose Another Location** to pick again or **Save Anyway** to continue. Turn it off with **Don't warn me again** or **Warn when saving to cloud-synced folders** in Settings → General. This warning is UI-only and not part of Agent Control.
- Press **S** while selecting a region to snap to the window under the pointer (#715). Click or press **Return** to capture the highlighted window, or drag to select freely. Because the Mac App Store sandbox blocks reading other apps' panes, macOS snaps to whole windows; Windows can also snap to panes and web content. Snapping starts off for each selection. Snapping and the **M** magnifier can't be on together: turning on one turns off the other. This picker-only aid is not part of Agent Control.
- Press **M** while selecting a region to toggle a pixel-grid magnifier and the snapped crop edge. This picker-only aid works for screenshots, scrolling capture, text recognition, and recording. Tiny Clips remembers your choice, so the magnifier stays on for the next region selection until you press **M** again or turn on snapping with **S**.
- The recording teleprompter starts scrolling as soon as the script is ready. Use the controls below the script to pause, play, restart, or change speed for this take without pausing the recording or changing Settings.
- New Studio projects start on a 1920 × 1080 canvas, independent of the first take. Choose a preset or enter custom dimensions in the editor. Older projects retain their original framing until changed.
- Plan recordings, including camera-only takes, show the segment script in the standard teleprompter with its usual controls, even when the Teleprompter setting is off; settings are not changed. Camera-only takes keep the live camera preview, moved clear of the teleprompter. The teleprompter is not recorded.
- macOS Studio can plan a video before you record it. **Studio Recording…** in the menu bar and its hotkey now ask **How do you want to start?**: **Record now** (the existing flow), **Plan a video**, **Start from a template**, or **Continue a planned project**. **Don't ask again, always record now** skips the question; turn it back on with **Ask how to start Studio** in Settings → Studio.
  - A plan is a storyboard of segments in the Studio editor's **Plan** sidebar. Each segment has a title, notes, a script, what to capture, recording choices and a layout; add, move and remove segments, and every change is one Undo step. A plan with nothing recorded yet has no preview or export until its first take, and the Clips Library marks it **Planned**.
  - **Record Segment** starts a guided recording only when you choose it, in any order: Tiny Clips looks for the planned display and devices, asks you to choose a window, shows the segment while recording and reads its script in the teleprompter. **Import** fills a segment from a video file or the Clips Library. Settings for one segment never change your recording defaults.
  - Each recording or import is a take. The newest becomes the one in the video, and the others are kept: choose which take plays, or permanently delete one after confirming. **Skip** and **Leave Out of Video** take a segment off the timeline without deleting anything; **Include** puts it back. **Create Plan from Timeline** turns an existing project into a plan.
  - Three built-in templates are shared with Windows: **Basic video** (Intro, Demo Recording, Outro), **Tutorial** and **Feature announcement**. **Templates** adds a template's segments, saves a plan as your own template, imports or exports a `.tinyclips-plan.json` file, and duplicates, renames, exports or deletes your templates. Hide and restore built-ins from the start chooser or **Manage Templates**, without changing bundled files or existing plans.
  - A segment can capture **Camera only**, offered only in plans. **Record Segment** opens a setup panel to confirm the camera and microphone every time, even when the plan names them, then records the camera and microphone without the screen. The result is a plain video take, not a Studio draft in the Library. An older app reads the new `camera` capture mode as `ask`.
  - Plans are stored in the Studio v2 project file; see [Plans](docs/studio-project-format.md#17-plans) and the [plan template format](docs/studio-plan-template-format.md). Agents can do the same with the `studio.plan.*` commands; the start question is UI-only.
- Studio annotations can be copied and pasted between clips, projects, and open editor windows. Paste starts at the destination playhead, preserves playback duration across speed changes, and keeps the original placement and styling. Each paste is independently editable and undoable.
- Agent Control can assemble Studio timelines on Windows using the same nine `studio.timeline.*` commands as macOS. Recording into a project requires both `record` and `edit`; a stale edit cannot overwrite the destination.
- In macOS Studio, choose **Cut**, **Fade Through Black**, **Fade Through White**, or **Cross-Dissolve** between clips. Color fades keep timing unchanged. A dissolve blends picture and sound and shortens the project by up to half a second; short clips use shorter transitions.
- macOS Studio can assemble a video from files, Clips Library videos, and new recording segments in one timeline. Append clips or insert at the playhead, split, trim, reorder, and undo without changing the originals. Linked recordings retain their editable layers; Save Project As includes the media needed to reopen the edit. Existing single-recording projects stay in v1 until a timeline operation converts them.
- The macOS screenshot editor can place editable arrow, hand, and I-beam pointers. New pointers default to 50 px. Use **Size** before placement or select a pointer with **Move** to resize it without moving its tip. Fill and stroke have separate opacity controls, and a drop shadow is optional. All annotation sliders sit below their labels without tick marks.
- Screenshot settings now offer independent save-to-disk, clipboard, and editor outputs. Saving can be turned off for temporary screenshots, which can still be saved explicitly from the editor; at least one output must remain enabled. Temporary images use an app-private folder and are removed after editing or by age-based startup cleanup. Captures count toward statistics and review eligibility only after an output succeeds, and review prompts wait for screenshot recovery to finish.
- The screenshot picker distinguishes **Window only** from **Window area**. Video/GIF pickers label their existing fixed-area window target **Window area**; visible overlays inside the fixed bounds are included.
- After 30 combined captures, the Mac App Store build asks once, after a safe editor close, whether to leave a review, send feedback, or dismiss. Apple controls whether its review request appears; a link can open the App Store review page directly. Feedback opens a prefilled GitHub issue for the user to submit. These choices remain UI-only. Eligibility is not evaluated during capture or editing, is not reset by changing settings, and captures made with editors disabled wait for a later editor close.

### Changed
- Studio's Plan segment list now takes a third of the sidebar's height, so more segments are visible at once.
- Basic video starts with a camera-only Intro and ends with a camera-only Outro; its Demo Recording asks what to capture. Studio window recordings always show the window picker, including for existing plans with saved window hints.
- The teleprompter starts with a blank line and defaults to 20 points per second; existing saved speeds are preserved.
- The macOS Studio timeline can collapse to a slim bar with play/pause and the current time, leaving more room for the plan and preview; **Show Timeline** (or the Studio menu command) brings it back. The Plan sidebar now opens wider and can be resized by dragging its divider (or with the arrow keys when it has focus); the width is remembered. Both are UI-only and leave the project unchanged.
- Studio's right-hand editor controls can collapse to the panel rail, leaving more room for the preview. Choose a panel or **Show Editor Controls** to reopen them; the macOS Studio menu has the same command. This is per-window UI state and does not change the project.
- In macOS Studio, a segment recorded with **Record Another Segment** says that it was also saved as its own draft and offers **Show in Library**. The Library and Settings label that draft **Take for “Project”**, delete confirmations in the Library, Settings and the Studio editor explain that each keeps its own copy, and a clip's **Show Original Take** finds the draft. Nothing is deleted automatically. After an agent records a take, `recording.status` reports it as `studioTake`.

### Fixed
- The macOS camera-only setup panel keeps the full Microphone checkbox label visible beside the input selector.
- macOS Studio saves planned take timestamps at the same whole-second precision used by project files, so the next edit after recording or importing a take no longer fails as stale.
- Region selection now keeps an in-progress mouse drag on its original display and exits snapping before reviewing a custom drag.
- The screenshot editor's preview now stacks text labels, callouts, and shapes in the order the saved image uses. A label added before a shape no longer shows on top of it until you save.
- Region selection's dimensions label no longer rounds the crop edges twice near a display's last pixel.
- Deleting the first take in a Studio plan no longer reports missing media when the surviving take has no cursor or click events.
- "Limit microphone peaks" now processes macOS microphone recordings instead of passing every sample through unchanged.
- macOS recordings no longer fail with "Video save failed" when a microphone changes audio format mid-recording, as seen with a two-channel USB microphone.
- macOS Edit → Select All and Command-A work in text fields and native file pickers again.
- In macOS Studio, overlapping annotations on the timeline no longer draw their labels on top of each other. One block in each overlap shows its label and a count; click where annotations overlap, or use the VoiceOver action, to list them and pick one.
- The macOS Studio preview and playback controls stay in place when playback or selection moves between clips with different detail lanes.
- macOS Studio Library imports include caption text still being typed in another open editor without committing or changing that editor's undo history.
- macOS screenshot editors now close correctly using the close button, Command-W, or Close All.
- The macOS App Store review prompt now opens at its intended size, with its message and buttons fully visible.

### Fixed
- Switching tools in the macOS screenshot editor now deselects the selected annotation, so color and size changes go to the new tool instead of quietly changing the last annotation you selected. For example, after selecting text, the pencil's color picker now shows and changes the pencil's color.
- Text in the macOS screenshot editor can be resized after it's placed: select it with **Move** and use the **Size** slider in the sidebar.
- A pencil stroke now counts as an unsaved change in the macOS screenshot editor, like other annotations.

### Changed
- The screenshot editor selects each new annotation without switching tools. Adjust it right away, or draw elsewhere to add the next one. Right-click the canvas to deselect and change tool defaults; styling a selected annotation leaves those defaults unchanged.
- The macOS screenshot editor can now change the color, fill, and stroke width of a selected rectangle, circle, arrow, line, or pencil stroke, with undo. Stroke width is a 1–40 px slider measured in image pixels, like Windows; the starting width scales with the capture so large screenshots keep their previous look.
- macOS screenshot pencil strokes are now smooth, tapered ink: the line follows the pointer more steadily, thins slightly when drawn quickly, tapers at both ends, and keeps an even color when translucent.
- macOS Screenshot arrows and lines now have a **Fill** (the body's color), a **Size** (its thickness), and an optional outline: a **Stroke color** and **Stroke** width (none by default) placed by **Stroke position**, which starts at **Outside** for arrows and lines. For shapes, the color control is now named **Stroke color** and sits directly above the **Stroke** width.
- macOS Screenshot arrows are now one smooth shape with an **Arrow** picker for **Classic** and **Tapered** presets. Drag the diamond handle on a selected arrow's middle to bend it either way (it snaps straight near the line), and use **Advanced** to set its **Arc**, **Start width**, **End width**, **Head size**, and head **Corners**. Editing any of these shows **Custom**. The previous straight and curved arrow styles are replaced by these controls.
- macOS screenshot lines and arrows now have **Start** and **End** controls for flat, round, or square ends (arrows have a start control; their other end is the head), and rectangles have a **Corners** option under **Advanced** for sharp, round, or beveled corners. New strokes default to round ends and corners, and pencil strokes are now smooth instead of jagged.
- Fill-bearing controls in the macOS screenshot editor now have a direct 0–100% opacity slider: arrow and line fills, rectangle and ellipse fills, number-badge fills, and text-box backgrounds.
- Rectangles and circles in the macOS screenshot editor have a **Stroke position** option to draw the border inside, centered on, or outside the shape's edge. Centered is the default, as before.
- Translucent arrows and lines in the macOS screenshot editor no longer draw darker where the shaft meets the head or a cap.
- macOS screenshot arrows and lines now share their geometry with Windows, so the editor preview and saved image draw the same shape.
- The macOS screenshot editor has a **Background** tool after **Move** for padding, a background, and a frame, which used to sit in a collapsible sidebar section. The tool buttons are larger. **Background** is now the default, including the one-time migration from the legacy Move default; choose another with **Default editor tool** in Screenshot settings, or with the `screenshotEditorDefaultTool` Agent Control setting.
- **Apply Crop** now lives in the macOS screenshot editor's Crop tool section instead of the main toolbar, keeping that global action row focused on save, copy, undo, and delete actions.
- Short choices in the macOS screenshot editor (**Arrow**, **Stroke position**, **Start**, **End**, **Corners**, and the export **Format**) are now segmented controls instead of pop-up menus.

### Removed
- Uploadcare uploading is gone. Tiny Clips no longer uploads captures: the Clips Library upload actions, auto-upload after saving, auto-copy of upload links, and the Uploadcare settings and Keychain credentials were removed, and stored Uploadcare credentials are deleted on first launch. Share by saving to a folder you choose (such as a synced cloud folder), copying, dragging, using Share, or revealing the file. Links from earlier uploads stay with their clips and can still be copied or opened; files already uploaded remain in your Uploadcare project. Agent Control's `library.upload` is replaced by `library.export`, which copies a capture to a new file directly inside a configured capture folder without blocking the app; folders are matched by identity, so case-sensitive sibling folders are rejected.

## v2.3.0.3-mac - 2026-11-23

### Fixed
- The macOS Send Feedback dialog now supports standard copy, paste, and cut shortcuts in its text fields.

## v2.3.0.2-mac - 2026-11-23

### Fixed
- Cropping a screenshot on macOS now keeps the selected area instead of vertically mirroring the crop in the source image.

### Changed
- Recent Captures now opens as a compact scrolling thumbnail popover on macOS, with Copy, Edit, Reveal, and Delete quick actions. Choose 5–30 items in Settings → General → Recent captures to show (default 10). Use the keyboard-accessible X in the header or press Escape to close the popover.
- The Release Hub can prepare an Agent version-bump pull request before publishing its tag.
- Added a dedicated Agent CLI changelog and clarified that contributor instructions should evaluate Agent API coverage case by case instead of automatically exposing every app capability.

## v2.3.0.1-mac - 2026-11-22

### Fixed
- The macOS Studio inspector no longer jumps, widens, or runs under the panel rail in any panel, including while a project plays, a slider moves, or a scroll bar is shown. Scene Layout and camera Shape are now grids of labelled tiles that fit the panel, the Zoom focus pad shrinks to fit, and sliders no longer draw a tick mark for every step.

## v2.3.0-mac - 2026-11-21

- Studio project saves use the default folder while default save folders are enabled; disabling them restores the previous custom folder.

### Added
- Each Studio project in the Clips Library has buttons to open its folder in Finder or delete the Library copy without removing separately saved projects or exported videos.
- Studio can show a project in Finder after its first save. The switch is off by default; later saves do not open Finder.
- Studio Recording has its own configurable global shortcut, unassigned by default, in Settings and onboarding on macOS and Windows. Record Video remains an ordinary recording.
- Open MP4 and MOV files directly in Studio from Finder with **Open With → Tiny Clips**, without changing the default player.
- The Clips Library has a Studio Projects section for finding and reopening projects and drafts. Agents can open stored projects by ID with `studio.project.open`.
- Agents can discover unreadable Studio Library projects, including their IDs and readability status, before deleting a damaged copy.
- Settings → General → Save Location has a **Studio projects folder** for Studio's **Save Project** and **Save Project As**, defaulting to a `Studio` folder inside the video save folder. Projects already saved to a folder keep saving there, and drafts and recordings stay in Studio's own storage. Agents can read it as the read-only `studioProjectFolder` setting.

### Changed
- The macOS Guide is now a feature-first handbook with Capture, Editor, Recording, Studio, Library, Agents, and Help tabs, offline overview drawings, practical walkthroughs, and website documentation links. Help retains your live shortcut reference.
- Agents can open a specific Guide topic on macOS and Windows with `app.open window=guide guideTopic=studio` (or any of the seven topics), including when the Guide is already open. The command keeps read scope and reports the selected topic.
- Tiny Clips Studio is generally available on macOS and Windows. What's New no longer presents it as a preview; it introduces Agent Control. Users who previously disabled Studio keep existing projects because upgrade migration disables automatic cleanup until they choose new limits.
- Agents on macOS and Windows can disable microphone and camera source capture for an individual video or Studio recording with `microphone=false camera=false`, without changing saved preferences or needing settings scope. Enabling requires existing user opt-in and OS permission, without permission prompts. Choices survive countdown, Studio fallback, and restart; recording status reports effective device capture and macOS startup/device errors.
- Only Screenshot has a global keyboard shortcut by default on macOS; Video, GIF, OCR, direct screenshots, and Stop Recording are optional. Saved bindings are preserved. Stop Recording can be recorded, cleared, or reset in Settings and is active globally only during recording.
- Shortcuts settings groups Screenshots, Recording, and Text recognition separately from fixed editor, Studio, Clips Library, and navigation references. Onboarding offers Screenshot, Record Video, Studio Recording, and Record GIF, and explains how to stop without a shortcut.
- Shortcut configuration deliberately remains UI-only; agents continue to use capture and recording commands directly.
- Studio speed is now a slider from 0.25x to 8x in 0.25x steps, including normal speed without losing the selected range.
- Agents on macOS and Windows can save a portable Studio project copy through `studio.project.saveCopy` without overwriting existing files.

### Fixed
- Reset All Settings now restores capture and Studio preferences in the running app without a relaunch, including the recording display-sleep preference.
- **Use default folders** on macOS no longer turns itself off on the launch after installing or resetting settings, and is turned back on once for anyone it was turned off for without choosing a folder. The App Store build shows your Pictures/TinyClips and Movies/TinyClips folders in Settings instead of its sandbox container path.
- Studio's Save Project folder setting refreshes immediately and preserves spaces in chosen folder names.
- Pausing an agent-controlled video and withdrawing device consent keeps the take paused on resume. Restart checks consent before discarding the take, including from the floating control.
- Finder and Clips Library reuse the same Studio edits for an unchanged imported video. Recovering a copied MOV preserves its format.
- Studio Projects refreshes no longer read every project twice. `editor.open` supports a standard result with a separate file path on both platforms (`resultFormat=standard`).
- Tall sticky footers no longer repeat during slow scrolling captures on macOS.
- Scrolling screenshots now keep the lower viewport overlap until the final frame, preventing bottom-floating controls such as Teams' "New messages" badge from repeating throughout the image.
- Studio drafts made from existing videos now appear in Settings → Studio → Drafts instead of being counted in storage but hidden from the list.
- macOS Studio Save Project and Save Project As… now work for videos opened from the Clips Library or video editor, in both the Studio and File menus. The video is copied into the project folder; the original is left unchanged.

## v2.1.0.5-mac - 2026-11-15

### Fixed
- macOS Dock visibility follows real Settings, Library, and editor windows rather than SwiftUI appearance callbacks, preventing duplicate stale Dock icons when several images open. Reopening the same image reuses its editor, preserves edits, and restores a minimized window.
- The macOS screenshot editor now counts a pen stroke, or a dragged arrow or line end, as an unsaved change, so closing asks before discarding it.

### Added
- macOS **Close All Screenshot Editors** closes windows in order, asks before discarding unsaved work, and stops on Cancel. Agent Control adds macOS-only `editor.list` and `editor.closeAll`; agents close only safe editors and receive details of windows left open for review.

## v2.1.0.3-mac - 2026-11-14

### Fixed
- macOS screenshot-editor text resizing after placement scales its content rectangle around the center and groups a slider drag into one undo step; changing tools no longer applies style edits to an invisible selection, and drawing-tool color controls stay on the active tool's color.
- macOS screenshot-editor selections can now edit a shape's stroke color and width, plus rectangle and circle fill colors.

## v2.1.0.2-mac - 2026-11-12

### Fixed
- macOS `Command-Q` now closes the active Settings, Clips Library, or editor window instead of quitting Tiny Clips; the menu-bar `Quit` action remains the explicit way to exit the app.
- macOS Settings, Clips Library, and editor windows now keep Tiny Clips as the active application menu and restore the requested window as key instead of leaving the menu bar tied to another app.
- macOS confirmation dialogs use standard, appearance-aware buttons instead of low-contrast destructive styling, including Studio, Clips Library, screenshot and video/GIF editors, cleanup, and analytics reset. Cancel is the default for destructive confirmations.

### Changed
- macOS Settings now follows the standard grouped layout: one card per group with its title above it, one setting per row with a separator, controls aligned on the right, and notes under the group they describe. The window opens larger. General is regrouped into Save Location, File Names, Notifications, Capture, App Behavior, and Maintenance, and Teleprompter combines scroll speed and text size. Advanced settings for Screenshot and Video open from a matching group at the end of the tab, which starts open when one of its settings is changed.
- macOS Agent Control settings show the status and endpoint under the switch, list paired agents and the audit log before the setup guide, and number the setup steps. Copy buttons confirm on the button, the example prompt can be copied, and setup without a plugin has its own expandable group. The Guide window shows the same steps.
- macOS Shortcuts settings now show an icon for every configurable and fixed key binding.
- Agent Plugin instructions now use the GitHub Copilot CLI marketplace install flow instead of deprecated direct repository installs.
- The macOS welcome wizard returns to its compact 460 × 390-point size, with resizing and scrollable content.
- The macOS welcome wizard restores separate Screenshots, Videos, and GIFs preference cards, with Launch at Login at the top, and lets you customize the Screenshot, Record Video, and Record GIF shortcuts. Changes apply immediately without resetting saved choices; countdown and save-notification preferences remain in Settings. The final page illustrates how to open Tiny Clips from the menu bar.
- The Recent Captures menu on macOS and Windows now shows the 10 newest items instead of 5.

## v2.1.0.1-mac - 2026-11-08

### Fixed
- The Release Hub suggests the next fourth component for macOS release tags such as `v2.1.0.1-mac`, instead of changing the app version's patch component. Empty Unreleased notes block preparation with an actionable message; failed note validation and dry runs leave the changelog unchanged in both tagging scripts.

### Changed
- The What's New window now introduces 2.1 on macOS: Agent Control first, with a diagram of what it lets agents use, a reminder that it is off until you turn it on, and a button to its settings. Studio follows with its existing switch, which keeps your saved choice, then what's new in Studio and more to try. It appears once for returning users.

## v2.1.0.0-mac - 2026-11-08

### Added
- Every Studio annotation on macOS and Windows has selection-based resize and rotation handles, plus a keyboard-accessible Rotation slider. Emoji sizing uses one Size slider, preserving existing projects' appearance. Agents use `scale`, area dimensions, and `rotation` through `studio.project.edit`.
- Studio annotations can now be rectangles, ellipses, and redactions, on macOS and Windows. Rectangles and ellipses are outlines in the annotation's color, with rounded corners and an optional see-through fill; a redaction hides an area with a blur, pixelation, or a solid color, in three strengths. Add them from the Annotate panel (H, E, and B), move and resize them in the preview, and attach them to the recording so they stay on what they cover through zooms. Agents add them through `overlays.annotations` in `studio.project.edit`.
- Studio annotations can be emoji, on macOS and Windows: pick from a grid of common emoji, open the system emoji picker, or type any emoji, with a Size slider and an optional drop shadow. Add one with M. Agents use the `emoji` kind with the emoji in `text`.
- Studio has more keyboard shortcuts on both platforms: Shift+Left and Shift+Right move the playhead a second, Home and End go to the start and end of the video, and Ctrl+D (Command-D on the Mac) duplicates the selected annotation.
- macOS Studio's Captions panel is redesigned: a clearer header with the caption count and language, picture tiles for the four caption looks, segmented Size and Position controls, and a searchable transcript list. The caption at the playhead is highlighted and the list follows it; rows show the problems the checks found. A selected caption opens in a card above the list, with Previous and Next to move between captions, to edit its text, nudge its start and end or set them at the playhead, split it at the playhead (or in the middle, between words, when the playhead is not inside it, such as right after selecting it), merge it with the next one, or delete it, each as one undo step. Agents do the same by replacing `captions.cues` with `studio.project.edit`.
- Studio's Auto Fix now fixes captions that are too short or too fast to read even when they run back to back, as generated captions do: it borrows spare time from the captions around them, or joins one to its neighbor when there is none to borrow. The Checks card says which problems need a manual edit, **Next Problem** opens each one, and Auto Fix says how many problems are left. Agents get the same fixes from `studio.captions.fix`.
- macOS Studio tells you when generating captions hears no speech, keeping the captions as they were and offering to try another language, and sends a notification when generating ends while Studio is in the background. Agents get an error from `studio.captions.generate` instead of an empty set of captions.
- Studio can draw captions on the video: in the preview and in the picture of an export, in four looks, three sizes, and at the top or bottom. They are drawn over everything else and stay put during a zoom. It is off by default. Agents can set it through `overlays.captions` in `studio.project.edit`.
- Studio can generate captions from a recording's sound, on macOS 26 or later where the Mac supports it: **Generate** in the Captions panel, with a choice of language. It uses Apple's built-in speech recognition and listens to the microphone track when there is one. The sound stays on the Mac, it can be stopped, and Undo brings back what was there. Other Macs can still import, edit, export, and draw captions. Agents can use `studio.captions.models` and `studio.captions.generate`.
- Studio projects can hold captions, shared with the Windows app: cues in source time, a reader and writer for SRT and WebVTT, and burn-in style settings. Agents can read and change them with `studio.project.get` and `studio.project.edit`.
- Studio has a Captions panel: import an SRT or WebVTT file, timed to the recording or to the edited video; correct or delete a caption; check for readability problems and fix what is safe to fix; and export the video's captions as SRT or WebVTT. Agents can do the same with `studio.captions.import`, `studio.captions.check`, `studio.captions.fix`, and `studio.captions.export`.

### Changed
- The Mac App Store build's Support page now describes its plans as supporter plans instead of tips: **Monthly Supporter**, **Yearly Supporter**, and **One-Time Supporter**, with a **Supporter** badge. The products, prices, and existing purchases are unchanged, and every feature stays free.
- Agent Control on macOS does not require a supporter plan. The shared agent API no longer lists an unused Pro-required error.
- Closing Studio asks a clearer question, on macOS and Windows. A recording that has not been saved as a project asks **Keep this recording?** with Keep as Draft, Delete, and Cancel. A project saved to a folder closes without a question unless it has changes, and then asks **Save changes?** with Save, Don't Save (which puts back the project as it was last saved), and Cancel. Export is no longer offered when closing.
- Studio's short choices, such as layout, transition, zoom focus, camera shape and background, and an annotation's size and attachment, are now segmented controls like the Captions panel's, on macOS and Windows. The rectangle annotation's key is now H, for a highlight box.
- Studio **Export** on macOS now opens a popover to choose the resolution (Source, 4K, 1440p, 1080p, 720p or 480p) and quality (Best, High, Standard or Small File), and shows the pixel size and estimated file size they come to. It starts at 1080p and High, and offers your last choice next time. A video keeps its canvas's shape and is never scaled up. Source exports the canvas at its own size, even past 4K; above 4K the Mac checks its encoder first, uses H.264 where HEVC cannot make the size, and otherwise says to choose 4K or smaller. Exports now use an explicit bitrate instead of the system's "highest quality" preset, so file sizes follow the chosen quality; above 4K the bitrate grows with the pixel count instead of stopping at the 4K ceiling.
- Agents can pass `resolution` and `quality` to `studio.export`, list what is on offer with `studio.export.options`, and read or set the remembered choice as the `studioExportResolution` and `studioExportQuality` settings. Omitted or null values now use that choice rather than the largest size, and the result reports the video `codec` written.

### Fixed
- macOS Studio annotations appear immediately on the current preview frame when added, without needing to step the timeline forward.
- macOS menu bar dropdown icons and recent-capture thumbnails remain visible on macOS 27, which hides menu images by default.
- The menu bar menu now offers **Turn On Agent Control** when it is off, instead of hiding the Agent Control items until it is turned on in Settings. The first time it is enabled from the menu, Settings opens to the Agent Control setup instructions.
- macOS screenshot, video, GIF, and Studio editors now use consistent window activation to come forward more reliably after capture or when opened from the Clips Library, without a delayed retry reopening a closed window or taking focus back from another app.
- macOS Studio caption generation now measures speech progress from finalized audio, including silence, instead of transcript timestamps. Preparation and caption creation show an activity indicator, and late updates cannot send progress backward. Background completion uses the normal macOS notification, respecting notification settings without showing a custom popup.
- macOS Studio captions: the Captions panel no longer re-checks every caption on each frame during playback; generating captions streams the sound to disk instead of holding it all in memory; long captions with accented letters keep their words through Auto Fix; generated captions get lowercase ids; and a caption being typed is kept when generation or an agent edit lands. Agent `studio.captions.import` refuses an unknown `timing`, and `studio.captions.generate` keeps unsaved edits in an open editor.
- Overlapping macOS screenshot redactions preserve the stronger level in preview and export, including while drawing a new redaction.
- Resolved macOS Swift concurrency warnings in webcam composition, recent-capture thumbnails, and automation contract tests.
- macOS Studio window recordings now save cursor and click events for click-driven zoom suggestions, whether started normally or through Agent Control.
- Imported Studio videos respect rotation metadata, retain edits when their source is archived or temporarily offline, and reopen linked projects rather than creating flattened duplicates. The trimmer protects pending edits during handoff; portable project saving is explicitly unavailable for external videos.
- Windows CI now reports both required architecture checks for changes that do not need Windows builds, avoiding permanently pending checks without allocating Windows runners.
- The agent CLI accepts relative pairing configuration paths and falls back between macOS app endpoints. Studio automation no longer interrupts an active edit, and pending sensitive-action approvals close when an agent disconnects.
- Revoking an agent cancels its pending approvals; macOS no longer approves requests with an accidental Return, and the CLI verifies Windows pipe ownership before sending a token.
- GIF trim and frame export select the correct frames at fractional boundaries. CLI and MCP media exports support longer, configurable request deadlines.

### Added
- Studio can add arrows, callouts, and text over a video, from the tools in the new Annotate panel or with A, C, and T. Drag one on the preview to move it, or by a handle to move its tip, tail, or point, and it settles on the canvas's center lines. The panel sets their text, a style to start from, exact colors, a size slider, and drawing order, with what is attached to, exact position, and timing under Advanced, and a lane on the timeline moves and resizes them. A screen annotation follows zooms and crops; a frame annotation stays where it is. Agents edit the same list through `overlays.annotations` in `studio.project.edit`.
- The Studio timeline shows a lane only when it has something on it, including the existing scene, zoom, cut, and speed lanes, so a new project starts with just the trim bar. The buttons, keys, and inspector add the first of each.
- macOS Settings → General now shows system notification permission, with **Enable Notifications** or **Open Notification Settings** actions separate from the after-save preference. Agent Control exposes notification status and permission/settings actions without bypassing macOS permission or delivery choices.
- Agent Control settings now show both plugin install paths and a separate CLI-only setup with `dnx` and global tool commands on macOS and Windows.
- Agent permissions are now yours to choose: the pairing prompt lists every scope with the agent's request pre-checked, so you can remove or add permissions before approving, and each paired agent has a **Permissions** control in Settings → Agent Control that applies changes immediately without re-pairing. Sensitive scopes still ask every time.
- Moved the portable Agent Plugin to the repository root so VS Code can install it directly from the repository URL without a manual clone or marketplace; updated installation guidance, CI, and release packaging.
- Any video can now be opened in Studio from the video trimmer or the Clips Manager (when Studio is on) to add zooms, backgrounds, cuts, and speed changes. Camera layouts and cursor-based auto-zoom are unavailable for videos without Studio data.
- Agents can trim videos and GIFs (`editor.trim`, with optional audio removal) and save single frames (`editor.saveFrame`) without opening a trimmer; results are new library items and the source is unchanged. Stale Studio edits now return a distinct `conflict` error instead of `busy`.
- The MCP server now uses the official C# SDK for stdio transport, lifecycle, protocol negotiation, and cancellation while preserving contract-driven tools and app permissions.
- Added cross-platform agent CLI CI, isolated NuGet/dnx MCP smoke tests, and a dedicated `agent-v*` NuGet Trusted Publishing release workflow; shared automation changes now trigger both app builds.
- The Release Hub now tracks Agent package versions, tags, releases, and workflows, and can publish a confirmed version-matched `agent-v*` tag to trigger NuGet Trusted Publishing.
- Added the `tinyclips` [Agent Plugin](https://agent-plugins.org/), bundling the MCP server and agent Skills in one installable package.
- MCP setup uses a portable `dotnet dnx` launch with quiet restore to keep first-run NuGet messages off the protocol stream.
- Agent Control settings and the in-app Guide recommend the Agent Plugin with copyable installation and pairing steps; manual MCP setup remains available for agents without plugin support.
- Added a shared .NET 10 agent CLI and stdio MCP server, packaged as the `TinyClips` NuGet tool for `dnx`, plus Skills for pairing, capture, recording demos, and library workflows on macOS and Windows.
- Agents can discover displays and windows, capture explicit screen regions or windows, run OCR without a picker, and annotate screenshots through structured commands without opening the editor. Annotated output is saved as a new capture; the source remains unchanged.
- Agents can start targeted video/GIF recordings and scrolling screenshots without pickers; recordings save without opening a trimmer, and scrolling is controlled by the agent's own UI tools.
- Agents can list and inspect Studio projects, apply revision-checked edits to the look and timeline (undoable in an open editor), request zoom suggestions, and export a new MP4 into the configured video folder without overwriting existing files.
- macOS adds opt-in **Agent Control** (Settings → Agent Control, off by default) so AI agents and scripts on your Mac can drive TinyClips over a private local socket: screenshots, OCR, video and GIF recording, editors, the clips library, and selected settings. Each agent pairs once with your approval and only gets the permissions you grant. Deleting, uploading, and discarding always ask first, every request is written to a local audit log, and you can revoke agents or turn it off from Settings or the menu bar.

### Changed
- macOS screenshot editor's Redact tool now applies a real blur from your screenshot instead of a gray checkerboard, with **Light**, **Medium**, and **Heavy** levels plus **Solid** black. The preview matches copied and exported images. Medium and Heavy discard detail rather than only softening it, but Light can stay readable; use Solid for passwords, keys, and other secrets. Agent `redact` annotations follow the same levels, and `pixelate` now produces real blocks.
- Contributor instructions now require new and changed app capabilities to include agent API coverage on supported platforms.
- Upgraded GitHub Agentic Workflows to v1.0.1 and refreshed the agent and routing skill. The weekly parity workflow still runs on Sundays around 09:00 with the Copilot auto model and a five-issue limit.

## v2.0.0-mac - 2026-10-31

### Fixed
- The macOS window picker no longer sometimes highlights or captures a window hidden behind the one under the cursor. Windows are now ranked by their real on-screen stacking order, and invisible helper windows are skipped.
- The macOS window picker's pixel size now matches the captured image when a window spans displays with different scales.
- Studio recording now labels its capture picker as Studio, including its accessible mode name and pickers reopened after recording, while ordinary video remains Video.
- Studio safely displays imported out-of-range gradient directions and preserves single-color gradients when changing direction.
- Settings paths in macOS help and update guidance now consistently use arrows.
- The Copilot macOS run button now reports an existing TinyClips instance before building or launching instead of silently leaving an older app running. Quit it after saving work and finishing recordings, then run again.
- App CI now ignores documentation-only and unrelated Copilot configuration changes while retaining platform source, test, shared fixture, and build-workflow coverage. Windows build/test jobs skip before allocating Windows runners.
- Team Load now keeps bulk session controls in sync when every issue has an owner, rolls back partially verified session claims, and loads repository labels beyond the first page. Label Undo and closing with a comment now work reliably across detail-view navigation.
- Team Load Momentum now invalidates in-flight history when tracking changes and clears previous totals when switching selections. Failed loads only fall back to earlier data for the same selection.

### Added
- macOS screenshot editor adds opt-in **Find sensitive text** in the Redact tool's sidebar, using local OCR to suggest emails, phone numbers, and IP addresses. Review and approve or dismiss each highlight, then apply undoable opaque black redactions included in copied and exported images. Suggestions are not exhaustive; always review before sharing.
- Studio backgrounds now support custom solid and gradient colors, plus adjustable gradient direction on macOS and Windows. The preview and exported video use the same direction.
- Added GitHub Copilot app run buttons for the macOS app and Windows x64/ARM64 apps, building and launching the current session's checkout on its matching host.
- Team Load now lets you drag assigned issues between teammates on the home screen, including Copilot, with highlighted drop targets, keyboard movement, and Undo. Moves preserve other assignees and verify the new owner before removing the old one.
- Team Load now has a light/dark theme toggle beside Refresh, updating the canvas and label colors without reloading.
- Added the TinyClips Team Load Copilot canvas, showing what each teammate and the Copilot coding agent is working on across the app, website, and marketing repositories. It includes per-person load meters, a Needs an owner triage list, and issue detail with assignee editing: assign to a person or Copilot, and add or remove assignees (including Copilot) on issues that already have an owner, with Undo.
- Team Load now has a Momentum chart under Needs an owner, tracking daily commits, PRs, and issues opened/completed over 7 (default), 30, or 90 days for the whole team, one person, or everyone. It uses the load-meter colors and caches history for an hour.
- Team Load people now have a profile, opened from the arrow beside their name, showing their momentum over time alongside everything assigned to them.

### Changed
- The macOS first-run welcome wizard now introduces Studio Mode, explains how to start a separate-layer recording and export an editable project, and shows the current capture shortcuts.
- Renamed the macOS **Clips Manager** window and menu item to **Clips Library**, matching Windows; the existing window routing remains unchanged.
- The macOS window picker now shows a clearer highlight with an accent outline, plus a label with the app icon, window title, app name and pixel size. A hint shows the controls: Tab/Shift+Tab cycles windows with VoiceOver announcements, Return captures, and Esc or right-click cancels. Clicking empty space no longer cancels the capture.
- Studio now defaults on for new installs and returning users without a saved preference. Saved on/off choices are preserved, resetting settings restores Studio on, and the refreshed 2.0 welcome-back introduction explains the default and offers the same switch. Record Video and its shortcut remain ordinary recordings.
- macOS Screenshot and GIF settings now follow Video's quality and before/after grouping, with GIF recording effects under During Recording and screenshot-only options in collapsed Advanced settings. Existing options and capture behavior are unchanged.
- Restored the original blue focus-bracket app icons on macOS and Windows, ending the paperclip mascot trial early.
- Ordinary macOS and Windows CI cancel superseded pull-request runs per workflow; non-PR runs use unique concurrency groups so documentation-only pushes cannot cancel source validation. The Windows test job reuses an architecture-, SDK-, and dependency-scoped NuGet package cache; build-job caches were excluded because transfer overhead outweighed restore savings. Build and test coverage, release, Store publishing, and launch-smoke workflows are unchanged.
- macOS video settings now group controls into Before Recording, During Recording, and After Recording, with audio offset tucked into collapsed Advanced settings.
- Team Load issue details now separate the assignee list from the Add and Copilot buttons with extra vertical spacing.
- Studio now remembers each project's saved location across restarts. **Save Project** (Command-S) updates it; **Save Project As...** (Shift-Command-S) chooses a new location. Opening a saved project links explicit Save back to its original folder, while internal autosave stays local.
- Studio video export now asks for a filename and destination, starting in the saved project folder or the configured video folder. Confirmed overwrites preserve the previous video if rendering fails or is cancelled, and later project saves preserve exported videos in the project folder.
- Studio save/export safety checks now protect case variants of local metadata filenames, preserve late unrelated asset collisions, and verify the identity and change version of an approved output before replacing it.
- Set the macOS app version to **2.0.0** for direct and Mac App Store builds.

## v1.9.0-mac - 2026-10-16

### Added
- macOS Screenshot settings now offer an opt-in **Advanced > Exclude ClickLight overlays** option to keep ClickLight rings and other overlays out of region, screen, and scrolling screenshots without adding a delay or configuring ClickLight shortcuts. Video and GIF recordings are unchanged.

## v1.8.4-mac - 2026-10-15

### Fixed
- macOS screenshots now copy to the clipboard when **Save immediately** is disabled and the screenshot editor is open.

### Added
- The macOS screenshot editor now lets you set gradient backgrounds to any direction from 0° to 360°, with the preview and exported image staying in sync. (#463)

### Fixed
- macOS screenshots copied to the clipboard now preserve the capture display's pixel density, so Retina captures paste at their logical size instead of appearing twice as large.
- macOS Settings > Shortcuts now has a **Clear** button to unassign a shortcut without resetting it to its default. (#450)
- macOS GitHub releases and Sparkle update notes now use the matching changelog section instead of falling back to commit messages. Older release descriptions can be repaired with the manual **Backfill macOS release notes** workflow, without rebuilding or replacing downloads; preview with **Dry run** before applying.

### Changed
- Only the **Screenshot**, **Record Video**, and **Record GIF** global shortcuts are assigned by default on macOS. **Copy Text from Region**, **Screenshot Region**, **Screenshot Window**, and **Screenshot Screen** now start unassigned and can be set in Settings > Shortcuts. (#451)

## v1.8.3-mac - 2026-10-13

### Added
- A once-per-content-revision **What's New** window introduces Tiny Clips Studio with a screen-and-camera illustration, editing highlights, and a saved preview toggle. Existing users see it once; new installations keep the onboarding tour instead. Enabling Studio leaves ordinary video recording unchanged.
- The macOS screenshot editor Text tool now includes Plain, Light, Dark, and Accent text-box styles plus custom background, border, padding, and corner controls. Styles apply to the selected text or the next text annotation and reset with each editor window. (#435)
- macOS adds an optional global **Screenshot Screen** shortcut that skips the capture picker and captures the selected screen. It is unassigned by default and can be configured in Settings > Shortcuts. (#440)
- The macOS screenshot editor can now switch between **Fit** and **Actual Size (1:1)**, and remembers the selected mode for the next editor. (#436)
- macOS users can now choose between a quick bug report and feature request from the in-app feedback form. Both prefill the matching GitHub template with app and OS details.
- **Tiny Clips Studio (early preview, off by default).** Studio records the screen and the camera as separate layers and opens an editor when the recording ends. Pick a background and padding, round the screen card, choose a camera shape and one of four layouts (screen only, camera bubble, side by side, camera only), drag the bubble where you want it, trim the start and end, and export an MP4. The project stays editable afterward: reopen it from **Open in Studio…** in the Clips Manager, from Recent Captures, or from the drafts list in Settings › Studio. Studio has a Settings page of its own, which also sets how long projects are kept and how much disk space they may use.
  - To try it, switch on **Tiny Clips Studio (Preview)** in Settings › Studio. Then choose **Studio Recording…** in the menu bar menu, under **Record Video…**, which stays an ordinary recording. Switching Studio off again hides it and deletes nothing.
  - Zoom in on part of the screen for a stretch of the video. Press **Z** to add a zoom at the playhead, drag it on the timeline, and set how far it zooms and where it looks, or have it follow the pointer. **Suggest Zooms** proposes zooms from your clicks. The Screen and Camera panels each have a Crop group.
  - Change the layout partway through. Press **S** to split the recording into scenes at the playhead, give each its own layout, and choose whether a scene's layout appears instantly or the screen and camera animate into place. Moving the camera to another corner while recording starts a scene by itself, so the video shows the camera where you had it.
  - Cut parts out. Press **X** to cut a second out of the video at the playhead, then drag the cut or its ends on its lane, or set them in the inspector. Playback jumps over a cut and the export leaves it out. **Delete** removes the selected cut and puts its stretch back.
  - Change the speed. Press **R** to play two seconds twice as fast from the playhead, then drag the stretch or its ends on its lane, or set them in the inspector, and pick a rate from 0.25× to 8×. The preview and the export play the stretch at that rate, without sound. **Delete** removes the selected speed change.
  - Set the volume. **Volume** in the inspector's Audio panel, under **Mute**, sets how loud the video's sound is, from silent to as recorded, in the preview and in the export. A recording with system audio and the microphone also gets a slider for each, to balance them.
  - Blur or remove what is behind you. **Camera background** in the Camera panel keeps the camera picture as it is, blurs everything but you, or removes it so that only you stand in front of the screen.
  - Keep what you want and get out what you need. **Keep this project** in the inspector pins a project against the storage cleanup. The storage limit counts only the exported projects that cleanup may remove, so drafts never push one out, and it never removes the project you opened last. A project whose exported video is no longer where it was saved, or has been replaced by another file of the same name, is kept and listed with the drafts again. Each draft in Settings › Studio, and an editor that cannot show its project, can save the screen recording as an ordinary video.
  - Save a project, open it again, and delete it. **Save Project…** in the editor's Project menu and Project panel saves a copy as a folder you choose: the recordings, with a `.tinyclips` file beside them. Double-click that file, or use **Open Project…**, to open it in Studio on this Mac or another; it opens as a new draft and the folder is left as it was. **Open Recent** in the same menu lists your other projects, and **Delete Project…** removes a project and its recordings after asking. Exported videos and saved folders are never deleted. A recording kept as a draft is also listed in **Recent Captures** in the menu bar menu, as a Studio project, until it is exported.
  - The editor's buttons have icons. Split, Add Zoom, Cut, Speed, Start Here, and End Here above the timeline, and the add, suggest, delete, and reset buttons in the inspector, each show a symbol beside their name. A button that adds a zoom, a cut, or a speed change shows the same symbol as its panel on the rail.
  - Resize on the timeline. Every zoom, cut, and speed change has a handle at each end of its block: drag one to change where it starts or stops, and the pointer shows when you are over it. A block too narrow for handles gets them beside it once it is selected.
  - The inspector shows one panel at a time. A rail down its edge switches between Scene, Background, Screen, Camera, Zoom, Cut, Speed, Audio, and Project, and selecting or adding a zoom, a cut, a speed change, or a scene on the timeline, or dragging the camera in the preview, opens the panel that edits it.
  - Known limits: window recordings keep no click or cursor data, and the cursor is part of the screen layer.
- macOS General settings have a new **Confirm before closing editors with Esc** option, on by default, covering the screenshot editor, video trimmer, and GIF trimmer. Turn it off to close them with a single Esc press, which discards anything unsaved.

### Changed
- The Tiny Clips 2.0 launch video leads with Studio on macOS and Windows, combining animated layouts, a rendered-video preview, and privacy-safe recorded editor controls before recent capture features and the download screen.
- The macOS **Screenshot Region**, **Screenshot Screen**, and **Screenshot Window** shortcuts now use the same icons in Settings as in the capture picker.
- Pressing Esc in the macOS screenshot editor now asks before closing it, and warns when closing would discard a capture that has not been saved yet.
- Pressing Esc in the macOS video and GIF trimmers now asks before closing them too, and warns when closing would discard a recording that has not been saved yet or trim changes that have not been exported.
- macOS screenshot editor cropping is easier to find and control. The toolbar now has a labeled **Apply Crop** button, and choosing the Crop tool shows a Crop section in the sidebar with the selection size in pixels plus Apply Crop and Clear buttons.
- The macOS crop selection can now be adjusted instead of redrawn: drag any corner or edge handle to resize it (hold Shift on a corner to keep its shape), drag inside it to move it, hold Shift while drawing for a square, and click outside it to dismiss it. The pointer shows what a drag will do.
- In the macOS screenshot editor, Return applies the crop and Esc clears the selection before it offers to close the editor.
- The macOS crop selection can be positioned without a pointer. With the selection focused, the arrow keys move it one pixel (ten with Shift) and Option-arrow keys resize it; **Select All** in the Crop section starts from the whole image. VoiceOver reads the selection's size and position and offers actions to move and resize it.
- Applying a crop in the macOS screenshot editor can now be undone and redone, restoring the uncropped image together with its annotations.
- A crop selection in the macOS screenshot editor now only changes the image once it is applied, matching Windows. Save, Copy, and the output size ignore an unapplied selection, and switching tools clears it.

### Fixed
- Fixed Swift 6 concurrency warnings in the macOS capture, save, and video overlay paths, including weak-capture issues and `AVVideoCompositing` protocol compatibility.
- Resolved macOS build warnings for thumbnail generation, recording callbacks, audio mixdown, video overlays, StoreKit, and settings.
- Fixed macOS video recordings made with both system audio and the microphone being saved with two audio tracks, which players that play only the first one (browsers, VLC, Windows players) played without the voice. Saved videos now have one audio track with both sounds in it, and the video trimmer no longer drops the microphone when it exports such a recording.
- Fixed the macOS video trimmer doing nothing when an export failed. It now says what went wrong, and the original recording is kept.
- Fixed Esc doing nothing in the macOS screenshot editor unless one of its controls had keyboard focus. Esc now closes the editor it is pressed in without quitting Tiny Clips.
- Fixed Esc closing the macOS screenshot editor while typing in one of its text fields, such as the custom emoji field. Esc now leaves the field, and a second press closes the editor.
- Fixed Command-W doing nothing in macOS Tiny Clips windows because the File menu had no Close item. Close is back in the File menu, and in the screenshot editor it still asks before discarding unsaved changes.
- Fixed the macOS screenshot editor staying open after confirming **Delete Screenshot** or **Discard Changes**; the editor now closes as soon as the confirmation is accepted.
- Fixed the macOS screenshot editor silently cropping saved and copied images to a selection that was no longer visible after switching to another tool.
- Fixed crop selection drags in the macOS screenshot editor filling the undo history and leaving the editor marked as changed after the selection was removed.

## v1.8.0.0-mac - 2026-09-28

### Added
- macOS video settings now offer a Video codec picker with H.264 and H.265 / HEVC, falling back to H.264 with a user-visible notice when HEVC cannot be created.
- macOS video recording now has an Audio offset setting to delay or advance both system and microphone audio by up to 500 ms for A/V synchronization.
- macOS screenshots can now be saved as WebP from the default format setting or screenshot editor, with adjustable compression quality.
- macOS video and GIF trimmers now offer a confirmed Delete action that permanently deletes the recording, removes it from Recent Captures, and closes the trimmer immediately so nothing is saved.
- macOS screenshot editor now offers a confirmed Delete Screenshot action in its toolbar and File menu, including a clear warning when unsaved edits will be discarded.
- macOS screenshot editor now lets you click the output resolution to set a 10%–100% scale for copied and saved images.

### Fixed
- macOS now makes TinyClips available in Command-Tab while screenshot editor windows are open, then returns to menu-bar-only mode after the last editor closes when the Dock preference is disabled.
- macOS screenshot editor Copy toolbar action now advertises the native ⌘C shortcut for copying the edited image.
- Updated the Homebrew cask for Homebrew 7 compatibility, removing the deprecated `postflight` warning during installation and upgrades.

### Added
- **Recent Captures menu shows thumbnails.** The menu bar's "Recent Captures" submenu now shows a
  small poster thumbnail (a frame for videos, the image itself for screenshots/GIFs) next to each
  of the latest 5 captures instead of only a filename, matching the Windows tray behavior.

## v1.7.5-mac - 2026-08-27

### Added
- Screenshot editor gains an **Emoji** tool. Pick a recent or common emoji, type or paste one, or open the macOS emoji picker (Control-Command-Space) right from the inspector, click to drop a sticker, then use the Move tool to drag it, resize it from any corner (aspect-locked about its center), and rotate it with the new grip above the sticker — hold Shift to snap to 15° steps. A rotation slider in the inspector offers precise control, and stickers export with their rotation baked into the saved image. The editor's tool sidebar also opens wider by default.
- **Rotate more annotations.** Text, rectangles, circles, and freehand drawings now show the same rotation grip when selected with the Move tool (Shift snaps to 15°); text and shapes also get the inspector rotation slider. Rotated shapes and text resize uniformly about their center, and every rotation is baked into the exported image.
- **Clips Manager details pane (macOS).** A persistent inspector on the right (toggle with the ⓘ toolbar button or ⌥⌘I) replaces the Details sheet. Click a clip to show it: a large preview (inline video player for recordings, rendered image for screenshots/GIFs), Edit/Trim · Copy · Share · Show actions, favorite and a More menu (upload, copy link, delete), an editor for name, tags, notes and collection with Save/Revert, the upload link, and file facts (type, captured, size, dimensions, duration, location). The selected clip is outlined in the grid and highlighted in the list; the pane's visibility is remembered.
- Smart Collections in the Clips Manager sidebar now show live counts, and the window subtitle reports "N clips" or "N of M clips" while filtering.

### Changed
- **Clips Manager UI review.** Double-clicking a clip now opens the editor/trimmer (Show in Finder stays on hover and in the context menu); the empty state distinguishes "No clips yet" (with Open Save Folder) from "No clips match your filters" (with Clear Filters); the Clear Filters toolbar button also resets search, collection and smart-collection selections; the sidebar is wider (170–280 pt) so section titles and counts don't truncate; video thumbnails are generated at 2× for Retina displays; search placeholder explains what is searched.
- macOS screenshot editor now supports the standard ⌘W shortcut (File > Close) to close the Edit Screenshot window, with the same unsaved-changes confirmation you get when pressing Escape. The restored Close menu item also works for other app windows such as the Clips Manager.
### Fixed
- Fixed macOS screenshot editor keyboard commands while the custom emoji field is focused, so Cut, Copy, Paste, Undo, and Redo target the field instead of the annotation canvas.
- Fixed macOS "Window" screenshot mode not highlighting or capturing windows on secondary displays. The picker overlay on each non-primary display was offset twice, so it never covered that display and clicks fell through to the app underneath.

## v1.7.1.0-mac - 2026-08-24

### Added
- macOS adds dedicated Screenshot Region (⌃⌥⌘1) and Screenshot Window (⌃⌥⌘2) global hotkeys that skip the capture picker and go straight to region or window selection, similar to macOS's built-in ⇧⌘4 shortcuts. Rebind or clear them anytime in Settings > Shortcuts.

### Fixed
- Fixed macOS screenshot editor exports showing a light hairline around the screenshot card when centered in a preset frame (for example 16:9 or 9:16) with an odd amount of leftover space. The card origin could land on a half pixel, anti-aliasing its edge; on a transparent background exported as JPEG that edge flattened to a visible line. Export layouts are now snapped to whole pixels while the live preview keeps fractional geometry.

## v1.6.1-mac - 2026-08-18

### Fixed
- Fixed macOS region screenshots being slightly soft. ScreenCaptureKit resamples the frame when cropping via `sourceRect`, even when the crop is pixel-aligned, so region screenshots now capture the display at native resolution and crop losslessly instead. This also applies to Copy Text from Region.
- Fixed macOS region selections being cropped on fractional pixel boundaries, so saved dimensions now match the size shown while dragging. Window screenshots and capture buffers are also sized from ScreenCaptureKit's own point-to-pixel ratio rather than `NSScreen.backingScaleFactor`.

## v1.6.0-mac - 2026-08-13

### Changed
- The macOS screenshot editor now supports 25%–400% fit-relative zoom with accessible controls, percentage presets, Command shortcuts, focal-point pinch or Command-wheel zoom, scrollbars, trackpad panning, and Space-drag navigation without changing exported image pixels.
- The macOS screenshot editor now uses a labeled 3×3 image-alignment grid with every export frame placement combination directly selectable.
- macOS now persists the concrete per-type capture folder defaults, so custom-folder settings are populated with Pictures/TinyClips or Movies/TinyClips before a folder is selected.
- macOS capture folders now default to Pictures/TinyClips for screenshots and Movies/TinyClips for videos and GIFs. Turning off "Use default folders" reveals separate folders for screenshots, videos, and GIFs.
- macOS teleprompter preview now starts only on demand with a reliable Start/Stop control, a speed slider that supports 0–100 pt/s in 1 pt/s increments with a larger interaction target, small/medium/large text-size and panel-height presets, and plain-text transcript file loading up to 1 MB.
- Updated macOS in-app Terms of Use links to open Apple's Standard EULA directly.
- macOS capture settings now offer matching before/after picker controls for screenshots, video recordings, and GIF recordings.
- macOS multi-monitor capture settings now let you choose to ask every time, capture the display under the cursor, or capture the main display.
- macOS and Windows CI workflows now always report a successful check when their platform-specific files are unchanged, while skipping the unnecessary build work.
- macOS Video and GIF settings now let you disable the default behavior that keeps the display awake while recording.

### Fixed
- Fixed macOS screenshot editor crops to apply immediately and rebase the annotation canvas, so annotations added after cropping retain their intended position and size. Applying a crop now flattens existing annotations into the image, matching Windows.
- Fixed macOS scrolling capture stitching duplicated rows of content by aligning frames with per-row signatures at single-pixel resolution and preferring the smallest matching scroll distance, which also handles slow scrolls and repeating layouts such as card lists.
- Fixed the macOS scrolling capture not showing the red region outline while it records.
- Fixed macOS scrolling capture running out of memory on modest regions by stitching frames incrementally, and guardrails now stop and save the panorama captured so far instead of discarding it.
- Fixed the macOS scrolling capture control panel to match the other capture bars, with a live frame count and enough room for its status text.
- Fixed the macOS teleprompter settings preview blocking its Stop button and other controls while the transcript scrolls, and ensured scrolling stops when leaving Teleprompter settings.
- Fixed the macOS teleprompter preview viewport height and VoiceOver scrolling-status announcement.
- Fixed the macOS and Windows settings sidebars to keep Video and Teleprompter as separate entries, cleaned up the Support label wording, and prevented the screenshot editor’s Horizontal/Vertical alignment labels from being clipped when the window is narrow.
- Fixed macOS capture actions staying disabled after canceling a capture picker, target selection, or recording setup, and after a pre-capture countdown completes.
- Fixed macOS recordings that capture no frames leaving zero-byte MP4 artifacts.
- Fixed the macOS video trimmer so preview playback stops immediately when saving or closing the trimmer.
- Fixed macOS launching a second Tiny Clips process by activating the existing instance instead of duplicating the menu-bar app and global hotkeys.
- Fixed macOS recording writer failures caused by invalid or non-increasing screen, system-audio, microphone, or webcam presentation timestamps.
- Fixed macOS video and GIF recordings allowing the display to idle-sleep or start the screen saver during capture.
- Fixed macOS screenshot editor text annotations previewing larger than copied or saved images when background padding changes the displayed screenshot scale.
- Fixed macOS shortcut changes silently accepting unavailable or conflicting global hotkeys; Settings now validates conflicts and keeps the prior working shortcut when registration fails.
- Fixed macOS video and GIF recordings leaving capture controls active after ScreenCaptureKit unexpectedly stops a stream; recordings now save available partial frames and explain how to recover.

### Added
- Added macOS vertical scrolling capture for selected regions, with bounded ScreenCaptureKit sampling, duplicate-frame rejection, automatic stitching, keyboard stop/cancel controls, and existing screenshot editor/save integration.
- Added deterministic macOS unit-test coverage for capture and Retina coordinate math, recording pause timelines, settings and hotkeys, save-file naming, and capture analytics.
- Added a macOS teleprompter overlay for video recordings: configure it from the dedicated Settings → Video → Teleprompter screen, preview the selected scroll speed, and read from an auto-scrolling, draggable, never-captured panel with a remembered position.
- Added macOS OCR region capture to recognize selected screen text and copy it to the clipboard.
- Video recording controls now offer session-only microphone and system-audio mute buttons for sources that started with the recording.
- macOS microphone recording now applies a default-on soft-knee limiter that prevents loud peaks from hard-clipping before AAC encoding.
- macOS video recording now supports Continuity Camera devices and optional wind-noise removal for supported microphones.
- macOS General settings now support separate screenshot and video/GIF save folders while preserving the shared folder as a fallback.
- macOS screenshot editor exports now offer Original, 1:1, 4:3, 16:9, 3:4, and 9:16 frames plus horizontal and vertical alignment, with image pixels and annotations preserved without stretching.
- macOS screenshot clipboard copies now publish both PNG and TIFF image representations for wider app compatibility.

## v1.5.4-mac - 2026-07-26

### Added
- Added menu-bar shortcuts for opening capture folders and reopening the 10 most recent screenshots, videos, and GIFs in their editor or trimmer.
- Added four-corner resize handles to selected screenshot annotations while preserving move dragging and arrow/line endpoint editing.

### Fixed
- Fixed the macOS screenshot picker reopening before the screenshot editor is closed.

## v1.5.3-mac - 2026-07-25

### Added
- Added a live webcam preview before and during macOS video recording; drag it between corners and the exported video preserves each position change.
- Added a new macOS Settings → Analytics view that tracks daily screenshot, video, and GIF capture counts locally, shows rolling 7-day or 30-day bar charts, and lets you reset the stored history.
- Extended macOS capture analytics with lifetime (all-time) totals per capture type, a per-type series toggle to show/hide screenshots/videos/GIFs on the chart, hover tooltips with exact daily counts, a "busiest day of week" and "most active hour" insights breakdown, and Copy Summary / Share buttons for a quick text summary of your capture activity.
- Added a **Remove audio** option to the macOS video trimmer so exports can deliberately omit the audio track while preserving audio by default.
- Added polished countdown fades plus pause, resume, restart, discard, and stop controls to the macOS recording overlay.
- Added a cross-platform in-app **File a Bug…** flow: macOS menu bar + Settings → About and Windows tray popup + Settings → About now open a quick two-field bug form (title + what happened) and launch a pre-filled GitHub issue using a new lightweight quick bug template.

### Fixed
- Removed the macOS New Window command for Tiny Clips windows and wired the video/GIF trimmers' existing frame-copy action into Edit → Copy and Command-C.
- Fixed macOS screenshot editor Edit menu commands so Undo, Redo, Copy, and Clear Annotations are available from the standard menu and invoke the canvas actions.
- Fixed macOS capture workflows from leaving unmanaged temporary files behind; stale TinyClips files, including webcam companions, are now cleared after 24 hours, failed video overlay outputs are removed, and Settings → General → Advanced provides controls to open or purge the TinyClips temp folder.
- Fixed the macOS Settings → Analytics view freezing with "Publishing changes from within view updates is not allowed" faults, caused by the analytics history being pruned (and its published state reassigned) while the view was rendering. Pruning now runs only at launch and when a capture is recorded.
- Fixed the macOS pre-capture countdown number transition so each tick now animates smoothly instead of rebuilding the SwiftUI hosting view every second (which prevented the numeric text transition from running).
- Fixed macOS screenshot editor exports so curved arrows keep their preview-aligned curve direction and position when background padding is applied.
- Fixed canceling a pre-recording countdown with the stop hotkey leaving the region indicator on screen.

### Improved
- Added a "Download the Latest Version" link to the macOS Settings → About section (Direct Download builds) so that when the in-app Sparkle update check fails with "An error occurred in retrieving update information", users always have a reliable path to update by downloading the newest release directly from GitHub.
- Moved the macOS branding overlay toggle into a new Settings → Branding section to match the Windows settings organization.
- Screenshot editor saves now use a document-style flow on macOS: Save overwrites the current file, Save As creates a new file, Open Folder reveals the active save destination, and Close dismisses the editor without forcing an export.
- macOS Settings → About now detects when a direct-download build is running outside the Applications folder and gently points users there first, reducing the extra permission prompts Sparkle may need during updates.
- The macOS menu-bar **Check for Updates…** command now opens Settings directly to **About** first, so direct-download builds outside Applications see the smoother-update guidance before Sparkle prompts for extra permission.
- Added SF Symbol icons to each action in the macOS menu bar menu so capture and app commands are easier to scan at a glance.
- macOS screenshot editor image-corner and shadow controls now apply to the actual screenshot content instead of the padded export background, matching the editor preview and saved output.
- macOS screenshot editor color controls (stroke, fill, text, number badge, and background) now show common preset color swatches first with a **Custom…** option that opens the full native color picker, so picking a common color is a single click while full precision stays available.
- macOS screenshot editor color controls are now compact dropdowns that preview the current color and its name; the shape **Fill** control adds a **None** option so rectangles and circles can be left unfilled.

## v1.5.1-mac - 2026-07-03

### Improved
- Screenshot editor background settings now apply the corner-radius control to the screenshot content itself (not just the background frame), so rounded image corners are reflected in both preview and exported files.

## v1.5.0-mac - 2026-06-30

### Changed
- **macOS in-app purchase model:** Refactored from feature-gated Pro subscription to all-features-free model with optional Pro "tip" support. All previously Pro-only features (batch actions, clip organization/tagging, editing, mouse click effects, Uploadcare uploads) are now available to all users. Users can optionally tip via monthly/yearly subscription or one-time Pro purchase to show their support; Pro supporters see a "Pro Supporter" badge in settings. This emphasizes the app-first experience while allowing users to contribute.
- **macOS Pro gating removed:** Removed Pro checks from mouse clicks settings, video/GIF settings sections, Clips Manager toolbar buttons (Select/Settings), Clips Manager content editing, and start recording panel mouse click toggle. Renamed `StoreService.isPro` to `hasProTip` to reflect badge-only status.

### Added
- Added a capture-device catalog layer for macOS that now includes webcam discovery (built-in wide-angle, external, Continuity Camera, and Desk View where available) with stable IDs, user-friendly stable sorting, and reusable connect/disconnect/interruption notification hooks.
- Added macOS webcam setup controls in recording start and video settings (enable toggle, device picker, shape/corner/size presets), plus start-panel plumbing so webcam selections flow into the video capture start path. Enabling webcam now auto-enables microphone by default (still manually overridable).
- Added macOS export compositing support for recorded webcam artifacts, including corner placement, size presets, and shape masking (circle, rounded rectangle, rectangle) merged into the existing video post-processing pipeline alongside branding overlays.
- Added macOS Finder "Open With Tiny Clips" support for image files so opening PNG/JPG/JPEG (plus HEIC/WebP when decodable by the current macOS runtime) launches directly into the screenshot editor.

### Improved
- macOS now requests microphone and camera permission the moment you enable the mic or webcam in the start recording panel (and pre-warms them for already-enabled inputs), so the system prompt no longer interrupts the countdown or delays capture. If access was previously denied, the app opens the relevant System Settings pane and automatically re-enables the toggle once you return with permission granted.
- Streamlined the macOS start recording panel by placing the microphone picker next to the mic toggle and moving webcam device/shape/corner/size choices into a compact settings popup.
- Moved the macOS video recording time-limit picker to the initial capture picker next to the countdown control.
- Reorganized macOS Video settings into clearer groups (Video Quality, Audio, Webcam Overlay, and Effects), and made webcam shape/corner/size settings configurable without first enabling the webcam overlay toggle.

### Fixed
- Fixed macOS webcam overlay audio sync: the webcam track is now aligned to the screen/audio timeline using each source's first-frame timestamp, correcting drift caused by camera warm-up delivering its first frame later than ScreenCaptureKit. The leading screen-only/silent segment recorded while the camera and microphone warm up is now trimmed so the exported clip begins once everything is rolling.
- Fixed macOS webcam overlay exports so circular overlays keep a square crop instead of stretching the camera aspect ratio, and so the webcam track is clipped instead of the screen recording track.

## v1.4.1.0 - 2026-06-08

### Improved
- Reorganized the repository so the macOS Xcode project lives under `mac/` (alongside the existing `windows/` WinUI port); updated CI/CD workflows, VS Code tasks, validation hooks, and documentation accordingly. History preserved via `git mv`.
- Redesigned the screenshot editor with a left flyout for tools, style/background controls, and export actions; added configurable canvas padding/background options and curved arrow styles.

### Added
- "Captured on Tiny Clips" branding overlay: a global setting (off by default) that burns a semi-transparent watermark into the bottom-right corner of screenshots, video recordings, and GIFs.
- Recommendation link for installing ClickLight was added to mouse click settings for enhanced click animation visuals.
- **Windows (WinUI 3) port — Phase 1 capture core:** native system-tray app with screenshot and drag-to-select region capture, hardware-accelerated H.264 MP4 video recording, animated GIF recording, app-wide global hotkeys (Ctrl+Shift+5/6/7), pre-capture countdown, save toast notifications, and a Fluent Settings window. Plus winget packaging templates and a packaging guide.

### Fixed
- Start recording panel now falls back to the system default microphone when the previously selected device is no longer connected, and clears the stale saved selection.
- Video trimmer "Save Without Trimming" and "Save Trimmed" actions now route through `CaptureManager`'s completion callback, ensuring consistent post-save handling (notifications, Finder reveal, uploads). The trimmed export callback is dispatched on the main queue for AppKit safety.
- GIF trimmer "Save Trimmed" now routes through `CaptureManager`'s completion callback instead of calling `SaveService` directly, preventing duplicate save notifications/uploads when the GIF was already saved immediately.

## v1.4.0.3 - 2026-05-27

### Added
- Release pipeline automation for Homebrew cask version and SHA updates.

## v1.4.0.2 - 2026-05-23

### Added
- Video recording start controls now include a time-limit picker (default: Unlimited) that can automatically stop recording after the selected number of minutes.
- Homebrew cask support with release pipeline automation to keep `Casks/tiny-clips.rb` version and SHA in sync on each tagged release.

## v1.4.0.1 - 2026-05-17

### Fixed
- Keyboard overlay processing now emits staged progress updates to the processing indicator window.
- Modernized AVFoundation APIs in mouse click overlay processor: replaced deprecated `tracks(withMediaType:)`, property access, and `exportAsynchronously` with async/await equivalents (`loadTracks`, `load(.duration)`, etc.).
- Deprecated AVAssetImageGenerator API in video trimmer window updated to use `generateCGImageAsynchronously(for:)`.
- Eliminated unused result warnings in trimmer frame-save operations.
- Resolved "will never be executed" warning in StartRecordingPanel by moving target-conditional logic into compile-time branches.

## v1.4.0 - 2026-05-17

### Fixed
- Window video and GIF recording now use the selected window bounds with the existing region recording path.
- Processing indicator after recording stops now reliably appears and animates. Replaced the custom spinner (which failed to animate in borderless `NSPanel` + `NSHostingView`) with the system `ProgressView`. Added a spring fade-in entrance and a smooth window-level fade-in via `NSAnimationContext`.
- Eliminated the blank gap between the processing indicator dismissing and the trimmer window appearing by moving `dismissProcessingIndicator()` to after `showTrimmer`/`showGifTrimmer` is called.

## v1.3.4 - 2026-04-05

### Improved
- Redaction blur handling and performance optimizations.
- Rename of blur-related properties and methods for pixelation functionality clarity.

## v1.3.3 - 2026-04-05

### Added
- Guidelines for capture-time window and panel conventions in documentation.
- Redaction blur presets and blur strength control in ScreenshotEditorView.
- Dynamic color and size controls for annotations in ScreenshotEditorView.
- Enhanced number text color controls in ScreenshotEditorView.

### Improved
- Project guidelines for clarity and consistency in architecture and conventions.
- Purchase restoration alert display.
- Shortcut display in GuideWindow.

### Fixed
- Missing comma in points array for arrow and line tools in EditorViewModel.

## v1.3.2 - 2026-04-04

### Added
- VoiceOver capture announcements for screenshot, video, and GIF lifecycle events providing spoken feedback for capture start, recording stop, save success, and save errors.

## v1.3.1 - 2026-03-28

### Improved
- Increased default width of screenshot editor window for better usability and editing space.

## v1.3.0 - 2026-03-28

### Added
- Require changelog update hook to enforce changelog entries on each commit.
- Independent "show capture picker" settings for each capture type (screenshot, video, GIF).
- Number annotation tool to screenshot editor for adding numbered callouts.
- Customizable keyboard shortcuts for capture actions.
- Fill color option to image editor rectangle and circle shapes.
- Privacy Policy and Terms of Use links in About section of Settings.

### Improved
- Encapsulated countdown properties in CapturePickerState for better state management.
- Extracted number tool constants and improved export path font alignment in code review.
- App Store metadata and legal links for compliance.

### Fixed
- Ambiguous EventModifiers by qualifying as SwiftUI.EventModifiers.
- Settings window now opens before checkForUpdates from menu bar to prevent Sparkle "Update failed" error.

## v0.0.23 - 2026-03-17

### Improved
- RegionIndicatorView now has cleaner appearance with background removed.

## v0.0.22 - 2026-03-17

### Added
- CONTRIBUTING.md guide for new contributors.

### Fixed
- Button out of frame on first setup.
- True pixelation for redact tool so content is fully obscured.

## v0.0.21 - 2026-03-09

### Improved
- Refactored video recording and clips manager logic for improved state persistence and microphone handling.
- Enhanced microphone state management and recording flow coordination.
- Updated UI settings for better user experience in recording panels.
- Improved copilot instructions documentation.

## v0.0.20 - 2026-03-09

### Added
- Microphone selection and status indicator in audio recording settings.
- Automatic update checks with enhanced release notes in appcast.

### Improved
- Refactored settings window activation logic for improved reliability and behavior when opening from menu bar.
- Refactored CaptureManager methods to streamline recording flow and prepare for new capture requests.
- Audio capture handling with improved microphone functionality and adjustable capture thresholds.
- UI styling enhancements in StartRecordingPanel and StopRecordingPanel for improved appearance.

### Fixed
- Microphone capture robustness improvements addressing interruption handling.

## v0.0.19 - 2026-03-08

### Added
- Subscription management and restore purchase functionality.
- Clips Manager with Uploadcare integration for user uploads.
- Smart default file naming templates with live preview.
- Option to include TinyClips windows in captures.
- Collapsible sidebar toggle in Clips Manager.
- Sidebar filters and tag management in Clips Manager.
- Accessibility enhancements across various views, including keyboard shortcuts and hints.
- Help text and improved issue reporting template in settings.
- Enhanced clipboard options in CaptureSettings.

### Improved
- Dimension display in RegionSelectionView to include both point and pixel values for clarity.
- Capture region handling with pixelWidth and pixelHeight properties for accuracy.
- DPI settings with scaleFactor parameter in saveImage function.
- Pixel dimension calculations for capture region settings in trimmer views.
- Clips Manager UI with collapsible sidebar and improved grid layout stability.
- Settings sections organization and layout improvements.
- Image capture and display logic in ScreenshotCapture and RegionIndicatorPanel.

### Fixed
- Save notifications are now always presented with Finder open on click.
- Grid cell overlap issues in Clips Manager.
- Sidebar toggle no longer shifts with split view state.
- Grid thumbnail overlap issues in Clips Manager.

## v0.0.14 - 2026-02-17

### Added
- Multi-monitor support for region selection and full-screen capture.
- Display picker UI for selecting target screen on multi-monitor setups (full-screen capture mode).
- "Always capture main display" setting in General preferences to bypass display picker if desired.
- Global hotkey functionality for screenshot, video, and GIF recording.

### Improved
- Fixed region selection overlay rendering on secondary displays through corrected coordinate space initialization.
- Enhanced window focus and activation for improved multi-screen usability.
- Improved event handling for escape key cancellation in display picker and region selector.
- Better window management with centralized activation logic.

### Fixed
- Region selection now works correctly on secondary displays.
- Escape key handling in display picker and region selector on menu bar app context.

## v0.0.13 - 2026-02-16

### Added
- Speed control for GIF and video trimming with multiple speed options (0.5x, 0.75x, 1x, 1.1x, 1.25x, 1.5x, 2x).
- Immediate save setting for screenshots and GIFs with option to skip editor.
- Saving state and progress overlay to GIF and screenshot editors.

### Improved
- Enhanced screenshot and GIF saving options with better editor toggle controls.
- GIF and video trimmer speed options and playback speed handling.
- Image rendering and scaling in EditorViewModel for better visual fidelity.
- Trimmer window frame width adjustments for better usability.

### Changed
- Default screenshot format changed from PNG to JPEG for faster saves.

## v0.0.12 - 2026-02-15

### Added
- Full-screen capture override by holding Option when starting Screenshot, Video, or GIF capture.
- New Guide window from the menu bar with usage help and shortcut documentation.

### Improved
- Menu bar capture labels now update live while Option is held to clearly indicate full-screen capture mode.
- Guide UI refreshed with segmented sections, improved spacing, and clearer content grouping.
- Guide window sizing refined to reduce excessive vertical space.
- Video and GIF trimmer windows are now resizable for larger capture regions.

### Fixed
- Removed fixed-size constraints from Video and GIF trimmer views so window resizing works correctly.

## v0.0.11 - 2026-02-15

### Added
- First-run onboarding wizard for permissions setup.
- Save notification preference in settings (default off).
- Reset all settings to defaults option for easier testing.

### Improved
- Onboarding welcome screen visuals with app icon and clearer guidance.
- Screen Recording step now includes explicit restart guidance.
- Added dedicated re-check action for Screen Recording permission status.

### Fixed
- Avoided potential QoS priority inversion in permission checking.
- Prevented duplicate popups during Screen Recording permission requests.
- Only mark onboarding complete when user explicitly finishes or dismisses.

### Maintenance
- Updated appcast for release metadata.

## v0.0.10 - 2026-02-14

### Added
- Mac App Store variant (`TinyClipsMAS`) from the same codebase.
- App Store-related documentation and project setup guidance.

### Improved
- Editor image handling and output flow refinements.
- Video trimming and timeline behavior improvements.
- Better main-thread handling around file panels and UI operations.

### Fixed
- Added `ITSAppUsesNonExemptEncryption` where required.
- Corrected plist path/signing-related project configuration issues.

### Maintenance
- Removed obsolete CI workflows and refreshed docs.

## v0.0.9 - 2026-02-14

### Added
- Countdown before Video and GIF recording.
- Release workflow step to generate changelog content.

### Improved
- Screenshot editor bottom bar layout and organization.

## v0.0.8 - 2026-02-13

### Added
- Screenshot format selection (PNG/JPEG), scale, and JPEG quality settings.
- Additional entitlement updates to support distribution/security requirements.

### Maintenance
- Updated appcast for release metadata.
