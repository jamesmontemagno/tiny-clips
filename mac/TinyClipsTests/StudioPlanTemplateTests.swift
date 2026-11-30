import XCTest
@testable import TinyClips

/// docs/studio-plan-template-format.md, against the fixtures and built-in templates Windows is held to as well.
final class StudioPlanTemplateTests: XCTestCase {
    private var root: URL!

    private var localFolder: URL { root.appendingPathComponent("Local", isDirectory: true) }
    private var templateFixtures: URL { StudioPlanFixtures.root.appendingPathComponent("templates", isDirectory: true) }

    override func setUpWithError() throws {
        root = FileManager.default.temporaryDirectory
            .appendingPathComponent("TinyClipsTemplateTests", isDirectory: true)
            .appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws {
        try? FileManager.default.removeItem(at: root)
    }

    private func newStore() -> StudioPlanTemplateStore {
        StudioPlanTemplateStore(builtInDirectory: StudioPlanFixtures.builtInTemplates, localDirectory: localFolder)
    }

    private func fixture(_ name: String) throws -> String {
        try String(contentsOf: templateFixtures.appendingPathComponent(name), encoding: .utf8)
    }

    private func invalid(_ body: () throws -> Void) -> StudioPlanTemplateInvalid? {
        do {
            try body()
        } catch let error as StudioPlanTemplateInvalid {
            return error
        } catch {
            XCTFail("Unexpected error: \(error)")
            return nil
        }
        XCTFail("Expected the template to be rejected.")
        return nil
    }

    func testSharedTemplateCasesMatch() throws {
        let cases = try JSONDecoder().decode(TemplateCases.self, from: Data(contentsOf: templateFixtures.appendingPathComponent("cases.json"))).cases
        XCTAssertEqual(cases.count, 8)

        for item in cases {
            let json = try fixture(item.file)
            if item.result == "valid" {
                let read = try StudioPlanTemplateJSON.read(json)
                XCTAssertEqual(read.template.name, item.name, item.file)
                let segments = item.segments ?? []
                XCTAssertEqual(read.template.segments.count, segments.count, item.file)
                for (segment, want) in zip(read.template.segments, segments) {
                    XCTAssertEqual(segment.title, want.title, item.file)
                    XCTAssertEqual((segment.capture?.mode ?? .ask).rawValue, want.captureMode, item.file)
                    XCTAssertEqual(segment.layout?.rawValue, want.layout, item.file)
                }
                XCTAssertEqual(read.warnings, item.warnings ?? [], item.file)
            } else {
                let error = invalid { _ = try StudioPlanTemplateJSON.read(json) }
                XCTAssertEqual(error?.field, item.errorField, item.file)
                XCTAssertEqual(error?.isNewerVersion, item.result == "newerVersion", item.file)
            }
        }
    }

    func testBuiltInTemplatesAreValidWithoutWarningsAndSurviveARewrite() throws {
        let files = try builtInFiles(in: StudioPlanFixtures.builtInTemplates)
        XCTAssertEqual(files.map(\.lastPathComponent), [
            "basic-video.tinyclips-plan.json", "feature-announcement.tinyclips-plan.json", "tutorial.tinyclips-plan.json",
        ])

        for file in files {
            let read = try StudioPlanTemplateJSON.read(data: Data(contentsOf: file))
            XCTAssertEqual(read.warnings, [], file.lastPathComponent)
            let written = try StudioPlanTemplateJSON.write(read.template)
            XCTAssertEqual(try StudioPlanTemplateJSON.write(StudioPlanTemplateJSON.read(written).template), written, file.lastPathComponent)
            XCTAssertEqual(try StudioPlanTemplateJSON.read(written).warnings, [], file.lastPathComponent)
        }
    }

    func testTheAppBundlesTheSharedBuiltInTemplates() throws {
        let bundled = try builtInFiles(in: XCTUnwrap(Bundle.main.resourceURL))
        let shared = try builtInFiles(in: StudioPlanFixtures.builtInTemplates)

        XCTAssertEqual(bundled.map(\.lastPathComponent), shared.map(\.lastPathComponent))
        for (bundledFile, sharedFile) in zip(bundled, shared) {
            XCTAssertEqual(try Data(contentsOf: bundledFile), try Data(contentsOf: sharedFile), bundledFile.lastPathComponent)
        }
        XCTAssertEqual(StudioPlanTemplateStore.makeDefault().list().filter(\.isBuiltIn).count, 3)
    }

    func testBuiltInsAreListedFirstInTheOfferedOrderThenLocalTemplatesByName() throws {
        let store = newStore()
        try store.save(StudioPlanTemplate(name: "Zebra", segments: [StudioPlanTemplateSegment(title: "One")]))
        try store.save(StudioPlanTemplate(name: "apple", segments: [StudioPlanTemplateSegment(title: "One"), StudioPlanTemplateSegment(title: "Two")]))

        let list = store.list()

        XCTAssertEqual(list.map(\.id), [
            "builtin:basic-video", "builtin:tutorial", "builtin:feature-announcement", "apple", "Zebra",
        ])
        XCTAssertTrue(list.prefix(3).allSatisfy(\.isBuiltIn))
        XCTAssertEqual(list[3].name, "apple")
        XCTAssertEqual(list[3].segmentCount, 2)
        XCTAssertFalse(list[3].isBuiltIn)
        XCTAssertNil(list[3].error)
        XCTAssertEqual(try store.get("builtin:basic-video").template.segments.map(\.title), ["Intro", "Demo Recording", "Outro"])
    }

    func testBasicVideoUsesCameraForIntroAndOutroAndAsksForTheDemo() throws {
        let segments = try newStore().get("builtin:basic-video").template.createSegments()

        XCTAssertEqual(segments.map { $0.capture?.mode ?? .ask }, [.camera, .ask, .camera])
        XCTAssertEqual(segments.map(\.layout), [.camera, nil, .camera])
    }

    func testHidingBuiltInsPersistsAndRestoresWithoutChangingTemplates() throws {
        let store = newStore()
        let before = try StudioPlanTemplateJSON.write(store.get("builtin:basic-video").template)
        let local = try store.save(store.get("builtin:basic-video").template)
        try store.setHidden("builtin:basic-video", hidden: true)
        try store.setHidden("builtin:tutorial", hidden: true)

        let reopened = newStore()
        XCTAssertEqual(reopened.list().first { $0.id == "builtin:basic-video" }?.isHidden, true)
        XCTAssertEqual(reopened.list().first { $0.id == local }?.isHidden, false)
        XCTAssertEqual(try StudioPlanTemplateJSON.write(reopened.get("builtin:basic-video").template), before)
        XCTAssertEqual(StudioStartTemplateItem.items(from: reopened.list()).map(\.id), ["builtin:feature-announcement", local])
        try reopened.setHidden("builtin:basic-video", hidden: false)
        try reopened.setHidden("builtin:basic-video", hidden: false)
        XCTAssertEqual(newStore().list().first { $0.id == "builtin:basic-video" }?.isHidden, false)
        XCTAssertEqual(newStore().list().first { $0.id == "builtin:tutorial" }?.isHidden, true)
        XCTAssertThrowsError(try store.setHidden(local, hidden: true))
        XCTAssertThrowsError(try store.setHidden("builtin:../outside", hidden: true))
    }

    func testHidingReportsStorageFailuresWithoutHidingTheTemplate() throws {
        try FileManager.default.createDirectory(at: localFolder, withIntermediateDirectories: true)
        try Data("not a directory".utf8).write(to: localFolder.appendingPathComponent("HiddenBuiltIns"))
        let store = newStore()

        XCTAssertThrowsError(try store.setHidden("builtin:basic-video", hidden: true))
        XCTAssertEqual(store.list().first { $0.id == "builtin:basic-video" }?.isHidden, false)
    }

    func testWritingKeepsOnlyTemplateFieldsTrimsTitlesAndEndsWithANewline() throws {
        let read = try StudioPlanTemplateJSON.read(fixture("valid.tinyclips-plan.json"))

        let written = try StudioPlanTemplateJSON.write(read.template)

        XCTAssertFalse(written.contains("futureField"))
        XCTAssertFalse(written.contains("ignored-id"))
        XCTAssertFalse(written.contains("\"status\""))
        XCTAssertFalse(written.contains("\r"))
        XCTAssertTrue(written.contains("\n  \"name\": \"Weekly update\",\n"))
        XCTAssertTrue(written.contains("\"title\": \"Highlights\""))
        XCTAssertTrue(written.hasSuffix("}\n"))
        XCTAssertEqual(try StudioPlanTemplateJSON.write(StudioPlanTemplateJSON.read(written).template), written)

        let first = try StudioPlanTemplateJSON.read(written).template.segments[0]
        XCTAssertEqual(first.capture?.display?.name, "Studio Display")
        XCTAssertEqual(first.capture?.display?.index, 1)
        XCTAssertEqual(first.recording?.microphone, true)
        XCTAssertEqual(first.recording?.microphoneDevice, "Podcast Mic")
        XCTAssertEqual(first.recording?.systemAudio, false)
        XCTAssertEqual(first.recording?.camera, true)
        XCTAssertEqual(first.recording?.cameraDevice, "FaceTime HD Camera")
    }

    func testAPlanSavedAsATemplateKeepsItsIntentAndAppliesAsNewSegments() throws {
        let longTitle = String(repeating: "👍🏽", count: 130)
        let plan = StudioPlan(segments: [
            StudioPlanSegment(
                id: "a", title: "  ", notes: "", script: "Say hello.", status: .recorded,
                recording: StudioPlanRecording(), layout: .bubble,
                takes: [StudioPlanTake(id: "t", name: "Take 1", sourceIds: ["src"])], activeTakeId: "t"
            ),
            StudioPlanSegment(
                id: "b", title: longTitle, capture: StudioPlanCapture(mode: .window), recording: StudioPlanRecording(camera: false)
            ),
        ])

        let template = StudioPlanTemplate.fromPlan(name: " Mine ", description: " ", plan: plan)

        XCTAssertEqual(template.name, "Mine")
        XCTAssertNil(template.description)
        XCTAssertEqual(template.segments[0].title, StudioPlanTemplate.untitledSegment)
        XCTAssertNil(template.segments[0].notes)
        XCTAssertEqual(template.segments[0].script, "Say hello.")
        XCTAssertNil(template.segments[0].recording)
        XCTAssertEqual(template.segments[0].layout, .bubble)
        XCTAssertEqual(template.segments[1].title, String(repeating: "👍🏽", count: 120))
        XCTAssertEqual(template.segments[1].capture?.mode, .window)

        var next = 0
        let applied = try StudioPlanTemplateJSON.read(StudioPlanTemplateJSON.write(template)).template.createSegments {
            defer { next += 1 }
            return "id-\(next)"
        }

        XCTAssertEqual(applied.map(\.id), ["id-0", "id-1"])
        XCTAssertTrue(applied.allSatisfy { $0.status == .notRecorded && $0.takes.isEmpty && $0.activeTakeId == nil })
        XCTAssertEqual(applied[1].recording?.camera, false)
        XCTAssertEqual(StudioPlanTemplate.fromPlan(name: "x", description: nil, plan: plan).createSegments()[0].id.count, 36)
    }

    func testAPlanThatBreaksATemplateRuleIsNotWrittenAndTheFieldIsNamed() {
        let tooMany = StudioPlan(segments: (0..<51).map { StudioPlanSegment(id: "s\($0)", title: "S\($0)") })
        let longNotes = StudioPlan(segments: [StudioPlanSegment(id: "s", title: "S", notes: String(repeating: "n", count: 4001))])

        XCTAssertEqual(invalid { _ = try StudioPlanTemplateJSON.write(.fromPlan(name: "x", description: nil, plan: tooMany)) }?.field, "segments")
        XCTAssertEqual(invalid { _ = try StudioPlanTemplateJSON.write(.fromPlan(name: "x", description: nil, plan: longNotes)) }?.field, "segments[0].notes")
        XCTAssertEqual(invalid { _ = try StudioPlanTemplateJSON.write(.fromPlan(name: "x", description: nil, plan: StudioPlan())) }?.field, "segments")
    }

    func testTemplatesThatBreakTheRulesAreRejectedNamingTheField() {
        let cases: [(because: String, json: String, field: String)] = [
            ("type mismatch", #"{"format":"tinyclips-plan-template","version":1,"name":"N","segments":[{"title":"T","notes":5}]}"#, "segments[0].notes"),
            ("bad boolean", #"{"format":"tinyclips-plan-template","version":1,"name":"N","segments":[{"title":"T","recording":{"camera":"yes"}}]}"#, "segments[0].recording.camera"),
            ("negative display", #"{"format":"tinyclips-plan-template","version":1,"name":"N","segments":[{"title":"T","capture":{"display":{"index":-1}}}]}"#, "segments[0].capture.display.index"),
            ("blank name", #"{"format":"tinyclips-plan-template","version":1,"name":"  ","segments":[{"title":"T"}]}"#, "name"),
            ("not an object", "[1]", ""),
            ("not JSON", #"{"format":"#, ""),
            ("version zero", #"{"format":"tinyclips-plan-template","version":0,"name":"N","segments":[{"title":"T"}]}"#, "version"),
        ]
        for item in cases {
            let error = invalid { _ = try StudioPlanTemplateJSON.read(item.json) }
            XCTAssertEqual(error?.field, item.field, item.because)
            XCTAssertEqual(error?.isNewerVersion, false, item.because)
        }
    }

    func testATemplateLargerThanOneMegabyteIsRejectedInTextAndOnDisk() throws {
        let json = #"{"format":"tinyclips-plan-template","version":1,"name":"N","segments":[{"title":"T"}]}"#
            + String(repeating: " ", count: StudioPlanTemplate.maxFileBytes)
        try FileManager.default.createDirectory(at: localFolder, withIntermediateDirectories: true)
        try Data(json.utf8).write(to: localFolder.appendingPathComponent("Huge" + StudioPlanTemplate.fileExtension))

        XCTAssertEqual(invalid { _ = try StudioPlanTemplateJSON.read(json) }?.field, "")
        let store = newStore()
        XCTAssertNotNil(invalid { _ = try store.get("Huge") })
        XCTAssertNotNil(store.list().first { $0.id == "Huge" }?.error)
    }

    func testFileStemsKeepLettersDigitsSpacesHyphensAndUnderscores() {
        let cases: [(String, String)] = [
            ("Bug report", "Bug report"),
            ("  a/b:c*?  ", "abc"),
            ("Release 2.0 — notes!", "Release 20  notes"),
            ("???", "Template"),
            ("", "Template"),
            ("con", "con_"),
            ("LPT9", "LPT9_"),
            ("Cafe\u{0301} ²", "Café"),
            ("日本語のデモ", "日本語のデモ"),
        ]
        for (name, stem) in cases {
            XCTAssertEqual(StudioPlanTemplateStore.fileStem(name), stem, name)
        }
    }

    func testFileStemsAreCutTo80CharactersAndTrimmedAgain() {
        XCTAssertEqual(StudioPlanTemplateStore.fileStem(String(repeating: "x", count: 100)), String(repeating: "x", count: 80))
        XCTAssertEqual(StudioPlanTemplateStore.fileStem(String(repeating: "x", count: 79) + " y"), String(repeating: "x", count: 79))
        XCTAssertEqual(StudioPlanTemplateStore.fileStem(String(repeating: "𝒜", count: 90)), String(repeating: "𝒜", count: 80))
    }

    func testSavingOverAnExistingTemplateNeedsReplace() throws {
        let store = newStore()
        let first = StudioPlanTemplate(name: "Weekly", segments: [StudioPlanTemplateSegment(title: "Old")])
        let second = StudioPlanTemplate(name: "Weekly", segments: [StudioPlanTemplateSegment(title: "New")])

        XCTAssertEqual(try store.save(first), "Weekly")
        XCTAssertThrowsError(try store.save(second)) { error in
            XCTAssertEqual(error as? StudioPlanTemplateStoreError, .exists("Weekly"))
        }
        XCTAssertEqual(try store.get("Weekly").template.segments[0].title, "Old")

        try store.save(second, replace: true)

        XCTAssertEqual(try store.get("Weekly").template.segments[0].title, "New")
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: localFolder.path).count, 1)
    }

    func testABuiltInExportsAndImportsAsALocalCopyAndCannotBeDeleted() throws {
        let store = newStore()
        let exported = root.appendingPathComponent("Out", isDirectory: true).appendingPathComponent("basic.tinyclips-plan.json")

        try store.export("builtin:basic-video", to: exported)
        let imported = try store.importTemplate(from: exported)

        XCTAssertEqual(imported.id, "Basic video")
        XCTAssertEqual(imported.warnings, [])
        XCTAssertEqual(
            try String(contentsOf: localFolder.appendingPathComponent("Basic video" + StudioPlanTemplate.fileExtension), encoding: .utf8),
            try StudioPlanTemplateJSON.write(store.get("builtin:basic-video").template)
        )
        XCTAssertThrowsError(try store.importTemplate(from: exported))
        XCTAssertThrowsError(try store.export("builtin:basic-video", to: exported))
        XCTAssertNoThrow(try store.export("Basic video", to: exported, replace: true))

        XCTAssertThrowsError(try store.delete("builtin:basic-video")) { error in
            XCTAssertEqual(error as? StudioPlanTemplateStoreError, .builtInReadOnly)
        }
        try store.delete("Basic video")
        XCTAssertThrowsError(try store.get("Basic video")) { error in
            XCTAssertEqual(error as? StudioPlanTemplateStoreError, .notFound("Basic video"))
        }
        XCTAssertTrue(FileManager.default.fileExists(
            atPath: StudioPlanFixtures.builtInTemplates.appendingPathComponent("basic-video" + StudioPlanTemplate.fileExtension).path
        ))
    }

    func testImportReportsWarningsAndRejectsInvalidFilesWithoutSavingThem() throws {
        let store = newStore()

        let imported = try store.importTemplate(from: templateFixtures.appendingPathComponent("warnings.tinyclips-plan.json"))

        XCTAssertEqual(imported.id, "Lenient")
        XCTAssertEqual(imported.warnings.count, 3)
        let saved = try String(contentsOf: localFolder.appendingPathComponent("Lenient" + StudioPlanTemplate.fileExtension), encoding: .utf8)
        XCTAssertEqual(try StudioPlanTemplateJSON.read(saved).warnings, [])
        XCTAssertNotNil(invalid { _ = try store.importTemplate(from: templateFixtures.appendingPathComponent("missing-title.tinyclips-plan.json")) })
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: localFolder.path).count, 1)
    }

    func testIDsThatLeaveTheirFolderAreNotFound() throws {
        let secret = root.appendingPathComponent("secret" + StudioPlanTemplate.fileExtension)
        try Data(StudioPlanTemplateJSON.write(StudioPlanTemplate(name: "S", segments: [StudioPlanTemplateSegment(title: "T")])).utf8).write(to: secret)
        let nested = localFolder.appendingPathComponent("sub", isDirectory: true)
        try FileManager.default.createDirectory(at: nested, withIntermediateDirectories: true)
        try FileManager.default.copyItem(at: secret, to: nested.appendingPathComponent(secret.lastPathComponent))
        let store = newStore()

        for id in ["..\\secret", "../secret", "sub\\secret", "sub/secret", "builtin:..\\Local\\secret", "builtin:../Local/secret", "builtin:", "..", ""] {
            XCTAssertThrowsError(try store.get(id), id) { error in
                XCTAssertEqual(error as? StudioPlanTemplateStoreError, .notFound(id), id)
            }
            if !StudioPlanTemplateStore.isBuiltIn(id) {
                XCTAssertThrowsError(try store.delete(id), id) { error in
                    XCTAssertEqual(error as? StudioPlanTemplateStoreError, .notFound(id), id)
                }
            }
        }

        XCTAssertTrue(FileManager.default.fileExists(atPath: secret.path))
        XCTAssertTrue(FileManager.default.fileExists(atPath: nested.appendingPathComponent(secret.lastPathComponent).path))
    }

    func testAnUnreadableLocalTemplateIsListedWithItsErrorAndCanBeDeleted() throws {
        try FileManager.default.createDirectory(at: localFolder, withIntermediateDirectories: true)
        try Data([0xFF, 0xFE, 0x00]).write(to: localFolder.appendingPathComponent("Broken" + StudioPlanTemplate.fileExtension))
        let store = newStore()

        let broken = try XCTUnwrap(store.list().first { $0.id == "Broken" })

        XCTAssertEqual(broken.name, "Broken")
        XCTAssertEqual(broken.segmentCount, 0)
        XCTAssertFalse(broken.isBuiltIn)
        XCTAssertFalse(broken.error?.isEmpty ?? true)
        try store.delete("Broken")
        XCTAssertFalse(store.list().contains { $0.id == "Broken" })
    }

    func testAMissingLocalFolderListsOnlyTheBuiltIns() {
        let store = newStore()

        XCTAssertEqual(store.list().count, 3)
        XCTAssertFalse(FileManager.default.fileExists(atPath: localFolder.path))
    }

    func testDuplicatingMakesANumberedLocalCopyAndRenamingMovesTheFile() throws {
        let store = newStore()

        let copy = try store.duplicate("builtin:tutorial")
        let second = try store.duplicate("builtin:tutorial")

        XCTAssertEqual(copy, "Tutorial copy")
        XCTAssertEqual(second, "Tutorial copy 2")
        XCTAssertEqual(try store.get(copy).template.segments, try store.get("builtin:tutorial").template.segments)

        let renamed = try store.rename(second, to: "My walkthrough")

        XCTAssertEqual(renamed, "My walkthrough")
        XCTAssertEqual(try store.get(renamed).template.name, "My walkthrough")
        XCTAssertThrowsError(try store.get(second))
        XCTAssertThrowsError(try store.rename("builtin:tutorial", to: "Mine")) { error in
            XCTAssertEqual(error as? StudioPlanTemplateStoreError, .builtInReadOnly)
        }
        XCTAssertThrowsError(try store.rename(copy, to: "My walkthrough")) { error in
            XCTAssertEqual(error as? StudioPlanTemplateStoreError, .exists("My walkthrough"))
        }
        XCTAssertEqual(Set(store.list().filter { !$0.isBuiltIn }.map(\.id)), ["Tutorial copy", "My walkthrough"])
    }

    func testTheEditorsTemplateActionsSayWhatHappened() throws {
        let store = newStore()
        let plan = StudioPlan(segments: [StudioPlanSegment(id: "a", title: "Intro")])

        XCTAssertEqual(store.saveAsTemplate(StudioPlan(), name: "Mine", description: nil, replace: false),
                       .failed("Add a segment to the plan before saving it as a template."))
        XCTAssertEqual(store.saveAsTemplate(plan, name: " - _ ", description: nil, replace: false),
                       .failed("Give the template a name with at least one letter or number."))
        XCTAssertEqual(store.saveAsTemplate(plan, name: "Mine", description: nil, replace: false),
                       .done("Saved “Mine” as a template.", id: "Mine"))
        XCTAssertEqual(store.saveAsTemplate(plan, name: "Mine", description: nil, replace: false),
                       .exists("You already have a template named “Mine”. Replace it?"))
        XCTAssertEqual(store.saveAsTemplate(plan, name: "Mine", description: "Short", replace: true),
                       .done("Saved “Mine” as a template.", id: "Mine"))
        XCTAssertEqual(try store.get("Mine").template.description, "Short")

        XCTAssertEqual(store.deleteTemplate("builtin:tutorial", name: "Tutorial"),
                       .failed("Built-in templates can't be deleted."))
        XCTAssertEqual(store.renameTemplate("builtin:tutorial", to: "Mine 2"),
                       .failed("Built-in templates can't be renamed. Duplicate one to change it."))
        XCTAssertEqual(store.duplicateTemplate("builtin:tutorial"), .done("Duplicated as “Tutorial copy”.", id: "Tutorial copy"))
        XCTAssertEqual(store.renameTemplate("Tutorial copy", to: "Mine"),
                       .failed("You already have a template named “Mine”. Choose another name."))
        XCTAssertEqual(store.renameTemplate("Mine", to: "MINE"), .done("Renamed the template to “MINE”.", id: "MINE"))
        XCTAssertEqual(store.list().filter { !$0.isBuiltIn }.map(\.id), ["MINE", "Tutorial copy"])
        XCTAssertEqual(store.deleteTemplate("MINE", name: "MINE"), .done("Deleted the template “MINE”.", id: "MINE"))
        XCTAssertEqual(store.list().filter { !$0.isBuiltIn }.map(\.id), ["Tutorial copy"])
    }

    func testExportingAPlanNamesTheTemplateAfterItsFile() throws {
        let plan = StudioPlan(segments: [StudioPlanSegment(id: "a", title: "Intro")])
        let named = root.appendingPathComponent("Launch video.tinyclips-plan.json")
        let unnamed = root.appendingPathComponent(" .tinyclips-plan.json")

        XCTAssertEqual(StudioPlanTemplateStore.exportPlan(StudioPlan(), to: named, fallbackName: "Demo"),
                       .failed("Add a segment to the plan before exporting it."))
        XCTAssertEqual(StudioPlanTemplateStore.exportPlan(plan, to: named, fallbackName: "Demo"),
                       .done("Exported the plan as “Launch video.tinyclips-plan.json”.", id: nil))
        XCTAssertEqual(StudioPlanTemplateStore.exportPlan(plan, to: unnamed, fallbackName: "Demo"),
                       .done("Exported the plan as “ .tinyclips-plan.json”.", id: nil))

        let launch = try StudioPlanTemplateJSON.read(data: Data(contentsOf: named)).template
        XCTAssertEqual(launch.name, "Launch video")
        XCTAssertEqual(launch.segments.map(\.title), ["Intro"])
        XCTAssertEqual(try StudioPlanTemplateJSON.read(data: Data(contentsOf: unnamed)).template.name, "Demo")
    }

    private func builtInFiles(in directory: URL) throws -> [URL] {
        try FileManager.default.contentsOfDirectory(at: directory, includingPropertiesForKeys: nil)
            .filter { $0.lastPathComponent.hasSuffix(StudioPlanTemplate.fileExtension) }
            .sorted { $0.lastPathComponent < $1.lastPathComponent }
    }
}

private struct TemplateCases: Decodable {
    struct Case: Decodable {
        struct Segment: Decodable {
            let title: String
            let captureMode: String
            let layout: String?
        }

        let file: String
        let result: String
        let name: String?
        let segments: [Segment]?
        let warnings: [String]?
        let errorField: String?
    }

    let cases: [Case]
}
