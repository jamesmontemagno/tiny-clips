# Tiny Clips 3: Mac walkthrough

Quit other copies of Tiny Clips. Nightly uses `main`, so run this branch from a clean checkout:

```sh
git fetch origin
git switch tinyclips3
git pull --ff-only origin tinyclips3
open mac/TinyClips.xcodeproj
```

In [Xcode](../CONTRIBUTING.md#project-setup), run **TinyClips** (Cmd-R). Allow screen recording and microphone access. From the menu bar camera, open **Settings**:

- **Video** and **GIF:** enable **Open trimmer after recording** and **Save immediately**.
- **Settings → Styles → Screenshot → New style:** set a gradient, a tapered orange arrow, a blue rectangle and a bold oval callout. Switch between shapes and callouts to check that each keeps its own settings. Save the style.

## Capture and editor checks

1. With **Settings → Screenshot → Show floating preview** set to **When no editor opens**,
   save a screenshot with the editor on, then off. Expect a thumbnail only on the second take.
   **Always** also shows it alongside the editor; **Never** dismisses previews. Repeat with
   clipboard-only and scrolling captures. Temporary captures must not appear in Recent or Library.
2. In the screenshot editor, shrink the window and select each tool on the left. Hide the options
   with the sidebar button or Control-Command-S and reopen them by clicking a tool. Check **Styles**, **Save**, and
   the zoom controls in light and dark mode. In Studio, click both halves of **Export**.
   At each editor's minimum window size, try **Show scroll bars → Always** in macOS Appearance
   settings. Check the Background swatches, Text and Redact choices, and Studio's Zoom and
   expanded Caption style controls. The last choice and each button label should fit without
   horizontal scrolling. Choose a long font name in the screenshot editor and a long narration
   name in Studio's Audio panel. Both should wrap, and the menu should still identify the
   selected item. Click the screenshot several times before and after adding an **Image**
   annotation. The Image button should not dim on clicks, and should still open its menu
   when clicked directly. Check that dragging the inserted image still moves it.
   Restore the original scrollbar preference.
3. For GIF, video, and Studio, use **W** on a sample window. Move it and overlap it with another
   sample window. Only the selected window should appear. Repeat with **Window → Window area**:
   expect the original screen bounds, including overlaps. Close the target during countdown and
   verify that Window only never falls back to the display. Cancel by clicking the badge or
   pressing Esc. For a large GIF area, hover over or click the info icon beside the duration.
4. Drag the six-dot grip on the capture picker, then on the setup and live recording bars.
   Try the first drag after clicking another app. Check that menus, shortcuts, Pause, and Stop
   still work and that starting or restarting a take keeps the moved position. Move the bar to
   a second display, disconnect it, and reopen the picker: all controls should be reachable.
   Try scrolling capture and a camera-only take, too. With VoiceOver, use the **Move panel**
   handle's actions to move to a corner. Moving controls should not move the capture target.
5. Add a mark in the screenshot editor and choose **More → Pin to Screen** without saving.
   The edited image should float in the center of the display under the pointer. Move it with
   an arrow key, resize with Shift and an arrow key, then press Esc. Only the pin should close.
   Repeat with a saved screenshot from **Recent Captures** or the **Clips Library**.

## Precision tools

In the menu bar, **Clips Library** is directly above **Open Capture Folder**. Check **Open Studio
Folder** with both a shared save folder and separate folders. **Precision Tools** is in the lower section.

1. Open **Precision Tools → Pick Color**. Try a sharp color boundary on both a Retina and
   a non-Retina display. The outlined magnifier cell is the pixel copied. Use the arrow keys
   and Return to copy without the mouse, or click without moving the pointer after using the
   arrows to copy the same highlighted pixel. Cancel selection with Esc to leave the clipboard alone.
   Verify HEX, RGB, HSL and **Copy All**, then pick a nearby shade and return to the original.
   Set a global HEX shortcut in **Settings → Keyboard Shortcuts**.
2. Choose **Measure Area** and drag, or press **S** to snap to a window or nearby edge. The
   result shows the size, aspect ratio and a to-scale diagram. Copy width, height, size, area,
   diagonal, position, region and edges individually (plus point size on a Retina display), or use
   **Copy Size** and **Copy All**.
3. Choose **Read QR or Barcode** and select a region containing a QR code and a linear barcode.
   Use **Previous Code** and **Next Code** to revisit results and **Copy** to copy decoded text.
   For a web link, verify that **Open Link…** shows the URL and that Cancel does not launch the
   browser. Repeat with keyboard navigation and VoiceOver. Decoding uses Apple Vision; the exact
   barcode formats supported can differ from Windows' ZXing.Net. None of these tools writes a clip
   or exposes the result to agents.

## One recording, three outputs

1. **Record Video → Region.** Turn on the mic, type sample text and speak for 12 seconds. Pause and resume: the clock should stop and restart. Stop recording. On the waveform, scrub to 2 s and press **I**, then 10 s and **O**. Use **Space** to play and pause inside the selection. Set **Output speed** to **2x**. Expect a muted preview but a **4 s MP4 with audio**. Don't save yet.

2. **Frame → Annotate This Frame.** Draw an arrow, crop it out and **Apply Crop**. Reopen Crop, **Select All** and apply. Move the restored arrow. Choose your style in **Styles**: the canvas and new marks change, not the arrow. **Manage styles…** should focus the same Styles section, even if Settings is open. Edit and cancel; your screenshot stays put. Draw the saved variants. **Restyle existing markup** should recolor the original arrow without tapering it. Undo, copy, close and check the image in Preview (Cmd-N).

3. **Selection → Make GIF from Selection.** Expect **8 silent seconds at 1x**. Crop the loop. Set **File Size Limit → Under 1 MB** (raise via **Adjust** if needed). Compare **Edited** and **Fitted** at **1:1**. Hover over **File size**, then **Save Fitted Copy**. Finder's **Get Info** should match the exact bytes, strictly below the limit.

4. **Save a Copy.** Both editors should return to the same paused trim. Toggle **Remove audio** to check the footer, then leave it off and save. In QuickTime, compare the 4-second copy with sped-up speech against the untouched 12-second original.

## Replace a screenshot

1. Open two screenshots. In the first, add an arrow, a numbered step, a mask over a **dummy** field and a magnifier. Choose **More → Replace Image → Capture Replacement**. Try Region, Screen, Window only and Window area, including on a second display with a different scale. Cancel once during selection and once in the preview. Only the first editor should hide and regain focus; neither edit, Recent nor the clipboard should change.
   With another app frontmost, also start a region or window capture from a global shortcut and make the first selection on the second display. The initial press and drag should draw a region, and the first click on a highlighted window should select it. Verify that Escape still cancels and that Tab and Return still select a window without the mouse.
2. Choose a file showing the same UI at a different size with the field moved. With the keyboard and VoiceOver, switch placement, bring an outside mark into frame and apply. Undo and redo once. Verify the image and editable marks switch together. Copy, Save and Save As, including their shortcuts, must be unavailable until you confirm review.
3. Move the mask onto the new field and inspect the magnifier. Confirm review, move the arrow and save to a new file. Moving the mask again should block export. After another review, save again and reopen the flattened copy in Preview. Check the field and magnifier, and that neither input changed.

## Studio

1. **Handoff.** In **Clips Library**, right-click the original → **Trim Clip**. Select 2–10 s at **1x**, pause at 5 s, enable **Remove audio** and **Continue in Studio**. Expect a paused, muted draft, not another MP4. Extend the trim and disable **Audio → Mute original audio** to recover footage and speech.

2. **Chapters.** Try **Show Track**. Collapse the timeline: playback and time should remain. Expand it, add the shorter MP4 via **Add Clip**, then choose **Project → Create Plan from Timeline**. In **Plan → Chapters**, edit public titles, jump to a timestamp and **Copy chapters**. Paste into TextEdit: only times and titles should appear. Narrow the window and try **Both Panes**.

3. **Captions.** Start **Studio Recording** (**Record now** if prompted). Record five seconds with the mic on and say "Click Cancel." Mute the original, rewind and use **Audio → Add Narration** to say "Click Save." On supported Macs (macOS 26+), choose **Captions → Generate Captions → Finished video**. Expect "Save," not "Cancel." Otherwise use **Subtitles → Import for Finished Video** with an SRT or WebVTT file.

   Correct a line and **Apply**. Fresh Studio recordings need no v4 upgrade; trimmer drafts do. Toggle **Show in video**: the movie changes, but both **Subtitles** export formats work either way. Mute narration and expect a review warning.

4. **Styles.** In **Settings → Styles → Screenshot**, make or pick a style with an orange arrow and a navy gradient. Under **Studio**, choose **New from screenshot style**. Expect the backdrop, frame shape and mark colors to match, and a summary listing what did not carry over. Make it the default and record a Studio clip: the background and new arrows should already match. In the Studio editor, open the toolbar's **Styles** menu, pick the style (or choose **Choose what to apply** and turn off **Screen** and **Camera**), then **Apply**. Undo should restore everything in one step, and an arrow you drew earlier should keep its color. **Manage styles…** opens Settings at Styles. Save the project, rename or delete the style, and reopen it: the look stays.

5. **Highlights and Demo Kit.** Open a single recording made before this build. Press **⇧I**, move the playhead and press **⇧O**: expect the v4 upgrade question once, then a lettered band on the **Highlights** lane above the trim bar and the highlight bar under the transport. Drag the band and each end near the playhead, a cut and a moment: it should snap, the preview should follow the dragged edge, and holding Option should drag freely. Release and Undo once: the band returns in one step. Rename it in the bar, type exact In and Out times, press **L** to loop it and Space to stop. Choose **Make GIF…**: the GIF editor opens with just that range (cuts left out); cancel to return to Studio. With nothing selected, **Export → Make GIF…** should add **Highlight 2** for the scene at the playhead first. Use **Export Highlight Video…** and check the MP4's length matches the bar.

   Then use the Feature announcement plan. In the **Quick demo** step's **Highlights** menu, choose **New Highlight**: it appears on the lane tagged with the step's number; adjust it there. Close and reopen the project, then shorten an earlier step: the highlight should still replay the same action. Switch to a same-length take for **Quick demo**: expect **Needs review** in the bar, and check that ordinary export and chapter review still work; **Fix** should propose new bounds. In **Export Step**, choose the highlight under **Range**.

   Open **Export → Demo Kit** and choose only GIF, PNG and chapters. Preview the Highlight, choose a frame with an annotation and a redaction, edit the public chapter titles, and save to a test folder. Verify only the chosen files are written, and check the GIF limit and the PNG's edits. Add MP4 and choose a GIF limit that cannot fit: verify the movie succeeds, then retry just the GIF with a larger limit. Open the workflow again and check that the preset retains choices but not the previous media selections, reviews or folder.

6. **Moments, pointer and annotations.** Select the mic and enable shortcut labels from recording settings. Mark a moment before and after a pause. Reopen the project, jump to both flags and drag each trim handle both forwards and backwards (right to left): the preview should show the frame at the handle while you drag, and the backward drag should feel as smooth as the forward one. A trimmed-out flag should disappear and return on Undo. Open the marks menu and choose **Clear All Marks**, then Undo. In **Pointer**, drag the size slider from 25% to 1000%, turn on **Bounce on click** and try Pop, Press and Spring at a small and a large amount, then try each click highlight style (Ring, Ripple, Pulse, Target, Burst, Confetti) at the default and a large size. Compare with the MP4: the cursor and click effects should match the preview, confetti and bursts should stay inside the screen card, and there should be no flags in the picture. Add a **Line**, a **Mouse pointer** in each style, and a **Text** from the Text menu; check the **Callout style** choice (None, Rectangle, Oval, Thought), then rotate, time and export them. In **Settings → Styles → Studio**, set line, pointer and callout shape defaults and a click highlight style, apply the style, and add one of each to confirm they start with those values. In the screenshot editor, check that **Styles** and **More** (the ellipsis) line up with the other toolbar controls.

## Timed GIF

**Record GIF → Region** with a small area. Choose **5 s**, pause briefly and resume. It should stop once after five active seconds. With **File Size Limit** off, trim a frame and **Save a Copy**. Reopen the original to confirm it still has the full loop.
