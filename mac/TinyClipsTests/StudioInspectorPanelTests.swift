import XCTest
import SwiftUI
@testable import TinyClips

final class StudioInspectorPanelTests: XCTestCase {
    func testNarrationLabelStaysReadableInIncreasedContrast() {
        XCTAssertEqual(StudioNarrationLabelStyle.opacity(selected: true, isNarration: true, contrast: .increased), 1)
        XCTAssertEqual(StudioNarrationLabelStyle.opacity(selected: true, isNarration: true, contrast: .standard), 0.18)
        XCTAssertEqual(StudioNarrationLabelStyle.opacity(selected: false, isNarration: true, contrast: .standard), 1)
        XCTAssertEqual(StudioNarrationLabelStyle.opacity(selected: true, isNarration: false, contrast: .standard), 1)
    }

    func testOriginalWaveformUsesSourceWindowAndHidesOnlyInaudibleSpans() {
        var project = StudioProject(id: "waveform", sources: StudioSources(screen: StudioScreenSource(width: 64, height: 48, duration: 8)))
        let peaks = StudioSourceAudioPeaks(tracks: [[0.1, 0.2, 0.3, 0.4, 0.5, 0.6, 0.7, 0.8]], duration: 8)
        XCTAssertEqual(peaks.levels(project: project, start: 4, end: 8, count: 4), [0.5, 0.6, 0.7, 0.8])
        project.audio.silences = [StudioTimeRange(start: 5, end: 7)]
        XCTAssertEqual(peaks.levels(project: project, start: 4, end: 8, count: 4), [0.5, 0, 0, 0.8])
        project.edits.cuts = [StudioTimeRange(start: 4, end: 5)]
        project.edits.speed = [StudioSpeedRange(start: 7, end: 8, rate: 2)]
        XCTAssertEqual(peaks.levels(project: project, start: 4, end: 8, count: 4), [0, 0, 0, 0])
        project.audio.muted = true
        XCTAssertEqual(peaks.levels(project: project, start: 0, end: 4, count: 4), [0, 0, 0, 0])
    }

    func testOriginalWaveformKeepsUnmutedTracksAndMasterVolume() {
        var project = StudioProject(id: "waveform", sources: StudioSources(screen: StudioScreenSource(width: 64, height: 48, duration: 2)))
        project.sources.screen.audioTracks = ["system", "microphone"]
        project.audio.systemVolume = 0
        project.audio.volume = 0.5
        let peaks = StudioSourceAudioPeaks(tracks: [[1, 0], [0, 0.8]], duration: 2)
        XCTAssertEqual(peaks.levels(project: project, start: 0, end: 2, count: 2), [0, 0.4])
        project.audio.microphoneVolume = 0
        XCTAssertEqual(peaks.levels(project: project, start: 0, end: 2, count: 2), [0, 0])
    }

    @MainActor
    func testSelectedSoundConsumesDeleteEvenWhenEditsAreBlocked() {
        let viewModel = StudioViewModel(projectID: UUID().uuidString)
        defer { viewModel.tearDown() }
        XCTAssertFalse(viewModel.deleteSelectedElement())
        viewModel.selectSound(narrationID: "voice")
        XCTAssertTrue(viewModel.deleteSelectedElement())
        XCTAssertEqual(viewModel.selectedNarrationID, "voice")
        viewModel.selectSound(silence: 0)
        XCTAssertTrue(viewModel.deleteSelectedElement(perform: false))
        XCTAssertEqual(viewModel.selectedSilenceIndex, 0)
        viewModel.selectNothing()
        XCTAssertFalse(viewModel.deleteSelectedElement())
    }

    func testTimelineZoomKeepsPointerTimeAndResolvesShortAnnotationsNearTheEnd() {
        var view = StudioTimelineViewport()
        let current = StudioTimelinePositionState(clip: "clip", duration: 3600, projectDuration: 7200,
                                                  playhead: 3599, projectPlayhead: 6000)
        view.update(from: .init(), to: current)
        view.zoom(1, at: current, pointer: 0.75)
        XCTAssertEqual(view.source.time(0.75), 2700)
        XCTAssertEqual(view.narration.time(0.75), 5400)
        view.zoom(0, at: current)
        view.zoom(view.maximum, at: current)
        XCTAssertEqual(view.source.span, 2)
        XCTAssertEqual(view.narration.span, 2, accuracy: 1e-9)
        let x = view.source.fraction(3598.5)
        XCTAssertEqual((view.source.fraction(3599) - x) * 800, 200, accuracy: 1e-8)
        XCTAssertEqual(view.source.time(x + 40.0 / 800), 3598.6, accuracy: 1e-8)
        view.zoom(0, at: current)
        XCTAssertEqual(view.source, StudioTimeWindow(start: 0, span: 3600, duration: 3600))
    }

    func testScrubbingAtAnEdgeAdvancesTimeUntilTheEndAndReversesWithoutOvershoot() {
        var window = StudioTimeWindow(start: 0, span: 2, duration: 5)
        XCTAssertEqual(window.scrubStep(offset: -10, width: 800), 0)
        XCTAssertEqual(window.scrubStep(offset: 400, width: 800), 0)
        XCTAssertLessThan(window.scrubStep(offset: 790, width: 800), window.scrubStep(offset: 800, width: 800))
        for _ in 0..<100 { window.scroll(window.scrubStep(offset: 820, width: 800)) }
        XCTAssertEqual(window.time(1), 5)
        XCTAssertEqual(window.scrubStep(offset: 820, width: 800), 0)
        window.scroll(window.scrubStep(offset: 0, width: 800))
        XCTAssertLessThan(window.time(0), 3)
        XCTAssertEqual(StudioTimeWindow(start: 0, span: 5, duration: 5).scrubStep(offset: 800, width: 800), 0)
    }

    func testPanningClampsEachClockAndDefersFollowingUntilPlayOrSeek() {
        var view = StudioTimelineViewport()
        let initial = StudioTimelinePositionState(clip: "a", duration: 4, projectDuration: 40, playing: true)
        view.update(from: .init(), to: initial)
        view.zoom(2, at: initial)
        view.pan(2)
        XCTAssertEqual(view.source.start, 2)
        XCTAssertEqual(view.narration.start, 20)
        var next = initial
        next.playhead = 1
        next.projectPlayhead = 1
        view.update(from: initial, to: next)
        XCTAssertEqual(view.narration.start, 20)
        view.pan(-0.5)
        XCTAssertEqual(view.source.start, 1)
        XCTAssertEqual(view.narration.start, 15)
        var paused = initial
        paused.playing = false
        view.update(from: next, to: paused)
        XCTAssertEqual(view.narration.start, 0)
        view.pan(2)
        view.update(from: paused, to: initial)
        XCTAssertEqual(view.source.start, 0)
        next.playhead = 2.1
        view.update(from: initial, to: next)
        XCTAssertGreaterThan(view.source.start, 1)
        var short = next
        short.clip = "b"
        short.duration = 1
        view.update(from: next, to: short)
        XCTAssertEqual(view.source.span, 1)
        XCTAssertEqual(view.narration.span, 10)
        short.projectDuration = 0
        view.update(from: next, to: short)
        XCTAssertEqual(view.maximum, 0)
        view.update(from: short, to: initial)
        XCTAssertEqual(view.level, 2)
        XCTAssertEqual(view.narration.span, 10)
    }

    @MainActor
    func testCollapsingKeepsThePanelAndSelectingItAgainRestoresTheControls() {
        let viewModel = StudioViewModel(projectID: UUID().uuidString)
        defer { viewModel.tearDown() }
        viewModel.showInspectorPanel(.screen)

        viewModel.toggleInspector()
        XCTAssertFalse(viewModel.isInspectorExpanded)
        XCTAssertEqual(viewModel.inspectorToggleLabel, "Show Editor Controls")
        XCTAssertEqual(viewModel.inspectorPanel, .screen)
        viewModel.showInspectorPanel(.screen)
        XCTAssertTrue(viewModel.isInspectorExpanded)
        viewModel.toggleInspector()
        viewModel.showInspectorPanel(.audio)
        XCTAssertTrue(viewModel.isInspectorExpanded)
        XCTAssertEqual(viewModel.inspectorPanel, .audio)
        XCTAssertFalse(viewModel.canUndo)
    }

    @MainActor
    func testClearingTimelineSelectionLeavesNoSoundTargetInTheAudioInspector() {
        let viewModel = StudioViewModel(projectID: UUID().uuidString)
        defer { viewModel.tearDown() }
        viewModel.selectSound(narrationID: "voice")
        viewModel.selectNothing()
        XCTAssertNil(viewModel.selectedNarrationID)

        viewModel.selectSound(silence: 0)
        viewModel.selectNothing()
        XCTAssertNil(viewModel.selectedSilenceIndex)
        XCTAssertEqual(viewModel.inspectorPanel, .audio)
    }

    @MainActor
    func testTheTimelineStartsShownAndTogglesWithoutTouchingTheProject() {
        let viewModel = StudioViewModel(projectID: UUID().uuidString)
        defer { viewModel.tearDown() }
        XCTAssertTrue(viewModel.isTimelineExpanded)
        XCTAssertEqual(viewModel.timelineToggleLabel, "Collapse timeline")
        XCTAssertEqual(viewModel.timelineMenuTitle, "Hide Timeline")

        viewModel.toggleTimeline()
        XCTAssertFalse(viewModel.isTimelineExpanded)
        XCTAssertEqual(viewModel.timelineToggleLabel, "Expand timeline")
        XCTAssertEqual(viewModel.timelineMenuTitle, "Show Timeline")
        XCTAssertTrue(viewModel.isInspectorExpanded)
        XCTAssertFalse(viewModel.canUndo)

        viewModel.toggleTimeline()
        XCTAssertTrue(viewModel.isTimelineExpanded)
    }

    @MainActor
    func testTheHighlightsLaneStartsHiddenAndCanOpenTheCollapsedTimeline() {
        let viewModel = StudioViewModel(projectID: UUID().uuidString)
        defer { viewModel.tearDown() }
        XCTAssertFalse(viewModel.isHighlightLaneShown)

        viewModel.setHighlightLaneShown(true)
        XCTAssertTrue(viewModel.isHighlightLaneShown)
        viewModel.toggleTimeline()
        XCTAssertFalse(viewModel.isHighlightLaneShown)
        viewModel.toggleTimeline()
        XCTAssertTrue(viewModel.isHighlightLaneShown)

        viewModel.setHighlightLaneShown(false)
        XCTAssertFalse(viewModel.isHighlightLaneShown)
        XCTAssertTrue(viewModel.isTimelineExpanded)
        viewModel.toggleTimeline()
        viewModel.setHighlightLaneShown(true)
        XCTAssertTrue(viewModel.isTimelineExpanded)
        XCTAssertTrue(viewModel.isHighlightLaneShown)
        XCTAssertFalse(viewModel.canUndo)
    }

    func testThePlanPaneWidthStaysBetweenItsLeastAndMost() {
        XCTAssertEqual(StudioPlanPaneWidth.defaultWidth, 360)
        XCTAssertEqual(StudioPlanPaneWidth.clamped(100), 280)
        XCTAssertEqual(StudioPlanPaneWidth.clamped(280), 280)
        XCTAssertEqual(StudioPlanPaneWidth.clamped(400), 400)
        XCTAssertEqual(StudioPlanPaneWidth.clamped(560), 560)
        XCTAssertEqual(StudioPlanPaneWidth.clamped(900), 560)
        XCTAssertEqual(StudioPlanPaneWidth.clamped(.nan), StudioPlanPaneWidth.defaultWidth)
        XCTAssertEqual(StudioPlanPaneWidth.clamped(.infinity), StudioPlanPaneWidth.defaultWidth)
    }

    func testANarrowWindowCutsThePlanPaneDownButNeverBelowItsLeast() {
        XCTAssertEqual(StudioPlanPaneWidth.fitted(400, available: 900), 400)
        XCTAssertEqual(StudioPlanPaneWidth.fitted(400, available: 320), 320)
        XCTAssertEqual(StudioPlanPaneWidth.fitted(400, available: 100), 280)
        XCTAssertEqual(StudioPlanPaneWidth.fitted(900, available: 2000), 560)
        XCTAssertEqual(StudioPlanPaneWidth.fitted(10, available: 2000), 280)
        XCTAssertEqual(StudioPlanPaneWidth.fitted(400, available: .nan), 400)
    }

    func testARecordingWithACameraHasEveryPanelInRailOrder() {
        XCTAssertEqual(
            StudioInspectorPanel.available(hasCamera: true),
            [.scene, .background, .screen, .pointer, .camera, .zoom, .annotate, .cut, .speed, .captions, .audio, .project]
        )
        XCTAssertEqual(Set(StudioInspectorPanel.available(hasCamera: true)), Set(StudioInspectorPanel.allCases))
    }

    func testARecordingWithoutACameraHasNoSceneOrCameraPanel() {
        XCTAssertEqual(
            StudioInspectorPanel.available(hasCamera: false),
            [.background, .screen, .pointer, .zoom, .annotate, .cut, .speed, .captions, .audio, .project]
        )
    }

    func testTheRailGroupsLookThenTimelineEditsThenTheRest() {
        XCTAssertEqual(
            StudioInspectorPanel.groups(hasCamera: true),
            [[.scene, .background, .screen, .pointer, .camera], [.zoom, .annotate, .cut, .speed, .captions], [.audio, .project]]
        )
        XCTAssertEqual(
            StudioInspectorPanel.groups(hasCamera: false),
            [[.background, .screen, .pointer], [.zoom, .annotate, .cut, .speed, .captions], [.audio, .project]]
        )
    }

    func testAProjectOpensOnAPanelItHas() {
        XCTAssertEqual(StudioInspectorPanel.initial(hasCamera: true), .scene)
        XCTAssertEqual(StudioInspectorPanel.initial(hasCamera: false), .background)
    }

    func testAPanelTheRecordingLacksResolvesToItsNeighbor() {
        XCTAssertEqual(StudioInspectorPanel.resolved(.scene, hasCamera: false), .background)
        XCTAssertEqual(StudioInspectorPanel.resolved(.camera, hasCamera: false), .screen)
        for hasCamera in [true, false] {
            let available = StudioInspectorPanel.available(hasCamera: hasCamera)
            for panel in StudioInspectorPanel.allCases {
                let resolved = StudioInspectorPanel.resolved(panel, hasCamera: hasCamera)
                XCTAssertTrue(available.contains(resolved))
                if available.contains(panel) {
                    XCTAssertEqual(resolved, panel)
                }
            }
        }
    }

    func testAButtonThatAddsWhatAPanelEditsHasThatPanelsSymbol() {
        XCTAssertEqual(StudioSymbol.addZoom, StudioInspectorPanel.zoom.symbolName)
        XCTAssertEqual(StudioSymbol.addCut, StudioInspectorPanel.cut.symbolName)
        XCTAssertEqual(StudioSymbol.addSpeed, StudioInspectorPanel.speed.symbolName)
        XCTAssertEqual(StudioSymbol.showScene, StudioInspectorPanel.scene.symbolName)
        XCTAssertNotEqual(StudioSymbol.trimStart, StudioSymbol.trimEnd)
        XCTAssertFalse(StudioSymbol.all.contains { $0.isEmpty })
        XCTAssertTrue(StudioSymbol.all.contains(StudioSymbol.styles))
        XCTAssertFalse(StudioInspectorPanel.allCases.map(\.symbolName).contains(StudioSymbol.styles))
    }

    func testEveryPanelHasATitleASymbolAndASummaryOfItsOwn() {
        let panels = StudioInspectorPanel.allCases
        XCTAssertEqual(Set(panels.map(\.title)).count, panels.count)
        XCTAssertEqual(Set(panels.map(\.symbolName)).count, panels.count)
        XCTAssertEqual(Set(panels.map(\.summary)).count, panels.count)
        XCTAssertFalse(panels.contains { $0.title.isEmpty || $0.symbolName.isEmpty || $0.summary.isEmpty })
    }

    // MARK: - Lanes

    private func laneProject(camera: Bool = true, sceneStarts: [Double] = [0]) -> StudioProject {
        StudioProject(
            id: "00000000-0000-0000-0000-000000000001",
            sources: StudioSources(
                screen: StudioScreenSource(width: 1920, height: 1080, duration: 60),
                camera: camera ? StudioCameraSource(width: 1280, height: 720, duration: 60) : nil
            ),
            scenes: sceneStarts.map { StudioScene(start: $0) }
        )
    }

    func testANewProjectShowsNoLanes() {
        XCTAssertEqual(StudioTimelineLane.shown(in: laneProject()), [])
        XCTAssertEqual(StudioTimelineLane.shown(in: laneProject(camera: false)), [])
    }

    func testTheSceneLaneNeedsACameraAndMoreThanOneScene() {
        XCTAssertTrue(StudioTimelineLane.scene.isShown(in: laneProject(sceneStarts: [0, 10])))
        XCTAssertFalse(StudioTimelineLane.scene.isShown(in: laneProject(sceneStarts: [0])))
        XCTAssertFalse(StudioTimelineLane.scene.isShown(in: laneProject(camera: false, sceneStarts: [0, 10])))

        // Two scenes at one time are one scene, as the format reads them.
        XCTAssertFalse(StudioTimelineLane.scene.isShown(in: laneProject(sceneStarts: [3, 3])))
    }

    func testALaneShowsWithSomethingOnItInTheOrderOfTheTimeline() {
        var project = laneProject(sceneStarts: [0, 10])
        project.zooms = [StudioZoom(start: 1, end: 2)]
        project.edits.cuts = [StudioTimeRange(start: 3, end: 4)]
        project.edits.speed = [StudioSpeedRange(start: 5, end: 6, rate: 2)]
        project.overlays.annotations = [StudioAnnotation(end: 1)]
        XCTAssertEqual(StudioTimelineLane.shown(in: project), [.scene, .zoom, .cut, .speed, .annotate])

        var cutOnly = laneProject()
        cutOnly.edits.cuts = [StudioTimeRange(start: 3, end: 4)]
        XCTAssertEqual(StudioTimelineLane.shown(in: cutOnly), [.cut])
    }

    func testMultiClipHeightUsesTallestResolvedClipNotTheUnionOfLanes() throws {
        var project = laneProject(camera: false)
        project.zooms = [StudioZoom(start: 1, end: 2)]
        XCTAssertNil(StudioTimelineLane.minimumStackHeight(in: project))
        project = StudioTimelineEditing.timelineProject(from: project)
        XCTAssertNil(StudioTimelineLane.minimumStackHeight(in: project))

        var a = try XCTUnwrap(project.timeline?.clips.first)
        a.zooms = nil // Inherits the project's zoom.
        a.edits.cuts = [StudioTimeRange(start: 3, end: 4)]
        var b = a
        b.id = "clip-b"
        b.zooms = []
        b.edits = StudioEdits()
        b.overlays = StudioOverlays(annotations: [StudioAnnotation(end: 1)])
        project.timeline = StudioTimeline(clips: [b, a])
        // A: trim + zoom + cut; B: trim + annotation.
        XCTAssertEqual(StudioTimelineLane.minimumStackHeight(in: project), 96)
        XCTAssertEqual(StudioTimelineLane.minimumStackHeight(in: project, narrationRows: 1), 126)
        XCTAssertEqual(StudioTimelineLane.minimumStackHeight(in: project, narrationRows: 4), 126)

        a.zooms = []
        a.edits = StudioEdits()
        project.timeline = StudioTimeline(clips: [a, b])
        XCTAssertEqual(StudioTimelineLane.minimumStackHeight(in: project), 66)
        b.overlays = StudioOverlays()
        project.timeline = StudioTimeline(clips: [a, b])
        XCTAssertEqual(StudioTimelineLane.minimumStackHeight(in: project), 36)
    }
}
