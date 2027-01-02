import Foundation
import SwiftUI

// MARK: - Zoom Timeline

/// The zooms as blocks along the recording, in source time, lined up with the trim bar under it.
/// Pressing a block selects its zoom, dragging it moves the zoom, and dragging one of its ends
/// changes when the zoom starts or stops. The Zoom section of the inspector does the same without
/// a pointer.
struct StudioZoomLane: View {
    @ObservedObject var viewModel: StudioViewModel
    let window: StudioTimeWindow
    @State private var drag: StudioLaneBlockDrag<StudioZoom>?
    @State private var isTrackDragging = false
    @State private var hoveredIndex: Int?
    @GestureState private var holdingBlock = false
    @Environment(\.studioDragGuide) private var dragGuide

    private static let space = "studioZoomLane"

    var body: some View {
        GeometryReader { proxy in
            let width = proxy.size.width
            let usable = max(1, width - StudioTimelineMetrics.edgeInset * 2)

            ZStack(alignment: .topLeading) {
                track(usable: usable)
                zoomBlocks(height: proxy.size.height, usable: usable)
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
        }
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

    private func zoomBlocks(height: CGFloat, usable: CGFloat) -> some View {
        ForEach(Array(viewModel.zooms.enumerated()), id: \.offset) { index, zoom in
            let draft = drag?.index == index ? drag?.draft : nil
            let x0 = window.blockX(draft?.start ?? zoom.start, usable: usable)
            let x1 = window.blockX(draft?.end ?? zoom.end, usable: usable)
            let drawnWidth = max(10, x1 - x0)
            let x = (x0 + x1 - drawnWidth) / 2
            let isSelected = viewModel.selectedZoomIndex == index
            let blockHeight = max(0, height - 4)
            // A narrow block that is selected has its handles outside its ends, and is that
            // much wider to press.
            let outset = CGFloat(StudioEditorModel.laneHandleOutset(blockWidth: Double(drawnWidth), isSelected: isSelected))
            ZStack {
                block(index: index, zoom: zoom, width: drawnWidth, height: blockHeight)
                StudioLaneBlockHandles(
                    blockWidth: drawnWidth,
                    height: blockHeight,
                    fill: Color.accentColor.opacity(0.85),
                    foreground: isSelected ? Color.white : Color.primary,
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
            .zIndex(isSelected ? 1 : 0)
            .gesture(
                blockGesture(index: index, zoom: zoom, x: x, width: drawnWidth, usable: usable)
            )
        }
    }

    private func block(index: Int, zoom: StudioZoom, width: CGFloat, height: CGFloat) -> some View {
        let isSelected = viewModel.selectedZoomIndex == index
        let foreground = isSelected ? Color.white : Color.primary

        return RoundedRectangle(cornerRadius: 4)
            .fill(Color.accentColor.opacity(isSelected ? 0.85 : 0.35))
            .overlay {
                if isSelected {
                    RoundedRectangle(cornerRadius: 4)
                        .strokeBorder(Color.primary.opacity(0.6), lineWidth: 1)
                }
            }
            .frame(width: width, height: height)
            .overlay {
                HStack(spacing: 4) {
                    if width >= 30 {
                        Text(StudioEditorModel.zoomScaleText(zoom.scale))
                            .font(.caption2.weight(.semibold))
                    }
                    if width >= 56, zoom.focus.mode == .cursor {
                        Image(systemName: "cursorarrow")
                    }
                    if width >= 56, zoom.origin == .auto {
                        Image(systemName: "sparkles")
                    }
                }
                .foregroundStyle(foreground)
                .allowsHitTesting(false)
            }
            .contentShape(Rectangle())
            .help(
                StudioEditorModel.laneBlockHasInsideHandles(blockWidth: Double(width)) || isSelected
                    ? L10n.text("LaneUIZoomDrag")
                    : L10n.text("LaneUIZoomSelect")
            )
            .accessibilityElement()
            .accessibilityLabel(zoomDescription(zoom))
            .accessibilityValue(StudioLaneText.selection(isSelected))
            .accessibilityAddTraits(.isButton)
            .accessibilityAction {
                _ = viewModel.selectAndShowZoom(index)
            }
    }

    private func zoomDescription(_ zoom: StudioZoom) -> String {
        let scale = StudioEditorModel.zoomScaleText(zoom.scale)
        let range = StudioLaneText.range(zoom.start, zoom.end)
        let detail = zoom.focus.mode == .cursor
            ? L10n.format("LaneUIZoomFollowing", scale, range)
            : L10n.format("LaneUIZoomDescription", scale, range)
        return zoom.origin == .auto ? L10n.format("LaneUISuggested", detail) : detail
    }

    private func blockGesture(
        index: Int,
        zoom: StudioZoom,
        x: CGFloat,
        width: CGFloat,
        usable: CGFloat
    ) -> some Gesture {
        DragGesture(minimumDistance: 0, coordinateSpace: .named(Self.space))
            .updating($holdingBlock) { _, held, _ in held = true }
            .onChanged { value in
                if drag == nil {
                    // Read before the press selects the block: a narrow block has handles only
                    // once it is selected.
                    let part = StudioEditorModel.laneBlockPart(
                        x: Double(value.startLocation.x - x),
                        blockWidth: Double(width),
                        isSelected: viewModel.selectedZoomIndex == index
                    )
                    drag = StudioLaneBlockDrag(index: index, part: part, original: zoom, start: zoom.start, end: zoom.end)
                    viewModel.selectZoom(index)
                    viewModel.scrub(to: window.time(at: value.location.x, usable: usable))
                }

                guard var current = drag else { return }
                if !current.hasMoved {
                    guard abs(value.translation.width) >= 3 else { return }
                    current.hasMoved = true
                    viewModel.beginGesture()
                }
                // Where the zoom has no room, the last place it could go stays drawn.
                let time = current.time(delta: Double(value.translation.width / usable) * window.span)
                if let timing = viewModel.editor?.zoomTiming(at: current.index, part: current.part, to: time) {
                    current.draft = timing
                    current.draftTime = time
                }
                if current != drag {
                    drag = current
                    dragGuide?.show(at: current.guideTime, viewModel: viewModel)
                }
            }
            .onEnded { _ in
                guard let current = drag else { return }
                defer { endDrag() }
                guard let time = current.draftTime, viewModel.zooms.indices.contains(current.index),
                      viewModel.zooms[current.index] == current.original else { return }
                switch current.part {
                case .body: viewModel.moveZoom(at: current.index, to: time)
                case .start: viewModel.setZoomStart(at: current.index, to: time)
                case .end: viewModel.setZoomEnd(at: current.index, to: time)
                }
            }
    }

    private func endDrag() {
        if drag?.hasMoved == true {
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

// MARK: - Zoom Inspector

/// The Zoom panel of the inspector: stepping through the zooms, adding and suggesting them, and
/// every value of the selected one.
struct StudioZoomInspectorSection: View {
    @ObservedObject var viewModel: StudioViewModel

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            navigationRow
            actionRow
            clickExplanation
            removeSuggestionsButton
            noSelectionText
        }
        selectedZoomControls
    }

    private var navigationRow: some View {
        HStack(spacing: 8) {
            Button {
                viewModel.showPreviousZoom()
            } label: {
                Image(systemName: "chevron.left")
            }
            .disabled(!canSelectPrevious)
            .accessibilityLabel(L10n.text("StudioLabelPreviousZoom"))
            .help(L10n.text("StudioLabelPreviousZoom"))

            VStack(alignment: .leading, spacing: 2) {
                Text(selectionTitle)
                if let detail = selectionDetail {
                    Text(detail)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)

            Button {
                viewModel.showNextZoom()
            } label: {
                Image(systemName: "chevron.right")
            }
            .disabled(!canSelectNext)
            .accessibilityLabel(L10n.text("StudioLabelNextZoom"))
            .help(L10n.text("StudioLabelNextZoom"))
        }
    }

    private var actionRow: some View {
        HStack(spacing: 8) {
            Button(L10n.text("StudioLabelAddZoom"), systemImage: StudioSymbol.addZoom) {
                viewModel.addZoomAtPlayhead()
            }
            .disabled(!viewModel.canAddZoomAtPlayhead)
            .help(L10n.text("StudioLabelAddAZoomAtThePlayheadZ"))

            Button(L10n.text("StudioLabelSuggestZooms"), systemImage: StudioSymbol.suggestZooms) {
                viewModel.suggestZooms()
            }
            .disabled(!viewModel.canSuggestZooms)
            .help(L10n.text("StudioLabelAddZoomsWhereYouClicked"))
        }
        .labelStyle(.titleOnly)
    }

    @ViewBuilder
    private var clickExplanation: some View {
        if !viewModel.hasClicks {
            Text(L10n.text("LaneUINoClicks"))
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    @ViewBuilder
    private var removeSuggestionsButton: some View {
        if viewModel.hasSuggestedZooms {
            Button(L10n.text("StudioLabelRemoveSuggestions"), systemImage: StudioSymbol.removeSuggestions) {
                viewModel.removeZoomSuggestions()
            }
        }
    }

    @ViewBuilder
    private var selectedZoomControls: some View {
        if let index = viewModel.selectedZoomIndex, let zoom = viewModel.selectedZoom {
            StudioSliderRow(
                title: L10n.text("LaneUIZoomLevel"),
                value: min(max(zoom.scale, 1), 5),
                range: 1...5,
                step: 0.1,
                valueText: StudioEditorModel.zoomScaleText(zoom.scale),
                onChange: { viewModel.setSelectedZoomScale($0) },
                onEditingChanged: { gestureChanged($0) }
            )
            StudioInspectorSection(title: L10n.text("StudioLabelFocus")) {
                if !viewModel.isFlatTimelineClip {
                    Picker(L10n.text("StudioLabelFocus"), selection: focusModeBinding(zoom: zoom)) {
                        Text(L10n.text("StudioLabelFixedPoint")).tag(StudioZoomFocusMode.point)
                        Text(L10n.text("StudioLabelFollowPointer")).tag(StudioZoomFocusMode.cursor)
                    }
                    .pickerStyle(.segmented)
                    .labelsHidden()
                    .accessibilityLabel(L10n.text("StudioLabelFocus"))
                    .help(L10n.text("StudioLabelZoomInOnOnePointOrKeep"))
                    .disabled(!viewModel.hasPointerPositions && zoom.focus.mode == .point)
                    pointerExplanation
                }
                focusControls(index: index)
            }
            timingSection(zoom: zoom)
            Button(L10n.text("StudioLabelDeleteZoom"), systemImage: StudioSymbol.delete, role: .destructive) {
                viewModel.removeSelectedZoom()
            }
            .help(L10n.text("StudioLabelDeleteThisZoomDelete"))
        }
    }

    private func timingSection(zoom: StudioZoom) -> some View {
        StudioInspectorSection(title: L10n.text("LaneUITiming")) {
            timeRow(
                title: L10n.text("LaneUIStart"),
                time: zoom.start,
                accessibilityLabel: L10n.text("LaneUIStart"),
                nudgeForward: { viewModel.nudgeSelectedZoomStart(by: 0.1) },
                nudgeBackward: { viewModel.nudgeSelectedZoomStart(by: -0.1) },
                setAtPlayhead: { viewModel.setSelectedZoomStartAtPlayhead() },
                buttonTitle: L10n.text("LaneUIStartAtPlayhead"),
                help: L10n.text("LaneUIZoomAtStart")
            )
            timeRow(
                title: L10n.text("LaneUIEnd"),
                time: zoom.end,
                accessibilityLabel: L10n.text("LaneUIEnd"),
                nudgeForward: { viewModel.nudgeSelectedZoomEnd(by: 0.1) },
                nudgeBackward: { viewModel.nudgeSelectedZoomEnd(by: -0.1) },
                setAtPlayhead: { viewModel.setSelectedZoomEndAtPlayhead() },
                buttonTitle: L10n.text("LaneUIEndAtPlayhead"),
                help: L10n.text("LaneUIZoomAtEnd")
            )
            StudioSliderRow(
                title: L10n.text("LaneUIZoomInTime"),
                value: zoom.easeIn,
                range: 0...3,
                step: 0.1,
                valueText: secondsValueText(zoom.easeIn),
                onChange: { viewModel.setSelectedZoomEaseIn($0) },
                onEditingChanged: { gestureChanged($0) }
            )
            StudioSliderRow(
                title: L10n.text("LaneUIZoomOutTime"),
                value: zoom.easeOut,
                range: 0...3,
                step: 0.1,
                valueText: secondsValueText(zoom.easeOut),
                onChange: { viewModel.setSelectedZoomEaseOut($0) },
                onEditingChanged: { gestureChanged($0) }
            )
        }
    }

    @ViewBuilder
    private var pointerExplanation: some View {
        if !viewModel.hasPointerPositions {
            Text(L10n.text("LaneUINoPointer"))
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    @ViewBuilder
    private func focusControls(index: Int) -> some View {
        if let zoom = viewModel.selectedZoom,
           zoom.focus.mode == .point,
           let pad = viewModel.editor?.zoomPad(at: index) {
            StudioFocusPad(
                pad: pad,
                onBegan: { viewModel.beginGesture() },
                onChanged: { x, y in viewModel.setSelectedZoomFocusOnPad(x: x, y: y) },
                onEnded: { viewModel.endGesture() }
            )
            StudioSliderRow(
                title: L10n.text("LaneUIHorizontal"),
                value: pad.focusX,
                range: 0...1,
                step: 0.01,
                valueText: percentText(pad.focusX),
                onChange: { viewModel.setSelectedZoomFocusOnPad(x: $0, y: pad.focusY) },
                onEditingChanged: { gestureChanged($0) }
            )
            StudioSliderRow(
                title: L10n.text("LaneUIVertical"),
                value: pad.focusY,
                range: 0...1,
                step: 0.01,
                valueText: percentText(pad.focusY),
                onChange: { viewModel.setSelectedZoomFocusOnPad(x: pad.focusX, y: $0) },
                onEditingChanged: { gestureChanged($0) }
            )
        }
    }

    private func timeRow(
        title: String,
        time: Double,
        accessibilityLabel: String,
        nudgeForward: @escaping () -> Void,
        nudgeBackward: @escaping () -> Void,
        setAtPlayhead: @escaping () -> Void,
        buttonTitle: String,
        help: String
    ) -> some View {
        HStack(spacing: 8) {
            Text(title)
            Spacer()
            Text(StudioLaneText.seconds(time))
                .font(.caption.monospacedDigit())
                .foregroundStyle(.secondary)
            Stepper("", onIncrement: nudgeForward, onDecrement: nudgeBackward)
                .labelsHidden()
                .accessibilityLabel(accessibilityLabel)
                .accessibilityValue(StudioLaneText.seconds(time))
            Button(L10n.text("StudioLabelAtPlayhead")) {
                setAtPlayhead()
            }
            .controlSize(.small)
            .help(help)
            .accessibilityLabel(buttonTitle)
        }
    }

    @ViewBuilder
    private var noSelectionText: some View {
        if viewModel.zooms.isEmpty {
            Text(L10n.text("LaneUIEmptyZoomHelp"))
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        } else if viewModel.selectedZoom == nil {
            Text(L10n.text("StudioLabelSelectAZoomOnTheTimelineOr"))
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    private var canSelectPrevious: Bool {
        viewModel.isEditable && viewModel.editor?.zoomIndex(before: viewModel.selectedZoomIndex, playhead: viewModel.playhead) != nil
    }

    private var canSelectNext: Bool {
        viewModel.isEditable && viewModel.editor?.zoomIndex(after: viewModel.selectedZoomIndex, playhead: viewModel.playhead) != nil
    }

    private var selectionTitle: String {
        if let index = viewModel.selectedZoomIndex, viewModel.selectedZoom != nil {
            return L10n.format("LaneUIZoomPosition", index + 1, viewModel.zooms.count)
        }
        if viewModel.zooms.isEmpty {
            return L10n.text("LaneUINoZooms")
        }
        return L10n.format("LaneUIZooms", viewModel.zooms.count)
    }

    private var selectionDetail: String? {
        guard let zoom = viewModel.selectedZoom else { return nil }
        let range = StudioLaneText.range(zoom.start, zoom.end)
        return zoom.origin == .auto ? L10n.format("LaneUISuggested", range) : range
    }

    private func focusModeBinding(zoom: StudioZoom) -> Binding<StudioZoomFocusMode> {
        Binding(
            get: { zoom.focus.mode },
            set: { viewModel.setSelectedZoomFocusMode($0) }
        )
    }

    private func gestureChanged(_ isEditing: Bool) {
        if isEditing {
            viewModel.beginGesture()
        } else {
            viewModel.endGesture()
        }
    }

    private func percentText(_ fraction: Double) -> String {
        StudioEditorModel.percentText(fraction)
    }

    private func secondsValueText(_ value: Double) -> String {
        StudioLaneText.duration(value)
    }
}

// MARK: - Focus Pad

/// A small picture of the screen, or of its crop, with the part a zoom holds drawn as a rectangle
/// and the point it looks at as a dot. Dragging in it moves the point. The Horizontal and Vertical
/// sliders under it do the same, so it is hidden from VoiceOver.
struct StudioFocusPad: View {
    let pad: StudioZoomPad
    let onBegan: () -> Void
    let onChanged: (Double, Double) -> Void
    let onEnded: () -> Void

    @State private var isDragging = false

    private static let maximumWidth: CGFloat = 288
    private static let maximumHeight: CGFloat = 160

    var body: some View {
        let ratio = CGFloat(safeAspectRatio)

        // As wide as the room it is given, never wider than `maximumWidth` nor higher than
        // `maximumHeight`, in the pad's shape. The room shrinks when the inspector shows a
        // scroll bar, so a fixed width would push the whole inspector wider.
        Color.clear
            .aspectRatio(ratio, contentMode: .fit)
            .frame(maxWidth: min(Self.maximumWidth, Self.maximumHeight * ratio))
            .overlay {
                GeometryReader { proxy in
                    let size = proxy.size
                    ZStack(alignment: .topLeading) {
                        RoundedRectangle(cornerRadius: 4)
                            .fill(Color.primary.opacity(0.08))
                            .overlay {
                                RoundedRectangle(cornerRadius: 4)
                                    .strokeBorder(Color.primary.opacity(0.25), lineWidth: 1)
                            }
                        windowRect(size: size)
                        focusDot(size: size)
                    }
                    .frame(width: size.width, height: size.height, alignment: .topLeading)
                    .contentShape(Rectangle())
                    .gesture(dragGesture(size: size))
                }
            }
            .frame(maxWidth: .infinity)
            .help(L10n.text("LaneUIFocusPad"))
            .accessibilityHidden(true)
    }

    private func windowRect(size: CGSize) -> some View {
        Rectangle()
            .fill(Color.accentColor.opacity(0.2))
            .overlay {
                Rectangle()
                    .strokeBorder(Color.accentColor, lineWidth: 1.5)
            }
            .frame(
                width: max(0, CGFloat(pad.window.width) * size.width),
                height: max(0, CGFloat(pad.window.height) * size.height)
            )
            .offset(
                x: CGFloat(min(max(pad.window.x, 0), 1)) * size.width,
                y: CGFloat(min(max(pad.window.y, 0), 1)) * size.height
            )
    }

    private func focusDot(size: CGSize) -> some View {
        Circle()
            .fill(Color.accentColor)
            .overlay {
                Circle()
                    .strokeBorder(Color.white, lineWidth: 1)
            }
            .frame(width: 8, height: 8)
            .offset(
                x: CGFloat(min(max(pad.focusX, 0), 1)) * size.width - 4,
                y: CGFloat(min(max(pad.focusY, 0), 1)) * size.height - 4
            )
    }

    private func dragGesture(size: CGSize) -> some Gesture {
        DragGesture(minimumDistance: 0)
            .onChanged { value in
                if !isDragging {
                    isDragging = true
                    onBegan()
                }
                let x = size.width > 0 ? Double(value.location.x / size.width) : 0
                let y = size.height > 0 ? Double(value.location.y / size.height) : 0
                onChanged(min(max(x, 0), 1), min(max(y, 0), 1))
            }
            .onEnded { _ in
                if isDragging {
                    onEnded()
                }
                isDragging = false
            }
    }

    private var safeAspectRatio: Double {
        pad.aspectRatio.isFinite && pad.aspectRatio > 0 ? pad.aspectRatio : 16.0 / 9.0
    }
}
