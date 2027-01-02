---
description: "Use when editing Studio sliders, preview or lane drags, or the Studio editor session and view model on macOS or Windows, so continuous input stays responsive and rotated annotations drag correctly."
applyTo: "windows/src/TinyClips.App/Controls/Studio/**, windows/src/TinyClips.App/ViewModels/Studio/**, windows/src/TinyClips.App/Views/Studio/**, windows/src/TinyClips.Core/Studio/Editing/**, windows/src/TinyClips.Core/Studio/StudioAnnotations.cs, windows/tools/StudioWindowCheck/**, mac/TinyClips/Views/Studio/**, mac/TinyClips/Studio/StudioEditorModel.swift, mac/TinyClips/Studio/StudioAnnotations.swift"
---

# Studio Live Edits

Studio has lagged repeatedly when a continuous control ran the full edit path on every sample. Zoom-focus drags (#741), preview annotation drags (`1d163fea`), and annotation sliders such as **Outline width** and **Fill opacity** (`d47e412e`) all had to be fixed this way. A continuous control sends many values in one gesture. Examples are a slider drag, a preview handle or focus-pad drag, a lane block drag, and a trim handle.

## The rule

During a gesture, update only what the moving value affects. Never take the full edit path per sample:

- Windows: a `StudioEditorChanges.Project` or `State` change makes `StudioViewModel.OnSessionChanged` call `OnPropertyChanged(string.Empty)`, which re-evaluates every `x:Bind` in the window.
- macOS: `edit` / `editAndSelect` republishes `StudioViewModel` and redoes timeline, sound and selection bookkeeping.

Run the full notification, autosave and timeline work once, when the gesture ends.

## The gesture pattern

1. **Begin.** Call `BeginGesture()` / `beginGesture()` when a pointer starts changing the value. This opens an editing group, so the whole gesture is one undo step. It also holds back keyboard shortcuts that edit the project, through `IsInGesture` / `isInGesture`.
   - Windows sliders use `StudioSlider` and wire `GestureStarted` / `GestureCompleted`. Keyboard and screen-reader changes stay single edits.
   - macOS sliders report gestures through `onEditingChanged`.
2. **Sample.** Send each sample through the narrow gesture path. That path applies only while the group is open and the edited item is selected. Otherwise it falls back to the normal edit.
   - Windows: `StudioEditorSession.EditAnnotationGesture`, reached through `EditAnnotationSlider` or `ApplyAnnotationDrag`, raises a narrow change. That change is `AnnotationSlider` with `PreviousAnnotation`, `AnnotationGeometry`, or `ZoomFocus`. `StudioViewModel.RaiseAnnotationSliderChanges` then raises only the properties whose values changed.
   - macOS: `StudioViewModel.editAnnotationGesture` calls `StudioEditorState.applyAnnotationSample`. Only views that observe `StudioEditorState` re-render: the annotation inspector and the preview layer. `StudioEditorModel.mutate` skips its full-state comparison while an edit group is open. macOS has this fast path only for annotation edits. A new continuous macOS control elsewhere needs the same treatment.
3. **Preview.** Refresh the preview at most about once per frame (16 ms). Show the first sample at once, then only the latest value on each tick. Use a one-shot timer so the final value still shows when the pointer stops without being released.
   - Windows: `RequestAnnotationPreview`, on the injected `TimeProvider`.
   - macOS: a single `annotationPreviewTask`, never restarted by a later sample.
4. **End.** `EndGesture()` / `endGesture()` commits the group and shows any preview still waiting. It schedules the save that the first sample cancelled and, on Windows, raises one full `Project` notification. Closing the editor mid-gesture cancels the waiting preview. Its save still gets the latest value because the model already holds it.

Lane drags work differently. While the pointer is down, draw a local draft from the model's `*Timing` helpers. On release, commit one setter call with the raw time. On Windows this is `StudioLane.Drag` and `DrawBlockAt`; on macOS it is the lane `draft` in `StudioViews.swift`.

A lane or trim drag also shows the drag guide, a vertical line at the dragged edge through every timeline row. It follows the same rule: it must never refresh bindings or republish the view model. On Windows, the lane raises `GuideRequested` and `StudioTimeline` calls `ShowGuide` on each row and the trim bar. On macOS, the drag updates `StudioDragGuideState` from the environment, and only `StudioDragGuideLine` observes it. `StudioDragGuide` converts between source time and project time for narration rows. Clear the guide when the drag ends or is cancelled.

## Adding or changing a continuous control

- Reuse an existing gesture path before adding a new one.
- A new Windows annotation slider goes through `EditAnnotationSlider`. `RaiseAnnotationSliderChanges` must raise every binding it affects: value, label text and handles. Otherwise the label lags until release.
- A new kind of live edit needs its own narrow `StudioEditorChanges` flag. Handle that flag in `OnSessionChanged` before the full-refresh branch. Leave `Project` and `State` out until the gesture ends.
- On macOS, a view that must follow intermediate values observes `StudioEditorState`, not `@Published` properties of `StudioViewModel`.
- Do not autosave, re-plan the timeline, or rebuild sound during a gesture.

## Preview drag geometry

Annotations are drawn rotated about their anchor. Pass raw canvas-pixel pointer deltas to the shared geometry, which owns the rotated frame and the stored offsets:

- Moves of text, emoji, arrows and callouts: `StudioAnnotationGeometry.GetMoved` on Windows, `moved` on macOS.
- Shape and redaction moves and corners: `GetAreaMoved` / `movedArea`. These turn a corner's delta into the shape's frame themselves.
- Text and emoji corners and every rotate grip: the transform path, `TransformAnnotation` / `transformAnnotation`.

Do not counter-rotate deltas in `StudioPreviewOverlay` or `StudioAnnotationPreviewLayer`. When adding a draggable part, add geometry tests at 90°, 180° and a non-right angle.

## Verify

- These tests guard the pattern. Extend them for a new control, asserting no full refresh during the gesture, live values, and one undo step.
  - Windows: `StudioEditorSessionAnnotationTests.AnnotationSliders_CoalescePreviewAndSaveOnlyAfterRelease`
  - Windows: `StudioEditorSessionZoomTests.FocusDrag_UpdatesPreviewWithoutRefreshingTheEditor_ThenSavesAsOneUndoStep`
  - Windows: `StudioViewModelBindingTests.AnnotationSliders_KeepLabelsAndHandlesInStepWithoutRefreshingTheWindow`
  - Windows: `StudioViewModelBindingTests.ZoomFocusDrag_RefreshesOnlyFocusAndAnnotationGeometry_WithTwoWayControlsInStep`
  - macOS: `StudioAnnotationTests.testAnnotationSliderPublishesOnlyChangedSamplesAndCommitsOneUndoStep`
- On Windows, measure the real window with StudioWindowCheck. It needs FFmpeg.

  ```powershell
  dotnet build windows/tools/StudioWindowCheck/StudioWindowCheck.csproj -c Debug -p:Platform=x64
  windows/tools/StudioWindowCheck/bin/x64/Debug/net11.0-windows10.0.26100.0/win-x64/StudioWindowCheck.exe --only annotation-drag,zoom-drag --out <folder>
  ```

  These groups count full binding refreshes during a gesture and report UI update times against the 16.67 ms budget for 60 Hz. They drive the view model, not real pointer input. Always include a two-clip timeline, because each refresh costs more there than in a single recording.
- macOS has no matching harness. Rely on the unit tests, and report that interaction latency was not measured.
