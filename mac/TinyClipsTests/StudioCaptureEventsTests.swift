import Carbon.HIToolbox
import AVFoundation
import CoreMedia
import XCTest
@testable import TinyClips

final class StudioCaptureEventsTests: XCTestCase {
    func testStaticScreenFinalFrameExtendsTheVideoTrack() async throws {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString + ".mp4")
        defer { try? FileManager.default.removeItem(at: url) }
        let writer = try AVAssetWriter(outputURL: url, fileType: .mp4)
        let input = AVAssetWriterInput(mediaType: .video, outputSettings: [
            AVVideoCodecKey: AVVideoCodecType.h264, AVVideoWidthKey: 64, AVVideoHeightKey: 64
        ])
        writer.add(input)

        var pixels: CVPixelBuffer?
        XCTAssertEqual(CVPixelBufferCreate(nil, 64, 64, kCVPixelFormatType_32BGRA, nil, &pixels), kCVReturnSuccess)
        let image = try XCTUnwrap(pixels)
        var format: CMVideoFormatDescription?
        XCTAssertEqual(CMVideoFormatDescriptionCreateForImageBuffer(allocator: nil, imageBuffer: image,
                                                                     formatDescriptionOut: &format), noErr)
        let start = CMTime(value: 10, timescale: 1)
        let end = CMTime(value: 15, timescale: 1)
        let frameDuration = CMTime(value: 1, timescale: 60)
        let description = try XCTUnwrap(format)
        var timing = CMSampleTimingInfo(duration: frameDuration, presentationTimeStamp: start, decodeTimeStamp: .invalid)
        var sample: CMSampleBuffer?
        XCTAssertEqual(CMSampleBufferCreateReadyWithImageBuffer(allocator: nil, imageBuffer: image,
                                                                 formatDescription: description,
                                                                 sampleTiming: &timing,
                                                                 sampleBufferOut: &sample), noErr)
        let firstFrame = try XCTUnwrap(sample)
        let hold = try XCTUnwrap(VideoRecorder.screenEndFrame(firstFrame, at: end, frameDuration: frameDuration))

        guard writer.startWriting() else { return XCTFail(String(describing: writer.error)) }
        writer.startSession(atSourceTime: start)
        guard input.append(firstFrame), input.append(hold) else {
            writer.cancelWriting()
            return XCTFail("Could not append the static screen frames: \(String(describing: writer.error))")
        }
        input.markAsFinished()
        await writer.finishWriting()
        XCTAssertEqual(writer.status, .completed)

        let tracks = try await AVURLAsset(url: url).loadTracks(withMediaType: .video)
        let track = try XCTUnwrap(tracks.first)
        let playableSeconds = try await track.load(.timeRange).duration.seconds
        XCTAssertGreaterThanOrEqual(playableSeconds, 5)
        XCTAssertLessThanOrEqual(playableSeconds, 5 + 1.0 / 30)
        let labels = StudioShortcutSample.annotations([.init(time: 4.75, label: "Tab")], duration: playableSeconds)
        XCTAssertEqual(labels.map(\.text), ["Tab"])
    }

    @MainActor
    func testShortcutFilterNeverTreatsShiftAndOptionTypingAsShortcuts() {
        XCTAssertNil(StudioRecordingCoordinator.shortcutLabel(keyCode: kVK_ANSI_A, flags: []))
        XCTAssertNil(StudioRecordingCoordinator.shortcutLabel(keyCode: kVK_ANSI_A, flags: [.maskShift, .maskAlternate]))
        XCTAssertEqual(StudioRecordingCoordinator.shortcutLabel(keyCode: kVK_Escape, flags: []), "Esc")
        XCTAssertEqual(StudioRecordingCoordinator.shortcutLabel(keyCode: kVK_Tab, flags: [.maskCommand]), "Command+Tab")
        XCTAssertEqual(StudioRecordingCoordinator.shortcutLabel(keyCode: kVK_LeftArrow, flags: [.maskShift]), "Shift+Left")
        XCTAssertEqual(StudioRecordingCoordinator.shortcutLabel(keyCode: kVK_F5, flags: []), "F5")
        XCTAssertEqual(StudioRecordingCoordinator.shortcutLabel(keyCode: kVK_F15, flags: []), "F15")
    }

    func testShortcutsBecomeEditableAnnotationsClippedToThePlayableScreen() throws {
        let marks = StudioShortcutSample.annotations([
            .init(time: -1, label: "Esc"),
            .init(time: 0.5, label: "Command+C"),
            .init(time: 1, label: "Command+V"),
            .init(time: 3.75, label: "Tab"),
            .init(time: 4, label: "Return")
        ], duration: 4)
        XCTAssertEqual(marks.map(\.text), ["Command+C", "Command+V", "Tab"])
        XCTAssertEqual(marks.map(\.start), [0.5, 1, 3.75])
        XCTAssertEqual(marks.map(\.end), [1, 2.5, 4])
        XCTAssertTrue(marks.allSatisfy { $0.kind == StudioAnnotationKind.text && $0.attach == .frame })

        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = StudioProjectStore(rootURL: directory)
        let paths = try store.beginRecording()
        var request = StudioProjectCreationRequest(screenWidth: 1920, screenHeight: 1080, screenDuration: 4, appVersion: "test")
        request.annotations = marks
        _ = try store.completeRecording(id: paths.id, request: request)
        let project = try store.load(id: paths.id)
        XCTAssertEqual(project.timeline?.clips.first?.overlays?.annotations, marks)
        XCTAssertTrue(project.overlays.annotations.isEmpty)
        XCTAssertFalse(FileManager.default.fileExists(atPath: paths.eventsURL.path))

        var editor = StudioEditorModel(project: project)
        func renderedLabels(at time: Double, in project: StudioProject) -> [String] {
            let frame = StudioLayoutResolver.resolve(
                project: project, time: time, canvasWidth: 1920, canvasHeight: 1080, events: nil
            )
            return StudioAnnotationGeometry.resolveAll(
                project: project, frame: frame, time: time, canvasWidth: 1920, canvasHeight: 1080
            ).map(\.text)
        }
        XCTAssertEqual(renderedLabels(at: 0.5, in: editor.project), ["Command+C"])
        XCTAssertEqual(renderedLabels(at: 1, in: editor.project), ["Command+V"])
        XCTAssertTrue(renderedLabels(at: 2.5, in: editor.project).isEmpty)
        XCTAssertTrue(editor.removeAnnotation(at: 0).changed)
        XCTAssertTrue(renderedLabels(at: 0.5, in: editor.project).isEmpty)
        XCTAssertEqual(renderedLabels(at: 1, in: editor.project), ["Command+V"])
    }

    @MainActor
    func testSegmentRefusesToReplaceAnInFlightCapture() async throws {
        let manager = CaptureManager()
        try await manager.performAutomationCapture {
            do {
                _ = try await manager.recordStudioSegment()
                XCTFail("A segment cannot take ownership of another capture")
            } catch {
                XCTAssertTrue(error is StudioEditorInputError)
            }
            XCTAssertTrue(manager.isScreenshotCaptureInProgress)
            XCTAssertFalse(manager.isRecording)
        }
        XCTAssertFalse(manager.isAnyCaptureInProgress)
    }

    @MainActor
    func testEveryCaptureKindStartsCursorSamplingWithClickVisualsDisabled() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = StudioProjectStore(rootURL: directory)

        for kind: StudioCaptureKind in [.window, .display, .region] {
            let coordinator = try StudioRecordingCoordinator(
                store: store,
                captureRegion: CaptureRegion(
                    sourceRect: CGRect(x: 0, y: 15, width: 1440, height: 870),
                    displayID: 1,
                    scaleFactor: 2
                ),
                captureKind: kind,
                initialCameraCorner: .bottomRight,
                clickVisualsEnabled: false,
                frameRate: 30
            )
            defer { coordinator.deleteUnfinishedProject() }
            var requestsForTime = 0
            var paused = false
            coordinator.startCursorSampling(
                timeProvider: {
                    requestsForTime += 1
                    // No first frame yet: do not query the live pointer or display.
                    return nil
                },
                isPaused: { paused }
            )

            let timer = try XCTUnwrap(coordinator.cursorTimer, "\(kind) must collect cursor events")
            timer.fire()
            XCTAssertEqual(requestsForTime, 1)
            paused = true
            timer.fire()
            XCTAssertEqual(requestsForTime, 1)
            coordinator.stopCursorSampling()
            XCTAssertFalse(timer.isValid)
            XCTAssertNil(coordinator.cursorTimer)
        }
    }

    func testProjectFrameRateIsTheConfiguredRateNotTheFilesAverage() {
        // Little moved on screen, so the file averages 7 frames a second. It was recorded at 60.
        XCTAssertEqual(StudioCaptureEvents.projectFrameRate(configured: 60, measured: 7.2), 60)
        XCTAssertEqual(StudioCaptureEvents.projectFrameRate(configured: 24, measured: 24), 24)
        XCTAssertEqual(StudioCaptureEvents.projectFrameRate(configured: 1000, measured: 30), 240)
    }

    func testProjectFrameRateFallsBackToTheFileButNeverBelowThirty() {
        XCTAssertEqual(StudioCaptureEvents.projectFrameRate(configured: 0, measured: 7.2), 30)
        XCTAssertEqual(StudioCaptureEvents.projectFrameRate(configured: .nan, measured: 59.94), 60)
        XCTAssertEqual(StudioCaptureEvents.projectFrameRate(configured: 0, measured: 0), 30)
        XCTAssertEqual(StudioCaptureEvents.projectFrameRate(configured: 0, measured: .infinity), 30)
    }

    func testNormalizedPointDropsClicksOutsideCaptureRect() {
        let rect = CGRect(x: 10, y: 20, width: 200, height: 100)

        XCTAssertEqual(
            StudioCaptureEvents.normalizedPoint(CGPoint(x: 110, y: 70), in: rect, dropsOutside: true),
            CGPoint(x: 0.5, y: 0.5)
        )
        XCTAssertNil(StudioCaptureEvents.normalizedPoint(CGPoint(x: 9.9, y: 70), in: rect, dropsOutside: true))
    }

    func testWindowPointerEventsUseCaptureLocalPointsNotRetinaPixels() {
        let windowRect = CGRect(x: 0, y: 15, width: 1440, height: 870)
        let point = StudioCaptureEvents.sourcePoint(
            forGlobalPoint: CGPoint(x: 720, y: 450),
            screenFrame: CGRect(x: 0, y: 0, width: 1440, height: 900),
            captureRect: windowRect
        )
        XCTAssertEqual(point, CGPoint(x: 720, y: 435))

        let captureRect = CGRect(origin: .zero, size: windowRect.size)
        let events = StudioCaptureEvents.makeEvents(
            captureWidth: 2880,
            captureHeight: 1740,
            captureScale: 2,
            captureKind: .window,
            clicks: StudioCaptureEvents.normalizedClicks(
                [StudioCaptureClickSample(t: 1, point: point, button: .right)],
                captureRect: captureRect
            ),
            cursor: StudioCaptureEvents.normalizedCursorSamples(
                [StudioCaptureCursorSampleInput(t: 1, point: point)],
                captureRect: captureRect
            ),
            cameraCorners: []
        )

        XCTAssertEqual(events.capture, StudioCaptureInfo(width: 2880, height: 1740, scale: 2, kind: .window))
        XCTAssertEqual(events.clicks, [StudioClickEvent(t: 1, x: 0.5, y: 0.5, button: .right)])
        XCTAssertEqual(events.cursor, [StudioCursorSample(t: 1, x: 0.5, y: 0.5)])
    }

    func testWindowPointerMappingOnSecondaryDisplaysKeepsOutsideCursorButDropsOutsideClicks() {
        for screenFrame in [
            CGRect(x: -1920, y: -200, width: 1920, height: 1080),
            CGRect(x: 300, y: 900, width: 1920, height: 1080)
        ] {
            let windowRect = CGRect(x: 100, y: 50, width: 800, height: 600)
            let point = StudioCaptureEvents.sourcePoint(
                forGlobalPoint: CGPoint(x: screenFrame.minX + 500, y: screenFrame.maxY - 350),
                screenFrame: screenFrame,
                captureRect: windowRect
            )
            XCTAssertEqual(point, CGPoint(x: 400, y: 300))

            let outside = StudioCaptureEvents.sourcePoint(
                forGlobalPoint: CGPoint(x: screenFrame.minX + 20, y: screenFrame.maxY - 350),
                screenFrame: screenFrame,
                captureRect: windowRect
            )
            let captureRect = CGRect(origin: .zero, size: windowRect.size)
            XCTAssertTrue(StudioCaptureEvents.normalizedClicks(
                [StudioCaptureClickSample(t: 1, point: outside)], captureRect: captureRect
            ).isEmpty)
            XCTAssertEqual(
                StudioCaptureEvents.normalizedCursorSamples(
                    [StudioCaptureCursorSampleInput(t: 1, point: outside)], captureRect: captureRect
                ),
                [StudioCursorSample(t: 1, x: -0.1, y: 0.5)]
            )
        }
    }

    func testNormalizedClicksSortAndKeepButtons() {
        let samples = [
            StudioCaptureClickSample(t: 2, point: CGPoint(x: 110, y: 70), button: .right),
            StudioCaptureClickSample(t: 1, point: CGPoint(x: 10, y: 20), button: .left),
            StudioCaptureClickSample(t: 3, point: CGPoint(x: 211, y: 20), button: .middle)
        ]

        let clicks = StudioCaptureEvents.normalizedClicks(
            samples,
            captureRect: CGRect(x: 10, y: 20, width: 200, height: 100)
        )

        XCTAssertEqual(clicks.count, 2)
        XCTAssertEqual(clicks[0], StudioClickEvent(t: 1, x: 0, y: 0, button: .left))
        XCTAssertEqual(clicks[1], StudioClickEvent(t: 2, x: 0.5, y: 0.5, button: .right))
    }

    func testCursorSamplesAreThinnedSortedAndDeduplicated() {
        let samples = [
            StudioCaptureCursorSampleInput(t: 0.010, point: CGPoint(x: 20, y: 20)),
            StudioCaptureCursorSampleInput(t: 0.000, point: CGPoint(x: 20, y: 20)),
            StudioCaptureCursorSampleInput(t: 0.020, point: CGPoint(x: 20, y: 20)),
            StudioCaptureCursorSampleInput(t: 0.040, point: CGPoint(x: 30, y: 40)),
            StudioCaptureCursorSampleInput(t: 0.050, point: CGPoint(x: 50, y: 50)),
            StudioCaptureCursorSampleInput(t: 0.070, point: CGPoint(x: 30, y: 40))
        ]

        let cursor = StudioCaptureEvents.normalizedCursorSamples(
            samples,
            captureRect: CGRect(x: 10, y: 20, width: 100, height: 100),
            maxSamplesPerSecond: 60
        )

        XCTAssertEqual(cursor, [
            StudioCursorSample(t: 0, x: 0.1, y: 0),
            StudioCursorSample(t: 0.04, x: 0.2, y: 0.2)
        ])
    }

    func testCursorSamplesKeepAShapeOrHiddenChangeAtTheSamePoint() {
        let point = CGPoint(x: 20, y: 20)
        let samples = [
            StudioCaptureCursorSampleInput(t: 0, point: point, shape: "1"),
            StudioCaptureCursorSampleInput(t: 0.1, point: point, shape: "1"),
            StudioCaptureCursorSampleInput(t: 0.2, point: point, shape: "2"),
            StudioCaptureCursorSampleInput(t: 0.3, point: point, shape: "2", hidden: true),
            StudioCaptureCursorSampleInput(t: 0.4, point: point, shape: "2", hidden: false),
        ]

        let cursor = StudioCaptureEvents.normalizedCursorSamples(
            samples,
            captureRect: CGRect(x: 10, y: 20, width: 100, height: 100)
        )

        XCTAssertEqual(cursor, [
            StudioCursorSample(t: 0, x: 0.1, y: 0, shape: "1"),
            StudioCursorSample(t: 0.2, x: 0.1, y: 0, shape: "2"),
            StudioCursorSample(t: 0.3, x: 0.1, y: 0, shape: "2", hidden: true),
            StudioCursorSample(t: 0.4, x: 0.1, y: 0, shape: "2"),
        ])
    }

    func testCursorSamplesCanFallOutsideCaptureRect() {
        let cursor = StudioCaptureEvents.normalizedCursorSamples(
            [StudioCaptureCursorSampleInput(t: 1, point: CGPoint(x: 0, y: 220))],
            captureRect: CGRect(x: 10, y: 20, width: 100, height: 100)
        )

        XCTAssertEqual(cursor, [StudioCursorSample(t: 1, x: -0.1, y: 2)])
    }

    func testCameraCornersStartAtInitialCornerAndDropDuplicates() {
        let corners = StudioCaptureEvents.cameraCornerEvents(
            initialCorner: .bottomRight,
            changes: [
                StudioCameraCornerEvent(t: 2, corner: .topLeft),
                StudioCameraCornerEvent(t: 1, corner: .bottomRight),
                StudioCameraCornerEvent(t: 3, corner: .topLeft),
                StudioCameraCornerEvent(t: 4, corner: .bottomLeft)
            ]
        )

        XCTAssertEqual(corners, [
            StudioCameraCornerEvent(t: 0, corner: .bottomRight),
            StudioCameraCornerEvent(t: 2, corner: .topLeft),
            StudioCameraCornerEvent(t: 4, corner: .bottomLeft)
        ])
    }

    func testProjectCreationRequestCarriesCaptureDefaults() {
        let overlay = StudioClickOverlay(
            enabled: false,
            color: "#123456",
            size: 44,
            strokeWidth: 4,
            opacity: 0.5,
            duration: 0.6
        )
        var style = StudioStyle()
        style.canvas.aspect = .square
        style.canvas.padding = 0.2
        let request = StudioCaptureEvents.makeProjectCreationRequest(
            name: "TinyClips 2026-10-03 at 07.26.39",
            screen: StudioCaptureMediaInfo(width: 1920, height: 1080, duration: 5, frameRate: 60),
            camera: StudioCaptureMediaInfo(width: 640, height: 480, duration: 4, frameRate: 30),
            cameraStartOffset: 0.25,
            bubbleAnchor: .topRight,
            clickOverlay: overlay,
            branding: true,
            appVersion: "1.2.3",
            style: style
        )

        XCTAssertEqual(request.name, "TinyClips 2026-10-03 at 07.26.39")
        XCTAssertEqual(request.screenWidth, 1920)
        XCTAssertEqual(request.screenFrameRate, 60)
        XCTAssertEqual(request.camera, StudioCameraCreationInfo(width: 640, height: 480, duration: 4, startOffset: 0.25))
        XCTAssertEqual(request.bubbleAnchor, .topRight)
        XCTAssertEqual(request.clickOverlay, overlay)
        XCTAssertTrue(request.branding)
        XCTAssertEqual(request.appVersion, "1.2.3")
        XCTAssertEqual(request.style, style)

        // A recorder that does not say what the sound tracks hold leaves the project without a list.
        XCTAssertNil(request.screenAudioTracks)
        let withSound = StudioCaptureEvents.makeProjectCreationRequest(
            name: "Recording",
            screen: StudioCaptureMediaInfo(width: 1920, height: 1080, duration: 5, frameRate: 60, audioTrackCount: 2),
            screenAudioTracks: ["system", "microphone"],
            camera: nil,
            cameraStartOffset: 0,
            bubbleAnchor: .topRight,
            clickOverlay: overlay,
            branding: false,
            appVersion: "1.2.3"
        )
        XCTAssertEqual(withSound.screenAudioTracks, ["system", "microphone"])
    }

    func testTheSoundTracksAreListedOnlyWhenTheFileHasOneForEachInput() {
        XCTAssertEqual(
            StudioCaptureEvents.screenAudioTracks(recorded: [.system, .microphone], trackCountInFile: 2),
            ["system", "microphone"]
        )
        XCTAssertEqual(StudioCaptureEvents.screenAudioTracks(recorded: [.microphone], trackCountInFile: 1), ["microphone"])
        XCTAssertEqual(StudioCaptureEvents.screenAudioTracks(recorded: [.system], trackCountInFile: 1), ["system"])

        // A recording without sound says that it has none.
        XCTAssertEqual(StudioCaptureEvents.screenAudioTracks(recorded: [], trackCountInFile: 0), [])

        // An input that never got a sample may be missing from the file, and a file can have a
        // track nobody set up. Either way the list would not fit the file.
        XCTAssertNil(StudioCaptureEvents.screenAudioTracks(recorded: [.system, .microphone], trackCountInFile: 1))
        XCTAssertNil(StudioCaptureEvents.screenAudioTracks(recorded: [.system], trackCountInFile: 2))
        XCTAssertNil(StudioCaptureEvents.screenAudioTracks(recorded: [], trackCountInFile: 1))
        XCTAssertNil(StudioCaptureEvents.screenAudioTracks(recorded: [.system], trackCountInFile: 0))
    }

    // MARK: - Scenes from the recording
    //
    // Section 9.1 of the format. The shared fixtures hold the cases; these are the ones a fixture
    // cannot hold.

    func testAChangeExactlyAShortestSceneAfterTheLastGetsItsOwnScene() {
        let first = StudioScene(bubble: StudioBubble(anchor: .bottomRight))
        let shortest = StudioCaptureEvents.shortestRecordedScene
        XCTAssertEqual(shortest, StudioEditorModel.minimumSceneDuration)
        XCTAssertEqual(shortest, 0.3)

        var scenes = StudioCaptureEvents.scenes(
            first: first,
            corners: [corner(0, .bottomRight), corner(5, .topLeft), corner(5 + shortest, .topRight)],
            markers: [],
            duration: 20
        )
        XCTAssertEqual(scenes.map(\.start), [0, 5, 5 + shortest])
        XCTAssertEqual(scenes.map(\.bubble.anchor), [.bottomRight, .topLeft, .topRight])

        // And a change exactly that long after the start of the recording.
        scenes = StudioCaptureEvents.scenes(first: first, corners: [corner(shortest, .topLeft)], markers: [], duration: 20)
        XCTAssertEqual(scenes.map(\.start), [0, shortest])
        XCTAssertEqual(scenes[0].bubble.anchor, .bottomRight)
    }

    func testAChangeExactlyAShortestSceneBeforeTheEndIsKept() {
        let first = StudioScene(bubble: StudioBubble(anchor: .bottomRight))
        let shortest = StudioCaptureEvents.shortestRecordedScene

        var scenes = StudioCaptureEvents.scenes(first: first, corners: [corner(20 - shortest, .topLeft)], markers: [], duration: 20)
        XCTAssertEqual(scenes.map(\.start), [0, 20 - shortest])

        // The next number after it is too late.
        scenes = StudioCaptureEvents.scenes(first: first, corners: [corner((20 - shortest).nextUp, .topLeft)], markers: [], duration: 20)
        XCTAssertEqual(scenes.count, 1)
        XCTAssertEqual(scenes[0].bubble.anchor, .bottomRight)
    }

    func testTimesThatAreNoNumbersAreLeftOut() {
        let first = StudioScene(
            start: 4,
            layout: .bubble,
            bubble: StudioBubble(anchor: .bottomRight),
            transition: StudioTransition(kind: .morph, duration: 1)
        )

        let scenes = StudioCaptureEvents.scenes(
            first: first,
            corners: [corner(.nan, .topLeft), corner(.infinity, .topRight), corner(-.infinity, .bottomLeft), corner(6, .topRight)],
            markers: [StudioLayoutMarker(t: .nan, layout: .camera), StudioLayoutMarker(t: 10, layout: .sideBySide)],
            duration: 20
        )

        XCTAssertEqual(scenes.map(\.start), [0, 6, 10])
        XCTAssertEqual(scenes.map(\.bubble.anchor), [.bottomRight, .topRight, .topRight])
        XCTAssertEqual(scenes.map(\.layout), [.bubble, .bubble, .sideBySide])

        // The first scene starts at 0 whatever it was given, and is entered as it was given.
        XCTAssertEqual(scenes[0].transition, StudioTransition(kind: .morph, duration: 1))
        XCTAssertEqual(scenes[1].transition, StudioTransition(kind: .morph, duration: 0.35))

        // No changes at all.
        let alone = StudioCaptureEvents.scenes(first: first, corners: [], markers: [], duration: 20)
        XCTAssertEqual(alone.map(\.start), [0])
    }

    func testTheRequestCarriesWhatWasChangedWhileRecording() {
        let corners = [corner(0, .topRight), corner(3, .bottomLeft)]
        let markers = [StudioLayoutMarker(t: 5, layout: .camera)]
        let request = StudioCaptureEvents.makeProjectCreationRequest(
            name: "Recording",
            screen: StudioCaptureMediaInfo(width: 1920, height: 1080, duration: 12, frameRate: 30),
            camera: StudioCaptureMediaInfo(width: 640, height: 480, duration: 12, frameRate: 30),
            cameraStartOffset: 0,
            bubbleAnchor: .topRight,
            clickOverlay: StudioClickOverlay(),
            branding: false,
            appVersion: "1.2.3",
            cameraCorners: corners,
            layoutMarkers: markers
        )
        XCTAssertEqual(request.cameraCorners, corners)
        XCTAssertEqual(request.layoutMarkers, markers)
    }

    private func corner(_ t: Double, _ anchor: StudioAnchor) -> StudioCameraCornerEvent {
        StudioCameraCornerEvent(t: t, corner: anchor)
    }

    func testEventsDocumentCarriesCaptureMetadata() {
        let events = StudioCaptureEvents.makeEvents(
            captureWidth: 100,
            captureHeight: 50,
            captureScale: 2,
            captureKind: .region,
            clicks: [StudioClickEvent(t: 1, x: 0.2, y: 0.3, button: .other)],
            cursor: [StudioCursorSample(t: 2, x: 0.4, y: 0.5)],
            cameraCorners: [StudioCameraCornerEvent(t: 0, corner: .bottomRight)]
        )

        XCTAssertEqual(events.capture, StudioCaptureInfo(width: 100, height: 50, scale: 2, kind: .region))
        XCTAssertEqual(events.clicks, [StudioClickEvent(t: 1, x: 0.2, y: 0.3, button: .other)])
        XCTAssertEqual(events.cursor, [StudioCursorSample(t: 2, x: 0.4, y: 0.5)])
        XCTAssertEqual(events.cameraCorners, [StudioCameraCornerEvent(t: 0, corner: .bottomRight)])
        XCTAssertNil(events.capture.cursorInVideo)
        XCTAssertNil(events.pointerTrack)
    }

    func testARecordingWithoutThePointerSaysSoEvenWithoutImages() throws {
        let events = StudioCaptureEvents.makeEvents(
            captureWidth: 100,
            captureHeight: 50,
            captureScale: 2,
            captureKind: .display,
            clicks: [],
            cursor: [StudioCursorSample(t: 0, x: 0.5, y: 0.5)],
            cursorInVideo: false,
            cameraCorners: []
        )

        XCTAssertEqual(events.capture.cursorInVideo, false)
        XCTAssertNil(StudioPointer.state(at: 0, events: events, overlay: StudioCursorOverlay()))
        let json = try XCTUnwrap(JSONSerialization.jsonObject(with: StudioJSON.makeEncoder().encode(events)) as? [String: Any])
        XCTAssertEqual((json["capture"] as? [String: Any])?["cursorInVideo"] as? Bool, false)
        XCTAssertNil(json["cursorShapes"])
    }

    func testEventsWithoutThePointerInTheVideoCarryItsImages() throws {
        let shape = StudioCursorShape(id: "1", image: "iVBORw0KGgo=", width: 17, height: 23, hotX: 4, hotY: 3)
        let events = StudioCaptureEvents.makeEvents(
            captureWidth: 100,
            captureHeight: 50,
            captureScale: 2,
            captureKind: .display,
            clicks: [],
            cursor: [StudioCursorSample(t: 0, x: 0.5, y: 0.5, shape: "1")],
            cursorShapes: [shape],
            cursorInVideo: false,
            cameraCorners: []
        )

        XCTAssertEqual(events.capture.cursorInVideo, false)
        XCTAssertEqual(events.cursorShapes, [shape])
        XCTAssertNotNil(events.pointerTrack)
        let json = try XCTUnwrap(JSONSerialization.jsonObject(with: StudioJSON.makeEncoder().encode(events)) as? [String: Any])
        XCTAssertEqual((json["capture"] as? [String: Any])?["cursorInVideo"] as? Bool, false)
        XCTAssertEqual((json["cursorShapes"] as? [[String: Any]])?.first?["hotX"] as? Double, 4)
    }
}
