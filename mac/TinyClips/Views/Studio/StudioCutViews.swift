import Foundation
import SwiftUI

// MARK: - Cut Timeline

/// The cuts as blocks along the recording, in source time, lined up with the other timeline
/// lanes. Pressing a block selects its cut, dragging it moves the cut, and dragging one of its
/// ends changes where the video starts or stops leaving source time out.
struct StudioCutLane: View {
    @ObservedObject var viewModel: StudioViewModel
    let window: StudioTimeWindow
    @State private var drag: StudioLaneBlockDrag<StudioTimeRange>?
    @State private var isTrackDragging = false
    @State private var hoveredIndex: Int?
    @GestureState private var holdingBlock = false
    @Environment(\.studioDragGuide) private var dragGuide

    private static let space = "studioCutLane"

    var body: some View {
        GeometryReader { proxy in
            let width = proxy.size.width
            let usable = max(1, width - StudioTimelineMetrics.edgeInset * 2)

            ZStack(alignment: .topLeading) {
                track(usable: usable)
                cutBlocks(height: proxy.size.height, usable: usable)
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

    private func cutBlocks(height: CGFloat, usable: CGFloat) -> some View {
        ForEach(Array(viewModel.cuts.enumerated()), id: \.offset) { index, cut in
            let shown = (drag?.index == index ? drag?.draft : nil) ?? cut
            let x0 = window.blockX(shown.start, usable: usable)
            let x1 = window.blockX(shown.end, usable: usable)
            let drawnWidth = max(10, x1 - x0)
            let x = (x0 + x1 - drawnWidth) / 2
            let isSelected = viewModel.selectedCutIndex == index
            let blockHeight = max(0, height - 4)
            // A narrow block that is selected has its handles outside its ends, and is that
            // much wider to press.
            let outset = CGFloat(StudioEditorModel.laneHandleOutset(blockWidth: Double(drawnWidth), isSelected: isSelected))
            ZStack {
                block(index: index, cut: shown, width: drawnWidth, height: blockHeight)
                StudioLaneBlockHandles(
                    blockWidth: drawnWidth,
                    height: blockHeight,
                    fill: Color.primary.opacity(0.7),
                    foreground: isSelected ? Color(nsColor: .windowBackgroundColor) : Color.primary,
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
                blockGesture(index: index, cut: cut, x: x, width: drawnWidth, usable: usable)
            )
        }
    }

    private func block(index: Int, cut: StudioTimeRange, width: CGFloat, height: CGFloat) -> some View {
        let isSelected = viewModel.selectedCutIndex == index

        // A selected block is filled with the text color, dark in a light window and light in a
        // dark one, so what is written on it takes the window's background color.
        let foreground = isSelected ? Color(nsColor: .windowBackgroundColor) : Color.primary

        return RoundedRectangle(cornerRadius: 4)
            .fill(Color.primary.opacity(isSelected ? 0.7 : 0.22))
            .overlay {
                if isSelected {
                    RoundedRectangle(cornerRadius: 4)
                        .strokeBorder(Color.primary, lineWidth: 1)
                }
            }
            .frame(width: width, height: height)
            .overlay {
                HStack(spacing: 4) {
                    if width >= 22 {
                        Image(systemName: "scissors")
                    }
                    if width >= 56 {
                        Text(StudioLaneText.duration(cut.end - cut.start))
                            .font(.caption2.weight(.semibold))
                    }
                }
                .foregroundStyle(foreground)
                .allowsHitTesting(false)
            }
            .contentShape(Rectangle())
            .help(
                StudioEditorModel.laneBlockHasInsideHandles(blockWidth: Double(width)) || isSelected
                    ? L10n.text("LaneUICutDrag")
                    : L10n.text("LaneUICutSelect")
            )
            .accessibilityElement()
            .accessibilityLabel(L10n.format("LaneUICutDescription", StudioLaneText.range(cut.start, cut.end)))
            .accessibilityValue(StudioLaneText.selection(isSelected))
            .accessibilityAddTraits(.isButton)
            .accessibilityAction {
                _ = viewModel.selectAndShowCut(index)
            }
    }

    private func blockGesture(
        index: Int,
        cut: StudioTimeRange,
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
                        isSelected: viewModel.selectedCutIndex == index
                    )
                    drag = StudioLaneBlockDrag(index: index, part: part, original: cut, start: cut.start, end: cut.end)
                    viewModel.selectCut(index)
                    viewModel.scrub(to: window.time(at: value.location.x, usable: usable))
                }

                guard var current = drag else { return }
                if !current.hasMoved {
                    guard abs(value.translation.width) >= 3 else { return }
                    current.hasMoved = true
                    viewModel.beginGesture()
                }
                // Where the cut has no room, or would leave too little video, the last place it
                // could go stays drawn.
                let time = current.time(delta: Double(value.translation.width / usable) * window.span)
                if let timing = viewModel.editor?.cutTiming(at: current.index, part: current.part, to: time) {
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
                guard let time = current.draftTime, viewModel.cuts.indices.contains(current.index),
                      viewModel.cuts[current.index] == current.original else { return }
                switch current.part {
                case .body: viewModel.moveCut(at: current.index, to: time)
                case .start: viewModel.setCutStart(at: current.index, to: time)
                case .end: viewModel.setCutEnd(at: current.index, to: time)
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

// MARK: - Cut Inspector

/// The Cut panel of the inspector: stepping through cuts, adding one at the playhead, and
/// editing the selected cut's start and end without a pointer.
struct StudioCutInspectorSection: View {
    @ObservedObject var viewModel: StudioViewModel

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            navigationRow
            addButton
            noSelectionText
        }
        selectedCutControls
    }

    private var navigationRow: some View {
        HStack(spacing: 8) {
            Button {
                viewModel.showPreviousCut()
            } label: {
                Image(systemName: "chevron.left")
            }
            .disabled(!canSelectPrevious)
            .accessibilityLabel(L10n.text("StudioLabelPreviousCut"))
            .help(L10n.text("StudioLabelPreviousCut"))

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
                viewModel.showNextCut()
            } label: {
                Image(systemName: "chevron.right")
            }
            .disabled(!canSelectNext)
            .accessibilityLabel(L10n.text("StudioLabelNextCut"))
            .help(L10n.text("StudioLabelNextCut"))
        }
    }

    private var addButton: some View {
        Button(L10n.text("StudioLabelAddCut"), systemImage: StudioSymbol.addCut) {
            viewModel.addCutAtPlayhead()
        }
        .disabled(!viewModel.canAddCutAtPlayhead)
        .help(L10n.text("LaneUICutHelp"))
    }

    @ViewBuilder
    private var selectedCutControls: some View {
        if let cut = viewModel.selectedCut {
            StudioInspectorSection(title: L10n.text("LaneUITiming")) {
                timeRow(
                    title: L10n.text("LaneUIStart"),
                    time: cut.start,
                    accessibilityLabel: L10n.text("LaneUICutStart"),
                    nudgeForward: { viewModel.nudgeSelectedCutStart(by: 0.1) },
                    nudgeBackward: { viewModel.nudgeSelectedCutStart(by: -0.1) },
                    setAtPlayhead: { viewModel.setSelectedCutStartAtPlayhead() },
                    buttonTitle: L10n.text("LaneUICutAtStart"),
                    help: L10n.text("LaneUICutAtStart")
                )
                timeRow(
                    title: L10n.text("LaneUIEnd"),
                    time: cut.end,
                    accessibilityLabel: L10n.text("LaneUICutEnd"),
                    nudgeForward: { viewModel.nudgeSelectedCutEnd(by: 0.1) },
                    nudgeBackward: { viewModel.nudgeSelectedCutEnd(by: -0.1) },
                    setAtPlayhead: { viewModel.setSelectedCutEndAtPlayhead() },
                    buttonTitle: L10n.text("LaneUICutAtEnd"),
                    help: L10n.text("LaneUICutAtEnd")
                )
                Text(L10n.format("LaneUICutLength", StudioLaneText.seconds(max(0, cut.end - cut.start))))
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            Button(L10n.text("StudioLabelDeleteCut"), systemImage: StudioSymbol.delete, role: .destructive) {
                viewModel.removeSelectedCut()
            }
            .help(L10n.text("StudioLabelDeleteThisCutAndPutThePart"))
        }
    }

    @ViewBuilder
    private var noSelectionText: some View {
        if viewModel.cuts.isEmpty {
            Text(L10n.text("LaneUIEmptyCutHelp"))
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        } else if viewModel.selectedCut == nil {
            Text(L10n.text("LaneUISelectCut"))
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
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

    private var canSelectPrevious: Bool {
        viewModel.isEditable && viewModel.editor?.cutIndex(before: viewModel.selectedCutIndex, playhead: viewModel.playhead) != nil
    }

    private var canSelectNext: Bool {
        viewModel.isEditable && viewModel.editor?.cutIndex(after: viewModel.selectedCutIndex, playhead: viewModel.playhead) != nil
    }

    private var selectionTitle: String {
        if let index = viewModel.selectedCutIndex, viewModel.selectedCut != nil {
            return L10n.format("LaneUICutPosition", index + 1, viewModel.cuts.count)
        }
        if viewModel.cuts.isEmpty {
            return L10n.text("LaneUINoCuts")
        }
        return L10n.format("LaneUICuts", viewModel.cuts.count)
    }

    private var selectionDetail: String? {
        guard let cut = viewModel.selectedCut else { return nil }
        return StudioLaneText.range(cut.start, cut.end)
    }
}
