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
- **Screenshot → Styles → New style:** set a gradient, a tapered orange arrow, a blue rectangle and a bold oval callout. Switch between shapes and callouts to check that each keeps its own settings. Save the style.

## One recording, three outputs

1. **Record Video → Region.** Turn on the mic, type sample text and speak for 12 seconds. Pause and resume: the clock should stop and restart. Stop recording. On the waveform, scrub to 2 s and press **I**, then 10 s and **O**. Use **Space** to play and pause inside the selection. Set **Output speed** to **2x**. Expect a muted preview but a **4 s MP4 with audio**. Don't save yet.

2. **Frame → Annotate This Frame.** Draw an arrow, crop it out and **Apply Crop**. Reopen Crop, **Select All** and apply. Move the restored arrow. Choose your style in **Styles**: the canvas and new marks change, not the arrow. **Manage styles…** should focus the same Styles section, even if Settings is open. Edit and cancel; your screenshot stays put. Draw the saved variants. **Restyle existing markup** should recolor the original arrow without tapering it. Undo, copy, close and check the image in Preview (Cmd-N).

3. **Selection → Make GIF from Selection.** Expect **8 silent seconds at 1x**. Crop the loop. Set **File Size Limit → Under 1 MB** (raise via **Adjust** if needed). Compare **Edited** and **Fitted** at **1:1**. Hover over **File size**, then **Save Fitted Copy**. Finder's **Get Info** should match the exact bytes, strictly below the limit.

4. **Save a Copy.** Both editors should return to the same paused trim. Toggle **Remove audio** to check the footer, then leave it off and save. In QuickTime, compare the 4-second copy with sped-up speech against the untouched 12-second original.

## Studio

1. **Handoff.** In **Clips Library**, right-click the original → **Trim Clip**. Select 2–10 s at **1x**, pause at 5 s, enable **Remove audio** and **Continue in Studio**. Expect a paused, muted draft, not another MP4. Extend the trim and disable **Audio → Mute original audio** to recover footage and speech.

2. **Chapters.** Try **Show Track**. Collapse the timeline: playback and time should remain. Expand it, add the shorter MP4 via **Add Clip**, then choose **Project → Create Plan from Timeline**. In **Plan → Chapters**, edit public titles, jump to a timestamp and **Copy chapters**. Paste into TextEdit: only times and titles should appear. Narrow the window and try **Both Panes**.

3. **Captions.** Start **Studio Recording** (**Record now** if prompted). Record five seconds with the mic on and say "Click Cancel." Mute the original, rewind and use **Audio → Add Narration** to say "Click Save." On supported Macs (macOS 26+), choose **Captions → Generate Captions → Finished video**. Expect "Save," not "Cancel." Otherwise use **Import finished subtitles** with an SRT or WebVTT file.

   Correct a line and **Apply**. Fresh Studio recordings need no v4 upgrade; trimmer drafts do. Toggle **Show in video**: the movie changes, but **Export subtitles** works either way. Mute narration and expect a review warning.

## Timed GIF

**Record GIF → Region** with a small area. Choose **5 s**, pause briefly and resume. It should stop once after five active seconds. With **File Size Limit** off, trim a frame and **Save a Copy**. Reopen the original to confirm it still has the full loop.
