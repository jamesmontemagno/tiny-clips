import XCTest
@testable import TinyClips

final class StudioInspectorPanelTests: XCTestCase {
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
            [.scene, .background, .screen, .camera, .zoom, .annotate, .cut, .speed, .captions, .audio, .project]
        )
        XCTAssertEqual(Set(StudioInspectorPanel.available(hasCamera: true)), Set(StudioInspectorPanel.allCases))
    }

    func testARecordingWithoutACameraHasNoSceneOrCameraPanel() {
        XCTAssertEqual(
            StudioInspectorPanel.available(hasCamera: false),
            [.background, .screen, .zoom, .annotate, .cut, .speed, .captions, .audio, .project]
        )
    }

    func testTheRailGroupsLookThenTimelineEditsThenTheRest() {
        XCTAssertEqual(
            StudioInspectorPanel.groups(hasCamera: true),
            [[.scene, .background, .screen, .camera], [.zoom, .annotate, .cut, .speed, .captions], [.audio, .project]]
        )
        XCTAssertEqual(
            StudioInspectorPanel.groups(hasCamera: false),
            [[.background, .screen], [.zoom, .annotate, .cut, .speed, .captions], [.audio, .project]]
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
