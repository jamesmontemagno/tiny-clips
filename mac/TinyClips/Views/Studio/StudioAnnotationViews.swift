import AppKit
import Foundation
import SwiftUI

private enum AnnotationText {
    static func kindName(_ kind: String) -> String {
        if let shape = StudioAnnotationKind.shapeKind(kind) { return shape.label }
        switch kind {
        case StudioAnnotationKind.arrow: return L10n.text("EditorArrow")
        case StudioAnnotationKind.line: return L10n.text("EditorLine")
        case StudioAnnotationKind.pointer: return L10n.text("MarkUIMousePointer")
        case StudioAnnotationKind.callout: return L10n.text("EditorCallout")
        case StudioAnnotationKind.text: return L10n.text("StudioLabelText")
        case StudioAnnotationKind.redact: return L10n.text("MarkUIRedaction")
        case StudioAnnotationKind.emoji: return L10n.text("StudioLabelEmoji")
        case StudioAnnotationKind.magnify: return L10n.text("EditorMagnify")
        case StudioAnnotationKind.spotlight: return L10n.text("StudioSpotlight")
        case StudioAnnotationKind.image: return L10n.text("StudioLabelImage")
        case StudioAnnotationKind.video: return L10n.text("LibraryVideo")
        default: return L10n.text("MarkUIAnnotation")
        }
    }

    static func label(_ annotation: StudioAnnotation) -> String {
        let kind = annotation.kind
        let name = kindName(kind)
        if kind == StudioAnnotationKind.magnify {
            return L10n.format("MarkUILensLabel", name, zoom(Double(annotation.lens.zoom)))
        }
        guard !StudioAnnotationKind.isStroke(kind), kind != StudioAnnotationKind.pointer,
              !StudioAnnotationKind.isArea(kind) else { return name }
        let words = annotation.text.split(whereSeparator: \.isWhitespace).joined(separator: " ")
        guard !words.isEmpty else { return name }
        let snippet = words.count > 24 ? String(words.prefix(24)).trimmingCharacters(in: .whitespaces) + "…" : words
        return L10n.format("AgentPrefScopeName", name, snippet)
    }

    static func description(_ annotation: StudioAnnotation) -> String {
        L10n.format("MarkUIAnnotationRange", label(annotation), annotation.start.isFinite ? annotation.start : 0,
                    annotation.end.isFinite ? annotation.end : 0)
    }

    static func zoom(_ scale: Double) -> String {
        let value = scale.isFinite ? min(5, max(1, scale)) : 1
        return value.formatted(.number.precision(.fractionLength(0...2))) + "×"
    }

    static func seconds(_ value: Double) -> String {
        L10n.format("LaneUISeconds", value.isFinite ? value : 0)
    }

    static func selection(_ selected: Bool) -> String {
        selected ? L10n.text("EditorSelected") : L10n.text("EditorNotSelected")
    }

    static func laneValue(selected: Bool, count: Int) -> String {
        guard count > 1 else { return selection(selected) }
        let overlap = L10n.count("MarkUIOverlap", count - 1)
        return L10n.format("KeyPrefReferenceLabel", selection(selected), overlap)
    }

    static func callout(_ style: StudioCalloutStyle) -> String {
        switch style {
        case .plain: L10n.text("StudioLabelNone")
        case .rectangle: L10n.text("EditorRectangle")
        case .oval: L10n.text("ShotToolsOval")
        case .thought: L10n.text("MarkUIThought")
        }
    }

    static func pointer(_ style: PointerAnnotationStyle) -> String {
        switch style {
        case .arrow: L10n.text("EditorArrow")
        case .hand: L10n.text("ShotToolsHand")
        case .text: L10n.text("ShotToolsIBeam")
        }
    }

    static func color(_ style: StudioAnnotationStyle) -> String {
        switch style {
        case .red: L10n.text("ShotToolsColorRed")
        case .blue: L10n.text("ShotToolsColorBlue")
        case .yellow: L10n.text("ShotToolsColorYellow")
        case .white: L10n.text("ShotToolsColorWhite")
        case .dark: L10n.text("MarkUIDark")
        case .lagoon: L10n.text("ShotToolsColorLagoon")
        case .berry: L10n.text("ShotToolsColorBerry")
        case .sunrise: L10n.text("ShotToolsColorSunrise")
        case .sticker: L10n.text("MarkUISticker")
        case .neon: L10n.text("ShotToolsColorNeon")
        }
    }

    static func styleName(_ style: StudioAnnotationStyle) -> String {
        switch style {
        case .red: L10n.text("MarkUIRedStyle")
        case .blue: L10n.text("MarkUIBlueStyle")
        case .yellow: L10n.text("MarkUIYellowStyle")
        case .white: L10n.text("MarkUIWhiteStyle")
        case .dark: L10n.text("ShotToolsDarkStyle")
        case .lagoon: L10n.text("MarkUILagoonStyle")
        case .berry: L10n.text("MarkUIBerryStyle")
        case .sunrise: L10n.text("MarkUISunriseStyle")
        case .sticker: L10n.text("MarkUIStickerStyle")
        case .neon: L10n.text("MarkUINeonStyle")
        }
    }

    static func emojiName(_ emoji: String, fallback: String) -> String {
        switch emoji {
        case "👍": L10n.text("MarkUIThumbsUp")
        case "👎": L10n.text("MarkUIThumbsDown")
        case "👏": L10n.text("MarkUIClap")
        case "🙌": L10n.text("MarkUIHands")
        case "🎉": L10n.text("MarkUIParty")
        case "🔥": L10n.text("MarkUIFire")
        case "✅": L10n.text("MarkUICheckButton")
        case "❌": L10n.text("MarkUICross")
        case "⚠️": L10n.text("MarkUIWarning")
        case "❗": L10n.text("MarkUIExclamation")
        case "❓": L10n.text("MarkUIQuestion")
        case "💡": L10n.text("MarkUIBulb")
        case "⭐": L10n.text("EditorStar")
        case "❤️": L10n.text("MarkUIRedHeart")
        case "😂": L10n.text("MarkUIJoy")
        case "😮": L10n.text("MarkUIOpenMouth")
        case "🤔": L10n.text("MarkUIThinking")
        case "😎": L10n.text("MarkUISunglasses")
        case "👀": L10n.text("MarkUIEyes")
        case "👉": L10n.text("MarkUIPointRight")
        case "👈": L10n.text("MarkUIPointLeft")
        case "👆": L10n.text("MarkUIPointUp")
        case "👇": L10n.text("MarkUIPointDown")
        case "🚀": L10n.text("MarkUIRocket")
        default: fallback
        }
    }
}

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
    @Environment(\.studioDragGuide) private var dragGuide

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
                StudioDragGuideLine(window: window, usable: usable)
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
                            Text(AnnotationText.label(annotation))
                                .font(.caption2.weight(.semibold))
                                .lineLimit(1)
                        }
                        if overlap.overlapsOthers, width >= 44 {
                            Text(overlap.count.formatted())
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
                    ? L10n.text("MarkUIDragHandles")
                    : L10n.text("MarkUIDragSelect")
            )
            .accessibilityElement()
            .accessibilityLabel(AnnotationText.description(annotation))
            .accessibilityValue(AnnotationText.laneValue(selected: isSelected, count: overlap.count))
            .accessibilityAddTraits(.isButton)
            .accessibilityAction {
                _ = viewModel.selectAndShowAnnotation(index)
            }
            .accessibilityActions {
                if overlap.overlapsOthers {
                    Button(L10n.text("MarkUIShowOverlap"), action: showOverlaps)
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
        case StudioAnnotationKind.spotlight: return StudioSymbol.addSpotlight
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
                if draft != current.draft {
                    drag?.draft = draft
                    dragGuide?.show(at: StudioDragGuide.edge(of: current.part, start: draft.start, end: draft.end), viewModel: viewModel)
                }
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
        if drag?.draft != nil {
            dragGuide?.clear()
            viewModel.endGesture()
        }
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
            Text(L10n.format("MarkUIAnnotationsHere", indices.count))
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
                Text(AnnotationText.label(annotation))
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
        .accessibilityLabel(AnnotationText.description(annotation))
        .accessibilityValue(isSelected ? L10n.format("KeyPrefReferenceLabel", AnnotationText.selection(true), times) : times)
    }
}

// MARK: - Annotation Inspector

/// The inspector's Copy button. It shows a checkmark after a copy from itself, the menu or ⌘C.
private struct StudioAnnotationCopyButton: View {
    @ObservedObject var feedback: CopyFeedback
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            CopyFeedbackLabel(LocalizedStringKey(L10n.text("EditorCopy")), isCopied: feedback.isCopied())
        }
        .accessibilityLabel(L10n.text("StudioLabelCopyAnnotation"))
        .help(L10n.text("MarkUICopyHelp"))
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
            Button(L10n.text("StudioLabelPaste"), systemImage: "doc.on.clipboard") { viewModel.pasteAnnotation() }
                .disabled(!viewModel.canPasteAnnotation)
                .accessibilityLabel(L10n.text("StudioLabelPasteAnnotation"))
                .help(L10n.text("MarkUIPasteHelp"))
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
            StudioAnnotationToolTile(title: L10n.text("EditorArrow"), name: L10n.text("MarkUIAddArrow"), help: L10n.text("MarkUIArrowHelp"), symbol: StudioSymbol.addArrow) {
                viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.arrow)
            }
            StudioAnnotationToolTile(title: L10n.text("EditorLine"), name: L10n.text("MarkUIAddLine"), help: L10n.text("MarkUILineHelp"), symbol: "line.diagonal") {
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
            StudioAnnotationToolTile(title: L10n.text("EditorRedact"), name: L10n.text("MarkUIAddRedaction"), help: L10n.text("MarkUIRedactHelp"), symbol: StudioSymbol.addRedaction) {
                viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.redact)
            }
            StudioAnnotationToolTile(title: L10n.text("StudioLabelEmoji"), name: L10n.text("MarkUIAddEmoji"), help: L10n.text("MarkUIEmojiHelp"), symbol: StudioSymbol.addEmoji) {
                viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.emoji)
            }
            StudioAnnotationToolTile(title: L10n.text("EditorMagnify"), name: L10n.text("MarkUIAddLens"), help: L10n.text("MarkUILensHelp"), symbol: StudioSymbol.addMagnify) {
                viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.magnify)
            }
            StudioAnnotationToolTile(title: L10n.text("StudioSpotlight"), name: L10n.text("StudioSpotlightAdd"), help: L10n.text("StudioSpotlightHelp"), symbol: StudioSymbol.addSpotlight) {
                viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.spotlight)
            }
            StudioAnnotationToolTile(title: L10n.text("StudioLabelImage"), name: L10n.text("MarkUIAddImage"), help: L10n.text("MarkUIImageHelp"), symbol: "photo") {
                viewModel.chooseAnnotationImage()
            }
            StudioAnnotationToolTile(title: L10n.text("LibraryVideo"), name: L10n.text("MarkUIAddVideo"), help: L10n.text("MarkUIVideoHelp"), symbol: "film") {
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
                headerButton(L10n.text("MarkUIForward"), symbol: StudioSymbol.bringForward, help: L10n.text("MarkUIForwardHelp"),
                             isEnabled: StudioAnnotationGeometry.layerNeighbor(viewModel.annotations, index: index, direction: 1) != nil) {
                    viewModel.bringSelectedAnnotationForward()
                }
                headerButton(L10n.text("MarkUIBack"), symbol: StudioSymbol.sendBack, help: L10n.text("MarkUIBackHelp"),
                             isEnabled: StudioAnnotationGeometry.layerNeighbor(viewModel.annotations, index: index, direction: -1) != nil) {
                    viewModel.sendSelectedAnnotationBack()
                }
                Divider().frame(height: 14).padding(.horizontal, 2)
            }
            headerButton(L10n.text("MarkUIPrevious"), symbol: "chevron.left", help: L10n.text("MarkUIPrevious"), isEnabled: viewModel.canSelectPreviousAnnotation) {
                viewModel.showPreviousAnnotation()
            }
            headerButton(L10n.text("MarkUINext"), symbol: "chevron.right", help: L10n.text("MarkUINext"), isEnabled: viewModel.canSelectNextAnnotation) {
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
            note(L10n.text("MarkUIEmptyHint"))
        } else if viewModel.selectedAnnotation == nil {
            note(L10n.text("MarkUISelectHint"))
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
            .accessibilityLabel(L10n.text("StudioLabelAnnotationsTopFirst"))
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
                    .fill(annotation.kind == StudioAnnotationKind.magnify ? Color.clear
                          : annotation.kind == StudioAnnotationKind.spotlight
                          ? Self.color(StudioAnnotationGeometry.customColor(annotation.spotlightColor) ?? StudioAnnotation.defaultSpotlightColor)
                          : Self.color(colors.fill))
                    .overlay(Circle().strokeBorder(Color.primary.opacity(0.25), lineWidth: 0.5))
                    .frame(width: 10, height: 10)
                Image(systemName: StudioAnnotationLane.symbol(for: annotation.kind))
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
                    .frame(width: 14)
                Text(AnnotationText.label(annotation))
                    .lineLimit(1)
                Spacer(minLength: 0)
            }
            .padding(.horizontal, 7)
            .padding(.vertical, 5)
            .background(isSelected ? Color.accentColor.opacity(0.22) : Color.clear, in: RoundedRectangle(cornerRadius: 6))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityLabel(AnnotationText.description(annotation))
        .accessibilityValue(AnnotationText.selection(isSelected))
    }

    // MARK: Selected annotation

    @ViewBuilder
    private var selectedControls: some View {
        if viewModel.selectedAnnotationIndex != nil, let annotation = viewModel.selectedAnnotation {
            let isKnown = StudioAnnotationKind.isKnown(annotation.kind)
            if !isKnown {
                note(L10n.text("MarkUINewerAnnotation"))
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
            } else if annotation.kind == StudioAnnotationKind.spotlight {
                spotlightAppearance(annotation)
                areaSize(annotation)
            } else if annotation.kind == StudioAnnotationKind.pointer {
                pointerAppearance(annotation)
            } else if annotation.kind == StudioAnnotationKind.line {
                lineAppearance(annotation)
            } else if isKnown {
                appearance(annotation)
            }
            if isKnown, annotation.kind != StudioAnnotationKind.magnify, annotation.kind != StudioAnnotationKind.spotlight {
                if annotation.kind == StudioAnnotationKind.arrow {
                    slider(L10n.text("MarkUICurve"), annotation.resolvedArrowBend, -1...1, accessibilityTitle: L10n.text("MarkUIArrowCurve")) {
                        viewModel.setSelectedAnnotationArrowBend($0)
                    }
                    .help(L10n.text("StudioLabelBendTheArrowOrDragItsMiddle"))
                }
                let rotation = StudioAnnotationGeometry.normalizeRotation(annotation.rotation)
                slider(L10n.text("EditorLabelRotation"), rotation, -180...180, step: 1, accessibilityTitle: L10n.text("MarkUIRotation"), valueText: "\(Int(rotation.rounded()))°") {
                    viewModel.setSelectedAnnotationRotation($0)
                }
            }
            if isKnown, annotation.kind != StudioAnnotationKind.redact {
                fades(annotation)
            }
            advanced(annotation, isKnown: isKnown)
            Button(L10n.text("StudioLabelDeleteAnnotation"), systemImage: StudioSymbol.delete, role: .destructive) {
                viewModel.removeSelectedAnnotation()
            }
            .help(L10n.text("StudioLabelDeleteThisAnnotationDelete"))
        }
    }

    private var textField: some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(L10n.text("StudioLabelText"))
                .font(.caption.weight(.semibold))
                .foregroundStyle(.secondary)
            // A field of its own for each annotation: what one held can't be written into the next.
            TextField("", text: textBinding, axis: .vertical)
                .id(viewModel.selectedAnnotationIndex)
                .textFieldStyle(.roundedBorder)
                .lineLimit(1...4)
                .focused($isTextFocused)
                .accessibilityLabel(L10n.text("ShotToolsAnnotationText"))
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
                label: annotation.kind == StudioAnnotationKind.arrow ? L10n.text("ClicksColor") : L10n.text("StudioLabelFill"),
                color: Binding(get: { Self.color(colors.fill) }, set: { viewModel.setSelectedAnnotationFill($0) }),
                supportsOpacity: false,
                gradient: gradientBinding(annotation), onGradientEditing: editingGradient,
                colorName: Self.styleName(colors.fill),
                onClosed: { viewModel.endAnnotationColorChoice() }
            )
            if annotation.kind == StudioAnnotationKind.text {
                slider(L10n.text("ShotToolsFillOpacity"), annotation.resolvedFillOpacity, 0...1) {
                    viewModel.setSelectedAnnotationFillOpacity($0)
                }
                .help(L10n.text("MarkUIFillOpacityHelp"))
            }
            if annotation.kind != StudioAnnotationKind.arrow {
                SwatchColorPicker(
                    label: L10n.text("ShotToolsTextColor"),
                    color: Binding(get: { Self.color(colors.text) }, set: { viewModel.setSelectedAnnotationTextColor($0) }),
                    supportsOpacity: false,
                    colorName: Self.styleName(colors.text),
                    onClosed: { viewModel.endAnnotationColorChoice() }
                )
            }
            slider(L10n.text("StudioLabelSize"), annotation.scale, StudioAnnotationGeometry.minimumScale...StudioAnnotationGeometry.maximumScale, step: 0.05) {
                viewModel.setSelectedAnnotationScale($0)
            }
        }
    }

    /// Whether a text box has a pointer to what it is about, and the shape of its box if so: the
    /// same four choices as the screenshot editor's "Callout style".
    private func calloutStyle(_ annotation: StudioAnnotation) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(L10n.text("StudioLabelCalloutStyle"))
                .font(.caption.weight(.semibold))
                .foregroundStyle(.secondary)
            Picker(L10n.text("StudioLabelCalloutStyle"), selection: Binding(
                get: { StudioCalloutStyle(kind: annotation.kind, shape: annotation.calloutShape) },
                set: { viewModel.setSelectedAnnotationCalloutStyle($0) }
            )) {
                ForEach(StudioCalloutStyle.allCases) { style in
                    Image(systemName: style == .plain ? "textformat" : style.shape.symbolName)
                        .accessibilityLabel(AnnotationText.callout(style))
                        .help(style == .plain ? L10n.text("EditorLabelNoCallout") : AnnotationText.callout(style))
                        .tag(style)
                }
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            .accessibilityLabel(L10n.text("StudioLabelCalloutStyle"))
            .help(L10n.text("MarkUICalloutHelp"))
        }
    }

    /// A mouse pointer: which one, how large, its colors, how see-through it is, and its shadow.
    private func pointerAppearance(_ annotation: StudioAnnotation) -> some View {
        let colors = StudioAnnotationGeometry.effectiveColors(annotation)
        return VStack(alignment: .leading, spacing: 10) {
            Picker(L10n.text("StudioLabelPointer"), selection: Binding(
                get: { annotation.pointerStyle },
                set: { viewModel.setSelectedAnnotationPointerStyle($0) }
            )) {
                ForEach(PointerAnnotationStyle.allCases) { style in
                    Text(AnnotationText.pointer(style)).tag(style)
                }
            }
            .pickerStyle(.segmented)
            .accessibilityLabel(L10n.text("StudioLabelPointerStyle"))
            slider(L10n.text("StudioLabelSize"), annotation.scale, StudioAnnotationGeometry.minimumScale...StudioAnnotationGeometry.maximumScale, step: 0.05, accessibilityTitle: L10n.text("ShotToolsPointerSize")) {
                viewModel.setSelectedAnnotationScale($0)
            }
            SwatchColorPicker(
                label: L10n.text("StudioLabelFill"),
                color: Binding(get: { Self.color(colors.fill) }, set: { viewModel.setSelectedAnnotationFill($0) }),
                supportsOpacity: false,
                colorName: Self.styleName(colors.fill),
                onClosed: { viewModel.endAnnotationColorChoice() }
            )
            SwatchColorPicker(
                label: L10n.text("ShotToolsOutline"),
                color: Binding(get: { Self.color(colors.text) }, set: { viewModel.setSelectedAnnotationTextColor($0) }),
                supportsOpacity: false,
                colorName: Self.styleName(colors.text),
                onClosed: { viewModel.endAnnotationColorChoice() }
            )
            slider(L10n.text("StudioLabelOpacity"), annotation.resolvedFillOpacity, 0...1, accessibilityTitle: L10n.text("SavedStylePointerOpacity")) {
                viewModel.setSelectedAnnotationFillOpacity($0)
            }
            Toggle(L10n.text("StudioLabelShadow"), isOn: Binding(get: { annotation.shadow }, set: { viewModel.setSelectedAnnotationShadow($0) }))
                .help(L10n.text("MarkUIPointerShadowHelp"))
                .accessibilityLabel(L10n.text("MarkUIPointerShadow"))
        }
    }

    /// A line: its color, how thick and how see-through it is.
    private func lineAppearance(_ annotation: StudioAnnotation) -> some View {
        let colors = StudioAnnotationGeometry.effectiveColors(annotation)
        return VStack(alignment: .leading, spacing: 10) {
            styleChips(annotation)
            SwatchColorPicker(
                label: L10n.text("ClicksColor"),
                color: Binding(get: { Self.color(colors.fill) }, set: { viewModel.setSelectedAnnotationFill($0) }),
                supportsOpacity: false,
                gradient: gradientBinding(annotation), onGradientEditing: editingGradient,
                colorName: Self.styleName(colors.fill),
                onClosed: { viewModel.endAnnotationColorChoice() }
            )
            slider(L10n.text("MarkUIThickness"), annotation.scale, StudioAnnotationGeometry.minimumScale...StudioAnnotationGeometry.maximumScale, step: 0.05, accessibilityTitle: L10n.text("MarkUILineThickness")) {
                viewModel.setSelectedAnnotationScale($0)
            }
            slider(L10n.text("StudioLabelOpacity"), annotation.resolvedFillOpacity, 0...1, accessibilityTitle: L10n.text("MarkUILineOpacity")) {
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
                label: isFillable ? L10n.text("ShotToolsOutline") : L10n.text("ClicksColor"),
                color: Binding(get: { Self.color(colors.fill) }, set: { viewModel.setSelectedAnnotationFill($0) }),
                supportsOpacity: false,
                gradient: gradientBinding(annotation), onGradientEditing: editingGradient,
                colorName: Self.styleName(colors.fill),
                onClosed: { viewModel.endAnnotationColorChoice() }
            )
            slider(L10n.text("MarkUIThickness"), annotation.scale, StudioAnnotationGeometry.minimumScale...StudioAnnotationGeometry.maximumScale, step: 0.05, accessibilityTitle: L10n.text("MarkUIOutlineThickness")) {
                viewModel.setSelectedAnnotationScale($0)
            }
            if annotation.kind == StudioAnnotationKind.star {
                slider(L10n.text("ShotToolsPoints"), starPoints, starPointsRange, step: 1, accessibilityTitle: L10n.text("MarkUIStarPoints"), valueText: Int(starPoints).formatted()) {
                    viewModel.setSelectedAnnotationStarPoints($0)
                }
                slider(L10n.text("ShotToolsPointiness"), 1 - starInnerRatio, pointinessRange, step: 0.05, accessibilityTitle: L10n.text("MarkUIStarPointiness")) {
                    viewModel.setSelectedAnnotationStarInnerRatio(1 - $0)
                }
            }
            if annotation.kind == StudioAnnotationKind.polygon {
                slider(L10n.text("ShotToolsSides"), polygonSides, polygonSidesRange, step: 1, accessibilityTitle: L10n.text("MarkUIPolygonSides"), valueText: Int(polygonSides).formatted()) {
                    viewModel.setSelectedAnnotationPolygonSides($0)
                }
            }
            if isFillable {
                Toggle(L10n.text("StudioLabelFill"), isOn: Binding(
                    get: { insideFill != nil },
                    set: { isOn in
                        viewModel.setSelectedAnnotationShapeFill(isOn ? Self.color(colors.fill) : nil)
                        viewModel.endAnnotationColorChoice()
                    }
                ))
                .help(L10n.text("MarkUIFillHelp"))
                .accessibilityLabel(L10n.text("StudioLabelFillInside"))
            }
            if isFillable, let insideFill {
                SwatchColorPicker(
                    label: L10n.text("MarkUIFillColor"),
                    color: Binding(get: { Self.color(insideFill) }, set: { viewModel.setSelectedAnnotationShapeFill($0) }),
                    supportsOpacity: false,
                    gradient: gradientBinding(annotation, inside: true), onGradientEditing: editingGradient,
                    colorName: Self.styleName(insideFill),
                    onClosed: { viewModel.endAnnotationColorChoice() }
                )
                slider(L10n.text("ShotToolsFillOpacity"), annotation.shapeFillOpacity, 0...1) {
                    viewModel.setSelectedAnnotationShapeFillOpacity($0)
                }
            }
            if annotation.kind == StudioAnnotationKind.rectangle {
                slider(L10n.text("StudioLabelCornerRadius"), annotation.cornerRadius, 0...StudioAnnotationGeometry.maximumCornerRadius, step: 0.005) {
                    viewModel.setSelectedAnnotationCornerRadius($0)
                }
            }
        }
    }

    static let redactionNote = L10n.text("MarkUIRedactionNote")

    /// A redaction: how it hides what is under it, and how strongly.
    private func redactAppearance(_ annotation: StudioAnnotation) -> some View {
        let colors = StudioAnnotationGeometry.effectiveColors(annotation)
        return VStack(alignment: .leading, spacing: 10) {
            VStack(alignment: .leading, spacing: 4) {
                Text(L10n.text("StudioLabelStyle")).accessibilityHidden(true)
                Picker(L10n.text("StudioLabelRedactionStyle"), selection: Binding(get: { annotation.redactStyle }, set: { viewModel.setSelectedAnnotationRedactStyle($0) })) {
                    Text(L10n.text("StudioLabelBlur")).tag(StudioRedactStyle.blur)
                    Text(L10n.text("StudioLabelPixelate")).tag(StudioRedactStyle.pixelate)
                    Text(L10n.text("StudioLabelSolid")).tag(StudioRedactStyle.solid)
                }
                .labelsHidden()
                .pickerStyle(.segmented)
                .help(L10n.text("MarkUIRedactStyleHelp"))
            }
            if annotation.redactStyle == .solid {
                SwatchColorPicker(
                    label: L10n.text("ClicksColor"),
                    color: Binding(get: { Self.color(colors.fill) }, set: { viewModel.setSelectedAnnotationFill($0) }),
                    supportsOpacity: false,
                    colorName: Self.styleName(colors.fill),
                    onClosed: { viewModel.endAnnotationColorChoice() }
                )
            } else {
                VStack(alignment: .leading, spacing: 4) {
                    Text(L10n.text("StudioLabelStrength")).accessibilityHidden(true)
                    Picker(L10n.text("StudioLabelRedactionStrength"), selection: Binding(get: { annotation.redactLevel }, set: { viewModel.setSelectedAnnotationRedactLevel($0) })) {
                        Text(L10n.text("StudioLabelLight")).tag(StudioRedactLevel.light)
                        Text(L10n.text("StudioLabelMedium")).tag(StudioRedactLevel.medium)
                        Text(L10n.text("StudioLabelHeavy")).tag(StudioRedactLevel.heavy)
                    }
                    .labelsHidden()
                    .pickerStyle(.segmented)
                    .help(L10n.text("MarkUIRedactStrengthHelp"))
                }
            }
            note(Self.redactionNote)
        }
    }

    private func lensAppearance(_ annotation: StudioAnnotation) -> some View {
        let zoom = Double(annotation.lens.zoom)
        return VStack(alignment: .leading, spacing: 10) {
            slider(L10n.text("StudioLabelZoom"), zoom, 1...5, step: 0.1, accessibilityTitle: L10n.text("MarkUILensZoom"), valueText: AnnotationText.zoom(zoom)) {
                viewModel.setSelectedAnnotationLens(zoom: $0)
            }
            slider(L10n.text("StudioLabelSize"), annotation.lensDiameter, StudioAnnotation.minimumLensDiameter...1,
                   accessibilityTitle: L10n.text("MarkUILensSize")) {
                viewModel.setSelectedAnnotationLens(diameter: $0)
            }
            note(L10n.text("MarkUILensSizeNote"))
            Toggle(L10n.text("StudioLabelGlassOptics"), isOn: Binding(get: { annotation.lens.glassOptics },
                                                 set: { viewModel.setSelectedAnnotationLens(glassOptics: $0) }))
                .toggleStyle(.switch)
                .help(L10n.text("StudioLabelBendLightAtTheRimTurnOff"))
        }
    }

    /// A spotlight: the shape of its opening, the tint around it, how strongly it tints, and
    /// whether the tint covers the background or only the screen and the camera.
    private func spotlightAppearance(_ annotation: StudioAnnotation) -> some View {
        let tint = StudioAnnotationGeometry.customColor(annotation.spotlightColor) ?? StudioAnnotation.defaultSpotlightColor
        let opacity = annotation.spotlightOpacity.isFinite ? min(1, max(0, annotation.spotlightOpacity)) : StudioAnnotation.defaultSpotlightOpacity
        return VStack(alignment: .leading, spacing: 10) {
            VStack(alignment: .leading, spacing: 4) {
                Text(L10n.text("StudioLabelShape")).accessibilityHidden(true)
                Picker(L10n.text("StudioSpotlightShape"), selection: Binding(
                    get: { annotation.spotlightShape },
                    set: { viewModel.setSelectedSpotlightShape($0) }
                )) {
                    Text(L10n.text("EditorRectangle")).tag(StudioSpotlightShape.rectangle)
                    Text(L10n.text("EditorEllipse")).tag(StudioSpotlightShape.ellipse)
                }
                .labelsHidden()
                .pickerStyle(.segmented)
                .accessibilityLabel(L10n.text("StudioSpotlightShape"))
            }
            SwatchColorPicker(
                label: L10n.text("StudioSpotlightTint"),
                color: Binding(get: { Self.color(tint) }, set: { viewModel.setSelectedSpotlightColor($0) }),
                supportsOpacity: false,
                colorName: Self.styleName(tint),
                onClosed: { viewModel.endAnnotationColorChoice() }
            )
            slider(L10n.text("StudioLabelOpacity"), opacity, 0...1, accessibilityTitle: L10n.text("StudioSpotlightOpacity")) {
                viewModel.setSelectedSpotlightOpacity($0)
            }
            Toggle(L10n.text("StudioSpotlightIncludeBackground"), isOn: Binding(
                get: { annotation.spotlightIncludeBackground },
                set: { viewModel.setSelectedSpotlightIncludeBackground($0) }
            ))
            .toggleStyle(.switch)
            .help(L10n.text("StudioSpotlightIncludeBackgroundHelp"))
        }
    }

    /// An emoji: which one, how large, and whether it has a shadow. It is drawn in its own colors.
    private func emojiAppearance(_ annotation: StudioAnnotation) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(L10n.text("StudioLabelEmoji"))
                .font(.caption.weight(.semibold))
                .foregroundStyle(.secondary)
            LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 4), count: 8), spacing: 4) {
                ForEach(StudioEditorModel.emojiChoices, id: \.emoji) { choice in
                    emojiButton(choice.emoji, name: AnnotationText.emojiName(choice.emoji, fallback: choice.name), isSelected: annotation.text == choice.emoji)
                }
            }
            .accessibilityElement(children: .contain)
            .accessibilityLabel(L10n.text("StudioLabelEmoji"))
            HStack(spacing: 8) {
                // A field of its own for each annotation, as with text.
                TextField(L10n.text("MarkUIEmojiPlaceholder"), text: textBinding)
                    .id(viewModel.selectedAnnotationIndex)
                    .textFieldStyle(.roundedBorder)
                    .focused($isEmojiFocused)
                    .accessibilityLabel(L10n.text("MarkUIEmojiText"))
                    .help(L10n.text("StudioLabelTypeOrPasteAnyEmoji"))
                    .onChange(of: isEmojiFocused) { _, isFocused in
                        if !isFocused { viewModel.endAnnotationTyping() }
                    }
                Button(L10n.text("StudioLabelMoreEmoji")) {
                    // The Character Viewer types into the focused field.
                    isEmojiFocused = true
                    DispatchQueue.main.async {
                        NSApp.orderFrontCharacterPalette(nil)
                    }
                }
                .help(L10n.text("MarkUIEmojiViewer"))
            }
            slider(L10n.text("StudioLabelSize"), annotation.scale, StudioAnnotationGeometry.minimumScale...StudioAnnotationGeometry.maximumScale, step: 0.05, accessibilityTitle: L10n.text("MarkUIEmojiSize")) {
                viewModel.setSelectedAnnotationScale($0)
            }
            Toggle(L10n.text("StudioLabelShadow"), isOn: Binding(get: { annotation.shadow }, set: { viewModel.setSelectedAnnotationShadow($0) }))
                .help(L10n.text("MarkUIEmojiShadowHelp"))
                .accessibilityLabel(L10n.text("MarkUIEmojiShadow"))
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
        .accessibilityValue(AnnotationText.selection(isSelected))
    }

    /// The width and height of an area, for changing it without dragging.
    private func areaSize(_ annotation: StudioAnnotation) -> some View {
        StudioInspectorSection(title: L10n.text("StudioLabelSize")) {
            if StudioAnnotationKind.isMedia(annotation.kind), let aspectRatio = viewModel.selectedImageNormalizedHeightPerWidth {
                let video = annotation.kind == StudioAnnotationKind.video
                let maximumWidth = StudioEditorModel.mediaWidthMaximum(aspectRatio)
                slider(L10n.text("OverlayUIWidth"), annotation.width, StudioEditorModel.minimumAreaSize...maximumWidth,
                       accessibilityTitle: video ? L10n.text("MarkUIVideoWidth") : L10n.text("MarkUIImageWidth")) {
                    viewModel.setSelectedImageWidth($0)
                }
                Text(video ? L10n.text("MarkUIVideoHeightNote") : L10n.text("MarkUIImageHeightNote"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
            } else {
                slider(L10n.text("OverlayUIWidth"), annotation.width, StudioEditorModel.minimumAreaSize...1, accessibilityTitle: L10n.text("MarkUIAreaWidth")) {
                    viewModel.setSelectedAnnotationSize(width: $0, height: annotation.height)
                }
                slider(L10n.text("OverlayUIHeight"), annotation.height, StudioEditorModel.minimumAreaSize...1, accessibilityTitle: L10n.text("MarkUIAreaHeight")) {
                    viewModel.setSelectedAnnotationSize(width: annotation.width, height: $0)
                }
            }
        }
    }

    private func imageAppearance(_ annotation: StudioAnnotation) -> some View {
        let video = annotation.kind == StudioAnnotationKind.video
        return StudioInspectorSection(title: AnnotationText.kindName(annotation.kind)) {
            slider(L10n.text("StudioLabelOpacity"), annotation.mediaOpacity, 0...1,
                   accessibilityTitle: video ? L10n.text("MarkUIVideoOpacity") : L10n.text("MarkUIImageOpacity")) {
                viewModel.setSelectedAnnotationMediaOpacity($0)
            }
            slider(L10n.text("StudioLabelCornerRadius"), annotation.cornerRadius, 0...StudioAnnotationGeometry.maximumCornerRadius,
                   accessibilityTitle: video ? L10n.text("MarkUIVideoCorners") : L10n.text("MarkUIImageCorners")) {
                viewModel.setSelectedAnnotationCornerRadius($0)
            }
            Toggle(L10n.text("StudioLabelDropShadow"), isOn: Binding(
                get: { annotation.shadow },
                set: { viewModel.setSelectedAnnotationShadow($0) }
            ))
            .toggleStyle(.switch)
        }
    }

    /// Where a muted video starts in its file, and what it does when it ends (section 6.10).
    private func videoPlayback(_ annotation: StudioAnnotation) -> some View {
        StudioInspectorSection(title: L10n.text("TrimPlayback")) {
            if let duration = viewModel.selectedVideoDuration {
                let latest = max(0, duration - StudioEditorModel.minimumAnnotationDuration)
                slider(L10n.text("MarkUIStartInVideo"), min(annotation.mediaStart, latest), 0...max(latest, 0.01), step: 0.1,
                       accessibilityTitle: L10n.text("MarkUIVideoStartFile"), valueText: StudioEditorModel.formattedTime(annotation.mediaStart)) {
                    viewModel.setSelectedAnnotationMediaStart($0)
                }
                .disabled(latest <= 0)
            }
            VStack(alignment: .leading, spacing: 4) {
                Text(L10n.text("StudioLabelWhenTheVideoEnds"))
                    .font(.caption.weight(.semibold))
                    .foregroundStyle(.secondary)
                Picker(L10n.text("StudioLabelWhenTheVideoEnds"), selection: Binding(
                    get: { annotation.mediaLoop },
                    set: { viewModel.setSelectedAnnotationMediaLoop($0) }
                )) {
                    Text(L10n.text("StudioLabelHoldLastFrame")).tag(false)
                    Text(L10n.text("StudioLabelLoop")).tag(true)
                }
                .pickerStyle(.segmented)
                .labelsHidden()
                .accessibilityLabel(L10n.text("StudioLabelWhenTheVideoEnds"))
                .help(L10n.text("MarkUIVideoLoopHelp"))
            }
            Text(L10n.text("MarkUIVideoMuteNote"))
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
                Text(L10n.text("StudioLabelStyle"))
                    .font(.caption.weight(.semibold))
                    .foregroundStyle(.secondary)
                Spacer()
                if isCustom {
                    Text(L10n.text("StudioStyleCustom"))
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
        let name = AnnotationText.styleName(style)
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
                    Text(verbatim: "Aa")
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
        .help(name)
        .accessibilityLabel(name)
        .accessibilityValue(AnnotationText.selection(isSelected))
    }

    /// What most annotations never need: dragging on the preview does the same as Position, and the
    /// lane the same as Timing. These are also how the keyboard does both.
    private func advanced(_ annotation: StudioAnnotation, isKnown: Bool) -> some View {
        DisclosureGroup(L10n.text("EditorLabelAdvanced"), isExpanded: $isAdvancedExpanded) {
            VStack(alignment: .leading, spacing: 12) {
                if isKnown {
                    Picker(L10n.text("StudioLabelAttachTo"), selection: Binding(get: { annotation.attach }, set: { viewModel.setSelectedAnnotationAttach($0) })) {
                        Text(L10n.text("StudioLabelScreen")).tag(StudioAnnotationAttach.screen)
                        Text(L10n.text("StudioLabelFrame")).tag(StudioAnnotationAttach.frame)
                    }
                    .pickerStyle(.segmented)
                    .help(L10n.text("StudioLabelScreenFollowsZoomsAndCropsFrameStays"))
                    position(annotation)
                }
                timing(annotation)
            }
            .padding(.top, 8)
        }
    }

    private func position(_ annotation: StudioAnnotation) -> some View {
        StudioInspectorSection(title: L10n.text("StudioLabelPosition")) {
            slider(L10n.text("LaneUIHorizontal"), annotation.x, 0...1) { viewModel.setSelectedAnnotationPoint(x: $0, y: annotation.y) }
            slider(L10n.text("LaneUIVertical"), annotation.y, 0...1) { viewModel.setSelectedAnnotationPoint(x: annotation.x, y: $0) }
            if annotation.kind == StudioAnnotationKind.arrow || annotation.kind == StudioAnnotationKind.line || annotation.kind == StudioAnnotationKind.callout {
                let labels = offsetLabels(for: annotation.kind)
                slider(labels.horizontal, annotation.offsetX, -1...1) { viewModel.setSelectedAnnotationOffset(x: $0, y: annotation.offsetY) }
                slider(labels.vertical, annotation.offsetY, -1...1) { viewModel.setSelectedAnnotationOffset(x: annotation.offsetX, y: $0) }
            }
        }
    }

    private func offsetLabels(for kind: String) -> (horizontal: String, vertical: String) {
        switch kind {
        case StudioAnnotationKind.callout: (L10n.text("MarkUIBoxX"), L10n.text("MarkUIBoxY"))
        case StudioAnnotationKind.line: (L10n.text("MarkUIOtherEndX"), L10n.text("MarkUIOtherEndY"))
        default: (L10n.text("MarkUITailX"), L10n.text("MarkUITailY"))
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
            valueText: valueText ?? value.formatted(.percent.precision(.fractionLength(0))),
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
        StudioInspectorSection(title: L10n.text("LaneUITiming")) {
            timeRow(
                isStart: true,
                time: annotation.start,
                nudge: { viewModel.nudgeSelectedAnnotationStart(by: $0) },
                setAtPlayhead: { viewModel.setSelectedAnnotationStartAtPlayhead() }
            )
            timeRow(
                isStart: false,
                time: annotation.end,
                nudge: { viewModel.nudgeSelectedAnnotationEnd(by: $0) },
                setAtPlayhead: { viewModel.setSelectedAnnotationEndAtPlayhead() }
            )
        }
    }

    /// How the annotation fades in from its start and out to its end (section 6.10). A redaction
    /// never fades, so it has none. Paused, the selected annotation is drawn in full to edit it.
    private func fades(_ annotation: StudioAnnotation) -> some View {
        StudioInspectorSection(title: L10n.text("MarkUIFade")) {
            fadeRow(L10n.text("StudioLabelFadeIn"), lengthTitle: L10n.text("StudioLabelFadeInLength"),
                    seconds: annotation.fadeIn, startingLength: viewModel.newAnnotationFadeIn,
                    help: L10n.text("MarkUIFadeInHelp")) {
                viewModel.setSelectedAnnotationFadeIn($0)
            }
            fadeRow(L10n.text("StudioLabelFadeOut"), lengthTitle: L10n.text("StudioLabelFadeOutLength"),
                    seconds: annotation.fadeOut, startingLength: viewModel.newAnnotationFadeOut,
                    help: L10n.text("MarkUIFadeOutHelp")) {
                viewModel.setSelectedAnnotationFadeOut($0)
            }
            if annotation.fadeIn > 0 || annotation.fadeOut > 0 {
                note(L10n.text("MarkUIFadeNote"))
            }
        }
    }

    /// A switch for one fade and, while it is on, a slider for its length. The switch is one edit;
    /// a drag on the slider is one undo step.
    @ViewBuilder
    private func fadeRow(
        _ title: String,
        lengthTitle: String,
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
                title: lengthTitle,
                value: length,
                range: StudioAnnotationFade.minimumSetting...StudioAnnotationFade.maximum,
                step: StudioAnnotationFade.step,
                valueText: L10n.format("LaneUIDuration", length),
                accessibilityValueText: AnnotationText.seconds(length),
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

    private func timeRow(isStart: Bool, time: Double, nudge: @escaping (Double) -> Void, setAtPlayhead: @escaping () -> Void) -> some View {
        HStack(spacing: 8) {
            Text(isStart ? L10n.text("LaneUIStart") : L10n.text("LaneUIEnd"))
            Spacer()
            Text(AnnotationText.seconds(time))
                .font(.caption.monospacedDigit())
                .foregroundStyle(.secondary)
            Stepper("", onIncrement: { nudge(0.1) }, onDecrement: { nudge(-0.1) })
                .labelsHidden()
                .accessibilityLabel(isStart ? L10n.text("MarkUIAnnotationStart") : L10n.text("MarkUIAnnotationEnd"))
                .accessibilityValue(AnnotationText.seconds(time))
            Button(L10n.text("StudioLabelAtPlayhead"), action: setAtPlayhead)
                .controlSize(.small)
                .help(isStart ? L10n.text("MarkUIStartHelp") : L10n.text("MarkUIEndHelp"))
                .accessibilityLabel(isStart ? L10n.text("MarkUIStartHere") : L10n.text("MarkUIEndHere"))
        }
    }

    private var selectionTitle: String {
        if let index = viewModel.selectedAnnotationIndex, viewModel.selectedAnnotation != nil {
            return L10n.format("MarkUIPosition", index + 1, viewModel.annotations.count)
        }
        switch viewModel.annotations.count {
        case 0: return L10n.text("MarkUINoAnnotations")
        case 1: return L10n.text("MarkUIOneAnnotation")
        default: return L10n.format("MarkUIAnnotations", viewModel.annotations.count)
        }
    }

    /// The style a color comes from, as the pickers call it. Nil for one chosen by hand.
    private static func styleName(_ hex: String) -> String? {
        StudioAnnotationStyle.allCases.first { StudioAnnotationGeometry.colors($0).fill == hex }.map(AnnotationText.color)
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
        StudioAnnotationToolTile(title: L10n.text("StudioLabelText"), name: L10n.text("MarkUIAddText"), help: L10n.text("MarkUITextMenuHelp"), symbol: StudioSymbol.addText) {
            isChoosing.toggle()
        }
        .popover(isPresented: $isChoosing, arrowEdge: .bottom) {
            VStack(alignment: .leading, spacing: 2) {
                choice(L10n.text("MarkUIAddText"), symbol: StudioSymbol.addText, help: L10n.text("MarkUITextHelp"), kind: StudioAnnotationKind.text)
                choice(L10n.text("MarkUIAddCallout"), symbol: StudioSymbol.addCallout, help: L10n.text("MarkUIAddCalloutHelp"), kind: StudioAnnotationKind.callout)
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
        StudioAnnotationToolTile(title: L10n.text("StudioLabelPointer"), name: L10n.text("MarkUIAddPointer"), help: L10n.text("MarkUIPointerHelp"), symbol: "cursorarrow") {
            isChoosing.toggle()
        }
        .popover(isPresented: $isChoosing, arrowEdge: .bottom) {
            VStack(alignment: .leading, spacing: 2) {
                ForEach(PointerAnnotationStyle.allCases) { style in
                    let labels = Self.labels(style)
                    Button {
                        isChoosing = false
                        add(style)
                    } label: {
                        Label(AnnotationText.pointer(style), systemImage: Self.symbol(style))
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .padding(.horizontal, 8)
                    .padding(.vertical, 4)
                    .help(labels.help)
                    .accessibilityLabel(labels.name)
                }
            }
            .padding(8)
            .frame(minWidth: 160)
        }
    }

    private static func labels(_ style: PointerAnnotationStyle) -> (name: String, help: String) {
        switch style {
        case .arrow: (L10n.text("MarkUIAddArrowPointer"), L10n.text("MarkUIArrowPointerHelp"))
        case .hand: (L10n.text("MarkUIAddHandPointer"), L10n.text("MarkUIHandPointerHelp"))
        case .text: (L10n.text("MarkUIAddBeam"), L10n.text("MarkUIBeamHelp"))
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
        StudioAnnotationToolTile(title: L10n.text("MarkUIShapes"), name: L10n.text("MarkUIAddShape"), help: L10n.text("MarkUIShapesHelp"), symbol: "star") {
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
        let labels = shapeLabels(kind)
        return Button {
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
        .help(labels.help)
        .accessibilityLabel(labels.name)
    }

    private func shapeLabels(_ kind: ShapeKind) -> (name: String, help: String) {
        switch kind {
        case .rectangle: (L10n.text("MarkUIAddRect"), L10n.text("MarkUIRectHelp"))
        case .ellipse: (L10n.text("MarkUIAddEllipse"), L10n.text("MarkUIEllipseHelp"))
        case .star: (L10n.text("MarkUIAddStar"), L10n.text("MarkUIStarHelp"))
        case .triangle: (L10n.text("MarkUIAddTriangle"), L10n.text("MarkUITriangleHelp"))
        case .diamond: (L10n.text("MarkUIAddDiamond"), L10n.text("MarkUIDiamondHelp"))
        case .polygon: (L10n.text("MarkUIAddPolygon"), L10n.text("MarkUIPolygonHelp"))
        case .heart: (L10n.text("MarkUIAddHeart"), L10n.text("MarkUIHeartHelp"))
        case .checkmark: (L10n.text("MarkUIAddCheck"), L10n.text("MarkUICheckHelp"))
        case .xmark: (L10n.text("MarkUIAddX"), L10n.text("MarkUIXHelp"))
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
        // A spotlight is never turned, so it has no grip to turn it with.
        if handle.kind != StudioAnnotationKind.spotlight {
            Path { path in
                path.move(to: view(top))
                path.addLine(to: view(rotate))
            }.stroke(Color.accentColor, lineWidth: 1.5).allowsHitTesting(false)
            dot(handle, part: .rotate, at: rotate)
        }
        if handle.kind != StudioAnnotationKind.text, handle.kind != StudioAnnotationKind.emoji, handle.kind != StudioAnnotationKind.pointer, handle.area == nil {
            dot(handle, part: .tip, at: handle.tip)
        }
        if let tail = handle.tail {
            dot(handle, part: .tail, at: handle.rotated(tail))
            if handle.kind == StudioAnnotationKind.arrow,
               hypot(handle.tip.x - tail.x, handle.tip.y - tail.y) >= 2 * Self.handleSize * geometry.canvasPixelsPerViewPoint {
                let midpoint = ArrowGeometry.handle(start: tail.point, end: handle.tip.point, bend: CGFloat(handle.arrowBend))
                dot(handle, part: .bend, at: handle.rotated(StudioAnnotationPoint(x: midpoint.x, y: midpoint.y)))
                    .help(L10n.text("MarkUIDragCurve"))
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
            .help(StudioAnnotationKind.isShape(handle.kind) ? L10n.text("MarkUIDragShape") : L10n.text("MarkUIDragResize"))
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
