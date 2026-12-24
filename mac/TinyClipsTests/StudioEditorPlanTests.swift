import Combine
import XCTest
@testable import TinyClips

final class StudioEditorPlanTests: XCTestCase {
    private var root: URL!

    override func setUpWithError() throws {
        root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws {
        try? FileManager.default.removeItem(at: root)
    }

    private func stashFixture() throws -> StudioProject {
        try StudioPlanFixtures.project("planned-with-stash.json")
    }

    // MARK: - Editor

    func testEachPlanEditIsOneUndoStep() throws {
        var model = StudioEditorModel(project: try stashFixture())
        XCTAssertTrue(model.isPlanned)
        XCTAssertFalse(model.canUndo)

        XCTAssertTrue(try model.setSegmentInclusion("demo", .include))
        XCTAssertEqual(model.manifest.timeline?.clips.map(\.id), ["intro-2-clip", "demo-clip"])
        XCTAssertEqual(model.segment(id: "demo")?.status, .recorded)
        model.undo()
        XCTAssertEqual(model.manifest.timeline?.clips.map(\.id), ["intro-2-clip"])
        XCTAssertEqual(model.segment(id: "demo")?.status, .excluded)
        XCTAssertFalse(model.canUndo)

        XCTAssertTrue(try model.selectTake("intro", takeID: "take-intro-1"))
        XCTAssertEqual(model.manifest.timeline?.clips.map(\.id), ["intro-1-clip"])
        XCTAssertEqual(model.segment(id: "intro")?.activeTakeId, "take-intro-1")
        model.undo()
        XCTAssertEqual(model.manifest.timeline?.clips.map(\.id), ["intro-2-clip"])
        XCTAssertEqual(model.segment(id: "intro")?.activeTakeId, "take-intro-2")

        let added = try model.addSegments([StudioSegmentDetails()], at: 1)
        XCTAssertEqual(added.count, 1)
        XCTAssertEqual(model.plan?.segments.map(\.id)[1], added.first)
        XCTAssertTrue(try model.moveSegment("wrap", to: 0))
        XCTAssertEqual(model.plan?.segments.first?.id, "wrap")
        model.undo()
        model.undo()
        XCTAssertEqual(model.plan?.segments.map(\.id), ["intro", "demo", "wrap"])
        XCTAssertFalse(model.canUndo)
    }

    func testRemovingSegmentKeepsItsRecordingsAndUndoes() throws {
        var model = StudioEditorModel(project: try stashFixture())
        XCTAssertTrue(try model.removeSegment("intro"))
        XCTAssertNil(model.segment(id: "intro"))
        XCTAssertTrue(model.isPlanOnly)
        XCTAssertEqual(model.manifest.mediaSources?.count, 3)
        model.undo()
        XCTAssertEqual(model.manifest.timeline?.clips.map(\.id), ["intro-2-clip"])
        XCTAssertNotNil(model.segment(id: "intro"))
    }

    func testUnchangedPlanEditAddsNoUndoStep() throws {
        var model = StudioEditorModel(project: try stashFixture())
        XCTAssertFalse(try model.selectTake("intro", takeID: "take-intro-2"))
        XCTAssertFalse(model.canUndo)
    }

    func testCanvasResizeSurvivesTakeSelectionSaveAndUndoAsAProjectEdit() throws {
        var basis = try stashFixture()
        basis.canvas.aspect = .square
        var model = StudioEditorModel(project: basis)
        let size = try XCTUnwrap(StudioCanvasSize(width: 900, height: 1600))
        model.setCanvasSize(size)
        XCTAssertEqual(model.manifest.canvas.aspect, .auto)
        XCTAssertEqual(model.manifest.timeline, basis.timeline)
        XCTAssertEqual(model.manifest.plan, basis.plan)
        XCTAssertTrue(try model.selectTake("intro", takeID: "take-intro-1"))
        XCTAssertEqual(model.project.canvas.size, size)
        let restored = try StudioPlanFixtures.read(StudioPlanFixtures.write(model.manifest))
        XCTAssertEqual(restored.canvas.size, size)
        model.undo()
        XCTAssertEqual(model.manifest.timeline, basis.timeline)
        XCTAssertEqual(model.manifest.canvas.size, size)
        model.undo()
        XCTAssertEqual(model.manifest, basis)
        model.redo()
        XCTAssertEqual(model.manifest.canvas.size, size)
        XCTAssertEqual(model.manifest.canvas.aspect, .auto)
    }

    func testPlanEditsAreNotUnexportedChanges() throws {
        var model = StudioEditorModel(project: try stashFixture())
        model.markExported(model.editableState)
        XCTAssertFalse(model.hasUnexportedChanges)
        try model.updateSegment("wrap", details: StudioSegmentDetails(title: "Outro"))
        XCTAssertEqual(model.segment(id: "wrap")?.title, "Outro")
        XCTAssertFalse(model.hasUnexportedChanges)
        try model.setSegmentInclusion("demo", .include)
        XCTAssertTrue(model.hasUnexportedChanges)
    }

    func testEditingAWindowSegmentPreservesItsLegacyHints() throws {
        var model = StudioEditorModel(project: try stashFixture())
        var details = StudioSegmentDetails(try XCTUnwrap(model.segment(id: "wrap")))
        details.capture = StudioPlanCapture(
            mode: .window,
            window: StudioPlanWindow(appName: "Editor", titleContains: "Demo", extra: ["future": .string("kept")])
        )
        try model.updateSegment("wrap", details: details)
        details = StudioSegmentDetails(try XCTUnwrap(model.segment(id: "wrap")))
        details.title = "Updated demo"
        try model.updateSegment("wrap", details: details)

        let reopened = try StudioPlanFixtures.read(StudioPlanFixtures.write(model.manifest))
        let segment = try XCTUnwrap(reopened.plan?.segments.first { $0.id == "wrap" })
        XCTAssertEqual(segment.title, "Updated demo")
        XCTAssertEqual(segment.capture?.mode, .window)
        XCTAssertEqual(segment.capture?.window?.appName, "Editor")
        XCTAssertEqual(segment.capture?.window?.titleContains, "Demo")
        XCTAssertEqual(segment.capture?.window?.extra["future"], .string("kept"))
    }

    func testCreatePlanFromSingleRecordingMakesOneRecordedSegment() throws {
        let fixture = StudioPlanFixtures.repositoryRoot.appendingPathComponent("shared/studio/fixtures/timeline/two-clips-native-flat.json")
        let project = try StudioJSON.makeDecoder().decode(StudioProject.self, from: Data(contentsOf: fixture))
        var model = StudioEditorModel(project: project)
        XCTAssertFalse(model.isPlanned)
        XCTAssertTrue(try model.createPlan())
        XCTAssertTrue(model.isPlanned)
        XCTAssertFalse(model.isPlanOnly)
        let segments = try XCTUnwrap(model.plan?.segments)
        XCTAssertFalse(segments.isEmpty)
        XCTAssertTrue(segments.allSatisfy { $0.status == .recorded })
        XCTAssertTrue(model.manifest.timeline?.clips.allSatisfy { $0.segmentId != nil && $0.takeId != nil } ?? false)
        model.undo()
        XCTAssertFalse(model.isPlanned)
    }

    // MARK: - Timeline rules

    func testRemovingLastClipLeavesPlanOnlyWithMedia() throws {
        let removed = try XCTUnwrap(StudioPlanEditing.removeClip(id: "intro-2-clip", from: try stashFixture()))
        XCTAssertTrue(removed.isPlanOnly)
        XCTAssertEqual(removed.mediaSources?.count, 3)
        XCTAssertEqual(removed.plan?.segments.first { $0.id == "intro" }?.takes.count, 2)
        XCTAssertNoThrow(try StudioPlanFixtures.read(StudioPlanFixtures.write(removed)))
        XCTAssertNil(try StudioTimelineMap(project: removed))
    }

    func testRemoveClipIsOnlyForPlans() throws {
        var project = try stashFixture()
        project.plan = nil
        let plainClips = (project.timeline?.clips ?? []).map { clip in
            var plain = clip
            plain.segmentId = nil
            plain.takeId = nil
            return plain
        }
        project.timeline?.clips = plainClips
        XCTAssertNil(StudioPlanEditing.removeClip(id: "intro-2-clip", from: project))
    }

    func testClipMovesStayInsideTheirSegment() throws {
        let included = try StudioPlanEditing.setSegmentInclusion(try stashFixture(), segmentID: "demo", inclusion: .include)
        XCTAssertEqual(included.timeline?.clips.map(\.id), ["intro-2-clip", "demo-clip"])
        XCTAssertEqual(StudioPlanEditing.clampedMoveIndex(1, of: "intro-2-clip", in: included), 0)
        XCTAssertEqual(StudioPlanEditing.clampedMoveIndex(0, of: "demo-clip", in: included), 1)
        var unplanned = included
        unplanned.plan = nil
        XCTAssertEqual(StudioPlanEditing.clampedMoveIndex(1, of: "intro-2-clip", in: unplanned), 1)
    }

    func testFirstLandedTakeAnchorsRootSources() throws {
        var basis = try StudioPlanFixtures.project("plan-only.json")
        basis.canvas.size = StudioCanvasSize(width: 800, height: 1200)
        XCTAssertTrue(basis.hasNoRootRecording)
        let take = try XCTUnwrap(try stashFixture().mediaSources?.first { $0.id == "intro-2-source" })
        var landed = basis
        landed.mediaSources = [take]
        let anchored = StudioPlanEditing.anchoringRootSources(landed, basis: basis)
        XCTAssertEqual(anchored.sources, take.sources)
        XCTAssertEqual(StudioCanvasMath.naturalCanvas(project: anchored), StudioRect(x: 0, y: 0, width: 800, height: 1200))
        XCTAssertFalse(anchored.hasNoRootRecording)

        let stash = try stashFixture()
        XCTAssertEqual(StudioPlanEditing.anchoringRootSources(stash, basis: stash).sources, stash.sources)
    }

    func testNextOpenSegmentWrapsAround() throws {
        let plan = try StudioPlanFixtures.project("plan-only.json")
        XCTAssertEqual(plan.nextOpenSegmentID(after: nil), "context")
        XCTAssertEqual(plan.nextOpenSegmentID(after: "context"), "steps")
        XCTAssertEqual(plan.nextOpenSegmentID(after: "expected"), "context")
        let stash = try stashFixture()
        XCTAssertEqual(stash.nextOpenSegmentID(after: "wrap"), "wrap")
        XCTAssertEqual(stash.nextOpenSegmentID(after: "intro"), "wrap")
    }

    // MARK: - Store

    @MainActor
    private func openPlannedRecording() async throws -> StudioViewModel {
        let store = StudioProjectStore(rootURL: root)
        let paths = try store.beginRecording()
        let fixture = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
            .appendingPathComponent("Fixtures/StudioRendering/native.mp4")
        try FileManager.default.copyItem(at: fixture, to: paths.screenURL)
        try FileManager.default.copyItem(at: fixture, to: XCTUnwrap(paths.cameraURL))
        try store.saveEvents(StudioEvents(), id: paths.id)
        let recording = try store.completeRecording(id: paths.id, request: StudioProjectCreationRequest(
            screenWidth: 64, screenHeight: 48, screenDuration: 1, screenFrameRate: 24,
            camera: StudioCameraCreationInfo(width: 64, height: 48, duration: 1, startOffset: 0), appVersion: "test"
        ))
        _ = try store.save(StudioPlanEditing.createPlan(recording))
        let model = StudioViewModel(projectID: recording.id, store: store)
        await model.load()
        XCTAssertEqual(model.state, .ready)
        return model
    }

    @MainActor
    func testNarrowEditorSwitchesPanesAfterPreviewReleaseAndRemembersChoices() async throws {
        let model = try await openPlannedRecording()
        defer { model.tearDown() }
        model.scrubProject(to: 0.25)
        let clip = try XCTUnwrap(model.selectedClipID)
        let project = model.manifest
        model.showInspectorPanel(.annotate)

        let narrow = StudioPlanPaneWidth.prefersSinglePane(width: 980)
        let wide = StudioPlanPaneWidth.prefersSinglePane(width: 1180)
        model.setNarrowPanes(narrow, focusInPlan: true)
        model.setPreviewPressed(true)
        model.showInspectorPanel(.annotate)
        XCTAssertTrue(model.isPlanSidebarVisible)
        XCTAssertFalse(model.isInspectorExpanded)
        model.setPreviewPressed(false)
        XCTAssertFalse(model.isPlanSidebarVisible)
        XCTAssertTrue(model.isInspectorExpanded)
        model.setNarrowPanes(wide)
        XCTAssertTrue(model.isPlanSidebarVisible && model.isInspectorExpanded)
        model.setNarrowPanes(narrow)
        XCTAssertFalse(model.isPlanSidebarVisible)
        model.setShowBothPanes(true)
        model.setNarrowPanes(wide)
        model.setNarrowPanes(narrow)
        XCTAssertTrue(model.isPlanSidebarVisible && model.isInspectorExpanded)
        model.toggleInspector()
        model.setNarrowPanes(wide)
        XCTAssertFalse(model.isInspectorExpanded || model.showBothPanes)
        XCTAssertEqual(model.inspectorPanel, .annotate)
        XCTAssertEqual(model.selectedClipID, clip)
        XCTAssertEqual(model.projectPlayhead, 0.25, accuracy: 0.0001)
        XCTAssertEqual(model.manifest, project)
        XCTAssertFalse(model.canUndo)
    }

    @MainActor
    func testCanvasGesturePublishesLiveControlsWithoutRefreshingTheWindow() async throws {
        let model = try await openPlannedRecording()
        defer { model.tearDown() }
        let original = try XCTUnwrap(model.editor?.editableState)
        model.beginGesture()
        var full = 0
        var samples = 0
        let window = model.objectWillChange.sink { full += 1 }
        let controls = model.editorState.objectWillChange.sink { samples += 1 }
        defer { window.cancel(); controls.cancel() }

        model.setCanvasPadding(0.2)
        model.setCanvasPadding(0.2)
        model.setGradientDirectionDegrees(130)
        model.moveBubble(topLeft: CGPoint(x: 25, y: 45), canvasSize: CGSize(width: 1600, height: 1200))
        XCTAssertEqual(full, 0)
        XCTAssertEqual(samples, 3)
        XCTAssertEqual(model.project?.canvas.padding, 0.2)
        XCTAssertEqual(model.project?.canvas.background.gradientDirectionDegrees, 130)
        XCTAssertEqual(model.editor?.currentScene.bubble.anchor, .topLeft)
        model.endGesture()
        XCTAssertGreaterThan(full, 0)
        model.undo()
        XCTAssertEqual(model.editor?.editableState, original)
        XCTAssertFalse(model.canUndo)
    }

    @MainActor
    func testPointerSizeGesturePublishesLiveControlsWithoutRefreshingTheWindow() async throws {
        let model = try await openPlannedRecording()
        defer { model.tearDown() }
        let original = try XCTUnwrap(model.editor?.editableState)
        model.beginGesture()
        var full = 0
        var samples = 0
        let window = model.objectWillChange.sink { full += 1 }
        let controls = model.editorState.objectWillChange.sink { samples += 1 }
        defer { window.cancel(); controls.cancel() }

        model.setCursorOverlaySize(StudioPointerSizeScale.size(at: 30))
        model.setCursorOverlaySize(StudioPointerSizeScale.size(at: 30))
        model.setCursorOverlaySize(StudioPointerSizeScale.size(at: Double(StudioPointerSizeScale.lastPosition)))
        XCTAssertEqual(full, 0)
        XCTAssertEqual(samples, 2)
        XCTAssertEqual(model.project?.overlays.cursor.size, 10)
        model.endGesture()
        XCTAssertGreaterThan(full, 0)
        model.undo()
        XCTAssertEqual(model.editor?.editableState, original)
        XCTAssertFalse(model.canUndo)
    }

    @MainActor
    func testPlanOnlyAcquisitionStartsAndReportsAStaleSegment() async throws {
        let store = StudioProjectStore(rootURL: root, now: { StudioPlanFixtures.now })
        let project = try store.createPlannedProject(name: "Basic video", appVersion: "1.0")
        let viewModel = StudioViewModel(projectID: project.id, store: store)
        await viewModel.load()
        defer { viewModel.tearDown() }
        XCTAssertTrue(viewModel.isPlanOnly)
        XCTAssertTrue(viewModel.canAssemble)
        let segmentID = try XCTUnwrap(viewModel.planSegments.first?.id)
        let cancelled = try XCTUnwrap(viewModel.addClip(.dropped([]), at: nil, segmentID: segmentID))
        await cancelled.value
        XCTAssertNil(viewModel.assemblyError)
        XCTAssertTrue(viewModel.canAssemble)

        let stale = try XCTUnwrap(viewModel.addClip(.dropped([]), at: nil, segmentID: "missing"))
        await stale.value
        XCTAssertEqual(viewModel.assemblyError, "Invalid Studio project: The segment is no longer in the plan.")
        XCTAssertEqual(viewModel.manifest?.plan, project.plan)
    }

    func testCreatedPlanIsListedAsPlannedAndNotAsRecording() throws {
        let store = StudioProjectStore(rootURL: root, now: { StudioPlanFixtures.now })
        let project = try store.createPlannedProject(name: "  ", appVersion: "1.0")
        XCTAssertEqual(project.name, StudioProjectStore.untitledPlanName)
        XCTAssertEqual(try store.load(id: project.id).schemaVersion, 4)
        XCTAssertTrue(project.isPlanOnly)
        XCTAssertTrue(project.hasNoRootRecording)
        XCTAssertEqual(try store.load(id: project.id).canvas.size, .fullHD)
        XCTAssertEqual(project.plan?.segments.count, 1)
        XCTAssertEqual(try store.load(id: project.id).plan, project.plan)

        let summaries = try store.listSummaries()
        let summary = try XCTUnwrap(summaries.first { $0.id == project.id })
        XCTAssertTrue(summary.isPlanned)
        XCTAssertTrue(summary.isPlanOnly)
        XCTAssertEqual(summary.openSegmentCount, 1)
        XCTAssertTrue(summary.sourceExists)
        XCTAssertEqual(summary.libraryKind, "Planned")
        XCTAssertFalse(summary.isRemovableByCleanup)
        XCTAssertTrue(StudioProjectSummary.menuDrafts(from: summaries).isEmpty)
        XCTAssertEqual(StudioProjectSummary.continuablePlans(from: summaries).map(\.id), [project.id])
    }

    func testCreatedPlanFromTemplateUsesItsSegmentsAndName() throws {
        let file = StudioPlanFixtures.builtInTemplates.appendingPathComponent("basic-video.tinyclips-plan.json")
        let template = try StudioPlanTemplateJSON.read(data: Data(contentsOf: file)).template
        let store = StudioProjectStore(rootURL: root, now: { StudioPlanFixtures.now })
        let project = try store.createPlannedProject(name: "", template: template, appVersion: "1.0")
        XCTAssertEqual(project.name, template.name)
        XCTAssertEqual(project.schemaVersion, 4)
        XCTAssertEqual(project.plan?.segments.map(\.title), template.segments.map(\.title))
        XCTAssertTrue(project.plan?.segments.allSatisfy { $0.status == .notRecorded } ?? false)
    }

    func testContinuablePlansSkipFinishedPlansNewestFirst() {
        func summary(_ id: String, open: Int, planned: Bool = true, opened: Double) -> StudioProjectSummary {
            StudioProjectSummary(id: id, name: id, createdAt: Date(timeIntervalSince1970: 0),
                                 lastOpenedAt: Date(timeIntervalSince1970: opened), isDraft: true, isFlat: false,
                                 keepSources: false, sizeOnDisk: 0, sourceExists: true, isPlanned: planned,
                                 openSegmentCount: open)
        }
        let listed = StudioProjectSummary.continuablePlans(from: [
            summary("old", open: 2, opened: 10), summary("done", open: 0, opened: 30),
            summary("plain", open: 0, planned: false, opened: 40), summary("new", open: 1, opened: 20),
        ])
        XCTAssertEqual(listed.map(\.id), ["new", "old"])
    }

    func testLibraryShowsAPlansProgressBesideItsBadge() {
        func summary(open: Int, planned: Bool, draft: Bool = true) -> StudioProjectSummary {
            StudioProjectSummary(id: "p", name: "Demo", createdAt: Date(timeIntervalSince1970: 0),
                                 lastOpenedAt: Date(timeIntervalSince1970: 1), isDraft: draft, isFlat: false,
                                 keepSources: false, sizeOnDisk: 0, sourceExists: true, isPlanned: planned,
                                 openSegmentCount: open)
        }
        XCTAssertEqual(summary(open: 2, planned: true).libraryDetail(date: "Today"), "Today · 2 segments to record")
        XCTAssertEqual(summary(open: 1, planned: true).libraryPlanProgress, "1 segment to record")
        XCTAssertEqual(summary(open: 0, planned: true, draft: false).libraryDetail(date: "Today"),
                       "Project · Today · Nothing left to record")
        XCTAssertNil(summary(open: 0, planned: false).libraryPlanProgress)
        XCTAssertEqual(summary(open: 0, planned: false).libraryDetail(date: "Today"), "Draft · Today")
    }

    func testPlanTextDescribesSegmentsForTheSidebarAndVoiceOver() {
        let takes = [
            StudioPlanTake(id: "a", name: "Take 1", createdAt: Date(timeIntervalSince1970: 10)),
            StudioPlanTake(id: "b", name: "Take 2", createdAt: Date(timeIntervalSince1970: 20)),
            StudioPlanTake(id: "c", name: "Take 3", createdAt: Date(timeIntervalSince1970: 20)),
        ]
        let recorded = StudioPlanSegment(id: "s1", title: "Intro", status: .recorded, takes: takes, activeTakeId: "b")
        let open = StudioPlanSegment(id: "s2", title: "  ")
        let skipped = StudioPlanSegment(id: "s3", title: "Outro", status: .skipped)

        XCTAssertEqual(StudioPlanText.summary([]), "No segments yet")
        XCTAssertEqual(StudioPlanText.summary([recorded, open, skipped]), "3 segments · 1 to record")
        XCTAssertEqual(StudioPlanText.summary([recorded]), "1 segment · nothing left to record")
        XCTAssertEqual(StudioPlanText.detail(open), "To record · No takes")
        XCTAssertEqual(StudioPlanText.rowLabel(recorded, number: 1, total: 3), "Segment 1 of 3: Intro, recorded, 3 takes")
        XCTAssertEqual(StudioPlanText.rowLabel(open, number: 2, total: 3),
                       "Segment 2 of 3: \(StudioPlanTemplate.untitledSegment), to record, no takes")
        XCTAssertEqual(StudioPlanText.takesNewestFirst(recorded).map(\.id), ["b", "c", "a"])
        XCTAssertTrue(StudioPlanText.isRecordAgain(recorded))
        XCTAssertFalse(StudioPlanText.isRecordAgain(open))
        XCTAssertEqual(StudioPlanText.inclusionMessage(.include, status: .recorded), "Segment included again.")
        XCTAssertEqual(StudioPlanText.inclusionMessage(.include, status: .notRecorded),
                       "Segment included again, and still to record.")
        XCTAssertEqual(StudioPlanText.canvasHeading(number: 2, hasSegments: true), "Record or import Segment 2")
        XCTAssertEqual(StudioPlanText.canvasHeading(number: nil, hasSegments: true), "Nothing left to record")
        XCTAssertEqual(StudioPlanText.canvasHeading(number: nil, hasSegments: false), "Add a segment to start")
        XCTAssertEqual(StudioPlanText.canvasMessage(target: skipped, hasSegments: true), "Outro")
    }

    func testStartChooserListsReadableTemplatesAndAtMostTenPlans() {
        let templates = StudioStartTemplateItem.items(from: [
            StudioPlanTemplateInfo(id: "builtin:demo", name: "Demo", segmentCount: 4, isBuiltIn: true),
            StudioPlanTemplateInfo(id: "broken", name: "broken", segmentCount: 0, isBuiltIn: false, error: "Bad JSON"),
            StudioPlanTemplateInfo(id: "mine", name: "Mine", segmentCount: 1, isBuiltIn: false),
        ])
        XCTAssertEqual(templates.map(\.id), ["builtin:demo", "mine"])
        XCTAssertEqual(templates.map(\.detail), ["Built-in · 4 segments", "1 segment"])

        let summaries = (0..<12).map { index in
            StudioProjectSummary(id: "plan-\(index)", name: "Plan \(index)", createdAt: Date(timeIntervalSince1970: 0),
                                 lastOpenedAt: Date(timeIntervalSince1970: Double(index)), isDraft: true, isFlat: false,
                                 keepSources: false, sizeOnDisk: 0, sourceExists: true, isPlanned: true,
                                 openSegmentCount: 1)
        }
        let plans = StudioStartPlanItem.items(from: summaries)
        XCTAssertEqual(plans.count, StudioStartPlanItem.maxCount)
        XCTAssertEqual(plans.first?.id, "plan-11")
        XCTAssertEqual(StudioStartPlanItem.continueSummary([]), "")
        XCTAssertEqual(StudioStartPlanItem.continueSummary(Array(plans.prefix(1))), "Pick up “Plan 11” where you left off.")
        XCTAssertEqual(StudioStartPlanItem.continueSummary(plans), "10 planned projects still have segments to record.")
    }

    func testDeletingTakeMediaRemovesOnlyItsFiles() throws {
        let store = StudioProjectStore(rootURL: root, now: { StudioPlanFixtures.now })
        let fixture = try stashFixture()
        let directory = root.appendingPathComponent(fixture.id, isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        try Data(contentsOf: StudioPlanFixtures.url("planned-with-stash.json"))
            .write(to: directory.appendingPathComponent("project.json"))
        let files = ["intro-1-screen.mp4", "intro-1-events.json", "intro-2-screen.mp4", "intro-2-camera.mp4",
                     "intro-2-events.json", "demo.mp4"]
        for name in files { try Data("x".utf8).write(to: directory.appendingPathComponent(name)) }

        let live = try store.load(id: fixture.id)
        let expected = StudioEditableState(project: live)
        let removal = try StudioPlanEditing.deleteTake(live, segmentID: "intro", takeID: "take-intro-1")
        XCTAssertEqual(removal.removedSourceIDs, ["intro-1-source"])
        try withExtendedLifetime(store.acquireExportLease(id: fixture.id)) { () throws -> Void in
            XCTAssertThrowsError(try store.deleteLibraryProject(id: fixture.id)) {
                XCTAssertEqual($0 as? StudioLibraryActionError, .inUse)
            }
            XCTAssertThrowsError(try store.commitMediaRemoval(StudioEditableState(project: removal.project),
                                                              id: fixture.id, expected: expected)) {
                XCTAssertEqual($0 as? StudioLibraryActionError, .inUse)
            }
            XCTAssertTrue(FileManager.default.fileExists(atPath: directory.appendingPathComponent(files[0]).path))
        }
        let saved = try store.commitMediaRemoval(StudioEditableState(project: removal.project), id: fixture.id,
                                                 expected: expected)
        XCTAssertEqual(saved.mediaSources?.map(\.id), ["intro-2-source", "demo-source"])
        XCTAssertNotEqual(saved.sources.screen.file, "intro-1-screen.mp4")
        let remaining = Set(try FileManager.default.contentsOfDirectory(atPath: directory.path))
        XCTAssertFalse(remaining.contains("intro-1-screen.mp4"))
        XCTAssertFalse(remaining.contains("intro-1-events.json"))
        for name in files.dropFirst(2) { XCTAssertTrue(remaining.contains(name), name) }

        XCTAssertThrowsError(try store.commitMediaRemoval(StudioEditableState(project: removal.project), id: fixture.id,
                                                          expected: expected))
    }

    func testDeletingFirstTakeCanPromoteARecordingWithoutEventsButCannotAdoptUnownedFiles() throws {
        let store = StudioProjectStore(rootURL: root, now: { StudioPlanFixtures.now })
        var fixture = try stashFixture()
        let index = try XCTUnwrap(fixture.mediaSources?.firstIndex { $0.id == "intro-2-source" })
        fixture.mediaSources?[index].sources.events = nil
        let directory = root.appendingPathComponent(fixture.id, isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        try StudioPlanFixtures.write(fixture).write(to: directory.appendingPathComponent("project.json"),
                                                   atomically: true, encoding: .utf8)
        for name in ["intro-1-screen.mp4", "intro-1-events.json", "intro-2-screen.mp4", "intro-2-camera.mp4", "demo.mp4"] {
            try Data(name.utf8).write(to: directory.appendingPathComponent(name))
        }

        let live = try store.load(id: fixture.id)
        let expected = StudioEditableState(project: live)
        let proposal = try StudioPlanEditing.deleteTake(live, segmentID: "intro", takeID: "take-intro-1").project
        func commit(_ project: StudioProject) throws -> StudioProject {
            try store.commitMediaRemoval(StudioEditableState(project: project), id: fixture.id, expected: expected)
        }
        var explicit = proposal
        explicit.sources.events = "events.json"
        XCTAssertThrowsError(try commit(explicit))
        let unrelated = directory.appendingPathComponent("events.json")
        try Data("unowned".utf8).write(to: unrelated)
        XCTAssertThrowsError(try commit(proposal))
        XCTAssertEqual(try Data(contentsOf: unrelated), Data("unowned".utf8))
        try FileManager.default.removeItem(at: unrelated)

        let saved = try commit(proposal)
        XCTAssertEqual(saved.sources.screen.file, "intro-2-screen.mp4")
        XCTAssertNil(saved.sources.events)
        XCTAssertEqual(saved.plan?.segments.first?.activeTakeId, "take-intro-2")
        XCTAssertEqual(saved.timeline?.clips.first?.takeId, "take-intro-2")
        XCTAssertEqual(try Data(contentsOf: directory.appendingPathComponent("intro-2-screen.mp4")), Data("intro-2-screen.mp4".utf8))
        XCTAssertFalse(FileManager.default.fileExists(atPath: directory.appendingPathComponent("intro-1-events.json").path))
    }

    // MARK: - Templates

    func testTemplateWarningMessages() {
        XCTAssertNil(StudioPlanTemplateReadResult.describeWarnings("Demo", count: 0))
        XCTAssertEqual(StudioPlanTemplateReadResult.describeWarnings("Demo", count: 1),
                       "One setting in “Demo” wasn't recognized, so its segment uses the default instead.")
        XCTAssertEqual(StudioPlanTemplateReadResult.describeWarnings("Demo", count: 3),
                       "3 settings in “Demo” weren't recognized, so their segments use the defaults instead.")
    }
}
