import Foundation
import SwiftUI

// MARK: - Speed Timeline

/// The speed changes as blocks along the recording, in source time, lined up with the other
/// timeline lanes. Pressing a block selects its speed change, dragging it moves it, and dragging
/// one of its ends changes where the video starts or stops playing at another speed.
struct StudioSpeedLane: View {
    @ObservedObject var viewModel: StudioViewModel
    let window: StudioTimeWindow
    @State private var drag: StudioLaneBlockDrag<StudioSpeedRange>?
    @State private var isTrackDragging = false
    @State private var hoveredIndex: Int?
    @GestureState private var holdingBlock = false
    @Environment(\.studioDragGuide) private var dragGuide

    private static let space = "studioSpeedLane"

    var body: some View {
        GeometryReader { proxy in
            let width = proxy.size.width
            let usable = max(1, width - StudioTimelineMetrics.edgeInset * 2)

            ZStack(alignment: .topLeading) {
                track(usable: usable)
                speedBlocks(height: proxy.size.height, usable: usable)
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

    private func speedBlocks(height: CGFloat, usable: CGFloat) -> some View {
        ForEach(Array(viewModel.speedChanges.enumerated()), id: \.offset) { index, speed in
            let draft = drag?.index == index ? drag?.draft : nil
            let x0 = window.blockX(draft?.start ?? speed.start, usable: usable)
            let x1 = window.blockX(draft?.end ?? speed.end, usable: usable)
            let drawnWidth = max(10, x1 - x0)
            let x = (x0 + x1 - drawnWidth) / 2
            let isSelected = viewModel.selectedSpeedIndex == index
            let blockHeight = max(0, height - 4)
            // A narrow block that is selected has its handles outside its ends, and is that
            // much wider to press.
            let outset = CGFloat(StudioEditorModel.laneHandleOutset(blockWidth: Double(drawnWidth), isSelected: isSelected))
            ZStack {
                block(index: index, speed: speed, width: drawnWidth, height: blockHeight)
                StudioLaneBlockHandles(
                    blockWidth: drawnWidth,
                    height: blockHeight,
                    fill: Color.orange.opacity(0.9),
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
            .zIndex(isSelected ? 1 : 0)
            .gesture(
                blockGesture(index: index, speed: speed, x: x, width: drawnWidth, usable: usable)
            )
        }
    }

    private func block(index: Int, speed: StudioSpeedRange, width: CGFloat, height: CGFloat) -> some View {
        let isSelected = viewModel.selectedSpeedIndex == index
        let foreground = isSelected ? Color.black : Color.primary

        return RoundedRectangle(cornerRadius: 4)
            .fill(Color.orange.opacity(isSelected ? 0.9 : 0.3))
            .overlay {
                if isSelected {
                    RoundedRectangle(cornerRadius: 4)
                        .strokeBorder(Color.primary.opacity(0.8), lineWidth: 1)
                }
            }
            .frame(width: width, height: height)
            .overlay {
                HStack(spacing: 4) {
                    if width >= 22 {
                        Image(systemName: speed.rate > 1 ? "hare.fill" : "tortoise.fill")
                    }
                    if width >= 56 {
                        Text(StudioEditorModel.speedRateText(speed.rate))
                            .font(.caption2.weight(.semibold))
                    }
                }
                .foregroundStyle(foreground)
                .allowsHitTesting(false)
            }
            .contentShape(Rectangle())
            .help(
                StudioEditorModel.laneBlockHasInsideHandles(blockWidth: Double(width)) || isSelected
                    ? L10n.text("LaneUISpeedDrag")
                    : L10n.text("LaneUISpeedSelect")
            )
            .accessibilityElement()
            .accessibilityLabel(L10n.format("LaneUISpeedDescription", StudioEditorModel.speedRateText(speed.rate), StudioLaneText.range(speed.start, speed.end)))
            .accessibilityValue(StudioLaneText.selection(isSelected))
            .accessibilityAddTraits(.isButton)
            .accessibilityAction {
                _ = viewModel.selectAndShowSpeed(index)
            }
    }

    private func blockGesture(
        index: Int,
        speed: StudioSpeedRange,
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
                        isSelected: viewModel.selectedSpeedIndex == index
                    )
                    drag = StudioLaneBlockDrag(index: index, part: part, original: speed, start: speed.start, end: speed.end)
                    viewModel.selectSpeed(index)
                    viewModel.scrub(to: window.time(at: value.location.x, usable: usable))
                }

                guard var current = drag else { return }
                if !current.hasMoved {
                    guard abs(value.translation.width) >= 3 else { return }
                    current.hasMoved = true
                    viewModel.beginGesture()
                }
                // Where the speed change has no room, or would leave too little video, the last
                // place it could go stays drawn.
                let time = current.time(delta: Double(value.translation.width / usable) * window.span)
                if let timing = viewModel.editor?.speedTiming(at: current.index, part: current.part, to: time) {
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
                guard let time = current.draftTime, viewModel.speedChanges.indices.contains(current.index),
                      viewModel.speedChanges[current.index] == current.original else { return }
                switch current.part {
                case .body: viewModel.moveSpeed(at: current.index, to: time)
                case .start: viewModel.setSpeedStart(at: current.index, to: time)
                case .end: viewModel.setSpeedEnd(at: current.index, to: time)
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

// MARK: - Speed Inspector

/// The Speed panel of the inspector: stepping through speed changes, adding one at the
/// playhead, and editing the selected speed change's rate, start and end without a pointer.
struct StudioSpeedInspectorSection: View {
    @ObservedObject var viewModel: StudioViewModel

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            navigationRow
            addButton
            noSelectionText
        }
        selectedSpeedControls
    }

    private var navigationRow: some View {
        HStack(spacing: 8) {
            Button {
                viewModel.showPreviousSpeed()
            } label: {
                Image(systemName: "chevron.left")
            }
            .disabled(!canSelectPrevious)
            .accessibilityLabel(L10n.text("StudioLabelPreviousSpeedChange"))
            .help(L10n.text("StudioLabelPreviousSpeedChange"))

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
                viewModel.showNextSpeed()
            } label: {
                Image(systemName: "chevron.right")
            }
            .disabled(!canSelectNext)
            .accessibilityLabel(L10n.text("StudioLabelNextSpeedChange"))
            .help(L10n.text("StudioLabelNextSpeedChange"))
        }
    }

    private var addButton: some View {
        Button(L10n.text("StudioLabelAddSpeedChange"), systemImage: StudioSymbol.addSpeed) {
            viewModel.addSpeedAtPlayhead()
        }
        .disabled(!viewModel.canAddSpeedAtPlayhead)
        .help(L10n.text("StudioLabelPlayTwoSecondsOfTheVideoTwice"))
    }

    @ViewBuilder
    private var selectedSpeedControls: some View {
        if let speed = viewModel.selectedSpeed {
            StudioSliderRow(
                title: L10n.text("StudioLabelSpeed"),
                value: speed.rate,
                range: 0.25...8,
                step: 0.25,
                valueText: StudioEditorModel.speedRateText(speed.rate),
                onChange: { viewModel.setSelectedSpeedRate($0) },
                onEditingChanged: { isEditing in
                    if isEditing {
                        viewModel.beginGesture()
                    } else {
                        viewModel.endGesture()
                    }
                }
            )
            .help(L10n.text("StudioLabelHowFastThisPartOfTheVideo"))

            StudioInspectorSection(title: L10n.text("LaneUITiming")) {
                timeRow(
                    title: L10n.text("LaneUIStart"),
                    time: speed.start,
                    accessibilityLabel: L10n.text("LaneUISpeedStart"),
                    nudgeForward: { viewModel.nudgeSelectedSpeedStart(by: 0.1) },
                    nudgeBackward: { viewModel.nudgeSelectedSpeedStart(by: -0.1) },
                    setAtPlayhead: { viewModel.setSelectedSpeedStartAtPlayhead() },
                    buttonTitle: L10n.text("LaneUISpeedAtStart"),
                    help: L10n.text("LaneUISpeedAtStart")
                )
                timeRow(
                    title: L10n.text("LaneUIEnd"),
                    time: speed.end,
                    accessibilityLabel: L10n.text("LaneUISpeedEnd"),
                    nudgeForward: { viewModel.nudgeSelectedSpeedEnd(by: 0.1) },
                    nudgeBackward: { viewModel.nudgeSelectedSpeedEnd(by: -0.1) },
                    setAtPlayhead: { viewModel.setSelectedSpeedEndAtPlayhead() },
                    buttonTitle: L10n.text("LaneUISpeedAtEnd"),
                    help: L10n.text("LaneUISpeedAtEnd")
                )
                let rate = speed.rate.isFinite && speed.rate > 0
                    ? StudioCanvasMath.clamped(speed.rate, StudioTimeMap.slowestRate, StudioTimeMap.fastestRate) : 1
                let length = max(0, speed.end - speed.start)
                Text(L10n.format("LaneUISpeedLength", StudioLaneText.seconds(length), StudioLaneText.seconds(length / rate)))
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            Text(L10n.text("LaneUISilentSpeed"))
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            Button(L10n.text("StudioLabelDeleteSpeedChange"), systemImage: StudioSymbol.delete, role: .destructive) {
                viewModel.removeSelectedSpeed()
            }
            .help(L10n.text("StudioLabelDeleteThisSpeedChangeSoThisPart"))
        }
    }

    @ViewBuilder
    private var noSelectionText: some View {
        if viewModel.speedChanges.isEmpty {
            Text(L10n.text("LaneUIEmptySpeedHelp"))
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        } else if viewModel.selectedSpeed == nil {
            Text(L10n.text("LaneUISelectSpeed"))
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
        viewModel.isEditable && viewModel.editor?.speedIndex(before: viewModel.selectedSpeedIndex, playhead: viewModel.playhead) != nil
    }

    private var canSelectNext: Bool {
        viewModel.isEditable && viewModel.editor?.speedIndex(after: viewModel.selectedSpeedIndex, playhead: viewModel.playhead) != nil
    }

    private var selectionTitle: String {
        if let index = viewModel.selectedSpeedIndex, viewModel.selectedSpeed != nil {
            return L10n.format("LaneUISpeedPosition", index + 1, viewModel.speedChanges.count)
        }
        if viewModel.speedChanges.isEmpty {
            return L10n.text("LaneUINoSpeed")
        }
        return L10n.format("LaneUISpeedChanges", viewModel.speedChanges.count)
    }

    private var selectionDetail: String? {
        guard let speed = viewModel.selectedSpeed else { return nil }
        return StudioLaneText.range(speed.start, speed.end)
    }
}
