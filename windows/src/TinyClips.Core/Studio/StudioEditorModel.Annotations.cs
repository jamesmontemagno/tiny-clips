using TinyClips.Core.Editing;

namespace TinyClips.Core.Studio;

/// <summary>
/// What an edit to an annotation did: whether the project changed, and where the annotation is in
/// <see cref="StudioOverlays.Annotations"/> afterwards. The index is null when there is no such
/// annotation, which is also the case once it has been deleted. <paramref name="RefusedSpotlightOverlap"/>
/// is true when nothing changed because a spotlight would have shared time with another one.
/// </summary>
public readonly record struct StudioAnnotationEditResult(bool Changed, int? Index, bool RefusedSpotlightOverlap = false);

// Annotations use source time and may overlap, except spotlights, which never share time with one
// another. List order is bottom first within spotlights, lenses and markup.
public sealed partial class StudioEditorModel
{
    /// <summary>The shortest annotation the editor makes, in seconds of the recording.</summary>
    public const double MinimumAnnotationDuration = 0.1;

    /// <summary>How long an annotation lasts when it is added, in seconds, where there is room for it.</summary>
    public const double NewAnnotationDuration = 3;

    /// <summary>A new redaction's share of the visible width.</summary>
    public const double NewAreaWidth = 0.2;

    /// <summary>A new redaction's share of the visible height, or a new shape's share of the shorter visible side.</summary>
    public const double NewAreaHeight = 0.15;

    /// <summary>The smallest width or height the editor gives an area, as a share of the picture.</summary>
    public const double MinimumAreaSize = 0.01;

    /// <summary>How wide an image or a video is when it is added, as a share of what it is fixed to, where its height fits.</summary>
    public const double NewMediaWidth = 0.25;

    /// <summary>What a callout or a text box says when it is added.</summary>
    public const string NewAnnotationText = "Your text";

    /// <summary>The emoji an emoji annotation has when it is added: thumbs up.</summary>
    public const string NewAnnotationEmoji = "\U0001F44D";

    /// <summary>How far a copy of an annotation is moved right and down from the original, in the numbers of the project.</summary>
    public const double DuplicateNudge = 0.02;

    // The annotation whose text was last typed in, for as long as nothing else has been edited:
    // what is typed next is part of the same undo step.
    private int? _typingInAnnotation;

    /// <summary>The color of an annotation that is being chosen, in the same way.</summary>
    private int? _choosingColorInAnnotation;

    /// <summary>Whether the recording has room for an annotation.</summary>
    public bool CanAddAnnotation => SourceDuration >= MinimumAnnotationDuration;

    /// <summary>Copies by value without editing; duration belongs to this clip's edited output.</summary>
    public StudioAnnotationTransfer CopyAnnotation(int index)
    {
        if (!HasAnnotation(index))
        {
            throw new InvalidDataException("Select an annotation to copy.");
        }

        var annotation = Project.Overlays.Annotations[index];
        var map = TimeMap;
        var transfer = new StudioAnnotationTransfer(annotation, map.SourceToOutput(annotation.End) - map.SourceToOutput(annotation.Start));
        // Roundtrip validates and detaches extension data from the source project.
        return StudioAnnotationClipboard.Decode(StudioAnnotationClipboard.Encode(transfer));
    }

    /// <summary>Appends at edited output time, retaining geometry and attachment without Duplicate's nudge.</summary>
    public StudioAnnotationEditResult PasteAnnotation(StudioAnnotationTransfer transfer, double displayedSourceTime)
    {
        // The public pure entry point never accepts a tolerant/default annotation either.
        transfer = StudioAnnotationClipboard.Decode(StudioAnnotationClipboard.Encode(transfer));
        if (!double.IsFinite(displayedSourceTime))
        {
            return new(false, null);
        }
        var map = TimeMap;
        var startOutput = map.SourceToOutput(ClampPlayhead(displayedSourceTime));
        var endOutput = Math.Min(startOutput + transfer.OutputDurationSeconds, map.OutputDuration);
        var start = map.OutputToSource(startOutput);
        var end = map.OutputToSource(endOutput);
        // OutputToSource chooses the following kept edge at a cut. An END must choose the
        // preceding edge instead, so a paste ending at that boundary never spans the cut.
        double cumulative = 0;
        foreach (var piece in map.Pieces)
        {
            cumulative += piece.OutputDuration;
            if (Math.Abs(endOutput - cumulative) <= 1e-9)
            {
                end = piece.End;
                break;
            }
        }
        if (endOutput <= startOutput || end - start < MinimumAnnotationDuration - 1e-9)
        {
            return new(false, null);
        }
        var annotation = transfer.Annotation with { Id = Guid.NewGuid().ToString("D"), Start = start, End = end };
        if (StudioAnnotationGeometry.OverlapsSpotlight(Project.Overlays.Annotations, annotation))
        {
            return new(false, null, true);
        }
        Mutate(project => WithAnnotations(project, [.. project.Overlays.Annotations, annotation]));
        var index = Project.Overlays.Annotations.Length - 1;
        if (index < 0 || Project.Overlays.Annotations[index].Id != annotation.Id)
        {
            throw new InvalidOperationException("The annotation could not be committed. Paste again when the editor is idle.");
        }
        return new(true, index);
    }

    /// <summary>
    /// Adds an annotation at <paramref name="sourceTime"/>, on top of the others, lasting
    /// <see cref="NewAnnotationDuration"/> or up to the end of the recording. Text is fixed to the
    /// frame, and an arrow, a line, a pointer and a callout to the screen, unless the frame has no
    /// screen then. It goes in the middle of what is in view. A pointer has <paramref name="pointerStyle"/>,
    /// a shadow, and the colors of the screenshot editor's. A video starts <paramref name="mediaStart"/>
    /// seconds into its file and lasts while the rest of it plays.
    /// </summary>
    public StudioAnnotationEditResult AddAnnotation(
        string kind,
        double sourceTime,
        StudioEvents? events,
        double? layoutSampleTime = null,
        StudioPointerStyle pointerStyle = StudioPointerStyle.Arrow,
        StudioOverlaySource? mediaSource = null,
        double mediaStart = 0)
    {
        ArgumentNullException.ThrowIfNull(kind);
        if (!CanAddAnnotation || !double.IsFinite(sourceTime)
            || StudioAnnotationKinds.IsMedia(kind) != (mediaSource is not null)
            || (mediaSource is not null && !CanRegisterMedia(kind, mediaSource)))
        {
            return new StudioAnnotationEditResult(false, null);
        }

        var start = Math.Min(Math.Max(0, sourceTime), SourceDuration - MinimumAnnotationDuration);
        var end = Math.Min(start + NewAnnotationDuration, SourceDuration);
        double? videoStart = null;
        if (mediaSource?.PlayableDuration is { } videoDuration)
        {
            // A video lasts until the clip's edited clock has played the rest of it, cuts and speed included.
            var from = double.IsFinite(mediaStart) ? Math.Clamp(mediaStart, 0, Math.Max(0, videoDuration - MinimumAnnotationDuration)) : 0;
            videoStart = from > 0 ? from : null;
            var map = TimeMap;
            var played = map.OutputToSource(map.SourceToOutput(start) + videoDuration - from);
            end = Math.Min(SourceDuration, Math.Max(played, start + MinimumAnnotationDuration));
        }
        var canvas = StudioCanvasMath.NaturalSize(Project);
        var sampleTime = layoutSampleTime is { } time && double.IsFinite(time)
            ? Math.Clamp(time, 0, SourceDuration)
            : start;
        var frame = StudioLayoutResolver.Resolve(Project, events, sampleTime, canvas.Width, canvas.Height);
        // A spotlight is fixed to the frame, as text is: its opening frames the whole picture.
        var attach = kind is not (StudioAnnotationKinds.Text or StudioAnnotationKinds.Spotlight) && frame.Screen is not null
            && (kind != StudioAnnotationKinds.Magnify || frame.Screen.Value.Opacity > 0)
            ? StudioAnnotationAttach.Screen
            : StudioAnnotationAttach.Frame;
        var point = StudioAnnotationGeometry.GetCenterInView(attach, frame);
        var isArea = StudioAnnotationKinds.IsArea(kind);

        // An area is the same size on the screen however far it is zoomed in.
        var (viewWidth, viewHeight) = attach == StudioAnnotationAttach.Screen && frame.Screen is { } screen
            ? (screen.Source.Width, screen.Source.Height)
            : (1.0, 1.0);
        var width = NewAreaWidth * viewWidth;
        var height = NewAreaHeight * viewHeight;
        if (mediaSource is not null && MediaHeightPerWidth(mediaSource, attach, Project) is { } ratio)
        {
            (width, height) = FitMediaWidth(NewMediaWidth, ratio);
        }
        else if (StudioAnnotationKinds.IsShape(kind))
        {
            var pixels = StudioAnnotationGeometry.AreaReferenceSize(attach, frame, canvas.Width, canvas.Height);
            var preferred = NewAreaHeight * Math.Min(viewWidth * pixels.Width, viewHeight * pixels.Height);
            // Limit one pixel length, not the two stored shares independently, to avoid stretching the shape.
            var minimum = MinimumAreaSize * Math.Max(pixels.Width, pixels.Height);
            var side = Math.Min(Math.Min(pixels.Width, pixels.Height), Math.Max(minimum, preferred));
            width = side / pixels.Width;
            height = side / pixels.Height;
        }

        var annotation = new StudioAnnotation
        {
            Id = Guid.NewGuid().ToString("D"),
            Kind = kind,
            MediaSourceId = mediaSource?.Id,
            MediaStart = videoStart,
            Attach = attach,
            Start = start,
            End = end,
            X = point.X,
            Y = point.Y,
            Text = kind == StudioAnnotationKinds.Emoji ? NewAnnotationEmoji
                : kind is StudioAnnotationKinds.Arrow or StudioAnnotationKinds.Line or StudioAnnotationKinds.Pointer or StudioAnnotationKinds.Magnify || isArea ? string.Empty : NewAnnotationText,
            Width = width,
            Height = height,
            Style = kind switch
            {
                StudioAnnotationKinds.Callout or StudioAnnotationKinds.Redact => StudioAnnotationStyle.Dark,
                StudioAnnotationKinds.Text => StudioAnnotationStyle.White,
                _ => StudioAnnotationStyle.Red,
            },
            PointerStyle = kind == StudioAnnotationKinds.Pointer && Enum.IsDefined(pointerStyle) ? pointerStyle : StudioPointerStyle.Arrow,
            Shadow = kind == StudioAnnotationKinds.Pointer,
        };
        if (StudioAnnotationGeometry.OverlapsSpotlight(Project.Overlays.Annotations, annotation))
        {
            return new StudioAnnotationEditResult(false, null, true);
        }
        Mutate(
            project => WithAnnotations(project, [.. project.Overlays.Annotations, project.Canvas.MarkDefaults?.ApplyTo(annotation) ?? annotation]),
            manifest => mediaSource is null ? manifest : WithOverlaySource(manifest, mediaSource));
        return new StudioAnnotationEditResult(true, Project.Overlays.Annotations.Length - 1);
    }

    // The registry is the project's, and an image or a video makes the project version 4.
    private static StudioProject WithOverlaySource(StudioProject manifest, StudioOverlaySource source) => manifest with
    {
        SchemaVersion = Math.Max(StudioOverlaySource.MinimumSchemaVersion, manifest.SchemaVersion),
        OverlaySources = manifest.OverlaySources?.Any(registered => registered.Id == source.Id) == true
            ? manifest.OverlaySources
            : [.. (manifest.OverlaySources ?? []), source],
    };

    /// <summary>
    /// Whether an image or a video of <paramref name="kind"/> can be added that names
    /// <paramref name="source"/>: only to a timeline project, which becomes version 4 (section
    /// 6.10), and only a source of its own kind, a video with a length. A single recording is
    /// converted by the session first. A source that is already registered must be the same media.
    /// </summary>
    private bool CanRegisterMedia(string kind, StudioOverlaySource source)
    {
        var expected = kind == StudioAnnotationKinds.Video ? StudioOverlaySourceKind.Video : StudioOverlaySourceKind.Image;
        if (Manifest.SchemaVersion < 2 || source.Kind != expected
            || (expected == StudioOverlaySourceKind.Video && source.PlayableDuration is null))
        {
            return false;
        }

        var registered = Manifest.OverlaySources?.FirstOrDefault(item => item.Id == source.Id);
        return registered is null || registered.IsSameMedia(source);
    }

    /// <summary>
    /// An image's or a video's height for each unit of its width, in the normalized numbers it is
    /// placed in, so that it keeps its file's pixel shape. Fixed to the frame, those numbers are
    /// shares of the natural canvas; fixed to the screen, of the whole recorded screen. Null
    /// when the file or what it is fixed to has no size.
    /// </summary>
    public static double? MediaHeightPerWidth(StudioOverlaySource source, StudioAnnotationAttach attach, StudioProject project)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(project);
        var canvas = StudioCanvasMath.NaturalSize(project);
        var (width, height) = attach == StudioAnnotationAttach.Screen
            ? (project.Sources.Screen.Width, project.Sources.Screen.Height)
            : (canvas.Width, canvas.Height);
        if (source.Width <= 0 || source.Height <= 0 || !(width > 0) || !(height > 0))
        {
            return null;
        }

        var ratio = source.Height / (double)source.Width * width / height;
        return double.IsFinite(ratio) && ratio > 0 ? ratio : null;
    }

    /// <summary>
    /// <see cref="MediaHeightPerWidth(StudioOverlaySource, StudioAnnotationAttach, StudioProject)"/>
    /// for the image or video annotation at <paramref name="index"/>, as it is attached now. Null
    /// for other kinds and for media that is not registered.
    /// </summary>
    public double? MediaHeightPerWidth(int index)
    {
        if (!HasAnnotation(index) || Project.Overlays.Annotations[index] is not { MediaSourceId: { } id } annotation
            || !StudioAnnotationKinds.IsMedia(annotation.Kind)
            || Manifest.OverlaySources?.FirstOrDefault(item => item.Id == id) is not { } source)
        {
            return null;
        }

        return MediaHeightPerWidth(source, annotation.Attach, Project);
    }

    /// <summary>
    /// Sizes an image or a video by its width, with the height its file's shape gives. The width
    /// shrinks where that height would not fit. Other kinds are left as they are.
    /// </summary>
    public StudioAnnotationEditResult SetAnnotationMediaWidth(int index, double width)
    {
        if (!double.IsFinite(width) || MediaHeightPerWidth(index) is not { } ratio)
        {
            return AnnotationUnchanged(index);
        }

        var (fitted, height) = FitMediaWidth(width, ratio);
        return SetAnnotationSize(index, fitted, height);
    }

    /// <summary>The widest an image or a video can be, given its height per unit of width, so that its height still fits.</summary>
    public static double MediaWidthMaximum(double heightPerWidth) =>
        Math.Max(MinimumAreaSize, Math.Min(1, 1 / heightPerWidth));

    private static (double Width, double Height) FitMediaWidth(double width, double ratio)
    {
        var fitted = Math.Clamp(width, MinimumAreaSize, MediaWidthMaximum(ratio));
        return (fitted, Math.Clamp(fitted * ratio, MinimumAreaSize, 1));
    }

    /// <summary>The registered video an annotation plays, or null when it is not a video with one.</summary>
    public StudioOverlaySource? GetVideoSource(int index)
    {
        if (!HasAnnotation(index) || Project.Overlays.Annotations[index] is not { Kind: StudioAnnotationKinds.Video, MediaSourceId: { } id })
        {
            return null;
        }

        var source = Manifest.OverlaySources?.FirstOrDefault(item => item.Id == id);
        return source?.PlayableDuration is not null ? source : null;
    }

    /// <summary>
    /// Copies an annotation, with a new id and the same timing, moved <see cref="DuplicateNudge"/>
    /// right and down, directly above the original in the list.
    /// </summary>
    public StudioAnnotationEditResult DuplicateAnnotation(int index)
    {
        if (!HasAnnotation(index))
        {
            return new StudioAnnotationEditResult(false, null);
        }

        var original = Project.Overlays.Annotations[index];
        var copy = original with
        {
            Id = Guid.NewGuid().ToString("D"),
            X = Math.Clamp(original.X + DuplicateNudge, 0, 1),
            Y = Math.Clamp(original.Y + DuplicateNudge, 0, 1),
            ExtensionData = new Dictionary<string, System.Text.Json.JsonElement>(original.ExtensionData),
        };
        // A copy keeps the timing, so a spotlight's copy always shares time with the original.
        if (StudioAnnotationGeometry.OverlapsSpotlight(Project.Overlays.Annotations, copy))
        {
            return new StudioAnnotationEditResult(false, index, true);
        }
        Mutate(project =>
        {
            var list = project.Overlays.Annotations.ToList();
            list.Insert(index + 1, copy);
            return WithAnnotations(project, [.. list]);
        });
        return new StudioAnnotationEditResult(true, index + 1);
    }

    /// <summary>Deletes an annotation.</summary>
    public StudioAnnotationEditResult RemoveAnnotation(int index)
    {
        if (!HasAnnotation(index))
        {
            return new StudioAnnotationEditResult(false, null);
        }

        Mutate(project => WithAnnotations(project, [.. project.Overlays.Annotations.Where((_, at) => at != index)]));
        return new StudioAnnotationEditResult(true, null);
    }

    /// <summary>The same bounds for transient lane feedback and the committed edit.</summary>
    public static (double Start, double End) AnnotationTiming(StudioAnnotation annotation, StudioLaneBlockPart part, double time, double duration)
    {
        if (part == StudioLaneBlockPart.Start) return (Math.Max(0, Math.Min(time, annotation.End - MinimumAnnotationDuration)), annotation.End);
        if (part == StudioLaneBlockPart.End) return (annotation.Start, Math.Min(duration, Math.Max(time, annotation.Start + MinimumAnnotationDuration)));
        var length = annotation.End - annotation.Start;
        var start = Math.Max(0, Math.Min(time, duration - length));
        return (start, start + length);
    }

    /// <summary>Retimes an annotation. A spotlight that would share time with another keeps its timing.</summary>
    private StudioAnnotationEditResult RetimeAnnotation(int index, StudioLaneBlockPart part, double sourceTime)
    {
        if (!double.IsFinite(sourceTime) || !HasAnnotation(index))
        {
            return AnnotationUnchanged(index);
        }

        var annotations = Project.Overlays.Annotations;
        var (start, end) = AnnotationTiming(annotations[index], part, sourceTime, SourceDuration);
        var retimed = annotations[index] with { Start = start, End = end };
        if (StudioAnnotationGeometry.OverlapsSpotlight(annotations, retimed, index))
        {
            return new StudioAnnotationEditResult(false, index, true);
        }

        return EditAnnotation(index, _ => retimed);
    }

    public StudioAnnotationEditResult SetAnnotationStart(int index, double sourceTime) =>
        RetimeAnnotation(index, StudioLaneBlockPart.Start, sourceTime);

    public StudioAnnotationEditResult SetAnnotationEnd(int index, double sourceTime) =>
        RetimeAnnotation(index, StudioLaneBlockPart.End, sourceTime);

    public StudioAnnotationEditResult MoveAnnotation(int index, double sourceTime) =>
        RetimeAnnotation(index, StudioLaneBlockPart.Body, sourceTime);

    /// <summary>
    /// Sets what a callout or a text box says. Text typed with no other edit in between is one
    /// undo step, until <see cref="EndAnnotationTyping"/>.
    /// </summary>
    public StudioAnnotationEditResult SetAnnotationText(int index, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!HasAnnotation(index))
        {
            return new StudioAnnotationEditResult(false, null);
        }

        var annotations = Project.Overlays.Annotations;
        if (annotations[index].Text == text)
        {
            return new StudioAnnotationEditResult(false, index);
        }

        var isTyping = _typingInAnnotation == index;
        StudioProject Changed(StudioProject project)
        {
            var list = (StudioAnnotation[])project.Overlays.Annotations.Clone();
            list[index] = list[index] with { Text = text };
            return WithAnnotations(project, list);
        }

        if (isTyping)
        {
            Project = Changed(Project);
        }
        else
        {
            Mutate(Changed);
        }

        _typingInAnnotation = index;
        return new StudioAnnotationEditResult(true, index);
    }

    /// <summary>Typing has stopped: what is typed from now on is another undo step.</summary>
    public void EndAnnotationTyping() => _typingInAnnotation = null;

    /// <summary>A style is a set of colors, so choosing one takes back the colors chosen by hand.</summary>
    public StudioAnnotationEditResult SetAnnotationStyle(int index, StudioAnnotationStyle style) =>
        EditAnnotation(index, annotation => annotation with { Style = style, Fill = string.Empty, TextColor = string.Empty, StrokeGradient = null });

    /// <summary>
    /// The color of an arrow or a box, as <c>#RRGGBB</c>. A color picker hands over many on its way
    /// to the one that is meant, which are one undo step, as text being typed is.
    /// </summary>
    public StudioAnnotationEditResult SetAnnotationFill(int index, string color) =>
        SetAnnotationColor(index, 0, color, static (annotation, value) => annotation with { Fill = value, StrokeGradient = null });

    public StudioAnnotationEditResult SetAnnotationStrokeGradient(int index, AnnotationGradient gradient) =>
        EditAnnotation(index, annotation => StudioAnnotationKinds.CanUseStrokeGradient(annotation.Kind)
            ? annotation with { StrokeGradient = gradient, Fill = string.Empty } : annotation);

    public StudioAnnotationEditResult SetAnnotationFillGradient(int index, AnnotationGradient gradient) =>
        EditAnnotation(index, annotation => StudioAnnotationKinds.IsFillable(annotation.Kind)
            ? annotation with { FillGradient = gradient, ShapeFill = string.Empty } : annotation);

    /// <summary>The color of the text of a box, as <c>#RRGGBB</c>, in the same way.</summary>
    public StudioAnnotationEditResult SetAnnotationTextColor(int index, string color) =>
        SetAnnotationColor(index, 1, color, static (annotation, value) => annotation with { TextColor = value });

    /// <summary>The color inside a rectangle or an ellipse, as <c>#RRGGBB</c>, in the same way. It fills the inside if it was empty.</summary>
    public StudioAnnotationEditResult SetAnnotationShapeFill(int index, string color) =>
        SetAnnotationColor(index, 2, color, static (annotation, value) => annotation with { ShapeFill = value, FillGradient = null });

    /// <summary>Fills the inside of a rectangle or an ellipse in the color of its outline, or empties it.</summary>
    public StudioAnnotationEditResult SetAnnotationShapeFilled(int index, bool isFilled) =>
        EditAnnotation(index, annotation => isFilled
            ? annotation.FillGradient is null && StudioAnnotationGeometry.GetCustomColor(annotation.ShapeFill) is null
                ? annotation with { ShapeFill = StudioAnnotationGeometry.GetEffectiveColors(annotation).Fill }
                : annotation
            : annotation with { ShapeFill = string.Empty, FillGradient = null });

    /// <summary>How opaque the inside of a rectangle or an ellipse is.</summary>
    public StudioAnnotationEditResult SetAnnotationShapeFillOpacity(int index, double opacity) =>
        !double.IsFinite(opacity) ? AnnotationUnchanged(index) : EditAnnotation(index, annotation => annotation with
        {
            ShapeFillOpacity = Math.Clamp(opacity, 0, 1),
        });

    /// <summary>How opaque a text box's fill, or a whole pointer or line, is, 0 to 1. Other kinds are left as they are.</summary>
    public StudioAnnotationEditResult SetAnnotationFillOpacity(int index, double opacity) =>
        !double.IsFinite(opacity) ? AnnotationUnchanged(index) : EditAnnotation(index, annotation => annotation.Kind is StudioAnnotationKinds.Text or StudioAnnotationKinds.Pointer or StudioAnnotationKinds.Line
            ? annotation with { FillOpacity = Math.Clamp(opacity, 0, 1) }
            : annotation);

    /// <summary>How opaque an image or a video is, 0 to 1. Fully opaque is stored as no value. Other kinds are left as they are.</summary>
    public StudioAnnotationEditResult SetAnnotationMediaOpacity(int index, double opacity) =>
        !double.IsFinite(opacity) ? AnnotationUnchanged(index) : EditAnnotation(index, annotation => StudioAnnotationKinds.IsMedia(annotation.Kind)
            ? annotation with { MediaOpacity = Math.Clamp(opacity, 0, 1) is var clamped && clamped < 1 ? clamped : null }
            : annotation);

    /// <summary>
    /// The second of its file a video starts playing at, kept at least <see cref="MinimumAnnotationDuration"/>
    /// before the file ends. The start of the file is stored as no value. Other kinds, and a video
    /// whose file is not registered, are left as they are.
    /// </summary>
    public StudioAnnotationEditResult SetAnnotationMediaStart(int index, double seconds)
    {
        if (!double.IsFinite(seconds) || GetVideoSource(index)?.PlayableDuration is not { } duration)
        {
            return AnnotationUnchanged(index);
        }

        var latest = Math.Max(0, duration - MinimumAnnotationDuration);
        var start = Math.Clamp(seconds, 0, latest);
        return EditAnnotation(index, annotation => annotation with { MediaStart = start > 0 ? start : null });
    }

    /// <summary>Whether a video plays again from its start when it ends (true) or holds its last frame (false). Other kinds are left as they are.</summary>
    public StudioAnnotationEditResult SetAnnotationMediaLoop(int index, bool loops) =>
        EditAnnotation(index, annotation => annotation.Kind == StudioAnnotationKinds.Video
            ? annotation with { MediaLoop = loops }
            : annotation);

    /// <summary>The seconds an annotation fades in over from its start, 0 to 3, with 0 for none. A redaction never fades and is left as it is.</summary>
    public StudioAnnotationEditResult SetAnnotationFadeIn(int index, double seconds) =>
        !double.IsFinite(seconds) ? AnnotationUnchanged(index) : EditAnnotation(index, annotation => annotation.Kind == StudioAnnotationKinds.Redact
            ? annotation
            : annotation with { FadeIn = StudioAnnotationFade.Clamp(seconds) });

    /// <summary>The seconds an annotation fades out over before its end, 0 to 3, with 0 for none. A redaction never fades and is left as it is.</summary>
    public StudioAnnotationEditResult SetAnnotationFadeOut(int index, double seconds) =>
        !double.IsFinite(seconds) ? AnnotationUnchanged(index) : EditAnnotation(index, annotation => annotation.Kind == StudioAnnotationKinds.Redact
            ? annotation
            : annotation with { FadeOut = StudioAnnotationFade.Clamp(seconds) });

    /// <summary>The look of a pointer: an arrow, a hand or a text cursor. Other kinds are left as they are.</summary>
    public StudioAnnotationEditResult SetAnnotationPointerStyle(int index, StudioPointerStyle style) =>
        !Enum.IsDefined(style) ? AnnotationUnchanged(index) : EditAnnotation(index, annotation => annotation.Kind == StudioAnnotationKinds.Pointer
            ? annotation with { PointerStyle = style }
            : annotation);

    /// <summary>
    /// Makes a text box a callout, or a callout a text box, leaving its text, colors and turn as they
    /// are and its box where it is in the picture at <paramref name="sampleTime"/>. A callout is given
    /// <paramref name="shape"/>, or keeps the one it has when that is null, as one edit like any other.
    /// </summary>
    public StudioAnnotationEditResult SetAnnotationKind(int index, string kind, StudioEvents? events, double sampleTime, StudioCalloutShape? shape = null)
    {
        ArgumentNullException.ThrowIfNull(kind);
        if (!HasAnnotation(index) || kind is not (StudioAnnotationKinds.Text or StudioAnnotationKinds.Callout)
            || (shape is { } given && !Enum.IsDefined(given)))
        {
            return AnnotationUnchanged(index);
        }

        var canvas = StudioCanvasMath.NaturalSize(Project);
        var frame = StudioLayoutResolver.Resolve(Project, events, Math.Clamp(sampleTime, 0, SourceDuration), canvas.Width, canvas.Height);
        return EditAnnotation(index, annotation => annotation.Kind is StudioAnnotationKinds.Text or StudioAnnotationKinds.Callout
            ? StudioAnnotationGeometry.GetKindChanged(annotation, kind, frame, canvas.Width, canvas.Height, shape)
            : annotation);
    }

    /// <summary>How round the corners of a rectangle are, as a share of the canvas's short side.</summary>
    public StudioAnnotationEditResult SetAnnotationCornerRadius(int index, double radius) =>
        !double.IsFinite(radius) ? AnnotationUnchanged(index) : EditAnnotation(index, annotation => annotation with
        {
            CornerRadius = Math.Clamp(radius, 0, 0.5),
        });

    /// <summary>A star's points and pointiness, or a polygon's sides, kept in range. Points and sides are rounded where they are drawn.</summary>
    public StudioAnnotationEditResult SetAnnotationShapeOptions(int index, double? starPoints, double? starInnerRatio, double? polygonSides) =>
        EditAnnotation(index, annotation => annotation.Kind switch
        {
            StudioAnnotationKinds.Star => annotation with
            {
                StarPoints = starPoints is { } points && double.IsFinite(points)
                    ? Math.Clamp(points, ShapeOptions.MinimumStarPoints, ShapeOptions.MaximumStarPoints)
                    : annotation.StarPoints,
                StarInnerRatio = starInnerRatio is { } ratio && double.IsFinite(ratio)
                    ? ShapeOptions.ClampStarInnerRatio(ratio)
                    : annotation.StarInnerRatio,
            },
            StudioAnnotationKinds.Polygon => annotation with
            {
                PolygonSides = polygonSides is { } sides && double.IsFinite(sides)
                    ? Math.Clamp(sides, ShapeOptions.MinimumPolygonSides, ShapeOptions.MaximumPolygonSides)
                    : annotation.PolygonSides,
            },
            _ => annotation,
        });

    /// <summary>The size of a rectangle, an ellipse or a redaction, as shares of the picture, around its middle.</summary>
    public StudioAnnotationEditResult SetAnnotationSize(int index, double width, double height) =>
        !double.IsFinite(width) || !double.IsFinite(height) ? AnnotationUnchanged(index) : EditAnnotation(index, annotation => annotation with
        {
            Width = Math.Clamp(width, MinimumAreaSize, 1),
            Height = Math.Clamp(height, MinimumAreaSize, 1),
        });

    /// <summary>Sets an emoji's emoji, as one undo step of its own.</summary>
    public StudioAnnotationEditResult SetAnnotationEmoji(int index, string emoji)
    {
        ArgumentNullException.ThrowIfNull(emoji);
        EndAnnotationTyping();
        return StudioAnnotationGeometry.IsBlank(emoji) ? AnnotationUnchanged(index) : EditAnnotation(index, annotation => annotation with { Text = emoji });
    }

    /// <summary>Small, medium, or large: the size of an annotation before its scale.</summary>
    public StudioAnnotationEditResult SetAnnotationSize(int index, StudioAnnotationSize size) =>
        !Enum.IsDefined(size) ? AnnotationUnchanged(index) : EditAnnotation(index, annotation => annotation with { Size = size });

    /// <summary>Whether an emoji has a drop shadow under it.</summary>
    public StudioAnnotationEditResult SetAnnotationShadow(int index, bool hasShadow) =>
        EditAnnotation(index, annotation => annotation with { Shadow = hasShadow });

    /// <summary>How a redaction hides what is under it.</summary>
    public StudioAnnotationEditResult SetAnnotationRedactStyle(int index, StudioRedactStyle style) =>
        EditAnnotation(index, annotation => annotation with { RedactStyle = style });

    /// <summary>How strongly a blurred or pixelated redaction hides what is under it.</summary>
    public StudioAnnotationEditResult SetAnnotationRedactLevel(int index, StudioRedactLevel level) =>
        EditAnnotation(index, annotation => annotation with { RedactLevel = level });

    private StudioAnnotationEditResult SetAnnotationColor(int index, int part, string color, Func<StudioAnnotation, string, StudioAnnotation> apply)
    {
        if (!HasAnnotation(index) || StudioAnnotationGeometry.GetCustomColor(color) is not { } value)
        {
            return AnnotationUnchanged(index);
        }

        // The color it already has: a picker that says what it shows must not turn a style into a custom color.
        var annotation = Project.Overlays.Annotations[index];
        var effective = StudioAnnotationGeometry.GetEffectiveColors(annotation);
        var current = part switch
        {
            // Picking even the first stop as a solid must remove the gradient.
            0 when annotation.StrokeGradient is not null || (annotation.Style.Preset() is not null
                && StudioAnnotationKinds.CanUseStrokeGradient(annotation.Kind) && StudioAnnotationGeometry.GetCustomColor(annotation.Fill) is null) => null,
            2 when annotation.FillGradient is not null => null,
            0 => effective.Fill,
            1 => effective.Text,
            2 => StudioAnnotationGeometry.GetCustomColor(annotation.ShapeFill),
            _ => annotation.ResolvedSpotlightColor,
        };
        if (value == current)
        {
            return AnnotationUnchanged(index);
        }

        var after = apply(annotation, value);
        var marker = (index * 4) + part;
        StudioProject Changed(StudioProject project)
        {
            var list = (StudioAnnotation[])project.Overlays.Annotations.Clone();
            list[index] = after;
            return WithAnnotations(project, list);
        }

        if (_choosingColorInAnnotation == marker)
        {
            Project = Changed(Project);
        }
        else
        {
            Mutate(Changed);
        }

        _choosingColorInAnnotation = marker;
        return new StudioAnnotationEditResult(true, index);
    }

    /// <summary>The shape of a spotlight's opening. Other kinds are left as they are.</summary>
    public StudioAnnotationEditResult SetAnnotationSpotlightShape(int index, StudioSpotlightShape shape) =>
        !Enum.IsDefined(shape) ? AnnotationUnchanged(index) : EditAnnotation(index, annotation => annotation.Kind == StudioAnnotationKinds.Spotlight
            ? annotation with { SpotlightShape = shape }
            : annotation);

    /// <summary>
    /// A spotlight's tint, as <c>#RRGGBB</c>, with colors chosen one after another as one undo step
    /// like <see cref="SetAnnotationFill"/>. Black is stored as no value. Other kinds are left as they are.
    /// </summary>
    public StudioAnnotationEditResult SetAnnotationSpotlightColor(int index, string color)
    {
        ArgumentNullException.ThrowIfNull(color);
        return HasAnnotation(index) && Project.Overlays.Annotations[index].Kind == StudioAnnotationKinds.Spotlight
            ? SetAnnotationColor(index, 3, color, static (annotation, value) => annotation with
            {
                SpotlightColor = value == StudioAnnotation.DefaultSpotlightColor ? null : value,
            })
            : AnnotationUnchanged(index);
    }

    /// <summary>How opaque a spotlight's tint is, 0 to 1. The default is stored as no value. Other kinds are left as they are.</summary>
    public StudioAnnotationEditResult SetAnnotationSpotlightOpacity(int index, double opacity) =>
        !double.IsFinite(opacity) ? AnnotationUnchanged(index) : EditAnnotation(index, annotation => annotation.Kind == StudioAnnotationKinds.Spotlight
            ? annotation with
            {
                SpotlightOpacity = Math.Clamp(opacity, 0, 1) is var clamped && clamped == StudioAnnotation.DefaultSpotlightOpacity ? null : clamped,
            }
            : annotation);

    /// <summary>Whether a spotlight tints the background too. On is stored as no value. Other kinds are left as they are.</summary>
    public StudioAnnotationEditResult SetAnnotationSpotlightIncludeBackground(int index, bool includesBackground) =>
        EditAnnotation(index, annotation => annotation.Kind == StudioAnnotationKinds.Spotlight
            ? annotation with { SpotlightIncludeBackground = includesBackground ? null : false }
            : annotation);

    /// <summary>A color has been chosen: the next one is another undo step.</summary>
    public void EndAnnotationColorChoice() => _choosingColorInAnnotation = null;

    /// <summary>What the size of an annotation is multiplied by.</summary>
    public StudioAnnotationEditResult SetAnnotationScale(int index, double scale) =>
        !double.IsFinite(scale) ? AnnotationUnchanged(index) : EditAnnotation(index, annotation => annotation with
        {
            Scale = Math.Clamp(scale, StudioAnnotationGeometry.MinimumScale, StudioAnnotationGeometry.MaximumScale),
        });

    public StudioAnnotationEditResult SetAnnotationLens(int index, double? zoom = null, double? diameter = null, bool? glassOptics = null)
    {
        if (!HasAnnotation(index) || Project.Overlays.Annotations[index].Kind != StudioAnnotationKinds.Magnify
            || !double.IsFinite(zoom ?? 1) || !double.IsFinite(diameter ?? 1)) return AnnotationUnchanged(index);
        return EditAnnotation(index, annotation => annotation with
        {
            Zoom = zoom.HasValue ? Math.Clamp(zoom.Value, MagnifyLens.MinimumZoom, MagnifyLens.MaximumZoom) : annotation.Zoom,
            Diameter = diameter.HasValue ? Math.Clamp(diameter.Value, StudioAnnotation.MinimumLensDiameter, 1) : annotation.Diameter,
            GlassOptics = glassOptics ?? annotation.GlassOptics,
        });
    }

    public StudioAnnotationEditResult SetAnnotationArrowBend(int index, double bend) =>
        !double.IsFinite(bend) ? AnnotationUnchanged(index) : EditAnnotation(index, annotation =>
            annotation.Kind == StudioAnnotationKinds.Arrow ? annotation with { ArrowBend = Math.Clamp(bend, -1, 1) } : annotation);

    public StudioAnnotationEditResult SetAnnotationRotation(int index, double rotation) =>
        !double.IsFinite(rotation) ? AnnotationUnchanged(index) : EditAnnotation(index, annotation => annotation.Kind == StudioAnnotationKinds.Spotlight
            ? annotation
            : annotation with { Rotation = StudioAnnotationGeometry.NormalizeRotation(rotation) });

    /// <summary>Where a drag on the preview leaves an annotation.</summary>
    public StudioAnnotationEditResult MoveAnnotation(int index, StudioAnnotationMove move) =>
        EditAnnotation(index, annotation => annotation with
        {
            X = move.X,
            Y = move.Y,
            OffsetX = move.OffsetX,
            OffsetY = move.OffsetY,
            Width = move.Width ?? annotation.Width,
            Height = move.Height ?? annotation.Height,
            Scale = move.Scale ?? annotation.Scale,
            Rotation = move.Rotation ?? annotation.Rotation,
            ArrowBend = move.ArrowBend ?? annotation.ArrowBend,
            Diameter = move.Diameter ?? annotation.Diameter,
        });

    /// <summary>
    /// What an annotation is fixed to. It stays where it is in the picture at <paramref name="sourceTime"/>
    /// where it can: a point out of view, or a screen the frame does not have, leaves its numbers.
    /// </summary>
    public StudioAnnotationEditResult SetAnnotationAttach(int index, StudioAnnotationAttach attach, double sourceTime, StudioEvents? events)
    {
        var canvas = StudioCanvasMath.NaturalSize(Project);
        var frame = StudioLayoutResolver.Resolve(Project, events, sourceTime, canvas.Width, canvas.Height);
        return EditAnnotation(index, annotation =>
        {
            if (StudioAnnotationKinds.IsArea(annotation.Kind))
            {
                var area = StudioAnnotationGeometry.GetAreaWhenAttached(annotation, attach, frame, canvas.Width, canvas.Height);
                return annotation with { Attach = attach, X = area.X, Y = area.Y, Width = area.Width, Height = area.Height };
            }

            var point = StudioAnnotationGeometry.GetPointWhenAttached(annotation, attach, frame, canvas.Width, canvas.Height);
            return annotation with { Attach = attach, X = point.X, Y = point.Y };
        });
    }

    /// <summary>Moves what an annotation points at, or the center of a text box, in normalized numbers.</summary>
    public StudioAnnotationEditResult SetAnnotationPoint(int index, double x, double y) =>
        !double.IsFinite(x) || !double.IsFinite(y) ? AnnotationUnchanged(index) : EditAnnotation(index, annotation => annotation with
        {
            X = Math.Clamp(x, 0, 1),
            Y = Math.Clamp(y, 0, 1),
        });

    /// <summary>Moves an arrow's tail or a callout's box, in short sides of the canvas from what it points at.</summary>
    public StudioAnnotationEditResult SetAnnotationOffset(int index, double offsetX, double offsetY) =>
        !double.IsFinite(offsetX) || !double.IsFinite(offsetY) ? AnnotationUnchanged(index) : EditAnnotation(index, annotation => annotation with
        {
            OffsetX = Math.Clamp(offsetX, -1, 1),
            OffsetY = Math.Clamp(offsetY, -1, 1),
        });

    /// <summary>Moves an annotation one place up (1) or down (-1) in the drawing order. Nothing past either end.</summary>
    public StudioAnnotationEditResult MoveAnnotationLayer(int index, int places)
    {
        if (!HasAnnotation(index))
        {
            return new StudioAnnotationEditResult(false, null);
        }

        if (StudioAnnotationGeometry.LayerNeighbor(Project.Overlays.Annotations, index, places) is not { } target)
        {
            return new StudioAnnotationEditResult(false, index);
        }

        Mutate(project =>
        {
            var list = (StudioAnnotation[])project.Overlays.Annotations.Clone();
            (list[index], list[target]) = (list[target], list[index]);
            return WithAnnotations(project, list);
        });
        return new StudioAnnotationEditResult(true, target);
    }

    /// <summary>
    /// The annotation after the selected one in time, or with none selected the one at
    /// <paramref name="sourceTime"/> or the first one after it. Those that start together go by
    /// their place in the list.
    /// </summary>
    public int? GetAnnotationIndexAfter(int? selectedIndex, double sourceTime)
    {
        var order = AnnotationsInTimeOrder();
        if (selectedIndex is { } selected && HasAnnotation(selected))
        {
            var at = Array.IndexOf(order, selected);
            return at + 1 < order.Length ? order[at + 1] : null;
        }

        var annotations = Project.Overlays.Annotations;
        foreach (var index in order)
        {
            if (annotations[index].End > sourceTime)
            {
                return index;
            }
        }

        return null;
    }

    /// <summary>The annotation before the selected one in time, or with none selected the one at <paramref name="sourceTime"/> or the last one before it.</summary>
    public int? GetAnnotationIndexBefore(int? selectedIndex, double sourceTime)
    {
        var order = AnnotationsInTimeOrder();
        if (selectedIndex is { } selected && HasAnnotation(selected))
        {
            var at = Array.IndexOf(order, selected);
            return at > 0 ? order[at - 1] : null;
        }

        var annotations = Project.Overlays.Annotations;
        for (var at = order.Length - 1; at >= 0; at--)
        {
            if (annotations[order[at]].Start <= sourceTime)
            {
                return order[at];
            }
        }

        return null;
    }

    /// <summary>
    /// Where the annotation at <paramref name="index"/> of <paramref name="before"/> is in
    /// <paramref name="after"/>, for an edit that did not say, such as undo: the one with the same
    /// id, or for one without an id, which only an agent or a project file makes, the same place in
    /// a list of the same length. Null when it is gone.
    /// </summary>
    public static int? FindAnnotationFollowing(IReadOnlyList<StudioAnnotation> before, int index, IReadOnlyList<StudioAnnotation> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        if (index < 0 || index >= before.Count)
        {
            return null;
        }

        var id = before[index].Id;
        if (id.Length == 0)
        {
            return before.Count == after.Count ? index : null;
        }

        for (var at = 0; at < after.Count; at++)
        {
            if (after[at].Id == id)
            {
                return at;
            }
        }

        return null;
    }

    private bool HasAnnotation(int index) => index >= 0 && index < Project.Overlays.Annotations.Length;

    private int[] AnnotationsInTimeOrder()
    {
        var annotations = Project.Overlays.Annotations;
        return [.. Enumerable.Range(0, annotations.Length).OrderBy(index => annotations[index].Start).ThenBy(index => index)];
    }

    private StudioAnnotationEditResult AnnotationUnchanged(int index) =>
        new(false, HasAnnotation(index) ? index : null);

    private StudioAnnotationEditResult EditAnnotation(int index, Func<StudioAnnotation, StudioAnnotation> change)
    {
        if (!HasAnnotation(index))
        {
            return new StudioAnnotationEditResult(false, null);
        }

        _typingInAnnotation = null;
        _choosingColorInAnnotation = null;
        var project = Project;
        var annotations = project.Overlays.Annotations;
        var edited = change(annotations[index]);
        if (edited == annotations[index])
        {
            return new(false, index);
        }

        // Replacing one annotation cannot change the clip map. Compare the item, not two
        // serialized manifests, for every pointer sample; the gesture already owns its undo snapshot.
        var before = IsGroupingEdits ? null : EditableState;
        var list = (StudioAnnotation[])annotations.Clone();
        list[index] = edited;
        Project = WithAnnotations(project, list);
        if (before is not null)
        {
            PushUndo(before);
        }
        return new(true, index);
    }

    private static StudioProject WithAnnotations(StudioProject project, StudioAnnotation[] annotations) =>
        project with { Overlays = project.Overlays with { Annotations = annotations } };
}
