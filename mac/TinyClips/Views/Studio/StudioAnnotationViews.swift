import AppKit
import Foundation
import SwiftUI

// MARK: - Annotation Timeline

/// The annotations as blocks along the recording, in source time, lined up with the other timeline
/// lanes. They may overlap: the selected block is on top, then the later ones. Blocks that overlap
/// show one label between them, so no words are painted over others, and a count of how many are
/// there. Clicking where several overlap lists them to choose from, as the panel's list does.
/// Pressing a block selects its annotation, dragging it moves it, and dragging one of its ends
/// changes when it starts or stops.
struct StudioAnnotationLane: View {
    @ObservedObject var viewModel: StudioViewModel
    let window: StudioTimeWindow
    @State private var drag: AnnotationDrag?
    @State private var isTrackDragging = false
    @State private var hoveredIndex: Int?
    @State private var chooser: OverlapChooser?

    private static let space = "studioAnnotationLane"

    /// The annotations at a place where several overlap, listed to choose one from.
    private struct OverlapChooser: Identifiable {
        let id = UUID()
        /// Where along the lane the list points from, as a fraction of its width.
        var anchor: CGFloat
        var indices: [Int]
    }

    /// Where a block is drawn along the lane.
    private struct Placement {
        var x: CGFloat
        var width: CGFloat
    }

    @GestureState private var holdingBlock = false

    private struct AnnotationDrag {
        let index: Int
        let part: StudioLaneBlockPart
        let original: StudioAnnotation
        var draft: StudioTimeRange?

        func timing(delta: Double, duration: Double) -> StudioTimeRange {
            let time = (part == .end ? original.end : original.start) + delta
            return StudioEditorModel.annotationTiming(original, part: part, time: time, duration: duration)
        }
    }

    var body: some View {
        GeometryReader { proxy in
            let width = proxy.size.width
            let usable = max(1, width - StudioTimelineMetrics.edgeInset * 2)

            let placements = placements(usable: usable)

            ZStack(alignment: .topLeading) {
                track(usable: usable)
                blocks(placements: placements, width: width, height: proxy.size.height, usable: usable)
                playheadLine(usable: usable)
            }
            .overlay(alignment: .leading) {
                if let drag, let draft = drag.draft {
                    StudioDragTiming(range: draft, part: drag.part, window: window, usable: usable)
                }
            }
            .onChange(of: holdingBlock) { _, active in if !active { endDrag() } }
            .onDisappear(perform: endDrag)
            .frame(width: width, height: proxy.size.height, alignment: .topLeading)
            .clipped()
            .contentShape(Rectangle())
            .coordinateSpace(.named(Self.space))
            .popover(
                item: $chooser,
                attachmentAnchor: .point(UnitPoint(x: chooser?.anchor ?? 0.5, y: 0.5)),
                arrowEdge: .top
            ) { chooser in
                StudioAnnotationOverlapList(viewModel: viewModel, indices: chooser.indices) {
                    self.chooser = nil
                }
            }
        }
    }

    private func placements(usable: CGFloat) -> [Placement] {
        viewModel.annotations.enumerated().map { index, annotation in
            let draft = drag?.index == index ? drag?.draft : nil
            let x0 = window.blockX(draft?.start ?? annotation.start, usable: usable)
            let x1 = window.blockX(draft?.end ?? annotation.end, usable: usable)
            let drawnWidth = max(10, x1 - x0)
            let x = (x0 + x1 - drawnWidth) / 2
            return Placement(x: x, width: drawnWidth)
        }
    }

    private static func ranges(_ placements: [Placement], width: CGFloat) -> [(left: Double, width: Double)] {
        placements.map { block in
            // Offscreen blocks share a clipped edge but must not join a visible overlap group.
            if block.x + block.width <= 0 || block.x >= width { return (Double.greatestFiniteMagnitude, 0) }
            return (Double(block.x), Double(block.width))
        }
    }

    /// Lists the annotations at a place along the lane when more than one is there.
    private func showChooser(at x: CGFloat, placements: [Placement], width: CGFloat) -> Bool {
        let indices = StudioEditorModel.laneBlocks(
            at: Double(x),
            blocks: Self.ranges(placements, width: width),
            selectedIndex: viewModel.selectedAnnotationIndex
        )
        guard indices.count > 1, width > 0 else { return false }
        chooser = OverlapChooser(anchor: min(max(x / width, 0), 1), indices: indices.sorted())
        return true
    }

    private func track(usable: CGFloat) -> some View {
        RoundedRectangle(cornerRadius: 5)
            .fill(Color.primary.opacity(0.06))
            .contentShape(Rectangle())
            .gesture(
                DragGesture(minimumDistance: 0, coordinateSpace: .named(Self.space))
                    .onChanged { value in
                        if !isTrackDragging {
                            isTrackDragging = true
                            viewModel.selectNothing()
                        }
                        viewModel.scrub(to: window.time(at: value.location.x, usable: usable))
                    }
                    .onEnded { _ in
                        isTrackDragging = false
                    }
            )
            .accessibilityHidden(true)
    }

    private func blocks(placements: [Placement], width: CGFloat, height: CGFloat, usable: CGFloat) -> some View {
        let overlaps = StudioEditorModel.laneOverlaps(
            blocks: Self.ranges(placements, width: width),
            selectedIndex: viewModel.selectedAnnotationIndex
        )
        return ForEach(Array(viewModel.annotations.enumerated()), id: \.offset) { index, annotation in
            let placement = index < placements.count ? placements[index] : Placement(x: 0, width: 10)
            let overlap = index < overlaps.count ? overlaps[index] : StudioLaneOverlap(group: index, count: 1, showsLabel: true)
            let drawnWidth = placement.width
            let x = placement.x
            let isSelected = viewModel.selectedAnnotationIndex == index
            let blockHeight = max(0, height - 4)
            // A narrow block that is selected has its handles outside its ends, and is that much
            // wider to press.
            let outset = CGFloat(StudioEditorModel.laneHandleOutset(blockWidth: Double(drawnWidth), isSelected: isSelected))
            ZStack {
                block(
                    index: index,
                    annotation: annotation,
                    overlap: overlap,
                    width: drawnWidth,
                    height: blockHeight,
                    showOverlaps: {
                        _ = showChooser(at: x + drawnWidth / 2, placements: placements, width: width)
                    }
                )
                StudioLaneBlockHandles(
                    blockWidth: drawnWidth,
                    height: blockHeight,
                    fill: Color.teal.opacity(0.9),
                    foreground: isSelected ? Color.black : Color.primary,
                    isSelected: isSelected,
                    isHovering: hoveredIndex == index
                )
            }
            .frame(width: drawnWidth + outset * 2, height: blockHeight)
            .onHover { hovering in
                if hovering {
                    hoveredIndex = index
                } else if hoveredIndex == index {
                    hoveredIndex = nil
                }
            }
            .offset(x: x - outset, y: 2)
            .zIndex(isSelected ? Double(viewModel.annotations.count) : Double(index))
            .gesture(blockGesture(
                index: index,
                annotation: annotation,
                x: x,
                width: drawnWidth,
                usable: usable,
                showChooser: { location in _ = showChooser(at: location, placements: placements, width: width) }
            ))
        }
    }

    private func block(
        index: Int,
        annotation: StudioAnnotation,
        overlap: StudioLaneOverlap,
        width: CGFloat,
        height: CGFloat,
        showOverlaps: @escaping () -> Void
    ) -> some View {
        let isSelected = viewModel.selectedAnnotationIndex == index
        let foreground = isSelected ? Color.black : Color.primary

        return RoundedRectangle(cornerRadius: 4)
            .fill(Self.fill(for: annotation, opacity: isSelected ? 0.9 : 0.35))
            .overlay {
                if isSelected {
                    RoundedRectangle(cornerRadius: 4)
                        .strokeBorder(Color.primary.opacity(0.8), lineWidth: 1)
                }
            }
            .frame(width: width, height: height)
            .overlay {
                // Of blocks that overlap, only one shows its mark and its words, with how many
                // are there, so nothing is drawn over anything else.
                if overlap.showsLabel {
                    HStack(spacing: 4) {
                        if width >= 22 {
                            Image(systemName: Self.symbol(for: annotation.kind))
                        }
                        if width >= (overlap.overlapsOthers ? 84 : 56) {
                            Text(StudioEditorModel.annotationLabel(annotation))
                                .font(.caption2.weight(.semibold))
                                .lineLimit(1)
                        }
                        if overlap.overlapsOthers, width >= 44 {
                            Text("\(overlap.count)")
                                .font(.caption2.weight(.bold).monospacedDigit())
                                .padding(.horizontal, 4)
                                .background(Capsule().fill(foreground.opacity(0.18)))
                        }
                    }
                    .padding(.horizontal, 8)
                    .foregroundStyle(foreground)
                    .allowsHitTesting(false)
                }
            }
            .contentShape(Rectangle())
            .help(
                StudioEditorModel.laneBlockHasInsideHandles(blockWidth: Double(width)) || isSelected
                    ? "Drag to move this annotation. Drag the handle at either end to change when it starts or stops."
                    : "Drag to move this annotation. Select it to show the handles that change when it starts or stops."
            )
            .accessibilityElement()
            .accessibilityLabel(StudioEditorModel.annotationDescription(annotation))
            .accessibilityValue(
                [isSelected ? "Selected" : "Not selected", StudioEditorModel.laneOverlapText(count: overlap.count)]
                    .compactMap { $0 }
                    .joined(separator: ", ")
            )
            .accessibilityAddTraits(.isButton)
            .accessibilityAction {
                _ = viewModel.selectAndShowAnnotation(index)
            }
            .accessibilityActions {
                if overlap.overlapsOthers {
                    Button("Show overlapping annotations", action: showOverlaps)
                }
            }
    }

    /// A block's color, fainter toward an end where its annotation fades in or out.
    private static func fill(for annotation: StudioAnnotation, opacity: Double) -> LinearGradient {
        let full = Color.teal.opacity(opacity)
        let duration = annotation.end - annotation.start
        guard annotation.kind != StudioAnnotationKind.redact, duration > 0 else {
            return LinearGradient(colors: [full, full], startPoint: .leading, endPoint: .trailing)
        }
        let fades = StudioAnnotationFade.lengths(fadeIn: annotation.fadeIn, fadeOut: annotation.fadeOut,
                                                 start: annotation.start, end: annotation.end)
        let faint = Color.teal.opacity(opacity * 0.3)
        return LinearGradient(
            stops: [
                Gradient.Stop(color: fades.fadeIn > 0 ? faint : full, location: 0),
                Gradient.Stop(color: full, location: CGFloat(fades.fadeIn / duration)),
                Gradient.Stop(color: full, location: CGFloat(1 - fades.fadeOut / duration)),
                Gradient.Stop(color: fades.fadeOut > 0 ? faint : full, location: 1),
            ],
            startPoint: .leading,
            endPoint: .trailing
        )
    }

    static func symbol(for kind: String) -> String {
        switch kind {
        case StudioAnnotationKind.arrow: return StudioSymbol.addArrow
        case StudioAnnotationKind.line: return "line.diagonal"
        case StudioAnnotationKind.pointer: return "cursorarrow"
        case StudioAnnotationKind.callout: return StudioSymbol.addCallout
        case StudioAnnotationKind.text: return StudioSymbol.addText
        case StudioAnnotationKind.rectangle: return StudioSymbol.addRectangle
        case StudioAnnotationKind.ellipse: return StudioSymbol.addEllipse
        case StudioAnnotationKind.redact: return StudioSymbol.addRedaction
        case StudioAnnotationKind.emoji: return StudioSymbol.addEmoji
        case StudioAnnotationKind.magnify: return StudioSymbol.addMagnify
        case StudioAnnotationKind.image: return "photo"
        case StudioAnnotationKind.video: return "film"
        default: return StudioAnnotationKind.shapeKind(kind)?.symbolName ?? StudioInspectorPanel.annotate.symbolName
        }
    }

    private func blockGesture(
        index: Int,
        annotation: StudioAnnotation,
        x: CGFloat,
        width: CGFloat,
        usable: CGFloat,
        showChooser: @escaping (CGFloat) -> Void
    ) -> some Gesture {
        DragGesture(minimumDistance: 0, coordinateSpace: .named(Self.space))
            .updating($holdingBlock) { _, held, _ in held = true }
            .onChanged { value in
                if drag == nil {
                    let part = StudioEditorModel.laneBlockPart(x: Double(value.startLocation.x - x), blockWidth: Double(width),
                                                               isSelected: viewModel.selectedAnnotationIndex == index)
                    drag = AnnotationDrag(index: index, part: part, original: annotation)
                    viewModel.selectAnnotation(index)
                    viewModel.scrub(to: window.time(at: value.location.x, usable: usable))
                }
                guard let current = drag else { return }
                if current.draft == nil {
                    guard abs(value.translation.width) >= 3 else { return }
                    viewModel.beginGesture()
                }
                let draft = current.timing(delta: Double(value.translation.width / usable) * window.span, duration: window.duration)
                if draft != current.draft { drag?.draft = draft }
            }
            .onEnded { value in
                guard let current = drag else { return }
                defer { endDrag() }
                guard current.draft != nil else { showChooser(value.location.x); return }
                guard viewModel.selectedAnnotationIndex == index, viewModel.selectedAnnotation == current.original else { return }
                let range = current.timing(delta: Double(value.translation.width / usable) * window.span, duration: window.duration)
                switch current.part {
                case .body: viewModel.moveAnnotation(at: index, to: range.start)
                case .start: viewModel.setAnnotationStart(at: index, to: range.start)
                case .end: viewModel.setAnnotationEnd(at: index, to: range.end)
                }
            }
    }

    private func endDrag() {
        if drag?.draft != nil { viewModel.endGesture() }
        drag = nil
    }

    private func playheadLine(usable: CGFloat) -> some View {
        Rectangle()
            .fill(Color.primary.opacity(0.5))
            .frame(width: 1)
            .offset(x: window.x(viewModel.playhead, usable: usable))
            .allowsHitTesting(false)
            .accessibilityHidden(true)
    }
}

/// The annotations where several overlap on the lane, listed to choose one from. Choosing one
/// selects it and moves the playhead to where it starts.
struct StudioAnnotationOverlapList: View {
    @ObservedObject var viewModel: StudioViewModel
    let indices: [Int]
    let dismiss: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 2) {
            Text("\(indices.count) annotations here")
                .font(.caption)
                .foregroundStyle(.secondary)
                .padding(.horizontal, 8)
                .padding(.bottom, 2)
                .accessibilityAddTraits(.isHeader)
            ForEach(indices.filter { viewModel.annotations.indices.contains($0) }, id: \.self) { index in
                row(index: index, annotation: viewModel.annotations[index])
            }
        }
        .padding(8)
        .frame(minWidth: 220, alignment: .leading)
    }

    private func row(index: Int, annotation: StudioAnnotation) -> some View {
        let isSelected = viewModel.selectedAnnotationIndex == index
        let times = "\(StudioEditorModel.formattedTime(annotation.start)) – \(StudioEditorModel.formattedTime(annotation.end))"
        return Button {
            viewModel.selectAndShowAnnotation(index)
            dismiss()
        } label: {
            HStack(spacing: 8) {
                Image(systemName: StudioAnnotationLane.symbol(for: annotation.kind))
                    .frame(width: 16)
                Text(StudioEditorModel.annotationLabel(annotation))
                    .lineLimit(1)
                Spacer(minLength: 12)
                Text(times)
                    .font(.caption.monospacedDigit())
                    .foregroundStyle(.secondary)
                Image(systemName: "checkmark")
                    .opacity(isSelected ? 1 : 0)
                    .accessibilityHidden(true)
            }
            .padding(.horizontal, 8)
            .padding(.vertical, 4)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityLabel(StudioEditorModel.annotationDescription(annotation))
        .accessibilityValue(isSelected ? "Selected, \(times)" : times)
    }
}

// MARK: - Annotation Inspector

/// The inspector's Copy button. It shows a checkmark after a copy from itself, the menu or ⌘C.
private struct StudioAnnotationCopyButton: View {
    @ObservedObject var feedback: CopyFeedback
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            CopyFeedbackLabel("Copy", isCopied: feedback.isCopied())
        }
        .accessibilityLabel("Copy annotation")
        .help("Copy the selected annotation (⌘C)")
    }
}

/// The Annotate panel of the inspector: the tools that add an annotation, the list they are drawn
/// in, and the selected one's look. What is rarely changed is under Advanced.
struct StudioAnnotationInspectorSection: View {
    @ObservedObject var viewModel: StudioViewModel
    @ObservedObject var editorState: StudioEditorState
    @FocusState private var isTextFocused: Bool
    @FocusState private var isEmojiFocused: Bool
    @AppStorage("studioAnnotationAdvancedExpanded") private var isAdvancedExpanded = false

    var body: some View {
        toolGrid
        HStack(spacing: 8) {
            StudioAnnotationCopyButton(feedback: viewModel.annotationCopyFeedback) {
                viewModel.copySelectedAnnotation()
            }
            .disabled(!viewModel.canCopySelectedAnnotation)
            Button("Paste", systemImage: "doc.on.clipboard") { viewModel.pasteAnnotation() }
                .disabled(!viewModel.canPasteAnnotation)
                .accessibilityLabel("Paste annotation")
                .help("Paste an annotation at the playhead (⌘V)")
        }
        .onAppear { viewModel.refreshAnnotationClipboard() }
        .onReceive(Timer.publish(every: 0.5, on: .main, in: .common).autoconnect()) { _ in
            viewModel.refreshAnnotationClipboard()
        }
        if let notice = viewModel.annotationClipboardNotice {
            note(notice)
        }
        VStack(alignment: .leading, spacing: 8) {
            listHeader
            hint
            layerList
        }
        selectedControls
    }

    // MARK: Tools

    private var toolGrid: some View {
        LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 6), count: 4), spacing: 6) {
            StudioAnnotationToolTile(title: "Arrow", name: "Add arrow", help: "Add an arrow at the playhead (A)", symbol: StudioSymbol.addArrow) {
                viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.arrow)
            }
            StudioAnnotationToolTile(title: "Line", name: "Add line", help: "Add a line at the playhead", symbol: "line.diagonal") {
                viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.line)
            }
            StudioAnnotationTextTile { kind in
                viewModel.addAnnotationAtPlayhead(kind: kind)
            }
            StudioAnnotationPointerTile { style in
                viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.pointer, pointerStyle: style)
            }
            StudioAnnotationShapeTile { kind in
                viewModel.addAnnotationAtPlayhead(kind: kind)
            }
            StudioAnnotationToolTile(title: "Redact", name: "Add redaction", help: "Hide part of the picture at the playhead (B)", symbol: StudioSymbol.addRedaction) {
                viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.redact)
            }
            StudioAnnotationToolTile(title: "Emoji", name: "Add emoji", help: "Add an emoji at the playhead (M)", symbol: StudioSymbol.addEmoji) {
                viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.emoji)
            }
            StudioAnnotationToolTile(title: "Magnify", name: "Add magnifying lens", help: "Magnify a detail at the playhead", symbol: StudioSymbol.addMagnify) {
                viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.magnify)
            }
            StudioAnnotationToolTile(title: "Image", name: "Add image overlay", help: "Add an image overlay at the playhead", symbol: "photo") {
                viewModel.chooseAnnotationImage()
            }
            StudioAnnotationToolTile(title: "Video", name: "Add video overlay", help: "Add a muted video overlay at the playhead", symbol: "film") {
                viewModel.chooseAnnotationVideo()
            }
        }
        .disabled(!viewModel.canAddAnnotation)
    }

    // MARK: List

    private var listHeader: some View {
        HStack(spacing: 2) {
            Text(selectionTitle)
                .font(.caption.weight(.semibold))
                .foregroundStyle(.secondary)
                .accessibilityAddTraits(.isHeader)
            Spacer(minLength: 8)
            if let index = viewModel.selectedAnnotationIndex, viewModel.selectedAnnotation != nil {
                headerButton("Bring forward", symbol: StudioSymbol.bringForward, help: "Draw this annotation over the one above it in the list",
                             isEnabled: StudioAnnotationGeometry.layerNeighbor(viewModel.annotations, index: index, direction: 1) != nil) {
                    viewModel.bringSelectedAnnotationForward()
                }
                headerButton("Send back", symbol: StudioSymbol.sendBack, help: "Draw this annotation under the one below it in the list",
                             isEnabled: StudioAnnotationGeometry.layerNeighbor(viewModel.annotations, index: index, direction: -1) != nil) {
                    viewModel.sendSelectedAnnotationBack()
                }
                Divider().frame(height: 14).padding(.horizontal, 2)
            }
            headerButton("Previous annotation", symbol: "chevron.left", help: "Previous annotation", isEnabled: viewModel.canSelectPreviousAnnotation) {
                viewModel.showPreviousAnnotation()
            }
            headerButton("Next annotation", symbol: "chevron.right", help: "Next annotation", isEnabled: viewModel.canSelectNextAnnotation) {
                viewModel.showNextAnnotation()
            }
        }
    }

    private func headerButton(_ name: String, symbol: String, help: String, isEnabled: Bool, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: 11, weight: .medium))
                .frame(width: 22, height: 22)
                .contentShape(Rectangle())
        }
        .buttonStyle(.borderless)
        .disabled(!isEnabled)
        .accessibilityLabel(name)
        .help(help)
    }

    @ViewBuilder
    private var hint: some View {
        if viewModel.annotations.isEmpty {
            note(StudioEditorModel.annotationEmptyHint)
        } else if viewModel.selectedAnnotation == nil {
            note(StudioEditorModel.selectAnnotationHint)
        }
    }

    private func note(_ text: String) -> some View {
        Text(text)
            .font(.caption)
            .foregroundStyle(.secondary)
            .fixedSize(horizontal: false, vertical: true)
    }

    /// The top of the picture first, as the order they are drawn in reads from the front.
    @ViewBuilder
    private var layerList: some View {
        if !viewModel.annotations.isEmpty {
            ScrollView {
                VStack(spacing: 2) {
                    let items = viewModel.annotations
                    ForEach(StudioAnnotationGeometry.drawOrder(items).reversed(), id: \.self) { index in
                        layerRow(index: index, annotation: items[index])
                    }
                }
                .padding(3)
            }
            .frame(maxHeight: 132)
            .fixedSize(horizontal: false, vertical: viewModel.annotations.count <= 4)
            .background(Color.primary.opacity(0.04), in: RoundedRectangle(cornerRadius: 8))
            .accessibilityLabel("Annotations, top first")
        }
    }

    private func layerRow(index: Int, annotation: StudioAnnotation) -> some View {
        let isSelected = viewModel.selectedAnnotationIndex == index
        let colors = StudioAnnotationGeometry.effectiveColors(annotation)
        return Button {
            viewModel.selectAnnotationInView(index)
        } label: {
            HStack(spacing: 8) {
                Circle()
                    .fill(annotation.kind == StudioAnnotationKind.magnify ? Color.clear : Self.color(colors.fill))
                    .overlay(Circle().strokeBorder(Color.primary.opacity(0.25), lineWidth: 0.5))
                    .frame(width: 10, height: 10)
                Image(systemName: StudioAnnotationLane.symbol(for: annotation.kind))
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
                    .frame(width: 14)
                Text(StudioEditorModel.annotationLabel(annotation))
                    .lineLimit(1)
                Spacer(minLength: 0)
            }
            .padding(.horizontal, 7)
            .padding(.vertical, 5)
            .background(isSelected ? Color.accentColor.opacity(0.22) : Color.clear, in: RoundedRectangle(cornerRadius: 6))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityLabel(StudioEditorModel.annotationDescription(annotation))
        .accessibilityValue(isSelected ? "Selected" : "Not selected")
    }

    // MARK: Selected annotation

    @ViewBuilder
    private var selectedControls: some View {
        if viewModel.selectedAnnotationIndex != nil, let annotation = viewModel.selectedAnnotation {
            let isKnown = StudioAnnotationKind.isKnown(annotation.kind)
            if !isKnown {
                note(StudioEditorModel.annotationNotDrawnNote)
            }
            if annotation.kind == StudioAnnotationKind.callout || annotation.kind == StudioAnnotationKind.text {
                calloutStyle(annotation)
                textField
            }
            if annotation.kind == StudioAnnotationKind.redact {
                redactAppearance(annotation)
                areaSize(annotation)
            } else if StudioAnnotationKind.isShape(annotation.kind) {
                shapeAppearance(annotation)
                areaSize(annotation)
            } else if StudioAnnotationKind.isMedia(annotation.kind) {
                imageAppearance(annotation)
                areaSize(annotation)
                if annotation.kind == StudioAnnotationKind.video {
                    videoPlayback(annotation)
                }
            } else if annotation.kind == StudioAnnotationKind.emoji {
                emojiAppearance(annotation)
            } else if annotation.kind == StudioAnnotationKind.magnify {
                lensAppearance(annotation)
            } else if annotation.kind == StudioAnnotationKind.pointer {
                pointerAppearance(annotation)
            } else if annotation.kind == StudioAnnotationKind.line {
                lineAppearance(annotation)
            } else if isKnown {
                appearance(annotation)
            }
            if isKnown, annotation.kind != StudioAnnotationKind.magnify {
                if annotation.kind == StudioAnnotationKind.arrow {
                    slider("Curve", annotation.resolvedArrowBend, -1...1, accessibilityTitle: "Arrow curve") {
                        viewModel.setSelectedAnnotationArrowBend($0)
                    }
                    .help("Bend the arrow or drag its middle handle. Set to zero for a straight arrow.")
                }
                let rotation = StudioAnnotationGeometry.normalizeRotation(annotation.rotation)
                slider("Rotation", rotation, -180...180, step: 1, accessibilityTitle: "Annotation rotation", valueText: "\(Int(rotation.rounded()))°") {
                    viewModel.setSelectedAnnotationRotation($0)
                }
            }
            if isKnown, annotation.kind != StudioAnnotationKind.redact {
                fades(annotation)
            }
            advanced(annotation, isKnown: isKnown)
            Button("Delete Annotation", systemImage: StudioSymbol.delete, role: .destructive) {
                viewModel.removeSelectedAnnotation()
            }
            .help("Delete this annotation (Delete)")
        }
    }

    private var textField: some View {
        VStack(alignment: .leading, spacing: 4) {
            Text("Text")
                .font(.caption.weight(.semibold))
                .foregroundStyle(.secondary)
            // A field of its own for each annotation: what one held can't be written into the next.
            TextField("", text: textBinding, axis: .vertical)
                .id(viewModel.selectedAnnotationIndex)
                .textFieldStyle(.roundedBorder)
                .lineLimit(1...4)
                .focused($isTextFocused)
                .accessibilityLabel("Annotation text")
                .onChange(of: isTextFocused) { _, isFocused in
                    if !isFocused { viewModel.endAnnotationTyping() }
                }
        }
    }

    private var textBinding: Binding<String> {
        let index = viewModel.selectedAnnotationIndex
        return Binding(
            get: { viewModel.selectedAnnotation?.text ?? "" },
            set: { text in
                if viewModel.selectedAnnotationIndex == index {
                    viewModel.setSelectedAnnotationText(text)
                }
            }
        )
    }

    private func gradientBinding(_ annotation: StudioAnnotation, inside: Bool = false) -> Binding<MarkGradient?>? {
        guard annotation.hasGradientStroke else { return nil }
        return Binding(
            get: { inside ? viewModel.selectedAnnotation?.fillGradient : viewModel.selectedAnnotation?.inkGradient },
            set: { paint in
                guard annotation.id == viewModel.selectedAnnotation?.id else { return }
                viewModel.setSelectedAnnotationGradient(paint, inside: inside)
            }
        )
    }

    private func editingGradient(_ editing: Bool) {
        if editing { viewModel.beginGesture() } else { viewModel.endGesture() }
    }

    private func appearance(_ annotation: StudioAnnotation) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            styleChips(annotation)
            let colors = StudioAnnotationGeometry.effectiveColors(annotation)
            SwatchColorPicker(
                label: annotation.kind == StudioAnnotationKind.arrow ? "Color" : "Fill",
                color: Binding(get: { Self.color(colors.fill) }, set: { viewModel.setSelectedAnnotationFill($0) }),
                supportsOpacity: false,
                gradient: gradientBinding(annotation), onGradientEditing: editingGradient,
                colorName: Self.styleName(colors.fill),
                onClosed: { viewModel.endAnnotationColorChoice() }
            )
            if annotation.kind == StudioAnnotationKind.text {
                slider("Fill opacity", annotation.resolvedFillOpacity, 0...1) {
                    viewModel.setSelectedAnnotationFillOpacity($0)
                }
                .help("How see-through the box behind the text is. The text stays solid.")
            }
            if annotation.kind != StudioAnnotationKind.arrow {
                SwatchColorPicker(
                    label: "Text color",
                    color: Binding(get: { Self.color(colors.text) }, set: { viewModel.setSelectedAnnotationTextColor($0) }),
                    supportsOpacity: false,
                    colorName: Self.styleName(colors.text),
                    onClosed: { viewModel.endAnnotationColorChoice() }
                )
            }
            slider("Size", annotation.scale, StudioAnnotationGeometry.minimumScale...StudioAnnotationGeometry.maximumScale, step: 0.05) {
                viewModel.setSelectedAnnotationScale($0)
            }
        }
    }

    /// Whether a text box has a pointer to what it is about, and the shape of its box if so: the
    /// same four choices as the screenshot editor's "Callout style".
    private func calloutStyle(_ annotation: StudioAnnotation) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text("Callout style")
                .font(.caption.weight(.semibold))
                .foregroundStyle(.secondary)
            Picker("Callout style", selection: Binding(
                get: { StudioCalloutStyle(kind: annotation.kind, shape: annotation.calloutShape) },
                set: { viewModel.setSelectedAnnotationCalloutStyle($0) }
            )) {
                ForEach(StudioCalloutStyle.allCases) { style in
                    Image(systemName: style == .plain ? "textformat" : style.shape.symbolName)
                        .accessibilityLabel(style.label)
                        .help(style == .plain ? "No callout" : style.label)
                        .tag(style)
                }
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            .accessibilityLabel("Callout style")
            .help("A callout has a pointer from its box to what it is about. Rectangle, oval and thought are the shapes of its box.")
        }
    }

    /// A mouse pointer: which one, how large, its colors, how see-through it is, and its shadow.
    private func pointerAppearance(_ annotation: StudioAnnotation) -> some View {
        let colors = StudioAnnotationGeometry.effectiveColors(annotation)
        return VStack(alignment: .leading, spacing: 10) {
            Picker("Pointer", selection: Binding(
                get: { annotation.pointerStyle },
                set: { viewModel.setSelectedAnnotationPointerStyle($0) }
            )) {
                ForEach(PointerAnnotationStyle.allCases) { style in
                    Text(style.label).tag(style)
                }
            }
            .pickerStyle(.segmented)
            .accessibilityLabel("Pointer style")
            slider("Size", annotation.scale, StudioAnnotationGeometry.minimumScale...StudioAnnotationGeometry.maximumScale, step: 0.05, accessibilityTitle: "Pointer size") {
                viewModel.setSelectedAnnotationScale($0)
            }
            SwatchColorPicker(
                label: "Fill",
                color: Binding(get: { Self.color(colors.fill) }, set: { viewModel.setSelectedAnnotationFill($0) }),
                supportsOpacity: false,
                colorName: Self.styleName(colors.fill),
                onClosed: { viewModel.endAnnotationColorChoice() }
            )
            SwatchColorPicker(
                label: "Outline",
                color: Binding(get: { Self.color(colors.text) }, set: { viewModel.setSelectedAnnotationTextColor($0) }),
                supportsOpacity: false,
                colorName: Self.styleName(colors.text),
                onClosed: { viewModel.endAnnotationColorChoice() }
            )
            slider("Opacity", annotation.resolvedFillOpacity, 0...1, accessibilityTitle: "Pointer opacity") {
                viewModel.setSelectedAnnotationFillOpacity($0)
            }
            Toggle("Shadow", isOn: Binding(get: { annotation.shadow }, set: { viewModel.setSelectedAnnotationShadow($0) }))
                .help("A soft shadow under the pointer")
                .accessibilityLabel("Pointer shadow")
        }
    }

    /// A line: its color, how thick and how see-through it is.
    private func lineAppearance(_ annotation: StudioAnnotation) -> some View {
        let colors = StudioAnnotationGeometry.effectiveColors(annotation)
        return VStack(alignment: .leading, spacing: 10) {
            styleChips(annotation)
            SwatchColorPicker(
                label: "Color",
                color: Binding(get: { Self.color(colors.fill) }, set: { viewModel.setSelectedAnnotationFill($0) }),
                supportsOpacity: false,
                gradient: gradientBinding(annotation), onGradientEditing: editingGradient,
                colorName: Self.styleName(colors.fill),
                onClosed: { viewModel.endAnnotationColorChoice() }
            )
            slider("Thickness", annotation.scale, StudioAnnotationGeometry.minimumScale...StudioAnnotationGeometry.maximumScale, step: 0.05, accessibilityTitle: "Line thickness") {
                viewModel.setSelectedAnnotationScale($0)
            }
            slider("Opacity", annotation.resolvedFillOpacity, 0...1, accessibilityTitle: "Line opacity") {
                viewModel.setSelectedAnnotationFillOpacity($0)
            }
        }
    }

    /// A rectangle, an ellipse, or another shape: its outline, its own options, and what fills its inside.
    private func shapeAppearance(_ annotation: StudioAnnotation) -> some View {
        let colors = StudioAnnotationGeometry.effectiveColors(annotation)
        let insideFill = annotation.fillGradient?.start ?? StudioAnnotationGeometry.customColor(annotation.shapeFill)
        let isFillable = StudioAnnotationKind.isFillable(annotation.kind)
        let starPoints = Double(ShapeGeometry.clampedStarPoints(annotation.starPoints))
        let starInnerRatio = Double(ShapeGeometry.clampedStarInnerRatio(annotation.starInnerRatio))
        let polygonSides = Double(ShapeGeometry.clampedPolygonSides(annotation.polygonSides))
        let starPointsRange = Double(ShapeGeometry.starPointsRange.lowerBound)...Double(ShapeGeometry.starPointsRange.upperBound)
        let pointinessRange = (1 - Double(ShapeGeometry.starInnerRatioRange.upperBound))...(1 - Double(ShapeGeometry.starInnerRatioRange.lowerBound))
        let polygonSidesRange = Double(ShapeGeometry.polygonSidesRange.lowerBound)...Double(ShapeGeometry.polygonSidesRange.upperBound)
        return VStack(alignment: .leading, spacing: 10) {
            styleChips(annotation)
            SwatchColorPicker(
                label: isFillable ? "Outline" : "Color",
                color: Binding(get: { Self.color(colors.fill) }, set: { viewModel.setSelectedAnnotationFill($0) }),
                supportsOpacity: false,
                gradient: gradientBinding(annotation), onGradientEditing: editingGradient,
                colorName: Self.styleName(colors.fill),
                onClosed: { viewModel.endAnnotationColorChoice() }
            )
            slider("Thickness", annotation.scale, StudioAnnotationGeometry.minimumScale...StudioAnnotationGeometry.maximumScale, step: 0.05, accessibilityTitle: "Outline thickness") {
                viewModel.setSelectedAnnotationScale($0)
            }
            if annotation.kind == StudioAnnotationKind.star {
                slider("Points", starPoints, starPointsRange, step: 1, accessibilityTitle: "Star points", valueText: "\(Int(starPoints))") {
                    viewModel.setSelectedAnnotationStarPoints($0)
                }
                slider("Pointiness", 1 - starInnerRatio, pointinessRange, step: 0.05, accessibilityTitle: "Star pointiness") {
                    viewModel.setSelectedAnnotationStarInnerRatio(1 - $0)
                }
            }
            if annotation.kind == StudioAnnotationKind.polygon {
                slider("Sides", polygonSides, polygonSidesRange, step: 1, accessibilityTitle: "Polygon sides", valueText: "\(Int(polygonSides))") {
                    viewModel.setSelectedAnnotationPolygonSides($0)
                }
            }
            if isFillable {
                Toggle("Fill", isOn: Binding(
                    get: { insideFill != nil },
                    set: { isOn in
                        viewModel.setSelectedAnnotationShapeFill(isOn ? Self.color(colors.fill) : nil)
                        viewModel.endAnnotationColorChoice()
                    }
                ))
                .help("Fill the inside of this shape with a see-through color")
                .accessibilityLabel("Fill inside")
            }
            if isFillable, let insideFill {
                SwatchColorPicker(
                    label: "Fill color",
                    color: Binding(get: { Self.color(insideFill) }, set: { viewModel.setSelectedAnnotationShapeFill($0) }),
                    supportsOpacity: false,
                    gradient: gradientBinding(annotation, inside: true), onGradientEditing: editingGradient,
                    colorName: Self.styleName(insideFill),
                    onClosed: { viewModel.endAnnotationColorChoice() }
                )
                slider("Fill opacity", annotation.shapeFillOpacity, 0...1) {
                    viewModel.setSelectedAnnotationShapeFillOpacity($0)
                }
            }
            if annotation.kind == StudioAnnotationKind.rectangle {
                slider("Corner radius", annotation.cornerRadius, 0...StudioAnnotationGeometry.maximumCornerRadius, step: 0.005) {
                    viewModel.setSelectedAnnotationCornerRadius($0)
                }
            }
        }
    }

    static let redactionNote = "Only Solid reliably hides text. Blur and Pixelate can leave large or bold text readable."

    /// A redaction: how it hides what is under it, and how strongly.
    private func redactAppearance(_ annotation: StudioAnnotation) -> some View {
        let colors = StudioAnnotationGeometry.effectiveColors(annotation)
        return VStack(alignment: .leading, spacing: 10) {
            VStack(alignment: .leading, spacing: 4) {
                Text("Style").accessibilityHidden(true)
                Picker("Redaction style", selection: Binding(get: { annotation.redactStyle }, set: { viewModel.setSelectedAnnotationRedactStyle($0) })) {
                    Text("Blur").tag(StudioRedactStyle.blur)
                    Text("Pixelate").tag(StudioRedactStyle.pixelate)
                    Text("Solid").tag(StudioRedactStyle.solid)
                }
                .labelsHidden()
                .pickerStyle(.segmented)
                .help("How the redaction hides what is under it")
            }
            if annotation.redactStyle == .solid {
                SwatchColorPicker(
                    label: "Color",
                    color: Binding(get: { Self.color(colors.fill) }, set: { viewModel.setSelectedAnnotationFill($0) }),
                    supportsOpacity: false,
                    colorName: Self.styleName(colors.fill),
                    onClosed: { viewModel.endAnnotationColorChoice() }
                )
            } else {
                VStack(alignment: .leading, spacing: 4) {
                    Text("Strength").accessibilityHidden(true)
                    Picker("Redaction strength", selection: Binding(get: { annotation.redactLevel }, set: { viewModel.setSelectedAnnotationRedactLevel($0) })) {
                        Text("Light").tag(StudioRedactLevel.light)
                        Text("Medium").tag(StudioRedactLevel.medium)
                        Text("Heavy").tag(StudioRedactLevel.heavy)
                    }
                    .labelsHidden()
                    .pickerStyle(.segmented)
                    .help("How strongly the redaction hides what is under it")
                }
            }
            note(Self.redactionNote)
        }
    }

    private func lensAppearance(_ annotation: StudioAnnotation) -> some View {
        let zoom = Double(annotation.lens.zoom)
        return VStack(alignment: .leading, spacing: 10) {
            slider("Zoom", zoom, 1...5, step: 0.1, accessibilityTitle: "Lens zoom", valueText: StudioEditorModel.zoomScaleText(zoom)) {
                viewModel.setSelectedAnnotationLens(zoom: $0)
            }
            slider("Size", annotation.lensDiameter, StudioAnnotation.minimumLensDiameter...1,
                   accessibilityTitle: "Lens diameter as a percentage of the shorter frame side") {
                viewModel.setSelectedAnnotationLens(diameter: $0)
            }
            note("Size is a share of the shorter frame side. Lenses sit below other annotations.")
            Toggle("Glass optics", isOn: Binding(get: { annotation.lens.glassOptics },
                                                 set: { viewModel.setSelectedAnnotationLens(glassOptics: $0) }))
                .toggleStyle(.switch)
                .help("Bend light at the rim. Turn off for a plain lens.")
        }
    }

    /// An emoji: which one, how large, and whether it has a shadow. It is drawn in its own colors.
    private func emojiAppearance(_ annotation: StudioAnnotation) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            Text("Emoji")
                .font(.caption.weight(.semibold))
                .foregroundStyle(.secondary)
            LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 4), count: 8), spacing: 4) {
                ForEach(StudioEditorModel.emojiChoices, id: \.emoji) { choice in
                    emojiButton(choice.emoji, name: choice.name, isSelected: annotation.text == choice.emoji)
                }
            }
            .accessibilityElement(children: .contain)
            .accessibilityLabel("Emoji")
            HStack(spacing: 8) {
                // A field of its own for each annotation, as with text.
                TextField("Type or paste an emoji", text: textBinding)
                    .id(viewModel.selectedAnnotationIndex)
                    .textFieldStyle(.roundedBorder)
                    .focused($isEmojiFocused)
                    .accessibilityLabel("Emoji text")
                    .help("Type or paste any emoji")
                    .onChange(of: isEmojiFocused) { _, isFocused in
                        if !isFocused { viewModel.endAnnotationTyping() }
                    }
                Button("More Emoji…") {
                    // The Character Viewer types into the focused field.
                    isEmojiFocused = true
                    DispatchQueue.main.async {
                        NSApp.orderFrontCharacterPalette(nil)
                    }
                }
                .help("Choose any emoji from the Character Viewer")
            }
            slider("Size", annotation.scale, StudioAnnotationGeometry.minimumScale...StudioAnnotationGeometry.maximumScale, step: 0.05, accessibilityTitle: "Emoji size") {
                viewModel.setSelectedAnnotationScale($0)
            }
            Toggle("Shadow", isOn: Binding(get: { annotation.shadow }, set: { viewModel.setSelectedAnnotationShadow($0) }))
                .help("A soft shadow under the emoji")
                .accessibilityLabel("Emoji shadow")
        }
    }

    private func emojiButton(_ emoji: String, name: String, isSelected: Bool) -> some View {
        Button {
            viewModel.setSelectedAnnotationEmoji(emoji)
        } label: {
            Text(emoji)
                .font(.system(size: 17))
                .frame(maxWidth: .infinity, minHeight: 30, maxHeight: 30)
                .background(isSelected ? Color.accentColor.opacity(0.22) : Color.primary.opacity(0.04), in: RoundedRectangle(cornerRadius: 6))
                .overlay {
                    RoundedRectangle(cornerRadius: 6)
                        .strokeBorder(isSelected ? Color.accentColor : Color.clear, lineWidth: 1.5)
                }
                .contentShape(RoundedRectangle(cornerRadius: 6))
        }
        .buttonStyle(.plain)
        .help(name)
        .accessibilityLabel(name)
        .accessibilityValue(isSelected ? "Selected" : "Not selected")
    }

    /// The width and height of an area, for changing it without dragging.
    private func areaSize(_ annotation: StudioAnnotation) -> some View {
        StudioInspectorSection(title: "Size") {
            if StudioAnnotationKind.isMedia(annotation.kind), let aspectRatio = viewModel.selectedImageNormalizedHeightPerWidth {
                let noun = annotation.kind == StudioAnnotationKind.video ? "video" : "image"
                let maximumWidth = StudioEditorModel.mediaWidthMaximum(aspectRatio)
                slider("Width", annotation.width, StudioEditorModel.minimumAreaSize...maximumWidth, accessibilityTitle: "\(noun.capitalized) overlay width") {
                    viewModel.setSelectedImageWidth($0)
                }
                Text("Height stays proportional to the \(noun).")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            } else {
                slider("Width", annotation.width, StudioEditorModel.minimumAreaSize...1, accessibilityTitle: "Area width") {
                    viewModel.setSelectedAnnotationSize(width: $0, height: annotation.height)
                }
                slider("Height", annotation.height, StudioEditorModel.minimumAreaSize...1, accessibilityTitle: "Area height") {
                    viewModel.setSelectedAnnotationSize(width: annotation.width, height: $0)
                }
            }
        }
    }

    private func imageAppearance(_ annotation: StudioAnnotation) -> some View {
        let noun = annotation.kind == StudioAnnotationKind.video ? "Video" : "Image"
        return StudioInspectorSection(title: noun) {
            slider("Opacity", annotation.mediaOpacity, 0...1, accessibilityTitle: "\(noun) overlay opacity") {
                viewModel.setSelectedAnnotationMediaOpacity($0)
            }
            slider("Corner radius", annotation.cornerRadius, 0...StudioAnnotationGeometry.maximumCornerRadius, accessibilityTitle: "\(noun) overlay corner radius") {
                viewModel.setSelectedAnnotationCornerRadius($0)
            }
            Toggle("Drop shadow", isOn: Binding(
                get: { annotation.shadow },
                set: { viewModel.setSelectedAnnotationShadow($0) }
            ))
            .toggleStyle(.switch)
        }
    }

    /// Where a muted video starts in its file, and what it does when it ends (section 6.10).
    private func videoPlayback(_ annotation: StudioAnnotation) -> some View {
        StudioInspectorSection(title: "Playback") {
            if let duration = viewModel.selectedVideoDuration {
                let latest = max(0, duration - StudioEditorModel.minimumAnnotationDuration)
                slider("Start in video", min(annotation.mediaStart, latest), 0...max(latest, 0.01), step: 0.1,
                       accessibilityTitle: "Video start in file", valueText: StudioEditorModel.formattedTime(annotation.mediaStart)) {
                    viewModel.setSelectedAnnotationMediaStart($0)
                }
                .disabled(latest <= 0)
            }
            VStack(alignment: .leading, spacing: 4) {
                Text("When the video ends")
                    .font(.caption.weight(.semibold))
                    .foregroundStyle(.secondary)
                Picker("When the video ends", selection: Binding(
                    get: { annotation.mediaLoop },
                    set: { viewModel.setSelectedAnnotationMediaLoop($0) }
                )) {
                    Text("Hold last frame").tag(false)
                    Text("Loop").tag(true)
                }
                .pickerStyle(.segmented)
                .labelsHidden()
                .accessibilityLabel("When the video ends")
                .help("Hold the last frame, or play again from the start point, until the overlay ends")
            }
            Text("Video overlays play without sound.")
                .font(.caption)
                .foregroundStyle(.secondary)
        }
    }

    /// The looks to start from, each showing what it gives. Choosing one takes back chosen colors.
    private func styleChips(_ annotation: StudioAnnotation) -> some View {
        let isCustom = annotation.strokeGradient != nil || StudioAnnotationGeometry.customColor(annotation.fill) != nil
            || StudioAnnotationGeometry.customColor(annotation.textColor) != nil
        return VStack(alignment: .leading, spacing: 6) {
            HStack {
                Text("Style")
                    .font(.caption.weight(.semibold))
                    .foregroundStyle(.secondary)
                Spacer()
                if isCustom {
                    Text("Custom")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
            }
            Grid(horizontalSpacing: 6, verticalSpacing: 6) {
                ForEach(0..<(annotation.kind == StudioAnnotationKind.redact ? 1 : 2), id: \.self) { row in
                    GridRow {
                        ForEach(StudioAnnotationStyle.allCases.dropFirst(row * 5).prefix(5), id: \.self) { style in
                            styleChip(style, kind: annotation.kind, isSelected: !isCustom && annotation.style == style)
                        }
                    }
                }
            }
        }
    }

    private func styleChip(_ style: StudioAnnotationStyle, kind: String, isSelected: Bool) -> some View {
        let colors = StudioAnnotationGeometry.colors(style)
        let name = style.rawValue.capitalized + (style.gradientEnd != nil ? " gradient" : style.outline != nil ? " outline" : "")
        return Button {
            viewModel.setSelectedAnnotationStyle(style)
        } label: {
            ZStack {
                RoundedRectangle(cornerRadius: 6).fill(LinearGradient(
                    colors: [Self.color(colors.fill), Self.color(style.gradientEnd ?? colors.fill)],
                    startPoint: .topLeading, endPoint: .bottomTrailing
                ))
                if let outline = style.outline {
                    RoundedRectangle(cornerRadius: 6).strokeBorder(Self.color(outline), lineWidth: 4)
                }
                if kind == StudioAnnotationKind.arrow || kind == StudioAnnotationKind.line || StudioAnnotationKind.isShape(kind) {
                    Image(systemName: kind == StudioAnnotationKind.arrow ? "arrow.up.right" : (kind == StudioAnnotationKind.line ? "line.diagonal" : StudioAnnotationLane.symbol(for: kind)))
                        .font(.system(size: 11, weight: .bold))
                        .foregroundStyle(Self.color(colors.text))
                } else {
                    Text("Aa")
                        .font(.system(size: 12, weight: .semibold))
                        .foregroundStyle(Self.color(colors.text))
                }
            }
            .frame(maxWidth: .infinity, minHeight: 28, maxHeight: 28)
            .overlay {
                RoundedRectangle(cornerRadius: 6)
                    .strokeBorder(isSelected ? Color.accentColor : Color.primary.opacity(0.18), lineWidth: isSelected ? 2 : 1)
            }
            .contentShape(RoundedRectangle(cornerRadius: 6))
        }
        .buttonStyle(.plain)
        .help("\(name) style")
        .accessibilityLabel("\(name) style")
        .accessibilityValue(isSelected ? "Selected" : "Not selected")
    }

    /// What most annotations never need: dragging on the preview does the same as Position, and the
    /// lane the same as Timing. These are also how the keyboard does both.
    private func advanced(_ annotation: StudioAnnotation, isKnown: Bool) -> some View {
        DisclosureGroup("Advanced", isExpanded: $isAdvancedExpanded) {
            VStack(alignment: .leading, spacing: 12) {
                if isKnown {
                    Picker("Attach to", selection: Binding(get: { annotation.attach }, set: { viewModel.setSelectedAnnotationAttach($0) })) {
                        Text("Screen").tag(StudioAnnotationAttach.screen)
                        Text("Frame").tag(StudioAnnotationAttach.frame)
                    }
                    .pickerStyle(.segmented)
                    .help("Screen follows zooms and crops. Frame stays in one place in the video.")
                    position(annotation)
                }
                timing(annotation)
            }
            .padding(.top, 8)
        }
    }

    private func position(_ annotation: StudioAnnotation) -> some View {
        StudioInspectorSection(title: "Position") {
            slider("Horizontal", annotation.x, 0...1) { viewModel.setSelectedAnnotationPoint(x: $0, y: annotation.y) }
            slider("Vertical", annotation.y, 0...1) { viewModel.setSelectedAnnotationPoint(x: annotation.x, y: $0) }
            if annotation.kind == StudioAnnotationKind.arrow || annotation.kind == StudioAnnotationKind.line || annotation.kind == StudioAnnotationKind.callout {
                let name = annotation.kind == StudioAnnotationKind.callout ? "Box" : (annotation.kind == StudioAnnotationKind.line ? "Other end" : "Tail")
                slider("\(name) horizontal", annotation.offsetX, -1...1) { viewModel.setSelectedAnnotationOffset(x: $0, y: annotation.offsetY) }
                slider("\(name) vertical", annotation.offsetY, -1...1) { viewModel.setSelectedAnnotationOffset(x: annotation.offsetX, y: $0) }
            }
        }
    }

    private func slider(
        _ title: String,
        _ value: Double,
        _ range: ClosedRange<Double>,
        step: Double = 0.01,
        accessibilityTitle: String? = nil,
        valueText: String? = nil,
        _ onChange: @escaping (Double) -> Void
    ) -> some View {
        StudioSliderRow(
            title: title,
            accessibilityTitle: accessibilityTitle,
            value: value,
            range: range,
            step: step,
            valueText: valueText ?? "\(Int((value * 100).rounded()))%",
            onChange: onChange,
            onEditingChanged: { isEditing in
                if isEditing {
                    viewModel.beginGesture()
                } else {
                    viewModel.endGesture()
                }
            }
        )
    }

    private func timing(_ annotation: StudioAnnotation) -> some View {
        StudioInspectorSection(title: "Timing") {
            timeRow(
                title: "Start",
                time: annotation.start,
                nudge: { viewModel.nudgeSelectedAnnotationStart(by: $0) },
                setAtPlayhead: { viewModel.setSelectedAnnotationStartAtPlayhead() }
            )
            timeRow(
                title: "End",
                time: annotation.end,
                nudge: { viewModel.nudgeSelectedAnnotationEnd(by: $0) },
                setAtPlayhead: { viewModel.setSelectedAnnotationEndAtPlayhead() }
            )
        }
    }

    /// How the annotation fades in from its start and out to its end (section 6.10). A redaction
    /// never fades, so it has none. Paused, the selected annotation is drawn in full to edit it.
    private func fades(_ annotation: StudioAnnotation) -> some View {
        StudioInspectorSection(title: "Fade") {
            fadeRow("Fade in", seconds: annotation.fadeIn, startingLength: viewModel.newAnnotationFadeIn,
                    help: "Fade this annotation in from its start") {
                viewModel.setSelectedAnnotationFadeIn($0)
            }
            fadeRow("Fade out", seconds: annotation.fadeOut, startingLength: viewModel.newAnnotationFadeOut,
                    help: "Fade this annotation out to its end") {
                viewModel.setSelectedAnnotationFadeOut($0)
            }
            if annotation.fadeIn > 0 || annotation.fadeOut > 0 {
                note("Fades play in the video. While paused, the selected annotation shows in full.")
            }
        }
    }

    /// A switch for one fade and, while it is on, a slider for its length. The switch is one edit;
    /// a drag on the slider is one undo step.
    @ViewBuilder
    private func fadeRow(
        _ title: String,
        seconds: Double,
        startingLength: Double,
        help: String,
        _ apply: @escaping (Double) -> Void
    ) -> some View {
        let length = StudioAnnotationFade.clamped(seconds)
        Toggle(title, isOn: Binding(
            get: { length > 0 },
            set: { apply($0 ? startingLength : 0) }
        ))
        .toggleStyle(.switch)
        .help(help)
        if length > 0 {
            StudioSliderRow(
                title: "\(title) length",
                value: length,
                range: StudioAnnotationFade.minimumSetting...StudioAnnotationFade.maximum,
                step: StudioAnnotationFade.step,
                valueText: StudioAnnotationFade.lengthText(length),
                accessibilityValueText: StudioEditorModel.secondsText(length),
                onChange: apply,
                onEditingChanged: { isEditing in
                    if isEditing {
                        viewModel.beginGesture()
                    } else {
                        viewModel.endGesture()
                    }
                }
            )
        }
    }

    private func timeRow(title: String, time: Double, nudge: @escaping (Double) -> Void, setAtPlayhead: @escaping () -> Void) -> some View {
        HStack(spacing: 8) {
            Text(title)
            Spacer()
            Text(StudioEditorModel.secondsText(time))
                .font(.caption.monospacedDigit())
                .foregroundStyle(.secondary)
            Stepper("", onIncrement: { nudge(0.1) }, onDecrement: { nudge(-0.1) })
                .labelsHidden()
                .accessibilityLabel("Annotation \(title.lowercased())")
                .accessibilityValue(StudioEditorModel.secondsText(time))
            Button("At Playhead", action: setAtPlayhead)
                .controlSize(.small)
                .help("\(title) this annotation at the playhead")
                .accessibilityLabel("\(title) annotation at playhead")
        }
    }

    private var selectionTitle: String {
        if let index = viewModel.selectedAnnotationIndex, viewModel.selectedAnnotation != nil {
            return StudioEditorModel.annotationPositionText(index: index, count: viewModel.annotations.count)
        }
        switch viewModel.annotations.count {
        case 0: return "No annotations yet"
        case 1: return "1 annotation"
        default: return "\(viewModel.annotations.count) annotations"
        }
    }

    /// The style a color comes from, as the pickers call it. Nil for one chosen by hand.
    private static func styleName(_ hex: String) -> String? {
        StudioAnnotationStyle.allCases.first { StudioAnnotationGeometry.colors($0).fill == hex }?.rawValue.capitalized
    }

    /// `#RRGGBB` as sRGB, which is what the format says it is, so a picker shows what is drawn.
    static func color(_ hex: String) -> Color {
        guard let value = Int(hex.dropFirst(), radix: 16) else { return .clear }
        return Color(
            .sRGB,
            red: Double((value >> 16) & 0xFF) / 255,
            green: Double((value >> 8) & 0xFF) / 255,
            blue: Double(value & 0xFF) / 255,
            opacity: 1
        )
    }
}

/// One of the tools at the top of the Annotate panel, in the look of the screenshot editor's.
private struct StudioAnnotationToolTile: View {
    let title: String
    let name: String
    let help: String
    let symbol: String
    let action: () -> Void

    @State private var isHovering = false
    @Environment(\.isEnabled) private var isEnabled

    var body: some View {
        Button(action: action) {
            VStack(spacing: 4) {
                Image(systemName: symbol)
                    .font(.system(size: 15, weight: .medium))
                Text(title)
                    .font(.caption)
                    .lineLimit(1)
            }
            .frame(maxWidth: .infinity, minHeight: 50)
            .background(isHovering && isEnabled ? Color.accentColor.opacity(0.2) : Color.primary.opacity(0.06), in: RoundedRectangle(cornerRadius: 8))
            .overlay(RoundedRectangle(cornerRadius: 8).strokeBorder(Color.primary.opacity(0.08)))
            .contentShape(RoundedRectangle(cornerRadius: 8))
        }
        .buttonStyle(.plain)
        .onHover { isHovering = $0 }
        .accessibilityLabel(name)
        .help(help)
    }
}

/// The single tile for text and callouts, each added at the playhead. T and C still add them.
private struct StudioAnnotationTextTile: View {
    let add: (String) -> Void

    @State private var isChoosing = false

    var body: some View {
        StudioAnnotationToolTile(title: "Text", name: "Add text", help: "Add text (T) or a callout (C) at the playhead", symbol: StudioSymbol.addText) {
            isChoosing.toggle()
        }
        .popover(isPresented: $isChoosing, arrowEdge: .bottom) {
            VStack(alignment: .leading, spacing: 2) {
                choice("Add text", symbol: StudioSymbol.addText, help: "Add text at the playhead (T)", kind: StudioAnnotationKind.text)
                choice("Add callout", symbol: StudioSymbol.addCallout, help: "Add a callout at the playhead (C)", kind: StudioAnnotationKind.callout)
            }
            .padding(8)
            .frame(minWidth: 160)
        }
    }

    private func choice(_ title: String, symbol: String, help: String, kind: String) -> some View {
        Button {
            isChoosing = false
            add(kind)
        } label: {
            Label(title, systemImage: symbol)
                .frame(maxWidth: .infinity, alignment: .leading)
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .padding(.horizontal, 8)
        .padding(.vertical, 4)
        .help(help)
        .accessibilityLabel(title)
    }
}

/// The single tile for the mouse pointers: an arrow, a hand, or a text cursor.
private struct StudioAnnotationPointerTile: View {
    let add: (PointerAnnotationStyle) -> Void

    @State private var isChoosing = false

    var body: some View {
        StudioAnnotationToolTile(title: "Pointer", name: "Add mouse pointer", help: "Add a mouse pointer at the playhead", symbol: "cursorarrow") {
            isChoosing.toggle()
        }
        .popover(isPresented: $isChoosing, arrowEdge: .bottom) {
            VStack(alignment: .leading, spacing: 2) {
                ForEach(PointerAnnotationStyle.allCases) { style in
                    Button {
                        isChoosing = false
                        add(style)
                    } label: {
                        Label(style.label, systemImage: Self.symbol(style))
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .padding(.horizontal, 8)
                    .padding(.vertical, 4)
                    .help("Add a \(style.label.lowercased()) pointer at the playhead")
                    .accessibilityLabel("Add \(style.label.lowercased()) pointer")
                }
            }
            .padding(8)
            .frame(minWidth: 160)
        }
    }

    static func symbol(_ style: PointerAnnotationStyle) -> String {
        switch style {
        case .arrow: return "cursorarrow"
        case .hand: return "hand.point.up.left"
        case .text: return "character.cursor.ibeam"
        }
    }
}

/// The single tile for every shape, each added at the playhead. H and E still add a rectangle and an ellipse.
private struct StudioAnnotationShapeTile: View {
    let add: (String) -> Void

    @State private var isChoosing = false

    var body: some View {
        StudioAnnotationToolTile(title: "Shapes", name: "Add shape", help: "Add a rectangle (H), an ellipse (E), a star, or another shape at the playhead", symbol: "star") {
            isChoosing.toggle()
        }
        .popover(isPresented: $isChoosing, arrowEdge: .bottom) {
            VStack(alignment: .leading, spacing: 2) {
                ForEach(ShapeKind.allCases) { kind in
                    shapeButton(kind)
                }
            }
            .padding(8)
            .frame(minWidth: 160)
        }
    }

    private func shapeButton(_ kind: ShapeKind) -> some View {
        Button {
            isChoosing = false
            add(kind.rawValue)
        } label: {
            Label(kind.label, systemImage: kind.symbolName)
                .frame(maxWidth: .infinity, alignment: .leading)
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .padding(.horizontal, 8)
        .padding(.vertical, 4)
        .help(shortcutHelp(for: kind))
        .accessibilityLabel("Add \(kind.label.lowercased())")
    }

    private func shortcutHelp(for kind: ShapeKind) -> String {
        switch kind {
        case .rectangle: return "Add a rectangle at the playhead (H)"
        case .ellipse: return "Add an ellipse at the playhead (E)"
        case .star, .triangle, .diamond, .polygon, .heart, .checkmark, .xmark:
            return "Add \(kind.label.lowercased()) at the playhead"
        }
    }
}

// MARK: - Annotations on the preview

/// One annotation on the picture, in canvas pixels, for a pointer to take hold of.
struct StudioAnnotationHandle: Equatable, Identifiable {
    var index: Int
    var kind: String
    /// What an arrow or a callout points at, or the center of a text box.
    var tip: StudioAnnotationPoint
    var tail: StudioAnnotationPoint?
    var stroke: Double = 0
    var box: StudioRect?
    var radius: Double = 0
    /// Where a rectangle, an ellipse, or a redaction is on the canvas.
    var area: StudioRect?
    var rotation: Double = 0
    /// The shape of a callout's box, which is what can be taken hold of: an oval callout by its ellipse.
    var calloutShape: CalloutShape = .rectangle
    var arrowBend: Double = 0

    var curveControl: StudioAnnotationPoint {
        let point = ArrowGeometry.control(start: (tail ?? tip).point, end: tip.point, bend: CGFloat(arrowBend))
        return StudioAnnotationPoint(x: point.x, y: point.y)
    }

    var selectionBounds: StudioRect {
        if let area { return area }
        if let box { return box }
        let end = tail ?? tip
        let reach = max(stroke * 3, 8)
        if arrowBend != 0 {
            let bounds = StudioAnnotationGeometry.arrowBounds(tail: end, tip: tip, bend: arrowBend).insetBy(dx: -reach, dy: -reach)
            return StudioRect(x: bounds.minX, y: bounds.minY, width: bounds.width, height: bounds.height)
        }
        return StudioRect(x: min(tip.x, end.x) - reach, y: min(tip.y, end.y) - reach,
                          width: abs(tip.x - end.x) + 2 * reach, height: abs(tip.y - end.y) + 2 * reach)
    }

    func rotated(_ point: StudioAnnotationPoint) -> StudioAnnotationPoint {
        StudioAnnotationGeometry.rotate(point, around: tip, degrees: rotation)
    }

    var id: Int { index }
}

/// Over the preview: pressing an annotation selects it and dragging moves it. The selected one
/// shows its handles. The sliders under Advanced do the same without a pointer, so VoiceOver is not
/// shown any of this, as it isn't shown the handle over the camera.
struct StudioAnnotationPreviewLayer: View {
    @ObservedObject var viewModel: StudioViewModel
    @ObservedObject var editorState: StudioEditorState
    let geometry: StudioEditorCanvasGeometry
    let canvasSize: CGSize
    let space: String

    @State private var drag: Drag?
    @State private var guides = Guides()

    private struct Drag {
        var index: Int
        var start: StudioAnnotation
        var drawnBoxCenter: StudioAnnotationPoint?
        var anchor: StudioAnnotationPoint
        var gripPoint: StudioAnnotationPoint?
        var isMoving = false
    }

    private struct Guides {
        var vertical = false
        var horizontal = false
    }

    private static let handleSize: CGFloat = 12
    private static let shortestHitWidth: CGFloat = 14

    var body: some View {
        let handles = viewModel.annotationHandles(canvasSize: canvasSize)
        ZStack(alignment: .topLeading) {
            ForEach(handles) { handle in
                hitArea(handle)
            }
            if let selected = handles.first(where: { $0.index == viewModel.selectedAnnotationIndex }) {
                selection(selected)
            }
            guideLines
        }
        .frame(width: geometry.viewSize.width, height: geometry.viewSize.height, alignment: .topLeading)
        .accessibilityHidden(true)
        // A handle can go during a drag: Space and the arrow keys still move the playhead. A gesture
        // whose view has gone never ends, so what it opened is closed here.
        .onChange(of: handles.map(\.index)) { _, indices in
            if let drag, !indices.contains(drag.index) { endDrag() }
        }
        .onDisappear { endDrag() }
    }

    private func endDrag() {
        guard drag != nil else { return }
        if drag?.isMoving == true { viewModel.endGesture() }
        drag = nil
        guides = Guides()
        viewModel.setPreviewPressed(false)
    }

    private func view(_ point: StudioAnnotationPoint) -> CGPoint {
        geometry.viewPoint(fromCanvasPoint: CGPoint(x: point.x, y: point.y))
    }

    /// Everything but the handles of the selected one: the shaft of an arrow or a whole box.
    @ViewBuilder
    private func hitArea(_ handle: StudioAnnotationHandle) -> some View {
        if let tail = handle.tail {
            let scale = max(geometry.canvasPixelsPerViewPoint, 0.0001)
            let width = max(Self.shortestHitWidth, CGFloat(handle.stroke * 3 / scale))
            let line = Path { path in
                path.move(to: view(handle.rotated(tail)))
                path.addQuadCurve(to: view(handle.tip), control: view(handle.rotated(handle.curveControl)))
            }.strokedPath(StrokeStyle(lineWidth: width, lineCap: .round))
            Color.clear
                .contentShape(line)
                .pointerStyle(.grabIdle)
                .gesture(dragGesture(handle, part: .body))
        } else {
            Color.clear
                .contentShape(hitPath(handle))
                .pointerStyle(.grabIdle)
                .gesture(dragGesture(handle, part: handle.area == nil ? .box : .area))
        }
    }

    /// What a press takes hold of: the selection, or for an oval callout its ellipse.
    private func hitPath(_ handle: StudioAnnotationHandle) -> Path {
        guard handle.kind == StudioAnnotationKind.callout, handle.calloutShape == .oval, let box = handle.box else {
            return selectionPath(handle)
        }
        let steps = 72
        return Path { path in
            for step in 0..<steps {
                let angle = 2 * Double.pi * Double(step) / Double(steps)
                let point = view(handle.rotated(StudioAnnotationPoint(
                    x: box.x + box.width / 2 + box.width / 2 * cos(angle),
                    y: box.y + box.height / 2 + box.height / 2 * sin(angle)
                )))
                if step == 0 {
                    path.move(to: point)
                } else {
                    path.addLine(to: point)
                }
            }
            path.closeSubpath()
        }
    }

    private func selectionPath(_ handle: StudioAnnotationHandle) -> Path {
        let rect = handle.selectionBounds
        if handle.kind == StudioAnnotationKind.magnify {
            let origin = view(StudioAnnotationPoint(x: rect.x, y: rect.y))
            let side = rect.width / geometry.canvasPixelsPerViewPoint
            return Path(ellipseIn: CGRect(origin: origin, size: CGSize(width: side, height: side)))
        }
        return Path { path in
            path.move(to: view(handle.rotated(StudioAnnotationPoint(x: rect.x, y: rect.y))))
            path.addLine(to: view(handle.rotated(StudioAnnotationPoint(x: rect.maxX, y: rect.y))))
            path.addLine(to: view(handle.rotated(StudioAnnotationPoint(x: rect.maxX, y: rect.maxY))))
            path.addLine(to: view(handle.rotated(StudioAnnotationPoint(x: rect.x, y: rect.maxY))))
            path.closeSubpath()
        }
    }

    @ViewBuilder
    private func selection(_ handle: StudioAnnotationHandle) -> some View {
        selectionPath(handle).stroke(Color.accentColor, lineWidth: 1.5).allowsHitTesting(false)
        if handle.kind == StudioAnnotationKind.magnify {
            let rect = handle.selectionBounds
            let x = rect.maxX <= Double(canvasSize.width) ? rect.maxX : rect.x
            dot(handle, part: .lensRim, at: StudioAnnotationPoint(x: x, y: handle.tip.y))
        } else {
            markupGrips(handle)
        }
    }

    @ViewBuilder
    private func markupGrips(_ handle: StudioAnnotationHandle) -> some View {
        let rect = handle.selectionBounds
        corner(handle, part: .topLeft, at: handle.rotated(StudioAnnotationPoint(x: rect.x, y: rect.y)))
        corner(handle, part: .topRight, at: handle.rotated(StudioAnnotationPoint(x: rect.maxX, y: rect.y)))
        corner(handle, part: .bottomLeft, at: handle.rotated(StudioAnnotationPoint(x: rect.x, y: rect.maxY)))
        corner(handle, part: .bottomRight, at: handle.rotated(StudioAnnotationPoint(x: rect.maxX, y: rect.maxY)))
        let top = handle.rotated(StudioAnnotationPoint(x: rect.x + rect.width / 2, y: rect.y))
        let rotate = handle.rotated(StudioAnnotationPoint(x: rect.x + rect.width / 2, y: rect.y - 28 * geometry.canvasPixelsPerViewPoint))
        Path { path in
            path.move(to: view(top))
            path.addLine(to: view(rotate))
        }.stroke(Color.accentColor, lineWidth: 1.5).allowsHitTesting(false)
        dot(handle, part: .rotate, at: rotate)
        if handle.kind != StudioAnnotationKind.text, handle.kind != StudioAnnotationKind.emoji, handle.kind != StudioAnnotationKind.pointer, handle.area == nil {
            dot(handle, part: .tip, at: handle.tip)
        }
        if let tail = handle.tail {
            dot(handle, part: .tail, at: handle.rotated(tail))
            if handle.kind == StudioAnnotationKind.arrow,
               hypot(handle.tip.x - tail.x, handle.tip.y - tail.y) >= 2 * Self.handleSize * geometry.canvasPixelsPerViewPoint {
                let midpoint = ArrowGeometry.handle(start: tail.point, end: handle.tip.point, bend: CGFloat(handle.arrowBend))
                dot(handle, part: .bend, at: handle.rotated(StudioAnnotationPoint(x: midpoint.x, y: midpoint.y)))
                    .help("Drag to curve the arrow")
            }
        }
    }

    /// A square on a corner of an area, which resizes it with the opposite corner held still.
    private func corner(_ handle: StudioAnnotationHandle, part: StudioAnnotationPart, at point: StudioAnnotationPoint) -> some View {
        let center = view(point)
        let target = Self.handleSize + 10
        let position: FrameResizePosition
        switch part {
        case .topLeft: position = .topLeading
        case .topRight: position = .topTrailing
        case .bottomLeft: position = .bottomLeading
        default: position = .bottomTrailing
        }
        return RoundedRectangle(cornerRadius: 2)
            .fill(Color.white)
            .overlay(RoundedRectangle(cornerRadius: 2).strokeBorder(Color.accentColor, lineWidth: 2))
            .frame(width: Self.handleSize - 2, height: Self.handleSize - 2)
            .shadow(color: .black.opacity(0.35), radius: 2, y: 1)
            .frame(width: target, height: target)
            .contentShape(Rectangle())
            .offset(x: center.x - target / 2, y: center.y - target / 2)
            .pointerStyle(.frameResize(position: position))
            .help(StudioAnnotationKind.isShape(handle.kind) ? "Drag to resize. Hold Shift for a perfect shape." : "Drag to resize")
            .gesture(dragGesture(handle, part: part, gripPoint: point))
    }

    private func dot(_ handle: StudioAnnotationHandle, part: StudioAnnotationPart, at point: StudioAnnotationPoint) -> some View {
        let center = view(point)
        let target = Self.handleSize + 10
        return Circle()
            .fill(part == .bend ? Color.accentColor : .white)
            .overlay(Circle().strokeBorder(part == .bend ? Color.white : .accentColor, lineWidth: 2))
            .frame(width: Self.handleSize, height: Self.handleSize)
            .shadow(color: .black.opacity(0.35), radius: 2, y: 1)
            .frame(width: target, height: target)
            .contentShape(Circle())
            .offset(x: center.x - target / 2, y: center.y - target / 2)
            .pointerStyle(part == .lensRim ? .frameResize(position: .trailing) : .grabIdle)
            .gesture(dragGesture(handle, part: part, gripPoint: part == .rotate || part == .lensRim ? point : nil))
    }

    /// The center lines of the canvas, while what is dragged has settled on one.
    @ViewBuilder
    private var guideLines: some View {
        let canvas = geometry.canvasRectInView
        if guides.vertical {
            Rectangle()
                .fill(Color.accentColor)
                .frame(width: 1, height: CGFloat(canvas.height))
                .offset(x: CGFloat(canvas.x + canvas.width / 2), y: CGFloat(canvas.y))
                .allowsHitTesting(false)
        }
        if guides.horizontal {
            Rectangle()
                .fill(Color.accentColor)
                .frame(width: CGFloat(canvas.width), height: 1)
                .offset(x: CGFloat(canvas.x), y: CGFloat(canvas.y + canvas.height / 2))
                .allowsHitTesting(false)
        }
    }

    /// A press selects. Moving a little further starts a drag, which is one undo step.
    private func dragGesture(_ handle: StudioAnnotationHandle, part: StudioAnnotationPart, gripPoint: StudioAnnotationPoint? = nil) -> some Gesture {
        DragGesture(minimumDistance: 0, coordinateSpace: .named(space))
            .onChanged { value in
                if drag == nil, viewModel.annotations.indices.contains(handle.index) {
                    viewModel.setPreviewPressed(true)
                    viewModel.selectAnnotation(handle.index)
                    drag = Drag(
                        index: handle.index,
                        start: viewModel.annotations[handle.index],
                        drawnBoxCenter: handle.box.map { StudioAnnotationPoint(x: $0.x + $0.width / 2, y: $0.y + $0.height / 2) },
                        anchor: handle.tip,
                        gripPoint: gripPoint
                    )
                }
                guard var current = drag else { return }
                if !current.isMoving {
                    guard hypot(value.translation.width, value.translation.height) >= 2 else { return }
                    current.isMoving = true
                    drag = current
                    viewModel.beginGesture()
                }
                let scale = geometry.canvasPixelsPerViewPoint
                if let gripPoint = current.gripPoint, part == .rotate || !StudioAnnotationKind.isArea(current.start.kind) {
                    viewModel.transformAnnotation(at: current.index, from: current.start, part: part, anchor: current.anchor,
                                                  pressed: gripPoint, current: StudioAnnotationPoint(
                                                    x: gripPoint.x + Double(value.translation.width) * scale,
                                                    y: gripPoint.y + Double(value.translation.height) * scale))
                    guides = Guides()
                    return
                }
                // The geometry turns the pointer's move into the annotation's own frame where it needs to.
                if let move = viewModel.moveAnnotation(
                    at: current.index,
                    from: current.start,
                    part: part,
                    byX: Double(value.translation.width) * scale,
                    byY: Double(value.translation.height) * scale,
                    drawnBoxCenter: current.drawnBoxCenter,
                    keepsSidesEqual: part.isCorner && NSEvent.modifierFlags.contains(.shift),
                    canvasSize: canvasSize
                ) {
                    guides = Guides(vertical: move.isOnVerticalCenter, horizontal: move.isOnHorizontalCenter)
                }
            }
            .onEnded { _ in endDrag() }
    }
}
