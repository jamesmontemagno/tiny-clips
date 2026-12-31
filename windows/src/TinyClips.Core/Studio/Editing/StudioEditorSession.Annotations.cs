using TinyClips.Core.Editing;
using TinyClips.Core.Studio.Preview;
using TinyClips.Core.Studio.Rendering;
namespace TinyClips.Core.Studio.Editing;

// An index is an annotation's place in Project.Overlays.Annotations, not its displayed layer row.
// One can be selected, in place of a zoom, a cut or a speed change. An edit to the
// selected one takes the selection with it, and so does adding one. Through every other edit, and
// undo and redo, the selection follows its annotation as StudioEditorModel.FindAnnotationFollowing
// finds it, or lets go when it is gone.
public sealed partial class StudioEditorSession
{
    private int? _selectedAnnotationIndex;
    private ITimer? _annotationPreviewTimer;
    private bool _annotationPreviewPending;

    /// <summary>The annotation the inspector shows, as its place in the list, or null.</summary>
    public int? SelectedAnnotationIndex =>
        _selectedAnnotationIndex is { } index && Model is { } model && index >= 0 && index < model.Project.Overlays.Annotations.Length
            ? index
            : null;

    public StudioAnnotation? SelectedAnnotation =>
        SelectedAnnotationIndex is { } index ? Model?.Project.Overlays.Annotations[index] : null;

    // What the preview was last told to draw without its fades.
    private StudioUnfadedAnnotation? _shownUnfaded;

    /// <summary>
    /// While paused, the preview draws the selected annotation without its fades, so it can be
    /// seen while it is edited (section 6.10). Playback and every export fade it.
    /// </summary>
    private void SyncUnfadedAnnotation(bool playing)
    {
        if (_preview is not { } preview)
        {
            return;
        }

        StudioUnfadedAnnotation? wanted = !playing && SelectedAnnotation is { Id.Length: > 0 } annotation && StudioAnnotationFade.HasFade(annotation)
            ? new StudioUnfadedAnnotation(Model?.SelectedClipId, annotation.Id)
            : null;
        if (!Equals(wanted, _shownUnfaded))
        {
            _shownUnfaded = wanted;
            preview.SetUnfadedAnnotation(wanted);
        }
    }

    public bool CanAddAnnotation => IsEditable && Model is { CanAddAnnotation: true };

    /// <summary>
    /// Selects an annotation, or none with null or a place that has none. The playhead stays. What
    /// else was selected is let go, and the inspector shows the Annotate panel.
    /// </summary>
    public void SelectAnnotation(int? index)
    {
        if (index != _selectedAnnotationIndex)
        {
            EndAnnotationColorChoice();
        }

        var before = Selection;
        _selectedAnnotationIndex = index;
        _selectedAnnotationIndex = SelectedAnnotationIndex;
        if (_selectedAnnotationIndex is not null)
        {
            _selectedZoomIndex = null;
            _selectedCutIndex = null;
            _selectedSpeedIndex = null;
            ShowInspectorPanel(StudioInspectorPanel.Annotate);
        }

        if (Selection != before)
        {
            RaiseChanged(StudioEditorChanges.Selection);
        }
    }

    /// <summary>Selects the annotation after the selected one and moves the playhead to where it starts.</summary>
    public bool SelectNextAnnotation() => SelectAndShowAnnotation(Model?.GetAnnotationIndexAfter(SelectedAnnotationIndex, Playhead));

    /// <summary>Selects the annotation before the selected one and moves the playhead to where it starts.</summary>
    public bool SelectPreviousAnnotation() => SelectAndShowAnnotation(Model?.GetAnnotationIndexBefore(SelectedAnnotationIndex, Playhead));

    /// <summary>Selects an annotation and moves the playhead to where it starts. False, with nothing changed, without one.</summary>
    public bool SelectAndShowAnnotation(int? index)
    {
        if (index is not { } place || !IsEditable || Model is not { } model || place < 0 || place >= model.Project.Overlays.Annotations.Length)
        {
            return false;
        }

        SelectAnnotation(place);
        Scrub(model.Project.Overlays.Annotations[place].Start);
        return true;
    }

    /// <summary>Adds an annotation at the playhead, on top of the others, and selects it. The playhead stays. A pointer is added in <paramref name="pointerStyle"/>.</summary>
    public StudioAnnotationEditResult AddAnnotationAtPlayhead(string kind, StudioPointerStyle pointerStyle = StudioPointerStyle.Arrow)
    {
        var time = Playhead;
        var result = new StudioAnnotationEditResult(false, null);
        EditAndSelect(model =>
        {
            var (start, sampleTime) = GetShownFrame(model, time);
            result = model.AddAnnotation(kind, start, _events, sampleTime, pointerStyle);
            return result.Index is { } index ? EditSelection.Annotation(index) : null;
        });
        return result;
    }

    /// <summary>Adds an image or a video, as <paramref name="source"/> is, at the playhead of a timeline project and selects it.</summary>
    public StudioAnnotationEditResult AddMediaAnnotationAtPlayhead(StudioOverlaySource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var time = Playhead;
        var result = new StudioAnnotationEditResult(false, null);
        EditAndSelect(model =>
        {
            var (start, sampleTime) = GetShownFrame(model, time);
            result = model.AddAnnotation(MediaKind(source), start, _events, sampleTime, mediaSource: source);
            return result.Index is { } index ? EditSelection.Annotation(index) : null;
        });
        return result;
    }

    /// <summary>
    /// Adds an image or a video already copied into the project at the playhead and selects it.
    /// Either needs a timeline project of version 4 (section 6.10 of the format), so a single
    /// recording first becomes a one-clip timeline, in the same undo step, without asking.
    /// </summary>
    public async Task<StudioAnnotationEditResult> AddMediaAnnotationAtPlayheadAsync(StudioOverlaySource source, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (Model is not { Manifest.SchemaVersion: < 2 } model)
        {
            return AddMediaAnnotationAtPlayhead(source);
        }

        if (!model.CanAddAnnotation || _timelineStore is not StudioProjectStore store)
        {
            return new StudioAnnotationEditResult(false, null);
        }

        // A single recording's clip plays its recording from the start, so its source time stays.
        var time = Playhead;
        var (start, sampleTime) = GetShownFrame(model, time);
        var change = BeginTimelineChange();
        using var lease = change.Lease ?? throw new InvalidOperationException(change.Message);
        using var prepared = await store.StageOverlaySourceAsync(lease.BaseProject, source, token);
        var proposed = prepared.ProposedProject;
        var clipId = proposed.Timeline!.Clips[0].Id;
        var converted = new StudioEditorModel(proposed);
        converted.SelectClip(clipId);
        var result = converted.AddAnnotation(MediaKind(source), start, _events, sampleTime, mediaSource: source);
        if (result.Index is not { } index)
        {
            return result;
        }

        var outcome = CommitTimelineChange(lease, converted.Manifest, proposal => prepared.Commit(proposal, token), clipId);
        if (!outcome.Succeeded)
        {
            throw new InvalidOperationException(outcome.Message);
        }

        Scrub(time);
        SelectAnnotation(index);
        return result;
    }

    private static string MediaKind(StudioOverlaySource source) =>
        source.Kind == StudioOverlaySourceKind.Video ? StudioAnnotationKinds.Video : StudioAnnotationKinds.Image;

    /// <summary>
    /// The frame the preview shows with the playhead at <paramref name="time"/>, in the selected
    /// clip's source time: when it starts, never after the playhead, and the instant its picture
    /// is drawn at. A scrub may stop between frame boundaries, and an annotation added there
    /// starts on the displayed frame, not after it, without moving the playhead.
    /// <para>
    /// A single recording's preview shows frames of the recording. A timeline's shows whole frames
    /// of the project and draws each clip at the source time the middle of that frame maps to
    /// (<see cref="StudioTimelinePreview"/>). Where a clip does not start on a frame of its
    /// recording, after a split, a trim, a cut or a speed change, the two grids do not line up,
    /// and a start on the recording's grid could come after the instant drawn.
    /// </para>
    /// </summary>
    private static (double Start, double SampleTime) GetShownFrame(StudioEditorModel model, double time)
    {
        if (model.IsTimeline && model.TimelineMap is { } map
            && map.Clips.FirstOrDefault(entry => string.Equals(entry.ClipId, model.SelectedClipId, StringComparison.Ordinal)) is { } clip)
        {
            var fps = StudioTimelinePreview.FramesPerSecond(model.Manifest);
            var shown = StudioTimelinePreview.ShownFrameStart(model.GetProjectTime(time), fps, map.Duration);

            // As StudioTimelineFrame.At gives each clip its source time.
            double SourceAt(double projectTime) =>
                clip.TimeMap.OutputToSource(Math.Clamp(projectTime - clip.ProjectStart, 0, clip.TimeMap.OutputDuration));
            return (Math.Min(time, SourceAt(shown)), SourceAt(shown + StudioTimelinePreview.ShownFrameSampleOffset(fps)));
        }

        var frameRate = StudioPreviewTimeMath.NormalizeFrameRate(model.Project.Sources.Screen.FrameRate);
        var frame = StudioPreviewTimeMath.ClampFrame(
            StudioPreviewTimeMath.FrameAt(time, frameRate),
            StudioPreviewTimeMath.FrameCount(model.SourceDuration, frameRate));
        return (Math.Min(time, StudioPreviewTimeMath.FrameStart(frame, frameRate)), StudioPreviewTimeMath.FrameMiddle(frame, frameRate));
    }

    /// <summary>
    /// Copies the selected annotation, a little right and down, directly above it, and selects the
    /// copy. Unchanged, with no index, when no annotation is selected.
    /// </summary>
    public StudioAnnotationEditResult DuplicateSelectedAnnotation()
    {
        var result = new StudioAnnotationEditResult(false, null);
        if (SelectedAnnotationIndex is not { } index)
        {
            return result;
        }

        EditAndSelect(model =>
        {
            result = model.DuplicateAnnotation(index);
            return result.Index is { } copy ? EditSelection.Annotation(copy) : null;
        });
        return result;
    }

    public StudioAnnotationEditResult RemoveAnnotation(int index) => EditAnnotation(index, model => model.RemoveAnnotation(index));

    /// <summary>Deletes the selected annotation. Unchanged, with no index, when none is selected.</summary>
    public StudioAnnotationEditResult RemoveSelectedAnnotation() =>
        SelectedAnnotationIndex is { } index ? RemoveAnnotation(index) : new StudioAnnotationEditResult(false, null);

    /// <summary>Moves when an annotation starts, and shows the picture there, the first one that has it.</summary>
    public StudioAnnotationEditResult SetAnnotationStart(int index, double sourceTime)
    {
        var result = EditAnnotation(index, model => model.SetAnnotationStart(index, sourceTime));
        if (IsEditable && result.Index is { } place && Model is { } model)
        {
            Scrub(model.Project.Overlays.Annotations[place].Start);
        }

        return result;
    }

    /// <summary>Moves when an annotation ends, and shows the last picture that has it.</summary>
    public StudioAnnotationEditResult SetAnnotationEnd(int index, double sourceTime)
    {
        var result = EditAnnotation(index, model => model.SetAnnotationEnd(index, sourceTime));
        if (IsEditable && result.Index is { } place && Model is { } model)
        {
            var annotation = model.Project.Overlays.Annotations[place];
            Scrub(Math.Max(annotation.Start, annotation.End - model.FrameDuration));
        }

        return result;
    }

    /// <summary>Starts an annotation at the playhead. The playhead stays where it is.</summary>
    public StudioAnnotationEditResult SetAnnotationStartAtPlayhead(int index)
    {
        var time = Playhead;
        return EditAnnotation(index, model => model.SetAnnotationStart(index, time));
    }

    /// <summary>Ends an annotation at the playhead. The playhead stays where it is.</summary>
    public StudioAnnotationEditResult SetAnnotationEndAtPlayhead(int index)
    {
        var time = Playhead;
        return EditAnnotation(index, model => model.SetAnnotationEnd(index, time));
    }

    /// <summary>Moves a whole annotation so it starts at a source time. The playhead stays.</summary>
    public StudioAnnotationEditResult MoveAnnotation(int index, double sourceTime) =>
        EditAnnotation(index, model => model.MoveAnnotation(index, sourceTime));

    public StudioAnnotationEditResult SetAnnotationFill(int index, string color) =>
        EditAnnotation(index, model => model.SetAnnotationFill(index, color));

    public StudioAnnotationEditResult SetAnnotationTextColor(int index, string color) =>
        EditAnnotation(index, model => model.SetAnnotationTextColor(index, color));

    /// <summary>A color has been chosen: the next one is another undo step.</summary>
    public void EndAnnotationColorChoice() => Model?.EndAnnotationColorChoice();

    public StudioAnnotationEditResult SetAnnotationScale(int index, double scale) =>
        EditAnnotationSlider(index, model => model.SetAnnotationScale(index, scale));

    public StudioAnnotationEditResult SetAnnotationLens(int index, double? zoom = null, double? diameter = null, bool? glassOptics = null) =>
        glassOptics.HasValue
            ? EditAnnotation(index, model => model.SetAnnotationLens(index, zoom, diameter, glassOptics))
            : EditAnnotationSlider(index, model => model.SetAnnotationLens(index, zoom, diameter));

    public StudioAnnotationEditResult SetAnnotationArrowBend(int index, double bend) =>
        EditAnnotationSlider(index, model => model.SetAnnotationArrowBend(index, bend));

    public StudioAnnotationEditResult SetAnnotationRotation(int index, double rotation) =>
        EditAnnotationSlider(index, model => model.SetAnnotationRotation(index, rotation));

    public void TransformAnnotation(int index, StudioAnnotation start, StudioAnnotationPart part, StudioPoint anchor, StudioPoint pressed, StudioPoint current)
    {
        if (IsEditable && StudioAnnotationGeometry.Transform(start, part, anchor, pressed, current) is { } move)
        {
            ApplyAnnotationDrag(index, move);
        }
    }

    public StudioAnnotationEditResult SetAnnotationStrokeGradient(int index, AnnotationGradient gradient) =>
        EditAnnotation(index, model => model.SetAnnotationStrokeGradient(index, gradient));

    public StudioAnnotationEditResult SetAnnotationFillGradient(int index, AnnotationGradient gradient) =>
        EditAnnotation(index, model => model.SetAnnotationFillGradient(index, gradient));

    public StudioAnnotationEditResult SetAnnotationShapeFill(int index, string color) =>
        EditAnnotation(index, model => model.SetAnnotationShapeFill(index, color));

    public StudioAnnotationEditResult SetAnnotationShapeFilled(int index, bool isFilled) =>
        EditAnnotation(index, model => model.SetAnnotationShapeFilled(index, isFilled));

    public StudioAnnotationEditResult SetAnnotationShapeFillOpacity(int index, double opacity) =>
        EditAnnotationSlider(index, model => model.SetAnnotationShapeFillOpacity(index, opacity));

    public StudioAnnotationEditResult SetAnnotationFillOpacity(int index, double opacity) =>
        EditAnnotationSlider(index, model => model.SetAnnotationFillOpacity(index, opacity));

    public StudioAnnotationEditResult SetAnnotationMediaOpacity(int index, double opacity) =>
        EditAnnotationSlider(index, model => model.SetAnnotationMediaOpacity(index, opacity));

    public StudioAnnotationEditResult SetAnnotationMediaStart(int index, double seconds) =>
        EditAnnotationSlider(index, model => model.SetAnnotationMediaStart(index, seconds));

    public StudioAnnotationEditResult SetAnnotationMediaLoop(int index, bool loops) =>
        EditAnnotation(index, model => model.SetAnnotationMediaLoop(index, loops));

    /// <summary>A fade length from the inspector's slider, as one gesture with a single undo step and save on release.</summary>
    public StudioAnnotationEditResult SetAnnotationFadeIn(int index, double seconds) =>
        EditAnnotationSlider(index, model => model.SetAnnotationFadeIn(index, seconds));

    /// <inheritdoc cref="SetAnnotationFadeIn"/>
    public StudioAnnotationEditResult SetAnnotationFadeOut(int index, double seconds) =>
        EditAnnotationSlider(index, model => model.SetAnnotationFadeOut(index, seconds));

    /// <summary>
    /// Switches a fade on, at the canvas's default length or <see cref="StudioAnnotationFade.DefaultSeconds"/>
    /// when it has none, or off, as one undoable edit. One already on keeps its length.
    /// </summary>
    public StudioAnnotationEditResult SetAnnotationFadeInEnabled(int index, bool isOn) =>
        EditAnnotation(index, model => model.SetAnnotationFadeIn(index, FadeLengthFor(model, index, isOn, static a => a.FadeIn, static d => d?.FadeIn)));

    /// <inheritdoc cref="SetAnnotationFadeInEnabled"/>
    public StudioAnnotationEditResult SetAnnotationFadeOutEnabled(int index, bool isOn) =>
        EditAnnotation(index, model => model.SetAnnotationFadeOut(index, FadeLengthFor(model, index, isOn, static a => a.FadeOut, static d => d?.FadeOut)));

    private static double FadeLengthFor(
        StudioEditorModel model, int index, bool isOn, Func<StudioAnnotation, double> current, Func<StudioMarkDefaults?, double?> markDefault)
    {
        if (!isOn)
        {
            return 0;
        }

        var annotations = model.Project.Overlays.Annotations;
        if (index >= 0 && index < annotations.Length && StudioAnnotationFade.Clamp(current(annotations[index])) is var length && length > 0)
        {
            return length;
        }

        return StudioMarkDefaults.NormalizeFade(markDefault(model.Project.Canvas.MarkDefaults)) ?? StudioAnnotationFade.DefaultSeconds;
    }

    public StudioAnnotationEditResult SetAnnotationCornerRadius(int index, double radius) =>
        EditAnnotationSlider(index, model => model.SetAnnotationCornerRadius(index, radius));

    public StudioAnnotationEditResult SetAnnotationShapeOptions(int index, double? starPoints, double? starInnerRatio, double? polygonSides) =>
        EditAnnotationSlider(index, model => model.SetAnnotationShapeOptions(index, starPoints, starInnerRatio, polygonSides));

    public StudioAnnotationEditResult SetAnnotationSize(int index, double width, double height) =>
        EditAnnotationSlider(index, model => model.SetAnnotationSize(index, width, height));

    /// <summary>Sizes an image or a video by its width, keeping its file's shape (<see cref="StudioEditorModel.SetAnnotationMediaWidth"/>).</summary>
    public StudioAnnotationEditResult SetAnnotationMediaWidth(int index, double width) =>
        EditAnnotationSlider(index, model => model.SetAnnotationMediaWidth(index, width));

    public StudioAnnotationEditResult SetAnnotationRedactStyle(int index, StudioRedactStyle style) =>
        EditAnnotation(index, model => model.SetAnnotationRedactStyle(index, style));

    public StudioAnnotationEditResult SetAnnotationRedactLevel(int index, StudioRedactLevel level) =>
        EditAnnotation(index, model => model.SetAnnotationRedactLevel(index, level));

    public StudioAnnotationEditResult SetAnnotationEmoji(int index, string emoji) =>
        EditAnnotation(index, model => model.SetAnnotationEmoji(index, emoji));

    public StudioAnnotationEditResult SetAnnotationSize(int index, StudioAnnotationSize size) =>
        EditAnnotation(index, model => model.SetAnnotationSize(index, size));

    public StudioAnnotationEditResult SetAnnotationShadow(int index, bool hasShadow) =>
        EditAnnotation(index, model => model.SetAnnotationShadow(index, hasShadow));

    public StudioAnnotationEditResult SetAnnotationPointerStyle(int index, StudioPointerStyle style) =>
        EditAnnotation(index, model => model.SetAnnotationPointerStyle(index, style));

    public StudioAnnotationEditResult SetAnnotationSpotlightShape(int index, StudioSpotlightShape shape) =>
        EditAnnotation(index, model => model.SetAnnotationSpotlightShape(index, shape));

    public StudioAnnotationEditResult SetAnnotationSpotlightColor(int index, string color) =>
        EditAnnotation(index, model => model.SetAnnotationSpotlightColor(index, color));

    /// <summary>A spotlight's tint opacity from the inspector's slider, as one gesture with a single undo step and save on release.</summary>
    public StudioAnnotationEditResult SetAnnotationSpotlightOpacity(int index, double opacity) =>
        EditAnnotationSlider(index, model => model.SetAnnotationSpotlightOpacity(index, opacity));

    public StudioAnnotationEditResult SetAnnotationSpotlightIncludeBackground(int index, bool includesBackground) =>
        EditAnnotation(index, model => model.SetAnnotationSpotlightIncludeBackground(index, includesBackground));

    /// <summary>
    /// Makes a text box a callout or a callout a text box, with its box where it is at the playhead.
    /// A callout has <paramref name="shape"/>, or keeps the one it has when that is null.
    /// </summary>
    public StudioAnnotationEditResult SetAnnotationKind(int index, string kind, StudioCalloutShape? shape = null)
    {
        var time = Playhead;
        return EditAnnotation(index, model => model.SetAnnotationKind(index, kind, _events, GetShownFrame(model, time).SampleTime, shape));
    }

    /// <summary>
    /// What is drawn at the playhead, bottom first, for the preview to let a pointer take hold of.
    /// Nothing while the video plays, when there is nothing to hold still.
    /// </summary>
    public IReadOnlyList<StudioAnnotationHandle> GetAnnotationHandles(double canvasWidth, double canvasHeight)
    {
        if (!IsEditable || IsPlaying || Model is not { } model || !(canvasWidth > 0) || !(canvasHeight > 0))
        {
            return [];
        }

        var project = model.Project;
        var frame = StudioLayoutResolver.Resolve(project, _events, Playhead, canvasWidth, canvasHeight);
        var handles = new List<StudioAnnotationHandle>();
        foreach (var index in StudioAnnotationGeometry.DrawOrder(project.Overlays.Annotations, Playhead))
        {
            if (!StudioAnnotationGeometry.TryResolve(project.Overlays.Annotations[index], index, frame, Playhead, canvasWidth, canvasHeight, out var resolved))
            {
                continue;
            }

            var handle = resolved.IsArea || resolved.Kind == StudioAnnotationKinds.Magnify
                ? new StudioAnnotationHandle(index, resolved.Kind, resolved.Anchor, null, resolved.Stroke, resolved.Rect, resolved.Radius)
                : resolved.IsStroke
                ? new StudioAnnotationHandle(index, resolved.Kind, resolved.Anchor, resolved.Tail, resolved.Stroke, null, 0)
                : resolved.IsPointer
                ? new StudioAnnotationHandle(index, resolved.Kind, resolved.Anchor, null, 0, StudioAnnotationGeometry.GetPointerBounds(resolved.Anchor, resolved.PointerStyle, resolved.PointerSide), 0)
                : resolved.IsEmoji
                ? new StudioAnnotationHandle(index, resolved.Kind, resolved.Anchor, null, 0, StudioAnnotationTextMeasure.LayoutEmoji(resolved, canvasWidth, canvasHeight), 0)
                : new StudioAnnotationHandle(index, resolved.Kind, resolved.Anchor, null, 0, StudioAnnotationTextMeasure.LayoutBox(resolved, canvasWidth, canvasHeight).Box, resolved.Radius);
            handles.Add(handle with { Rotation = resolved.Rotation, CalloutShape = resolved.CalloutShape, ArrowBend = resolved.ArrowBend });
        }

        return handles;
    }

    /// <summary>
    /// Where a drag on the preview leaves an annotation that was <paramref name="start"/> when it
    /// began. What the move did is handed back so that the preview can show a center line it settled on.
    /// <paramref name="keepsSidesEqual"/> is Shift on a corner of a shape: see <see cref="StudioAnnotationGeometry.GetAreaMoved"/>.
    /// </summary>
    public StudioAnnotationMove? DragAnnotation(int index, StudioAnnotation start, StudioAnnotationPart part, double byX, double byY, StudioPoint? drawnBoxCenter, double canvasWidth, double canvasHeight, bool keepsSidesEqual = false)
    {
        if (!IsEditable || Model is not { } model)
        {
            return null;
        }

        var frame = StudioLayoutResolver.Resolve(model.Project, _events, Playhead, canvasWidth, canvasHeight);
        double? imagePixelAspectRatio = StudioAnnotationKinds.IsMedia(start.Kind)
            ? model.Project.OverlaySources?.FirstOrDefault(source => source.Id == start.MediaSourceId) is { Width: > 0, Height: > 0 } source
                ? source.Width / (double)source.Height
                : null
            : null;
        var moved = StudioAnnotationKinds.IsArea(start.Kind)
            ? StudioAnnotationGeometry.GetAreaMoved(start, part, byX, byY, frame, canvasWidth, canvasHeight, keepsSidesEqual, imagePixelAspectRatio)
            : StudioAnnotationGeometry.GetMoved(start, part, byX, byY, frame, canvasWidth, canvasHeight, drawnBoxCenter);
        if (moved is not { } move)
        {
            return null;
        }

        ApplyAnnotationDrag(index, move);
        return move;
    }

    private void ApplyAnnotationDrag(int index, StudioAnnotationMove move) =>
        EditAnnotationGesture(index, model => model.MoveAnnotation(index, move), slider: move.ArrowBend.HasValue);

    private StudioAnnotationEditResult EditAnnotationSlider(int index, Func<StudioEditorModel, StudioAnnotationEditResult> change) =>
        EditAnnotationGesture(index, change, slider: true);

    // These edits cannot move the selection or change timing. Only the end of the gesture
    // needs the full project notification and autosave.
    private StudioAnnotationEditResult EditAnnotationGesture(int index, Func<StudioEditorModel, StudioAnnotationEditResult> change, bool slider)
    {
        if (!IsEditable || Model is not { IsGroupingEdits: true } model || SelectedAnnotationIndex != index)
        {
            return EditAnnotation(index, change);
        }
        var before = model.Project.Overlays.Annotations[index];
        var result = change(model);
        if (!result.Changed)
        {
            return result;
        }
        if (slider) PublishGestureSample(StudioEditorChanges.AnnotationSlider, before);
        else PublishGestureSample(StudioEditorChanges.AnnotationGeometry);
        return result;
    }

    // Show the first change immediately, then submit only the latest value per frame.
    // A one-shot tick also covers a pointer that stops moving without being released.
    private void RequestAnnotationPreview()
    {
        if (_annotationPreviewTimer is not null)
        {
            _annotationPreviewPending = true;
            return;
        }

        var interval = TimeSpan.FromMilliseconds(16);
        ITimer? timer = null;
        timer = _annotationPreviewTimer = _timeProvider.CreateTimer(_ => _post(() =>
        {
            if (timer is null || timer != _annotationPreviewTimer) return;
            if (!_annotationPreviewPending)
            {
                FinishAnnotationPreview();
                return;
            }
            _annotationPreviewPending = false;
            timer.Change(interval, Timeout.InfiniteTimeSpan);
            SyncGesturePreview();
        }), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        timer.Change(interval, Timeout.InfiniteTimeSpan);
        SyncGesturePreview();
    }

    private void FinishAnnotationPreview()
    {
        _annotationPreviewTimer?.Dispose();
        _annotationPreviewTimer = null;
        if (_annotationPreviewPending && !_isClosed) SyncGesturePreview();
        _annotationPreviewPending = false;
    }

    public StudioAnnotationEditResult SetAnnotationText(int index, string text) =>
        EditAnnotation(index, model => model.SetAnnotationText(index, text));

    /// <summary>Typing has stopped: what is typed from now on is another undo step.</summary>
    public void EndAnnotationTyping() => Model?.EndAnnotationTyping();

    public StudioAnnotationEditResult SetAnnotationStyle(int index, StudioAnnotationStyle style) =>
        EditAnnotation(index, model => model.SetAnnotationStyle(index, style));

    /// <summary>What an annotation is fixed to. It stays where it is in the picture at the playhead where it can.</summary>
    public StudioAnnotationEditResult SetAnnotationAttach(int index, StudioAnnotationAttach attach)
    {
        var time = Playhead;
        return EditAnnotation(index, model => model.SetAnnotationAttach(index, attach, time, _events));
    }

    public StudioAnnotationEditResult SetAnnotationPoint(int index, double x, double y) =>
        EditAnnotationSlider(index, model => model.SetAnnotationPoint(index, x, y));

    public StudioAnnotationEditResult SetAnnotationOffset(int index, double offsetX, double offsetY) =>
        EditAnnotationSlider(index, model => model.SetAnnotationOffset(index, offsetX, offsetY));

    /// <summary>Draws an annotation one place higher, over the one above it.</summary>
    public StudioAnnotationEditResult BringAnnotationForward(int index) =>
        EditAnnotation(index, model => model.MoveAnnotationLayer(index, 1));

    /// <summary>Draws an annotation one place lower, under the one below it.</summary>
    public StudioAnnotationEditResult SendAnnotationBack(int index) =>
        EditAnnotation(index, model => model.MoveAnnotationLayer(index, -1));

    // An edit to one annotation. The selection goes with it when it is the selected one. An edit
    // that changed nothing says nothing of the selection and shows no panel, as for a zoom.
    private StudioAnnotationEditResult EditAnnotation(int index, Func<StudioEditorModel, StudioAnnotationEditResult> change)
    {
        var result = new StudioAnnotationEditResult(false, index);
        var isSelected = SelectedAnnotationIndex == index;
        EditAndSelect(model =>
        {
            result = change(model);
            return isSelected && result.Changed ? EditSelection.Annotation(result.Index) : null;
        });
        return result;
    }
}
