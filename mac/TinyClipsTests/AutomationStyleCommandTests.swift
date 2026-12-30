import XCTest
@testable import TinyClips

@MainActor
final class AutomationStyleCommandTests: XCTestCase {
    private struct Harness {
        var root: URL
        var router: AutomationCommandRouter
        var store: StudioProjectStore
        var styles: StudioStyleCatalog
        var looks: ScreenshotLookCatalog
        var projectID: String
        var defaultID: Box
    }

    final class Box { var value = "" }

    private static var repoRoot: URL {
        URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
    }

    private func makeHarness() throws -> Harness {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("TinyClipsStyleCmd-\(UUID().uuidString)")
        let store = StudioProjectStore(rootURL: root.appendingPathComponent("Projects"), now: { Date(timeIntervalSince1970: 42) })
        let paths = try store.beginRecording()
        let project = try store.completeRecording(id: paths.id, request: StudioProjectCreationRequest(
            screenWidth: 640, screenHeight: 480, screenDuration: 10, appVersion: "test"))
        let box = Box()
        let styles = StudioStyleCatalog(url: root.appendingPathComponent("styles.json"),
                                        defaultID: { box.value }, setDefaultID: { box.value = $0 })
        let looks = ScreenshotLookCatalog(url: root.appendingPathComponent("looks.json"))
        let contract = try AutomationContract.load(from: Self.repoRoot.appendingPathComponent("shared/automation/commands.json"))
        let router = AutomationCommandRouter(controller: AutomationController(contract: contract), studioStore: store,
                                             studioStyles: styles, screenshotStyles: looks)
        return Harness(root: root, router: router, store: store, styles: styles, looks: looks, projectID: project.id, defaultID: box)
    }

    private func assertError(_ code: AutomationErrorCode, file: StaticString = #filePath, line: UInt = #line,
                             _ body: () async throws -> Void) async {
        do {
            try await body()
            XCTFail("Expected \(code)", file: file, line: line)
        } catch let error as AutomationError {
            XCTAssertEqual(error.code, code, error.message, file: file, line: line)
        } catch {
            XCTFail("Unexpected \(error)", file: file, line: line)
        }
    }

    func testStudioStyleSaveListGetReplaceAndDelete() async throws {
        let h = try makeHarness()
        defer { try? FileManager.default.removeItem(at: h.root) }
        let saved = try await h.router.execute(command: "studio.style.save", params: [
            "name": "Mine", "style": ["canvas": ["padding": 0.1]]])
        let id = try XCTUnwrap(saved["styleId"] as? String)
        await assertError(.conflict) {
            _ = try await h.router.execute(command: "studio.style.save", params: ["name": "mine", "style": ["canvas": [:]]])
        }
        await assertError(.invalidParams) {
            _ = try await h.router.execute(command: "studio.style.save", params: ["name": "x"])
        }
        let again = try await h.router.execute(command: "studio.style.save", params: [
            "name": "Mine", "replace": true, "style": ["canvas": ["padding": 0.2]]])
        XCTAssertEqual(again["styleId"] as? String, id)
        let list = try await h.router.execute(command: "studio.style.list", params: [:])
        XCTAssertEqual((list["styles"] as? [[String: Any]])?.count, 1)
        let get = try await h.router.execute(command: "studio.style.get", params: ["styleId": id])
        XCTAssertEqual((get["canvas"] as? [String: Any])?["padding"] as? Double, 0.2)

        h.defaultID.value = id
        let deleted = try await h.router.execute(command: "studio.style.delete", params: ["styleId": id])
        XCTAssertEqual(deleted["deleted"] as? Bool, true)
        XCTAssertNotEqual(h.defaultID.value, id)
        await assertError(.notFound) {
            _ = try await h.router.execute(command: "studio.style.get", params: ["styleId": id])
        }
    }

    func testStudioStyleSaveFromProjectAndApplyIsOneUndoableEditWithTokens() async throws {
        let h = try makeHarness()
        defer { try? FileManager.default.removeItem(at: h.root) }
        let saved = try await h.router.execute(command: "studio.style.save", params: [
            "name": "From project", "projectId": h.projectID])
        let id = try XCTUnwrap(saved["styleId"] as? String)

        let read = try await h.router.execute(command: "studio.project.get", params: ["projectId": h.projectID])
        let revision = try XCTUnwrap(read["revision"] as? String)
        let modified = try XCTUnwrap((read["project"] as? [String: Any])?["modifiedAt"])
        await assertError(.conflict) {
            _ = try await h.router.execute(command: "studio.style.apply", params: [
                "styleId": id, "projectId": h.projectID, "expectedRevision": "stale", "expectedModifiedAt": modified])
        }
        let applied = try await h.router.execute(command: "studio.style.apply", params: [
            "styleId": id, "projectId": h.projectID, "sections": ["background"],
            "expectedRevision": revision, "expectedModifiedAt": modified])
        XCTAssertEqual(applied["applied"] as? [String], ["background"])
        XCTAssertNotNil(applied["revision"] as? String)
    }

    func testMarkDefaultsPatchIsValidated() async throws {
        let h = try makeHarness()
        defer { try? FileManager.default.removeItem(at: h.root) }
        func edit(_ defaults: [String: Any]) async throws -> [String: Any] {
            let read = try await h.router.execute(command: "studio.project.get", params: ["projectId": h.projectID])
            return try await h.router.execute(command: "studio.project.edit", params: [
                "projectId": h.projectID, "patch": ["canvas": ["markDefaults": defaults]],
                "expectedRevision": try XCTUnwrap(read["revision"]),
                "expectedModifiedAt": try XCTUnwrap((read["project"] as? [String: Any])?["modifiedAt"])])
        }
        let ok = try await edit(["arrow": ["fill": "#FF0000"]])
        XCTAssertNotNil(ok["revision"] as? String)
        await assertError(.invalidParams) { _ = try await edit(["arrow": ["fill": "red"]]) }
        await assertError(.invalidParams) { _ = try await edit(["shape": ["shapeFillOpacity": 2]]) }
        let more = try await edit([
            "line": ["fill": "#00FF00"],
            "pointer": ["fill": "#FFFFFF", "fillOpacity": 0.5],
            "callout": ["calloutShape": "oval"]])
        XCTAssertNotNil(more["revision"] as? String)
        await assertError(.invalidParams) { _ = try await edit(["line": ["fill": "green"]]) }
        await assertError(.invalidParams) { _ = try await edit(["pointer": ["fillOpacity": 2]]) }
        await assertError(.invalidParams) { _ = try await edit(["callout": ["calloutShape": "hexagon"]]) }

        func markDefaults(_ result: [String: Any]) throws -> [String: Any] {
            try XCTUnwrap(((result["project"] as? [String: Any])?["canvas"] as? [String: Any])?["markDefaults"] as? [String: Any])
        }
        let faded = try markDefaults(try await edit(["fadeIn": 0.5, "fadeOut": 3]))
        XCTAssertEqual(faded["fadeIn"] as? Double, 0.5)
        XCTAssertEqual(faded["fadeOut"] as? Double, 3)
        XCTAssertEqual((faded["arrow"] as? [String: Any])?["fill"] as? String, "#FF0000", "fades merge with the kinds already set")
        let cleared = try markDefaults(try await edit(["fadeOut": NSNull()]))
        XCTAssertEqual(cleared["fadeIn"] as? Double, 0.5)
        XCTAssertNil(cleared["fadeOut"])
        await assertError(.invalidParams) { _ = try await edit(["fadeIn": 3.5]) }
        await assertError(.invalidParams) { _ = try await edit(["fadeOut": -1]) }
        await assertError(.invalidParams) { _ = try await edit(["fadeOut": "slow"]) }
    }

    func testStyleSaveAndGetCarryTheMarkDefaultFades() async throws {
        let h = try makeHarness()
        defer { try? FileManager.default.removeItem(at: h.root) }
        let saved = try await h.router.execute(command: "studio.style.save", params: [
            "name": "Fades", "style": ["canvas": ["markDefaults": ["fadeIn": 0.5, "fadeOut": 9]]]])
        let id = try XCTUnwrap(saved["styleId"] as? String)
        let get = try await h.router.execute(command: "studio.style.get", params: ["styleId": id])
        let defaults = try XCTUnwrap((get["canvas"] as? [String: Any])?["markDefaults"] as? [String: Any])
        XCTAssertEqual(defaults["fadeIn"] as? Double, 0.5)
        XCTAssertEqual(defaults["fadeOut"] as? Double, 3, "a style's fade is clamped like its other mark defaults")
    }

    func testScreenshotStyleExpansionCustomizedAndConflictGuard() async throws {
        let h = try makeHarness()
        defer { try? FileManager.default.removeItem(at: h.root) }
        let palette: [String: Any] = [
            "canvas": ["backdrop": "solid", "primary": "#102030", "padding": 40],
            "marks": ["ink": "#FF0000", "width": 6,
                      "image": ["opacity": 0.4, "cornerRadius": 12, "dropShadow": ["enabled": false, "offsetY": -9, "opacity": 0.6]]]]
        let saved = try await h.router.execute(command: "screenshot.style.save", params: ["name": "Red", "style": palette])
        let id = try XCTUnwrap(saved["styleId"] as? String)
        let get = try await h.router.execute(command: "screenshot.style.get", params: ["styleId": id])
        XCTAssertEqual(get["customized"] as? Bool, false)
        let style = try XCTUnwrap(get["style"] as? [String: Any])
        XCTAssertEqual((style["canvas"] as? [String: Any])?["primary"] as? String, "#102030")
        XCTAssertEqual((style["marks"] as? [String: Any])?["ink"] as? String, "#FF0000")
        let image = try XCTUnwrap((style["marks"] as? [String: Any])?["image"] as? [String: Any])
        XCTAssertEqual(image["cornerRadius"] as? Double, 12)
        XCTAssertEqual(image["opacity"] as? Double, 0.4)
        let shadow = try XCTUnwrap(image["dropShadow"] as? [String: Any])
        XCTAssertEqual(shadow["enabled"] as? Bool, false)
        XCTAssertEqual(shadow["offsetY"] as? Double, -9)
        XCTAssertEqual(shadow["opacity"] as? Double, 0.6)
        XCTAssertEqual(shadow["blur"] as? Double, 4)
        for key in ["imagePath", "rotationDegrees", "bounds"] {
            await assertError(.invalidParams) {
                _ = try await h.router.execute(command: "screenshot.style.save", params: [
                    "name": "Bad", "style": ["marks": ["image": [key: 1]]]])
            }
        }

        await assertError(.conflict) {
            _ = try await h.router.execute(command: "screenshot.style.save", params: ["name": "red", "style": palette])
        }
        await assertError(.invalidParams) {
            _ = try await h.router.execute(command: "screenshot.style.save", params: [
                "name": "Bad", "style": ["marks": ["ink": "nope"]]])
        }
        _ = try await h.router.execute(command: "screenshot.style.save", params: ["name": "Red", "style": palette, "replace": true])
        let list = try await h.router.execute(command: "screenshot.style.list", params: [:])
        XCTAssertEqual((list["styles"] as? [[String: Any]])?.count, 1)
        _ = try await h.router.execute(command: "screenshot.style.delete", params: ["styleId": id])
        XCTAssertTrue(h.looks.looks.isEmpty)
    }

    func testStudioStyleSaveFromScreenshotStyleReportsMapping() async throws {
        let h = try makeHarness()
        defer { try? FileManager.default.removeItem(at: h.root) }
        let shot = try await h.router.execute(command: "screenshot.style.save", params: [
            "name": "Shot", "style": ["canvas": ["backdrop": "solid", "primary": "#102030"]]])
        let saved = try await h.router.execute(command: "studio.style.save", params: [
            "name": "From shot", "screenshotStyleId": try XCTUnwrap(shot["styleId"] as? String)])
        XCTAssertNotNil(saved["exact"] as? [String])
        XCTAssertNotNil(saved["approximate"] as? [String])
        XCTAssertNotNil(saved["skipped"] as? [String])
        XCTAssertNotNil(saved["notBroughtOver"] as? [String])
    }

    private func tokens(_ h: Harness, _ id: String) async throws -> [String: Any] {
        let read = try await h.router.execute(command: "studio.project.get", params: ["projectId": id])
        return ["projectId": id, "expectedRevision": try XCTUnwrap(read["revision"]),
                "expectedModifiedAt": try XCTUnwrap((read["project"] as? [String: Any])?["modifiedAt"])]
    }

    private func saveSolidStyle(_ h: Harness) async throws -> String {
        let saved = try await h.router.execute(command: "studio.style.save", params: [
            "name": "Solid", "style": [
                "canvas": ["background": ["style": "solid", "primary": "#112233"],
                           "markDefaults": ["arrow": ["fill": "#F97316"]]]]])
        return try XCTUnwrap(saved["styleId"] as? String)
    }

    func testApplyKeepsAnImageBackgroundAndReportsItSkipped() async throws {
        let h = try makeHarness()
        defer { try? FileManager.default.removeItem(at: h.root) }
        var project = try h.store.load(id: h.projectID)
        project.canvas.background = StudioBackground(style: .image, primary: "#000000", image: "bg.png")
        _ = try h.store.save(project, replacing: try h.store.load(id: h.projectID))
        let id = try await saveSolidStyle(h)
        var params = try await tokens(h, h.projectID)
        params["styleId"] = id
        params["sections"] = ["background"]
        let result = try await h.router.execute(command: "studio.style.apply", params: params)
        let skipped = try XCTUnwrap(result["skipped"] as? [[String: Any]])
        XCTAssertEqual(skipped.first?["section"] as? String, "background")
        XCTAssertEqual(skipped.first?["reason"] as? String, "image")
        XCTAssertEqual(try h.store.load(id: h.projectID).canvas.background.image, "bg.png")
    }

    func testApplyOnAMultiClipProjectSkipsPerClipSections() async throws {
        let h = try makeHarness()
        defer { try? FileManager.default.removeItem(at: h.root) }
        let fixture = Self.repoRoot.appendingPathComponent("shared/studio/fixtures/timeline/two-clips-native-flat.json")
        let project = try StudioJSON.makeDecoder().decode(StudioProject.self, from: Data(contentsOf: fixture))
        _ = try h.store.save(project)
        let id = try await saveSolidStyle(h)
        var params = try await tokens(h, project.id)
        params["styleId"] = id
        params["sections"] = ["background", "frame", "marks", "screen", "camera", "pointer"]
        let result = try await h.router.execute(command: "studio.style.apply", params: params)
        XCTAssertEqual(Set(try XCTUnwrap(result["applied"] as? [String])), ["background", "frame", "marks"])
        let skipped = try XCTUnwrap(result["skipped"] as? [[String: Any]])
        XCTAssertEqual(Set(skipped.compactMap { $0["section"] as? String }), ["screen", "camera", "pointer"])
        XCTAssertTrue(skipped.allSatisfy { $0["reason"] as? String == "multiClip" })
        XCTAssertEqual(try h.store.load(id: project.id).canvas.background.primary, "#112233")
    }

    func testStaleTokensOnAStoredProjectAreAConflictAndChangeNothing() async throws {
        let h = try makeHarness()
        defer { try? FileManager.default.removeItem(at: h.root) }
        let id = try await saveSolidStyle(h)
        var params = try await tokens(h, h.projectID)
        let before = try h.store.load(id: h.projectID)
        params["styleId"] = id
        params["expectedModifiedAt"] = "2000-01-01T00:00:00Z"
        await assertError(.conflict) { _ = try await h.router.execute(command: "studio.style.apply", params: params) }
        XCTAssertEqual(try h.store.load(id: h.projectID), before)
    }

    func testStyleDeletesNeedApprovalAndTheDeleteScope() throws {
        let contract = try AutomationContract.load(from: Self.repoRoot.appendingPathComponent("shared/automation/commands.json"))
        for command in ["studio.style.delete", "screenshot.style.delete"] {
            XCTAssertEqual(AutomationPolicy.decide(enabled: true, clientScopes: ["delete"], command: command, contract: contract), .approve)
            XCTAssertEqual(AutomationPolicy.decide(enabled: true, clientScopes: ["read", "edit"], command: command, contract: contract),
                           .deny(.missingScope))
        }
    }

    func testScreenshotBackdropFallbacksFollowTheWindowsHandler() async throws {
        let h = try makeHarness()
        defer { try? FileManager.default.removeItem(at: h.root) }
        func canvas(_ name: String, _ canvas: [String: Any]) async throws -> [String: Any] {
            let saved = try await h.router.execute(command: "screenshot.style.save", params: ["name": name, "style": ["canvas": canvas]])
            let get = try await h.router.execute(command: "screenshot.style.get", params: ["styleId": try XCTUnwrap(saved["styleId"] as? String)])
            return try XCTUnwrap((get["style"] as? [String: Any])?["canvas"] as? [String: Any])
        }
        let partial = try await canvas("Partial", ["primary": "#112233"])
        XCTAssertEqual(partial["backdrop"] as? String, "gradient")
        XCTAssertEqual(partial["primary"] as? String, "#112233")
        XCTAssertNotNil(partial["secondary"] as? String)
        XCTAssertNotNil(partial["direction"])
        let ignored = try await canvas("Ignored", ["backdrop": "none", "primary": "#112233"])
        XCTAssertEqual(ignored["backdrop"] as? String, "none")
        await assertError(.invalidParams) { _ = try await canvas("NoPrimary", ["backdrop": "solid"]) }
        await assertError(.invalidParams) { _ = try await canvas("OneStop", ["backdrop": "gradient", "primary": "#112233"]) }
        let explicit = try await canvas("Explicit", ["backdrop": "gradient", "primary": "#112233", "secondary": "#445566"])
        XCTAssertEqual(explicit["direction"] as? Double, 45)
    }
}
