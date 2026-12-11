import Foundation
import SwiftUI

// MARK: - Cut Timeline

/// The cuts as blocks along the recording, in source time, lined up with the other timeline
/// lanes. Pressing a block selects its cut, dragging it moves the cut, and dragging one of its
/// ends changes where the video starts or stops leaving source time out.
struct StudioCutLane: View {
    @ObservedObject var viewModel: StudioViewModel
    @State private var drag: StudioLaneBlockDrag<StudioTimeRange>?
    @State private var isTrackDragging = false
    @State private var hoveredIndex: Int?
    @GestureState private var holdingBlock = false

    private static let space = "studioCutLane"

    var body: some View {
        GeometryReader { proxy in
            let duration = max(viewModel.editor?.sourceDuration ?? 0, 0.0001)
            let width = proxy.size.width
            let usable = max(1, width - StudioTimelineMetrics.edgeInset * 2)

            ZStack(alignment: .topLeading) {
                track(usable: usable, duration: duration)
                cutBlocks(width: width, height: proxy.size.height, usable: usable, duration: duration)
                playheadLine(usable: usable, duration: duration)
            }
            .overlay(alignment: .leading) {
                if let drag, let draft = drag.draft {
                    StudioDragTiming(range: draft, part: drag.part, scale: usable / duration, usable: usable)
                }
            }
            .onChange(of: holdingBlock) { _, active in if !active { endDrag() } }
            .onDisappear(perform: endDrag)
            .coordinateSpace(.named(Self.space))
        }
    }

    private func track(usable: CGFloat, duration: Double) -> some View {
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
                        viewModel.scrub(to: time(at: value.location.x, usable: usable, duration: duration))
                    }
                    .onEnded { _ in
                        isTrackDragging = false
                    }
            )
            .accessibilityHidden(true)
    }

    private func cutBlocks(width: CGFloat, height: CGFloat, usable: CGFloat, duration: Double) -> some View {
        ForEach(Array(viewModel.cuts.enumerated()), id: \.offset) { index, cut in
            let shown = (drag?.index == index ? drag?.draft : nil) ?? cut
            let x0 = xPosition(for: shown.start, usable: usable, duration: duration)
            let x1 = xPosition(for: shown.end, usable: usable, duration: duration)
            let drawnWidth = max(10, x1 - x0)
            let x = blockOffset(center: (x0 + x1) / 2, width: drawnWidth, laneWidth: width)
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
                blockGesture(index: index, cut: cut, x: x, width: drawnWidth, usable: usable, duration: duration)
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
                        Text(String(format: "%.1f s", max(0, cut.end - cut.start)))
                            .font(.caption2.weight(.semibold))
                    }
                }
                .foregroundStyle(foreground)
                .allowsHitTesting(false)
            }
            .contentShape(Rectangle())
            .help(
                StudioEditorModel.laneBlockHasInsideHandles(blockWidth: Double(width)) || isSelected
                    ? "Drag to move this cut. Drag the handle at either end to change where it starts or stops."
                    : "Drag to move this cut. Select it to show the handles that change where it starts or stops."
            )
            .accessibilityElement()
            .accessibilityLabel(StudioEditorModel.cutAccessibilityText(cut))
            .accessibilityValue(isSelected ? "Selected" : "Not selected")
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
        usable: CGFloat,
        duration: Double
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
                    viewModel.scrub(to: time(at: value.location.x, usable: usable, duration: duration))
                }

                guard var current = drag else { return }
                if !current.hasMoved {
                    guard abs(value.translation.width) >= 3 else { return }
                    current.hasMoved = true
                    viewModel.beginGesture()
                }
                // Where the cut has no room, or would leave too little video, the last place it
                // could go stays drawn.
                let time = current.time(delta: Double(value.translation.width / usable) * duration)
                if let timing = viewModel.editor?.cutTiming(at: current.index, part: current.part, to: time) {
                    current.draft = timing
                    current.draftTime = time
                }
                if current != drag { drag = current }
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
        if drag?.hasMoved == true { viewModel.endGesture() }
        drag = nil
    }

    private func playheadLine(usable: CGFloat, duration: Double) -> some View {
        Rectangle()
            .fill(Color.primary.opacity(0.5))
            .frame(width: 1)
            .offset(x: xPosition(for: viewModel.playhead, usable: usable, duration: duration))
            .allowsHitTesting(false)
            .accessibilityHidden(true)
    }

    private func xPosition(for time: Double, usable: CGFloat, duration: Double) -> CGFloat {
        let fraction = min(max(time / duration, 0), 1)
        return StudioTimelineMetrics.edgeInset + CGFloat(fraction) * usable
    }

    private func time(at x: CGFloat, usable: CGFloat, duration: Double) -> Double {
        let fraction = Double((x - StudioTimelineMetrics.edgeInset) / usable)
        return min(max(fraction, 0), 1) * duration
    }

    private func blockOffset(center: CGFloat, width: CGFloat, laneWidth: CGFloat) -> CGFloat {
        min(max(center - width / 2, 0), max(0, laneWidth - width))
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
            .accessibilityLabel("Previous cut")
            .help("Previous cut")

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
            .accessibilityLabel("Next cut")
            .help("Next cut")
        }
    }

    private var addButton: some View {
        Button("Add Cut", systemImage: StudioSymbol.addCut) {
            viewModel.addCutAtPlayhead()
        }
        .disabled(!viewModel.canAddCutAtPlayhead)
        .help("Cut a second out of the video at the playhead (X)")
    }

    @ViewBuilder
    private var selectedCutControls: some View {
        if let cut = viewModel.selectedCut {
            StudioInspectorSection(title: "Timing") {
                timeRow(
                    title: "Start",
                    time: cut.start,
                    accessibilityLabel: "Cut start",
                    nudgeForward: { viewModel.nudgeSelectedCutStart(by: 0.1) },
                    nudgeBackward: { viewModel.nudgeSelectedCutStart(by: -0.1) },
                    setAtPlayhead: { viewModel.setSelectedCutStartAtPlayhead() },
                    buttonTitle: "Start cut at playhead",
                    help: "Start this cut at the playhead"
                )
                timeRow(
                    title: "End",
                    time: cut.end,
                    accessibilityLabel: "Cut end",
                    nudgeForward: { viewModel.nudgeSelectedCutEnd(by: 0.1) },
                    nudgeBackward: { viewModel.nudgeSelectedCutEnd(by: -0.1) },
                    setAtPlayhead: { viewModel.setSelectedCutEndAtPlayhead() },
                    buttonTitle: "End cut at playhead",
                    help: "End this cut at the playhead"
                )
                Text(StudioEditorModel.cutLengthText(cut))
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            Button("Delete Cut", systemImage: StudioSymbol.delete, role: .destructive) {
                viewModel.removeSelectedCut()
            }
            .help("Delete this cut and put the part it removed back in the video (Delete)")
        }
    }

    @ViewBuilder
    private var noSelectionText: some View {
        if viewModel.cuts.isEmpty {
            Text("Press X or Add Cut to cut a second out of the video at the playhead.")
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        } else if viewModel.selectedCut == nil {
            Text("Select a cut on the timeline, or step to one with the arrows above.")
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
            Text(StudioEditorModel.secondsText(time))
                .font(.caption.monospacedDigit())
                .foregroundStyle(.secondary)
            Stepper("", onIncrement: nudgeForward, onDecrement: nudgeBackward)
                .labelsHidden()
                .accessibilityLabel(accessibilityLabel)
                .accessibilityValue(StudioEditorModel.secondsText(time))
            Button("At Playhead") {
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
            return StudioEditorModel.cutPositionText(index: index, count: viewModel.cuts.count)
        }
        if viewModel.cuts.isEmpty {
            return "No cuts yet"
        }
        return viewModel.cuts.count == 1 ? "1 cut" : "\(viewModel.cuts.count) cuts"
    }

    private var selectionDetail: String? {
        guard let cut = viewModel.selectedCut else { return nil }
        return StudioEditorModel.cutRangeText(cut)
    }
}
