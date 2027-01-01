import Combine
import XCTest
@testable import TinyClips

final class StudioProjectTests: XCTestCase {
    private var directoryURL: URL!
    private let fixedDate = Date(timeIntervalSince1970: 1_800)
    private let validID = "3f0013cf-ba10-4453-af91-792b7882dae6"
    private let otherID = "11111111-2222-3333-4444-555555555555"

    override func setUpWithError() throws {
        directoryURL = FileManager.default.temporaryDirectory
            .appendingPathComponent("TinyClipsStudioTests-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: directoryURL, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws {
        if let directoryURL = directoryURL {
            try? FileManager.default.removeItem(at: directoryURL)
        }
        directoryURL = nil
    }

    func testJSONRoundTripPreservesUnknownPropertiesAtAllLevels() throws {
        let json = """
        {
          "schemaVersion": 1,
          "id": "\(validID)",
          "rootUnknown": { "flag": true },
          "sources": {
            "screen": {
              "width": 1920,
              "height": 1080,
              "duration": 5,
              "screenUnknown": "kept"
            },
            "camera": null,
            "events": null
          },
          "scenes": [
            {
              "start": 0,
              "layout": "bubble",
              "sceneUnknown": 42
            }
          ]
        }
        """.data(using: .utf8)!

        let project = try StudioJSON.makeDecoder().decode(StudioProject.self, from: json)
        let encoded = try StudioJSON.makeEncoder().encode(project)
        let roundTripped = try StudioJSON.makeDecoder().decode(StudioProject.self, from: encoded)

        XCTAssertEqual(roundTripped.extra["rootUnknown"], .object(["flag": .bool(true)]))
        XCTAssertEqual(roundTripped.sources.screen.extra["screenUnknown"], .string("kept"))
        XCTAssertEqual(roundTripped.scenes[0].extra["sceneUnknown"], .number(42))
    }

    func testDefaultsAndTolerantEnums() throws {
        let project = try decodeProject("""
        {
          "schemaVersion": 1,
          "id": "\(validID)",
          "sources": {
            "screen": {
              "width": 100,
              "height": 50,
              "duration": 9
            }
          },
          "canvas": { "aspect": "futureAspect" },
          "camera": { "shape": "futureShape" },
          "scenes": [ { "layout": "futureLayout" } ]
        }
        """)

        XCTAssertEqual(project.createdAt, Date(timeIntervalSince1970: 0))
        XCTAssertEqual(project.canvas.aspect, .auto)
        XCTAssertEqual(project.canvas.padding, 0.06)
        XCTAssertEqual(project.canvas.background.gradientDirectionDegrees, 45)
        XCTAssertEqual(project.camera.shape, .circle)
        XCTAssertEqual(project.scenes[0].layout, .bubble)
        XCTAssertNil(project.sources.camera)
        XCTAssertNil(project.sources.events)
    }

    func testNullCountsAsMissingExceptForNullableProperties() throws {
        let project = try decodeProject("""
        {
          "schemaVersion": 1,
          "id": "\(validID)",
          "app": null,
          "canvas": {
            "background": {
              "preset": null,
              "secondary": null,
              "image": null,
              "gradientDirectionDegrees": null
            }
          },
          "camera": null,
          "scenes": [
            {
              "layout": null,
              "bubble": null,
              "split": null,
              "transition": null
            }
          ],
          "edits": {
            "trimEnd": null,
            "cuts": null,
            "speed": null
          },
          "audio": null,
          "overlays": null,
          "sources": {
            "screen": {
              "width": 100,
              "height": 50,
              "duration": 9,
              "file": null,
              "frameRate": null,
              "external": null
            },
            "camera": null,
            "events": null
          }
        }
        """)

        XCTAssertEqual(project.app, StudioAppInfo())
        XCTAssertEqual(project.camera, StudioCameraStyle())
        XCTAssertEqual(project.scenes[0].layout, .bubble)
        XCTAssertEqual(project.scenes[0].bubble, StudioBubble())
        XCTAssertEqual(project.scenes[0].split, StudioSplit())
        XCTAssertEqual(project.scenes[0].transition, StudioTransition())
        XCTAssertEqual(project.edits.cuts, [])
        XCTAssertEqual(project.edits.speed, [])
        XCTAssertNil(project.edits.trimEnd)
        XCTAssertEqual(project.audio, StudioAudio())
        XCTAssertEqual(project.overlays, StudioOverlays())
        XCTAssertEqual(project.sources.screen.file, "screen.mp4")
        XCTAssertEqual(project.sources.screen.frameRate, 30)
        XCTAssertFalse(project.sources.screen.external)
        XCTAssertNil(project.sources.camera)
        XCTAssertNil(project.sources.events)
        XCTAssertNil(project.canvas.background.preset)
        XCTAssertNil(project.canvas.background.secondary)
        XCTAssertNil(project.canvas.background.image)
        XCTAssertEqual(project.canvas.background.gradientDirectionDegrees, 45)
    }

    func testBackgroundGradientDirectionRoundTrips() throws {
        let project = try decodeProject("""
        {
          "schemaVersion": 1,
          "id": "\(validID)",
          "sources": { "screen": { "width": 1, "height": 1, "duration": 1 } },
          "canvas": { "background": { "gradientDirectionDegrees": 123 } }
        }
        """)

        let encoded = try StudioJSON.makeEncoder().encode(project)
        let restored = try StudioJSON.makeDecoder().decode(StudioProject.self, from: encoded)

        XCTAssertEqual(restored.canvas.background.gradientDirectionDegrees, 123)
    }

    func testCanvasSizeValidatesBothDimensionsAndPreservesLegacyOmission() throws {
        func read(_ canvas: String) throws -> StudioProject {
            try decodeProject("""
            {"id":"\(validID)","sources":{"screen":{"width":640,"height":480,"duration":2}},
             "canvas":{\(canvas)}}
            """)
        }
        func writtenCanvas(_ project: StudioProject) throws -> [String: Any] {
            let object = try JSONSerialization.jsonObject(with: StudioJSON.makeEncoder().encode(project))
            return try XCTUnwrap((object as? [String: Any])?["canvas"] as? [String: Any])
        }
        for legacy in ["", #""size":null"#] {
            let project = try read(legacy)
            XCTAssertNil(project.canvas.size)
            XCTAssertNil(try writtenCanvas(project)["size"])
            XCTAssertEqual(StudioCanvasMath.naturalCanvas(project: project), StudioRect(x: 0, y: 0, width: 640, height: 480))
        }
        let project = try read(#""size":{"width":2,"height":8192,"future":"kept"}"#)
        let size = try XCTUnwrap(try writtenCanvas(project)["size"] as? [String: Any])
        XCTAssertEqual(size["width"] as? Int, 2)
        XCTAssertEqual(size["height"] as? Int, 8192)
        XCTAssertEqual(size["future"] as? String, "kept")
        for pair in ["{}", "false", #"{"width":1280}"#, #"{"width":null,"height":720}"#,
                     #"{"width":"1280","height":720}"#, #"{"width":1279,"height":720}"#,
                     #"{"width":1280,"height":720.5}"#, #"{"width":8194,"height":720}"#, #"{"width":1280,"height":0}"#] {
            XCTAssertThrowsError(try read("\"size\":\(pair)"), pair)
        }
    }

    func testImportedGradientDirectionIsSafeToDisplayWithoutChangingStoredValue() throws {
        for degrees in [1e20, -1e20] {
            let project = try decodeProject("""
            {
              "schemaVersion": 1,
              "id": "\(validID)",
              "sources": { "screen": { "width": 1, "height": 1, "duration": 1 } },
              "canvas": { "background": { "gradientDirectionDegrees": \(degrees) } }
            }
            """)
            let displayed = StudioRenderGeometry.clampedGradientDirectionDegrees(project.canvas.background.gradientDirectionDegrees)
            XCTAssertEqual(Int(displayed), degrees > 0 ? 360 : 0)
            let encoded = try StudioJSON.makeEncoder().encode(project)
            let restored = try StudioJSON.makeDecoder().decode(StudioProject.self, from: encoded)
            XCTAssertEqual(restored.canvas.background.gradientDirectionDegrees, degrees)
        }
    }

    func testTheSoundTrackListIsReadAndWritten_AndLeftOutWhenTheProjectDoesNotSay() throws {
        let project = try decodeProject("""
        {
          "schemaVersion": 1,
          "id": "\(validID)",
          "sources": {
            "screen": {
              "width": 100,
              "height": 50,
              "duration": 9,
              "audioTracks": ["system", null, "microphone", "somethingNew"],
              "screenUnknown": "kept"
            }
          }
        }
        """)

        // A null entry is dropped, as in every list. A word that is not known is kept as it is.
        XCTAssertEqual(project.sources.screen.audioTracks, ["system", "microphone", "somethingNew"])
        XCTAssertNil(project.sources.screen.extra["audioTracks"])
        XCTAssertEqual(project.sources.screen.extra["screenUnknown"], .string("kept"))

        let screen = try screenObject(of: project)
        XCTAssertEqual(screen["audioTracks"] as? [String], ["system", "microphone", "somethingNew"])
        XCTAssertEqual(screen["screenUnknown"] as? String, "kept")

        // An empty list says the file has no sound, and is written as that.
        var silent = project
        silent.sources.screen.audioTracks = []
        let silentScreen = try screenObject(of: silent)
        XCTAssertEqual(silentScreen["audioTracks"] as? [String], [])

        // A project that does not say stays one that does not say.
        for json in [#""audioTracks": null,"#, ""] {
            let unknown = try decodeProject("""
            {
              "schemaVersion": 1,
              "id": "\(validID)",
              "sources": { "screen": { \(json) "width": 100, "height": 50, "duration": 9 } }
            }
            """)
            XCTAssertNil(unknown.sources.screen.audioTracks)
            XCTAssertNil(try screenObject(of: unknown)["audioTracks"])
        }
    }

    func testARecordingsSoundTracksGoIntoItsProject() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })

        var request = creationRequest()
        request.screenAudioTracks = ["system", "microphone"]
        let listed = try store.completeRecording(id: store.beginRecording().id, request: request)
        XCTAssertEqual(listed.sources.screen.audioTracks, ["system", "microphone"])
        XCTAssertEqual(try store.load(id: listed.id).sources.screen.audioTracks, ["system", "microphone"])

        // A recorder that cannot say leaves it out.
        let unknown = try store.completeRecording(id: store.beginRecording().id, request: creationRequest())
        XCTAssertNil(unknown.sources.screen.audioTracks)
        XCTAssertEqual(unknown.audio, StudioAudio())
    }

    func testMarkedMomentsSurviveReopeningAndFollowKeptFramesAcrossSplitAndReorder() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        var request = creationRequest()
        request.screenFrameRate = 2
        request.moments = [6, 0.1, 1, 1.004, 3, 4, 5, 8, 11, -1, .nan]
        let original = try store.completeRecording(id: store.beginRecording().id, request: request)
        var project = try store.load(id: original.id)
        XCTAssertEqual(project.schemaVersion, 4)
        let source = try XCTUnwrap(project.mediaSources?.first)
        XCTAssertEqual(source.sources.screen.moments, [0.1, 1, 3, 4, 5, 6, 8, 9.5])
        XCTAssertEqual(source.sources.screen.moments, project.sources.screen.moments)
        let lane = try XCTUnwrap(project.timeline)
        XCTAssertEqual(lane.clips[0].overlays?.annotations, [])
        var split = try XCTUnwrap(StudioTimelineEditing.splitClip(id: lane.clips[0].id, at: 5, in: lane))
        split.clips[0].edits.cuts = [StudioTimeRange(start: 3, end: 4)]
        split.clips[1].edits.trimEnd = 8
        split.clips[1].edits.speed = [StudioSpeedRange(start: 5, end: 7, rate: 2)]
        split.clips.reverse()
        project.timeline = split
        try store.save(project)
        let reopened = try store.load(id: original.id)
        let map = try XCTUnwrap(StudioTimelineMap(project: reopened))
        let marks = map.moments(in: try XCTUnwrap(reopened.mediaSources))
        XCTAssertEqual(marks.map(\.sourceTime), [5, 6, 1, 4])
        XCTAssertEqual(marks.map(\.projectTime), [0, 0.5, 2.75, 4.75])
        XCTAssertEqual(marks.first?.clipID, split.clips[0].id)
        XCTAssertEqual(source.sources.screen.moments, reopened.mediaSources?.first?.sources.screen.moments)
    }

    func testClearedMarksStaySavedWhenTheProjectIsReopenedAndComeBackWithUndo() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        var request = creationRequest()
        request.moments = [1, 3]
        let created = try store.completeRecording(id: store.beginRecording().id, request: request)
        let saved = try store.load(id: created.id)
        XCTAssertEqual(saved.mediaSources?.first?.sources.screen.moments, [1, 3])
        var editor = StudioEditorModel(project: saved)
        XCTAssertEqual(editor.markCount, 2)

        XCTAssertEqual(editor.clearMarks(), 2)
        _ = try store.saveEdits(editor.editableState, id: saved.id, expected: StudioEditableState(project: saved))
        let cleared = try store.load(id: saved.id)
        XCTAssertNil(cleared.sources.screen.moments)
        XCTAssertNil(cleared.mediaSources?.first?.sources.screen.moments)
        let map = try XCTUnwrap(StudioTimelineMap(project: cleared))
        XCTAssertEqual(map.moments(in: cleared.mediaSources ?? []), [])
        XCTAssertEqual(StudioEditorModel(project: cleared).markCount, 0)

        editor.undo()
        _ = try store.saveEdits(editor.editableState, id: saved.id, expected: StudioEditableState(project: cleared))
        let restored = try store.load(id: saved.id)
        XCTAssertEqual(restored.sources.screen.moments, [1, 3])
        XCTAssertEqual(restored.mediaSources?.first?.sources.screen.moments, [1, 3])
    }

    func testTheVolumeOfTheWholeSoundIsReadAndWritten() throws {
        let decoder = StudioJSON.makeDecoder()
        let encoder = StudioJSON.makeEncoder()

        // Missing or null is as recorded.
        XCTAssertEqual(try decoder.decode(StudioAudio.self, from: Data(#"{"muted": true}"#.utf8)).volume, 1)
        XCTAssertEqual(try decoder.decode(StudioAudio.self, from: Data(#"{"volume": null}"#.utf8)).volume, 1)

        // It is a property of its own, not one of the unknown ones that are carried along.
        let read = try decoder.decode(StudioAudio.self, from: Data(#"{"volume": 0.4, "future": 3}"#.utf8))
        XCTAssertEqual(read.volume, 0.4)
        XCTAssertNil(read.extra["volume"])
        XCTAssertNotNil(read.extra["future"])

        // Written once, with the value it has, and what was unknown still beside it.
        var changed = read
        changed.volume = 0.25
        let written = try XCTUnwrap(JSONSerialization.jsonObject(with: encoder.encode(changed)) as? [String: Any])
        XCTAssertEqual((written["volume"] as? NSNumber)?.doubleValue, 0.25)
        XCTAssertEqual((written["future"] as? NSNumber)?.intValue, 3)
        XCTAssertEqual(try decoder.decode(StudioAudio.self, from: encoder.encode(changed)), changed)
    }

    func testANewProjectHasASceneForEachCornerTheCameraWasMovedTo() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        var request = creationRequest(camera: StudioCameraCreationInfo(width: 640, height: 480, duration: 10, startOffset: 0.25))
        request.bubbleAnchor = .topRight
        request.cameraCorners = [
            StudioCameraCornerEvent(t: 0, corner: .topRight),
            StudioCameraCornerEvent(t: 3, corner: .bottomLeft),
            StudioCameraCornerEvent(t: 7.5, corner: .topLeft),
        ]

        let project = try store.completeRecording(id: store.beginRecording().id, request: request)
        XCTAssertEqual(project.scenes.map(\.start), [0, 3, 7.5])
        XCTAssertEqual(project.scenes.map(\.bubble.anchor), [.topRight, .bottomLeft, .topLeft])
        XCTAssertEqual(project.scenes.map(\.layout), [.bubble, .bubble, .bubble])
        XCTAssertEqual(project.scenes.map(\.transition.kind), [.cut, .morph, .morph])
        XCTAssertEqual(project.edits.trimStart, 0.25)
        XCTAssertEqual(try store.load(id: project.id).scenes, project.scenes)

        // The recording's length is what decides which changes come too late.
        var shorter = request
        shorter.screenDuration = 7.6
        XCTAssertEqual(try store.completeRecording(id: store.beginRecording().id, request: shorter).scenes.map(\.start), [0, 3])

        // Layouts chosen while recording become scenes as well.
        var withLayouts = request
        withLayouts.layoutMarkers = [StudioLayoutMarker(t: 5, layout: .camera)]
        let laidOut = try store.completeRecording(id: store.beginRecording().id, request: withLayouts)
        XCTAssertEqual(laidOut.scenes.map(\.start), [0, 3, 5])
        XCTAssertEqual(laidOut.scenes[2].layout, .camera)
        XCTAssertEqual(laidOut.scenes[2].bubble.anchor, .topLeft)
    }

    func testANewProjectWithoutACameraHasItsOneScreenSceneWhateverWasChanged() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        var request = creationRequest(camera: nil)
        request.cameraCorners = [StudioCameraCornerEvent(t: 0, corner: .topRight), StudioCameraCornerEvent(t: 4, corner: .topLeft)]
        request.layoutMarkers = [StudioLayoutMarker(t: 6, layout: .camera)]

        let project = try store.completeRecording(id: store.beginRecording().id, request: request)
        XCTAssertEqual(project.scenes.map(\.start), [0])
        XCTAssertEqual(project.scenes[0].layout, .screen)

        // A request that says nothing about corners gives the one scene, as before.
        let plain = try store.completeRecording(id: store.beginRecording().id, request: creationRequest())
        XCTAssertEqual(plain.scenes.map(\.start), [0])
        XCTAssertEqual(plain.scenes[0].bubble.anchor, .topLeft)
        XCTAssertEqual(plain.scenes[0].layout, .bubble)
    }

    func testNullRequiredPropertiesAreInvalid() {
        XCTAssertThrowsError(try decodeProject("""
        {
          "schemaVersion": 1,
          "id": "\(validID)",
          "sources": {
            "screen": {
              "width": null,
              "height": 50,
              "duration": 9
            }
          }
        }
        """))

        XCTAssertThrowsError(try decodeProject("""
        {
          "schemaVersion": 1,
          "id": "\(validID)",
          "sources": {
            "screen": {
              "width": 100,
              "height": 50,
              "duration": 9
            },
            "camera": {
              "width": null,
              "height": 50,
              "duration": 9
            }
          }
        }
        """))
    }

    func testDisplayAudioRowsIgnoreRoundingButKeepSampleOverlap() {
        let first = StudioAudioClip(id: "a", sourceId: "voice", projectStart: 13.583333333333334, sourceEnd: 3.75)
        var second = StudioAudioClip(id: "b", sourceId: "voice", projectStart: 17.333333333333332, sourceEnd: 2.2083333333333335)

        XCTAssertEqual(StudioTimelineSound.rows([first, second], forDisplay: true), [[first, second]])
        XCTAssertEqual(StudioTimelineSound.rows([first, second]), [[first], [second]])

        second.projectStart = first.projectEnd
        XCTAssertEqual(StudioTimelineSound.rows([first, second], forDisplay: true), [[first, second]])

        second.projectStart -= 1.0 / 48_000
        XCTAssertEqual(StudioTimelineSound.rows([first, second], forDisplay: true), [[first], [second]])
    }

    func testNarrationStaysInProjectTimeAndSilencesFollowTheOriginalClip() throws {
        let file = StudioPlanFixtures.repositoryRoot.appendingPathComponent("shared/studio/fixtures/timeline/narration.json")
        let json = try String(contentsOf: file, encoding: .utf8)
        var project = try decodeProject(json)
        let timeline = try XCTUnwrap(project.timeline)
        XCTAssertEqual(try StudioTimelineMap(project: project)?.duration, 4)
        let ranges = StudioTimelineSound.audible(2, 4, silences: try XCTUnwrap(timeline.clips.first?.audio?.silences))
        XCTAssertEqual(ranges, [StudioTimeRange(start: 2, end: 2.25), StudioTimeRange(start: 3.75, end: 4)])
        XCTAssertEqual(StudioTimelineSound.rows(timeline.audioClips).count, 2)
        project.timeline = try XCTUnwrap(StudioTimelineEditing.splitClip(id: "a", at: 3, in: timeline))
        let edited = try StudioTimelineSound.edit(project, clipID: "first", muted: true)
        let encoded = try StudioJSON.makeEncoder().encode(edited)
        let read = try XCTUnwrap(StudioJSON.makeDecoder().decode(StudioProject.self, from: encoded).timeline)
        XCTAssertEqual(read.clips[1].audio?.silences.count, 2)
        XCTAssertTrue(read.audioClips[0].muted)
        XCTAssertEqual(read.audioClips[0].projectEnd, 4.5)
        XCTAssertEqual(read.audioClips[1].volume, 1)
        XCTAssertEqual(read.audioClips[0].extra["futureClip"], .bool(true))
        let planned = try StudioPlanEditing.createPlan(edited)
        let segment = try XCTUnwrap(planned.plan?.segments.first?.id)
        let skipped = try StudioPlanEditing.setSegmentInclusion(planned, segmentID: segment, inclusion: .skip)
        XCTAssertTrue(skipped.isPlanOnly)
        let reopened = try StudioJSON.makeDecoder().decode(StudioProject.self, from: StudioJSON.makeEncoder().encode(skipped))
        let restored = try StudioPlanEditing.setSegmentInclusion(reopened, segmentID: segment, inclusion: .include)
        XCTAssertEqual(restored.timeline?.audioClips, read.audioClips)
        XCTAssertEqual(restored.timeline?.clips[0].audio?.silences, read.clips[0].audio?.silences)
        XCTAssertThrowsError(try StudioTimelineSound.edit(project, clipID: "a", remove: true))
        XCTAssertThrowsError(try StudioTimelineSound.edit(project, clipID: "first", sourceEnd: 6))
        XCTAssertThrowsError(try decodeProject(json.replacingOccurrences(of: "narration-test.wav", with: "../outside.wav")))
        XCTAssertThrowsError(try decodeProject(json.replacingOccurrences(of: "\"schemaVersion\": 3", with: "\"schemaVersion\": 2")))
    }

    func testNativeV4WithoutATrackIsNotAnEmptyReviewedTrack() throws {
        let file = StudioPlanFixtures.url("../timeline/native-recording-v4.json")
        let json = try String(contentsOf: file, encoding: .utf8)
        for input in [json, json.replacingOccurrences(of: #""clips":"#, with: #""finishedCaptions": null, "clips":"#)] {
            let saved = try StudioPlanFixtures.write(decodeProject(input))
            XCTAssertFalse(saved.contains(#""finishedCaptions""#))
            let reopened = try decodeProject(saved)
            XCTAssertEqual(reopened.schemaVersion, 4)
            XCTAssertNil(reopened.timeline?.finishedCaptions)
            XCTAssertFalse(StudioFinishedCaptionTrack.isStale(reopened))
            XCTAssertEqual(reopened.timeline?.extra["futureLane"], .string("retained"))
            XCTAssertEqual(try StudioTimelineMap(project: reopened)?.duration, 0.875)
        }

        var project = try decodeProject(json)
        let mix = try StudioFinishedCaptionTrack.fingerprint(project)
        project.timeline?.finishedCaptions = StudioFinishedCaptions(active: true, reviewedMix: mix)
        let reviewed = try decodeProject(StudioPlanFixtures.write(project))
        XCTAssertEqual(reviewed.timeline?.finishedCaptions?.active, true)
        XCTAssertEqual(reviewed.timeline?.finishedCaptions?.cues, [])
        XCTAssertThrowsError(try decodeProject(json.replacingOccurrences(of: #""clips":"#, with: #""finishedCaptions": {}, "clips":"#)))
        XCTAssertThrowsError(try decodeProject(json.replacingOccurrences(of: #""mediaSources""#, with: #""other""#)))
        XCTAssertThrowsError(try decodeProject(#"{"schemaVersion":4,"id":"plan","plan":{}}"#))
        project.timeline = nil
        XCTAssertThrowsError(try StudioPlanFixtures.write(project))
    }

    func testSingleRecordingProjectsTheNativeClipButNotTimelineOnlyEdits() throws {
        var project = try StudioPlanFixtures.project("../timeline/native-recording-v4.json")
        project.timeline?.clips[0].audio = StudioAudio(volume: 0.25)
        let local = try XCTUnwrap(StudioTimelineEditing.singleRecording(from: project))
        XCTAssertEqual(local.schemaVersion, 1)
        XCTAssertNil(local.timeline)
        XCTAssertNil(local.mediaSources)
        XCTAssertEqual(local.audio.volume, 0.25)
        XCTAssertEqual(local.edits.trimStart, 0.125)
        XCTAssertNil(local.edits.trimEnd)
        XCTAssertEqual(StudioTimelineEditing.singleRecording(from: local), local)

        func reject(_ change: (inout StudioProject) -> Void, line: UInt = #line) {
            var changed = project
            change(&changed)
            XCTAssertNil(StudioTimelineEditing.singleRecording(from: changed), line: line)
        }
        let mix = try StudioFinishedCaptionTrack.fingerprint(project)
        let voice = StudioAudioSource(id: "voice", file: "narration-voice.wav", duration: 1)
        var another = try XCTUnwrap(project.timeline?.clips.first)
        another.id = "another"
        reject { $0.timeline?.finishedCaptions = StudioFinishedCaptions(reviewedMix: mix) }
        reject { $0.timeline?.audioSources = [voice] }
        reject {
            $0.timeline?.audioSources = [voice]
            $0.timeline?.audioClips = [StudioAudioClip(id: "line", sourceId: voice.id, sourceEnd: 1)]
        }
        reject { $0.timeline?.clips[0].audio?.silences = [StudioTimeRange(start: 0.2, end: 0.3)] }
        reject { $0.timeline?.clips[0].sourceStart = 0.1 }
        reject { $0.timeline?.clips[0].sourceEnd = 0.9 }
        reject { $0.timeline?.clips.append(another) }
        reject { $0.plan = StudioPlan() }
        reject { $0.schemaVersion = 2 }
        reject { $0.schemaVersion = 3 }
        reject { $0.mediaSources?[0].kind = .flatVideo }
    }

    func testPortableFinishedCaptionsUseOneClockForDrawingAndSubtitles() throws {
        let source = try StudioPlanFixtures.project("../timeline/finished-captions.json")
        let project = try StudioPlanFixtures.read(StudioPlanFixtures.write(source))
        let track = try XCTUnwrap(project.timeline?.finishedCaptions)
        XCTAssertEqual(try StudioFinishedCaptionTrack.fingerprint(project), track.reviewedMix)
        XCTAssertEqual(track.extra["futureTrack"], .string("retained"))
        XCTAssertEqual(track.overlay.extra["futureStyle"], .bool(true))
        XCTAssertEqual(track.cues[0].words[1].extra["futureWord"], .bool(true))
        let resolved = StudioCaptionResolver.resolve(project: project)
        XCTAssertEqual(resolved, [
            StudioResolvedCaption(start: 1.25, end: 1.9, text: "Click Save"),
            StudioResolvedCaption(start: 2.4, end: 3.25, text: "Next"),
            StudioResolvedCaption(start: 3.5, end: 4, text: "Done")
        ])
        let drawn = try XCTUnwrap(StudioRenderState(project: project).finishedCaptions)
        XCTAssertEqual(drawn.cues, resolved)
        XCTAssertNil(StudioCaptionResolver.index(in: drawn.cues, at: 2))
        XCTAssertEqual(StudioCaptionResolver.index(in: drawn.cues, at: 2.5), 1)
        XCTAssertEqual(StudioCaptionResolver.index(in: drawn.cues, at: 3), 1)
        XCTAssertEqual(StudioCaptionResolver.index(in: drawn.cues, at: 3.75), 2)
        for file in [StudioCaptionFiles.writeSRT(resolved), StudioCaptionFiles.writeVTT(resolved)] {
            XCTAssertFalse(file.contains("Delete"))
            XCTAssertEqual(StudioCaptionFiles.read(file).cues.map {
                StudioResolvedCaption(start: $0.start, end: $0.end, text: $0.text)
            }, resolved)
        }
        var model = StudioEditorModel(project: project)
        model.setCaptionsDrawn(false)
        XCTAssertEqual(StudioRenderState(project: model.manifest).finishedCaptions?.cues, [])
        XCTAssertEqual(StudioCaptionResolver.resolve(project: model.manifest), resolved)
        model.setFinishedCaptionsActive(false)
        XCTAssertEqual(model.editingCaptions.cues.first?.text, "Click Delete")
        XCTAssertEqual(model.editingCaptions.cues.first?.words.count, 2)
        XCTAssertEqual(model.editingCaptionOverlay.position, .top)
        XCTAssertTrue(model.setCaptionText(at: 0, to: "Click Cancel"))
        XCTAssertEqual(model.manifest.captions.cues.first?.text, "Click Delete")
        XCTAssertEqual(model.project.captions.cues.first?.text, "Click Cancel")
        model.setFinishedCaptionsActive(true)
        XCTAssertEqual(model.editingCaptions.cues.first?.text, "Click Save")
        XCTAssertEqual(model.manifest.timeline?.clips[1].captions?.cues.first?.text, "Previous take")
    }

    func testFinishedCaptionsPreservePreciseSoundAndBlockStaleTextUntilReview() throws {
        var project = try StudioPlanFixtures.project("../timeline/finished-captions.json")
        project.id = "different"
        project.mediaSources?[0].sources.screen.file = "copy.mp4"
        project = try StudioTimelineSound.edit(project, clipID: "a", silences: [StudioTimeRange(start: 2.25, end: 3.75)])
        project = try StudioTimelineSound.edit(project, clipID: "first", sourceEnd: 3.75)
        XCTAssertFalse(StudioFinishedCaptionTrack.isStale(project))
        let changed = try StudioTimelineSound.edit(project, clipID: "a", silences: [StudioTimeRange(start: 2.2501, end: 3.75)])
        XCTAssertEqual(changed.schemaVersion, 4)
        XCTAssertTrue(StudioFinishedCaptionTrack.isStale(try StudioPlanFixtures.read(StudioPlanFixtures.write(changed))))
        let added = try StudioTimelineSound.add(project, source: StudioAudioSource(id: "more", file: "narration-more.wav", duration: 1),
                                               name: "More", start: 2)
        XCTAssertEqual(added.schemaVersion, 4)
        XCTAssertTrue(StudioFinishedCaptionTrack.isStale(added))
        var model = StudioEditorModel(project: project)
        model.setVolume(0.9)
        XCTAssertTrue(model.finishedCaptionsStale)
        XCTAssertTrue(StudioFinishedCaptionTrack.wouldDrawStale(model.manifest))
        XCTAssertTrue(StudioCaptionResolver.resolve(project: model.manifest).isEmpty)
        let omitted = StudioFinishedCaptionTrack.omittingForMovie(model.manifest)
        XCTAssertTrue(StudioFinishedCaptionTrack.isStale(omitted))
        XCTAssertFalse(StudioFinishedCaptionTrack.wouldDrawStale(omitted))
        XCTAssertEqual(StudioRenderState(project: omitted).finishedCaptions?.cues, [])
        XCTAssertTrue(model.editingCaptionOverlay.enabled)
        model.undo()
        XCTAssertFalse(model.finishedCaptionsStale)
        model.redo()
        XCTAssertTrue(model.finishedCaptionsStale)
        XCTAssertTrue(model.setCaptionText(at: 0, to: "My correction"))
        XCTAssertTrue(model.finishedCaptionsStale)
        model.markFinishedCaptionsReviewed()
        XCTAssertEqual(StudioCaptionResolver.resolve(project: model.manifest).first?.text, "My correction")
        model.undo()
        XCTAssertTrue(model.finishedCaptionsStale)
    }

    func testVoiceCleanupRoundTripsAndOnlyActiveEffectsChangeTheReviewedMix() throws {
        let project = try StudioPlanFixtures.read(StudioPlanFixtures.write(try StudioPlanFixtures.project("../timeline/voice-cleanup.json")))
        let first = try XCTUnwrap(project.timeline?.clips[0].audio?.cleanup)
        XCTAssertEqual(first.microphone?.noiseStrength, 0.75)
        XCTAssertEqual(first.microphone?.extra["futureEffect"], .number(1))
        XCTAssertEqual(project.timeline?.clips[1].audio?.cleanup?.microphone?.noiseStrength, StudioVoiceCleanup.defaultStrength)
        XCTAssertEqual(project.timeline?.audioClips[0].cleanup?.levelStrength, 1)
        XCTAssertNil(project.audio.cleanup)
        XCTAssertFalse(try StudioPlanFixtures.write(StudioPlanFixtures.project("../timeline/narration.json")).contains("cleanup"))
        let mix = try StudioFinishedCaptionTrack.fingerprint(project)
        XCTAssertEqual(mix, project.timeline?.finishedCaptions?.reviewedMix)

        // Off, or on but muted, hashes as if cleanup were absent: older vectors keep their value.
        var absent = project
        for index in 0..<2 { absent.timeline?.clips[index].audio?.cleanup = nil }
        for index in 0..<2 { absent.timeline?.audioClips[index].cleanup = nil }
        var off = project
        off.timeline?.clips[0].audio?.cleanup?.microphone?.reduceNoise = false
        off.timeline?.clips[1].audio?.cleanup?.microphone?.levelVoice = false
        off.timeline?.audioClips[0].cleanup = StudioVoiceCleanup(noiseStrength: 0.1, levelStrength: 0.9)
        XCTAssertEqual(try StudioFinishedCaptionTrack.fingerprint(off), try StudioFinishedCaptionTrack.fingerprint(absent))
        XCTAssertNotEqual(mix, try StudioFinishedCaptionTrack.fingerprint(absent))

        // The strength of an effect that is off, and system cleanup without a system track, do not count.
        var unheard = project
        unheard.timeline?.clips[0].audio?.cleanup?.microphone?.levelStrength = 0.9
        unheard.timeline?.clips[0].audio?.cleanup?.system = StudioVoiceCleanup(reduceNoise: true)
        XCTAssertEqual(try StudioFinishedCaptionTrack.fingerprint(unheard), mix)
        var stronger = project
        stronger.timeline?.clips[0].audio?.cleanup?.microphone?.noiseStrength = 0.8
        XCTAssertNotEqual(try StudioFinishedCaptionTrack.fingerprint(stronger), mix)

        let file = StudioPlanFixtures.url("../timeline/voice-cleanup.json")
        let json = try String(contentsOf: file, encoding: .utf8)
        XCTAssertThrowsError(try decodeProject(json.replacingOccurrences(of: #""noiseStrength": 0.75"#, with: #""noiseStrength": 1.5"#)))
        XCTAssertThrowsError(try StudioTimelineSound.edit(project, clipID: "first", systemCleanup: StudioVoiceCleanup(reduceNoise: true)))
        XCTAssertThrowsError(try StudioTimelineSound.edit(project, clipID: "a", voiceCleanup: StudioVoiceCleanup(levelStrength: -1)))
        let narrated = try StudioTimelineSound.edit(project, clipID: "first", voiceCleanup: StudioVoiceCleanup())
        XCTAssertEqual(narrated.timeline?.audioClips[0].cleanup, StudioVoiceCleanup())
        let system = try StudioTimelineSound.edit(project, clipID: "a", systemCleanup: StudioVoiceCleanup(levelVoice: true))
        XCTAssertEqual(system.timeline?.clips[0].audio?.cleanup?.microphone, first.microphone)
        XCTAssertEqual(system.timeline?.clips[0].audio?.cleanup?.system?.levelVoice, true)
    }

    func testVoiceCleanupIsOneUndoStepThatFinishedCaptionsReviewFollows() throws {
        var project = try StudioPlanFixtures.project("../timeline/finished-captions.json")
        project.mediaSources?[0].sources.screen.audioTracks = ["system", "microphone"]
        let reviewed = try StudioFinishedCaptionTrack.fingerprint(project)
        project.timeline?.finishedCaptions?.reviewedMix = reviewed
        var model = StudioEditorModel(project: project)
        XCTAssertEqual(model.voiceCleanupTargets, [.microphone, .system])
        XCTAssertFalse(model.finishedCaptionsStale)
        model.setVoiceCleanup(.microphone) { $0.reduceNoise = true }
        XCTAssertTrue(model.finishedCaptionsStale)
        XCTAssertNil(model.manifest.timeline?.clips[0].audio?.cleanup?.system, "The computer's sound stays as recorded.")

        // A strength drag is one step, and the review follows on release, not during it.
        model.beginEditingGroup()
        for value in [0.6, 0.7, 0.8] { model.setVoiceCleanup(.microphone) { $0.noiseStrength = value } }
        model.commitEditingGroup()
        XCTAssertEqual(model.voiceCleanup(.microphone).noiseStrength, 0.8)
        model.undo()
        XCTAssertEqual(model.voiceCleanup(.microphone).noiseStrength, StudioVoiceCleanup.defaultStrength)
        XCTAssertTrue(model.voiceCleanup(.microphone).reduceNoise)

        // Turning it back off returns to the reviewed mix without a review.
        model.setVoiceCleanup(.microphone) { $0.reduceNoise = false }
        XCTAssertFalse(model.finishedCaptionsStale)
        model.undo()
        XCTAssertTrue(model.finishedCaptionsStale)
        model.undo()
        XCTAssertFalse(model.finishedCaptionsStale)
        XCTAssertNil(model.manifest.timeline?.clips[0].audio?.cleanup)

        var single = project
        single.mediaSources?[0].sources.screen.audioTracks = nil
        XCTAssertEqual(StudioEditorModel(project: single).voiceCleanupTargets, [.system])
        single.mediaSources?[0].sources.screen.audioTracks = []
        XCTAssertEqual(StudioEditorModel(project: single).voiceCleanupTargets, [])
    }

    func testNarrationCleanupSamplesUpdateOneClipAndCommitOneUndoStep() throws {
        let project = try StudioPlanFixtures.project("../timeline/voice-cleanup.json")
        let clips = try XCTUnwrap(project.timeline?.audioClips)
        let id = try XCTUnwrap(clips.first?.id)
        var model = StudioEditorModel(project: project)
        XCTAssertFalse(try model.applyNarrationCleanupSample(id, noise: nil, level: 0.7))
        model.beginEditingGroup()
        for strength in [0.6, 0.7, 0.8] {
            XCTAssertTrue(try model.applyNarrationCleanupSample(id, noise: nil, level: strength))
            XCTAssertEqual(model.manifest.timeline?.audioClips.first?.cleanup?.levelStrength, strength)
            XCTAssertFalse(model.canUndo)
            XCTAssertFalse(model.finishedCaptionsStale)
        }
        XCTAssertThrowsError(try model.applyNarrationCleanupSample(id, noise: nil, level: 1.5))
        XCTAssertEqual(model.manifest.timeline?.audioClips.first?.cleanup?.levelStrength, 0.8)
        XCTAssertEqual(model.manifest.timeline?.audioClips.dropFirst().first, clips.dropFirst().first)
        try StudioTimelineSound.validate(model.manifest)
        model.commitEditingGroup()
        XCTAssertTrue(model.finishedCaptionsStale)
        model.undo()
        XCTAssertEqual(model.manifest.timeline?.audioClips, clips)
        XCTAssertFalse(model.canUndo)
        XCTAssertFalse(model.finishedCaptionsStale)
    }

    @MainActor
    func testMusicGainDragPublishesOnlyChangedSamplesAndDefersCaptionReviewUntilCommit() throws {
        var project = try StudioPlanFixtures.project("../timeline/finished-captions.json")
        project.timeline?.audioClips[0].music = StudioMusicSettings(fadeIn: 0.5)
        let reviewed = try StudioFinishedCaptionTrack.fingerprint(project)
        project.timeline?.finishedCaptions?.reviewedMix = reviewed
        let clips = try XCTUnwrap(project.timeline?.audioClips)
        let song = clips[0]
        var editor = StudioEditorModel(project: project)
        XCTAssertFalse(editor.finishedCaptionsStale)
        editor.beginEditingGroup()
        let state = StudioEditorState(model: editor)
        var notifications = 0
        let subscription = state.objectWillChange.sink { notifications += 1 }
        defer { subscription.cancel() }

        XCTAssertTrue(try state.applyAudioClipGainSample(song.id, volume: 0.7))
        XCTAssertTrue(try state.applyAudioClipGainSample(song.id, volume: 0.8))
        XCTAssertFalse(try state.applyAudioClipGainSample(song.id, volume: 0.8))
        XCTAssertThrowsError(try state.applyAudioClipGainSample(song.id, volume: .nan))
        XCTAssertEqual(notifications, 2)
        editor = try XCTUnwrap(state.model)
        var updated = song
        updated.volume = 0.8
        XCTAssertEqual(editor.manifest.timeline?.audioClips, [updated, clips[1]])
        XCTAssertFalse(editor.canUndo)
        XCTAssertFalse(editor.finishedCaptionsStale)
        editor.commitEditingGroup()
        XCTAssertTrue(editor.finishedCaptionsStale)
        editor.undo()
        XCTAssertEqual(editor.manifest.timeline?.audioClips, clips)
        XCTAssertFalse(editor.canUndo)
        XCTAssertFalse(editor.finishedCaptionsStale)
    }

    func testMusicRoundTripsFadesWithinItsClipAndHashesLikeWindows() throws {
        let project = try StudioPlanFixtures.project("../timeline/music.json")
        let clips = try XCTUnwrap(project.timeline?.audioClips)
        XCTAssertNil(clips[0].music)
        XCTAssertEqual(clips[1].music?.fadeIn, 0.5)
        XCTAssertEqual(clips[1].music?.extra["futureMusic"], .string("kept"))
        let json = try StudioPlanFixtures.write(project)
        XCTAssertEqual(try StudioPlanFixtures.read(json).timeline?.audioClips, clips)
        XCTAssertEqual(try StudioPlanFixtures.write(StudioPlanFixtures.project("../timeline/narration.json")).contains("\"music\""), false)

        // The same value Windows pins in StudioMusicTests: both apps hash the mix alike (section 19.1).
        let mix = try StudioFinishedCaptionTrack.fingerprint(project)
        XCTAssertEqual(mix, "mix1:8beee932ff3285f9bfa287c9f7c92ca59f2a1f001ff6fa1b6faa7abce942d569")
        func withMusic(_ change: (inout StudioAudioClip) -> Void) -> StudioProject {
            var copy = project
            for index in clips.indices where clips[index].isMusic { change(&copy.timeline!.audioClips[index]) }
            return copy
        }
        let unfaded = withMusic { $0.music = StudioMusicSettings() }
        XCTAssertNotEqual(try StudioFinishedCaptionTrack.fingerprint(unfaded), mix)
        XCTAssertEqual(try StudioFinishedCaptionTrack.fingerprint(unfaded), try StudioFinishedCaptionTrack.fingerprint(withMusic { $0.music = nil }))
        XCTAssertNotEqual(try StudioFinishedCaptionTrack.fingerprint(StudioTimelineSound.editMusic(project, clipID: "song-1", fadeOut: 0.5)), mix)

        // Fades end where the clip or the video does, and shrink in proportion when they would overlap.
        let duration = try XCTUnwrap(try StudioTimelineMap(project: project)).duration
        XCTAssertEqual(StudioTimelineSound.musicGain(clips[1], at: 0.25, videoDuration: duration), 0.5, accuracy: 1e-9)
        XCTAssertEqual(StudioTimelineSound.musicGain(clips[1], at: 1.875, videoDuration: duration), 0.5, accuracy: 1e-9)
        let theme = StudioTimelineSound.musicFades(clips[2], videoDuration: duration)
        XCTAssertEqual(theme.fadeIn, (duration - 2) / 4, accuracy: 1e-9)
        XCTAssertEqual(theme.fadeOut, (duration - 2) * 3 / 4, accuracy: 1e-9)

        // New music follows the music that ends last, then the playhead, then the start.
        var first = project
        first.timeline?.audioClips.removeLast()
        XCTAssertEqual(StudioTimelineSound.nextMusicStart(first, playhead: 0.25), 2)
        XCTAssertEqual(StudioTimelineSound.nextMusicStart(project, playhead: 1.5), 1.5)
        XCTAssertEqual(StudioTimelineSound.nextMusicStart(project, playhead: duration), 0)

        let source = StudioAudioSource(id: "song-c", file: "narration-song-c.wav", duration: 3)
        let added = try StudioTimelineSound.addMusic(project, source: source, name: "Next", start: 1)
        XCTAssertEqual(added.timeline?.audioClips.last?.volume, StudioTimelineSound.musicVolume)
        XCTAssertEqual(added.timeline?.audioClips.last?.music, StudioMusicSettings())
        let replaced = try XCTUnwrap(try StudioTimelineSound.replaceMusic(project, clipID: "song-1", source: source, name: "New").timeline)
        XCTAssertEqual(replaced.audioClips[1].projectStart, 0)
        XCTAssertEqual(replaced.audioClips[1].sourceEnd, 3)
        XCTAssertEqual(replaced.audioClips[1].music, clips[1].music)
        XCTAssertTrue(replaced.audioSources.contains { $0.id == "song-a" })
        XCTAssertThrowsError(try StudioTimelineSound.replaceMusic(project, clipID: "first", source: source, name: "New"))
        XCTAssertThrowsError(try StudioTimelineSound.editMusic(project, clipID: "song-1", fadeIn: -1))
    }

    func testOnlyApplyingUpgradesAndReplacingCorrectedTextIsOneUndoStep() throws {
        let project = try StudioPlanFixtures.project("../timeline/narration.json")
        let mix = try StudioFinishedCaptionTrack.fingerprint(project)
        XCTAssertEqual(mix, "mix1:45c64658fff3417e9997152f42efa59ea923e52aa3fbec9e8fa8cc259d659dfd")
        let cues = StudioCaptionFiles.read("WEBVTT\n\n00:03.500 --> 00:04.000\nDone\n").cues
        XCTAssertEqual(try StudioPlanFixtures.read(StudioPlanFixtures.write(project)).schemaVersion, 3)
        let changed = try StudioTimelineSound.edit(project, clipID: "first", muted: true)
        XCTAssertThrowsError(try StudioFinishedCaptionTrack.applying(to: changed, language: nil, cues: cues, reviewedMix: mix))
        XCTAssertThrowsError(try StudioFinishedCaptionTrack.applying(to: project, language: nil, cues: [], reviewedMix: mix))
        var model = StudioEditorModel(project: project)
        let applied = try StudioFinishedCaptionTrack.applying(to: project, language: nil, cues: cues, reviewedMix: mix)
        model.applyManifestEdit(StudioEditableState(project: applied))
        XCTAssertTrue(model.usesFinishedCaptions)
        XCTAssertFalse(model.editingCaptionOverlay.enabled)
        XCTAssertEqual(model.manifest.schemaVersion, 4)
        model.undo()
        XCTAssertEqual(model.manifest.schemaVersion, 3)
        XCTAssertNil(model.manifest.timeline?.finishedCaptions)
        model.redo()
        model.setCaptionsDrawn(true)
        model.setCaptionSize(.large)
        XCTAssertTrue(model.setCaptionText(at: 0, to: "Corrected"))
        let replaced = try StudioFinishedCaptionTrack.applying(to: model.manifest, language: "en", cues: cues, reviewedMix: mix)
        model.applyManifestEdit(StudioEditableState(project: replaced))
        XCTAssertEqual(StudioCaptionResolver.resolve(project: model.manifest).first?.text, "Done")
        XCTAssertTrue(model.editingCaptionOverlay.enabled)
        XCTAssertEqual(model.editingCaptionOverlay.size, .large)
        model.undo()
        XCTAssertEqual(StudioCaptionResolver.resolve(project: model.manifest).first?.text, "Corrected")
    }

    func testOnlyAnActiveRetakeChangesTheMixNotItsChapterTitle() throws {
        var project = try StudioPlanFixtures.project("planned-with-stash.json")
        project.timeline?.clips[0].sourceEnd = 4
        let mix = try StudioFinishedCaptionTrack.fingerprint(project)
        project = try StudioFinishedCaptionTrack.applying(to: project, language: nil,
            cues: [StudioCaptionCue(start: 0, end: 1, text: "Intro")], reviewedMix: mix)
        project.plan?.segments[0].title = "New chapter"
        project.plan?.segments[0].notes = "For me"
        let renamed = try StudioPlanFixtures.read(StudioPlanFixtures.write(project))
        XCTAssertFalse(StudioFinishedCaptionTrack.isStale(renamed))
        XCTAssertEqual(renamed.plan?.segments[0].takes[0].clips?.first?.edits.trimStart, 0.5)
        let next = try StudioPlanEditing.selectTake(renamed, segmentID: "intro", takeID: "take-intro-1")
        XCTAssertEqual(try StudioTimelineMap(project: renamed)?.duration, try StudioTimelineMap(project: next)?.duration)
        XCTAssertTrue(StudioFinishedCaptionTrack.isStale(next))
        let restored = try StudioPlanEditing.selectTake(next, segmentID: "intro", takeID: "take-intro-2")
        XCTAssertFalse(StudioFinishedCaptionTrack.isStale(restored))
    }

    func testAmbiguousFinishedTracksAreRejected() throws {
        let file = StudioPlanFixtures.url("../timeline/finished-captions.json")
        let json = try String(contentsOf: file, encoding: .utf8)
        for (field, invalid) in [
            (#""schemaVersion": 4"#, #""schemaVersion": 3"#), (#""reviewedMix""#, #""other""#),
            (#""active": true"#, #""active": null"#), ("mix1:", "mix2:"), (#""end": 1.9"#, #""end": -1"#)
        ] {
            XCTAssertThrowsError(try decodeProject(json.replacingOccurrences(of: field, with: invalid)), field)
        }
    }

    func testRequiredPropertiesAndUnsupportedSchemaVersion() {
        XCTAssertThrowsError(try decodeProject("""
        { "schemaVersion": 1, "sources": { "screen": { "width": 1, "height": 1, "duration": 1 } } }
        """))

        XCTAssertThrowsError(try decodeProject("""
        { "schemaVersion": 5, "id": "\(validID)", "sources": { "screen": { "width": 1, "height": 1, "duration": 1 } } }
        """)) { error in
            XCTAssertEqual(error as? StudioProjectError, .unsupportedVersion(5))
        }
    }

    func testReaderRejectsInvalidDimensionsDurationsAndSourceFileNames() {
        let invalidSnippets = [
            "\"width\": 0, \"height\": 50, \"duration\": 9",
            "\"width\": 100, \"height\": 0, \"duration\": 9",
            "\"width\": 100, \"height\": 50, \"duration\": -1",
            "\"width\": 100, \"height\": 50, \"duration\": 9, \"file\": \"..\"",
            "\"width\": 100, \"height\": 50, \"duration\": 9, \"file\": \"nested/screen.mp4\"",
            "\"width\": 100, \"height\": 50, \"duration\": 9, \"file\": \"nested\\\\screen.mp4\""
        ]

        for snippet in invalidSnippets {
            XCTAssertThrowsError(try decodeProject("""
            { "schemaVersion": 1, "id": "\(validID)", "sources": { "screen": { \(snippet) } } }
            """), snippet)
        }

        XCTAssertThrowsError(try decodeProject("""
        {
          "schemaVersion": 1,
          "id": "\(validID)",
          "sources": {
            "screen": { "width": 100, "height": 50, "duration": 9 },
            "camera": { "width": 100, "height": 50, "duration": 9, "file": "../camera.mp4" }
          }
        }
        """))

        XCTAssertThrowsError(try decodeProject("""
        {
          "schemaVersion": 1,
          "id": "\(validID)",
          "sources": {
            "screen": { "width": 100, "height": 50, "duration": 9 },
            "events": "nested/events.json"
          }
        }
        """))
    }

    func testNullArrayElementsAreDropped() throws {
        let project = try decodeProject("""
        {
          "schemaVersion": 1,
          "id": "\(validID)",
          "sources": { "screen": { "width": 100, "height": 50, "duration": 9 } },
          "scenes": [ null, { "layout": "screen" } ],
          "zooms": [ null, { "start": 1, "end": 2 } ],
          "edits": {
            "cuts": [ null, { "start": 1, "end": 2 } ],
            "speed": [ null, { "start": 3, "end": 4, "rate": 2 } ]
          },
          "exports": [ null, { "path": "/tmp/out.mp4" } ]
        }
        """)

        XCTAssertEqual(project.scenes.count, 1)
        XCTAssertEqual(project.zooms.count, 1)
        XCTAssertEqual(project.edits.cuts.count, 1)
        XCTAssertEqual(project.edits.speed.count, 1)
        XCTAssertEqual(project.exports.count, 1)

        let events = try StudioJSON.makeDecoder().decode(StudioEvents.self, from: Data("""
        {
          "schemaVersion": 1,
          "clicks": [ null, { "t": 1, "x": 0.2, "y": 0.3 } ],
          "cursor": [ null, { "t": 2, "x": 0.4, "y": 0.5 } ],
          "cameraCorners": [ null, { "t": 3, "corner": "topLeft" } ],
          "markers": [ null, { "future": true } ]
        }
        """.utf8))
        XCTAssertEqual(events.clicks.count, 1)
        XCTAssertEqual(events.cursor.count, 1)
        XCTAssertEqual(events.cameraCorners.count, 1)
        XCTAssertEqual(events.markers.count, 1)
    }

    func testTimestampParsingAndWholeSecondFormatting() throws {
        let project = try decodeProject("""
        {
          "schemaVersion": 1,
          "id": "\(validID)",
          "createdAt": "2026-10-02T22:41:00.500Z",
          "modifiedAt": "2026-10-02T22:41:01Z",
          "lastOpenedAt": "2026-10-02T22:41:02Z",
          "sources": { "screen": { "width": 1, "height": 1, "duration": 1 } }
        }
        """)

        let encoded = String(data: try StudioJSON.makeEncoder().encode(project), encoding: .utf8)!
        XCTAssertTrue(encoded.contains("\"createdAt\" : \"2026-10-02T22:41:00Z\""))
        XCTAssertTrue(encoded.contains("\"modifiedAt\" : \"2026-10-02T22:41:01Z\""))
    }

    /// What no writer writes, and what section 2 of the format says this reader does with it.
    func testWhatNoWriterWritesIsReadAsTheFormatSaysThisReaderReadsIt() throws {
        let project = try decodeProject("""
        {
          "id": "\(validID)",
          "createdAt": "2026-10-02T22:41:00+02:00",
          "modifiedAt": "2026-10-02T22:41:00.500+02:00",
          "lastOpenedAt": "yesterday",
          "sources": { "screen": { "width": 1, "height": 1, "duration": 1 } },
          "exports": [ { "path": "/v.mp4", "bytes": 12.0 } ]
        }
        """)

        // A timestamp with an offset in place of Z reads as missing without fractional seconds,
        // and is read with them. Text that is no date reads as missing.
        XCTAssertEqual(project.createdAt, Date(timeIntervalSince1970: 0))
        XCTAssertEqual(project.modifiedAt.timeIntervalSince1970, 1_790_973_660.5, accuracy: 0.001)
        XCTAssertEqual(project.lastOpenedAt, Date(timeIntervalSince1970: 0))

        // A whole number written with a fraction is read as the number.
        XCTAssertEqual(project.exports.map(\.bytes), [12])

        // A number that is not whole, and a value of another type, make the project invalid.
        for bytes in ["12.5", "\"12\""] {
            XCTAssertThrowsError(try decodeProject("""
            { "id": "\(validID)", "sources": { "screen": { "width": 1, "height": 1, "duration": 1 } }, "exports": [ { "path": "/v.mp4", "bytes": \(bytes) } ] }
            """), "bytes \(bytes)")
        }

        // So does a timestamp that is not a string.
        XCTAssertThrowsError(try decodeProject("""
        { "id": "\(validID)", "lastOpenedAt": 1790973660, "sources": { "screen": { "width": 1, "height": 1, "duration": 1 } } }
        """))
    }

    func testStoreRejectsPathTraversalIDsBeforeBuildingURLs() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        let invalidID = "../\(validID)"

        XCTAssertThrowsError(try store.completeRecording(id: invalidID, request: creationRequest()))
        XCTAssertThrowsError(try store.paths(forID: invalidID))
        XCTAssertFalse(store.exists(id: invalidID))
        XCTAssertThrowsError(try store.load(id: invalidID))
        XCTAssertThrowsError(try store.save(makeProject(id: invalidID)))
        XCTAssertThrowsError(try store.paths(for: makeProject(id: invalidID)))
        XCTAssertThrowsError(try store.delete(id: invalidID))
        XCTAssertThrowsError(try store.markOpened(id: invalidID))
        XCTAssertThrowsError(try store.recordExport(id: invalidID, path: "/tmp/out.mp4"))
        XCTAssertThrowsError(try store.loadEvents(id: invalidID))
        XCTAssertThrowsError(try store.saveEvents(StudioEvents(), id: invalidID))
        XCTAssertFalse(FileManager.default.fileExists(atPath: directoryURL.deletingLastPathComponent().appendingPathComponent(validID).path))
    }

    func testBeginRecordingCompleteRecordingAndPaths() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        let started = try store.beginRecording()

        XCTAssertTrue(store.exists(id: started.id))
        XCTAssertFalse(FileManager.default.fileExists(atPath: started.projectJSONURL.path))
        XCTAssertEqual(started.screenURL.lastPathComponent, "screen.mp4")
        XCTAssertEqual(started.cameraURL?.lastPathComponent, "camera.mp4")
        XCTAssertEqual(started.eventsURL.lastPathComponent, "events.json")
        XCTAssertEqual(started.posterURL.lastPathComponent, "poster.jpg")

        let project = try store.completeRecording(id: started.id, request: creationRequest())
        XCTAssertEqual(project.id, started.id)
        let reopened = try StudioProjectStore(rootURL: directoryURL).load(id: started.id)
        XCTAssertEqual(reopened.schemaVersion, 4)
        XCTAssertNil(reopened.timeline?.finishedCaptions)
        XCTAssertEqual(reopened.mediaSources?.count, 1)
        let source = try XCTUnwrap(reopened.mediaSources?.first)
        XCTAssertEqual(source.kind, .nativeRecording)
        XCTAssertEqual(source.sources, reopened.sources)
        XCTAssertNil(source.sources.events)
        XCTAssertEqual(source.sources.camera?.startOffset, 0.25)
        XCTAssertEqual(reopened.timeline?.clips.count, 1)
        let clip = try XCTUnwrap(reopened.timeline?.clips.first)
        XCTAssertEqual(clip.sourceId, source.id)
        XCTAssertEqual(clip.sourceStart, 0)
        XCTAssertEqual(clip.sourceEnd, 10)
        XCTAssertEqual(clip.scenes?.first?.layout, .bubble)
        XCTAssertEqual(clip.edits.trimStart, 0.25)
        XCTAssertEqual(try StudioTimelineMap(project: reopened)?.duration, 9.75)
        XCTAssertEqual(clip.overlays?.branding, true)

        let normalPaths = try store.paths(for: project)
        XCTAssertEqual(normalPaths.cameraURL?.lastPathComponent, "camera.mp4")
        XCTAssertEqual(normalPaths.screenURL.lastPathComponent, "screen.mp4")

        let flatVideo = directoryURL.appendingPathComponent("external.mp4")
        XCTAssertTrue(FileManager.default.createFile(atPath: flatVideo.path, contents: Data()))
        let flat = try store.getOrCreateFlatProject(request: flatRequest(videoURL: flatVideo))
        XCTAssertEqual(flat.schemaVersion, 1)
        let flatPaths = try store.paths(for: flat)
        XCTAssertEqual(flatPaths.screenURL.path, flatVideo.standardizedFileURL.path)
        XCTAssertNil(flatPaths.cameraURL)
        XCTAssertNotNil((try store.paths(forID: flat.id)).cameraURL)
    }

    func testLateCameraDoesNotTrimAwayTheWholeRecording() throws {
        let store = StudioProjectStore(rootURL: directoryURL)
        let camera = StudioCameraCreationInfo(width: 640, height: 480, duration: 1, startOffset: 10)
        let project = try store.completeRecording(id: validID, request: creationRequest(camera: camera))
        XCTAssertEqual(try StudioTimelineMap(project: project)?.duration, 10)
    }

    func testFolderNameWinsOverProjectJSONIDAndNonIDFoldersAreIgnored() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        let hostileID = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"
        try writeProject(makeProject(id: hostileID), folderID: validID)
        try writeProject(makeProject(id: otherID), folderID: "not-a-project-id")

        let loaded = try store.load(id: validID)
        XCTAssertEqual(loaded.id, validID)
        XCTAssertEqual(try store.listSummaries().map(\.id), [validID])

        var project = loaded
        // A video that is where it was exported to. Without it the project would be the only
        // copy of the recording, and cleanup would leave it alone.
        let exportURL = directoryURL.appendingPathComponent("out.mp4")
        XCTAssertTrue(FileManager.default.createFile(atPath: exportURL.path, contents: Data([7, 8, 9])))
        project.exports = [StudioExport(path: exportURL.path)]
        project.lastOpenedAt = fixedDate.addingTimeInterval(-60 * 24 * 60 * 60)
        _ = try store.save(project)
        XCTAssertEqual(try store.cleanup(), [validID])
        XCTAssertFalse(FileManager.default.fileExists(atPath: directoryURL.appendingPathComponent(validID).path))
        XCTAssertTrue(FileManager.default.fileExists(atPath: directoryURL.appendingPathComponent("not-a-project-id").path))
    }

    func testStoreSaveListDeleteAndMarkOpenedDoesNotTouchModifiedAt() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        let paths = try store.beginRecording()
        var project = try store.completeRecording(id: paths.id, request: creationRequest())
        project.name = "Edited"
        let saved = try store.save(project)

        let openedDate = fixedDate.addingTimeInterval(60)
        let openedStore = StudioProjectStore(rootURL: directoryURL, now: { openedDate })
        let opened = try openedStore.markOpened(id: paths.id)

        XCTAssertEqual(opened.modifiedAt, saved.modifiedAt)
        XCTAssertEqual(opened.lastOpenedAt, openedDate)
        let summaries = try openedStore.listSummaries()
        XCTAssertEqual(summaries.map(\.id), [paths.id])
        XCTAssertEqual(summaries[0].name, "Edited")
        XCTAssertTrue(summaries[0].isDraft)

        try openedStore.delete(id: paths.id)
        XCTAssertTrue(try openedStore.listSummaries().isEmpty)
    }

    func testExportLinksReplaceStealUpdateRemoveAndPersistAcrossStores() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        let first = try store.completeRecording(id: validID, request: creationRequest(camera: nil))
        _ = try store.completeRecording(id: otherID, request: creationRequest(camera: nil))

        _ = try store.recordExport(id: first.id, path: "C:\\Clips\\Output.MP4")
        _ = try store.recordExport(id: first.id, path: "c:\\clips\\output.mp4")
        XCTAssertEqual(try store.load(id: first.id).exports.count, 1)
        XCTAssertEqual(try store.findProjectID(exportedPath: "C:\\CLIPS\\OUTPUT.mp4"), first.id)

        _ = try store.recordExport(id: otherID, path: "C:\\CLIPS\\OUTPUT.mp4")
        XCTAssertEqual(try store.findProjectID(exportedPath: "c:\\clips\\output.mp4"), otherID)
        XCTAssertTrue(try store.load(id: first.id).exports.isEmpty)

        XCTAssertTrue(try store.updateExportPath(from: "C:\\clips\\output.mp4", to: "D:\\Moved.mp4"))
        XCTAssertNil(try store.findProjectID(exportedPath: "C:\\Clips\\Output.mp4"))
        XCTAssertEqual(try store.findProjectID(exportedPath: "d:\\moved.mp4"), otherID)

        let secondStore = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        XCTAssertEqual(try secondStore.findProjectID(exportedPath: "D:\\MOVED.mp4"), otherID)
        XCTAssertTrue(try secondStore.removeExportPath("d:\\moved.mp4"))
        XCTAssertNil(try secondStore.findProjectID(exportedPath: "D:\\Moved.mp4"))
    }

    @MainActor
    func testFailedStudioRecordingCleansUpOnlyAfterBothTracksAreSafe() throws {
        let store = StudioProjectStore(rootURL: directoryURL)
        let contents = Data([1, 2, 3])
        for (keepScreen, canMoveCamera) in [(false, true), (true, true), (false, false)] {
            let coordinator = try StudioRecordingCoordinator(
                store: store, captureRegion: CaptureRegion(sourceRect: .zero, displayID: 1, scaleFactor: 1),
                captureKind: .region, initialCameraCorner: .topRight, clickVisualsEnabled: true, frameRate: 24
            )
            let camera = try XCTUnwrap(coordinator.cameraURL)
            try contents.write(to: camera)
            if keepScreen { try contents.write(to: coordinator.screenURL) }
            let destination = directoryURL.appendingPathComponent("\(coordinator.paths.id)-webcam.mp4")
            if !canMoveCamera { try Data([9]).write(to: destination) }

            let webcam = try XCTUnwrap(RecoveredWebcam.keep(fileAt: camera, movingTo: destination))
            coordinator.finishFailedRecording(keepingScreen: keepScreen, webcam: webcam)
            coordinator.deleteUnfinishedProject()

            XCTAssertEqual(store.exists(id: coordinator.paths.id), keepScreen || !canMoveCamera)
            XCTAssertEqual(webcam.isInSaveFolder, canMoveCamera)
            XCTAssertEqual(webcam.url, canMoveCamera ? destination : camera)
            XCTAssertEqual(try Data(contentsOf: webcam.url), contents)
            if keepScreen { XCTAssertEqual(try Data(contentsOf: coordinator.screenURL), contents) }
            if !canMoveCamera {
                XCTAssertEqual(try Data(contentsOf: destination), Data([9]))
                XCTAssertTrue(webcam.note(includingPath: true).contains(camera.path))
                XCTAssertTrue(webcam.note(includingPath: true).contains("Copy it now"))
                XCTAssertFalse(webcam.note(includingPath: false).contains(camera.path))
            }
        }
    }

    @MainActor
    func testFailedStudioProjectWriteLeavesUnrecognizedCameraFileForRecovery() async throws {
        let coordinator = try StudioRecordingCoordinator(
            store: StudioProjectStore(rootURL: directoryURL),
            captureRegion: CaptureRegion(sourceRect: CGRect(x: 0, y: 0, width: 64, height: 48), displayID: 1, scaleFactor: 1),
            captureKind: .region, initialCameraCorner: .topRight, clickVisualsEnabled: true, frameRate: 24
        )
        defer { coordinator.deleteUnfinishedProject() }
        let fixture = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
            .appendingPathComponent("Fixtures/StudioRendering/native.mp4")
        try FileManager.default.copyItem(at: fixture, to: coordinator.screenURL)
        let camera = try XCTUnwrap(coordinator.cameraURL)
        let contents = Data([1, 2, 3])
        try contents.write(to: camera)
        try FileManager.default.createDirectory(at: coordinator.paths.projectJSONURL, withIntermediateDirectories: false)
        do {
            _ = try await coordinator.completeRecording(
                screenURL: coordinator.screenURL, cameraURL: camera,
                screenFirstSampleTime: nil, cameraFirstSampleTime: nil,
                recordedAudioTracks: [], mouseClicks: [], cameraCornerChanges: [],
                clickOverlayStyle: .init(colorHex: "#FFFFFF", size: 10, strokeWidth: 2, opacity: 1, duration: 0.5),
                branding: false, appVersion: "test", style: nil
            )
            XCTFail("A directory at project.json must prevent the project write")
        } catch {
            XCTAssertEqual(try Data(contentsOf: camera), contents)
        }
    }

    @MainActor
    func testSegmentFinalizesNativeLayersOnlyAfterEventsCanBeSaved() async throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        let coordinator = try StudioRecordingCoordinator(
            store: store, captureRegion: CaptureRegion(sourceRect: CGRect(x: 0, y: 0, width: 64, height: 48),
                                                       displayID: 1, scaleFactor: 1),
            captureKind: .region, initialCameraCorner: .topRight, clickVisualsEnabled: true, frameRate: 24
        )
        defer { coordinator.deleteUnfinishedProject() }
        let fm = FileManager.default
        let fixture = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
            .appendingPathComponent("Fixtures/StudioRendering/native.mp4")
        let cameraURL = try XCTUnwrap(coordinator.cameraURL)
        try fm.copyItem(at: fixture, to: coordinator.screenURL)
        try fm.copyItem(at: fixture, to: cameraURL)
        func finish() async throws -> StudioProject {
            try await coordinator.completeRecording(
                screenURL: coordinator.screenURL, cameraURL: cameraURL,
                screenFirstSampleTime: nil, cameraFirstSampleTime: nil,
                recordedAudioTracks: [.microphone], mouseClicks: [], cameraCornerChanges: [],
                clickOverlayStyle: .init(colorHex: "#FFFFFF", size: 10, strokeWidth: 2, opacity: 1, duration: 0.5),
                branding: false, appVersion: "test", style: nil, requiresCompleteLayers: true
            )
        }
        try fm.createDirectory(at: coordinator.paths.eventsURL, withIntermediateDirectories: false)
        do {
            _ = try await finish()
            XCTFail("An incomplete take must not be offered for insertion")
        } catch {
            XCTAssertFalse(fm.fileExists(atPath: coordinator.paths.projectJSONURL.path))
        }
        try fm.removeItem(at: coordinator.paths.eventsURL)
        let project = try await finish()
        XCTAssertEqual(project.schemaVersion, 4)
        let source = try XCTUnwrap(project.mediaSources?.first)
        XCTAssertEqual(source.sources.screen.audioTracks, ["microphone"])
        XCTAssertNotNil(source.sources.camera)
        XCTAssertEqual(source.sources.events, coordinator.paths.eventsURL.lastPathComponent)
        XCTAssertEqual(try store.load(id: project.id), project)
        XCTAssertEqual(try store.loadEvents(id: project.id).capture.kind, .region)
    }

    @MainActor
    func testLibraryChooserUsesCurrentRecordingEditsButDoesNotMergeAnOpenTimeline() async throws {
        let store = StudioProjectStore(rootURL: directoryURL)
        let url = directoryURL.appendingPathComponent("Example.mp4")
        _ = try store.completeRecording(id: validID, request: creationRequest())
        var live = try store.recordExport(id: validID, path: url.path)
        let savedTrim = live.timeline?.clips.first?.edits.trimStart
        live.timeline?.clips[0].edits.trimStart = 1.5
        let chosen = try await StudioLibraryVideoSelection.resolve(url: url, store: store) { id in
            XCTAssertEqual(id, self.validID)
            return live
        }
        XCTAssertEqual(chosen.recording, live)
        XCTAssertEqual(chosen.url, url)
        XCTAssertEqual(StudioTimelineEditing.singleRecording(from: live)?.edits.trimStart, 1.5)
        XCTAssertEqual(try store.load(id: validID).timeline?.clips.first?.edits.trimStart, savedTrim)

        live.schemaVersion = 2
        live.timeline = StudioTimeline(clips: [
            StudioTimelineClip(id: "first", sourceId: "s", sourceStart: 0, sourceEnd: 2),
            StudioTimelineClip(id: "second", sourceId: "s", sourceStart: 3, sourceEnd: 5)
        ])
        let assembled = try await StudioLibraryVideoSelection.resolve(url: url, store: store) { _ in live }
        XCTAssertNil(assembled.recording)
        XCTAssertEqual(assembled.url, url)
    }

    func testLibraryVideoChooserListsOnlyMatchingRegularNonemptyVideosWithoutMovingThem() throws {
        let saved = directoryURL.appendingPathComponent("TinyClips example.MP4")
        let other = directoryURL.appendingPathComponent("Other.mp4")
        for url in [saved, other, directoryURL.appendingPathComponent("TinyClips screenshot.png")] {
            try Data([1]).write(to: url)
        }
        try Data().write(to: directoryURL.appendingPathComponent("TinyClips empty.mp4"))
        try FileManager.default.createDirectory(at: directoryURL.appendingPathComponent("TinyClips folder.mp4"), withIntermediateDirectories: false)
        XCTAssertEqual(try ClipsLibraryVideoChooser.videos(in: directoryURL, onlyTinyClips: true).map(\.url.standardizedFileURL),
                       [saved.standardizedFileURL])
        XCTAssertEqual(Set(try ClipsLibraryVideoChooser.videos(in: directoryURL, onlyTinyClips: false).map(\.url.standardizedFileURL)),
                       [saved.standardizedFileURL, other.standardizedFileURL])
    }

    func testExportedPathIndexListsEveryLinkUnderItsComparisonKey() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        XCTAssertTrue(try store.exportedPathIndex().isEmpty)

        _ = try store.completeRecording(id: validID, request: creationRequest(camera: nil))
        _ = try store.completeRecording(id: otherID, request: creationRequest(camera: nil))
        XCTAssertTrue(try store.exportedPathIndex().isEmpty)

        let firstPath = directoryURL.appendingPathComponent("Clip One.MP4").path
        let secondPath = directoryURL.appendingPathComponent("Clip Two.mp4").path
        let thirdPath = directoryURL.appendingPathComponent("Clip Three.mp4").path
        _ = try store.recordExport(id: validID, path: firstPath)
        _ = try store.recordExport(id: validID, path: secondPath)
        _ = try store.recordExport(id: otherID, path: thirdPath)

        let index = try store.exportedPathIndex()
        XCTAssertEqual(index.count, 3)
        let firstPathInOtherCase = directoryURL.appendingPathComponent("CLIP ONE.mp4").path
        XCTAssertEqual(index[StudioProjectStore.exportKey(forPath: firstPathInOtherCase)], validID)
        XCTAssertEqual(index[StudioProjectStore.exportKey(forPath: secondPath)], validID)
        XCTAssertEqual(index[StudioProjectStore.exportKey(forPath: thirdPath)], otherID)
        XCTAssertNil(index[StudioProjectStore.exportKey(forPath: directoryURL.appendingPathComponent("Other.mp4").path)])
    }

    func testCleanupOptionsFromSettingsValuesTurnRulesOffAtZero() {
        let defaults = StudioCleanupOptions(retentionDays: 30, sizeCapGigabytes: 10)
        XCTAssertEqual(defaults, StudioCleanupOptions())
        XCTAssertEqual(defaults.sizeCapBytes, 10_737_418_240)

        let off = StudioCleanupOptions(retentionDays: 0, sizeCapGigabytes: 0)
        XCTAssertEqual(off.retentionDays, 0)
        XCTAssertEqual(off.sizeCapBytes, 0)

        let negative = StudioCleanupOptions(retentionDays: -5, sizeCapGigabytes: -1)
        XCTAssertEqual(negative, off)
    }

    func testFlatProjectsAreUniquePerExternalVideo() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        let videoURL = directoryURL.appendingPathComponent("external.mp4")
        XCTAssertTrue(FileManager.default.createFile(atPath: videoURL.path, contents: Data()))

        let request = StudioFlatProjectRequest(videoURL: videoURL, width: 640, height: 480, duration: 5, appVersion: "1.0")
        let first = try store.getOrCreateFlatProject(request: request)
        let second = try store.getOrCreateFlatProject(request: flatRequest(videoURL: URL(fileURLWithPath: videoURL.path.uppercased())))

        XCTAssertEqual(first.id, second.id)
        XCTAssertEqual(first.sources.screen.width, 640)
        XCTAssertEqual(first.canvas.size, .fullHD)
        XCTAssertTrue(first.sources.screen.external)
        XCTAssertNil(first.sources.camera)
        XCTAssertNil(first.sources.events)
    }

    func testStudioKeepsFullUnsavedTakeWithoutPathAndCanRestoreItsSoundAndRange() throws {
        let store = StudioProjectStore(rootURL: directoryURL)
        let url = directoryURL.appendingPathComponent("temporary-take-01234.mp4")
        let original = Data("complete take and audio".utf8)
        try original.write(to: url)
        let identity = try store.videoSourceIdentity(at: url)
        var request = flatRequest(videoURL: url)
        request.identityBeforeReadingMetadata = identity
        request.duration = 10
        let plan = VideoTrimPlan(duration: 10, start: 2, end: 8, speed: 2, sourceIsSaved: false)
        let transfer = try StudioTrimmerHandoff(url: url, source: identity, plan: plan, playhead: 5, frame: 1.0 / 30)
        XCTAssertThrowsError(try store.commitTrimmerDraft(store.prepareFlatVideo(request: request, forTrimmer: true),
                                                         handoff: transfer, useSelectedSpeed: true, expectedMatchID: nil))
        request.copyVideo = true
        let staged = try store.prepareFlatVideo(request: request, forTrimmer: true)
        let draft = try XCTUnwrap(store.commitTrimmerDraft(staged, handoff: transfer, useSelectedSpeed: true, expectedMatchID: nil))
        XCTAssertTrue(draft.matches(transfer))
        XCTAssertEqual(try Data(contentsOf: url), original)
        try FileManager.default.removeItem(at: url)
        let reopened = StudioProjectStore(rootURL: directoryURL)
        let project = try reopened.load(id: draft.project.id)
        let paths = try reopened.paths(for: project)
        XCTAssertEqual(try reopened.videoSourceIdentity(at: paths.screenURL), draft.media)
        XCTAssertEqual(try Data(contentsOf: paths.screenURL), original)
        XCTAssertFalse(try String(contentsOf: paths.projectJSONURL, encoding: .utf8).contains("temporary-take"))
        XCTAssertFalse(FileManager.default.fileExists(atPath: paths.projectDirectory.appendingPathComponent("imported-video-source.json").path))
        XCTAssertNil(try reopened.savedDestination(id: project.id))
        XCTAssertEqual(project.schemaVersion, 1)
        XCTAssertEqual(project.sources.extra["mediaKind"], .string("flatVideo"))
        XCTAssertFalse(project.sources.screen.external)
        XCTAssertEqual(project.sources.screen.duration, 10)
        XCTAssertNil(project.sources.camera)
        XCTAssertNil(project.sources.events)
        XCTAssertFalse(project.audio.muted)
        var editor = StudioEditorModel(project: project)
        XCTAssertEqual(editor.outputDuration, 3)
        XCTAssertEqual(editor.outputTime(forSourceTime: transfer.initialSourceTime), 1.5)
        _ = editor.setSpeedRate(at: 0, to: 1)
        XCTAssertFalse(editor.project.audio.muted)
        editor.setTrim(start: 0, end: nil)
        XCTAssertEqual(editor.outputDuration, 10)
    }

    func testSavedTrimmerSelectionBecomesTheNormalImportWithEitherOwnershipPolicy() throws {
        let store = StudioProjectStore(rootURL: directoryURL)
        for owned in [false, true] {
            let url = directoryURL.appendingPathComponent(owned ? "owned.mov" : "reference.mov")
            try Data("full video".utf8).write(to: url)
            let source = try store.videoSourceIdentity(at: url)
            var request = flatRequest(videoURL: url)
            request.identityBeforeReadingMetadata = source
            request.copyVideo = owned
            let plan = VideoTrimPlan(duration: 5, start: 0.12345, end: 4.75, speed: 2, sourceIsSaved: true)
            let handoff = try StudioTrimmerHandoff(url: url, source: source, plan: plan, playhead: 2, frame: 1.0 / 30)
            let prepared = try store.prepareFlatVideo(request: request, forTrimmer: true)
            let draft = try XCTUnwrap(store.commitTrimmerDraft(prepared, handoff: handoff, useSelectedSpeed: false, expectedMatchID: nil))
            let reopened = try store.getOrCreateFlatProject(request: request)
            XCTAssertEqual(reopened.id, draft.project.id)
            XCTAssertEqual(try store.trimmerMatch(request: request)?.id, reopened.id)
            XCTAssertEqual(reopened.sources.screen.external, !owned)
            XCTAssertEqual(reopened.edits, StudioEdits(trimStart: plan.start, trimEnd: plan.end))
            XCTAssertFalse(reopened.audio.muted)
            XCTAssertEqual(try store.videoSourceIdentity(at: store.paths(for: reopened).screenURL), draft.media)
        }
    }

    func testTrimmerDraftKeepsTheTakesMarksOnTheFullSourceAndStaysAV1Draft() throws {
        let store = StudioProjectStore(rootURL: directoryURL)
        let url = directoryURL.appendingPathComponent("marked.mov")
        try Data("marked take".utf8).write(to: url)
        let source = try store.videoSourceIdentity(at: url)
        var request = flatRequest(videoURL: url)
        request.identityBeforeReadingMetadata = source
        request.duration = 10
        // The draft plays the whole take, so marks outside the 2-8 selection are kept, only hidden.
        let plan = VideoTrimPlan(duration: 10, start: 2, end: 8, speed: 1, sourceIsSaved: true)
        let handoff = try StudioTrimmerHandoff(url: url, source: source, plan: plan, playhead: 3, frame: 1.0 / 30,
                                               moments: [9, 1, -1, .nan, 1.004, 5, 12])
        let prepared = try store.prepareFlatVideo(request: request, forTrimmer: true)
        let draft = try XCTUnwrap(store.commitTrimmerDraft(prepared, handoff: handoff, useSelectedSpeed: false, expectedMatchID: nil))

        let project = try store.load(id: draft.project.id)
        XCTAssertEqual(project.schemaVersion, 1)
        XCTAssertNil(project.mediaSources)
        let moments = try XCTUnwrap(project.sources.screen.moments)
        XCTAssertEqual(moments.count, 4)
        XCTAssertEqual(Array(moments.prefix(3)), [1, 5, 9])
        XCTAssertEqual(moments[3], 10 - 1.0 / 30, accuracy: 1e-9)
        XCTAssertEqual(StudioEditorModel(project: project).markCount, 4)
        let shown = StudioTimelineMap.moments(
            of: project.sources.screen, timeMap: StudioTimeMap(sourceDuration: 10, edits: project.edits))
        XCTAssertEqual(shown.map(\.sourceTime), [5])
        XCTAssertEqual(shown.map(\.projectTime), [3])

        let plain = directoryURL.appendingPathComponent("unmarked.mov")
        try Data("unmarked take".utf8).write(to: plain)
        let plainSource = try store.videoSourceIdentity(at: plain)
        var plainRequest = flatRequest(videoURL: plain)
        plainRequest.identityBeforeReadingMetadata = plainSource
        plainRequest.duration = 10
        let unmarked = try StudioTrimmerHandoff(url: plain, source: plainSource, plan: plan, playhead: 3, frame: 1.0 / 30)
        let plainDraft = try XCTUnwrap(store.commitTrimmerDraft(
            store.prepareFlatVideo(request: plainRequest, forTrimmer: true), handoff: unmarked,
            useSelectedSpeed: false, expectedMatchID: nil))
        XCTAssertNil(try store.load(id: plainDraft.project.id).sources.screen.moments, "A take without marks writes none")
    }

    func testTrimmerRechecksExportAndImportMatchesAndNeverEditsTheirProjects() throws {
        let store = StudioProjectStore(rootURL: directoryURL)
        let url = directoryURL.appendingPathComponent("clip.mov")
        try Data("video".utf8).write(to: url)
        let identity = try store.videoSourceIdentity(at: url)
        var request = flatRequest(videoURL: url)
        request.identityBeforeReadingMetadata = identity
        let plan = VideoTrimPlan(duration: 5, start: 0.12345, end: 4.75, speed: 1.1, removeAudio: true, sourceIsSaved: true)
        let transfer = try StudioTrimmerHandoff(url: url, source: identity, plan: plan, playhead: 3, frame: 1.0 / 30)
        XCTAssertNil(try store.trimmerMatch(request: request))
        let prepared = try store.prepareFlatVideo(request: request, forTrimmer: true)
        var reference = try store.getOrCreateFlatProject(request: request)
        reference.edits.trimStart = 1
        try store.save(reference)
        var liveEditor = StudioEditorModel(project: reference)
        liveEditor.setTrim(start: 2, end: nil)
        store.beginUse(id: reference.id)
        defer { store.endUse(id: reference.id) }
        XCTAssertNil(try store.commitTrimmerDraft(prepared, handoff: transfer, useSelectedSpeed: true, expectedMatchID: nil))
        XCTAssertEqual(try store.trimmerMatch(request: request)?.id, reference.id)
        request.copyVideo = true
        let staged = try store.prepareFlatVideo(request: request, forTrimmer: true)
        let recording = try store.completeRecording(id: validID, request: creationRequest())
        var movie = StudioTimelineEditing.timelineProject(from: recording)
        let timeline = try XCTUnwrap(movie.timeline)
        movie.timeline = try XCTUnwrap(StudioTimelineEditing.splitClip(id: timeline.clips[0].id, at: 2, in: timeline))
        try store.save(movie)
        let linked = try store.recordExport(id: recording.id, path: url.path)
        let linkedPath = try store.paths(for: linked).projectJSONURL
        let before = try Data(contentsOf: linkedPath)
        XCTAssertNil(try store.commitTrimmerDraft(staged, handoff: transfer, useSelectedSpeed: true, expectedMatchID: reference.id))
        XCTAssertEqual(try store.trimmerMatch(request: request, preferredID: reference.id)?.id, linked.id)
        let draft = try XCTUnwrap(store.commitTrimmerDraft(staged, handoff: transfer, useSelectedSpeed: true, expectedMatchID: linked.id))
        let project = try store.load(id: draft.project.id)
        XCTAssertNotEqual(project.name, reference.name)
        XCTAssertNil(project.timeline)
        XCTAssertTrue(project.exports.isEmpty)
        XCTAssertFalse(project.sources.screen.external)
        XCTAssertTrue(project.audio.muted)
        XCTAssertEqual(project.edits.speed, [StudioSpeedRange(start: plan.start, end: plan.end, rate: 1.1)])
        var editor = StudioEditorModel(project: project)
        _ = editor.setSpeedRate(at: 0, to: 1)
        XCTAssertTrue(editor.project.audio.muted)
        editor.setMuted(false)
        XCTAssertFalse(editor.project.audio.muted)
        XCTAssertEqual(try Data(contentsOf: linkedPath), before)
        XCTAssertEqual(try store.findProjectID(exportedPath: url.path), linked.id)
        XCTAssertTrue(try store.load(id: reference.id).sources.screen.external)
        XCTAssertEqual(try store.load(id: reference.id).edits.trimStart, 1)
        XCTAssertEqual(liveEditor.trimStart, 2)
        liveEditor.undo()
        XCTAssertEqual(liveEditor.trimStart, 1)
        request.copyVideo = false
        XCTAssertEqual(try store.getOrCreateFlatProject(request: request).id, reference.id)
        XCTAssertEqual(try store.listSummaries().count, 3)
    }

    func testTrimmerDoesNotPublishAReplacedTakeOrLoseItsOriginal() throws {
        let store = StudioProjectStore(rootURL: directoryURL)
        let url = directoryURL.appendingPathComponent("take.mp4")
        try Data([1]).write(to: url)
        var request = flatRequest(videoURL: url)
        let source = try store.videoSourceIdentity(at: url)
        request.identityBeforeReadingMetadata = source
        request.copyVideo = true
        let plan = VideoTrimPlan(duration: 5, start: 0, end: 5, sourceIsSaved: false)
        let transfer = try StudioTrimmerHandoff(url: url, source: source, plan: plan, playhead: 1, frame: 1.0 / 30)
        let staged = try store.prepareFlatVideo(request: request, forTrimmer: true)
        try Data([2]).write(to: url, options: .atomic)
        XCTAssertThrowsError(try store.trimmerMatch(request: request))
        XCTAssertThrowsError(try store.commitTrimmerDraft(staged, handoff: transfer, useSelectedSpeed: true, expectedMatchID: nil))
        XCTAssertTrue(try store.listSummaries().isEmpty)
        XCTAssertEqual(try Data(contentsOf: url), Data([2]))
    }

    func testCopyPromotesEditedReferenceInPlaceAndSurvivesWithoutOriginal() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        let videoURL = directoryURL.appendingPathComponent("external.mov")
        let video = Data("original video".utf8)
        try video.write(to: videoURL)
        let reference = flatRequest(videoURL: videoURL)
        var external = try store.getOrCreateFlatProject(request: reference)
        var request = reference
        request.copyVideo = true
        let prepared = try store.prepareFlatVideo(request: request)
        // The user edits during the copy, and has another edit pending in the open window.
        external.name = "Edited draft"
        external.keepSources = true
        external.edits.trimStart = 1
        try store.save(external)
        var liveEditor = StudioEditorModel(project: external)
        liveEditor.setTrimStart(2)
        let copied = try store.commitFlatVideo(prepared, validateAccess: {})
        XCTAssertEqual(copied.id, external.id)
        XCTAssertEqual(copied.name, "Edited draft")
        XCTAssertEqual(copied.edits.trimStart, 1)
        XCTAssertTrue(copied.keepSources)
        XCTAssertFalse(copied.sources.screen.external)
        XCTAssertEqual(copied.sources.screen.file, "screen.mov")
        liveEditor.adoptOwnedScreen(from: copied)
        XCTAssertEqual(liveEditor.project.edits.trimStart, 2)
        liveEditor.undo()
        XCTAssertEqual(liveEditor.project.edits.trimStart, 1)
        XCTAssertFalse(liveEditor.project.sources.screen.external)
        XCTAssertEqual(try store.getOrCreateFlatProject(request: request).id, copied.id)
        XCTAssertEqual(try store.getOrCreateFlatProject(request: reference).id, copied.id)
        XCTAssertEqual(try store.listSummaries().map(\.id), [copied.id])

        try FileManager.default.removeItem(at: videoURL)
        let reopened = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        let project = try reopened.load(id: copied.id)
        XCTAssertEqual(try Data(contentsOf: reopened.paths(for: project).screenURL), video)
        XCTAssertTrue(try XCTUnwrap(reopened.listSummaries().first { $0.id == copied.id }).sourceExists)
    }

    func testFailedVideoCopyLeavesNoDraft() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        var request = flatRequest(videoURL: directoryURL.appendingPathComponent("missing.mp4"))
        request.copyVideo = true
        XCTAssertThrowsError(try store.getOrCreateFlatProject(request: request))
        XCTAssertTrue(try store.listSummaries().isEmpty)
        XCTAssertTrue(try FileManager.default.contentsOfDirectory(atPath: directoryURL.path).isEmpty)
    }

    func testReplacedVideoGetsANewCopiedDraft() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        let videoURL = directoryURL.appendingPathComponent("external.mp4")
        try Data("first".utf8).write(to: videoURL)
        var request = flatRequest(videoURL: videoURL)
        request.copyVideo = true
        let first = try store.getOrCreateFlatProject(request: request)
        let modified = try XCTUnwrap(videoURL.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate)
        let replacement = Data("other".utf8)
        try replacement.write(to: videoURL, options: .atomic)
        try FileManager.default.setAttributes([.modificationDate: modified], ofItemAtPath: videoURL.path)

        let reference = try store.getOrCreateFlatProject(request: flatRequest(videoURL: videoURL))
        XCTAssertNotEqual(first.id, reference.id)
        let second = try store.getOrCreateFlatProject(request: request)
        XCTAssertEqual(reference.id, second.id)
        XCTAssertEqual(try Data(contentsOf: store.paths(for: second).screenURL), replacement)
        XCTAssertEqual(try Data(contentsOf: store.paths(for: first).screenURL), Data("first".utf8))
    }

    func testReferenceOpensExactLegacyCopyBeforePathOnlyDraftAndFollowsLibraryMove() throws {
        let store = StudioProjectStore(rootURL: directoryURL)
        let original = directoryURL.appendingPathComponent("source.mov")
        let renamed = directoryURL.appendingPathComponent("renamed.mov")
        try Data([1]).write(to: original)
        let reference = flatRequest(videoURL: original)
        var copy = reference
        copy.copyVideo = true
        var copied = try store.getOrCreateFlatProject(request: copy)
        copied.edits.trimStart = 1
        try store.save(copied)
        // Simulate the old installation's copy receipt and independent path-only project.
        let record = try store.paths(for: copied).projectDirectory.appendingPathComponent("imported-video-source.json")
        var legacy = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: record)) as? [String: Any])
        legacy.removeValue(forKey: "volume")
        legacy.removeValue(forKey: "fileNumber")
        try JSONSerialization.data(withJSONObject: legacy).write(to: record)
        var duplicate = copied
        duplicate.id = validID
        duplicate.sources.screen.external = true
        duplicate.sources.screen.file = original.path
        duplicate.edits.trimStart = 2
        try store.save(duplicate)

        let reopened = try store.getOrCreateFlatProject(request: reference)
        XCTAssertEqual(reopened.id, copied.id)
        XCTAssertEqual(reopened.edits.trimStart, 1)
        XCTAssertEqual(try store.load(id: duplicate.id).edits.trimStart, 2)
        try FileManager.default.moveItem(at: original, to: renamed)
        XCTAssertTrue(try store.updateExportPath(from: original.path, to: renamed.path))
        let moved = flatRequest(videoURL: renamed)
        XCTAssertEqual(try store.getOrCreateFlatProject(request: moved).id, copied.id)

        // The reference is open: don't silently switch to the copy and leave edits behind.
        store.beginUse(id: duplicate.id)
        defer { store.endUse(id: duplicate.id) }
        XCTAssertEqual(try store.getOrCreateFlatProject(request: moved).id, duplicate.id)
        store.beginUse(id: copied.id)
        defer { store.endUse(id: copied.id) }
        var finder = moved
        finder.copyVideo = true
        XCTAssertNil(try store.existingOwnedFlatVideo(request: finder, preferredID: duplicate.id, validateAccess: {}))
        let promoted = try store.commitFlatVideo(store.prepareFlatVideo(request: finder),
                                                 preferredID: duplicate.id, validateAccess: {})
        XCTAssertEqual(promoted.id, duplicate.id)
        XCTAssertFalse(promoted.sources.screen.external)
        XCTAssertEqual(promoted.edits.trimStart, 2)
        XCTAssertEqual(try store.load(id: copied.id).edits.trimStart, 1)
        XCTAssertEqual(Set(try store.listSummaries().map(\.id)), [copied.id, duplicate.id])
    }

    func testRevocationAfterStagingDoesNotCreateOrPromoteADraft() throws {
        let store = StudioProjectStore(rootURL: directoryURL)
        let video = directoryURL.appendingPathComponent("source.mov")
        try Data([1]).write(to: video)
        var request = flatRequest(videoURL: video)
        request.copyVideo = true
        func deniedCommit() throws {
            let prepared = try store.prepareFlatVideo(request: request)
            var checked = false
            XCTAssertThrowsError(try store.commitFlatVideo(prepared) {
                if checked { throw AutomationError(.unauthorized) }
                checked = true
            }) { error in
                XCTAssertEqual((error as? AutomationError)?.code, .unauthorized)
            }
        }
        try deniedCommit()
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: directoryURL.path), ["source.mov"])
        let external = try store.getOrCreateFlatProject(request: flatRequest(videoURL: video))
        try deniedCommit()
        XCTAssertTrue(try store.load(id: external.id).sources.screen.external)
        XCTAssertNil(store.screenRecordingURL(id: external.id))
        XCTAssertEqual(try store.listSummaries().map(\.id), [external.id])
    }

    func testReplacementDuringMetadataReadOrCopyCannotPublishStaleDraft() throws {
        let store = StudioProjectStore(rootURL: directoryURL)
        let video = directoryURL.appendingPathComponent("source.mp4")
        try Data([1]).write(to: video)
        var request = flatRequest(videoURL: video)
        request.copyVideo = true
        request.identityBeforeReadingMetadata = try store.videoSourceIdentity(at: video)
        let staged = try store.prepareFlatVideo(request: request)
        try Data([1, 2]).write(to: video, options: .atomic)
        XCTAssertThrowsError(try store.commitFlatVideo(staged, validateAccess: {}))
        XCTAssertThrowsError(try store.getOrCreateFlatProject(request: request))
        XCTAssertTrue(try store.listSummaries().isEmpty)
    }

    func testFlatProjectAccessFailureDoesNotCreateDraft() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        let request = flatRequest(videoURL: directoryURL.appendingPathComponent("external.mp4"))
        XCTAssertThrowsError(try store.getOrCreateFlatProject(request: request) {
            throw AutomationError(.unauthorized)
        })
        XCTAssertTrue(try store.listSummaries().isEmpty)
    }

    func testMovingImportedVideoRetainsItsProjectAndEdits() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        let original = directoryURL.appendingPathComponent("original.mp4")
        let renamed = directoryURL.appendingPathComponent("renamed.mp4")
        let archived = directoryURL.appendingPathComponent("archive.mp4")
        var project = try store.getOrCreateFlatProject(request: flatRequest(videoURL: original))
        project.edits.trimStart = 1
        _ = try store.save(project)

        XCTAssertTrue(try store.updateExportPath(from: original.path, to: renamed.path))
        XCTAssertTrue(try store.updateExportPath(from: renamed.path, to: archived.path))
        let reopened = try store.getOrCreateFlatProject(request: flatRequest(videoURL: archived))
        XCTAssertEqual(reopened.id, project.id)
        XCTAssertEqual(reopened.sources.screen.file, archived.path)
        XCTAssertEqual(reopened.edits.trimStart, 1)
        XCTAssertTrue(try store.cleanup().isEmpty)
        XCTAssertEqual(try store.load(id: project.id).edits.trimStart, 1)
    }

    func testSavingPlanTakeAllowsSubsequentEdit() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        let recording = try StudioPlanFixtures.project("planned-with-stash.json")
        var source = try XCTUnwrap(recording.mediaSources?[1])
        source.id = "new-source"
        source.sources.screen.file = "new-screen.mp4"
        source.sources.camera?.file = "new-camera.mp4"
        source.sources.events = "new-events.json"
        var clip = try XCTUnwrap(recording.timeline?.clips.first)
        clip.id = "new-clip"
        clip.sourceId = source.id
        clip.segmentId = nil
        clip.takeId = nil
        var project = try StudioPlanFixtures.project("plan-only.json")
        project.mediaSources = [source]
        project.sources = source.sources
        _ = try store.save(project)
        let baseline = try store.load(id: project.id)
        let afterTake = try StudioPlanEditing.landTake(
            baseline,
            segmentID: "context",
            clips: [clip],
            origin: .recorded,
            createdAt: Date(timeIntervalSince1970: fixedDate.timeIntervalSince1970 + 0.75)
        ).project

        let saved = try store.saveEdits(
            StudioEditableState(project: afterTake),
            id: project.id,
            expected: StudioEditableState(project: baseline)
        )
        var nextEdit = saved
        nextEdit.plan?.segments[0].script = "Updated after recording."
        let savedAgain = try store.saveEdits(
            StudioEditableState(project: nextEdit),
            id: project.id,
            expected: StudioEditableState(project: saved)
        )

        XCTAssertEqual(savedAgain.plan?.segments[0].script, "Updated after recording.")
        XCTAssertEqual(savedAgain.plan?.segments[0].takes.last?.createdAt, fixedDate)
    }

    func testImportedDraftIsListedAndReopensWithEditsWithoutChangingTheVideo() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        let videoURL = directoryURL.appendingPathComponent("original.mp4")
        let original = Data("original video".utf8)
        try original.write(to: videoURL)
        var project = try store.getOrCreateFlatProject(request: flatRequest(videoURL: videoURL))
        project.edits.trimStart = 1
        try store.save(project)

        let reopenedStore = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        let draft = try XCTUnwrap(reopenedStore.listSummaries().first(where: { $0.isDraftOrLostItsExport }))
        XCTAssertEqual(draft.id, project.id)
        XCTAssertTrue(draft.sourceExists)
        XCTAssertEqual(try reopenedStore.load(id: draft.id).edits.trimStart, 1)
        XCTAssertNil(reopenedStore.screenRecordingURL(id: draft.id))
        try reopenedStore.delete(id: draft.id)
        XCTAssertEqual(try Data(contentsOf: videoURL), original)
    }

    func testEventsDefaultsMissingFileSaveAndUnsupportedVersion() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        let project = try store.completeRecording(id: validID, request: creationRequest(camera: nil))
        XCTAssertEqual(try store.loadEvents(id: project.id), StudioEvents())

        let events = StudioEvents(clicks: [StudioClickEvent(t: 1, x: 0.2, y: 0.3, button: .right)])
        try store.saveEvents(events, id: project.id)
        XCTAssertEqual(try store.loadEvents(id: project.id), events)

        XCTAssertThrowsError(try StudioJSON.makeDecoder().decode(StudioEvents.self, from: Data("""
        { "schemaVersion": 2 }
        """.utf8))) { error in
            XCTAssertEqual(error as? StudioProjectError, .unsupportedVersion(2))
        }
    }

    func testCleanupPlannerHonorsAgeBoundaryEligibilityAndSizeAfterAgeRule() {
        let now = Date(timeIntervalSince1970: 100 * 24 * 60 * 60)
        let exactlyThirtyDaysOld = summary(id: "exact", lastOpenedAt: now.addingTimeInterval(-30 * 24 * 60 * 60), isDraft: false)
        let older = summary(id: "older", lastOpenedAt: now.addingTimeInterval(-(30 * 24 * 60 * 60 + 1)), isDraft: false)
        let draft = summary(id: "draft", lastOpenedAt: now.addingTimeInterval(-60 * 24 * 60 * 60), isDraft: true)
        let pinned = summary(id: "pinned", lastOpenedAt: now.addingTimeInterval(-60 * 24 * 60 * 60), isDraft: false, keepSources: true)

        XCTAssertEqual(StudioCleanupPolicy.plan(summaries: [exactlyThirtyDaysOld, older, draft, pinned], currentDate: now), ["older"])

        let a = summary(id: "a", lastOpenedAt: now.addingTimeInterval(-40 * 24 * 60 * 60), isDraft: false, sizeOnDisk: 5)
        let b = summary(id: "b", lastOpenedAt: now.addingTimeInterval(-2), isDraft: false, sizeOnDisk: 4)
        let c = summary(id: "c", lastOpenedAt: now.addingTimeInterval(-1), isDraft: false, sizeOnDisk: 3)
        XCTAssertEqual(
            StudioCleanupPolicy.plan(
                summaries: [a, b, c],
                currentDate: now,
                options: StudioCleanupOptions(retentionDays: 30, sizeCapBytes: 10)
            ),
            ["a"]
        )
    }

    func testCleanupInUseProjectsAreExcludedFromEveryRuleButStillCountTowardSize() {
        let now = Date(timeIntervalSince1970: 1_000)
        let old = summary(id: "old", lastOpenedAt: now.addingTimeInterval(-10_000), isDraft: false, sizeOnDisk: 60)
        let flat = summary(id: "flat", lastOpenedAt: now, isDraft: true, isFlat: true, sizeOnDisk: 60, sourceExists: false)
        let sizeOld = summary(id: "size-a", lastOpenedAt: now.addingTimeInterval(-20), isDraft: false, sizeOnDisk: 40)
        let sizeNew = summary(id: "size-b", lastOpenedAt: now.addingTimeInterval(-10), isDraft: false, sizeOnDisk: 40)

        XCTAssertEqual(
            StudioCleanupPolicy.plan(
                summaries: [old],
                currentDate: now,
                options: StudioCleanupOptions(retentionDays: 1, sizeCapBytes: 0),
                inUseProjectIDs: ["old"]
            ),
            []
        )
        XCTAssertEqual(
            StudioCleanupPolicy.plan(summaries: [flat], currentDate: now, inUseProjectIDs: ["flat"]),
            []
        )
        // 140 with the one in use counted, and 80 without it, which would be under the limit.
        // The one opened last stays, so one goes and no more.
        XCTAssertEqual(
            StudioCleanupPolicy.plan(
                summaries: [old, sizeOld, sizeNew],
                currentDate: now,
                options: StudioCleanupOptions(retentionDays: 0, sizeCapBytes: 90),
                inUseProjectIDs: ["old"]
            ),
            ["size-a"]
        )
    }

    func testTheStorageLimitNeverRemovesTheProjectOpenedLast() {
        let now = Date(timeIntervalSince1970: 1_000)
        let options = StudioCleanupOptions(retentionDays: 0, sizeCapBytes: 50)

        // By itself over the limit: it stays. It would otherwise go the moment its editor closed.
        let only = summary(id: "only", lastOpenedAt: now.addingTimeInterval(-10), isDraft: false, sizeOnDisk: 80)
        XCTAssertEqual(StudioCleanupPolicy.plan(summaries: [only], currentDate: now, options: options), [])

        // With others, they go first, and it stays although what is left is still over the limit.
        let last = summary(id: "last", lastOpenedAt: now.addingTimeInterval(-10), isDraft: false, sizeOnDisk: 80)
        let older = summary(id: "older", lastOpenedAt: now.addingTimeInterval(-30), isDraft: false, sizeOnDisk: 10)
        let oldest = summary(id: "oldest", lastOpenedAt: now.addingTimeInterval(-50), isDraft: false, sizeOnDisk: 10)
        XCTAssertEqual(
            StudioCleanupPolicy.plan(summaries: [last, older, oldest], currentDate: now, options: options),
            ["oldest", "older"]
        )

        // The one opened last and one that is open: neither is the one that goes.
        let open = summary(id: "open", lastOpenedAt: now.addingTimeInterval(-30), isDraft: false, sizeOnDisk: 80)
        let closed = summary(id: "closed", lastOpenedAt: now.addingTimeInterval(-10), isDraft: false, sizeOnDisk: 30)
        XCTAssertEqual(
            StudioCleanupPolicy.plan(summaries: [open, closed], currentDate: now, options: options, inUseProjectIDs: ["open"]),
            []
        )

        // The one opened last is the one that is open, and an older one is closed: the older
        // one goes. What stays is the project opened last, not the last of those that are closed.
        let closedOlder = summary(id: "closed-older", lastOpenedAt: now.addingTimeInterval(-30), isDraft: false, sizeOnDisk: 80)
        let openNewer = summary(id: "open-newer", lastOpenedAt: now.addingTimeInterval(-10), isDraft: false, sizeOnDisk: 30)
        XCTAssertEqual(
            StudioCleanupPolicy.plan(
                summaries: [closedOlder, openNewer],
                currentDate: now,
                options: options,
                inUseProjectIDs: ["open-newer"]
            ),
            ["closed-older"]
        )

        // The age rule is another matter: it takes the one opened last once that is old enough.
        let day: TimeInterval = 24 * 60 * 60
        let later = Date(timeIntervalSince1970: 100 * day)
        let old = summary(id: "old", lastOpenedAt: later.addingTimeInterval(-31 * day), isDraft: false, sizeOnDisk: 80)
        XCTAssertEqual(
            StudioCleanupPolicy.plan(
                summaries: [old],
                currentDate: later,
                options: StudioCleanupOptions(retentionDays: 30, sizeCapBytes: 50)
            ),
            ["old"]
        )
    }

    func testAProjectThatDoesNotSayWhenItWasLastOpenedIsKeptAndNotCounted() {
        let day: TimeInterval = 24 * 60 * 60
        let now = Date(timeIntervalSince1970: 100 * day)
        // A project file without the time reads as the start of 1970: older than any rule
        // allows, and the first in line for the limit.
        let undated = summary(id: "undated", lastOpenedAt: Date(timeIntervalSince1970: 0), isDraft: false, sizeOnDisk: 500)
        let old = summary(id: "old", lastOpenedAt: now.addingTimeInterval(-3 * day), isDraft: false, sizeOnDisk: 40)
        let newer = summary(id: "newer", lastOpenedAt: now.addingTimeInterval(-1 * day), isDraft: false, sizeOnDisk: 60)

        XCTAssertFalse(undated.isRemovableByCleanup)
        XCTAssertEqual(
            StudioCleanupPolicy.plan(
                summaries: [undated, old, newer],
                currentDate: now,
                options: StudioCleanupOptions(retentionDays: 30, sizeCapBytes: 100)
            ),
            []
        )
    }

    func testCleanupKeepsOfflineFlatProjectsAndDeletesOnlyOldUnusedUnfinishedRecordings() throws {
        let oldID = validID
        let youngID = otherID
        let inUseID = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"
        let folderDates = [
            oldID: fixedDate.addingTimeInterval(-(25 * 60 * 60)),
            youngID: fixedDate.addingTimeInterval(-(23 * 60 * 60)),
            inUseID: fixedDate.addingTimeInterval(-(25 * 60 * 60))
        ]
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate }, folderDateProvider: { url in
            folderDates[url.lastPathComponent]
        })
        try FileManager.default.createDirectory(at: directoryURL.appendingPathComponent(oldID), withIntermediateDirectories: true)
        try FileManager.default.createDirectory(at: directoryURL.appendingPathComponent(youngID), withIntermediateDirectories: true)
        try FileManager.default.createDirectory(at: directoryURL.appendingPathComponent(inUseID), withIntermediateDirectories: true)

        let flat = makeProject(id: "bbbbbbbb-cccc-dddd-eeee-ffffffffffff")
        var flatProject = flat
        flatProject.sources.screen.external = true
        flatProject.sources.screen.file = directoryURL.appendingPathComponent("missing.mp4").path
        try writeProject(flatProject, folderID: flatProject.id)

        let deleted = try store.cleanup(inUseProjectIDs: [inUseID])
        XCTAssertEqual(Set(deleted), [oldID])
        XCTAssertEqual(try store.load(id: flatProject.id).sources.screen.file, flatProject.sources.screen.file)
        XCTAssertFalse(FileManager.default.fileExists(atPath: directoryURL.appendingPathComponent(oldID).path))
        XCTAssertTrue(FileManager.default.fileExists(atPath: directoryURL.appendingPathComponent(youngID).path))
        XCTAssertTrue(FileManager.default.fileExists(atPath: directoryURL.appendingPathComponent(inUseID).path))
    }

    func testCleanupWithBothRulesDisabledKeepsUnfinishedRecordings() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate }, folderDateProvider: { _ in
            self.fixedDate.addingTimeInterval(-(25 * 60 * 60))
        })
        let unfinished = directoryURL.appendingPathComponent(validID)
        try FileManager.default.createDirectory(at: unfinished, withIntermediateDirectories: true)

        XCTAssertTrue(try store.cleanup(options: StudioCleanupOptions(retentionDays: 0, sizeCapBytes: 0)).isEmpty)
        XCTAssertTrue(FileManager.default.fileExists(atPath: unfinished.path))
    }

    func testCleanupLeavesAProjectAnEditorOpenedAfterTheListOfThoseInUseWasMade() throws {
        // Two folders that the cleanup would delete. Which rule selects a project makes no
        // difference here: every project that is to go is looked at once more before it does.
        let openedID = validID
        let untouchedID = otherID
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate }, folderDateProvider: { _ in
            self.fixedDate.addingTimeInterval(-(25 * 60 * 60))
        })
        let openedURL = directoryURL.appendingPathComponent(openedID)
        let untouchedURL = directoryURL.appendingPathComponent(untouchedID)
        try FileManager.default.createDirectory(at: openedURL, withIntermediateDirectories: true)
        try FileManager.default.createDirectory(at: untouchedURL, withIntermediateDirectories: true)

        // The list names nothing: it was made before the editor opened the first of the two.
        store.beginUse(id: openedID)
        XCTAssertEqual(try store.cleanup(inUseProjectIDs: []), [untouchedID])
        XCTAssertTrue(FileManager.default.fileExists(atPath: openedURL.path))
        XCTAssertFalse(FileManager.default.fileExists(atPath: untouchedURL.path))

        // Once the editor has closed, the project is the cleanup's to remove again.
        store.endUse(id: openedID)
        XCTAssertEqual(try store.cleanup(inUseProjectIDs: []), [openedID])
        XCTAssertFalse(FileManager.default.fileExists(atPath: openedURL.path))
    }

    func testCleanupChecksLiveExportLeasesEvenAfterTheEditorCloses() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate }, folderDateProvider: { _ in
            self.fixedDate.addingTimeInterval(-(25 * 60 * 60))
        })
        let folder = directoryURL.appendingPathComponent(validID)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        store.beginUse(id: validID)
        try withExtendedLifetime(store.acquireExportLease(id: validID)) { () throws -> Void in
            try withExtendedLifetime(store.acquireExportLease(id: validID)) { () throws -> Void in
                store.endUse(id: validID)
                XCTAssertTrue(try store.cleanup(inUseProjectIDs: []).isEmpty)
            }
            XCTAssertThrowsError(try store.delete(id: validID)) {
                XCTAssertEqual($0 as? StudioLibraryActionError, .inUse)
            }
            XCTAssertTrue(try store.cleanup(inUseProjectIDs: []).isEmpty)
        }
        XCTAssertEqual(try store.cleanup(inUseProjectIDs: []), [validID])
    }

    func testCleanupSizeOrderingTiesAndDisabledRules() {
        let now = Date(timeIntervalSince1970: 1_000)
        let newest = summary(id: "newest", lastOpenedAt: now, isDraft: false, sizeOnDisk: 60)
        let oldestB = summary(id: "b", lastOpenedAt: now.addingTimeInterval(-20), isDraft: false, sizeOnDisk: 40)
        let oldestA = summary(id: "a", lastOpenedAt: now.addingTimeInterval(-20), isDraft: false, sizeOnDisk: 30)

        XCTAssertEqual(
            StudioCleanupPolicy.plan(
                summaries: [newest, oldestB, oldestA],
                currentDate: now,
                options: StudioCleanupOptions(retentionDays: 0, sizeCapBytes: 70)
            ),
            ["a", "b"]
        )
        XCTAssertTrue(
            StudioCleanupPolicy.plan(
                summaries: [summary(id: "old", lastOpenedAt: now.addingTimeInterval(-10_000), isDraft: false)],
                currentDate: now,
                options: StudioCleanupOptions(retentionDays: 0, sizeCapBytes: 0)
            ).isEmpty
        )
    }

    func testTheStorageLimitCountsOnlyWhatCleanupMayRemove() {
        let now = Date(timeIntervalSince1970: 1_000)
        // Each of the four that cleanup never removes is over the limit by itself.
        let draft = summary(id: "draft", lastOpenedAt: now.addingTimeInterval(-90), isDraft: true, sizeOnDisk: 500)
        let pinned = summary(id: "pinned", lastOpenedAt: now.addingTimeInterval(-80), isDraft: false, keepSources: true, sizeOnDisk: 500)
        let flat = summary(id: "flat", lastOpenedAt: now.addingTimeInterval(-70), isDraft: false, isFlat: true, sizeOnDisk: 500)
        let videoGone = summary(id: "video-gone", lastOpenedAt: now.addingTimeInterval(-60), isDraft: false, sizeOnDisk: 500, exportMissing: true)
        let oldest = summary(id: "oldest", lastOpenedAt: now.addingTimeInterval(-30), isDraft: false, sizeOnDisk: 40)
        let middle = summary(id: "middle", lastOpenedAt: now.addingTimeInterval(-20), isDraft: false, sizeOnDisk: 30)
        let newest = summary(id: "newest", lastOpenedAt: now.addingTimeInterval(-10), isDraft: false, sizeOnDisk: 60)
        let options = StudioCleanupOptions(retentionDays: 0, sizeCapBytes: 100)

        XCTAssertEqual(
            StudioCleanupPolicy.plan(summaries: [draft, pinned, flat, videoGone, oldest, newest], currentDate: now, options: options),
            []
        )
        // 130 of removable projects, and 90 without the oldest. The draft's 500 are not in it.
        XCTAssertEqual(
            StudioCleanupPolicy.plan(summaries: [draft, oldest, middle, newest], currentDate: now, options: options),
            ["oldest"]
        )
    }

    func testStorageCountsOnlyCleanupEligibleBytesButIncludesEveryProjectInTheTotal() {
        let listing = StudioProjectListing(summaries: [
            summary(id: "draft", lastOpenedAt: fixedDate, isDraft: true, sizeOnDisk: 100),
            summary(id: "pinned", lastOpenedAt: fixedDate, isDraft: false, keepSources: true, sizeOnDisk: 200),
            summary(id: "flat", lastOpenedAt: fixedDate, isDraft: false, isFlat: true, sizeOnDisk: 300),
            summary(id: "gone", lastOpenedAt: fixedDate, isDraft: false, sizeOnDisk: 400, exportMissing: true),
            summary(id: "undated", lastOpenedAt: Date(timeIntervalSince1970: 0), isDraft: false, sizeOnDisk: 500),
            summary(id: "exported", lastOpenedAt: fixedDate, isDraft: false, sizeOnDisk: 60)
        ], unreadable: [
            StudioUnreadableProject(id: "damaged", createdAt: fixedDate, sizeOnDisk: 700, hasScreenRecording: false)
        ])

        let storage = StudioStorageSummary(listing: listing)
        XCTAssertEqual(storage.projectCount, 7)
        XCTAssertEqual(storage.totalBytes, 2_260)
        XCTAssertEqual(storage.countedBytes, 60)
        XCTAssertEqual(storage.excludedBytes, 2_200)
        XCTAssertTrue(storage.nothingRemovedText(sizeCapBytes: 60).contains("don’t count toward the limit"))
    }

    func testStorageExplainsWhyCleanupCanLeaveMoreThanTheLimit() throws {
        let cap = StudioCleanupOptions().sizeCapBytes
        var project = summary(id: "large", lastOpenedAt: fixedDate, isDraft: true, sizeOnDisk: cap * 2)
        let draft = StudioStorageSummary(listing: .init(summaries: [project]))
        let detail = try XCTUnwrap(draft.limitBreakdown(sizeCapBytes: cap))
        XCTAssertTrue(detail.hasPrefix("0 B toward the limit"))
        XCTAssertTrue(detail.hasSuffix("excluded"))
        XCTAssertTrue(draft.nothingRemovedText(sizeCapBytes: cap).contains("Drafts, pinned projects"))
        XCTAssertEqual(draft.nothingRemovedText(sizeCapBytes: draft.totalBytes), "Nothing to remove.")
        XCTAssertNil(draft.limitBreakdown(sizeCapBytes: 0))
        XCTAssertEqual(draft.nothingRemovedText(sizeCapBytes: 0), "Nothing to remove.")

        project.isDraft = false
        let exported = StudioStorageSummary(listing: .init(summaries: [project]))
        let message = exported.nothingRemovedText(sizeCapBytes: cap)
        XCTAssertTrue(message.contains("most recently opened project"))
        XCTAssertTrue(message.contains("retries failed deletions"))

        let empty = StudioStorageSummary(listing: .init())
        XCTAssertEqual(empty.storageText, "No projects")
        XCTAssertNil(empty.limitBreakdown(sizeCapBytes: cap))
    }

    func testAnExportedProjectWhoseVideosAreAllGoneIsKeptAsADraftIs() {
        let now = Date(timeIntervalSince1970: 100 * 24 * 60 * 60)
        let videoGone = summary(
            id: "video-gone",
            lastOpenedAt: now.addingTimeInterval(-90 * 24 * 60 * 60),
            isDraft: false,
            sizeOnDisk: 500,
            exportMissing: true
        )

        XCTAssertFalse(videoGone.isRemovableByCleanup)
        XCTAssertEqual(
            StudioCleanupPolicy.plan(
                summaries: [videoGone],
                currentDate: now,
                options: StudioCleanupOptions(retentionDays: 30, sizeCapBytes: 1)
            ),
            []
        )
    }

    func testASummarySaysWhenEveryExportedVideoIsGoneAndCleanupThenKeepsTheProject() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        _ = try store.completeRecording(id: validID, request: creationRequest(camera: nil))
        let firstURL = directoryURL.appendingPathComponent("First.mp4")
        let secondURL = directoryURL.appendingPathComponent("Second.mp4")
        XCTAssertTrue(FileManager.default.createFile(atPath: firstURL.path, contents: Data([1])))
        XCTAssertTrue(FileManager.default.createFile(atPath: secondURL.path, contents: Data([2])))

        var summary = try XCTUnwrap(store.listSummaries().first)
        XCTAssertTrue(summary.isDraft)
        XCTAssertFalse(summary.exportMissing)
        XCTAssertFalse(summary.isRemovableByCleanup)

        _ = try store.recordExport(id: validID, path: firstURL.path)
        _ = try store.recordExport(id: validID, path: secondURL.path)
        var project = try store.load(id: validID)
        project.lastOpenedAt = fixedDate.addingTimeInterval(-90 * 24 * 60 * 60)
        _ = try store.save(project)
        summary = try XCTUnwrap(store.listSummaries().first)
        XCTAssertFalse(summary.isDraft)
        XCTAssertFalse(summary.exportMissing)
        XCTAssertTrue(summary.isRemovableByCleanup)

        // One of the two videos is enough for the recording to exist outside the project.
        try FileManager.default.removeItem(at: firstURL)
        summary = try XCTUnwrap(store.listSummaries().first)
        XCTAssertFalse(summary.exportMissing)

        try FileManager.default.removeItem(at: secondURL)
        summary = try XCTUnwrap(store.listSummaries().first)
        XCTAssertFalse(summary.isDraft)
        XCTAssertTrue(summary.exportMissing)
        XCTAssertFalse(summary.isRemovableByCleanup)

        // Nothing was written down: the project still names both, and is found by either.
        XCTAssertEqual(try store.load(id: validID).exports.count, 2)
        XCTAssertEqual(try store.findProjectID(exportedPath: firstURL.path), validID)

        // It is the one copy of the recording now, so cleanup keeps it, whatever the rules.
        let rules = StudioCleanupOptions(retentionDays: 30, sizeCapBytes: 1)
        XCTAssertEqual(try store.cleanup(options: rules), [])
        XCTAssertTrue(store.exists(id: validID))

        // Back where it was saved, from the Trash or with the disk it is on.
        XCTAssertTrue(FileManager.default.createFile(atPath: secondURL.path, contents: Data([2])))
        XCTAssertEqual(try store.cleanup(options: rules), [validID])
    }

    func testAnExportSaysHowLargeItsVideoIsAndAFileOfAnotherSizeIsNotThatVideo() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        _ = try store.completeRecording(id: validID, request: creationRequest(camera: nil))
        let videoURL = directoryURL.appendingPathComponent("Reused.mp4")
        XCTAssertTrue(FileManager.default.createFile(atPath: videoURL.path, contents: Data([7, 8, 9])))
        _ = try store.recordExport(id: validID, path: videoURL.path)
        var project = try store.load(id: validID)
        XCTAssertEqual(project.exports.map(\.bytes), [3])
        project.lastOpenedAt = fixedDate.addingTimeInterval(-90 * 24 * 60 * 60)
        _ = try store.save(project)
        let rules = StudioCleanupOptions(retentionDays: 30, sizeCapBytes: 0)
        var summary = try XCTUnwrap(store.listSummaries().first)
        XCTAssertFalse(summary.exportMissing)
        XCTAssertTrue(summary.isRemovableByCleanup)

        // The video was deleted, and another recording was saved under its name.
        try Data([1, 2, 3, 4, 5]).write(to: videoURL)
        summary = try XCTUnwrap(store.listSummaries().first)
        XCTAssertTrue(summary.exportMissing)
        XCTAssertFalse(summary.isRemovableByCleanup)
        XCTAssertEqual(try store.cleanup(options: rules), [])
        XCTAssertTrue(store.exists(id: validID))

        // A shorter file is no more the project's video than a longer one: a copy that was cut
        // short, or an empty file left where the video was.
        try Data([7, 8]).write(to: videoURL)
        XCTAssertTrue(try XCTUnwrap(store.listSummaries().first).exportMissing)
        try Data().write(to: videoURL)
        XCTAssertTrue(try XCTUnwrap(store.listSummaries().first).exportMissing)
        XCTAssertEqual(try store.cleanup(options: rules), [])

        // The link from a video to its project goes by the path alone.
        XCTAssertEqual(try store.findProjectID(exportedPath: videoURL.path), validID)

        // The project's own video again.
        try Data([7, 8, 9]).write(to: videoURL)
        summary = try XCTUnwrap(store.listSummaries().first)
        XCTAssertFalse(summary.exportMissing)
        XCTAssertEqual(try store.cleanup(options: rules), [validID])
    }

    func testAnExportWhoseSizeIsNotOneOrMoreGoesByThePathAloneAndAFolderIsNotTheVideo() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        _ = try store.completeRecording(id: validID, request: creationRequest(camera: nil))
        let videoURL = directoryURL.appendingPathComponent("Odd Size.mp4")
        XCTAssertTrue(FileManager.default.createFile(atPath: videoURL.path, contents: Data([7, 8, 9])))
        _ = try store.recordExport(id: validID, path: videoURL.path)
        let projectURL = directoryURL.appendingPathComponent(validID).appendingPathComponent("project.json")

        // Not the three bytes that were exported.
        try Data([1, 2, 3, 4, 5]).write(to: videoURL)
        XCTAssertTrue(try XCTUnwrap(store.listSummaries().first).exportMissing)

        // A size of nothing, or of less, says nothing about the video.
        for bytes in [0, -3] {
            try setExportBytes(bytes, in: projectURL)
            XCTAssertEqual(try store.load(id: validID).exports.map(\.bytes), [Int64(bytes)])
            XCTAssertFalse(try XCTUnwrap(store.listSummaries().first).exportMissing, "bytes \(bytes)")
        }

        // A folder that has taken the video's name is not the video, with a size or without.
        try FileManager.default.removeItem(at: videoURL)
        try FileManager.default.createDirectory(at: videoURL, withIntermediateDirectories: false)
        XCTAssertTrue(try XCTUnwrap(store.listSummaries().first).exportMissing)
        try setExportBytes(nil, in: projectURL)
        XCTAssertEqual(try store.load(id: validID).exports.map(\.bytes), [nil])
        XCTAssertTrue(try XCTUnwrap(store.listSummaries().first).exportMissing)
    }

    /// Writes the size of a project's first export into its file, or takes it out.
    private func setExportBytes(_ bytes: Int?, in projectURL: URL) throws {
        var object = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: projectURL)) as? [String: Any])
        var exports = try XCTUnwrap(object["exports"] as? [[String: Any]])
        if let bytes {
            exports[0]["bytes"] = bytes
        } else {
            exports[0].removeValue(forKey: "bytes")
        }
        object["exports"] = exports
        try JSONSerialization.data(withJSONObject: object).write(to: projectURL)
    }

    func testAnExportWithoutASizeGoesByThePathAloneAndMovingAVideoKeepsItsSize() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        _ = try store.completeRecording(id: validID, request: creationRequest(camera: nil))
        let videoURL = directoryURL.appendingPathComponent("No Size.mp4")
        let projectURL = directoryURL.appendingPathComponent(validID).appendingPathComponent("project.json")

        // No file is there yet, so no size is written: what a project from before sizes were
        // written has. It is left out of the file.
        _ = try store.recordExport(id: validID, path: videoURL.path)
        XCTAssertEqual(try store.load(id: validID).exports.map(\.bytes), [nil])
        XCTAssertFalse(try String(contentsOf: projectURL, encoding: .utf8).contains("\"bytes\""))
        XCTAssertTrue(try XCTUnwrap(store.listSummaries().first).exportMissing)

        XCTAssertTrue(FileManager.default.createFile(atPath: videoURL.path, contents: Data([1])))
        XCTAssertFalse(try XCTUnwrap(store.listSummaries().first).exportMissing)
        try Data([1, 2, 3, 4]).write(to: videoURL)
        XCTAssertFalse(try XCTUnwrap(store.listSummaries().first).exportMissing)

        // Exported again, the entry says how large the video is, and goes on saying it when the
        // video is moved.
        _ = try store.recordExport(id: validID, path: videoURL.path)
        XCTAssertEqual(try store.load(id: validID).exports.map(\.bytes), [4])
        XCTAssertTrue(try String(contentsOf: projectURL, encoding: .utf8).contains("\"bytes\""))
        let movedURL = directoryURL.appendingPathComponent("Moved.mp4")
        try FileManager.default.moveItem(at: videoURL, to: movedURL)
        XCTAssertTrue(try store.updateExportPath(from: videoURL.path, to: movedURL.path))
        XCTAssertEqual(try store.load(id: validID).exports.map(\.bytes), [4])
        XCTAssertFalse(try XCTUnwrap(store.listSummaries().first).exportMissing)
    }

    func testAProjectFileWithoutItsLastOpenedTimeIsNotRemovableUntilItIsOpened() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        _ = try store.completeRecording(id: validID, request: creationRequest(camera: nil))
        let videoURL = directoryURL.appendingPathComponent("Undated.mp4")
        XCTAssertTrue(FileManager.default.createFile(atPath: videoURL.path, contents: Data([1])))
        _ = try store.recordExport(id: validID, path: videoURL.path)
        XCTAssertTrue(try XCTUnwrap(store.listSummaries().first).isRemovableByCleanup)

        // The time is taken out of the file, as a damaged or a hand-made one might be without it.
        let projectURL = directoryURL.appendingPathComponent(validID).appendingPathComponent("project.json")
        var object = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: projectURL)) as? [String: Any])
        XCTAssertNotNil(object.removeValue(forKey: "lastOpenedAt"))
        try JSONSerialization.data(withJSONObject: object).write(to: projectURL)

        let summary = try XCTUnwrap(store.listSummaries().first)
        XCTAssertEqual(summary.lastOpenedAt, Date(timeIntervalSince1970: 0))
        XCTAssertFalse(summary.exportMissing)
        XCTAssertFalse(summary.isRemovableByCleanup)

        // Opening it writes the time, and it is a project like any other from then on.
        _ = try store.markOpened(id: validID)
        XCTAssertTrue(try XCTUnwrap(store.listSummaries().first).isRemovableByCleanup)
    }

    func testTheStorageLimitLeavesTheProjectOpenedLastHoweverLargeItIs() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        let paths = try store.beginRecording()
        _ = try store.completeRecording(id: paths.id, request: creationRequest(camera: nil))
        try Data(count: 400_000).write(to: paths.screenURL)
        let videoURL = directoryURL.appendingPathComponent("Large.mp4")
        XCTAssertTrue(FileManager.default.createFile(atPath: videoURL.path, contents: Data([7, 8, 9])))
        _ = try store.recordExport(id: paths.id, path: videoURL.path)
        XCTAssertTrue(try XCTUnwrap(store.listSummaries().first).isRemovableByCleanup)

        // What the cleanup that follows its editor closing would have taken.
        XCTAssertEqual(try store.cleanup(options: StudioCleanupOptions(retentionDays: 0, sizeCapBytes: 250_000)), [])
        XCTAssertTrue(store.exists(id: paths.id))
    }

    func testTheStorageLimitLeavesExportedProjectsAloneWhenOnlyDraftsAreOverIt() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        let rules = StudioCleanupOptions(retentionDays: 0, sizeCapBytes: 250_000)

        func recordProject(bytes: Int) throws -> String {
            let paths = try store.beginRecording()
            _ = try store.completeRecording(id: paths.id, request: self.creationRequest(camera: nil))
            try Data(count: bytes).write(to: paths.screenURL)
            return paths.id
        }

        func exportProject(_ id: String, name: String, secondsSinceOpened: TimeInterval) throws {
            let videoURL = self.directoryURL.appendingPathComponent("\(name).mp4")
            XCTAssertTrue(FileManager.default.createFile(atPath: videoURL.path, contents: Data([7, 8, 9])))
            _ = try store.recordExport(id: id, path: videoURL.path)
            var project = try store.load(id: id)
            project.lastOpenedAt = self.fixedDate.addingTimeInterval(-secondsSinceOpened)
            _ = try store.save(project)
        }

        // The draft alone is over the limit, and so is the pinned project.
        let draft = try recordProject(bytes: 400_000)
        let pinned = try recordProject(bytes: 400_000)
        try exportProject(pinned, name: "pinned", secondsSinceOpened: 900)
        try store.setKeepSources(id: pinned, keepSources: true)
        let oldest = try recordProject(bytes: 100_000)
        try exportProject(oldest, name: "oldest", secondsSinceOpened: 300)
        let newer = try recordProject(bytes: 100_000)
        try exportProject(newer, name: "newer", secondsSinceOpened: 200)

        // Two exported projects of 100,000 bytes are under 250,000. Counting everything, as the
        // limit once did, both would go.
        XCTAssertEqual(try store.cleanup(options: rules), [])

        let newest = try recordProject(bytes: 100_000)
        try exportProject(newest, name: "newest", secondsSinceOpened: 100)

        // Three are over it, and the one opened longest ago goes.
        XCTAssertEqual(try store.cleanup(options: rules), [oldest])
        XCTAssertTrue(store.exists(id: draft))
        XCTAssertTrue(store.exists(id: pinned))
        XCTAssertTrue(store.exists(id: newer))
        XCTAssertTrue(store.exists(id: newest))
    }

    func testKeepingAProjectPinsItAndChangesNothingElse() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        _ = try store.completeRecording(id: validID, request: creationRequest(camera: nil))
        let exportURL = directoryURL.appendingPathComponent("out.mp4")
        XCTAssertTrue(FileManager.default.createFile(atPath: exportURL.path, contents: Data([7, 8, 9])))
        _ = try store.recordExport(id: validID, path: exportURL.path)
        var project = try store.load(id: validID)
        project.lastOpenedAt = fixedDate.addingTimeInterval(-90 * 24 * 60 * 60)
        _ = try store.save(project)
        let before = try store.load(id: validID)

        let laterDate = fixedDate.addingTimeInterval(300)
        let laterStore = StudioProjectStore(rootURL: directoryURL, now: { laterDate })
        let pinned = try laterStore.setKeepSources(id: validID, keepSources: true)

        var expected = before
        expected.keepSources = true
        XCTAssertTrue(pinned.keepSources)
        XCTAssertEqual(pinned.modifiedAt, before.modifiedAt)
        XCTAssertEqual(pinned.lastOpenedAt, before.lastOpenedAt)
        XCTAssertEqual(try laterStore.load(id: validID), expected)
        XCTAssertEqual(try laterStore.listSummaries().map(\.keepSources), [true])
        XCTAssertEqual(try laterStore.cleanup(), [])

        XCTAssertFalse(try laterStore.setKeepSources(id: validID, keepSources: false).keepSources)
        XCTAssertEqual(try laterStore.cleanup(), [validID])
        XCTAssertThrowsError(try laterStore.setKeepSources(id: validID, keepSources: true))
        XCTAssertFalse(laterStore.exists(id: validID))
    }

    func testTheScreenRecordingOfAProjectIsFoundInItsOwnFolder() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        let paths = try store.beginRecording()
        var project = try store.completeRecording(id: paths.id, request: creationRequest(camera: nil))

        // Not written yet, as after a recording that failed before its first frame.
        XCTAssertNil(store.screenRecordingURL(id: paths.id))

        try Data([1, 2, 3]).write(to: paths.screenURL)
        XCTAssertEqual(store.screenRecordingURL(id: paths.id)?.path, paths.screenURL.path)

        // The project says which file it is.
        let renamedURL = paths.projectDirectory.appendingPathComponent("take-two.mp4")
        try FileManager.default.moveItem(at: paths.screenURL, to: renamedURL)
        project.sources.screen.file = "take-two.mp4"
        _ = try store.save(project)
        XCTAssertEqual(store.screenRecordingURL(id: paths.id)?.path, renamedURL.path)

        // A project that cannot be read is looked for under the name every recording gets.
        try Data("{".utf8).write(to: paths.projectJSONURL)
        XCTAssertThrowsError(try store.load(id: paths.id))
        XCTAssertNil(store.screenRecordingURL(id: paths.id))
        try FileManager.default.moveItem(at: renamedURL, to: paths.screenURL)
        XCTAssertEqual(store.screenRecordingURL(id: paths.id)?.path, paths.screenURL.path)

        try store.delete(id: paths.id)
        XCTAssertNil(store.screenRecordingURL(id: paths.id))
        XCTAssertNil(store.screenRecordingURL(id: "../\(validID)"))

        // A project around a video kept elsewhere has nothing of its own to save.
        let flatVideo = directoryURL.appendingPathComponent("external.mp4")
        XCTAssertTrue(FileManager.default.createFile(atPath: flatVideo.path, contents: Data([1])))
        let flat = try store.getOrCreateFlatProject(request: flatRequest(videoURL: flatVideo))
        XCTAssertNil(store.screenRecordingURL(id: flat.id))
    }

    @MainActor
    func testProjectsThatCannotBeReadAreDiscoverableAndDeletableThroughAutomationListing() throws {
        let damagedID = validID
        let newerID = otherID
        let folderDates = [
            damagedID: Date(timeIntervalSince1970: 100),
            newerID: Date(timeIntervalSince1970: 200)
        ]
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate }, folderDateProvider: { url in
            folderDates[url.lastPathComponent]
        })
        let readable = try store.beginRecording()
        _ = try store.completeRecording(id: readable.id, request: creationRequest(camera: nil))
        let unfinished = try store.beginRecording()

        let damagedURL = directoryURL.appendingPathComponent(damagedID, isDirectory: true)
        let newerURL = directoryURL.appendingPathComponent(newerID, isDirectory: true)
        try FileManager.default.createDirectory(at: damagedURL, withIntermediateDirectories: true)
        try FileManager.default.createDirectory(at: newerURL, withIntermediateDirectories: true)
        try Data("{".utf8).write(to: damagedURL.appendingPathComponent("project.json"))
        try Data(count: 1_000).write(to: damagedURL.appendingPathComponent("screen.mp4"))
        try Data("{ \"schemaVersion\": 99 }".utf8).write(to: newerURL.appendingPathComponent("project.json"))

        let listing = try store.listLibraryProjects()
        let unreadable = listing.unreadable

        XCTAssertEqual(listing.summaries.map(\.id), [readable.id])
        XCTAssertEqual(try store.listSummaries(), listing.summaries)
        XCTAssertEqual(try store.listUnreadableProjects(), unreadable)
        XCTAssertEqual(try store.storageSummary(), StudioStorageSummary(listing: listing))
        XCTAssertEqual(unreadable.map(\.id), [damagedID, newerID])
        XCTAssertFalse(unreadable.map(\.id).contains(unfinished.id))
        XCTAssertEqual(unreadable.map(\.hasScreenRecording), [true, false])
        XCTAssertEqual(unreadable.map(\.createdAt), [Date(timeIntervalSince1970: 100), Date(timeIntervalSince1970: 200)])
        XCTAssertGreaterThanOrEqual(unreadable[0].sizeOnDisk, 1_000)

        let automationResult = AutomationCommandRouter.studioProjectListResult(from: listing, limit: 100)
        let automationProjects = try XCTUnwrap(automationResult["projects"] as? [[String: Any]])
        let discoveredDamaged = try XCTUnwrap(automationProjects.first { $0["projectId"] as? String == damagedID })
        XCTAssertEqual(discoveredDamaged["isReadable"] as? Bool, false)
        XCTAssertEqual(discoveredDamaged["name"] as? String, "Unreadable project")
        let discoveredReadable = try XCTUnwrap(automationProjects.first { $0["projectId"] as? String == readable.id })
        XCTAssertEqual(discoveredReadable["isReadable"] as? Bool, true)

        // Cleanup still leaves them alone, whatever the rules.
        XCTAssertEqual(try store.cleanup(options: StudioCleanupOptions(retentionDays: 1, sizeCapBytes: 1)), [])
        XCTAssertEqual(try store.listUnreadableProjects().count, 2)

        // The way out, and the way to be rid of it.
        XCTAssertEqual(store.screenRecordingURL(id: damagedID)?.lastPathComponent, "screen.mp4")
        try store.delete(id: try XCTUnwrap(discoveredDamaged["projectId"] as? String))
        XCTAssertEqual(try store.listUnreadableProjects().map(\.id), [newerID])
        try Data("{".utf8).write(to: readable.projectJSONURL)
        let changed = try store.listLibraryProjects()
        XCTAssertTrue(changed.summaries.isEmpty)
        XCTAssertEqual(Set(changed.unreadable.map(\.id)), [newerID, readable.id])
    }

    @MainActor
    func testLibraryRefreshCoalescesChangesAndNeverPublishesTheSupersededListing() async {
        let first = expectation(description: "Initial listing")
        let next = expectation(description: "Follow-up listing")
        var finish: CheckedContinuation<StudioProjectListing, Never>?
        var reads = 0
        let library = StudioLibraryProjects {
            reads += 1
            guard reads <= 2 else { return StudioProjectListing() }
            return await withCheckedContinuation { continuation in
                finish = continuation
                (reads == 1 ? first : next).fulfill()
            }
        }
        var result = StudioProjectListing(unreadable: [
            StudioUnreadableProject(id: validID, createdAt: fixedDate, sizeOnDisk: 9, hasScreenRecording: true)
        ])

        let task = library.refresh()
        await fulfillment(of: [first], timeout: 2)
        for _ in 0..<10 { library.refresh() }
        XCTAssertEqual(reads, 1)
        finish?.resume(returning: result)
        finish = nil
        await fulfillment(of: [next], timeout: 2)
        XCTAssertTrue(library.isLoading)
        XCTAssertEqual(library.listing, StudioProjectListing())
        // Incidental requests while the replacement scan is running share its result.
        library.refresh(invalidate: false)
        result.unreadable[0].id = otherID
        finish?.resume(returning: result)
        await task?.value
        XCTAssertEqual(library.listing, result)
        XCTAssertEqual(reads, 2)
        XCTAssertFalse(library.isLoading)
    }

    func testSavingAScreenRecordingCopiesItAndNeverReplacesAFile() throws {
        let store = StudioProjectStore(
            rootURL: directoryURL.appendingPathComponent("Projects", isDirectory: true),
            now: { self.fixedDate }
        )
        let videosURL = directoryURL.appendingPathComponent("Videos", isDirectory: true)
        let paths = try store.beginRecording()
        _ = try store.completeRecording(id: paths.id, request: creationRequest(camera: nil))
        let recording = Data((0..<5_000).map { UInt8($0 % 251) })
        try recording.write(to: paths.screenURL)
        let firstURL = videosURL.appendingPathComponent("Clip.mp4")
        let secondURL = videosURL.appendingPathComponent("Clip 2.mp4")

        // The name is free: the copy gets it, and the project is as it was.
        var asked = 0
        let saved = try StudioScreenRecording.save(store: store, id: paths.id) { ext in
            XCTAssertEqual(ext, "mp4")
            asked += 1
            return firstURL
        }
        XCTAssertEqual(saved, firstURL)
        XCTAssertEqual(asked, 1)
        XCTAssertEqual(try Data(contentsOf: firstURL), recording)
        XCTAssertEqual(try Data(contentsOf: paths.screenURL), recording)
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: videosURL.path), ["Clip.mp4"])
        XCTAssertEqual(try store.listSummaries().map(\.isDraft), [true])
        XCTAssertNil(try store.findProjectID(exportedPath: firstURL.path))

        // The name is taken: what has it keeps it, and the copy gets the next name.
        try Data([42]).write(to: firstURL)
        asked = 0
        let savedAgain = try StudioScreenRecording.save(store: store, id: paths.id) { _ in
            asked += 1
            return asked == 1 ? firstURL : secondURL
        }
        XCTAssertEqual(savedAgain, secondURL)
        XCTAssertEqual(asked, 2)
        XCTAssertEqual(try Data(contentsOf: firstURL), Data([42]))
        XCTAssertEqual(try Data(contentsOf: secondURL), recording)

        // No name is free: nothing is replaced and nothing is left behind.
        asked = 0
        XCTAssertThrowsError(try StudioScreenRecording.save(store: store, id: paths.id, makeOutputURL: { _ in
            asked += 1
            return firstURL
        })) { error in
            XCTAssertEqual(error as? StudioScreenRecording.SaveError, .noFreeName("Clip.mp4"))
        }
        XCTAssertEqual(asked, StudioScreenRecording.attempts)
        XCTAssertEqual(try Data(contentsOf: firstURL), Data([42]))
        XCTAssertEqual(
            try FileManager.default.contentsOfDirectory(atPath: videosURL.path).sorted(),
            ["Clip 2.mp4", "Clip.mp4"]
        )
    }

    func testMOVRecoveryPreservesExtensionAndRejectsAmbiguousOrUnsafeFallbacks() throws {
        let store = StudioProjectStore(rootURL: directoryURL)
        let source = directoryURL.appendingPathComponent("source.MOV")
        try Data([42]).write(to: source)
        var request = flatRequest(videoURL: source)
        request.copyVideo = true
        let project = try store.getOrCreateFlatProject(request: request)
        let paths = try store.paths(for: project)
        let mp4 = paths.projectDirectory.appendingPathComponent("screen.mp4")
        try Data([1]).write(to: mp4)
        // Readable metadata is authoritative, even with both names present.
        XCTAssertEqual(store.screenRecordingURL(id: project.id), paths.screenURL)
        try Data("{".utf8).write(to: paths.projectJSONURL)
        XCTAssertNil(store.screenRecordingURL(id: project.id))
        XCTAssertEqual(try store.listUnreadableProjects().map(\.hasScreenRecording), [false])
        try FileManager.default.removeItem(at: mp4)
        XCTAssertEqual(try store.listUnreadableProjects().map(\.hasScreenRecording), [true])
        let saved = try StudioScreenRecording.save(store: store, id: project.id) { ext in
            self.directoryURL.appendingPathComponent("recovered").appendingPathExtension(ext)
        }
        XCTAssertEqual(saved.lastPathComponent, "recovered.mov")
        XCTAssertEqual(try Data(contentsOf: saved), Data([42]))

        try FileManager.default.removeItem(at: paths.screenURL)
        try FileManager.default.createSymbolicLink(at: paths.screenURL, withDestinationURL: source)
        try FileManager.default.createDirectory(at: mp4, withIntermediateDirectories: false)
        XCTAssertNil(store.screenRecordingURL(id: project.id))
        XCTAssertEqual(try store.listUnreadableProjects().map(\.hasScreenRecording), [false])
    }

    func testASavedScreenRecordingIsDatedWhenItWasSaved() throws {
        let store = StudioProjectStore(
            rootURL: directoryURL.appendingPathComponent("Projects", isDirectory: true),
            now: { self.fixedDate }
        )
        let paths = try store.beginRecording()
        _ = try store.completeRecording(id: paths.id, request: creationRequest(camera: nil))
        try Data(count: 2_000).write(to: paths.screenURL)
        // Recorded long ago: a copy carries these dates with it.
        let recordedAt = Date(timeIntervalSince1970: 1_000_000)
        try FileManager.default.setAttributes(
            [.creationDate: recordedAt, .modificationDate: recordedAt],
            ofItemAtPath: paths.screenURL.path
        )
        let outputURL = directoryURL.appendingPathComponent("Videos", isDirectory: true).appendingPathComponent("Clip.mp4")

        let before = Date()
        let saved = try StudioScreenRecording.save(store: store, id: paths.id) { _ in outputURL }

        // The Clips Library goes by the day a file was made, to sort and to archive.
        let values = try saved.resourceValues(forKeys: [.creationDateKey, .contentModificationDateKey])
        let created = try XCTUnwrap(values.creationDate)
        let modified = try XCTUnwrap(values.contentModificationDate)
        XCTAssertGreaterThan(created.timeIntervalSince(before), -5)
        XCTAssertGreaterThan(modified.timeIntervalSince(before), -5)
        // The recording in the project is as old as it was.
        let source = try paths.screenURL.resourceValues(forKeys: [.contentModificationDateKey])
        XCTAssertEqual(source.contentModificationDate, recordedAt)
    }

    func testSavingAScreenRecordingSaysSoWhenThereIsNone() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        _ = try store.completeRecording(id: validID, request: creationRequest(camera: nil))
        let outputURL = directoryURL.appendingPathComponent("Videos", isDirectory: true).appendingPathComponent("Clip.mp4")
        var asked = 0

        XCTAssertThrowsError(try StudioScreenRecording.save(store: store, id: validID, makeOutputURL: { _ in
            asked += 1
            return outputURL
        })) { error in
            XCTAssertEqual(error as? StudioScreenRecording.SaveError, .nothingToSave)
            XCTAssertEqual(error.localizedDescription, "This project has no screen recording to save.")
        }
        XCTAssertEqual(asked, 0)
        XCTAssertFalse(FileManager.default.fileExists(atPath: outputURL.deletingLastPathComponent().path))
    }

    func testNewProjectTakesEverySectionOfTheDefaultStyle() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        var style = StudioStyle()
        style.canvas.aspect = .square
        style.canvas.padding = 0.2
        style.canvas.background = .init(style: .solid, primary: "#000000", secondary: nil, gradientDirectionDegrees: 45)
        style.canvas.markDefaults.arrow = .init(fill: "#FF0000")
        style.screen = .init(cornerRadius: 0.08, shadow: 0.1)
        style.camera.shape = .rectangle
        style.camera.mirror = false
        style.camera.shadow = 0.2
        style.clicks.color = "#00FF00"
        style.captions.position = .top
        let project = try store.completeRecording(id: validID, request: creationRequest(style: style))

        XCTAssertEqual(project.canvas.aspect, .square)
        XCTAssertEqual(project.canvas.size, .fullHD)
        XCTAssertEqual(project.canvas.padding, 0.2)
        XCTAssertEqual(project.canvas.background.style, .solid)
        XCTAssertNil(project.canvas.background.preset)
        XCTAssertNil(project.canvas.background.image)
        XCTAssertEqual(project.canvas.markDefaults.arrow.fill, "#FF0000")
        XCTAssertEqual(project.screen.cornerRadius, 0.08)
        XCTAssertEqual(project.screen.shadow, 0.1)
        XCTAssertNil(project.screen.crop)
        XCTAssertEqual(project.camera.shape, .rectangle)
        XCTAssertFalse(project.camera.mirror)
        XCTAssertNil(project.camera.crop)
        XCTAssertTrue(project.overlays.clicks.enabled, "the recording decides whether clicks show")
        XCTAssertEqual(project.overlays.clicks.color, "#00FF00")
        XCTAssertEqual(project.overlays.captions.position, .top)
    }

    func testNewProjectWithoutAStyleKeepsTheBuiltInLookAndTheRequestsClicks() throws {
        let store = StudioProjectStore(rootURL: directoryURL, now: { self.fixedDate })
        let project = try store.completeRecording(id: validID, request: creationRequest())

        var expected = StudioStyle.builtIn
        expected.clicks.color = "#FF0000"
        XCTAssertEqual(StudioStyle.snapshot(of: project).clicks.color, "#FF0000")
        XCTAssertEqual(StudioStyle.snapshot(of: project).canvas, expected.canvas)
        XCTAssertEqual(StudioStyle.snapshot(of: project).screen, expected.screen)
        XCTAssertEqual(StudioStyle.snapshot(of: project).camera, expected.camera)
    }

    func testGenericNullAndMissingGuardForProjectsAndEvents() throws {
        let projectData = try StudioJSON.makeEncoder().encode(fullyPopulatedProject())
        let eventData = try StudioJSON.makeEncoder().encode(StudioEvents())

        try assertNullAndMissingDefaults(ProjectDocument.self, data: projectData, requiredPaths: [
            "id",
            "sources.screen.width",
            "sources.screen.height",
            "sources.screen.duration",
            "sources.camera.width",
            "sources.camera.height",
            "sources.camera.duration"
        ], explicitNullSurvives: [
            "canvas.background.preset",
            "canvas.background.secondary"
        ])
        try assertNullAndMissingDefaults(EventDocument.self, data: eventData, requiredPaths: [], explicitNullSurvives: [])
    }

    func testTimelineUpgradePreservesV1AsNativeSingleClipAndMapsClipTimes() throws {
        let legacy = try decodeProject("""
        {
          "schemaVersion": 1,
          "id": "\(validID)",
          "name": "Original",
          "sources": {
            "screen": { "file": "screen.mp4", "width": 1920, "height": 1080, "duration": 10 },
            "camera": { "file": "camera.mp4", "width": 640, "height": 480, "duration": 10 },
            "events": "events.json"
          },
          "edits": { "trimStart": 1, "trimEnd": 9, "cuts": [{ "start": 4, "end": 5 }], "speed": [{ "start": 6, "end": 8, "rate": 2 }] },
          "scenes": [{ "start": 0, "layout": "bubble" }]
        }
        """)

        let upgraded = StudioTimelineEditing.timelineProject(from: legacy)
        XCTAssertEqual(legacy.schemaVersion, 1)
        XCTAssertNil(legacy.mediaSources)
        XCTAssertEqual(upgraded.schemaVersion, 2)
        XCTAssertEqual(upgraded.mediaSources?.first?.kind, .nativeRecording)
        XCTAssertEqual(upgraded.mediaSources?.first?.sources.camera, legacy.sources.camera)
        XCTAssertEqual(upgraded.mediaSources?.first?.sources.events, "events.json")
        let clip = try XCTUnwrap(upgraded.timeline?.clips.first)
        XCTAssertEqual(clip.scenes, legacy.scenes)
        XCTAssertEqual(clip.edits, legacy.edits)

        let map = try StudioTimelineMap(
            timeline: try XCTUnwrap(upgraded.timeline),
            sources: try XCTUnwrap(upgraded.mediaSources)
        )
        XCTAssertEqual(map.duration, 6, accuracy: 1e-6)
        XCTAssertEqual(map.sourcePosition(atProjectTime: 4)?.sourceTime ?? -1, 6, accuracy: 1e-6)
        XCTAssertEqual(map.projectTime(clipID: clip.id, sourceTime: 7) ?? -1, 4.5, accuracy: 1e-6)

        let restored = try decodeProject(String(decoding: StudioJSON.makeEncoder().encode(upgraded), as: UTF8.self))
        XCTAssertEqual(restored.timeline, upgraded.timeline)
        XCTAssertEqual(restored.mediaSources, upgraded.mediaSources)
    }

    func testTimelineSplitAndReorderKeepPerClipLayerData() throws {
        let project = StudioTimelineEditing.timelineProject(from: try decodeProject("""
        {
          "schemaVersion": 1,
          "id": "\(validID)",
          "sources": { "screen": { "width": 1920, "height": 1080, "duration": 10 } },
          "scenes": [{ "start": 0, "layout": "screen" }]
        }
        """))
        let original = try XCTUnwrap(project.timeline)
        let clipID = try XCTUnwrap(original.clips.first?.id)
        let split = try XCTUnwrap(StudioTimelineEditing.splitClip(id: clipID, at: 5, in: original))
        XCTAssertEqual(split.clips.count, 2)
        XCTAssertEqual(split.clips.map(\.sourceStart), [0, 5])
        XCTAssertEqual(split.clips.map(\.sourceEnd), [5, 10])
        XCTAssertEqual(split.clips[0].scenes, split.clips[1].scenes)
        XCTAssertNotEqual(split.clips[0].id, split.clips[1].id)

        let trimmed = try XCTUnwrap(StudioTimelineEditing.trimClip(id: clipID, toStart: 2, end: 8, in: original))
        XCTAssertEqual(trimmed.clips[0].sourceStart, 2)
        XCTAssertEqual(trimmed.clips[0].sourceEnd, 8)

        let moved = try XCTUnwrap(StudioTimelineEditing.moveClip(id: split.clips[0].id, to: 1, in: split))
        XCTAssertEqual(moved.clips.map(\.id), split.clips.reversed().map(\.id))
        XCTAssertEqual(StudioTimelineEditing.removeClip(id: moved.clips[0].id, from: moved)?.clips.count, 1)
    }

    func testTimelineInsertionWithinSpeedEditIsOnePersistableSplitAndBoundaryInsertionIsNotASplit() throws {
        var project = StudioTimelineEditing.timelineProject(from: try decodeProject("""
        {"id":"\(validID)","sources":{"screen":{"width":1920,"height":1080,"duration":10}},
         "edits":{"cuts":[{"start":2,"end":4}],"speed":[{"start":4,"end":8,"rate":2}]}}
        """))
        let lane = try XCTUnwrap(project.timeline)
        let sources = try XCTUnwrap(project.mediaSources)
        var added = lane.clips[0]
        added.id = "new"
        let inserted = try StudioTimelineEditing.insert(added, atProjectTime: 3, in: lane, sources: sources)
        XCTAssertEqual(inserted.clips.map(\.sourceStart), [0, 0, 6])
        XCTAssertEqual(inserted.clips.map(\.sourceEnd), [6, 10, 10])
        XCTAssertEqual(inserted.clips[1].id, added.id)
        project.timeline = inserted
        XCTAssertEqual(try StudioJSON.makeDecoder().decode(StudioProject.self, from: StudioJSON.makeEncoder().encode(project)).timeline, inserted)
        var boundaryClip = added
        boundaryClip.id = "boundary"
        let atCut = try StudioTimelineEditing.insert(boundaryClip, atProjectTime: 3, in: inserted, sources: sources)
        XCTAssertEqual(atCut.clips.map(\.id), [inserted.clips[0].id, "boundary", "new", inserted.clips[2].id])
        XCTAssertThrowsError(try StudioTimelineEditing.insert(added, atProjectTime: 3, in: inserted, sources: sources))
        XCTAssertNil(StudioTimelineEditing.splitClip(id: lane.clips[0].id, at: 3, in: lane))
        XCTAssertNil(StudioTimelineEditing.trimClip(id: lane.clips[0].id, toStart: 2, end: 4, in: lane))
        XCTAssertNil(StudioTimelineEditing.removeClip(id: lane.clips[0].id, from: lane))
        project.timeline?.clips[0].edits.cuts = [StudioTimeRange(start: 0, end: 10)]
        XCTAssertThrowsError(try StudioJSON.makeDecoder().decode(StudioProject.self, from: StudioJSON.makeEncoder().encode(project)))
    }

    // MARK: - Helpers

    private func decodeProject(_ json: String) throws -> StudioProject {
        try StudioJSON.makeDecoder().decode(StudioProject.self, from: Data(json.utf8))
    }

    /// `sources.screen` of a project as it is written.
    private func screenObject(of project: StudioProject) throws -> [String: Any] {
        let written = try XCTUnwrap(JSONSerialization.jsonObject(with: StudioJSON.makeEncoder().encode(project)) as? [String: Any])
        return try XCTUnwrap((written["sources"] as? [String: Any])?["screen"] as? [String: Any])
    }

    private func creationRequest(
        camera: StudioCameraCreationInfo? = StudioCameraCreationInfo(width: 640, height: 480, duration: 10, startOffset: 0.25),
        style: StudioStyle? = nil
    ) -> StudioProjectCreationRequest {
        StudioProjectCreationRequest(
            name: "Test",
            screenWidth: 1920,
            screenHeight: 1080,
            screenDuration: 10,
            camera: camera,
            bubbleAnchor: .topLeft,
            clickOverlay: StudioClickOverlay(enabled: true, color: "#FF0000"),
            branding: true,
            appVersion: "1.0",
            style: style
        )
    }

    private func flatRequest(videoURL: URL) -> StudioFlatProjectRequest {
        StudioFlatProjectRequest(videoURL: videoURL, width: 1920, height: 1080, duration: 5, appVersion: "1.0")
    }

    func testCursorOverlayDefaultsWhenMissingOrNullAndKeepsUnknownKeys() throws {
        let decoder = StudioJSON.makeDecoder()
        let missing = try decoder.decode(StudioOverlays.self, from: Data("{}".utf8))
        XCTAssertEqual(missing.cursor, StudioCursorOverlay())
        XCTAssertEqual(missing.cursor.size, 1)
        XCTAssertEqual(missing.cursor.smoothing, 0.5)
        XCTAssertEqual(missing.cursor.idleDelay, 2)
        XCTAssertTrue(missing.cursor.enabled)
        XCTAssertFalse(missing.cursor.hideWhenIdle)
        XCTAssertEqual(try decoder.decode(StudioOverlays.self, from: Data(#"{"cursor":null}"#.utf8)).cursor, StudioCursorOverlay())

        let json = #"{"cursor":{"enabled":false,"size":2,"smoothing":0,"hideWhenIdle":true,"idleDelay":5,"future":"kept"}}"#
        let overlays = try decoder.decode(StudioOverlays.self, from: Data(json.utf8))
        XCTAssertEqual(overlays.cursor.enabled, false)
        XCTAssertEqual(overlays.cursor.size, 2)
        XCTAssertEqual(overlays.cursor.smoothing, 0)
        XCTAssertTrue(overlays.cursor.hideWhenIdle)
        XCTAssertEqual(overlays.cursor.idleDelay, 5)
        let encoded = try XCTUnwrap(JSONSerialization.jsonObject(with: StudioJSON.makeEncoder().encode(overlays)) as? [String: Any])
        let cursor = try XCTUnwrap(encoded["cursor"] as? [String: Any])
        XCTAssertEqual(cursor["future"] as? String, "kept")
        XCTAssertEqual(cursor["idleDelay"] as? Double, 5)
        XCTAssertEqual(try decoder.decode(StudioOverlays.self, from: StudioJSON.makeEncoder().encode(overlays)), overlays)
    }

    func testClickStyleAndBounceSettingsAreWrittenOnlyWhenTheyAreNotTheDefault() throws {
        let decoder = StudioJSON.makeDecoder()
        let encoder = StudioJSON.makeEncoder()
        func written(_ overlays: StudioOverlays) throws -> (clicks: [String: Any], cursor: [String: Any]) {
            let object = try XCTUnwrap(JSONSerialization.jsonObject(with: encoder.encode(overlays)) as? [String: Any])
            let clicks = try XCTUnwrap(object["clicks"] as? [String: Any])
            let cursor = try XCTUnwrap(object["cursor"] as? [String: Any])
            return (clicks, cursor)
        }

        // A file that says nothing about them stays as it was after a round trip.
        let plain = try decoder.decode(StudioOverlays.self, from: Data("{}".utf8))
        XCTAssertEqual(plain.clicks.style, .ring)
        XCTAssertEqual(plain.cursor.clickBounceStyle, .pop)
        XCTAssertEqual(plain.cursor.clickBounceAmount, 0.35)
        let plainJSON = try written(plain)
        XCTAssertNil(plainJSON.clicks["style"])
        XCTAssertNil(plainJSON.cursor["clickBounceStyle"])
        XCTAssertNil(plainJSON.cursor["clickBounceAmount"])

        // The default written out by name or number reads the same and is left out again.
        let named = #"{"clicks":{"style":"ring"},"cursor":{"clickBounceStyle":"pop","clickBounceAmount":0.35}}"#
        let namedOverlays = try decoder.decode(StudioOverlays.self, from: Data(named.utf8))
        XCTAssertEqual(namedOverlays, plain)
        let namedJSON = try written(namedOverlays)
        XCTAssertNil(namedJSON.clicks["style"])
        XCTAssertNil(namedJSON.cursor["clickBounceStyle"])
        XCTAssertNil(namedJSON.cursor["clickBounceAmount"])

        for style in StudioClickStyle.allCases where style != .ring {
            var overlays = plain
            overlays.clicks.style = style
            XCTAssertEqual(try written(overlays).clicks["style"] as? String, style.rawValue)
            XCTAssertEqual(try decoder.decode(StudioOverlays.self, from: encoder.encode(overlays)), overlays)
        }
        for style in StudioClickBounceStyle.allCases where style != .pop {
            var overlays = plain
            overlays.cursor.clickBounceStyle = style
            XCTAssertEqual(try written(overlays).cursor["clickBounceStyle"] as? String, style.rawValue)
            XCTAssertEqual(try decoder.decode(StudioOverlays.self, from: encoder.encode(overlays)), overlays)
        }
        var custom = plain
        custom.cursor.clickBounceAmount = 0.6
        XCTAssertEqual(try written(custom).cursor["clickBounceAmount"] as? Double, 0.6)
        XCTAssertEqual(try decoder.decode(StudioOverlays.self, from: encoder.encode(custom)).cursor.clickBounceAmount, 0.6)
    }

    func testAnUnknownClickStyleOrBounceStyleReadsAsTheDefaultAndOtherKeysStay() throws {
        let decoder = StudioJSON.makeDecoder()
        for value in [#""sparkle""#, "5", "true", "null", "[]", #""""#, #""Burst""#] {
            let json = #"{"clicks":{"style":\#(value),"future":"kept"},"cursor":{"clickBounceStyle":\#(value)}}"#
            let overlays = try decoder.decode(StudioOverlays.self, from: Data(json.utf8))
            XCTAssertEqual(overlays.clicks.style, .ring, value)
            XCTAssertEqual(overlays.cursor.clickBounceStyle, .pop, value)
            XCTAssertEqual(overlays.clicks.extra["future"], .string("kept"), value)
        }

        let known = #"{"clicks":{"style":"confetti"},"cursor":{"clickBounceStyle":"spring","clickBounceAmount":0.6}}"#
        let overlays = try decoder.decode(StudioOverlays.self, from: Data(known.utf8))
        XCTAssertEqual(overlays.clicks.style, .confetti)
        XCTAssertEqual(overlays.cursor.clickBounceStyle, .spring)
        XCTAssertEqual(overlays.cursor.clickBounceAmount, 0.6)
        // The amount is stored as written and held to 0.1 to 0.8 where it is used.
        let wild = try decoder.decode(StudioOverlays.self, from: Data(#"{"cursor":{"clickBounceAmount":9}}"#.utf8))
        XCTAssertEqual(wild.cursor.clickBounceAmount, 9)
        XCTAssertEqual(StudioPointer.clampedBounceAmount(wild.cursor.clickBounceAmount), 0.8)
        let text = try decoder.decode(StudioOverlays.self, from: Data(#"{"cursor":{"clickBounceAmount":"big"}}"#.utf8))
        XCTAssertEqual(text.cursor.clickBounceAmount, 0.35)
    }

    func testClickStyleAndBounceSettingsAreSingleUndoableEdits() {
        var model = StudioEditorModel(project: makeProject(id: validID))
        model.setClickStyle(.confetti)
        model.setCursorClickBounceStyle(.spring)
        model.setCursorClickBounceAmount(0.6)
        XCTAssertEqual(model.project.overlays.clicks.style, .confetti)
        XCTAssertEqual(model.project.overlays.cursor.clickBounceStyle, .spring)
        XCTAssertEqual(model.project.overlays.cursor.clickBounceAmount, 0.6)

        model.undo()
        XCTAssertEqual(model.project.overlays.cursor.clickBounceAmount, StudioCursorOverlay.defaultClickBounceAmount)
        XCTAssertEqual(model.project.overlays.cursor.clickBounceStyle, .spring)
        model.undo()
        XCTAssertEqual(model.project.overlays.cursor.clickBounceStyle, .pop)
        XCTAssertEqual(model.project.overlays.clicks.style, .confetti)
        model.undo()
        XCTAssertEqual(model.project.overlays.clicks.style, .ring)
        XCTAssertFalse(model.canUndo)

        model.setCursorClickBounceAmount(5)
        XCTAssertEqual(model.project.overlays.cursor.clickBounceAmount, 0.8)
        model.setCursorClickBounceAmount(0)
        XCTAssertEqual(model.project.overlays.cursor.clickBounceAmount, 0.1)
        model.setCursorClickBounceAmount(.nan)
        XCTAssertEqual(model.project.overlays.cursor.clickBounceAmount, 0.1)
    }

    func testPointerEventFieldsRoundTripAndOldFilesStayAsTheyWere() throws {
        let old = #"{"schemaVersion":1,"capture":{"width":100,"height":50,"scale":2,"kind":"display"},"cursor":[{"t":0,"x":0.1,"y":0.2}]}"#
        let oldEvents = try StudioJSON.makeDecoder().decode(StudioEvents.self, from: Data(old.utf8))
        XCTAssertNil(oldEvents.capture.cursorInVideo)
        XCTAssertNil(oldEvents.pointerTrack)
        let oldJSON = try XCTUnwrap(EventDocument.encode(EventDocument(events: oldEvents)) as? [String: Any])
        XCTAssertNil((oldJSON["capture"] as? [String: Any])?["cursorInVideo"])
        XCTAssertNil(oldJSON["cursorShapes"])
        let oldSample = try XCTUnwrap((oldJSON["cursor"] as? [[String: Any]])?.first)
        XCTAssertNil(oldSample["shape"])
        XCTAssertNil(oldSample["hidden"])

        let new = """
        {"schemaVersion":1,
         "capture":{"width":100,"height":50,"scale":2,"kind":"display","cursorInVideo":false},
         "cursor":[{"t":0,"x":0.1,"y":0.2,"shape":"1"},{"t":1,"x":0.1,"y":0.2,"shape":"1","hidden":true},{"t":2,"x":0.3,"y":0.2,"hidden":false}],
         "cursorShapes":[{"id":"1","image":"AAAA","width":17,"height":23,"hotX":4,"hotY":3,"tint":"kept"}]}
        """
        let events = try StudioJSON.makeDecoder().decode(StudioEvents.self, from: Data(new.utf8))
        XCTAssertEqual(events.capture.cursorInVideo, false)
        XCTAssertEqual(events.cursor.map(\.shape), ["1", "1", nil])
        XCTAssertEqual(events.cursor.map(\.isHidden), [false, true, false])
        XCTAssertEqual(events.cursorShapes.first?.hotY, 3)
        XCTAssertNotNil(events.pointerTrack)
        let json = try XCTUnwrap(EventDocument.encode(EventDocument(events: events)) as? [String: Any])
        XCTAssertEqual((json["capture"] as? [String: Any])?["cursorInVideo"] as? Bool, false)
        let samples = try XCTUnwrap(json["cursor"] as? [[String: Any]])
        XCTAssertEqual(samples[1]["hidden"] as? Bool, true)
        XCTAssertNil(samples[2]["hidden"])
        XCTAssertEqual((json["cursorShapes"] as? [[String: Any]])?.first?["tint"] as? String, "kept")
    }

    func testAPointerSettingChangeIsOneUndoStep() {
        var model = StudioEditorModel(project: makeProject(id: validID))
        model.setClickRing(\.size, to: 78)
        model.setCursorClickBounce(true)
        XCTAssertTrue(model.project.overlays.cursor.clickBounce)
        model.undo()
        XCTAssertFalse(model.project.overlays.cursor.clickBounce)
        XCTAssertEqual(model.project.overlays.clicks.size, 78)
        model.undo()
        XCTAssertFalse(model.canUndo)
        let before = model.project.overlays.cursor
        model.setCursorOverlaySize(2)
        model.setCursorOverlayHideWhenIdle(true)
        model.setCursorOverlayIdleDelay(60)
        XCTAssertEqual(model.project.overlays.cursor.size, 2)
        XCTAssertTrue(model.project.overlays.cursor.hideWhenIdle)
        XCTAssertEqual(model.project.overlays.cursor.idleDelay, StudioPointer.longestIdleDelay)
        model.undo()
        XCTAssertEqual(model.project.overlays.cursor.idleDelay, 2)
        XCTAssertTrue(model.project.overlays.cursor.hideWhenIdle)
        model.undo()
        XCTAssertFalse(model.project.overlays.cursor.hideWhenIdle)
        XCTAssertEqual(model.project.overlays.cursor.size, 2)
        model.undo()
        XCTAssertEqual(model.project.overlays.cursor, before)
        XCTAssertFalse(model.canUndo)
    }

    func testThePointerSizeGoesFromAQuarterToTenAndAnOlderSizeStaysAsItWas() throws {
        var model = StudioEditorModel(project: makeProject(id: validID))
        model.setCursorOverlaySize(10)
        XCTAssertEqual(model.project.overlays.cursor.size, 10)
        model.setCursorOverlaySize(40)
        XCTAssertEqual(model.project.overlays.cursor.size, 10)
        model.setCursorOverlaySize(0.1)
        XCTAssertEqual(model.project.overlays.cursor.size, 0.25)
        model.setCursorOverlaySize(.nan)
        XCTAssertEqual(model.project.overlays.cursor.size, 0.25)

        let older = try StudioJSON.makeDecoder().decode(StudioOverlays.self, from: Data(#"{"cursor":{"size":3}}"#.utf8))
        XCTAssertEqual(older.cursor.size, 3)
        let largest = try StudioJSON.makeDecoder().decode(StudioOverlays.self, from: Data(#"{"cursor":{"size":10}}"#.utf8))
        XCTAssertEqual(largest.cursor.size, 10)
    }

    func testAPointerSizeDraggedThroughManySizesIsOneUndoStep() {
        var model = StudioEditorModel(project: makeProject(id: validID))
        let before = model.project.overlays.cursor
        model.beginEditingGroup()
        for position in stride(from: 15, through: 67, by: 4) {
            model.setCursorOverlaySize(StudioPointerSizeScale.size(at: Double(position)))
        }
        model.commitEditingGroup()
        XCTAssertEqual(model.project.overlays.cursor.size, 10)
        model.undo()
        XCTAssertEqual(model.project.overlays.cursor, before)
        XCTAssertFalse(model.canUndo)
        model.redo()
        XCTAssertEqual(model.project.overlays.cursor.size, 10)
    }

    func testThePointerSizeSliderStopsEveryFivePercentThenEveryTwentyFive() {
        XCTAssertEqual(StudioPointerSizeScale.lastPosition, 67)
        XCTAssertEqual(StudioPointerSizeScale.size(at: 0), 0.25)
        XCTAssertEqual(StudioPointerSizeScale.size(at: Double(StudioPointerSizeScale.defaultPosition)), 1)
        XCTAssertEqual(StudioPointerSizeScale.size(at: 35), 2)
        XCTAssertEqual(StudioPointerSizeScale.size(at: 36), 2.25)
        XCTAssertEqual(StudioPointerSizeScale.size(at: 39), 3)
        XCTAssertEqual(StudioPointerSizeScale.size(at: 67), 10)
        XCTAssertEqual(StudioPointerSizeScale.size(at: 500), 10)
        XCTAssertEqual(StudioPointerSizeScale.size(at: -3), 0.25)
        XCTAssertEqual(StudioPointerSizeScale.size(at: .nan), 1)
        for position in 0...StudioPointerSizeScale.lastPosition {
            let size = StudioPointerSizeScale.size(at: Double(position))
            XCTAssertEqual(StudioPointerSizeScale.position(for: size), Double(position), "\(size)")
        }

        // A size no stop has reads as the nearest, and is not changed until the slider moves.
        XCTAssertEqual(StudioPointerSizeScale.position(for: 1.375), 23)
        XCTAssertEqual(StudioPointerSizeScale.position(for: 40), 67)
        XCTAssertEqual(StudioPointerSizeScale.position(for: 0.1), 0)
        XCTAssertEqual(StudioPointerSizeScale.text(for: 1), "100%")
        XCTAssertEqual(StudioPointerSizeScale.text(for: 10), "1000%")
        XCTAssertEqual(StudioPointerSizeScale.text(for: 1.375), "137.5%")
        XCTAssertEqual(StudioPointerSizeScale.text(for: 40), "1000%")
    }

    func testThePointerSizeSettingOfTheSystemIsAScaleFromOneToFour() {
        XCTAssertEqual(StudioCursorShapeRecorder.pointerScale(fromSetting: nil), 1)
        XCTAssertEqual(StudioCursorShapeRecorder.pointerScale(fromSetting: NSNumber(value: 1.0)), 1)
        XCTAssertEqual(StudioCursorShapeRecorder.pointerScale(fromSetting: NSNumber(value: 2.5)), 2.5)
        XCTAssertEqual(StudioCursorShapeRecorder.pointerScale(fromSetting: NSNumber(value: 4)), 4)
        XCTAssertEqual(StudioCursorShapeRecorder.pointerScale(fromSetting: NSNumber(value: 9)), 4)
        XCTAssertEqual(StudioCursorShapeRecorder.pointerScale(fromSetting: NSNumber(value: 0)), 1)
        XCTAssertEqual(StudioCursorShapeRecorder.pointerScale(fromSetting: NSNumber(value: Double.nan)), 1)
        XCTAssertEqual(StudioCursorShapeRecorder.pointerScale(fromSetting: "large"), 1)
        XCTAssertTrue((1.0...4.0).contains(StudioCursorShapeRecorder.systemPointerScale()))
    }

    private func makeProject(id: String) -> StudioProject {
        StudioProject(
            id: id,
            name: "Project",
            createdAt: fixedDate,
            modifiedAt: fixedDate,
            lastOpenedAt: fixedDate,
            app: StudioAppInfo(platform: "macos", version: "1.0"),
            sources: StudioSources(
                screen: StudioScreenSource(width: 1920, height: 1080, duration: 10),
                camera: StudioCameraSource(width: 640, height: 480, duration: 8)
            )
        )
    }

    private func fullyPopulatedProject() -> StudioProject {
        StudioProject(
            id: validID,
            name: "Full",
            createdAt: fixedDate,
            modifiedAt: fixedDate,
            lastOpenedAt: fixedDate,
            app: StudioAppInfo(platform: "macos", version: "1.0"),
            keepSources: true,
            sources: StudioSources(
                screen: StudioScreenSource(file: "screen.mp4", width: 1920, height: 1080, frameRate: 60, duration: 10, audioTracks: ["system", "microphone"]),
                camera: StudioCameraSource(file: "camera.mp4", width: 640, height: 480, duration: 8, startOffset: 0.5),
                events: "events.json"
            ),
            canvas: StudioCanvas(aspect: .landscape16x9, padding: 0.1, background: StudioBackground(style: .image, preset: "preset", primary: "#112233", secondary: "#445566", image: "background.png")),
            screen: StudioScreenStyle(cornerRadius: 0.05, shadow: 0.2, crop: StudioRect(x: 0.1, y: 0.1, width: 0.8, height: 0.8)),
            camera: StudioCameraStyle(shape: .roundedRectangle, cornerRadius: 0.2, mirror: false, borderWidth: 0.01, borderColor: "#ABCDEF", shadow: 0.4, crop: StudioRect(x: 0.1, y: 0.1, width: 0.7, height: 0.7), cutout: .blur),
            scenes: [StudioScene(start: 1, layout: .sideBySide, bubble: StudioBubble(anchor: .topRight, size: 0.3, offsetX: 0.1, offsetY: 0.2), split: StudioSplit(cameraSide: .leading, cameraFraction: 0.4), transition: StudioTransition(kind: .morph, duration: 0.5))],
            zooms: [StudioZoom(start: 1, end: 2, scale: 1.5, focus: StudioZoomFocus(mode: .cursor, x: 0.2, y: 0.3), easeIn: 0.1, easeOut: 0.2, origin: .auto)],
            edits: StudioEdits(trimStart: 1, trimEnd: 9, cuts: [StudioTimeRange(start: 2, end: 3)], speed: [StudioSpeedRange(start: 4, end: 5, rate: 2)]),
            audio: StudioAudio(muted: true, systemVolume: 0.5, microphoneVolume: 0.6, volume: 0.7),
            overlays: StudioOverlays(clicks: StudioClickOverlay(enabled: false, color: "#123456", size: 20, strokeWidth: 2, opacity: 0.5, duration: 0.2), branding: true),
            exports: [StudioExport(path: "/tmp/export.mp4", exportedAt: fixedDate, bytes: 1_234)]
        )
    }

    private func writeProject(_ project: StudioProject, folderID: String) throws {
        let directory = directoryURL.appendingPathComponent(folderID, isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        let data = try StudioJSON.makeEncoder().encode(project)
        try data.write(to: directory.appendingPathComponent("project.json"))
    }

    private func summary(
        id: String,
        lastOpenedAt: Date,
        isDraft: Bool,
        isFlat: Bool = false,
        keepSources: Bool = false,
        sizeOnDisk: Int64 = 1,
        sourceExists: Bool = true,
        exportMissing: Bool = false
    ) -> StudioProjectSummary {
        StudioProjectSummary(
            id: id,
            name: id,
            createdAt: Date(timeIntervalSince1970: 0),
            lastOpenedAt: lastOpenedAt,
            isDraft: isDraft,
            isFlat: isFlat,
            keepSources: keepSources,
            sizeOnDisk: sizeOnDisk,
            sourceExists: sourceExists,
            exportMissing: exportMissing
        )
    }
}

// MARK: - Generic Null Guard

private protocol GuardDecodable: Decodable, Equatable {
    static func decode(_ data: Data) throws -> Self
    static func encode(_ value: Self) throws -> Any
}

private struct ProjectDocument: GuardDecodable {
    var project: StudioProject

    init(project: StudioProject) {
        self.project = project
    }

    init(from decoder: Decoder) throws {
        project = try StudioProject(from: decoder)
    }

    static func decode(_ data: Data) throws -> ProjectDocument {
        ProjectDocument(project: try StudioJSON.makeDecoder().decode(StudioProject.self, from: data))
    }

    static func encode(_ value: ProjectDocument) throws -> Any {
        try JSONSerialization.jsonObject(with: StudioJSON.makeEncoder().encode(value.project))
    }
}

private struct EventDocument: GuardDecodable {
    var events: StudioEvents

    init(events: StudioEvents) {
        self.events = events
    }

    init(from decoder: Decoder) throws {
        events = try StudioEvents(from: decoder)
    }

    static func decode(_ data: Data) throws -> EventDocument {
        EventDocument(events: try StudioJSON.makeDecoder().decode(StudioEvents.self, from: data))
    }

    static func encode(_ value: EventDocument) throws -> Any {
        try JSONSerialization.jsonObject(with: StudioJSON.makeEncoder().encode(value.events))
    }
}

private enum JSONPathComponent: Hashable {
    case key(String)
    case index(Int)
}

private extension StudioProjectTests {
    func assertNullAndMissingDefaults<T: GuardDecodable>(
        _ type: T.Type,
        data: Data,
        requiredPaths: Set<String>,
        explicitNullSurvives: Set<String>
    ) throws {
        let root = try JSONSerialization.jsonObject(with: data)
        for path in leafPaths(in: root) {
            let dotted = dottedPath(path)
            var nullRoot = root
            setValue(NSNull(), at: path, in: &nullRoot)
            var missingRoot = root
            removeValue(at: path, in: &missingRoot)
            let nullData = try JSONSerialization.data(withJSONObject: nullRoot)
            let missingData = try JSONSerialization.data(withJSONObject: missingRoot)

            if requiredPaths.contains(dotted) {
                XCTAssertThrowsError(try T.decode(nullData), dotted)
                XCTAssertThrowsError(try T.decode(missingData), dotted)
                continue
            }

            let nullDecoded = try T.decode(nullData)
            let missingDecoded = try T.decode(missingData)
            if explicitNullSurvives.contains(dotted) {
                let encodedNull = try T.encode(nullDecoded)
                XCTAssertTrue(value(at: path, in: encodedNull) is NSNull, dotted)
            } else {
                XCTAssertEqual(nullDecoded, missingDecoded, dotted)
            }
        }
    }

    func leafPaths(in value: Any, prefix: [JSONPathComponent] = []) -> [[JSONPathComponent]] {
        if let dictionary = value as? [String: Any] {
            return dictionary.keys.sorted().flatMap { key in
                leafPaths(in: dictionary[key] as Any, prefix: prefix + [.key(key)])
            }
        }
        if let array = value as? [Any] {
            return array.indices.flatMap { index in
                leafPaths(in: array[index], prefix: prefix + [.index(index)])
            }
        }
        return [prefix]
    }

    func dottedPath(_ path: [JSONPathComponent]) -> String {
        path.compactMap { component in
            switch component {
            case .key(let key):
                return key
            case .index:
                return nil
            }
        }.joined(separator: ".")
    }

    func value(at path: [JSONPathComponent], in value: Any) -> Any? {
        guard let first = path.first else { return value }
        let rest = Array(path.dropFirst())
        switch first {
        case .key(let key):
            guard let dictionary = value as? [String: Any], let next = dictionary[key] else { return nil }
            return self.value(at: rest, in: next)
        case .index(let index):
            guard let array = value as? [Any], array.indices.contains(index) else { return nil }
            return self.value(at: rest, in: array[index])
        }
    }

    func setValue(_ newValue: Any, at path: [JSONPathComponent], in value: inout Any) {
        guard let first = path.first else {
            value = newValue
            return
        }
        let rest = Array(path.dropFirst())
        switch first {
        case .key(let key):
            var dictionary = value as? [String: Any] ?? [:]
            var child = dictionary[key] as Any
            setValue(newValue, at: rest, in: &child)
            dictionary[key] = child
            value = dictionary
        case .index(let index):
            var array = value as? [Any] ?? []
            var child = array[index]
            setValue(newValue, at: rest, in: &child)
            array[index] = child
            value = array
        }
    }

    func removeValue(at path: [JSONPathComponent], in value: inout Any) {
        guard let first = path.first else { return }
        let rest = Array(path.dropFirst())
        switch first {
        case .key(let key):
            var dictionary = value as? [String: Any] ?? [:]
            if rest.isEmpty {
                dictionary.removeValue(forKey: key)
            } else {
                var child = dictionary[key] as Any
                removeValue(at: rest, in: &child)
                dictionary[key] = child
            }
            value = dictionary
        case .index(let index):
            var array = value as? [Any] ?? []
            if rest.isEmpty {
                array.remove(at: index)
            } else {
                var child = array[index]
                removeValue(at: rest, in: &child)
                array[index] = child
            }
            value = array
        }
    }
}
