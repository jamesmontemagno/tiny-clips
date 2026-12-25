import XCTest
@testable import TinyClips

final class StudioFixtureTests: XCTestCase {
    func testSharedCanvasFixtures() throws {
        let files = try fixtureFiles(in: "canvas")
        XCTAssertFalse(files.isEmpty, "Expected shared Studio canvas fixtures")

        for file in files {
            let fixture = try StudioJSON.makeDecoder().decode(CanvasFixture.self, from: Data(contentsOf: file))
            for index in fixture.cases.indices {
                let testCase = fixture.cases[index]
                let actual = StudioCanvasMath.exportSize(
                    naturalWidth: testCase.natural.width,
                    naturalHeight: testCase.natural.height,
                    longSideLimit: testCase.limit
                )
                assertRect(actual, testCase.expected, file: file, caseIndex: index, prefix: "expected")
            }
        }
    }

    func testSharedLayoutFixtures() throws {
        let files = try fixtureFiles(in: "layout")
        XCTAssertFalse(files.isEmpty, "Expected shared Studio layout fixtures")

        for file in files {
            let fixture = try StudioJSON.makeDecoder().decode(LayoutFixture.self, from: Data(contentsOf: file))
            let natural = StudioCanvasMath.naturalCanvas(project: fixture.project)
            assertRect(natural, fixture.naturalCanvas, file: file, caseIndex: nil, prefix: "naturalCanvas")

            for index in fixture.cases.indices {
                let testCase = fixture.cases[index]
                let actual = StudioLayoutResolver.resolve(
                    project: fixture.project,
                    time: testCase.time,
                    canvasWidth: testCase.canvas.width,
                    canvasHeight: testCase.canvas.height,
                    events: fixture.events
                )
                assertFrame(actual, testCase.expected, file: file, caseIndex: index)
            }
        }
    }

    func testSharedCursorFixtures() throws {
        let files = try fixtureFiles(in: "cursor")
        XCTAssertFalse(files.isEmpty, "Expected shared Studio cursor fixtures")

        for file in files {
            let fixture = try StudioJSON.makeDecoder().decode(CursorFixture.self, from: Data(contentsOf: file))
            for index in fixture.cases.indices {
                let testCase = fixture.cases[index]
                let frame = StudioLayoutResolver.resolve(
                    project: fixture.project,
                    time: testCase.time,
                    canvasWidth: testCase.canvas.width,
                    canvasHeight: testCase.canvas.height,
                    events: fixture.events
                )
                let actual = StudioPointer.drawing(
                    at: testCase.time,
                    project: fixture.project,
                    events: fixture.events,
                    frame: frame
                )
                guard let expected = testCase.expected else {
                    XCTAssertNil(actual, message(file, index, "pointer"))
                    continue
                }
                guard let actual else {
                    XCTFail(message(file, index, "expected a pointer"))
                    continue
                }
                XCTAssertEqual(actual.state.x, expected.x, accuracy: 1e-6, message(file, index, "x"))
                XCTAssertEqual(actual.state.y, expected.y, accuracy: 1e-6, message(file, index, "y"))
                XCTAssertEqual(actual.state.shape.id, expected.shape, message(file, index, "shape"))
                XCTAssertEqual(actual.state.opacity, expected.opacity, accuracy: 1e-6, message(file, index, "opacity"))
                assertRect(actual.rect, expected.rect, file: file, caseIndex: index, prefix: "rect")
            }
        }
    }

    func testSharedClickEffectFixtures() throws {
        let file = try XCTUnwrap(fixtureFiles(in: "clicks").first { $0.lastPathComponent == "effects.json" })
        let fixture = try StudioJSON.makeDecoder().decode(ClickEffectsFixture.self, from: Data(contentsOf: file))
        XCTAssertFalse(fixture.cases.isEmpty)

        for index in fixture.cases.indices {
            let testCase = fixture.cases[index]
            let style = try XCTUnwrap(StudioClickStyle(rawValue: testCase.style), message(file, index, "style"))
            let actual = StudioRenderGeometry.clickPrimitives(
                style: style,
                center: CGPoint(x: testCase.center.x, y: testCase.center.y),
                progress: testCase.progress,
                size: testCase.diameter,
                strokeWidth: testCase.strokeWidth,
                opacity: testCase.opacity,
                clickTime: testCase.clickTime
            )
            assertClickPrimitives(actual, testCase.primitives, tolerance: fixture.tolerance, label: message(file, index, testCase.style))
        }
    }

    func testSharedClickFrameFixtures() throws {
        let files = try fixtureFiles(in: "clicks").filter { $0.lastPathComponent.hasPrefix("in-a-frame-") }
        XCTAssertEqual(files.count, StudioClickStyle.allCases.count, "Expected a frame fixture for every click style")

        for file in files {
            let fixture = try StudioJSON.makeDecoder().decode(ClickFrameFixture.self, from: Data(contentsOf: file))
            for index in fixture.cases.indices {
                let testCase = fixture.cases[index]
                let frame = StudioLayoutResolver.resolve(
                    project: fixture.project,
                    time: testCase.time,
                    canvasWidth: testCase.canvas.width,
                    canvasHeight: testCase.canvas.height,
                    events: fixture.events
                )
                let effects = StudioRenderGeometry.activeClickEffects(
                    at: testCase.time,
                    events: fixture.events,
                    frame: frame,
                    overlay: fixture.project.overlays.clicks,
                    screenSourceWidth: fixture.project.sources.screen.width
                )
                let actual = effects.flatMap { $0.primitives }
                assertClickPrimitives(actual, testCase.primitives, tolerance: 1e-9, label: message(file, index, "primitives"))
            }
        }
    }

    func testSharedConfettiFixture() throws {
        let file = try XCTUnwrap(fixtureFiles(in: "clicks").first { $0.lastPathComponent == "confetti-random.json" })
        let fixture = try StudioJSON.makeDecoder().decode(ConfettiFixture.self, from: Data(contentsOf: file))

        for entry in fixture.hashes {
            XCTAssertEqual(StudioRenderGeometry.lowbias32(entry.input), entry.hash, "hash of \(entry.input)")
        }
        for entry in fixture.seedOfTime {
            XCTAssertEqual(StudioRenderGeometry.confettiSeed(clickTime: entry.clickTime), entry.seed, "seed of \(entry.clickTime)")
        }
        for entry in fixture.random {
            XCTAssertEqual(entry.values.count, 5)
            for slot in entry.values.indices {
                let actual = StudioRenderGeometry.confettiRandom(seed: entry.seed, piece: entry.piece, slot: slot)
                XCTAssertEqual(actual, entry.values[slot], accuracy: 1e-12, "seed \(entry.seed) piece \(entry.piece) slot \(slot)")
            }
        }
        for entry in fixture.hues {
            XCTAssertEqual(entry.color.count, 3)
            XCTAssertEqual(entry.rgb.count, 3)
            let turned = StudioRenderGeometry.hueRotated(
                red: Double(entry.color[0]) / 255,
                green: Double(entry.color[1]) / 255,
                blue: Double(entry.color[2]) / 255,
                byDegrees: entry.degrees
            )
            let bytes = [turned.red, turned.green, turned.blue].map { Int(($0 * 255).rounded()) }
            for channel in 0..<3 {
                XCTAssertLessThanOrEqual(
                    abs(bytes[channel] - entry.rgb[channel]),
                    1,
                    "\(entry.color) turned \(entry.degrees) degrees, channel \(channel)"
                )
            }
        }
    }

    func testSharedAutoZoomFixtures() throws {
        let files = try fixtureFiles(in: "autozoom")
        XCTAssertFalse(files.isEmpty, "Expected shared Studio auto-zoom fixtures")

        for file in files {
            let fixture = try StudioJSON.makeDecoder().decode(AutoZoomFixture.self, from: Data(contentsOf: file))
            let actual = StudioLayoutResolver.suggestZooms(project: fixture.project, events: fixture.events)
            XCTAssertEqual(actual.count, fixture.expected.zooms.count, "\(file.lastPathComponent) zoom count")
            let count = min(actual.count, fixture.expected.zooms.count)
            for index in 0..<count {
                assertZoom(actual[index], fixture.expected.zooms[index], file: file, index: index)
            }

            // Two zooms are chained when one ends on the very number the next starts on (section
            // 6.8), so where the fixture has that, close is not enough.
            for index in 0..<max(0, count - 1) where fixture.expected.zooms[index].end == fixture.expected.zooms[index + 1].start {
                XCTAssertTrue(
                    actual[index].end == actual[index + 1].start,
                    "\(file.lastPathComponent) zooms \(index) and \(index + 1) are chained in the fixture"
                )
            }
        }
    }

    func testSharedTimeMapFixtures() throws {
        let files = try fixtureFiles(in: "timemap")
        XCTAssertFalse(files.isEmpty, "Expected shared Studio time-map fixtures")

        for file in files {
            let fixture = try StudioJSON.makeDecoder().decode(TimeMapFixture.self, from: Data(contentsOf: file))
            let map = StudioTimeMap(sourceDuration: fixture.sourceDuration, edits: fixture.edits)

            XCTAssertEqual(map.outputDuration, fixture.expected.outputDuration, accuracy: 1e-6, "\(file.lastPathComponent) outputDuration")
            XCTAssertEqual(map.segments.count, fixture.expected.segments.count, "\(file.lastPathComponent) segment count")
            for index in 0..<min(map.segments.count, fixture.expected.segments.count) {
                XCTAssertEqual(map.segments[index].start, fixture.expected.segments[index].start, accuracy: 1e-6, "\(file.lastPathComponent) segment \(index) start")
                XCTAssertEqual(map.segments[index].end, fixture.expected.segments[index].end, accuracy: 1e-6, "\(file.lastPathComponent) segment \(index) end")
            }
            XCTAssertEqual(map.pieces.count, fixture.expected.pieces.count, "\(file.lastPathComponent) piece count")
            for index in 0..<min(map.pieces.count, fixture.expected.pieces.count) {
                XCTAssertEqual(map.pieces[index].start, fixture.expected.pieces[index].start, accuracy: 1e-6, "\(file.lastPathComponent) piece \(index) start")
                XCTAssertEqual(map.pieces[index].end, fixture.expected.pieces[index].end, accuracy: 1e-6, "\(file.lastPathComponent) piece \(index) end")
                XCTAssertEqual(map.pieces[index].rate, fixture.expected.pieces[index].rate, accuracy: 1e-6, "\(file.lastPathComponent) piece \(index) rate")
            }
            for index in fixture.expected.sourceToOutput.indices {
                let sample = fixture.expected.sourceToOutput[index]
                XCTAssertEqual(map.sourceToOutput(sample.source), sample.output, accuracy: 1e-6, "\(file.lastPathComponent) sourceToOutput \(index)")
            }
            for index in fixture.expected.outputToSource.indices {
                let sample = fixture.expected.outputToSource[index]
                XCTAssertEqual(map.outputToSource(sample.output), sample.source, accuracy: 1e-6, "\(file.lastPathComponent) outputToSource \(index)")
            }
        }
    }

    func testSharedMultiClipProjectFixtureMapsNativeAndFlatSources() throws {
        let file = try XCTUnwrap(fixtureFiles(in: "timeline").first { $0.lastPathComponent == "two-clips-native-flat.json" })
        let project = try StudioJSON.makeDecoder().decode(StudioProject.self, from: Data(contentsOf: file))
        let timeline = try XCTUnwrap(project.timeline)
        let sources = try XCTUnwrap(project.mediaSources)
        let map = try StudioTimelineMap(timeline: timeline, sources: sources)

        XCTAssertEqual(project.schemaVersion, 2)
        XCTAssertEqual(map.duration, 11, accuracy: 1e-6)
        XCTAssertEqual(timeline.clips.map(\.id), ["native-clip", "flat-clip"])
        XCTAssertEqual(sources.first(where: { $0.id == "flat-source" })?.kind, .flatVideo)
        XCTAssertEqual(sources.first(where: { $0.id == "flat-source" })?.sources.screen.rotationDegrees, 90)
        XCTAssertEqual(map.sourcePosition(atProjectTime: 6)?.clipID, "flat-clip")
    }

    /// Section 9.1: the scenes a new project gets from what was changed while recording.
    func testSharedRecordingFixtures() throws {
        let files = try fixtureFiles(in: "recording")
        XCTAssertFalse(files.isEmpty, "Expected shared Studio recording fixtures")

        for file in files {
            let fixture = try StudioJSON.makeDecoder().decode(RecordingFixture.self, from: Data(contentsOf: file))
            let actual = StudioCaptureEvents.scenes(
                first: fixture.first,
                corners: fixture.cameraCorners,
                markers: fixture.markers,
                duration: fixture.duration
            )
            XCTAssertEqual(actual.count, fixture.expected.count, "\(file.lastPathComponent) scene count")
            for index in 0..<min(actual.count, fixture.expected.count) {
                let scene = actual[index]
                let expected = fixture.expected[index]
                XCTAssertEqual(scene.start, expected.start, accuracy: 1e-6, message(file, index, "start"))
                XCTAssertEqual(scene.layout, expected.layout, message(file, index, "layout"))
                XCTAssertEqual(scene.bubble.anchor, expected.bubble.anchor, message(file, index, "bubble.anchor"))
                XCTAssertEqual(scene.bubble.size, expected.bubble.size, accuracy: 1e-6, message(file, index, "bubble.size"))
                XCTAssertEqual(scene.bubble.offsetX, expected.bubble.offsetX, accuracy: 1e-6, message(file, index, "bubble.offsetX"))
                XCTAssertEqual(scene.bubble.offsetY, expected.bubble.offsetY, accuracy: 1e-6, message(file, index, "bubble.offsetY"))
                XCTAssertEqual(scene.split.cameraSide, expected.split.cameraSide, message(file, index, "split.cameraSide"))
                XCTAssertEqual(scene.split.cameraFraction, expected.split.cameraFraction, accuracy: 1e-6, message(file, index, "split.cameraFraction"))
                XCTAssertEqual(scene.transition.kind, expected.transition.kind, message(file, index, "transition.kind"))
                XCTAssertEqual(scene.transition.duration, expected.transition.duration, accuracy: 1e-6, message(file, index, "transition.duration"))
            }
        }
    }

    // MARK: - Assertions

    private func assertFrame(_ actual: StudioResolvedFrame, _ expected: StudioResolvedFrame, file: URL, caseIndex: Int) {
        XCTAssertEqual(actual.sceneIndex, expected.sceneIndex, message(file, caseIndex, "sceneIndex"))
        XCTAssertEqual(actual.layout, expected.layout, message(file, caseIndex, "layout"))
        XCTAssertEqual(actual.screen == nil, expected.screen == nil, message(file, caseIndex, "screen nil"))
        XCTAssertEqual(actual.camera == nil, expected.camera == nil, message(file, caseIndex, "camera nil"))

        if let actualScreen = actual.screen, let expectedScreen = expected.screen {
            assertRect(actualScreen.rect, expectedScreen.rect, file: file, caseIndex: caseIndex, prefix: "screen.rect")
            assertRect(actualScreen.source, expectedScreen.source, file: file, caseIndex: caseIndex, prefix: "screen.source")
            XCTAssertEqual(actualScreen.cornerRadius, expectedScreen.cornerRadius, accuracy: 1e-6, message(file, caseIndex, "screen.cornerRadius"))
            assertShadow(actualScreen.shadow, expectedScreen.shadow, file: file, caseIndex: caseIndex, prefix: "screen.shadow")
            XCTAssertEqual(actualScreen.opacity, expectedScreen.opacity, accuracy: 1e-6, message(file, caseIndex, "screen.opacity"))
        }

        if let actualCamera = actual.camera, let expectedCamera = expected.camera {
            assertRect(actualCamera.rect, expectedCamera.rect, file: file, caseIndex: caseIndex, prefix: "camera.rect")
            assertRect(actualCamera.source, expectedCamera.source, file: file, caseIndex: caseIndex, prefix: "camera.source")
            XCTAssertEqual(actualCamera.shape, expectedCamera.shape, message(file, caseIndex, "camera.shape"))
            XCTAssertEqual(actualCamera.cornerRadius, expectedCamera.cornerRadius, accuracy: 1e-6, message(file, caseIndex, "camera.cornerRadius"))
            XCTAssertEqual(actualCamera.mirror, expectedCamera.mirror, message(file, caseIndex, "camera.mirror"))
            XCTAssertEqual(actualCamera.borderWidth, expectedCamera.borderWidth, accuracy: 1e-6, message(file, caseIndex, "camera.borderWidth"))
            assertShadow(actualCamera.shadow, expectedCamera.shadow, file: file, caseIndex: caseIndex, prefix: "camera.shadow")
            XCTAssertEqual(actualCamera.sourceTime, expectedCamera.sourceTime, accuracy: 1e-6, message(file, caseIndex, "camera.sourceTime"))
            XCTAssertEqual(actualCamera.visible, expectedCamera.visible, message(file, caseIndex, "camera.visible"))
            XCTAssertEqual(actualCamera.opacity, expectedCamera.opacity, accuracy: 1e-6, message(file, caseIndex, "camera.opacity"))
        }
    }

    private func assertRect(_ actual: StudioRect, _ expected: StudioRect, file: URL, caseIndex: Int?, prefix: String) {
        XCTAssertEqual(actual.x, expected.x, accuracy: 1e-6, message(file, caseIndex, "\(prefix).x"))
        XCTAssertEqual(actual.y, expected.y, accuracy: 1e-6, message(file, caseIndex, "\(prefix).y"))
        XCTAssertEqual(actual.width, expected.width, accuracy: 1e-6, message(file, caseIndex, "\(prefix).width"))
        XCTAssertEqual(actual.height, expected.height, accuracy: 1e-6, message(file, caseIndex, "\(prefix).height"))
    }

    private func assertShadow(_ actual: StudioResolvedShadow, _ expected: StudioResolvedShadow, file: URL, caseIndex: Int, prefix: String) {
        XCTAssertEqual(actual.blur, expected.blur, accuracy: 1e-6, message(file, caseIndex, "\(prefix).blur"))
        XCTAssertEqual(actual.offsetY, expected.offsetY, accuracy: 1e-6, message(file, caseIndex, "\(prefix).offsetY"))
        XCTAssertEqual(actual.opacity, expected.opacity, accuracy: 1e-6, message(file, caseIndex, "\(prefix).opacity"))
    }

    private func assertZoom(_ actual: StudioZoom, _ expected: StudioZoom, file: URL, index: Int) {
        XCTAssertEqual(actual.start, expected.start, accuracy: 1e-6, "\(file.lastPathComponent) zoom \(index) start")
        XCTAssertEqual(actual.end, expected.end, accuracy: 1e-6, "\(file.lastPathComponent) zoom \(index) end")
        XCTAssertEqual(actual.scale, expected.scale, accuracy: 1e-6, "\(file.lastPathComponent) zoom \(index) scale")
        XCTAssertEqual(actual.focus.mode, expected.focus.mode, "\(file.lastPathComponent) zoom \(index) focus.mode")
        XCTAssertEqual(actual.focus.x, expected.focus.x, accuracy: 1e-6, "\(file.lastPathComponent) zoom \(index) focus.x")
        XCTAssertEqual(actual.focus.y, expected.focus.y, accuracy: 1e-6, "\(file.lastPathComponent) zoom \(index) focus.y")
        XCTAssertEqual(actual.easeIn, expected.easeIn, accuracy: 1e-6, "\(file.lastPathComponent) zoom \(index) easeIn")
        XCTAssertEqual(actual.easeOut, expected.easeOut, accuracy: 1e-6, "\(file.lastPathComponent) zoom \(index) easeOut")
        XCTAssertEqual(actual.origin, expected.origin, "\(file.lastPathComponent) zoom \(index) origin")
    }

    private func message(_ file: URL, _ caseIndex: Int?, _ field: String) -> String {
        if let caseIndex = caseIndex {
            return "\(file.lastPathComponent) case \(caseIndex) \(field)"
        }
        return "\(file.lastPathComponent) \(field)"
    }

    private func assertClose(_ actual: Double, _ expected: Double?, tolerance: Double, _ label: String) {
        guard let expected else {
            XCTFail("\(label): the fixture has no such number")
            return
        }
        XCTAssertEqual(actual, expected, accuracy: tolerance * max(1, abs(expected)), label)
    }

    private func assertClickPrimitives(
        _ actual: [StudioRenderClickPrimitive],
        _ expected: [ClickPrimitiveFixture],
        tolerance: Double,
        label: String
    ) {
        XCTAssertEqual(actual.count, expected.count, "\(label) primitive count")
        for index in 0..<min(actual.count, expected.count) {
            let want = expected[index]
            let name = "\(label) primitive \(index) (\(want.kind))"
            switch actual[index] {
            case .ring(let center, let radius, let strokeWidth, let opacity):
                guard want.kind == "ring" else {
                    XCTFail("\(name): drawn as a ring")
                    continue
                }
                assertClose(Double(center.x), want.x, tolerance: tolerance, "\(name) x")
                assertClose(Double(center.y), want.y, tolerance: tolerance, "\(name) y")
                assertClose(radius, want.radius, tolerance: tolerance, "\(name) radius")
                assertClose(strokeWidth, want.stroke, tolerance: tolerance, "\(name) stroke")
                assertClose(opacity, want.alpha, tolerance: tolerance, "\(name) alpha")
            case .disc(let center, let radius, let opacity):
                guard want.kind == "disc" else {
                    XCTFail("\(name): drawn as a disc")
                    continue
                }
                assertClose(Double(center.x), want.x, tolerance: tolerance, "\(name) x")
                assertClose(Double(center.y), want.y, tolerance: tolerance, "\(name) y")
                assertClose(radius, want.radius, tolerance: tolerance, "\(name) radius")
                assertClose(opacity, want.alpha, tolerance: tolerance, "\(name) alpha")
            case .line(let from, let to, let strokeWidth, let opacity):
                guard want.kind == "line" else {
                    XCTFail("\(name): drawn as a line")
                    continue
                }
                assertClose(Double(from.x), want.x1, tolerance: tolerance, "\(name) x1")
                assertClose(Double(from.y), want.y1, tolerance: tolerance, "\(name) y1")
                assertClose(Double(to.x), want.x2, tolerance: tolerance, "\(name) x2")
                assertClose(Double(to.y), want.y2, tolerance: tolerance, "\(name) y2")
                assertClose(strokeWidth, want.stroke, tolerance: tolerance, "\(name) stroke")
                assertClose(opacity, want.alpha, tolerance: tolerance, "\(name) alpha")
            case .chip(let center, let width, let height, let rotation, let opacity, let hue):
                guard want.kind == "chip" else {
                    XCTFail("\(name): drawn as a chip")
                    continue
                }
                assertClose(Double(center.x), want.x, tolerance: tolerance, "\(name) x")
                assertClose(Double(center.y), want.y, tolerance: tolerance, "\(name) y")
                assertClose(width, want.width, tolerance: tolerance, "\(name) width")
                assertClose(height, want.height, tolerance: tolerance, "\(name) height")
                assertClose(rotation, want.rotation, tolerance: tolerance, "\(name) rotation")
                assertClose(opacity, want.alpha, tolerance: tolerance, "\(name) alpha")
                assertClose(hue, want.hue, tolerance: tolerance, "\(name) hue")
            }
        }
    }

    // MARK: - Fixtures

    private func fixtureFiles(in folder: String) throws -> [URL] {
        let url = repoRoot()
            .appendingPathComponent("shared", isDirectory: true)
            .appendingPathComponent("studio", isDirectory: true)
            .appendingPathComponent("fixtures", isDirectory: true)
            .appendingPathComponent(folder, isDirectory: true)
        guard FileManager.default.fileExists(atPath: url.path) else { return [] }
        return try FileManager.default.contentsOfDirectory(at: url, includingPropertiesForKeys: nil)
            .filter { $0.pathExtension.lowercased() == "json" }
            .sorted { $0.lastPathComponent < $1.lastPathComponent }
    }

    // This file lives at <repo>/mac/TinyClipsTests/, so the repository root is three levels up.
    private func repoRoot() -> URL {
        URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
    }

    private struct RecordingFixture: Decodable {
        var duration: Double
        var first: StudioScene
        var cameraCorners: [StudioCameraCornerEvent]
        var markers: [StudioLayoutMarker]
        var expected: [StudioScene]
    }

    private struct CursorFixture: Decodable {
        struct Canvas: Decodable {
            var width: Double
            var height: Double
        }

        struct Expected: Decodable {
            var x: Double
            var y: Double
            var shape: String
            var opacity: Double
            var rect: StudioRect
        }

        struct Case: Decodable {
            var time: Double
            var canvas: Canvas
            var expected: Expected?
        }

        var project: StudioProject
        var events: StudioEvents
        var cases: [Case]
    }

    private struct ClickPrimitiveFixture: Decodable {
        var kind: String
        var x: Double?
        var y: Double?
        var x1: Double?
        var y1: Double?
        var x2: Double?
        var y2: Double?
        var radius: Double?
        var stroke: Double?
        var width: Double?
        var height: Double?
        var rotation: Double?
        var alpha: Double
        var hue: Double?
    }

    private struct ClickEffectsFixture: Decodable {
        struct Point: Decodable {
            var x: Double
            var y: Double
        }

        struct Case: Decodable {
            var style: String
            var clickTime: Double
            var center: Point
            var diameter: Double
            var strokeWidth: Double
            var opacity: Double
            var progress: Double
            var primitives: [ClickPrimitiveFixture]
        }

        var tolerance: Double
        var cases: [Case]
    }

    private struct ClickFrameFixture: Decodable {
        struct Canvas: Decodable {
            var width: Double
            var height: Double
        }

        struct Case: Decodable {
            var time: Double
            var canvas: Canvas
            var primitives: [ClickPrimitiveFixture]
        }

        var project: StudioProject
        var events: StudioEvents
        var cases: [Case]
    }

    private struct ConfettiFixture: Decodable {
        struct Hash: Decodable {
            var input: UInt32
            var hash: UInt32
        }

        struct Seed: Decodable {
            var clickTime: Double
            var seed: UInt32
        }

        struct Random: Decodable {
            var seed: UInt32
            var piece: Int
            var values: [Double]
        }

        struct Hue: Decodable {
            var color: [Int]
            var degrees: Double
            var rgb: [Int]
        }

        var hashes: [Hash]
        var seedOfTime: [Seed]
        var random: [Random]
        var hues: [Hue]
    }

    private struct LayoutFixture: Decodable {
        var project: StudioProject
        var events: StudioEvents?
        var naturalCanvas: StudioRect
        var cases: [LayoutFixtureCase]
    }

    private struct AutoZoomFixture: Decodable {
        var project: StudioProject
        var events: StudioEvents
        var expected: AutoZoomExpected
    }

    private struct AutoZoomExpected: Decodable {
        var zooms: [StudioZoom]
    }

    private struct CanvasFixture: Decodable {
        var cases: [CanvasFixtureCase]
    }

    private struct CanvasFixtureCase: Decodable {
        var natural: StudioRect
        var limit: Double
        var expected: StudioRect
    }

    private struct LayoutFixtureCase: Decodable {
        var time: Double
        var canvas: StudioRect
        var expected: StudioResolvedFrame
    }

    private struct TimeMapFixture: Decodable {
        var sourceDuration: Double
        var edits: StudioEdits
        var expected: TimeMapExpected
    }

    private struct TimeMapExpected: Decodable {
        var outputDuration: Double
        var segments: [StudioTimeSegment]
        var pieces: [StudioTimePiece]
        var sourceToOutput: [TimeMapSourceSample]
        var outputToSource: [TimeMapOutputSample]
    }

    private struct TimeMapSourceSample: Decodable {
        var source: Double
        var output: Double
    }

    private struct TimeMapOutputSample: Decodable {
        var output: Double
        var source: Double
    }
}
