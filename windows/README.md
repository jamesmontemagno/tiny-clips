# Tiny Clips for Windows

A native **WinUI 3 / Windows App SDK** port of Tiny Clips — a tray-based screen-capture app
(screenshots, video, GIF). See the full design in
[`/plans/windows-winui3-port-plan.md`](../plans/windows-winui3-port-plan.md).

> Status: **Phases 1–3 substantially complete** — tray app with the region/screen/window
> capture picker, screenshot, MP4 video + animated GIF recording, post-capture screenshot editor
> and video/GIF trimmers, an on-screen recording indicator, global hotkeys, pre-capture countdown
> with a region outline, save toasts, launch-at-login, a full native Settings window, first-run
> onboarding, and a Guide. Mouse-click visual overlays, the branding overlay, and microphone +
> system-audio capture are implemented. Packaging/Store work is deferred. See the plan for the
> full roadmap.

## Features

- **Capture picker** — choose **Region**, **Screen**, **Window only**, or **Window area** (R / S / W)
  before any capture. When the picker asks which display to capture, it shows a snapshot of each screen
  before you choose. These previews aren't saved. Window area records a fixed crop of the selected window's visible screen bounds,
  including overlays within them; it can be clipped to one display and does not follow the window.
  Video/GIF captures then show a pre-record setup panel before countdown. During the interactive
  recording countdown, press **Esc** or choose **Cancel** on the badge to return without starting a take.
- **Screenshot** (PNG/JPEG/WebP, scale, JPEG/WebP quality) — full screen, a specific window, or a drag-selected **region**.
  The region selector shows a frozen snapshot and dims only outside the selection. Use the arrow
  keys to move its virtual crosshair one capture pixel (Shift+Arrow moves ten); press **Space**
  to start, move to the opposite corner, then press **Space** again or click to finish. A click
  that does not move the pointer preserves keyboard arrow adjustments. Display-local X/Y edge
  coordinates and W × H are in capture pixels. With the magnifier on, each lens shows its
  own **PIXEL EDGE** coordinates and the size stays below the shortcut hints.
  **Show region capture instructions** in General is on by default; turn it off to hide hints,
  coordinates, dimensions, and snap labels without hiding the crosshair, selection border, or magnifier.
  In **Settings → Capture Behavior**, **Confirm region selection** makes keyboard
  selections, mouse drags, and snapped regions wait in a fixed review state for Enter; it is off
  by default, so finishing any of them captures immediately. Press **Esc** to cancel either flow. Press **M**
  before or during a region drag to show the pixel-grid magnifier; press it again to hide it.
  While dragging, arrows nudge the corner under the pointer (Shift: 10 px), hold **Space** to move
  the whole region, **Shift** to lock a ratio picked with **1**–**5** (1:1, 16:9, 9:16, 4:3, 3:2,
  remembered), and **C** to draw from the center. **Alt** also works when another app doesn't
  intercept it. Holding Space also shows a magnifier on the opposite corner.
  Hold **Ctrl** to slow the pointer; **Slow pointer speed** in Capture Behavior sets how much.
  Press **S** to snap to the pane, web content area, or window under the pointer; scroll or press
  **Up**/**Down** to pick a larger or smaller area, then click or press **Enter** to capture it.
  A chosen area stays selected while it remains available and the pointer stays inside it.
  Snapping turns off when the region selector closes.
- **Screenshot region** — assign this optional shortcut in **Settings → Keyboard Shortcuts**.
  With the countdown off, hover over a menu or tooltip and press the shortcut. All displays allowed
  by your monitor preference freeze before selection starts. **S** uses current window or pane
  boundaries, but the crop and magnifier always use the frozen image. With the countdown on,
  selection normally comes first, then the countdown and capture. These interactive options
  do not change Agent Control captures.
- **Floating screenshot preview** — drag the thumbnail into another app, or copy, annotate, pin, or close it.
  Show a saved screenshot in File Explorer or use **Save As** to export an unsaved copy without adding it
  to Library or Recent. Choose a thumbnail under **Focus screenshot preview** in the tray for keyboard access.
  Under **Settings → Screenshot**, set the timeout and choose **When no editor opens** (default),
  **Always**, or **Never**. Scrolling screenshots above the
  Windows editor's 16,384-pixel dimension limit can still be shared from the preview after a successful
  save or copy, but cannot be annotated there.
- **Freeze before selecting** — an off-by-default Screenshot setting that runs the countdown first,
  then freezes the displays before Region, Screen, or Window area selection. Toggle it in the
  countdown flyout or Screenshot settings. Window only, Scrolling, video, and GIF captures are unchanged.
- **Scrolling capture** — pick **Scroll** (P) in the Screenshot picker, select a region, then scroll
  the page; a floating panel shows the frame count with **Done** (Enter) to stitch everything into
  one tall image and **Cancel** (Esc) to discard. The lower viewport overlap is kept until the
  final frame so sticky footers and nearby floating controls (such as Teams' **New messages**)
  appear only once. Scroll gradually with overlapping content; large jumps without enough clear
  overlap are skipped rather than stitched through fixed UI. Memory use is bounded (the capture
  stops automatically when a limit is reached). Enter/Esc
  apply while the panel has focus; use its buttons after clicking into the page.
- **Video recording** → hardware-accelerated **H.264 MP4** (configurable frame rate, audio sources,
  microphone device, mouse-click visuals, and time limit before each recording).
  With the microphone enabled, a slim level bar beside the microphone button shows live input
  so you can speak and check the selected device before starting. This also applies to Studio
  and camera-only takes. Hover the bar for its status: **No input detected** means the device is
  quiet; permission and device failures turn the bar red with a separate message. Preview audio is never saved or played back,
  and monitoring stops before recording or when setup closes. This local feedback is UI-only;
  Agent Control continues to bypass interactive setup.
- **GIF recording** → animated GIF (frame rate, max-width downscale, infinite loop). The setup offers
  **5 s**, **10 s**, or **Manual · up to N s**; presets that don't fit the area at the current frame rate
  are unavailable with the reason shown. Takes end on their own at the preset or limit, excluding pauses,
  and each frame keeps its real timing.
- **GIF editor** — Set In and Out below the preview, using the trim handles or `Ctrl`/`Shift` +
  left/right arrow on the trim bar. **Crop** enlarges the preview and applies to the whole loop.
  Arrows move the crop, `Shift` + arrows resize, `Enter` applies, and `Esc` cancels. The **Frame**
  menu acts on the displayed **Edited** or **Fitted** image: **Annotate this frame** opens it in the
  screenshot editor and returns to the GIF when you close it, **Copy frame** (`Ctrl+C`) copies it
  without saving a file, and **Save frame as PNG** saves it. All use the applied crop at image
  resolution, ignoring zoom and pan.
  **Output speed** changes playback and the saved GIF. **Preview loop join** plays the end into
  the start once without moving In or Out. **Final frame hold** adds time after output speed,
  including for a single frame, and remeasures any active file size limit.
  **Save a copy** writes a new GIF even with every frame selected. Open **Original** (the file
  icon when space is tight) to **Keep original** and close without saving edits, or **Delete
  original…** after confirmation. For a video selection, **Save GIF** returns to the video with
  a new GIF; **Cancel** or `Esc` returns without saving.
  **File size limit** offers 1, 2, 5, or 10 MB or custom decimal KB/MB. **Sharp text** tries fewer
  frames first; **Smooth motion** tries smaller dimensions first. Once a GIF fits, **Preview only**
  switches between **Edited** and **Fitted**. **Zoom** fits the picture to the window or shows
  **1:1** pixels (drag to pan). Neither control changes what you save. The trim bar counts selected
  source frames. Check the fitted dimensions, frame count, duration and **File size** beside
  **Save fitted copy**. Hover over the size for the exact byte count. Save writes that file,
  strictly under the limit. If none fit, use **Adjust** to crop, shorten the selection, raise
  the limit, or turn it off. Fitting and frame copying are UI-only. [Timing and fitting](../docs/macos-gif-timing.md)
- **Recording indicator** — a floating always-on-top panel shows the elapsed time and a Stop button
  (with the stop hotkey) while recording. For Studio or an ordinary video that opens in the trimmer,
  **Mark moment** (or `M` while the panel has focus) notes the playable recording time without
  pausing or taking focus; the panel then stays out of the recording. In Studio, marks persist
  in the project and appear in the flag menu, never in exports; an ordinary video's marks reach
  Studio through the trimmer's **Continue in Studio**. GIF limits round down to whole
  seconds and count down with the elapsed clock; a fractional tail shows **&lt;1 s**.
- **Screenshot outputs** — independently save to disk, copy to the clipboard, or open the editor
  for normal and scrolling screenshots. At least one output must stay enabled. Saving is on by
  default; when it is off, use **Save → Save** or **Save As** to keep a file. Temporary
  files live in the app-private local-data `TinyClips\Temp\Screenshots` folder and are deleted
  when the editor closes and pending outputs finish. Startup also sweeps files older than one day.
  Temporary screenshots copy bitmap bytes, not file references, so pasting still works after cleanup.
  Save locations remain freely configurable. Save-on captures write directly to their destination;
  video and GIF saving are unchanged. Analytics count a screenshot only after an output succeeds,
  once even if recovery is needed.
- **Clipboard reliability** — copies automatically retry brief Windows clipboard-busy errors
  with short, non-blocking waits (50, 100, 200, and 400 ms). If the clipboard stays busy,
  Tiny Clips still reports the failure; use **Copy** again or save the screenshot.
  Delayed retries stop if a newer copy replaces the content.
- **Pin to screen** — keep screenshots from the editor, Recent captures, or Clips Library above
  other windows. Drag to move, Shift-drag to resize with the aspect ratio locked, or right-click
  (Space from the keyboard) for size, 1:1 pixels, opacity, click-through, and other actions.
  Press **Esc** to close a focused pin. Choose the pin icon beside the tray popup title to restore
  interaction with a click-through pin. Pins don't appear in Tiny Clips captures, aren't kept
  after quitting, and aren't exposed through Agent Control.
- **Editor & trimmers** — an optional post-capture **screenshot editor** (crop, copy, save / save-a-copy),
  a **video trimmer**, and a **GIF trimmer**, each openable automatically after capture. `Esc`
  closes each of them, asking first unless **Confirm before closing editors with Esc** is turned
  off in General settings; in the editor it clears a crop or annotation selection first.
  The screenshot editor's **More** menu includes Open Folder, Pin to screen, Replace image
  and Delete screenshot. Use the **Save** dropdown or `Ctrl+S` / `Ctrl+Shift+S` for Save / Save As.
  Use **Image → Choose Image…**, **From Clipboard**, or **Take Screenshot…** to add an
  [editable image](../README.md#add-an-image-to-a-screenshot). A region, window or screen
  capture goes directly into the draft. Drag a corner freely or hold **Shift** to restore
  the original proportions. Rotate the image, round its corners or adjust its drop shadow.
  **Image opacity** fades the image and shadow together. **Shadow opacity** changes only the shadow.
  Create, edit, rename or delete **[Styles](../README.md#screenshot-styles)** in
  **Settings → Styles → Screenshot**. New starts from built-in defaults, not your screenshot.
  Pick a tool to edit its defaults on a live sample; each of the nine shapes and four text
  variants has its own settings. You can also set the frame and canvas, arrow, line, pen,
  number, pointer, emoji, image opacity, corners and shadow, lens and redaction. **Save style** commits the name and all options;
  **Cancel** discards them. Styles never store screenshots, markup content or background images.
  Each editor starts at **Default**, which remembers changes to future annotations when no mark
  is selected. Canvas changes and edits to selected marks don't update Default. Named styles
  apply to the canvas and future marks; edits to them stay local to the window. Reapply a
  **Modified** style, choose **Custom** to keep the values without remembering changes, or use
  **Manage styles…** to return to Settings. **Restyle existing markup (N)** repaints eligible marks by variant in one Undo
  step without changing their layout. It skips pointers, emoji, lenses and every redaction.
  Blur and pixelation can leave text readable; use Solid for sensitive information.

  **Redact → Find sensitive text** suggests regions for emails, formatted phone numbers, IP
  addresses, likely payment card numbers, and common API keys or tokens using local OCR.
  Approve one at a time or choose **Approve all remaining** after dismissing unwanted
  matches. **Apply approved redactions** covers those regions in solid black in one undoable
  step. Review the entire image before sharing; matching can miss text.

  **Replace image** keeps the marks, crop and canvas style in the open edit. **Choose file…**
  reads a still PNG, JPEG or WebP (up to 128 MB and 32 megapixels, subject to the graphics
  device’s size limit). **Capture replacement…** hides this editor and offers Region, Screen,
  Window only or Window area, even if the usual picker is off. The frame goes straight to this
  edit without saving, copying, uploading, adding to Recent, or opening another editor.

  Preview **Scale to fit and center** or **Keep pixel sizes and positions** (from the top left).
  Check the crop; a clipped crop is flagged and an empty crop cannot be applied. Use **Bring
  into frame** on individual marks now or under **Outside frame…** after Apply. Marks too big
  to fit are centered, not shrunk. Cancel or `Esc` leaves the edit alone; one Undo reverses Apply.

  Sensitive information can move even when the image size stays the same. **Review privacy…**
  shows the entire output, including magnifiers. Adjust redactions and optionally run **Find
  sensitive text…** again. Confirm **I reviewed this image** before Copy, Save or Save As, even
  if no masks or matches are present. Changing the source, applied crop, masks or magnifiers
  (including Undo/Redo) requires a fresh review. The first Save after a source change asks
  for a new filename. Save updates that copy; Save As always needs another new filename.
  Neither input is overwritten or deleted. This is editor-only: exports are flattened, not
  editable projects, and reopening a saved image does not recover its marks.

  In **Crop** (`C`), drag a corner or side to trim the screenshot without scaling it, or draw a
  selection starting inside the image or in the margin. Drag inside a selection to move it.
  With the canvas focused, `Alt+Left` or `Alt+Up` trims the right or bottom edge. Use `Alt+Right`
  or `Alt+Down` to expand, arrows to move, and `Shift` for ten-pixel steps. Press `Enter` or
  choose **Apply crop** to commit. The initial handles alone do not change the image.
  Crops never discard pixels while the editor is open: choosing **Crop** again shows the whole
  original dimmed with the handles on the applied crop, so you can widen it again. **Select all**
  then **Apply crop** removes the crop, and `Esc` resets the selection without uncropping.
  Annotations stay editable; marks outside the crop are hidden and kept, and reappear when the
  crop is widened. Each applied crop is one undo step. **Copy** and **Save** use the last applied
  crop, and **Expand canvas to fit annotations** is paused while a crop is applied.
  In **Magnify** (`M`), click a detail to add a lens, or focus the canvas and press `Enter` to place it at the image center. Drag the lens to
  refocus or its rim handle to resize. **Zoom** ranges from 1× to 5× (default 2×); **Size** is
  5–100% of the image’s shorter side (default 30%). Turn off **Glass optics** to remove the
  refraction and color fringe but keep the soft shadow. With canvas focus, `Ctrl+Tab` cycles
  lenses and arrows nudge the selected lens (hold `Shift` for ten pixels). Unlike view zoom,
  the lens is part of the saved or copied image. **Expand canvas to fit annotations** controls
  whether it can extend past the screenshot. Lenses show redactions as drawn and sit below other markup.
  **Shape** (`S`) draws the last shape you used; its flyout offers **Rectangle** (`R`), **Ellipse**
  (`O`), **Star**, **Triangle**, **Diamond**, **Polygon**, **Heart**, **Checkmark**, and **X mark**.
  Hold `Shift` for even sides, while drawing or while dragging a selected shape's corner. The
  inspector rounds a rectangle's corners (0–100 px), sets a star's points (4–12) and pointiness, or
  a polygon's sides (5–12), and can switch a selected shape to another kind. Closed shapes can be
  filled; checkmarks and X marks are strokes only.
  `editor.annotate` accepts the same kinds as `type`, with `cornerRadius`, `starPoints`,
  `starInnerRatio`, and `polygonSides`; a `screenshotEditorDefaultTool` of `shape` opens the last kind.
  In **Text** (`T`), click the image or choose **Add text at center**. Type above the live preview:
  `Enter` starts a line; `Ctrl+Enter` applies. **Callout** offers **None** (ordinary text),
  **Rectangle**, **Oval**, and **Thought bubble**. The inspector and dialog have the same shape
  and style choices. **Solid** uses the current annotation color; **Outline** uses it around a
  white fill. **Dark** and **Light** are neutral alternatives. Plain text also offers **Plain**,
  without a box. Expand **Fill and outline** to adjust the fill, opacity, outline, padding,
  corner radius (up to 100 px on rectangular boxes), or pointer size (0–120 px on callouts).
  New bubbles wrap at about 60% of the image width, then fit their widest line and center the text.
  Their padding, corners and initial pointer are sized for the font. Picking a style or adjusting
  its details keeps the box metrics fixed when you change the font size. Drag a corner
  to set a fixed width and wrap sooner. Select text or a bubble with **Text** or **Select**
  to edit it in place. **None** removes the bubble and tip, not the text. Changing the shape
  keeps the tip aimed at the same spot; if the body cannot fit, the original stays intact.
  Changes made together in the dialog are one undo step. Editing a selection doesn’t change
  the next label’s defaults; right-click the canvas to return to those defaults.
  Drag a bubble’s body to move it, a corner to change its width, the rotation grip to turn it,
  or the tip to aim its tail or thought dots.
  With canvas focus, `Ctrl+Tab` selects the next text or callout, and `Enter` edits it. Arrow keys
  move a selected callout, `Shift+Left/Right` changes its width, and `Alt` plus arrows moves its tip.
  Use `Ctrl+Z` to undo or `Ctrl+Y` / `Ctrl+Shift+Z` to redo edits and deletions.
  For `editor.annotate`, use `type: "text"` for ordinary text or `type: "callout"` with an optional
  `calloutShape` of `rectangle` (default), `oval`, or `thought`. Bounds and tip use source-image
  pixels. Agent callouts keep the supplied width and minimum height, with a fixed red (`#E5342E`)
  as their style key unless colors are supplied. A legacy `screenshotEditorDefaultTool` of
  `callout` opens **Text** with **Rectangle**.
- **Video trimmer** — Press `I` / `O` to set In and Out at the playhead (Out is not included),
  `Space` to play or pause, `Left` / `Right` to step frames, and `Up` / `Down` (or **Previous
  moment** / **Next moment**) to jump between moments marked while recording; a jump moves only
  the playhead. Play resumes inside the
  selection or starts at In. A compact waveform shows the recorded sound. **Remove audio**
  mutes the preview and leaves sound out of the copy. **No audio** appears instead only if
  the recording has no audio track. **Preview speed** changes playback only; the MP4 is always 1x.
  The footer shows what you'll get: **Done** for an unchanged recording, or **Save a copy** for
  a new MP4 that leaves the original intact. If a save fails, the trimmer keeps your selection
  and offers **Retry**. **X** keeps the original without applying edits. For a new recording,
  your usual clipboard, Explorer and notification settings still apply. **Delete original…** is
  separate on the toolbar and asks for confirmation. Above the picture, **Frame → Annotate this
  frame** opens the frame at the playhead in the screenshot editor at source resolution, even
  outside the selection. Copy or save there to keep the image. The same menu also offers
  **Copy frame** without saving a file and **Save frame as PNG**.
  **Selection → Make GIF from selection** opens the silent interval from In up to (but not
  including) Out at 1x in the GIF editor. Select up to 30 seconds (900 frames). Tiny Clips uses
  your GIF frame rate (up to 30 fps) and maximum width, without upscaling. Both actions are
  UI-only. Choose **Cancel** or press `Esc` during preparation. Closing either editor returns
  to the paused video with its marks, preview speed and audio choice unchanged.
  **Continue in Studio** saves the edits as an editable draft, not another MP4. It opens a single
  video layer at 1x, paused at the playhead or the nearest frame in the selection. You can extend
  the trim and unmute the original in **Audio**. Moments marked while recording come along to
  Studio's flag menu; one outside the trim shows again when you extend it. Keep the source file in place. If the video
  already has a draft or is a Studio export, choose **New draft
  from this video** to copy the full video into a separate project, or **Open existing project
  unchanged** to leave the trimmer open and return to that project's own edits and layers.
- **Tiny Clips Studio** — records the screen and the camera as
  separate layers and opens a compositing editor when the recording ends: background and padding,
  a rounded screen card, camera shape and four layouts, a draggable camera bubble, scenes that
  change the layout partway through, zooms (added by hand or suggested from your clicks), crops
  for the screen and the camera, cuts, speed changes, trim, and MP4 export.
  **Studio styles** in **Settings → Styles → Studio** save a video's look (background, frame,
  screen card, camera, click rings, captions and new-annotation colors); apply one from the
  **Styles** menu in the editor's top toolbar in one undo, or start one from a screenshot style in Settings.
  **Pointer** controls cursor sizing, bounce on click and click highlights. **Export → Demo Kit**
  saves a selection of outputs, **Export → Export audio…** saves only the sound (narration
  and every edit) as M4A, MP3 or WAV, and **Export → Make GIF…** opens a highlight of the finished video in
  the GIF editor. **Highlights** are named ranges on a lane above the trim bar. **Frame** beside the frame steps annotates, copies or saves the finished frame.
  Use **Open folders → Open Studio Folder** for saved projects.
  Video and Studio recording settings include microphone selection, and Studio adds an opt-in
  **Show keyboard shortcuts** switch for this take.
  The project stays editable afterward. See [Tiny Clips Studio](#tiny-clips-studio).
- **Region outline** — a red outline frames the selected region during the countdown.
- **Onboarding & Guide** — a first-run welcome wizard with six quick preferences: launch at
  login, save screenshots to disk, copy screenshots to clipboard, open the screenshot editor,
  video/GIF countdown, and save notifications. Customize Screenshot, Record Video, Studio recording, and Record GIF shortcuts with the
  same validated recorder used in Settings. Explicit changes apply immediately and remain if
  you skip setup; opening setup never resets saved choices. The countdown choice updates both
  video and GIF without changing their saved durations, and shows Custom if they differ.
  Windows notification availability is separate from the save-notification preference.
  The final page illustrates where to find Tiny Clips in the taskbar's system tray.
  The offline, read-only Guide has seven fixed native tabs: **Capture**, **Editor**, **Recording**,
  **Studio**, **Library**, **Agents**, and **Help**, with Capture selected first. Every page
  includes an original theme-aware overview drawing, a readable accessible description, and
  practical numbered steps matching Windows capabilities. Pages scroll independently while the
  title and tabs stay visible; native tab overflow keeps every topic reachable at minimum width.
  **Help** shows the live saved global shortcuts (refreshed on activation), settings, permissions,
  and install-channel update guidance. **Agents** retains selectable plugin/pair/status setup and
  the full documentation link. The handbook does not start captures or change preferences.
  `GuideWindow.SelectTopic(string topic)` selects a topic on an existing or newly created window;
  `SelectedTopic` reports its lower-case ID: `capture`, `editor`, `recording`, `studio`, `library`,
  `agents`, or `help`. Call on the UI thread; unknown IDs throw without changing selection.
- **Clips Library** — browse every saved capture from the tray. Collapsible sidebar with
  **Smart Collections** (All, Recent, This Week, This Month, Large Files, Favorites, Screenshots,
  Videos, GIFs), your **Collections**, and **Tags**; search across names, tags and notes; a
  **Sort & Filter** flyout (type, date, five sort orders); grid or list view; a details pane with
  inline video/GIF preview and an editor for **name, tags, notes, collection**; favorites; multi-select
  with batch favorite/tag/copy/share/delete; Windows **Share** and drag-out to other apps; rename,
  archive, read-only links from earlier uploads; live updates via a folder watcher; thumbnails cached on disk.
  Keyboard: `Ctrl+F` search, `Ctrl+A` select all, `Enter` open, `F2` rename, `Delete`, `Ctrl+C`,
  `Ctrl+Shift+G`/`L` grid/list, `Ctrl+Shift+D` details, `Ctrl+Shift+E` select mode, `Ctrl+R` refresh.
  Preferences live in **Settings → Clips Library** (defaults, density, quick actions, confirm delete,
  auto-refresh, archive-old-clips). Deleting moves clips to the Recycle Bin; the confirmation's
  **Don't ask again** box turns off Confirm delete, and Studio projects always ask. Metadata is stored in `clip-metadata.json` in the app's local
  data folder; the files themselves are never modified.
- **Precision tools** — select the icon left of Recognize Text, then **Pick color**. Click a highlighted pixel, or
  use the arrow keys and Enter, to copy HEX. Select a nearby shade, copy HEX, RGB or HSL individually,
  or choose **Copy all**. After aiming with the arrows, clicking without
  moving the pointer copies the same highlighted pixel. Drag an area to measure its width, height,
  area and diagonal in capture pixels and DIPs; use **S** to snap to an existing target.
  Scan a selected region to read QR codes and barcodes locally with ZXing.Net; exact barcode format
  support can differ from macOS, which uses Apple Vision. Review the decoded text
  before copying it or confirming a web link. These tools do not save clips or expose results
  through Agent Control.
- **Global hotkeys** — only Screenshot (`Ctrl+Shift+5`) is assigned by default. Record video, Studio recording,
  Record GIF, Stop recording, Recognize Text (OCR), Pick screen color (HEX), and direct Screenshot region, screen, and
  window shortcuts start unassigned. All can be edited, cleared, or reset in
  **Settings → Keyboard Shortcuts**, grouped into Screenshots, Recording, and Precision tools and text recognition.
  Existing saved choices are preserved. An assigned Stop recording shortcut is registered only
  during recording and released afterward; it never reserves a key while idle. The floating
  Stop button and tray remain available without a shortcut. Record video always makes an ordinary
  recording; Studio recording has a separate optional shortcut that starts an editable recording.
  Onboarding offers Screenshot, Record video, Studio recording, and Record GIF.
  Separate expandable references list the fixed, window-only screenshot editor,
  Studio, Clips Library, and navigation shortcuts; they are not global bindings or remappable.
  The region selector's **M** magnifier, **S** snapping, arrow/Space/Enter keyboard selection,
  and optional mouse-drag confirmation work only in its UI. Agent Control continues to accept
  explicit capture-pixel rectangles through existing commands; it has no setting for mouse-drag
  confirmation or keyboard-selection state.
- **Launch at login** — optionally start TinyClips when you sign in to Windows, from the welcome
  wizard or Settings.
- **Pre-capture countdown** and **save toast notifications** (both opt-in via Settings).
  On **Saved to Tiny Clips**, **Copy** puts the full screenshot or the entire MP4 or GIF file on
  the clipboard, even with automatic copying and the editor or trimmer off. **Save as…** saves
  a separate copy, and **Share…** opens Windows Share. These buttons are UI-only and apply
  to the 32 most recent saved-clip notifications for up to a day in the current app session.
  Actions expire when Tiny Clips restarts.
- **Include Tiny Clips in captures** (Settings → Capture Behavior) lets app windows
  and capture controls appear in screenshots and recordings for demos, and makes eligible
  app windows available in window selection. Off by default. The saved setting applies at startup,
  and changes apply immediately unless a recording is active. During a recording, captures share
  its setting; pending changes apply on the next capture after that recording ends.
  The teleprompter and live webcam preview always stay excluded, while the separately recorded
  camera is unchanged. This is independent of the branding watermark. Windows window-level
  exclusion also affects capture by other apps.
- **System-tray** Fluent menu (rounded/acrylic), light/dark/system theming, full **Settings** window
  with a search box (Ctrl+F) that finds any setting by keyword and jumps to it.
  Store builds include **Rate Tiny Clips**, which opens the review and feedback window on demand.
  A completed Store review suppresses the later automatic prompt; dismissing the window or sending
  feedback does not. This interactive action is not exposed to Agent Control.
- **Local capture analytics** in Settings: full-width daily, weekday, and hourly charts that resize
  with the window. Choose 7 or 30 days and toggle capture types in the daily chart. Select a bar
  to keep its details visible, hover for a tooltip, or focus a chart and use Left/Right, Home/End
  to explore. Type filters affect the daily chart only, not totals or details; hourly insights
  are all-time. Daily history is retained for 30 days; lifetime and hourly totals stay until reset.

## Requirements

- Windows 11 **21H2 (build 22000)** or later
- [.NET 11 SDK](https://dotnet.microsoft.com/), selected by the repository's `global.json` (11.0.101, stable patch roll-forward)
- Optional: Windows SDK `10.0.26100`, for native and packaging tools. `dotnet build`, `dotnet run`
  and the tests get what they need from NuGet packages.
- **Developer Mode** enabled (Settings → System → For developers) for MSIX sideload/registration
- Run `scripts/setup-dev.sh` from Git Bash to check these prerequisites; it changes nothing.
- Optional: [Windows App Development CLI (`winapp`)](https://learn.microsoft.com/windows/apps/dev-tools/winapp-cli/)
  for identity, manifest, signing, and MSIX packaging:
  ```powershell
  winget install Microsoft.winappcli --source winget
  ```

## Runtime and upgrade boundaries

Windows projects target `net11.0-windows10.0.26100.0` and stable C# 15. The minimum OS remains
Windows 11 build 22000. .NET 11 requires x86-64-v2 on x64 and LSE on Windows ARM64; its higher
ReadyToRun instruction-set targets are not an additional minimum (the runtime can JIT fallback).
Direct MSIX releases bundle .NET and Windows App SDK, with NativeAOT and trimming still disabled.
Store packages remain framework-dependent; clean-machine dependency provisioning must be verified
through Internal Testing before production.

Windows App SDK WinUI/Runtime are pinned to **2.7.0**. This stable version was approved for the
migration because the configured feed lacks 2.7.2 and direct NuGet.org restore failed TLS
negotiation. Revisit the servicing gap before release; do not weaken TLS or silently substitute
package versions. The excluded 1.6 metapackage only satisfies toolkit/tray dependency declarations;
its compile, runtime and build assets are excluded.

Optional XAML changes can be tested independently with
[StudioWindowCheck](tools/StudioWindowCheck/README.md). Shipping defaults stay unchanged until a
candidate passes correctness checks and at least five alternating paired measurements show a
repeatable improvement of 10% or more without a repeatable regression above 5%. Runtime Async,
SIMD and audio-buffer changes use the same gate; no performance gain is implied by a successful
build. The migration does not add Agent commands, change wire/project formats, enable preview
features, or add AI downloads or telemetry.

The shared SDK pin also applies to the Agent, but its target remains `net10.0`. Install .NET 10
alongside the pinned SDK to run Agent tests. See [CONTRIBUTING.md](../CONTRIBUTING.md).

### Measured modernization decisions

Release x64 measurements on a shared Windows build 26300 machine (Ryzen AI 7 PRO 350,
Radeon 860M, .NET 11.0.1). Each arm ran in five fresh processes, alternating order; XAML
arms shared one default run per block. Times below are medians with observed min-max ranges.

| Experiment | Default | Candidate | Decision |
|---|---:|---:|---|
| Two-track PCM mixer, allocated bytes | 230,737,752 | 216 | Keep bounded owned buffers |
| Same mixer, elapsed milliseconds | 398 (291-425) | 350 (307-395) | No observed repeatable slowdown |
| Core Runtime Async, 20,000 pipe roundtrips, milliseconds | 767 (713-1,006) | 969 (712-1,215) | Keep default compilation |
| XAML `DeferContextFlyoutInit`, first-ready milliseconds | 1,724 (1,519-2,178) | 2,054 (1,506-2,625) | Leave off |
| XAML `IconNoGridOptimization`, first-ready milliseconds | same control | 1,806 (1,553-13,551) | Leave off |
| XAML `OptimizeApplyStyles`, first-ready milliseconds | same control | 1,885 (1,379-5,115) | Leave off |
| XAML `DefaultStyleOptimizations`, first-ready milliseconds | same control | 1,840 (1,479-3,335) | Leave off |

The mixer workload is ten minutes of synthetic 48 kHz stereo in 4,096-frame blocks.
All ten runs checked every mixed sample and all 28,800,000 output frames. Allocation counts
exclude construction: each track owns a 4,096-frame buffer; oversized decoder blocks retain
an exact temporary copy. Tests cover borrowed-buffer reuse, short/oversized blocks and seek.
This is an allocation improvement, not a measured end-to-end export-speed or recording claim.
The existing HDR converter and timeline-audio reader remain unchanged.

All 25 XAML runs passed 32 opening/lifetime checks each; the metric includes project/media
opening, not only XAML construction. Runtime Async also passed the full Core suite, but neither
it nor the optional XAML flags met the performance gate. Shared-machine noise and overlapping
ranges prevent causal latency claims. These experiments compare candidates on .NET 11, not
the total .NET 10-to-11 upgrade; native ARM64 and real-device recording measurements remain
release gates. No WER manifest extension or diagnostic upload was added.

### Migration validation limits

The broader native checks are not uniformly green. Eight Studio theme/layout checks also fail
on the preserved .NET 10/WinUI 1.8 baseline on this display; they were not changed in this migration.
The final preview opening/seek/disposal/device-loss smoke passed 62 of 63 checks: device recovery
after the camera ends produced 10 scenes where the check requires more than 10 within its
900 ms observation period. The same full baseline run passed 63/63. Five subsequent alternating
device-only runs on each framework passed all 15 checks every time, but that does **not** close
the full-sequence timing failure. Resolve or reproduce it under controlled conditions before
release; no assertion was relaxed. Clean-machine/native ARM64, real capture devices, Store
Internal Testing provisioning, and macOS/Linux CI remain required external validation.

## Project layout

```
windows/
  TinyClips.Windows.slnx        Solution
  Directory.Build.props         Shared TFM / min-version / platforms (x64, ARM64)
  src/
    TinyClips.App/              WinUI 3 packaged app (tray, DI bootstrap, windows)
    TinyClips.Core/             UI-free domain (services, models) — capture pipeline lands here
  tests/
    TinyClips.Core.Tests/       xUnit tests
    ui/                         winapp ui automation scripts (run against a live app by PID)
  tools/
    RecordingBenchmark/         Headless CPU-vs-GPU recording benchmark (manual; see docs)
    StudioRenderCheck/          Headless check of the Studio renderer, exporter and camera recorder
    StudioPreviewCheck/         Check of the Studio live preview engine and its panel
    StudioWindowCheck/          Check of the Studio editor window, opened in a process of its own
    HdrCaptureCheck/            Check of screenshots on an HDR display (#718), with a demo
    Collect-Diagnostics.ps1     Zips logs, system details and UI-stall timings from any machine
  packaging/
    msix/  winget/              Packaging artifacts (later phases)
  spikes/                       Throwaway de-risking prototypes (not in the solution/CI)
```

## Build & run

WinUI 3 requires an explicit platform (`x64` or `ARM64`; `AnyCPU` is not supported).

In the GitHub Copilot app, accept `.github/github-app.yml` and select **Run Windows (x64)**
or **Run Windows (ARM64)** for your machine. These manual buttons build and launch the
current session's app with package identity; Developer Mode and the prerequisites above
still apply. See [Copilot run buttons](../CONTRIBUTING.md#run-buttons-in-the-github-copilot-app)
for the macOS option.

```powershell
# Restore
dotnet restore windows/TinyClips.Windows.slnx

# Build the app
dotnet build windows/src/TinyClips.App/TinyClips.App.csproj -c Debug -p:Platform=x64

# Run with package identity (uses the winapp CLI under the hood). This builds the complete
# package layout in ...\win-x64\AppX\ and registers it. Don't register the bare win-x64
# build output by hand: it is missing Assets\* and the app crashes at startup.
dotnet run --project windows/src/TinyClips.App/TinyClips.App.csproj -c Debug -p:Platform=x64

# Test
dotnet test windows/tests/TinyClips.Core.Tests/TinyClips.Core.Tests.csproj -c Debug
dotnet test windows/tests/TinyClips.App.Tests/TinyClips.App.Tests.csproj -c Debug -p:Platform=x64
```

The App tests compile the shipping Settings view model with fake services and a controllable
transcript-save scheduler, without launching XAML or querying devices, credentials, or real
transcripts. They cover lazy lookup counts, initial TwoWay-binding write-backs, overlapping
realization, edits/imports/reset, reopening, and late results after closure.

They compile the Tiny Clips Studio editor's view model as well, over real projects in a temp
folder, and bind stand-ins for the window's controls to it. Which values a control is bound to
both ways is read from the markup of the Studio window and its controls when the tests run.
A new two-way binding that is written as today's are is tested without being added, and one
written another way fails a test that says so. A control that is bound both ways hands back
what it has just been told to show. The tests hold that none of that is an edit (opening a
project, selecting, playing, Undo), and that what a control is asked for by the user is one
edit and one undo step. They say nothing of focus, the rail, or anything else that is in the
window itself.

Settings restores persisted scalar preferences at construction and repairs only the newly
realized section after its first layout pass (or the rapid-navigation dispatcher fallback).
Realization suppression is reference-counted per section; already-loaded sections can still
persist edits while another section is realizing. Teleprompter text is loaded only on its
section's first realization and cached for that window. Import/reset update that cache without
rereading external state; a pending transcript edit takes precedence over older persisted text and is flushed on close. Reopening
Settings creates fresh caches. Analytics and media-device initialization remain lazy.
Settings uses the strict large-text editing read: an inaccessible transcript produces an inline
error and disables its text editor rather than caching a misleading empty value. Existing
non-editing readers retain their fallback behavior.

### Pending native Settings responsiveness validation

The automated Settings tests establish lookup counts and persistence correctness, not
navigation responsiveness. The native ARM64 and native x64 comparison required by #405 remains
unperformed; neither the tests nor a cross-compiled build satisfies that acceptance criterion.
No navigation timing improvement is claimed.

Before marking hardware validation complete, compare the baseline and this change on a native
ARM64 device and a native x64 device, using the same build configuration and synthetic settings
on each device. Do not use x64 emulation as the ARM64 result or profile concurrently on a shared
host. Keep credentials, transcripts, settings, traces, and local measurements private.

For each build/device pair, repeat a fixed navigation sequence through General, Screenshot,
GIF, and Teleprompter. Record first realization and cached revisits separately,
including selection-to-first-layout latency and UI-thread stalls, using identical synthetic
transcript sizes. Also exercise rapid navigation, pending transcript
edits, and closing during delayed initialization. Confirm unrelated sections perform zero
transcript lookups and the Teleprompter section performs one initial lookup without
repeated reads on revisits. Preserve keyboard access and light/dark/system theme behavior.
Record the before/after comparison privately with the build revisions, native architectures,
fixture sizes, repetition count, and measurement method; do not infer responsiveness from
service-call counts alone.

To build the **Microsoft Store** flavor (same feature set, Store distribution behavior), set:

```powershell
dotnet build windows/src/TinyClips.App/TinyClips.App.csproj -c Debug -p:Platform=x64 -p:TinyClipsStoreBuild=true
```

The app launches **tray-only** (no window). Left- or right-click the tray icon for the Fluent
menu: **Screenshot**, **Capture Region**, **Record Video**, **Record GIF**, **Settings**,
**Guide**, **Exit**, and, while Tiny Clips Studio is switched on, **Studio** as a fourth capture
button, between Video and GIF. Capture items first show the **Region / Screen / Window** picker.
Video/GIF captures then show a setup panel before countdown and recording. Recording items toggle
to **Stop Recording** while active, and a floating recording indicator shows the elapsed time.
An optional Stop recording shortcut works globally only while a recording is active.

For coordinate/DPI behaviour across mixed-DPI monitors, see
[`docs/dpi-and-coordinates.md`](docs/dpi-and-coordinates.md).

For opt-in window-construction phase diagnostics and the private cold/warm validation
protocol, see [`docs/first-open-responsiveness.md`](docs/first-open-responsiveness.md).

For how the screen, webcam, microphone, and system audio are kept in sync (shared timeline,
WASAPI capture, drift/discontinuity correction, audio back-pressure, the *Audio offset* setting, and
the end-of-recording sync report), see [`docs/audio-video-sync.md`](docs/audio-video-sync.md).

For the experimental **GPU recording pipeline** (zero-copy WGC → Direct2D overlays → hardware
encoder), the per-recording performance report, and the `RecordingBenchmark` harness with measured
CPU-vs-GPU numbers, see [`docs/gpu-recording-pipeline.md`](docs/gpu-recording-pipeline.md).

For schema-2 timing/cadence/submission definitions, requested versus actual backends, unverified
encoder selection, and the local collector's target-process architecture evidence and required
helper source, see the [diagnostic contract](docs/gpu-recording-pipeline.md#41-diagnostic-contract-schema-2).
Historical benchmark values are not verified encoder/output-frame measurements.

## Tiny Clips Studio

Studio is available to everyone; it has no preview switch. Choose **Studio** in the tray menu
to record a project that opens in the editor. **Record video** and its hotkey remain ordinary
recordings. Settings › Studio contains project storage, retention, saved-project, and draft
controls. On upgrade, a legacy opt-out disables automatic cleanup by setting both cleanup limits
to zero, preserving existing projects and recordings; users can choose new limits there.

Existing users see What's New once per content revision. New installs get the onboarding
tour instead. Bump `WhatsNewViewModel.ContentRevision`, not the package version, when
replacing the release highlights in `Views/WhatsNewWindow.xaml`.

- **The tray menu** has a fourth capture button, **Studio**: Screenshot, Video, Studio, GIF.
  It is the Studio recording command: it starts a video recording that is saved as a project
  (a clean screen track, a camera track, and click and cursor data) and opens in the editor
  when it ends. While a recording runs it is greyed, and the Video button, which says Stop
  then, stops a Studio recording as it stops any video. The recording setup panel says
  **Studio** for such a recording, and nothing for any other. **Record video**, from the tray
  menu or with its hotkey, is always an ordinary recording. Studio recording has its own
  optional global shortcut, configurable in Settings or onboarding and unassigned by default;
  it only starts a recording and does nothing while one is active.
  A capture picker that comes back after a Studio recording is for another one, until a
  recording is asked for again. A Studio recording that cannot be saved as a project is kept
  as an ordinary video, which then opens the trimmer or is saved, as the trimmer switch says.
- In **Captions → Generate**, **Selected recording** (default) hears the original before edits.
  **Finished video** hears the whole cut as exported, including silence, fades between clips and
  overlapping narration. [Whisper.net](https://github.com/sandrohanea/whisper.net) runs locally.
  Choose a model and approve its download if needed. Multilingual models detect the language;
  English models only understand English. Manage downloads in **Settings > Studio > Speech models for captions**.
  **Subtitles → Import for finished video** reads SRT or WebVTT on the edited clock with no model.
- **Review finished captions** lets you compare, replay and edit a draft before **Apply**.
  **Keep current** discards it. New Studio recordings start in [project format v4](../docs/studio-project-format.md#19-finished-captions-v4)
  without a finished track, so the first **Apply** needs no upgrade. Apps that support only v3
  or earlier cannot open these recordings. On older projects, Studio asks before upgrading and
  copying any referenced original. Undo restores the previous version and track. The finished track has its
  own **Caption style** and **Show in video** setting (initially off). The active track and
  checkbox appear above the transcript. Turning it on shows captions in preview and permanently
  in the movie. The finished track hides clip captions even between cues. The **Subtitles**
  menu can export a separate SRT or WebVTT file either way. If the audio changes, check the captions
  and **Mark reviewed**, regenerate, or **Export without captions** for this movie only.
- **The editor** has a live preview, an inspector, a scene lane, a zoom lane, a cut lane, and a
  speed lane above a trim bar, a Project menu, undo and redo, and Export. A recording without a
  camera has no scenes.
  **Canvas size** sets the project's base frame (1920 × 1080 by default). Choose a preset, enter a custom width and height, or match the source. For an older camera-first project, choose **Full HD** and export again to keep a later HD screen take at HD output. The original recordings and previous exports are not changed.
  The inspector shows one panel at a time, chosen on the rail down its outer edge: **Scene**,
  **Background**, **Screen**, **Camera**, **Zoom**, **Annotate**, **Cut**, **Speed**,
  **Captions**, **Audio**, and **Project** (no Scene and no Camera without a camera). In a
  narrow planned window, choose **Plan** or a panel on the rail to switch between them.
  **Both panes** keeps both open. Widening the window restores the panes you left open.
  The rail is one stop for `Tab`; `Up`/`Down`/`Home`/`End` choose a panel. `Enter` reopens
  the selected panel when folded. `Space` plays and pauses from that item or a slider. Selecting or adding a zoom, a cut, or a speed change,
  splitting or going to a scene, and dragging the camera in the preview show that panel by
  themselves; undo, redo, the layout keys, playing, and scrubbing leave the panel alone. The
  crop sliders of the screen and of the camera are in a **Crop** group that is closed while
  nothing is cropped and stays open once one of its sliders has been moved.
  Keys: `Space` play or pause, `Left`/`Right` step a frame, `Shift+Left`/`Shift+Right` step a
  second, `Home`/`End` go to the start and the end of the trimmed video, `I`/`O` start and end the
  video at the playhead, `S` split the scene at the playhead, `Z` add a zoom at the playhead, `X`
  start a cut at the playhead, `R` play the two seconds from the playhead twice as fast, `A` arrow,
  `C` callout, `T` text, `H` rectangle, `E` ellipse, `B` redaction, `M` emoji at the playhead
  (**Shapes** in **Annotate** adds a star, triangle, diamond, polygon, heart, checkmark, or X mark),
  `Delete` or `Backspace` remove the selected zoom, cut, speed change, or annotation, `Ctrl+D`
  duplicate the selected annotation, `Ctrl+C` copy one selected annotation, `Ctrl+V` paste an
  annotation at the displayed playhead (also available as **Copy** / **Paste** in **Annotate**,
  even with an empty annotation list), `1`–`4` layout of the scene the playhead is in,
  `Ctrl+Z`/`Ctrl+Y` (or `Ctrl+Shift+Z`) undo and redo, `Ctrl+E` export, `Ctrl+O` open a saved project, `Ctrl+S` save
  this project, `Ctrl+Shift+S` save the project as a new name/location (if assigned to Stop recording,
  that global shortcut takes priority only while recording), `Esc` stop an export or a save, let
  go of the selected annotation (as clicking the preview away from it does), and otherwise close
  the editor as its close button does: a recording that was never exported asks what to do with
  it, and a project that was exported asks first unless **Confirm before closing editors with
  Esc** is turned off in General settings. While a lane has the keyboard focus, `Left`/`Right`
  go to the previous and the next scene, zoom, cut, or speed change on it, and `Home`/`End` to
  the first and the last; on the scene lane, `Delete` removes the scene the playhead is in.
  While something is being dragged, the keys that change the project do nothing; `Space` and
  the arrow keys still work.
  **Annotate → Magnify** adds a live circular lens for up to 3 seconds of the current clip.
  Drag to move it, resize from the rim, and trim it on the timeline. Set **Zoom** (1–5×),
  **Size** (5–100% of the shorter frame side), or turn off **Glass optics** for a plain lens.
  **Advanced → Attach to** pins it to a point on the recording (**Screen**) or to a spot in the
  output (**Frame**). The lens includes the visible camera and click rings, shows redactions as drawn,
  and stays below other annotations. In Studio, `M` still adds an emoji.
  Drag a shape's corner on the preview to resize it; hold `Shift` while dragging for a perfect
  shape (equal sides, as in the screenshot editor). The opposite corner stays put; redactions resize freely.
  Text-entry controls retain native text copy/paste. Annotation clipboard actions are UI-only,
  not Agent API commands, and are unavailable during playback, dragging, export, or project save.
  Paste preserves position, size, attachment, style, and edited playback duration, clamping to
  the selected clip's edited end without moving the start earlier. Each paste appends a fresh,
  selected annotation in one undo step. Duplicate keeps its original timing and small nudge.
  The Camera panel has a **Camera background** choice: keep, blur, or remove what is behind you. The
  people are found on this PC with the MediaPipe Selfie Segmentation model, which ships with the
  app under the Apache License 2.0 (**Settings › About › Third-party notices**).
  **Audio → Original audio** mutes, lowers or silences part of the selected video clip without
  changing the picture. **Audio → Add narration** holds the playhead for a 3-second countdown
  (Esc to cancel), then plays the edited video silently while you record from that position.
  **Retry** discards the unsaved narration and repeats the countdown from that same position
  with the same microphone. Camera-only takes offer **Restart** to discard the current take,
  repeat the configured countdown, and reset elapsed time and the teleprompter with the same devices.
  These take controls are UI-only; existing saved takes are untouched.
  Importing a spoken WAV, M4A, AAC or MP3 places it at the playhead without a countdown. Narrations can
  overlap, move and trim independently and have their own volume and mute. The picture sets
  the end of playback. A silence or narration requires at least v3; older builds cannot
  open it. Portable copies still contain original media. Mutes do not redact clip captions.
  The timeline shows up to three narration and clip-edit lanes. Hover over an icon on the left
  for the lane name. Scroll to reach the other lanes; the clip strip, playhead and trim stay put.
  Drag an annotation or silence to see its timing, then release to apply it. Silence edits snap
  to tenths of a second.
  Use **Timeline zoom** beside the clip strip or **Ctrl+minus/plus** to zoom the timeline
  down to two seconds of detail. Pinch or Ctrl-scroll over a lane to zoom at the pointer.
  When zoomed in, roll the wheel over the bottom trim bar to pan without seeking. Over the lanes,
  scroll vertically to switch rows or Shift-scroll to pan. Horizontal scrolling and the arrows by
  **Timeline zoom** also pan. Drag the playhead to scrub; hold at either edge to keep moving through the video.
  Playback follows the playhead until you pan away; play or seek to resume following.
  The **Fit timeline** icon (Ctrl+0) restores the full view. Narration follows edited project time; the other
  lanes and trim follow the selected source. Clip tiles and the project scrubber stay at overview
  scale. Unlike **Zoom**, this changes only the editor view, never the project or export.
  **Keep this project**, in the Project panel, pins a project against the storage
  cleanup; it is written at once and is not undone by `Ctrl+Z`.
  A project the editor cannot show says why, and where its screen recording is still there,
  **Save the screen recording** saves that as an ordinary video; **Delete project…** under it
  deletes what is left.
  **Project**, in the header, has **Open recent** (the other projects, the one opened last
  first),   **Open project…**, **Save project**, **Save project as…**, and **Delete project…**; the save/delete commands are in the
  Project panel as well. The first **Save project** saves a copy of the project as a folder with a name
  and in a place you choose: the recordings, and a `.tinyclips` file that opens them in Studio
  again. A saved project that is in the way is replaced only after a question, and only when
  its folder holds nothing else; the save can be cancelled, and the editor takes no edits
  while it runs.   **Save project** (Ctrl+S) then updates that same folder without asking again, including after an app restart.
  **Save project as…** (Ctrl+Shift+S) chooses a new name/location and makes it the current destination.
  Both commands also work for ordinary videos opened from the trimmer or Clips Library:
  the video is copied into the portable project, and the original is never moved or changed.
  Later linked saves leave verified unchanged recordings in place; **Save project as…** still creates a full independent copy.
  **Open project…**, or a `.tinyclips` file opened from File Explorer, copies
  the project into Studio as a new draft and opens that; opening and internal autosave only read the original folder, while explicit Save updates it. **Delete
  project…** asks first, and leaves exported videos and saved folders alone.
  **Export** (Ctrl+E), including Export when closing, first opens a flyout for the resolution
  (Source, 4K, 1440p, 1080p, 720p or 480p, starting at 1080p) and quality (Best, High, Standard or
  Small file, starting at High), and shows the size and estimated file size they come to. Source is
  the canvas at its own size, even past 4K; a size the PC's encoders cannot make fails with a
  message to choose 4K or smaller. The last choice is offered next time. It then always asks for an MP4 filename and folder.
  The picker starts inside the saved project folder, or the configured video-save folder before a project is saved.
  Existing videos require overwrite confirmation and stay intact if rendering fails or is cancelled.
  Saving the project again preserves exported videos and unrelated content beside it.
  **Export → Export audio…** saves only the sound, mixed and timed as the video's own track
  (narration, volume, mutes, cuts, speed changes and transitions), as M4A (AAC), MP3 or 16-bit
  WAV at 48 kHz stereo. Choose the format and, for M4A and MP3, the bitrate (Best, High, Standard or
  Small, starting at High) with its estimated size; the last choice is offered next time. It always
  writes a new file, is not added to the project's exports, the Clips Library or Recent captures,
  and is unavailable when nothing can be heard. Agents use `studio.export.audio`.
  **Frame** beside the frame steps (also in the collapsed timeline bar) acts on the finished frame
  at the playhead, drawn as the export draws it: **Annotate this frame** opens it in the screenshot
  editor and returns to Studio when you close it, **Copy frame** copies it, and **Save frame as PNG**
  writes a new PNG to the screenshot folder. Agents use `studio.export.frame`, which saves to the
  video-save folder.
  **Highlights** are named ranges of the finished video, shown as lettered bands on the Highlights lane
  above the trim bar. Drag across the lane, press **Shift+I** and **Shift+O** at the playhead, or use
  **+** (at the playhead, from the trim range, a chapter or a moment); a new one covers the scene at the
  playhead, up to 30 seconds. Bands and their ends snap to the playhead, trim edges, cuts, scene changes,
  moments, chapters and other highlights; hold Alt to drag freely. The highlight bar under the transport renames
  the selected one, sets exact In and Out, plays it once or on a loop (**L**), and makes a GIF or video of
  it. Lane keys: Left and Right select, Enter jumps to the In, F2 renames, Delete removes. A plan step's
  highlights carry its number and say **Needs review** with **Fix** when a retake moves their bounds. The
  first highlight upgrades the project to v4 after asking. Agents use studio.highlight.*.
  **Export → Make GIF…** opens the selected highlight, or a new one for the scene at the playhead, in the
  GIF editor at your GIF frame rate and maximum width, up to 30 seconds; **Export highlight video…** saves
  one of any length as an MP4. Studio can't be closed or its project deleted while that GIF editor is
  open; saving or cancelling the GIF returns to Studio.
  While idle, Tiny Clips does not reserve a Stop recording shortcut; `Ctrl+Shift+S` reaches
  Save as in Studio or the foreground app normally.
- **Clip strip**: A single recording shows its name, trim bar, waveform and populated lanes.
  Choose **Show track** for the full strip and the project playhead. A plan, narration or multiple
  clips always use the full strip. Hiding the timeline keeps playback, frame steps and time.
  Pane and track visibility are editor-only choices, not project edits or Agent Control commands.
  **Add clip** at the left of the clip strip adds video files, a video from the
  Clips Library, or **Record another segment** (the editor is hidden while the take is recorded
  and comes back with it). Additions go at the end, or at the playhead with **Insert at
  playhead**; video files dropped on the strip go where they are dropped. The first addition
  turns a legacy v1 recording into a timeline. A Library video linked to a single recording
  brings its camera, events and current edits. Projects with timeline-only edits such as
  narration, silences or finished captions come in as rendered videos. Other videos are flat
  clips. Added media is copied into the project, and the originals are never changed. Each
  join has a transition button: Cut, Fade Through Black, Fade Through White, or
  Cross-Dissolve. Selecting a clip edits it in the inspectors in its own time, while the
  playhead and transport follow the whole project. **Clip** beside **Add clip** splits the selected
  clip at the playhead, moves it (`Alt+Shift+Left`/`Alt+Shift+Right`) or removes it (`Delete`).
  If the editing buttons show only icons, hover to see what they do or widen the window
  to restore their labels.
  Each addition or change is one Undo step, and a choice that cannot be read adds nothing.
  Paired agents can do the same with the `studio.timeline.*` commands
  ([`docs/agent-integration.md`](../docs/agent-integration.md)).
- **Clips Library** offers **Open in Studio…** for a video that was exported from a project, and
  choosing such a video in **Recent captures** opens its project instead of the trimmer. A
  recording kept as a draft is in **Recent captures** too, as "Name — Studio project" with its
    date and the Studio icon, among the five lines the list has.
  **Settings › Studio** says how a Studio recording is started, has **Open project…** for a
  project that was saved as a folder, and shows the space projects
  take, the cleanup rules, and the drafts: the recordings that only their project holds. Those
  are the ones kept without exporting, the ones
  whose exported video is no longer where it was saved (a file of another size under its name
  counts as gone), and any project Studio cannot read. Each can be deleted, and has **Save
  recording** to save its screen recording as an ordinary video. Cleanup never removes them.
  With a storage limit set, Settings shows total space, how much counts toward the limit and
  how much is excluded. Drafts, pinned projects and projects without an available export don’t
  count. The limit guides cleanup, not what you can save. The size rule keeps open projects and
  the most recently opened project. With both cleanup limits set to 0, automatic cleanup is disabled.

Projects are kept in the app's local data folder under `TinyClips\Projects`. That folder belongs
to the installed app: uninstalling Tiny Clips, or resetting it in Windows Settings, deletes it,
and with it every project, drafts included. Exported videos are not in it, and neither is a
project that was saved as a folder with **Save project…**, which is the way to keep one. The format, layout
math and drawing rules are in [`/docs/studio-project-format.md`](../docs/studio-project-format.md),
shared with the macOS app; the design and its status are in
[`/plans/video-studio-plan.md`](../plans/video-studio-plan.md). The renderer and exporter are
described in [`docs/studio-rendering.md`](docs/studio-rendering.md) and the live preview in
[`docs/studio-preview.md`](docs/studio-preview.md). Each has a check tool that runs without the
app, plays no sound and sends no input, and so has the editor window. None runs in CI, and the
preview and window tools are not in the solution.

### Timeline media transactions

`StudioProjectStore` implements `IStudioTimelineMediaStore` for the owned media in v2–v4 timelines.
Call `StageTimelineAsync(destination, imports, cancellationToken)` with the flushed destination
manifest and an ordered list of `StudioTimelineImport(VideoPath, Recording?, ExpectedVideoIdentity?)`.
Pass the full linked `Recording` snapshot, including unsaved edits. For v1 and eligible single-recording
v4 projects, staging resolves the clip's edits and copies the screen, camera, events and background
instead of importing the rendered export. Never save that clip view over the manifest. A portable
flat recording marked with `sources.mediaKind = "flatVideo"` remains flat. An empty batch prepares
conversion only; opening a v1 project never converts it.

The returned `StudioPreparedTimelineEdit` is disposable and exposes `BaseProject`, ordered
`ImportedSources`/`ImportedClips`, and an appended `ProposedProject`. Build an insertion proposal
from these if needed, revalidate the live editor and access on its owning thread, then synchronously
call `Commit(proposal, cancellationToken)`. It returns the saved project only after installing the
private, probed copies and atomically publishing the manifest against `ExpectedDiskRevision`
(SHA-256 of the exact pre-staging manifest bytes). Commit is single-use; failure, cancellation,
or disposal before commit removes the transaction's files. Success retains sources for undo.
The prepared registry must remain unchanged in the proposal; timeline and clip edits may change.

For an authorized selected input, pass `StudioMediaFileIdentity.Capture(path)` captured during
preflight. Staging checks its Windows handle identity and copies from that same read-only handle,
which excludes writers and deletion, then probes the private copy, including a decoded frame.
Callers must still recheck authorization and editor state after the await. `StudioProjectStaleException`
and `StudioMediaFileChangedException` signal conflicts; `StudioProjectInvalidException` signals
invalid media/proposals; `StudioProjectFolderException.Problem` describes missing/unsafe assets.
I/O errors and `OperationCanceledException` remain distinct. This service does not add or advertise
Agent commands or bypass their permissions.

V2 Save, Save As and Open include all registry media and `recordingBackgroundImage`, including
unused sources retained for undo. Project-relative assets cannot escape the folder, be links, or
use the local `saved-project.json` record. Unrelated files continue to prevent folder replacement.

```powershell
# Renderer, exporter and camera recorder. No window; about four minutes.
dotnet run --project windows/tools/StudioRenderCheck/StudioRenderCheck.csproj -c Release -p:Platform=x64

# The same tool, running no check: export a project of your own with the app's exporter.
# Takes a project file, a .tinyclips file, or the folder that holds one, and only reads it.
dotnet run --project windows/tools/StudioRenderCheck/StudioRenderCheck.csproj -c Release -p:Platform=x64 -- --export-project <project> <output.mp4>

# Live preview. Needs ffmpeg and ffprobe on PATH and a desktop session; about ten minutes.
# Its window stays behind every other window. Options are in the tool's README.
dotnet build windows/tools/StudioPreviewCheck/StudioPreviewCheck.csproj -c Debug -p:Platform=x64
windows\tools\StudioPreviewCheck\bin\x64\Debug\net11.0-windows10.0.26100.0\win-x64\StudioPreviewCheck.exe

# Editor window: the real window on real projects, with the real preview and exporter. Needs
# ffmpeg and ffprobe on PATH and a desktop session; about three and a half minutes. Its windows
# stay behind every other window and cannot take the keyboard focus. What it checks is in the
# tool's README.
dotnet build windows/tools/StudioWindowCheck/StudioWindowCheck.csproj -c Debug -p:Platform=x64
windows\tools\StudioWindowCheck\bin\x64\Debug\net11.0-windows10.0.26100.0\win-x64\StudioWindowCheck.exe
```

## CI

`.github/workflows/windows-build.yml` builds `x64` + `ARM64` and runs the Core and Settings
view-model tests on `windows-latest`. It is path-filtered to `windows/**`, so it only runs when
Windows code changes.

## Accessibility release gate

Before shipping a Windows release, complete the manual [accessibility release-gate matrix](docs/accessibility-release-gate.md)
against the packaged candidate. It covers keyboard-only and Narrator behavior for the tray,
settings, capture flows, indicators, editor, trimmers, onboarding, and guide. A build or static
automation review does not replace the documented hands-on results.

For screenshot replacement, use two open editors and displays with different scaling. Check
Region, Screen, Window only and Window area with the normal picker off, including countdown,
freeze, cancellation and a busy recorder. Only the requesting editor should hide and regain
focus; no file, clipboard change, Recent entry or second editor should appear. With the keyboard
and Narrator, verify placement, crop and spill warnings, per-mark recovery, Esc, Undo/Redo and
review at actual size. Move a mask and check that export is blocked without shifting the canvas
mid-drag. Confirm review and save twice; check the flattened copy and both unchanged inputs.

## Distribution

- **Direct (available now):** install with `winget install Refractored.TinyClips`, or use the
  architecture-specific `.appinstaller` from a Windows GitHub Release as a stable bootstrap for the
  current version. Both routes install the same signed x64/ARM64 MSIX, which bundles the .NET
  runtime and Windows App SDK runtime. Clean Windows 11 machines need no separate runtime
  installation. Installs made through the `.appinstaller` check for signed updates in the
  background and on launch. When **Settings → About** finds a newer version, **Update now**
  installs it from the same feed and restarts the app. winget installs update with `winget upgrade`.
  Both operate on the same package family. Fully free.
- **Microsoft Store:** Store-managed updates only. Store packages do not include the direct
  `.appinstaller` update channel. Feature set matches Direct; no Windows Pro tier. Settings adds an
  optional **Support** page with monthly, yearly, and one-time supporter plans, which unlock no
  features. Direct and winget builds do not show it.

See the plan for the full phased roadmap, packaging, and signing details.

For the Microsoft Store listing copy, screenshot plan, compliance answers, and protected CI/CD
setup, see [docs/microsoft-store-listing.md](docs/microsoft-store-listing.md).
