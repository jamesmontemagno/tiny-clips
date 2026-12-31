import AppKit
import SwiftUI

// MARK: - ViewModel

private struct EditorCanvasState {
    let annotations: [ScreenshotAnnotation]
    let nextNumberLabel: Int
    let appliedCropPixelRect: CGRect?
    let image: NSImage?
    let pixelSize: CGSize
    let pixelScale: CGFloat
    let replacementID: UUID?
}

private struct EditorLookAssociation {
    let id: UUID
    let saved: ScreenshotLookStyle
    let applied: ScreenshotLookStyle
}

/// Preserve native colors for an exact undo. No image, markup, tool, or selection belongs to a switch.
private struct EditorLookState {
    let association: EditorLookAssociation?
    let ink, fill, outline, numeral: Color
    let gradient: MarkGradient?
    let fillGradient: MarkGradient?
    let width, outlineWidth: CGFloat
    let textColor: Color?
    let box: TextBoxStyle
    let overrides: TextThemeOverrides
    let background: ExportBackgroundStyle
    let primary, secondary: Color
    let direction: Double
    let preset: String?
    let padding, corners, shadow: CGFloat
    let layout: ScreenshotLookCanvas.Layout
    let recipe: ScreenshotLookStyle?
    let usesDefaultTools: Bool
    let sharedDefaults: ScreenshotToolStyles?
    let strokeAlignment, outlineAlignment: StrokeAlignment
    let startCap, endCap: StrokeCap
    let join: StrokeJoin
}

private enum EditorHistoryEntry {
    case canvas(EditorCanvasState)
    indirect case look(before: EditorLookState, after: EditorLookState)
}

private enum AnnotationResizeHandle {
    case topLeft
    case topRight
    case bottomLeft
    case bottomRight
}

private enum AnnotationDragTarget {
    case body, rotation, start, end, bend, calloutTip, lensRim
    case corner(AnnotationResizeHandle)
}

private enum CanvasDrag {
    case edit(Int, AnnotationDragTarget)
    case tool(EditTool)
    case ignored
}

@MainActor
class ScreenshotEditorViewModel: ObservableObject {
    let sourceURL: URL
    let isStyleDraft: Bool
    /// Flips the toolbar Copy button after a copy, whether it came from the button or ⌘C.
    let copyFeedback = CopyFeedback()
    private var workingRecipe: ScreenshotLookStyle?
    private var projectedSlot: ScreenshotStyleSlot = .other
    private let toolPreferences: ScreenshotDefaultToolPreferences?
    private var initialToolDefaults: ScreenshotToolStyles?
    private var lastDefaultTools: ScreenshotToolStyles?
    private var defaultToolsSaveScheduled = false
    @Published private(set) var usesDefaultTools = false
    @Published private(set) var defaultToolsError: String?
    var hasToolStyles: Bool { workingRecipe != nil }
    private var persistsShapeKind: Bool { !isStyleDraft && (!hasToolStyles || usesDefaultTools) && editableSelectionIndex == nil }
    private var styleDefaults: UserDefaults { toolPreferences?.defaults ?? .standard }

    @Published var originalImage: NSImage? {
        didSet {
            invalidateSensitiveText()
            invalidateRedactionPatches()
            lensPreviews.removeAll()
        }
    }
    @Published var selectedTool: EditTool = .move {
        didSet {
            guard oldValue != selectedTool else { return }
            if isReviewingSensitiveText { invalidateSensitiveText() }
            switchStyleSlot()
            cancelAnnotationDrag()
            selectedAnnotationIndex = nil
            // A screenshot has at most one spotlight; choosing the tool again edits it.
            if selectedTool == .spotlight, let index = existingSpotlightIndex, !isAnnotationHidden(annotations[index]) {
                selectedAnnotationIndex = index
            }
            // The crop selection belongs to the Crop tool for the same reason. Opening Crop
            // preselects the applied frame; leaving it drops any unapplied reframe.
            if oldValue == .crop || selectedTool == .crop {
                clearCropSelection()
            }
        }
    }
    /// The applied crop in original-image pixels (top-left origin, integral); nil shows the whole
    /// source. Copy and Save flatten only this frame.
    @Published private(set) var appliedCropPixelRect: CGRect? {
        didSet {
            guard oldValue != appliedCropPixelRect else { return }
            if replacementSaves.protectsInputs { requiresPrivacyReview = true }
            invalidateSensitiveText()
            invalidateRedactionPatches()
            lensPreviews.removeAll()
        }
    }
    @Published var selectedColor: Color = .red { didSet { scheduleDefaultToolsSave() } }
    @Published private(set) var strokeGradient: MarkGradient? { didSet { scheduleDefaultToolsSave() } }
    @Published private(set) var fillGradient: MarkGradient? { didSet { scheduleDefaultToolsSave() } }
    @Published var selectedFillColor: Color = .clear { didSet { scheduleDefaultToolsSave() } }
    /// New-annotation stroke width, in source-image pixels.
    @Published var lineWidth: CGFloat = 4 { didSet { scheduleDefaultToolsSave() } }
    @Published var annotations: [ScreenshotAnnotation] = [] {
        didSet {
            invalidateSensitiveText()
            if replacementSaves.protectsInputs, !requiresPrivacyReview,
               !oldValue.lazy.filter(\.affectsScreenshotPrivacy).elementsEqual(
                    annotations.lazy.filter(\.affectsScreenshotPrivacy), by: { $0.hasSamePrivacySettings(as: $1) }) {
                requiresPrivacyReview = true
            }
            calloutRasters.prune(keeping: annotations)
            if !lensPreviews.isEmpty {
                let ids = Set(annotations.map(\.id))
                lensPreviews = lensPreviews.filter { ids.contains($0.key) }
            }
        }
    }
    /// Text rasters shared by the preview and the export; not published, so filling it never redraws.
    let calloutRasters = CalloutRasterCache()
    @Published var currentAnnotation: ScreenshotAnnotation? {
        didSet { invalidateSensitiveText() }
    }
    @Published private(set) var sensitiveTextSuggestions: [SensitiveTextSuggestion] = []
    @Published private(set) var isFindingSensitiveText = false
    @Published private(set) var redactionPhrase: String?
    @Published private(set) var sensitiveTextStatus: String?
    @Published var selectedSensitiveTextID: UUID?
    private var sensitiveTextRequestID: UUID?
    private var sensitiveTextTask: Task<Void, Never>?
    /// Pending crop selection (normalized). It only changes the image once `applyCrop()` runs.
    @Published private(set) var cropRect: CGRect?
    /// True while a crop drag is in flight, so Apply stays off until the selection settles.
    @Published private(set) var isAdjustingCropSelection = false
    @Published private(set) var canUndo = false
    @Published private(set) var canRedo = false
    @Published var isEditingText = false
    @Published var textEditPosition: CGPoint? // normalized click position
    @Published var textEditValue: String = ""
    private var centerTextOnAnchor = false
    /// Text sizes offered while typing and in the inspector, in editor reference units.
    nonisolated static let textFontSizeRange: ClosedRange<CGFloat> = 10...72
    @Published var textFontSize: CGFloat = 16 { didSet { scheduleDefaultToolsSave() } }
    @Published var textFontFamily: String = textSystemFontFamily { didSet { scheduleDefaultToolsSave() } }
    @Published var textIsBold = false { didSet { scheduleDefaultToolsSave() } }
    @Published var textIsItalic = false { didSet { scheduleDefaultToolsSave() } }
    @Published var textIsUnderlined = false { didSet { scheduleDefaultToolsSave() } }
    @Published var textBoxStyle: TextBoxStyle = .plain { didSet { scheduleDefaultToolsSave() } }
    @Published private var defaultTextColor: Color? { didSet { scheduleDefaultToolsSave() } }
    @Published private var defaultTextOverrides: TextThemeOverrides = [] { didSet { scheduleDefaultToolsSave() } }
    @Published private var lookAssociation: EditorLookAssociation?
    @Published private(set) var defaultCalloutShape: CalloutShape?
    @Published var calloutPointerWidth: CGFloat = 24 {
        didSet { hasChosenPointerWidth = true }
    }
    /// False until a pointer size is set, so new callouts get a pointer in proportion to their text.
    private var hasChosenPointerWidth = false { didSet { scheduleDefaultToolsSave() } }
    @Published var calloutError: String?
    @Published var selectedAnnotationIndex: Int?
    @Published var saveFormat: ImageFormat
    @Published var saveScale: Int
    @Published var saveJpegQuality: Double

    @Published var nextNumberLabel: Int = 1
    @Published var numberSizeMultiplier: CGFloat = 1.0 { didSet { scheduleDefaultToolsSave() } }
    @Published var numberTextColor: Color = .white { didSet { scheduleDefaultToolsSave() } }
    @Published var redactionStrength: RedactionStrength = .medium { didSet { scheduleDefaultToolsSave() } }
    @Published private var pixelate = false { didSet { scheduleDefaultToolsSave() } }
    @Published var arrowShape: ArrowShapeOptions = .classic { didSet { scheduleDefaultToolsSave() } }
    @Published var startCap: StrokeCap = .round { didSet { scheduleDefaultToolsSave() } }
    @Published var endCap: StrokeCap = .round { didSet { scheduleDefaultToolsSave() } }
    @Published var lineJoin: StrokeJoin = .round { didSet { scheduleDefaultToolsSave() } }
    @Published var strokeAlignment: StrokeAlignment = .center { didSet { scheduleDefaultToolsSave() } }
    /// New arrows and lines start without an outline.
    @Published var outlineColor: Color = .black { didSet { scheduleDefaultToolsSave() } }
    @Published var outlineWidth: CGFloat = 0 { didSet { scheduleDefaultToolsSave() } }
    /// Arrow and line outlines start outside the body, so they frame it rather than cover it.
    @Published var outlineAlignment: StrokeAlignment = .outside { didSet { scheduleDefaultToolsSave() } }
    @Published var selectedEmoji: String = EmojiPalette.defaultEmoji { didSet { scheduleDefaultToolsSave() } }
    @Published private var imageDefault = ScreenshotImageAppearance() { didSet { scheduleDefaultToolsSave() } }
    @Published private var lensDefault = MagnifyLens() { didSet { scheduleDefaultToolsSave() } }
    @Published private var lensSizeDefault = MagnifyLens.defaultSizePercent { didSet { scheduleDefaultToolsSave() } }
    /// How the next spotlight looks. It isn't saved: each screenshot starts from the defaults.
    @Published private var spotlightDefault = SpotlightStyle()
    @Published var pointerDefault = PointerAppearance() { didSet { scheduleDefaultToolsSave() } }
    @Published private var defaultPointerSize = PointerGeometry.defaultSidePixels { didSet { scheduleDefaultToolsSave() } }
    @Published var recentEmoji: [String] = []
    /// The kind the Shape button picks, which may be a rectangle or ellipse.
    @Published private(set) var lastShapeKind: ShapeKind = .rectangle {
        didSet {
            if persistsShapeKind { styleDefaults.set(lastShapeKind.rawValue, forKey: Self.lastShapeKindDefaultsKey) }
        }
    }
    /// The kind the Shape tool draws; never a rectangle or ellipse, which keep their own tools.
    @Published private(set) var shapeToolKind: ShapeKind = .star {
        didSet {
            if persistsShapeKind { styleDefaults.set(shapeToolKind.rawValue, forKey: Self.shapeToolKindDefaultsKey) }
        }
    }
    /// Outline options for new shapes.
    @Published private(set) var shapeParameters = ShapeParameters() {
        didSet {
            scheduleDefaultToolsSave()
            guard !isStyleDraft && !hasToolStyles else { return }
            let defaults = UserDefaults.standard
            defaults.set(shapeParameters.starPoints, forKey: Self.starPointsDefaultsKey)
            defaults.set(Double(shapeParameters.starInnerRatio), forKey: Self.starInnerRatioDefaultsKey)
            defaults.set(shapeParameters.polygonSides, forKey: Self.polygonSidesDefaultsKey)
            defaults.set(Double(shapeParameters.cornerRadius), forKey: Self.rectangleCornerRadiusDefaultsKey)
        }
    }
    @Published var backgroundStyle: ExportBackgroundStyle = .transparent
    @Published var backgroundColor: Color = Color(red: 0.96, green: 0.96, blue: 0.98)
    @Published var backgroundSecondaryColor: Color = Color(red: 0.84, green: 0.90, blue: 0.99)
    @Published var gradientDirectionDegrees: Double = 45
    @Published var selectedBackgroundPresetID: String = "transparent"
    @Published private(set) var isBrowsingBackgroundImages = false
    @Published var wallpaperImage: NSImage?
    private var wallpaperPresetID = "wallpaper"
    @Published var canvasPadding: CGFloat = 0
    @Published var canvasCornerRadius: CGFloat = 0
    @Published var canvasShadowRadius: CGFloat = 0
    @Published var exportFramePreset: ExportFramePreset = .original
    @Published var horizontalExportAlignment: ExportHorizontalAlignment = .center
    @Published var verticalExportAlignment: ExportVerticalAlignment = .center
    /// Annotations drawn past the image grow the canvas on those sides. Off keeps them on the image.
    @Published var expandsCanvasForAnnotations: Bool
    /// The canvas size is held while a drag is in progress so the image does not rescale under the pointer.
    @Published private var frozenAnnotationOverflow: AnnotationOverflowInsets?
    private var pencilPoints: [CGPoint] = []
    @Published private var isAdjustingSelectedLineWidth = false
    private var didRecordLineWidthAdjustment = false
    @Published private var isAdjustingSelectedPaint = false
    private var didRecordPaintAdjustment = false
    @Published private var isAdjustingSelectedArrowShape = false
    private var didRecordArrowShapeAdjustment = false
    private var isAdjustingLens = false
    private var didRecordLensAdjustment = false
    @Published private var isAdjustingSpotlight = false
    private var didRecordSpotlightAdjustment = false
    private var lensPreviews: [UUID: LensPreview] = [:]
    @Published private var isAdjustingPointer = false
    private var didRecordPointerAdjustment = false
    private(set) var imagePixelSize: CGSize = .zero
    @Published var isReplacingImage = false
    @Published private(set) var replacementID: UUID?
    @Published private(set) var requiresPrivacyReview = false
    private(set) var replacementSaves = ScreenshotReplacementSaves()
    private(set) var replacementCropClipped = false
    private(set) var replacementCropEmpty = false
    private var sourcePixelScale: CGFloat = 1
    private var redactionSourceImage: CGImage?
    private var redactionPatches: [RedactionPatchKey: RedactionPatch] = [:]
    private var redactionPatchBytes = 0
    private var dragOriginalRect: CGRect = .zero
    private var dragOriginalAnnotationRect: CGRect = .zero
    private var dragOriginalPoints: [CGPoint] = []
    private var dragOriginalFontSize: CGFloat = 0
    private var dragOriginalTextBoxStyle: TextBoxStyle = .plain
    private var dragOriginalRotation: CGFloat = 0
    private var canvasDrag: CanvasDrag?
    private var crossedDragThreshold = false
    private var wasDirtyBeforeDrag = false
    private var cropDragMode: CropDragMode?
    private var cropDragOriginalRect: CGRect?
    private var undoStack: [EditorHistoryEntry] = []
    private var redoStack: [EditorHistoryEntry] = []
    private var pendingDragHistoryState: EditorCanvasState?
    private var didChangePendingDrag = false
    @Published private var isGroupingTextStyleEdit = false

    private var initialBackgroundStyle: ExportBackgroundStyle
    private var initialBackgroundColor: Color
    private var initialBackgroundSecondaryColor: Color
    private var initialGradientDirectionDegrees: Double
    private var initialSelectedBackgroundPresetID: String
    private var initialWallpaperPresent: Bool
    private var initialCanvasPadding: CGFloat
    private var initialCanvasCornerRadius: CGFloat
    private var initialCanvasShadowRadius: CGFloat
    private var initialExportFramePreset: ExportFramePreset
    private var initialHorizontalExportAlignment: ExportHorizontalAlignment
    private var initialVerticalExportAlignment: ExportVerticalAlignment
    private var initialExpandsCanvasForAnnotations: Bool
    private var hasPendingChanges = false

    convenience init(url: URL, toolPreferences: ScreenshotDefaultToolPreferences? = nil) {
        self.init(url: url, image: ImagePixelDensity.loadImage(contentsOf: url), toolPreferences: toolPreferences)
    }

    convenience init(style: ScreenshotLookStyle) {
        self.init(url: URL(string: "tinyclips:style-sample")!, image: nil, draft: style)
    }

    private init(url: URL, image: NSImage?, draft: ScreenshotLookStyle? = nil,
                 toolPreferences: ScreenshotDefaultToolPreferences? = nil) {
        self.sourceURL = url
        self.isStyleDraft = draft != nil
        self.toolPreferences = toolPreferences
        let settings = CaptureSettings.shared
        self.saveFormat = settings.imageFormat
        self.saveScale = settings.screenshotScale
        self.saveJpegQuality = settings.jpegQuality
        self.expandsCanvasForAnnotations = settings.screenshotEditorExpandCanvasForAnnotations
        self.initialExpandsCanvasForAnnotations = settings.screenshotEditorExpandCanvasForAnnotations
        if let image {
            self.originalImage = image
            self.sourcePixelScale = ImagePixelDensity.scaleFactor(for: image)
            if let rep = image.representations.first {
                self.imagePixelSize = CGSize(width: rep.pixelsWide, height: rep.pixelsHigh)
                self.lineWidth = AnnotationStrokeMath.defaultWidth(forImagePixelWidth: CGFloat(rep.pixelsWide))
                if rep.pixelsWide > 0 {
                    self.calloutPointerWidth = 24 * 800 / CGFloat(rep.pixelsWide)
                }
            }
        }

        self.initialBackgroundStyle = .transparent
        self.initialBackgroundColor = Color(red: 0.96, green: 0.96, blue: 0.98)
        self.initialBackgroundSecondaryColor = Color(red: 0.84, green: 0.90, blue: 0.99)
        self.initialGradientDirectionDegrees = 45
        self.initialSelectedBackgroundPresetID = "transparent"
        self.initialWallpaperPresent = false
        self.initialCanvasPadding = 0
        self.initialCanvasCornerRadius = 0
        self.initialCanvasShadowRadius = 0
        self.initialExportFramePreset = .original
        self.initialHorizontalExportAlignment = .center
        self.initialVerticalExportAlignment = .center
        if let draft {
            imagePixelSize = CGSize(width: 800, height: 400)
            selectedTool = .background
            installRecipe(draft)
            setLookCanvas(draft.canvas)
            return
        }
        let defaults = styleDefaults
        self.recentEmoji = defaults.stringArray(forKey: Self.recentEmojiDefaultsKey) ?? []
        if toolPreferences == nil, let lastUsed = recentEmoji.first {
            self.selectedEmoji = lastUsed
        }
        if let kind = defaults.string(forKey: Self.lastShapeKindDefaultsKey).flatMap(ShapeKind.init(rawValue:)) {
            self.lastShapeKind = kind
        }
        if let kind = defaults.string(forKey: Self.shapeToolKindDefaultsKey).flatMap(ShapeKind.init(rawValue:)),
           kind.editTool == .shape {
            self.shapeToolKind = kind
        }
        var storedShape = ShapeParameters()
        if defaults.object(forKey: Self.starPointsDefaultsKey) != nil {
            storedShape.starPoints = ShapeGeometry.clampedStarPoints(Double(defaults.integer(forKey: Self.starPointsDefaultsKey)))
        }
        if defaults.object(forKey: Self.starInnerRatioDefaultsKey) != nil {
            storedShape.starInnerRatio = ShapeGeometry.clampedStarInnerRatio(defaults.double(forKey: Self.starInnerRatioDefaultsKey))
        }
        if defaults.object(forKey: Self.polygonSidesDefaultsKey) != nil {
            storedShape.polygonSides = ShapeGeometry.clampedPolygonSides(Double(defaults.integer(forKey: Self.polygonSidesDefaultsKey)))
        }
        let storedRadius = CGFloat(defaults.double(forKey: Self.rectangleCornerRadiusDefaultsKey))
        if storedRadius.isFinite {
            storedShape.cornerRadius = min(max(storedRadius, ShapeGeometry.cornerRadiusRange.lowerBound), ShapeGeometry.cornerRadiusRange.upperBound)
        }
        self.shapeParameters = storedShape
        let tool = settings.screenshotEditorDefaultEditTool
        switch tool {
        case .callout: self.selectedTool = .text
        case .shape: self.selectedTool = lastShapeKind.editTool
        default: self.selectedTool = tool
        }
        if tool == .shape, lastShapeKind.editTool == .shape {
            self.shapeToolKind = lastShapeKind
        }
        self.defaultCalloutShape = tool == .callout ? .rectangle : nil
        if toolPreferences != nil {
            initialToolDefaults = lookStyle.tools
            applyDefaultTools()
        }
    }

    private static let recentEmojiDefaultsKey = "screenshotEditor.recentEmoji"
    private static let lastShapeKindDefaultsKey = "screenshotEditor.shapeKind"
    private static let shapeToolKindDefaultsKey = "screenshotEditor.shapeToolKind"
    private static let starPointsDefaultsKey = "screenshotEditor.starPoints"
    private static let starInnerRatioDefaultsKey = "screenshotEditor.starInnerRatio"
    private static let polygonSidesDefaultsKey = "screenshotEditor.polygonSides"
    private static let rectangleCornerRadiusDefaultsKey = "screenshotEditor.rectangleCornerRadius"

    var canFindSensitiveText: Bool {
        originalImage != nil && !isFindingSensitiveText && currentAnnotation == nil
            && !isEditingText && !isAdjustingCropSelection && pendingDragHistoryState == nil
    }

    var approvedSensitiveTextCount: Int {
        sensitiveTextSuggestions.filter(\.isApproved).count
    }

    var isReviewingSensitiveText: Bool {
        redactionPhrase != nil || isFindingSensitiveText || !sensitiveTextSuggestions.isEmpty
    }

    var hidesLensesForReview: Bool {
        redactionPhrase != nil && (isFindingSensitiveText || !sensitiveTextSuggestions.isEmpty)
    }

    var canSubmitRedactionPhrase: Bool {
        canFindSensitiveText && redactionPhrase?.allSatisfy(\.isWhitespace) == false
    }

    func setRedactionPhrase(_ phrase: String) {
        guard redactionPhrase != phrase else { return }
        clearSensitiveTextResults()
        redactionPhrase = phrase
    }

    func findSensitiveText() {
        let phrase = redactionPhrase
        findSensitiveText { image in
            try await TextRecognitionService.findSensitiveText(in: image, phrase: phrase)
        }
    }

    func findSensitiveText(recognize: @escaping (CGImage) async throws -> [SensitiveTextSuggestion]) {
        let searchesPhrase = redactionPhrase != nil
        guard canFindSensitiveText, !searchesPhrase || canSubmitRedactionPhrase else { return }
        clearSensitiveTextResults()
        guard let image = renderFinalImage(includesExportDecorations: false, includesLenses: !searchesPhrase)?.cgImage else {
            sensitiveTextStatus = L10n.text("ShotRecoveryReadImageFailed")
            return
        }
        let requestID = UUID()
        sensitiveTextRequestID = requestID
        isFindingSensitiveText = true
        sensitiveTextStatus = searchesPhrase
            ? L10n.text("ShotRecoveryFindingMatches")
            : L10n.text("ShotRecoveryFindingSensitiveText")
        // Only the applied frame is scanned; results map back to full-source coordinates.
        let frame = visibleNormalizedRect
        sensitiveTextTask = Task { [weak self] in
            do {
                let suggestions = try await recognize(image).map { suggestion in
                    // Keep the suggestion's identity; only map its rect from the crop to the source.
                    var mapped = suggestion
                    mapped.rect = Self.sourceNormalizedRect(suggestion.rect, inFrame: frame)
                    return mapped
                }
                guard !Task.isCancelled, let self, self.sensitiveTextRequestID == requestID else { return }
                self.sensitiveTextSuggestions = suggestions
                self.selectedSensitiveTextID = suggestions.first?.id
                if suggestions.isEmpty {
                    self.sensitiveTextStatus = searchesPhrase
                        ? L10n.text("ShotRecoveryNoMatches")
                        : L10n.text("ShotRecoveryNoSensitiveText")
                } else {
                    self.sensitiveTextStatus = suggestions.count == 1
                        ? L10n.format("ShotRecoveryOneSuggestion", suggestions.count)
                        : L10n.format("ShotRecoverySuggestions", suggestions.count)
                }
                self.isFindingSensitiveText = false
                self.sensitiveTextTask = nil
            } catch {
                guard !Task.isCancelled, let self, self.sensitiveTextRequestID == requestID else { return }
                self.sensitiveTextStatus = L10n.text("ShotRecoverySensitiveTextFailed")
                self.isFindingSensitiveText = false
                self.sensitiveTextTask = nil
            }
        }
    }

    private func clearSensitiveTextResults() {
        sensitiveTextTask?.cancel()
        sensitiveTextTask = nil
        sensitiveTextRequestID = nil
        if isFindingSensitiveText { isFindingSensitiveText = false }
        if !sensitiveTextSuggestions.isEmpty { sensitiveTextSuggestions = [] }
        if selectedSensitiveTextID != nil { selectedSensitiveTextID = nil }
        if sensitiveTextStatus != nil { sensitiveTextStatus = nil }
    }

    func cancelSensitiveText() {
        clearSensitiveTextResults()
        if redactionPhrase != nil { redactionPhrase = nil }
    }

    func invalidateSensitiveText() {
        let wasReviewing = isReviewingSensitiveText
        cancelSensitiveText()
        if wasReviewing { sensitiveTextStatus = L10n.text("ShotRecoveryReviewCleared") }
    }

    /// Highlights and masks use source coordinates; review navigation uses the displayed crop.
    func displayedRect(for suggestion: SensitiveTextSuggestion) -> CGRect {
        let frame = displayedNormalizedRect
        return Self.normalizedRect(suggestion.rect.offsetBy(dx: -frame.minX, dy: -frame.minY), in: frame.size)
    }

    func approveSensitiveText(_ id: UUID) {
        guard let index = sensitiveTextSuggestions.firstIndex(where: { $0.id == id }) else { return }
        sensitiveTextSuggestions[index].isApproved.toggle()
        selectedSensitiveTextID = id
    }

    func approveAllSensitiveText() {
        guard sensitiveTextRequestID != nil, canFindSensitiveText else { return }
        sensitiveTextSuggestions = sensitiveTextSuggestions.map { suggestion in
            var approved = suggestion
            approved.isApproved = true
            return approved
        }
    }

    func dismissSensitiveText(_ id: UUID) {
        sensitiveTextSuggestions.removeAll { $0.id == id }
        if selectedSensitiveTextID == id { selectedSensitiveTextID = sensitiveTextSuggestions.first?.id }
        if sensitiveTextSuggestions.isEmpty { sensitiveTextStatus = L10n.text("ShotRecoverySuggestionsDismissed") }
    }

    func applyApprovedSensitiveText() {
        let approved = sensitiveTextSuggestions.filter(\.isApproved)
        guard sensitiveTextRequestID != nil, canFindSensitiveText, !approved.isEmpty else { return }
        recordHistory()
        annotations.append(contentsOf: approved.map {
            ScreenshotAnnotation(tool: .blur, rect: $0.rect, color: .black, lineWidth: 0,
                                 text: "", points: [], isOpaqueRedaction: true)
        })
        selectedAnnotationIndex = nil
        selectedTool = .move
        markDirty()
        sensitiveTextStatus = approved.count == 1
            ? L10n.format("ShotRecoveryAppliedOneRedaction", approved.count)
            : L10n.format("ShotRecoveryAppliedRedactions", approved.count)
    }

    // Convert normalized rect to screen rect
    func scaledRect(_ rect: CGRect, imageSize: CGSize, origin: CGPoint) -> CGRect {
        CGRect(
            x: origin.x + rect.origin.x * imageSize.width,
            y: origin.y + rect.origin.y * imageSize.height,
            width: rect.width * imageSize.width,
            height: rect.height * imageSize.height
        )
    }

    func scaledPoint(_ point: CGPoint, imageSize: CGSize, origin: CGPoint) -> CGPoint {
        CGPoint(
            x: origin.x + point.x * imageSize.width,
            y: origin.y + point.y * imageSize.height
        )
    }

    func linePoints(for annotation: ScreenshotAnnotation) -> LinePoints {
        if annotation.points.count >= 2 {
            return (annotation.points[0], annotation.points[1])
        }
        return (
            start: annotation.rect.origin,
            end: CGPoint(x: annotation.rect.origin.x + annotation.rect.width,
                         y: annotation.rect.origin.y + annotation.rect.height)
        )
    }

    func scaledLinePoints(for annotation: ScreenshotAnnotation, imageSize: CGSize, origin: CGPoint) -> LinePoints {
        let points = linePoints(for: annotation)
        return (
            start: scaledPoint(points.start, imageSize: imageSize, origin: origin),
            end: scaledPoint(points.end, imageSize: imageSize, origin: origin)
        )
    }

    func directedRect(from points: LinePoints) -> CGRect {
        CGRect(
            x: points.start.x,
            y: points.start.y,
            width: points.end.x - points.start.x,
            height: points.end.y - points.start.y
        )
    }

    // MARK: Applied crop

    /// The pixels Copy and Save use: the applied crop, or the whole source.
    var visiblePixelRect: CGRect? {
        appliedCropPixelRect ?? fullImagePixelRect
    }

    /// The applied frame normalized to the full source; the unit rect when uncropped.
    var visibleNormalizedRect: CGRect {
        guard let crop = appliedCropPixelRect, imagePixelSize.width > 0, imagePixelSize.height > 0 else {
            return ScreenshotEditorCropMath.fullImage
        }
        return Self.normalizedRect(crop, in: imagePixelSize)
    }

    /// The part of the source the canvas shows. Crop mode shows the whole original to reframe.
    var displayedNormalizedRect: CGRect {
        selectedTool == .crop ? ScreenshotEditorCropMath.fullImage : visibleNormalizedRect
    }

    /// An applied crop turns off canvas expansion without changing the saved preference.
    var effectiveExpandsCanvasForAnnotations: Bool {
        expandsCanvasForAnnotations && appliedCropPixelRect == nil
    }

    nonisolated static func normalizedRect(_ pixelRect: CGRect, in size: CGSize) -> CGRect {
        CGRect(
            x: pixelRect.minX / size.width,
            y: pixelRect.minY / size.height,
            width: pixelRect.width / size.width,
            height: pixelRect.height / size.height
        )
    }

    /// Maps a rect normalized to a cropped frame back to full-source normalized coordinates.
    nonisolated static func sourceNormalizedRect(_ rect: CGRect, inFrame frame: CGRect) -> CGRect {
        CGRect(
            x: frame.minX + rect.minX * frame.width,
            y: frame.minY + rect.minY * frame.height,
            width: rect.width * frame.width,
            height: rect.height * frame.height
        )
    }

    func isInsideVisibleFrame(_ point: CGPoint) -> Bool {
        let frame = visibleNormalizedRect
        return point.x >= frame.minX && point.x <= frame.maxX && point.y >= frame.minY && point.y <= frame.maxY
    }

    /// True when a crop leaves no part of the annotation on screen. Hidden marks are kept, not deleted,
    /// so widening the crop or Undo brings them back.
    func isAnnotationHidden(_ annotation: ScreenshotAnnotation) -> Bool {
        guard let crop = appliedCropPixelRect else { return false }
        return isAnnotation(annotation, outside: crop)
    }

    /// True when a crop smaller than the source leaves no part of the annotation inside it.
    private func isAnnotation(_ annotation: ScreenshotAnnotation, outside crop: CGRect) -> Bool {
        guard imagePixelSize.width > 0, imagePixelSize.height > 0, crop != fullImagePixelRect else {
            return false
        }
        // Zero-width lines still count when they cross the frame.
        return !markBounds(annotation).insetBy(dx: -0.5, dy: -0.5).intersects(crop)
    }

    func displayLayout(
        in containerSize: CGSize,
        zoomScale: CGFloat = 1,
        backingScale: CGFloat = NSScreen.main?.backingScaleFactor ?? 2.0
    ) -> ExportFrameLayout {
        guard originalImage != nil, imagePixelSize.width > 0, imagePixelSize.height > 0 else {
            return ExportFrameLayout.make(
                imageSize: .zero,
                padding: canvasPadding,
                preset: exportFramePreset,
                horizontalAlignment: horizontalExportAlignment,
                verticalAlignment: verticalExportAlignment
            )
        }

        let shown = displayedNormalizedRect
        let shownPixelSize = CGSize(
            width: max(1, shown.width * imagePixelSize.width),
            height: max(1, shown.height * imagePixelSize.height)
        )
        let pixelLayout = ExportFrameLayout.make(
            imageSize: shownPixelSize,
            padding: canvasPadding,
            overflow: annotationOverflow,
            preset: exportFramePreset,
            horizontalAlignment: horizontalExportAlignment,
            verticalAlignment: verticalExportAlignment
        )
        let maxFrameWidth = max(1, containerSize.width * 0.95)
        let maxFrameHeight = max(1, containerSize.height * 0.95)
        let displayScale = min(
            1 / backingScale,
            maxFrameWidth / pixelLayout.frameSize.width,
            maxFrameHeight / pixelLayout.frameSize.height
        ) * max(ScreenshotEditorZoomMath.minimumScale, zoomScale)

        return ExportFrameLayout.make(
            imageSize: CGSize(
                width: shownPixelSize.width * displayScale,
                height: shownPixelSize.height * displayScale
            ),
            padding: canvasPadding * displayScale,
            overflow: annotationOverflow.scaled(by: displayScale),
            preset: exportFramePreset,
            horizontalAlignment: horizontalExportAlignment,
            verticalAlignment: verticalExportAlignment
        )
    }

    func nativeSizeZoomScale(in containerSize: CGSize, backingScale: CGFloat) -> CGFloat? {
        guard imagePixelSize.width > 0,
              imagePixelSize.height > 0,
              containerSize.width > 0,
              containerSize.height > 0 else {
            return nil
        }

        let fitScale = displayLayout(
            in: containerSize,
            backingScale: backingScale
        ).imageRect.width / max(1, displayedNormalizedRect.width * imagePixelSize.width)
        return ScreenshotEditorZoomMath.nativeSizeScale(fitScale: fitScale, backingScale: backingScale)
    }

    /// Returns the text size for an image rendered at `renderedImageWidth`.
    ///
    /// Pass points for the SwiftUI preview and pixels for bitmap export so the
    /// font scales with the image in the same coordinate space as its renderer.
    func textFontSize(_ fontSize: CGFloat, forRenderedImageWidth renderedImageWidth: CGFloat) -> CGFloat {
        fontSize * (renderedImageWidth / 800.0)
    }

    func textBoxMetric(_ value: CGFloat, forRenderedImageWidth renderedImageWidth: CGFloat) -> CGFloat {
        value * (renderedImageWidth / 800.0)
    }

    private func normalizedTextDecoratedRect(for annotation: ScreenshotAnnotation) -> CGRect {
        TextBoxStyle.normalizedDecoratedRect(
            for: annotation.rect,
            imageSize: hitTestImageSize,
            style: annotation.textBoxStyle
        )
    }

    // Find which annotation is at a normalized point
    func annotationIndex(at point: CGPoint) -> Int? {
        // With a crop applied, only the visible part of a mark can be picked.
        if appliedCropPixelRect != nil, !isInsideVisibleFrame(point) { return nil }
        return annotations.drawOrderIndices.reversed().first {
            !isAnnotationHidden(annotations[$0]) && contains(point, in: annotations[$0])
        }
    }

    private func contains(_ point: CGPoint, in ann: ScreenshotAnnotation) -> Bool {
        if ann.tool == .pencil {
            return pencilBounds(for: ann)?.insetBy(dx: -0.02, dy: -0.02).contains(point) == true
        }
        let size = hitTestImageSize
        let pixelPoint = scaledPoint(point, imageSize: size, origin: .zero)
        if ann.tool == .magnify {
            let rect = scaledRect(ann.rect, imageSize: size, origin: .zero)
            return hypot(pixelPoint.x - rect.midX, pixelPoint.y - rect.midY) <= rect.width / 2
        }
        if ann.tool == .arrow {
            let line = scaledLinePoints(for: ann, imageSize: size, origin: .zero)
            let distance = ArrowGeometry.distance(from: pixelPoint, start: line.start, end: line.end, bend: ann.arrow.bend)
            return distance <= 0.02 * size.width || drawnOutlineContains(ann, point: point)
        }
        if ann.tool == .line {
            let line = linePoints(for: ann)
            return distanceToSegment(from: point, start: line.start, end: line.end) <= 0.02 || drawnOutlineContains(ann, point: point)
        }
        let rect = ann.tool == .text ? normalizedTextDecoratedRect(for: ann) : ann.rect
        if ann.tool == .callout, let tip = ann.points.first {
            let body = scaledRect(ann.rect, imageSize: size, origin: .zero)
            let path = CalloutGeometry.orientedPath(body: body, tip: scaledPoint(tip, imageSize: size, origin: .zero),
                                                   cornerRadius: textBoxMetric(ann.textBoxStyle.cornerRadius, forRenderedImageWidth: size.width),
                                                   pointerWidth: textBoxMetric(ann.calloutPointerWidth, forRenderedImageWidth: size.width),
                                                   rotation: ann.rotation, shape: ann.calloutShape)
            if path.contains(pixelPoint) { return true }
            let width = textBoxMetric(ann.textBoxStyle.borderWidth, forRenderedImageWidth: size.width)
            return width > 0 && path.copy(strokingWithWidth: width, lineCap: .round, lineJoin: .round, miterLimit: 1).contains(pixelPoint)
        }
        if ann.tool == .emoji || ann.tool == .image || ann.tool == .pointer || ann.isRotated {
            let padding: CGFloat
            switch ann.tool {
            case .emoji: padding = emojiHitPaddingPixels
            case .image: padding = 0
            case .text: padding = size.width * 0.03
            default: padding = size.width * 0.01
            }
            return RotatableAnnotationGeometry.contains(pixelPoint, rect: rect, rotation: ann.rotation, in: size, padding: padding)
        }
        if ann.tool == .spotlight {
            // Only the opening responds; an ellipse's tinted bounding-box corners do not.
            return SpotlightGeometry.openingContains(point, opening: rect.standardized.insetBy(dx: -0.01, dy: -0.01),
                                                     shape: ann.spotlight.shape)
        }
        return rect.insetBy(dx: -0.01, dy: -0.01).contains(point)
    }

    /// Whether a normalized `point` lands on an arrow's or line's drawn shape (a thick shaft, a
    /// wide head) or its outline, measured in image pixels.
    private func drawnOutlineContains(_ ann: ScreenshotAnnotation, point: CGPoint) -> Bool {
        let size = hitTestImageSize
        let line = linePoints(for: ann)
        let start = CGPoint(x: line.start.x * size.width, y: line.start.y * size.height)
        let end = CGPoint(x: line.end.x * size.width, y: line.end.y * size.height)
        let outline: [CGPoint]
        if ann.tool == .arrow {
            outline = ann.arrowOutline(start: start, end: end).points
        } else {
            outline = LineGeometry.outline(
                start: start, end: end, width: ann.lineWidth, startCap: ann.startCap, endCap: ann.endCap
            )
        }
        // An outside or centered outline reaches past the body by up to its width.
        let reach = ann.strokeAlignment == .inside ? 0 : ann.outlineWidth
        return ArrowGeometry.outlineContains(
            outline,
            point: CGPoint(x: point.x * size.width, y: point.y * size.height),
            tolerance: reach + max(4, size.width * 0.005)
        )
    }

    func pencilBounds(for annotation: ScreenshotAnnotation) -> CGRect? {
        guard !annotation.points.isEmpty else { return nil }
        var minX = annotation.points[0].x, maxX = minX
        var minY = annotation.points[0].y, maxY = minY
        for pt in annotation.points.dropFirst() {
            minX = min(minX, pt.x); maxX = max(maxX, pt.x)
            minY = min(minY, pt.y); maxY = max(maxY, pt.y)
        }
        return CGRect(x: minX, y: minY, width: maxX - minX, height: maxY - minY)
    }

    func selectedAnnotationRect(imageSize: CGSize, origin: CGPoint) -> CGRect? {
        guard let idx = editableSelectionIndex else { return nil }
        let ann = annotations[idx]
        let normRect: CGRect
        if ann.tool == .pencil, let bounds = pencilBounds(for: ann) {
            normRect = bounds
        } else {
            normRect = ann.tool == .text ? normalizedTextDecoratedRect(for: ann) : ann.rect
        }
        return scaledRect(normRect, imageSize: imageSize, origin: origin)
    }

    var showsLineWidthControl: Bool {
        switch inspectorTool {
        case .rectangle, .circle, .shape, .arrow, .line, .pencil:
            return true
        default:
            return false
        }
    }

    var showsNumberSizeControl: Bool {
        inspectorTool == .number
    }

    var showsRedactionStrengthControl: Bool {
        inspectorTool == .blur
    }

    var showsArrowStyleControl: Bool {
        inspectorTool == .arrow
    }

    var showsStartCapControl: Bool { inspectorShapeKind.map { !$0.isClosed } ?? inspectorTool.usesStartCap }

    var showsEndCapControl: Bool { inspectorShapeKind == nil && inspectorTool.usesEndCap }

    var showsLineJoinControl: Bool { inspectorShapeKind?.usesJoin ?? inspectorTool.usesJoin }

    var showsStrokeAlignmentControl: Bool { inspectorShapeKind?.isClosed ?? inspectorTool.usesAlignment }

    var showsShapeFillControl: Bool { inspectorShapeKind?.isClosed ?? false }

    /// The outline of the selected shape, or the one the active shape tool draws next.
    var inspectorShapeKind: ShapeKind? {
        if let index = editableSelectionIndex { return annotations[index].drawnShapeKind }
        switch selectedTool {
        case .rectangle: return .rectangle
        case .circle: return .ellipse
        case .shape: return shapeToolKind
        default: return nil
        }
    }

    /// The kind shown on the Shape button.
    var toolbarShapeKind: ShapeKind {
        if let kind = editableSelectionIndex.flatMap({ annotations[$0].drawnShapeKind }) { return kind }
        switch selectedTool {
        case .rectangle: return .rectangle
        case .circle: return .ellipse
        case .shape: return shapeToolKind
        default: return lastShapeKind
        }
    }

    var inspectorShapeParameters: ShapeParameters {
        if let index = editableSelectionIndex, annotations[index].drawnShapeKind != nil {
            return annotations[index].shapeParameters
        }
        return shapeParameters
    }

    /// The toolbar's Shape button and picker: selects the shape tools with `kind`, or the last kind
    /// used, and never changes a selected shape. The inspector's picker converts a selection.
    func selectShapeTool(_ kind: ShapeKind? = nil) {
        selectedAnnotationIndex = nil
        chooseShapeKind(kind ?? lastShapeKind)
    }

    /// Picks the kind new shapes draw, or turns the selected shape into it.
    func chooseShapeKind(_ kind: ShapeKind) {
        defer { switchStyleSlot() }
        lastShapeKind = kind
        if kind.editTool == .shape { shapeToolKind = kind }
        if let index = editableSelectionIndex, annotations[index].drawnShapeKind != nil {
            guard annotations[index].drawnShapeKind != kind else { return }
            recordHistory()
            annotations[index].tool = kind.editTool
            if kind.editTool == .shape { annotations[index].shapeKind = kind }
            markDirty()
            return
        }
        selectedTool = kind.editTool
    }

    /// Changes the selected shape's outline options, or those of new shapes.
    func updateShapeParameters(_ update: (inout ShapeParameters) -> Void) {
        if let index = editableSelectionIndex, annotations[index].drawnShapeKind != nil {
            var parameters = annotations[index].shapeParameters
            update(&parameters)
            guard parameters != annotations[index].shapeParameters else { return }
            // A slider drag is one undo step, recorded at its first change.
            if !isAdjustingSelectedLineWidth || !didRecordLineWidthAdjustment {
                recordHistory()
                didRecordLineWidthAdjustment = isAdjustingSelectedLineWidth
            }
            annotations[index].shapeParameters = parameters
            markDirty()
            return
        }
        var parameters = shapeParameters
        update(&parameters)
        if parameters != shapeParameters { shapeParameters = parameters }
    }

    var showsEmojiPicker: Bool {
        inspectorTool == .emoji
    }

    /// Image size used for rotation-aware hit testing; falls back to a square so
    /// geometry still works before the image has loaded.
    private var hitTestImageSize: CGSize {
        imagePixelSize.width > 0 && imagePixelSize.height > 0 ? imagePixelSize : CGSize(width: 1000, height: 1000)
    }

    private var emojiHitPaddingPixels: CGFloat {
        max(4, hitTestImageSize.width * 0.005)
    }

    var editableSelectionIndex: Int? {
        guard selectedTool != .crop, selectedTool != .background, !isEditingText,
              let index = selectedAnnotationIndex, annotations.indices.contains(index),
              !isAnnotationHidden(annotations[index]) else { return nil }
        return index
    }

    @discardableResult
    func clearAnnotationSelection() -> Bool {
        guard canvasDrag == nil, editableSelectionIndex != nil else { return false }
        selectedAnnotationIndex = nil
        return true
    }

    func selectedEmojiValue() -> String? {
        selectedIndex(using: { $0 == .emoji }).map { annotations[$0].text }
    }

    /// Picks `emoji` for new stickers, or swaps the glyph on the selected sticker.
    func chooseEmoji(_ emoji: String) {
        guard let index = selectedIndex(using: { $0 == .emoji }) else {
            selectedEmoji = emoji
            rememberRecentEmoji(emoji)
            return
        }
        guard annotations[index].text != emoji else { return }
        recordHistory()
        annotations[index].text = emoji
        markDirty()
    }

    func selectedAnnotationRotationDegrees() -> Double? {
        selectedIndex(using: \.storesRotation).map {
            Double(RotatableAnnotationGeometry.normalizedAngle(annotations[$0].rotation) * 180 / .pi)
        }
    }

    var showsRotationControl: Bool {
        selectedIndex(using: \.storesRotation) != nil
    }

    /// Captures one undo step before a slider drag starts changing the rotation live.
    func beginSelectedAnnotationRotationEdit() {
        guard showsRotationControl else { return }
        recordHistory()
    }

    @discardableResult
    func updateSelectedAnnotationRotationDegrees(_ degrees: Double, recordsHistory: Bool = true) -> Bool {
        guard let index = selectedIndex(using: \.storesRotation) else { return false }
        let radians = RotatableAnnotationGeometry.normalizedAngle(CGFloat(degrees) * .pi / 180)
        guard abs(annotations[index].rotation - radians) > 0.0001 else { return false }
        var candidate = annotations[index]
        if candidate.tool == .callout {
            rotateCallout(&candidate, to: radians)
            guard calloutFits(candidate) else { return false }
        } else {
            candidate.rotation = radians
        }
        if recordsHistory {
            recordHistory()
        }
        annotations[index] = candidate
        if candidate.tool == .callout { calloutError = nil }
        markDirty()
        return true
    }

    @discardableResult
    func resetSelectedAnnotationRotation() -> Bool {
        updateSelectedAnnotationRotationDegrees(0)
    }

    func placeEmojiAnnotation(at position: CGPoint) {
        guard imagePixelSize.width > 0, imagePixelSize.height > 0 else { return }
        let emoji = selectedEmojiValue() ?? selectedEmoji
        let side = EmojiAnnotationMath.defaultSidePixels(forImageSize: imagePixelSize)
        let rect = EmojiAnnotationMath.normalizedRect(centeredAt: position, sidePixels: side, imageSize: imagePixelSize)
        commitAnnotation(ScreenshotAnnotation(
            tool: .emoji,
            rect: rect,
            color: selectedColor,
            lineWidth: lineWidth,
            text: emoji,
            points: []
        ))
        rememberRecentEmoji(emoji)
    }

    func placeImageAnnotation(_ pixels: CGImage) {
        guard let frame = visiblePixelRect else { return }
        let size = CGSize(width: pixels.width, height: pixels.height)
        let rect = ScreenshotImageGeometry.initialRect(size: size, in: frame)
        selectedTool = .image
        commitAnnotation(ScreenshotAnnotation(
            tool: .image, rect: Self.normalizedRect(rect, in: imagePixelSize),
            color: .clear, lineWidth: 0, text: "", points: [],
            imagePixels: pixels, imageAppearance: imageDefault
        ))
    }

    var imageAppearanceForInspector: ScreenshotImageAppearance {
        get {
            guard let index = selectedIndex(using: { $0 == .image }) else { return imageDefault }
            return annotations[index].imageAppearance
        }
        set {
            guard newValue.isValid, newValue != imageAppearanceForInspector else { return }
            guard let index = selectedIndex(using: { $0 == .image }) else {
                imageDefault = newValue
                return
            }
            recordPaintHistory()
            annotations[index].imageAppearance = newValue
            markDirty()
        }
    }

    var canSelectImageFromCanvas: Bool {
        (selectedTool == .move || selectedTool == .image) && !isEditingText
            && annotations.contains { $0.tool == .image && !isAnnotationHidden($0) }
    }

    func adjustSelectedImage(x: CGFloat = 0, y: CGFloat = 0, width: CGFloat = 0, height: CGFloat = 0) {
        guard canvasDrag == nil, let index = selectedIndex(using: { $0 == .image }),
              let frame = visiblePixelRect else { return }
        let size = imagePixelSize
        let reach = appliedCropPixelRect == nil ? scaledRect(annotationReach, imageSize: size, origin: .zero) : frame
        let rect = scaledRect(annotations[index].rect, imageSize: size, origin: .zero)
        // Resize around the center so a rotated image stays in place. A partially cropped
        // image can move back into the frame without snapping its center to the crop edge.
        func adjust(_ value: CGFloat, by delta: CGFloat, min lower: CGFloat, max upper: CGFloat) -> CGFloat {
            if delta < 0 { return max(min(value, lower), value + delta) }
            return min(max(value, upper), value + delta)
        }
        let centerX = adjust(rect.midX, by: x, min: reach.minX, max: reach.maxX)
        let centerY = adjust(rect.midY, by: y, min: reach.minY, max: reach.maxY)
        let w = adjust(rect.width, by: width, min: 1, max: reach.width)
        let h = adjust(rect.height, by: height, min: 1, max: reach.height)
        guard centerX != rect.midX || centerY != rect.midY || w != rect.width || h != rect.height else { return }
        let updated = CGRect(x: centerX - w / 2, y: centerY - h / 2, width: w, height: h)
        var image = annotations[index]
        image.rect = Self.normalizedRect(updated, in: size)
        guard !isAnnotationHidden(image) else { return }
        recordHistory()
        annotations[index] = image
        markDirty()
    }

    private var selectedLensIndex: Int? {
        selectedIndex(using: { $0 == .magnify })
    }

    var lensForInspector: MagnifyLens {
        selectedLensIndex.map { annotations[$0].lens } ?? lensDefault
    }

    var lensSizePercent: CGFloat {
        guard let index = selectedLensIndex else { return lensSizeDefault }
        return annotations[index].rect.width * imagePixelSize.width * 100 / min(imagePixelSize.width, imagePixelSize.height)
    }

    func lensDescription(_ annotation: ScreenshotAnnotation) -> String {
        let rect = scaledRect(annotation.rect, imageSize: imagePixelSize, origin: .zero)
        return L10n.format("ShotRecoveryLensPosition", annotation.lens.zoom, rect.midX, rect.midY)
    }

    func placeLens(at center: CGPoint) {
        guard imagePixelSize.width > 0, imagePixelSize.height > 0,
              (0...1).contains(center.x), (0...1).contains(center.y), isInsideVisibleFrame(center) else { return }
        let rect = MagnifyLens.place(at: center, percent: lensSizeDefault, imageSize: imagePixelSize)
        commitAnnotation(ScreenshotAnnotation(tool: .magnify, rect: rect, color: .clear,
                                              lineWidth: 0, text: "", points: [], lens: lensDefault))
    }

    @discardableResult
    func placeLensAtCenter() -> Bool {
        guard selectedTool == .magnify, canvasDrag == nil, originalImage != nil else { return false }
        placeLens(at: visibleCenter)
        return true
    }

    /// The center of what Copy and Save include, where keyboard-placed objects land.
    var visibleCenter: CGPoint {
        let frame = visibleNormalizedRect
        return CGPoint(x: frame.midX, y: frame.midY)
    }

    @discardableResult
    func cycleLensSelection(backwards: Bool = false) -> Bool {
        cycleSelection(of: .magnify, backwards: backwards)
    }

    func visibleAnnotationIndices(for tool: EditTool) -> [Int] {
        annotations.indices.filter { annotations[$0].tool == tool && !isAnnotationHidden(annotations[$0]) }
    }

    @discardableResult
    func cycleSelection(of tool: EditTool, backwards: Bool = false) -> Bool {
        guard canvasDrag == nil, !isEditingText, selectedTool != .crop, selectedTool != .background else { return false }
        let matches = visibleAnnotationIndices(for: tool)
        guard !matches.isEmpty else { return false }
        if let index = editableSelectionIndex, let current = matches.firstIndex(of: index) {
            let step = backwards ? -1 : 1
            selectedAnnotationIndex = matches[(current + step + matches.count) % matches.count]
        } else {
            selectedAnnotationIndex = backwards ? matches.last : matches.first
        }
        return true
    }

    func setAdjustingLens(_ adjusting: Bool) {
        isAdjustingLens = adjusting
        didRecordLensAdjustment = false
        frozenAnnotationOverflow = adjusting ? annotationOverflow : nil
    }

    func updateLens(_ lens: MagnifyLens, sizePercent: CGFloat? = nil) {
        guard let index = selectedLensIndex else {
            lensDefault = lens
            if let sizePercent { lensSizeDefault = sizePercent }
            return
        }
        var item = annotations[index]
        if let sizePercent {
            let center = CGPoint(x: item.rect.midX, y: item.rect.midY)
            item.rect = MagnifyLens.place(at: center, percent: sizePercent, imageSize: imagePixelSize)
        }
        guard item.lens != lens || item.rect != annotations[index].rect else { return }
        if !didRecordLensAdjustment {
            recordHistory()
            didRecordLensAdjustment = isAdjustingLens
        }
        item.lens = lens
        annotations[index] = item
        markDirty()
    }

    func nudgeLens(x: CGFloat = 0, y: CGFloat = 0) {
        guard let index = selectedLensIndex, canvasDrag == nil else { return }
        let moved = MagnifyLens.moved(annotations[index].rect, dx: x / imagePixelSize.width, dy: y / imagePixelSize.height)
        guard moved != annotations[index].rect else { return }
        recordHistory()
        annotations[index].rect = moved
        markDirty()
    }

    func lensHandle(_ rect: CGRect) -> CGPoint {
        CGPoint(x: !effectiveExpandsCanvasForAnnotations && rect.maxX > visibleNormalizedRect.maxX ? rect.minX : rect.maxX, y: rect.midY)
    }

    // MARK: - Spotlight

    /// The screenshot's spotlight. Editors and Agent Control never create a second one.
    var existingSpotlightIndex: Int? {
        annotations.firstIndex { $0.tool == .spotlight }
    }

    private var selectedSpotlightIndex: Int? {
        selectedIndex(using: { $0 == .spotlight })
    }

    var spotlightForInspector: SpotlightStyle {
        selectedSpotlightIndex.map { annotations[$0].spotlight } ?? spotlightDefault
    }

    /// Previewed and exported spotlight, if one is drawn.
    var visibleSpotlight: ScreenshotAnnotation? {
        let candidate = currentAnnotation?.tool == .spotlight ? currentAnnotation : existingSpotlightIndex.map { annotations[$0] }
        guard let candidate, candidate.rect.width != 0, candidate.rect.height != 0, !isAnnotationHidden(candidate) else { return nil }
        return candidate
    }

    func setAdjustingSpotlight(_ adjusting: Bool) {
        isAdjustingSpotlight = adjusting
        didRecordSpotlightAdjustment = false
    }

    func updateSpotlight(_ style: SpotlightStyle) {
        var style = style
        style.opacity = min(max(style.opacity, 0), 1)
        guard let index = selectedSpotlightIndex else {
            spotlightDefault = style
            return
        }
        guard annotations[index].spotlight != style else { return }
        if !didRecordSpotlightAdjustment {
            recordHistory()
            didRecordSpotlightAdjustment = isAdjustingSpotlight
        }
        annotations[index].spotlight = style
        markDirty()
    }

    private var selectedPointerIndex: Int? {
        selectedIndex(using: { $0 == .pointer })
    }

    var pointerSizeRange: ClosedRange<CGFloat> {
        isStyleDraft ? ScreenshotToolStyles.Pointer.sizeRange : EmojiAnnotationMath.sideRange(forImageSize: imagePixelSize)
    }

    var pointerSizeForInspector: CGFloat {
        guard let index = selectedPointerIndex else { return isStyleDraft ? defaultPointerSize : newPointerSize }
        let bounds = RotatableAnnotationGeometry.scaledRect(annotations[index].rect, in: imagePixelSize)
        return PointerGeometry.fittedRect(in: bounds).width
    }

    private var newPointerSize: CGFloat {
        EmojiAnnotationMath.clampSidePixels(defaultPointerSize, imageSize: imagePixelSize)
    }

    func setPointerSize(_ value: CGFloat) {
        guard imagePixelSize.width > 0, imagePixelSize.height > 0 else { return }
        let side = max(pointerSizeRange.lowerBound, min(value.rounded(), pointerSizeRange.upperBound))
        guard let index = selectedPointerIndex else {
            defaultPointerSize = side
            return
        }
        guard abs(side - pointerSizeForInspector) > 0.0001 else { return }
        let annotation = annotations[index]
        let bounds = RotatableAnnotationGeometry.scaledRect(annotation.rect, in: imagePixelSize)
        let resized = PointerGeometry.resizedRect(bounds, style: annotation.pointer.style, rotation: annotation.rotation, side: side)
        recordPointerAdjustment()
        annotations[index].rect = normalizedPointerRect(resized)
        markDirty()
    }

    func pointerForInspector() -> PointerAppearance {
        guard let index = selectedPointerIndex else { return pointerDefault }
        return annotations[index].pointer
    }

    func updatePointer(_ pointer: PointerAppearance) {
        guard let index = selectedPointerIndex else {
            pointerDefault = pointer
            return
        }
        guard annotations[index].pointer != pointer else { return }
        recordPointerAdjustment()
        annotations[index].pointer = pointer
        markDirty()
    }

    private func recordPointerAdjustment() {
        if !isAdjustingPointer || !didRecordPointerAdjustment {
            recordHistory()
            didRecordPointerAdjustment = isAdjustingPointer
        }
    }

    func setAdjustingPointer(_ adjusting: Bool) {
        isAdjustingPointer = adjusting
        didRecordPointerAdjustment = false
    }

    func placePointerAnnotation(at position: CGPoint) {
        guard imagePixelSize.width > 0, imagePixelSize.height > 0 else { return }
        let pixelPosition = CGPoint(x: position.x * imagePixelSize.width, y: position.y * imagePixelSize.height)
        let rect = PointerGeometry.rect(placing: pixelPosition, style: pointerDefault.style, side: newPointerSize)
        commitAnnotation(ScreenshotAnnotation(
            tool: .pointer,
            rect: normalizedPointerRect(rect),
            color: .white,
            lineWidth: 0,
            text: "",
            points: [],
            pointer: pointerDefault
        ))
    }

    func placePointerAtCenter() {
        placePointerAnnotation(at: visibleCenter)
    }

    private func normalizedPointerRect(_ rect: CGRect) -> CGRect {
        CGRect(x: rect.minX / imagePixelSize.width, y: rect.minY / imagePixelSize.height,
               width: rect.width / imagePixelSize.width, height: rect.height / imagePixelSize.height)
    }

    private func rememberRecentEmoji(_ emoji: String) {
        guard !isStyleDraft else { return }
        var updated = recentEmoji.filter { $0 != emoji }
        updated.insert(emoji, at: 0)
        if updated.count > EmojiPalette.maximumRecent {
            updated.removeLast(updated.count - EmojiPalette.maximumRecent)
        }
        guard updated != recentEmoji else { return }
        recentEmoji = updated
        styleDefaults.set(updated, forKey: Self.recentEmojiDefaultsKey)
    }

    var inspectorTool: EditTool {
        editableSelectionIndex.map { annotations[$0].tool } ?? (creationCalloutShape == nil ? selectedTool : .callout)
    }

    private var creationCalloutShape: CalloutShape? {
        switch selectedTool {
        case .text: defaultCalloutShape
        case .callout: defaultCalloutShape ?? .rectangle
        default: nil
        }
    }

    var inspectorCalloutShape: CalloutShape? {
        if let index = editableSelectionIndex {
            return annotations[index].tool == .callout ? annotations[index].calloutShape : nil
        }
        return creationCalloutShape
    }

    var defaultTextAppearance: (style: TextBoxStyle, textColor: Color, overrides: TextThemeOverrides) {
        let color = defaultTextColor ?? selectedColor
        let theme = creationCalloutShape?.theme(key: selectedColor, fontSize: textFontSize, imageWidth: imagePixelSize.width)
        var style = defaultTextOverrides.contains(.box) ? textBoxStyle : theme?.style ?? textBoxStyle
        if hasToolStyles && defaultTextOverrides == [.box] {
            let automatic = ScreenshotLookColor(style.backgroundColor).isClear ? selectedColor
                : TextBoxStyle.contrastText(on: style.backgroundColor, fontPixels: textFontSize * imagePixelSize.width / 800)
            return (style, automatic, defaultTextOverrides)
        }
        if defaultTextOverrides == [.box] {
            let paint = lookMarks.textPaint(on: style, shape: creationCalloutShape, overrides: defaultTextOverrides,
                                            fontSize: textFontSize, imageWidth: imagePixelSize.width)
            return (paint.style, paint.color, paint.overrides)
        }
        guard let theme else { return (style, color, defaultTextOverrides) }
        if defaultTextOverrides.contains(.foreground), !defaultTextOverrides.contains(.box) { style.preset = .custom }
        return (style, defaultTextOverrides.contains(.foreground) ? color : theme.textColor, defaultTextOverrides)
    }

    // MARK: - Screenshot Looks

    var canApplyLook: Bool {
        // A press reserves its gesture target, but isn't an edit until it crosses the drag threshold.
        originalImage != nil && !hasCropDraftChanges && !isAdjustingCropSelection && !isEditingText
            && !crossedDragThreshold && currentAnnotation == nil && pendingDragHistoryState == nil
            && !isGroupingTextStyleEdit && !isAdjustingSelectedLineWidth && !isAdjustingSelectedPaint
            && !isAdjustingSelectedArrowShape && !isAdjustingPointer && !isAdjustingLens && !isAdjustingSpotlight
    }

    private var lookMarks: ScreenshotLookMarks {
        let box = defaultTextOverrides.contains(.box)
        let fill = ScreenshotLookColor(textBoxStyle.backgroundColor)
        let border = ScreenshotLookColor(textBoxStyle.borderColor)
        return ScreenshotLookMarks(
            ink: ScreenshotLookColor(selectedColor), gradient: strokeGradient, fillGradient: fillGradient, width: lineWidth, fill: ScreenshotLookColor(selectedFillColor),
            outline: ScreenshotLookColor(outlineColor), outlineWidth: outlineWidth, numeral: ScreenshotLookColor(numberTextColor),
            foreground: defaultTextOverrides.contains(.foreground) ? defaultTextColor.map(ScreenshotLookColor.init) : nil,
            boxFill: box && !fill.isClear ? fill : nil,
            boxBorder: box && textBoxStyle.borderWidth > 0 && !border.isClear ? border : nil
        )
    }

    private var lookCanvas: ScreenshotLookCanvas {
        let backdrop: ScreenshotLookCanvas.Backdrop
        switch backgroundStyle {
        case .transparent: backdrop = .none
        case .solid: backdrop = .solid(ScreenshotLookColor(backgroundColor))
        case .gradient:
            backdrop = .gradient(ScreenshotLookColor(backgroundColor), ScreenshotLookColor(backgroundSecondaryColor),
                                 gradientDirectionDegrees)
        case .wallpaper: backdrop = .keep
        }
        return ScreenshotLookCanvas(backdrop: backdrop, padding: canvasPadding, corners: canvasCornerRadius,
                                    shadow: canvasShadowRadius, layout: canvasLayout)
    }

    private var canvasLayout: ScreenshotLookCanvas.Layout {
        .init(frame: exportFramePreset, horizontal: horizontalExportAlignment,
              vertical: verticalExportAlignment, expand: expandsCanvasForAnnotations)
    }

    private func setLayout(_ layout: ScreenshotLookCanvas.Layout) {
        exportFramePreset = layout.frame
        horizontalExportAlignment = layout.horizontal
        verticalExportAlignment = layout.vertical
        expandsCanvasForAnnotations = layout.expand
    }

    private var styleSlot: ScreenshotStyleSlot {
        ScreenshotStyleSlot(selectedTool, shape: shapeToolKind, callout: creationCalloutShape)
    }

    private var labelDefaults: ScreenshotToolStyles.Label {
        .init(accent: ScreenshotLookColor(selectedColor),
              foreground: defaultTextOverrides.contains(.foreground) ? defaultTextColor.map(ScreenshotLookColor.init) : nil,
              box: defaultTextOverrides.contains(.box) ? .init(textBoxStyle) : nil,
              family: textFontFamily, size: textFontSize, bold: textIsBold, italic: textIsItalic,
              underline: textIsUnderlined, pointerWidth: hasChosenPointerWidth ? calloutPointerWidth : nil)
    }

    private func captureDefaults(into tools: inout ScreenshotToolStyles) {
        tools.shapes = shapeParameters
        tools.arrow = arrowShape
        tools.numeral = ScreenshotLookColor(numberTextColor)
        tools.numberSize = numberSizeMultiplier
        tools.pointer = .init(pointerDefault, size: defaultPointerSize)
        tools.lens = lensDefault
        tools.lensSize = lensSizeDefault
        tools.emoji = selectedEmoji
        tools.image = imageDefault
        tools.redaction = redactionStrength
        tools.pixelate = redactionStrength != .solid && pixelate
    }

    var lookStyle: ScreenshotLookStyle {
        var tools = workingRecipe?.tools ?? ScreenshotToolStyles(marks: lookMarks)
        captureDefaults(into: &tools)
        // Read the previous projection even if the toolbar has already switched to a new kind.
        switch workingRecipe == nil ? styleSlot : projectedSlot {
        case .stroke(let key):
            let outlined = key == "arrow" || key == "line"
            let ink = key == EditTool.pencil.settingID ? nil : strokeGradient
            tools.strokes[key] = .init(ink: ScreenshotLookColor(selectedColor),
                                       gradient: ink?.preset, strokeGradient: ink?.custom,
                                       fillGradient: ShapeKind(rawValue: key)?.isClosed == true ? fillGradient : nil, width: lineWidth,
                                       fill: ScreenshotLookColor(selectedFillColor), outline: ScreenshotLookColor(outlineColor),
                                       outlineWidth: outlineWidth, alignment: outlined ? outlineAlignment : strokeAlignment,
                                       start: startCap, end: endCap, join: lineJoin)
        case .text(let key): tools.labels[key] = labelDefaults
        case .number: tools.badge = ScreenshotLookColor(selectedColor)
        case .other: break
        }
        return ScreenshotLookStyle(canvas: lookCanvas, tools: tools)
    }

    private func switchStyleSlot() {
        guard workingRecipe != nil, projectedSlot != styleSlot else { return }
        let updated = lookStyle
        workingRecipe = updated
        loadSlot(from: updated.tools)
    }

    private func loadSlot(from tools: ScreenshotToolStyles) {
        projectedSlot = styleSlot
        switch projectedSlot {
        case .stroke(let key):
            guard let stroke = tools.strokes[key] else { return }
            selectedColor = stroke.ink.color
            strokeGradient = stroke.paint
            fillGradient = stroke.fillGradient
            lineWidth = stroke.width
            selectedFillColor = stroke.fill.color
            outlineColor = stroke.outline.color
            outlineWidth = stroke.outlineWidth
            if selectedTool.usesOutline { outlineAlignment = stroke.alignment }
            else { strokeAlignment = stroke.alignment }
            startCap = stroke.start
            endCap = stroke.end
            lineJoin = stroke.join
        case .text(let key):
            guard let label = tools.labels[key] else { return }
            loadLabel(label)
        case .number: selectedColor = tools.badge.color
        case .other: break
        }
    }

    private func loadLabel(_ label: ScreenshotToolStyles.Label) {
        selectedColor = label.accent.color
        textFontFamily = label.family
        textFontSize = label.size
        textIsBold = label.bold
        textIsItalic = label.italic
        textIsUnderlined = label.underline
        defaultTextColor = label.foreground?.color
        defaultTextOverrides = []
        if label.foreground != nil { defaultTextOverrides.insert(.foreground) }
        if label.box != nil { defaultTextOverrides.insert(.box) }
        textBoxStyle = label.box?.style ?? .plain
        calloutPointerWidth = label.pointerWidth ?? 24 * 800 / max(1, imagePixelSize.width)
        hasChosenPointerWidth = label.pointerWidth != nil
    }

    private func loadDefaults(_ tools: ScreenshotToolStyles) {
        shapeParameters = tools.shapes
        arrowShape = tools.arrow
        numberTextColor = tools.numeral.color
        numberSizeMultiplier = tools.numberSize
        pointerDefault = tools.pointer.appearance
        defaultPointerSize = tools.pointer.size
        lensDefault = tools.lens
        lensSizeDefault = tools.lensSize
        selectedEmoji = tools.emoji
        imageDefault = tools.image
        redactionStrength = tools.redaction
        pixelate = tools.pixelate
    }

    private func installRecipe(_ recipe: ScreenshotLookStyle) {
        workingRecipe = recipe
        loadDefaults(recipe.tools)
        loadSlot(from: recipe.tools)
    }

    /// Called on a disposable sample model, never the Settings draft or an open document.
    func renderStyleSample(on window: NSImage, tool: EditTool, shape: ShapeKind? = nil, callout: CalloutShape? = nil) -> CGImage? {
        precondition(isStyleDraft && originalImage == nil)
        originalImage = window
        if backgroundStyle == .wallpaper {
            backgroundStyle = .solid
            backgroundColor = ScreenshotLookColor(rawValue: 0xFF697790).color
        }
        let center = CGPoint(x: 0.5, y: 0.72)
        let button = CGPoint(x: 0.78, y: 0.39)
        func drag(_ kind: EditTool, _ start: CGPoint, _ end: CGPoint) {
            selectedTool = kind
            updateToolDrag(kind, start: start, current: end, isAspectLocked: false, displaySize: imagePixelSize)
            if let mark = currentAnnotation { commitAnnotation(mark) }
            currentAnnotation = nil
        }
        func label(_ text: String, at point: CGPoint) {
            selectedTool = .text
            setCalloutShape(callout)
            beginText(at: point, centered: true)
            textEditValue = text
            commitTextAnnotation()
        }
        selectedTool = tool
        switch tool {
        case .background:
            drag(.rectangle, CGPoint(x: 0.63, y: 0.24), CGPoint(x: 0.93, y: 0.55))
            drag(.arrow, CGPoint(x: 0.52, y: 0.8), CGPoint(x: 0.64, y: 0.53))
            selectedTool = .number
            // Straddle the image edge so the expand-to-fit switch has a visible effect.
            placeNumberAnnotation(at: CGPoint(x: 0.01, y: 0.75))
            label(L10n.text("EditorLabelShare"), at: CGPoint(x: 0.32, y: 0.75))
        case .rectangle, .circle, .shape:
            if let shape { selectShapeTool(shape) }
            drag(selectedTool, CGPoint(x: 0.62, y: 0.15), CGPoint(x: 0.94, y: 0.64))
        case .arrow, .line:
            drag(tool, CGPoint(x: 0.45, y: 0.68), CGPoint(x: 0.68, y: 0.44))
        case .pencil:
            let start = CGPoint(x: 0.35, y: 0.75)
            for step in 1...24 {
                let t = CGFloat(step) / 24
                let point = CGPoint(x: start.x + 0.3 * t, y: start.y - 0.1 * sin(2 * .pi * t))
                updateToolDrag(tool, start: start, current: point, isAspectLocked: false, displaySize: imagePixelSize)
            }
            if let mark = currentAnnotation { commitAnnotation(mark) }
        case .text, .callout:
            label(L10n.text("EditorLabelShare"), at: center)
        case .number: placeNumberAnnotation(at: center)
        case .emoji: placeEmojiAnnotation(at: center)
        case .image:
            guard let pixels = ScreenshotStyleSample.image else { return nil }
            placeImageAnnotation(pixels)
        case .pointer:
            let tip = PointerGeometry.hotspot(for: pointerDefault.style)
            let centered = CGPoint(x: 0.5 + (tip.x - 0.5) * newPointerSize / imagePixelSize.width,
                                   y: 0.5 + (tip.y - 0.5) * newPointerSize / imagePixelSize.height)
            placePointerAnnotation(at: newPointerSize <= 135 ? button : centered)
        case .magnify:
            placeLens(at: lensSizePercent <= 60 ? button : CGPoint(x: 0.65, y: 0.5))
        case .blur:
            drag(.blur, CGPoint(x: 0.06, y: 0.23), CGPoint(x: 0.43, y: 0.4))
        case .move, .crop, .spotlight: return nil
        }
        guard let mark = annotations.first,
              let image = renderFinalImage(includesExportDecorations: tool == .background)?.cgImage else { return nil }
        if tool == .background { return image }
        let bounds = tool == .blur ? scaledRect(mark.rect, imageSize: imagePixelSize, origin: .zero) : annotationPixelBounds(mark)
        let width = min(imagePixelSize.width, max(240, bounds.width + 64))
        let height = min(imagePixelSize.height, max(140, bounds.height + 64))
        let detail = CGRect(x: max(0, min(bounds.midX - width / 2, imagePixelSize.width - width)),
                            y: max(0, min(bounds.midY - height / 2, imagePixelSize.height - height)),
                            width: width, height: height)
        return image.cropping(to: detail.integral)
    }

    func activeLook(in catalog: ScreenshotLookCatalog) -> ScreenshotLook? {
        guard let id = lookAssociation?.id else { return nil }
        return catalog.looks.first { $0.id == id }
    }

    func isModified(_ look: ScreenshotLook) -> Bool {
        guard let active = lookAssociation, active.id == look.id else { return false }
        // A local image can remain in place of the saved background. A changed recipe in another
        // window, on the other hand, should compare against that window's new saved values.
        return lookStyle != (active.saved == look.style ? active.applied : look.style)
    }

    func associateLook(_ look: ScreenshotLook?) {
        flushDefaultTools()
        usesDefaultTools = false
        lookAssociation = look.map { EditorLookAssociation(id: $0.id, saved: $0.style, applied: lookStyle) }
    }

    func defaultLookPreview() -> ScreenshotLookStyle? {
        guard let toolPreferences, let initialToolDefaults else { return nil }
        do {
            let tools = try toolPreferences.load(over: initialToolDefaults)
            return ScreenshotLookStyle(canvas: lookCanvas, tools: tools)
        } catch {
            reportDefaultToolsError(L10n.format("ShotRecoveryLoadDefaultsFailed", error.localizedDescription))
            return nil
        }
    }

    func applyDefaultTools() {
        flushDefaultTools()
        guard let recipe = defaultLookPreview() else { return }
        usesDefaultTools = false
        installRecipe(recipe)
        lookAssociation = nil
        lastDefaultTools = lookStyle.tools
        usesDefaultTools = true
        defaultToolsError = nil
    }

    private func scheduleDefaultToolsSave() {
        guard usesDefaultTools && !defaultToolsSaveScheduled else { return }
        defaultToolsSaveScheduled = true
        // One action can set related properties (like text color and its override flag).
        Task { @MainActor in
            defaultToolsSaveScheduled = false
            flushDefaultTools()
        }
    }

    func flushDefaultTools() {
        guard usesDefaultTools, let toolPreferences, let initialToolDefaults, let lastDefaultTools else { return }
        let tools = lookStyle.tools
        guard tools != lastDefaultTools else { return }
        do {
            try toolPreferences.remember(from: lastDefaultTools, to: tools, fallback: initialToolDefaults)
            self.lastDefaultTools = tools
            defaultToolsError = nil
        } catch {
            reportDefaultToolsError(L10n.format("ShotRecoveryRememberDefaultsFailed", error.localizedDescription))
        }
    }

    private func reportDefaultToolsError(_ description: String) {
        guard defaultToolsError != description else { return }
        defaultToolsError = description
        AccessibilityAnnouncementService.shared.announce(description, priority: .medium)
    }

    func applyLook(_ look: ScreenshotLook) {
        guard canApplyLook else { return }
        flushDefaultTools()
        let current = lookCanvas
        let next = look.style.canvas.over(current)
        let before = next != current ? lookState(includingSharedDefaults: true) : nil
        usesDefaultTools = false
        installRecipe(look.style)
        setLookCanvas(next)
        associateLook(look)
        if let before {
            pushHistory(.look(before: before, after: lookState()))
            markDirty()
        }
    }

    private func setLookCanvas(_ next: ScreenshotLookCanvas) {
        isBrowsingBackgroundImages = false
        if lookCanvas.backdrop != next.backdrop {
            switch next.backdrop {
            case .none:
                backgroundStyle = .transparent
                selectedBackgroundPresetID = "transparent"
            case .solid(let color):
                backgroundStyle = .solid
                selectedBackgroundPresetID = "custom-solid"
                backgroundColor = color.color
            case .gradient(let first, let second, let direction):
                backgroundStyle = .gradient
                selectedBackgroundPresetID = "custom-gradient"
                backgroundColor = first.color
                backgroundSecondaryColor = second.color
                gradientDirectionDegrees = direction
            case .keep:
                if isStyleDraft { backgroundStyle = .wallpaper }
            }
        }
        setLayout(next.layout)
        // Bypass the manual background picker's starter padding, including for an explicit zero.
        canvasPadding = next.padding
        canvasCornerRadius = next.corners
        canvasShadowRadius = next.shadow
    }

    private func lookState(includingSharedDefaults: Bool = false) -> EditorLookState {
        var shared: ScreenshotToolStyles?
        if includingSharedDefaults && workingRecipe == nil {
            var defaults = ScreenshotToolStyles(marks: lookMarks)
            captureDefaults(into: &defaults)
            defaults.labels["plain"] = labelDefaults
            shared = defaults
        }
        return EditorLookState(
            association: lookAssociation, ink: selectedColor, fill: selectedFillColor,
            outline: outlineColor, numeral: numberTextColor, gradient: strokeGradient, fillGradient: fillGradient, width: lineWidth, outlineWidth: outlineWidth,
            textColor: defaultTextColor, box: textBoxStyle, overrides: defaultTextOverrides,
            background: backgroundStyle, primary: backgroundColor, secondary: backgroundSecondaryColor,
            direction: gradientDirectionDegrees,
            preset: backgroundStyle == .wallpaper ? nil : selectedBackgroundPresetID,
            padding: canvasPadding, corners: canvasCornerRadius, shadow: canvasShadowRadius,
            layout: canvasLayout, recipe: hasToolStyles ? lookStyle : nil,
            usesDefaultTools: usesDefaultTools,
            sharedDefaults: shared, strokeAlignment: strokeAlignment, outlineAlignment: outlineAlignment,
            startCap: startCap, endCap: endCap, join: lineJoin
        )
    }

    private func restoreLook(_ state: EditorLookState) {
        flushDefaultTools()
        usesDefaultTools = false
        if let defaults = state.sharedDefaults {
            loadDefaults(defaults)
            if let label = defaults.labels["plain"] { loadLabel(label) }
            strokeAlignment = state.strokeAlignment
            outlineAlignment = state.outlineAlignment
            startCap = state.startCap
            endCap = state.endCap
            lineJoin = state.join
            textBoxStyle = state.box
        }
        workingRecipe = nil
        projectedSlot = .other
        lookAssociation = state.association
        selectedColor = state.ink
        strokeGradient = state.gradient
        fillGradient = state.fillGradient
        selectedFillColor = state.fill
        lineWidth = state.width
        outlineColor = state.outline
        outlineWidth = state.outlineWidth
        numberTextColor = state.numeral
        defaultTextColor = state.textColor
        defaultTextOverrides = state.overrides
        textBoxStyle.backgroundColor = state.box.backgroundColor
        textBoxStyle.borderColor = state.box.borderColor
        textBoxStyle.preset = state.box.preset
        isBrowsingBackgroundImages = false
        if backgroundStyle != .wallpaper, let preset = state.preset {
            backgroundStyle = state.background
            selectedBackgroundPresetID = preset
            backgroundColor = state.primary
            backgroundSecondaryColor = state.secondary
            gradientDirectionDegrees = state.direction
        }
        canvasPadding = state.padding
        canvasCornerRadius = state.corners
        setLayout(state.layout)
        canvasShadowRadius = state.shadow
        if let recipe = state.recipe { installRecipe(recipe) }
        if state.usesDefaultTools {
            lastDefaultTools = lookStyle.tools
            usesDefaultTools = true
        }
    }

    var restyleCount: Int {
        let marks = lookStyle
        return annotations.count { marks.restyled($0, imageWidth: imagePixelSize.width) != nil }
    }

    func restyleExistingMarkup() {
        guard canApplyLook else { return }
        let marks = lookStyle
        var result = annotations
        var changed = false
        for (index, annotation) in annotations.enumerated() {
            if let restyled = marks.restyled(annotation, imageWidth: imagePixelSize.width) {
                result[index] = restyled
                changed = true
            }
        }
        guard changed else { return }
        recordHistory()
        annotations = result
        markDirty()
    }

    // MARK: - Background

    func applyBackgroundPreset(_ preset: ExportBackgroundPreset) {
        isBrowsingBackgroundImages = false
        selectedBackgroundPresetID = preset.id
        backgroundStyle = preset.style
        backgroundColor = preset.primary
        if let secondary = preset.secondary {
            backgroundSecondaryColor = secondary
        }
        ensureBackgroundPadding()
        markDirty()
    }

    func applyCustomSolidBackground() {
        selectedBackgroundPresetID = "custom-solid"
        backgroundStyle = .solid
        ensureBackgroundPadding()
        markDirty()
    }

    func applyCustomGradientBackground() {
        selectedBackgroundPresetID = "custom-gradient"
        backgroundStyle = .gradient
        ensureBackgroundPadding()
        markDirty()
    }

    func applyGalleryBackground(_ item: BackgroundGalleryItem) {
        guard let image = NSImage(contentsOf: item.imageURL),
              image.cgImage(forProposedRect: nil, context: nil, hints: nil) != nil else {
            SaveService.shared.showError(L10n.format("BackdropLoadError", item.displayName))
            return
        }
        wallpaperImage = image
        isBrowsingBackgroundImages = false
        wallpaperPresetID = item.id
        selectedBackgroundPresetID = item.id
        backgroundStyle = .wallpaper
        ensureBackgroundPadding()
        markDirty()
    }

    func chooseWallpaperBackground() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.image]
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = false
        panel.canChooseFiles = true

        if panel.runModal() == .OK,
           let url = panel.url,
           let image = NSImage(contentsOf: url) {
            wallpaperImage = image
            isBrowsingBackgroundImages = false
            wallpaperPresetID = "wallpaper"
            selectedBackgroundPresetID = "wallpaper"
            backgroundStyle = .wallpaper
            ensureBackgroundPadding()
            markDirty()
        }
    }

    func clearWallpaperBackground() {
        isBrowsingBackgroundImages = false
        wallpaperImage = nil
        selectedBackgroundPresetID = "transparent"
        backgroundStyle = .transparent
        markDirty()
    }

    var backgroundStyleSelection: ExportBackgroundStyle {
        isBrowsingBackgroundImages ? .wallpaper : backgroundStyle
    }

    func setBackgroundStyle(_ style: ExportBackgroundStyle) {
        if isStyleDraft {
            backgroundStyle = style
            selectedBackgroundPresetID = "custom"
            return
        }
        isBrowsingBackgroundImages = style == .wallpaper && wallpaperImage == nil
        guard !isBrowsingBackgroundImages,
              style != backgroundStyle || (style != .transparent && canvasPadding == 0) else { return }
        switch style {
        case .solid:
            applyCustomSolidBackground()
        case .gradient:
            applyCustomGradientBackground()
        case .wallpaper:
            selectedBackgroundPresetID = wallpaperPresetID
            backgroundStyle = .wallpaper
            ensureBackgroundPadding()
            markDirty()
        case .transparent:
            selectedBackgroundPresetID = "transparent"
            backgroundStyle = .transparent
            markDirty()
        }
    }

    private func ensureBackgroundPadding() {
        if !isStyleDraft && backgroundStyle != .transparent && canvasPadding == 0 {
            canvasPadding = 48
        }
    }

    var hasAnnotations: Bool {
        !annotations.isEmpty
    }

    var hasCropSelection: Bool {
        cropRect != nil
    }

    /// True when the crop draft differs from the applied frame, so Apply would change the output.
    var hasCropDraftChanges: Bool {
        guard cropRect != nil else { return false }
        guard let pixels = cropSelectionPixelRect else { return true }
        return pixels != (appliedCropPixelRect ?? fullImagePixelRect)
    }

    /// The pending selection in image pixels, exactly as Apply Crop would cut it.
    var cropSelectionPixelRect: CGRect? {
        guard let cropRect else { return nil }
        return ScreenshotEditorCropMath.pixelRect(for: cropRect, imageSize: imagePixelSize)
    }

    var cropSelectionPixelSize: CGSize? {
        cropSelectionPixelRect?.size
    }

    /// Step for VoiceOver actions, which are too slow to repeat one pixel at a time.
    var cropCoarseStepPixels: CGFloat {
        max(10, (max(imagePixelSize.width, imagePixelSize.height) * 0.02).rounded())
    }

    var canApplyCrop: Bool {
        !isEditingText && !isAdjustingCropSelection && cropSelectionPixelSize != nil && hasCropDraftChanges
    }

    var hasUnsavedChanges: Bool {
        if hasPendingChanges || hasCropDraftChanges {
            return true
        }

        if backgroundStyle != initialBackgroundStyle {
            return true
        }

        if selectedBackgroundPresetID != initialSelectedBackgroundPresetID {
            return true
        }

        if (wallpaperImage != nil) != initialWallpaperPresent {
            return true
        }

        if !colorsEqual(backgroundColor, initialBackgroundColor) || !colorsEqual(backgroundSecondaryColor, initialBackgroundSecondaryColor) {
            return true
        }

        if backgroundStyle == .gradient &&
            abs(gradientDirectionDegrees - initialGradientDirectionDegrees) > 0.0001 {
            return true
        }

        if abs(canvasPadding - initialCanvasPadding) > 0.0001 ||
            abs(canvasCornerRadius - initialCanvasCornerRadius) > 0.0001 ||
            abs(canvasShadowRadius - initialCanvasShadowRadius) > 0.0001 ||
            exportFramePreset != initialExportFramePreset ||
            horizontalExportAlignment != initialHorizontalExportAlignment ||
            verticalExportAlignment != initialVerticalExportAlignment {
            return true
        }

        // The toggle only changes the export when there are annotations it could expand or clip.
        if effectiveExpandsCanvasForAnnotations != (initialExpandsCanvasForAnnotations && appliedCropPixelRect == nil)
            && !annotations.isEmpty {
            return true
        }

        return false
    }

    var showsAnyStyleControls: Bool {
        primaryStyleControlsVisible || showsLineWidthControl || showsArrowStyleControl || showsNumberSizeControl || showsRedactionStrengthControl || showsTextStyleControls || showsEmojiPicker || inspectorTool == .image || inspectorTool == .pointer || inspectorTool == .magnify || inspectorTool == .spotlight || showsRotationControl
    }

    var showsTextStyleControls: Bool {
        inspectorTool == .text || inspectorTool == .callout
    }

    private var primaryStyleControlsVisible: Bool {
        switch inspectorTool {
        case .rectangle, .circle, .shape, .arrow, .line, .pencil, .text, .callout, .number:
            return true
        case .move, .background, .crop, .blur, .emoji, .image, .pointer, .magnify, .spotlight:
            return false
        }
    }

    var availableTextFontFamilies: [String] {
        [textSystemFontFamily] + NSFontManager.shared.availableFontFamilies.sorted()
    }

    func selectedTextFontFamily() -> String? {
        guard selectedAnnotationIsText, let index = selectedAnnotationIndex else { return nil }
        return annotations[index].fontFamily
    }

    func selectedTextBold() -> Bool? {
        guard selectedAnnotationIsText, let index = selectedAnnotationIndex else { return nil }
        return annotations[index].isBold
    }

    func selectedTextItalic() -> Bool? {
        guard selectedAnnotationIsText, let index = selectedAnnotationIndex else { return nil }
        return annotations[index].isItalic
    }

    func selectedTextUnderline() -> Bool? {
        guard selectedAnnotationIsText, let index = selectedAnnotationIndex else { return nil }
        return annotations[index].isUnderlined
    }

    func selectedTextFontSize() -> CGFloat? {
        guard selectedAnnotationIsText, let index = selectedAnnotationIndex else { return nil }
        return annotations[index].fontSize
    }

    func selectedTextColor() -> Color? {
        guard selectedAnnotationIsText, let index = selectedAnnotationIndex else { return nil }
        return annotations[index].color
    }

    func selectedShapeColor() -> Color? {
        guard let index = selectedShapeIndex else { return nil }
        return annotations[index].color
    }

    func selectedStrokeColor() -> Color? {
        selectedShapeColor()
    }

    var inspectorGradient: MarkGradient? {
        guard inspectorTool.usesGradient else { return nil }
        if let index = selectedShapeIndex { return annotations[index].gradient }
        return strokeGradient
    }

    func setStrokeGradient(_ gradient: MarkGradient?) {
        guard inspectorTool.usesGradient, inspectorGradient != gradient else { return }
        if let index = selectedShapeIndex {
            recordPaintHistory()
            annotations[index].gradient = gradient
            markDirty()
        } else {
            strokeGradient = gradient
        }
    }

    func setStrokeColor(_ color: Color, keepingGradient: Bool = false) {
        if !updateSelectedShapeColor(color, keepingGradient: keepingGradient) {
            selectedColor = color
            if !keepingGradient { strokeGradient = nil }
        }
    }

    @discardableResult
    func updateSelectedShapeColor(_ color: Color, keepingGradient: Bool = false) -> Bool {
        guard let index = selectedShapeIndex else { return false }
        let gradient = keepingGradient ? annotations[index].gradient : nil
        guard gradient != annotations[index].gradient || !colorsEqual(annotations[index].color, color) else { return true }
        recordPaintHistory()
        annotations[index].color = color
        annotations[index].gradient = gradient
        markDirty()
        return true
    }

    @discardableResult
    func updateSelectedStrokeColor(_ color: Color) -> Bool {
        updateSelectedShapeColor(color)
    }

    func selectedShapeFillColor() -> Color? {
        guard let index = selectedFillableShapeIndex else { return nil }
        return annotations[index].fillColor
    }

    var inspectorFillGradient: MarkGradient? {
        if let index = selectedFillableShapeIndex { return annotations[index].fillGradient }
        return fillGradient
    }

    func setFillGradient(_ gradient: MarkGradient?) {
        let current = selectedShapeFillColor() ?? selectedFillColor
        let color: Color
        if let gradient, inspectorFillGradient == nil, ScreenshotLookColor(current).isClear {
            color = Color(studioHex: gradient.start)
        } else {
            color = current
        }
        setShapeFill(color, gradient: gradient)
    }

    func setShapeFill(_ color: Color, gradient: MarkGradient? = nil) {
        if !updateSelectedShapeFillColor(color, gradient: gradient) {
            selectedFillColor = color
            fillGradient = gradient
        }
    }

    @discardableResult
    func updateSelectedShapeFillColor(_ color: Color, gradient: MarkGradient? = nil) -> Bool {
        guard let index = selectedFillableShapeIndex else { return false }
        guard annotations[index].fillGradient != gradient || !colorsEqual(annotations[index].fillColor, color) else { return true }
        recordPaintHistory()
        annotations[index].fillColor = color
        annotations[index].fillGradient = gradient
        markDirty()
        return true
    }

    private func recordPaintHistory() {
        if !isAdjustingSelectedPaint || !didRecordPaintAdjustment {
            recordHistory()
            didRecordPaintAdjustment = isAdjustingSelectedPaint
        }
    }

    func selectedShapeLineWidth() -> CGFloat? {
        guard let index = selectedShapeIndex else { return nil }
        return annotations[index].lineWidth
    }

    @discardableResult
    func updateSelectedShapeLineWidth(_ lineWidth: CGFloat) -> Bool {
        guard let index = selectedShapeIndex else { return false }
        guard annotations[index].lineWidth != lineWidth else { return true }
        if !isAdjustingSelectedLineWidth || !didRecordLineWidthAdjustment {
            recordHistory()
            didRecordLineWidthAdjustment = isAdjustingSelectedLineWidth
        }
        annotations[index].lineWidth = lineWidth
        markDirty()
        return true
    }

    func textBoxStyleForInspector() -> TextBoxStyle {
        guard selectedAnnotationIsText, let index = selectedAnnotationIndex else {
            return defaultTextAppearance.style
        }
        return annotations[index].textBoxStyle
    }

    private func textAccent(for shape: CalloutShape?) -> Color {
        let key = shape?.rawValue ?? "plain"
        if projectedSlot == .text(key) { return selectedColor }
        return workingRecipe?.tools.labels[key]?.accent.color ?? selectedColor
    }

    func resolvedTextPreset(_ preset: TextBoxPreset) -> (style: TextBoxStyle, textColor: Color) {
        TextBoxStyle.resolved(preset, currentTextColor: selectedTextColor() ?? defaultTextAppearance.textColor,
                              key: textAccent(for: inspectorCalloutShape), fontSize: selectedTextFontSize() ?? textFontSize,
                              imageWidth: imagePixelSize.width)
    }

    var usesAutomaticPointerWidth: Bool { !hasChosenPointerWidth }
    var usesAutomaticTextColor: Bool { !defaultTextOverrides.contains(.foreground) }

    func setTextAccent(_ color: Color) {
        selectedColor = color
        let preset = textBoxStyle.preset
        if defaultTextOverrides.contains(.box) && (preset == .solid || preset == .outline) {
            textBoxStyle = resolvedTextPreset(preset).style
        }
    }

    func resetCalloutPointerWidth() {
        calloutPointerWidth = 24 * 800 / max(1, imagePixelSize.width)
        hasChosenPointerWidth = false
    }

    func useAutomaticTextColor() {
        defaultTextColor = nil
        defaultTextOverrides.remove(.foreground)
    }

    func resetTextAppearance() {
        useAutomaticTextColor()
        defaultTextOverrides.remove(.box)
        textBoxStyle = .plain
    }

    private func startingPointerWidth(fontSize: CGFloat) -> CGFloat {
        hasChosenPointerWidth ? calloutPointerWidth : max(calloutPointerWidth, min(120, 0.75 * fontSize))
    }

    func applyTextBoxPreset(_ preset: TextBoxPreset) {
        guard preset != .custom else { return }
        let resolved = resolvedTextPreset(preset)
        if selectedAnnotationIsText, let index = selectedAnnotationIndex {
            var candidate = annotations[index]
            candidate.textBoxStyle = resolved.style
            candidate.color = resolved.textColor
            if preset == .plain { candidate.textThemeOverrides.remove(.box) }
            else { candidate.textThemeOverrides = [.box, .foreground] }
            guard calloutFits(candidate) else { return }
            recordHistory()
            applyCalloutReflowOrAssign(candidate, at: index)
        } else if selectedTool.toolbarTool == .text {
            textBoxStyle = resolved.style
            if hasToolStyles {
                defaultTextColor = nil
                defaultTextOverrides = preset == .plain ? [] : [.box]
            } else {
                defaultTextColor = resolved.textColor
                if preset == .plain { defaultTextOverrides.remove(.box) }
                else { defaultTextOverrides = [.box, .foreground] }
            }
        }
    }

    @discardableResult
    func updateTextColor(_ color: Color) -> Bool {
        if selectedAnnotationIsText, let index = selectedAnnotationIndex {
            recordHistory()
            annotations[index].color = color
            annotations[index].textThemeOverrides.insert(.foreground)
            if annotations[index].textBoxStyle.preset != .plain {
                annotations[index].textBoxStyle.preset = .custom
            }
            markDirty()
            return true
        }
        guard selectedTool.toolbarTool == .text else { return false }
        defaultTextOverrides.insert(.foreground)
        defaultTextColor = color
        if textBoxStyle.preset != .plain {
            textBoxStyle.preset = .custom
        }
        return true
    }

    func updateTextBoxBackgroundColor(_ color: Color) {
        updateTextBoxStyle { style in
            style.backgroundColor = color
            style.markCustom()
        }
    }

    func updateTextBoxBorderColor(_ color: Color) {
        updateTextBoxStyle { style in
            style.borderColor = color
            style.markCustom()
        }
    }

    func updateTextBoxBorderWidth(_ width: CGFloat) {
        updateTextBoxStyle { style in
            style.borderWidth = width
            style.markCustom()
        }
    }

    func updateTextBoxPadding(_ padding: CGFloat) {
        updateTextBoxStyle { style in
            style.padding = padding
            style.markCustom()
        }
    }

    func updateTextBoxCornerRadius(_ radius: CGFloat) {
        updateTextBoxStyle { style in
            style.cornerRadius = radius
            style.markCustom()
        }
    }

    func beginSelectedTextStyleEdit() {
        guard !isGroupingTextStyleEdit, selectedAnnotationIsText else { return }
        recordHistory()
        isGroupingTextStyleEdit = true
    }

    func endSelectedTextStyleEdit() {
        isGroupingTextStyleEdit = false
    }

    func beginSelectedTextFontSizeEdit() {
        beginSelectedTextStyleEdit()
    }

    func endSelectedTextFontSizeEdit() {
        endSelectedTextStyleEdit()
    }

    private func updateTextBoxStyle(_ mutation: (inout TextBoxStyle) -> Void) {
        if selectedAnnotationIsText, let index = selectedAnnotationIndex {
            var candidate = annotations[index]
            mutation(&candidate.textBoxStyle)
            candidate.textThemeOverrides = [.box, .foreground]
            guard calloutFits(candidate) else { return }
            if !isGroupingTextStyleEdit {
                recordHistory()
            }
            applyCalloutReflowOrAssign(candidate, at: index)
        } else if selectedTool.toolbarTool == .text {
            let appearance = defaultTextAppearance
            textBoxStyle = appearance.style
            if !hasToolStyles || !usesAutomaticTextColor {
                defaultTextColor = appearance.textColor
                defaultTextOverrides.insert(.foreground)
            }
            mutation(&textBoxStyle)
            defaultTextOverrides.insert(.box)
        }
    }

    @discardableResult
    func updateSelectedTextFontFamily(_ family: String) -> Bool {
        guard selectedAnnotationIsText, let index = selectedAnnotationIndex else { return false }
        var candidate = annotations[index]
        candidate.fontFamily = family
        guard calloutFits(candidate) else { return true }
        recordHistory()
        applyCalloutReflowOrAssign(candidate, at: index)
        return true
    }

    @discardableResult
    func updateSelectedTextBold(_ isBold: Bool) -> Bool {
        guard selectedAnnotationIsText, let index = selectedAnnotationIndex else { return false }
        var candidate = annotations[index]
        candidate.isBold = isBold
        guard calloutFits(candidate) else { return true }
        recordHistory()
        applyCalloutReflowOrAssign(candidate, at: index)
        return true
    }

    @discardableResult
    func updateSelectedTextItalic(_ isItalic: Bool) -> Bool {
        guard selectedAnnotationIsText, let index = selectedAnnotationIndex else { return false }
        var candidate = annotations[index]
        candidate.isItalic = isItalic
        guard calloutFits(candidate) else { return true }
        recordHistory()
        applyCalloutReflowOrAssign(candidate, at: index)
        return true
    }

    @discardableResult
    func updateSelectedTextUnderline(_ isUnderlined: Bool) -> Bool {
        guard selectedAnnotationIsText, let index = selectedAnnotationIndex else { return false }
        recordHistory()
        annotations[index].isUnderlined = isUnderlined
        markDirty()
        return true
    }

    /// Resizes the selected text. Its box scales with the font around the same center, as a
    /// handle resize does, so the glyphs keep fitting.
    @discardableResult
    func updateSelectedTextFontSize(_ size: CGFloat) -> Bool {
        guard selectedAnnotationIsText, let index = selectedAnnotationIndex else { return false }
        let oldSize = annotations[index].fontSize
        guard size != oldSize else { return true }
        if annotations[index].tool == .callout {
            var candidate = annotations[index]
            candidate.fontSize = size
            if !candidate.textThemeOverrides.contains(.box) {
                // A look that has not been adjusted keeps its room and rounding in step with the text.
                candidate.textBoxStyle.padding = TextBoxStyle.fittedPadding(fontSize: size)
                candidate.textBoxStyle.cornerRadius = TextBoxStyle.fittedCornerRadius(fontSize: size)
                if candidate.textBoxStyle.preset == .solid, !candidate.textThemeOverrides.contains(.foreground) {
                    // Smaller text needs more contrast against a solid fill than large text does.
                    candidate.color = TextBoxStyle.contrastText(on: candidate.textBoxStyle.backgroundColor,
                                                                fontPixels: size * imagePixelSize.width / 800)
                }
            }
            guard calloutFits(candidate) else { return true }
            if !isGroupingTextStyleEdit { recordHistory() }
            applyCalloutReflowOrAssign(candidate, at: index)
            return true
        }
        if !isGroupingTextStyleEdit {
            recordHistory()
        }
        let scale = size / max(oldSize, 1)
        let rect = annotations[index].rect
        annotations[index].rect = CGRect(
            x: rect.midX - rect.width * scale / 2,
            y: rect.midY - rect.height * scale / 2,
            width: rect.width * scale,
            height: rect.height * scale
        )
        annotations[index].fontSize = size
        markDirty()
        return true
    }

    /// Canvas units per source-image pixel for an image drawn at `imageSize`.
    func displayScale(forImageSize imageSize: CGSize) -> CGFloat {
        imagePixelSize.width > 0 ? imageSize.width / imagePixelSize.width : 1
    }

    func setAdjustingSelectedLineWidth(_ isAdjusting: Bool) {
        isAdjustingSelectedLineWidth = isAdjusting
        didRecordLineWidthAdjustment = false
    }

    func setAdjustingSelectedPaint(_ isAdjusting: Bool) {
        isAdjustingSelectedPaint = isAdjusting
        didRecordPaintAdjustment = false
    }

    private func selectedIndex(using uses: (EditTool) -> Bool) -> Int? {
        guard let index = editableSelectionIndex, uses(annotations[index].tool) else {
            return nil
        }
        return index
    }

    private func selectedIndex(where matches: (ScreenshotAnnotation) -> Bool) -> Int? {
        guard let index = editableSelectionIndex, matches(annotations[index]) else {
            return nil
        }
        return index
    }

    func selectedStartCap() -> StrokeCap? {
        selectedIndex(where: { $0.usesStartCap }).map { annotations[$0].startCap }
    }

    @discardableResult
    func updateSelectedStartCap(_ cap: StrokeCap) -> Bool {
        guard let index = selectedIndex(where: { $0.usesStartCap }) else { return false }
        guard annotations[index].startCap != cap else { return true }
        recordHistory()
        annotations[index].startCap = cap
        markDirty()
        return true
    }

    func selectedEndCap() -> StrokeCap? {
        selectedIndex(where: { $0.usesEndCap }).map { annotations[$0].endCap }
    }

    @discardableResult
    func updateSelectedEndCap(_ cap: StrokeCap) -> Bool {
        guard let index = selectedIndex(where: { $0.usesEndCap }) else { return false }
        guard annotations[index].endCap != cap else { return true }
        recordHistory()
        annotations[index].endCap = cap
        markDirty()
        return true
    }

    func selectedLineJoin() -> StrokeJoin? {
        selectedIndex(where: { $0.usesJoin }).map { annotations[$0].lineJoin }
    }

    @discardableResult
    func updateSelectedLineJoin(_ join: StrokeJoin) -> Bool {
        guard let index = selectedIndex(where: { $0.usesJoin }) else { return false }
        guard annotations[index].lineJoin != join else { return true }
        recordHistory()
        annotations[index].lineJoin = join
        markDirty()
        return true
    }

    func selectedOutlineColor() -> Color? {
        selectedIndex(using: \.usesOutline).map { annotations[$0].outlineColor }
    }

    @discardableResult
    func updateSelectedOutlineColor(_ color: Color) -> Bool {
        guard let index = selectedIndex(using: \.usesOutline) else { return false }
        recordHistory()
        annotations[index].outlineColor = color
        markDirty()
        return true
    }

    func selectedOutlineWidth() -> CGFloat? {
        selectedIndex(using: \.usesOutline).map { annotations[$0].outlineWidth }
    }

    @discardableResult
    func updateSelectedOutlineWidth(_ width: CGFloat) -> Bool {
        guard let index = selectedIndex(using: \.usesOutline) else { return false }
        guard annotations[index].outlineWidth != width else { return true }
        // A slider drag is one undo step, recorded at its first change.
        if !isAdjustingSelectedLineWidth || !didRecordLineWidthAdjustment {
            recordHistory()
            didRecordLineWidthAdjustment = isAdjustingSelectedLineWidth
        }
        annotations[index].outlineWidth = width
        markDirty()
        return true
    }

    var showsOutlineControls: Bool { inspectorTool.usesOutline }

    func selectedStrokeAlignment() -> StrokeAlignment? {
        selectedIndex(where: { $0.usesAlignment }).map { annotations[$0].strokeAlignment }
    }

    @discardableResult
    func updateSelectedStrokeAlignment(_ alignment: StrokeAlignment) -> Bool {
        guard let index = selectedIndex(where: { $0.usesAlignment }) else { return false }
        recordHistory()
        annotations[index].strokeAlignment = alignment
        markDirty()
        return true
    }

    func selectedArrowShape() -> ArrowShapeOptions? {
        selectedIndex(using: { $0 == .arrow }).map { annotations[$0].arrow }
    }

    @discardableResult
    func updateSelectedArrowShape(_ shape: ArrowShapeOptions) -> Bool {
        guard let index = selectedIndex(using: { $0 == .arrow }) else { return false }
        guard annotations[index].arrow != shape else { return true }
        // A slider drag is one undo step, recorded at its first change.
        if !isAdjustingSelectedArrowShape || !didRecordArrowShapeAdjustment {
            recordHistory()
            didRecordArrowShapeAdjustment = isAdjustingSelectedArrowShape
        }
        annotations[index].arrow = shape
        markDirty()
        return true
    }

    func setAdjustingSelectedArrowShape(_ isAdjusting: Bool) {
        isAdjustingSelectedArrowShape = isAdjusting
        didRecordArrowShapeAdjustment = false
    }

    // Resolve ownership once, at the press. Crossing another annotation or dragging a handle
    // away from its original hit area must never turn an edit into a new drawing (or vice versa).
    private func dragOwner(at point: CGPoint, displaySize: CGSize) -> CanvasDrag {
        guard textEditPosition == nil else { return .ignored }
        if selectedTool == .crop { return .tool(.crop) }
        // Outside an applied crop nothing is shown, so nothing there responds, handles included.
        if appliedCropPixelRect != nil, !isInsideVisibleFrame(point) { return .ignored }
        if let index = editableSelectionIndex {
            let annotation = annotations[index]
            if let handle = handleTarget(at: point, for: annotation, displaySize: displaySize, selected: true) {
                return .edit(index, handle)
            }
            if selectedTool != .move, selectedTool != .magnify, acceptsPress(at: point, for: annotation.tool), contains(point, in: annotation) {
                return .edit(index, .body)
            }
        }
        guard acceptsPress(at: point, for: selectedTool) else { return .ignored }
        if selectedTool == .move {
            guard let index = annotationIndex(at: point) else { return .tool(.move) }
            return .edit(index, handleTarget(at: point, for: annotations[index], displaySize: displaySize, selected: false) ?? .body)
        }
        if selectedTool == .image, let index = annotationIndex(at: point), annotations[index].tool == .image {
            return .edit(index, .body)
        }
        if selectedTool == .magnify, let index = annotations.indices.reversed().first(where: {
            annotations[$0].tool == .magnify && contains(point, in: annotations[$0])
        }) {
            return .edit(index, .body)
        }
        // Only the opening responds; with a spotlight already there, the tool never draws another.
        if selectedTool == .spotlight, let index = existingSpotlightIndex {
            return !isAnnotationHidden(annotations[index]) && contains(point, in: annotations[index]) ? .edit(index, .body) : .ignored
        }
        return .tool(selectedTool)
    }

    private func finishTap(at point: CGPoint, displaySize: CGSize) {
        guard textEditPosition == nil else { return }
        if case .ignored = canvasDrag {
            if editableSelectionIndex != nil { selectedAnnotationIndex = nil }
            return
        }
        guard acceptsPress(at: point, for: selectedTool) else { return }
        if selectedTool == .move {
            let index = annotationIndex(at: point)
            if selectedAnnotationIndex != index { selectedAnnotationIndex = index }
            return
        }
        if selectedTool == .magnify || selectedTool == .spotlight || selectedTool == .image, case .edit(let index, _) = canvasDrag {
            if selectedAnnotationIndex != index { selectedAnnotationIndex = index }
            return
        }
        guard case .tool(let tool) = canvasDrag else { return }
        switch tool {
        case .magnify: placeLens(at: point)
        case .text, .callout:
            beginText(at: point)
        case .number: placeNumberAnnotation(at: point)
        case .emoji: placeEmojiAnnotation(at: point)
        case .pointer: placePointerAnnotation(at: point)
        case .crop: handleCropTap(at: point, displaySize: displaySize)
        default:
            if selectedAnnotationIndex != nil { selectedAnnotationIndex = nil }
        }
    }

    private func beginEditingAnnotation(at index: Int) {
        beginDragHistory()
        wasDirtyBeforeDrag = hasPendingChanges
        selectedAnnotationIndex = index
        let annotation = annotations[index]
        dragOriginalAnnotationRect = annotation.rect
        dragOriginalRect = rotationFrame(for: annotation)?.rect ?? annotation.rect
        dragOriginalPoints = annotation.points
        if (annotation.tool == .arrow || annotation.tool == .line) && dragOriginalPoints.count < 2 {
            let line = linePoints(for: annotation)
            dragOriginalPoints = [line.start, line.end]
        }
        dragOriginalFontSize = annotation.fontSize
        dragOriginalTextBoxStyle = annotation.textBoxStyle
        dragOriginalRotation = annotation.rotation
    }

    func handleDrag(start: CGPoint, current: CGPoint, isAspectLocked: Bool = false, displaySize: CGSize = .zero) {
        if canvasDrag == nil {
            canvasDrag = dragOwner(at: start, displaySize: displaySize)
        }
        if !crossedDragThreshold {
            let size = displaySize.width > 0 && displaySize.height > 0 ? displaySize : hitTestImageSize
            guard hypot((current.x - start.x) * size.width, (current.y - start.y) * size.height) >= 1 else { return }
            crossedDragThreshold = true
            frozenAnnotationOverflow = annotationOverflow
            if case .edit(let index, _) = canvasDrag { beginEditingAnnotation(at: index) }
            if case .tool(.move) = canvasDrag { selectedAnnotationIndex = nil }
        }
        switch canvasDrag {
        case .edit(let index, let target):
            guard annotations.indices.contains(index), current != start || didChangePendingDrag else { return }
            didChangePendingDrag = true
            let dx = current.x - start.x
            let dy = current.y - start.y
            switch target {
            case .body:
                let target = annotations[index].tool == .magnify ? current : clampedToReach(current, for: annotations[index].tool)
                moveAnnotation(at: index, dx: target.x - start.x, dy: target.y - start.y)
            case .lensRim:
                let center = CGPoint(x: dragOriginalRect.midX, y: dragOriginalRect.midY)
                let radius = hypot((current.x - center.x) * imagePixelSize.width, (current.y - center.y) * imagePixelSize.height)
                let percent = radius * 200 / min(imagePixelSize.width, imagePixelSize.height)
                annotations[index].rect = MagnifyLens.place(at: center, percent: percent, imageSize: imagePixelSize)
                markDirty()
            case .rotation: rotateAnnotation(at: index, toward: current, snaps: isAspectLocked)
            case .corner(let handle):
                let corner = annotations[index].tool == .spotlight ? clampedToReach(current, for: .spotlight) : current
                resizeAnnotation(at: index, from: handle, to: corner, keepsSidesEqual: isAspectLocked)
            case .bend: bendArrow(at: index, toward: current, displaySize: displaySize)
            case .calloutTip:
                var candidate = annotations[index]
                candidate.points = [clampedToReach(current, for: .callout)]
                if calloutFits(candidate) {
                    annotations[index] = candidate
                    calloutError = nil
                    markDirty()
                }
            case .start, .end:
                var line = originalLinePoints()
                if case .start = target {
                    line.start = CGPoint(x: line.start.x + dx, y: line.start.y + dy)
                } else {
                    line.end = CGPoint(x: line.end.x + dx, y: line.end.y + dy)
                }
                var annotation = annotations[index]
                annotation.points = [line.start, line.end]
                annotation.rect = directedRect(from: line)
                annotations[index] = annotation
                markDirty()
            }
        case .tool(let tool):
            // Crop clamps after applying the grab offset, including for handles outside the image.
            let target = tool == .crop ? current : clampedToReach(current, for: tool)
            updateToolDrag(tool, start: start, current: target, isAspectLocked: isAspectLocked, displaySize: displaySize)
        case .ignored, nil: break
        }
    }

    private func updateToolDrag(_ tool: EditTool, start: CGPoint, current: CGPoint, isAspectLocked: Bool, displaySize: CGSize) {
        switch tool {
        case .crop:
            updateCropSelection(start: start, current: current, isAspectLocked: isAspectLocked, displaySize: displaySize)

        case .pencil:
            if pencilPoints.isEmpty { pencilPoints.append(start) }
            guard current != pencilPoints.last else { return }
            pencilPoints.append(current)
            currentAnnotation = ScreenshotAnnotation(
                tool: .pencil,
                rect: .zero,
                color: selectedColor,
                lineWidth: lineWidth,
                text: "",
                points: pencilPoints
            )

        case .text, .callout, .number, .emoji, .image, .pointer, .magnify, .background, .move:
            break

        case .spotlight:
            currentAnnotation = ScreenshotAnnotation(
                tool: .spotlight,
                rect: makeRect(from: start, to: current, isAspectLocked: isAspectLocked),
                color: .clear,
                lineWidth: 0,
                text: "",
                points: [],
                spotlight: spotlightDefault
            )

        default:
            let rect = makeRect(from: start, to: current, isAspectLocked: isAspectLocked)
            currentAnnotation = ScreenshotAnnotation(
                tool: tool,
                rect: rect,
                color: selectedColor,
                gradient: tool.usesGradient ? strokeGradient : nil,
                fillGradient: tool == .rectangle || tool == .circle || (tool == .shape && shapeToolKind.isClosed) ? fillGradient : nil,
                textColor: numberTextColor,
                fillColor: selectedFillColor,
                lineWidth: lineWidth,
                text: "",
                points: (tool == .arrow || tool == .line) ? [start, current] : [],
                redactionBlurPreset: redactionStrength.blurPreset ?? .medium,
                isOpaqueRedaction: tool == .blur && redactionStrength == .solid,
                isPixelatedRedaction: tool == .blur && redactionStrength != .solid && pixelate,
                arrow: arrowShape,
                startCap: startCap,
                endCap: endCap,
                lineJoin: lineJoin,
                strokeAlignment: tool.usesOutline ? outlineAlignment : strokeAlignment,
                outlineColor: outlineColor,
                outlineWidth: outlineWidth,
                shapeKind: shapeToolKind,
                shapeParameters: shapeParameters
            )
        }
    }

    func handleDragEnd(start: CGPoint, end: CGPoint, isAspectLocked: Bool = false, displaySize: CGSize = .zero) {
        handleDrag(start: start, current: end, isAspectLocked: isAspectLocked, displaySize: displaySize)
        defer { resetCanvasDrag() }
        guard crossedDragThreshold else {
            finishTap(at: start, displaySize: displaySize)
            return
        }
        switch canvasDrag {
        case .edit:
            commitDragHistory()
        case .tool(.crop):
            finishCropSelectionDrag(displaySize: displaySize)
        case .tool(.pencil), .tool(.rectangle), .tool(.circle), .tool(.shape), .tool(.line), .tool(.arrow), .tool(.blur), .tool(.spotlight):
            guard let annotation = currentAnnotation else { return }
            let w = abs(annotation.rect.width), h = abs(annotation.rect.height)
            let isLine = annotation.tool == .arrow || annotation.tool == .line
            let hasExtent = max(w, h) > 0.005 && (isLine || min(w, h) > 0)
            let shouldCommit = annotation.tool == .pencil ? pencilPoints.count > 1 : hasExtent
            if shouldCommit {
                commitAnnotation(annotation)
            }
            pencilPoints = []
            currentAnnotation = nil
        default: break
        }
    }

    private func commitAnnotation(_ annotation: ScreenshotAnnotation) {
        recordHistory()
        annotations.append(annotation)
        selectedAnnotationIndex = annotations.count - 1
        markDirty()
    }

    /// Escape or a tool change cancels the draft without letting the same press draw on release.
    @discardableResult
    func cancelAnnotationDrag() -> Bool {
        guard let drag = canvasDrag else { return false }
        switch drag {
        case .edit(let index, _):
            if didChangePendingDrag, let original = pendingDragHistoryState?.annotations[index],
               annotations.indices.contains(index), annotations[index].id == original.id {
                annotations[index] = original
                hasPendingChanges = wasDirtyBeforeDrag
            }
            pendingDragHistoryState = nil
            didChangePendingDrag = false
        case .tool(.crop): return false
        case .tool:
            if currentAnnotation != nil { currentAnnotation = nil }
            pencilPoints = []
        case .ignored: return false
        }
        canvasDrag = .ignored
        return true
    }

    func finishCancelledGesture() {
        if case .tool(.crop) = canvasDrag {
            if cropDragMode != nil {
                cropRect = cropDragOriginalRect
                cropDragMode = nil
                isAdjustingCropSelection = false
            }
        } else {
            cancelAnnotationDrag()
        }
        resetCanvasDrag()
    }

    private func resetCanvasDrag() {
        canvasDrag = nil
        crossedDragThreshold = false
        if frozenAnnotationOverflow != nil { frozenAnnotationOverflow = nil }
    }

    private func moveAnnotation(at index: Int, dx: CGFloat, dy: CGFloat) {
        var ann = annotations[index]
        if ann.tool == .pencil {
            ann.points = dragOriginalPoints.map { CGPoint(x: $0.x + dx, y: $0.y + dy) }
        } else if ann.tool == .arrow || ann.tool == .line {
            let base = originalLinePoints()
            let moved: LinePoints = (
                start: CGPoint(x: base.start.x + dx, y: base.start.y + dy),
                end: CGPoint(x: base.end.x + dx, y: base.end.y + dy)
            )
            ann.points = [moved.start, moved.end]
            ann.rect = directedRect(from: moved)
        } else if ann.tool == .callout, let tip = dragOriginalPoints.first {
            var original = ann
            original.rect = dragOriginalAnnotationRect
            original.points = dragOriginalPoints
            let footprint = calloutFootprint(original)
            let minX = min(tip.x, footprint.minX / imagePixelSize.width)
            let maxX = max(tip.x, footprint.maxX / imagePixelSize.width)
            let minY = min(tip.y, footprint.minY / imagePixelSize.height)
            let maxY = max(tip.y, footprint.maxY / imagePixelSize.height)
            let reach = annotationReach
            let x = max(reach.minX - minX, min(reach.maxX - maxX, dx))
            let y = max(reach.minY - minY, min(reach.maxY - maxY, dy))
            ann.rect = dragOriginalAnnotationRect.offsetBy(dx: x, dy: y)
            ann.points = [CGPoint(x: tip.x + x, y: tip.y + y)]
        } else if ann.tool == .magnify {
            ann.rect = MagnifyLens.moved(dragOriginalRect, dx: dx, dy: dy)
        } else if ann.tool == .spotlight {
            // The opening stays on the image.
            let original = dragOriginalAnnotationRect.standardized
            ann.rect = original.offsetBy(dx: min(max(dx, -original.minX), 1 - original.maxX),
                                         dy: min(max(dy, -original.minY), 1 - original.maxY))
        } else {
            ann.rect = CGRect(
                x: dragOriginalAnnotationRect.origin.x + dx,
                y: dragOriginalAnnotationRect.origin.y + dy,
                width: dragOriginalAnnotationRect.width,
                height: dragOriginalAnnotationRect.height
            )
        }
        annotations[index] = ann
        markDirty()
    }

    private func handleTarget(at point: CGPoint, for annotation: ScreenshotAnnotation, displaySize: CGSize, selected: Bool) -> AnnotationDragTarget? {
        // The grips and rotation offset are drawn in screen points, not source pixels.
        let size = displaySize.width > 0 && displaySize.height > 0 ? displaySize : hitTestImageSize
        let location = scaledPoint(point, imageSize: size, origin: .zero)
        func distance(to p: CGPoint) -> CGFloat { hypot(p.x - location.x, p.y - location.y) }
        if annotation.tool == .magnify {
            guard selected else { return nil }
            let rim = scaledPoint(lensHandle(annotation.rect), imageSize: size, origin: .zero)
            let center = RotatableAnnotationGeometry.center(of: annotation.rect, in: size)
            return distance(to: rim) <= min(10, distance(to: center)) ? .lensRim : nil
        }
        if selected, annotation.tool == .callout, let tip = annotation.points.first,
           distance(to: scaledPoint(tip, imageSize: size, origin: .zero)) <= 9 {
            return .calloutTip
        }
        if annotation.tool == .arrow || annotation.tool == .line {
            let line = scaledLinePoints(for: annotation, imageSize: size, origin: .zero)
            let head = distance(to: line.end), tail = distance(to: line.start)
            if selected, annotation.tool == .arrow {
                let bend = distance(to: ArrowGeometry.handle(start: line.start, end: line.end, bend: annotation.arrow.bend))
                if bend <= 8 && bend < min(head, tail) { return .bend }
            }
            guard min(head, tail) <= 8 else { return nil }
            return head <= tail ? .end : .start
        }
        let frame = rotationFrame(for: annotation)
        if let frame, distance(to: RotatableAnnotationGeometry.rotationHandle(for: frame.rect, rotation: frame.rotation, in: size)) <= 9 {
            return .rotation
        }
        let rect = frame?.rect ?? annotation.rect
        let corners = RotatableAnnotationGeometry.corners(of: rect, rotation: frame?.rotation ?? 0, in: size)
        let handles: [AnnotationResizeHandle] = [.topLeft, .topRight, .bottomLeft, .bottomRight]
        guard let closest = corners.indices.min(by: { distance(to: corners[$0]) < distance(to: corners[$1]) }),
              distance(to: corners[closest]) <= 7 else { return nil }
        // Even when zoomed far out, the middle of a small badge or sticker is a move target.
        if selected, distance(to: RotatableAnnotationGeometry.center(of: rect, in: size)) < distance(to: corners[closest]) {
            return nil
        }
        return .corner(handles[closest])
    }

    /// Bounds and angle the rotation grip is anchored to. Pencil strokes use their point bounds
    /// and always report 0 because rotation is baked into the points.
    func rotationFrame(for annotation: ScreenshotAnnotation) -> (rect: CGRect, rotation: CGFloat)? {
        guard annotation.tool.supportsRotation else { return nil }
        if annotation.tool == .pencil {
            guard let bounds = pencilBounds(for: annotation) else { return nil }
            return (bounds, 0)
        }
        return (
            annotation.tool == .text ? normalizedTextDecoratedRect(for: annotation) : annotation.rect,
            annotation.rotation
        )
    }

    /// Points the annotation's rotation grip at `point`; Shift snaps to 15° steps.
    private func rotateAnnotation(at index: Int, toward point: CGPoint, snaps: Bool) {
        var annotation = annotations[index]
        let size = hitTestImageSize
        let pixelPoint = CGPoint(x: point.x * size.width, y: point.y * size.height)
        let center = RotatableAnnotationGeometry.center(of: dragOriginalRect, in: size)
        let angle = RotatableAnnotationGeometry.angle(from: center, to: pixelPoint)
        let snappedAngle = RotatableAnnotationGeometry.normalizedAngle(
            RotatableAnnotationGeometry.snapped(angle, to: .pi / 12, shouldSnap: snaps)
        )
        if annotation.tool == .pencil {
            // Freehand strokes have no transform; turn the original points about the stroke's center.
            annotation.points = dragOriginalPoints.map { original in
                let pixel = CGPoint(x: original.x * size.width, y: original.y * size.height)
                let rotated = RotatableAnnotationGeometry.rotate(pixel, around: center, by: snappedAngle)
                return CGPoint(x: rotated.x / size.width, y: rotated.y / size.height)
            }
        } else if annotation.tool == .callout {
            var original = annotation
            original.rotation = dragOriginalRotation
            original.points = dragOriginalPoints
            rotateCallout(&original, to: snappedAngle)
            guard calloutFits(original) else { return }
            annotation = original
            calloutError = nil
        } else {
            annotation.rotation = snappedAngle
        }
        annotations[index] = annotation
        markDirty()
    }

    /// Resizes a rotated annotation about its center so corner drags work at any angle. Most
    /// annotations scale uniformly. A rectangle, circle or shape instead puts its dragged corner
    /// under the pointer in its own frame, so its proportions can change, also after Shift made
    /// it even. With `keepsSidesEqual` (Shift), a shape becomes even-sided, its corner as far
    /// from the center as the pointer.
    private func resizeRotatedAnnotation(at index: Int, from handle: AnnotationResizeHandle, to point: CGPoint, keepsSidesEqual: Bool = false) {
        var annotation = annotations[index]
        let size = hitTestImageSize
        let pixelPoint = CGPoint(x: point.x * size.width, y: point.y * size.height)
        let center = RotatableAnnotationGeometry.center(of: dragOriginalRect, in: size)
        let originalCorners = RotatableAnnotationGeometry.corners(of: dragOriginalRect, rotation: dragOriginalRotation, in: size)
        let handleIndex: Int
        switch handle {
        case .topLeft: handleIndex = 0
        case .topRight: handleIndex = 1
        case .bottomLeft: handleIndex = 2
        case .bottomRight: handleIndex = 3
        }
        let originalCorner = originalCorners[handleIndex]
        let originalDistance = max(hypot(originalCorner.x - center.x, originalCorner.y - center.y), 0.5)
        let draggedDistance = hypot(pixelPoint.x - center.x, pixelPoint.y - center.y)
        let normalizedCenter = CGPoint(x: dragOriginalRect.midX, y: dragOriginalRect.midY)

        if annotation.tool == .emoji || annotation.tool == .pointer {
            let originalSide = dragOriginalRect.width * size.width
            let side = EmojiAnnotationMath.clampSidePixels(originalSide * (draggedDistance / originalDistance), imageSize: size)
            annotation.rect = EmojiAnnotationMath.normalizedRect(centeredAt: normalizedCenter, sidePixels: side, imageSize: size)
        } else if keepsSidesEqual && annotation.tool.keepsSidesEqualWithShift {
            let side = max(draggedDistance * 2.0.squareRoot(), 2)
            let width = side / max(size.width, 1)
            let height = side / max(size.height, 1)
            annotation.rect = CGRect(x: normalizedCenter.x - width / 2, y: normalizedCenter.y - height / 2, width: width, height: height)
        } else if annotation.tool.keepsSidesEqualWithShift {
            let local = RotatableAnnotationGeometry.rotate(pixelPoint, around: center, by: -dragOriginalRotation)
            let width = max(abs(local.x - center.x) * 2, 2) / max(size.width, 1)
            let height = max(abs(local.y - center.y) * 2, 2) / max(size.height, 1)
            annotation.rect = CGRect(x: normalizedCenter.x - width / 2, y: normalizedCenter.y - height / 2, width: width, height: height)
        } else {
            var scale = draggedDistance / originalDistance
            if annotation.tool == .text {
                scale = max(scale, 8 / max(dragOriginalFontSize, 1))
                annotation.fontSize = max(8, dragOriginalFontSize * scale)
                annotation.textBoxStyle = dragOriginalTextBoxStyle.scaled(by: scale)
            } else {
                let minimumScale = max(2 / max(dragOriginalRect.width * size.width, 1), 2 / max(dragOriginalRect.height * size.height, 1))
                scale = max(scale, minimumScale)
            }
            let width = dragOriginalRect.width * scale
            let height = dragOriginalRect.height * scale
            annotation.rect = CGRect(
                x: normalizedCenter.x - width / 2,
                y: normalizedCenter.y - height / 2,
                width: width,
                height: height
            )
            if annotation.tool == .text {
                annotation.rect = TextBoxStyle.normalizedContentRect(
                    for: annotation.rect,
                    imageSize: size,
                    style: annotation.textBoxStyle
                )
            }
        }
        annotations[index] = annotation
        markDirty()
    }

    /// Drags a corner, keeping the opposite one where it was. With `keepsSidesEqual` (Shift), a
    /// shape keeps its sides equal, as when drawing it.
    private func resizeAnnotation(at index: Int, from handle: AnnotationResizeHandle, to point: CGPoint, keepsSidesEqual: Bool = false) {
        if annotations[index].tool == .image, let pixels = annotations[index].imagePixels {
            let size = hitTestImageSize
            let rect = ScreenshotImageGeometry.resized(
                RotatableAnnotationGeometry.scaledRect(dragOriginalRect, in: size), rotation: dragOriginalRotation,
                left: handle == .topLeft || handle == .bottomLeft, top: handle == .topLeft || handle == .topRight,
                to: scaledPoint(point, imageSize: size, origin: .zero),
                lockedTo: keepsSidesEqual ? CGSize(width: pixels.width, height: pixels.height) : nil
            )
            annotations[index].rect = Self.normalizedRect(rect, in: size)
            markDirty()
            return
        }
        if annotations[index].tool == .callout {
            var annotation = annotations[index]
            let left = handle == .topLeft || handle == .bottomLeft
            let anchor = left ? dragOriginalRect.maxX : dragOriginalRect.minX
            let size = hitTestImageSize
            let center = RotatableAnnotationGeometry.center(of: dragOriginalRect, in: size)
            let pixelPoint = CGPoint(x: point.x * size.width, y: point.y * size.height)
            let local = RotatableAnnotationGeometry.rotate(pixelPoint, around: center, by: -dragOriginalRotation)
            let minimumWidth = ((annotation.textBoxStyle.padding * 2 + annotation.textBoxStyle.borderWidth) / 800
                                + 1 / imagePixelSize.width) / annotation.calloutShape.textFraction
            let x = left
                ? min(anchor - minimumWidth, local.x / size.width)
                : max(anchor + minimumWidth, local.x / size.width)
            annotation.rect.origin.x = left ? x : anchor
            annotation.rect.size.width = abs(x - anchor)
            // A dragged width is a choice: the text wraps inside it from now on.
            annotation.calloutAutoWidth = false
            guard let reflowed = CalloutTextLayout.reflow(annotation, imageSize: imagePixelSize, bounds: annotationReach) else {
                calloutError = L10n.text("ShotRecoveryCalloutTextFit")
                return
            }
            annotation.rect = reflowed
            let oldAnchor = CGPoint(x: anchor * size.width, y: dragOriginalRect.minY * size.height)
            let worldAnchor = RotatableAnnotationGeometry.rotate(oldAnchor, around: center, by: dragOriginalRotation)
            let newCenter = RotatableAnnotationGeometry.center(of: annotation.rect, in: size)
            let newAnchor = CGPoint(x: anchor * size.width, y: annotation.rect.minY * size.height)
            let newWorldAnchor = RotatableAnnotationGeometry.rotate(newAnchor, around: newCenter, by: dragOriginalRotation)
            annotation.rect = annotation.rect.offsetBy(dx: (worldAnchor.x - newWorldAnchor.x) / size.width,
                                                       dy: (worldAnchor.y - newWorldAnchor.y) / size.height)
            applyCalloutReflowOrAssign(annotation, at: index)
            return
        }
        if annotations[index].tool == .emoji || annotations[index].tool == .pointer || annotations[index].isRotated {
            resizeRotatedAnnotation(at: index, from: handle, to: point, keepsSidesEqual: keepsSidesEqual)
            return
        }
        var annotation = annotations[index]
        let originalBounds = dragOriginalRect
        let opposite = CGPoint(
            x: handle == .topLeft || handle == .bottomLeft ? originalBounds.maxX : originalBounds.minX,
            y: handle == .topLeft || handle == .topRight ? originalBounds.maxY : originalBounds.minY
        )
        let leftHandle = handle == .topLeft || handle == .bottomLeft
        let topHandle = handle == .topLeft || handle == .topRight
        let corner = keepsSidesEqual && annotation.tool.keepsSidesEqualWithShift
            ? evenSidedCorner(from: opposite, to: point, fallback: (leftHandle ? -1 : 1, topHandle ? -1 : 1),
                              within: annotation.tool == .spotlight ? reachArea(for: .spotlight) : nil)
            : point
        var resizedBounds = CGRect(
            x: min(corner.x, opposite.x),
            y: min(corner.y, opposite.y),
            width: max(abs(corner.x - opposite.x), 0.001),
            height: max(abs(corner.y - opposite.y), 0.001)
        )
        if annotation.tool == .text || annotation.tool == .number {
            let pixelWidth = max(imagePixelSize.width, 1)
            let pixelHeight = max(imagePixelSize.height, 1)
            let minimumWidth = 1 / pixelWidth
            let minimumHeight = 1 / pixelHeight
            let clampedPoint = CGPoint(
                x: handle == .topLeft || handle == .bottomLeft
                    ? min(point.x, opposite.x - minimumWidth)
                    : max(point.x, opposite.x + minimumWidth),
                y: handle == .topLeft || handle == .topRight
                    ? min(point.y, opposite.y - minimumHeight)
                    : max(point.y, opposite.y + minimumHeight)
            )
            let originalDiagonal = hypot(originalBounds.width * pixelWidth, originalBounds.height * pixelHeight)
            let draggedDiagonal = hypot(
                (clampedPoint.x - opposite.x) * pixelWidth,
                (clampedPoint.y - opposite.y) * pixelHeight
            )
            let minimumScale: CGFloat
            let maximumScale: CGFloat
            if annotation.tool == .text {
                minimumScale = max(0.1, 8 / max(dragOriginalFontSize, 1))
                maximumScale = .greatestFiniteMagnitude
            } else {
                let originalMultiplier = originalBounds.width * pixelWidth / max(baseNumberSidePixels(), 1)
                minimumScale = 0.2 / max(originalMultiplier, 0.001)
                maximumScale = 2 / max(originalMultiplier, 0.001)
            }
            let scale = min(
                max(draggedDiagonal / max(originalDiagonal, 1), minimumScale),
                maximumScale
            )
            let width = originalBounds.width * scale
            let height = originalBounds.height * scale
            resizedBounds = CGRect(
                x: handle == .topLeft || handle == .bottomLeft ? opposite.x - width : opposite.x,
                y: handle == .topLeft || handle == .topRight ? opposite.y - height : opposite.y,
                width: width,
                height: height
            )
        }

        if annotation.tool == .pencil {
            let width = max(originalBounds.width, 0.001)
            let height = max(originalBounds.height, 0.001)
            annotation.points = dragOriginalPoints.map { original in
                CGPoint(
                    x: resizedBounds.minX + ((original.x - originalBounds.minX) / width) * resizedBounds.width,
                    y: resizedBounds.minY + ((original.y - originalBounds.minY) / height) * resizedBounds.height
                )
            }
        } else {
            if annotation.tool == .text {
                let scale = resizedBounds.width / max(originalBounds.width, 0.001)
                annotation.fontSize = max(8, dragOriginalFontSize * scale)
                annotation.textBoxStyle = dragOriginalTextBoxStyle.scaled(by: scale)
                annotation.rect = TextBoxStyle.normalizedContentRect(
                    for: resizedBounds,
                    imageSize: hitTestImageSize,
                    style: annotation.textBoxStyle
                )
            } else {
                annotation.rect = resizedBounds
            }
        }
        annotations[index] = annotation
        markDirty()
    }

    func undo() {
        guard let entry = undoStack.popLast() else { return }
        cancelAnnotationDrag()
        switch entry {
        case .canvas(let previous):
            redoStack.append(.canvas(canvasState()))
            restoreCanvasState(previous)
        case .look(let before, _):
            redoStack.append(entry)
            restoreLook(before)
        }
        updateHistoryAvailability()
        markDirty()
    }

    func redo() {
        guard let entry = redoStack.popLast() else { return }
        cancelAnnotationDrag()
        switch entry {
        case .canvas(let next):
            undoStack.append(.canvas(canvasState()))
            restoreCanvasState(next)
        case .look(_, let after):
            undoStack.append(entry)
            restoreLook(after)
        }
        updateHistoryAvailability()
        markDirty()
    }

    func clearAnnotations() {
        guard !annotations.isEmpty else { return }

        cancelAnnotationDrag()
        recordHistory()
        annotations.removeAll()
        selectedAnnotationIndex = nil
        currentAnnotation = nil
        pencilPoints = []
        nextNumberLabel = 1
        markDirty()
    }

    var canDeleteSelectedAnnotation: Bool {
        editableSelectionIndex != nil
    }

    var canDuplicateSelectedAnnotation: Bool {
        guard !isStyleDraft, !isReplacingImage, !isReviewingSensitiveText, canApplyLook,
              let index = editableSelectionIndex else { return false }
        return annotations[index].tool != .spotlight
    }

    @discardableResult
    func duplicateSelectedAnnotation() -> Bool {
        guard canDuplicateSelectedAnnotation, canvasDrag == nil, let index = editableSelectionIndex else { return false }
        let original = annotations[index]
        let bounds = markBounds(original)
        let limits = scaledRect(reachArea(for: original.tool), imageSize: imagePixelSize, origin: .zero)

        func offset(start: CGFloat, end: CGFloat, lower: CGFloat, upper: CGFloat) -> CGFloat {
            let forward = max(0, min(16, floor(upper - end)))
            let backward = max(0, min(16, floor(start - lower)))
            return forward >= backward ? forward : -backward
        }

        var copy = original.duplicated(offset: CGPoint(
            x: offset(start: bounds.minX, end: bounds.maxX, lower: limits.minX, upper: limits.maxX) / imagePixelSize.width,
            y: offset(start: bounds.minY, end: bounds.maxY, lower: limits.minY, upper: limits.maxY) / imagePixelSize.height
        ))
        recordHistory()
        if copy.tool == .number {
            copy.text = "\(nextNumberLabel)"
            nextNumberLabel += 1
        }
        annotations.insert(copy, at: index + 1)
        selectedAnnotationIndex = index + 1
        markDirty()
        return true
    }

    @discardableResult
    func deleteSelectedAnnotation() -> Bool {
        guard let index = editableSelectionIndex else { return false }
        cancelAnnotationDrag()
        recordHistory()
        annotations.remove(at: index)
        selectedAnnotationIndex = nil
        markDirty()
        return true
    }

    @discardableResult
    func applyCrop() -> Bool {
        guard canApplyCrop,
              let cropPixelRect = cropSelectionPixelRect,
              let fullRect = fullImagePixelRect else {
            return false
        }
        // Selecting the whole source removes the crop.
        let newCrop: CGRect? = cropPixelRect == fullRect ? nil : cropPixelRect
        guard newCrop != appliedCropPixelRect else { return false }

        // One history step per changed Apply; the source pixels and every mark stay as they are.
        pendingDragHistoryState = nil
        didChangePendingDrag = false
        recordHistory()
        appliedCropPixelRect = newCrop
        currentAnnotation = nil
        pencilPoints = []
        if let index = selectedAnnotationIndex,
           !annotations.indices.contains(index) || isAnnotationHidden(annotations[index]) {
            selectedAnnotationIndex = nil
        }
        selectedTool = .move
        clearCropSelection()
        cancelTextAnnotation()
        markDirty()
        return true
    }

    // MARK: - Crop selection

    /// Returns the draft to the applied frame: preselected while Crop is open, otherwise none.
    func clearCropSelection() {
        if case .tool(.crop) = canvasDrag { canvasDrag = .ignored }
        cropDragMode = nil
        cropDragOriginalRect = nil
        let draft: CGRect? = selectedTool == .crop && appliedCropPixelRect != nil ? visibleNormalizedRect : nil
        if cropRect != draft {
            cropRect = draft
        }
        if isAdjustingCropSelection {
            isAdjustingCropSelection = false
        }
    }

    /// Selects the whole image so the selection can be shaped without a pointer.
    func selectEntireImageForCrop() {
        guard selectedTool == .crop, cropDragMode == nil, fullImagePixelRect != nil else { return }
        cropRect = ScreenshotEditorCropMath.fullImage
    }

    /// Keyboard and VoiceOver adjustment of the selection, in whole image pixels.
    func adjustCropSelection(movingBy offset: CGSize = .zero, growingBy growth: CGSize = .zero) {
        guard selectedTool == .crop, cropDragMode == nil, fullImagePixelRect != nil else { return }
        let rect = cropRect ?? ScreenshotEditorCropMath.fullImage
        let adjusted = ScreenshotEditorCropMath.adjusted(
            rect,
            movingBy: offset,
            growingBy: growth,
            imageSize: imagePixelSize
        )
        if adjusted != rect { cropRect = adjusted }
    }

    /// What a drag starting at `point` would do, for pointer feedback while hovering.
    func cropInteraction(at point: CGPoint, displaySize: CGSize) -> CropDragMode {
        ScreenshotEditorCropMath.dragMode(
            at: point,
            selection: cropRect,
            tolerance: ScreenshotEditorCropMath.hitTolerance(forDisplaySize: displaySize)
        )
    }

    /// A click outside the selection dismisses it, like clicking away from a selection in Preview.
    func handleCropTap(at point: CGPoint, displaySize: CGSize) {
        guard selectedTool == .crop, cropRect != nil, cropDragMode == nil else { return }
        if cropInteraction(at: point, displaySize: displaySize) == .create {
            clearCropSelection()
        }
    }

    private func updateCropSelection(start: CGPoint, current: CGPoint, isAspectLocked: Bool, displaySize: CGSize) {
        if cropDragMode == nil {
            cropDragMode = cropInteraction(at: start, displaySize: displaySize)
            cropDragOriginalRect = cropRect
            isAdjustingCropSelection = true
        }
        guard let mode = cropDragMode else { return }

        let original = cropDragOriginalRect ?? ScreenshotEditorCropMath.fullImage
        switch mode {
        case .create:
            // Don't let Shift turn a drag entirely in the margin into an in-image square.
            if (start.x < 0 && current.x <= 0) || (start.x > 1 && current.x >= 1)
                || (start.y < 0 && current.y <= 0) || (start.y > 1 && current.y >= 1) {
                cropRect = cropDragOriginalRect
                return
            }
            cropRect = ScreenshotEditorCropMath.created(
                from: start,
                to: current,
                square: isAspectLocked,
                imageSize: imagePixelSize
            )
        case .move:
            cropRect = ScreenshotEditorCropMath.moved(
                original,
                by: CGSize(width: current.x - start.x, height: current.y - start.y)
            )
        case .resize(let handle):
            // Keep the offset between the pointer and the handle it grabbed so the edge doesn't jump.
            let grip = ScreenshotEditorCropMath.handlePoint(handle, in: original)
            let target = CGPoint(x: current.x + grip.x - start.x, y: current.y + grip.y - start.y)
            let lockedAspect: CGFloat? = isAspectLocked && original.height > 0
                ? original.width / original.height
                : nil
            cropRect = ScreenshotEditorCropMath.resized(original, handle: handle, to: target, lockedAspect: lockedAspect)
        }
    }

    private func finishCropSelectionDrag(displaySize: CGSize) {
        // A margin-only drag leaves the original selection, which may be a single keyboard-selected pixel.
        if let rect = cropRect, rect != cropDragOriginalRect {
            let isLargeEnough = displaySize.width > 0 && displaySize.height > 0
                ? ScreenshotEditorCropMath.isUsableSelection(rect, displaySize: displaySize)
                : true
            let pixels = ScreenshotEditorCropMath.pixelRect(for: rect, imageSize: imagePixelSize)
            if !isLargeEnough || pixels == nil || (cropDragOriginalRect == nil && pixels == fullImagePixelRect) {
                cropRect = nil
            }
        }
        cropDragMode = nil
        cropDragOriginalRect = nil
        isAdjustingCropSelection = false
    }

    // MARK: - Replacement

    var canPublishImage: Bool {
        !isReplacingImage && !requiresPrivacyReview && (!replacementSaves.protectsInputs || canApplyLook)
    }

    func confirmPrivacyReview() {
        guard !isReplacingImage, canApplyLook else { return }
        requiresPrivacyReview = false
    }

    func replacementPreview(_ source: ScreenshotReplacement) -> ScreenshotEditorViewModel {
        let draft = ScreenshotEditorViewModel(url: sourceURL, image: source.image)
        draft.replacementID = source.id
        draft.requiresPrivacyReview = true
        draft.selectedTool = .move
        draft.nextNumberLabel = nextNumberLabel
        draft.backgroundStyle = backgroundStyle
        draft.backgroundColor = backgroundColor
        draft.backgroundSecondaryColor = backgroundSecondaryColor
        draft.gradientDirectionDegrees = gradientDirectionDegrees
        draft.wallpaperImage = wallpaperImage
        draft.canvasPadding = canvasPadding
        draft.canvasCornerRadius = canvasCornerRadius
        draft.canvasShadowRadius = canvasShadowRadius
        draft.exportFramePreset = exportFramePreset
        draft.horizontalExportAlignment = horizontalExportAlignment
        draft.verticalExportAlignment = verticalExportAlignment
        draft.expandsCanvasForAnnotations = expandsCanvasForAnnotations
        draft.placeMarks(from: self, placement: .fit)
        return draft
    }

    func placeMarks(from editor: ScreenshotEditorViewModel, placement: ScreenshotPlacement) {
        let mapping = ScreenshotReplacementTransform(from: editor.imagePixelSize, to: imagePixelSize, placement: placement)
        let full = CGRect(origin: .zero, size: imagePixelSize)
        let crop = editor.appliedCropPixelRect.map(mapping.mapCrop) ?? full
        let clipped = crop.intersection(full)
        replacementCropEmpty = clipped.isNull || clipped.isEmpty
        replacementCropClipped = clipped != crop
        appliedCropPixelRect = clipped == full || replacementCropEmpty ? nil : clipped
        annotations = editor.annotations.map(mapping.map)
    }

    func applyReplacement(_ source: ScreenshotReplacement, preview: ScreenshotEditorViewModel) -> Bool {
        guard canApplyLook, preview.replacementID == source.id, !preview.replacementCropEmpty else { return false }
        recordHistory()
        replacementSaves.protect(sourceURL)
        if let url = source.fileURL { replacementSaves.protect(url) }
        restoreCanvasState(preview.canvasState())
        markDirty()
        return true
    }

    func markBounds(_ mark: ScreenshotAnnotation) -> CGRect {
        let visual = annotationPixelBounds(mark)
        return visual.isNull || visual.isEmpty ? scaledRect(mark.rect.standardized, imageSize: imagePixelSize, origin: .zero) : visual
    }

    var marksOutsideFrame: [Int] {
        guard let frame = visiblePixelRect else { return [] }
        return annotations.indices.filter { !frame.insetBy(dx: -0.001, dy: -0.001).contains(markBounds(annotations[$0])) }
    }

    func bringIntoFrame(_ id: UUID, inPreview: Bool = false) {
        guard canApplyLook, let frame = visiblePixelRect,
              let index = annotations.firstIndex(where: { $0.id == id }) else { return }
        var mark = annotations[index]
        let bounds = markBounds(mark)
        func shift(_ start: CGFloat, _ length: CGFloat, _ minEdge: CGFloat, _ extent: CGFloat) -> CGFloat {
            if bounds.width > frame.width || bounds.height > frame.height { return minEdge + (extent - length) / 2 - start }
            return min(max(start, minEdge), minEdge + extent - length) - start
        }
        let dx = shift(bounds.minX, bounds.width, frame.minX, frame.width) / imagePixelSize.width
        let dy = shift(bounds.minY, bounds.height, frame.minY, frame.height) / imagePixelSize.height
        if dx != 0 || dy != 0 {
            if !inPreview { recordHistory() }
            mark.rect.origin.x += dx
            mark.rect.origin.y += dy
            mark.points = mark.points.map { CGPoint(x: $0.x + dx, y: $0.y + dy) }
            annotations[index] = mark
            markDirty()
        }
        if !inPreview {
            selectedTool = .move
            selectedAnnotationIndex = index
        }
    }

    func saveReplacement(to url: URL, createNew: Bool) throws {
        guard canPublishImage, replacementSaves.protectsInputs else { throw ScreenshotReplacementError.reviewRequired }
        guard let output = buildOutputImage() else { throw ScreenshotReplacementError.renderFailed }
        try replacementSaves.write(output.data, to: url, createNew: createNew)
    }

    @discardableResult
    func copyToClipboard() -> Bool {
        guard canPublishImage else { return false }
        guard let output = buildOutputImage() else {
            SaveService.shared.showError(L10n.text("EditorCopyRenderFailed"))
            return false
        }

        guard SaveService.shared.copyImageToClipboard(output.image) else {
            SaveService.shared.showError(L10n.text("EditorCopyFailed"))
            return false
        }
        copyFeedback.didCopy()
        return true
    }

    func save(to destinationURL: URL? = nil) -> URL? {
        guard canPublishImage, !replacementSaves.protectsInputs, let output = buildOutputImage() else { return nil }

        let saveURL = destinationURL ?? SaveService.shared.generateURL(for: .screenshot, fileExtension: saveFormat.rawValue)
        do {
            let directoryURL = saveURL.deletingLastPathComponent()
            try FileManager.default.createDirectory(at: directoryURL, withIntermediateDirectories: true)
            try output.data.write(to: saveURL, options: [.atomic])
            return saveURL
        } catch {
            return nil
        }
    }

    func markDirty() {
        if isReviewingSensitiveText { invalidateSensitiveText() }
        hasPendingChanges = true
    }

    func markSaved() {
        hasPendingChanges = false
        initialBackgroundStyle = backgroundStyle
        initialBackgroundColor = backgroundColor
        initialBackgroundSecondaryColor = backgroundSecondaryColor
        initialGradientDirectionDegrees = gradientDirectionDegrees
        initialSelectedBackgroundPresetID = selectedBackgroundPresetID
        initialWallpaperPresent = wallpaperImage != nil
        initialCanvasPadding = canvasPadding
        initialCanvasCornerRadius = canvasCornerRadius
        initialCanvasShadowRadius = canvasShadowRadius
        initialExportFramePreset = exportFramePreset
        initialHorizontalExportAlignment = horizontalExportAlignment
        initialVerticalExportAlignment = verticalExportAlignment
        initialExpandsCanvasForAnnotations = expandsCanvasForAnnotations
    }

    private func canvasState() -> EditorCanvasState {
        EditorCanvasState(
            annotations: annotations,
            nextNumberLabel: nextNumberLabel,
            appliedCropPixelRect: appliedCropPixelRect,
            image: originalImage,
            pixelSize: imagePixelSize,
            pixelScale: sourcePixelScale,
            replacementID: replacementID
        )
    }

    private func restoreCanvasState(_ state: EditorCanvasState) {
        let keepSelection = selectedAnnotationIsText || selectedLensIndex != nil || inspectorTool == .image
        let selectedID = keepSelection ? editableSelectionIndex.map { annotations[$0].id } : nil
        if replacementID != state.replacementID {
            selectedTool = .move
            replacementID = state.replacementID
            requiresPrivacyReview = true
            replacementSaves.resetDestination()
            imagePixelSize = state.pixelSize
            sourcePixelScale = state.pixelScale
            originalImage = state.image
        }
        appliedCropPixelRect = state.appliedCropPixelRect
        annotations = state.annotations
        nextNumberLabel = state.nextNumberLabel
        selectedAnnotationIndex = selectedID.flatMap { id in
            annotations.firstIndex { $0.id == id && !isAnnotationHidden($0) }
        }
        calloutError = nil
        currentAnnotation = nil
        pencilPoints = []
        clearCropSelection()
    }

    private func recordHistory() {
        pushHistory(.canvas(canvasState()))
    }

    private func pushHistory(_ entry: EditorHistoryEntry) {
        undoStack.append(entry)
        redoStack.removeAll()
        updateHistoryAvailability()
    }

    private func beginDragHistory() {
        guard pendingDragHistoryState == nil else { return }
        pendingDragHistoryState = canvasState()
        didChangePendingDrag = false
    }

    private func commitDragHistory() {
        defer {
            pendingDragHistoryState = nil
            didChangePendingDrag = false
        }
        guard didChangePendingDrag, let state = pendingDragHistoryState else { return }
        pushHistory(.canvas(state))
    }

    private func updateHistoryAvailability() {
        canUndo = !undoStack.isEmpty
        canRedo = !redoStack.isEmpty
    }

    var outputResolutionText: String? {
        let size = exportBasePixelSize()
        // renderFinalImage truncates the frame size to whole pixels, and scaleBitmap rounds the
        // scaled dimensions, so mirror both steps here to advertise the exported size exactly.
        let baseWidth = Int(size.width)
        let baseHeight = Int(size.height)
        guard baseWidth > 0, baseHeight > 0 else { return nil }

        let scale = CGFloat(saveScale) / 100.0
        let outputWidth = max(1, Int((CGFloat(baseWidth) * scale).rounded()))
        let outputHeight = max(1, Int((CGFloat(baseHeight) * scale).rounded()))
        return L10n.format("ShotToolsDimensions", outputWidth, outputHeight)
    }

    private func buildOutputImage() -> (image: NSImage, data: Data)? {
        guard let renderedBitmap = renderFinalImage() else { return nil }

        let outputBitmap = scaleBitmap(renderedBitmap, to: saveScale)
        let outputScaleFactor = sourcePixelScale * CGFloat(saveScale) / 100
        outputBitmap.size = ImagePixelDensity.logicalSize(
            pixelWidth: outputBitmap.pixelsWide,
            pixelHeight: outputBitmap.pixelsHigh,
            scaleFactor: outputScaleFactor
        )

        let imageData: Data?
        switch saveFormat {
        case .png:
            imageData = outputBitmap.representation(using: .png, properties: [:])
        case .jpeg:
            imageData = outputBitmap.representation(using: .jpeg, properties: [.compressionFactor: saveJpegQuality])
        case .webp:
            imageData = outputBitmap.cgImage.flatMap {
                WebPImageEncoder.encode(
                    $0,
                    quality: saveJpegQuality,
                    scaleFactor: outputScaleFactor
                )
            }
        }

        guard let data = imageData else { return nil }

        let outputImage = NSImage(size: outputBitmap.size)
        outputImage.addRepresentation(outputBitmap)

        return (outputImage, data)
    }

    private func scaleBitmap(_ bitmap: NSBitmapImageRep, to percent: Int) -> NSBitmapImageRep {
        guard percent < 100, percent > 0 else { return bitmap }
        let factor = CGFloat(percent) / 100.0
        // Matches outputResolutionText's rounding so the advertised size is what gets exported.
        let newW = max(1, Int((CGFloat(bitmap.pixelsWide) * factor).rounded()))
        let newH = max(1, Int((CGFloat(bitmap.pixelsHigh) * factor).rounded()))
        guard newW > 0, newH > 0,
              let scaled = NSBitmapImageRep(
                bitmapDataPlanes: nil,
                pixelsWide: newW,
                pixelsHigh: newH,
                bitsPerSample: 8,
                samplesPerPixel: 4,
                hasAlpha: true,
                isPlanar: false,
                colorSpaceName: .deviceRGB,
                bytesPerRow: 0,
                bitsPerPixel: 0
              ),
              let sourceCG = bitmap.cgImage,
              let cgContext = NSGraphicsContext(bitmapImageRep: scaled)?.cgContext else {
            return bitmap
        }

        cgContext.interpolationQuality = .high
        cgContext.draw(sourceCG, in: CGRect(x: 0, y: 0, width: newW, height: newH))
        scaled.size = NSSize(width: newW, height: newH)
        return scaled
    }

    // MARK: - Private

    private func exportBasePixelSize() -> CGSize {
        guard let imagePixelRect = visiblePixelRect else { return .zero }
        return exportLayout(for: imagePixelRect.size, overflow: liveAnnotationOverflow).frameSize
    }

    /// The canvas growth shown in the editor; held steady while a drag is in progress.
    var annotationOverflow: AnnotationOverflowInsets {
        frozenAnnotationOverflow ?? liveAnnotationOverflow
    }

    /// Room the current annotations need past each image edge, in image pixels.
    var liveAnnotationOverflow: AnnotationOverflowInsets {
        guard effectiveExpandsCanvasForAnnotations, imagePixelSize.width > 0, imagePixelSize.height > 0 else { return .zero }
        var bounds = CGRect.null
        for annotation in annotations where annotation.tool.canOverflowImage {
            bounds = bounds.union(annotationPixelBounds(annotation))
        }
        return AnnotationOverflowInsets.fitting(bounds, imageSize: imagePixelSize)
    }

    /// The normalized area annotations may reach: the image, or the image plus the most the canvas
    /// can grow on every side.
    var annotationReach: CGRect {
        let unit = CGRect(x: 0, y: 0, width: 1, height: 1)
        guard effectiveExpandsCanvasForAnnotations, imagePixelSize.width > 0, imagePixelSize.height > 0 else { return unit }
        let reach = AnnotationOverflowInsets.maximumPixels(for: imagePixelSize)
        return unit.insetBy(dx: -reach / imagePixelSize.width, dy: -reach / imagePixelSize.height)
    }

    /// The normalized canvas area the editor currently shows around the image.
    private var visibleCanvasArea: CGRect {
        guard imagePixelSize.width > 0, imagePixelSize.height > 0 else { return CGRect(x: 0, y: 0, width: 1, height: 1) }
        let layout = ExportFrameLayout.make(
            imageSize: imagePixelSize,
            padding: canvasPadding,
            overflow: annotationOverflow,
            preset: exportFramePreset,
            horizontalAlignment: horizontalExportAlignment,
            verticalAlignment: verticalExportAlignment
        )
        return CGRect(
            x: -layout.imageRect.minX / imagePixelSize.width,
            y: -layout.imageRect.minY / imagePixelSize.height,
            width: layout.frameSize.width / imagePixelSize.width,
            height: layout.frameSize.height / imagePixelSize.height
        )
    }

    private func reachArea(for tool: EditTool) -> CGRect {
        appliedCropPixelRect != nil
            ? visibleNormalizedRect
            : tool.canOverflowImage ? annotationReach : CGRect(x: 0, y: 0, width: 1, height: 1)
    }

    private func clampedToReach(_ point: CGPoint, for tool: EditTool) -> CGPoint {
        let area = reachArea(for: tool)
        return CGPoint(x: min(area.maxX, max(area.minX, point.x)), y: min(area.maxY, max(area.minY, point.y)))
    }

    /// Where a press may start drawing or select something: the image, or, when the canvas
    /// grows to fit annotations, the whole visible canvas for tools that may leave the image.
    /// With a crop applied, only the applied frame is shown, so only it accepts presses.
    private func acceptsPress(at point: CGPoint, for tool: EditTool) -> Bool {
        if appliedCropPixelRect != nil, selectedTool != .crop { return isInsideVisibleFrame(point) }
        if (0...1).contains(point.x) && (0...1).contains(point.y) { return true }
        guard effectiveExpandsCanvasForAnnotations, tool.canOverflowImage || tool == .move else { return false }
        return visibleCanvasArea.contains(point)
    }

    /// Approximate drawn extent of an annotation in image pixels (top-left origin), including
    /// strokes, outlines, arrow heads, and text box decoration.
    func annotationPixelBounds(_ annotation: ScreenshotAnnotation) -> CGRect {
        let size = imagePixelSize
        guard size.width > 0, size.height > 0 else { return .null }
        func bounds(of points: [CGPoint]) -> CGRect {
            guard let first = points.first else { return .null }
            return points.dropFirst().reduce(CGRect(origin: first, size: .zero)) { $0.union(CGRect(origin: $1, size: .zero)) }
        }
        switch annotation.tool {
        case .arrow, .line:
            let line = scaledLinePoints(for: annotation, imageSize: size, origin: .zero)
            let outline = annotation.tool == .arrow
                ? annotation.arrowOutline(start: line.start, end: line.end).points
                : LineGeometry.outline(start: line.start, end: line.end, width: annotation.lineWidth,
                                       startCap: annotation.startCap, endCap: annotation.endCap)
            let reach = annotation.strokeAlignment == .inside ? 0 : annotation.outlineWidth
            let shape = outline.isEmpty ? bounds(of: [line.start, line.end]) : bounds(of: outline)
            return shape.insetBy(dx: -(reach + annotation.lineWidth / 2), dy: -(reach + annotation.lineWidth / 2))
        case .pencil:
            let points = annotation.points.map { CGPoint(x: $0.x * size.width, y: $0.y * size.height) }
            return bounds(of: points).insetBy(dx: -annotation.lineWidth, dy: -annotation.lineWidth)
        case .callout:
            let footprint = calloutFootprint(annotation)
            guard let tip = annotation.points.first else { return footprint }
            return footprint.union(CGRect(origin: scaledPoint(tip, imageSize: size, origin: .zero), size: .zero))
        case .text:
            let rect = normalizedTextDecoratedRect(for: annotation)
            return bounds(of: RotatableAnnotationGeometry.corners(of: rect, rotation: annotation.rotation, in: size))
        case .magnify:
            return MagnifyLens.visualBounds(scaledRect(annotation.rect, imageSize: size, origin: .zero))
        case .image:
            let corners = RotatableAnnotationGeometry.corners(of: annotation.rect, rotation: annotation.rotation, in: size)
            return annotation.imageAppearance.dropShadow.includingShadow(of: bounds(of: corners))
        case .pointer:
            let pointer = annotation.pointer
            let rect = RotatableAnnotationGeometry.scaledRect(annotation.rect.standardized, in: size)
            var shape = PointerGeometry.path(for: pointer.style, in: rect).boundingBoxOfPath.union(rect)
            if pointer.strokeWidth > 0 {
                // Matches the export stroke (default miter join), whose sharp tips reach past half the width.
                let stroked = PointerGeometry.path(for: pointer.style, in: rect)
                    .copy(strokingWithWidth: pointer.strokeWidth, lineCap: .butt, lineJoin: .miter, miterLimit: 10)
                shape = shape.union(stroked.boundingBoxOfPath)
            }
            if pointer.shadow.enabled {
                let shadow = pointer.shadow
                let spread = shadow.blur * 2 + max(abs(shadow.offsetX), abs(shadow.offsetY))
                shape = shape.insetBy(dx: -spread, dy: -spread)
            }
            let center = CGPoint(x: rect.midX, y: rect.midY)
            let corners = [
                CGPoint(x: shape.minX, y: shape.minY), CGPoint(x: shape.maxX, y: shape.minY),
                CGPoint(x: shape.minX, y: shape.maxY), CGPoint(x: shape.maxX, y: shape.maxY),
            ].map { RotatableAnnotationGeometry.rotate($0, around: center, by: annotation.rotation) }
            return bounds(of: corners)
        case .shape:
            let rect = RotatableAnnotationGeometry.scaledRect(annotation.rect.standardized, in: size)
            let shape = ShapeGeometry.strokeBounds(
                for: annotation.shapeKind, in: rect, parameters: annotation.shapeParameters,
                width: annotation.lineWidth, join: annotation.lineJoin,
                alignment: annotation.strokeAlignment, cap: annotation.startCap
            ).union(rect)
            let center = CGPoint(x: rect.midX, y: rect.midY)
            let corners = [
                CGPoint(x: shape.minX, y: shape.minY), CGPoint(x: shape.maxX, y: shape.minY),
                CGPoint(x: shape.minX, y: shape.maxY), CGPoint(x: shape.maxX, y: shape.maxY),
            ].map { RotatableAnnotationGeometry.rotate($0, around: center, by: annotation.rotation) }
            return bounds(of: corners)
        case .rectangle, .circle, .number, .emoji:
            let corners = RotatableAnnotationGeometry.corners(of: annotation.rect.standardized, rotation: annotation.rotation, in: size)
            let extra = annotation.tool == .rectangle || annotation.tool == .circle ? annotation.lineWidth : 0
            return bounds(of: corners).insetBy(dx: -extra, dy: -extra)
        case .blur, .crop, .move, .background, .spotlight:
            return .null
        }
    }

    private func originalLinePoints() -> LinePoints {
        if dragOriginalPoints.count >= 2 {
            return (dragOriginalPoints[0], dragOriginalPoints[1])
        }
        return (
            start: dragOriginalRect.origin,
            end: CGPoint(x: dragOriginalRect.origin.x + dragOriginalRect.width,
                         y: dragOriginalRect.origin.y + dragOriginalRect.height)
        )
    }

    /// Bends the arrow so its curve passes nearest `point`, snapping straight within a few
    /// screen points of the chord.
    private func bendArrow(at index: Int, toward point: CGPoint, displaySize: CGSize) {
        let size = hitTestImageSize
        let line = linePoints(for: annotations[index])
        let start = CGPoint(x: line.start.x * size.width, y: line.start.y * size.height)
        let end = CGPoint(x: line.end.x * size.width, y: line.end.y * size.height)
        var bend = ArrowGeometry.bend(start: start, end: end, handle: CGPoint(x: point.x * size.width, y: point.y * size.height))
        let pixelsPerPoint = displaySize.width > 0 ? size.width / displaySize.width : 1
        if abs(bend) * hypot(end.x - start.x, end.y - start.y) < 6 * pixelsPerPoint {
            bend = 0
        }
        annotations[index].arrow.bend = bend
        markDirty()
    }


    private func makeRect(from start: CGPoint, to end: CGPoint, isAspectLocked: Bool = false) -> CGRect {
        // Arrow/line store start in origin and end in maxX/maxY (can be negative width/height)
        if selectedTool == .arrow || selectedTool == .line {
            return CGRect(x: start.x, y: start.y, width: end.x - start.x, height: end.y - start.y)
        }

        if isAspectLocked && selectedTool.keepsSidesEqualWithShift {
            let constrainedEnd = evenSidedCorner(from: start, to: end,
                                                 within: selectedTool == .spotlight ? reachArea(for: .spotlight) : nil)
            return CGRect(
                x: min(start.x, constrainedEnd.x),
                y: min(start.y, constrainedEnd.y),
                width: abs(constrainedEnd.x - start.x),
                height: abs(constrainedEnd.y - start.y)
            )
        }

        return CGRect(
            x: min(start.x, end.x),
            y: min(start.y, end.y),
            width: abs(end.x - start.x),
            height: abs(end.y - start.y)
        )
    }

    /// The corner a drag from `anchor` to `point` reaches when Shift keeps a shape's sides equal in
    /// image pixels: as far from `anchor` on both axes as the farther of the two, toward the
    /// pointer. On an axis the pointer is level with `anchor`, it goes the `fallback` way.
    /// With `area`, the side shrinks so the corner stays inside it on both axes.
    private func evenSidedCorner(from anchor: CGPoint, to point: CGPoint, fallback: (x: CGFloat, y: CGFloat) = (1, 1),
                                 within area: CGRect? = nil) -> CGPoint {
        let dx = point.x - anchor.x
        let dy = point.y - anchor.y
        let pixelWidth = max(1.0, imagePixelSize.width)
        let pixelHeight = max(1.0, imagePixelSize.height)
        var side = max(abs(dx * pixelWidth), abs(dy * pixelHeight))
        let signX: CGFloat = dx > 0 ? 1 : dx < 0 ? -1 : fallback.x
        let signY: CGFloat = dy > 0 ? 1 : dy < 0 ? -1 : fallback.y
        if let area {
            let roomX = (signX > 0 ? area.maxX - anchor.x : anchor.x - area.minX) * pixelWidth
            let roomY = (signY > 0 ? area.maxY - anchor.y : anchor.y - area.minY) * pixelHeight
            side = min(side, max(0, roomX), max(0, roomY))
        }
        return CGPoint(x: anchor.x + signX * side / pixelWidth, y: anchor.y + signY * side / pixelHeight)
    }

    func beginTextAtCenter() {
        beginText(at: visibleCenter, centered: true)
    }

    private func beginText(at point: CGPoint, centered: Bool = false) {
        centerTextOnAnchor = centered
        calloutError = nil
        textEditPosition = point
        textEditValue = ""
        isEditingText = true
    }

    func commitTextAnnotation() {
        guard let pos = textEditPosition, !textEditValue.isEmpty else {
            cancelTextAnnotation()
            return
        }
        if creationCalloutShape != nil {
            if placeCallout(at: pos, text: textEditValue, centered: centerTextOnAnchor) { cancelTextAnnotation() }
            return
        }
        // Size the rect based on the chosen font size (normalized to image)
        let normFontHeight = textFontSize / 500.0 // approximate normalized height
        let textWidth = max(0.05, CGFloat(textEditValue.count) * normFontHeight * 0.6)
        let rect = CGRect(x: pos.x - (centerTextOnAnchor ? textWidth / 2 : 0), y: pos.y - normFontHeight / 2,
                          width: textWidth, height: normFontHeight)
        let appearance = defaultTextAppearance
        commitAnnotation(ScreenshotAnnotation(
            tool: .text,
            rect: rect,
            color: appearance.textColor,
            textColor: numberTextColor,
            lineWidth: lineWidth,
            text: textEditValue,
            points: [],
            fontSize: textFontSize,
            fontFamily: textFontFamily,
            isBold: textIsBold,
            isItalic: textIsItalic,
            isUnderlined: textIsUnderlined,
            textBoxStyle: appearance.style,
            textThemeOverrides: appearance.overrides,
            redactionBlurPreset: redactionStrength.blurPreset ?? .medium,
            arrow: arrowShape
        ))
        cancelTextAnnotation()
    }

    func cancelTextAnnotation() {
        centerTextOnAnchor = false
        textEditPosition = nil
        textEditValue = ""
        isEditingText = false
    }

    private func rotateCallout(_ annotation: inout ScreenshotAnnotation, to angle: CGFloat) {
        guard imagePixelSize.width > 0, imagePixelSize.height > 0, let tip = annotation.points.first else { return }
        let center = RotatableAnnotationGeometry.center(of: annotation.rect, in: imagePixelSize)
        let pixelTip = scaledPoint(tip, imageSize: imagePixelSize, origin: .zero)
        let rotated = RotatableAnnotationGeometry.rotate(pixelTip, around: center, by: angle - annotation.rotation)
        annotation.points = [CGPoint(x: rotated.x / imagePixelSize.width, y: rotated.y / imagePixelSize.height)]
        annotation.rotation = angle
    }

    private func calloutFootprint(_ annotation: ScreenshotAnnotation) -> CGRect {
        guard let tip = annotation.points.first else { return .null }
        let body = RotatableAnnotationGeometry.scaledRect(annotation.rect, in: imagePixelSize)
        let scale = imagePixelSize.width / 800
        let path = CalloutGeometry.orientedPath(body: body, tip: scaledPoint(tip, imageSize: imagePixelSize, origin: .zero),
                                                cornerRadius: annotation.textBoxStyle.cornerRadius * scale,
                                                pointerWidth: annotation.calloutPointerWidth * scale,
                                                rotation: annotation.rotation, shape: annotation.calloutShape)
        return path.boundingBoxOfPath.insetBy(dx: -annotation.textBoxStyle.borderWidth * scale / 2,
                                              dy: -annotation.textBoxStyle.borderWidth * scale / 2)
    }

    /// Fits an auto-width body to its text around the same center, kept on the image.
    private func autoSized(_ annotation: ScreenshotAnnotation) -> ScreenshotAnnotation {
        let size = imagePixelSize
        guard annotation.tool == .callout, annotation.calloutAutoWidth, size.width > 0, size.height > 0 else { return annotation }
        let width = CalloutTextLayout.fittedWidth(annotation, imageSize: size) / size.width
        guard abs(width - annotation.rect.width) * size.width > 0.01 else { return annotation }
        var sized = annotation
        let margin = annotation.textBoxStyle.borderWidth / 1600
        let x = annotation.rect.midX - width / 2
        let reach = annotationReach
        sized.rect.origin.x = annotation.isRotated ? x : max(reach.minX + margin, min(reach.maxX - margin - width, x))
        sized.rect.size.width = width
        sized.calloutMinimumHeight = 0
        return sized
    }

    private func calloutFits(_ original: ScreenshotAnnotation) -> Bool {
        guard original.tool == .callout else { return true }
        let candidate = autoSized(original)
        let reach = annotationReach
        guard let rect = CalloutTextLayout.reflow(candidate, imageSize: imagePixelSize, bounds: reach),
              let tip = candidate.points.first,
              (reach.minX...reach.maxX).contains(tip.x), (reach.minY...reach.maxY).contains(tip.y) else {
            calloutError = L10n.text("ShotRecoveryCalloutMoveUp")
            return false
        }
        var reflowed = candidate
        reflowed.rect = rect
        let bounds = calloutFootprint(reflowed)
        let epsilon: CGFloat = 0.001
        let limit = CGRect(x: reach.minX * imagePixelSize.width, y: reach.minY * imagePixelSize.height,
                           width: reach.width * imagePixelSize.width, height: reach.height * imagePixelSize.height)
        guard !bounds.isNull, bounds.minX >= limit.minX - epsilon, bounds.minY >= limit.minY - epsilon,
              bounds.maxX <= limit.maxX + epsilon, bounds.maxY <= limit.maxY + epsilon else {
            calloutError = L10n.text("ShotRecoveryCalloutOutlineFit")
            return false
        }
        return true
    }

    private func applyCalloutReflowOrAssign(_ value: ScreenshotAnnotation, at index: Int) {
        var candidate = autoSized(value)
        if candidate.tool == .callout {
            guard calloutFits(candidate),
                  let rect = CalloutTextLayout.reflow(candidate, imageSize: imagePixelSize, bounds: annotationReach) else { return }
            candidate.rect = rect
            calloutError = nil
        }
        annotations[index] = candidate
        markDirty()
    }

    func chooseRectangleCallout() {
        selectedTool = .text
        selectedAnnotationIndex = nil
        setCalloutShape(.rectangle)
    }

    private func hasCalloutTail(_ annotation: ScreenshotAnnotation) -> Bool {
        guard let point = annotation.points.first, annotation.calloutPointerWidth > 0 else { return false }
        let body = RotatableAnnotationGeometry.scaledRect(annotation.rect, in: imagePixelSize)
        let center = CGPoint(x: body.midX, y: body.midY)
        let tip = RotatableAnnotationGeometry.rotate(scaledPoint(point, imageSize: imagePixelSize, origin: .zero),
                                                    around: center, by: -annotation.rotation)
        if annotation.calloutShape == .rectangle {
            let scale = imagePixelSize.width / 800
            return CalloutGeometry.attachment(body: body, tip: tip, cornerRadius: annotation.textBoxStyle.cornerRadius * scale,
                                              pointerWidth: annotation.calloutPointerWidth * scale) != nil
        }
        return hypot((tip.x - center.x) / (body.width / 2), (tip.y - center.y) / (body.height / 2)) > 1
    }

    func setCalloutShape(_ shape: CalloutShape?) {
        guard shape != inspectorCalloutShape else { return }
        calloutError = nil
        guard let index = selectedIndex(using: { $0.toolbarTool == .text }) else {
            guard selectedTool.toolbarTool == .text else { return }
            selectedTool = .text
            defaultCalloutShape = shape
            switchStyleSlot()
            return
        }

        var candidate = annotations[index]
        let size = imagePixelSize
        guard size.width > 0, size.height > 0 else {
            calloutError = L10n.text("ShotRecoveryCalloutImageNotReady")
            return
        }
        let oldBody = RotatableAnnotationGeometry.scaledRect(candidate.rect, in: size)
        let oldContent = candidate.tool == .callout
            ? CalloutTextLayout.contentRect(for: candidate, body: oldBody, scale: size.width / 800)
            : oldBody
        if candidate.tool == .text { candidate.plainTextColor = candidate.color }
        let theme = shape?.theme(key: textAccent(for: shape), fontSize: candidate.fontSize, imageWidth: size.width)
        if !candidate.textThemeOverrides.contains(.box) { candidate.textBoxStyle = theme?.style ?? .plain }
        if !candidate.textThemeOverrides.contains(.foreground) {
            candidate.color = theme?.textColor ?? candidate.plainTextColor ?? selectedColor
        } else if candidate.textBoxStyle.preset != .plain, !candidate.textThemeOverrides.contains(.box) {
            candidate.textBoxStyle.preset = .custom
        }

        if let shape {
            candidate.calloutShape = shape
            if candidate.tool == .text {
                candidate.tool = .callout
                candidate.calloutPointerWidth = startingPointerWidth(fontSize: candidate.fontSize)
                candidate.calloutAutoWidth = true
                let center = CGPoint(x: candidate.rect.midX, y: candidate.rect.midY)
                guard let fitted = fittedCallout(candidate, at: center, centered: true) else { return }
                candidate = fitted
            } else {
                let keepTail = hasCalloutTail(annotations[index])
                candidate = autoSized(candidate)
                if let rect = CalloutTextLayout.reflow(candidate, imageSize: size, bounds: annotationReach) { candidate.rect = rect }
                if !calloutFits(candidate) || (keepTail && !hasCalloutTail(candidate)) {
                    // A narrower text column may grow over the target. Move the body, never the aim.
                    let center = CGPoint(x: oldBody.midX / size.width, y: oldBody.midY / size.height)
                    guard let fitted = fittedCallout(candidate, at: center, centered: true,
                                                     width: candidate.calloutAutoWidth ? nil : oldBody.width,
                                                     height: candidate.calloutMinimumHeight * size.height,
                                                     fixedTip: candidate.points.first, requiresTail: keepTail) else { return }
                    candidate = fitted
                }
            }
        } else {
            candidate.tool = .text
            candidate.points = []
            candidate.wrapsText = true
            candidate.calloutShape = .rectangle
            candidate.calloutAutoWidth = false
            candidate.rect = CGRect(x: oldContent.minX / size.width, y: oldContent.minY / size.height,
                                    width: oldContent.width / size.width, height: oldContent.height / size.height)
        }
        recordHistory()
        annotations[index] = candidate
        calloutError = nil
        markDirty()
    }

    @discardableResult
    func placeCallout(at point: CGPoint, text: String = "Callout", centered: Bool = false) -> Bool {
        let appearance = defaultTextAppearance
        var annotation = ScreenshotAnnotation(
            tool: .callout, rect: .zero, color: appearance.textColor, lineWidth: 0, text: text, points: [],
            fontSize: textFontSize, fontFamily: textFontFamily, isBold: textIsBold,
            isItalic: textIsItalic, isUnderlined: textIsUnderlined, textBoxStyle: appearance.style,
            textThemeOverrides: appearance.overrides, plainTextColor: defaultTextColor ?? selectedColor,
            calloutShape: creationCalloutShape ?? .rectangle,
            calloutPointerWidth: startingPointerWidth(fontSize: textFontSize)
        )
        annotation.calloutAutoWidth = true
        guard let fitted = fittedCallout(annotation, at: point, centered: centered) else { return false }
        commitAnnotation(fitted)
        return true
    }

    private func fittedCallout(_ source: ScreenshotAnnotation, at point: CGPoint, centered: Bool = false,
                               width preferredWidth: CGFloat? = nil, height preferredHeight: CGFloat? = nil,
                               fixedTip: CGPoint? = nil, requiresTail: Bool = true) -> ScreenshotAnnotation? {
        let size = imagePixelSize
        guard !source.text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            calloutError = L10n.text("ShotRecoveryCalloutNeedsText")
            return nil
        }
        guard size.width > 0, size.height > 0, point.x.isFinite, point.y.isFinite else {
            calloutError = L10n.text("ShotRecoveryCalloutImageNotReady")
            return nil
        }
        let scale = size.width / 800
        let margin = max(0.001, source.textBoxStyle.borderWidth * scale / 2)
        let availableWidth = size.width - 2 * margin
        let availableHeight = size.height - 2 * margin
        guard availableWidth > 0, availableHeight > 0, !requiresTail || source.calloutPointerWidth > 0 else {
            calloutError = L10n.text("ShotRecoveryCalloutPointerWidth")
            return nil
        }

        let anchor = CGPoint(x: point.x * size.width, y: point.y * size.height)
        // Without a requested size the body hugs its text; long text wraps at the usual cap.
        let fitsText = preferredWidth == nil
        let defaultWidth = min(availableWidth, preferredWidth ?? CalloutTextLayout.fittedWidth(source, imageSize: size))
        let defaultHeight = min(availableHeight, preferredHeight ?? 0)
        // A wider body may fit unusually small images or large text; it then keeps that width.
        let widths = [defaultWidth, max(1, availableWidth - min(8, availableWidth / 2)),
                      max(1, availableWidth - min(1, availableWidth / 2)), availableWidth]
        for width in widths where width <= availableWidth {
            for minimumHeight in [defaultHeight, CGFloat(0)] {
                var annotation = source
                annotation.calloutAutoWidth = false
                annotation.rect = CGRect(x: margin / size.width, y: margin / size.height,
                                         width: width / size.width, height: max(1, minimumHeight) / size.height)
                annotation.calloutMinimumHeight = minimumHeight / size.height
                guard let rect = CalloutTextLayout.reflow(annotation, imageSize: size) else { continue }
                let bodyHeight = rect.height * size.height
                guard bodyHeight <= availableHeight else { continue }
                let click = centered ? CGPoint(x: anchor.x - width / 2, y: anchor.y - bodyHeight / 2) : anchor

                var best: (annotation: ScreenshotAnnotation, displacement: CGFloat, length: CGFloat)?
                func consider(_ body: CGRect, tip: CGPoint, length: CGFloat) {
                    var placed = annotation
                    placed.rect = CGRect(x: body.minX / size.width, y: body.minY / size.height,
                                         width: width / size.width, height: bodyHeight / size.height)
                    placed.points = [tip]
                    guard (!requiresTail || hasCalloutTail(placed)), calloutFits(placed) else { return }
                    let displacement = (body.minX - click.x) * (body.minX - click.x) + (body.minY - click.y) * (body.minY - click.y)
                    if let current = best, displacement > current.displacement ||
                        (displacement == current.displacement && length <= current.length) { return }
                    placed.calloutAutoWidth = source.calloutAutoWidth && fitsText && width == defaultWidth
                    best = (placed, displacement, length)
                }

                if let fixedTip {
                    let aim = scaledPoint(fixedTip, imageSize: size, origin: .zero)
                    let bodySize = CGSize(width: width, height: bodyHeight)
                    let extent = CGRect(origin: .zero, size: bodySize).applying(CGAffineTransform(rotationAngle: source.rotation))
                    let xInset = (extent.width - width) / 2, yInset = (extent.height - bodyHeight) / 2
                    let minX = margin + xInset, maxX = size.width - margin - width - xInset
                    let minY = margin + yInset, maxY = size.height - margin - bodyHeight - yInset
                    guard minX <= maxX, minY <= maxY else { continue }
                    let gap: CGFloat = 8
                    let origins = [
                        click, CGPoint(x: click.x, y: aim.y - gap - bodyHeight - yInset),
                        CGPoint(x: click.x, y: aim.y + gap + yInset),
                        CGPoint(x: aim.x - gap - width - xInset, y: click.y),
                        CGPoint(x: aim.x + gap + xInset, y: click.y)
                    ]
                    for origin in origins {
                        let clamped = CGPoint(x: min(maxX, max(minX, origin.x)), y: min(maxY, max(minY, origin.y)))
                        consider(CGRect(origin: clamped, size: bodySize), tip: fixedTip, length: 0)
                    }
                    if let best { calloutError = nil; return best.annotation }
                    continue
                }

                for edge in [CalloutEdge.bottom, .top, .right, .left] {
                    let vertical = edge == .top || edge == .bottom
                    let spare = vertical ? availableHeight - bodyHeight : availableWidth - width
                    // The tail starts in proportion to the text, never shorter than before.
                    let maxLength = min(max(40, min(160 * scale, 1.25 * source.fontSize * scale)), spare)
                    guard maxLength >= 1 else { continue }
                    let baseX = max(margin, min(size.width - margin - width, click.x))
                    let baseY = max(margin, min(size.height - margin - bodyHeight, click.y))
                    let localSpace: CGFloat
                    switch edge {
                    case .top: localSpace = baseY - margin
                    case .bottom: localSpace = size.height - margin - baseY - bodyHeight
                    case .left: localSpace = baseX - margin
                    case .right: localSpace = size.width - margin - baseX - width
                    }
                    let localLength = min(maxLength, localSpace)
                    for length in [maxLength, localLength] where length >= min(8, maxLength) {
                        let minX = margin + (edge == .left ? length : 0)
                        let maxX = max(minX, size.width - margin - width - (edge == .right ? length : 0))
                        let minY = margin + (edge == .top ? length : 0)
                        let maxY = max(minY, size.height - margin - bodyHeight - (edge == .bottom ? length : 0))
                        let x = max(minX, min(maxX, click.x))
                        let y = max(minY, min(maxY, click.y))
                        let body = CGRect(x: x, y: y, width: width, height: bodyHeight)
                        let tip: CGPoint
                        switch edge {
                        case .top: tip = CGPoint(x: x + width * 0.8, y: y - length)
                        case .bottom: tip = CGPoint(x: x + width * 0.8, y: y + bodyHeight + length)
                        case .left: tip = CGPoint(x: x - length, y: y + bodyHeight / 2)
                        case .right: tip = CGPoint(x: x + width + length, y: y + bodyHeight / 2)
                        }
                        let aimed = RotatableAnnotationGeometry.rotate(tip, around: CGPoint(x: body.midX, y: body.midY), by: source.rotation)
                        consider(body, tip: CGPoint(x: aimed.x / size.width, y: aimed.y / size.height), length: length)
                    }
                }
                if let best {
                    calloutError = nil
                    return best.annotation
                }
            }
        }
        calloutError = L10n.text("ShotRecoveryCalloutPointerFit")
        return nil
    }

    var selectedCallout: ScreenshotAnnotation? {
        selectedIndex(using: { $0 == .callout }).map { annotations[$0] }
    }

    var selectedTextAnnotation: ScreenshotAnnotation? {
        selectedIndex(using: { $0.toolbarTool == .text }).map { annotations[$0] }
    }

    var calloutPositionDescription: String {
        guard let callout = selectedCallout, let tip = callout.points.first else { return "" }
        return L10n.format("ShotToolsCalloutPosition", Int((callout.rect.width * imagePixelSize.width).rounded()),
                           Int((tip.x * imagePixelSize.width).rounded()), Int((tip.y * imagePixelSize.height).rounded()))
    }

    func updateSelectedText(_ text: String) {
        guard let index = selectedIndex(using: { $0.toolbarTool == .text }), annotations[index].text != text else { return }
        guard !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            calloutError = L10n.text("ShotRecoveryTextRequired")
            return
        }
        var candidate = annotations[index]
        candidate.text = text
        if candidate.tool == .text {
            let body = RotatableAnnotationGeometry.scaledRect(candidate.rect, in: imagePixelSize)
            let measured = (text as NSString).boundingRect(
                with: CGSize(width: max(1, body.width), height: .greatestFiniteMagnitude),
                options: [.usesLineFragmentOrigin, .usesFontLeading],
                attributes: CalloutTextLayout.attributes(for: candidate, imageWidth: imagePixelSize.width)
            )
            let height = max(1, ceil(measured.height)) / imagePixelSize.height
            candidate.rect.origin.y = candidate.rect.midY - height / 2
            candidate.rect.size.height = height
            candidate.wrapsText = true
        }
        guard calloutFits(candidate) else { return }
        calloutError = nil
        recordHistory()
        applyCalloutReflowOrAssign(candidate, at: index)
    }

    var calloutPointerWidthForInspector: CGFloat {
        (selectedCallout?.calloutPointerWidth ?? startingPointerWidth(fontSize: textFontSize)) * imagePixelSize.width / 800
    }

    func updateCalloutPointerWidth(_ value: CGFloat) {
        guard imagePixelSize.width > 0 else { return }
        let referenceValue = value * 800 / imagePixelSize.width
        guard let index = selectedAnnotationIndex, selectedCallout != nil else {
            calloutPointerWidth = referenceValue
            return
        }
        var candidate = annotations[index]
        candidate.calloutPointerWidth = referenceValue
        guard calloutFits(candidate) else { return }
        if !isGroupingTextStyleEdit { recordHistory() }
        annotations[index] = candidate
        calloutError = nil
        markDirty()
    }

    func adjustCallout(bodyX: CGFloat = 0, bodyY: CGFloat = 0, width: CGFloat = 0, tipX: CGFloat = 0, tipY: CGFloat = 0) {
        guard let index = selectedAnnotationIndex, let existing = selectedCallout,
              imagePixelSize.width > 0, imagePixelSize.height > 0, let tip = existing.points.first else { return }
        var candidate = existing
        let dx = bodyX / imagePixelSize.width, dy = bodyY / imagePixelSize.height
        candidate.rect = candidate.rect.offsetBy(dx: dx, dy: dy)
        candidate.rect.size.width += width / imagePixelSize.width
        if width != 0 { candidate.calloutAutoWidth = false }
        candidate.points = [CGPoint(x: tip.x + dx + tipX / imagePixelSize.width,
                                    y: tip.y + dy + tipY / imagePixelSize.height)]
        guard calloutFits(candidate), let rect = CalloutTextLayout.reflow(candidate, imageSize: imagePixelSize, bounds: annotationReach) else { return }
        candidate.rect = rect
        recordHistory()
        annotations[index] = candidate
        calloutError = nil
        markDirty()
    }

    func placeNumberAnnotation(at position: CGPoint) {
        guard imagePixelSize.width > 0, imagePixelSize.height > 0 else { return }
        let sidePixels = currentNumberSidePixels()
        let normW = sidePixels / imagePixelSize.width
        let normH = sidePixels / imagePixelSize.height
        let rect = CGRect(
            x: position.x - normW / 2,
            y: position.y - normH / 2,
            width: normW,
            height: normH
        )
        commitAnnotation(ScreenshotAnnotation(
            tool: .number,
            rect: rect,
            color: selectedColor,
            textColor: numberTextColor,
            lineWidth: lineWidth,
            text: "\(nextNumberLabel)",
            points: [],
            redactionBlurPreset: redactionStrength.blurPreset ?? .medium,
            arrow: arrowShape
        ))
        nextNumberLabel += 1
    }

    enum RedactMode: String, CaseIterable { case blur = "Blur", pixelate = "Pixelate", solid = "Solid" }

    var redactMode: RedactMode {
        if let index = editableSelectionIndex, annotations[index].tool == .blur {
            let mark = annotations[index]
            return mark.isOpaqueRedaction ? .solid : (mark.isPixelatedRedaction ? .pixelate : .blur)
        }
        return redactionStrength == .solid ? .solid : (pixelate ? .pixelate : .blur)
    }

    func setRedactMode(_ mode: RedactMode) {
        guard mode != redactMode else { return }
        if let index = editableSelectionIndex, annotations[index].tool == .blur {
            recordHistory()
            annotations[index].isOpaqueRedaction = mode == .solid
            annotations[index].isPixelatedRedaction = mode == .pixelate
            markDirty()
        } else {
            pixelate = mode == .pixelate
            if mode == .solid { redactionStrength = .solid }
            else if redactionStrength == .solid { redactionStrength = .medium }
        }
    }

    func selectedRedactionStrength() -> RedactionStrength? {
        guard selectedAnnotationIsBlur, let index = selectedAnnotationIndex else { return nil }
        return annotations[index].redactionStrength
    }

    func selectedNumberBadgeColor() -> Color? {
        guard selectedAnnotationIsNumber, let index = selectedAnnotationIndex else { return nil }
        return annotations[index].color
    }

    func selectedNumberTextColor() -> Color? {
        guard selectedAnnotationIsNumber, let index = selectedAnnotationIndex else { return nil }
        return annotations[index].textColor
    }

    func selectedNumberSizeMultiplier() -> CGFloat? {
        guard selectedAnnotationIsNumber else { return nil }
        let currentWidthPixels = annotations[selectedAnnotationIndex ?? 0].rect.width * imagePixelSize.width
        let baseWidthPixels = baseNumberSidePixels()
        guard baseWidthPixels > 0 else { return nil }
        return currentWidthPixels / baseWidthPixels
    }

    @discardableResult
    func updateSelectedNumberSizeMultiplier(_ multiplier: CGFloat) -> Bool {
        guard selectedAnnotationIsNumber,
              let index = selectedAnnotationIndex,
              imagePixelSize.width > 0,
              imagePixelSize.height > 0 else {
            return false
        }

        recordHistory()
        var annotation = annotations[index]
        let sidePixels = max(numberCircleMinimumDisplayPixels, baseNumberSidePixels() * multiplier)
        let normW = sidePixels / imagePixelSize.width
        let normH = sidePixels / imagePixelSize.height
        let center = CGPoint(x: annotation.rect.midX, y: annotation.rect.midY)
        annotation.rect = CGRect(
            x: center.x - normW / 2,
            y: center.y - normH / 2,
            width: normW,
            height: normH
        )
        annotations[index] = annotation
        markDirty()
        return true
    }

    @discardableResult
    func updateSelectedNumberBadgeColor(_ color: Color) -> Bool {
        guard selectedAnnotationIsNumber, let index = selectedAnnotationIndex else {
            return false
        }

        recordPaintHistory()
        annotations[index].color = color
        markDirty()
        return true
    }

    @discardableResult
    func updateSelectedNumberTextColor(_ color: Color) -> Bool {
        guard selectedAnnotationIsNumber, let index = selectedAnnotationIndex else {
            return false
        }

        recordHistory()
        annotations[index].textColor = color
        markDirty()
        return true
    }

    @discardableResult
    func updateSelectedRedactionStrength(_ strength: RedactionStrength) -> Bool {
        guard selectedAnnotationIsBlur, let index = selectedAnnotationIndex else {
            return false
        }

        recordHistory()
        annotations[index].redactionStrength = strength
        markDirty()
        return true
    }

    // MARK: - Magnify pixels

    private final class LensPreview {
        var requested: MagnifyRaster?
        var rendered: MagnifyRaster?
        var image: CGImage?
        var rendering = false
    }

    /// Frames up to this side render in a few milliseconds, so they are drawn inline. This keeps a dragged lens's
    /// contents in step with the pointer instead of trailing it by an asynchronous frame and a second redraw.
    private static let inlineLensPreviewSide = 512

    func lensRaster(for annotation: ScreenshotAnnotation, preview: Bool) -> MagnifyRaster {
        let bounds = scaledRect(annotation.rect, imageSize: imagePixelSize, origin: .zero)
        var redactions = annotations.filter { $0.tool == .blur }
        if preview, let currentAnnotation, currentAnnotation.tool == .blur { redactions.append(currentAnnotation) }
        let adjusting = frozenAnnotationOverflow != nil && selectedLensIndex.map { annotations[$0].id } == annotation.id
        let limit = preview ? (adjusting ? Self.inlineLensPreviewSide : 2048) : Int.max
        return MagnifyRaster(bounds: bounds, lens: annotation.lens,
                             masks: redactions.drawOrderIndices.map { index in
                                 let mark = redactions[index]
                                 return LensRedaction(normalizedRect: mark.rect.standardized,
                                                      preset: mark.isOpaqueRedaction ? nil : mark.redactionBlurPreset,
                                                      isPixelated: mark.isPixelatedRedaction)
                             },
                             side: min(limit, Int(ceil(MagnifyLens.visualBounds(bounds).width))),
                             sourceBounds: replacementID == nil ? appliedCropPixelRect : visiblePixelRect,
                             pixelDensity: sourcePixelScale)
    }

    func lensPreview(for annotation: ScreenshotAnnotation) -> CGImage? {
        let id = annotation.id
        let raster = lensRaster(for: annotation, preview: true)
        let preview = lensPreviews[id] ?? LensPreview()
        if preview.requested == raster { return preview.image }
        lensPreviews[id] = preview
        // A frame sampled before a redaction must disappear immediately, even during a drag.
        if preview.requested?.masks != raster.masks {
            preview.image = nil
            preview.rendered = nil
        }
        preview.requested = raster
        guard let source = annotationSource else { return preview.image }
        if raster.side <= Self.inlineLensPreviewSide {
            preview.image = raster.render(source: source)
            preview.rendered = raster
            if preview.image == nil { NSLog("Could not render screenshot lens preview") }
            return preview.image
        }
        if !preview.rendering {
            preview.rendering = true
            Task { [weak self] in
                defer { preview.rendering = false }
                while let request = preview.requested, request != preview.rendered {
                    let frame = await Task.detached(priority: .userInitiated) { request.render(source: source) }.value
                    guard let self, self.lensPreviews[id] === preview else { return }
                    // An inline frame may have caught up while this one rendered; never replace it with an older one.
                    guard preview.requested != preview.rendered else { return }
                    // A superseded frame shows stale geometry or zoom; drop it and render the latest request instead.
                    if request == preview.requested {
                        preview.image = frame
                        preview.rendered = request
                        if frame == nil { NSLog("Could not render screenshot lens preview") }
                        self.objectWillChange.send()
                    }
                }
            }
        }
        return preview.image
    }

    var selectedLensPreviewFailed: Bool {
        guard let index = selectedLensIndex, let preview = lensPreviews[annotations[index].id] else { return false }
        return !preview.rendering && preview.image == nil
    }

    private func exportedLens(for annotation: ScreenshotAnnotation, source: CGImage) -> CGImage? {
        let raster = lensRaster(for: annotation, preview: false)
        if let preview = lensPreviews[annotation.id], preview.rendered == raster, let image = preview.image { return image }
        return raster.render(source: source)
    }

    private var annotationSource: CGImage? {
        if redactionSourceImage == nil {
            redactionSourceImage = originalImage?.cgImage(forProposedRect: nil, context: nil, hints: nil)
        }
        return redactionSourceImage
    }

    // MARK: - Redaction pixels

    var previewAnnotationsInDrawOrder: [ScreenshotAnnotation] {
        var preview = annotations
        if let currentAnnotation {
            preview.append(currentAnnotation)
        }
        // Crop mode shows the whole source, so marks outside the applied frame appear there too.
        let showsHidden = selectedTool == .crop || appliedCropPixelRect == nil
        return preview.drawOrderIndices.map { preview[$0] }.filter {
            ($0.tool != .magnify || !hidesLensesForReview) && (showsHidden || !isAnnotationHidden($0))
        }
    }

    /// Everything below the opaque redactions, in the order the export stacks it.
    var previewAnnotationLayers: [AnnotationPreviewLayer] {
        previewAnnotationsInDrawOrder.filter { !$0.isOpaqueRedaction }.previewLayers
    }

    /// The blurred pixels for a redaction, shared by the preview and export. A nil result means
    /// they could not be rendered, and callers must then cover the area with a solid fill.
    func redactionPatch(for annotation: ScreenshotAnnotation) -> RedactionPatch? {
        let key = RedactionPatchKey(annotation)
        if let cached = redactionPatches[key] { return cached }

        guard let source = annotationSource,
              let patch = ScreenshotRedactionRenderer.patch(
                normalizedRect: annotation.rect,
                source: source,
                preset: annotation.redactionBlurPreset,
                isPixelated: annotation.isPixelatedRedaction,
                pixelDensity: sourcePixelScale,
                sourceBounds: appliedCropPixelRect
              ) else {
            return nil
        }

        let bytes = patch.image.bytesPerRow * patch.image.height
        if redactionPatchBytes + bytes > Self.maximumRedactionPatchBytes {
            evictRedactionPatches()
        }
        redactionPatches[key] = patch
        redactionPatchBytes += bytes
        return patch
    }

    private func invalidateRedactionPatches() {
        redactionSourceImage = nil
        evictRedactionPatches()
    }

    func evictRedactionPatches() {
        redactionPatches.removeAll()
        redactionPatchBytes = 0
    }

    private static let maximumRedactionPatchBytes = 256 * 1024 * 1024

    private struct RedactionPatchKey: Hashable {
        let x: CGFloat
        let y: CGFloat
        let width: CGFloat
        let height: CGFloat
        let preset: String
        let isPixelated: Bool

        init(_ annotation: ScreenshotAnnotation) {
            x = annotation.rect.minX
            y = annotation.rect.minY
            width = annotation.rect.width
            height = annotation.rect.height
            preset = annotation.redactionBlurPreset.rawValue
            isPixelated = annotation.isPixelatedRedaction
        }
    }

    func renderFinalImage(
        croppingTo explicitCropPixelRect: CGRect? = nil,
        includesExportDecorations: Bool = true,
        includesLenses: Bool = true
    ) -> NSBitmapImageRep? {
        precondition(Thread.isMainThread, "Screenshot export rendering must run on the main thread.")

        guard let original = originalImage, imagePixelSize.width > 0,
              !annotations.contains(where: { $0.tool == .image && $0.imagePixels == nil }) else { return nil }

        // A pending crop selection never changes the output; only an applied crop does.
        guard let cropPixelRect = explicitCropPixelRect ?? visiblePixelRect else {
            return nil
        }
        // Annotations past the image edges are drawn over the whole canvas, which grows to fit them.
        let drawsAnnotationsOverCanvas = includesExportDecorations && explicitCropPixelRect == nil
            && effectiveExpandsCanvasForAnnotations
        let layout = includesExportDecorations
            ? exportLayout(for: cropPixelRect.size,
                           overflow: drawsAnnotationsOverCanvas ? liveAnnotationOverflow : .zero)
            : ExportFrameLayout(
                frameSize: cropPixelRect.size,
                imageRect: CGRect(origin: .zero, size: cropPixelRect.size)
            )
        let outputW = Int(layout.frameSize.width)
        let outputH = Int(layout.frameSize.height)
        guard outputW > 0 && outputH > 0 else { return nil }

        guard let result = NSBitmapImageRep(
            bitmapDataPlanes: nil,
            pixelsWide: outputW,
            pixelsHigh: outputH,
            bitsPerSample: 8,
            samplesPerPixel: 4,
            hasAlpha: true,
            isPlanar: false,
            colorSpaceName: .deviceRGB,
            bytesPerRow: 0,
            bitsPerPixel: 0
        ),
        let nsContext = NSGraphicsContext(bitmapImageRep: result) else {
            return nil
        }
        result.size = NSSize(width: outputW, height: outputH)
        let context = nsContext.cgContext
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = nsContext
        defer { NSGraphicsContext.restoreGraphicsState() }

        if includesExportDecorations, backgroundStyle != .transparent {
            let fullRect = CGRect(x: 0, y: 0, width: outputW, height: outputH)
            if backgroundStyle == .solid {
                context.setFillColor(NSColor(backgroundColor).cgColor)
                context.fill(fullRect)
            } else if backgroundStyle == .gradient {
                let colors = [NSColor(backgroundColor).cgColor, NSColor(backgroundSecondaryColor).cgColor] as CFArray
                let colorSpace = CGColorSpaceCreateDeviceRGB()
                if let gradient = CGGradient(colorsSpace: colorSpace, colors: colors, locations: [0, 1]) {
                    let endpoints = ScreenshotGradientMath.endpoints(
                        degrees: gradientDirectionDegrees,
                        width: Double(outputW),
                        height: Double(outputH)
                    )
                    let start = CGPoint(
                        x: endpoints.start.x * CGFloat(outputW),
                        y: (1 - endpoints.start.y) * CGFloat(outputH)
                    )
                    let end = CGPoint(
                        x: endpoints.end.x * CGFloat(outputW),
                        y: (1 - endpoints.end.y) * CGFloat(outputH)
                    )
                    context.drawLinearGradient(
                        gradient,
                        start: start,
                        end: end,
                        options: [.drawsBeforeStartLocation, .drawsAfterEndLocation]
                    )
                }
            } else if backgroundStyle == .wallpaper,
                      let wallpaperImage,
                      let wallpaperCGImage = wallpaperImage.cgImage(forProposedRect: nil, context: nil, hints: nil) {
                drawWallpaper(wallpaperCGImage, in: fullRect, context: context)
            }
        }

        let imageRect = CGRect(
            x: layout.imageRect.minX,
            y: CGFloat(outputH) - layout.imageRect.maxY,
            width: layout.imageRect.width,
            height: layout.imageRect.height
        )
        let imageCornerRadius = includesExportDecorations
            ? max(0, min(canvasCornerRadius, min(imageRect.width, imageRect.height) / 2))
            : 0
        let imageClipPath = CGPath(
            roundedRect: imageRect,
            cornerWidth: imageCornerRadius,
            cornerHeight: imageCornerRadius,
            transform: nil
        )
        let sourceCGImage = original.cgImage(forProposedRect: nil, context: nil, hints: nil)
        // `CGImage` crop coordinates and the editor selection are both top-left based.
        let croppedSourceCGImage = sourceCGImage?.cropping(to: cropPixelRect)

        // The spotlight tints everything outside its opening: the whole canvas, or only the card.
        let spotlight = annotations.first { $0.tool == .spotlight && !isAnnotation($0, outside: cropPixelRect) }
        let spotlightDimsCanvas = spotlight?.spotlight.includesBackground == true
        func drawSpotlight(over area: CGPath) {
            guard let spotlight, spotlight.spotlight.opacity > 0 else { return }
            let opening = CGRect(
                x: spotlight.rect.minX * imagePixelSize.width - cropPixelRect.minX + imageRect.minX,
                y: imageRect.height - (spotlight.rect.minY * imagePixelSize.height - cropPixelRect.minY
                                       + spotlight.rect.height * imagePixelSize.height) + imageRect.minY,
                width: spotlight.rect.width * imagePixelSize.width,
                height: spotlight.rect.height * imagePixelSize.height
            )
            context.saveGState()
            context.addPath(area)
            context.clip()
            // Without the background, only the screenshot's own pixels are tinted, so transparent
            // window corners or PNG areas keep showing the backdrop untouched.
            let masksByImageAlpha = !spotlightDimsCanvas
            if masksByImageAlpha { context.beginTransparencyLayer(auxiliaryInfo: nil) }
            context.addPath(SpotlightGeometry.dimmedPath(area: area, opening: opening, shape: spotlight.spotlight.shape))
            context.setFillColor(spotlight.spotlight.tintColor.cgColor)
            context.fillPath(using: .evenOdd)
            if masksByImageAlpha {
                context.setBlendMode(.destinationIn)
                if let croppedSourceCGImage {
                    context.draw(croppedSourceCGImage, in: imageRect)
                } else {
                    context.clear(imageRect)
                }
                context.endTransparencyLayer()
            }
            context.restoreGState()
        }

        // Draw the rounded screenshot card (image + annotations) inside a transparency
        // layer so the drop shadow is cast from the card's real alpha. This keeps a
        // window capture's transparent rounded corners transparent instead of filling
        // them with a solid shadow color, matching the live preview.
        context.saveGState()
        if includesExportDecorations, canvasShadowRadius > 0 {
            context.setShadow(
                offset: .zero,
                blur: canvasShadowRadius,
                color: NSColor.black.withAlphaComponent(0.25).cgColor
            )
        }
        context.beginTransparencyLayer(auxiliaryInfo: nil)

        context.saveGState()
        context.addPath(imageClipPath)
        context.clip()

        // Draw the original image (cropped)
        if let croppedCG = croppedSourceCGImage {
            context.draw(croppedCG, in: imageRect)
        }
        if spotlight != nil, !spotlightDimsCanvas { drawSpotlight(over: imageClipPath) }

        // Draw annotations
        func drawAnnotations() -> Bool {
            for annotation in annotations.drawOrderIndices.map({ annotations[$0] })
            where (includesLenses || annotation.tool != .magnify) && !isAnnotation(annotation, outside: cropPixelRect) {
                let clipsToImage = drawsAnnotationsOverCanvas && !annotation.tool.canOverflowImage
                if clipsToImage {
                    context.saveGState()
                    context.addPath(imageClipPath)
                    context.clip()
                }
                let drawn = drawAnnotationCG(
                    annotation,
                    in: context,
                    cropOrigin: cropPixelRect.origin,
                    outputSize: CGSize(width: outputW, height: outputH),
                    fullSize: imagePixelSize,
                    contentOffset: imageRect.origin,
                    imageHeight: imageRect.height,
                    sourceCGImage: sourceCGImage
                )
                if clipsToImage { context.restoreGState() }
                if !drawn { return false }
            }
            return true
        }
        var drawn = true
        if !drawsAnnotationsOverCanvas && !spotlightDimsCanvas { drawn = drawAnnotations() }

        // Remove the card clip before ending the layer so the shadow (applied on
        // composite) is not clipped to the image bounds.
        context.restoreGState()
        context.endTransparencyLayer()
        context.restoreGState()

        if spotlightDimsCanvas {
            drawSpotlight(over: CGPath(rect: CGRect(x: 0, y: 0, width: outputW, height: outputH), transform: nil))
        }
        // Over the canvas, annotations sit above the card and do not cast its shadow.
        if drawsAnnotationsOverCanvas {
            drawn = drawAnnotations()
        } else if spotlightDimsCanvas {
            // Card annotations stay bright above a canvas-wide spotlight, still clipped to the card.
            context.saveGState()
            context.addPath(imageClipPath)
            context.clip()
            drawn = drawAnnotations()
            context.restoreGState()
        }

        return drawn ? result : nil
    }

    private func drawAnnotationCG(_ annotation: ScreenshotAnnotation, in ctx: CGContext, cropOrigin: CGPoint, outputSize: CGSize, fullSize: CGSize, contentOffset: CGPoint, imageHeight: CGFloat, sourceCGImage: CGImage?) -> Bool {
        let imageOutputHeight = imageHeight
        // Convert normalized rect to pixel coords relative to crop
        let pixelRect = CGRect(
            x: (annotation.rect.origin.x * fullSize.width) - cropOrigin.x + contentOffset.x,
            y: imageOutputHeight - ((annotation.rect.origin.y * fullSize.height) - cropOrigin.y + annotation.rect.height * fullSize.height) + contentOffset.y, // flip Y
            width: annotation.rect.width * fullSize.width,
            height: annotation.rect.height * fullSize.height
        )

        let nsColor = NSColor(annotation.color)
        let cgColor = nsColor.cgColor
        ctx.setStrokeColor(cgColor)
        // The export draws at source-image pixel scale, the unit stroke widths are stored in.
        let strokeWidth = annotation.lineWidth
        ctx.setLineWidth(strokeWidth)

        switch annotation.tool {
        case .text where annotation.wrapsText, .callout:
            let style = annotation.textBoxStyle
            let scale = fullSize.width / 800
            let body = CalloutTextLayout.bodyRect(for: annotation,
                rect: RotatableAnnotationGeometry.scaledRect(annotation.rect, in: fullSize), scale: scale)
            let tip = annotation.points.first.map { CGPoint(x: $0.x * fullSize.width, y: $0.y * fullSize.height) }
                ?? CGPoint(x: body.midX, y: body.midY)
            let path = CalloutGeometry.orientedPath(
                body: body, tip: tip,
                cornerRadius: style.cornerRadius * scale,
                pointerWidth: annotation.calloutPointerWidth * scale,
                rotation: annotation.rotation, shape: annotation.calloutShape
            )
            ctx.saveGState()
            ctx.translateBy(x: contentOffset.x - cropOrigin.x,
                            y: imageOutputHeight + cropOrigin.y + contentOffset.y)
            ctx.scaleBy(x: 1, y: -1)
            ctx.addPath(path)
            ctx.setFillColor(NSColor(style.backgroundColor).cgColor)
            ctx.fillPath()
            if style.borderWidth > 0 {
                ctx.addPath(path)
                ctx.setStrokeColor(NSColor(style.borderColor).cgColor)
                ctx.setLineWidth(style.borderWidth * scale)
                ctx.setLineJoin(.round)
                ctx.strokePath()
            }
            ctx.translateBy(x: body.midX, y: body.midY)
            ctx.rotate(by: annotation.rotation)
            ctx.translateBy(x: -body.midX, y: -body.midY)
            if let raster = CalloutTextLayout.raster(annotation, imageSize: fullSize, cache: calloutRasters) {
                ctx.saveGState()
                ctx.translateBy(x: raster.rect.minX, y: raster.rect.maxY)
                ctx.scaleBy(x: 1, y: -1)
                ctx.draw(raster.image, in: CGRect(origin: .zero, size: raster.rect.size))
                ctx.restoreGState()
            } else {
                let content = CalloutTextLayout.contentRect(for: annotation, body: body, scale: scale)
                let attributes = CalloutTextLayout.attributes(for: annotation, imageWidth: fullSize.width)
                NSGraphicsContext.saveGraphicsState()
                NSGraphicsContext.current = NSGraphicsContext(cgContext: ctx, flipped: true)
                (annotation.text as NSString).draw(with: content, options: [.usesLineFragmentOrigin, .usesFontLeading], attributes: attributes)
                NSGraphicsContext.restoreGraphicsState()
            }
            ctx.restoreGState()

        case .rectangle where annotation.shapeParameters.cornerRadius > 0:
            withRotation(annotation, around: pixelRect, in: ctx) { rect in
                ctx.saveGState()
                defer { ctx.restoreGState() }
                let path = ShapeGeometry.path(for: .rectangle, in: rect, parameters: annotation.shapeParameters, flipped: true)
                fillShapeCG(path, annotation: annotation, rect: rect, in: ctx)
                ctx.setLineJoin(annotation.lineJoin.cgLineJoin)
                strokeAlignedCG(path, alignment: annotation.strokeAlignment, width: strokeWidth, gradient: annotation.gradientPaint(in: rect), in: ctx)
            }

        case .rectangle:
            withRotation(annotation, around: pixelRect, in: ctx) { rect in
                fillShapeCG(CGPath(rect: rect, transform: nil), annotation: annotation, rect: rect, in: ctx)

                let ring = RectStrokeRing(bounds: rect.standardized, width: strokeWidth, alignment: annotation.strokeAlignment, join: annotation.lineJoin)
                ctx.setFillColor(cgColor)
                ctx.addPath(ring.path)
                fillInkCG(annotation.gradientPaint(in: rect), rule: .evenOdd, in: ctx)
            }

        case .circle:
            withRotation(annotation, around: pixelRect, in: ctx) { rect in
                fillShapeCG(CGPath(ellipseIn: rect, transform: nil), annotation: annotation, rect: rect, in: ctx)
                strokeAlignedCG(CGPath(ellipseIn: rect, transform: nil), alignment: annotation.strokeAlignment, width: strokeWidth, gradient: annotation.gradientPaint(in: rect), in: ctx)
            }

        case .shape:
            withRotation(annotation, around: pixelRect, in: ctx) { rect in
                ctx.saveGState()
                defer { ctx.restoreGState() }
                let kind = annotation.shapeKind
                let path = ShapeGeometry.path(for: kind, in: rect.standardized, parameters: annotation.shapeParameters, flipped: true)
                ctx.setLineJoin(annotation.lineJoin.cgLineJoin)
                if kind.isClosed {
                    fillShapeCG(path, annotation: annotation, rect: rect, in: ctx)
                    strokeAlignedCG(path, alignment: annotation.strokeAlignment, width: strokeWidth, gradient: annotation.gradientPaint(in: rect), in: ctx)
                } else {
                    ctx.setLineCap(annotation.startCap.cgLineCap)
                    strokeAlignedCG(path, alignment: .center, width: strokeWidth, gradient: annotation.gradientPaint(in: rect), in: ctx)
                }
            }

        case .arrow:
            let line = linePoints(for: annotation)
            let startTopLeft = CGPoint(
                x: (line.start.x * fullSize.width) - cropOrigin.x + contentOffset.x,
                y: (line.start.y * fullSize.height) - cropOrigin.y
            )
            let endTopLeft = CGPoint(
                x: (line.end.x * fullSize.width) - cropOrigin.x + contentOffset.x,
                y: (line.end.y * fullSize.height) - cropOrigin.y
            )
            // Build in the y-down space the geometry is defined in, then flip into the context.
            // `contentOffset.y` is the bottom inset, so flip around the image's top edge, which
            // stays correct when the top and bottom insets differ.
            let outline = annotation.arrowOutline(start: startTopLeft, end: endTopLeft)
            var flip = CGAffineTransform(a: 1, b: 0, c: 0, d: -1, tx: 0, ty: imageOutputHeight + contentOffset.y)
            if let flipped = outline.path.copy(using: &flip) {
                drawBodyCG(flipped, annotation: annotation, start: startTopLeft.applying(flip), end: endTopLeft.applying(flip), in: ctx)
            }

        case .line:
            // Built y-down, where the geometry is defined, then flipped.
            let line = linePoints(for: annotation)
            let start = CGPoint(
                x: (line.start.x * fullSize.width) - cropOrigin.x + contentOffset.x,
                y: (line.start.y * fullSize.height) - cropOrigin.y
            )
            let end = CGPoint(
                x: (line.end.x * fullSize.width) - cropOrigin.x + contentOffset.x,
                y: (line.end.y * fullSize.height) - cropOrigin.y
            )
            let outline = LineGeometry.outline(
                start: start,
                end: end,
                width: strokeWidth,
                startCap: annotation.startCap,
                endCap: annotation.endCap
            )
            var flip = CGAffineTransform(a: 1, b: 0, c: 0, d: -1, tx: 0, ty: imageOutputHeight + contentOffset.y)
            if let flipped = LineGeometry.path(outline).copy(using: &flip) {
                drawBodyCG(flipped, annotation: annotation, start: start.applying(flip), end: end.applying(flip), in: ctx)
            }

        case .pencil:
            if annotation.points.count > 1 {
                // Built in image pixels (y-down, where the geometry is defined), then flipped and
                // moved into the context.
                let pixelPoints = annotation.points.map { CGPoint(x: $0.x * fullSize.width, y: $0.y * fullSize.height) }
                let outline = PenGeometry.outline(pixelPoints, width: strokeWidth)
                var place = CGAffineTransform(
                    a: 1, b: 0, c: 0, d: -1,
                    tx: contentOffset.x - cropOrigin.x,
                    ty: imageOutputHeight + cropOrigin.y + contentOffset.y
                )
                if let placed = PenGeometry.smoothPath(outline).copy(using: &place) {
                    ctx.setFillColor(cgColor)
                    ctx.addPath(placed)
                    ctx.fillPath()
                }
            }

        case .magnify:
            guard let sourceCGImage, let image = exportedLens(for: annotation, source: sourceCGImage) else {
                NSLog("Could not render screenshot lens for export")
                return false
            }
            ctx.draw(image, in: MagnifyLens.visualBounds(pixelRect))

        case .blur:
            if !annotation.isOpaqueRedaction, let patch = redactionPatch(for: annotation) {
                let covered = patch.normalizedRect
                let patchRect = CGRect(
                    x: (covered.minX * fullSize.width) - cropOrigin.x + contentOffset.x,
                    y: imageOutputHeight - ((covered.minY * fullSize.height) - cropOrigin.y + covered.height * fullSize.height) + contentOffset.y,
                    width: covered.width * fullSize.width,
                    height: covered.height * fullSize.height
                )
                ctx.draw(patch.image, in: patchRect.integral)
            } else {
                ctx.setFillColor(NSColor.black.cgColor)
                ctx.fill(pixelRect.integral)
            }

        case .number:
            // Draw filled circle
            ctx.setFillColor(cgColor)
            ctx.fillEllipse(in: pixelRect)

            // Draw number centered in circle
            let numberStr = annotation.text as NSString
            let numFontSize = pixelRect.width * numberCircleFontRatio
            let baseFont = NSFont.systemFont(ofSize: numFontSize, weight: .bold)
            let numFont: NSFont
            if let roundedDesc = baseFont.fontDescriptor.withDesign(.rounded) {
                numFont = NSFont(descriptor: roundedDesc, size: numFontSize) ?? baseFont
            } else {
                numFont = baseFont
            }
            let numAttrs: [NSAttributedString.Key: Any] = [
                .font: numFont,
                .foregroundColor: NSColor(annotation.textColor),
            ]
            let numTextSize = numberStr.size(withAttributes: numAttrs)
            let numTextRect = CGRect(
                x: pixelRect.midX - numTextSize.width / 2,
                y: pixelRect.midY - numTextSize.height / 2,
                width: numTextSize.width,
                height: numTextSize.height
            )
            numberStr.draw(in: numTextRect, withAttributes: numAttrs)

        case .text:
            let str = annotation.text as NSString
            let fontSize = textFontSize(annotation.fontSize, forRenderedImageWidth: fullSize.width)
            let styleScale = fullSize.width / 800
            let boxStyle = annotation.textBoxStyle
            let font = exportTextFont(
                family: annotation.fontFamily,
                size: fontSize,
                isBold: annotation.isBold,
                isItalic: annotation.isItalic
            )
            let attrs: [NSAttributedString.Key: Any] = [
                .font: font,
                .foregroundColor: nsColor,
                .underlineStyle: annotation.isUnderlined ? NSUnderlineStyle.single.rawValue : 0,
            ]
            // NSGraphicsContext.current is set to the unflipped bitmap context,
            // so NSString.draw uses CG (bottom-left) coordinates directly.
            // pixelRect is already in CG space, so no manual flip is needed.
            let textSize = str.size(withAttributes: attrs)
            let decoratedRect = TextBoxStyle.decoratedRect(for: pixelRect, scale: styleScale, style: boxStyle)
            withRotation(annotation, around: decoratedRect, in: ctx) { boxRect in
                let contentRect = annotation.isRotated
                    ? CGRect(
                        x: boxRect.midX - pixelRect.width / 2,
                        y: boxRect.midY - pixelRect.height / 2,
                        width: pixelRect.width,
                        height: pixelRect.height
                    )
                    : pixelRect
                let cornerRadius = min(
                    boxStyle.cornerRadius * styleScale,
                    min(boxRect.width, boxRect.height) / 2
                )
                let boxPath = CGPath(
                    roundedRect: boxRect,
                    cornerWidth: cornerRadius,
                    cornerHeight: cornerRadius,
                    transform: nil
                )
                if NSColor(boxStyle.backgroundColor).alphaComponent > 0 {
                    ctx.setFillColor(NSColor(boxStyle.backgroundColor).cgColor)
                    ctx.addPath(boxPath)
                    ctx.fillPath()
                }
                let borderWidth = boxStyle.borderWidth * styleScale
                if borderWidth > 0, NSColor(boxStyle.borderColor).alphaComponent > 0 {
                    let strokeRect = boxRect.insetBy(dx: borderWidth / 2, dy: borderWidth / 2)
                    let strokeRadius = max(0, cornerRadius - borderWidth / 2)
                    let strokePath = CGPath(
                        roundedRect: strokeRect,
                        cornerWidth: strokeRadius,
                        cornerHeight: strokeRadius,
                        transform: nil
                    )
                    ctx.setStrokeColor(NSColor(boxStyle.borderColor).cgColor)
                    ctx.setLineWidth(borderWidth)
                    ctx.addPath(strokePath)
                    ctx.strokePath()
                }
                let drawPoint = CGPoint(
                    x: contentRect.midX - textSize.width / 2,
                    y: contentRect.midY - textSize.height / 2
                )
                str.draw(at: drawPoint, withAttributes: attrs)
            }

        case .image:
            guard let pixels = annotation.imagePixels else { return false }
            let style = annotation.imageAppearance
            let shadow = style.dropShadow
            ctx.saveGState()
            if style.opacity < 1 {
                ctx.setAlpha(style.opacity)
                ctx.beginTransparencyLayer(auxiliaryInfo: nil)
            }
            // Composite the rotated, clipped alpha as a unit. Offsets stay in canvas axes.
            if shadow.isVisible {
                ctx.setShadow(offset: CGSize(width: shadow.offsetX, height: -shadow.offsetY),
                              blur: shadow.blur, color: NSColor.black.withAlphaComponent(shadow.opacity).cgColor)
                ctx.beginTransparencyLayer(auxiliaryInfo: nil)
            }
            ctx.saveGState()
            withRotation(annotation, around: pixelRect, in: ctx) { rect in
                let radius = style.radius(in: rect)
                if radius > 0 {
                    ctx.addPath(CGPath(roundedRect: rect, cornerWidth: radius, cornerHeight: radius, transform: nil))
                    ctx.clip()
                }
                ctx.interpolationQuality = .high
                ctx.draw(pixels, in: rect)
            }
            ctx.restoreGState()
            if shadow.isVisible { ctx.endTransparencyLayer() }
            if style.opacity < 1 { ctx.endTransparencyLayer() }
            ctx.restoreGState()

        case .emoji:
            let str = annotation.text as NSString
            let font = NSFont.systemFont(ofSize: EmojiAnnotationMath.glyphFontSize(forSide: pixelRect.height))
            let attrs: [NSAttributedString.Key: Any] = [.font: font]
            let glyphSize = str.size(withAttributes: attrs)
            ctx.saveGState()
            ctx.translateBy(x: pixelRect.midX, y: pixelRect.midY)
            // The bitmap context is y-up, so a clockwise on-screen rotation is negative here.
            ctx.rotate(by: -annotation.rotation)
            str.draw(
                at: CGPoint(x: -glyphSize.width / 2, y: -glyphSize.height / 2),
                withAttributes: attrs
            )
            ctx.restoreGState()

        case .pointer:
            let pointer = annotation.pointer
            withRotation(annotation, around: pixelRect, in: ctx) { rect in
                let path = PointerGeometry.path(for: pointer.style, in: rect, flipped: true)
                ctx.saveGState()
                ctx.setAlpha(pointer.opacity)
                ctx.beginTransparencyLayer(auxiliaryInfo: nil)
                if pointer.shadow.enabled {
                    ctx.setShadow(
                        offset: CGSize(width: pointer.shadow.offsetX, height: -pointer.shadow.offsetY),
                        blur: pointer.shadow.blur,
                        color: NSColor.black.withAlphaComponent(pointer.shadow.opacity).cgColor
                    )
                }
                ctx.beginTransparencyLayer(auxiliaryInfo: nil)
                ctx.addPath(path)
                ctx.setFillColor(NSColor(pointer.fill).cgColor)
                ctx.fillPath()
                if pointer.strokeWidth > 0 {
                    ctx.addPath(path)
                    ctx.setStrokeColor(NSColor(pointer.stroke).cgColor)
                    ctx.setLineWidth(pointer.strokeWidth)
                    ctx.strokePath()
                }
                ctx.endTransparencyLayer()
                ctx.endTransparencyLayer()
                ctx.restoreGState()
            }

        case .crop, .move, .background, .spotlight:
            break
        }
        return true
    }

    private var fullImagePixelRect: CGRect? {
        guard imagePixelSize.width > 0, imagePixelSize.height > 0 else { return nil }
        return CGRect(origin: .zero, size: imagePixelSize)
    }

    private func exportLayout(for imageSize: CGSize, overflow: AnnotationOverflowInsets = .zero) -> ExportFrameLayout {
        ExportFrameLayout.make(
            imageSize: imageSize,
            padding: canvasPadding,
            overflow: overflow,
            preset: exportFramePreset,
            horizontalAlignment: horizontalExportAlignment,
            verticalAlignment: verticalExportAlignment,
            snapsToPixels: true
        )
    }

    /// Strokes a closed `shape` at its alignment with the context's stroke color and join. Inside
    /// and outside strokes are drawn at double width clipped to the shape (or to everything outside
    /// it), since an offset curve is generally not the same shape.
    private func strokeAlignedCG(_ shape: CGPath, alignment: StrokeAlignment, width: CGFloat, gradient: ScreenshotGradientPaint? = nil, in ctx: CGContext) {
        ctx.saveGState()
        defer { ctx.restoreGState() }
        ctx.setLineWidth(width)
        ctx.setMiterLimit(ShapeGeometry.miterLimit)
        if alignment == .outside {
            // Cover everything the doubled stroke can reach, mitered points included.
            let reach = shape.copy(
                strokingWithWidth: width * 2, lineCap: .butt, lineJoin: .miter, miterLimit: 10
            ).boundingBoxOfPath
            ctx.addRect(reach.insetBy(dx: -1, dy: -1))
        }
        if alignment != .center {
            ctx.addPath(shape)
            ctx.clip(using: .evenOdd)
            ctx.setLineWidth(width * 2)
        }
        ctx.addPath(shape)
        if let gradient {
            ctx.replacePathWithStrokedPath()
            fillInkCG(gradient, in: ctx)
        } else {
            ctx.strokePath()
        }
    }

    private func fillShapeCG(_ path: CGPath, annotation: ScreenshotAnnotation, rect: CGRect, in ctx: CGContext) {
        guard annotation.fillColor != .clear else { return }
        ctx.setFillColor(NSColor(annotation.fillColor).cgColor)
        ctx.addPath(path)
        fillInkCG(annotation.gradientPaint(in: rect, inside: true), in: ctx)
    }

    private func fillInkCG(_ paint: ScreenshotGradientPaint?, rule: CGPathFillRule = .winding, in ctx: CGContext) {
        guard let paint else { ctx.fillPath(using: rule); return }
        ctx.saveGState()
        defer { ctx.restoreGState() }
        ctx.clip(using: rule)
        ctx.drawLinearGradient(paint.colors, start: paint.start, end: paint.end,
                               options: [.drawsBeforeStartLocation, .drawsAfterEndLocation])
    }

    /// Fills an arrow's or line's body and draws its outline, if it has one.
    private func drawBodyCG(_ body: CGPath, annotation: ScreenshotAnnotation, start: CGPoint, end: CGPoint, in ctx: CGContext) {
        ctx.saveGState()
        defer { ctx.restoreGState() }
        ctx.setFillColor(NSColor(annotation.color).cgColor)
        ctx.addPath(body)
        fillInkCG(annotation.gradientPaint(start: start, end: end), in: ctx)
        guard annotation.outlineWidth > 0 else { return }
        ctx.setStrokeColor(NSColor(annotation.outlineColor).cgColor)
        ctx.setLineJoin(annotation.lineJoin.cgLineJoin)
        strokeAlignedCG(body, alignment: annotation.strokeAlignment, width: annotation.outlineWidth, in: ctx)
    }

    /// Runs `draw` with the context rotated about `rect`'s center when the annotation is rotated.
    /// The closure receives the rect to draw into — re-centered on the origin while rotated, or the
    /// original rect when no rotation applies.
    private func withRotation(_ annotation: ScreenshotAnnotation, around rect: CGRect, in ctx: CGContext, _ draw: (CGRect) -> Void) {
        guard annotation.isRotated else {
            draw(rect)
            return
        }
        ctx.saveGState()
        ctx.translateBy(x: rect.midX, y: rect.midY)
        // The bitmap context is y-up, so a clockwise on-screen rotation is negative here.
        ctx.rotate(by: -annotation.rotation)
        draw(CGRect(x: -rect.width / 2, y: -rect.height / 2, width: rect.width, height: rect.height))
        ctx.restoreGState()
    }

    private func exportTextFont(family: String, size: CGFloat, isBold: Bool, isItalic: Bool) -> NSFont {
        if family == textSystemFontFamily {
            let weight: NSFont.Weight = isBold ? .bold : .regular
            let baseFont = NSFont.systemFont(ofSize: size, weight: weight)
            guard isItalic else { return baseFont }
            return NSFontManager.shared.convert(baseFont, toHaveTrait: .italicFontMask)
        }

        let traits: NSFontTraitMask = isItalic ? .italicFontMask : []
        let weight = isBold ? 9 : 5
        return NSFontManager.shared.font(withFamily: family, traits: traits, weight: weight, size: size)
            ?? NSFont(name: family, size: size)
            ?? NSFont.systemFont(ofSize: size, weight: isBold ? .bold : .regular)
    }

    private func drawWallpaper(_ image: CGImage, in rect: CGRect, context: CGContext) {
        let imageSize = CGSize(width: image.width, height: image.height)
        guard imageSize.width > 0, imageSize.height > 0, rect.width > 0, rect.height > 0 else { return }

        let scale = max(rect.width / imageSize.width, rect.height / imageSize.height)
        let drawSize = CGSize(width: imageSize.width * scale, height: imageSize.height * scale)
        let drawRect = CGRect(
            x: rect.midX - drawSize.width / 2,
            y: rect.midY - drawSize.height / 2,
            width: drawSize.width,
            height: drawSize.height
        )

        context.saveGState()
        context.clip(to: rect)
        context.draw(image, in: drawRect)
        context.restoreGState()
    }

    private var selectedAnnotationIsText: Bool {
        selectedIndex(using: { $0 == .text || $0 == .callout }) != nil
    }

    private var selectedAnnotationIsNumber: Bool {
        selectedIndex(using: { $0 == .number }) != nil
    }

    private var selectedAnnotationIsBlur: Bool {
        selectedIndex(using: { $0 == .blur }) != nil
    }

    private var selectedShapeIndex: Int? {
        selectedIndex(using: { [.rectangle, .circle, .shape, .arrow, .line, .pencil].contains($0) })
    }

    private var selectedFillableShapeIndex: Int? {
        guard let index = selectedShapeIndex, annotations[index].isFillableShape else {
            return nil
        }
        return index
    }

    private func baseNumberSidePixels() -> CGFloat {
        max(numberCircleMinPixels, min(numberCircleMaxPixels, imagePixelSize.width * numberCircleSizeRatio))
    }

    private func currentNumberSidePixels() -> CGFloat {
        max(numberCircleMinimumDisplayPixels, baseNumberSidePixels() * numberSizeMultiplier)
    }

    private func colorsEqual(_ lhs: Color, _ rhs: Color) -> Bool {
        guard let left = NSColor(lhs).usingColorSpace(.deviceRGB),
              let right = NSColor(rhs).usingColorSpace(.deviceRGB) else {
            return false
        }

        var lr: CGFloat = 0
        var lg: CGFloat = 0
        var lb: CGFloat = 0
        var la: CGFloat = 0
        var rr: CGFloat = 0
        var rg: CGFloat = 0
        var rb: CGFloat = 0
        var ra: CGFloat = 0
        left.getRed(&lr, green: &lg, blue: &lb, alpha: &la)
        right.getRed(&rr, green: &rg, blue: &rb, alpha: &ra)

        return abs(lr - rr) < 0.0001 &&
            abs(lg - rg) < 0.0001 &&
            abs(lb - rb) < 0.0001 &&
            abs(la - ra) < 0.0001
    }
}
