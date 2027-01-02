import Foundation
import SwiftUI

// MARK: - Scene Timeline

/// The scenes as blocks along the recording, in source time, lined up with the zoom lane and the
/// trim bar under it. Pressing a block moves the playhead there, which makes that scene the
/// current one, and dragging the line between two blocks changes when the later scene begins.
/// The Scene section of the inspector does the same without a pointer.
struct StudioSceneLane: View {
    @ObservedObject var viewModel: StudioViewModel
    let window: StudioTimeWindow
    @State private var drag: SceneDrag?
    @GestureState private var holdingBlock = false
    @Environment(\.studioDragGuide) private var dragGuide

    private static let space = "studioSceneLane"

    /// A press on a block. It moves the playhead, or becomes a drag of a scene's start once the
    /// pointer has moved. While it is dragged the lane draws where the scene would start, and the
    /// project is edited once, when the drag is let go.
    private struct SceneDrag: Equatable {
        /// The scene whose start is dragged, or nil when the press only moves the playhead.
        var startIndex: Int?

        /// That scene's start when the press began. The drag is measured from it, so it does not
        /// add up rounding from one step to the next.
        var start: Double
        var hasMoved = false

        /// The scenes when the press began. The edit on release is made only while they are the same.
        var scenes: [StudioScene] = []

        /// Where the scene is drawn to start, as the pointer last had it somewhere it can start.
        var draft: Double?
    }

    var body: some View {
        GeometryReader { proxy in
            let width = proxy.size.width
            let usable = max(1, width - StudioTimelineMetrics.edgeInset * 2)

            ZStack(alignment: .topLeading) {
                sceneBlocks(height: proxy.size.height, usable: usable)
                playheadLine(usable: usable)
                StudioDragGuideLine(window: window, usable: usable)
            }
            .overlay(alignment: .leading) {
                if let drag, let draft = drag.draft, let index = drag.startIndex,
                   let range = drawnRange(at: index) {
                    StudioDragTiming(range: StudioTimeRange(start: draft, end: range.end), part: .start,
                                     window: window, usable: usable)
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

    private func sceneBlocks(height: CGFloat, usable: CGFloat) -> some View {
        ForEach(Array(viewModel.scenes.enumerated()), id: \.offset) { index, scene in
            sceneBlock(index: index, scene: scene, height: height, usable: usable)
        }
    }

    /// One scene, from a point after its start to a point before its end, so neighbors have a gap
    /// between them.
    @ViewBuilder
    private func sceneBlock(
        index: Int,
        scene: StudioScene,
        height: CGFloat,
        usable: CGFloat
    ) -> some View {
        if let range = drawnRange(at: index) {
            let x0 = window.blockX(range.start, usable: usable)
            let x1 = window.blockX(range.end, usable: usable)
            let x = x0 + 1
            let drawnWidth = max(4, x1 - x0 - 2)
            block(index: index, scene: scene, width: drawnWidth, height: height)
                .offset(x: x)
                .gesture(
                    blockGesture(index: index, range: range, x: x, width: drawnWidth, usable: usable)
                )
        }
    }

    /// Where a scene is drawn: where it is, or, while the line before or after it is dragged,
    /// where the drag has that line.
    private func drawnRange(at index: Int) -> (start: Double, end: Double)? {
        guard var range = viewModel.editor?.sceneRange(at: index) else { return nil }
        if let startIndex = drag?.startIndex, let draft = drag?.draft {
            if index == startIndex { range.start = draft }
            if index + 1 == startIndex { range.end = draft }
        }
        return range
    }

    private func block(index: Int, scene: StudioScene, width: CGFloat, height: CGFloat) -> some View {
        let isCurrent = index == viewModel.currentSceneIndex
        let shownLayout: StudioLayout = viewModel.hasCamera ? scene.layout : .screen

        return RoundedRectangle(cornerRadius: 4)
            .fill(isCurrent ? Color.accentColor.opacity(0.30) : Color.primary.opacity(0.10))
            .overlay {
                if isCurrent {
                    RoundedRectangle(cornerRadius: 4)
                        .strokeBorder(Color.accentColor, lineWidth: 1)
                }
            }
            .frame(width: width, height: height)
            .overlay(alignment: .leading) {
                grip(index: index, width: width, height: height)
            }
            .overlay {
                if width >= 52 {
                    Text(StudioLaneText.layout(shownLayout))
                        .font(.caption2.weight(.semibold))
                        .lineLimit(1)
                        .padding(.horizontal, 8)
                        .allowsHitTesting(false)
                }
            }
            .contentShape(Rectangle())
            .help(L10n.text("LaneUISceneHelp"))
            .accessibilityElement()
            .accessibilityLabel(viewModel.editor?.sceneRange(at: index).map {
                L10n.format("LaneUISceneDescription", index + 1, viewModel.scenes.count,
                            StudioLaneText.layout(shownLayout), StudioLaneText.range($0.start, $0.end))
            } ?? "")
            .accessibilityValue(isCurrent ? L10n.text("LaneUICurrentScene") : "")
            .accessibilityAddTraits(.isButton)
            .accessibilityAction {
                if viewModel.showScene(index) {
                    viewModel.showInspectorPanel(.scene)
                }
            }
    }

    /// A mark at the start of every scene but the first, which shows what can be dragged.
    @ViewBuilder
    private func grip(index: Int, width: CGFloat, height: CGFloat) -> some View {
        if index >= 1, width >= 16 {
            Capsule()
                .fill(Color.primary.opacity(0.45))
                .frame(width: 2, height: max(0, height / 2))
                .padding(.leading, 4)
                .allowsHitTesting(false)
        }
    }

    private func blockGesture(
        index: Int,
        range: (start: Double, end: Double),
        x: CGFloat,
        width: CGFloat,
        usable: CGFloat
    ) -> some Gesture {
        DragGesture(minimumDistance: 0, coordinateSpace: .named(Self.space))
            .updating($holdingBlock) { _, held, _ in held = true }
            .onChanged { value in
                if drag == nil {
                    var pressed = pressedPart(index: index, range: range, localX: value.startLocation.x - x, width: width)
                    pressed.scenes = viewModel.scenes
                    drag = pressed
                    viewModel.showInspectorPanel(.scene)
                }

                guard var current = drag else { return }
                guard let startIndex = current.startIndex else {
                    viewModel.scrub(to: window.time(at: value.location.x, usable: usable))
                    return
                }

                if !current.hasMoved {
                    guard abs(value.translation.width) >= 3 else { return }
                    current.hasMoved = true
                    viewModel.beginGesture()
                }

                // A scene keeps its place in the list while its start is dragged, because the
                // model stops it short of its neighbors. Where it has no room, the last place it
                // could start stays drawn.
                let delta = Double(value.translation.width / usable) * window.span
                if let start = viewModel.editor?.sceneStartTiming(at: startIndex, to: current.start + delta) {
                    current.draft = start
                }
                if current != drag {
                    drag = current
                    dragGuide?.show(at: current.draft, viewModel: viewModel)
                }
            }
            .onEnded { value in
                guard let current = drag else { return }
                defer { endDrag() }
                guard let startIndex = current.startIndex else { return }
                guard current.hasMoved else {
                    // A press near a start that did not become a drag is a press on the lane.
                    viewModel.scrub(to: window.time(at: value.location.x, usable: usable))
                    return
                }
                guard let draft = current.draft, viewModel.scenes == current.scenes else { return }
                viewModel.setSceneStart(at: startIndex, to: draft)
            }
    }

    private func endDrag() {
        if drag?.hasMoved == true {
            dragGuide?.clear()
            viewModel.endGesture()
        }
        drag = nil
    }

    /// What a press on a block takes hold of: the start of the block's own scene near its left
    /// edge, the start of the next scene near its right edge, and otherwise the playhead. So the
    /// line between two blocks can be taken from either side.
    private func pressedPart(
        index: Int,
        range: (start: Double, end: Double),
        localX: CGFloat,
        width: CGFloat
    ) -> SceneDrag {
        guard width >= 16 else {
            return SceneDrag(startIndex: nil, start: range.start)
        }
        if index >= 1, localX <= 8 {
            return SceneDrag(startIndex: index, start: range.start)
        }
        if index + 1 < viewModel.scenes.count, localX >= width - 4 {
            return SceneDrag(startIndex: index + 1, start: range.end)
        }
        return SceneDrag(startIndex: nil, start: range.start)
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

// MARK: - Scene Inspector

/// The Scene panel of the inspector: stepping from scene to scene, the current scene's layout,
/// splitting it, and when it starts, how it is entered, and deleting it. The current scene is the
/// one the playhead is in. Only a recording with a camera has scenes to arrange.
struct StudioSceneInspectorSection: View {
    @ObservedObject var viewModel: StudioViewModel

    var body: some View {
        navigationRow
        StudioInspectorSection(title: L10n.text("StudioLabelLayout")) {
            layoutPicker
        }
        VStack(alignment: .leading, spacing: 8) {
            splitButton
            splitExplanation
            firstSceneExplanation
        }
        currentSceneControls
        deleteButton
    }

    private static let layouts: [StudioLayout] = [.screen, .bubble, .sideBySide, .camera]

    private var layoutPicker: some View {
        StudioChoiceGrid(
            title: L10n.text("StudioLabelLayout"),
            choices: Self.layouts,
            selection: viewModel.editor?.effectiveLayout ?? .screen,
            name: Self.layoutTitle,
            help: { layout in
                let number = (Self.layouts.firstIndex(of: layout) ?? 0) + 1
                return L10n.format("LaneUILayoutShortcut", StudioLaneText.layout(layout), number)
            },
            onSelect: { viewModel.setLayout($0) }
        ) { layout, isSelected in
            StudioLayoutGlyph(layout: layout, isSelected: isSelected)
        }
    }

    private static func layoutTitle(_ layout: StudioLayout) -> String {
        switch layout {
        case .screen: return L10n.text("StudioLabelScreen")
        case .bubble: return L10n.text("LaneUIBubble")
        case .sideBySide: return L10n.text("LaneUISideBySide")
        case .camera: return L10n.text("VidPrefCamera")
        }
    }

    private var navigationRow: some View {
        HStack(spacing: 8) {
            Button {
                viewModel.stepToPreviousScene()
            } label: {
                Image(systemName: "chevron.left")
            }
            .disabled(!canShowPrevious)
            .accessibilityLabel(L10n.text("StudioLabelPreviousScene"))
            .help(L10n.text("StudioLabelPreviousScene"))

            VStack(alignment: .leading, spacing: 2) {
                Text(positionTitle)
                if let detail = positionDetail {
                    Text(detail)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)

            Button {
                viewModel.stepToNextScene()
            } label: {
                Image(systemName: "chevron.right")
            }
            .disabled(!canShowNext)
            .accessibilityLabel(L10n.text("StudioLabelNextScene"))
            .help(L10n.text("StudioLabelNextScene"))
        }
    }

    private var splitButton: some View {
        Button(L10n.text("StudioLabelSplitScene"), systemImage: StudioSymbol.splitScene) {
            viewModel.splitSceneAtPlayhead()
        }
        .disabled(!viewModel.canSplitSceneAtPlayhead)
        .help(L10n.text("StudioLabelStartANewSceneAtThePlayhead"))
    }

    /// Why the scene cannot be split here. It is left out while the recording plays: the reason
    /// comes and goes with the playhead, and the rows below it would move up and down with it.
    /// The Split button above the timeline has the reason as its help at any time, and a split
    /// that is refused is announced with it.
    @ViewBuilder
    private var splitExplanation: some View {
        if !viewModel.isPlaying, let explanation = viewModel.splitSceneExplanation {
            explanationText(explanation)
        }
    }

    @ViewBuilder
    private var firstSceneExplanation: some View {
        if viewModel.scenes.count == 1 {
            explanationText(L10n.text("LaneUISingleScene"))
        } else if viewModel.currentSceneIndex == 0 {
            explanationText(L10n.text("LaneUIFirstScene"))
        }
    }

    /// The start and the entry of the current scene. The first scene starts with the recording
    /// and has nothing to move from, so it has neither.
    @ViewBuilder
    private var currentSceneControls: some View {
        if viewModel.currentSceneIndex >= 1, let scene = currentScene {
            StudioInspectorSection(title: L10n.text("StudioLabelTransition")) {
                Picker(L10n.text("StudioLabelTransition"), selection: transitionKindBinding(scene: scene)) {
                    Text(L10n.text("StudioLabelInstant")).tag(StudioTransitionKind.cut)
                    Text(L10n.text("StudioLabelAnimated")).tag(StudioTransitionKind.morph)
                }
                .pickerStyle(.segmented)
                .labelsHidden()
                .accessibilityLabel(L10n.text("StudioLabelTransition"))
                .help(L10n.text("StudioLabelSwitchToThisSceneSLayoutInstantly"))
                moveDurationControls(index: viewModel.currentSceneIndex, scene: scene)
            }
            StudioInspectorSection(title: L10n.text("LaneUITiming")) {
                timeRow(
                    title: L10n.text("LaneUIStart"),
                    time: scene.start,
                    accessibilityLabel: L10n.text("LaneUISceneStart"),
                    nudgeForward: { viewModel.nudgeCurrentSceneStart(by: 0.1) },
                    nudgeBackward: { viewModel.nudgeCurrentSceneStart(by: -0.1) },
                    setAtPlayhead: { viewModel.setCurrentSceneStartAtPlayhead() },
                    buttonTitle: L10n.text("LaneUISceneAtStart"),
                    help: L10n.text("LaneUISceneAtStart")
                )
            }
        }
    }

    @ViewBuilder
    private func moveDurationControls(index: Int, scene: StudioScene) -> some View {
        if scene.transition.kind == .morph {
            let range = StudioEditorModel.sceneTransitionDurationRange
            let value = min(max(scene.transition.duration, range.lowerBound), range.upperBound)
            StudioSliderRow(
                title: L10n.text("StudioLabelDuration"),
                accessibilityTitle: L10n.text("LaneUITransitionDuration"),
                value: value,
                range: range,
                step: 0.05,
                valueText: L10n.format("LaneUITransitionTime", value),
                onChange: { viewModel.setCurrentSceneTransitionDuration($0) },
                onEditingChanged: { gestureChanged($0) }
            )
            if let editor = viewModel.editor, editor.sceneMoveLimitedText(at: index) != nil {
                explanationText(L10n.format("LaneUILimitedMove", editor.sceneTransitionLength(at: index)))
            }
        }
    }

    @ViewBuilder
    private var deleteButton: some View {
        if viewModel.scenes.count > 1 {
            Button(L10n.text("StudioLabelDeleteScene"), systemImage: StudioSymbol.delete, role: .destructive) {
                viewModel.removeCurrentScene()
            }
            .disabled(!viewModel.canRemoveCurrentScene)
            .help(L10n.text("StudioLabelDeleteThisSceneTheSceneBeforeIt"))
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

    private func explanationText(_ text: String) -> some View {
        Text(text)
            .font(.caption)
            .foregroundStyle(.secondary)
            .fixedSize(horizontal: false, vertical: true)
    }

    private var canShowPrevious: Bool {
        viewModel.isEditable && viewModel.currentSceneIndex > 0
    }

    private var canShowNext: Bool {
        viewModel.isEditable && viewModel.currentSceneIndex + 1 < viewModel.scenes.count
    }

    private var positionTitle: String {
        L10n.format("LaneUIScenePosition", viewModel.currentSceneIndex + 1, viewModel.scenes.count)
    }

    private var positionDetail: String? {
        viewModel.editor?.sceneRange(at: viewModel.currentSceneIndex).map { StudioLaneText.range($0.start, $0.end) }
    }

    private var currentScene: StudioScene? {
        let index = viewModel.currentSceneIndex
        guard viewModel.scenes.indices.contains(index) else { return nil }
        return viewModel.scenes[index]
    }

    private func transitionKindBinding(scene: StudioScene) -> Binding<StudioTransitionKind> {
        Binding(
            get: { scene.transition.kind },
            set: { viewModel.setCurrentSceneTransitionKind($0) }
        )
    }

    /// One slider drag is one undo step.
    private func gestureChanged(_ isEditing: Bool) {
        if isEditing {
            viewModel.beginGesture()
        } else {
            viewModel.endGesture()
        }
    }
}

/// A small picture of a layout: the video's frame, with the screen and the camera where the
/// layout puts them.
private struct StudioLayoutGlyph: View {
    let layout: StudioLayout
    let isSelected: Bool

    private static let size = CGSize(width: 40, height: 24)
    private static let inset: CGFloat = 3

    private var cameraColor: Color { isSelected ? .accentColor : .secondary }
    private var screenColor: Color { Color.secondary.opacity(0.35) }

    var body: some View {
        RoundedRectangle(cornerRadius: 4, style: .continuous)
            .strokeBorder(Color.secondary.opacity(0.7), lineWidth: 1)
            .overlay { content.padding(Self.inset) }
            .frame(width: Self.size.width, height: Self.size.height)
            .accessibilityHidden(true)
    }

    @ViewBuilder
    private var content: some View {
        switch layout {
        case .screen:
            screen
        case .bubble:
            screen.overlay(alignment: .bottomTrailing) {
                Circle()
                    .fill(cameraColor)
                    .frame(width: 9, height: 9)
                    .padding(2)
            }
        case .sideBySide:
            HStack(spacing: 2) {
                screen
                camera.frame(width: 12)
            }
        case .camera:
            camera
        }
    }

    private var screen: some View {
        RoundedRectangle(cornerRadius: 1.5).fill(screenColor)
    }

    private var camera: some View {
        RoundedRectangle(cornerRadius: 1.5)
            .fill(cameraColor)
            .overlay {
                Image(systemName: "person.fill")
                    .font(.system(size: 8))
                    .foregroundStyle(.background)
            }
    }
}
