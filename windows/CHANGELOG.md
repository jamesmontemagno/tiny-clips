# Changelog — Tiny Clips for Windows

All notable changes to the Windows (WinUI 3) port are documented here. The macOS app has its
own `CHANGELOG.md` at the repository root.

## [Unreleased]

### Added
- **Studio drag guide:** While you drag the start or end of an annotation, cut, zoom, speed change, scene, silence, highlight or narration clip, or a trim handle, a vertical line marks that edge through every timeline row and the trim bar. Line it up with the waveform or other blocks. Narration and music rows show the line at the same moment in the finished video. Moving a whole block shows the line at its start. (#932)

### Fixed
- The tray icon's **Show** or **Hide** setting in Windows taskbar settings now carries over to future updates. After updating to this version, set it once more. (#935)

## [v3.1.0-windows] - 2027-01-01

### Internal
- The screenshot editor shares its geometry, history, color palettes and sensitive-text rules with the mobile photo editor. Windows keeps its Win2D renderer, existing presets, editing behavior and Agent APIs.

### Added
- **Diagnostic reporting:** In Settings → About, turn off **Send diagnostic reports** to stop Sentry reporting. Reports include error types and codes, stack traces, the step of a recording or Studio export that failed, app and OS versions, and sampled time until Tiny Clips is ready to use, not error messages, file paths, captures, or account and device IDs. Sentry is configured not to store client IPs in events. Direct (including WinGet), Store, and nightly builds upload x64 and ARM64 PDBs for symbolication before distribution.
- **Duplicate screenshot annotations:** Select a mark and choose **Duplicate** beside **Delete**, or press **Ctrl+D**. The copy preserves the original appearance, takes the next number for numbered badges, and can be undone in one step. Spotlight remains limited to one per screenshot.
- **Spotlight** in the screenshot editor and Studio draws the eye to one area: drag a rectangle or ellipse (hold Shift for a square or circle) and everything outside it is dimmed. Choose the shape, tint color and opacity (black at 60% to start) in the inspector, and turn off **Include background** to dim only the screenshot or the screen and camera while a decorative background or border stays bright. Arrows, text and other markup stay bright above it, and lenses still magnify the undimmed picture. A screenshot has one spotlight; in Studio, spotlights on a clip can follow one another but not overlap in time. It is not a redaction. Agents can add one with `editor.annotate` and `studio.project.edit`.
- **Image annotations:** Add a file, clipboard image or fresh screenshot to the screenshot editor. Move, resize and rotate it, or hold Shift while resizing to restore its original proportions. Screenshot Styles remember image opacity, rounded corners and drop shadow settings. Repeated placements of the same source share graphics memory during export.
- **Language preview:** choose System or a preferred interface language in General settings, then quit and reopen Tiny Clips. Spanish, French, German, Brazilian Portuguese, Italian, Japanese, Simplified Chinese and Korean are in progress; some screens still use English.
- **Add music in Studio:** In **Audio**, choose **Add music** to play a song under the whole video. Each new song starts where the last one ends, so two 5-minute songs fill a 10-minute video. Every track sits on a **Music** row where you can move, trim, mute or remove it, and **Audio** sets its volume (25% to start), fade in and fade out, or replaces its file. Volume updates the mix as you drag, and each drag is one undo step. Overlapping faded tracks crossfade, and finished captions ask for review after a volume or fade change. Step exports leave music out, and agents don't see it. Earlier versions play music as narration without fades.
- **Close all screenshot editors** in the editor's **More** menu, or Ctrl+Shift+W, closes every open screenshot editor, oldest first. An editor with unsaved edits or an unsaved screenshot comes forward and asks with its usual discard prompt; **Keep editing** stops and leaves it and the rest open. Editors that are saving, busy, or still opening stay open. Agents can list screenshot editors with `editor.list` and close only those with nothing to lose with `editor.closeAll`, as on macOS. (#879)

### Changed
- Set the Windows app version to 3.1.0 and the direct and Store package versions to 3.1.0.0.
- Windows nightly release notes now instruct you to download and open the App Installer file instead of using a protocol disabled by default. (#897)
- **Agent Control setup:** Settings now explains that you can ask your agent to pair and approve its request in Tiny Clips, and that manual MCP setups can add `"--toolsets", "essentials"` to give the agent fewer tools. The manual MCP card no longer says workflow Skills need the plugin, because the MCP server now offers them to agents that support MCP Skills. These notes describe the next Agent release.
- Studio's Audio inspector groups **Narration** and **Music…** under **Add**, with **Select track** below once tracks exist. The music picker opens without first saving or locking the project. After you choose a narration or music file, its progress and **Cancel** appear right under **Add** instead of in a floating card.
- **New 3D app icon:** The extruded focus-bracket icon from the Tiny Clips 3 launch video replaces the flat icon on Start, the taskbar, tiles, the splash screen, the Store listing, and app windows. Sizes of 32 px and smaller and the tray icon stay flat so they remain sharp. Insiders builds get a green 3D icon. Regenerate the icons with `python shared/app_icons.py`, which replaces `windows/tools/generate-icons.py`.
- The Studio Highlights lane starts hidden. Use the highlighter button in the top toolbar to show or hide it without changing your highlights.
- **Print Screen shortcuts:** You can bind Screenshot or any other shortcut to Print Screen on its own, or with Ctrl, Alt, Shift, or Win. Press the key in the recorder or choose **Use Print Screen**. The recorder can link you to Windows keyboard settings if you need to stop Print Screen from opening Snipping Tool. (#889)
- **Rate Tiny Clips** leaves the tray once the Microsoft Store confirms you submitted a review, from either the tray button or the automatic prompt. It stays if you close the review without submitting.
- The capture picker and recording setup panel reopen where you last dragged them, on any monitor, until you quit Tiny Clips. Screenshot and recording pickers keep separate spots, as do screen and camera-only setup. They resize for that monitor's scaling and stay fully on screen. If that monitor is gone, they open in their usual place.
- Recording controls stay where you drag them. Video, GIF, and Studio screen recordings reuse the spot when you restart or start a new take, and camera-only takes remember their own spot. The spot lasts until you quit Tiny Clips. Without a drag, the controls open in their usual place. After a resolution, scaling, or taskbar change, or after displays are rearranged, the controls go back to the same place on their display and stay fully visible. If that display is disconnected, they use their usual place. They also refit when displays change during a recording, stay out of the capture, and still make room for the teleprompter. (#878)

### Fixed
- Adjacent narration and music clips in Studio no longer jump to a separate row because of tiny timing rounding errors. Clips that actually overlap still use separate rows. (#915)
- Windows startup timings retain the trace metadata Sentry requires while stripping private context.
- Windows diagnostic reports wait briefly to send fatal crashes and preserve OS version metadata. Startup timing waits for the tray icon to register, and recording diagnostics exclude wrapped device permission denials.
- After changing a selected emoji in the screenshot editor, the next sticker uses the emoji shown in the picker.
- Studio no longer shows Style presets, Fill color, or the ineffective Size slider for image and video overlays. Use Width to resize them without stretching.
- Agent Control setup commands wrap below their instructions so long commands no longer squeeze the text on the left.
- Studio blur and pixelate redactions no longer flicker or show ghost annotations during zooms.
- A magnifier over a blur or pixelate redaction now shows the blurred or pixelated pixels instead of a black block, in the screenshot editor and Studio. Overlapping effects respect solid covers, and Studio magnifiers protect rotated redaction edges.
- The screenshot editor's magnifier keeps updating its contents while you drag it, including when it crosses a redaction.
- Moving a redaction no longer makes nearby magnifiers flicker. Affected magnifiers pause until you release the redaction.
- Capture pickers and trimmers now open in every supported language. Studio's Esc confirmation uses the selected interface language.
- The capture picker and recording setup panels resize when dragged between monitors with different scaling, so their controls aren't cut off.

## [v3.0.0-windows] - 2026-12-27

### Added
- **Custom gradients in screenshots and Studio:** Pick two colors for shape outlines, arrows, and lines, and a separate pair for the inside of a closed shape. Start from Lagoon, Berry, or Sunrise, then choose **Edit gradient** to change or swap the colors or set a clockwise angle. Auto follows the shape diagonal or runs from tail to tip. Both gradients work in saved styles, **New from Screenshot Style**, and Agent edits.
- **Studio annotations:** Bend an arrow with its middle handle or the Curve slider. Try three gradients and two outlined presets alongside the solid colors. All new shapes start with equal sides, including squares and circles, even on portrait or zoomed recordings. Rotation shows degrees, caption imports and exports share a **Subtitles** menu, and the timeline button is now **Zoom**.
- **Voice cleanup in Studio** adds **Reduce noise** and **Level voice** to the Sound inspector for microphone and narration tracks, each with its own strength. Cleanup learns room noise after silence without boosting it, and strength changes carry through to the next preview even when made while paused. Computer and mixed audio are unchanged unless you opt in. Cleanup is processed on your PC in preview and export, leaves recordings intact, and flags finished captions for review when the mix changes. Agents can set it with `studio.timeline.audio`. (#855)
- **Image annotations in Studio** let you add a portable image to the Annotations lane, place and resize it on the canvas or screen without stretching it, and adjust rotation, opacity, corners, shadow and timing. Adding one updates the project to the current Studio format, so earlier versions of the app can't open it.
- **Video annotations in Studio** add a muted MP4, M4V or MOV clip to the picture with **Annotate → Video…**, placed, sized and styled like an image. It plays at its own speed from a chosen start while the edited video plays, so cuts and speed changes don't skip or rush it, then holds its last frame or loops. Its sound is never added to the export. Like images, video annotations need the current Studio format. Agents can add an image or video from a capture folder or the Clips Library with `studio.annotation.media.add` as one undoable edit, and `studio.project.edit` and `studio.zoom.suggest` keep working on a recording that has one.
- **Floating screenshot preview** stacks up to three recent screenshots without taking focus. Drag a thumbnail into another app, copy, annotate, show a saved file in File Explorer, or export an unsaved screenshot with **Save As**. Pin a preview to keep it on screen, or choose one under **Focus screenshot preview** in the tray for keyboard access. In Screenshot settings, choose **When no editor opens** (default), **Always**, or **Never**, and set the timeout. Oversized scrolling captures keep their existing editor size limit.
- **Pin to screen** keeps screenshots from the editor, Recent captures, or Clips Library floating above other windows. Right-click or press Space for zoom, size, opacity, copy, and editor actions. At 1:1, the pin refits when moved to a display with a different work area. Use **Pinned screenshots** in the tray to recover a click-through pin. Pins are excluded from Tiny Clips captures and clear when you quit.
- **Redact → Find sensitive text** now suggests likely payment cards and common API keys or tokens on-device, alongside email addresses, phone numbers and IP addresses. Approve suggestions individually or all remaining; nothing is redacted until you apply.
- **Precision tools** sits beside Recognize Text. **Pick color** copies HEX and shows nearby shades. Copy HEX, RGB and HSL separately or together. Measure the screen to see the size, aspect ratio and a to-scale diagram, then copy any value on its own: width, height, DIP size, area, diagonal, position, region or edges. Or browse QR and barcode results. Decoding is local and opening a link requires confirmation.
- Studio's **Pointer** inspector keeps the cursor legible on larger displays. Drag the size slider from 25% to 1000%, and adjust smoothing and idle fading. **Bounce on click** has Pop, Press and Spring styles and a bounce size from 10% to 80%. Click highlights come in six styles: Ring, Ripple, Pulse, Target, Burst and Confetti, with their own color, size, opacity and duration. Recordings now keep the pointer at the size Windows draws it, including your Accessibility pointer size, so 100% matches what you saw. New recordings read Windows' pointers from the full-size art of your pointer scheme, so the pointer keeps a clean outline when it is enlarged or zoomed instead of a blurred, broken one. Agents can edit these effects too. Older recordings with the pointer already in the picture keep that pointer, and recordings made before this change keep the smaller pointer image.
- **Click highlights in Studio** returns to Studio recording setup as the pointer-rays button. It only decides whether the new Studio project starts with click highlights on; nothing is drawn into the recording, and Studio still captures every click so you can turn highlights on later. Tiny Clips remembers the choice for the next Studio recording and starts from your video click setting until you first change it. Camera-only takes have no clicks, so they don't show it. Agents can read and set it as `studioShowClickHighlights`.
- Studio annotations add a **Line** and a **Mouse pointer** (arrow, hand or text cursor, with outline, opacity and shadow). **Text** and **Callout** share one **Text** menu, and a selected text mark has a **Callout style** choice: None, Rectangle, Oval or Thought, as in the screenshot editor. Studio Styles also hold the colors for new lines and pointers and the shape new callouts start with. These are part of the v4 project format.
- Studio annotations can **Fade in** and **Fade out**. Turn either on in the Annotate inspector and set its length from 0.1 to 3 seconds; it starts at 0.5 seconds. Redactions never fade, so what they hide stays hidden. Studio Styles can give new annotations fades, and agents can set them too. Older versions of Tiny Clips show these annotations without fading.
- **Export → Export audio…** in Studio saves just the sound of your video as M4A, MP3 or lossless WAV, with narration, volume, cleanup, cuts and speed changes exactly as the video plays. Choose Small, Standard, High or Best for M4A and MP3 and see the estimated size before you save. Audio files are not added to the Library, and agents can export them too.
- A **Frame** menu in the GIF editor and Studio turns the frame at the playhead into a screenshot. **Annotate this frame** opens it in the screenshot editor and brings you back to the same spot when you close it. **Copy frame** (Ctrl+C in the GIF editor) and **Save frame as PNG** keep working without leaving. In Studio the frame is the finished picture, as the preview shows it, with background, zooms, camera, annotations, pointer and captions, and it saves to your screenshot folder. Agents can save a finished Studio frame with `studio.export.frame`.
- **Highlights** in Studio name the parts of your finished video worth sharing. A **Highlights** lane above the trim bar shows each one as a lettered band. Drag across the lane, press **Shift+I** and **Shift+O** at the playhead, or choose **+** to add one at the playhead, from the trim range, from a chapter or around a marked moment; a new one covers the scene at the playhead, up to 30 seconds. Drag a band or its ends, which snap to the playhead, trim edges, cuts, scene changes, moments, chapters and other highlights (hold Alt to drag freely). The highlight bar under the transport renames it, sets exact In and Out times, plays it once or on a loop (**L**), and makes a GIF or a video of it. Cuts inside a highlight are left out and speed changes apply. The first highlight upgrades a project to the v4 format after asking, and a single recording becomes a one-clip timeline. Agents can list, set, delete and export highlights with `studio.highlight.*`.
- **Export → Make GIF…** in Studio opens the selected highlight, or a new one for the scene at the playhead, in the GIF editor, up to 30 seconds. **Export highlight video…** saves a highlight of any length as an MP4. Studio waits while the GIF editor is open and returns to the same spot when you save or cancel; close or delete the project after you finish the GIF.
- **Clear all marks** in Studio's marked-moments menu removes every mark from the project in one undo.
- **Find a setting** with the search box at the top of the Settings navigation pane, or press Ctrl+F. Type a word such as "delete" or "microphone" to list matching settings with their page and group. Choose a result, or press Enter for the best match, to open its page, expand its group, and move keyboard focus to it. Common synonyms ("trash", "hotkey", "fps") and small typos still find a match, and the closest matches are shown when nothing matches every word. (#872)
- **Show keyboard shortcuts** in Studio recording setup adds editable shortcut labels for one take, including standalone function keys. It is off by default and excludes regular typing and text-producing AltGr combinations. Review or remove labels in Annotations before exporting.
- In the GIF editor, **Preview loop join** plays the end into the start without changing the trim. **Final frame hold** adds time to the last frame in the preview and saved copy. File size limit remeasures the edit without dropping the hold.
- **Mark moment** or `M` in the recording panel bookmarks the current frame without pausing. Studio saves marks in v4 projects and lets you jump between them after reopening. Ordinary video marks stay in the trimmer, where **Previous moment**, **Next moment** and the arrow keys move just the playhead, and carry into the Studio draft when you choose **Continue in Studio**. Studio shows them on a single recording too, and marks outside the trimmer's selection come back when you widen the trim. Marks never appear in exports. (#836)
- A planned step keeps its own **Highlights**, tagged with the step's number on the Highlights lane and listed in the step's **Highlights** menu. **Export step** offers the entire step or one of its highlights as its own MP4, without trimming the main video. If a retake or edit removes its bounds, **Needs review** asks for new marks, and **Fix** proposes them, without blocking ordinary export or chapters. (#843)
- **Demo Kit** saves a local selection of finished MP4, reviewed SRT/WebVTT, step or highlight GIF, previewed PNG, and public chapter text without sharing the project. Project highlights are listed directly, with no review step. Review the loop and still before saving; use the GIF size limit and retry only failed files. Existing files are kept. A preset remembers output choices, not project selections or folders. Interactive only; ordinary MP4 export is unchanged. (#844)
- In the GIF editor, **Copy frame** (`Ctrl+C`) copies the displayed **Edited** or **Fitted** frame at image resolution, including the applied crop, without saving a PNG. **Export frame** is still available.
- The screenshot editor's **Default** style remembers annotation settings such as stroke width, fill and color for the next screenshot. Edits to selected marks, canvas formatting and named styles don't change those defaults. (#831)
- **Export step** in a Studio plan segment's **More** menu previews one recorded step on its own and saves it as a new MP4, for example as a support reply. It keeps that step's own transitions, framing, annotations and redactions, with no picture or sound of the steps around it, and plays all of the step even where the full movie dissolves into the next one. Choose any overlapping narration after previewing it. Finished captions are used only after you mark them reviewed for that step; otherwise export the step without captions. It saves to a new file, never over an existing movie. Your project, its timeline and its export list don't change, and notes, scripts and other takes are never included. Agents can do the same with `studio.export` and `segmentId`. (#842)
- **Studio styles**: save a video's look in **Settings → Styles → Studio**, then apply it from the Studio editor's **Styles** menu in the toolbar in one undo. **Manage styles…** opens Settings. A style holds the background, framing, screen card, camera, click rings, pointer and captions look, and the colors new annotations start with, and it travels with the project. The pointer look covers size, smoothing, hiding when idle and bounce on click; whether the pointer shows stays with each project. **New from screenshot style**, in Settings, brings over the backdrop, frame shape and mark colors and scales padding, corners and shadow. Import and export `.tinyclips-style.json`. Screenshot styles moved from Settings → Screenshot to **Settings → Styles → Screenshot**. A Studio look you saved earlier with **Save as default look** becomes a style named **Default look** the first time Tiny Clips opens, and stays the default for new recordings unless you have already chosen one. It keeps your current Mouse Clicks ring look.
- **Replace image** in the screenshot editor keeps editable marks, the crop and canvas style when you choose a still image or capture a new one. Preview placement, bring individual marks into frame, or undo the swap. Review privacy before copying or saving a new flattened copy. Both input files are protected; no Agent API change.
- In the screenshot editor, **Redact → Find name or phrase** searches the applied crop on your device. Review each match with lenses temporarily hidden, then cover only approved matches in black. Undo and Redo now handle the entire batch for **Find sensitive text** too. OCR can miss text, including phrases split across lines.
- In the video trimmer, **Annotate this frame** opens the picture at the playhead in the screenshot editor. **Make GIF from selection** opens up to 30 seconds in the GIF editor, silent at 1x. Close either editor to return to the paused video with your edits intact.
- **Caption finished video** in Studio listens to the whole edit, including replacement narration. Review, replay and correct a draft or import SRT/WebVTT before applying it. The separate finished track keeps your original captions and warns when audio changes. New Studio recordings start in v4 without a finished track. Apps that only support v3 or earlier cannot open them. Studio asks before upgrading an older project on Apply.
- **Continue in Studio** brings the video trimmer's selection, playhead and Remove audio choice into an editable draft. Preview speed stays in the trimmer. If a project already uses the video, open it unchanged or make a separate draft from the full video.
- **Settings → Styles → Screenshot** lets you save independent defaults for the canvas and every annotation tool, including each shape and callout. Preview edits on a sample window. In the editor, switch styles for future marks, open **Manage styles…** to edit a saved style, or use **Restyle existing markup** to repaint eligible marks in one undoable step.
- **Plan → Chapters** in Studio jumps to recorded steps and lets you review and copy timestamps and public titles. Chapters are not embedded in the video.
- **Saved to Tiny Clips** notifications now offer **Copy**, **Save as…** and **Share…**. Copy the full screenshot or the entire video or GIF file without turning on automatic copying. (#858)
- Turn on **Freeze before selecting** in Screenshot settings or the countdown menu to freeze the displays when the centered countdown ends, then select a region, screen, or window area. Off by default. If the selected display changes resolution, the capture cancels rather than saving the wrong area.
- **GIF recordings have a clear end.** The GIF recording setup adds a length menu: **5 s**, **10 s**, or **Manual · up to N s**, where N is how long this area fits at the current GIF frame rate (at most 900 frames, and at most 1/16 of memory up to 1 GiB). A length that doesn't fit is unavailable, and the setup explains why before you record. 5 s and 10 s stop on their own, excluding pauses, and Manual stops at its limit instead of silently dropping frames. The recording indicator shows the time left, Narrator announces the last 3 seconds and the end, and the GIF then finishes exactly as if you had pressed Stop. Agent GIFs keep running until stopped, with the same limit as Manual.
- **File size limit** in the GIF editor measures a new copy under 1, 2, 5, or 10 MB or a custom KB/MB limit. Prioritize **Sharp text** or **Smooth motion**. **Preview only** compares **Edited** and **Fitted** without changing the file. The dimensions, frame count and **File size** beside **Save fitted copy** describe the fitted GIF. Hover over the size for the exact byte count. If none fit, use **Adjust** to change the selection or limit.
- **Settings → About** now has **Update now** when an update is found. Nightly installs and direct App Installer installs download it there, and Windows closes and reopens Tiny Clips. This is UI-only.
- In the region picker, arrows move the pointer before a drag or nudge the corner during a drag by one capture pixel (Shift: ten). Hold **Ctrl** to slow the pointer. Clicks and color picks keep the exact pixel even at fractional display scaling. Set **Slow pointer speed** in **Settings → Capture Behavior** (5–50%, default 12%). This is UI-only.
- While dragging a region, hold **Space** to move it without resizing, even at the screen edge, **Shift** to lock the ratio, and **C** to draw from the center. Press **1**–**5** to pick 1:1, 16:9, 9:16, 4:3 or 3:2; the choice is remembered. Space shows both corners in separate magnifiers when there's room. The coordinate readout follows the fitted corner. This is UI-only.

### Changed
- Pressing **Esc** in the region, screen, window or window-area selector after choosing it from the capture picker now returns to the picker, as on macOS. Press Esc in the picker to close it.
- Region picker hints use smaller text. Each magnifier shows its own **PIXEL EDGE** coordinates. The picker loads the frozen desktop directly into its backdrop and no longer waits for debug log writes.
- Settings groups pages under **Capture**, **Recording & Editing**, and **Files & Activity**. **Hotkeys** is now **Keyboard Shortcuts** and **Analytics** is now **Capture Stats**. Search still finds both by their old names.
- **What's New in 3.0** illustrates how to jump from the video trimmer to the screenshot editor, GIF editor, or Studio without exporting first.
- Deleting clips from the Clips Library now moves them to the Recycle Bin, so you can restore them, instead of deleting them for good. The confirmation has a **Don't ask again** box for when you delete often; checking it and choosing **Move to Recycle Bin** turns off **Settings › Clips Library › Confirm delete**, which turns it back on. Recent captures use the same confirmation. Studio projects always ask, because deleting one removes its recordings and edits for good. On a drive without a Recycle Bin, Windows asks before deleting a clip permanently. (#871)
- Copy buttons now confirm a successful copy. For about 1.5 seconds the icon turns into a checkmark, or the label reads **Copied**, and Narrator announces it. This applies to the Clips Library, Recent captures, the screenshot preview and editor, pins, the video and GIF editors, Studio, Precision tools and Settings (Agent Control, About and Analytics). Copies made from a menu or Ctrl+C with no button on screen show a brief **Copied** note. The screenshot preview shows the checkmark before it closes. Copying the analytics summary no longer fails silently. (#873)
- Screenshot previews animate in and out when Windows animations are enabled. The screenshot editor no longer has a Close button; Esc, Alt+F4 and the window's close button still close it. It groups Save and Save As under **Save**, with Open Folder, Pin to screen, Replace image and Delete screenshot under **More** (an icon-only …). **Styles** is in the top bar, to the right of the size button, and Save, More, Styles and the size button now line up with the other commands.
- The screenshot editor's emoji quick picks double to 48, grouped by use: reactions, pointing hands, faces, status markers such as ❗ and 🛑, and callout and work emoji such as 🎯, 📌, 🔍, 💬, 🐛 and 🔒. The Windows emoji panel still offers everything else.
- Open the Studio save folder from **Open folders**. Studio has a **Styles** menu in the toolbar, one **Canvas** menu for aspect ratio and size, and an accent **Export** menu with **Demo Kit**. Dragging trim handles now shows the frame at the handle while you drag, including past the current range and through cuts, without rebuilding the edit on every move, and dragging backwards through the recording is as smooth as dragging forwards. The marks button matches the height of the other transport buttons.
- **Settings → Styles** lists screenshot and Studio styles the same way, with a preview and a one-line summary for each. Screenshot styles can now be renamed and duplicated.
- Studio recording setup no longer has a click-highlight toggle or changes your saved **Show clicks in video** setting, because Studio never draws rings into the video. Turn them on in the Pointer inspector. **Mark moment** now matches the height of Pause and Stop.
- The tray popup has more room around the title-row buttons, and its height follows its content.
- Recording settings now include microphone selection and Studio's one-take keyboard shortcuts. GIF limits count down in step with the recording clock.
- Set the Windows app version to **3.0.0** (MSIX package version **3.0.0.0**) for direct and Microsoft Store builds.
- The video and GIF editors now have matching playback controls, more room for the preview, and a footer showing what Save will write. Unlike video **Preview speed**, GIF **Output speed** changes the saved file. **Continue in Studio** saves an editable draft, not another MP4.
- GIF preview shows the first selected frame immediately, keeps long pauses, and reconstructs partial frames before trimming. A failed save keeps the selected frame visible for retry. The title-bar close button now works like **Keep original**, and opening a GIF leaves any open video trimmer alone.
- The video trimmer was redesigned:
  - A compact waveform shows the recorded sound, and the trim bar and In/Out values read times instead of percentages.
  - **I** and **O** set In and Out at the playhead, and **Space** plays the selection.
  - Frame steps follow the video's own frame rate.
  - The footer states the result before you save: MP4 length, speed, audio, and what happens to the original. Its single primary button reads **Done** for an unchanged recording and **Save a copy** when edited; the original is always kept.
  - **Preview speed** changes playback only; the saved MP4 is always 1x.
  - **Frame** and **Selection** above the picture lead with **Annotate this frame** and **Make GIF from selection**. Play stays below the picture. **No audio** replaces **Remove audio** only when the recording has no audio track. **Delete original…** is separate and still asks for confirmation.
  - Setting marks no longer repeats the selection length in a status row. Narrator still announces the edit; limits and errors stay visible.
- GIF **Crop** hides playback, trim and Save to enlarge the picture. Cancel returns to the same frame, preview and zoom. **Save a copy** keeps the original, even with every frame selected. The **Original** menu lets you keep the original without saving edits or delete it after confirmation. From a video, **Save GIF** or **Cancel** returns to the video.
- Captured GIFs now keep each frame's real timing, so dropped frames or a pause no longer make the GIF play shorter or faster than the recording.
- Screenshot editor crops are now editable. Choose **Crop** again to see the whole original dimmed with handles on the applied crop, then widen, move, or shrink it; **Select all** and **Apply crop** remove it, and `Esc` resets the selection without uncropping. Annotations stay editable, marks outside the crop are hidden rather than deleted, and undo steps through crops and annotation edits in order. **Copy** and **Save** use the last applied crop, and **Expand canvas to fit annotations** is paused while a crop is applied. Editor-only; no Agent API change.
- With the countdown off, **Screenshot region** now freezes all eligible displays before the selector takes focus, preserving menus and tooltips. Snap and magnify still work. The **Re-capture screen after region selection** setting was removed. To capture later, use a countdown after selection. (#825)
- The centered countdown's outline and more translucent dark background both stay circular even when Windows widens its window. It fades out during the final second and clears before capture so the last number stays out of screenshots and recordings.
- Settings has dedicated **Capture Behavior** and **Files & Saving** pages. Temporary files and their purge action are in **Files & Saving**; **Reset all settings** stays in **General**. Saved preferences and Agent Control are unchanged.
- Studio shows a single recording by name beside **Clip** and **Add clip**. **Show track** opens the full strip; it opens automatically for plans, narration or multiple clips. Narrow windows switch between **Plan** and the inspector unless you choose **Both panes**. Frame steps stay available with playback and time when the timeline is hidden.
- In Studio, **Background** shows Style, Padding and matching presets first. **Captions** shows the active track and **Show in video** above the transcript, separate from **Export subtitles**. **Split scene** and **Add zoom effect** now say what they edit.
- When approving a Microsoft Store release, start the approval comment with `Release notes:` to publish the text in the Store's **What's new in this version** section. Comments without that marker are ignored, and the existing Store notes stay unchanged.
- Update checks and **Update now** wait until no capture is being set up, recording, or saving, and starting a capture cancels a check that is still running. Installing also waits until editors and Studio are closed, because updating closes Tiny Clips.

### Fixed
- The screenshot editor opens again in unpackaged Windows builds, including after scrolling captures.
- Press **Esc** or choose **Cancel** on the video or GIF countdown to stop before recording starts.
- A successful Studio export clears the previous export error without hiding unrelated warnings.
- A new recording cannot take over while the previous GIF is encoding or a recording is being discarded. Agent scrolling captures stay busy until the screenshot finishes saving.
- Cancelling a Studio export job or quitting Tiny Clips before publication removes the unfinished movie.
- **Export step** now opens Save As after the preview closes, including when you cancel the picker and try again. If an export ends while Studio is asking whether to stop it, the dialog now offers only **Back to Studio**.
- Studio runs one export at a time. Starting a video, audio, step or highlight export while another export's options or file picker is still open no longer starts a second export beside it.
- Screenshot **Save As** no longer permits Tiny Clips temporary storage as a destination, so an unsaved recovery copy cannot be released before a permanent save.
- Studio style catalog write failures are reported as recoverable style errors instead of escaping as app crashes.
- Screenshot previews stay on the display where the capture was taken, and previews on other displays no longer jump when a preview is added or closed.
- Studio image annotations no longer repeatedly decode their source while rendering; imported image dimensions now account for image orientation.
- Studio project handling now skips malformed enum and callout-shape JSON values safely, preserves unknown Highlight fields, and normalizes callout shapes consistently across timeline and stashed annotations.
- Precision measurement text uses invariant formatting, and failures copying a measurement or opening a recognized link are surfaced to the user.
- Mark Moment now distinguishes a busy recorder from a recording that has not started, so a brief stop or restart cannot announce the wrong reason.
- Windows automation rejects unknown parameters for `studio.style.*` and `screenshot.style.*` commands, matching macOS validation.
- Focusing a pin on another monitor keeps it on that display. First-use guidance explains how to turn off click-through using the pin icon beside the Tiny Clips title.
- The floating panel now enables **Stop** and starts the elapsed clock first for video and GIF recordings. A problem setting up audio controls, camera preview, the teleprompter, the tray tooltip or an announcement no longer prevents the clock from starting or reports a live recording as unsaved.
- The GIF setup panel is compact: hidden audio and camera controls no longer leave empty gaps around the duration selector, the duration button keeps its width when you change presets, and capacity notices wrap to the toolbar instead of widening the panel.
- Closing the video trimmer with **X** keeps the original and runs your usual post-recording actions once. Reopening and closing a saved clip doesn't repeat them.
- A failed video trimmer save no longer looks like success: render failures are detected, partial files are removed, and the trimmer stays open with your selection and **Retry**. Saving never replaces an existing file with the same name, and the notification says the original was kept.
- A new Studio plan, blank or from a template, now starts in the current project format (v4), like a new recording. Applying finished captions or adding an image to a plan you just made no longer asks to upgrade it. Plans made by earlier versions are upgraded only when an edit needs it, as before.

## [v2.5.1-windows] - 2026-12-16

### Added
- **More shapes in the screenshot editor and Studio.** The screenshot editor's Rectangle and Ellipse tools are now one **Shape** button (`S`) with a flyout of rectangle, ellipse, star, triangle, diamond, polygon, heart, checkmark, and X mark. Rectangles can have rounded corners, stars have adjustable points and pointiness, and polygons have adjustable sides; closed shapes can be filled, checkmarks and X marks are round-ended open strokes, and you can switch a selected shape to another kind. `R` and `O` still pick rectangle and ellipse. Studio's **Annotate** panel has a new **Shapes** menu with the same new shapes, with points, pointiness, and sides in the inspector. Agents can draw them with `editor.annotate` and add them with `studio.project.edit` (`starPoints`, `starInnerRatio`, `polygonSides`, and `cornerRadius` on rectangles), and `screenshotEditorDefaultTool` accepts `shape`.
- Studio's **Annotate** panel now has one **Shapes** tile in place of the separate Rectangle and Ellipse tiles; its menu lists all nine shapes in the screenshot editor's order, and H and E still add a rectangle and an ellipse.
- In Studio, hold Shift while dragging a shape's corner on the preview to make it a perfect shape, such as a square, circle, or regular star, as when drawing in the screenshot editor. The opposite corner stays put. Redactions resize freely. This is UI-only.
- In the screenshot editor, hold Shift while dragging a selected rectangle, ellipse, or shape's corner to make it a perfect shape, as when drawing it. The opposite corner stays put; a rotated shape grows about its center. Without Shift, a rotated shape's corner follows the pointer, so one made perfect can be stretched again. This is UI-only.
- Windows Nightly can check for updates on demand in **Settings → About** and links to the Nightly installer. Automatic updates through App Installer are unchanged. This check is UI-only.
- Studio text boxes have a **Fill opacity** slider in the Annotate inspector, so footage can show through the box behind a title while the text stays solid. Callouts stay opaque. Agents can set it with `studio.project.edit` (`fillOpacity`, 0–1, on `text` only); older versions keep it and draw the box opaque.

### Changed
- **Tiny Clips - Nightly** now uses that name in Windows and in the app, with green icons in Start, the system tray, and the app so you can tell it apart from the release build.
- In Studio, clicking the preview away from the selected annotation, including the camera or the space around the picture, deselects it. Esc now deselects a selected annotation first, then closes the editor on the next press, as in the screenshot editor. A selected zoom, cut, or speed change doesn't change what Esc does.

### Fixed
- Studio MP4 exports now use unconstrained variable bitrate so complex zoom frames aren't dropped by hardware encoders; regular recording rate control is unchanged. (#812)
- Dragging Studio annotation sliders such as **Outline width** and **Fill opacity** now updates the preview and slider values without refreshing the entire editor on every move.
- Dragging a rotated Studio text, emoji, arrow end, or callout box on the preview now follows the pointer instead of moving the wrong way. The other end of a rotated arrow or callout stays put, and center guides also appear for rotated annotations.
- In Studio, an annotation added or pasted at the playhead now appears on the frame in view instead of sometimes one frame later, including in clips that were split, trimmed, cut, or sped up.
- Studio's header buttons now line up: Undo and Redo are as tall as **Project**, **Canvas size**, and **Export**, and the aspect ratio box sits level with them. (#811)
- In Studio's Zoom panel, **Suggest zooms** is no longer cut off at the panel's edge. When **Add zoom** and **Suggest zooms** don't fit side by side with their icons, they show their words alone, as the timeline's buttons do.
- Screen readers now announce the Studio timeline's zoom slider as "Timeline zoom", with how much of the timeline is in view as its value, and its scroll, fit, and zoom buttons have automation IDs for UI testing.
- The outlines of Studio's timeline blocks (scenes, zooms, cuts, speed changes, annotations, and sound) are now crisp at display scales such as 125% instead of blurred across two rows of pixels, so the thicker outline of the selected block stands out from the others.
- Region capture no longer silently cancels at 150% and other fractional display scales because of the selection overlay's border. (#804)
- In the screenshot editor, clicking blank space with a drawing tool or pressing Esc deselects the annotation without closing the editor. New annotations are still selected automatically.
- The live webcam preview no longer grows or gets clipped when recording a display with a different scale, such as a 150% secondary monitor. Saved video is unchanged.
- If the screen recording or Studio project fails to save, Tiny Clips now saves the finished camera video separately as a `(webcam).mp4` file and lists it in Recent Captures. If it can't move the camera file, the notification tells you where to copy it from temporary storage. Regular Video still records the camera directly into the screen video. (#796)

## [v2.5.0-windows] - 2026-12-15

### Added
- **Tiny Clips Nightly (Windows).** A separate app built from `main` that updates itself through App Installer, for trying changes before they ship. It installs next to Tiny Clips with its own package identity, settings, captures (`Pictures\TinyClips Nightly` and `Videos\TinyClips Nightly`), launch-at-login entry, and Agent Control pairing. A new nightly is published only when something that ships in the app changed. Install it with the x64 or ARM64 [App Installer](https://github.com/jamesmontemagno/tiny-clips/releases/tag/windows-nightly); it isn't published to winget or the Store. **Settings → About** shows the commit it was built from. This is UI-only and isn't available through Agent Control. (#790)
- Studio's bottom clip trim bar shows original audio with gaps for muted or silenced portions. This visualization is UI-only.
- Agent Control supports filename/date-filtered Library pagination and explicitly requested saved-screenshot previews with `export` scope. Previews are bounded, preserve source files, and never attach automatically to captures; live capability metadata lets agents detect support.
- Studio and the screenshot editor include eleven square image backdrops in a keyboard-accessible gallery, shared with macOS. Choose **None / Solid / Gradient / Image** using the style dropdown; only **Image** shows the gallery, with an outlined custom-image tile first. Studio copies gallery images into the project so saves and exports remain portable. The gallery is UI-only.
- The multi-display picker shows a snapshot of each display so you can see which screen to capture. Previews are not saved and are not available through Agent Control.
- Studio's **How do you want to start?** window has **Open a Studio project**, which opens a project you saved as a `.tinyclips` file. This is UI-only.
- Studio narration has a **Retry** button, and camera-only takes now offer **Restart**. Both discard only the current unsaved take, retain the devices and starting position, and repeat the countdown. These controls are UI-only.
- Zoom Studio’s timeline with the compact slider, Ctrl-scroll or Ctrl+plus/minus. Scroll over the bottom trim bar to pan, or drag the playhead to either edge to keep scrubbing. The **Fit timeline** icon (Ctrl+0) restores the full view. Navigation changes only your view, not the video or Agent Control edits.
- Studio backgrounds can now use a picture. Choose **Image** in the Background style control (**None · Solid · Gradient · Image**) and choose a gallery backdrop or use the first tile to pick a still PNG, JPEG, or WebP of up to 32 megapixels. Studio copies the image into the project, fills the canvas with it, and includes it in exports and saved project folders. The action is undoable. **Save as Default Look** keeps the background colors but not the image, which stays with its project. This is UI-only and isn't available through Agent Control.
- Studio’s **Annotate → Magnify** adds a timed lens over the live video. Pin it to the screen or frame, adjust zoom and diameter, and switch between glass and plain optics. It stays editable on each clip and appears in the export.
- **Magnify** (`M`) highlights screenshot details with movable, resizable lenses. Click the image to place a lens, or focus the canvas and press **Enter** to place it at the image center. Adjust zoom or turn off glass optics for a plain lens. Saved and copied images include the lenses, which mask redacted pixels. Also available through Agent Control.
- Record microphone narration from the Studio playhead after a cancelable 3-second countdown, or import a spoken recording there without waiting. Move, trim, mix and mute overlapping narrations, and silence passages of the original audio without cutting the picture. Using either new edit upgrades the project to v3; older apps will not open it. Editable copies retain the original sound.
- Video, Studio, and camera-only setup now show a slim live microphone level bar beside the microphone button. Hover it for status: quiet input and permission/device problems have separate messages, and problems turn the bar red. It appears only while the microphone is on, without adding a row or shifting the toolbar. Preview audio is not saved, and the microphone is released before recording starts. This feedback is UI-only.
- Camera-only takes open the recording window and teleprompter as soon as you press Record, then count down over the live camera preview there before recording starts. The teleprompter is visible while you set up, and the script starts scrolling when recording begins.

### Changed
- Selected Studio narration labels fade to reveal the waveform, except in contrast themes where labels remain fully visible. Camera-only recording shows the segment name beneath the timer and controls without widening the recording window for long names. These changes are UI-only.
- The screenshot editor's background placement control no longer explains **Fill** and **Fit**; both options are self-explanatory.
- Applying a solid, gradient, or image backdrop in the screenshot editor adds 48 px padding when padding is zero, so the background is visible. Existing nonzero padding is preserved.
- Region selection now uses **Confirm region selection** for keyboard-defined regions, mouse drags, and snapped areas. It remains off by default: Space or a click finishes a keyboard-defined region and captures immediately, while enabling the setting holds any selection for Enter. A click that does not move the pointer keeps the keyboard-adjusted crosshair.
- The screenshot editor’s **Crop** tool now shows handles on all four corners and sides immediately. Drag to trim without scaling, or draw and move a selection. With the canvas focused, Alt+arrows resize, arrows move, Enter applies, and Esc clears. This is an editor-only change. (#764)
- With a capture picker open, choosing another capture from the tray or its hotkey (Screenshot, Record video, Studio, Record GIF, a direct screenshot mode, or Recognize text) now closes that picker and starts the new capture instead of being ignored. Asking for the picker that is already open does nothing. This is UI-only; Agent Control still reports a busy picker.
- Studio’s Background swatches have more room between them, so solid and gradient presets are easier to tell apart and click.
- Updated the Windows app to .NET 11, C# 15, and Windows App SDK 2.7.0. Direct installers remain self-contained CoreCLR packages; Store builds remain framework-dependent. No new Agent Control commands or project-format changes.
- Studio audio mixing reuses bounded, owned decoder-block buffers instead of allocating a copy for every normal block, preserving exact samples and seek behavior.
- Studio shows up to three narration and editing lanes at once, each with an icon on the left. Scroll for more without moving the clip strip or trim bar. Silence and annotation drags show their timing and apply on release; silence controls use tenths of a second.
- Studio’s timeline uses one fewer row. **Add clip** sits left of the clips, and a lone clip fills the strip. **Clip** sits beside **Add zoom**; edit buttons switch to icons with tooltips when their names won’t fit. Find **Add narration** in the **Audio** inspector.

### Fixed
- **Settings → Studio** now shows how much project storage counts toward the limit and how much is excluded. **Clean up now** explains why it can leave storage above the limit. This is a UI-only fix; cleanup rules are unchanged. (#797)
- The **Stop** button now cancels camera-only takes while the camera starts or the countdown runs, without saving a take. Pause and Restart remain disabled until recording begins. This is a UI-only fix; Agent Control is unchanged. (#782)
- Studio prepares the narration preview at the selected playhead before the countdown, rather than first decoding the beginning of the project. Countdown audio is discarded; intentional pauses are not automatically trimmed.
- Studio's Fade Through Black and Fade Through White transitions prepare the second clip before the join so playback no longer jumps past the fade-in when a decoder is slow to start. Clip timing and audio are unchanged.
- The region picker's crosshair, capture-pixel coordinates, and magnifier now follow the mouse between monitors before selection starts, instead of freezing on the initial display. Anchored selections and active drags remain on their original monitor. This is a UI-only fix; Agent Control is unchanged.
- Video recording now stops if the encoder repeatedly fails to write. After capture, microphone, and camera stop, Tiny Clips tells you where it kept the `(unfinished)` video in your save folder, or where to find the original if it couldn't be moved. Studio keeps any separate camera track for one day. (#770)
- In the screenshot editor, you can start a crop in the margin, even when zoomed out. Drag in either direction and the selection stops at the image edges. Drags entirely in the margin are ignored. (#767)
- The recording indicator's elapsed time no longer sticks at 99 minutes. After 59:59 it shows hours, such as `1:00:00`.
- Studio no longer lags when you move or resize zooms, cuts, speed changes, scene starts, or narrations on the timeline. Blocks follow the pointer and show their timing; the project, preview, and playhead update once on release, as one undo step.
- Restored validation of historical self-contained .NET 10 releases in Sandbox, launch smoke, and WinGet submission, while retaining strict .NET 11 and media-payload checks for current builds.
- Preserved normal-speed defaults when a Studio project's playback rate is missing or null under the new JSON serializer.
- Preserved tray polling expiry and Studio background-image refresh across sleep after .NET 11 changed `Environment.TickCount64`.

## [v2.4.1-windows] - 2026-12-08

### Changed
- What's New highlights Studio Plan Mode, multi-clip timelines, and the new screenshot drawing and annotation tools in Tiny Clips 2.4.

### Fixed
- Region selection on multiple displays: **S** (snap), **M** (magnifier), the arrow keys, **Space**, and **Enter** work again when you start on one display and Windows leaves keyboard focus on another display's overlay. Previously only **Esc** worked.

## [v2.4.0-windows] - 2026-12-08

### Added
- Studio offers eight more solid and eight more gradient background presets, matching macOS. These editor presets do not add Agent Control commands.
- **Show region capture instructions** in General settings is on by default. Turn it off to hide region-selection hints, coordinates, dimensions, and snap labels while keeping the crosshair, selection border, magnifier, accessibility guidance, and error messages. This visual preference is UI-only.
- Region selection supports a virtual keyboard crosshair: arrows move one capture pixel, Shift+Arrow moves ten, and Space starts a rectangle that Space or a click can finish. Display-local X/Y edge coordinates and W × H remain visible in capture pixels, including with the magnifier off. The optional **Confirm region selection** setting applies to keyboard selections, mouse drags, and snapped regions; it is off by default. Rectangle nudging and edge resizing after selection remain deferred. (#738)
- In the screenshot editor, drawing an arrow, line, shape, pen stroke, text, callout, emoji, pointer, or step number past the screenshot edge now grows the canvas automatically, only on the sides it crosses and only where it reaches past your padding (padding that already fits it is reused), before the frame preset and alignment apply. Redactions stay inside the screenshot, and a transparent background stays transparent. Turn off **Expand canvas to fit annotations** under **Padding** to keep annotations clipped to the screenshot; Tiny Clips remembers your choice. This setting is not exposed to Agent Control.
- The screenshot editor’s **Text** tool offers plain text, a rectangle, an oval, and a thought cloud with a three-dot trail. New bubbles fit short labels on one line when there’s room; drag a corner to set where text wraps. The dialog previews text as you type, with shape and style choices above font and color, and **Fill and outline** for details such as corner radius (now up to 100 px). **Solid** and **Outline** use the current annotation color. Edit text, shape, and style together in one undo step without re-aiming the tip. Agent callouts support the same shapes and keep their requested width.
- Choosing a OneDrive, Dropbox, Google Drive, iCloud Drive, Box, or other cloud-synced folder for a Studio export, a Studio project, or the screenshot, video, or GIF save folder now shows a warning. Syncing can lock files while Tiny Clips writes them and make the save fail. Choose another folder, continue anyway, or check **Don't warn me again**; turn the warning back on with **Warn when saving to cloud-synced folders** in Settings → General. This is UI-only and not exposed to Agent Control.
- Microsoft Store builds have a **Rate Tiny Clips** star in the tray toolbar. It opens the native review and feedback window; this user-driven action is not exposed to Agent Control.
- Press **S** while selecting a region to snap to what's under the pointer (#715): app panes, browser content areas, web page sections, or the whole window. Scroll the mouse wheel or press **Up**/**Down** to step out to larger areas or in to smaller ones; a chosen area stays selected while it remains available and the pointer stays inside it. Click or press **Enter** to capture the highlighted area, or drag to select freely. Snapping uses UI Automation, so apps that don't expose their layout (such as some Electron apps) snap to the whole window. It works in every region selector and starts off for each selection. Snapping and the **M** magnifier can't be on together: turning on one turns off the other. This picker-only aid is not exposed to Agent Control.
- Press **M** while selecting a region to toggle a pixel-grid magnifier and the snapped crop edge. This picker-only aid works for screenshots, scrolling capture, text recognition, and recording. Tiny Clips remembers your choice, so the magnifier stays on for the next region selection until you press **M** again or turn on snapping with **S**.
- The recording teleprompter starts scrolling as soon as the script is ready. Use the controls below the script to pause, play, restart, or change speed for this take without pausing the recording or changing Settings.
- New Studio projects start on a 1920 × 1080 canvas, even when the first take is a lower-resolution webcam. Use **Canvas size** in the editor to choose a preset, enter custom dimensions or match the source. Existing projects keep their original framing until changed.
- Plan recordings, including camera-only takes, show the segment script in the standard teleprompter with its usual controls, even when the Teleprompter setting is off; settings are not changed. Camera-only takes keep the live camera preview, moved clear of the teleprompter. The teleprompter is not recorded.
- Studio can plan a video before you record it. **Studio** in the tray and the Studio hotkey now ask **How do you want to start?**: **Record now** (the existing flow), **Plan a video**, **Start from a template**, or **Continue a planned project**. **Don't ask again, always record now** skips the question; turn it back on with **Ask how to start Studio** in Settings → Studio.
  - A plan is a storyboard of segments in the Studio editor's **Plan** pane. Each segment has a title, notes, a script, what to capture, and a layout; add, reorder and remove segments, and every change is one Undo step. A plan with nothing recorded yet has no preview or export until its first take.
  - **Record** starts a guided recording for that segment only when you choose it, in any order: Tiny Clips looks for the planned display and devices, asks you to choose a window, shows the segment in the recording controls and reads its script in the teleprompter. **Import** fills a segment from files or the Clips Library. Settings for one segment never change your recording defaults.
  - Each recording or import is a take. The newest becomes the one in the video, and the others are kept: switch with **Use take**, or permanently delete one with **Delete take** after confirming. **Skip** and **Leave out of video** take a segment off the timeline without deleting anything; **Include** puts it back. **Create plan from timeline** turns an existing project into a plan.
  - Three built-in templates are shared with macOS: **Basic video** (Intro, Demo Recording, Outro), **Tutorial** and **Feature announcement**. Use **Templates** to add a template's segments, save a plan as your own template, import or export a `.tinyclips-plan.json` file, and duplicate, export or delete your templates. Hide and restore built-ins from the start chooser or **Manage templates**, without changing bundled files or existing plans.
  - A segment can capture **Camera only**, offered only in plans. **Record** opens the recording setup bar to confirm the camera and microphone every time, even when the plan names them, then records the camera and microphone without the screen. The result is a plain video take, not a Studio draft in the Library; the file is copied into the project, and temporary camera files are cleaned up after a week at most. An older app reads the new `camera` capture mode as `ask`.
  - Agents can do the same with the `studio.plan.*` commands; the start question is UI-only.
- Studio's Annotate panel has **Copy** / **Paste** (`Ctrl+C` / `Ctrl+V`) for one annotation across clips, projects, and open Studio windows. Paste preserves geometry, attachment, styles, and edited playback duration, starts at the displayed playhead, clamps to the target clip's edited end, selects a fresh top-layer annotation, and is one undo step. Native text copy/paste and Duplicate are unchanged. Invalid clipboard data, clipboard failures, and stale asynchronous paste destinations are reported without editing.
- The screenshot editor has a **Pointer** tool (**P**) for arrow, hand, and I-beam pointers. New pointers are 50 px; use **Size** before placement or on a selected pointer; resizing with the slider keeps the tip on its target. Fill and stroke have separate opacity controls, and a drop shadow is optional. Click to place a pointer or choose **Place pointer at center**. The four-arrow **Select / Move** tool (**V**) lets you drag it on the canvas. Pointer can also be the default editor tool.
- A take recorded with Studio's **Record another segment** now explains the separate draft it leaves in the Library: a notice with **Show in Library** appears after the take is added, the Library labels it "Take for “Project”" and Settings drafts note where it was recorded, delete confirmations in the Library, Settings and the Studio editor say what each side keeps, and the clip menu has **Show original take**. Nothing is deleted automatically. Agents can read the link as `takeProjectId` in `studio.timeline.get`, `takeOf` in `studio.projects.list`, and `studioTake` in `recording.status` after a recorded take.

### Fixed
- Moving Studio's zoom focus now updates the preview and focus controls without rebuilding the entire editor on every move. Pointer updates are limited to display frames, the release position is preserved, and each drag remains one undo step. Existing Agent Control zoom commands are unchanged.
- Region selection restores keyboard focus after clicks on another display, exits snapping before reviewing a custom drag, and supports snap-size scrolling on the highlighted display. The magnifier marks the exact keyboard-selected pixel at fractional display scales.
- Video, GIF, and scrolling captures on a display in HDR mode no longer come out washed out for windows that draw in 16-bit HDR color, such as Chrome or Edge showing wide-gamut content (#728). Recordings now capture in HDR and convert to standard colors on the GPU, following the display's SDR brightness setting and HDR mode even when they change mid-recording. Displays not in HDR mode are unaffected.
- The screenshot editor's tool options reserve space for the scrollbar, so it no longer overlaps controls.
- Prevented a missing style lookup from stopping the tray icon from appearing at startup.
- Clipboard copies automatically retry brief Windows clipboard-busy errors without blocking the editor. Persistent failures are still reported, and delayed retries never republish over a newer copy.
- The screenshot editor's zoom controls have a persistent, theme-aware translucent background so they stay readable over the image.
- The screenshot editor's **Add text** / **Edit text** dialog now scrolls, so every **Fill and outline** property is reachable after expanding it; expanding scrolls the details into view.
- Screenshots on a display in HDR mode no longer come out washed out for windows that draw in 16-bit HDR color: most often Chrome or Edge while showing wide-gamut or HDR content, such as a Display P3 photo, in the captured window or in a background tab of it. Screenshots, region and window captures, and text recognition are fixed; video, GIF and scrolling captures are not yet. SDR displays are unchanged. ([#718](https://github.com/jamesmontemagno/tiny-clips/issues/718))
- Region selection rounds both physical-pixel edges independently at scaled display sizes, and uses the pointer's release position for the final crop.
- Reduced camera-related garbage-collection pressure during Studio recording and fixed closed Clips Library, screenshot editor, and region-selection windows retaining memory. These issues could combine into long pauses that interrupted microphone audio and video capture during extended app sessions.
- Studio keeps unfinished plans during cleanup after a partial export, and prevents deleting takes while another operation is using their media.
- Creating a Studio plan from an imported video copies the source into the project before building its timeline. Deleting an original take no longer leaves its legacy events attached to a surviving take.
- Planned recordings stop with an actionable error if a requested camera or audio device cannot start, instead of replacing a take with an incomplete recording.
- Agent plan-template commands recheck client access before running, and the collapsed Studio inspector can be reopened from its selected rail item.
- Deleting the first take in a Studio plan no longer reports missing media when the surviving take has no cursor or click events.
- **Record** and **Import** now open acquisition from a plan with nothing recorded yet, rather than silently returning because its preview projection has no plan.
- Moving or resizing an annotation in the Studio preview updates the picture and selection outline without refreshing the entire editor on each move. Repeated annotation pastes no longer close the clipboard stream needed for the next paste.
- Overlapping Studio annotations no longer draw their labels on top of each other in the timeline. One block in each overlap shows its label and a count; click where annotations overlap, or press Enter or the context-menu key on the lane, to choose one from a list.
- Multi-track Studio audio applies clip volume and dissolve gains before clamping samples, preventing premature distortion in preview and export.
- Multi-clip Studio reserves the tallest actual detail-lane stack across clips, keeping the preview size stable when selection or playback moves between clips.
- Multi-clip Studio files apply the same defaults to clip-local captions, scenes, audio and overlays as single-recording projects. Rotated videos are no longer rotated twice by the export decoder and compositor.
- Screenshot recovery Save As preserves an existing destination if encoding fails or is canceled.
- Saved screenshots no longer retain an extra recovery pixel buffer for the lifetime of their editor.
- Rectangle, ellipse, arrow, line, and Draw controls in the Windows screenshot editor now expose direct stroke-opacity sliders; fill and badge opacity sliders sit directly below their related size controls.
- The screenshot editor's Undo and Reset commands stay disabled until there are editable changes, and Delete is enabled only while an annotation is selected.
- The Windows screenshot editor's Add/Edit text popup no longer clips controls at the right edge and now stretches its optional box controls to the available width.
- Undo in the screenshot editor now restores the full image and annotations after one or more crop operations, including edits made between crops.
- After switching tools, the screenshot editor inspector shows the new tool's color, stroke width, fill, and badge settings instead of those of the last selected annotation, and the **Stroke**, **Font size**, and **Badge size** labels show the selected annotation's values.
- Selecting a redaction in the screenshot editor no longer marks the screenshot as edited or makes its style and strength the defaults for new redactions.

### Changed
- Studio's Plan segment list now keeps at least a third of the pane's height, so more segments are visible beside the chosen segment's details.
- Studio's property inspector is 32 pixels narrower, with compact background swatches arranged in two full rows of ten and caption appearance tiles sized to fit.
- Basic video starts with a camera-only Intro and ends with a camera-only Outro; its Demo Recording asks what to capture. Studio window recordings always show the window picker, including for existing plans with saved window hints.
- The teleprompter starts with a blank line and defaults to 20 DIPs per second; existing saved speeds are preserved.
- Studio's timeline can collapse to a slim bar with play/pause and the current time, leaving more room for the plan and preview; **Show timeline** brings it back. The **Plan** pane now opens wider and can be resized by dragging its divider (or with the arrow keys, Page Up/Down, Home and End when it has focus); the width is remembered. Both are UI-only and leave the project and undo history unchanged.
- A Studio plan with nothing recorded yet, whether blank, from a template, or continued later, opens with the timeline and the right-hand editor controls collapsed, giving the plan the room. Both expand automatically when the first take lands, and either can be shown by hand before then.
- Studio's right-hand editor controls (annotations and every other inspector tab) are narrower, 400 DIP instead of 480, leaving more room for the preview.
- Studio's right-hand editor controls can collapse to the panel rail, leaving more room for the preview. Choose a panel or **Show editor controls** to reopen them. Collapsing is per-window UI state and leaves the project and undo history unchanged.
- The screenshot editor selects each new annotation without switching tools. Adjust it right away, or draw elsewhere to add the next one. Right-click the canvas to deselect and change tool defaults; styling a selected annotation leaves those defaults unchanged.
- Screenshot editor lines and arrows now have **Start** and **End** controls for flat, round, or square ends (arrows have a start control; their other end is the head), and rectangles have a **Corners** option under **Advanced** for sharp, round, or beveled corners. New rectangles now default to round corners.
- Rectangles and ellipses in the screenshot editor have a **Stroke position** option to draw the border inside, centered on, or outside the shape's edge. Centered is the default, as before. The saved image is exact; the live preview approximates inside and outside borders on ellipses.
- Translucent arrows and pen strokes in the screenshot editor no longer draw darker where pieces overlap, in the live preview or the saved image.
- Screenshot pen strokes are now smooth, tapered ink: the line follows the pointer more steadily, thins slightly when drawn quickly, tapers at both ends, and keeps an even color when translucent.
- Screenshot arrows and lines now have a **Fill** (the body's color), a **Size** (its thickness), and an optional outline: a **Stroke color** and **Stroke** width (none by default) placed by **Stroke position**, which starts at **Outside** for arrows and lines. For shapes, the color control is now named **Stroke color** and sits directly above the **Stroke** width. In the live preview an inside outline is shown centered; the saved image draws it exactly.
- Fill-bearing controls in the screenshot editor now have a direct 0–100% opacity slider: arrow and line fills, rectangle and ellipse fills, number-badge fills, and text-box backgrounds.
- Screenshot arrows are now one smooth shape with an **Arrow** picker for **Classic** and **Tapered** presets. Drag the diamond handle on a selected arrow's middle to bend it either way (it snaps straight near the line), and use **Advanced** to set its **Arc**, **Start width**, **End width**, **Head size**, and head **Corners**. Editing any of these shows **Custom**. The previous straight and curved arrow styles are replaced by these controls. Arrows in the live preview now match the saved image at every zoom level, and a curved arrow can be selected anywhere along its curve.
- The screenshot editor has a **Background** tool after **Select** (shortcut **G**) for padding, a background, and a frame, which used to sit in the inspector's **Background** expander. **Background** is now the default, including the one-time migration from the legacy Select default; choose another with **Default editor tool** in Screenshot settings, or with the `screenshotEditorDefaultTool` Agent Control setting.
- The screenshot editor opens in a larger 1280 × 900 DIP window by default, clamped to the current display's work area, so the full vertical tool rail and more of the canvas are available immediately.
- **Apply crop** now lives in the Crop tool's inspector section instead of the main command bar. The inspector stays open when **Select** is active with nothing selected, showing a short instruction so the canvas does not shift when an annotation is selected or cleared.
- Short choices in the screenshot editor (**Arrow**, **Stroke position**, **Start**, **End**, **Corners**, redaction **Style** and **Strength**, and background image **Placement**) are now segmented controls instead of drop-downs.
### Added
- The Studio editor opens and edits multi-clip timelines. A clip strip lists the clips in order, with a transition button at each join (Cut, Fade Through Black, Fade Through White, or Cross-Dissolve). Select a clip to edit it in the inspectors, which keep working in that clip's own time while the playhead and transport follow the whole project. **Split clip at playhead**, **Move earlier**/**Move later** (also Alt+Shift+Left/Right) and **Remove from timeline** (also Delete) are in the **Clip** menu, and each change is one Undo step over the whole project, including the preview switching between a single recording and a timeline.
- **Add clip** in the clip strip adds a video file, a video from the Clips Library, or **Record another segment**, which hides the editor while you record a new take and then adds it. They go at the end, or at the playhead with **Insert at playhead**. Dropping video files on the strip adds them where they are dropped. A choice that cannot be read adds nothing, and one that succeeds is a single Undo step. Adding to a single-recording project turns it into a timeline.
- Studio's media store can stage ordered video/linked-recording imports and explicit v1 conversion as one revision-checked transaction. Portable folders include every registered source and recording background asset, including media retained for undo.
- Studio v2 timelines now have project-clock preview, MP4 export and posters with cuts, black/white fades and cross-dissolves. Native camera offsets, click events, captions, redactions, trims and speed changes remain source-local; output canvas/frame rate stay fixed and export estimates cover the full timeline.
- Studio's shared project model now recognizes the v2 sequential clip/source timeline, including explicit v1 conversion, per-clip edits/layers, stable IDs, rotation metadata, and source/output time mapping. Existing v1 projects remain unchanged until conversion.
- Screenshot settings now offer independent save-to-disk, clipboard, and editor outputs. Saving can be turned off for temporary screenshots, which can still be saved explicitly from the editor; at least one output must remain enabled.
- Temporary screenshots use app-private storage, are deleted when their editor and pending outputs finish, and are swept after one day at startup. Clipboard copies retain bitmap bytes instead of temporary file references. Save locations remain unrestricted, save-on writes directly, and screenshot analytics count successful outputs only, once across recovery.
- The capture picker offers **Window area** for screenshots, video, and GIF. It captures the visible screen bounds of a selected window, including overlays, and clips the fixed area to one display when needed. If that display changes before capture starts, Tiny Clips cancels the capture, releases the prepared recorder, and asks you to select the area again.

### Removed
- Uploadcare uploading is gone. Tiny Clips no longer uploads captures: Settings → Uploadcare, the Library **Upload to Uploadcare** action, upload status and its **Upload status** setting, automatic upload after saving, and automatic link copying were removed, and the stored Uploadcare secret key is deleted from Windows Credential Locker on first launch. Share by saving to a folder you choose (such as a synced OneDrive folder), copying, dragging, using Windows Share, or revealing the file. Links from earlier uploads stay with their clips; **Copy link** and **Open link** still work. Files already uploaded remain in your Uploadcare project.

## [v2.3.1-windows] - 2026-11-24

### Added
- The Microsoft Store build now shows a one-time **Enjoying Tiny Clips?** prompt after 30 combined completed screenshots, videos, GIFs, and Studio recordings and an editor closes. It offers **Leave a review**, **Send feedback** through the existing feedback form, or **Not now**; picker reopening waits until the chosen follow-up closes. Eligibility is never checked during capture or editing, and state remains independent of analytics/settings resets. Direct and winget builds do not count or show it.

## [v2.3.0-windows] - 2026-11-23

### Added
- Each Studio project in the Clips Library has buttons to open its folder in File Explorer or delete the Library copy without removing separately saved projects or exported videos.
- Studio can show a project in File Explorer after its first save. The switch is off by default; later saves do not open File Explorer.
- Studio recording has its own configurable global shortcut, unassigned by default, in Keyboard shortcuts settings and onboarding. Record video remains an ordinary recording.
- Open MP4 and MOV files directly in Studio from File Explorer with **Open with → Tiny Clips**, without changing the default player.
- The Clips Library has a Studio Projects section for finding and reopening projects and drafts. Agents can open stored projects by ID with `studio.project.open`.
- Agents can discover unreadable Studio Library projects, including their IDs and readability status, before deleting a damaged copy.
- Settings → General → Save locations has a **Studio projects** folder for Studio's **Save project** and **Save project as**, defaulting to a `Studio` folder inside the videos save folder; it replaces starting where the last project was saved. Projects already saved to a folder keep saving there, and drafts and recordings stay in Studio's own storage. Agents can read it as the read-only `studioProjectFolder` setting.

### Fixed
- Studio's Scene layout and camera shape choices now use two-column picture tiles, keeping their labels within the inspector as its available width changes.
- The Clips Library **Confirm delete** preference now applies consistently to saved captures and Studio projects, avoiding confirmation dialogs when disabled.
- Studio project saves use the default folder while default save locations are enabled; disabling them restores the previous custom folder.
- Studio's Save project folder preserves whitespace in chosen folder names.
- MOV files appear in Clips Library and `library.list`. For a cross-platform `editor.open` result with an absolute path, pass `resultFormat=standard`.
- Studio Projects combines overlapping refreshes and displays search results in a virtualized list. Linked Studio saves reuse unchanged media instead of staging a new copy for every edit.
- Agents can disable microphone and camera source capture for an individual video or Studio recording with `microphone=false camera=false`, using recording scope without changing saved settings. Enabling requires both the user's saved device opt-in and existing Windows permission; no permission prompt is shown. Consent is rechecked during preparation and restart, start/status report live device capture, and overrides survive countdown, Studio fallback, and restart.
- Studio's Save project and Save project as commands now work for videos opened from the trimmer or Clips Library, copying the original into a portable project without moving or changing it.
- Studio annotations added between frame boundaries now start on the displayed frame and appear immediately without advancing the playhead.
- Tiny Clips no longer reserves `Ctrl+Shift+S` while idle. Stop recording is now an optional, editable shortcut, registered only during recording, so Save as shortcuts reach Studio and other apps normally.
- Scrolling screenshots now keep the lower viewport overlap until the final frame, preventing bottom-floating controls such as Teams' "New messages" badge from repeating throughout the image.
- Studio drafts made from existing videos now appear in Settings → Studio → Drafts instead of being counted in storage but hidden from the list.

### Changed
- Recent Captures is now a horizontally scrolling flyout. Its header stays in place as you scroll, with an X to return to the tray. Hover over a thumbnail or tab to it for circular Copy, Edit, Reveal, and Delete buttons, each with its own highlight. It fits up to three cards at once and shares thumbnails with the Clips Library. Choose 5–30 items in Settings → General → Recent captures to show (default 10).
- Tiny Clips Studio is generally available. What's New no longer presents it as a preview; it introduces Agent Control. Users who previously disabled Studio keep existing projects because upgrade migration disables automatic cleanup until they choose new limits.
- Agent Control now supports `studio.project.saveCopy` with export scope, creating an unlinked portable snapshot in a new folder directly inside the configured video folder.
- Only Screenshot has a global shortcut by default. Video, GIF, OCR, direct screenshots, and Stop recording start unassigned; saved bindings are preserved, and all global shortcuts can be edited, deleted, or reset.
- Keyboard shortcuts settings groups Screenshots, Recording, and Text recognition, with separate fixed-shortcut references for the editors, Studio, Clips Library, and navigation. Onboarding offers Screenshot, Record video, Studio recording, and Record GIF; recording controls and guides reflect the current Stop binding.
- Shortcut configuration deliberately remains UI-only; agents continue to use capture and recording commands directly.
- The Guide is now an offline feature handbook with seven native tabs: Capture, Editor, Recording, Studio, Library, Agents, and Help. Original theme-aware illustrations and numbered workflows cover editing, scrolling/OCR, recording, Studio projects/captions, Library organization/sharing, Agent permissions, and troubleshooting. Each page scrolls independently; Help retains live shortcut bindings and Agents retains selectable setup commands. Stable lower-case topic IDs support selecting and inspecting a topic on the same Guide window.
- Studio speed is now a slider from 0.25x to 8x in 0.25x steps, including normal speed without losing the selected range.

## [v2.1.1-windows] - 2026-11-14

### Fixed
- The screenshot editor now restores drawing-tool color, stroke, and fill defaults when switching tools, and text edits no longer leave a selection active under another tool.

## [v2.1.0-windows] - 2026-11-13

### Fixed
- Keyboard shortcut labels in an already-open Settings window refresh when returning from onboarding after editing, clearing, or resetting a shortcut.

### Changed
- The welcome wizard now offers five quick preferences (launch at login, screenshot clipboard and editor behavior, video/GIF countdown, and save notifications) and editable Screenshot, Record Video, and Record GIF shortcuts. Changes apply immediately without resetting saved choices; shortcut recording uses the same validated flyout as Settings. Recording countdown uses a toggle with a shorter description, and the final page illustrates how to open Tiny Clips from the taskbar's system tray.
- The tray's Recent menu now shows the 10 newest items instead of 5.

### Added
- The Microsoft Store build has a **Support** page in Settings with three optional supporter plans, the same as the Mac App Store build: monthly, yearly, and one-time, at the prices the Store shows. Every feature stays free for everyone; a plan adds a Supporter badge in Settings as a thank-you. A heart in the tray popup opens the page. Direct and winget builds don't show the page or the heart, and supporter purchases aren't available to agents.
- Every Studio annotation has selection-based resize and rotation handles, plus a keyboard-accessible Rotation slider. Emoji sizing uses one Size slider, preserving existing projects' appearance. Agents use `scale`, area dimensions, and `rotation` through `studio.project.edit`.
- Studio annotations can be emoji: add one with the Annotate panel's Emoji tool or M, pick one of 24 common emoji in the panel, type or paste any other (**More emoji…** points to `Win + .`), and set its size and an optional soft shadow. Emoji are drawn in color in the preview and the export, and dragged to move. Agents add them with `studio.project.edit` (`kind` `emoji`, with `shadow`).
- Studio has new keys: `Shift+Left`/`Shift+Right` step the playhead a second, `Home`/`End` go to the start and the end of the trimmed video, and `Ctrl+D` duplicates the selected annotation, nudged a little and placed just above it.
- Studio annotations can also cover an area: rectangles and ellipses, with an outline, an optional see-through fill and rounded corners for rectangles, and redactions that blur, pixelate, or cover what is under them in a solid color and follow zooms. Add them from the Annotate panel or with H, E, and B, move one by dragging inside it, resize it by its corners, or set its size in the panel. Agents can add them with `studio.project.edit`.
- Studio's Captions panel is redesigned: a header with the caption count and language, a banner for what last happened, a searchable list that marks what it found, with the selected caption's editor under it and an **In the video** section folded away below with picture tiles for the four caption looks and segmented Size and Position controls. The caption at the playhead is highlighted and the list follows it; rows that need attention show a warning mark, with a count when there is more than one problem and the problems in its tooltip; and a selected caption opens in place to edit its text, nudge its start and end or set them at the playhead, split it at the playhead (or in the middle, between words, when the playhead is not inside it, such as right after selecting it), merge it with the next one, or delete it, each as one undo step. The panel's text is in sentence case. Agents do the same by replacing `captions.cues` with `studio.project.edit`.
- Studio's Auto fix now fixes captions that are too short or too fast to read even when they run back to back, as generated captions do: it borrows spare time from the captions around them, or joins one to its neighbor when there is none to borrow. **Next problem** (with how many captions need attention) and **Auto fix** sit above the caption list whenever there is something to fix, in place of a separate Checks section; Auto fix's tooltip says which problems need a manual edit, and it says how many problems are left. Agents get the same fixes from `studio.captions.fix`.
- Studio tells you when generating captions hears no speech, keeping the captions as they were, with **Try another model…** to choose a different one, and shows a notification when generating ends while Studio is behind other windows; clicking it brings Studio back. Agents get an `internal` error from `studio.captions.generate` instead of an empty set of captions.
- Studio can draw captions on the video: in the preview and in the picture of an export, in four looks, three sizes, and at the top or bottom. They are drawn over everything else and stay put during a zoom. Non-Latin text is shaped correctly. It is off by default. Agents can set it through `overlays.captions` in `studio.project.edit`.
- Studio can generate captions from a recording's sound, on this computer: **Generate** in the Captions panel, with a choice of speech models that are downloaded the first time they are used. The sound stays on the computer, it can be stopped, and Undo brings back what was there. Settings shows how much room the models take and deletes them. Agents can use `studio.captions.models` and `studio.captions.generate`.
- Studio projects can hold captions, shared with the macOS app: cues in source time, a reader and writer for SRT and WebVTT, and burn-in style settings. Agents can read and change them with `studio.project.get` and `studio.project.edit`.
- Studio has a Captions panel: import an SRT or WebVTT file, timed to the recording or to the edited video; correct or delete a caption; check for readability problems and fix what is safe to fix; and export the video's captions as SRT or WebVTT. Agents can do the same with `studio.captions.import`, `studio.captions.check`, `studio.captions.fix`, and `studio.captions.export`.

### Changed
- The What's New window now introduces 2.1: Agent control first, with a diagram of what it lets agents use, a reminder that it is off until you turn it on, and a button to its settings. Studio follows with its existing switch, which keeps your saved choice, then what's new in Studio and more to try. It appears once for returning users.
- The shared agent API no longer lists an unused Pro-required error.
- Closing Studio asks a clearer question. A recording that has not been saved as a project asks **Keep this recording?** with **Keep as draft** (the default), **Delete recording**, and **Cancel**. A project saved to a folder closes without a question unless it has changes, and then asks **Save changes?** with **Save**, **Don't save** (which puts back the project as it was last saved), and **Cancel**. Export is no longer offered when closing, and Esc asks **Close Studio?** only of a saved project without changes.
- Studio's annotation tools now fit in four columns and two rows, matching macOS.
- Studio's rectangle tool key is now H (was U), matching the macOS app.
- Studio's inspector uses segmented controls instead of radio buttons and short drop-downs for choices such as Layout, Transition, background style, camera side and shape, camera background, zoom focus, speed, annotation size, attach, and redaction style and strength.
- Studio **Export** now opens a flyout to choose the resolution (Source, 4K, 1440p, 1080p, 720p or 480p) and quality (Best, High, Standard or Small file), and shows the pixel size and estimated file size they come to. It starts at 1080p and High, and offers your last choice next time. A video keeps its canvas's shape and is never scaled up. Source exports the canvas at its own size, even past 4K; a size the PC's encoders cannot make fails with a message to choose 4K or smaller. Above 4K the bitrate grows with the pixel count instead of stopping at the 4K ceiling. Agents can pass `resolution` and `quality` to `studio.export`, list what is on offer with `studio.export.options`, and read or set the remembered choice as settings; omitted values now use that choice rather than the largest size, and the result reports the video `codec` written.

### Fixed
- Studio's inspector is wider so the Scene panel's "Side by side" layout label fits in its segmented control.
- Finishing the getting started wizard no longer closes the app; Tiny Clips keeps running in the system tray. Closing any other window as the last one open no longer exits it either.
- Studio's segmented choices remain usable while a screen reader is listening.
- Studio preview handles multiple shadowed emoji without failing and keeps every shadow when many are visible.
- Opening a capture picker from the tray no longer reapplies unchanged capture-exclusion settings to the hidden toolbar, including on the first capture after launch. The toolbar window is created only when opened to avoid an empty startup surface.
- The tray popup's agent control button now stays visible when agent control is off and offers **Turn on agent control**, instead of disappearing once it was turned off. The first time it is enabled from the tray, Settings opens to the Agent control setup instructions.
- Studio captions: a caption being typed is kept when generating captions or an agent's edit lands, and Undo and Redo no longer bring back stale text in the caption box. Agent `studio.captions.import` refuses an unknown `timing` instead of treating it as `recording`.
- Tiny Clips no longer runs in Windows Efficiency Mode. The tray library was putting the whole app at idle priority with EcoQoS, which delayed the tray popup, capture shortcuts, overlays, editors, and recordings, and could stop them responding at all while other apps were busy.
- The capture picker appears right away: it no longer captures every monitor before showing, for frames that were almost never used.
- Choosing an item from the tray popup's **Open folders** or **Recent** menu no longer leaves an empty white window on screen.
- Agent Control now preserves Studio gestures and existing annotated captures, reports saved screenshot dimensions accurately, persists agent activity, and cancels pending approvals when an agent disconnects.
- Revoking an agent cancels its pending approvals, and the CLI verifies the named-pipe owner before sending its token.
- GIF trim and frame export select the correct frames at fractional boundaries. CLI and MCP media exports support longer, configurable request deadlines.
- Studio window recordings now collect cursor positions and clicks for zoom suggestions and editable click visuals, even when click visuals are initially off. Positions follow the captured window as it moves or resizes, including mixed-DPI/negative-coordinate desktops, encoder cropping and resize letterboxing. Unavailable windows and uncaptured pixels are excluded instead of using a stale window origin.
- Imported Studio videos respect rotation metadata and mix all source audio tracks during export. Renaming, archiving, or temporarily disconnecting the source no longer loses saved edits.
- Studio handoff protects pending trimmer edits and prevents competing actions; the footer fits the minimum window width. Existing project links are checked before importing, and portable project saving explains why external videos cannot be saved as a folder.

### Added
- Studio can add arrows, callouts, and text over a video, from the tools in the new Annotate panel or with A, C, and T. Drag one on the preview to move it, or by a handle to move its tip, tail, or point, and it settles on the canvas's center lines. The panel sets their text, a style to start from, exact colors, a size slider, and drawing order, with what is attached to, exact position, and timing under Advanced, and a lane on the timeline moves and resizes them. A screen annotation follows zooms and crops; a frame annotation stays where it is. Agents edit the same list through `overlays.annotations` in `studio.project.edit`.
- The Studio timeline shows a lane only when it has something on it, including the existing scene, zoom, cut, and speed lanes, so a new project starts with just the trim bar. The buttons, keys, and inspector add the first of each.
- The welcome wizard now asks whether to start Tiny Clips when you sign in to Windows. It stays off unless you turn it on, and it can be changed later in Settings.
- Agent Control settings now show a CLI-only setup alongside both plugin install paths, with copyable `dnx` and global tool commands.
- Agent permissions are now yours to choose: the pairing prompt lists every scope as a checkbox with the agent's request pre-checked, and each paired agent in Settings → Agent control has a **Permissions** flyout that applies changes immediately without re-pairing. Sensitive scopes still ask every time, and a scope removed while an approval is open is re-checked before the command runs.
- Any video can now be opened in Studio from the video trimmer or the Clips Library (when Studio is on) to add zooms, backgrounds, cuts, and speed changes. Camera layouts and cursor-based auto-zoom are unavailable for videos without Studio data.
- Agents can trim videos and GIFs (`editor.trim`) and save a PNG frame (`editor.saveFrame`) without opening a trimmer; output is a new library item and the source is unchanged. Stale Studio edits return `conflict` instead of `busy`.
- The shared MCP server uses the official C# SDK, with SDK-client interoperability smoke checks and unchanged app-enforced pairing and scopes.
- Added shared CLI package/MCP smoke CI and separate NuGet publishing; Windows app CI now includes shared automation and root .NET configuration changes.
- MCP setup uses `dotnet dnx` with quiet restore to avoid Windows script-launch and first-run stdout issues.
- Added the shared `tinyclips` [Agent Plugin](https://agent-plugins.org/) at the repository root that bundles the MCP server and Skills.
- Agent Control settings and the Guide recommend the Agent Plugin, which bundles MCP setup and workflow Skills, with copyable repository URL, plugin installation, pairing, and connection-check commands. Manual MCP setup remains a separate alternative for agents without plugin support.
- **Agent control** (off by default): AI agents can drive Tiny Clips through the `tinyclips` CLI and MCP server over a per-user named pipe (`\\.\pipe\TinyClips.Automation.<user>`). Agents pair with an in-app approval and get scoped permissions (read, capture, record, edit, export, settings, delete, upload, discard). Deleting, uploading, discarding, and restarting a recording always ask again; unanswered prompts are denied after 2 minutes. Supports screenshots, OCR, explicit region/window targeting, structured screenshot annotations, targeted video/GIF/Studio recording, and scrolling screenshots with start/status/stop/cancel commands; Library list/reveal/copy/delete/upload, opening the editor and app windows, and an allowlist of settings. Targeted captures and recordings do not require interactive pickers, recordings save without opening a trimmer, and annotated output never overwrites its source. Scrolling input remains with the agent's own UI tools. Settings → Agent control shows the endpoint, paired agents (with Revoke), and the audit log; the tray shows when agent control is on and can turn it off.
- Agents can list/read Studio projects, make revision-checked undoable edits to an open Studio session or saved project, request click-based zoom suggestions, and export a new MP4 directly into the configured video folder without replacing an existing file.

## [v2.0.0-windows] - 2026-10-31

### Changed
- The Windows welcome tour now introduces Studio Mode and explains how to start a separate-layer recording and export an editable project.
- Window capture now uses a full-screen picker instead of a list. Screens dim and the window under the cursor is highlighted with its app, title and size. Click to capture it; Tab/Shift+Tab cycles windows, Enter selects, and Esc or right-click cancels. The picker hit-tests in true z-order, so a window behind another one or behind the taskbar is never picked. It works across every monitor and skips cloaked, minimized and invisible windows.

### Added
- Video trimmer **Copy frame** copies the selected frame at source resolution without saving a file. It preserves trim/export settings, reports clipboard failures, and cancels pending publication when the trimmer closes or deletion is requested.
- Capture flow tracing (`capture-flow-trace.log`) now times each step from stopping a recording to the Studio editor showing its first frame: screen file finalize, camera stop, project save, editor window creation and each preview open stage.
- Screenshot editor **Find sensitive text**, available from the Redact tool's side panel, uses on-device Windows OCR to suggest likely email addresses, phone numbers and IP addresses. Review image-aligned highlights in a keyboard-accessible flyout, approve or dismiss each suggestion, then apply approved opaque black redactions using the existing Undo, Copy and Save paths. Detection alone makes no edits, and may miss sensitive text; review the entire image before sharing.

### Fixed
- The Windows window picker now receives keyboard focus, so Tab, Enter, and Esc work straight away. Tab with one window re-announces it to screen readers. If a screen snapshot fails, the picker cancels with a notification instead of covering a monitor. Visible palettes, popups, and untitled windows now block the windows behind them, and fully transparent windows no longer block or highlight.
- The Windows tray popup now retains its controls and menu items: clicking only positions and opens it. Recent captures and Studio drafts refresh in the background, with external file changes checked every 30 seconds for five minutes after the popup was last opened (idle apps no longer poll); open Recent menus stay put until dismissed. Studio, recording status, hotkey help, text sizing, and themes update without rebuilding the popup. The Recent menu now shows a type icon per item instead of tiny thumbnails, so the tray no longer generates or decodes thumbnails or reads Studio posters.
- Settings no longer scans or purges temporary files on the UI thread, avoiding freezes of Settings and the shared tray/capture controls on Windows x64 and ARM64.
- Color-picker dropdown buttons now expose their contextual names to assistive technology in Studio and the screenshot editor.
- Studio button rows now respect their maximum width when deciding whether to hide decorative glyphs.
- StudioWindowCheck now includes the shared color picker, and project-folder tests no longer wait for a nonexistent UI post after an operation finishes.
- Studio recording now labels its capture picker as Studio, including its accessible mode name and pickers reopened after recording, while ordinary video remains Video.
- Studio keeps disabled and image backgrounds unchanged during binding refreshes, preserves single-color gradients when changing direction, restores the 45-degree default for null project values, and keeps solid presets single-color.
- Tray flyout, capture picker, and hidden capture-status windows now expose meaningful names to assistive technology.
- Settings paths in Windows update notifications now consistently use arrows.
- Teleprompter's text-file button now uses sentence case and a typographic ellipsis.
- Microphone and webcam loading labels now use a typographic ellipsis.
- Replaced three consecutive periods with an ellipsis in screenshot editor color buttons.
- Region selection hint no longer has extra spaces around the separator.
- Long monitor names in the screen picker now truncate with an ellipsis and show the full name on hover.
- Scrolling-capture status messages now wrap instead of being clipped.
- Screen picker cards now expose each display's name to screen readers.
- Failed or cancelled scrolling-capture setup now closes its panel and removes service subscriptions so subsequent captures are not blocked.
- StudioWindowCheck builds with the capture inclusion setting and keeps its test window capturable.
- Recording still stops and finalizes if Windows cannot safely show the processing indicator. Multi-monitor region selection closes already-created overlays if a later overlay cannot be created or activated.
- Windows CI no longer builds for README/changelog-only or unrelated configuration changes, and skips whole Windows jobs when no build inputs changed.

### Changed
- The Studio editor opens its project and preview while its window is being built, instead of after the window appears, so the editor is ready sooner after a recording stops.
- The countdown before a video, Studio or GIF recording now appears right away; the recording pipeline is prepared in the background while it runs instead of first holding up the countdown.
- Studio now defaults on for new installs and returning users without a saved preference. Saved on/off choices are preserved, resetting settings restores Studio on, and the refreshed 2.0 welcome-back introduction explains the default and offers the same switch. Record Video and its hotkey remain ordinary recordings.
- Screenshot and GIF settings now follow Video's quality and before/after grouping, with flat quality cards, accessible section headings, and live screenshot re-capture in collapsed Advanced settings. Existing options and capture behavior are unchanged.
- Restored the original blue focus-bracket app, tray, tile, Store, and splash icons, ending the paperclip mascot trial early. Regenerate Windows icons with `python windows/tools/generate-icons.py`.
- Refreshed Analytics with full-width, resize-aware daily, weekday, and hourly charts. Select bars with the mouse, touch, or keyboard for persistent capture details; hover for tooltips. Sparse date/hour labels keep the 30-day and 24-hour views readable, with the existing range, type filters, totals, and local history preserved.
- GitHub-hosted Windows .NET CI, release packaging, and build-mode launch smoke place NuGet packages and HTTP cache under the runner's actual temporary directory. The test-only remote cache follows the new package path with a fresh key; build jobs still do not use remote package caching. Explicit ARM64 local-NVMe storage and publishing approvals are preserved. A small cold-cache x64 pilot supports faster restore; no ARM64 or warm-cache speedup is claimed.
- Ordinary Windows CI cancels superseded pull-request runs; non-PR runs use unique concurrency groups so documentation-only pushes cannot cancel source validation. NuGet packages are cached only for tests, keyed by architecture, SDK, and dependency inputs. Build-job caches were excluded because transfer overhead outweighed restore savings. All package inspections and test suites remain enabled; release, Store publishing, and launch smoke are unchanged.
- Added an opt-in local-NVMe ReFS Dev Drive pilot to ARM64 build-mode Windows Launch Smoke
  jobs, moving the workspace, temporary files, and NuGet caches before checkout. Other builds
  keep their existing storage; the pilot warns and falls back if no suitable disk is available.
- Studio now remembers each project's saved location across restarts. **Save project** (Ctrl+S) updates it; **Save project as...** (Ctrl+Shift+S) chooses a new location. Opening a saved project links explicit Save back to its original folder, while internal autosave stays local.
- Studio video export now asks for a filename and destination, starting in the saved project folder or the configured video folder. Confirmed overwrites preserve the previous video if rendering fails or is cancelled, and later project saves preserve exported videos in the project folder.
- Studio save/export safety checks now preserve late unrelated asset collisions, verify approved output file identity/change versions, and resolve directory aliases before protecting project data and source recordings.
- Set the Windows app version to **2.0.0** (package version **2.0.0.0**) for direct and Microsoft Store builds, including assembly version metadata.
- Microsoft Store uploads now include crash-report symbols for x64 and ARM64. Packaging and
  submission fail if the upload is missing matching app or core symbols, and symbol-tool
  prerequisites are resolved explicitly instead of silently skipping symbol generation.
- Video recording options are now grouped by timing, with GPU pipeline, encoder, and audio timing
  controls in collapsed Advanced settings.

### Added
- Studio backgrounds now support custom solid and gradient colors, plus adjustable gradient direction. The preview and exported video use the same direction.
- Screenshot settings now let you choose the default editor tool, starting with Move / select for new editor sessions.
- Screenshot backgrounds can use a local PNG, JPEG, or WebP image, with centered Fill or Fit placement in the preview, saved image, and clipboard copy. Images stay in the current editor only; Remove or Reset clears the background. Animated images, images above 32 megapixels, and dimensions exceeding the graphics device's bitmap limit are rejected.
- Added **Include Tiny Clips in captures** in General settings for demos. Off by default, it controls app windows, capture controls and window selection starting with the next capture after any active recording ends. The teleprompter and live webcam preview remain excluded; the recorded camera is unchanged.
- Added manual GitHub Copilot app run buttons for Windows x64 and ARM64, using `dotnet run` to build and launch with package identity.
- **What's New introduces Studio.** A new illustrated screen-and-camera composition and editing highlights explain the early preview, with a switch to enable it right there. It appears once per content revision for existing users, not on every app update; new installs keep the onboarding tour. The switch is saved, and ordinary video recording stays unchanged.
- **Tiny Clips Studio (early preview, on by default unless a preference is saved).** Studio records the screen and the camera
  as separate layers and opens an editor when the recording ends. Pick a background and padding,
  round the screen card, choose a camera shape and one of four layouts (screen only, camera
  bubble, side by side, camera only), drag the bubble where you want it, trim the start and end,
  and export an MP4. The project stays editable afterward: reopen it from **Open in Studio…** in
  the Clips Library, from Recent captures, or from the drafts list in Settings › Studio, which
  also sets how long projects are kept and how much disk space they may use.
  - **Projects as folders.** **Save project…** saves a copy of a project as an ordinary folder
    with a name and in a place you choose: the recordings, and a `.tinyclips` file that opens
    them in Studio again, on this PC or another. It is in the **Project** menu of the editor's
    header, in the Project panel, and on **Ctrl+S**. The editor takes no edits while the
    recordings are copied, and **Cancel** or **Esc** stops the copy and leaves nothing behind.
    Saving under a name where a saved project already is asks before it replaces it, and
    replaces only a folder that holds nothing but that project: a folder that holds anything
    else is left as it is, and the dialog says which file is in the way. **Open project…** (the
    Project menu, **Ctrl+O**, or Settings › Studio › Projects) and opening a `.tinyclips` file
    from File Explorer copy the project into Studio as a new draft and open that; the folder
    is only read. **Open recent** in the Project menu lists the other projects, the one opened
    last first. **Delete project…**, in the Project menu and the Project panel, asks first,
    then closes the editor and deletes the project; videos you exported and folders you saved
    it to are not deleted. A recording kept as a draft is listed in the tray's **Recent
    captures** as "Name — Studio project", with the date and its poster. (#429)
  - **Zooms.** Press **Z** or choose **Add zoom** to zoom in on the screen recording at the
    playhead. Zooms sit on a lane above the trim bar: drag one to move it, or drag the handle at
    one of its ends to change when it starts or stops. The **Zoom** panel of the inspector
    steps through the
    zooms and sets each one's zoom level, whether its focus is a fixed point or follows the
    pointer, when it starts and ends, and how long it takes to zoom in and out. **Suggest zooms** adds
    zooms where you clicked during the recording, and **Remove suggestions** takes away the
    suggestions you have not changed. **Delete** removes the selected zoom.
  - **Crops.** The **Left**, **Top**, **Right**, and **Bottom** sliders in the **Crop** group of
    the Screen and of the Camera panel cut the edges off the screen recording or the camera,
    and **Reset crop** brings them back. The group is closed while nothing is cropped, stays
    open once one of its sliders has been moved, and says "Cropped" when it is closed over a
    crop.
  - **Scenes.** In a recording with a camera, press **S** or choose **Split** to start a new scene
    at the playhead. Each scene has its own layout and its own camera position, so a video can
    go from the camera bubble to side by side and back. Scenes sit on a lane at the top of the
    timeline: press one to go to it, or drag the line between two to change when the later one
    begins. The **Scene** panel of the inspector steps through the scenes, and sets a scene's
    layout, when it starts, and whether its transition is instant or the screen and the camera
    move into place, and how long that takes. The Scene and Camera panels show and change the
    scene the playhead is in. **Delete scene**, or **Delete** while the scene lane has the keyboard focus,
    removes that scene, and the scene before it then lasts until the next one.
  - **Cuts.** Press **X** or choose **Cut** to take a second out of the video at the playhead.
    Cuts sit on a lane above the trim bar, and the trim bar shows a gap where each one is: drag
    a cut to move it, or drag the handle at one of its ends to change where it starts or
    stops. The **Cut**
    panel of the inspector steps through the cuts and sets where each one starts and ends.
    **Delete** or **Delete cut** puts the stretch back into the video. The time above the
    timeline counts the video as it will be exported, without what is cut out.
  - **Speed.** Press **R** or choose **Speed** to have the video play the two seconds from the
    playhead twice as fast. Speed changes sit on a lane between the cuts and the trim bar: drag
    one to move it, or drag the handle at one of its ends to change where it starts or stops.
    The **Speed**
    panel of the inspector steps through them and sets how fast each stretch plays (0.25×,
    0.5×, 1.5×, 2×, 4×, or 8×) and where it starts and ends, and says how long the stretch then
    takes. A stretch at another speed plays without sound. **Delete** or **Delete speed change**
    makes the stretch play at the recording's own speed again. The time above the timeline
    counts the video as it will be exported, so a faster stretch makes it shorter and a slower
    one longer.
  - **Volume.** The **Audio** panel of the inspector has a **Volume** slider under **Mute**,
    from 0% (silent) to 100% (as recorded), in steps of 5%. The preview plays at that volume
    and the exported video has it; a video is never louder than its recording. While **Mute**
    is on, the slider is switched off and keeps its value. A drag is one step to undo. The
    volume is saved with the project as `audio.volume`.
  - **Handles on the lanes.** A zoom, a cut, and a speed change show a handle at each end, 8
    pixels wide, with the resize pointer over it: drag it to make the stretch longer or
    shorter. The handles are faint until the pointer is over the block or the block is
    selected. A block too narrow to hold them, under 28 pixels, such as a new cut in a long
    recording, could not be resized by dragging before: select it, and it gets a handle
    outside each end. The **Start** and **End** rows of the Zoom, Cut, and Speed panels do the
    same from the keyboard and with a screen reader, which is not given the handles. (#427)
  - Studio has a page of its own in Settings, **Studio**, after Video: the switch, how a
    Studio recording is started, project storage, and the drafts.
    To try it, switch on **Tiny Clips Studio (Preview)** in Settings › Studio. Then choose
    **Studio** in the tray menu, a fourth button between Video and GIF that is there while
    Studio is switched on. The recording setup panel says **Studio** for such a recording.
    **Record video**, from the
    tray menu or with its hotkey, always makes an ordinary recording, and **Open trimmer after
    recording** in Settings › Video decides what that one does, as before. Studio recording
    has no hotkey yet. Switching Studio off again hides it and deletes nothing. Projects are
    stored with the app, so uninstalling Tiny Clips or resetting it in Windows Settings deletes
    them; exported videos stay, and so does a project that was saved as a folder with **Save
    project…**.
  - **Camera background.** **Camera background** in the Camera panel keeps the camera picture as
    it is, blurs everything but you, or removes it so that only you stand in front of the screen.
    The people are found on your PC with the MediaPipe Selfie Segmentation model, which ships
    with Tiny Clips under the Apache License 2.0; see **Third-party notices** in Settings ›
    About.
  - **Keeping and saving.** **Keep this project** in the Project panel pins a project against the
    storage cleanup. The storage limit counts only the exported projects that cleanup may
    remove, so drafts never push one out, and it never removes the project you opened last. A
    project whose exported video is no longer where it was saved, or has been replaced by
    another file of the same name, is kept and listed with the drafts again. Each draft in
    Settings › Studio, and an editor that cannot show its project, has **Save the screen
    recording**, which saves the recording as an ordinary video.
  - Keys in the editor: **Space** plays or pauses, **Left** and **Right** step a frame, **I** and
    **O** start and end the video at the playhead, **S** splits the scene, **Z** adds a zoom,
    **X** starts a cut, and **R** changes the speed at the playhead, **Delete** removes the
    selected zoom, cut, or speed change, **1** to **4** choose the layout of the scene the
    playhead is in, **Ctrl+Z** and **Ctrl+Y** undo and redo, **Ctrl+E** exports, **Ctrl+O**
    opens a saved project, **Ctrl+S** saves this one as a folder, and **Esc** stops an export
    or a save. While a lane has the keyboard focus, **Left** and **Right** go to the
    scene, zoom, cut, or speed change before and after, and **Home** and **End** to the first
    and the last. While you drag something, the keys that change the video do nothing;
    **Space** and the arrow keys still work.
  - **Esc closes the editor**, the way its close button does. A recording that was never
    exported asks what to do with it, as it does from the close button. A project that was
    exported asks "Close Studio?" first, unless **Confirm before closing editors with Esc** is
    turned off in General settings; nothing is lost either way, because Studio saves every edit
    as it is made. While an export runs, Esc only stops the export. An open drop-down list
    keeps the key for itself, and Esc that is held down, or pressed with Ctrl, Shift, or Alt,
    does nothing.
  - **The inspector shows one panel at a time.** A rail down its outer edge has an item for each
    panel: **Scene**, **Background**, **Screen**, **Camera**, **Zoom**, **Cut**, **Speed**,
    **Audio**, and **Project** (a recording without a camera has no Scene and no Camera). The
    chosen panel shows under its name, and the others are out of the way: for a pointer, for
    the Tab key, and for a screen reader. The rail is one tab stop, and Up, Down, Home, and End
    choose a panel. Selecting or adding a zoom, a cut, or a speed change, splitting or going to
    a scene, and dragging the camera in the preview show that panel by themselves; undo, redo,
    the layout keys, playing, and scrubbing leave the panel alone. When the panel that had the
    keyboard focus goes away, the focus is on the rail's item for the new panel. When a key
    takes away the control that had it, as **Delete** does with the selected zoom's, the focus
    stays in the inspector: on the next control of the panel, or on the rail's item for the
    panel on show when the panel has none after it. **Space** plays and pauses from the rail's
    chosen item, as it does from a slider. A panel without a zoom, a cut, or a speed change
    says how to add the first one.
  - **Icons on the editor's buttons.** The buttons that edit have an icon before their words:
    **Split**, **Add zoom**, **Cut**, **Speed**, **Start here**, and **End here** over the
    timeline; **Split scene**, **Add zoom**, **Suggest zooms**, **Remove suggestions**,
    **Add cut**, **Add speed change**, the four **Delete** buttons, **Reset crop**,
    **Show scene**, and **Save as default look** in the inspector; and
    **Save the screen recording** on a project that cannot be opened. A button that adds a
    zoom, a cut, or a speed change has the icon of that panel on the rail, and so does
    **Show scene**. The icons are decoration: every button keeps its words, and a screen reader
    hears the name it heard before. Where a button has no room for its icon, as at a large
    text size, the icon gives way and the words stay.
  - Known limits: window recordings keep no click or cursor data, so zooms cannot be suggested
    for them and a zoom cannot follow the pointer in them, and the cursor is part of the screen
    layer. The live preview does not play a speed change at its speed yet: it shows the stretch
    at the recording's own speed, while the time above the timeline and the exported video have
    the speed.

## [v1.9.0-windows] - 2026-10-16

### Added
- **Gradient direction** — choose any direction from 0° to 360° for screenshot-editor gradient backgrounds; the preview and exported image stay in sync. (#463)
- **Custom gradient colors** — choose independent custom colors for both ends of a screenshot-editor gradient.

### Changed
- **Capture picker parity** — Text recognition remains available from the tray and a configurable global
  shortcut, but no longer appears as a duplicate option in the screenshot picker. (#452)
- Only the **Screenshot**, **Record Video**, and **Record GIF** global shortcuts are assigned by
  default. **Recognize Text (OCR)** now starts unbound, alongside the direct Screenshot region,
  window, and screen shortcuts, and can be set in Settings → Keyboard shortcuts. (#451)
- **Screenshot editor first open** now lets window activation return before beginning the initial
  image load. File access or captured-frame copying starts from a low-priority UI-thread callback
  after activation, while close/reset race protection and image-loading behavior remain unchanged.
  This removes demonstrated constructor work without claiming unmeasured native latency gains. (#409)

### Fixed
- Screenshot-editor background preset captions now match the selected style, and custom color
  selection opens in a native WinUI picker dialog instead of being clipped inside the inspector.
  The picker follows the editor's current theme and closes before any discard confirmation appears.

## [v1.8.3-windows] - 2026-10-12

### Added
- **Text box styles** — Screenshot text annotations can use Plain, Light, Dark, or Accent
  presets and custom background, border, padding, and corner settings. The choice applies to the
  selected text or the next text annotation and resets with each editor window. (#435)
- **Direct screenshot screen hotkey** — An optional global shortcut can now skip the capture picker
  and capture a screen directly. It is unbound by default and configurable in Settings → Keyboard
  shortcuts. (#440)
- **Actual-size screenshot zoom** — The screenshot editor adds a 1:1 option beside Fit, displaying
  one captured pixel per physical display pixel and remembering the chosen mode for the next editor. (#436)
- The quick in-app feedback form now lets you choose a bug report or feature request and opens the matching GitHub template with app and Windows details.
- **Esc closes the screenshot editor, video trimmer, and GIF trimmer.** A new General setting,
  **Confirm before closing editors with Esc** (on by default), asks first: "Discard changes?"
  when edits or trim changes are unsaved, and a plain close confirmation otherwise. Turn it off
  and Esc closes right away, discarding anything unsaved. In the editor, Esc clears a crop
  selection before it closes anything, and Esc in a text box never closes the window. In the
  trimmers, a confirmed Esc behaves like **Cancel** and keeps the original; trim range and
  "Remove audio" count as unsaved for video, frame range and speed for GIFs. Esc is ignored
  while a save, export, or delete is running. (#396)
- **Tiny Clips Studio (early preview, off by default).** Studio records the screen and the camera
  as separate layers and opens an editor when the recording ends. Pick a background and padding,
  round the screen card, choose a camera shape and one of four layouts (screen only, camera
  bubble, side by side, camera only), drag the bubble where you want it, trim the start and end,
  and export an MP4. The project stays editable afterward: reopen it from **Open in Studio…** in
  the Clips Library, from Recent captures, or from the drafts list in Settings › Studio, which
  also sets how long projects are kept and how much disk space they may use.
  - **Projects as folders.** **Save project…** saves a copy of a project as an ordinary folder
    with a name and in a place you choose: the recordings, and a `.tinyclips` file that opens
    them in Studio again, on this PC or another. It is in the **Project** menu of the editor's
    header, in the Project panel, and on **Ctrl+S**. The editor takes no edits while the
    recordings are copied, and **Cancel** or **Esc** stops the copy and leaves nothing behind.
    Saving under a name where a saved project already is asks before it replaces it, and
    replaces only a folder that holds nothing but that project: a folder that holds anything
    else is left as it is, and the dialog says which file is in the way. **Open project…** (the
    Project menu, **Ctrl+O**, or Settings › Studio › Projects) and opening a `.tinyclips` file
    from File Explorer copy the project into Studio as a new draft and open that; the folder
    is only read. **Open recent** in the Project menu lists the other projects, the one opened
    last first. **Delete project…**, in the Project menu and the Project panel, asks first,
    then closes the editor and deletes the project; videos you exported and folders you saved
    it to are not deleted. A recording kept as a draft is listed in the tray's **Recent
    captures** as "Name — Studio project", with the date and its poster. (#429)
  - **Zooms.** Press **Z** or choose **Add zoom** to zoom in on the screen recording at the
    playhead. Zooms sit on a lane above the trim bar: drag one to move it, or drag the handle at
    one of its ends to change when it starts or stops. The **Zoom** panel of the inspector
    steps through the
    zooms and sets each one's zoom level, whether its focus is a fixed point or follows the
    pointer, when it starts and ends, and how long it takes to zoom in and out. **Suggest zooms** adds
    zooms where you clicked during the recording, and **Remove suggestions** takes away the
    suggestions you have not changed. **Delete** removes the selected zoom.
  - **Crops.** The **Left**, **Top**, **Right**, and **Bottom** sliders in the **Crop** group of
    the Screen and of the Camera panel cut the edges off the screen recording or the camera,
    and **Reset crop** brings them back. The group is closed while nothing is cropped, stays
    open once one of its sliders has been moved, and says "Cropped" when it is closed over a
    crop.
  - **Scenes.** In a recording with a camera, press **S** or choose **Split** to start a new scene
    at the playhead. Each scene has its own layout and its own camera position, so a video can
    go from the camera bubble to side by side and back. Scenes sit on a lane at the top of the
    timeline: press one to go to it, or drag the line between two to change when the later one
    begins. The **Scene** panel of the inspector steps through the scenes, and sets a scene's
    layout, when it starts, and whether its transition is instant or the screen and the camera
    move into place, and how long that takes. The Scene and Camera panels show and change the
    scene the playhead is in. **Delete scene**, or **Delete** while the scene lane has the keyboard focus,
    removes that scene, and the scene before it then lasts until the next one.
  - **Cuts.** Press **X** or choose **Cut** to take a second out of the video at the playhead.
    Cuts sit on a lane above the trim bar, and the trim bar shows a gap where each one is: drag
    a cut to move it, or drag the handle at one of its ends to change where it starts or
    stops. The **Cut**
    panel of the inspector steps through the cuts and sets where each one starts and ends.
    **Delete** or **Delete cut** puts the stretch back into the video. The time above the
    timeline counts the video as it will be exported, without what is cut out.
  - **Speed.** Press **R** or choose **Speed** to have the video play the two seconds from the
    playhead twice as fast. Speed changes sit on a lane between the cuts and the trim bar: drag
    one to move it, or drag the handle at one of its ends to change where it starts or stops.
    The **Speed**
    panel of the inspector steps through them and sets how fast each stretch plays (0.25×,
    0.5×, 1.5×, 2×, 4×, or 8×) and where it starts and ends, and says how long the stretch then
    takes. A stretch at another speed plays without sound. **Delete** or **Delete speed change**
    makes the stretch play at the recording's own speed again. The time above the timeline
    counts the video as it will be exported, so a faster stretch makes it shorter and a slower
    one longer.
  - **Volume.** The **Audio** panel of the inspector has a **Volume** slider under **Mute**,
    from 0% (silent) to 100% (as recorded), in steps of 5%. The preview plays at that volume
    and the exported video has it; a video is never louder than its recording. While **Mute**
    is on, the slider is switched off and keeps its value. A drag is one step to undo. The
    volume is saved with the project as `audio.volume`.
  - **Handles on the lanes.** A zoom, a cut, and a speed change show a handle at each end, 8
    pixels wide, with the resize pointer over it: drag it to make the stretch longer or
    shorter. The handles are faint until the pointer is over the block or the block is
    selected. A block too narrow to hold them, under 28 pixels, such as a new cut in a long
    recording, could not be resized by dragging before: select it, and it gets a handle
    outside each end. The **Start** and **End** rows of the Zoom, Cut, and Speed panels do the
    same from the keyboard and with a screen reader, which is not given the handles. (#427)
  - Studio has a page of its own in Settings, **Studio**, after Video: the switch, how a
    Studio recording is started, project storage, and the drafts.
    To try it, switch on **Tiny Clips Studio (Preview)** in Settings › Studio. Then choose
    **Studio** in the tray menu, a fourth button between Video and GIF that is there while
    Studio is switched on. The recording setup panel says **Studio** for such a recording.
    **Record video**, from the
    tray menu or with its hotkey, always makes an ordinary recording, and **Open trimmer after
    recording** in Settings › Video decides what that one does, as before. Studio recording
    has no hotkey yet. Switching Studio off again hides it and deletes nothing. Projects are
    stored with the app, so uninstalling Tiny Clips or resetting it in Windows Settings deletes
    them; exported videos stay, and so does a project that was saved as a folder with **Save
    project…**.
  - **Camera background.** **Camera background** in the Camera panel keeps the camera picture as
    it is, blurs everything but you, or removes it so that only you stand in front of the screen.
    The people are found on your PC with the MediaPipe Selfie Segmentation model, which ships
    with Tiny Clips under the Apache License 2.0; see **Third-party notices** in Settings ›
    About.
  - **Keeping and saving.** **Keep this project** in the Project panel pins a project against the
    storage cleanup. The storage limit counts only the exported projects that cleanup may
    remove, so drafts never push one out, and it never removes the project you opened last. A
    project whose exported video is no longer where it was saved, or has been replaced by
    another file of the same name, is kept and listed with the drafts again. Each draft in
    Settings › Studio, and an editor that cannot show its project, has **Save the screen
    recording**, which saves the recording as an ordinary video.
  - Keys in the editor: **Space** plays or pauses, **Left** and **Right** step a frame, **I** and
    **O** start and end the video at the playhead, **S** splits the scene, **Z** adds a zoom,
    **X** starts a cut, and **R** changes the speed at the playhead, **Delete** removes the
    selected zoom, cut, or speed change, **1** to **4** choose the layout of the scene the
    playhead is in, **Ctrl+Z** and **Ctrl+Y** undo and redo, **Ctrl+E** exports, **Ctrl+O**
    opens a saved project, **Ctrl+S** saves this one as a folder, and **Esc** stops an export
    or a save. While a lane has the keyboard focus, **Left** and **Right** go to the
    scene, zoom, cut, or speed change before and after, and **Home** and **End** to the first
    and the last. While you drag something, the keys that change the video do nothing;
    **Space** and the arrow keys still work.
  - **Esc closes the editor**, the way its close button does. A recording that was never
    exported asks what to do with it, as it does from the close button. A project that was
    exported asks "Close Studio?" first, unless **Confirm before closing editors with Esc** is
    turned off in General settings; nothing is lost either way, because Studio saves every edit
    as it is made. While an export runs, Esc only stops the export. An open drop-down list
    keeps the key for itself, and Esc that is held down, or pressed with Ctrl, Shift, or Alt,
    does nothing.
  - **The inspector shows one panel at a time.** A rail down its outer edge has an item for each
    panel: **Scene**, **Background**, **Screen**, **Camera**, **Zoom**, **Cut**, **Speed**,
    **Audio**, and **Project** (a recording without a camera has no Scene and no Camera). The
    chosen panel shows under its name, and the others are out of the way: for a pointer, for
    the Tab key, and for a screen reader. The rail is one tab stop, and Up, Down, Home, and End
    choose a panel. Selecting or adding a zoom, a cut, or a speed change, splitting or going to
    a scene, and dragging the camera in the preview show that panel by themselves; undo, redo,
    the layout keys, playing, and scrubbing leave the panel alone. When the panel that had the
    keyboard focus goes away, the focus is on the rail's item for the new panel. When a key
    takes away the control that had it, as **Delete** does with the selected zoom's, the focus
    stays in the inspector: on the next control of the panel, or on the rail's item for the
    panel on show when the panel has none after it. **Space** plays and pauses from the rail's
    chosen item, as it does from a slider. A panel without a zoom, a cut, or a speed change
    says how to add the first one.
  - **Icons on the editor's buttons.** The buttons that edit have an icon before their words:
    **Split**, **Add zoom**, **Cut**, **Speed**, **Start here**, and **End here** over the
    timeline; **Split scene**, **Add zoom**, **Suggest zooms**, **Remove suggestions**,
    **Add cut**, **Add speed change**, the four **Delete** buttons, **Reset crop**,
    **Show scene**, and **Save as default look** in the inspector; and
    **Save the screen recording** on a project that cannot be opened. A button that adds a
    zoom, a cut, or a speed change has the icon of that panel on the rail, and so does
    **Show scene**. The icons are decoration: every button keeps its words, and a screen reader
    hears the name it heard before. Where a button has no room for its icon, as at a large
    text size, the icon gives way and the words stay.
  - Known limits: window recordings keep no click or cursor data, so zooms cannot be suggested
    for them and a zoom cannot follow the pointer in them, and the cursor is part of the screen
    layer. The live preview does not play a speed change at its speed yet: it shows the stretch
    at the recording's own speed, while the time above the timeline and the exported video have
    the speed.

### Changed
- The **Screenshot Region**, **Screenshot Screen**, and **Screenshot Window** shortcuts now use the same icons in Settings as in the capture picker.

### Fixed
- Text controls in the screenshot editor now clear when Select has no text annotation selected,
  so changing text defaults cannot unexpectedly affect unrelated editor or export state. (#435)
- **Keyboard shortcuts can be deleted, and changing one no longer fails because another shortcut is
  unavailable.** Every shortcut now has a **Delete** action that leaves it unbound; **Reset** still
  restores its default. Settings evaluates Windows registration errors for the shortcut being
  edited, while still rejecting a genuine conflict for that shortcut or a failure of the global
  hotkey service. Pre-existing conflicts on other shortcuts remain reported in diagnostics without
  rolling back an unrelated edit. (#437)
- **Region-selection outlines no longer remain stuck after canceling or exiting.** The active
  capture flow now owns and cancels every region-selector window, including selectors shown on
  multiple monitors, and avoids closing the selected window twice. (#425)
- **Starting Tiny Clips again while it is running, or opening a file with it, no longer does
  nothing now and then.** The running app read what the second launch handed over only after
  that launch had ended, and when it was a moment late there was nothing left to read: no tray
  menu came up, and a picture chosen with "Open with" did not open. It is read at once now.
- **A video recording that fails to start no longer deletes the previous one.** The cleanup after
  a failed start deleted the file the recorder had last written. Until the new recording had a
  file of its own, that was the video of the recording before it, saved and finished. The same
  cleanup runs when a countdown is cancelled while the recorder is still getting ready. A start
  now forgets the previous file before it does anything else.
- **Recording diagnostics distinguish requests from observed execution.** Schema-2 reports preserve
  legacy JSON fields while adding actual capture/encoder backends, D3D hardware/WARP selection,
  explicit unverified hardware encoding, preparation/active/pause/finalization timings, sample
  submission accounting, separate CPU skipped-tick and GPU overrun event/slot counters, and normal
  static-frame repeats. The benchmark establishes DPI awareness before monitor queries; both
  capture paths report clipping and even-size crops consistently. Local process diagnostics use
  target-process API and loaded-runtime evidence, leaving missing/conflicting evidence explicit.
  Video and GIF click overlays use the clipped capture origin so negative-origin requests stay aligned.
  CPU borrowed-frame integration retains fixed resize dimensions and counts processing-gate
  contention without double submission; both encoder paths retain actual-acceptance accounting.
  Added deterministic accounting, geometry, serialization and architecture tests. (#404)
- **CPU video recording creates fewer full-frame pixel arrays.** The explicit CPU path and GPU
  startup fallback reuse private capture/overlay buffers. The low-latency encoder copies directly
  into its own bottom-up buffer, while the standard encoder retains one independent array instead
  of three. GIF and scrolling snapshots remain safe to retain, and stopping waits for borrowed
  frame processing before disposing the encoder. Resized windows keep the configured video
  dimensions with black letterboxing instead of submitting short encoder samples. (#407)
- **Settings navigation no longer reloads unrelated preferences or external state.** First
  realization restores only that section's scalar settings, preserving protection against
  initial TwoWay-binding write-backs. Uploadcare credential status and teleprompter text load
  only when their sections are first realized and stay cached until relevant mutations or
  reopening. Rapid navigation preserves edits in already-loaded sections and pending transcript
  saves; late device, launch-at-login, and file-picker results are ignored after closing.
  Unreadable transcripts show an inline error instead of being cached as empty text. (#405)
- **Screenshot-editor exports no longer resample twice.** Save and Copy composite directly at
  the requested output size, including 100%, with one explicit final bitmap readback. Rendering,
  redaction-preview processing, and encoding run on workers using immutable document snapshots.
  Superseded previews and clipboard results are discarded; Reset and closure cancel pending work
  without disposing its source pixels early. Saving an older snapshot keeps newer edits dirty,
  repeated output requests are coalesced, and canceled/failed saves preserve the previous file.
  Background, frame, padding, shadow, corner, alignment, and scale changes now count as edits. (#406)
  These implementation changes do not complete #406: native x64/ARM64 runtime, fidelity, and
  responsiveness validation is still pending, and no measured speedup is claimed.
- **Clips Library batches sidebar updates.** Loading or refreshing many distinct tags and
  collections no longer synchronously rebuilds the entire navigation tree for each insertion.
  One queued update uses the final entries and is skipped if the window closes first. (#409)
- **Recording branding is prepared before the frame pump starts.** Badge font initialization and
  rasterization now run on a worker; GPU upload finishes before capture callbacks start. CPU and
  GPU recording draws use only prepared resources, preserving badge appearance and placement.
  Cancellation waits for preparation before cleanup, failures remain best-effort, and separate
  local preparation timings no longer get mixed into the first frame's branding work. (#408)
- **Screenshots respect the File Explorer reveal setting.** With "Reveal in File Explorer after
  capture" off, capturing a screenshot with the editor disabled no longer opens Explorer.
  Scrolling captures and the saved-file fallback when the screenshot editor fails to open also
  honor this setting; saving and clipboard copying are unchanged. (#397)
- **Screenshot editor output resolution is accessible to screen readers.** The output-resolution
  button now includes the current export dimensions in its accessible name, without opening the
  scale flyout, and stays in sync when the image, crop, padding, frame, or output scale changes.
  Closing during file loading, captured-frame copying, or Reset now discards late bitmap results
  without restoring dimensions or previews on the closed editor.
- **Only one copy of Tiny Clips runs at a time.** Starting Tiny Clips while it was already running
  used to start a second copy with its own tray icon; the two competed for the global hotkeys.
  A second launch now opens the tray menu of the copy that is already running, and
  **Open with > Tiny Clips** opens the image in that same copy.

## [v1.8.2-windows] - 2026-10-03

### Changed
- **Direct and winget builds no longer use NativeAOT.** They now run on the same .NET runtime as
  the Microsoft Store build. The .NET runtime and Windows App SDK are still bundled, so nothing
  else needs to be installed, but the download is larger (about 105 MiB for x64, up from about
  35 MiB).

### Fixed
- **Recording setup no longer crashes in direct and winget installs.** In 1.8.1, closing the
  video or GIF recording setup window crashed Tiny Clips.
- **The Clips Library opens again in direct and winget installs.** In 1.8.1, opening it crashed
  Tiny Clips.

  Both were failures that only happened in the NativeAOT build; Microsoft Store installs were
  not affected.

## [v1.8.1-windows] - 2026-10-03

### Changed
- **Screenshot editor opens with the Select tool.** The editor previously started on Crop; it now
  starts on Select, matching macOS. Press **C** or choose **Crop** in the tool rail to crop, then
  **Apply crop** as before.

### Fixed
- **The screenshot editor opens again in direct and winget installs.** In the 1.8.0 direct build
  the editor never appeared after a capture or **Open with**, and Tiny Clips could then crash.
  The emoji quick-pick list was handed to the UI in a form the NativeAOT build cannot expose to
  XAML. Microsoft Store installs were not affected. The Clips Library default view, sort, and
  filter lists in Settings used the same pattern and were changed the same way.
- **Direct and winget installs no longer crash on their first launch.** The 1.8.0 direct MSIX
  embedded its App Installer auto-update configuration, and the first launch after installing
  exited immediately (`0xC0000409`) on x64 and ARM64; launching again worked. This also failed
  winget validation. The MSIX no longer embeds that configuration. Installing through the
  `.appinstaller` still updates automatically; installs from the MSIX file or winget update
  through `winget upgrade` or the in-app update check.

## [v1.8.0-windows] - 2026-09-28

### Added
- **WebP screenshot saving.** Choose WebP in Screenshot settings to save captures as `.webp`
  with the configured scale and quality; the screenshot editor can also Save a copy as WebP,
  and the Clips Library recognizes WebP screenshots.
- **Video and GIF trimmer delete.** Both trimmers now have a confirmed **Delete** action that
  permanently deletes the recording, removes it from Recent captures, and closes the trimmer
  immediately without saving, copying to the clipboard, or showing a save notification.
- **Screenshot editor delete.** The editor now has a confirmed **Delete screenshot** action that
  permanently deletes the original capture, warns when unsaved edits will be discarded, preserves
  any Save As copy, and removes the capture from Recent captures.
- **Scaled screenshot-editor exports.** Click the displayed output resolution to choose a 10–100%
  export scale; Copy, Ctrl+C, Save and Save As now produce the scaled edited image, and the
  displayed resolution tracks padding and frame-preset changes.

### Fixed
- **Screen and window pickers can now be dismissed with Esc.** The "choose a screen" and "choose a
  window" prompts that appear when capturing a specific monitor or window now close and cancel the
  capture when Esc is pressed, in addition to the existing **Cancel** button.
- **Smaller Windows App SDK dependency footprint.** Tiny Clips now consumes the modular WinUI
  components it uses and suppresses legacy metapackage assets required only by third-party package
  declarations, avoiding unused AI and ML packages while preserving framework-dependent Store
  builds and self-contained direct releases.
- **Multiple screenshot editors can stay open at the same time.** Capturing another screenshot no
  longer closes an existing editor or triggers its unsaved-changes prompt; each editor is tracked
  independently and all open editors are closed during application exit. Added
  `tests/ui/ScreenshotEditor.Tests.ps1` to cover a dirty first editor followed by a second capture.
- **Enhanced the pop up editor**
- **Screenshot editor now supports Ctrl+C.** Pressing Ctrl+C in the screenshot editor copies the
  edited image to the clipboard, while text fields still keep their normal text-copy behavior.
- **Screenshot editor now confirms before discarding unapplied annotations.** Clicking the
  toolbar **Close** button, the window's ✕ button, or Alt+F4 while the editor has unsaved
  annotations (or a crop selection that hasn't been applied) now shows a "Discard changes?"
  confirmation dialog instead of silently closing, matching the macOS app. Closing with no
  pending edits, or after a successful Save/Save a copy with no further edits, still closes
  immediately.
- **Webcam picker preview is the right shape.** The live thumbnail next to the webcam toggle in
  the recording setup bar was always 96×54, so choosing *Circle* rendered it as an oval. It now
  becomes a square for Circle and keeps the 16:9 footprint for the rectangle shapes, and its
  border is no longer clipped along the bottom edge.
- **No more grey box around the circular webcam overlay while recording.** The floating webcam
  preview drew an opaque window rectangle behind its rounded surface, plus the DWM window
  hairline. The overlay window now uses a transparent backdrop, clears its DWM border and
  rounded-corner treatment, and is clipped by a native region matching the selected shape
  (elliptic for Circle, rounded-rect otherwise). The recording itself was never affected.
- **The circular webcam overlay is actually circular.** The preview surface drew its shape with a
  stretched `Rectangle`, which applies its corner radii to the pre-stretch geometry and so can
  never render a true circle; Circle now uses a real `Ellipse`. The overlay also squares up its
  window if Windows' minimum tracking size makes the requested size non-square, and insets the
  shape slightly so the window region's hard, non-anti-aliased edge doesn't cut the smooth curve.
- **Processing popup polish.** The "Processing…" panel shown after stopping a recording is now
  clipped to its rounded corners (the acrylic backdrop no longer shows as a square frame), the
  card fills the panel instead of floating inside it, and it positions just above/below the
  recorded region like the recording panel does.
- **Scrubbing in the video and GIF trimmers.** Clicking or dragging anywhere on the trim track now
  moves the playhead. Previously a press inside the selected range dragged the whole range, and
  since the range spans the whole clip by default there was no way to scrub. Hold **Shift** while
  dragging inside the selection to move the range as a whole.

### Added
- **Recent captures show thumbnails.** The tray popup's "Recent" flyout now displays a thumbnail
  (a poster frame for videos/GIFs, the image itself for screenshots) next to each of the latest 5
  captures instead of filename-only entries, reusing the same disk-backed thumbnail cache as the
  Clips Library so thumbnails load off the UI thread. Filename, capture type, and date remain
  visible as the item text and accessible name.

## [v1.7.5-windows] - 2026-08-27

### Added
- **Emoji tool in the screenshot editor** (`E`). The inspector shows the current emoji, Recent and
  Common rows, a "type or paste" box, and a button that opens the Windows emoji panel (Win+.)
  straight into that box; clicking the
  image drops a sticker. With the Select tool a sticker can be moved, resized from any corner
  (aspect-locked about its center), and rotated via a new grip above it — hold Shift to snap to
  15°. A rotation slider in the inspector gives precise control, and stickers are baked into the
  export with their rotation via Win2D color-font text. The editor's single-letter tool hotkeys,
  Space-pan, and Delete are now suppressed while typing in an inspector text box.
- **Rotate text, rectangles, ellipses, and pen strokes.** Selecting any of these with the Select
  tool shows the same rotation grip (Shift snaps to 15°); text and shapes also get a Rotation
  slider in the inspector. Rotated shapes/text resize uniformly about their center, pen strokes
  rotate their points in place, and all rotations are baked into the exported image.
- **What's new window.** After updating, a one-time window highlights the release's new recording
  features and links straight to Settings → Video for anyone who needs to switch back to the previous
  pipeline. It is keyed on a content revision (not a version number), so it appears once per rewrite
  of its content and never re-shows stale notes; fresh installs see the onboarding tour instead.
- **GPU recording pipeline** (Settings → Video → *GPU recording pipeline*, **on by default**). Frames stay on the graphics card from Windows.Graphics.Capture through Direct2D overlay
  compositing (click visuals, branding badge, webcam PiP) to the hardware H.264 encoder via
  `MediaStreamSample.CreateFromDirect3D11Surface`, eliminating the staging readback, per-frame
  `byte[]` clones, CPU alpha blending and bottom-up flip of the standard path. On a 3440×1440
  display this recorded 28–30 fps instead of ~11, at 0.4× the CPU and ~0.5 MB/s of allocations
  instead of ~1.2 GB/s (zero Gen2 GCs instead of 100+ per 10 s). Falls back to the standard
  pipeline automatically if unavailable. See `windows/docs/gpu-recording-pipeline.md`.
- **Per-recording performance report** for both pipelines (per-stage avg/p99/max timings, CPU %,
  allocation rate, GC counts and pause time, frames emitted/encoded/dropped), written to the
  diagnostics log at stop and exposed as `IVideoRecordingService.LastPerformanceReport`.
- **`windows/tools/RecordingBenchmark`** — headless harness that records the primary monitor (or a
  window with `--window`) through the production recorder for each CPU/GPU × encoder × overlays
  scenario and prints a comparison table.
- **Low-latency encoder backend** (Settings → Video → *Video encoder* → Low latency, **on by default**).
  An `IMFSinkWriter` push-model MP4 writer with an `IMFDXGIDeviceManager` that configures the hardware
  encoder for real-time capture (`AVLowLatencyMode`, no B-frames, 2 s GOP, CBR) and sources GPU frames
  from Media Foundation's own `IMFVideoSampleAllocatorEx`. With the GPU pipeline this sustains
  **60 fps at 3440×1440 with zero dropped frames** (the standard transcoder managed 44 fps with drops
  because it holds 14+ frames of look-ahead; the sink writer holds one) at ~0.2 CPU cores. Audio is
  muxed from a dedicated thread with the same captured-frame back-pressure as before. Falls back to
  the standard encoder automatically.
- **HEVC / H.265 recording** (Settings → Video → *Video codec*). ~40 % smaller files at the same
  quality on both encoder backends; H.264 stays the default for playback compatibility.
- **Window resize handling on the GPU pipeline.** When a recorded window changes size the WGC frame
  pool is recreated at the new size and the content is scaled-to-fit with black letterboxing into the
  fixed encoder frame (a single Direct2D draw) instead of being cropped.
- **GPU webcam frames.** On the GPU pipeline camera frames are copied by Media Foundation straight
  into BGRA surfaces on the recorder's device (`VideoFrame.CopyToAsync`) and drawn by Direct2D without
  touching system memory; the webcam overlay went from ~1.9 ms to <0.1 ms per frame. The CPU pipeline's
  webcam frames now reuse a small buffer ring (via `IMemoryBufferByteAccess`) instead of allocating
  two ~2 MB arrays per camera frame.

- `tests/ui/ClipsLibrary.Tests.ps1` — `winapp ui` automation smoke test for the Library window
  (shell, details editing, favorites, sidebar filters, search/empty state, filter flyout, view modes,
  selection mode, delete confirmation, context menu, accessibility-name audit).

### Changed
- **Direct GitHub Release and winget packages are now .NET 10 NativeAOT and fully
  self-contained.** x64 and ARM64 MSIX artifacts bundle the Windows App SDK/WinUI runtime and do
  not require a machine-installed .NET 10 Desktop Runtime or Windows App Runtime. The Microsoft
  Store package remains framework-dependent and independently configured.
- Release, pull-request, winget-submission, launch-smoke, and offline Windows Sandbox checks now
  inspect each direct package for a native architecture-specific executable, no CLR payload, no
  Windows App Runtime framework dependency, bundled WinUI/runtime files, and embedded
  registration-free WinRT activation metadata.
- JSON persistence/update payloads use `System.Text.Json` source generation, the Windows Share
  contract uses source-generated COM interop, and the remaining picker/device XAML templates use
  compiled bindings so trimming cannot remove required members.
- The self-contained x64 package is about 50.9 MiB compressed (126.4 MiB expanded), versus
  22.4 MiB compressed (72.1 MiB expanded) for a same-source framework-dependent artifact; the
  28.5 MiB download increase removes both runtime prerequisites.
- **Native MSIX auto-updates for direct installs.** Windows GitHub Releases now publish x64 and
  ARM64 `.appinstaller` files and embed the matching configuration in direct MSIX packages. A
  dedicated `windows-latest` GitHub Release provides stable update metadata URLs. Windows checks
  periodically in the background and on launch when about 24 hours have passed; winget installs use
  the same auto-updating direct MSIX. Microsoft Store packages remain on Store-managed updates and
  do not include the direct update channel.
- The shared Direct3D 11 device is created with `VIDEO_SUPPORT` (falls back without it) so Media
  Foundation's hardware encoders can bind recorder textures directly.
- Webcam overlay placement math moved to the shared `WebcamOverlayLayout`; click-ring geometry and
  the branding badge bitmap are exposed for reuse so the CPU and GPU compositors render identically.
- `TinyClips.Core` now references `Vortice.Direct2D1` and `Vortice.MediaFoundation` (3.8.3).
- **Clips Library rewritten** as a proper MVVM feature (`ViewModels/ClipsLibrary`,
  `Views/ClipsLibrary`, `Controls/ClipsLibrary`) with macOS Clips Manager parity. New: collapsible
  sidebar with Smart Collections / Collections / Tags and live counts; search across names, tags and
  notes with suggestions; Sort & Filter menu (five sort orders, type incl. Favorites, date); grid or
  list view with compact density; right-hand details pane with inline `MediaPlayerElement` video
  preview, animated GIF preview, file facts, and an editor for display name, tags, notes and
  collection; favorites; multi-select with a batch action bar (select all, favorite, tag, copy, share,
  delete with a count-aware confirmation); a shared context menu on cards, rows and the details pane;
  Windows Share contract and drag-out of clips to other apps; rename (display name or file on disk);
  move to Archive; Uploadcare upload with the link persisted on the clip; contextual empty states
  (loading, no clips, no match, folder missing); keyboard accelerators (`Ctrl+F`, `Ctrl+A`, `Enter`,
  `F2`, `Delete`, `Ctrl+C`, `Ctrl+Shift+G/L/D/E`, `Ctrl+R`, `Esc`); AutomationIds/names on every
  control.
- **Library stays current automatically.** A `FileSystemWatcher` on the capture folders (debounced)
  refreshes the library as captures are saved, renamed or deleted; an optional auto-refresh timer
  remains available. Thumbnails are generated once off the UI thread and cached as JPEG in the app's
  local data folder, keyed by path + modified time + size, and pruned when clips disappear.
- **Clip metadata store.** Favorites, names, tags, notes, collections and upload links are kept in
  `clip-metadata.json` (`TinyClips.Core.Services.ClipsLibrary.JsonClipMetadataStore`) with debounced
  atomic writes; records follow renames/archives and are pruned when files are gone. Auto-upload after
  save now records the Uploadcare link with the clip.
- **Settings → Clips Library** section: remember last state or choose default view/sort/filters,
  notes preview, quick actions, compact list, upload status, confirm delete, only-Tiny-Clips files,
  auto-refresh interval, archive-old-clips after N days, and reset. Legacy `clipsManager*` keys are
  migrated once.
- `IClipLibraryService` gains `GetClipsAsync(onlyTinyClipsFiles)`, `GetLibraryDirectories()` and
  `Rename(...)`; new Core services `ClipQueryEngine`, `ClipArchiveService`, `ClipLibraryWatcher`,
  `ClipsLibrarySettings`, `IClipFileOperations`, all covered by unit tests (29 new).
- Removed the old code-behind `ClipsManagerWindow`.

## [v1.7.4-windows] - 2026-08-25

### Changed
- **Back to a framework-dependent MSIX.** 1.7.3's self-contained package did not change winget's
  arm64 `Validation-Executable-Error`, so it bought nothing for ~100 MB. The package again declares
  `Microsoft.DotNet.DesktopRuntime.10` and `Microsoft.WindowsAppRuntime.1.8` as winget
  dependencies and the release workflow guards are restored.
- **Dependency updates** — Win2D 1.4.0,
  H.NotifyIcon.WinUI 2.4.1, CommunityToolkit.Mvvm 8.4.2, Microsoft.Extensions.* 10.0.11,
  System.Drawing.Common 10.0.11, Vortice 3.8.3, Windows SDK BuildTools 10.0.28000.2526 /
  WinApp 0.6.1, NAudio 3.0.1 (its `ISampleProvider`/`IWaveProvider.Read` are now `Span<T>`-based;
  the limiter, mute and timeline providers were updated and `MMDevice.CreateAudioClient()` replaces
  the obsolete property). Tests moved to **xUnit.net v3** (`xunit.v3` 4.0) running on
  Microsoft.Testing.Platform — xUnit v2 is deprecated. A root `global.json` opts `dotnet test` into
  the new MTP runner; the test project is now an executable and no longer references
  `Microsoft.NET.Test.Sdk`, `xunit.runner.visualstudio` or `coverlet.collector`. The
  `dotnet test` command is unchanged.
- **Windows App SDK stays pinned at 1.8.260529003.** Newer 1.8 SDKs raise the MSIX's
  `Microsoft.WindowsAppRuntime.1.8` `MinVersion` (e.g. 1.8.260804001 → `8000.946.1701.0`) beyond
  the runtime winget's `Microsoft.WindowsAppRuntime.1.8` package can install (1.8.9 =
  `8000.879.2017.0`), which would break every winget install. The release workflow now asserts
  `MinVersion` ≤ the winget-available runtime (`WINGET_WINDOWSAPPRUNTIME_MAX_VERSION`).

### Added
- **Windows Sandbox validation scripts** (`windows/packaging/sandbox/`) — one command installs both
  runtimes in a fresh Sandbox, installs a built or released MSIX, launches it exactly like winget's
  harness (full `WindowsApps` path, foreign working directory), clicks through onboarding and
  requires the process to stay alive, collecting `crash.log` and event-log stacks on failure.

## [v1.7.3-windows] - 2026-08-25

### Changed
- **Self-contained MSIX** — the release package now bundles the .NET 10 runtime and the Windows
  App SDK 1.8 runtime (`SelfContained=true`, `WindowsAppSDKSelfContained=true`, trimming off), and
  the winget manifest no longer declares `Microsoft.DotNet.DesktopRuntime.10` /
  `Microsoft.WindowsAppRuntime.1.8` dependencies. The package is larger (~3×) but installs and runs
  on a clean machine with nothing else present, and removes the target machine's runtime versions
  as a variable while we chase winget's `Validation-Executable-Error`. See
  `windows/packaging/README.md` for the trade-offs and how to revert.
- **Tray icon registration retries back off exponentially** (5 → 10 → 20 → 40 s, ~2.5 min total)
  instead of every 2 s. A failed `Shell_NotifyIcon` call can block the UI thread for the shell's
  4-second reply timeout, so the old cadence could keep the process "Not Responding" for minutes on
  a machine whose taskbar was slow to answer. H.NotifyIcon still re-adds the icon on
  `TaskbarCreated` after the retries stop.
- **Welcome screen shows the real app icon** — the first onboarding step now uses the Tiny Clips
  app icon instead of a generic camera glyph on an accent tile.

### Fixed
- Window title-bar icon is resolved to an absolute path under the app's install folder and any
  `AppWindow.SetIcon` failure is logged rather than propagated from `Window.Activated`.

## [v1.7.2-windows] - 2026-08-24

### Fixed
- **Startup no longer crashes when the shell has no taskbar yet** — root cause of the
  `Validation-Executable-Error` that blocked the 1.5.3, 1.7.0 and 1.7.1 winget submissions. On the
  validation VM (reproduced on a GitHub `windows-11-arm` runner) `Shell_NotifyIcon(NIM_ADD)` fails
  because Explorer's taskbar is not available in that session; H.NotifyIcon's `ForceCreate()`
  threw `InvalidOperationException: TryCreate failed`, and because the exception left
  `OnLaunched`, XAML fail-fasted the process with `0xC000027B` even though the
  `Application.UnhandledException` handler had marked it handled. Tray-icon shell registration is
  now separated from constructing the icon, failures are caught and retried every 2 s for up to
  a minute (after which H.NotifyIcon still re-adds the icon on the shell's `TaskbarCreated`
  broadcast), and every remaining step in `OnLaunched` runs under a per-step guard so nothing can
  escape it. Hotkeys and capture flows keep working while the icon is pending.

### Added
- **`Windows Launch Smoke` workflow** (`.github/workflows/windows-launch-smoke.yml`) — manual
  workflow that mirrors winget's Installation Validation on real x64 and ARM64 runners: installs
  the .NET 10 Desktop Runtime and Windows App Runtime 1.8, installs either a released MSIX or a
  freshly built one from the current branch, launches `TinyClips.App.exe` from
  `C:\Program Files\WindowsApps`, and fails with the exit code plus `crash.log` / event-log
  stack if the process dies. Run it before opening a winget PR.

## [v1.7.1-windows] - 2026-08-24

### Changed
- **Screenshot editor image alignment is now a 3×3 placement grid** — the Background section's
  separate Horizontal / Vertical alignment combo boxes are replaced by a single labeled 3×3 grid
  of toggle cells, so any export-frame placement (e.g. bottom-right) is one click and every
  combination is visible at once. The selected cell is highlighted; arrow keys move between cells
  and each cell has a Narrator name ("Top-left image alignment", …). The grid is disabled when the
  frame is Original (no free space on either axis). Export alignment logic is unchanged. Mirrors
  the macOS 1.6.0 editor. Closes #296.

### Added
- **Teleprompter text size and panel height presets** — Settings → Teleprompter gains **Text
  size** and **Panel height** pickers (Small / Medium / Large), matching the macOS 1.6.0 presets
  (20/24/30 DIP text; 120/140/220 DIP panel). Both persist, drive the live recording overlay
  immediately — including while a recording is in progress — and are reflected in the Settings
  scroll preview. Keyboard/Narrator accessible. Closes #295.
- **Audio offset setting** — Settings → Video → Audio → *Audio offset* (−500 … +500 ms, default
  0) shifts all recorded audio relative to the video. Positive delays audio, negative plays it
  earlier — the fix for Bluetooth headsets and some USB microphones whose real latency WASAPI
  does not report. Applied at capture time on the shared recording timeline; a reset button
  returns to 0.
- **End-of-recording sync report** — every video recording now writes a `Sync report:` block to
  `webcam-diagnostics.log`: encoder path, elapsed/paused time, last video PTS, frames emitted and
  dropped to encoder back-pressure, audio PTS and the audio−video end delta, starved chunks,
  driver discontinuities, and per-source correction/pad/trim/underrun totals. Lets A/V sync be
  verified from the log without a listen test (see `docs/audio-video-sync.md`).
- **Scrolling capture** — The Screenshot picker gains a **Scroll** action (`P`). Select a region,
  scroll the page normally, and press **Done** (Enter) on the floating panel to stitch every frame
  into one tall image that flows into the usual save / editor / clipboard path; **Cancel** (Esc)
  discards. Frames are aligned with the same row-signature algorithm as macOS 1.6.0 (sticky
  headers and footers are not repeated), and guardrails stop growth automatically at 600 frames,
  a ~1.2 GB memory budget, or the maximum height (16 384 px when the editor is enabled, 50 000 px
  for direct save), saving what was captured so far. Mirrors the macOS scrolling capture.
- **Microphone soft-knee limiter** — Video recordings now run microphone audio through a
  per-sample soft-knee limiter (knee at 0.98 FS, `atan` roll-off toward full scale) before mixing
  so hot microphones round off instead of hard-clipping. On by default; toggle with Settings →
  Video → Audio → Microphone → *Limit microphone peaks*. Matches the macOS 1.6.0 limiter curve,
  never alters sample count or timing (A/V sync unchanged), and leaves system audio untouched.
- **Capture flow latency instrumentation** — `CaptureFlowTrace` records elapsed/delta timings at
  every transition of the capture flow (picker, region overlay, backdrop, countdown, recorder
  start/stop, editor/trimmer). Output goes to the debugger always, and to
  `%LOCALAPPDATA%\TinyClips\Temp\capture-flow-trace.log` in Debug builds or when the
  `TINYCLIPS_CAPTURE_TRACE` environment variable is set, so lag can be measured in packaged builds.
- **Screenshot source setting** — Settings → Screenshot → *Re-capture screen after region
  selection* (off by default). Off saves the frozen frame shown behind the region overlay
  instantly (Snipping Tool behavior, no second capture); on re-captures the live screen after the
  overlay closes, which reflects changes made while selecting.
- **Teleprompter transcript file import** — Settings → Teleprompter can now load a `.txt`, `.md`,
  or `.csv` file up to 1 MB to replace the recording transcript.
- **Direct region/window screenshot hotkeys** — Two new optional global shortcuts, **Screenshot
  region** and **Screenshot window**, skip the capture picker and jump straight to region or
  window selection for a screenshot (macOS ⇧⌘4-style parity). They are unbound by default; assign
  them under Settings → Keyboard shortcuts.
- **Tray Capture Text** — A compact action beside **Clips Library** starts region text recognition
  and copies the result to the clipboard.
- **OCR region capture** — Select **Recognize Text** in the capture picker or press `Ctrl+Shift+T`
  to recognize text in a screen region and copy it to the clipboard without saving an image.
  Large regions are automatically downscaled to fit the OCR engine's supported image size, and the
  capture picker's countdown timer is honored before recognition runs.
- **Display sleep prevention** — Video and GIF recordings can now keep the display awake for
  the duration of the recording, controlled by Settings → Video → Keep display awake while
  recording and enabled by default.

### Changed
- **Much snappier capture flow** — A performance pass over every transition between hotkey/tray,
  picker, region overlay, countdown, recorder, and editor/trimmer:
  - The 150 ms "wait for the tray menu" pause before every capture is gone; the tray popup,
    capture picker, and region overlay are excluded from capture (`WDA_EXCLUDEFROMCAPTURE`) so
    capturing can start immediately.
  - The region overlay's frozen screen backdrop is captured *while the picker bar is still
    showing* and handed to the overlay, which is created immediately and reveals itself as soon as
    the frame is painted (event-driven) instead of after fixed 250 ms + 50 ms delays. The backdrop
    upload uses `SoftwareBitmapSource` off the UI thread instead of a `WriteableBitmap` copy.
  - One process-wide shared Direct3D 11 device (multithread-protected, recreated on device
    removal) replaces the 3–4 devices previously created per capture; single-frame monitor
    captures settle after one frame instead of two; pixel readback uses a single contiguous copy
    when the pitch allows.
  - Region screenshots are cropped from the already-captured backdrop instead of performing a
    second WGC capture (unless a countdown ran or the new *Re-capture* setting is on).
  - The screenshot editor opens directly from the in-memory frame while PNG/JPEG encoding, the
    disk write, and the clipboard copy run in the background; Save / Save a copy / Open folder
    wait for the file if it is still being written. (When a screenshot downscale is configured the
    editor stays file-backed so its pixels match the saved file.)
  - Video/GIF recorders gain `PrepareAsync`: the capture session, H.264 transcoder, webcam, and
    audio devices are pre-warmed during the countdown so recording starts the instant it reaches
    zero; `StartAsync` reuses the prepared pipeline when the target/region match and the pipeline
    is discarded cleanly if the flow is cancelled.
  - The countdown signals completion as soon as it reaches zero (its card is already excluded from
    capture) instead of waiting 140 ms fade + 80 ms before recording starts.
  - The capture picker bar is now a single pooled window that is hidden/shown between captures
    instead of being created and destroyed (with its acrylic backdrop) on every hotkey press.
  - The GIF trimmer shows its first frame immediately and decodes the remaining frames in the
    background (previously it decoded every frame serially before the window became usable).
  - Picker re-open after a capture no longer stacks two 150 ms delays.
  - Release builds publish with ReadyToRun so first-use of each overlay window type doesn't pay JIT
    cost.
- **Updated Guide window** — The guide now covers OCR, configurable shortcuts, screenshot editing,
  recording options, tray quick access, and Clips Library management.
- **Guide tray icon** — The Guide action now uses a document icon instead of a help question mark.
- **Native Settings title bar** — Settings now uses the WinUI `TitleBar` control, keeps the
  navigation pane toggle in the title bar only when the adaptive navigation pane is collapsed,
  places About at the bottom of the navigation pane, and enforces DPI-aware minimum window
  dimensions. The native `AppWindow` icon is also set on activation so the Tiny Clips icon appears
  in taskbar thumbnails and Alt+Tab previews.
- **Native Clips Library title bar** — The Clips Library window now uses the WinUI `TitleBar`
  control with the app icon and a live capture-count subtitle. DPI-aware minimum window dimensions
  (480 × 520 DIP) are enforced and updated automatically when the window is moved between monitors
  with different scale factors.
- **Native Screenshot settings cards** — The Screenshot page now uses Community Toolkit
  `SettingsCard` and `SettingsExpander` controls with Fluent icons and the Gallery-style centered,
  constrained settings layout. Image format now starts expanded with icon-free nested JPEG quality
  and scale controls, while capture picker options are grouped with the other capture behavior
  settings.
- **Native Video settings cards** — The Video page now uses the same Gallery-width Toolkit layout
  with Fluent icons, expanded microphone and webcam groups, and compact icon-free nested cards.
  Microphone recording is controlled from its expander header, while the nested webcam enablement
  row uses a single-label checkbox and the webcam device selector sits in the expander header.
  Capture-picker, countdown, trimmer, and clipboard cards are ordered to follow the recording flow.
- **Gallery-style About page** — About now uses one expanded app-identity `SettingsExpander` for
  version, update information, repository access, and issue-reporting actions, with open-in-browser
  icons on external actions.
- **Native GIF settings cards** — GIF now uses the Gallery-width Toolkit layout with an expanded,
  icon-free nested quality group and recording actions ordered from setup through post-recording.
- **Native Mouse clicks settings cards** — Video and GIF click highlights now use expanded Toolkit
  settings groups with icon-free nested style cards. GIF starts with a single-label option to reuse
  video styling, which disables the GIF-specific cards, and redundant standalone hex fields were
  removed while retaining the color-preview dropdowns.
- **Native General settings cards** — General now uses the Gallery-width Toolkit layout throughout.
  Save locations are grouped in an expanded, header-only expander with the default-location option
  first, followed by Screenshot, Video, and GIF folder cards that show each path as the description
  and collapse while default folders are enabled. The branding overlay setting now lives under
  Capture behavior, and its otherwise-empty standalone navigation page has been removed.
- **Responsive Analytics layout** — Analytics now uses the same centered 1064-DIP maximum content
  width as the other Settings pages without changing its custom dashboard controls. Its Share
  actions now use a Toolkit settings card, while Analytics and General reset actions use compact
  left-aligned hyperlink buttons with additional separation from the preceding cards.
- **Native Uploadcare settings cards** — Uploadcare now uses the shared Gallery-width layout. Its
  account guidance and compact API-key link are integrated with the page title, while enablement,
  keys, automatic uploads, and copied URLs use icon-led Toolkit settings cards.
- **Native Hotkeys settings cards** — Screenshot, video, and GIF shortcuts now use separate
  icon-led Toolkit cards in the shared Gallery-width layout while preserving the existing shortcut
  recorder, conflict validation, status feedback, and reset actions.
- **Teleprompter overlay settings card** — Teleprompter enablement now uses an icon-led Toolkit
  settings card and the shared Gallery-width layout, while the transcript, speed, and preview
  controls retain their custom presentation.
- **Native editor and trimmer title bars** — The Screenshot Editor, Video Trimmer, and GIF
  Trimmer windows now use the WinUI `TitleBar` control with the app icon instead of a custom
  drawn title bar. DPI-aware minimum window dimensions are enforced and updated automatically
  when a window moves between monitors with different scale factors.
- **Native Guide, bug-report, and onboarding title bars** — The Guide, File a Bug, and Welcome
  windows now use the WinUI `TitleBar` control with the app icon. DPI-aware minimum window
  dimensions are enforced and updated automatically when a window moves between monitors with
  different scale factors (Guide 460 × 400 DIP; File a Bug 480 × 500 DIP; Welcome 480 × 520 DIP).

### Internal
- Added the Community Toolkit Settings Controls package as the foundation for migrating Settings
  pages to native `SettingsCard` and `SettingsExpander` layouts.
- **Layered acrylic tray flyout** — The system-tray quick-access window now uses a PowerToys-style
  layered acrylic content surface with a distinct bottom command bar and compact 32-DIP Fluent
  action buttons, while retaining the existing Tiny Clips popup dimensions and actions.
- **Window consistency and accessibility** — Secondary windows now honor app themes and
  high-contrast resources, while recording indicators and capture pickers use consistent surfaces
  and accessible control names.
- **Shared overlay infrastructure** — Capture-exclusion (`WDA_EXCLUDEFROMCAPTURE`) and
  rounded-region (`SetWindowRgn`/`CreateRoundRectRgn`, with correct HRGN ownership on failure)
  are consolidated into `OverlayWindowHelpers`; drag-anywhere behavior is consolidated into
  `FloatingWindowDragger`. These helpers are consumed by the borderless capture pickers,
  countdown, recording/processing indicators, recording-setup, teleprompter, webcam preview,
  and region-indicator windows, removing duplicated P/Invoke declarations and structs. The
  `TrayPopupWindow` now unsubscribes its `Activated` handler on closure.

### Fixed
- **Pausing a recording for more than 2 seconds no longer silences the rest of the clip** — while
  paused the audio muxer had no captured frames to hand over, hit its 2 s wait cap and returned a
  `null` sample, which `MediaStreamSource` treats as end-of-stream for the audio track. The muxer
  now waits through pauses without a cap, only ends the audio stream at a real stop, and fills a
  genuinely starved request (no audio device activity for 2 s) with silence instead of ending
  the track.
- **Pause/resume no longer shifts audio earlier than video** — pausing used to discard audio that
  had been captured but not yet muxed, and resuming appended the next packet contiguously, so every
  pause moved the remainder of the audio track earlier by the discarded amount. Captured audio is
  now retained through the pause and the resumed packet is placed on the paused-adjusted timeline.
  The screen pump also keeps its last frame through a pause so video resumes immediately on a
  static desktop.
- **Audio can no longer drift or jump out of sync over a recording** — audio was appended
  contiguously forever after the first packet, so a WASAPI buffer overrun (dropped packet), a
  microphone whose clock runs fast or slow against the system clock, or two sources at slightly
  different rates would silently slide the audio track relative to the video for the rest of the
  recording. `TimelineAlignedWaveProvider` now tracks each source's expected position on the shared
  timeline and, only when the deviation exceeds a 30 ms tolerance (or the driver flags
  `AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY`), inserts silence or trims once to snap back. Ordinary
  per-packet jitter stays far below the tolerance, so the earlier crackle fix is preserved. Zero
  padding the muxer consumes during an underrun now also counts toward the source's timeline
  position so the following packet cannot land late behind it.
- **Audio track now ends where the video does** — stopping a recording ended the audio stream
  immediately, discarding up to a few hundred milliseconds of already-captured audio. The recorder
  now stops the devices, drains the remaining captured audio into the muxer (bounded to 500 ms),
  and only then ends the stream.
- **Resampled microphones (e.g. 44.1 kHz) no longer crackle at the read edge** — the muxer's
  back-pressure gate now keeps a 20 ms margin for sources that go through the resampler, so the
  resampler's lookahead never reads past captured data.
- **Hardened tray-first startup** — Launch no longer eagerly creates the off-screen UI Automation
  announcement window; it is created lazily on the first Narrator announcement and degrades to a
  log line if window creation fails. Hotkey registration, onboarding, and file activation are
  each guarded so a failure in one step cannot abort launch. A framework (XAML-thread) exception
  raised *during launch* — until the work launch queued on the UI thread has drained — is now
  logged and marked handled instead of terminating the process with a stowed-exception crash
  (`0xC000027B`), the failure mode reported by winget's `Validation-Executable-Error` check.
  Exceptions after launch are still fatal so mid-operation failures cannot leave the app running
  in a partially mutated state.
- **Persistent crash diagnostics** — Unhandled XAML, AppDomain, and unobserved task exceptions
  (plus guarded startup-step failures) are appended to `%LOCALAPPDATA%\TinyClips\Logs\crash.log`
  (capped at 512 KB, rolled to `crash.previous.log`) so packaged-app failures can be diagnosed
  without a debugger. The Logs folder is separate from the Temp folder purged by Settings.

## [v1.7.0-windows] - 2026-08-13

### Internal
- **Microsoft Store release path** — Store builds now use the Partner Center-assigned package
  identity, and a protected GitHub Actions workflow produces and submits the Store upload package.
  The Windows Store listing pack documents the submission copy, screenshots, and compliance answers.

### Changed
- **Refreshed Clips Library** — The wider media gallery wraps captures into a compact responsive three-column grid. Grid cards and list rows keep Open and Copy visible, with labeled More menus for Reveal, Delete, and Uploadcare actions. A macOS-inspired Sort & Filter flyout adds persisted type and date filters (Today, This week, and This month) without crowding the toolbar.
- **Clearer Uploadcare setup** — Settings now explains that Uploadcare uses your own account and links directly to the existing account and API-key page.

### Added
- **Screenshot editor zoom and pan** — The editor now opens fit-to-viewport and provides 25%–400% zoom controls, percentage presets, Ctrl++/Ctrl+-/Ctrl+0 shortcuts, pinch and Ctrl+wheel zooming, scrollbars, and Space-drag panning while keeping edits and exported pixels unchanged.
- **Persisted default capture folders** — Tiny Clips now saves concrete Pictures/TinyClips and Videos/TinyClips values for every capture type, including existing settings and reset settings.
- **Independent capture folders** — Settings → General now uses Pictures/TinyClips for screenshots and Videos/TinyClips for videos and GIFs by default. Turn off **Use defaults** to choose separate folders for screenshots, videos, and GIFs.
- **Teleprompter transcript overlay** — Settings → Video → Teleprompter lets you paste a script, enable the teleprompter, tune the scroll speed (10–200 DIPs/s), and start or stop a speed-accurate preview. During video recordings a small semi-transparent black overlay auto-scrolls the transcript on screen. The overlay appears only after recording starts, pauses and resumes with recording, fails closed if Windows cannot exclude it from capture, and remembers a monitor-relative position across mixed-DPI display changes.

### Fixed
- **DPI-correct secondary windows** — Settings, onboarding, guides, the Clips Library, tray popup, and capture overlays now size and position correctly across mixed-DPI monitors.
- **Reliable curved arrows** — Switching arrow styles no longer crashes the screenshot editor during short or active draws.
- **Clips Library opens reliably** — Replaced unsupported folder symbol values in clip action menus with valid Fluent font icons.
- **Settings opens reliably** — Replaced the unsupported Uploadcare navigation symbol that caused a `XamlParseException` when creating the Settings window.
- **Usable File a Bug form** — The bug report now opens immediately in a foreground, correctly sized window with scrollable content, wrapped automatically included details, and fixed action buttons instead of being constrained and hidden by the tray popup.
- Fixed the video trimmer so preview playback stops immediately when saving or closing the window.
- **Clearer tray popup actions** — The Clips Library and File a Bug buttons now use dedicated media-gallery and bug icons. Actions are grouped into library, app controls, help/support, and an isolated Exit button, while the wider popup no longer clips its picker controls.

### Added
- Added a live webcam preview to video setup and recording on Windows. The in-recording preview can be dragged or moved with the keyboard between capture corners, and every move is synchronized to the exported recording timeline.
- **Uploadcare cloud uploads** — Settings → Uploadcare now stores the public key and upload preferences locally while keeping the optional signing secret only in Windows Credential Locker. Tiny Clips can upload finalized screenshots, videos, GIFs, and exported frames automatically, optionally copy the delivery URL, and lets the Clips Library upload a capture manually with Copy URL and Open URL actions.
- **Clips Library** — A dedicated media library window (accessible from the tray popup) that lets users browse saved screenshots, videos, and GIFs without opening File Explorer. Each clip shows a thumbnail, filename, timestamp, and file size. Per-clip actions: Reveal in Explorer, Open in editor/trimmer, Copy to clipboard, and Delete with confirmation. Supports filter by capture type (All / Screenshots / Videos / GIFs), sort by newest or oldest first, and a grid/list view toggle. Window state (view mode, filter, sort) persists across sessions.
- **Temporary-file controls in Settings → General** — an Advanced card now shows the Tiny Clips temporary-file count and size, opens its dedicated `%LOCALAPPDATA%\TinyClips\Temp` folder, and can purge those files without affecting saved captures.
- **Narrator capture-status announcements** — Tiny Clips now announces screenshot, video, and GIF save results plus recording start and stop through a tray-lifetime UI Automation notification anchor, even when capture pickers and popups are closed.
- **Windows accessibility release gate** — releases now require a documented keyboard-only and Narrator pass across the tray, settings, capture flow, indicators, editor, trimmers, onboarding, and guide. The shared trim range is now keyboard-operable.
- **Flexible screenshot export frames** — the screenshot editor now offers Original, 1:1, 4:3, 16:9, 3:4, and 9:16 frames plus horizontal and vertical image alignment, without stretching annotated content.

### Changed
- Screenshot, video, and GIF settings now each provide matching before/after capture-picker controls.
- Video recordings now always request the H.264 High profile for the best quality and smallest files; the automatic Baseline fallback remains when the system encoder cannot initialize.

### Added
- Video recording controls now offer session-only microphone and system-audio mute buttons for sources that started with the recording.

## [v1.6.0-windows] - 2026-08-04

### Added
- **WebP files can now open in the screenshot editor** — File Explorer lists Tiny Clips as an Open with handler for `.webp` images, and the editor reports a clear message if Windows cannot decode an image.
- **Faster tray access to saved work** — The tray popup now opens configured capture folders and keeps the 10 most recent screenshots, videos, and GIFs available for reopening in their editor or trimmer.
- **Share capture analytics summaries** — Settings → Analytics now offers a Share button alongside Copy Summary, opening the native Windows share dialog with the selected-range activity summary.
- **Resizable screenshot annotations** — Selected annotations now show four corner handles for direct resizing, while arrows and lines retain dedicated endpoint handles and inside dragging still moves annotations.
- **Reset All Settings to Defaults** — Settings → General now has a "Reset All Settings to Defaults…" button under the new Advanced section. Clicking it shows a confirmation dialog; confirming resets every TinyClips setting to its default value and immediately refreshes the Settings window to reflect the restored state.

### Fixed
- **Winget-installed app launch is less likely to trip startup validation** — Tiny Clips now defers Windows app-notification registration until it actually needs to show a toast instead of registering during process launch, avoiding extra Windows App Runtime startup-task activation during install validation while preserving save/update/error notifications during normal use.

## [v1.5.3-windows] - 2026-07-25

### Fixed
- **Windows keyboard shortcut changes now provide clear feedback and reliably take effect** — Settings now uses a focused shortcut recorder with a live chord preview and explicit Save/Cancel actions, rejects incomplete or duplicate bindings (including the fixed Stop recording shortcut), reports shortcuts owned by Windows or another app, and restores the previous binding if registration fails. Native hotkeys are fully unregistered before replacement so stale registrations no longer prevent changes from sticking.

### Added
- **In-app update checks with guided upgrade actions (Windows Direct build)** — Tiny Clips can now check GitHub Releases for newer stable versions once per launch and via a new tray **Check for updates** action. Settings → About now shows update status and, when a newer version exists, provides guided actions to copy `winget upgrade Refractored.TinyClips` and open the latest GitHub Release page.
- Added in-app **File a Bug** entry points in both the tray popup and Settings → About. Both now open a lightweight two-field bug form (title + what happened) and then launch a pre-filled GitHub issue using the new quick bug template.
- Screenshot editor saves now follow a document-style workflow on Windows: **Save** overwrites the current file, **Save As** writes a new file, **Open Folder** reveals the active destination, and **Close** dismisses the editor without forcing an export.

### Fixed
- Fixed canceling a pre-recording countdown with the stop hotkey leaving the region indicator on screen.

### Internal
- **Settings window is now modular and lazy-loaded** — the ~2,000-line `SettingsWindow.xaml` monolith is split into nine focused `UserControl` sections (General, Analytics, Screenshot, Video, GIF, Mouse Clicks, Branding, Hotkeys, About) under `Settings/Sections`, each constructed only on its first navigation and cached afterwards. `SettingsWindow` keeps the title bar, `NavigationView`, and shared `SettingsViewModel`, but now only realizes the General section at startup instead of all nine. Capture-analytics refresh and microphone/webcam enumeration are deferred until the Analytics/Video sections are first opened instead of running eagerly for every Settings window. Replaced the single one-shot "ready" flag with a re-entrant, reference-counted persistence-suppression scope so compiled `x:Bind` TwoWay controls in a lazily realized section can't write back transient initial values over previously persisted settings. The suppression scope now completes via the section's `Loaded` event with a dispatcher-queue fallback, so persistence can never get stuck suppressed even if a section is swapped out of view before its first layout pass (rapid Settings navigation) or the window closes mid-realization. No behavior, bindings, or visuals changed for users.
- **Screenshot editor window is now modular** — the ~2,400-line `ScreenshotEditorWindow.xaml.cs` monolith is split into a shared `EditorController` (owns all editing state: annotations, tool/style defaults, coordinate mapping, undo, crop, Win2D bake/redaction) plus three focused `UserControl`s under `ScreenshotEditor/` — `EditorToolbar` (tool rail), `EditorInspector` (color/stroke/fill/text/counter/redaction + background/export panel), and `EditorCanvas` (preview image, crop selection, and annotation rendering). `ScreenshotEditorWindow` now only owns window-only concerns: HWND/file-picker interop, clipboard/save coordination, theme/lifecycle, keyboard shortcuts, and top-level command wiring. No behavior, bindings, tools, or visuals changed for users.
- **Screenshot editor annotation rendering no longer rebuilds the whole canvas on every pointer move** — `EditorCanvas` now retains one visual per annotation (created once, then mutated in place: brush colors set directly, geometry/position updated, freehand strokes append only their new points) instead of tearing down and redrawing every annotation's shapes on every `PointerMoved` event, which the previous implementation did (previously ~29 call sites into a single `RedrawOverlay()` that cleared and rebuilt the full overlay `Canvas.Children` collection each time). Structural changes (add/delete/undo/crop/tool switch/reset) still do a full reconcile pass; only the hot pointer-move path was changed. A moved redaction block also skips its expensive Win2D re-blur while actively dragging and recomputes it once when the drag settles, instead of recomputing the blur on every move.
- **Recording setup window no longer rebuilds its microphone/webcam flyouts on every selection** — `RecordingSetupWindow.xaml` now hosts two focused `UserControl`s under `RecordingSetup/`: `AudioDeviceControl` (system audio + microphone toggle and device picker) and `WebcamOptionsControl` (webcam toggle plus the camera/shape/corner/size/rounded-corner settings flyout); the window keeps only placement/DPI, drag movement, key handling, completion guarding, and the microphone/webcam permission coordination (including auto-enabling microphone when webcam video is granted). Previously, every microphone selection called `MenuFlyout.Items.Clear()` and reconstructed every device `ToggleMenuFlyoutItem` from scratch, and every webcam camera/shape/corner/size/rounded-corner-value selection rebuilt the *entire* webcam settings flyout — 6 submenus and ~17+ leaf items (plus one new closure per leaf item) — from scratch, up to 9 call sites in total. Both flyouts now cache their menu items: the static shape/corner/size/rounded-corner-value groups are built exactly once and never rebuilt, device items (microphone/camera) are only rebuilt when the enumerated device collection actually changes (not on every selection or loading toggle), and ordinary selection changes just flip `IsChecked` on the existing cached items. Device item click handlers now read the associated device from the item's `Tag` through one shared handler instead of a new per-item lambda closure each rebuild. No behavior, permission prompts, result values, or visuals changed for users.

## [v1.5.2-windows] - 2026-07-07

### Added
- **Richer in-progress recording controls** - the Windows recording overlay now supports pause, resume, restart, discard, and stop while keeping the panel out of captured output.
- **Capture analytics in Settings** - Tiny Clips for Windows now tracks screenshots, videos, and GIFs taken per day on the local device, shows the last 7 or 30 days in a stacked chart under Settings → Analytics, and lets you reset that history.
- **Extended capture analytics** - added lifetime (all-time) totals per capture type, per-type checkboxes to show/hide screenshots/videos/GIFs on the chart, hover tooltips with exact daily counts, a "busiest day of week" and "most active hour" insights breakdown, and a Copy Summary button that puts a quick text summary of your capture activity on the clipboard.
- **Remove audio export option for video trimming** - the Windows video trimmer now offers a clear Remove audio checkbox and renders no-audio exports when enabled.
- **Webcam picture-in-picture overlay for video recordings** - added webcam controls in Settings (enable, device, shape, corner, size, rounded-corner value) and integrated webcam compositing into recorded video frames.
- **Video encoder profile is now selectable in Settings** - choose between **High** (default; B-frames + CABAC for the best quality and smallest files) and **Baseline** (no B-frames, for maximum player compatibility) under Settings → Video → Encoder profile.
- **Webcam capture pipeline in Core** - added `MediaCapture` + `MediaFrameReader` based webcam capture service and overlay compositor support in `VideoRecordingService`.
- **Automatic microphone default when webcam is enabled for video** - starting a video recording with webcam enabled now auto-enables microphone for that recording flow.
- **Webcam capability declaration** - app manifest now declares webcam device capability for packaged app access.
- **Webcam controls in the Windows pre-record setup panel** - video recordings can now toggle the webcam and pick the camera device from the compact setup overlay before countdown.
- **Webcam-unavailable notification** - if the webcam can't start (for example camera access is blocked in Privacy settings) or is lost mid-recording, the app now shows a toast explaining why and that the screen recording continued without it, instead of silently dropping the overlay.

### Improved
- **Countdown animation polish** - the Windows countdown overlay now fades in/out, animates each number, and gives the final second stronger emphasis while remaining excluded from capture.
- **Smoother countdown number handoff** - each countdown tick now performs a quick ease-out before the next number eases in, and the final second now also shifts to a bolder weight for clearer emphasis.
- **Faster editor color picking with preset swatches** — the screenshot editor color controls (stroke, fill, text, and number badge) now show common preset color swatches first with a **Custom…** button that opens the full native color picker, so the common case is a single click while full precision/opacity stays available. The reusable `SwatchColorPicker` control is applied across those inspector color surfaces.
- **Editor color controls are now preview dropdowns** — each `SwatchColorPicker` collapses into a compact button that previews the current color and its name, opening the swatch grid and Custom picker on demand. The shape **Fill** control adds a **None** (transparent) swatch so rectangles and circles can be left unfilled directly from the color control.
- **Screenshot editor background settings now round the screenshot content itself** — the Image corners control now explicitly clips the screenshot preview content to match the rounded-corner export behavior.
- **Video/GIF recording now matches the macOS target-first setup flow** — after choosing Region,
  Screen, or Window, Windows now shows a pre-record panel before countdown. Video captures can pick
  system audio, microphone on/off, the microphone device defaulting to Settings, and mouse-click visuals;
  GIF captures keep the no-audio setup with mouse-click visuals.
- **Recording time limit now lives in the first capture picker with countdown** — for video captures,
  the time limit is now selected on the initial Region/Screen/Window picker bar alongside countdown.
- **Windows recording setup pickers are now compact flyout menus** — microphone and webcam device choices now use chevron menus with a checked selected item instead of wide inline pickers.
- **Settings are now grouped under clear sub-headings** — each Settings section now clusters related options under labeled groups (for example General → Appearance / Files & saving / Startup / Capture behavior; Video → Video quality / Audio / Webcam overlay / Recording & output; plus Screenshot, GIF, and Mouse Clicks), making it easier to see which options belong together.
- **Settings now show separate effective save paths for screenshots and video/GIF** — the Save locations card now displays both paths side-by-side while still using one optional custom folder override for all capture types.
- **Webcam overlay Settings can be configured while disabled by default** — the video webcam toggle now only controls whether the webcam starts on by default; device, shape, corner, size, and rounded-corner settings stay editable and persist independently.
- **Webcam pre-record options now live in a compact gear menu** — the Windows recording setup bar keeps the webcam on/off toggle visible, while camera, shape, corner, size, and rounded-corner controls move into a single settings flyout to free horizontal space.

### Fixed
- **Capture pickers no longer flash as oversized blank windows** — the Region/Screen/Window picker surfaces are now sized and positioned before first activation, and the region selector stays transparent until its screen-snapshot backdrop is ready to present.
- **Recorded audio was crackly and broke up** — two compounding issues. First, the shared-timeline audio path re-derived every ~10 ms WASAPI packet's position from its (frame-rounded, jittery) QPC timestamp and reconciled it against the running write cursor, inserting or dropping a sample or two on every packet (~100 micro-edits per second); only the first packet from each source is now aligned to the shared origin (preserving inter-source start offsets for sync) and later packets are appended contiguously. Second, the custom WASAPI capture polled a tiny ~22 ms buffer on a normal-priority thread, so under the CPU load of software H.264 fallback encoding the capture thread was starved and the buffer overran, dropping whole chunks. The capture now requests a 200 ms buffer and polls on a fixed 8 ms interval at highest thread priority.
- **Recorded audio lagged the video by ~1 second** — the audio source pads silence on demand (`ReadFully`), so the `MediaTranscoder` drained the audio stream far faster than real time and raced the whole audio track ~1 s ahead of the video; captured sound then landed ~1 s late on playback. Each audio sample request is now gated on captured-frame availability (proper producer/consumer back-pressure): the muxer only receives a 20 ms chunk once that many real frames have been captured across all sources. Audio stays locked to real capture progress (no racing/delay) and never reads an empty buffer (no silence-splicing crackle). Recorded audio is additionally advanced by the source's WASAPI stream latency so it lines up with video captured at the same instant. See [`docs/audio-video-sync.md`](docs/audio-video-sync.md).
- **Recordings had no audio because WASAPI capture never started** — the timeline-based audio capture exposed the raw WASAPI shared-mode mix format (a `WaveFormatExtensible`) to NAudio's mixing pipeline, which rejected it with `ArgumentException: Unsupported source encoding`. Both the system-audio (loopback) and microphone sources failed to start silently, so recordings were produced with no audio track. The capture now standardizes the mix format to its equivalent IEEE-float/PCM `WaveFormat` for the pipeline while still initializing WASAPI with the native mix format.
- **Video recording start now retries Media Foundation profile negotiation safely** — if the default H.264 profile hits `MF_E_TRANSFORM_TYPE_NOT_SET` (`0xC00D6D60`) during transcode preparation, Windows recreates the stream source and retries with a software Baseline profile instead of leaving native callbacks attached after a failed start.
- **Webcam teardown no longer unsubscribes from `MediaCapture.Failed`** — disposing the WinRT `MediaCapture` now owns cleanup and stale failure callbacks are ignored, avoiding a C#/WinRT `ExecutionEngineException` when stopping webcam capture.
- **Camera and microphone permissions are requested when their options are enabled** — Settings and the pre-record setup panel now request packaged-app device access immediately, revert denied toggles, and preserve each independently allowed option when webcam setup also enables the microphone.
- **Screen, webcam, system audio, and microphone now share one recording timeline** — independent Windows capture sources previously discarded their native start timestamps and were mixed from whichever packet happened to arrive first, so camera video and the two audio sources could begin at different offsets and drift apart. Recording now uses a single system-relative QPC origin: WASAPI packet timestamps preserve each audio source's exact offset (inserting silence or trimming overlap as needed), webcam timestamps are normalized against the same origin, and screen frames use that clock for presentation timestamps.
- **Default save locations are split by media type** — screenshots now default to `Pictures\TinyClips`, while video/GIF recordings default to `Videos\TinyClips` (reducing recording-related Controlled Folder Access prompts). A custom Save location still overrides all capture types.
- **Recordings no longer start late with several seconds of dead pre-roll** — the recorded video clock used to start the instant screen capture began, while the encoder, camera and audio were still warming up. That baked the warm-up (a frozen frame with no webcam) into the front of every clip, so a 5-second recording produced an ~8-second file, the webcam was missing from the start, and frames near the end were dropped (the warm-up pre-roll saturated the bounded frame buffer). Frame emission is now deferred until the encode pipeline is actually ready: capture warms up silently, the recorder waits briefly for the first webcam frame, flushes stale buffered audio, and only then starts the presentation clock — so the clip length matches the on-screen timer, the webcam is present from frame one, and audio stays in sync.
- **Video encoder profile no longer forced to Baseline** — earlier builds pinned the H.264 encoder to the Baseline profile to work around clips rendering blank in Media Foundation surfaces. That blank-playback symptom was traced to a transient system-side GPU/decoder issue (it also affected non-TinyClips recordings and cleared after a reboot), not the encoded file — Media Foundation's own decoder reads every frame with `start_time=0`. The encoder now defaults to the higher-quality **High** profile, with **Baseline** available as an opt-in compatibility choice in Settings.
- **Webcam overlay now actually composites into recorded video** — reading each webcam frame's pixel buffer used the `IMemoryBufferByteAccess` COM-interop interface, which fails to `QueryInterface` under C#/WinRT (`InvalidCastException`/`E_NOINTERFACE`). Every webcam frame was dropped before it could be cached, so the overlay never drew (`composited=0`) even though the camera was capturing normally. Frame bytes are now read through a fully WinRT-projected path (`SoftwareBitmap.CopyToBuffer` + `DataReader`). The compositor blends BGR under its own precomputed shape mask and ignores the camera's source alpha, so undefined driver alpha bytes no longer matter.
- **Recording setup panel no longer clips the close button** — the microphone and webcam device labels now use a fixed width so the panel keeps a stable size when device names load asynchronously, keeping the Record and close buttons fully visible.
- **Settings now opens immediately while microphones load in the background** — microphone device enumeration is now asynchronous, and the microphone picker shows a loading spinner until devices are ready instead of blocking the settings window during startup.
- **Picker overlays now match the tray popup shell style** — capture, screen, window, and countdown picker windows now use the same context-menu presenter behavior, 8px rounded window clipping, and filled popup surface treatment as the tray popup, making corners/backgrounds visually consistent.
- **Overlay windows now use a consistent popup presenter** — recording/processing and region select/indicator overlays now use the same context-menu presenter path as other picker overlays, reducing shell/chrome inconsistencies.
- **winget dependency installation no longer forces user scope** — removed `Scope: user` from the
  installer manifest generated for winget submissions. The app MSIX still installs per-user, but
  the .NET Desktop Runtime and Windows App Runtime dependency packages use machine/unknown-scope
  installers; forcing user scope made winget validation reject them with "No suitable installer found."
- **Recording overlays now appear immediately after countdown for video/GIF** — the red capture border and stop controls are shown before the recorder start call, so recording UI no longer appears late after capture has already begun.
- **"Show in Explorer after save" is now respected in all finalize paths** — post-trim and direct video/GIF finalization only reveal files in Explorer when the setting is enabled.
- **Stop panel is now visible during countdown but safely disabled** — for video/GIF captures with countdown enabled, the recording panel appears immediately with Stop disabled, then enables once recording actually starts.
- **Recording panel now prefers positioning above the selected region** — when there is space, the stop panel appears above the red region box; it falls back below or clamped in-view placement when needed.

## [v1.0.7-windows] - 2026-06-16

### Fixed
- **Onboarding "Skip" button is now reliably clickable** — moved it out of the custom title bar
  (where it overlapped the window's minimize/maximize/close caption buttons) into the wizard footer
  next to **Back**, and hid it on the final step where **Get started** already completes onboarding.
- **Settings now load and persist correctly in the installed (packaged) app** — fixed a
  first-load race where WinUI TwoWay bindings (theme, save location, file name template,
  screenshot/video options, microphone) wrote their controls' empty initial values back over
  the loaded settings, which showed blank fields and silently reset choices on every reopen.
  Persistence is now suppressed until the window's first layout completes, then the view model
  re-syncs from storage. An already-empty file name template also heals back to the default.

## [v1.0.6-windows] - 2026-06-16

### Changed
- **Switched to a framework-dependent MSIX** to keep the package small. The app no longer
  bundles the .NET Desktop Runtime or the Windows App SDK runtime. Instead the winget installer
  manifest declares both as package dependencies (`Microsoft.DotNet.DesktopRuntime.10` and
  `Microsoft.WindowsAppRuntime.1.8`), so winget installs the runtimes before the app, and the
  Windows App SDK runtime is also auto-acquired by the OS on machines with the Store/App
  Installer. This reverses the self-contained approach from v1.0.5 (which produced a ~56 MB
  package). The earlier `0x80073cf3` failure we saw was a Windows Sandbox artifact — Sandbox has
  no Store, so MSIX framework auto-acquisition cannot happen there; real machines and winget's
  validation pipeline can deliver the dependencies.
- The release workflow now builds with `SelfContained=false` + `WindowsAppSDKSelfContained=false`
  and asserts the package is genuinely framework-dependent (WindowsAppRuntime dependency present,
  no bundled `coreclr.dll`) before signing.

### Improved
- **Onboarding wizard now defaults to a wider layout** — increased the first-run welcome window
  width and relaxed step content max-widths so introductory copy is less likely to wrap on first launch.

### Fixed
- **Launch at login now survives app updates** — migrated from writing an `HKCU\...\Run` registry
  value (which pointed at the versioned `WindowsApps\<PackageFullName>` install path and silently
  stopped working after every MSIX update) to the supported `windows.startupTask` MSIX extension and
  `Windows.ApplicationModel.StartupTask` API. The Settings toggle now reflects the real OS-owned state
  and explains when Windows has disabled launch at login (e.g. turned off in Windows Settings → Apps →
  Startup, or blocked by policy). Unpackaged developer runs keep the registry behavior as a fallback.

## [v1.0.5-windows] - 2026-06-16

### Fixed
- **Clean-machine and winget installs now succeed** — the MSIX is now built **fully
  self-contained**, bundling both the .NET Desktop Runtime (`SelfContained=true`) and the
  Windows App SDK runtime (`WindowsAppSDKSelfContained=true`). Previously the package was
  framework-dependent and declared `Microsoft.WindowsAppRuntime.1.8` as a winget dependency,
  but winget does not auto-install MSIX framework dependencies, so installation failed at ~95%
  with `0x80073cf3` on clean machines and on winget's network-isolated Installation Validation
  VMs. The self-contained package has no external framework dependency and installs anywhere.
- **No more "install .NET Desktop Runtime" prompt** — the .NET runtime is bundled, so the app
  launches on a machine with no .NET installed.
- The build keeps the self-contained build and MSIX packaging in a single `dotnet build` so the
  reg-free WinRT `activatableClass` registrations are embedded in the app executable (their
  absence previously caused a `REGDB_E_CLASSNOTREG` startup crash). The release workflow now
  asserts those registrations and the absence of a framework dependency before signing.

## [v1.0.4-windows] - 2026-06-16

### Fixed
- **winget Installation Validation now passes** — the framework-dependent MSIX declares the
  Windows App SDK runtime (`Microsoft.WindowsAppRuntime.1.8`) as a package dependency in its
  AppxManifest. That runtime is missing on winget's clean, network-isolated validation VMs, so
  installation failed there (it succeeded locally only because the runtime was already present).
  The winget installer manifest now declares `Microsoft.WindowsAppRuntime.1.8` under
  `  Dependencies.PackageDependencies`, so winget installs the runtime first on any clean machine.
- **Installed MSIX no longer crashes on startup** — the winget/MSIX build was switched to
  self-contained packaging to clear winget validation, but the resulting package shipped an
  AppxManifest with **no** WinRT activation registrations. On a clean machine (without the
  Windows App Runtime installed) the app crashed immediately at `Application.Start` with
  `REGDB_E_CLASSNOTREG` (`0xc000027b`), because the installed package resolves WinRT activation
  from the manifest, not from the executable's embedded reg-free manifest. The release workflow
  now packages a **framework-dependent** MSIX with the supported MSBuild MSIX tooling, which
  emits the full set of `ActivatableClass` registrations and declares the Windows App Runtime as
  a framework dependency (the same configuration as the original, working v1.0.0 release). The
  runtime is acquired automatically by winget/Store at install time.

## [v1.0.0-windows] - 2026-06-15

### Added
- **Branding overlay** — when enabled in Settings, captures get a subtle "Captured on Tiny Clips"
  badge (a rounded black pill with white text) in the bottom-right corner, matching the macOS app.
  It is burned into screenshots, every GIF frame, and every video frame; the badge scales with the
  capture height. Off by default.
- **Multi-monitor capture targeting** — on multi-display setups, Settings now includes a capture
  target mode (**Ask every time**, **Display under cursor**, or **Main display**) for Screen/Region
  captures. Region selection now works across all monitors when needed, and countdown/recording/
  processing overlays are anchored to the selected display.
- **Microphone & system-audio toggles in the recording bar** — while recording a video, the
  floating recording bar now shows two small icon toggles (microphone and system audio) next to
  Stop. Toggling them updates the audio defaults used for your next recording, so you can quickly
  flip audio sources on/off without opening Settings. The toggles are hidden for GIF captures
  (which have no audio).
- **Drag the selected trim region** — on the video/GIF trim bar you can now grab the highlighted
  selection between the two handles and slide the whole range left or right (its length is
  preserved), in addition to dragging each handle individually. The cursor shows a move icon over
  the selection and a resize icon over the handles.
- **Processing indicator after you stop a recording** — when you stop a video or GIF capture, a
  small always-on-top panel with a spinner and "Processing…" / "Finalizing your clip" appears while
  the clip is encoded, so it's clear the app is working before the trimmer or save completes. The
  panel is excluded from screen capture and dismisses automatically when finalizing finishes.

### Removed
- **Clips Manager & upload scaffolding removed** — the unused Clips Manager library service and the
  Uploadcare/auto-upload settings (which had no UI and no working backend on Windows) were deleted
  to keep the app focused. Browse your captures in File Explorer; "Show in Explorer" after each
  capture still works.

### Fixed
- **Trim bar handles & scrubbing now respond to the mouse** — the single-line trim control was
  completely inert: its hit-test surface was disabled (the inner canvas had hit-testing turned off
  and the control's transparent background isn't painted by the default `UserControl` template), so
  no pointer events ever reached it. The track now has a real transparent hit surface, so the start
  and end handles drag, and clicking the dimmed groove scrubs the playhead.
- **Countdown now reliably shows before video & GIF recording** — the pre-capture countdown card
  stopped appearing because the window was clipped to a rounded square (`SetWindowRgn`) before it was
  ever shown, leaving the surface blank. The rounded clip and positioning are now applied after the
  window is activated, so the countdown displays again for all capture types.
- **Editor selection box now covers text & freehand annotations fully** — selecting a text or
  draw (freehand) annotation previously showed a tiny selection box anchored at the start point,
  and the clickable hit area was just as small. Text is now measured to its rendered size and
  freehand strokes recompute their bounds from the drawn path (padded by the stroke width), so the
  selection marquee and hit-testing cover the entire annotation.

### Changed
- **About page now links directly to issue/feature requests with prefilled details** — Settings →
  About now includes an **Open an issue or feature request** link that deep-links to the GitHub
  repo issue form and pre-fills app version + Windows runtime details (similar to the macOS flow).
- **Store-vs-Direct behavior now uses a build flag** — Windows keeps one feature set (no Pro tier),
  and store-specific distribution behavior is now controlled by
  `-p:TinyClipsStoreBuild=true` / `TINYCLIPS_STORE_BUILD` (for example, hiding direct/winget update
  surfaces in Store builds).
- **Windows privacy policy URL is now set for distribution metadata** — the winget locale manifest
  now publishes `PrivacyUrl: https://tinyclips.app/privacy.html`, and Windows packaging docs now
  reference the same URL for Store listing metadata.
- **Repository renamed to `jamesmontemagno/tiny-clips`** — the GitHub repository link on the
  Settings → About page, the winget manifests, and all documentation now point at the new
  `tiny-clips` repository (the old `tiny-clips-mac` URLs continue to redirect). The winget package
  identifier is unchanged (`Refractored.TinyClips`).
- **Default save location is now `Pictures\TinyClips`** — new clips default to a `TinyClips` folder
  inside your Pictures library (matching the macOS app) instead of the Desktop, when you haven't
  chosen a custom save folder in Settings.
- **Video trimmer now uses a single play/pause button instead of the full media transport bar** —
  the built-in media transport controls are hidden (you scrub with the trim bar), replaced by one
  play/pause toggle next to the frame stepper. The icon swaps between play and pause, and preview
  playback stops automatically at the trim end (pressing play again restarts from the trim start).
- **GIF preview button now shows a true play/pause state** — the GIF trimmer's preview toggle now
  swaps its icon between play and pause (and updates its label/tooltip) instead of showing a static
  play glyph.
- **GIF now uses the Settings "Pictures" icon in the tray & picker** — the GIF capture tile in the
  system-tray popup and the GIF mode badge in the capture picker now use the same Pictures glyph
  as the GIF page in Settings, for a consistent icon across the app.
- **Settings has an About page** — a new **About** section in Settings shows the app name and
  version, a link to the project's **GitHub repository**, and a `© <year> Refractored LLC`
  copyright line.
- **Video & GIF trimmers now use a single-line trim bar (macOS-style)** — both trimmers replace the
  previous stacked start/end (and current-frame) sliders with one custom `TrimBar`: a dimmed track
  with an accent-colored selection between two draggable handles and a movable playhead. Drag a
  handle to set the start/end, or click/drag the track to scrub. The playhead follows playback and
  frame stepping, matching the Mac app's trim slider.
- **App & tray icon restyled to match the macOS app** — the Windows icon set now uses the same
  glyph as the Mac app (four corner focus-brackets around a solid center dot) in place of the older
  nested-squares-with-crosshair mark, while keeping the blue gradient background. Every asset
  (tray icon, app icon, Start tiles, Store logo, splash screen, lock-screen logo) was regenerated
  from a single source via `windows/tools/generate-icons.py`.
- **Default save location now matches the macOS app (Desktop)** — newly captured clips default to
  the user's **Desktop** for every capture type, mirroring the Mac app, instead of
  `Pictures\TinyClips` / `Videos\TinyClips`. Picking a custom Save location still overrides this.
- **Settings shows the effective save location** — the Save location card previously rendered a
  blank line until you picked a folder, because the default Pictures\TinyClips path is resolved at
  save time rather than stored. It now displays the resolved folder, labelled `(default)` when no
  custom location has been chosen.
- **More speed presets for video & GIF trimmers** — the playback/output speed dropdown now offers
  finer and wider steps (0.1x, 0.25x, 0.5x, 0.75x, 1x, 1.25x, 1.5x, 1.75x, 2x, 2.5x, 3x, 4x, 5x)
  instead of the previous six, defaulting to 1x.
- **Countdown overlay redesigned (clean rounded square)** — the pre-capture countdown is now a
  single rounded-**square** card with a big centered number and a subtle accent border. The old
  circular clip + inner ring (which read as a "box in a box") was removed; the window is clipped
  to the same rounded square as the card so it fills edge-to-edge. Still excluded from recordings
  and hidden before the first captured frame.
- **System-tray popup redesigned (PowerToys-style)** — clicking the tray icon (left or right)
  now opens a compact custom popup with the three primary capture actions (Screenshot, Video,
  GIF) as large tiles across the top and a row of small icon buttons (Settings, Guide, Exit)
  at the bottom, instead of a vertical context menu. The popup is a borderless acrylic window
  anchored next to the cursor that light-dismisses on focus loss. This also resolves the
  first-open clipping seen with the previous `MenuFlyout`-based menu on high-DPI displays.
- **Screenshot editor: redesigned layout (left tool rail + inspector)** — tools now live in a
  vertical rail on the left with a contextual **inspector** panel beside them (mirroring the macOS
  app), and the output actions (Apply crop, Undo, Delete, Reset, Copy, Save) sit in a top bar.
  Selecting an annotation loads its properties into the inspector so they can be re-edited.
- **Screenshot editor: continuous sizes** — stroke width (1–40 px), number-badge size (50%–400%),
  and text font size (10–200 px) are now sliders instead of fixed presets.
- **No Pro gating on Windows** — the Pro concept was removed entirely from the Windows app. All
  features (mouse-click overlays, separate GIF click styles, branding, uploads, etc.) are always
  available; the Pro settings section, upsell banners, and the `IEntitlementService`/`ProFeature`
  abstraction were deleted to keep the app simple.

### Fixed
- **Screenshot editor: text tool no longer vanishes on click** — adding text used a fragile inline
  overlay box whose focus raced with the pointer release, so it appeared and instantly disappeared,
  and its resize grip was tiny. Text now opens a proper modal **text dialog** with a multi-line entry
  field, so the click-and-it's-gone behavior is gone.
- **Screenshot editor: arrowhead tip poke-through** — the arrow shaft was drawn all the way to the
  tip with a round end cap, so the cap poked past the filled arrowhead. The shaft now stops short of
  the tip and the arrowhead is aligned to the true tangent at the tip, so the point looks clean.
- **Screenshot editor: tool rail clipping** — the tool rail icons could be cut off at fractional
  display scales (e.g. 125%): the buttons kept their default internal padding and the auto
  scrollbar overlapped the right edge. The rail now uses zero-padding 44×44 buttons with centered
  glyphs and reserves space for the scrollbar, so every tool icon is fully visible.
- **Screenshot editor: background panel clipping** — the Background expander's padding/corner/shadow
  sliders and style dropdown were cut off on the right edge of the inspector; the panel now stretches
  to fit and no longer overflows.
- **Screenshot editor: tool rail clipping** — the vertical tool rail is now scrollable, so the
  lower tools (Draw, Text, Number, Redact) are no longer cut off on shorter editor windows.
- **Screenshot editor: arrow/line crash** — drawing an arrow or line that pointed up or to the
  left crashed the app (`ArgumentOutOfRangeException` from a negative-size `Rect`). Lines and
  arrows are now stored as directed endpoints and render correctly in any direction.
- **Screenshot editor: editor failed to open** — the redesigned inspector sliders fired their
  `ValueChanged` handlers during XAML load (before controls existed), throwing a
  `NullReferenceException`/`XamlParseException` so the editor never appeared after a capture or via
  "Open with Tiny Clips". The initialization guard now defaults on.

### Added
- **Screenshot editor: redaction styles (blur, pixelate, solid)** — the redact tool now has a **Style**
  picker in addition to the strength levels. Choose **Blur** (gaussian, the previous behavior),
  **Pixelate** (mosaic blocks whose size scales with strength), or **Solid** (a hard black bar). The
  style applies per-redaction and can be changed after selecting one.
- **Screenshot editor: rich text dialog** — the text tool now opens a dedicated dialog with **bold,
  italic, underline and strikethrough** toggles, font and size pickers, a text color picker and a live
  preview, confirmed with **OK**. Double-click an existing text label to reopen the dialog and edit
  it (clearing the text deletes the label). Styling carries over to the next text you add.
- **Screenshot editor: straight & curved arrows** — the arrow tool gains an **Arrow** style picker
  (Straight, Curved, Curved alt) in the inspector. Curved arrows bow to either side via a quadratic
  bezier shaft, and the style can be changed per-arrow after selecting it.
- **Trimmers: export the current frame as a PNG** — both the video and GIF trimmers now have an
  **Export frame** button that saves the frame currently shown as a still PNG into the Tiny Clips
  folder (with a save notification). For video, the frame is extracted at the exact paused
  position; for GIF, the exact frame on screen.
- **Trimmers: frame stepper** — left/right step buttons move the preview one frame at a time. The
  GIF trimmer adds a current-frame scrubber + "Frame X / N" readout; the video trimmer nudges the
  paused position by a frame and shows the current position.
- **Screenshot editor: image dimensions** — the editor's top bar now shows the current image
  size (`W × H px`) on the right, updating after a crop is applied.
- **Screenshot editor: shape fill color** — rectangles and ellipses can now be filled with a
  color (with adjustable opacity). Fill is **off (transparent) by default**; enable it and pick a
  color in the inspector.
- **Screenshot editor: text font & color controls** — the Text tool now lets you pick a font
  family and size; numbered badges have an independent **number color** (default white) on top of
  the badge fill color.
- **Screenshot editor: Shift to constrain** — hold **Shift** while drawing a rectangle/ellipse for
  a perfect square/circle, or while drawing a line/arrow to snap to horizontal, vertical, or 45°.
- **Screenshot editor: export background, padding, corners & shadow** — a new **Background**
  toolbar control adds a styled backdrop behind the screenshot (Transparent, Solid, or Gradient)
  with 12 solid + 12 gradient presets and a custom color picker, plus **Padding** (0–160 px),
  **Corner radius** (0–60 px), and **Shadow** (0–40) sliders. The screenshot is rendered as a
  rounded, elevated card composited over the chosen background at full resolution on save/copy,
  mirroring the macOS editor's export background feature.
- **Screenshot editor: redaction strength & number-size levels** — the Redact tool now offers
  **Light / Medium / Heavy** blur strength and the Number badge tool offers **50%–200%** size
  presets, both shown contextually in the toolbar (mirrors the macOS app's inspector controls).
- **Screenshot editor: real fuzzy redaction** — redaction now applies a true Gaussian blur of
  the underlying content (intensity driven by the chosen level) in both the live preview and the
  saved/exported image, replacing the previous flat translucent block.
- **Programmable keyboard shortcuts** — the Screenshot, Record video, and Record GIF global
  shortcuts can now be reassigned from Settings (click **Edit**, then press a combination that
  includes Ctrl/Alt/Shift/Win) or **Reset** to the defaults; changes re-register the global
  hotkeys immediately.
- **Per-capture video time limit** — the capture picker now has a time-limit dropdown for video
  (No limit / 1 / 2 / 5 / 10 / 15 / 30 min) that overrides the default from Settings for that
  recording.
- **Open with Tiny Clips** — image files (.png/.jpg/.jpeg) can be opened directly in the
  screenshot editor via the Windows "Open with" menu (file-type association in the package).
- **Microphone device picker** — when "Record microphone" is on you can now choose which input
  device is recorded (defaults to the system default) in the Video settings.
- **Separate Video and GIF mouse-click styles** — the Mouse Clicks settings now have independent
  size, opacity, and color controls for video versus GIF recordings, each with a Fluent
  **color picker** (the GIF group is disabled while "GIF uses video click settings" is on).
- **GIF trimmer preview playback** — a play/pause toggle animates the selected frame range in the
  GIF trimmer, honoring per-frame delays and the chosen output speed so you can preview the result
  before saving.
- **Screenshot editor annotations** — parity with the macOS editor: rectangle, ellipse, arrow,
  line, freehand draw, text, numbered badges, and pixelated redaction, on top of the existing
  crop. Each annotation has a color picker and stroke-thickness selector; annotations can be
  selected, moved, deleted, and undone. Single-key tool shortcuts (V/C/R/O/A/L/D/T/N/B),
  `Ctrl+Z` undo and `Del` to remove the selection. Annotations preview live as XAML shapes and
  are baked into the image at full resolution with Win2D so the saved/copied PNG or JPEG matches
  the preview exactly.
- **Audio recording for video** — microphone and/or system ("desktop"/loopback) audio is now
  captured via WASAPI (NAudio), mixed and resampled to 48 kHz / 16-bit stereo, and muxed into the
  recorded MP4 as an AAC track. Honors the existing **Record system audio** / **Record microphone**
  toggles and the microphone device picker; each source is best-effort (a denied mic still records
  system audio, and vice-versa). GIFs remain silent. Adds the `microphone` device capability to the
  package manifest. *(A/V sync needs an on-hardware listen test — cannot be validated in CI.)*
- **Copy video / GIF to clipboard** settings — recorded MP4s and GIFs can now be copied to the
  clipboard (as a file) automatically after capture, alongside the existing screenshot copy
  (which also places the bitmap for direct paste). Toggles added to the Video and GIF sections.
- **Mouse-click visual overlays** in video and GIF recordings: a global low-level mouse hook
  (`MouseClickMonitor`) records click timing/position, and `MouseClickOverlayCompositor` draws
  expanding, fading pulse rings into each captured frame (parity with the macOS
  `MouseClickOverlayProcessor`). Honors the per-type enable toggle and is gated to monitor/region
  targets (window targets are skipped, matching the mac restriction).
- Mouse-click **highlight color** setting with a live preview swatch in the Mouse Clicks section.
- Region / Screen / Window **capture picker** shown before each capture, with `R` / `S` / `W`
  shortcuts and an inline pre-capture countdown (parity with the macOS picker).
- Per-window and per-monitor capture targets (`CaptureTarget`) wired through screenshot, video,
  and GIF pipelines.
- First-run **onboarding** wizard and an in-app **Guide** (help) window.
- Settings parity sections: **Mouse Clicks**, **Branding**, and a **Pro** status notice.
- **Pro feature gating** (`IEntitlementService` / `ProFeature`) for the direct build; mouse-click
  visuals, branding overlay, and upload are gated and surface an upsell when locked.
- `windows/docs/dpi-and-coordinates.md` documenting the pixel-vs-DIP capture strategy.
- **Screenshot editor** that opens after each screenshot (toggleable): drag-to-crop with
  apply/reset, copy to clipboard, save (overwrite), and save-a-copy.
- **Video trimmer** with a preview player and start/end range sliders that renders a trimmed
  `(trimmed)` MP4 via `MediaComposition`.
- **GIF trimmer** that drops leading/trailing frames and re-encodes a `(trimmed)` GIF with
  preserved per-frame delays.
- Settings toggles to open the editor / trimmers automatically after capture
  (**Screenshot**, **Video**, **GIF** sections).
- Dedicated stop-recording hotkey (`Ctrl+Shift+S`) shown in the tray menu, recording indicator,
  and Guide.
- Region countdown indicator that outlines the selected capture region until recording or
  screenshot capture begins.
- **Recording indicator** — a floating always-on-top panel shown while recording video or GIF,
  with a live `MM:SS` elapsed timer, the stop hotkey, and a **Stop** button.
- **Launch at login** — optional setting that starts TinyClips when you sign in to Windows
  (via the `HKCU\...\Run` registry key).

### Changed
- **Screenshot editor toolbar** is now cleaner and contextual — the stroke-thickness, number-size,
  and redaction-strength controls show only for the tools they apply to, and the stroke widths now
  match the macOS app's **1 / 2 / 4 / 6 / 8 / 10 px** options.
- **Settings** is now organized into a left **NavigationView** with one section per group
  (General, Screenshot, Video, GIF, Mouse Clicks, Branding, Hotkeys, Pro).
- **Pro features are unlocked** in the direct (non-Store) build, matching the macOS direct
  distribution; the Store build will gate them via a StoreContext-backed entitlement service.
- **Region selector** now shows a live snapshot of the screen behind a hole-punch dim, so the
  area being captured stays clear and fully visible (instead of dimming the whole screen).
- **Screen** and **Window** pickers are now compact, centered dialogs that leave the rest
  of the desktop visible rather than graying out the entire display.
- The capture picker, the pickers, and the countdown now use a translucent **acrylic** backdrop
  so the desktop shows through; the **countdown** is a smaller circle.
- The **capture picker** and the **recording indicator** can be dragged to reposition them.
- New **app icon** (512px base + refreshed MSIX tiles) recreating the viewfinder mark crisply.
- **Trimmers** redesigned with a cleaner preview / trim-range / footer layout and a **Speed**
  control (GIF output speed is applied to frame delays; video speed currently affects preview).
- A new **Reopen capture picker after each capture** setting re-shows the picker when a capture
  finishes.
- The **screenshot editor and video/GIF trimmers** now open maximized (full screen) for more
  working room.

### Fixed
- **Screenshot editor text entry** — clicking to place a text annotation no longer immediately
  dismisses the text box. Focus is now deferred past the pointer interaction and the transient
  focus-loss is ignored, so you can type; **Enter** commits and **Esc** cancels.
- **Countdown lingered in recordings** — the countdown badge now hides itself before the final
  frame and is excluded from screen capture, so it no longer appears in the recorded video/GIF and
  no longer hangs at "1".
- **Countdown styling** — redesigned as a clean circular badge (acrylic, clipped to a true circle
  with a thin accent ring) instead of the previous "box in a box" look.
- **Recording region outline** is now a bright, thicker red so it is clearly visible while
  recording a region.
- **Tray menu was clipped on its first open** — the SecondWindow context menu is now
  warmed up invisibly at startup (DWM-cloaked) so the first menu is measured at the correct
  display scale instead of being cut off at the bottom.
- **Drag jitter** when moving the capture picker and recording indicator — dragging is now
  cursor-anchored, so the windows follow the pointer smoothly instead of jumping.
- **Screenshot editor crash** — removed a reference to a nonexistent WinUI resource key
  (`AccentFillColorSelectedContentBackgroundBrush`) that threw during XAML parse and silently
  prevented the editor from opening; opening is also now wrapped with a reveal/toast fallback.
- **Countdown** is now a compact rounded square instead of a large background panel.
- **Region outline is now hollow** (a punched-out frame) so the content being recorded is
  visible through the middle.
- **Recorded MP4 was vertically flipped** — video frames are now written with the correct
  top-down orientation (the GIF path was already correct).
- **Screenshot editor** now reliably opens and comes to the foreground after a screenshot.
- The screen is **no longer dimmed** between finishing a region selection and the recording
  starting for video/GIF.
- A **region outline** now stays visible (click-through and excluded from capture) while
  recording a region, and the outline is drawn just outside the captured area.
- The **recording indicator** is excluded from capture so it no longer appears in recordings.
- Quitting the app while a **GIF** recording is active now finalizes the GIF instead of
  abandoning it, and the exit path no longer blocks the UI thread.
- Launch-at-login registry value is now **quoted** so executable paths with spaces work.
- Hotkey labels now render punctuation/symbol keys (e.g. `-`, `=`, `,`) instead of `?`.

### Removed
- The redundant **Capture Region** item from the tray menu; region capture is still available
  via the **Capture Screenshot** flow's picker (`R`).
- The **Clips Manager** library window (and its `ClipTile` view-model) for now; captures still
  save to the configured output folders and surface via Explorer + save toasts.

### Notes
- Captures are recorded to the configured output folders and surfaced by save toasts /
  reveal-in-Explorer — no separate database to keep in sync.
- Real-time mouse-click & branding compositing, microphone/system-audio muxing, and MSIX/Store
  packaging are **not yet implemented** in this port.

## [0.1.0] — Phase 1 capture core

### Added
- Tray-only WinUI 3 app with a Fluent menu, light/dark/system theming, and a custom tray icon.
- Screenshot (PNG/JPEG), drag-selected region capture, H.264 MP4 video, and animated GIF.
- Global hotkeys (`Ctrl+Shift+5/6/7`), pre-capture countdown, and save toast notifications.
- Native Settings window (General / Screenshot / Video / GIF / Shortcuts).
