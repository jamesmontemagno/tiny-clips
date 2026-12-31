using System.Globalization;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using Windows.UI;

namespace TinyClips.App.ViewModels.Studio;

// The values behind the annotation lane, the Annotate panel of the inspector and the annotations on
// the preview. An annotation is selected in place of a zoom, a cut or a speed change, never with one.
public sealed partial class StudioViewModel
{
    private const string AnnotationActivityId = "StudioAnnotation";
    private const double AnnotationTimeStep = 0.1;

    private static readonly StudioAnnotation[] NoAnnotations = [];

    // What changes when another annotation is selected and the project stays as it is.
    private static readonly string[] AnnotationSelectionPropertyNames =
    [
        nameof(CanCopyAnnotation),
        nameof(CanPasteAnnotation),
        nameof(SelectedAnnotationIndex),
        nameof(HasSelectedAnnotation),
        nameof(IsAnnotationHintVisible),
        nameof(AnnotationSelectionTitle),
        nameof(AnnotationSelectionDetail),
        nameof(AnnotationText),
        nameof(HasAnnotationText),
        nameof(HasAnnotationStyle),
        nameof(HasAnnotationPosition),
        nameof(HasAnnotationLens),
        nameof(AnnotationLensZoom),
        nameof(AnnotationLensZoomText),
        nameof(AnnotationLensDiameter),
        nameof(AnnotationLensDiameterText),
        nameof(AnnotationGlassOptics),
        nameof(HasAnnotationSpotlight),
        nameof(AnnotationSpotlightShapeIndex),
        nameof(AnnotationSpotlightColor),
        nameof(AnnotationSpotlightOpacity),
        nameof(AnnotationSpotlightOpacityText),
        nameof(AnnotationSpotlightIncludeBackground),
        nameof(HasAnnotationOffset),
        nameof(IsAnnotationNotDrawn),
        nameof(AnnotationOffsetXTitle),
        nameof(AnnotationOffsetYTitle),
        nameof(AnnotationHandles),
        nameof(AnnotationFillTitle),
        nameof(AnnotationFillColor),
        nameof(AnnotationTextColor),
        nameof(HasAnnotationTextColor),
        nameof(HasAnnotationFillOpacity),
        nameof(AnnotationFillOpacity),
        nameof(AnnotationFillOpacityText),
        nameof(AnnotationStyleIndex),
        nameof(HasCustomAnnotationColors),
        nameof(AnnotationScale),
        nameof(AnnotationScaleText),
        nameof(AnnotationRotation),
        nameof(AnnotationRotationText),
        nameof(HasAnnotationCurve),
        nameof(AnnotationArrowBend),
        nameof(AnnotationArrowBendText),
        nameof(AnnotationAttachIndex),
        nameof(AnnotationX),
        nameof(AnnotationXText),
        nameof(AnnotationY),
        nameof(AnnotationYText),
        nameof(AnnotationOffsetX),
        nameof(AnnotationOffsetXText),
        nameof(AnnotationOffsetY),
        nameof(AnnotationOffsetYText),
        nameof(AnnotationStartText),
        nameof(AnnotationStartAccessibleName),
        nameof(AnnotationEndText),
        nameof(AnnotationEndAccessibleName),
        nameof(CanBringAnnotationForward),
        nameof(CanSendAnnotationBack),
        nameof(HasAnnotationColor),
        nameof(HasAnnotationScale),
        nameof(AnnotationScaleTitle),
        nameof(HasAnnotationShape),
        nameof(HasAnnotationShapeFill),
        nameof(HasAnnotationStar),
        nameof(HasAnnotationPolygon),
        nameof(AnnotationStarPoints),
        nameof(AnnotationStarPointsText),
        nameof(AnnotationStarInnerRatio),
        nameof(AnnotationStarInnerRatioText),
        nameof(AnnotationPolygonSides),
        nameof(AnnotationPolygonSidesText),
        nameof(HasAnnotationArea),
        nameof(HasAnnotationImage),
        nameof(HasAnnotationVideo),
        nameof(HasAnnotationMedia),
        nameof(HasNonMediaAnnotationArea),
        nameof(AnnotationWidthMaximum),
        nameof(AnnotationMediaOpacity),
        nameof(AnnotationMediaOpacityText),
        nameof(AnnotationMediaStartPosition),
        nameof(AnnotationMediaStartText),
        nameof(AnnotationMediaLoopIndex),
        nameof(HasAnnotationCornerRadius),
        nameof(HasAnnotationRedaction),
        nameof(HasAnnotationFade),
        nameof(AnnotationHasAnyFade),
        nameof(AnnotationFadeInEnabled),
        nameof(AnnotationFadeIn),
        nameof(AnnotationFadeInText),
        nameof(AnnotationFadeOutEnabled),
        nameof(AnnotationFadeOut),
        nameof(AnnotationFadeOutText),
        nameof(HasAnnotationRedactLevel),
        nameof(AnnotationChipGlyph),
        nameof(AnnotationShapeFilled),
        nameof(AnnotationShapeFillColor),
        nameof(AnnotationShapeFillOpacity),
        nameof(AnnotationShapeFillOpacityText),
        nameof(AnnotationCornerRadius),
        nameof(AnnotationCornerRadiusText),
        nameof(AnnotationWidth),
        nameof(AnnotationWidthText),
        nameof(AnnotationHeight),
        nameof(AnnotationHeightText),
        nameof(AnnotationRedactStyleIndex),
        nameof(AnnotationRedactLevelIndex),
        nameof(HasAnnotationEmoji),
        nameof(HasAnnotationPointer),
        nameof(HasAnnotationShadow),
        nameof(HasAnnotationStyleChips),
        nameof(AnnotationPointerStyleIndex),
        nameof(AnnotationCalloutStyleIndex),
        nameof(AnnotationFillOpacityTitle),
        nameof(AnnotationTextColorTitle),
        nameof(AnnotationEmoji),
        nameof(AnnotationShadow),
        nameof(AnnotationSizeIndex),
    ];

    private bool _couldSelectPreviousAnnotation;
    private bool _couldSelectNextAnnotation;

    public event EventHandler? AddImageOverlayRequested;

    public event EventHandler? AddVideoOverlayRequested;

    public void RequestAddImageOverlay()
    {
        if (IsEditable && CanAddAnnotation)
        {
            AddImageOverlayRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    public void RequestAddVideoOverlay()
    {
        if (IsEditable && CanAddAnnotation)
        {
            AddVideoOverlayRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    public Task AddImageOverlayAsync(string sourcePath, CancellationToken cancellationToken = default) =>
        AddMediaOverlayAsync(
            StudioAnnotationKinds.Image,
            directory => StudioAnnotationImageImporter.Import(sourcePath, directory),
            cancellationToken);

    /// <summary>Copies a video into the project and shows it, muted, from the playhead (section 6.10).</summary>
    public Task AddVideoOverlayAsync(string sourcePath, CancellationToken cancellationToken = default) =>
        AddMediaOverlayAsync(
            StudioAnnotationKinds.Video,
            directory => StudioAnnotationVideoImporter.Import(sourcePath, directory, cancellationToken),
            cancellationToken);

    private async Task AddMediaOverlayAsync(string kind, Func<string, StudioOverlaySource> import, CancellationToken cancellationToken)
    {
        if (!IsEditable || !CanAddAnnotation) return;
        var isVideo = kind == StudioAnnotationKinds.Video;
        try
        {
            var directory = _store.GetPaths(ProjectId).ProjectDirectory;
            var source = await Task.Run(() => import(directory), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsEditable)
            {
                ShowError(isVideo ? AppText.Get("HandoffVideoLocked") : AppText.Get("HandoffImageLocked"));
                return;
            }

            var result = await _session.AddMediaAnnotationAtPlayheadAsync(source, cancellationToken);
            if (result.Changed)
            {
                Announce(AppText.Format("DetailVMAnnotationAdded", AnnotationKindName(kind)), AnnotationActivityId, StudioAnnouncementKind.Completed);
            }
            else
            {
                ShowError(AppText.Get("DetailVMAnnotationNoRoom"));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or System.Security.SecurityException or StudioProjectInvalidException
            or InvalidOperationException)
        {
            ShowError(isVideo ? AppText.Format("HandoffVideoAdd", ex.Message) : AppText.Format("HandoffImageAdd", ex.Message));
        }
    }

    /// <summary>The selected clip's annotations, in project order.</summary>
    public IReadOnlyList<StudioAnnotation> Annotations => Project?.Overlays.Annotations ?? NoAnnotations;

    public int? SelectedAnnotationIndex => _session.SelectedAnnotationIndex;

    public bool HasSelectedAnnotation => SelectedAnnotationIndex is not null;

    public bool CanAddAnnotation => _session.CanAddAnnotation;

    private StudioAnnotation? SelectedAnnotation => _session.SelectedAnnotation;

    public bool CanSelectPreviousAnnotation =>
        IsEditable && _session.Model?.GetAnnotationIndexBefore(SelectedAnnotationIndex, Playhead) is not null;

    public bool CanSelectNextAnnotation =>
        IsEditable && _session.Model?.GetAnnotationIndexAfter(SelectedAnnotationIndex, Playhead) is not null;

    /// <summary>"Annotation 2 of 3" for the selected one, and otherwise how many there are.</summary>
    public string AnnotationSelectionTitle
    {
        get
        {
            var count = Annotations.Count;
            if (SelectedAnnotationIndex is { } index)
            {
                return AppText.Format("DetailVMAnnotationPosition", index + 1, count);
            }

            return count == 0 ? AppText.Get("DetailVMNoAnnotations") : AppText.Count("DetailVMAnnotations", count);
        }
    }

    /// <summary>What the selected annotation is and when it shows. Empty without one.</summary>
    internal static string AnnotationKindName(string kind) => kind switch
    {
        StudioAnnotationKinds.Arrow => AppText.Get("EditorArrow"),
        StudioAnnotationKinds.Line => AppText.Get("EditorLine"),
        StudioAnnotationKinds.Pointer => AppText.Get("DetailVMMousePointer"),
        StudioAnnotationKinds.Callout => AppText.Get("ShotToolsCalloutLabel.Text"),
        StudioAnnotationKinds.Text => AppText.Get("EditorText"),
        StudioAnnotationKinds.Rectangle => AppText.Get("EditorRectangle"),
        StudioAnnotationKinds.Ellipse => AppText.Get("EditorEllipse"),
        StudioAnnotationKinds.Star => AppText.Get("EditorStar"),
        StudioAnnotationKinds.Triangle => AppText.Get("EditorTriangle"),
        StudioAnnotationKinds.Diamond => AppText.Get("EditorDiamond"),
        StudioAnnotationKinds.Polygon => AppText.Get("EditorPolygon"),
        StudioAnnotationKinds.Heart => AppText.Get("EditorHeart"),
        StudioAnnotationKinds.Checkmark => AppText.Get("EditorCheckmark"),
        StudioAnnotationKinds.XMark => AppText.Get("EditorXMark"),
        StudioAnnotationKinds.Redact => AppText.Get("OverlayUIRedaction"),
        StudioAnnotationKinds.Emoji => AppText.Get("EditorEmoji"),
        StudioAnnotationKinds.Magnify => AppText.Get("EditorMagnify"),
        StudioAnnotationKinds.Spotlight => AppText.Get("StudioSpotlight"),
        StudioAnnotationKinds.Image => AppText.Get("InspectorImageLabel.Text"),
        StudioAnnotationKinds.Video => AppText.Get("InspectorVideoLabel.Text"),
        _ => AppText.Get("DetailVMAnnotation"),
    };

    internal static string AnnotationLayerLabel(StudioAnnotation annotation)
    {
        var name = AnnotationKindName(annotation.Kind);
        if (annotation.Kind == StudioAnnotationKinds.Magnify)
        {
            return AppText.Format("DetailVMLensLabel", name, ZoomFactorText(annotation.Lens.Zoom));
        }
        if (annotation.Kind is StudioAnnotationKinds.Arrow or StudioAnnotationKinds.Line or StudioAnnotationKinds.Pointer
            || StudioAnnotationKinds.IsArea(annotation.Kind))
        {
            return name;
        }

        var words = string.Join(' ', annotation.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (words.Length == 0) return name;
        var letters = new StringInfo(words);
        var snippet = letters.LengthInTextElements > 24 ? letters.SubstringByTextElements(0, 24).TrimEnd() + "…" : words;
        return AppText.Format("AgentPrefScopeName", name, snippet);
    }

    public string AnnotationSelectionDetail => SelectedAnnotation is { } annotation
        ? AppText.Format("PickerAccessibleDetails", AnnotationLayerLabel(annotation), SecondsRangeText(annotation.Start, annotation.End))
        : string.Empty;

    public bool IsAnnotationHintVisible => Annotations.Count > 0 && !HasSelectedAnnotation;

    public string AnnotationHint => AppText.Get("DetailVMAnnotationHint");

    public bool IsAnnotationEmptyHintVisible => IsReady && Annotations.Count == 0;

    public string AnnotationEmptyHint => AppText.Get("DetailVMAnnotationEmpty");

    public string AnnotationNotDrawnNote => AppText.Get("DetailVMAnnotationNotDrawn");

    // Which controls the selected annotation has

    private bool IsSelectedKnown => StudioAnnotationKinds.IsKnown(SelectedAnnotation?.Kind);

    public bool HasAnnotationPosition => IsSelectedKnown;

    public bool HasAnnotationLens => SelectedAnnotation?.Kind == StudioAnnotationKinds.Magnify;

    /// <summary>A spotlight: its opening's shape, its tint, how dark the tint is and whether the background is tinted too.</summary>
    public bool HasAnnotationSpotlight => SelectedAnnotation?.Kind == StudioAnnotationKinds.Spotlight;

    public bool HasAnnotationStyle => IsSelectedKnown && !HasAnnotationLens && !HasAnnotationSpotlight;


    public bool IsAnnotationNotDrawn => HasSelectedAnnotation && !IsSelectedKnown;

    public bool HasAnnotationText => SelectedAnnotation?.Kind is StudioAnnotationKinds.Callout or StudioAnnotationKinds.Text;

    public bool HasAnnotationOffset => SelectedAnnotation?.Kind is StudioAnnotationKinds.Arrow or StudioAnnotationKinds.Line or StudioAnnotationKinds.Callout;

    /// <summary>A mouse pointer: its cursor, its fill and outline, its shadow and its size, and no style of its own.</summary>
    public bool HasAnnotationPointer => SelectedAnnotation?.Kind == StudioAnnotationKinds.Pointer;

    /// <summary>An emoji or a mouse pointer can have a soft shadow.</summary>
    public bool HasAnnotationShadow => SelectedAnnotation?.Kind is StudioAnnotationKinds.Emoji or StudioAnnotationKinds.Pointer;

    /// <summary>The style chips are the preset looks of a kind: a pointer has its own fill and outline instead.</summary>
    public bool HasAnnotationStyleChips => HasAnnotationColor && !HasAnnotationPointer;

    /// <summary>A rectangle, an ellipse, a star or another shape: an outline, drawn at a width.</summary>
    public bool HasAnnotationShape => StudioAnnotationKinds.IsShape(SelectedAnnotation?.Kind);

    /// <summary>A shape with an inside that can be filled. A checkmark and an X mark are only lines.</summary>
    public bool HasAnnotationShapeFill => StudioAnnotationKinds.IsFillable(SelectedAnnotation?.Kind);

    public bool HasAnnotationStar => SelectedAnnotation?.Kind == StudioAnnotationKinds.Star;

    public bool HasAnnotationPolygon => SelectedAnnotation?.Kind == StudioAnnotationKinds.Polygon;

    /// <summary>A rectangle, an ellipse or a redaction: it covers an area, which has a width and a height.</summary>
    public bool HasAnnotationArea => StudioAnnotationKinds.IsArea(SelectedAnnotation?.Kind);

    public bool HasAnnotationImage => SelectedAnnotation?.Kind == StudioAnnotationKinds.Image;

    /// <summary>A muted video overlay: an image's controls, and where its video starts and what it does at its end.</summary>
    public bool HasAnnotationVideo => SelectedAnnotation?.Kind == StudioAnnotationKinds.Video;

    /// <summary>An image or a video: a picture that keeps its shape, with an opacity, corners and a shadow.</summary>
    public bool HasAnnotationMedia => StudioAnnotationKinds.IsMedia(SelectedAnnotation?.Kind);

    public bool HasNonMediaAnnotationArea => HasAnnotationArea && !HasAnnotationMedia;

    public bool HasAnnotationCornerRadius => SelectedAnnotation?.Kind is StudioAnnotationKinds.Rectangle || HasAnnotationMedia;

    /// <summary>The selected spotlight's opening: 0 a rectangle, 1 an ellipse. -1 without a spotlight.</summary>
    public int AnnotationSpotlightShapeIndex
    {
        get => HasAnnotationSpotlight ? (int)SelectedAnnotation!.ResolvedSpotlightShape : -1;
        set
        {
            if (HasAnnotationSpotlight && value is 0 or 1 && value != AnnotationSpotlightShapeIndex && SelectedAnnotationIndex is { } index)
            {
                _session.SetAnnotationSpotlightShape(index, (StudioSpotlightShape)value);
            }

            ResyncIfDifferent(value, AnnotationSpotlightShapeIndex);
        }
    }

    /// <summary>The selected spotlight's tint.</summary>
    public Color AnnotationSpotlightColor =>
        ParseBackgroundColor(SelectedAnnotation?.ResolvedSpotlightColor ?? StudioAnnotation.DefaultSpotlightColor);

    public void SetAnnotationSpotlightColor(Color color)
    {
        if (HasAnnotationSpotlight && SelectedAnnotationIndex is { } index)
        {
            _session.SetAnnotationSpotlightColor(index, ToHex(color));
        }
    }

    /// <summary>How dark the tint is, from 0 to 1. A slider drag takes the live-edit path and is one undo step.</summary>
    public double AnnotationSpotlightOpacity
    {
        get => SelectedAnnotation?.ResolvedSpotlightOpacity ?? StudioAnnotation.DefaultSpotlightOpacity;
        set
        {
            if (HasAnnotationSpotlight && SelectedAnnotationIndex is { } index && IsRequest(value, AnnotationSpotlightOpacity))
            {
                _session.SetAnnotationSpotlightOpacity(index, value);
            }
        }
    }

    public string AnnotationSpotlightOpacityText => PercentText(AnnotationSpotlightOpacity);

    /// <summary>Whether the tint covers the whole picture, or only the screen and the camera.</summary>
    public bool AnnotationSpotlightIncludeBackground
    {
        get => SelectedAnnotation?.ResolvedSpotlightIncludeBackground ?? true;
        set
        {
            if (HasAnnotationSpotlight && SelectedAnnotationIndex is { } index && value != AnnotationSpotlightIncludeBackground)
            {
                _session.SetAnnotationSpotlightIncludeBackground(index, value);
            }

            ResyncIfDifferent(value, AnnotationSpotlightIncludeBackground);
        }
    }

    public double AnnotationWidthMaximum => MediaNormalizedHeightPerWidth is { } ratio
        ? StudioEditorModel.MediaWidthMaximum(ratio)
        : 1;

    public double AnnotationMediaOpacity
    {
        get => SelectedAnnotation?.ResolvedMediaOpacity ?? 1;
        set
        {
            if (HasAnnotationMedia && SelectedAnnotationIndex is { } index && IsRequest(value, AnnotationMediaOpacity))
            {
                _session.SetAnnotationMediaOpacity(index, value);
            }
        }
    }

    public string AnnotationMediaOpacityText => PercentText(AnnotationMediaOpacity);

    /// <summary>
    /// Where in its file the selected video starts playing, from 0 at its first frame to 1 at the
    /// latest start that still leaves some of it to play. A slider's range is fixed in the markup,
    /// and every video is long in its own way; the slider says it in seconds.
    /// </summary>
    public double AnnotationMediaStartPosition
    {
        get => AnnotationMediaStartMaximum is var maximum and > 0 ? Math.Clamp(AnnotationMediaStartSeconds / maximum, 0, 1) : 0;
        set
        {
            if (HasAnnotationVideo && SelectedAnnotationIndex is { } index && double.IsFinite(value)
                && IsRequest(value, AnnotationMediaStartPosition) && AnnotationMediaStartMaximum is var maximum and > 0)
            {
                _session.SetAnnotationMediaStart(index, Math.Clamp(value, 0, 1) * maximum);
            }
        }
    }

    public string AnnotationMediaStartText => SecondsText(AnnotationMediaStartSeconds);

    private double AnnotationMediaStartSeconds =>
        HasAnnotationVideo ? Math.Clamp(SelectedAnnotation!.ResolvedMediaStart, 0, AnnotationMediaStartMaximum) : 0;

    // The latest start that still leaves some of the video to play, as the editor clamps it.
    private double AnnotationMediaStartMaximum =>
        HasAnnotationVideo && SelectedAnnotationIndex is { } index && _session.Model?.GetVideoSource(index)?.PlayableDuration is { } duration
            ? Math.Max(0, duration - StudioEditorModel.MinimumAnnotationDuration)
            : 0;

    /// <summary>What the selected video does at the end of its file: 0 holds its last frame, 1 loops. -1 without a video.</summary>
    public int AnnotationMediaLoopIndex
    {
        get => HasAnnotationVideo ? (SelectedAnnotation!.MediaLoop ? 1 : 0) : -1;
        set
        {
            if (value is 0 or 1 && value != AnnotationMediaLoopIndex && SelectedAnnotationIndex is { } index)
            {
                _session.SetAnnotationMediaLoop(index, value == 1);
            }

            ResyncIfDifferent(value, AnnotationMediaLoopIndex);
        }
    }

    public bool HasAnnotationRedaction => SelectedAnnotation?.Kind == StudioAnnotationKinds.Redact;

    /// <summary>Every kind but a redaction, which always hides what is under it, can fade in and out (section 6.10).</summary>
    public bool HasAnnotationFade => SelectedAnnotation is { } annotation && annotation.Kind != StudioAnnotationKinds.Redact;

    /// <summary>Whether either fade is on, which is when the inspector explains how a paused preview shows it.</summary>
    public bool AnnotationHasAnyFade => AnnotationFadeInEnabled || AnnotationFadeOutEnabled;

    /// <summary>Whether the selected annotation fades in. Switched on, it takes the canvas's default length or half a second.</summary>
    public bool AnnotationFadeInEnabled
    {
        get => HasAnnotationFade && StudioAnnotationFade.Clamp(SelectedAnnotation!.FadeIn) > 0;
        set
        {
            if (HasAnnotationFade && SelectedAnnotationIndex is { } index && value != AnnotationFadeInEnabled)
            {
                _session.SetAnnotationFadeInEnabled(index, value);
            }

            ResyncIfDifferent(value, AnnotationFadeInEnabled);
        }
    }

    /// <summary>The seconds the selected annotation fades in over, as its slider shows them: 0.1 to 3.</summary>
    public double AnnotationFadeIn
    {
        get => FadeSliderValue(SelectedAnnotation?.FadeIn);
        set
        {
            if (AnnotationFadeInEnabled && SelectedAnnotationIndex is { } index && double.IsFinite(value) && IsRequest(value, AnnotationFadeIn))
            {
                _session.SetAnnotationFadeIn(index, Math.Clamp(value, StudioAnnotationFade.MinimumEditorSeconds, StudioAnnotationFade.MaximumSeconds));
            }
        }
    }

    public string AnnotationFadeInText => FadeText(SelectedAnnotation?.FadeIn);

    /// <summary>Whether the selected annotation fades out, in the same way as <see cref="AnnotationFadeInEnabled"/>.</summary>
    public bool AnnotationFadeOutEnabled
    {
        get => HasAnnotationFade && StudioAnnotationFade.Clamp(SelectedAnnotation!.FadeOut) > 0;
        set
        {
            if (HasAnnotationFade && SelectedAnnotationIndex is { } index && value != AnnotationFadeOutEnabled)
            {
                _session.SetAnnotationFadeOutEnabled(index, value);
            }

            ResyncIfDifferent(value, AnnotationFadeOutEnabled);
        }
    }

    /// <summary>The seconds the selected annotation fades out over, as its slider shows them: 0.1 to 3.</summary>
    public double AnnotationFadeOut
    {
        get => FadeSliderValue(SelectedAnnotation?.FadeOut);
        set
        {
            if (AnnotationFadeOutEnabled && SelectedAnnotationIndex is { } index && double.IsFinite(value) && IsRequest(value, AnnotationFadeOut))
            {
                _session.SetAnnotationFadeOut(index, Math.Clamp(value, StudioAnnotationFade.MinimumEditorSeconds, StudioAnnotationFade.MaximumSeconds));
            }
        }
    }

    public string AnnotationFadeOutText => FadeText(SelectedAnnotation?.FadeOut);

    // Inside the slider's range even with no fade, so the slider never coerces a value and hands it back as an edit.
    private static double FadeSliderValue(double? seconds) =>
        Math.Max(StudioAnnotationFade.MinimumEditorSeconds, StudioAnnotationFade.Clamp(seconds ?? 0));

    private static string FadeText(double? seconds) => AppText.Format("SavedStyleSeconds", StudioAnnotationFade.Clamp(seconds ?? 0));

    /// <summary>A blurred or pixelated redaction has a strength. A solid one hides all of its area.</summary>
    public bool HasAnnotationRedactLevel => HasAnnotationRedaction && SelectedAnnotation!.RedactStyle != StudioRedactStyle.Solid;

    /// <summary>An emoji: its emoji, its size and its shadow, and no colors of its own.</summary>
    public bool HasAnnotationEmoji => SelectedAnnotation?.Kind == StudioAnnotationKinds.Emoji;

    /// <summary>Media and emoji use their own colors. Blur and pixelate use what is under the redaction.</summary>
    public bool HasAnnotationColor => HasAnnotationStyle && !HasAnnotationRedactLevel && !HasAnnotationEmoji && !HasAnnotationMedia;

    /// <summary>Scale changes stroke or text size, not the dimensions of a media overlay or redaction.</summary>
    public bool HasAnnotationScale => HasAnnotationStyle && !HasAnnotationRedaction && !HasAnnotationMedia;

    public string AnnotationScaleTitle => SelectedAnnotation?.Kind switch
    {
        StudioAnnotationKinds.Line => AppText.Get("DetailVMThickness"),
        _ when HasAnnotationShape => AppText.Get("EditorControlOutlineWidthHeader.Header"),
        _ => AppText.Get("InspectorSizeLabel.Text"),
    };

    public string AnnotationRedactNote => AppText.Get("DetailVMRedactNote");

    /// <summary>What a style chip shows for the selected kind: its tool's glyph, or null for the letters of a box.</summary>
    public string? AnnotationChipGlyph => SelectedAnnotation?.Kind switch
    {
        StudioAnnotationKinds.Arrow => StudioGlyphs.AddArrow,
        StudioAnnotationKinds.Line => StudioGlyphs.AddLine,
        StudioAnnotationKinds.Rectangle => StudioGlyphs.AddRectangle,
        StudioAnnotationKinds.Ellipse => StudioGlyphs.AddEllipse,
        StudioAnnotationKinds.Redact => StudioGlyphs.AddRedaction,
        { } kind when StudioAnnotationKinds.IsShape(kind) => StudioGlyphs.AddShape,
        _ => null,
    };

    public string AnnotationOffsetXTitle => SelectedAnnotation?.Kind == StudioAnnotationKinds.Callout
        ? AppText.Get("DetailVMBoxHorizontal") : AppText.Get("DetailVMTailHorizontal");

    public string AnnotationOffsetYTitle => SelectedAnnotation?.Kind == StudioAnnotationKinds.Callout
        ? AppText.Get("DetailVMBoxVertical") : AppText.Get("DetailVMTailVertical");

    // The selected annotation

    /// <summary>What it says, with \n for a new line. The text box is kept in step in the inspector.</summary>
    public string AnnotationText
    {
        get => SelectedAnnotation?.Text ?? string.Empty;
        set
        {
            // The box hands back what it was given, with line breaks of its own: that is no edit.
            var text = value.ReplaceLineEndings("\n");
            if (SelectedAnnotationIndex is { } index && text != AnnotationText.ReplaceLineEndings("\n"))
            {
                _session.SetAnnotationText(index, text);
            }
        }
    }

    /// <summary>The text box has lost the focus: what is typed from now on is another undo step.</summary>
    public void EndAnnotationTyping() => _session.EndAnnotationTyping();

    /// <summary>The emoji the panel offers, with the names a screen reader says for them.</summary>
    private IReadOnlyList<(string Emoji, string Name)>? _emojiChoices;

    public IReadOnlyList<(string Emoji, string Name)> EmojiChoices => _emojiChoices ??=
        StudioEditorText.EmojiChoices.Select(choice => (choice.Emoji, choice.Emoji switch
        {
            "👍" => AppText.Get("DetailVMThumbsUp"),
            "👎" => AppText.Get("DetailVMThumbsDown"),
            "👏" => AppText.Get("DetailVMClap"),
            "🙌" => AppText.Get("DetailVMHands"),
            "🎉" => AppText.Get("DetailVMParty"),
            "🔥" => AppText.Get("DetailVMFire"),
            "✅" => AppText.Get("DetailVMCheck"),
            "❌" => AppText.Get("DetailVMCross"),
            "⚠️" => AppText.Get("DetailVMWarning"),
            "❗" => AppText.Get("DetailVMExclamation"),
            "❓" => AppText.Get("DetailVMQuestion"),
            "💡" => AppText.Get("DetailVMBulb"),
            "⭐" => AppText.Get("DetailVMStar"),
            "❤️" => AppText.Get("DetailVMHeart"),
            "😂" => AppText.Get("DetailVMJoy"),
            "😮" => AppText.Get("DetailVMMouth"),
            "🤔" => AppText.Get("DetailVMThinking"),
            "😎" => AppText.Get("DetailVMSunglasses"),
            "👀" => AppText.Get("DetailVMEyes"),
            "👉" => AppText.Get("DetailVMPointRight"),
            "👈" => AppText.Get("DetailVMPointLeft"),
            "👆" => AppText.Get("DetailVMPointUp"),
            "👇" => AppText.Get("DetailVMPointDown"),
            "🚀" => AppText.Get("DetailVMRocket"),
            _ => choice.Name,
        })).ToArray();

    public string MoreEmojiHint => AppText.Get("DetailVMMoreEmoji");

    /// <summary>
    /// The selected emoji's emoji, for the box it can be typed or pasted in. What is typed with no
    /// other edit in between is one undo step, as in a text box; an empty box is no edit.
    /// </summary>
    public string AnnotationEmoji
    {
        get => HasAnnotationEmoji ? SelectedAnnotation!.Text : string.Empty;
        set
        {
            var emoji = value.ReplaceLineEndings(string.Empty);
            if (HasAnnotationEmoji && SelectedAnnotationIndex is { } index && !StudioAnnotationGeometry.IsBlank(emoji) && emoji != AnnotationEmoji)
            {
                _session.SetAnnotationText(index, emoji);
            }
        }
    }

    /// <summary>Puts one of <see cref="EmojiChoices"/> on the selected emoji, as one undo step.</summary>
    public void SetAnnotationEmoji(string emoji)
    {
        if (HasAnnotationEmoji && SelectedAnnotationIndex is { } index)
        {
            _session.SetAnnotationEmoji(index, emoji);
        }
    }

    public double AnnotationLensZoom
    {
        get => SelectedAnnotation?.Lens.Zoom ?? TinyClips.Core.Editing.MagnifyLens.Default.Zoom;
        set
        {
            if (HasAnnotationLens && SelectedAnnotationIndex is { } index && IsRequest(value, AnnotationLensZoom))
                _session.SetAnnotationLens(index, zoom: value);
        }
    }

    public string AnnotationLensZoomText => ZoomFactorText(AnnotationLensZoom);

    public double AnnotationLensDiameter
    {
        get => SelectedAnnotation?.LensDiameter ?? TinyClips.Core.Editing.MagnifyLens.DefaultSizePercent / 100;
        set
        {
            if (HasAnnotationLens && SelectedAnnotationIndex is { } index && IsRequest(value, AnnotationLensDiameter))
                _session.SetAnnotationLens(index, diameter: value);
        }
    }

    public string AnnotationLensDiameterText => PercentText(AnnotationLensDiameter);

    public bool AnnotationGlassOptics
    {
        get => SelectedAnnotation?.Lens.GlassOptics ?? true;
        set
        {
            if (HasAnnotationLens && SelectedAnnotationIndex is { } index && value != AnnotationGlassOptics)
                _session.SetAnnotationLens(index, glassOptics: value);
            ResyncIfDifferent(value, AnnotationGlassOptics);
        }
    }

    /// <summary>Whether the selected emoji, mouse pointer, or image overlay has a soft shadow under it.</summary>
    public bool AnnotationShadow
    {
        get => SelectedAnnotation?.Shadow ?? false;
        set
        {
            if (SelectedAnnotationIndex is { } index && value != AnnotationShadow)
            {
                _session.SetAnnotationShadow(index, value);
            }

            ResyncIfDifferent(value, AnnotationShadow);
        }
    }

    /// <summary>Small, Medium or Large, or -1 with none selected.</summary>
    public int AnnotationSizeIndex
    {
        get => SelectedAnnotation is { } annotation && Enum.IsDefined(annotation.Size) ? (int)annotation.Size : -1;
        set
        {
            if (value >= 0 && value != AnnotationSizeIndex && SelectedAnnotationIndex is { } index && Enum.IsDefined((StudioAnnotationSize)value))
            {
                _session.SetAnnotationSize(index, (StudioAnnotationSize)value);
            }

            ResyncIfDifferent(value, AnnotationSizeIndex);
        }
    }

    /// <summary>The selected mouse pointer's cursor: 0 an arrow, 1 a hand, 2 a text cursor. -1 for another kind.</summary>
    public int AnnotationPointerStyleIndex
    {
        get => SelectedAnnotation is { Kind: StudioAnnotationKinds.Pointer } annotation ? (int)annotation.PointerStyle : -1;
        set
        {
            if (value >= 0 && HasAnnotationPointer && value != AnnotationPointerStyleIndex && SelectedAnnotationIndex is { } index && Enum.IsDefined((StudioPointerStyle)value))
            {
                _session.SetAnnotationPointerStyle(index, (StudioPointerStyle)value);
            }

            ResyncIfDifferent(value, AnnotationPointerStyleIndex);
        }
    }

    /// <summary>
    /// What a text box has: 0 no callout, only its text, and 1 to 3 a callout, with a tail to what it is about,
    /// in the shape of a rectangle, an oval or a thought bubble. Either is a box of text, and the other one
    /// is a choice of how it is drawn. -1 for another kind.
    /// </summary>
    public int AnnotationCalloutStyleIndex
    {
        get => SelectedAnnotation switch
        {
            { Kind: StudioAnnotationKinds.Text } => 0,
            { Kind: StudioAnnotationKinds.Callout } annotation => 1 + (Enum.IsDefined(annotation.CalloutShape) ? (int)annotation.CalloutShape : 0),
            _ => -1,
        };
        set
        {
            if (value is >= 0 and <= 3 && HasAnnotationText && value != AnnotationCalloutStyleIndex && SelectedAnnotationIndex is { } index)
            {
                _session.SetAnnotationKind(index,
                    value == 0 ? StudioAnnotationKinds.Text : StudioAnnotationKinds.Callout,
                    value == 0 ? null : (StudioCalloutShape)(value - 1));
            }

            ResyncIfDifferent(value, AnnotationCalloutStyleIndex);
        }
    }

    /// <summary>The selected annotation's style, or -1 with none selected.</summary>
    public int AnnotationStyleIndex => SelectedAnnotation is { } annotation ? (int)annotation.Style : -1;

    /// <summary>What is on the picture at the playhead, for the preview to let a pointer take hold of.</summary>
    public IReadOnlyList<StudioAnnotationHandle> AnnotationHandles => _session.GetAnnotationHandles(CanvasWidth, CanvasHeight);

    private void RaiseAnnotationSliderChanges(StudioAnnotation before, StudioAnnotation after)
    {
        var handlesChanged = false;
        void Notify(bool changed, string value, string text, bool affectsHandles = true)
        {
            if (!changed) return;
            OnPropertyChanged(value);
            OnPropertyChanged(text);
            handlesChanged |= affectsHandles;
        }

        Notify(before.Scale != after.Scale, nameof(AnnotationScale), nameof(AnnotationScaleText));
        Notify(before.Rotation != after.Rotation, nameof(AnnotationRotation), nameof(AnnotationRotationText));
        Notify(before.ArrowBend != after.ArrowBend, nameof(AnnotationArrowBend), nameof(AnnotationArrowBendText));
        Notify(before.Width != after.Width, nameof(AnnotationWidth), nameof(AnnotationWidthText));
        Notify(before.Height != after.Height, nameof(AnnotationHeight), nameof(AnnotationHeightText));
        Notify(before.X != after.X, nameof(AnnotationX), nameof(AnnotationXText));
        Notify(before.Y != after.Y, nameof(AnnotationY), nameof(AnnotationYText));
        Notify(before.OffsetX != after.OffsetX, nameof(AnnotationOffsetX), nameof(AnnotationOffsetXText));
        Notify(before.OffsetY != after.OffsetY, nameof(AnnotationOffsetY), nameof(AnnotationOffsetYText));
        Notify(before.Diameter != after.Diameter, nameof(AnnotationLensDiameter), nameof(AnnotationLensDiameterText));
        Notify(before.CornerRadius != after.CornerRadius, nameof(AnnotationCornerRadius), nameof(AnnotationCornerRadiusText));
        Notify(before.Zoom != after.Zoom, nameof(AnnotationLensZoom), nameof(AnnotationLensZoomText), false);
        Notify(before.ShapeFillOpacity != after.ShapeFillOpacity, nameof(AnnotationShapeFillOpacity), nameof(AnnotationShapeFillOpacityText), false);
        Notify(before.FillOpacity != after.FillOpacity, nameof(AnnotationFillOpacity), nameof(AnnotationFillOpacityText), false);
        Notify(before.StarPoints != after.StarPoints, nameof(AnnotationStarPoints), nameof(AnnotationStarPointsText), false);
        Notify(before.StarInnerRatio != after.StarInnerRatio, nameof(AnnotationStarInnerRatio), nameof(AnnotationStarInnerRatioText), false);
        Notify(before.PolygonSides != after.PolygonSides, nameof(AnnotationPolygonSides), nameof(AnnotationPolygonSidesText), false);
        Notify(before.MediaOpacity != after.MediaOpacity, nameof(AnnotationMediaOpacity), nameof(AnnotationMediaOpacityText), false);
        Notify(before.MediaStart != after.MediaStart, nameof(AnnotationMediaStartPosition), nameof(AnnotationMediaStartText), false);
        Notify(before.FadeIn != after.FadeIn, nameof(AnnotationFadeIn), nameof(AnnotationFadeInText), false);
        Notify(before.FadeOut != after.FadeOut, nameof(AnnotationFadeOut), nameof(AnnotationFadeOutText), false);
        Notify(before.SpotlightOpacity != after.SpotlightOpacity, nameof(AnnotationSpotlightOpacity), nameof(AnnotationSpotlightOpacityText), false);
        if (handlesChanged) OnPropertyChanged(nameof(AnnotationHandles));
    }

    /// <summary>Selects an annotation pressed on the preview, and hands back what it is before it is dragged.</summary>
    public StudioAnnotation? BeginAnnotationDrag(int index)
    {
        SelectAnnotation(index);
        return SelectedAnnotation;
    }

    /// <summary>Where a drag on the preview leaves an annotation. See <see cref="StudioEditorSession.DragAnnotation"/>.</summary>
    public StudioAnnotationMove? DragAnnotation(int index, StudioAnnotation start, StudioAnnotationPart part, double byX, double byY, StudioPoint? drawnBoxCenter = null, bool keepsSidesEqual = false) =>
        _session.DragAnnotation(index, start, part, byX, byY, drawnBoxCenter, CanvasWidth, CanvasHeight, keepsSidesEqual);

    /// <summary>A color has been chosen: the next one is another undo step.</summary>
    public void EndAnnotationColorChoice() => _session.EndAnnotationColorChoice();

    /// <summary>The look to start from. Choosing one takes back the colors chosen by hand.</summary>
    public void SetAnnotationStyle(StudioAnnotationStyle style)
    {
        if (SelectedAnnotationIndex is { } index)
        {
            _session.SetAnnotationStyle(index, style);
        }
    }

    public string AnnotationFillTitle => SelectedAnnotation?.Kind switch
    {
        StudioAnnotationKinds.Arrow or StudioAnnotationKinds.Line or StudioAnnotationKinds.Redact => AppText.Get("InspectorColorLabel.Text"),
        { } kind when StudioAnnotationKinds.IsShape(kind) => AppText.Get("DetailVMOutline"),
        _ => AppText.Get("EditorControlFillText.Text"),
    };

    /// <summary>A text box has text in its color. A mouse pointer has an outline.</summary>
    public bool HasAnnotationTextColor => SelectedAnnotation?.Kind is StudioAnnotationKinds.Callout or StudioAnnotationKinds.Text or StudioAnnotationKinds.Pointer;

    public string AnnotationTextColorTitle => HasAnnotationPointer
        ? AppText.Get("DetailVMOutline") : AppText.Get("EditorControlTextColorText.Text");

    /// <summary>A text box's fill can be see-through, and a mouse pointer or a line can fade as a whole.</summary>
    public bool HasAnnotationFillOpacity => SelectedAnnotation?.Kind is StudioAnnotationKinds.Text or StudioAnnotationKinds.Pointer or StudioAnnotationKinds.Line;

    /// <summary>What the opacity is of: a text box's fill, with its text kept opaque, or the whole of a pointer or a line.</summary>
    public string AnnotationFillOpacityTitle => SelectedAnnotation?.Kind == StudioAnnotationKinds.Text
        ? AppText.Get("InspectorAnnotationShapeFillOpacitySlider.Title") : AppText.Get("InspectorAnnotationMediaOpacitySlider.Title");

    /// <summary>How opaque the selected text box's fill, or the whole of the selected pointer or line, is: 0 to 1.</summary>
    public double AnnotationFillOpacity
    {
        get => SelectedAnnotation?.ResolvedFillOpacity ?? 1;
        set
        {
            if (HasAnnotationFillOpacity && SelectedAnnotationIndex is { } index && IsRequest(value, AnnotationFillOpacity))
            {
                _session.SetAnnotationFillOpacity(index, value);
            }
        }
    }

    public string AnnotationFillOpacityText => PercentText(AnnotationFillOpacity);

    /// <summary>Whether the selected annotation has a color chosen by hand, so that no style is what it looks like.</summary>
    public bool HasCustomAnnotationColors =>
        SelectedAnnotation is { } annotation
        && (annotation.StrokeGradient is not null || StudioAnnotationGeometry.GetCustomColor(annotation.Fill) is not null
            || StudioAnnotationGeometry.GetCustomColor(annotation.TextColor) is not null);

    internal bool CanEditStrokeGradient => StudioAnnotationKinds.CanUseStrokeGradient(SelectedAnnotation?.Kind);
    internal AnnotationGradient? AnnotationStrokeGradient => SelectedAnnotation?.StrokeGradient;
    internal AnnotationGradient? AnnotationFillGradient => SelectedAnnotation?.FillGradient;
    internal StrokeGradient? AnnotationStrokePreset => SelectedAnnotation is { } annotation
        && StudioAnnotationGeometry.GetCustomColor(annotation.Fill) is null ? annotation.Style.Preset() : null;

    public void SetAnnotationStrokeGradient(AnnotationGradient gradient)
    {
        if (SelectedAnnotationIndex is { } index) _session.SetAnnotationStrokeGradient(index, gradient);
    }

    public void SetAnnotationFillGradient(AnnotationGradient gradient)
    {
        if (SelectedAnnotationIndex is { } index) _session.SetAnnotationFillGradient(index, gradient);
    }

    public Color AnnotationFillColor =>
        ParseBackgroundColor(SelectedAnnotation is { } annotation ? StudioAnnotationGeometry.GetEffectiveColors(annotation).Fill : "#FFFFFF");

    public Color AnnotationTextColor =>
        ParseBackgroundColor(SelectedAnnotation is { } annotation ? StudioAnnotationGeometry.GetEffectiveColors(annotation).Text : "#FFFFFF");

    public void SetAnnotationFillColor(Color color)
    {
        if (SelectedAnnotationIndex is { } index)
        {
            _session.SetAnnotationFill(index, ToHex(color));
        }
    }

    public void SetAnnotationTextColor(Color color)
    {
        if (SelectedAnnotationIndex is { } index)
        {
            _session.SetAnnotationTextColor(index, ToHex(color));
        }
    }

    /// <summary>Whether the inside of a rectangle or an ellipse is filled.</summary>
    public bool AnnotationShapeFilled
    {
        get => AnnotationFillGradient is not null || StudioAnnotationGeometry.GetCustomColor(SelectedAnnotation?.ShapeFill) is not null;
        set
        {
            if (SelectedAnnotationIndex is { } index && value != AnnotationShapeFilled)
            {
                _session.SetAnnotationShapeFilled(index, value);
            }

            ResyncIfDifferent(value, AnnotationShapeFilled);
        }
    }

    /// <summary>The color inside, or the outline's while the inside is empty: the color it would be filled with.</summary>
    public Color AnnotationShapeFillColor =>
        ParseBackgroundColor(SelectedAnnotation is { } annotation
            ? annotation.FillGradient?.Start ?? StudioAnnotationGeometry.GetCustomColor(annotation.ShapeFill) ?? StudioAnnotationGeometry.GetEffectiveColors(annotation).Fill
            : "#FFFFFF");

    public void SetAnnotationShapeFillColor(Color color)
    {
        if (SelectedAnnotationIndex is { } index)
        {
            _session.SetAnnotationShapeFill(index, ToHex(color));
        }
    }

    public double AnnotationShapeFillOpacity
    {
        get => Math.Clamp(SelectedAnnotation?.ShapeFillOpacity ?? 0, 0, 1);
        set
        {
            if (SelectedAnnotationIndex is { } index && IsRequest(value, AnnotationShapeFillOpacity))
            {
                _session.SetAnnotationShapeFillOpacity(index, value);
            }
        }
    }

    public string AnnotationShapeFillOpacityText => PercentText(AnnotationShapeFillOpacity);

    /// <summary>How round a rectangle's corners are, as a share of the picture's short side.</summary>
    public double AnnotationCornerRadius
    {
        get => Math.Clamp(SelectedAnnotation?.CornerRadius ?? 0, 0, 0.5);
        set
        {
            if (SelectedAnnotationIndex is { } index && IsRequest(value, AnnotationCornerRadius))
            {
                _session.SetAnnotationCornerRadius(index, value);
            }
        }
    }

    public string AnnotationCornerRadiusText => PercentText(AnnotationCornerRadius);

    /// <summary>How many points the selected star has.</summary>
    public double AnnotationStarPoints
    {
        get => SelectedAnnotation?.StarPoints is { } points && double.IsFinite(points)
            ? Math.Clamp(points, ShapeOptions.MinimumStarPoints, ShapeOptions.MaximumStarPoints)
            : ShapeOptions.DefaultStarPoints;
        set
        {
            if (HasAnnotationStar && SelectedAnnotationIndex is { } index && IsRequest(value, AnnotationStarPoints))
            {
                _session.SetAnnotationShapeOptions(index, value, null, null);
            }
        }
    }

    public string AnnotationStarPointsText => (SelectedAnnotation?.ShapeOptions.StarPoints ?? ShapeOptions.DefaultStarPoints).ToString(CultureInfo.CurrentCulture);

    /// <summary>How far in a star's inner corners are, as a share of its points: low is spiky, high is round.</summary>
    public double AnnotationStarInnerRatio
    {
        get => SelectedAnnotation?.ShapeOptions.StarInnerRatio ?? ShapeOptions.DefaultStarInnerRatio;
        set
        {
            if (HasAnnotationStar && SelectedAnnotationIndex is { } index && IsRequest(value, AnnotationStarInnerRatio))
            {
                _session.SetAnnotationShapeOptions(index, null, value, null);
            }
        }
    }

    public string AnnotationStarInnerRatioText => PercentText(AnnotationStarInnerRatio);

    /// <summary>How many sides the selected polygon has.</summary>
    public double AnnotationPolygonSides
    {
        get => SelectedAnnotation?.PolygonSides is { } sides && double.IsFinite(sides)
            ? Math.Clamp(sides, ShapeOptions.MinimumPolygonSides, ShapeOptions.MaximumPolygonSides)
            : ShapeOptions.DefaultPolygonSides;
        set
        {
            if (HasAnnotationPolygon && SelectedAnnotationIndex is { } index && IsRequest(value, AnnotationPolygonSides))
            {
                _session.SetAnnotationShapeOptions(index, null, null, value);
            }
        }
    }

    public string AnnotationPolygonSidesText => (SelectedAnnotation?.ShapeOptions.PolygonSides ?? ShapeOptions.DefaultPolygonSides).ToString(CultureInfo.CurrentCulture);

    /// <summary>An area's width, as a share of the picture, or of the screen for one attached to the screen.</summary>
    public double AnnotationWidth
    {
        get => Math.Clamp(SelectedAnnotation?.Width ?? 0, StudioEditorModel.MinimumAreaSize, 1);
        set
        {
            if (SelectedAnnotationIndex is { } index && IsRequest(value, AnnotationWidth))
            {
                if (MediaNormalizedHeightPerWidth is not null)
                {
                    _session.SetAnnotationMediaWidth(index, value);
                }
                else
                {
                    _session.SetAnnotationSize(index, Math.Clamp(value, StudioEditorModel.MinimumAreaSize, 1), AnnotationHeight);
                }
            }
        }
    }

    public string AnnotationWidthText => PercentText(AnnotationWidth);

    public double AnnotationHeight
    {
        get => Math.Clamp(SelectedAnnotation?.Height ?? 0, StudioEditorModel.MinimumAreaSize, 1);
        set
        {
            if (SelectedAnnotationIndex is { } index && IsRequest(value, AnnotationHeight))
            {
                if (MediaNormalizedHeightPerWidth is { } ratio)
                {
                    _session.SetAnnotationMediaWidth(index, Math.Clamp(value, StudioEditorModel.MinimumAreaSize, 1) / ratio);
                }
                else
                {
                    _session.SetAnnotationSize(index, AnnotationWidth, value);
                }
            }
        }
    }

    public string AnnotationHeightText => PercentText(AnnotationHeight);

    // The selected image's or video's height per unit of width, in the numbers of what it is attached to.
    private double? MediaNormalizedHeightPerWidth =>
        SelectedAnnotationIndex is { } index ? _session.Model?.MediaHeightPerWidth(index) : null;

    /// <summary>Blur, Pixelate or Solid, or -1 with none selected.</summary>
    public int AnnotationRedactStyleIndex
    {
        get => SelectedAnnotation is { } annotation ? (int)annotation.RedactStyle : -1;
        set
        {
            if (value >= 0 && value != AnnotationRedactStyleIndex && SelectedAnnotationIndex is { } index && Enum.IsDefined((StudioRedactStyle)value))
            {
                _session.SetAnnotationRedactStyle(index, (StudioRedactStyle)value);
            }

            ResyncIfDifferent(value, AnnotationRedactStyleIndex);
        }
    }

    /// <summary>Light, Medium or Heavy, or -1 with none selected.</summary>
    public int AnnotationRedactLevelIndex
    {
        get => SelectedAnnotation is { } annotation ? (int)annotation.RedactLevel : -1;
        set
        {
            if (value >= 0 && value != AnnotationRedactLevelIndex && SelectedAnnotationIndex is { } index && Enum.IsDefined((StudioRedactLevel)value))
            {
                _session.SetAnnotationRedactLevel(index, (StudioRedactLevel)value);
            }

            ResyncIfDifferent(value, AnnotationRedactLevelIndex);
        }
    }

    public double AnnotationScale
    {
        get => Math.Clamp(SelectedAnnotation?.Scale ?? 1, StudioAnnotationGeometry.MinimumScale, StudioAnnotationGeometry.MaximumScale);
        set
        {
            if (SelectedAnnotationIndex is { } index && IsRequest(value, AnnotationScale))
            {
                _session.SetAnnotationScale(index, value);
            }
        }
    }

    public string AnnotationScaleText => PercentText(AnnotationScale);

    public double AnnotationRotation
    {
        get => StudioAnnotationGeometry.NormalizeRotation(SelectedAnnotation?.Rotation ?? 0);
        set
        {
            if (SelectedAnnotationIndex is { } index && IsRequest(value, AnnotationRotation))
            {
                _session.SetAnnotationRotation(index, value);
            }
        }
    }

    public string AnnotationRotationText => string.Create(CultureInfo.InvariantCulture, $"{(int)Math.Round(AnnotationRotation, MidpointRounding.AwayFromZero)}°");

    public bool HasAnnotationCurve => SelectedAnnotation?.Kind == StudioAnnotationKinds.Arrow;
    public double AnnotationArrowBend
    {
        get => SelectedAnnotation?.ResolvedArrowBend ?? 0;
        set
        {
            if (SelectedAnnotationIndex is { } index && IsRequest(value, AnnotationArrowBend))
            {
                _session.SetAnnotationArrowBend(index, value);
            }
        }
    }

    public string AnnotationArrowBendText => PercentText(AnnotationArrowBend);

    public void TransformAnnotation(int index, StudioAnnotation start, StudioAnnotationPart part, StudioPoint anchor, StudioPoint pressed, StudioPoint current) =>
        _session.TransformAnnotation(index, start, part, anchor, pressed, current);

    public int AnnotationAttachIndex
    {
        get => SelectedAnnotation is { } annotation ? (int)annotation.Attach : -1;
        set
        {
            if (value >= 0 && value != AnnotationAttachIndex && SelectedAnnotationIndex is { } index && Enum.IsDefined((StudioAnnotationAttach)value))
            {
                _session.SetAnnotationAttach(index, (StudioAnnotationAttach)value);
            }

            ResyncIfDifferent(value, AnnotationAttachIndex);
        }
    }

    public double AnnotationX
    {
        get => Math.Clamp(SelectedAnnotation?.X ?? 0, 0, 1);
        set
        {
            if (SelectedAnnotationIndex is { } index && IsRequest(value, AnnotationX))
            {
                _session.SetAnnotationPoint(index, value, AnnotationY);
            }
        }
    }

    public string AnnotationXText => PercentText(AnnotationX);

    public double AnnotationY
    {
        get => Math.Clamp(SelectedAnnotation?.Y ?? 0, 0, 1);
        set
        {
            if (SelectedAnnotationIndex is { } index && IsRequest(value, AnnotationY))
            {
                _session.SetAnnotationPoint(index, AnnotationX, value);
            }
        }
    }

    public string AnnotationYText => PercentText(AnnotationY);

    public double AnnotationOffsetX
    {
        get => Math.Clamp(SelectedAnnotation?.OffsetX ?? 0, -1, 1);
        set
        {
            if (SelectedAnnotationIndex is { } index && IsRequest(value, AnnotationOffsetX))
            {
                _session.SetAnnotationOffset(index, value, AnnotationOffsetY);
            }
        }
    }

    public string AnnotationOffsetXText => PercentText(AnnotationOffsetX);

    public double AnnotationOffsetY
    {
        get => Math.Clamp(SelectedAnnotation?.OffsetY ?? 0, -1, 1);
        set
        {
            if (SelectedAnnotationIndex is { } index && IsRequest(value, AnnotationOffsetY))
            {
                _session.SetAnnotationOffset(index, AnnotationOffsetX, value);
            }
        }
    }

    public string AnnotationOffsetYText => PercentText(AnnotationOffsetY);

    public string AnnotationStartText => SecondsText(SelectedAnnotation?.Start ?? 0);

    public string AnnotationStartAccessibleName => AppText.Format("DetailVMStart", AnnotationStartText);

    public string AnnotationEndText => SecondsText(SelectedAnnotation?.End ?? 0);

    public string AnnotationEndAccessibleName => AppText.Format("DetailVMEnd", AnnotationEndText);

    public bool CanBringAnnotationForward => SelectedAnnotationIndex is { } index
        && StudioAnnotationGeometry.LayerNeighbor(Annotations, index, 1).HasValue;

    public bool CanSendAnnotationBack => SelectedAnnotationIndex is { } index
        && StudioAnnotationGeometry.LayerNeighbor(Annotations, index, -1).HasValue;

    // Commands

    public void SelectAnnotation(int? index) => _session.SelectAnnotation(index);

    /// <summary>
    /// Lets go of the selected annotation, as Esc and a click on the picture away from it do.
    /// Nothing else is selected in its place. False when no annotation was selected.
    /// </summary>
    public bool DeselectAnnotation()
    {
        if (!HasSelectedAnnotation)
        {
            return false;
        }

        SelectAnnotation(null);
        return true;
    }

    /// <summary>
    /// Selects an annotation from the panel's list, and moves the playhead to where it starts when
    /// it would not be on the picture otherwise.
    /// </summary>
    public void SelectAnnotationInView(int index)
    {
        if (index < 0 || index >= Annotations.Count)
        {
            return;
        }

        var annotation = Annotations[index];
        if (annotation.Start <= Playhead && Playhead < annotation.End)
        {
            SelectAnnotation(index);
        }
        else
        {
            SelectAndShowAnnotation(index);
        }
    }

    public bool SelectAndShowAnnotation(int index) => _session.SelectAndShowAnnotation(index);

    public bool SelectPreviousAnnotation() => _session.SelectPreviousAnnotation();

    public bool SelectNextAnnotation() => _session.SelectNextAnnotation();

    public void ShowPreviousAnnotation()
    {
        if (SelectPreviousAnnotation())
        {
            AnnounceSelectedAnnotation();
        }
    }

    public void ShowNextAnnotation()
    {
        if (SelectNextAnnotation())
        {
            AnnounceSelectedAnnotation();
        }
    }

    public void AddArrowAtPlayhead() => AddAnnotationAtPlayhead(StudioAnnotationKinds.Arrow);

    public void AddLineAtPlayhead() => AddAnnotationAtPlayhead(StudioAnnotationKinds.Line);

    /// <summary>Adds a mouse pointer, as an arrow, a hand or a text cursor, with its tip at the middle of the picture.</summary>
    public void AddPointerAtPlayhead(StudioPointerStyle style = StudioPointerStyle.Arrow) =>
        AddAnnotationAtPlayhead(StudioAnnotationKinds.Pointer, style);
    public void AddCalloutAtPlayhead() => AddAnnotationAtPlayhead(StudioAnnotationKinds.Callout);

    public void AddTextAtPlayhead() => AddAnnotationAtPlayhead(StudioAnnotationKinds.Text);

    public void AddRectangleAtPlayhead() => AddAnnotationAtPlayhead(StudioAnnotationKinds.Rectangle);

    public void AddEllipseAtPlayhead() => AddAnnotationAtPlayhead(StudioAnnotationKinds.Ellipse);

    /// <summary>Adds a star, a triangle or another of <see cref="StudioAnnotationKinds.Shapes"/>.</summary>
    public void AddShapeAtPlayhead(string kind)
    {
        if (StudioAnnotationKinds.IsShape(kind))
        {
            AddAnnotationAtPlayhead(kind);
        }
    }

    public void AddRedactionAtPlayhead() => AddAnnotationAtPlayhead(StudioAnnotationKinds.Redact);

    public void AddEmojiAtPlayhead() => AddAnnotationAtPlayhead(StudioAnnotationKinds.Emoji);

    public void AddMagnifyAtPlayhead() => AddAnnotationAtPlayhead(StudioAnnotationKinds.Magnify);

    public void AddSpotlightAtPlayhead() => AddAnnotationAtPlayhead(StudioAnnotationKinds.Spotlight);

    /// <summary>Copies the selected annotation a little right and down, above it, and selects the copy.</summary>
    public void DuplicateSelectedAnnotation()
    {
        if (!IsEditable || SelectedAnnotation is not { } annotation)
        {
            return;
        }

        var result = _session.DuplicateSelectedAnnotation();
        if (result.Changed)
        {
            Announce(AppText.Format("DetailVMAnnotationDuplicated", AnnotationKindName(annotation.Kind)), AnnotationActivityId, StudioAnnouncementKind.Completed);
        }
        else
        {
            ShowSpotlightOverlap(result);
        }
    }

    public void RemoveSelectedAnnotation()
    {
        if (_session.RemoveSelectedAnnotation().Changed)
        {
            Announce(AppText.Get("DetailVMAnnotationDeleted"), AnnotationActivityId, StudioAnnouncementKind.Completed);
        }
    }

    public void BringAnnotationForward()
    {
        if (SelectedAnnotationIndex is { } index)
        {
            _session.BringAnnotationForward(index);
        }
    }

    public void SendAnnotationBack()
    {
        if (SelectedAnnotationIndex is { } index)
        {
            _session.SendAnnotationBack(index);
        }
    }

    /// <summary>Moves a whole annotation so it starts at a source time, for a drag on the lane.</summary>
    public StudioAnnotationEditResult MoveAnnotation(int index, double sourceTime) => ShowSpotlightOverlap(_session.MoveAnnotation(index, sourceTime));

    public StudioAnnotationEditResult SetAnnotationStart(int index, double sourceTime) => ShowSpotlightOverlap(_session.SetAnnotationStart(index, sourceTime));

    public StudioAnnotationEditResult SetAnnotationEnd(int index, double sourceTime) => ShowSpotlightOverlap(_session.SetAnnotationEnd(index, sourceTime));

    /// <summary>Says why an edit that would make two spotlights share time was refused. The timing stays as it was.</summary>
    private StudioAnnotationEditResult ShowSpotlightOverlap(StudioAnnotationEditResult result)
    {
        if (result.RefusedSpotlightOverlap)
        {
            ShowError(AppText.Get("StudioSpotlightOverlap"));
        }

        return result;
    }

    public void StepAnnotationStartEarlier() => StepAnnotationStart(-AnnotationTimeStep);

    public void StepAnnotationStartLater() => StepAnnotationStart(AnnotationTimeStep);

    public void StepAnnotationEndEarlier() => StepAnnotationEnd(-AnnotationTimeStep);

    public void StepAnnotationEndLater() => StepAnnotationEnd(AnnotationTimeStep);

    public void SetAnnotationStartAtPlayhead()
    {
        if (SelectedAnnotationIndex is { } index)
        {
            if (ShowSpotlightOverlap(_session.SetAnnotationStartAtPlayhead(index)).RefusedSpotlightOverlap) return;
            AnnounceAnnotationTime(AnnotationStartAccessibleName);
        }
    }

    public void SetAnnotationEndAtPlayhead()
    {
        if (SelectedAnnotationIndex is { } index)
        {
            if (ShowSpotlightOverlap(_session.SetAnnotationEndAtPlayhead(index)).RefusedSpotlightOverlap) return;
            AnnounceAnnotationTime(AnnotationEndAccessibleName);
        }
    }

    private void AddAnnotationAtPlayhead(string kind, StudioPointerStyle pointerStyle = StudioPointerStyle.Arrow)
    {
        if (!IsEditable)
        {
            return;
        }

        var result = _session.AddAnnotationAtPlayhead(kind, pointerStyle);
        if (result.RefusedSpotlightOverlap)
        {
            ShowSpotlightOverlap(result);
            return;
        }

        Announce(
            result.Changed
                ? AppText.Format("DetailVMAnnotationAdded", AnnotationKindName(kind))
                : AppText.Get("DetailVMAnnotationNoRoom"),
            AnnotationActivityId,
            StudioAnnouncementKind.Completed);
    }

    private void StepAnnotationStart(double seconds)
    {
        if (SelectedAnnotationIndex is { } index && SelectedAnnotation is { } annotation)
        {
            if (ShowSpotlightOverlap(_session.SetAnnotationStart(index, annotation.Start + seconds)).RefusedSpotlightOverlap) return;
            AnnounceAnnotationTime(AnnotationStartAccessibleName);
        }
    }

    private void StepAnnotationEnd(double seconds)
    {
        if (SelectedAnnotationIndex is { } index && SelectedAnnotation is { } annotation)
        {
            if (ShowSpotlightOverlap(_session.SetAnnotationEnd(index, annotation.End + seconds)).RefusedSpotlightOverlap) return;
            AnnounceAnnotationTime(AnnotationEndAccessibleName);
        }
    }

    private void AnnounceSelectedAnnotation()
    {
        if (HasSelectedAnnotation && SelectedAnnotation is not null)
        {
            Announce(
                AppText.Format("PickerAccessibleDetails", AnnotationSelectionTitle, AnnotationSelectionDetail),
                "StudioAnnotationSelection",
                StudioAnnouncementKind.Information);
        }
    }

    private void AnnounceAnnotationTime(string text) =>
        Announce(text, "StudioAnnotationTime", StudioAnnouncementKind.Information);

    private static string PercentText(double value) =>
        string.Create(CultureInfo.InvariantCulture, $"{value * 100:0}%");

    /// <summary>Whether there is an annotation to step to follows the playhead. Reported when it has changed.</summary>
    private void RaiseAnnotationStateAtPlayhead()
    {
        var previousChanged = CanSelectPreviousAnnotation != _couldSelectPreviousAnnotation;
        var nextChanged = CanSelectNextAnnotation != _couldSelectNextAnnotation;
        RememberAnnotationStateAtPlayhead();
        if (previousChanged)
        {
            OnPropertyChanged(nameof(CanSelectPreviousAnnotation));
        }

        if (nextChanged)
        {
            OnPropertyChanged(nameof(CanSelectNextAnnotation));
        }
    }

    private void RememberAnnotationStateAtPlayhead()
    {
        _couldSelectPreviousAnnotation = CanSelectPreviousAnnotation;
        _couldSelectNextAnnotation = CanSelectNextAnnotation;
    }
}
