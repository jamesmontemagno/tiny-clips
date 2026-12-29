import XCTest
import CoreGraphics
import ImageIO
import UniformTypeIdentifiers
@testable import TinyClips

final class AutomationPolicyTests: XCTestCase {
    func testNightlySetupUsesTheSameSocketAndPairingForShellAndMCP() throws {
        let endpoint = "/Users/test/Library/Application Support/TinyClips Nightly/automation.sock"
        let setup = AgentSetupCommands(isNightly: true, endpoint: endpoint)
        let command = setup.command("tinyclips status")
        let json = try setup.mcpConfiguration()
        let root = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(json.utf8)) as? [String: Any])
        let servers = try XCTUnwrap(root["mcpServers"] as? [String: [String: Any]])
        let env = try XCTUnwrap(servers["tinyclips"]?["env"] as? [String: String])
        XCTAssertEqual(env["TINYCLIPS_AUTOMATION_ENDPOINT"], endpoint)
        XCTAssertEqual(env["TINYCLIPS_AGENT_CONFIG"], NSHomeDirectory() + "/.config/tinyclips/agent-nightly.json")
        for (key, value) in env {
            XCTAssertTrue(command.contains("export \(key)='\(value)'"))
        }
        let release = AgentSetupCommands(isNightly: false, endpoint: "/release")
        XCTAssertEqual(release.command("tinyclips status"), "tinyclips status")
        XCTAssertFalse(try release.mcpConfiguration().contains("TINYCLIPS_"))
    }

    private struct PolicyFixture: Decodable {
        struct Case: Decodable {
            var name: String
            var enabled: Bool
            var scopes: [String]?
            var command: String
            var decision: String
        }
        var cases: [Case]
    }

    private static var repoRoot: URL {
        URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
    }

    private func loadContract() throws -> AutomationContract {
        try AutomationContract.load(from: Self.repoRoot.appendingPathComponent("shared/automation/commands.json"))
    }

    func testSharedLibraryQueryFixtures() throws {
        let data = try Data(contentsOf: Self.repoRoot.appendingPathComponent("shared/automation/fixtures/library-query.json"))
        let fixture = try XCTUnwrap(JSONSerialization.jsonObject(with: data) as? [String: Any])
        let formatter = ISO8601DateFormatter()
        let root = URL(fileURLWithPath: "/captures")
        let items = try XCTUnwrap(fixture["items"] as? [[String: String]]).map { item in
            AutomationLibrary.Item(path: root.appendingPathComponent(item["name"]!).path, kind: item["kind"]!,
                                   createdAt: formatter.date(from: item["createdAt"]!)!, sizeBytes: 123)
        }
        for test in try XCTUnwrap(fixture["cases"] as? [[String: Any]]) {
            var params = try XCTUnwrap(test["params"] as? [String: Any])
            var names: [String] = []
            for pageNumber in 0..<10 {
                let page = try AutomationLibrary.query(items, params: params, roots: [root])
                names += try XCTUnwrap(page["items"] as? [[String: Any]]).compactMap { $0["name"] as? String }
                guard let cursor = page["nextCursor"] as? String else { break }
                XCTAssertLessThan(pageNumber, 9, "Cursor did not terminate")
                params["cursor"] = cursor
            }
            XCTAssertEqual(names, test["names"] as? [String])
        }
        for invalid in try XCTUnwrap(fixture["invalid"] as? [[String: Any]]) {
            XCTAssertThrowsError(try AutomationLibrary.query(items, params: invalid, roots: [root])) {
                XCTAssertEqual(($0 as? AutomationError)?.code, .invalidParams)
            }
        }
        let first = try AutomationLibrary.query(items, params: ["limit": 1], roots: [root])
        let params: [String: Any] = ["limit": 500, "cursor": try XCTUnwrap(first["nextCursor"])]
        let next = try AutomationLibrary.query(items.filter { $0.kind != "video" }, params: params, roots: [root])
        XCTAssertEqual((next["items"] as? [[String: Any]])?.count, 4)
        XCTAssertNil(next["nextCursor"])
        XCTAssertThrowsError(try AutomationLibrary.query(items, params: params, roots: [root.appendingPathComponent("changed")])) {
            XCTAssertEqual(($0 as? AutomationError)?.code, .conflict)
        }
        let nullKind = try AutomationLibrary.query(items, params: ["kind": NSNull()], roots: [root])
        XCTAssertEqual((nullKind["items"] as? [[String: Any]])?.count, items.count)
    }

    func testSavedPreviewIsBoundedOrientedAndDoesNotMutateSource() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString).resolvingSymlinksInPath()
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: root) }
        let context = try XCTUnwrap(CGContext(data: nil, width: 2048, height: 1024, bitsPerComponent: 8,
                                              bytesPerRow: 2048 * 4, space: CGColorSpaceCreateDeviceRGB(),
                                              bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue))
        context.setFillColor(CGColor(gray: 0, alpha: 1))
        context.fill(CGRect(x: 0, y: 0, width: 2048, height: 1024))
        let image = try XCTUnwrap(context.makeImage())
        let path = root.appendingPathComponent("redacted.jpg")
        let destination = try XCTUnwrap(CGImageDestinationCreateWithURL(path as CFURL, UTType.jpeg.identifier as CFString, 1, nil))
        CGImageDestinationAddImage(destination, image, [kCGImagePropertyOrientation: 6] as CFDictionary)
        XCTAssertTrue(CGImageDestinationFinalize(destination))
        let original = try Data(contentsOf: path)
        let preview = try AutomationLibrary.preview(path, maxDimension: 256)
        XCTAssertEqual(preview.sourceWidth, 1024)
        XCTAssertEqual(preview.sourceHeight, 2048)
        XCTAssertEqual(preview.width, 128)
        XCTAssertEqual(preview.height, 256)
        XCTAssertLessThanOrEqual(preview.data.count, 2 * 1024 * 1024)
        XCTAssertEqual(try Data(contentsOf: path), original)
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: root.path), ["redacted.jpg"])
        let link = root.appendingPathComponent("link.jpg")
        try FileManager.default.createSymbolicLink(at: link, withDestinationURL: path)
        XCTAssertThrowsError(try AutomationLibrary.preview(link, maxDimension: 256)) {
            XCTAssertEqual(($0 as? AutomationError)?.code, .notFound)
        }
    }

    func testSharedPolicyFixture() throws {
        let contract = try loadContract()
        let data = try Data(contentsOf: Self.repoRoot.appendingPathComponent("shared/automation/fixtures/policy.json"))
        let fixture = try JSONDecoder().decode(PolicyFixture.self, from: data)
        XCTAssertFalse(fixture.cases.isEmpty)

        for testCase in fixture.cases {
            let decision = AutomationPolicy.decide(
                enabled: testCase.enabled,
                clientScopes: testCase.scopes.map(Set.init),
                command: testCase.command,
                contract: contract
            )
            XCTAssertEqual(decision.fixtureValue, testCase.decision, testCase.name)
        }
    }

    func testEveryCommandHasAKnownScope() throws {
        let contract = try loadContract()
        XCTAssertFalse(contract.commands.isEmpty)
        for command in contract.commands {
            XCTAssertNotNil(contract.scopes[command.scope], "\(command.name) uses unknown scope \(command.scope)")
        }
        for scope in contract.sensitiveScopes {
            XCTAssertNotNil(contract.scopes[scope], "Sensitive scope \(scope) is not a contract scope")
        }
        XCTAssertEqual(Set(contract.commands.map(\.name)).count, contract.commands.count, "Duplicate command names")
    }

    func testBundledContractMatchesSharedFile() throws {
        let bundled = try XCTUnwrap(AutomationContract.bundled, "commands.json is missing from the app bundle")
        let shared = try loadContract()
        XCTAssertEqual(bundled.commands.map(\.name), shared.commands.map(\.name))
        XCTAssertEqual(bundled.protocolVersion, shared.protocolVersion)
    }

    @MainActor
    func testRouterOnlyClaimsContractCommands() throws {
        let names = Set(try loadContract().commands.map(\.name))
        XCTAssertTrue(AutomationCommandRouter.supportedCommands.isSubset(of: names))
    }

    @MainActor
    func testUploadIsRetiredAndLibraryExportReplacesIt() throws {
        let contract = try loadContract()
        XCTAssertEqual(contract.retiredScopes, ["upload"])
        XCTAssertEqual(AutomationContract.bundled?.retiredScopes, ["upload"])
        XCTAssertNil(contract.scopes["upload"])
        XCTAssertFalse(AutomationCommandRouter.supportedCommands.contains("library.upload"))
        XCTAssertTrue(AutomationCommandRouter.supportedCommands.contains("library.export"))
        XCTAssertEqual(contract.commands.first(where: { $0.name == "library.export" })?.scope, "export")
    }

    func testPairingDropsRetiredScopes() throws {
        let contract = try loadContract()
        XCTAssertEqual(AutomationController.pairingScopes(["read", "upload"], contract: contract), ["read"])
        XCTAssertNil(AutomationController.pairingScopes(["upload"], contract: contract))
        XCTAssertNil(AutomationController.pairingScopes(["read", "bogus"], contract: contract))
        XCTAssertNil(AutomationController.pairingScopes(nil, contract: contract))
    }

    func testLibraryExportDestinationValidation() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("TinyClipsExport-\(UUID().uuidString)")
        let folder = root.appendingPathComponent("Clips")
        let other = root.appendingPathComponent("Other")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        try FileManager.default.createDirectory(at: other, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: root) }
        let source = folder.appendingPathComponent("Clip.mp4")
        let existing = folder.appendingPathComponent("Taken.mp4")
        try Data().write(to: source)
        try Data().write(to: existing)

        func code(_ path: String) -> AutomationErrorCode? {
            do {
                _ = try AutomationCommandRouter.libraryExportDestination(source: source, rawOutputPath: path, folders: [folder])
                return nil
            } catch let error as AutomationError {
                return error.code
            } catch {
                return .internal
            }
        }

        let valid = try AutomationCommandRouter.libraryExportDestination(
            source: source,
            rawOutputPath: folder.appendingPathComponent("Copy.MP4").path,
            folders: [folder]
        )
        XCTAssertEqual(valid.lastPathComponent, "Copy.MP4")
        XCTAssertEqual(code(other.appendingPathComponent("Copy.mp4").path), .invalidParams)
        XCTAssertEqual(code(folder.appendingPathComponent("Copy.mov").path), .invalidParams)
        XCTAssertEqual(code(folder.appendingPathComponent("Nested/Copy.mp4").path), .invalidParams)
        XCTAssertEqual(code("Copy.mp4"), .invalidParams)
        XCTAssertEqual(code(source.path), .invalidParams)
        XCTAssertEqual(code(existing.path), .conflict)

        let link = root.appendingPathComponent("ClipsLink")
        try FileManager.default.createSymbolicLink(at: link, withDestinationURL: folder)
        XCTAssertNil(code(link.appendingPathComponent("Linked.mp4").path))

        let differentCase = root.appendingPathComponent("clips")
        let caseSensitive = try root.resourceValues(forKeys: [.volumeSupportsCaseSensitiveNamesKey])
            .volumeSupportsCaseSensitiveNames ?? false
        if caseSensitive {
            try FileManager.default.createDirectory(at: differentCase, withIntermediateDirectories: true)
            XCTAssertEqual(code(differentCase.appendingPathComponent("Copy.mp4").path), .invalidParams)
        } else {
            XCTAssertNil(code(differentCase.appendingPathComponent("Copy.mp4").path))
        }
    }

    @MainActor
    func testStudioAutomationCommandsAreDeclaredWithLeastPrivilegeScopes() throws {
        let contract = try loadContract()
        let expected = [
            "studio.projects.list": "read",
            "studio.project.open": "edit",
            "studio.project.openFolder": "read",
            "studio.project.delete": "delete",
            "studio.project.get": "read",
            "studio.project.saveCopy": "export",
            "studio.project.edit": "edit",
            "studio.zoom.suggest": "read",
            "studio.export.options": "read",
            "studio.captions.check": "read",
            "studio.captions.import": "edit",
            "studio.captions.fix": "edit",
            "studio.captions.export": "export",
            "studio.captions.models": "read",
            "studio.captions.generate": "edit",
            "editor.trim": "edit",
            "editor.saveFrame": "edit",
            "studio.export": "export",
            "studio.export.audio": "export",
            "studio.export.frame": "export",
            "studio.annotation.media.add": "edit",
            "studio.highlight.list": "read",
            "studio.highlight.set": "edit",
            "studio.highlight.delete": "edit",
            "studio.highlight.export": "export"
        ]
        for (name, scope) in expected {
            XCTAssertEqual(contract.commands.first(where: { $0.name == name })?.scope, scope)
            // These two are only advertised on a Mac that can generate captions.
            if !["studio.captions.models", "studio.captions.generate"].contains(name) {
                XCTAssertTrue(AutomationCommandRouter.supportedCommands.contains(name))
            }
        }
        let projectList = try XCTUnwrap(contract.commands.first(where: { $0.name == "studio.projects.list" }))
        XCTAssertTrue(projectList.description.contains("projectId and isReadable"))
        XCTAssertTrue(projectList.description.contains("studio.project.delete"))
    }

    @MainActor
    func testStudioPreviewSwitchIsNotAnAgentSetting() {
        XCTAssertNil(AutomationSetting.named("studioPreviewEnabled"))
    }

    @MainActor
    func testClickStylesAndBounceSettingsAreCheckedLikeTheOtherPointerEffects() throws {
        func patch(_ name: String, _ key: String, _ value: Any) -> [String: Any] {
            ["overlays": [name: [key: value]]]
        }
        for style in ["ring", "ripple", "pulse", "target", "burst", "confetti"] {
            XCTAssertNoThrow(try AutomationCommandRouter.validatePointerEffects(in: patch("clicks", "style", style)), style)
        }
        for style in ["pop", "press", "spring"] {
            XCTAssertNoThrow(try AutomationCommandRouter.validatePointerEffects(in: patch("cursor", "clickBounceStyle", style)), style)
        }
        for amount in [0.1, 0.35, 0.8] {
            XCTAssertNoThrow(try AutomationCommandRouter.validatePointerEffects(in: patch("cursor", "clickBounceAmount", amount)))
        }

        XCTAssertThrowsError(try AutomationCommandRouter.validatePointerEffects(in: patch("clicks", "style", "sparkle"))) { error in
            XCTAssertTrue(error.localizedDescription.contains("overlays.clicks.style"))
        }
        XCTAssertThrowsError(try AutomationCommandRouter.validatePointerEffects(in: patch("clicks", "style", 3)))
        XCTAssertThrowsError(try AutomationCommandRouter.validatePointerEffects(in: patch("cursor", "clickBounceStyle", "bounce"))) { error in
            XCTAssertTrue(error.localizedDescription.contains("overlays.cursor.clickBounceStyle"))
        }
        XCTAssertThrowsError(try AutomationCommandRouter.validatePointerEffects(in: patch("cursor", "clickBounceStyle", true)))
        for amount in [0.05, 0.9, -1.0] {
            XCTAssertThrowsError(try AutomationCommandRouter.validatePointerEffects(in: patch("cursor", "clickBounceAmount", amount)))
        }
        XCTAssertThrowsError(try AutomationCommandRouter.validatePointerEffects(in: patch("cursor", "clickBounceAmount", "big")))
    }

    @MainActor
    func testNativeRecordingSourceEditsKeepTheV4ManifestAndItsRevision() async throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        let store = StudioProjectStore(rootURL: root, now: { Date(timeIntervalSince1970: 42) })
        let paths = try store.beginRecording()
        let id = paths.id
        var project = try store.completeRecording(id: id, request: StudioProjectCreationRequest(
            screenWidth: 640, screenHeight: 480, screenDuration: 10, appVersion: "test"
        ))
        project.mediaSources?[0].sources.events = "clicks.json"
        project.timeline?.clips[0].audio = StudioAudio(muted: true)
        project.timeline?.clips[0].edits = StudioEdits(trimStart: 2, trimEnd: 8)
        try store.save(project)
        let events = StudioEvents(clicks: [StudioClickEvent(t: 3, x: 0.5, y: 0.5)])
        try StudioJSON.makeEncoder().encode(events).write(to: paths.projectDirectory.appendingPathComponent("clicks.json"))
        let controller = AutomationController(contract: try loadContract())
        let router = AutomationCommandRouter(controller: controller, studioStore: store)
        let query = ["projectId": id]
        let read = try await router.execute(command: "studio.project.get", params: query)
        let view = try XCTUnwrap(read["project"] as? [String: Any])
        XCTAssertEqual(view["schemaVersion"] as? Int, 4)
        XCTAssertEqual((view["audio"] as? [String: Any])?["muted"] as? Bool, true)
        let lane = try await router.execute(command: "studio.timeline.get", params: query)
        XCTAssertEqual(read["revision"] as? String, lane["revision"] as? String)
        let suggestions = try await router.execute(command: "studio.zoom.suggest", params: query)
        XCTAssertEqual(suggestions["count"] as? Int, 1)

        let effects: [String: Any] = ["cursor": ["clickBounce": true], "clicks": ["color": "#22AA00", "duration": 0.9]]
        XCTAssertThrowsError(try AutomationCommandRouter.validatePointerEffects(in: ["overlays": ["cursor": ["clickBounce": 1]]]))
        XCTAssertThrowsError(try AutomationCommandRouter.validatePointerEffects(in: ["overlays": ["clicks": ["duration": -1]]]))
        let patch: [String: Any] = ["canvas": ["padding": 0.12], "audio": ["volume": 0.4], "overlays": effects,
                                    "edits": ["trimEnd": 7], "zooms": try XCTUnwrap(suggestions["suggestions"])]
        var args: [String: Any] = ["projectId": id, "patch": patch, "expectedModifiedAt": try XCTUnwrap(view["modifiedAt"]),
                                   "expectedRevision": try XCTUnwrap(read["revision"])]
        let result = try await router.execute(command: "studio.project.edit", params: args)
        let edited = try store.load(id: id)
        XCTAssertEqual(edited.schemaVersion, 4)
        XCTAssertEqual(edited.mediaSources, project.mediaSources)
        XCTAssertEqual(edited.canvas.padding, 0.12)
        XCTAssertEqual(edited.audio, project.audio)
        let clip = try XCTUnwrap(edited.timeline?.clips.first)
        XCTAssertEqual(clip.id, project.timeline?.clips.first?.id)
        XCTAssertEqual(clip.edits.trimStart, 2)
        XCTAssertEqual(clip.edits.trimEnd, 7)
        XCTAssertEqual(clip.audio?.muted, true)
        XCTAssertEqual(clip.audio?.volume, 0.4)
        XCTAssertEqual(clip.overlays?.cursor.clickBounce, true)
        XCTAssertEqual(clip.overlays?.clicks.color, "#22AA00")
        XCTAssertEqual(clip.overlays?.clicks.duration, 0.9)
        XCTAssertEqual(clip.zooms?.count, 1)
        XCTAssertTrue(edited.zooms.isEmpty)
        await assertAutomationError(.conflict) { _ = try await router.execute(command: "studio.project.edit", params: args) }

        args.removeValue(forKey: "patch")
        args["expectedRevision"] = result["revision"]
        args["timing"] = "editedVideo"
        args["text"] = "1\n00:00:00,100 --> 00:00:00,500\nHello\n"
        _ = try await router.execute(command: "studio.captions.import", params: args)
        var saved = try store.load(id: id)
        XCTAssertTrue(saved.captions.cues.isEmpty)
        XCTAssertNil(saved.timeline?.finishedCaptions)
        XCTAssertEqual(saved.timeline?.clips.first?.captions?.cues.first?.start, 2.1)
        let check = try await router.execute(command: "studio.captions.check", params: query)
        XCTAssertEqual(check["cueCount"] as? Int, 1)
        var second = clip
        second.id = "second"
        saved.timeline?.clips.append(second)
        try store.save(saved)
        await assertAutomationError(.notSupported) { _ = try await router.execute(command: "studio.captions.check", params: query) }
        await assertAutomationError(.notSupported) { _ = try await router.execute(command: "studio.zoom.suggest", params: query) }
    }

    func testRecordingIntoTimelineRequiresBothGrants() throws {
        let contract = try loadContract()
        for command in ["studio.timeline.record", "studio.plan.segment.record"] {
            for scope in ["edit", "record"] {
                XCTAssertEqual(AutomationPolicy.decide(enabled: true, clientScopes: [scope],
                                                       command: command, contract: contract), .deny(.missingScope))
            }
            XCTAssertEqual(AutomationPolicy.decide(enabled: true, clientScopes: ["edit", "record"],
                                                   command: command, contract: contract), .allow)
        }
    }

    @MainActor
    func testTimelineCommitRechecksRevisionAndAuthorization() async throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        let fixture = Self.repoRoot.appendingPathComponent("shared/studio/fixtures/timeline/two-clips-native-flat.json")
        let project = try StudioJSON.makeDecoder().decode(StudioProject.self, from: Data(contentsOf: fixture))
        let store = StudioProjectStore(rootURL: root, now: { Date(timeIntervalSince1970: 42) })
        try store.save(project)
        let controller = AutomationController(contract: try loadContract())
        let router = AutomationCommandRouter(controller: controller, studioStore: store)
        let get = try await router.execute(command: "studio.timeline.get", params: ["projectId": project.id])
        XCTAssertEqual(get["duration"] as? Double, 11)
        let params: [String: Any] = ["projectId": project.id, "clipId": "flat-clip", "index": 0,
                                    "expectedModifiedAt": try XCTUnwrap(get["modifiedAt"] as? String),
                                    "expectedRevision": try XCTUnwrap(get["revision"] as? String)]
        do {
            _ = try await router.execute(command: "studio.timeline.move", params: params) {
                throw AutomationError(.missingScope)
            }
            XCTFail("An edit survived revocation.")
        } catch let error as AutomationError {
            XCTAssertEqual(error.code, .missingScope)
        }
        do {
            _ = try await router.execute(command: "studio.timeline.move", params: params) {
                var concurrent = try store.load(id: project.id)
                concurrent.canvas.padding = 0.123
                try store.save(concurrent)
            }
            XCTFail("An edit survived a same-timestamp concurrent write.")
        } catch let error as AutomationError {
            XCTAssertEqual(error.code, .conflict)
        }
        let kept = try store.load(id: project.id)
        XCTAssertEqual(kept.canvas.padding, 0.123)
        XCTAssertEqual(kept.timeline, project.timeline)
        let fresh = try await router.execute(command: "studio.timeline.get", params: ["projectId": project.id])
        var insert = params
        insert["expectedRevision"] = fresh["revision"]
        insert["index"] = nil
        insert["projectTime"] = 2.0
        _ = try await router.execute(command: "studio.timeline.insert", params: insert)
        let saved = try store.load(id: project.id)
        XCTAssertEqual(saved.timeline?.clips.map(\.sourceId), ["native-source", "flat-source", "native-source", "flat-source"])
        XCTAssertEqual(saved.mediaSources, project.mediaSources)
    }

    @MainActor
    func testAgentCanMuteNarrationButCannotSupplyFilesOrReplayAStaleEdit() async throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        let fixture = Self.repoRoot.appendingPathComponent("shared/studio/fixtures/timeline/narration.json")
        let project = try StudioJSON.makeDecoder().decode(StudioProject.self, from: Data(contentsOf: fixture))
        let store = StudioProjectStore(rootURL: root)
        try store.save(project)
        let controller = AutomationController(contract: try loadContract())
        let router = AutomationCommandRouter(controller: controller, studioStore: store)
        let read = try await router.execute(command: "studio.timeline.get", params: ["projectId": project.id])
        let voice = try XCTUnwrap((read["audioClips"] as? [[String: Any]])?.first)
        var args: [String: Any] = ["projectId": project.id, "clipId": try XCTUnwrap(voice["clipId"]), "muted": true,
                                   "expectedRevision": try XCTUnwrap(read["revision"]), "expectedModifiedAt": try XCTUnwrap(read["modifiedAt"])]
        let command = "studio.timeline.audio"
        args["path"] = "another.wav"
        do { _ = try await router.execute(command: command, params: args); XCTFail("Files are UI-only") }
        catch let error as AutomationError { XCTAssertEqual(error.code, .invalidParams) }
        args.removeValue(forKey: "path")
        _ = try await router.execute(command: command, params: args)
        XCTAssertEqual(try store.load(id: project.id).timeline?.audioClips.first?.muted, true)
        do { _ = try await router.execute(command: command, params: args); XCTFail("Stale audio edit") }
        catch let error as AutomationError { XCTAssertEqual(error.code, .conflict) }
    }

    @MainActor
    func testAgentNeitherSeesNorEditsMusic() async throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        let fixture = Self.repoRoot.appendingPathComponent("shared/studio/fixtures/timeline/music.json")
        let project = try StudioJSON.makeDecoder().decode(StudioProject.self, from: Data(contentsOf: fixture))
        let store = StudioProjectStore(rootURL: root)
        try store.save(project)
        let router = AutomationCommandRouter(controller: AutomationController(contract: try loadContract()), studioStore: store)
        let read = try await router.execute(command: "studio.timeline.get", params: ["projectId": project.id])
        XCTAssertEqual((read["audioClips"] as? [[String: Any]])?.compactMap { $0["clipId"] as? String }, ["first"])
        let args: [String: Any] = ["projectId": project.id, "clipId": "song-1", "muted": true,
                                   "expectedRevision": try XCTUnwrap(read["revision"]), "expectedModifiedAt": try XCTUnwrap(read["modifiedAt"])]
        do { _ = try await router.execute(command: "studio.timeline.audio", params: args); XCTFail("Music is UI-only") }
        catch let error as AutomationError { XCTAssertEqual(error.code, .notFound) }
    }

    @MainActor
    func testAgentPatchesVoiceCleanupPerEffectAndNeverTouchesComputerAudioUnasked() async throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        let fixture = Self.repoRoot.appendingPathComponent("shared/studio/fixtures/timeline/narration.json")
        let project = try StudioJSON.makeDecoder().decode(StudioProject.self, from: Data(contentsOf: fixture))
        let store = StudioProjectStore(rootURL: root)
        try store.save(project)
        let controller = AutomationController(contract: try loadContract())
        let router = AutomationCommandRouter(controller: controller, studioStore: store)
        let command = "studio.timeline.audio"
        func edit(_ clipID: String, _ extra: [String: Any]) async throws -> [String: Any] {
            let read = try await router.execute(command: "studio.timeline.get", params: ["projectId": project.id])
            let args = extra.merging(["projectId": project.id, "clipId": clipID, "expectedRevision": try XCTUnwrap(read["revision"]),
                                      "expectedModifiedAt": try XCTUnwrap(read["modifiedAt"])]) { $1 }
            _ = try await router.execute(command: command, params: args)
            return try await router.execute(command: "studio.timeline.get", params: ["projectId": project.id])
        }
        _ = try await edit("a", ["voiceCleanup": ["reduceNoise": true, "noiseStrength": 0.8]])
        var read = try await edit("a", ["voiceCleanup": ["levelVoice": true]])
        let audio = try XCTUnwrap((read["clips"] as? [[String: Any]])?.first?["audio"] as? [String: Any])
        let voice = try XCTUnwrap(audio["voiceCleanup"] as? [String: Any])
        XCTAssertEqual(voice["reduceNoise"] as? Bool, true)
        XCTAssertEqual(voice["noiseStrength"] as? Double, 0.8)
        XCTAssertEqual(voice["levelVoice"] as? Bool, true)
        XCTAssertNil(audio["systemCleanup"])
        XCTAssertNil(try store.load(id: project.id).timeline?.clips[0].audio?.cleanup?.system)

        read = try await edit("first", ["voiceCleanup": ["levelVoice": true, "levelStrength": 0.25]])
        let narration = try XCTUnwrap((read["audioClips"] as? [[String: Any]])?.first?["voiceCleanup"] as? [String: Any])
        XCTAssertEqual(narration["levelStrength"] as? Double, 0.25)
        for invalid: [String: Any] in [["systemCleanup": ["reduceNoise": true]], ["voiceCleanup": ["noiseStrength": 2]],
                                        ["voiceCleanup": ["reduceNoise": 1]], ["voiceCleanup": [:] as [String: Any]]] {
            do { _ = try await edit("first", invalid); XCTFail("\(invalid)") }
            catch let error as AutomationError { XCTAssertEqual(error.code, .invalidParams, "\(invalid)") }
        }
        XCTAssertTrue(try loadContract().features?.contains(StudioVoiceCleanup.automationFeature) == true)
    }

    @MainActor
    func testTransitionCommandChecksTheIncomingClipAndReportsTheNewProjectClock() async throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        let fixture = Self.repoRoot.appendingPathComponent("shared/studio/fixtures/timeline/two-clips-native-flat.json")
        let project = try StudioJSON.makeDecoder().decode(StudioProject.self, from: Data(contentsOf: fixture))
        let store = StudioProjectStore(rootURL: root)
        try store.save(project)
        let controller = AutomationController(contract: try loadContract())
        let router = AutomationCommandRouter(controller: controller, studioStore: store)
        let query = ["projectId": project.id]
        let get = try await router.execute(command: "studio.timeline.get", params: query)
        let command = "studio.timeline.transition"
        var params: [String: Any] = ["projectId": project.id, "clipId": "native-clip", "kind": "crossDissolve",
                                     "expectedRevision": try XCTUnwrap(get["revision"]), "expectedModifiedAt": try XCTUnwrap(get["modifiedAt"])]
        do {
            _ = try await router.execute(command: command, params: params)
            XCTFail("The first clip has no incoming join")
        } catch let error as AutomationError { XCTAssertEqual(error.code, .invalidParams) }
        params["clipId"] = "flat-clip"
        params["kind"] = "unknown"
        do {
            _ = try await router.execute(command: command, params: params)
            XCTFail("An unsupported transition must not be stored")
        } catch let error as AutomationError { XCTAssertEqual(error.code, .invalidParams) }
        params["kind"] = "crossDissolve"
        _ = try await router.execute(command: command, params: params)
        let result = try await router.execute(command: "studio.timeline.get", params: query)
        let clip = try XCTUnwrap((result["clips"] as? [[String: Any]])?.last)
        XCTAssertEqual(clip["transitionIn"] as? String, "crossDissolve")
        XCTAssertEqual(clip["transitionStart"] as? Double, 5.5)
        XCTAssertEqual(clip["transitionEnd"] as? Double, 6)
        XCTAssertEqual(result["duration"] as? Double, 10.5)
        params["kind"] = "cut"
        do {
            _ = try await router.execute(command: command, params: params)
            XCTFail("A stale command reset the transition")
        } catch let error as AutomationError { XCTAssertEqual(error.code, .conflict) }
        params["expectedRevision"] = result["revision"]
        params["expectedModifiedAt"] = result["modifiedAt"]
        _ = try await router.execute(command: command, params: params)
        XCTAssertEqual(try store.load(id: project.id).timeline, project.timeline)
    }

    @MainActor
    func testTimelineImportRejectsOutsideFilesAndLinks() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        let library = root.appendingPathComponent("Library")
        try FileManager.default.createDirectory(at: library, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: root) }
        let external = root.appendingPathComponent("Outside.mp4")
        try Data([0]).write(to: external)
        func allowed(_ url: URL, recent: [String] = []) throws -> URL {
            try AutomationCommandRouter.studioImportURL(path: url.path, directories: [library], recentPaths: recent)
        }
        XCTAssertThrowsError(try allowed(external))
        XCTAssertEqual(try allowed(external, recent: [external.path]), external.resolvingSymlinksInPath())
        let link = library.appendingPathComponent("Link.mp4")
        try FileManager.default.createSymbolicLink(at: link, withDestinationURL: external)
        XCTAssertThrowsError(try allowed(link, recent: [link.path]))
    }

    // MARK: Media annotations

    private struct MediaHarness {
        let root: URL
        let captures: URL
        let store: StudioProjectStore
        let router: AutomationCommandRouter
        let projectID: String
        let directory: URL

        @MainActor
        func add(_ extra: [String: Any], validateAccess: @escaping @MainActor () throws -> Void = {}) async throws -> [String: Any] {
            try await router.addStudioAnnotationMedia(extra, locations: { ([captures], []) }, validateAccess: validateAccess)
        }

        @MainActor
        func tokens() async throws -> [String: Any] {
            let get = try await router.execute(command: "studio.timeline.get", params: ["projectId": projectID])
            let clip = try XCTUnwrap((get["clips"] as? [[String: Any]])?.first)
            return ["projectId": projectID, "clipId": try XCTUnwrap(clip["clipId"]),
                    "expectedModifiedAt": try XCTUnwrap(get["modifiedAt"]), "expectedRevision": try XCTUnwrap(get["revision"])]
        }

        func files() throws -> [String] {
            try FileManager.default.contentsOfDirectory(atPath: directory.path).sorted()
        }
    }

    @MainActor
    private func makeMediaHarness() throws -> MediaHarness {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        let captures = root.appendingPathComponent("Captures")
        try FileManager.default.createDirectory(at: captures, withIntermediateDirectories: true)
        let store = StudioProjectStore(rootURL: root.appendingPathComponent("Studio"), now: { Date(timeIntervalSince1970: 42) })
        let fixtures = Self.repoRoot.appendingPathComponent("mac/TinyClipsTests/Fixtures/StudioRendering")
        let paths = try store.beginRecording()
        try FileManager.default.copyItem(at: fixtures.appendingPathComponent("native.mp4"), to: paths.screenURL)
        let project = try store.completeRecording(id: paths.id, request: StudioProjectCreationRequest(
            screenWidth: 64, screenHeight: 48, screenDuration: 1, screenFrameRate: 24, appVersion: "test"
        ))
        try FileManager.default.copyItem(at: fixtures.appendingPathComponent("flat.mp4"), to: captures.appendingPathComponent("Clip.mov"))
        let context = try XCTUnwrap(CGContext(data: nil, width: 40, height: 10, bitsPerComponent: 8, bytesPerRow: 0,
                                              space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue))
        context.setFillColor(CGColor(red: 0, green: 0, blue: 1, alpha: 1))
        context.fill(CGRect(x: 0, y: 0, width: 40, height: 10))
        let png = NSMutableData()
        let destination = try XCTUnwrap(CGImageDestinationCreateWithData(png, UTType.png.identifier as CFString, 1, nil))
        CGImageDestinationAddImage(destination, try XCTUnwrap(context.makeImage()), nil)
        XCTAssertTrue(CGImageDestinationFinalize(destination))
        try (png as Data).write(to: captures.appendingPathComponent("Logo.png"))
        let router = AutomationCommandRouter(controller: AutomationController(contract: try loadContract()), studioStore: store)
        return MediaHarness(root: root, captures: captures, store: store, router: router, projectID: project.id,
                            directory: try store.paths(for: project).projectDirectory)
    }

    @MainActor
    func testAgentAddsAnImageAndAVideoFromACaptureFolderAsEdits() async throws {
        let harness = try makeMediaHarness()
        defer { try? FileManager.default.removeItem(at: harness.root) }
        var image = try await harness.tokens()
        image.merge(["kind": "image", "path": harness.captures.appendingPathComponent("Logo.png").path,
                     "start": 0.1, "end": 0.6, "x": 0.9, "y": 0.1, "width": 0.2]) { $1 }
        let added = try await harness.add(image)
        XCTAssertEqual(added["kind"] as? String, "image")
        XCTAssertEqual(added["start"] as? Double, 0.1)
        XCTAssertEqual(added["end"] as? Double, 0.6)
        XCTAssertNil(added["path"])
        var saved = try harness.store.load(id: harness.projectID)
        XCTAssertEqual(saved.schemaVersion, 4)
        XCTAssertEqual(added["revision"] as? String, try harness.router.studioProjectRevision(saved))
        let logo = try XCTUnwrap(saved.overlaySources?.first)
        XCTAssertEqual(logo.id, added["sourceId"] as? String)
        XCTAssertEqual(logo.kind, .image)
        XCTAssertEqual([logo.width, logo.height], [40, 10])
        XCTAssertEqual(try Data(contentsOf: harness.directory.appendingPathComponent(logo.file)),
                       try Data(contentsOf: harness.captures.appendingPathComponent("Logo.png")))
        let mark = try XCTUnwrap(saved.timeline?.clips[0].overlays?.annotations.first)
        XCTAssertEqual(mark.id, added["annotationId"] as? String)
        XCTAssertEqual(mark.attach, .frame)
        XCTAssertEqual([mark.x, mark.y, mark.width], [0.9, 0.1, 0.2])
        let canvas = StudioCanvasMath.naturalCanvas(project: saved)
        XCTAssertEqual(mark.height, 0.2 * 10 / 40 * canvas.width / canvas.height, accuracy: 1e-9, "A frame image keeps its shape on the canvas")

        var video = try await harness.tokens()
        video.merge(["kind": "video", "path": harness.captures.appendingPathComponent("Clip.mov").path, "attach": "screen",
                     "mediaStart": 0.25, "mediaLoop": true, "opacity": 0.5, "width": 1]) { $1 }
        let played = try await harness.add(video)
        saved = try harness.store.load(id: harness.projectID)
        let clip = try XCTUnwrap(saved.overlaySources?.first { $0.id == played["sourceId"] as? String })
        XCTAssertEqual(clip.kind, .video)
        XCTAssertEqual([clip.width, clip.height], [32, 64])
        XCTAssertEqual(try XCTUnwrap(clip.duration), 1, accuracy: 0.05)
        let pip = try XCTUnwrap(saved.timeline?.clips[0].overlays?.annotations.last)
        XCTAssertEqual(pip.kind, StudioAnnotationKind.video)
        XCTAssertEqual(pip.attach, .screen)
        XCTAssertEqual(pip.start, 0)
        XCTAssertEqual(pip.end, min(1, try XCTUnwrap(clip.duration) - 0.25), accuracy: 1e-9, "A video shows for as long as it plays from its start second")
        XCTAssertEqual(played["end"] as? Double, pip.end)
        XCTAssertEqual(pip.mediaStart, 0.25)
        XCTAssertTrue(pip.mediaLoop)
        XCTAssertEqual(pip.mediaOpacity, 0.5)
        XCTAssertEqual(pip.height, 1, accuracy: 1e-9, "A tall video narrows to fit")
        XCTAssertEqual(pip.width, 1 / (64.0 / 32 * 64 / 48), accuracy: 1e-9, "A screen video keeps its shape on the screen")

        let before = try harness.files()
        await assertAutomationError(.conflict) { _ = try await harness.add(video) }
        XCTAssertEqual(try harness.files(), before, "A stale request copies nothing")

        // The project stays a single recording, so whole-project edits keep the overlays.
        var edit = try await harness.tokens()
        edit.removeValue(forKey: "clipId")
        edit["patch"] = ["zooms": [] as [Any]]
        _ = try await harness.router.execute(command: "studio.project.edit", params: edit)
        let edited = try harness.store.load(id: harness.projectID)
        XCTAssertEqual(edited.timeline?.clips[0].overlays?.annotations.map(\.id), [mark.id, pip.id])
        XCTAssertEqual(edited.overlaySources?.count, 2)

        // An agent removes an overlay by patching the annotations it read.
        let get = try await harness.router.execute(command: "studio.project.get", params: ["projectId": harness.projectID])
        let annotations = try XCTUnwrap(((get["project"] as? [String: Any])?["overlays"] as? [String: Any])?["annotations"] as? [[String: Any]])
        edit = ["projectId": harness.projectID, "expectedModifiedAt": try XCTUnwrap((get["project"] as? [String: Any])?["modifiedAt"]),
                "expectedRevision": try XCTUnwrap(get["revision"]),
                "patch": ["overlays": ["annotations": annotations.filter { $0["id"] as? String != mark.id }]]]
        _ = try await harness.router.execute(command: "studio.project.edit", params: edit)
        XCTAssertEqual(try harness.store.load(id: harness.projectID).timeline?.clips[0].overlays?.annotations.map(\.id), [pip.id])
    }

    @MainActor
    func testAgentMediaAddRefusesWhatItCannotUseAndLeavesNoFileBehind() async throws {
        let harness = try makeMediaHarness()
        defer { try? FileManager.default.removeItem(at: harness.root) }
        let outside = harness.root.appendingPathComponent("Outside.png")
        try FileManager.default.copyItem(at: harness.captures.appendingPathComponent("Logo.png"), to: outside)
        let link = harness.captures.appendingPathComponent("Linked.png")
        try FileManager.default.createSymbolicLink(at: link, withDestinationURL: outside)
        let clip = harness.captures.appendingPathComponent("Clip.mov").path
        let logo = harness.captures.appendingPathComponent("Logo.png").path
        let broken = harness.captures.appendingPathComponent("Broken.png")
        try Data("not an image".utf8).write(to: broken)
        let tokens = try await harness.tokens()
        let before = try harness.files()
        let refusals: [(AutomationErrorCode, [String: Any])] = [
            (.notFound, ["kind": "image", "path": outside.path]),
            (.notFound, ["kind": "image", "path": link.path]),
            (.invalidParams, ["kind": "image", "path": broken.path]),
            (.invalidParams, ["kind": "image", "path": clip]),
            (.invalidParams, ["kind": "video", "path": logo]),
            (.invalidParams, ["kind": "image", "path": logo, "mediaLoop": true]),
            (.invalidParams, ["kind": "audio", "path": clip]),
            (.invalidParams, ["kind": "image", "path": logo, "start": 0.95]),
            (.invalidParams, ["kind": "image", "path": logo, "start": 0.5, "end": 0.55]),
            (.invalidParams, ["kind": "image", "path": logo, "end": 2]),
            (.invalidParams, ["kind": "image", "path": logo, "width": 0]),
            (.invalidParams, ["kind": "image", "path": logo, "volume": 1]),
            (.invalidParams, ["kind": "video", "path": clip, "mediaStart": 0.95]),
            (.notFound, ["kind": "image", "path": logo, "clipId": "missing"]),
        ]
        for (code, extra) in refusals {
            var params = tokens
            params.merge(extra) { $1 }
            do {
                _ = try await harness.add(params)
                XCTFail("Expected \(code) for \(extra)")
            } catch let error as AutomationError {
                XCTAssertEqual(error.code, code, "\(extra): \(error.message)")
                XCTAssertFalse(error.message.contains(harness.root.path), "No path is given back: \(error.message)")
            }
        }
        XCTAssertEqual(try harness.files(), before)

        var params = tokens
        params.merge(["kind": "video", "path": clip]) { $1 }
        await assertAutomationError(.missingScope) {
            _ = try await harness.add(params) { throw AutomationError(.missingScope) }
        }
        await assertAutomationError(.conflict) {
            _ = try await harness.add(params) {
                let handle = try FileHandle(forWritingTo: URL(fileURLWithPath: clip))
                try handle.seekToEnd()
                try handle.write(contentsOf: Data([0]))
                try handle.close()
            }
        }
        XCTAssertEqual(try harness.files(), before, "A refused edit takes its copy back")
        XCTAssertNil(try harness.store.load(id: harness.projectID).overlaySources)
    }

    @MainActor
    func testFinishedTakeRechecksBothManifestsAfterStagingAndKeepsItsDraft() async throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        let store = StudioProjectStore(rootURL: root, now: { Date(timeIntervalSince1970: 42) })
        let fixture = Self.repoRoot.appendingPathComponent("mac/TinyClipsTests/Fixtures/StudioRendering/native.mp4")
        let originalPaths = try store.beginRecording(), takePaths = try store.beginRecording()
        try FileManager.default.copyItem(at: fixture, to: originalPaths.screenURL)
        try FileManager.default.copyItem(at: fixture, to: takePaths.screenURL)
        let destination = try store.save(StudioProject(id: originalPaths.id, sources: StudioSources(
            screen: StudioScreenSource(width: 64, height: 48, frameRate: 24, duration: 1)
        )))
        let take = try store.completeRecording(id: takePaths.id, request: StudioProjectCreationRequest(
            screenWidth: 64, screenHeight: 48, screenDuration: 1, screenFrameRate: 24, appVersion: "test"
        ))
        XCTAssertEqual(take.schemaVersion, 4)
        let controller = AutomationController(contract: try loadContract())
        let router = AutomationCommandRouter(controller: controller, studioStore: store)
        func request() async throws -> [String: Any] {
            let get = try await router.execute(command: "studio.timeline.get", params: ["projectId": destination.id])
            return ["projectId": destination.id, "expectedModifiedAt": try XCTUnwrap(get["modifiedAt"] as? String),
                    "expectedRevision": try XCTUnwrap(get["revision"] as? String), "projectTime": 0.5]
        }
        let original = try await request()
        let directory = try store.paths(for: destination).projectDirectory
        let before = try FileManager.default.contentsOfDirectory(atPath: directory.path).sorted()
        var checks = 0
        do {
            _ = try await router.attachStudioTake(take.id, params: original) {
                checks += 1
                if checks == 2 {
                    var concurrent = destination
                    concurrent.name = "Renamed while preparing the take"
                    try store.save(concurrent)
                }
            }
            XCTFail("A stale recording was attached.")
        } catch let error as AutomationError {
            XCTAssertEqual(error.code, .conflict)
        }
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: directory.path).sorted(), before)
        XCTAssertNil(try store.load(id: destination.id).timeline)
        XCTAssertEqual(try store.load(id: take.id), take)
        let fresh = try await request()
        var changed = take
        changed.timeline?.clips[0].name = "Changed while importing"
        checks = 0
        do {
            _ = try await router.attachStudioTake(take.id, params: fresh) {
                checks += 1
                if checks == 2 { try store.save(changed) }
            }
            XCTFail("A source-only projection would have missed the concurrent clip rename.")
        } catch let error as AutomationError {
            XCTAssertEqual(error.code, .conflict)
        }
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: directory.path).sorted(), before)
        XCTAssertNil(try store.load(id: destination.id).timeline)
        let saved = try await router.attachStudioTake(take.id, params: fresh, validateAccess: {})
        XCTAssertEqual(saved.schemaVersion, 2)
        XCTAssertEqual(saved.timeline?.clips.count, 3)
        XCTAssertEqual(saved.timeline?.clips.first?.sourceEnd, 0.5)
        XCTAssertEqual(saved.timeline?.clips.last?.sourceStart, 0.5)
        XCTAssertEqual(saved.mediaSources?.count, 2)
        XCTAssertEqual(try store.load(id: take.id), changed)
    }

    @MainActor
    func testScreenshotOutputSettingsRejectDisablingTheLastOutput() throws {
        let suite = "TinyClipsAutomationTests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let settings = CaptureSettings(defaults: defaults)
        XCTAssertTrue(settings.setScreenshotOutput(.saveToDisk, enabled: false))
        XCTAssertTrue(settings.setScreenshotOutput(.openEditor, enabled: false))
        let copy = AutomationSetting.screenshotOutput("copyScreenshotToClipboard", .copyToClipboard, settings: settings)
        let editor = AutomationSetting.screenshotOutput("showScreenshotEditor", .openEditor, settings: settings)

        XCTAssertThrowsError(try copy.write(false)) {
            XCTAssertEqual(($0 as? AutomationError)?.code, .conflict)
        }
        XCTAssertTrue(settings.copyScreenshotToClipboard)

        try editor.write(true)
        try copy.write(false)
        XCTAssertThrowsError(try editor.write(false)) {
            XCTAssertEqual(($0 as? AutomationError)?.code, .conflict)
        }
        XCTAssertTrue(settings.showScreenshotEditor)
        XCTAssertFalse(settings.copyScreenshotToClipboard)

        try copy.write(true)
        try editor.write(false)
        XCTAssertTrue(settings.copyScreenshotToClipboard)
        XCTAssertFalse(settings.showScreenshotEditor)
        XCTAssertThrowsError(try copy.write(1)) {
            XCTAssertEqual(($0 as? AutomationError)?.code, .invalidParams)
        }
        XCTAssertNil(AutomationSetting.named("saveScreenshotToDisk"))
    }

    @MainActor
    func testStudioProjectFolderIsReadOnlyForAgents() throws {
        let setting = try XCTUnwrap(AutomationSetting.named("studioProjectFolder"))
        XCTAssertFalse(setting.writable)
    }

    func testErrorCodesMatchContract() throws {
        let contract = try loadContract()
        XCTAssertEqual(Set(AutomationErrorCode.allCases.map(\.rawValue)), Set(contract.errors.keys))
        XCTAssertNil(contract.errors["pro_required"])
    }

    @MainActor
    func testNotificationCommandsUseLeastPrivilegeScopes() throws {
        let contract = try loadContract()
        for (name, scope) in [
            "notifications.status": "read",
            "notifications.requestPermission": "settings",
            "notifications.openSettings": "settings"
        ] {
            XCTAssertEqual(contract.commands.first(where: { $0.name == name })?.scope, scope)
            XCTAssertTrue(AutomationCommandRouter.supportedCommands.contains(name))
            XCTAssertEqual(
                AutomationPolicy.decide(enabled: true, clientScopes: ["capture"], command: name, contract: contract).fixtureValue,
                "missing_scope"
            )
        }
    }

    @MainActor
    func testScreenshotWindowCommandsUseReadAndEditWithoutDiscardAccess() throws {
        let contract = try loadContract()
        for (command, scope) in [("editor.list", "read"), ("editor.closeAll", "edit")] {
            XCTAssertTrue(AutomationCommandRouter.supportedCommands.contains(command))
            XCTAssertEqual(contract.command(named: command)?.scope, scope)
            XCTAssertEqual(
                AutomationPolicy.decide(enabled: true, clientScopes: [scope], command: command, contract: contract),
                .allow
            )
            XCTAssertEqual(
                AutomationPolicy.decide(enabled: true, clientScopes: ["capture"], command: command, contract: contract),
                .deny(.missingScope)
            )
        }
    }

    func testJSONValueParsing() {
        XCTAssertEqual(AutomationValue.bool(true), true)
        XCTAssertNil(AutomationValue.bool(1))
        XCTAssertEqual(AutomationValue.int(30), 30)
        XCTAssertNil(AutomationValue.int(true))
        XCTAssertNil(AutomationValue.int(1.5))
        XCTAssertEqual(AutomationValue.double(0.5), 0.5)
    }

    // MARK: Studio plan

    @MainActor
    func testStudioPlanCommandsAreSupportedWithLeastPrivilegeScopes() throws {
        let contract = try loadContract()
        let expected = [
            "studio.plan.get": "read",
            "studio.plan.next": "read",
            "studio.plan.create": "edit",
            "studio.plan.edit": "edit",
            "studio.plan.take.select": "edit",
            "studio.plan.take.delete": "delete",
            "studio.plan.segment.record": "record",
            "studio.plan.segment.import": "edit",
            "studio.plan.template.list": "read",
            "studio.plan.template.get": "read",
            "studio.plan.template.save": "edit",
            "studio.plan.template.import": "edit",
            "studio.plan.template.export": "export",
            "studio.plan.template.delete": "delete"
        ]
        let declared = Set(contract.commands.map(\.name).filter { $0.hasPrefix("studio.plan.") })
        XCTAssertEqual(declared, Set(expected.keys))
        for (name, scope) in expected {
            XCTAssertEqual(contract.commands.first(where: { $0.name == name })?.scope, scope, name)
            XCTAssertTrue(AutomationCommandRouter.supportedCommands.contains(name), name)
        }
    }

    @MainActor
    func testStudioAndScreenshotStyleCommandsAreSupportedWithLeastPrivilegeScopes() throws {
        let contract = try loadContract()
        let expected = [
            "studio.style.list": "read",
            "studio.style.get": "read",
            "studio.style.save": "edit",
            "studio.style.apply": "edit",
            "studio.style.delete": "delete",
            "screenshot.style.list": "read",
            "screenshot.style.get": "read",
            "screenshot.style.save": "edit",
            "screenshot.style.delete": "delete"
        ]
        let declared = Set(contract.commands.map(\.name).filter { $0.contains(".style.") })
        XCTAssertEqual(declared, Set(expected.keys))
        for (name, scope) in expected {
            XCTAssertEqual(contract.commands.first(where: { $0.name == name })?.scope, scope, name)
            XCTAssertTrue(AutomationCommandRouter.supportedCommands.contains(name), name)
            let decision = AutomationPolicy.decide(enabled: true, clientScopes: [scope], command: name, contract: contract)
            XCTAssertEqual(decision, scope == "delete" ? .approve : .allow, name)
        }
    }

    private struct PlanHarness {
        var root: URL
        var store: StudioProjectStore
        var router: AutomationCommandRouter
        var controller: AutomationController
        var projectID: String
    }

    @MainActor
    private func makePlanHarness() throws -> PlanHarness {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        let fixture = Self.repoRoot.appendingPathComponent("shared/studio/fixtures/plan/planned-with-stash.json")
        let project = try StudioJSON.makeDecoder().decode(StudioProject.self, from: Data(contentsOf: fixture))
        let store = StudioProjectStore(rootURL: root.appendingPathComponent("Projects"), now: { Date(timeIntervalSince1970: 42) })
        try store.save(project)
        let templates = StudioPlanTemplateStore(
            builtInDirectory: Self.repoRoot.appendingPathComponent("shared/studio/templates"),
            localDirectory: root.appendingPathComponent("Templates")
        )
        let controller = AutomationController(contract: try loadContract())
        let router = AutomationCommandRouter(controller: controller, studioStore: store, templateStore: templates)
        return PlanHarness(root: root, store: store, router: router, controller: controller, projectID: project.id)
    }

    @MainActor
    private func revisionParams(_ router: AutomationCommandRouter, _ projectID: String) async throws -> [String: Any] {
        let get = try await router.execute(command: "studio.plan.get", params: ["projectId": projectID])
        return ["projectId": projectID,
                "expectedModifiedAt": try XCTUnwrap(get["modifiedAt"] as? String),
                "expectedRevision": try XCTUnwrap(get["revision"] as? String)]
    }

    @MainActor
    private func assertAutomationError(
        _ code: AutomationErrorCode, file: StaticString = #filePath, line: UInt = #line,
        _ body: () async throws -> Void
    ) async {
        do {
            try await body()
            XCTFail("Expected \(code)", file: file, line: line)
        } catch let error as AutomationError {
            XCTAssertEqual(error.code, code, error.message, file: file, line: line)
        } catch {
            XCTFail("Unexpected \(error)", file: file, line: line)
        }
    }

    @MainActor
    func testPlanGetDescribesSegmentsTakesAndTheNextOpenSegment() async throws {
        let harness = try makePlanHarness()
        defer { try? FileManager.default.removeItem(at: harness.root) }
        let plan = try await harness.router.execute(command: "studio.plan.get", params: ["projectId": harness.projectID])
        XCTAssertEqual(plan["planned"] as? Bool, true)
        XCTAssertEqual(plan["planOnly"] as? Bool, false)
        XCTAssertEqual(plan["nextSegmentId"] as? String, "wrap")
        XCTAssertEqual(plan["openSegmentCount"] as? Int, 1)
        let segments = try XCTUnwrap(plan["segments"] as? [[String: Any]])
        XCTAssertEqual(segments.map { $0["segmentId"] as? String }, ["intro", "demo", "wrap"])
        XCTAssertEqual(segments.map { $0["status"] as? String }, ["recorded", "excluded", "notRecorded"])
        let intro = segments[0]
        XCTAssertEqual(intro["clipIds"] as? [String], ["intro-2-clip"])
        XCTAssertEqual(intro["activeTakeId"] as? String, "take-intro-2")
        let takes = try XCTUnwrap(intro["takes"] as? [[String: Any]])
        XCTAssertEqual(takes.map { $0["takeId"] as? String }, ["take-intro-1", "take-intro-2"])
        XCTAssertEqual(takes.map { $0["stashed"] as? Bool }, [true, false])
        XCTAssertNil(segments[2]["activeTakeId"])
        XCTAssertEqual(segments[2]["clipIds"] as? [String], [])

        let next = try await harness.router.execute(command: "studio.plan.next", params: ["projectId": harness.projectID])
        XCTAssertEqual((next["segment"] as? [String: Any])?["segmentId"] as? String, "wrap")
        XCTAssertEqual(next["revision"] as? String, plan["revision"] as? String)

        let list = AutomationCommandRouter.studioProjectListResult(from: try harness.store.listLibraryProjects(), limit: 100)
        let entry = try XCTUnwrap((list["projects"] as? [[String: Any]])?.first { $0["projectId"] as? String == harness.projectID })
        XCTAssertEqual(entry["isPlanned"] as? Bool, true)
        XCTAssertEqual(entry["isPlanOnly"] as? Bool, false)

        let timeline = try await harness.router.execute(command: "studio.timeline.get", params: ["projectId": harness.projectID])
        let clip = try XCTUnwrap((timeline["clips"] as? [[String: Any]])?.first)
        XCTAssertEqual(clip["segmentId"] as? String, "intro")
        XCTAssertEqual(clip["takeId"] as? String, "take-intro-2")
    }

    @MainActor
    func testPlanEditIsAtomicAndChecksTheRevision() async throws {
        let harness = try makePlanHarness()
        defer { try? FileManager.default.removeItem(at: harness.root) }
        let router = harness.router
        let before = try harness.store.load(id: harness.projectID)

        var failing = try await revisionParams(router, harness.projectID)
        failing["ops"] = [
            ["op": "add", "title": "Never saved"],
            ["op": "update", "segmentId": "wrap", "title": "x", "inclusion": "skip"]
        ]
        await assertAutomationError(.invalidParams) { _ = try await router.execute(command: "studio.plan.edit", params: failing) }
        failing["ops"] = [["op": "add", "title": "Never saved"], ["op": "remove", "segmentId": "missing"]]
        await assertAutomationError(.notFound) { _ = try await router.execute(command: "studio.plan.edit", params: failing) }
        failing["ops"] = [["op": "update", "segmentId": "wrap", "notes": "Keep", "clear": ["notes"]]]
        await assertAutomationError(.invalidParams) { _ = try await router.execute(command: "studio.plan.edit", params: failing) }
        XCTAssertEqual(try harness.store.load(id: harness.projectID), before)

        var stale = failing
        stale["expectedRevision"] = "stale"
        stale["ops"] = [["op": "add", "title": "Late"]]
        await assertAutomationError(.conflict) { _ = try await router.execute(command: "studio.plan.edit", params: stale) }

        var edit = try await revisionParams(router, harness.projectID)
        edit["ops"] = [
            ["op": "add", "title": "  Outro  ", "notes": "   ", "index": 1],
            ["op": "update", "segmentId": "wrap", "script": "Thanks for watching.", "layout": "bubble",
             "capture": ["mode": "display", "display": ["index": 0]]]
        ]
        await assertAutomationError(.invalidParams) { _ = try await router.execute(command: "studio.plan.edit", params: edit) }
        edit["ops"] = [
            ["op": "add", "title": "  Outro  ", "notes": "   ", "index": 1],
            ["op": "update", "segmentId": "wrap", "script": "Thanks for watching.", "layout": "bubble",
             "capture": ["mode": "screen", "display": ["index": 0]], "recording": ["microphone": true]],
            ["op": "move", "segmentId": "wrap", "index": 0]
        ]
        let result = try await router.execute(command: "studio.plan.edit", params: edit)
        let added = try XCTUnwrap(result["addedSegmentIds"] as? [String])
        XCTAssertEqual(added.count, 1)
        let saved = try XCTUnwrap(try harness.store.load(id: harness.projectID).plan)
        XCTAssertEqual(saved.segments.map(\.id), ["wrap", "intro", added[0], "demo"])
        XCTAssertEqual(saved.segments[2].title, "Outro")
        XCTAssertNil(saved.segments[2].notes)
        XCTAssertEqual(saved.segments[0].script, "Thanks for watching.")
        XCTAssertEqual(saved.segments[0].layout, .bubble)
        XCTAssertEqual(saved.segments[0].capture?.display?.index, 0)
        XCTAssertEqual(saved.segments[0].recording?.microphone, true)
        let segments = try XCTUnwrap(result["segments"] as? [[String: Any]])
        XCTAssertEqual((segments[0]["capture"] as? [String: Any])?["mode"] as? String, "screen")
        XCTAssertEqual((segments[0]["recording"] as? [String: Any])?["microphone"] as? Bool, true)
        XCTAssertNil(segments[2]["notes"])
    }

    @MainActor
    func testPlanEditAcceptsTheCameraCaptureModeAndDropsAnyTarget() async throws {
        let harness = try makePlanHarness()
        defer { try? FileManager.default.removeItem(at: harness.root) }
        var edit = try await revisionParams(harness.router, harness.projectID)
        edit["ops"] = [["op": "update", "segmentId": "wrap", "capture": ["mode": "camera", "display": ["index": 0]]]]

        let result = try await harness.router.execute(command: "studio.plan.edit", params: edit)

        let saved = try XCTUnwrap(try harness.store.load(id: harness.projectID).plan)
        XCTAssertEqual(try XCTUnwrap(saved.segments.first { $0.id == "wrap" }).capture, StudioPlanCapture(mode: .camera))
        let segments = try XCTUnwrap(result["segments"] as? [[String: Any]])
        let wrap = try XCTUnwrap(segments.first { $0["segmentId"] as? String == "wrap" })
        let capture = try XCTUnwrap(wrap["capture"] as? [String: Any])
        XCTAssertEqual(capture["mode"] as? String, "camera")
        XCTAssertNil(capture["display"])

        var invalid = try await revisionParams(harness.router, harness.projectID)
        invalid["ops"] = [["op": "update", "segmentId": "wrap", "capture": ["mode": "webcam"]]]
        await assertAutomationError(.invalidParams) { _ = try await harness.router.execute(command: "studio.plan.edit", params: invalid) }
    }

    @MainActor
    func testPlanTakeSelectSwapsTheTimelineRun() async throws {
        let harness = try makePlanHarness()
        defer { try? FileManager.default.removeItem(at: harness.root) }
        var params = try await revisionParams(harness.router, harness.projectID)
        params["segmentId"] = "intro"
        params["takeId"] = "missing"
        await assertAutomationError(.notFound) {
            _ = try await harness.router.execute(command: "studio.plan.take.select", params: params)
        }
        params["takeId"] = "take-intro-1"
        let result = try await harness.router.execute(command: "studio.plan.take.select", params: params)
        let intro = try XCTUnwrap((result["segments"] as? [[String: Any]])?.first)
        XCTAssertEqual(intro["activeTakeId"] as? String, "take-intro-1")
        XCTAssertEqual(intro["clipIds"] as? [String], ["intro-1-clip"])
        let saved = try harness.store.load(id: harness.projectID)
        XCTAssertEqual(saved.timeline?.clips.map(\.takeId), ["take-intro-1"])
        XCTAssertEqual(saved.plan?.segments.first?.takes.count, 2)
    }

    @MainActor
    func testPlannedTimelineKeepsClipsInsideTheirSegmentRun() async throws {
        let harness = try makePlanHarness()
        defer { try? FileManager.default.removeItem(at: harness.root) }
        let router = harness.router
        var include = try await revisionParams(router, harness.projectID)
        include["ops"] = [["op": "setInclusion", "segmentId": "demo", "inclusion": "include"]]
        _ = try await router.execute(command: "studio.plan.edit", params: include)
        XCTAssertEqual(try harness.store.load(id: harness.projectID).timeline?.clips.map(\.id), ["intro-2-clip", "demo-clip"])

        var move = try await revisionParams(router, harness.projectID)
        move["clipId"] = "intro-2-clip"
        move["index"] = 1
        await assertAutomationError(.invalidParams) { _ = try await router.execute(command: "studio.timeline.move", params: move) }

        var exclude = try await revisionParams(router, harness.projectID)
        exclude["ops"] = [["op": "setInclusion", "segmentId": "demo", "inclusion": "exclude"]]
        _ = try await router.execute(command: "studio.plan.edit", params: exclude)

        var remove = try await revisionParams(router, harness.projectID)
        remove["clipId"] = "intro-2-clip"
        _ = try await router.execute(command: "studio.timeline.remove", params: remove)
        let saved = try harness.store.load(id: harness.projectID)
        XCTAssertEqual(saved.timeline?.clips.count ?? 0, 0)
        let intro = try XCTUnwrap(saved.plan?.segments.first)
        XCTAssertEqual(intro.status, .notRecorded)
        XCTAssertEqual(intro.takes.map(\.id), ["take-intro-1", "take-intro-2"])
        let plan = try await router.execute(command: "studio.plan.get", params: ["projectId": harness.projectID])
        XCTAssertEqual(plan["planOnly"] as? Bool, true)
        XCTAssertEqual(plan["nextSegmentId"] as? String, "intro")

        let export: [String: Any] = ["projectId": harness.projectID, "outputPath": "/tmp/never.mp4"]
        do {
            _ = try await router.execute(command: "studio.export", params: export)
            XCTFail("A plan-only project must not export.")
        } catch let error as AutomationError {
            XCTAssertEqual(error.code, .invalidParams)
            XCTAssertTrue(error.message.contains("nothing recorded"), error.message)
        }
        let audio: [String: Any] = ["projectId": harness.projectID, "outputPath": "/tmp/never.m4a"]
        do {
            _ = try await router.execute(command: "studio.export.audio", params: audio)
            XCTFail("A plan-only project must not export its audio.")
        } catch let error as AutomationError {
            XCTAssertEqual(error.code, .invalidParams)
            XCTAssertTrue(error.message.contains("nothing recorded"), error.message)
        }
        let frame: [String: Any] = ["projectId": harness.projectID, "outputPath": "/tmp/never.png", "time": 0]
        do {
            _ = try await router.execute(command: "studio.export.frame", params: frame)
            XCTFail("A plan-only project must not export a frame.")
        } catch let error as AutomationError {
            XCTAssertEqual(error.code, .invalidParams)
            XCTAssertTrue(error.message.contains("nothing recorded"), error.message)
        }
    }

    @MainActor
    func testPlanTemplatesSaveImportListAndDelete() async throws {
        let harness = try makePlanHarness()
        defer { try? FileManager.default.removeItem(at: harness.root) }
        let router = harness.router
        let saved = try await router.execute(command: "studio.plan.template.save",
                                             params: ["projectId": harness.projectID, "name": "  My plan  ", "description": " "])
        let templateID = try XCTUnwrap(saved["templateId"] as? String)
        XCTAssertEqual(saved["name"] as? String, "My plan")
        await assertAutomationError(.conflict) {
            _ = try await router.execute(command: "studio.plan.template.save", params: ["projectId": harness.projectID, "name": "My plan"])
        }
        _ = try await router.execute(command: "studio.plan.template.save",
                                     params: ["projectId": harness.projectID, "name": "My plan", "replace": true])

        let get = try await router.execute(command: "studio.plan.template.get", params: ["templateId": templateID])
        XCTAssertEqual(get["builtIn"] as? Bool, false)
        let template = try XCTUnwrap(get["template"] as? [String: Any])
        XCTAssertEqual((template["segments"] as? [Any])?.count, 3)
        await assertAutomationError(.notFound) {
            _ = try await router.execute(command: "studio.plan.template.get", params: ["templateId": "missing"])
        }

        var imported = template
        imported["name"] = "Imported plan"
        let text = String(decoding: try JSONSerialization.data(withJSONObject: imported), as: UTF8.self)
        let importResult = try await router.execute(command: "studio.plan.template.import", params: ["text": text])
        let importedID = try XCTUnwrap(importResult["templateId"] as? String)
        XCTAssertEqual(importResult["name"] as? String, "Imported plan")
        XCTAssertNotNil(importResult["warnings"] as? [String])
        await assertAutomationError(.invalidParams) {
            _ = try await router.execute(command: "studio.plan.template.import", params: ["text": "{}"])
        }

        let uiTemplates = StudioPlanTemplateStore(
            builtInDirectory: Self.repoRoot.appendingPathComponent("shared/studio/templates"),
            localDirectory: harness.root.appendingPathComponent("Templates"))
        try uiTemplates.setHidden("builtin:basic-video", hidden: true)
        let list = try await router.execute(command: "studio.plan.template.list", params: [:])
        let templates = try XCTUnwrap(list["templates"] as? [[String: Any]])
        let builtIns = templates.prefix { $0["builtIn"] as? Bool == true }
        XCTAssertEqual(builtIns.compactMap { $0["templateId"] as? String },
                       ["builtin:basic-video", "builtin:tutorial", "builtin:feature-announcement"])
        XCTAssertEqual(Set(templates.dropFirst(builtIns.count).compactMap { $0["templateId"] as? String }), [templateID, importedID])
        let builtInID = try XCTUnwrap(builtIns.first?["templateId"] as? String)
        await assertAutomationError(.invalidParams) {
            _ = try await router.execute(command: "studio.plan.template.delete", params: ["templateId": builtInID])
        }

        let deleted = try await router.execute(command: "studio.plan.template.delete", params: ["templateId": importedID])
        XCTAssertEqual(deleted["deleted"] as? Bool, true)
        await assertAutomationError(.notFound) {
            _ = try await router.execute(command: "studio.plan.template.delete", params: ["templateId": importedID])
        }
        let remaining = try await router.execute(command: "studio.plan.template.list", params: [:])
        XCTAssertEqual((remaining["templates"] as? [[String: Any]])?.count, 4)

        var create = try await revisionParams(router, harness.projectID)
        create["name"] = "Nope"
        await assertAutomationError(.invalidParams) { _ = try await router.execute(command: "studio.plan.create", params: create) }
        let created = try await router.execute(command: "studio.plan.create", params: ["templateId": builtInID])
        XCTAssertEqual(created["created"] as? Bool, true)
        XCTAssertEqual(created["planOnly"] as? Bool, true)
        XCTAssertFalse((created["segments"] as? [Any] ?? []).isEmpty)
    }
}
