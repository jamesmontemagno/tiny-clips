import AppKit
import SwiftUI

// MARK: - Crop keyboard and VoiceOver target

/// The crop handles are only drawn into a canvas, so this invisible element over the selection is
/// what takes keyboard focus, arrow keys, and accessibility actions.
private struct CropSelectionKeyboardTarget: View {
    @ObservedObject var viewModel: ScreenshotEditorViewModel
    @FocusState private var isFocused: Bool

    var body: some View {
        Rectangle()
            .fill(Color.clear)
            .overlay {
                if isFocused {
                    Rectangle()
                        .stroke(Color.accentColor, lineWidth: 2)
                        .padding(-4)
                }
            }
            .accessibilityElement()
            .accessibilityLabel(L10n.text("EditorCropSelection"))
            .accessibilityValue(selectionDescription)
            .accessibilityHint(viewModel.hasCropSelection
                ? L10n.text("EditorCropAdjustHint")
                : L10n.text("EditorCropStartHint"))
            .focusable()
            .focused($isFocused)
            .focusEffectDisabled()
            .onKeyPress(keys: [.leftArrow, .rightArrow, .upArrow, .downArrow], phases: [.down, .repeat]) { press in
                handleKeyPress(press)
            }
            .accessibilityAdjustableAction { direction in
                let step = viewModel.cropCoarseStepPixels
                switch direction {
                case .increment:
                    viewModel.adjustCropSelection(growingBy: CGSize(width: step, height: step))
                case .decrement:
                    viewModel.adjustCropSelection(growingBy: CGSize(width: -step, height: -step))
                @unknown default:
                    break
                }
            }
            .accessibilityActions {
                if viewModel.hasCropSelection {
                    Button(L10n.text("EditorMoveLeft")) { move(x: -1, y: 0) }
                    Button(L10n.text("EditorMoveRight")) { move(x: 1, y: 0) }
                    Button(L10n.text("EditorMoveUp")) { move(x: 0, y: -1) }
                    Button(L10n.text("EditorMoveDown")) { move(x: 0, y: 1) }
                    Button(L10n.text("EditorWider")) { grow(width: 1, height: 0) }
                    Button(L10n.text("EditorTaller")) { grow(width: 0, height: 1) }
                } else {
                    Button(L10n.text("EditorSelectImage")) { viewModel.selectEntireImageForCrop() }
                }
                Button(L10n.text("EditorNarrower")) { grow(width: -1, height: 0) }
                Button(L10n.text("EditorShorter")) { grow(width: 0, height: -1) }
            }
            // Take focus once a selection settles so the arrow keys act on it straight away.
            .onChange(of: viewModel.hasCropSelection) { _, hasSelection in
                if hasSelection && !viewModel.isAdjustingCropSelection {
                    isFocused = true
                }
            }
            .onChange(of: viewModel.isAdjustingCropSelection) { _, isAdjusting in
                if !isAdjusting && viewModel.hasCropSelection {
                    isFocused = true
                }
            }
    }

    private var selectionDescription: String {
        guard let rect = viewModel.cropSelectionPixelRect else { return L10n.text("EditorNoSelection") }
        return L10n.format("EditorCropDescription", Int(rect.width), Int(rect.height), Int(rect.minX), Int(rect.minY))
    }

    private func move(x: CGFloat, y: CGFloat) {
        let step = viewModel.cropCoarseStepPixels
        viewModel.adjustCropSelection(movingBy: CGSize(width: x * step, height: y * step))
    }

    private func grow(width: CGFloat, height: CGFloat) {
        let step = viewModel.cropCoarseStepPixels
        viewModel.adjustCropSelection(growingBy: CGSize(width: width * step, height: height * step))
    }

    private func handleKeyPress(_ press: KeyPress) -> KeyPress.Result {
        guard viewModel.hasCropSelection || press.modifiers.contains(.option),
              !viewModel.isAdjustingCropSelection,
              press.modifiers.isDisjoint(with: [.command, .control]) else {
            return .ignored
        }

        let step: CGFloat = press.modifiers.contains(.shift) ? 10 : 1
        let delta: CGSize
        switch press.key {
        case .leftArrow: delta = CGSize(width: -step, height: 0)
        case .rightArrow: delta = CGSize(width: step, height: 0)
        case .upArrow: delta = CGSize(width: 0, height: -step)
        case .downArrow: delta = CGSize(width: 0, height: step)
        default: return .ignored
        }

        if press.modifiers.contains(.option) {
            viewModel.adjustCropSelection(growingBy: delta)
        } else {
            viewModel.adjustCropSelection(movingBy: delta)
        }
        return .handled
    }
}

private struct LensKeyboardTarget: View {
    @ObservedObject var viewModel: ScreenshotEditorViewModel
    let annotation: ScreenshotAnnotation?
    @FocusState private var isFocused: Bool

    var body: some View {
        Color.clear
            .overlay {
                if annotation != nil {
                    Circle().stroke(Color.accentColor, lineWidth: isFocused ? 2 : 1)
                } else if isFocused {
                    Rectangle().strokeBorder(Color.accentColor, lineWidth: 2)
                }
            }
            .focusable()
            .focused($isFocused)
            .focusEffectDisabled()
            .onChange(of: annotation?.id, initial: true) { _, id in
                if id != nil { isFocused = true }
            }
            .onKeyPress(keys: [.return], phases: [.down]) { press in
                guard press.modifiers.isEmpty else { return .ignored }
                return viewModel.placeLensAtCenter() ? .handled : .ignored
            }
            .onKeyPress(keys: [.leftArrow, .rightArrow, .upArrow, .downArrow], phases: [.down, .repeat]) { press in
                guard press.modifiers.isDisjoint(with: [.command, .control]) else { return .ignored }
                if press.modifiers.contains(.option) {
                    guard press.key == .leftArrow || press.key == .rightArrow else { return .ignored }
                    return viewModel.cycleLensSelection(backwards: press.key == .leftArrow) ? .handled : .ignored
                }
                guard annotation != nil else { return .ignored }
                let step: CGFloat = press.modifiers.contains(.shift) ? 10 : 1
                switch press.key {
                case .leftArrow: viewModel.nudgeLens(x: -step)
                case .rightArrow: viewModel.nudgeLens(x: step)
                case .upArrow: viewModel.nudgeLens(y: -step)
                case .downArrow: viewModel.nudgeLens(y: step)
                default: return .ignored
                }
                return .handled
            }
            .accessibilityElement()
            .accessibilityLabel(annotation == nil ? L10n.text("EditorMagnifyCanvas") : L10n.text("EditorSelectedLens"))
            .accessibilityValue(annotation.map(viewModel.lensDescription) ?? "")
            .accessibilityHint(accessibilityHint)
            .accessibilityActions {
                if viewModel.selectedTool == .magnify {
                    Button(L10n.text("EditorCenterLens")) { viewModel.placeLensAtCenter() }
                }
                if viewModel.annotations.contains(where: { $0.tool == .magnify }) {
                    Button(L10n.text("EditorNextLens")) { viewModel.cycleLensSelection() }
                    Button(L10n.text("EditorPreviousLens")) { viewModel.cycleLensSelection(backwards: true) }
                }
                if annotation != nil {
                    Button(L10n.text("EditorMoveLeft")) { viewModel.nudgeLens(x: -1) }
                    Button(L10n.text("EditorMoveRight")) { viewModel.nudgeLens(x: 1) }
                    Button(L10n.text("EditorMoveUp")) { viewModel.nudgeLens(y: -1) }
                    Button(L10n.text("EditorMoveDown")) { viewModel.nudgeLens(y: 1) }
                }
            }
    }

    private var accessibilityHint: Text {
        if annotation == nil {
            return Text(L10n.text("EditorLensStartHint"))
        }
        if viewModel.selectedTool == .magnify {
            return Text(L10n.text("EditorLensAddHint"))
        }
        return Text(L10n.text("EditorLensMoveHint"))
    }
}

private struct ImageKeyboardTarget: View {
    @ObservedObject var viewModel: ScreenshotEditorViewModel
    let annotation: ScreenshotAnnotation?
    @FocusState private var isFocused: Bool

    var body: some View {
        Color.clear
            .overlay {
                if isFocused {
                    Rectangle().strokeBorder(Color.accentColor, lineWidth: 2)
                }
            }
            .focusable()
            .focused($isFocused)
            .focusEffectDisabled()
            .onChange(of: annotation?.id, initial: true) { _, id in
                if id != nil { isFocused = true }
            }
            .onKeyPress(keys: [.return], phases: [.down]) { press in
                guard press.modifiers.isDisjoint(with: [.command, .control, .option]) else { return .ignored }
                return viewModel.cycleSelection(of: .image, backwards: press.modifiers.contains(.shift)) ? .handled : .ignored
            }
            .onKeyPress(keys: [.leftArrow, .rightArrow, .upArrow, .downArrow], phases: [.down, .repeat]) { press in
                handleArrow(press)
            }
            .accessibilityElement()
            .accessibilityLabel(selectionLabel)
            .accessibilityValue(geometryDescription)
            .accessibilityHint(L10n.text("ShotImageKeyboardHint"))
            .accessibilityActions {
                Button(L10n.text("ShotImageNext")) { viewModel.cycleSelection(of: .image) }
                Button(L10n.text("ShotImagePrevious")) { viewModel.cycleSelection(of: .image, backwards: true) }
                if annotation != nil {
                    Button(L10n.text("EditorMoveLeft")) { viewModel.adjustSelectedImage(x: -1) }
                    Button(L10n.text("EditorMoveRight")) { viewModel.adjustSelectedImage(x: 1) }
                    Button(L10n.text("EditorMoveUp")) { viewModel.adjustSelectedImage(y: -1) }
                    Button(L10n.text("EditorMoveDown")) { viewModel.adjustSelectedImage(y: 1) }
                    Button(L10n.text("EditorWider")) { viewModel.adjustSelectedImage(width: 1) }
                    Button(L10n.text("EditorNarrower")) { viewModel.adjustSelectedImage(width: -1) }
                    Button(L10n.text("EditorTaller")) { viewModel.adjustSelectedImage(height: 1) }
                    Button(L10n.text("EditorShorter")) { viewModel.adjustSelectedImage(height: -1) }
                    Button(L10n.text("EditorClearSelection")) { viewModel.clearAnnotationSelection() }
                }
            }
    }

    private func handleArrow(_ press: KeyPress) -> KeyPress.Result {
        guard annotation != nil, press.modifiers.isDisjoint(with: [.command, .control]) else { return .ignored }
        let step: CGFloat = press.modifiers.contains(.shift) ? 10 : 1
        let delta: CGSize
        switch press.key {
        case .leftArrow: delta = CGSize(width: -step, height: 0)
        case .rightArrow: delta = CGSize(width: step, height: 0)
        case .upArrow: delta = CGSize(width: 0, height: -step)
        case .downArrow: delta = CGSize(width: 0, height: step)
        default: return .ignored
        }
        if press.modifiers.contains(.option) {
            viewModel.adjustSelectedImage(width: delta.width, height: delta.height)
        } else {
            viewModel.adjustSelectedImage(x: delta.width, y: delta.height)
        }
        return .handled
    }

    private var selectionLabel: String {
        let images = viewModel.visibleAnnotationIndices(for: .image)
        guard let index = viewModel.editableSelectionIndex, let position = images.firstIndex(of: index) else {
            return L10n.text("ShotImageTool")
        }
        return L10n.format("ShotImagePosition", position + 1, images.count)
    }

    private var geometryDescription: String {
        guard let annotation, let frame = viewModel.visiblePixelRect else { return L10n.text("EditorNoSelection") }
        let rect = viewModel.scaledRect(annotation.rect, imageSize: viewModel.imagePixelSize, origin: .zero)
        return L10n.format("EditorCropDescription", Int(rect.width.rounded()), Int(rect.height.rounded()),
                           Int((rect.minX - frame.minX).rounded()), Int((rect.minY - frame.minY).rounded()))
    }
}

// MARK: - Canvas View

struct ScreenshotEditorCanvasView: View {
    @ObservedObject var viewModel: ScreenshotEditorViewModel
    let containerSize: CGSize
    let zoomScale: CGFloat
    let backingScale: CGFloat
    let panOffset: CGSize

    @State private var cropHover: CropDragMode?
    @GestureState private var isPointerDown = false

    var body: some View {
        let exportLayout = viewModel.displayLayout(
            in: containerSize,
            zoomScale: zoomScale,
            backingScale: backingScale
        )
        let frameImageSize = exportLayout.imageRect.size
        let frameSize = exportLayout.frameSize
        let frameOrigin = CGPoint(
            x: (containerSize.width - frameSize.width) / 2 + panOffset.width,
            y: (containerSize.height - frameSize.height) / 2 + panOffset.height
        )
        let frameImageOrigin = CGPoint(
            x: frameOrigin.x + exportLayout.imageRect.minX,
            y: frameOrigin.y + exportLayout.imageRect.minY
        )
        // Markup and input stay in full-source coordinates: `imageSize` and `origin` describe the
        // whole source as if it were drawn, so the shown (applied crop) part lands on the frame.
        let shown = viewModel.displayedNormalizedRect
        let imageSize = CGSize(
            width: frameImageSize.width / max(shown.width, .ulpOfOne),
            height: frameImageSize.height / max(shown.height, .ulpOfOne)
        )
        let origin = CGPoint(
            x: frameImageOrigin.x - shown.minX * imageSize.width,
            y: frameImageOrigin.y - shown.minY * imageSize.height
        )
        let localOrigin = CGPoint(x: origin.x - frameImageOrigin.x, y: origin.y - frameImageOrigin.y)
        let imageCornerRadius = min(
            viewModel.canvasCornerRadius,
            min(frameImageSize.width, frameImageSize.height) / 2
        )
        let spotlight = viewModel.visibleSpotlight
        let spotlightDimsCanvas = spotlight?.spotlight.includesBackground == true

        ZStack(alignment: .topLeading) {
            // Checkered background for transparency
            Color(nsColor: .controlBackgroundColor)

            if let image = viewModel.originalImage {
                if viewModel.backgroundStyle == .solid {
                    Rectangle()
                        .fill(viewModel.backgroundColor)
                        .frame(width: frameSize.width, height: frameSize.height)
                        .position(
                            x: containerSize.width / 2 + panOffset.width,
                            y: containerSize.height / 2 + panOffset.height
                        )
                } else if viewModel.backgroundStyle == .gradient {
                    let endpoints = ScreenshotGradientMath.endpoints(
                        degrees: viewModel.gradientDirectionDegrees,
                        width: Double(frameSize.width),
                        height: Double(frameSize.height)
                    )
                    Rectangle()
                        .fill(
                            LinearGradient(
                                colors: [viewModel.backgroundColor, viewModel.backgroundSecondaryColor],
                                startPoint: endpoints.start,
                                endPoint: endpoints.end
                            )
                        )
                        .frame(width: frameSize.width, height: frameSize.height)
                        .position(
                            x: containerSize.width / 2 + panOffset.width,
                            y: containerSize.height / 2 + panOffset.height
                        )
                } else if viewModel.backgroundStyle == .wallpaper, let wallpaperImage = viewModel.wallpaperImage {
                    Image(nsImage: wallpaperImage)
                        .resizable()
                        .scaledToFill()
                        .frame(width: frameSize.width, height: frameSize.height)
                        .clipped()
                        .position(
                            x: containerSize.width / 2 + panOffset.width,
                            y: containerSize.height / 2 + panOffset.height
                        )
                }

                ZStack(alignment: .topLeading) {
                    Color.clear
                        .frame(width: frameImageSize.width, height: frameImageSize.height)
                        .overlay(alignment: .topLeading) {
                            Image(nsImage: image)
                                .resizable()
                                .frame(width: imageSize.width, height: imageSize.height)
                                .offset(x: localOrigin.x, y: localOrigin.y)
                        }

                    if let spotlight, !spotlightDimsCanvas {
                        // Like the export, only the screenshot's own (non-transparent) pixels are tinted.
                        spotlightLayer(spotlight, area: Path(CGRect(origin: .zero, size: frameImageSize)),
                                       imageSize: imageSize, origin: localOrigin)
                            .frame(width: frameImageSize.width, height: frameImageSize.height)
                            .mask(alignment: .topLeading) {
                                Image(nsImage: image)
                                    .resizable()
                                    .frame(width: imageSize.width, height: imageSize.height)
                                    .offset(x: localOrigin.x, y: localOrigin.y)
                            }
                    }

                    if !viewModel.effectiveExpandsCanvasForAnnotations && !spotlightDimsCanvas {
                        annotationLayers(imageSize: imageSize, origin: localOrigin, imageClip: nil)
                        sensitiveTextOverlays(imageSize: imageSize, origin: localOrigin)
                    }
                }
                .frame(width: frameImageSize.width, height: frameImageSize.height, alignment: .topLeading)
                .clipShape(RoundedRectangle(cornerRadius: imageCornerRadius))
                .shadow(color: .black.opacity(0.25), radius: viewModel.canvasShadowRadius)
                .position(x: frameImageOrigin.x + frameImageSize.width / 2, y: frameImageOrigin.y + frameImageSize.height / 2)

                // A spotlight over the background tints the whole canvas; the card's annotations stay above it.
                if let spotlight, spotlightDimsCanvas {
                    spotlightLayer(spotlight, area: Path(CGRect(origin: frameOrigin, size: frameSize)),
                                   imageSize: imageSize, origin: origin)
                        .frame(width: containerSize.width, height: containerSize.height)

                    if !viewModel.effectiveExpandsCanvasForAnnotations {
                        ZStack(alignment: .topLeading) {
                            annotationLayers(imageSize: imageSize, origin: origin, imageClip: nil)
                            sensitiveTextOverlays(imageSize: imageSize, origin: origin)
                        }
                        .frame(width: containerSize.width, height: containerSize.height, alignment: .topLeading)
                        .clipShape(Path(roundedRect: CGRect(origin: frameImageOrigin, size: frameImageSize), cornerRadius: imageCornerRadius))
                    }
                }

                // Annotations may reach past the image into the canvas, which grows to fit them.
                if viewModel.effectiveExpandsCanvasForAnnotations {
                    ZStack(alignment: .topLeading) {
                        annotationLayers(
                            imageSize: imageSize,
                            origin: origin,
                            imageClip: Path(roundedRect: CGRect(origin: frameImageOrigin, size: frameImageSize), cornerRadius: imageCornerRadius)
                        )
                        sensitiveTextOverlays(imageSize: imageSize, origin: origin)
                    }
                    .frame(width: containerSize.width, height: containerSize.height, alignment: .topLeading)
                }

                if viewModel.selectedTool == .crop {
                    let cropRect = viewModel.cropRect ?? viewModel.visibleNormalizedRect
                    let scaled = viewModel.scaledRect(cropRect, imageSize: imageSize, origin: origin)
                    Canvas { context, size in
                        // Dim outside crop
                        var dimPath = Path(CGRect(origin: .zero, size: size))
                        dimPath.addRect(scaled)
                        context.fill(dimPath, with: .color(.black.opacity(0.5)), style: FillStyle(eoFill: true))
                        // Crop border
                        context.stroke(Path(scaled), with: .color(.white), lineWidth: 2)
                        // Resize handles; edge handles are skipped when the side is too short to fit them.
                        let handleSize: CGFloat = 10
                        let minimumSideForEdgeHandle = handleSize * 4
                        for handle in CropHandle.allCases {
                            if !handle.isCorner {
                                let side = handle.movesLeftEdge || handle.movesRightEdge ? scaled.height : scaled.width
                                if side < minimumSideForEdgeHandle { continue }
                            }
                            let center = ScreenshotEditorCropMath.handlePoint(handle, in: scaled)
                            let handlePath = Path(CGRect(
                                x: center.x - handleSize / 2,
                                y: center.y - handleSize / 2,
                                width: handleSize,
                                height: handleSize
                            ))
                            context.fill(handlePath, with: .color(.white))
                            context.stroke(handlePath, with: .color(.accentColor), lineWidth: 1.5)
                        }
                    }
                    .allowsHitTesting(false)

                    // Sits below the interaction overlay so pointer input still reaches the drag gestures.
                    CropSelectionKeyboardTarget(viewModel: viewModel)
                        .frame(width: max(1, scaled.width), height: max(1, scaled.height))
                        .position(x: scaled.midX, y: scaled.midY)
                }

                // Inline text editing field
                if let textPos = viewModel.textEditPosition {
                    let screenPos = CGPoint(
                        x: origin.x + textPos.x * imageSize.width,
                        y: origin.y + textPos.y * imageSize.height
                    )
                    InlineTextEditor(
                        text: $viewModel.textEditValue,
                        fontSize: $viewModel.textFontSize,
                        fontFamily: viewModel.textFontFamily,
                        isBold: viewModel.textIsBold,
                        isItalic: viewModel.textIsItalic,
                        isUnderlined: viewModel.textIsUnderlined,
                        color: viewModel.defaultTextAppearance.textColor,
                        textBoxStyle: viewModel.defaultTextAppearance.style,
                        boxScale: imageSize.width / 800,
                        onCommit: {
                            viewModel.commitTextAnnotation()
                        }
                    )
                    .position(x: screenPos.x, y: screenPos.y)
                }

                let selected = viewModel.editableSelectionIndex.map { viewModel.annotations[$0] }
                let lens = selected.flatMap { $0.tool == .magnify ? $0 : nil }
                if viewModel.selectedTool == .magnify || lens != nil {
                    let rect = lens.map { viewModel.scaledRect($0.rect, imageSize: imageSize, origin: origin) }
                        ?? CGRect(origin: frameImageOrigin, size: frameImageSize)
                    LensKeyboardTarget(viewModel: viewModel, annotation: lens)
                        .frame(width: rect.width, height: rect.height)
                        .position(x: rect.midX, y: rect.midY)
                }

                let selectedImage = selected.flatMap { $0.tool == .image ? $0 : nil }
                if selectedImage != nil || viewModel.canSelectImageFromCanvas {
                    let rect = selectedImage.map { viewModel.scaledRect($0.rect, imageSize: imageSize, origin: origin) }
                        ?? CGRect(origin: frameImageOrigin, size: frameImageSize)
                    ImageKeyboardTarget(viewModel: viewModel, annotation: selectedImage)
                        .frame(width: max(1, rect.width), height: max(1, rect.height))
                        .rotationEffect(.radians(Double(selectedImage?.rotation ?? 0)))
                        .position(x: rect.midX, y: rect.midY)
                }

                if let ann = selected {
                    // Show endpoint handles for arrows and lines
                    if ann.tool == .arrow || ann.tool == .line {
                        let linePoints = viewModel.scaledLinePoints(for: ann, imageSize: imageSize, origin: origin)
                        let startPt = linePoints.start
                        let endPt = linePoints.end

                        // Tail handle (hollow circle)
                        Circle()
                            .stroke(Color.accentColor, lineWidth: 2)
                            .frame(width: 12, height: 12)
                            .position(startPt)
                            .allowsHitTesting(false)

                        // Head handle (filled circle)
                        Circle()
                            .fill(Color.accentColor)
                            .frame(width: 12, height: 12)
                            .position(endPt)
                            .allowsHitTesting(false)

                        // Bend handle (diamond) on the curve's midpoint
                        if ann.tool == .arrow {
                            Rectangle()
                                .fill(Color(nsColor: .controlBackgroundColor))
                                .stroke(Color.accentColor, lineWidth: 2)
                                .frame(width: 10, height: 10)
                                .rotationEffect(.degrees(45))
                                .position(ArrowGeometry.handle(start: startPt, end: endPt, bend: ann.arrow.bend))
                                .allowsHitTesting(false)
                        }
                    } else if ann.tool == .magnify {
                        Circle()
                            .fill(Color(nsColor: .controlBackgroundColor))
                            .stroke(Color.accentColor, lineWidth: 2)
                            .frame(width: 12, height: 12)
                            .position(viewModel.scaledPoint(viewModel.lensHandle(ann.rect), imageSize: imageSize, origin: origin))
                            .allowsHitTesting(false)
                            .accessibilityHidden(true)
                    } else if let frame = viewModel.rotationFrame(for: ann) {
                        let corners = RotatableAnnotationGeometry.corners(of: frame.rect, rotation: frame.rotation, in: imageSize)
                            .map { CGPoint(x: origin.x + $0.x, y: origin.y + $0.y) }
                        let scaledRect = viewModel.scaledRect(frame.rect, imageSize: imageSize, origin: origin)
                        let center = CGPoint(x: scaledRect.midX, y: scaledRect.midY)
                        let handleLocal = RotatableAnnotationGeometry.rotationHandle(for: frame.rect, rotation: frame.rotation, in: imageSize)
                        let handle = CGPoint(x: origin.x + handleLocal.x, y: origin.y + handleLocal.y)
                        let topCenter = RotatableAnnotationGeometry.rotate(
                            CGPoint(x: center.x, y: scaledRect.minY),
                            around: center,
                            by: frame.rotation
                        )

                        RoundedRectangle(cornerRadius: 2)
                            .stroke(Color.accentColor, style: StrokeStyle(lineWidth: 1.5, dash: [4, 3]))
                            .frame(width: scaledRect.width + 8, height: scaledRect.height + 8)
                            .rotationEffect(.radians(frame.rotation))
                            .position(center)
                            .allowsHitTesting(false)

                        Path { path in
                            path.move(to: topCenter)
                            path.addLine(to: handle)
                        }
                        .stroke(Color.accentColor, lineWidth: 1.5)
                        .allowsHitTesting(false)

                        ForEach(Array(corners.enumerated()), id: \.offset) { _, corner in
                            Rectangle()
                                .fill(Color(nsColor: .controlBackgroundColor))
                                .stroke(Color.accentColor, lineWidth: 2)
                                .frame(width: 10, height: 10)
                                .rotationEffect(.radians(frame.rotation))
                                .position(corner)
                                .allowsHitTesting(false)
                        }

                        ZStack {
                            Circle()
                                .fill(Color(nsColor: .controlBackgroundColor))
                                .stroke(Color.accentColor, lineWidth: 2)
                            Image(systemName: "arrow.clockwise")
                                .font(.system(size: 9, weight: .bold))
                                .foregroundStyle(Color.accentColor)
                        }
                        .frame(width: 16, height: 16)
                        .position(handle)
                        .allowsHitTesting(false)
                    } else if let selRect = viewModel.selectedAnnotationRect(imageSize: imageSize, origin: origin) {
                        RoundedRectangle(cornerRadius: 2)
                            .stroke(Color.accentColor, style: StrokeStyle(lineWidth: 1.5, dash: [4, 3]))
                            .frame(width: selRect.width + 8, height: selRect.height + 8)
                            .position(x: selRect.midX, y: selRect.midY)
                            .allowsHitTesting(false)

                        ForEach(Array(corners(of: selRect).enumerated()), id: \.offset) { _, corner in
                            Rectangle()
                                .fill(Color(nsColor: .controlBackgroundColor))
                                .stroke(Color.accentColor, lineWidth: 2)
                                .frame(width: 10, height: 10)
                                .position(corner)
                                .allowsHitTesting(false)
                        }
                    }
                    if ann.tool == .callout, let tip = ann.points.first {
                        Circle()
                            .fill(Color.accentColor)
                            .overlay(Circle().stroke(Color.white, lineWidth: 2))
                            .frame(width: 14, height: 14)
                            .position(viewModel.scaledPoint(tip, imageSize: imageSize, origin: origin))
                            .allowsHitTesting(false)
                    }
                }

                // Crop drags and annotation handles can start outside the image.
                let usesFullViewport = viewModel.selectedTool == .crop || selected != nil || viewModel.effectiveExpandsCanvasForAnnotations
                Color.clear
                    .frame(width: containerSize.width, height: containerSize.height)
                    .contentShape(Path(usesFullViewport
                        ? CGRect(origin: .zero, size: containerSize)
                        : CGRect(origin: frameImageOrigin, size: frameImageSize)))
                    .allowsHitTesting(viewModel.textEditPosition == nil && imageSize.width > 0 && imageSize.height > 0)
                    .gesture(
                        DragGesture(minimumDistance: 0)
                            .updating($isPointerDown) { _, down, _ in down = true }
                            .onChanged { value in
                                viewModel.handleDrag(
                                    start: normalized(value.startLocation, origin: origin, size: imageSize),
                                    current: normalized(value.location, origin: origin, size: imageSize),
                                    isAspectLocked: NSEvent.modifierFlags.contains(.shift), displaySize: imageSize
                                )
                            }
                            .onEnded { value in
                                viewModel.handleDragEnd(
                                    start: normalized(value.startLocation, origin: origin, size: imageSize),
                                    end: normalized(value.location, origin: origin, size: imageSize),
                                    isAspectLocked: NSEvent.modifierFlags.contains(.shift), displaySize: imageSize
                                )
                            }
                    )
                    .onChange(of: isPointerDown) { _, down in
                        if !down { viewModel.finishCancelledGesture() }
                    }
                    .onDisappear { viewModel.finishCancelledGesture() }
                    .onContinuousHover { phase in
                        guard viewModel.selectedTool == .crop else {
                            if cropHover != nil { cropHover = nil }
                            return
                        }
                        switch phase {
                        case .active(let location):
                            let hover = viewModel.cropInteraction(
                                at: normalized(location, origin: origin, size: imageSize),
                                displaySize: imageSize
                            )
                            if cropHover != hover { cropHover = hover }
                        case .ended:
                            if cropHover != nil { cropHover = nil }
                        }
                    }
                    .pointerStyle(cropPointerStyle)
                    .accessibilityElement(children: .ignore)
                    .accessibilityLabel(L10n.text("EditorCanvas"))
                    .accessibilityValue(viewModel.editableSelectionIndex.map { L10n.format("EditorSelectedItem", viewModel.annotations[$0].tool.label) } ?? "")
                    .accessibilityHint(canvasAccessibilityHint)
                    .accessibilityActions {
                        if viewModel.editableSelectionIndex != nil {
                            Button(L10n.text("EditorClearSelection")) { _ = viewModel.clearAnnotationSelection() }
                        }
                    }
            }
        }
    }

    /// Annotations in document order, as the export stacks them. A plain label keeps its own
    /// view; the annotations between two labels share one canvas. Opaque redactions stay above
    /// text and all other annotations, just as in export. `imageClip` keeps image-only tools
    /// (blur, redaction) on the screenshot when the layers are drawn over the whole canvas.
    @ViewBuilder
    private func annotationLayers(imageSize: CGSize, origin: CGPoint, imageClip: Path?) -> some View {
        ForEach(viewModel.previewAnnotationLayers) { layer in
            if let label = layer.label {
                plainTextLabel(label, imageSize: imageSize, origin: origin)
            } else {
                Canvas { context, _ in
                    for annotation in layer.drawn {
                        var target = context
                        if let imageClip, !annotation.tool.canOverflowImage {
                            target.clip(to: imageClip)
                        }
                        let scaledRect = viewModel.scaledRect(annotation.rect, imageSize: imageSize, origin: origin)
                        drawAnnotation(annotation, in: target, scaledRect: scaledRect, imageSize: imageSize, origin: origin, sourceImage: viewModel.originalImage)
                    }
                }
                .allowsHitTesting(false)
            }
        }

        Canvas { context, _ in
            var target = context
            if let imageClip { target.clip(to: imageClip) }
            for annotation in viewModel.previewAnnotationsInDrawOrder where annotation.isOpaqueRedaction {
                let rect = viewModel.scaledRect(annotation.rect, imageSize: imageSize, origin: origin)
                target.fill(Path(rect), with: .color(.black))
            }
        }
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }

    /// Tints `area` outside the spotlight opening, the same way the export does.
    private func spotlightLayer(_ spotlight: ScreenshotAnnotation, area: Path, imageSize: CGSize, origin: CGPoint) -> some View {
        let opening = viewModel.scaledRect(spotlight.rect, imageSize: imageSize, origin: origin)
        let style = spotlight.spotlight
        return Canvas { context, _ in
            var target = context
            target.clip(to: area)
            let dimmed = SpotlightGeometry.dimmedPath(area: area.cgPath, opening: opening, shape: style.shape)
            target.fill(Path(dimmed), with: .color(Color(nsColor: style.tintColor)), style: FillStyle(eoFill: true))
        }
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }

    @ViewBuilder
    private func sensitiveTextOverlays(imageSize: CGSize, origin: CGPoint) -> some View {
        ForEach(Array(viewModel.sensitiveTextSuggestions.enumerated()), id: \.element.id) { index, suggestion in
            let rect = viewModel.scaledRect(suggestion.rect, imageSize: imageSize, origin: origin)
            Rectangle()
                .fill(suggestion.isApproved ? Color.green.opacity(0.18) : Color.orange.opacity(0.18))
                .overlay {
                    Rectangle().strokeBorder(
                        viewModel.selectedSensitiveTextID == suggestion.id ? Color.accentColor : Color.orange,
                        style: StrokeStyle(lineWidth: 2, dash: suggestion.isApproved ? [] : [4, 3])
                    )
                }
                .overlay(alignment: .topLeading) {
                    Text("\(index + 1)").font(.caption2.bold())
                        .foregroundStyle(.black).background(.yellow)
                }
                .frame(width: rect.width, height: rect.height)
                .position(x: rect.midX, y: rect.midY)
                .allowsHitTesting(false)
                .accessibilityHidden(true)
        }
    }

    private func plainTextLabel(_ annotation: ScreenshotAnnotation, imageSize: CGSize, origin: CGPoint) -> some View {
        let scaledRect = viewModel.scaledRect(annotation.rect, imageSize: imageSize, origin: origin)
        let boxStyle = annotation.textBoxStyle
        let boxPadding = viewModel.textBoxMetric(boxStyle.padding, forRenderedImageWidth: imageSize.width)
        let boxBorderWidth = viewModel.textBoxMetric(boxStyle.borderWidth, forRenderedImageWidth: imageSize.width)
        let boxCornerRadius = viewModel.textBoxMetric(boxStyle.cornerRadius, forRenderedImageWidth: imageSize.width)
        return Text(annotation.text)
            .font(textPreviewFont(
                family: annotation.fontFamily,
                size: viewModel.textFontSize(annotation.fontSize, forRenderedImageWidth: imageSize.width),
                isBold: annotation.isBold
            ))
            .italic(annotation.isItalic)
            .underline(annotation.isUnderlined)
            .foregroundColor(annotation.color)
            .frame(
                width: max(1, scaledRect.width),
                height: max(1, scaledRect.height),
                alignment: .center
            )
            .padding(boxPadding + boxBorderWidth / 2)
            .background {
                RoundedRectangle(cornerRadius: boxCornerRadius)
                    .fill(boxStyle.backgroundColor)
            }
            .overlay {
                RoundedRectangle(cornerRadius: boxCornerRadius)
                    .strokeBorder(boxStyle.borderColor, lineWidth: boxBorderWidth)
            }
            .rotationEffect(.radians(annotation.rotation))
            .position(x: scaledRect.midX, y: scaledRect.midY)
            .allowsHitTesting(false)
    }

    private func normalized(_ location: CGPoint, origin: CGPoint, size: CGSize) -> CGPoint {
        CGPoint(x: (location.x - origin.x) / size.width, y: (location.y - origin.y) / size.height)
    }

    private var canvasAccessibilityHint: String {
        if viewModel.inspectorTool == .image {
            return viewModel.editableSelectionIndex == nil ? L10n.text("ShotImageAdd") : L10n.text("ShotImageKeyboardHint")
        }
        switch viewModel.selectedTool {
        case .magnify:
            return L10n.text("EditorCanvasLensHint")
        case .move:
            return L10n.text("EditorCanvasMoveHint")
        case .background:
            return L10n.text("EditorCanvasBackgroundHint")
        case .crop:
            return L10n.text("EditorCanvasCropHint")
        default:
            let click = [.emoji, .number, .text, .callout, .pointer].contains(viewModel.selectedTool)
            if viewModel.editableSelectionIndex != nil {
                return click ? L10n.text("EditorCanvasClickMore") : L10n.text("EditorCanvasDragMore")
            }
            return click ? L10n.text("EditorCanvasClick") : L10n.text("EditorCanvasDrag")
        }
    }

    /// Pointer feedback for the Crop tool: resize arrows on handles, a hand inside the selection.
    private var cropPointerStyle: PointerStyle? {
        guard viewModel.selectedTool == .crop else { return nil }
        guard let cropHover else { return PointerStyle.rectSelection }
        switch cropHover {
        case .create:
            return PointerStyle.rectSelection
        case .move:
            return viewModel.isAdjustingCropSelection ? PointerStyle.grabActive : PointerStyle.grabIdle
        case .resize(let handle):
            return PointerStyle.frameResize(position: frameResizePosition(for: handle))
        }
    }

    private func frameResizePosition(for handle: CropHandle) -> FrameResizePosition {
        switch handle {
        case .topLeft: return .topLeading
        case .top: return .top
        case .topRight: return .topTrailing
        case .left: return .leading
        case .right: return .trailing
        case .bottomLeft: return .bottomLeading
        case .bottom: return .bottom
        case .bottomRight: return .bottomTrailing
        }
    }

    private func corners(of rect: CGRect) -> [CGPoint] {
        [
            CGPoint(x: rect.minX, y: rect.minY),
            CGPoint(x: rect.maxX, y: rect.minY),
            CGPoint(x: rect.minX, y: rect.maxY),
            CGPoint(x: rect.maxX, y: rect.maxY),
        ]
    }

    /// Returns a context rotated about `scaledRect`'s center plus the rect re-centered on the
    /// origin when the annotation is rotated; otherwise the untouched context and rect.
    private func rotatedDrawing(_ context: GraphicsContext, annotation: ScreenshotAnnotation, scaledRect: CGRect) -> (GraphicsContext, CGRect) {
        guard annotation.isRotated else { return (context, scaledRect) }
        var rotated = context
        rotated.translateBy(x: scaledRect.midX, y: scaledRect.midY)
        rotated.rotate(by: .radians(annotation.rotation))
        return (rotated, CGRect(x: -scaledRect.width / 2, y: -scaledRect.height / 2, width: scaledRect.width, height: scaledRect.height))
    }

    /// Strokes a closed `shape` at its alignment. Inside and outside strokes are drawn at double
    /// width and clipped to the shape (or to everything outside it), as the export does.
    private func strokeAligned(_ shape: Path, alignment: StrokeAlignment, ink: GraphicsContext.Shading, style: StrokeStyle, in context: GraphicsContext) {
        guard alignment != .center else {
            context.stroke(shape, with: ink, style: style)
            return
        }
        var doubled = style
        doubled.lineWidth *= 2
        var clipped = context
        clipped.clip(to: shape, options: alignment == .outside ? .inverse : [])
        clipped.stroke(shape, with: ink, style: doubled)
    }

    /// Fills an arrow's or line's body and draws its outline, if it has one.
    private func drawBody(_ points: [CGPoint], annotation: ScreenshotAnnotation, ink: GraphicsContext.Shading, pixelScale: CGFloat, in context: GraphicsContext) {
        let body = Path(LineGeometry.path(points))
        context.fill(body, with: ink)
        guard annotation.outlineWidth > 0 else { return }
        strokeAligned(
            body,
            alignment: annotation.strokeAlignment,
            ink: .color(annotation.outlineColor),
            style: StrokeStyle(lineWidth: annotation.outlineWidth * pixelScale, lineJoin: annotation.lineJoin.cgLineJoin),
            in: context
        )
    }

    private func drawAnnotation(_ annotation: ScreenshotAnnotation, in context: GraphicsContext, scaledRect: CGRect, imageSize: CGSize, origin: CGPoint, sourceImage: NSImage? = nil) {
        let color = annotation.color
        // Stroke widths are in source-image pixels; `imageSize` is the displayed image, so this
        // maps them onto the canvas at any zoom level, the same proportions the export draws.
        let pixelScale = viewModel.displayScale(forImageSize: imageSize)
        let lineWidth = annotation.lineWidth * pixelScale

        switch annotation.tool {
        case .text where annotation.wrapsText, .callout:
            let style = annotation.textBoxStyle
            let scale = imageSize.width / 800
            let body = CalloutTextLayout.bodyRect(for: annotation, rect: scaledRect, scale: scale)
            let tip = annotation.points.first.map { viewModel.scaledPoint($0, imageSize: imageSize, origin: origin) }
                ?? CGPoint(x: body.midX, y: body.midY)
            let path = Path(CalloutGeometry.orientedPath(
                body: body, tip: tip,
                cornerRadius: style.cornerRadius * scale, pointerWidth: annotation.calloutPointerWidth * scale,
                rotation: annotation.rotation, shape: annotation.calloutShape
            ))
            context.fill(path, with: .color(style.backgroundColor))
            if style.borderWidth > 0 {
                context.stroke(path, with: .color(style.borderColor),
                               style: StrokeStyle(lineWidth: style.borderWidth * scale, lineJoin: .round))
            }
            let pixelSize = CGSize(width: imageSize.width / pixelScale, height: imageSize.height / pixelScale)
            if let raster = CalloutTextLayout.raster(annotation, imageSize: pixelSize, cache: viewModel.calloutRasters) {
                var rotated = context
                rotated.translateBy(x: scaledRect.midX, y: scaledRect.midY)
                rotated.rotate(by: .radians(annotation.rotation))
                rotated.translateBy(x: -scaledRect.midX, y: -scaledRect.midY)
                let rect = CGRect(x: origin.x + raster.rect.minX * pixelScale,
                                  y: origin.y + raster.rect.minY * pixelScale,
                                  width: raster.rect.width * pixelScale, height: raster.rect.height * pixelScale)
                rotated.draw(Image(decorative: raster.image, scale: 1), in: rect)
            } else {
                var rotated = context
                rotated.translateBy(x: scaledRect.midX, y: scaledRect.midY)
                rotated.rotate(by: .radians(annotation.rotation))
                rotated.translateBy(x: -scaledRect.midX, y: -scaledRect.midY)
                let text = Text(annotation.text)
                    .font(textPreviewFont(family: annotation.fontFamily, size: annotation.fontSize * scale, isBold: annotation.isBold))
                    .italic(annotation.isItalic)
                    .underline(annotation.isUnderlined)
                    .foregroundColor(annotation.color)
                rotated.draw(text, in: CalloutTextLayout.contentRect(for: annotation, body: body, scale: scale))
            }

        case .rectangle where annotation.shapeParameters.cornerRadius > 0:
            let (ctx, rect) = rotatedDrawing(context, annotation: annotation, scaledRect: scaledRect)
            var parameters = annotation.shapeParameters
            parameters.cornerRadius *= pixelScale
            let path = Path(ShapeGeometry.path(for: .rectangle, in: rect.standardized, parameters: parameters))
            if annotation.fillColor != .clear {
                ctx.fill(path, with: annotation.shading(in: rect, inside: true))
            }
            strokeAligned(path, alignment: annotation.strokeAlignment, ink: annotation.shading(in: rect),
                          style: StrokeStyle(lineWidth: lineWidth, lineJoin: annotation.lineJoin.cgLineJoin), in: ctx)

        case .rectangle:
            let (ctx, rect) = rotatedDrawing(context, annotation: annotation, scaledRect: scaledRect)
            if annotation.fillColor != .clear {
                ctx.fill(Path(rect), with: annotation.shading(in: rect, inside: true))
            }
            let ring = RectStrokeRing(bounds: rect.standardized, width: lineWidth, alignment: annotation.strokeAlignment, join: annotation.lineJoin)
            ctx.fill(Path(ring.path), with: annotation.shading(in: rect), style: FillStyle(eoFill: true))

        case .circle:
            let (ctx, rect) = rotatedDrawing(context, annotation: annotation, scaledRect: scaledRect)
            if annotation.fillColor != .clear {
                ctx.fill(Path(ellipseIn: rect), with: annotation.shading(in: rect, inside: true))
            }
            strokeAligned(Path(ellipseIn: rect), alignment: annotation.strokeAlignment, ink: annotation.shading(in: rect), style: StrokeStyle(lineWidth: lineWidth), in: ctx)

        case .shape:
            let (ctx, rect) = rotatedDrawing(context, annotation: annotation, scaledRect: scaledRect)
            let kind = annotation.shapeKind
            let path = Path(ShapeGeometry.path(for: kind, in: rect.standardized, parameters: annotation.shapeParameters))
            if kind.isClosed {
                if annotation.fillColor != .clear {
                    ctx.fill(path, with: annotation.shading(in: rect, inside: true))
                }
                strokeAligned(path, alignment: annotation.strokeAlignment, ink: annotation.shading(in: rect),
                              style: StrokeStyle(lineWidth: lineWidth, lineJoin: annotation.lineJoin.cgLineJoin), in: ctx)
            } else {
                ctx.stroke(path, with: annotation.shading(in: rect),
                           style: StrokeStyle(lineWidth: lineWidth, lineCap: annotation.startCap.cgLineCap,
                                              lineJoin: annotation.lineJoin.cgLineJoin))
            }

        case .arrow:
            let linePoints = viewModel.scaledLinePoints(for: annotation, imageSize: imageSize, origin: origin)
            let outline = annotation.arrowOutline(start: linePoints.start, end: linePoints.end, scale: pixelScale)
            // One body, so a translucent color fills evenly without a layer.
            drawBody(outline.points, annotation: annotation, ink: annotation.shading(start: linePoints.start, end: linePoints.end, thickness: lineWidth),
                     pixelScale: pixelScale, in: context)

        case .line:
            let linePoints = viewModel.scaledLinePoints(for: annotation, imageSize: imageSize, origin: origin)
            let outline = LineGeometry.outline(
                start: linePoints.start,
                end: linePoints.end,
                width: annotation.lineWidth,
                startCap: annotation.startCap,
                endCap: annotation.endCap,
                scale: pixelScale
            )
            drawBody(outline, annotation: annotation, ink: annotation.shading(start: linePoints.start, end: linePoints.end, thickness: lineWidth),
                     pixelScale: pixelScale, in: context)

        case .pencil:
            if annotation.points.count > 1 {
                // The outline is built in image pixels, where its thresholds are defined, then placed.
                let pixelSize = CGSize(width: imageSize.width / pixelScale, height: imageSize.height / pixelScale)
                let pixelPoints = annotation.points.map { CGPoint(x: $0.x * pixelSize.width, y: $0.y * pixelSize.height) }
                let outline = PenGeometry.outline(pixelPoints, width: annotation.lineWidth)
                var place = CGAffineTransform(translationX: origin.x, y: origin.y).scaledBy(x: pixelScale, y: pixelScale)
                if let placed = PenGeometry.smoothPath(outline).copy(using: &place) {
                    context.fill(Path(placed), with: .color(color))
                }
            }

        case .magnify:
            if let image = viewModel.lensPreview(for: annotation) {
                let side = viewModel.annotationPixelBounds(annotation).width * pixelScale
                let rect = CGRect(x: scaledRect.midX - side / 2, y: scaledRect.midY - side / 2, width: side, height: side)
                context.draw(Image(decorative: image, scale: 1), in: rect)
            }

        case .blur:
            if !annotation.isOpaqueRedaction, let patch = viewModel.redactionPatch(for: annotation) {
                // A patch reads only the applied crop; any part outside it (visible while reframing) stays covered.
                if viewModel.appliedCropPixelRect != nil {
                    context.fill(Path(scaledRect.standardized), with: .color(.black))
                }
                let rect = viewModel.scaledRect(patch.normalizedRect, imageSize: imageSize, origin: origin)
                context.draw(Image(decorative: patch.image, scale: 1), in: rect)
            } else {
                context.fill(Path(scaledRect), with: .color(.black))
            }

        case .number:
            // Draw filled circle
            context.fill(Path(ellipseIn: scaledRect), with: .color(color))
            // Draw number centered in circle
            let fontSize = scaledRect.width * numberCircleFontRatio
            let numberText = Text(annotation.text)
                .font(.system(size: fontSize, weight: .bold, design: .rounded))
                .foregroundColor(annotation.textColor)
            context.draw(numberText, at: CGPoint(x: scaledRect.midX, y: scaledRect.midY), anchor: .center)

        case .emoji:
            let center = CGPoint(x: scaledRect.midX, y: scaledRect.midY)
            var rotated = context
            rotated.translateBy(x: center.x, y: center.y)
            rotated.rotate(by: .radians(annotation.rotation))
            let glyph = Text(annotation.text)
                .font(.system(size: EmojiAnnotationMath.glyphFontSize(forSide: scaledRect.height)))
            rotated.draw(glyph, at: .zero, anchor: .center)

        case .image:
            guard let pixels = annotation.imagePixels else { return }
            let style = annotation.imageAppearance
            let shadow = style.dropShadow
            var group = context
            group.opacity = Double(style.opacity)
            group.drawLayer { shadowLayer in
                if shadow.isVisible {
                    shadowLayer.addFilter(.shadow(color: .black.opacity(Double(shadow.opacity)), radius: shadow.blur * pixelScale,
                                                  x: shadow.offsetX * pixelScale, y: shadow.offsetY * pixelScale))
                }
                shadowLayer.drawLayer { layer in
                    let (rotated, rect) = rotatedDrawing(layer, annotation: annotation, scaledRect: scaledRect)
                    var body = rotated
                    let radius = style.radius(in: rect, scale: pixelScale)
                    if radius > 0 { body.clip(to: Path(roundedRect: rect, cornerRadius: radius)) }
                    body.draw(Image(decorative: pixels, scale: 1).interpolation(.high), in: rect)
                }
            }

        case .pointer:
            let (rotated, rect) = rotatedDrawing(context, annotation: annotation, scaledRect: scaledRect)
            let pointer = annotation.pointer
            let path = Path(PointerGeometry.path(for: pointer.style, in: rect))
            var group = rotated
            group.opacity = Double(pointer.opacity)
            group.drawLayer { shadowLayer in
                if pointer.shadow.enabled {
                    shadowLayer.addFilter(.shadow(
                        color: .black.opacity(Double(pointer.shadow.opacity)),
                        radius: pointer.shadow.blur * pixelScale,
                        x: pointer.shadow.offsetX * pixelScale,
                        y: pointer.shadow.offsetY * pixelScale
                    ))
                }
                shadowLayer.drawLayer { body in
                    body.fill(path, with: .color(pointer.fill))
                    if pointer.strokeWidth > 0 {
                        body.stroke(path, with: .color(pointer.stroke), lineWidth: pointer.strokeWidth * pixelScale)
                    }
                }
            }

        case .text, .crop, .move, .background, .spotlight:
            break
        }
    }
}