import SwiftUI
import XCTest
@testable import TinyClips

/// Studio styles (docs/studio-style-format.md) against the fixtures Windows is held to as well.
final class StudioStyleTests: XCTestCase {
    // MARK: - Helpers

    private func fixture(_ name: String) throws -> [String: Any] {
        let url = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .deletingLastPathComponent().appendingPathComponent("shared/studio/fixtures/styles/\(name).json")
        return try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: url)) as? [String: Any])
    }

    private func cases(_ name: String) throws -> [[String: Any]] {
        let cases = try XCTUnwrap(fixture(name)["cases"] as? [[String: Any]])
        XCTAssertFalse(cases.isEmpty)
        return cases
    }

    private func value(at path: String, in root: Any) -> Any? {
        var current: Any? = root
        for key in path.split(separator: ".") {
            guard let object = current as? [String: Any], let next = object[String(key)], !(next is NSNull) else { return nil }
            current = next
        }
        return current
    }

    private func merged(_ base: [String: Any], with patch: [String: Any]) -> [String: Any] {
        var result = base
        for (key, value) in patch {
            if let patchObject = value as? [String: Any], let baseObject = result[key] as? [String: Any] {
                result[key] = merged(baseObject, with: patchObject)
            } else {
                result[key] = value
            }
        }
        return result
    }

    private func assertJSON(_ actual: Any?, _ expected: Any, _ label: String, file: StaticString = #filePath, line: UInt = #line) {
        switch expected {
        case let text as String:
            XCTAssertEqual(actual as? String, text, label, file: file, line: line)
        case let number as NSNumber:
            XCTAssertEqual((actual as? NSNumber)?.doubleValue ?? .nan, number.doubleValue, accuracy: 1e-9, label, file: file, line: line)
        default:
            XCTFail("\(label): unexpected fixture value", file: file, line: line)
        }
    }

    private func jsonText(_ object: Any) throws -> String {
        String(decoding: try JSONSerialization.data(withJSONObject: object, options: [.sortedKeys]), as: UTF8.self)
    }

    private func style(body: [String: Any]) throws -> StudioStyle {
        var file = body
        file["format"] = StudioStyleFile.formatName
        file["version"] = 1
        file["name"] = "Fixture"
        return try StudioStyleFile.read(jsonText(file)).style
    }

    private func projectJSON(_ project: StudioProject) throws -> [String: Any] {
        try XCTUnwrap(JSONSerialization.jsonObject(with: StudioJSON.makeEncoder().encode(project)) as? [String: Any])
    }

    private func decodeProject(_ json: [String: Any]) throws -> StudioProject {
        try StudioJSON.makeDecoder().decode(StudioProject.self, from: JSONSerialization.data(withJSONObject: json))
    }

    private func makeProject(duration: Double = 60) -> StudioProject {
        var project = StudioProject(
            id: "00000000-0000-0000-0000-000000000001",
            sources: StudioSources(
                screen: StudioScreenSource(width: 1920, height: 1080, duration: duration),
                camera: StudioCameraSource(width: 640, height: 480, duration: duration)
            ),
            scenes: [StudioScene(layout: .screen)]
        )
        project.canvas.padding = 0
        return project
    }

    /// How many undo steps the model has, leaving it where it was.
    private func undoDepth(_ model: inout StudioEditorModel) -> Int {
        var depth = 0
        while model.canUndo {
            model.undo()
            depth += 1
        }
        for _ in 0..<depth {
            model.redo()
        }
        return depth
    }

    // MARK: - Style files

    func testStyleFileFixtures() throws {
        for testCase in try cases("style-file") {
            let name = try XCTUnwrap(testCase["name"] as? String)
            var file = try XCTUnwrap(testCase["file"] as? [String: Any])
            for (repeatKey, field) in [("nameRepeat", "name"), ("descriptionRepeat", "description")] {
                if let repeated = file.removeValue(forKey: repeatKey) as? [String: Any] {
                    let count = try XCTUnwrap(repeated["count"] as? Int)
                    file[field] = String(repeating: try XCTUnwrap(repeated["text"] as? String), count: count)
                }
            }
            let text = try jsonText(file)
            let expected = try XCTUnwrap(testCase["expected"] as? [String: Any])

            guard expected["valid"] as? Bool == true else {
                let needle = try XCTUnwrap(expected["error"] as? String).lowercased()
                XCTAssertThrowsError(try StudioStyleFile.read(text), name) { error in
                    XCTAssertTrue(error.localizedDescription.lowercased().contains(needle), "\(name): \(error.localizedDescription)")
                }
                continue
            }

            let parsed = try StudioStyleFile.read(text)
            let written = try parsed.write()
            let writtenJSON = try JSONSerialization.jsonObject(with: Data(written.utf8))
            for (path, expectedValue) in try XCTUnwrap(expected["written"] as? [String: Any]) {
                assertJSON(value(at: path, in: writtenJSON), expectedValue, "\(name): \(path)")
            }
            for path in expected["absent"] as? [String] ?? [] {
                XCTAssertNil(value(at: path, in: writtenJSON), "\(name): \(path) must be absent")
            }
            XCTAssertTrue(written.hasSuffix("}\n"), name)
            XCTAssertEqual(try StudioStyleFile.read(written), parsed, name)
            XCTAssertEqual(try parsed.write(), written, "\(name): writing is stable")
        }
    }

    func testRangeFixtureCasesRun() throws {
        let names = try cases("style-file").compactMap { $0["name"] as? String }
        XCTAssertTrue(names.contains("values-above-their-range-are-clamped"))
        XCTAssertTrue(names.contains("values-below-their-range-are-clamped"))
    }

    func testClicksAreClampedToTheContractRangesOnEveryPath() throws {
        var wild = StudioStyle()
        wild.clicks.size = .infinity
        wild.clicks.strokeWidth = .nan
        wild.clicks.opacity = 5
        wild.clicks.duration = -3
        let clamped = wild.normalized().clicks
        let defaults = StudioStyle().clicks
        XCTAssertEqual(clamped.size, defaults.size)
        XCTAssertEqual(clamped.strokeWidth, defaults.strokeWidth)
        XCTAssertEqual(clamped.opacity, 1)
        XCTAssertEqual(clamped.duration, 0.1)

        var project = makeProject()
        wild.clicks.size = 999
        wild.clicks.strokeWidth = 0
        wild.apply(to: &project, sections: [.clicks])
        XCTAssertEqual(project.overlays.clicks.size, 200)
        XCTAssertEqual(project.overlays.clicks.strokeWidth, 1)
        XCTAssertEqual(project.overlays.clicks.opacity, 1)
        XCTAssertEqual(project.overlays.clicks.duration, 0.1)

        let saved = StudioSavedStyle(id: UUID(), name: "Wild", style: wild)
        XCTAssertEqual(saved.style.clicks.size, 200)
    }

    func testFileBytesRefuseAnOversizedFileBeforeReadingIt() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        addTeardownBlock { try? FileManager.default.removeItem(at: folder) }
        let big = folder.appendingPathComponent("big.json")
        try Data(count: StudioStyleFile.maxFileBytes + 1).write(to: big)
        XCTAssertThrowsError(try StudioStyleFile.bytes(of: big)) {
            XCTAssertEqual(($0 as? StudioStyleInvalid)?.message, "The style file is larger than 1 MB.")
        }
        let small = folder.appendingPathComponent("small.json")
        let text = try jsonText(["format": StudioStyleFile.formatName, "version": 1, "name": "A"])
        try Data(text.utf8).write(to: small)
        XCTAssertEqual(try StudioStyleFile.read(data: StudioStyleFile.bytes(of: small)).name, "A")
    }

    func testStyleFileRejectsBadInputWithTheFieldInTheMessage() throws {
        func message(_ changes: [String: Any]) throws -> String {
            let base: [String: Any] = ["format": StudioStyleFile.formatName, "version": 1, "name": "A"]
            do {
                _ = try StudioStyleFile.read(jsonText(base.merging(changes) { $1 }))
                XCTFail("Expected the file to be rejected")
                return ""
            } catch let error as StudioStyleInvalid {
                return error.message
            }
        }
        XCTAssertTrue(try message(["camera": ["mirror": "yes"]]).contains("camera.mirror"))
        XCTAssertTrue(try message(["canvas": ["background": ["primary": 5]]]).contains("canvas.background.primary"))
        XCTAssertTrue(try message(["clicks": []]).contains("clicks"))
        XCTAssertTrue(try message(["version": "1"]).contains("version"))

        XCTAssertThrowsError(try StudioStyleFile.read("{")) { XCTAssertNotNil($0 as? StudioStyleInvalid) }
        XCTAssertThrowsError(try StudioStyleFile.read("[]")) { XCTAssertNotNil($0 as? StudioStyleInvalid) }
    }

    func testStyleFileTreatsMalformedMarkDefaultsAsUnset() throws {
        let malformedKinds = try StudioStyleFile.read(jsonText([
            "format": StudioStyleFile.formatName,
            "version": 1,
            "name": "Lenient marks",
            "canvas": [
                "markDefaults": [
                    "arrow": ["fill": 5],
                    "line": "not an object",
                    "pointer": ["fillOpacity": "not a number"],
                    "shape": ["shapeFillOpacity": "not a number"],
                    "callout": ["calloutShape": 3],
                ],
            ],
        ]))
        XCTAssertTrue(malformedKinds.style.canvas.markDefaults.isEmpty)

        let malformedRoot = try StudioStyleFile.read(jsonText([
            "format": StudioStyleFile.formatName,
            "version": 1,
            "name": "Missing marks",
            "canvas": ["markDefaults": "not an object"],
        ]))
        XCTAssertTrue(malformedRoot.style.canvas.markDefaults.isEmpty)
    }

    func testNewerVersionIsFlagged() throws {
        let text = try jsonText(["format": StudioStyleFile.formatName, "version": 2, "name": "A"])
        XCTAssertThrowsError(try StudioStyleFile.read(text)) { error in
            let invalid = error as? StudioStyleInvalid
            XCTAssertEqual(invalid?.isNewerVersion, true)
            XCTAssertTrue(invalid?.message.contains("newer version") == true)
        }
    }

    func testStyleFileBytesAreCappedAndMustBeUTF8() throws {
        let valid = try StudioStyleFile(name: "Bytes", style: .builtIn).write()
        XCTAssertEqual(try StudioStyleFile.read(data: Data(valid.utf8)).name, "Bytes")
        XCTAssertEqual(try StudioStyleFile.read(data: Data([0xEF, 0xBB, 0xBF] + Array(valid.utf8))).name, "Bytes")

        var oversized = valid
        oversized.removeLast(2)
        oversized += ",\"padding\":\"" + String(repeating: "x", count: StudioStyleFile.maxFileBytes) + "\"}\n"
        XCTAssertThrowsError(try StudioStyleFile.read(data: Data(oversized.utf8))) {
            XCTAssertTrue(($0 as? StudioStyleInvalid)?.message.contains("1 MB") == true)
        }
        XCTAssertThrowsError(try StudioStyleFile.read(oversized))
        XCTAssertThrowsError(try StudioStyleFile.read(data: Data([0xFF, 0xFE, 0x00])))
    }

    func testNamesAndDescriptionsOfTheWriter() throws {
        XCTAssertThrowsError(try StudioStyleFile(name: " ", style: .builtIn).write())
        XCTAssertThrowsError(try StudioStyleFile(name: "a\nb", style: .builtIn).write())
        XCTAssertThrowsError(try StudioStyleFile(name: "ok", description: String(repeating: "d", count: 501), style: .builtIn).write())
        let file = try StudioStyleFile.read(StudioStyleFile(name: "  Spaced  ", description: "  ", style: .builtIn).write())
        XCTAssertEqual(file.name, "Spaced")
        XCTAssertNil(file.description)
        XCTAssertEqual(StudioStyleFile.fileName(for: "Product docs"), "Product docs.tinyclips-style.json")
        XCTAssertEqual(StudioStyleFile.fileName(for: "///"), "Style.tinyclips-style.json")
    }

    func testStyleKeepsEveryValueThroughTheFile() throws {
        var style = StudioStyle.builtIn
        style.canvas.aspect = .portrait3x4
        style.canvas.padding = 0.12
        style.canvas.background = .init(style: .solid, primary: "#102030", secondary: nil, gradientDirectionDegrees: 120)
        style.canvas.markDefaults = StudioMarkDefaults(
            arrow: .init(fill: "#111111"),
            line: .init(fill: "#121212"),
            pointer: .init(fill: "#131313", fillOpacity: 0.6),
            shape: .init(fill: "#222222", shapeFill: "#333333", shapeFillOpacity: 0.4),
            callout: .init(fill: "#444444", textColor: "#555555", calloutShape: .thought),
            text: .init(fill: "#666666", textColor: "#777777", fillOpacity: 0.8),
            fadeIn: 0.5,
            fadeOut: 1.25
        )
        style.screen = .init(cornerRadius: 0.07, shadow: 0.2)
        style.camera = .init(shape: .squircle, cornerRadius: 0.3, mirror: false, borderWidth: 0.01,
                             borderColor: "#ABCDEF", shadow: 0.9, cutout: .blur)
        style.clicks = .init(color: "#00FF00", size: 60, strokeWidth: 5, opacity: 0.5, duration: 0.9)
        style.pointer = .init(size: 1.75, smoothing: 0.3, hideWhenIdle: true, idleDelay: 5,
                              clickBounce: true, clickBounceStyle: .press, clickBounceAmount: 0.45)
        style.captions = .init(size: .large, position: .top, appearance: .contrastPanel)

        let file = StudioStyleFile(name: "All", description: "Everything", style: style)
        XCTAssertEqual(try StudioStyleFile.read(file.write()), file)
    }

    func testTheClickStyleIsWrittenOnlyWhenItIsNotTheRingAndAnUnknownOneReadsAsTheRing() throws {
        func writtenClicks(of choice: StudioClickStyle) throws -> [String: Any] {
            var look = StudioStyle.builtIn
            look.clicks.style = choice
            let text = try StudioStyleFile(name: "Clicks", style: look).write()
            let object = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(text.utf8)) as? [String: Any])
            return try XCTUnwrap(object["clicks"] as? [String: Any])
        }
        XCTAssertNil(try writtenClicks(of: .ring)["style"])
        for choice in StudioClickStyle.allCases where choice != .ring {
            XCTAssertEqual(try writtenClicks(of: choice)["style"] as? String, choice.rawValue)
            var look = StudioStyle.builtIn
            look.clicks.style = choice
            let file = StudioStyleFile(name: "Clicks", style: look)
            XCTAssertEqual(try StudioStyleFile.read(file.write()), file)
            XCTAssertEqual(try StudioStyleFile.read(file.write()).style.clicks.style, choice)
        }

        XCTAssertEqual(try style(body: ["clicks": ["style": "sparkle"]]).clicks.style, .ring)
        XCTAssertEqual(try style(body: ["clicks": ["size": 50]]).clicks.style, .ring)
        XCTAssertEqual(try style(body: [:]).clicks.style, .ring)
        XCTAssertThrowsError(try style(body: ["clicks": ["style": 5]])) { error in
            XCTAssertTrue((error as? StudioStyleInvalid)?.message.contains("clicks.style") == true)
        }
    }

    func testApplyingAndCapturingAStyleCarriesTheClickStyleAndThePointerLook() {
        var editor = StudioEditorModel(project: makeProject())
        editor.setCursorOverlayEnabled(false)
        editor.setCursorClickBounceStyle(.spring)
        editor.setCursorClickBounceAmount(0.6)
        XCTAssertEqual(editor.currentStyle.pointer.clickBounceStyle, .spring)
        XCTAssertEqual(editor.currentStyle.pointer.clickBounceAmount, 0.6)

        var look = StudioStyle.builtIn
        look.clicks.style = .burst
        look.pointer = .init(size: 1.5, smoothing: 0.8, hideWhenIdle: true, idleDelay: 4,
                             clickBounce: true, clickBounceStyle: .press, clickBounceAmount: 0.2)
        editor.applyStyle(look, sections: StudioStyleSection.allSections)
        XCTAssertEqual(editor.project.overlays.clicks.style, .burst)
        XCTAssertEqual(editor.currentStyle.clicks.style, .burst)
        XCTAssertEqual(editor.project.overlays.cursor,
                       StudioCursorOverlay(enabled: false, size: 1.5, clickBounce: true, clickBounceStyle: .press,
                                           clickBounceAmount: 0.2, smoothing: 0.8, hideWhenIdle: true, idleDelay: 4),
                       "whether the pointer is shown stays with the project")
        XCTAssertEqual(editor.currentStyle.pointer, look.pointer)

        look.clicks.style = .ring
        look.pointer = .init()
        editor.applyStyle(look, sections: [.clicks])
        XCTAssertEqual(editor.project.overlays.clicks.style, .ring)
        XCTAssertEqual(editor.project.overlays.cursor.clickBounceStyle, .press, "the pointer stays when it is not applied")

        editor.applyStyle(look, sections: [.pointer])
        XCTAssertEqual(editor.project.overlays.cursor, StudioCursorOverlay(enabled: false))
    }

    func testThePointerIsReadClampedAndWrittenWithEveryProperty() throws {
        XCTAssertEqual(try style(body: [:]).pointer, StudioStyle.Pointer())
        XCTAssertEqual(try style(body: ["pointer": NSNull()]).pointer, StudioStyle.Pointer())
        XCTAssertEqual(try style(body: ["pointer": ["clickBounceStyle": "wobble"]]).pointer.clickBounceStyle, .pop)
        XCTAssertEqual(try style(body: ["pointer": ["clickBounce": true]]).pointer,
                       StudioStyle.Pointer(clickBounce: true))
        XCTAssertThrowsError(try style(body: ["pointer": ["clickBounceStyle": 2]])) { error in
            XCTAssertTrue((error as? StudioStyleInvalid)?.message.contains("pointer.clickBounceStyle") == true)
        }
        XCTAssertThrowsError(try style(body: ["pointer": ["hideWhenIdle": "yes"]])) { error in
            XCTAssertTrue((error as? StudioStyleInvalid)?.message.contains("pointer.hideWhenIdle") == true)
        }

        let high = try style(body: ["pointer": ["size": 50, "smoothing": 3, "idleDelay": 60, "clickBounceAmount": 2]]).pointer
        XCTAssertEqual([high.size, high.smoothing, high.idleDelay, high.clickBounceAmount], [10, 1, 10, 0.8])
        let low = try style(body: ["pointer": ["size": 0, "smoothing": -1, "idleDelay": 0, "clickBounceAmount": 0]]).pointer
        XCTAssertEqual([low.size, low.smoothing, low.idleDelay, low.clickBounceAmount], [0.25, 0, 0.5, 0.1])

        var wild = StudioStyle()
        wild.pointer.size = .infinity
        wild.pointer.idleDelay = .nan
        wild.pointer.clickBounceAmount = -.infinity
        XCTAssertEqual(wild.normalized().pointer, StudioStyle.Pointer())

        var look = StudioStyle.builtIn
        look.pointer = .init(size: 2, smoothing: 0.1, hideWhenIdle: true, idleDelay: 3.5,
                             clickBounce: true, clickBounceStyle: .spring, clickBounceAmount: 0.6)
        let file = StudioStyleFile(name: "Pointer", style: look)
        XCTAssertEqual(try StudioStyleFile.read(file.write()), file)

        let text = try StudioStyleFile(name: "Built in", style: .builtIn).write()
        let object = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(text.utf8)) as? [String: Any])
        let pointer = try XCTUnwrap(object["pointer"] as? [String: Any])
        XCTAssertEqual(Set(pointer.keys), ["size", "smoothing", "hideWhenIdle", "idleDelay", "clickBounce",
                                           "clickBounceStyle", "clickBounceAmount"], "every property, defaults too")
        XCTAssertEqual(pointer["clickBounceStyle"] as? String, "pop")
        let order = ["\"clicks\"", "\"pointer\"", "\"captions\""].compactMap { text.range(of: $0)?.lowerBound }
        XCTAssertEqual(order.count, 3)
        XCTAssertEqual(order, order.sorted(), "the pointer is written between the clicks and the captions")
    }

    func testASnapshotTakesThePointerLookButNotWhetherItIsShown() {
        var project = makeProject()
        project.overlays.cursor = StudioCursorOverlay(enabled: false, size: 3, clickBounce: true, clickBounceStyle: .spring,
                                                      clickBounceAmount: 0.5, smoothing: 0.2, hideWhenIdle: true, idleDelay: 6)
        let style = StudioStyle.snapshot(of: project)
        XCTAssertEqual(style.pointer, .init(size: 3, smoothing: 0.2, hideWhenIdle: true, idleDelay: 6,
                                            clickBounce: true, clickBounceStyle: .spring, clickBounceAmount: 0.5))

        var other = makeProject()
        other.overlays.cursor.enabled = true
        style.apply(to: &other, sections: StudioStyleSection.allSections)
        XCTAssertTrue(other.overlays.cursor.enabled)
        XCTAssertEqual(other.overlays.cursor.size, 3)
        XCTAssertEqual(other.overlays.cursor.clickBounceStyle, .spring)
    }

    // MARK: - Apply

    func testApplyFixtures() throws {
        let fixture = try fixture("apply")
        let projectPart = try XCTUnwrap(fixture["project"] as? [String: Any])
        let styleBody = try XCTUnwrap(fixture["style"] as? [String: Any])
        for testCase in try cases("apply") {
            let name = try XCTUnwrap(testCase["name"] as? String)
            var json = merged(try projectJSON(makeProject()), with: projectPart)
            if let patch = testCase["projectPatch"] as? [String: Any] { json = merged(json, with: patch) }
            let style = try style(body: (testCase["style"] as? [String: Any]) ?? styleBody)
            let sections = (testCase["sections"] as? [String]).map { Set($0.compactMap(StudioStyleSection.init(rawValue:))) }
                ?? StudioStyleSection.defaultSections

            var editor = StudioEditorModel(project: try decodeProject(json))
            let report = editor.applyStyle(style, sections: sections)

            let expected = try XCTUnwrap(testCase["expected"] as? [String: Any])
            XCTAssertEqual(report.applied.map(\.rawValue), expected["applied"] as? [String], name)
            let skipped = try XCTUnwrap(expected["skipped"] as? [[String: String]])
            XCTAssertEqual(report.skipped.map { ["section": $0.section.rawValue, "reason": $0.reason.rawValue] }, skipped, name)

            let result = try projectJSON(editor.project)
            for (path, expectedValue) in try XCTUnwrap(expected["values"] as? [String: Any]) {
                assertJSON(value(at: path, in: result), expectedValue, "\(name): \(path)")
            }
            for path in try XCTUnwrap(expected["absent"] as? [String]) {
                XCTAssertNil(value(at: path, in: result), "\(name): \(path) must be absent")
            }
        }
    }

    func testApplyIsOneUndoStepAndUnchangedStateRecordsNothing() {
        var editor = StudioEditorModel(project: makeProject())
        let original = editor.editableState
        var style = StudioStyle.builtIn
        style.canvas.aspect = .square
        style.canvas.padding = 0.2
        style.canvas.background = .init(style: .solid, primary: "#010203", secondary: nil, gradientDirectionDegrees: 45)
        style.canvas.markDefaults.arrow = .init(fill: "#ABCDEF")
        style.screen = .init(cornerRadius: 0.1, shadow: 0.1)
        style.camera.shape = .rectangle
        style.clicks.size = 80
        style.pointer.clickBounce = true
        style.captions.position = .top

        let report = editor.applyStyle(style, sections: StudioStyleSection.allSections)
        XCTAssertEqual(report.applied, StudioStyleSection.allCases)
        XCTAssertTrue(report.skipped.isEmpty)
        XCTAssertEqual(undoDepth(&editor), 1)
        let applied = editor.editableState

        editor.applyStyle(style, sections: StudioStyleSection.allSections)
        XCTAssertEqual(undoDepth(&editor), 1, "the same style again is no edit")
        XCTAssertEqual(editor.editableState, applied)

        editor.undo()
        XCTAssertEqual(editor.editableState, original)
        XCTAssertFalse(editor.canUndo)
        editor.redo()
        XCTAssertEqual(editor.editableState, applied)

        XCTAssertEqual(editor.currentStyle, style.normalized())
    }

    func testApplyNeverTouchesWhatBelongsToTheRecording() throws {
        var project = makeProject()
        project.canvas.size = StudioCanvasSize(width: 1280, height: 720)
        project.canvas.background = StudioBackground(style: .image, preset: nil, primary: "#112233", secondary: "#445566",
                                                     image: "background-0123456789abcdef.png")
        project.screen.crop = StudioRect(x: 0.1, y: 0.1, width: 0.5, height: 0.5)
        project.camera.crop = StudioRect(x: 0.2, y: 0.2, width: 0.5, height: 0.5)
        project.overlays.clicks.enabled = false
        project.overlays.cursor.enabled = false
        project.overlays.captions.enabled = true
        project.captions = StudioCaptions(language: "en", cues: [StudioCaptionCue(id: "c1", start: 1, end: 2, text: "Hello")])
        project.zooms = [StudioZoom(start: 1, end: 2, scale: 2)]
        project.edits = StudioEdits(cuts: [StudioTimeRange(start: 3, end: 4)])
        var editor = StudioEditorModel(project: project)
        _ = editor.addAnnotation(kind: StudioAnnotationKind.arrow, at: 1, events: nil)
        _ = editor.addAnnotation(kind: StudioAnnotationKind.text, at: 1, events: nil)
        let before = editor.project

        var style = StudioStyle.builtIn
        style.canvas.background = .init(style: .solid, primary: "#FF0000", secondary: nil, gradientDirectionDegrees: 10)
        style.canvas.aspect = .portrait9x16
        style.screen = .init(cornerRadius: 0.1, shadow: 0.1)
        style.captions.position = .top
        let report = editor.applyStyle(style)

        XCTAssertEqual(report.applied, [.screen, .camera, .marks, .clicks, .pointer, .captions])
        XCTAssertEqual(report.skipped, [StudioStyleSkippedSection(section: .background, reason: .image)])
        let after = editor.project
        XCTAssertEqual(after.canvas.background, before.canvas.background, "an image background stays")
        XCTAssertEqual(after.canvas.aspect, before.canvas.aspect, "the frame is not part of the default sections")
        XCTAssertEqual(after.canvas.size, before.canvas.size)
        XCTAssertEqual(after.screen.crop, before.screen.crop)
        XCTAssertEqual(after.camera.crop, before.camera.crop)
        XCTAssertEqual(after.overlays.clicks.enabled, false)
        XCTAssertEqual(after.overlays.cursor.enabled, false)
        XCTAssertEqual(after.overlays.captions.enabled, true)
        XCTAssertEqual(after.overlays.annotations, before.overlays.annotations)
        XCTAssertEqual(after.captions, before.captions)
        XCTAssertEqual(after.zooms, before.zooms)
        XCTAssertEqual(after.edits, before.edits)
        XCTAssertEqual(after.scenes, before.scenes)
        XCTAssertEqual(after.audio, before.audio)
        XCTAssertEqual(after.screen.cornerRadius, 0.1)
        XCTAssertEqual(after.overlays.captions.position, .top)
    }

    func testApplyingAStyleToAMultiClipProjectUsesTheSamePathsAsTheInspector() throws {
        var editor = StudioEditorModel(project: makeProject())
        var upgraded = StudioTimelineEditing.timelineProject(from: editor.manifest)
        var second = try XCTUnwrap(upgraded.timeline?.clips.first)
        let firstID = second.id
        second.id = "second"
        second.audio = nil
        upgraded.timeline?.clips.append(second)
        XCTAssertFalse(StudioStyleChanges.isMultiClip(editor.manifest))
        editor.applyAutomationProject(upgraded)
        // The editor's project is the selected clip's projection and has no timeline; the manifest does.
        XCTAssertNil(editor.project.timeline)
        XCTAssertTrue(StudioStyleChanges.isMultiClip(editor.manifest))
        let firstScreen = editor.project.screen
        let firstClicks = editor.project.overlays.clicks
        editor.selectClip(id: "second")
        let original = editor.editableState
        let depth = undoDepth(&editor)

        var style = StudioStyle.builtIn
        style.canvas.background = .init(style: .solid, primary: "#010203", secondary: nil, gradientDirectionDegrees: 45)
        style.canvas.markDefaults.arrow = .init(fill: "#ABCDEF")
        style.screen = .init(cornerRadius: 0.05, shadow: 0.1)
        style.clicks.size = 70
        let report = editor.applyStyle(style)

        XCTAssertEqual(report.applied, [.background, .screen, .camera, .marks, .clicks, .pointer, .captions])
        XCTAssertEqual(editor.manifest.canvas.background.primary, "#010203")
        XCTAssertEqual(editor.manifest.canvas.markDefaults.arrow.fill, "#ABCDEF")
        XCTAssertEqual(editor.project.screen.cornerRadius, 0.05)
        XCTAssertEqual(editor.project.overlays.clicks.size, 70)
        XCTAssertEqual(undoDepth(&editor), depth + 1)

        editor.selectClip(id: firstID)
        XCTAssertEqual(editor.project.screen, firstScreen, "the other clip keeps its own screen")
        XCTAssertEqual(editor.project.overlays.clicks, firstClicks, "and its own click look")
        XCTAssertEqual(editor.project.canvas.background.primary, "#010203", "the canvas is shared")

        editor.selectClip(id: "second")
        editor.undo()
        XCTAssertEqual(editor.editableState, original)
    }

    func testApplyingCaptionsGoesToTheFinishedTrackWhileItIsActive() throws {
        var editor = StudioEditorModel(project: makeProject())
        var upgraded = StudioTimelineEditing.timelineProject(from: editor.manifest)
        let cue = StudioCaptionCue(id: "c1", start: 0, end: 1, text: "Hi")
        let mix = try StudioFinishedCaptionTrack.fingerprint(upgraded)
        upgraded.timeline?.finishedCaptions = StudioFinishedCaptions(active: true, cues: [cue], reviewedMix: mix)
        editor.applyAutomationProject(upgraded)
        XCTAssertTrue(editor.usesFinishedCaptions)
        let projectCaptions = editor.project.overlays.captions
        let depth = undoDepth(&editor)

        var style = StudioStyle.builtIn
        style.captions = .init(size: .large, position: .top, appearance: .contrastPanel)
        let report = editor.applyStyle(style, sections: [.captions, .screen])

        XCTAssertEqual(report.applied, [.screen, .captions])
        let track = try XCTUnwrap(editor.manifest.timeline?.finishedCaptions)
        XCTAssertEqual(track.overlay.position, .top)
        XCTAssertEqual(track.overlay.appearance, .contrastPanel)
        XCTAssertEqual(track.cues, [cue])
        XCTAssertEqual(editor.project.overlays.captions, projectCaptions)
        XCTAssertEqual(editor.currentStyle.captions, style.captions)
        XCTAssertEqual(undoDepth(&editor), depth + 1)
    }

    func testBackgroundSectionIsAppliedWithoutAPreset() {
        var project = makeProject()
        project.canvas.background.preset = "ocean"
        var editor = StudioEditorModel(project: project)
        var style = StudioStyle.builtIn
        style.canvas.background.primary = "#123456"
        editor.applyStyle(style, sections: [.background])
        XCTAssertNil(editor.project.canvas.background.preset)
        XCTAssertEqual(editor.project.canvas.background.primary, "#123456")
    }

    // MARK: - Mark defaults

    func testMarkDefaultsAreReadNormalizedAndWrittenWithTheirUnknownProperties() throws {
        var json = try projectJSON(makeProject())
        var canvas = try XCTUnwrap(json["canvas"] as? [String: Any])
        XCTAssertNil(canvas["markDefaults"], "no defaults, no property")
        canvas["markDefaults"] = [
            "arrow": ["fill": "#f97316", "future": 1],
            "shape": ["fill": "red", "shapeFill": "#12345678", "shapeFillOpacity": 7],
            "callout": [String: Any](),
            "text": ["fillOpacity": -1, "textColor": "#abcdef"],
            "newKind": ["x": 1],
        ] as [String: Any]
        json["canvas"] = canvas

        let project = try decodeProject(json)
        let defaults = project.canvas.markDefaults
        XCTAssertEqual(defaults.arrow.fill, "#F97316")
        XCTAssertEqual(defaults.arrow.extra["future"], .number(1))
        XCTAssertNil(defaults.shape.fill)
        XCTAssertNil(defaults.shape.shapeFill, "an alpha color reads as unset")
        XCTAssertEqual(defaults.shape.shapeFillOpacity, 1)
        XCTAssertTrue(defaults.callout.isEmpty)
        XCTAssertEqual(defaults.text.fillOpacity, 0)
        XCTAssertEqual(defaults.text.textColor, "#ABCDEF")
        XCTAssertEqual(defaults.extra["newKind"], .object(["x": .number(1)]))

        let written = try projectJSON(project)
        XCTAssertEqual(value(at: "canvas.markDefaults.arrow.fill", in: written) as? String, "#F97316")
        XCTAssertEqual(value(at: "canvas.markDefaults.arrow.future", in: written) as? Int, 1)
        XCTAssertEqual(value(at: "canvas.markDefaults.newKind.x", in: written) as? Int, 1)
        XCTAssertEqual(value(at: "canvas.markDefaults.text.textColor", in: written) as? String, "#ABCDEF")
        XCTAssertNil(value(at: "canvas.markDefaults.callout", in: written), "an empty kind is omitted")
        XCTAssertNil(value(at: "canvas.markDefaults.shape.fill", in: written))
        XCTAssertEqual(try decodeProject(written), project)
    }

    func testLinePointerAndCalloutShapeDefaultsAreReadNormalizedAndWritten() throws {
        var json = try projectJSON(makeProject())
        var canvas = try XCTUnwrap(json["canvas"] as? [String: Any])
        canvas["markDefaults"] = [
            "line": ["fill": "#12abef", "future": 1],
            "pointer": ["fill": "#ffffff", "fillOpacity": 0.5, "future": 2],
            "callout": ["fill": "#444444", "calloutShape": "thought"],
        ] as [String: Any]
        json["canvas"] = canvas

        let project = try decodeProject(json)
        let defaults = project.canvas.markDefaults
        XCTAssertEqual(defaults.line.fill, "#12ABEF")
        XCTAssertEqual(defaults.line.extra["future"], .number(1))
        XCTAssertEqual(defaults.pointer.fill, "#FFFFFF")
        XCTAssertEqual(defaults.pointer.fillOpacity, 0.5)
        XCTAssertEqual(defaults.pointer.extra["future"], .number(2))
        XCTAssertEqual(defaults.callout.calloutShape, .thought)

        let written = try projectJSON(project)
        XCTAssertEqual(value(at: "canvas.markDefaults.line.fill", in: written) as? String, "#12ABEF")
        XCTAssertEqual(value(at: "canvas.markDefaults.line.future", in: written) as? Int, 1)
        XCTAssertEqual(value(at: "canvas.markDefaults.pointer.fill", in: written) as? String, "#FFFFFF")
        XCTAssertEqual(value(at: "canvas.markDefaults.pointer.fillOpacity", in: written) as? Double, 0.5)
        XCTAssertEqual(value(at: "canvas.markDefaults.pointer.future", in: written) as? Int, 2)
        XCTAssertEqual(value(at: "canvas.markDefaults.callout.calloutShape", in: written) as? String, "thought")
        XCTAssertEqual(try decodeProject(written), project)

        canvas["markDefaults"] = [
            "line": ["fill": "red"],
            "pointer": ["fillOpacity": 7],
            "callout": ["calloutShape": "hexagon"],
        ] as [String: Any]
        json["canvas"] = canvas
        let lenient = try decodeProject(json).canvas.markDefaults
        XCTAssertNil(lenient.line.fill, "a color that is not #RRGGBB reads as unset")
        XCTAssertEqual(lenient.pointer.fillOpacity, 1, "an opacity is clamped")
        XCTAssertNil(lenient.callout.calloutShape, "a shape that is not known reads as unset")
        XCTAssertTrue(lenient.callout.isEmpty)
        canvas["markDefaults"] = ["callout": ["calloutShape": 3]] as [String: Any]
        json["canvas"] = canvas
        XCTAssertTrue(try decodeProject(json).canvas.markDefaults.isEmpty, "a shape that is not a string reads as unset")
    }

    func testProjectMarkDefaultsTreatMalformedRootKindsAndPropertiesAsUnset() throws {
        var json = try projectJSON(makeProject())
        var canvas = try XCTUnwrap(json["canvas"] as? [String: Any])
        canvas["markDefaults"] = "not an object"
        json["canvas"] = canvas
        XCTAssertTrue(try decodeProject(json).canvas.markDefaults.isEmpty)

        canvas["markDefaults"] = [
            "arrow": 5,
            "line": ["fill": 5],
            "pointer": ["fillOpacity": "not a number"],
            "shape": ["shapeFill": false],
            "callout": ["textColor": ["not", "a color"]],
            "text": ["fillOpacity": NSNull()],
        ] as [String: Any]
        json["canvas"] = canvas
        XCTAssertTrue(try decodeProject(json).canvas.markDefaults.isEmpty)
    }

    @MainActor
    func testScreenshotGradientsSurvivePortableStylesAndNativeV4() throws {
        let base = ScreenshotStylePalette.builtIn
        let palette = try ScreenshotStylePalette.parse(["marks": ["style": "berry", "fill": "#FFD500"]], over: .project(base))
        var screenshot = palette.expand(over: base)
        XCTAssertFalse(ScreenshotStylePalette.isCustomized(screenshot))
        XCTAssertNil(screenshot.tools.strokes[EditTool.pencil.settingID]?.gradient)
        XCTAssertEqual(screenshot.tools.strokes["heart"]?.gradient, .berry)
        screenshot.tools.strokes["arrow"]?.gradient = .lagoon
        screenshot.tools.strokes["line"]?.gradient = .sunrise
        let style = StudioStyleFromScreenshot.map(screenshot).style
        let portable = try StudioStyleFile.read(StudioStyleFile(name: "Marks", style: style).write())
        let native = try Data(contentsOf: StudioPlanFixtures.url("../timeline/native-recording-v4.json"))
        var project = try StudioJSON.makeDecoder().decode(StudioProject.self, from: native)
        project.canvas.markDefaults = portable.style.canvas.markDefaults
        let saved = try projectJSON(project)
        XCTAssertEqual(value(at: "canvas.markDefaults.shape.style", in: saved) as? String, "berry")
        let reopened = try decodeProject(saved)
        XCTAssertEqual(reopened.schemaVersion, 4)
        var defaults = reopened.canvas.markDefaults
        var heart = StudioAnnotation(kind: StudioAnnotationKind.heart, fill: "#FFFFFF")
        heart.applyMarkDefaults(defaults)
        XCTAssertEqual(heart.style, .berry)
        XCTAssertEqual(heart.fill, "")
        XCTAssertEqual(heart.shapeFill, "#FFD500")
        var line = StudioAnnotation(kind: StudioAnnotationKind.line)
        line.applyMarkDefaults(defaults)
        XCTAssertEqual(line.style, .sunrise)
        defaults.line = .init()
        line.applyMarkDefaults(defaults)
        XCTAssertEqual(line.style, .lagoon)
        defaults.line.fill = "#ABCDEF"
        line.applyMarkDefaults(defaults)
        XCTAssertEqual(line.fill, "#ABCDEF")
        XCTAssertThrowsError(try ScreenshotStylePalette.parse(["marks": ["style": "red"]], over: palette))
        XCTAssertThrowsError(try AutomationCommandRouter.validateMarkDefaults(in: ["canvas": ["markDefaults": ["arrow": ["style": "other"]]]]))
    }

    @MainActor
    func testIndependentGradientsSurvivePaletteStyleAndV4Conversion() throws {
        let base = ScreenshotStylePalette.builtIn
        let stroke: [String: Any] = ["start": "#112233", "end": "#445566", "angle": 123.5]
        let inside = ["start": "#FF00FF", "end": "#123ABC"]
        let marks: [String: Any] = ["strokeGradient": stroke, "fillGradient": inside, "fill": "#12345680"]
        let palette = try ScreenshotStylePalette.parse(["marks": marks], over: .project(base))
        let look = palette.expand(over: base)
        XCTAssertEqual(try ScreenshotStylePalette.parse(ScreenshotStylePalette.project(look).json, over: .project(base)), palette)
        XCTAssertNil(look.tools.strokes["checkmark"]?.fillGradient)
        let style = StudioStyleFromScreenshot.map(look).style
        let file = try StudioStyleFile.read(StudioStyleFile(name: "Ink", style: style).write())
        var project = try StudioJSON.makeDecoder().decode(StudioProject.self, from: Data(contentsOf: StudioPlanFixtures.url("../timeline/native-recording-v4.json")))
        project.canvas.markDefaults = file.style.canvas.markDefaults
        let defaults = try decodeProject(projectJSON(project)).canvas.markDefaults
        var heart = StudioAnnotation(kind: "heart")
        heart.applyMarkDefaults(defaults)
        XCTAssertEqual(heart.inkGradient, MarkGradient(start: "#112233", end: "#445566", angle: 123.5))
        XCTAssertEqual(heart.fillGradient, MarkGradient(start: "#FF00FF", end: "#123ABC"))
        XCTAssertEqual(heart.shapeFillOpacity, 128.0 / 255, accuracy: 0.005)
        XCTAssertEqual(defaults.arrow.strokeGradient, heart.strokeGradient)
        XCTAssertEqual(defaults.line.strokeGradient, heart.strokeGradient)
        XCTAssertEqual(try StudioJSON.makeDecoder().decode(StudioAnnotation.self, from: StudioJSON.makeEncoder().encode(heart)), heart)
        XCTAssertNoThrow(try AutomationCommandRouter.validateAnnotationLenses(in: ["overlays": ["annotations": [["kind": "heart", "strokeGradient": stroke, "fillGradient": inside]]]]))
        XCTAssertThrowsError(try AutomationCommandRouter.validateAnnotationLenses(in: ["overlays": ["annotations": [["kind": "redact", "strokeGradient": stroke]]]]))
        XCTAssertThrowsError(try AutomationCommandRouter.validateMarkDefaults(in: ["canvas": ["markDefaults": ["line": ["fillGradient": inside]]]]))
        XCTAssertThrowsError(try ScreenshotStylePalette.parse(["marks": ["strokeGradient": ["start": "#ABCDEF"]]], over: palette))
    }

    func testANewLineTakesItsOwnColorOrTheArrowsAndANewPointerAndCalloutTakeTheirs() throws {
        var project = makeProject()
        project.canvas.markDefaults = StudioMarkDefaults(
            arrow: .init(fill: "#111111"),
            pointer: .init(fill: "#131313", fillOpacity: 0.6),
            callout: .init(calloutShape: .oval)
        )
        var editor = StudioEditorModel(project: project)
        func added(_ kind: String) throws -> StudioAnnotation {
            let index = try XCTUnwrap(editor.addAnnotation(kind: kind, at: 1, events: nil).index)
            return editor.project.overlays.annotations[index]
        }
        XCTAssertEqual(try added(StudioAnnotationKind.line).fill, "#111111", "with no color of its own a line takes the arrow's")
        let pointer = try added(StudioAnnotationKind.pointer)
        XCTAssertEqual(pointer.fill, "#131313")
        XCTAssertEqual(pointer.fillOpacity, 0.6)
        XCTAssertEqual(try added(StudioAnnotationKind.callout).calloutShape, .oval)
        XCTAssertEqual(try added(StudioAnnotationKind.text).calloutShape, .rectangle, "only a callout has a shape")
        XCTAssertNil(try added(StudioAnnotationKind.arrow).fillOpacity)

        project.canvas.markDefaults.line = .init(fill: "#121212")
        var own = StudioEditorModel(project: project)
        let index = try XCTUnwrap(own.addAnnotation(kind: StudioAnnotationKind.line, at: 1, events: nil).index)
        XCTAssertEqual(own.project.overlays.annotations[index].fill, "#121212")
    }

    func testASnapshotAndTheStyleFileKeepTheLinePointerAndCalloutShapeDefaults() throws {
        var project = makeProject()
        project.canvas.markDefaults = StudioMarkDefaults(
            line: .init(fill: "#121212", extra: ["future": .bool(true)]),
            pointer: .init(fill: "#131313", fillOpacity: 0.6),
            callout: .init(calloutShape: .oval)
        )
        let style = StudioStyle.snapshot(of: project)
        XCTAssertEqual(style.canvas.markDefaults.line, .init(fill: "#121212"))
        XCTAssertEqual(style.canvas.markDefaults.pointer, .init(fill: "#131313", fillOpacity: 0.6))
        XCTAssertEqual(style.canvas.markDefaults.callout, .init(calloutShape: .oval))

        let text = try StudioStyleFile(name: "Marks", description: "Lines and pointers", style: style).write()
        let written = try JSONSerialization.jsonObject(with: Data(text.utf8))
        XCTAssertEqual(value(at: "canvas.markDefaults.line.fill", in: written) as? String, "#121212")
        XCTAssertEqual(value(at: "canvas.markDefaults.pointer.fillOpacity", in: written) as? Double, 0.6)
        XCTAssertEqual(value(at: "canvas.markDefaults.callout.calloutShape", in: written) as? String, "oval")
        XCTAssertNil(value(at: "canvas.markDefaults.arrow", in: written))
    }

    func testEmptyMarkDefaultsAreOmitted() throws {
        var json = try projectJSON(makeProject())
        var canvas = try XCTUnwrap(json["canvas"] as? [String: Any])
        canvas["markDefaults"] = ["arrow": [String: Any](), "shape": ["fill": "nope"]] as [String: Any]
        json["canvas"] = canvas
        let project = try decodeProject(json)
        XCTAssertTrue(project.canvas.markDefaults.isEmpty)
        XCTAssertNil(value(at: "canvas.markDefaults", in: try projectJSON(project)))
    }

    func testMarkDefaultFadesAreReadClampedAndWrittenOnlyWhenSet() throws {
        var json = try projectJSON(makeProject())
        var canvas = try XCTUnwrap(json["canvas"] as? [String: Any])
        canvas["markDefaults"] = ["fadeIn": 0.5, "fadeOut": 9] as [String: Any]
        json["canvas"] = canvas
        let project = try decodeProject(json)
        XCTAssertEqual(project.canvas.markDefaults.fadeIn, 0.5)
        XCTAssertEqual(project.canvas.markDefaults.fadeOut, 3, "a fade is at most 3 seconds")
        XCTAssertTrue(project.canvas.markDefaults.extra.isEmpty)
        let written = try projectJSON(project)
        XCTAssertEqual(value(at: "canvas.markDefaults.fadeIn", in: written) as? Double, 0.5)
        XCTAssertEqual(value(at: "canvas.markDefaults.fadeOut", in: written) as? Double, 3)
        XCTAssertEqual(try decodeProject(written), project)

        for lenient in [["fadeIn": "slow", "fadeOut": 0], ["fadeIn": -1, "fadeOut": NSNull()]] as [[String: Any]] {
            canvas["markDefaults"] = lenient
            json["canvas"] = canvas
            let decoded = try decodeProject(json)
            XCTAssertTrue(decoded.canvas.markDefaults.isEmpty, "\(lenient) is no fade")
            XCTAssertNil(value(at: "canvas.markDefaults", in: try projectJSON(decoded)))
        }
    }

    func testNewAnnotationsButARedactionTakeTheDefaultFadesAndCopiesKeepTheirOwn() throws {
        var project = makeProject()
        project.canvas.markDefaults = StudioMarkDefaults(fadeIn: 0.5, fadeOut: 1.25)
        var editor = StudioEditorModel(project: project)
        let kinds = StudioAnnotationKind.known.filter { !StudioAnnotationKind.isMedia($0) }
        for kind in kinds {
            let index = try XCTUnwrap(editor.addAnnotation(kind: kind, at: 1, events: nil).index, kind)
            let annotation = editor.project.overlays.annotations[index]
            let fades = kind == StudioAnnotationKind.redact ? [0, 0] : [0.5, 1.25]
            XCTAssertEqual([annotation.fadeIn, annotation.fadeOut], fades, kind)
        }

        let arrow = try XCTUnwrap(editor.addAnnotation(kind: StudioAnnotationKind.arrow, at: 1, events: nil).index)
        _ = editor.setAnnotationFadeIn(at: arrow, to: 0)
        _ = editor.setAnnotationFadeOut(at: arrow, to: 7)
        XCTAssertEqual(editor.project.overlays.annotations[arrow].fadeIn, 0)
        XCTAssertEqual(editor.project.overlays.annotations[arrow].fadeOut, 3, "a fade is at most 3 seconds")
        let copy = try XCTUnwrap(editor.duplicateAnnotation(at: arrow).index)
        XCTAssertEqual(editor.project.overlays.annotations[copy].fadeIn, 0, "a duplicate keeps its own fades")
        XCTAssertEqual(editor.project.overlays.annotations[copy].fadeOut, 3)
        let transfer = try editor.annotationTransfer(at: arrow)
        let pasted = try XCTUnwrap(editor.pasteAnnotation(transfer, at: 1).index)
        XCTAssertEqual(editor.project.overlays.annotations[pasted].fadeIn, 0, "a paste keeps its own fades")
        XCTAssertEqual(editor.project.overlays.annotations[pasted].fadeOut, 3)

        let redact = try XCTUnwrap(editor.addAnnotation(kind: StudioAnnotationKind.redact, at: 1, events: nil).index)
        XCTAssertFalse(editor.setAnnotationFadeIn(at: redact, to: 1).changed, "a redaction never fades")
        XCTAssertEqual(editor.project.overlays.annotations[redact].fadeIn, 0)
    }

    func testASnapshotTheStyleFileAndApplyingMarksCarryTheFades() throws {
        var project = makeProject()
        project.canvas.markDefaults = StudioMarkDefaults(arrow: .init(fill: "#111111"), fadeIn: 0.5)
        let style = StudioStyle.snapshot(of: project)
        XCTAssertEqual(style.canvas.markDefaults.fadeIn, 0.5)
        XCTAssertNil(style.canvas.markDefaults.fadeOut)

        let text = try StudioStyleFile(name: "Fades", style: style).write()
        let written = try JSONSerialization.jsonObject(with: Data(text.utf8))
        XCTAssertEqual(value(at: "canvas.markDefaults.fadeIn", in: written) as? Double, 0.5)
        XCTAssertNil(value(at: "canvas.markDefaults.fadeOut", in: written), "no fade is not written")
        XCTAssertEqual(try StudioStyleFile.read(text).style.canvas.markDefaults, style.canvas.markDefaults)

        var target = makeProject()
        target.canvas.markDefaults = StudioMarkDefaults(fadeOut: 1)
        var editor = StudioEditorModel(project: target)
        editor.applyStyle(style, sections: [.marks])
        XCTAssertEqual(editor.project.canvas.markDefaults.fadeIn, 0.5)
        XCTAssertNil(editor.project.canvas.markDefaults.fadeOut, "marks replace the defaults whole")
    }

    private func editorWithMarkDefaults() -> StudioEditorModel {
        var project = makeProject()
        project.canvas.markDefaults = StudioMarkDefaults(
            arrow: .init(fill: "#111111"),
            shape: .init(fill: "#222222", shapeFill: "#333333", shapeFillOpacity: 0.4),
            callout: .init(fill: "#444444", textColor: "#555555"),
            text: .init(fill: "#666666", textColor: "#777777", fillOpacity: 0.8)
        )
        return StudioEditorModel(project: project)
    }

    func testNewAnnotationsTakeTheDefaultsOfTheirKind() throws {
        var editor = editorWithMarkDefaults()
        var plain = StudioEditorModel(project: makeProject())
        func added(_ kind: String) throws -> StudioAnnotation {
            let index = try XCTUnwrap(editor.addAnnotation(kind: kind, at: 1, events: nil).index)
            return editor.project.overlays.annotations[index]
        }
        func plainAdded(_ kind: String) throws -> StudioAnnotation {
            let index = try XCTUnwrap(plain.addAnnotation(kind: kind, at: 1, events: nil).index)
            return plain.project.overlays.annotations[index]
        }

        XCTAssertEqual(try added(StudioAnnotationKind.arrow).fill, "#111111")
        let shapes: [String] = [
            StudioAnnotationKind.rectangle, StudioAnnotationKind.ellipse, StudioAnnotationKind.star, StudioAnnotationKind.triangle,
            StudioAnnotationKind.diamond, StudioAnnotationKind.polygon, StudioAnnotationKind.heart,
        ]
        for kind in shapes {
            let annotation = try added(kind)
            XCTAssertEqual(annotation.fill, "#222222", kind)
            XCTAssertEqual(annotation.shapeFill, "#333333", kind)
            XCTAssertEqual(annotation.shapeFillOpacity, 0.4, kind)
        }
        for kind in [StudioAnnotationKind.checkmark, StudioAnnotationKind.xmark] {
            let annotation = try added(kind)
            let normal = try plainAdded(kind)
            XCTAssertEqual(annotation.fill, "#222222", kind)
            XCTAssertEqual(annotation.shapeFill, normal.shapeFill, "\(kind) has no fill to set")
            XCTAssertEqual(annotation.shapeFillOpacity, normal.shapeFillOpacity, kind)
        }
        let callout = try added(StudioAnnotationKind.callout)
        XCTAssertEqual(callout.fill, "#444444")
        XCTAssertEqual(callout.textColor, "#555555")
        let text = try added(StudioAnnotationKind.text)
        XCTAssertEqual(text.fill, "#666666")
        XCTAssertEqual(text.textColor, "#777777")
        XCTAssertEqual(text.fillOpacity, 0.8)

        for kind in [StudioAnnotationKind.redact, StudioAnnotationKind.emoji, StudioAnnotationKind.magnify] {
            let annotation = try added(kind)
            let normal = try plainAdded(kind)
            XCTAssertEqual(annotation.fill, normal.fill, kind)
            XCTAssertEqual(annotation.textColor, normal.textColor, kind)
            XCTAssertEqual(annotation.shapeFill, normal.shapeFill, kind)
            XCTAssertEqual(annotation.fillOpacity, normal.fillOpacity, kind)
            XCTAssertEqual(annotation.shapeFillOpacity, normal.shapeFillOpacity, kind)
        }
    }

    func testDefaultsLeaveWhatIsNotSetAndExistingAnnotationsAlone() throws {
        var project = makeProject()
        project.canvas.markDefaults = StudioMarkDefaults(callout: .init(textColor: "#555555"))
        var editor = StudioEditorModel(project: project)
        var plain = StudioEditorModel(project: makeProject())
        let callout = try XCTUnwrap(editor.addAnnotation(kind: StudioAnnotationKind.callout, at: 1, events: nil).index)
        let normal = try XCTUnwrap(plain.addAnnotation(kind: StudioAnnotationKind.callout, at: 1, events: nil).index)
        XCTAssertEqual(editor.project.overlays.annotations[callout].textColor, "#555555")
        XCTAssertEqual(editor.project.overlays.annotations[callout].fill, plain.project.overlays.annotations[normal].fill)

        // Changing the defaults later restyles nothing, and duplicating or pasting keeps what is there.
        var arrowEditor = editorWithMarkDefaults()
        let arrow = try XCTUnwrap(arrowEditor.addAnnotation(kind: StudioAnnotationKind.arrow, at: 1, events: nil).index)
        var changed = StudioStyle.builtIn
        changed.canvas.markDefaults.arrow = .init(fill: "#999999")
        arrowEditor.applyStyle(changed, sections: [.marks])
        XCTAssertEqual(arrowEditor.project.overlays.annotations[arrow].fill, "#111111")
        let copy = try XCTUnwrap(arrowEditor.duplicateAnnotation(at: arrow).index)
        XCTAssertEqual(arrowEditor.project.overlays.annotations[copy].fill, "#111111")

        var annotation = arrowEditor.project.overlays.annotations[arrow]
        annotation.fill = "#123456"
        let transfer = StudioAnnotationTransfer(annotation: annotation, outputDurationSeconds: 3)
        let pasted = try XCTUnwrap(arrowEditor.pasteAnnotation(transfer, at: 1).index)
        XCTAssertEqual(arrowEditor.project.overlays.annotations[pasted].fill, "#123456")
    }

    func testASnapshotKeepsOnlyTheStyleOfMarkDefaults() {
        var project = makeProject()
        project.canvas.markDefaults = StudioMarkDefaults(
            arrow: .init(fill: "#111111", extra: ["future": .bool(true)]),
            extra: ["newKind": .number(1)]
        )
        let style = StudioStyle.snapshot(of: project)
        XCTAssertEqual(style.canvas.markDefaults, StudioMarkDefaults(arrow: .init(fill: "#111111")))
    }

    // MARK: - Start from screenshot style

    private func argb(_ value: Any?) -> UInt32? {
        (value as? String).flatMap { UInt32($0, radix: 16) }
    }

    func testStartFromScreenshotFixtures() throws {
        typealias Input = StudioStyleFromScreenshot.Input
        let builtIn = try XCTUnwrap(JSONSerialization.jsonObject(
            with: Data(StudioStyleFile(name: "Expected", style: .builtIn).write().utf8)
        ) as? [String: Any])
        for testCase in try cases("from-screenshot") {
            let name = try XCTUnwrap(testCase["name"] as? String)
            let json = try XCTUnwrap(testCase["input"] as? [String: Any])
            func label(_ key: String) -> Input.Label? {
                guard let object = json[key] as? [String: Any], let fill = argb(object["boxFill"]), let text = argb(object["text"]) else { return nil }
                return Input.Label(boxFill: fill, text: text)
            }
            var shape: Input.Shape?
            if let object = json["shape"] as? [String: Any], let ink = argb(object["ink"]), let fill = argb(object["fill"]) {
                shape = Input.Shape(ink: ink, fill: fill)
            }
            var pointer: Input.Pointer?
            if let object = json["pointer"] as? [String: Any], let fill = argb(object["fill"]),
               let opacity = (object["opacity"] as? NSNumber)?.doubleValue {
                pointer = Input.Pointer(fill: fill, opacity: opacity)
            }
            let input = Input(
                backdrop: try XCTUnwrap(Input.Backdrop(rawValue: try XCTUnwrap(json["backdrop"] as? String))),
                primary: argb(json["primary"]),
                secondary: argb(json["secondary"]),
                direction: (json["direction"] as? NSNumber)?.doubleValue,
                padding: try XCTUnwrap(json["padding"] as? Double),
                corners: try XCTUnwrap(json["corners"] as? Double),
                shadow: try XCTUnwrap(json["shadow"] as? Double),
                frame: try XCTUnwrap(Input.Frame(rawValue: try XCTUnwrap(json["frame"] as? String))),
                arrow: argb(json["arrow"]),
                line: argb(json["line"]),
                pointer: pointer,
                shape: shape,
                callout: label("callout"),
                text: label("text")
            )

            let result = StudioStyleFromScreenshot.map(input)

            let expected = try XCTUnwrap(testCase["expected"] as? [String: Any])
            let draft = merged(builtIn, with: try XCTUnwrap(expected["set"] as? [String: Any]))
            XCTAssertEqual(result.style, try StudioStyleFile.read(jsonText(draft)).style, name)
            XCTAssertEqual(result.report.exact.map(\.rawValue), expected["exact"] as? [String], name)
            XCTAssertEqual(result.report.approximate.map(\.rawValue), expected["approximate"] as? [String], name)
            XCTAssertEqual(result.report.skipped.map(\.rawValue), expected["skipped"] as? [String], name)
            XCTAssertEqual(result.report.notBroughtOver.map(\.rawValue), [
                "strokeWidths", "outlines", "fonts", "counters", "pointers", "pens", "lens", "emoji", "redaction",
            ], name)
        }
    }

    @MainActor
    func testScreenshotStyleAdapterReadsSwatches() throws {
        var screenshot = ScreenshotStyleDraft.starter
        let result = StudioStyleFromScreenshot.map(screenshot)

        XCTAssertEqual(result.report.exact, [.background, .aspect, .arrow, .line, .pointer, .shape, .callout])
        XCTAssertEqual(result.report.skipped, [.textNoBox], "plain text has no box unless the style gives it one")
        let style = result.style
        XCTAssertEqual(style.canvas.background.style, .gradient)
        XCTAssertEqual(style.canvas.background.primary, "#A8DBFF")
        XCTAssertEqual(style.canvas.background.secondary, "#9B83ED")
        XCTAssertEqual(style.canvas.background.gradientDirectionDegrees, 35)
        XCTAssertEqual(style.canvas.aspect, .auto)
        XCTAssertEqual(style.canvas.markDefaults.arrow.fill, "#1F51C6")
        XCTAssertEqual(style.canvas.markDefaults.line, .init(fill: "#1F51C6"))
        XCTAssertEqual(style.canvas.markDefaults.pointer, .init(fill: "#FFFFFF", fillOpacity: 1))
        XCTAssertEqual(style.canvas.markDefaults.shape, .init(fill: "#1F51C6", shapeFill: "#1F51C6", shapeFillOpacity: 0.13))
        XCTAssertEqual(style.canvas.markDefaults.callout, .init(fill: "#1F51C6", textColor: "#FFFFFF"),
                       "the automatic solid box and its contrast text")
        XCTAssertTrue(style.canvas.markDefaults.text.isEmpty)
        XCTAssertEqual(style.canvas.padding, 0.0481)
        XCTAssertEqual(style.screen.cornerRadius, 0.0204)
        XCTAssertEqual(style.screen.shadow, 0.35)

        _ = try XCTUnwrap(screenshot.tools.labels["plain"])
        screenshot.tools.labels["plain"]?.box = ScreenshotToolStyles.Box(TextBoxStyle(
            preset: .custom, backgroundColor: .white, borderColor: .clear, borderWidth: 0, padding: 8, cornerRadius: 6
        ))
        screenshot.canvas.backdrop = .keep
        screenshot.canvas.layout.frame = .portraitNineBySixteen
        let boxed = StudioStyleFromScreenshot.map(screenshot)
        XCTAssertEqual(boxed.style.canvas.markDefaults.text, .init(fill: "#FFFFFF", textColor: "#202124", fillOpacity: 1),
                       "ink on a light box")
        XCTAssertEqual(boxed.style.canvas.aspect, .portrait9x16)
        XCTAssertEqual(boxed.style.canvas.background, StudioStyle.builtIn.canvas.background)
        XCTAssertEqual(boxed.report.skipped, [.backgroundKeep])

        screenshot.tools.labels["plain"]?.foreground = ScreenshotLookColor(rawValue: 0xFF33_6699)
        XCTAssertEqual(StudioStyleFromScreenshot.map(screenshot).style.canvas.markDefaults.text.textColor, "#336699")
    }

    // MARK: - Catalog

    private final class DefaultStore {
        var id = ""
    }

    @MainActor
    private func makeCatalog() -> (catalog: StudioStyleCatalog, url: URL, store: DefaultStore) {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        addTeardownBlock { try? FileManager.default.removeItem(at: folder) }
        let url = folder.appendingPathComponent("StudioStyles.json")
        let store = DefaultStore()
        return (StudioStyleCatalog(url: url, defaultID: { store.id }, setDefaultID: { store.id = $0 }), url, store)
    }

    private func assertCatalogError(_ expected: StudioStyleCatalogError, _ body: () throws -> Void,
                                    file: StaticString = #filePath, line: UInt = #line) {
        XCTAssertThrowsError(try body(), file: file, line: line) {
            XCTAssertEqual($0 as? StudioStyleCatalogError, expected, file: file, line: line)
        }
    }

    func testStyleSummaryNamesTheBackgroundAspectAndCamera() {
        var style = StudioStyle.builtIn
        style.canvas.background.style = .gradient
        style.canvas.aspect = .auto
        style.camera.shape = .circle
        XCTAssertEqual(StyleSummary.text(for: style), "Gradient background · Circle camera")
        style.canvas.background.style = .solid
        style.canvas.aspect = .landscape16x9
        style.camera.shape = .squircle
        XCTAssertEqual(StyleSummary.text(for: style), "Solid background · 16:9 · Squircle camera")
        style.canvas.background.style = .none
        style.canvas.aspect = .portrait9x16
        XCTAssertEqual(StyleSummary.text(for: style), "No background · 9:16 · Squircle camera")
    }

    func testStyleSummaryNamesOnlyAPointerThatIsNotTheBuiltInOne() {
        var style = StudioStyle.builtIn
        style.canvas.background.style = .gradient
        style.canvas.aspect = .auto
        style.camera.shape = .circle
        style.pointer.smoothing = 0.9
        style.pointer.hideWhenIdle = true
        XCTAssertEqual(StyleSummary.text(for: style), "Gradient background · Circle camera")
        style.pointer.size = 1.5
        XCTAssertEqual(StyleSummary.text(for: style), "Gradient background · Circle camera · 150% pointer")
        style.pointer.clickBounce = true
        XCTAssertEqual(StyleSummary.text(for: style), "Gradient background · Circle camera · 150% bouncing pointer")
        style.pointer.size = 1
        XCTAssertEqual(StyleSummary.text(for: style), "Gradient background · Circle camera · Bouncing pointer")
    }

    @MainActor
    func testCatalogCreatesRenamesUpdatesDuplicatesAndDeletes() throws {
        let (catalog, url, store) = makeCatalog()
        XCTAssertEqual(catalog.styles, [])
        XCTAssertFalse(FileManager.default.fileExists(atPath: url.path))

        var style = StudioStyle.builtIn
        style.screen.shadow = 0.9
        let docs = try catalog.create(name: "  Product docs ", description: " Navy ", style: style)
        XCTAssertEqual(docs.name, "Product docs")
        XCTAssertEqual(docs.description, "Navy")
        XCTAssertEqual(docs.idText, docs.id.uuidString.lowercased())
        let text = try String(contentsOf: url, encoding: .utf8)
        XCTAssertTrue(text.contains("\"id\": \"\(docs.idText)\""))
        XCTAssertTrue(text.contains("\"version\": 1"))
        XCTAssertEqual(try StudioStyleCatalog.read(Data(text.utf8)), [docs])

        try catalog.rename(docs.id, to: "Docs")
        XCTAssertEqual(catalog.style(id: docs.id)?.name, "Docs")
        var changed = style
        changed.canvas.padding = 0.2
        try catalog.update(docs.id, style: changed)
        XCTAssertEqual(catalog.style(named: "DOCS")?.style.canvas.padding, 0.2)

        let copy = try catalog.duplicate(docs.id)
        XCTAssertEqual(copy.name, "Docs copy")
        XCTAssertEqual(copy.description, "Navy")
        XCTAssertEqual(try catalog.duplicate(docs.id).name, "Docs copy 2")
        XCTAssertEqual(catalog.styles.count, 3)

        try catalog.delete(copy.id)
        XCTAssertNil(catalog.style(id: copy.id))
        let reopened = StudioStyleCatalog(url: url, defaultID: { store.id }, setDefaultID: { store.id = $0 })
        XCTAssertEqual(reopened.styles, catalog.styles)
        XCTAssertEqual(reopened.styles.first?.style, changed.normalized())
    }

    @MainActor
    func testCatalogNamesAreOneToHundredCharactersOnOneLineAndUniqueIgnoringCase() throws {
        let (catalog, url, _) = makeCatalog()
        _ = try catalog.create(name: "Product docs", style: .builtIn)
        let good = try Data(contentsOf: url)

        for name in ["", "   ", "one\ntwo", String(repeating: "a", count: 101)] {
            assertCatalogError(.name) { _ = try catalog.create(name: name, style: .builtIn) }
        }
        for name in ["product DOCS", "  Product docs  "] {
            assertCatalogError(.duplicate) { _ = try catalog.create(name: name, style: .builtIn) }
        }
        assertCatalogError(.description) {
            _ = try catalog.create(name: "Long", description: String(repeating: "d", count: 501), style: .builtIn)
        }
        XCTAssertEqual(try Data(contentsOf: url), good, "a refused change writes nothing")

        let longest = try catalog.create(name: String(repeating: "a", count: 100), style: .builtIn)
        XCTAssertEqual(longest.name.count, 100)
        XCTAssertEqual(try catalog.duplicate(longest.id).name.count, 100, "a copy's name still fits")

        let other = try catalog.create(name: "Other", style: .builtIn)
        assertCatalogError(.duplicate) { try catalog.rename(other.id, to: "PRODUCT DOCS") }
        try catalog.rename(other.id, to: "OTHER")
    }

    @MainActor
    func testCatalogWritesAtomicallyAndNoticesChangesOnDisk() throws {
        let (first, url, store) = makeCatalog()
        let second = StudioStyleCatalog(url: url, defaultID: { store.id }, setDefaultID: { store.id = $0 })
        let one = try first.create(name: "One", style: .builtIn)
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: url.deletingLastPathComponent().path), ["StudioStyles.json"])
        let saved = try Data(contentsOf: url)

        assertCatalogError(.changed) { _ = try second.create(name: "Two", style: .builtIn) }
        XCTAssertEqual(try Data(contentsOf: url), saved, "a stale window never overwrites")

        try second.reload()
        XCTAssertEqual(second.styles, [one])
        _ = try second.create(name: "Two", style: .builtIn)
        assertCatalogError(.changed) { try first.delete(one.id) }
        assertCatalogError(.changed) { try first.rename(UUID(), to: "Nothing") }
        try first.reload()
        XCTAssertEqual(first.styles.map(\.name), ["One", "Two"])
    }

    @MainActor
    func testCatalogNeverRepairsAnUnreadableNewerOrInvalidFile() throws {
        let valid = try StudioStyleCatalog.write([StudioSavedStyle(name: "One", style: .builtIn)])
        let id = UUID().uuidString.lowercased()
        let other = UUID().uuidString.lowercased()
        let invalidFiles = [
            "not json",
            "[]",
            "{\"version\": 2, \"styles\": []}",
            "{\"version\": 1}",
            valid.replacingOccurrences(of: "\"name\": \"One\"", with: "\"name\": \" One \""),
            valid.replacingOccurrences(of: "\"id\": \"", with: "\"id\": \"not-a-guid-"),
            "{\"version\": 1, \"styles\": [{\"id\": \"\(id)\", \"name\": \"A\"}, {\"id\": \"\(id)\", \"name\": \"B\"}]}",
            "{\"version\": 1, \"styles\": [{\"id\": \"\(id)\", \"name\": \"A\"}, {\"id\": \"\(other)\", \"name\": \"a\"}]}",
        ]
        for text in invalidFiles {
            let (catalog, url, store) = makeCatalog()
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try Data(text.utf8).write(to: url)

            assertCatalogError(.invalid) { try catalog.reload() }
            assertCatalogError(.invalid) { _ = try catalog.create(name: "New", style: .builtIn) }
            assertCatalogError(.invalid) { try catalog.setDefault(UUID()) }
            XCTAssertEqual(try String(contentsOf: url, encoding: .utf8), text)
            store.id = id
            XCTAssertNil(catalog.defaultStyle(), "an unreadable catalog means the built-in look")
        }
    }

    @MainActor
    func testTheDefaultStyleIsAPointerThatDeletingClears() throws {
        let (catalog, _, store) = makeCatalog()
        XCTAssertNil(catalog.defaultStyle())
        XCTAssertNil(catalog.defaultStyleID)

        let one = try catalog.create(name: "One", style: .builtIn)
        var changed = StudioStyle.builtIn
        changed.screen.shadow = 0.8
        let two = try catalog.create(name: "Two", style: changed)
        try catalog.setDefault(two.id)
        XCTAssertEqual(store.id, two.idText)
        XCTAssertEqual(catalog.defaultStyleID, two.id)
        XCTAssertEqual(catalog.defaultStyle()?.style.screen.shadow, 0.8)
        assertCatalogError(.changed) { try catalog.setDefault(UUID()) }
        XCTAssertEqual(store.id, two.idText)

        try catalog.rename(two.id, to: "Renamed")
        XCTAssertEqual(catalog.defaultStyle()?.name, "Renamed", "the pointer follows the id, not the name")
        try catalog.delete(one.id)
        XCTAssertEqual(store.id, two.idText, "deleting another style keeps the default")
        try catalog.delete(two.id)
        XCTAssertEqual(store.id, "")
        XCTAssertNil(catalog.defaultStyle())

        store.id = UUID().uuidString.lowercased()
        XCTAssertNil(catalog.defaultStyle(), "a style that is gone means the built-in look")
        store.id = "junk"
        XCTAssertNil(catalog.defaultStyle())
        try catalog.setDefault(nil)
        XCTAssertEqual(store.id, "")
    }

    @MainActor
    func testCatalogImportsAndExportsPortableFiles() throws {
        let (catalog, _, _) = makeCatalog()
        var style = StudioStyle.builtIn
        style.canvas.markDefaults.arrow = .init(fill: "#F97316")
        let text = try StudioStyleFile(name: "Product docs", description: "Orange marks", style: style).write()

        let imported = try catalog.importFile(text)
        XCTAssertEqual(imported.name, "Product docs")
        XCTAssertEqual(imported.description, "Orange marks")
        XCTAssertEqual(imported.style, style)
        assertCatalogError(.duplicate) { _ = try catalog.importFile(text) }

        var other = style
        other.screen.shadow = 0.1
        let replaced = try catalog.importFile(StudioStyleFile(name: "PRODUCT docs", style: other).write(), replace: true)
        XCTAssertEqual(replaced.id, imported.id, "replace keeps the style's id")
        XCTAssertEqual(replaced.style, other)
        XCTAssertNil(replaced.description)
        XCTAssertEqual(catalog.styles.count, 1)

        let exported = try catalog.exportFile(imported.id)
        XCTAssertEqual(try StudioStyleFile.read(exported), StudioStyleFile(name: "PRODUCT docs", style: other))
        XCTAssertEqual(try catalog.importFile(data: Data(text.utf8), replace: true).name, "Product docs")
        assertCatalogError(.changed) { _ = try catalog.exportFile(UUID()) }

        XCTAssertThrowsError(try catalog.importFile("{}")) { XCTAssertNotNil($0 as? StudioStyleInvalid) }
        XCTAssertEqual(catalog.styles.count, 1)
    }

    func testTheDefaultStyleSettingKeepsTheOldDefaultLookUntilItIsMigrated() {
        XCTAssertTrue(CaptureSettings.resettableDefaultsKeys.contains("studioDefaultStyleId"))
        XCTAssertTrue(CaptureSettings.resettableDefaultsKeys.contains("studioDefaultLook"))
    }

    // MARK: - The old default look

    private static let legacyLookText = ##"{"canvas":{"aspect":"landscape16x9","padding":0.1,"size":{"width":1920,"height":1080},"background":{"style":"solid","primary":"#112233"}},"screen":{"cornerRadius":0.05,"shadow":0.2,"crop":{"x":0,"y":0,"width":0.5,"height":0.5}},"camera":{"shape":"roundedRectangle","mirror":false}}"##

    private static let clickRings = MouseClickOverlayStyle(
        colorHex: "#FF0000", size: 64, strokeWidth: 4, opacity: 0.5, duration: 0.8
    )

    /// Migrates `text` the way the app does, returning what it did and whether the legacy text was cleared.
    @MainActor
    private func migrate(_ text: String, into catalog: StudioStyleCatalog) -> (outcome: StudioLegacyLookOutcome, cleared: Bool) {
        var cleared = false
        let outcome = StudioLegacyLook.migrate(
            into: catalog, text: text, clicks: Self.clickRings, clearLegacy: { cleared = true }
        )
        return (outcome, cleared)
    }

    @MainActor
    func testAnOldDefaultLookBecomesTheDefaultStyleWithTheClickRingsOfTheMouseClicksSettings() throws {
        let (catalog, _, store) = makeCatalog()

        let result = migrate(Self.legacyLookText, into: catalog)

        XCTAssertEqual(result.outcome, .migrated)
        XCTAssertTrue(result.cleared)
        let saved = try XCTUnwrap(catalog.styles.first)
        XCTAssertEqual(catalog.styles.count, 1)
        XCTAssertEqual(saved.name, StudioLegacyLook.styleName)
        XCTAssertEqual(store.id, saved.idText)
        XCTAssertEqual(catalog.defaultStyle(), saved)
        XCTAssertEqual(saved.style.canvas.aspect, .landscape16x9)
        XCTAssertEqual(saved.style.canvas.padding, 0.1)
        XCTAssertEqual(saved.style.canvas.background.style, .solid)
        XCTAssertEqual(saved.style.canvas.background.primary, "#112233")
        XCTAssertEqual(saved.style.screen.cornerRadius, 0.05)
        XCTAssertEqual(saved.style.screen.shadow, 0.2)
        XCTAssertEqual(saved.style.camera.shape, .roundedRectangle)
        XCTAssertFalse(saved.style.camera.mirror)
        XCTAssertEqual(saved.style.clicks.color, "#FF0000")
        XCTAssertEqual(saved.style.clicks.size, 64)
        XCTAssertEqual(saved.style.clicks.duration, 0.8)
    }

    @MainActor
    func testAnOldDefaultLookKeepsAnAlreadyConfiguredDefaultAndTakesAFreeName() throws {
        let (catalog, _, store) = makeCatalog()
        let chosen = try catalog.create(name: StudioLegacyLook.styleName, style: .builtIn)
        try catalog.setDefault(chosen.id)

        XCTAssertEqual(migrate(Self.legacyLookText, into: catalog).outcome, .migrated)

        XCTAssertEqual(catalog.styles.map(\.name), [StudioLegacyLook.styleName, StudioLegacyLook.styleName + " 2"])
        XCTAssertEqual(store.id, chosen.idText)
    }

    @MainActor
    func testAnOldDefaultLookIsMovedOnce() {
        let (catalog, _, _) = makeCatalog()

        XCTAssertEqual(migrate(Self.legacyLookText, into: catalog).outcome, .migrated)
        XCTAssertEqual(migrate("", into: catalog).outcome, .none, "the cleared setting is empty")
        XCTAssertEqual(catalog.styles.count, 1)
    }

    @MainActor
    func testTextThatIsNotALookIsDropped() {
        for text in ["not json", "[1,2]", #"{"canvas":{"padding":"wide"}}"#] {
            let (catalog, _, _) = makeCatalog()
            let result = migrate(text, into: catalog)
            XCTAssertEqual(result.outcome, .discarded, text)
            XCTAssertTrue(result.cleared, text)
            XCTAssertTrue(catalog.styles.isEmpty, text)
        }
    }

    @MainActor
    func testAnOldDefaultLookIsKeptForTheNextLaunchWhileTheSavedStylesCannotBeWritten() throws {
        let (catalog, url, _) = makeCatalog()
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try "not json".write(to: url, atomically: true, encoding: .utf8)

        let result = migrate(Self.legacyLookText, into: catalog)

        XCTAssertEqual(result.outcome, .deferred)
        XCTAssertFalse(result.cleared)
        XCTAssertEqual(try String(contentsOf: url, encoding: .utf8), "not json")
    }

    @MainActor
    func testNoOldDefaultLookChangesNothing() {
        let (catalog, url, store) = makeCatalog()

        let result = migrate("  \n", into: catalog)

        XCTAssertEqual(result.outcome, .none)
        XCTAssertFalse(result.cleared)
        XCTAssertTrue(catalog.styles.isEmpty)
        XCTAssertEqual(store.id, "")
        XCTAssertFalse(FileManager.default.fileExists(atPath: url.path))
    }
}
