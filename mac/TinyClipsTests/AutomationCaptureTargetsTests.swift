import AppKit
import SwiftUI
import XCTest
@testable import TinyClips

final class AutomationCaptureTargetsTests: XCTestCase {
    private static var repoRoot: URL {
        URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
    }

    private let retina = AutomationDisplayGeometry(
        displayID: 7,
        name: "Built-in",
        pointSize: CGSize(width: 1512, height: 982),
        scaleFactor: 2,
        isMain: true
    )

    private func assertInvalid(_ block: () throws -> Void, file: StaticString = #filePath, line: UInt = #line) {
        XCTAssertThrowsError(try block(), file: file, line: line) { error in
            XCTAssertEqual((error as? AutomationError)?.code, .invalidParams, file: file, line: line)
        }
    }

    // MARK: - Contract

    @MainActor
    func testGuideTopicsSelectExistingNavigationAndPreserveOmission() throws {
        let contract = try AutomationContract.load(from: Self.repoRoot.appendingPathComponent("shared/automation/commands.json"))
        let command = try XCTUnwrap(contract.command(named: "app.open"))
        XCTAssertEqual(command.scope, "read")
        let topics = try XCTUnwrap(command.params["guideTopic"]?.enum)
        XCTAssertEqual(topics, GuideSection.allCases.map(\.rawValue))
        XCTAssertNotEqual(command.params["guideTopic"]?.required, true)
        let navigation = GuideNavigation()
        XCTAssertEqual(navigation.selection, .capture)
        for topic in topics {
            navigation.select(try AutomationCommandRouter.guideTopic(window: "guide", value: topic))
            XCTAssertEqual(navigation.selection.rawValue, topic)
        }
        navigation.select(try AutomationCommandRouter.guideTopic(window: "guide", value: nil))
        XCTAssertEqual(navigation.selection, .help)
        navigation.select(.studio)
        XCTAssertEqual(navigation.selection, .studio)
        let invalidValues: [Any] = ["unknown", "Studio", "", 1, NSNull()]
        for value in invalidValues {
            assertInvalid { _ = try AutomationCommandRouter.guideTopic(window: "guide", value: value) }
        }
        for window in ["settings", "library"] {
            assertInvalid { _ = try AutomationCommandRouter.guideTopic(window: window, value: "studio") }
            XCTAssertNil(try AutomationCommandRouter.guideTopic(window: window, value: nil))
        }
    }

    @MainActor
    func testStandardEditorOpenResultDoesNotChangeLegacyPath() throws {
        let url = URL(fileURLWithPath: "/Library/Clips/clip.mov")
        let standard = AutomationCommandRouter.editorOpenResult(url, editor: "studio",
            standard: try AutomationCommandRouter.standardEditorOpenRequested("standard"))
        XCTAssertEqual(standard["opened"] as? Bool, true)
        XCTAssertEqual(standard["path"] as? String, url.path)
        XCTAssertEqual(standard["editor"] as? String, "studio")
        let legacy = AutomationCommandRouter.editorOpenResult(url, editor: "studio",
            standard: try AutomationCommandRouter.standardEditorOpenRequested(nil))
        XCTAssertEqual(legacy["opened"] as? String, url.path)
        XCTAssertNil(legacy["path"])
        assertInvalid { _ = try AutomationCommandRouter.standardEditorOpenRequested("unknown") }
    }

    @MainActor
    func testContractDecodesNestedSchemaAndSupportsAutonomousCommands() throws {
        let contract = try AutomationContract.load(from: Self.repoRoot.appendingPathComponent("shared/automation/commands.json"))
        for name in [
            "capture.targets", "capture.screenshot", "capture.ocr",
            "capture.scrolling.start", "capture.scrolling.stop", "capture.scrolling.status", "capture.scrolling.cancel",
            "recording.startVideo", "recording.startGif", "editor.annotate",
        ] {
            XCTAssertNotNil(contract.command(named: name), name)
            XCTAssertTrue(AutomationCommandRouter.supportedCommands.contains(name), name)
        }
        XCTAssertEqual(contract.command(named: "capture.scrolling.cancel")?.scope, "discard")
        for name in ["recording.startVideo", "recording.startGif", "capture.scrolling.start"] {
            XCTAssertNotNil(contract.command(named: name)?.params["mode"])
        }
        for name in ["capture.screenshot", "recording.startVideo", "recording.startGif"] {
            XCTAssertEqual(
                contract.command(named: name)?.params["mode"]?.enum,
                ["screen", "region", "window", "windowArea"]
            )
        }
        for name in ["capture.ocr", "capture.scrolling.start"] {
            XCTAssertFalse(contract.command(named: name)?.params["mode"]?.enum?.contains("windowArea") ?? true)
        }
        let video = try XCTUnwrap(contract.command(named: "recording.startVideo"))
        for device in ["microphone", "camera"] {
            XCTAssertEqual(video.params[device]?.type, "boolean")
            XCTAssertNotEqual(video.params[device]?.required, true)
        }
        XCTAssertEqual(
            AutomationPolicy.decide(enabled: true, clientScopes: ["record"], command: video.name, contract: contract),
            .allow
        )
        XCTAssertEqual(contract.command(named: "editor.annotate")?.params["path"]?.required, true)
        XCTAssertNotEqual(contract.command(named: "capture.screenshot")?.params["region"]?.required, true)
        let names = Set(contract.commands.map(\.name))
        XCTAssertTrue(AutomationCommandRouter.supportedCommands.isSubset(of: names))
    }

    // MARK: - Recording devices (no hardware or permission requests)

    func testRecordingDeviceOmissionUsesSavedChoices() throws {
        for microphone in [false, true] {
            for camera in [false, true] {
                let devices = try AutomationRecordingDevices.resolve(
                    [:], savedMicrophone: microphone, savedCamera: camera,
                    microphoneAuthorized: true, cameraAuthorized: true
                )
                XCTAssertEqual(devices, AutomationRecordingDevices(microphone: microphone, camera: camera))
            }
        }
    }

    func testRecordingDeviceOffNeedsNoPermissionAndLeavesPreferencesUntouched() throws {
        let suiteName = "AutomationRecordingDevicesTests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suiteName))
        defer { defaults.removePersistentDomain(forName: suiteName) }
        let settings = CaptureSettings(defaults: defaults, performMigrations: false)
        settings.recordMicrophone = true
        settings.webcamEnabled = true
        settings.selectedMicrophoneID = "saved-microphone"
        settings.selectedWebcamID = "saved-camera"
        let saved = defaults.dictionaryRepresentation() as NSDictionary

        let devices = try AutomationRecordingDevices.resolve(
            ["microphone": false, "camera": false],
            savedMicrophone: settings.recordMicrophone, savedCamera: settings.webcamEnabled,
            microphoneAuthorized: false, cameraAuthorized: false
        )
        XCTAssertEqual(devices, AutomationRecordingDevices(microphone: false, camera: false))
        XCTAssertEqual(defaults.dictionaryRepresentation() as NSDictionary, saved)

        let next = try AutomationRecordingDevices.resolve(
            [:], savedMicrophone: settings.recordMicrophone, savedCamera: settings.webcamEnabled,
            microphoneAuthorized: true, cameraAuthorized: true
        )
        XCTAssertEqual(next, AutomationRecordingDevices(microphone: true, camera: true))
    }

    func testRecordingDeviceOnRequiresBothSavedOptInAndExistingOsAuthorization() throws {
        for device in ["microphone", "camera"] {
            for optedIn in [false, true] {
                for authorized in [false, true] {
                    let resolve = {
                        try AutomationRecordingDevices.resolve(
                            [device: true],
                            savedMicrophone: device == "microphone" && optedIn,
                            savedCamera: device == "camera" && optedIn,
                            microphoneAuthorized: authorized, cameraAuthorized: authorized
                        )
                    }
                    if optedIn && authorized {
                        let devices = try resolve()
                        XCTAssertEqual(devices.microphone, device == "microphone")
                        XCTAssertEqual(devices.camera, device == "camera")
                    } else {
                        XCTAssertThrowsError(try resolve()) {
                            XCTAssertEqual(($0 as? AutomationError)?.code, .permissionRequired)
                            XCTAssertEqual($0.localizedDescription, ($0 as? AutomationError)?.message)
                        }
                    }
                }
            }
        }
    }

    func testOmittedDeviceCannotBypassMissingAuthorization() {
        for device in ["microphone", "camera"] {
            XCTAssertThrowsError(try AutomationRecordingDevices.resolve(
                [:], savedMicrophone: device == "microphone", savedCamera: device == "camera",
                microphoneAuthorized: false, cameraAuthorized: false
            )) {
                XCTAssertEqual(($0 as? AutomationError)?.code, .permissionRequired)
            }
        }
    }

    func testRecordingDeviceOverrideDoesNotChangeTheOtherDevice() throws {
        for device in ["microphone", "camera"] {
            let devices = try AutomationRecordingDevices.resolve(
                [device: false], savedMicrophone: true, savedCamera: true,
                microphoneAuthorized: true, cameraAuthorized: true
            )
            XCTAssertEqual(devices.microphone, device != "microphone")
            XCTAssertEqual(devices.camera, device != "camera")
        }
    }

    func testRecordingDevicesRecheckConsentForCountdownAndRestart() throws {
        let devices = try AutomationRecordingDevices.resolve(
            [:], savedMicrophone: true, savedCamera: true,
            microphoneAuthorized: true, cameraAuthorized: true
        )
        for device in ["microphone", "camera"] {
            for revokeOsPermission in [false, true] {
                XCTAssertThrowsError(try devices.requireAuthorization(
                    savedMicrophone: device != "microphone" || revokeOsPermission,
                    savedCamera: device != "camera" || revokeOsPermission,
                    microphoneAuthorized: device != "microphone" || !revokeOsPermission,
                    cameraAuthorized: device != "camera" || !revokeOsPermission
                )) {
                    XCTAssertEqual(($0 as? AutomationError)?.code, .permissionRequired)
                }
            }
        }
        let off = AutomationRecordingDevices(microphone: false, camera: false)
        XCTAssertNoThrow(try off.requireAuthorization(
            savedMicrophone: false, savedCamera: false,
            microphoneAuthorized: false, cameraAuthorized: false
        ))
    }

    func testRecordingDevicesRejectMalformedBooleans() {
        for device in ["microphone", "camera"] {
            for value: Any in ["false", 1, 0, [], [:]] {
                assertInvalid {
                    _ = try AutomationRecordingDevices.resolve(
                        [device: value], savedMicrophone: true, savedCamera: true,
                        microphoneAuthorized: true, cameraAuthorized: true
                    )
                }
            }
        }
    }

    func testPanelAndAgentContinuationPreflightHonorsTakeOwnership() throws {
        let mic = AutomationRecordingDevices(microphone: true, camera: false)
        let off = AutomationRecordingDevices(microphone: false, camera: false)
        let revoked: (AutomationRecordingDevices) throws -> Void = {
            try $0.requireAuthorization(savedMicrophone: false, savedCamera: false,
                                        microphoneAuthorized: true, cameraAuthorized: true)
        }
        XCTAssertThrowsError(try AutomationRecordingDevices.forContinuation(
            original: mic, initiatedByAgent: false, takeDevices: off, authorize: revoked
        ))
        XCTAssertThrowsError(try AutomationRecordingDevices.forContinuation(
            original: nil, initiatedByAgent: true, takeDevices: mic, authorize: revoked
        ))
        XCTAssertEqual(try AutomationRecordingDevices.forContinuation(
            original: off, initiatedByAgent: true, takeDevices: mic, authorize: revoked
        ), off)
        XCTAssertNil(try AutomationRecordingDevices.forContinuation(
            original: nil, initiatedByAgent: false, takeDevices: mic, authorize: revoked
        ))
    }

    func testRecordingOptionsAreRemovedWithoutWeakeningTargetValidation() throws {
        let params: [String: Any] = [
            "mode": "window", "windowId": "window:42",
            "studio": true, "microphone": false, "camera": false
        ]
        XCTAssertEqual(
            try AutomationCaptureTargets.parse(AutomationRecordingDevices.targetParameters(from: params)),
            .window(windowID: 42)
        )
        var unknown = params
        unknown["camrea"] = false
        assertInvalid {
            _ = try AutomationCaptureTargets.parse(AutomationRecordingDevices.targetParameters(from: unknown))
        }
    }

    // MARK: - Target parsing

    func testParseDefaultsToMainScreen() throws {
        XCTAssertEqual(try AutomationCaptureTargets.parse([:]), .screen(displayID: nil))
        XCTAssertEqual(try AutomationCaptureTargets.parse(["mode": "screen", "displayId": "display:3"]), .screen(displayID: 3))
    }

    func testParseRegionAndWindow() throws {
        let region = try AutomationCaptureTargets.parse([
            "mode": "region",
            "displayId": "display:7",
            "region": ["x": 10, "y": 20, "width": 300, "height": 200],
        ])
        XCTAssertEqual(region, .region(displayID: 7, pixelRect: CGRect(x: 10, y: 20, width: 300, height: 200)))
        XCTAssertEqual(try AutomationCaptureTargets.parse(["mode": "window", "windowId": "window:42"]), .window(windowID: 42))
    }

    func testWindowAreaIsOptInForScreenshotAndRecordingTargetsOnly() throws {
        let params: [String: Any] = ["mode": "windowArea", "windowId": "window:42"]
        XCTAssertEqual(
            try AutomationCaptureTargets.parse(params, allowWindowArea: true),
            .windowArea(windowID: 42)
        )
        assertInvalid { _ = try AutomationCaptureTargets.parse(params) }
        assertInvalid {
            _ = try AutomationCaptureTargets.parse(
                ["mode": "windowArea", "windowId": "window:42", "displayId": "display:7"],
                allowWindowArea: true
            )
        }
    }

    func testWindowAreaResponseUsesDisplayLocalPhysicalPixelsAndClippingState() {
        let selection = WindowAreaCaptureSelection(
            region: CaptureRegion(
                sourceRect: CGRect(x: 10, y: 20, width: 120, height: 80),
                displayID: 7,
                scaleFactor: 2
            ),
            wasClipped: true
        )
        let result = AutomationCaptureTargets.windowAreaJSON(selection)
        XCTAssertEqual(result["displayId"] as? String, "display:7")
        let region = result["region"] as? [String: Int]
        XCTAssertEqual(region, ["x": 20, "y": 40, "width": 240, "height": 160])
        XCTAssertEqual(result["fixed"] as? Bool, true)
        XCTAssertEqual(result["clipped"] as? Bool, true)
    }

    func testParseRejectsMissingTargetsInsteadOfOpeningPicker() {
        assertInvalid { _ = try AutomationCaptureTargets.parse(["mode": "window"]) }
        assertInvalid { _ = try AutomationCaptureTargets.parse(["mode": "region", "displayId": "display:7"]) }
        assertInvalid { _ = try AutomationCaptureTargets.parse(["mode": "region", "region": ["x": 0, "y": 0, "width": 1, "height": 1]]) }
    }

    func testParseRejectsMalformedInput() {
        assertInvalid { _ = try AutomationCaptureTargets.parse(["mode": "scrolling"]) }
        assertInvalid { _ = try AutomationCaptureTargets.parse(["mode": "window", "windowId": "42"]) }
        assertInvalid { _ = try AutomationCaptureTargets.parse(["mode": "window", "windowId": "display:1"]) }
        assertInvalid { _ = try AutomationCaptureTargets.parse(["mode": "screen", "windowId": "window:1"]) }
        assertInvalid { _ = try AutomationCaptureTargets.parse(["mode": "screen", "extra": true]) }
        let base: [String: Any] = ["mode": "region", "displayId": "display:7"]
        for region: [String: Any] in [
            ["x": -1, "y": 0, "width": 10, "height": 10],
            ["x": 0, "y": 0, "width": 0, "height": 10],
            ["x": 0.5, "y": 0, "width": 10, "height": 10],
            ["x": 0, "y": 0, "width": 10],
            ["x": 0, "y": 0, "width": 10, "height": 10, "depth": 1],
            ["x": true, "y": 0, "width": 10, "height": 10],
        ] {
            var params = base
            params["region"] = region
            assertInvalid { _ = try AutomationCaptureTargets.parse(params) }
        }
    }

    func testRegionPixelsConvertToDisplayPoints() throws {
        let rect = try AutomationCaptureTargets.sourceRect(
            forPixelRect: CGRect(x: 100, y: 50, width: 400, height: 300),
            on: retina
        )
        XCTAssertEqual(rect, CGRect(x: 50, y: 25, width: 200, height: 150))
        let full = try AutomationCaptureTargets.sourceRect(forPixelRect: CGRect(x: 0, y: 0, width: 3024, height: 1964), on: retina)
        XCTAssertEqual(full.size, retina.pointSize)
    }

    func testRegionOutsideDisplayIsRejected() {
        assertInvalid {
            _ = try AutomationCaptureTargets.sourceRect(forPixelRect: CGRect(x: 3000, y: 0, width: 25, height: 10), on: retina)
        }
        assertInvalid {
            _ = try AutomationCaptureTargets.sourceRect(forPixelRect: CGRect(x: 0, y: 1900, width: 10, height: 65), on: retina)
        }
    }

    func testDisplayJSONUsesPhysicalPixels() {
        let json = AutomationCaptureTargets.displayJSON(retina)
        XCTAssertEqual(json["id"] as? String, "display:7")
        XCTAssertEqual(json["width"] as? Int, 3024)
        XCTAssertEqual(json["height"] as? Int, 1964)
        XCTAssertEqual(json["scaleFactor"] as? Double, 2)
        XCTAssertEqual(AutomationCaptureTargets.parseDisplayID(json["id"] as! String), 7)
    }

    // MARK: - Annotations

    private let imageSize = CGSize(width: 400, height: 200)

    func testImageAnnotationUsesSourcePixelsAndRejectsUnrelatedOptions() throws {
        let item: [String: Any] = [
            "type": "image", "imagePath": "/Library/Logo.png", "rotationDegrees": -90, "cornerRadius": 8, "opacity": 0.5,
            "bounds": ["x": 40, "y": 20, "width": 200, "height": 50],
            "dropShadow": ["enabled": true, "offsetX": -7]
        ]
        let mark = try XCTUnwrap(AutomationAnnotations.parse([item], imagePixelSize: imageSize).first)
        XCTAssertEqual(mark.tool, .image)
        XCTAssertEqual(mark.rect, CGRect(x: 0.1, y: 0.1, width: 0.5, height: 0.25))
        XCTAssertEqual(mark.rotation, -.pi / 2, accuracy: 0.0001)
        XCTAssertEqual(mark.imageAppearance, ScreenshotImageAppearance(
            cornerRadius: 8, dropShadow: ScreenshotImageShadow(enabled: true, offsetX: -7), opacity: 0.5))
        var missing = item
        missing.removeValue(forKey: "imagePath")
        XCTAssertThrowsError(try AutomationAnnotations.parse([missing], imagePixelSize: imageSize))
        let invalid: [[String: Any]] = [
            ["type": "pointer"], ["imagePath": " "], ["opacity": 1.1], ["shadow": false], ["color": "#FFFFFF"],
            ["rotationDegrees": -181], ["cornerRadius": 101], ["dropShadow": ["enabled": 1]],
            ["dropShadow": ["offsetY": 101]], ["dropShadow": ["color": "#000000"]], ["dropShadow": NSNull()],
            ["bounds": ["x": 40, "y": 10, "width": -10, "height": 10]],
            ["bounds": ["x": 0, "y": 100, "width": 10, "height": 101]]
        ]
        for change in invalid {
            let edited = item.merging(change) { $1 }
            XCTAssertThrowsError(try AutomationAnnotations.parse([edited], imagePixelSize: imageSize), "\(change)")
        }
    }

    func testParsesFullToolboxIntoNormalizedEditorAnnotations() throws {
        let annotations = try AutomationAnnotations.parse([
            ["type": "rectangle", "bounds": ["x": 40, "y": 20, "width": 200, "height": 100], "color": "#00FF00", "fillColor": "#8000FF00"],
            ["type": "ellipse", "bounds": ["x": 0, "y": 0, "width": 10, "height": 10]],
            ["type": "arrow", "bounds": ["x": 0, "y": 0, "width": 0, "height": 0], "points": [["x": 10, "y": 10], ["x": 100, "y": 50]]],
            ["type": "line", "bounds": ["x": 0, "y": 0, "width": 0, "height": 100]],
            ["type": "pen", "bounds": ["x": 0, "y": 0, "width": 50, "height": 50], "points": [["x": 0, "y": 0], ["x": 25, "y": 25], ["x": 50, "y": 50]]],
            ["type": "text", "bounds": ["x": 10, "y": 10, "width": 100, "height": 30], "text": "Hi", "fontSize": 20],
            ["type": "number", "bounds": ["x": 10, "y": 10, "width": 30, "height": 30]],
            ["type": "number", "bounds": ["x": 50, "y": 10, "width": 30, "height": 30]],
            ["type": "emoji", "bounds": ["x": 10, "y": 10, "width": 40, "height": 40], "emoji": "🎉"],
            ["type": "redact", "bounds": ["x": 300, "y": 100, "width": 100, "height": 100], "redactionLevel": "heavy", "redactionStyle": "solid"],
        ] as [Any], imagePixelSize: imageSize)

        XCTAssertEqual(annotations.map(\.tool), [.rectangle, .circle, .arrow, .line, .pencil, .text, .number, .number, .emoji, .blur])
        XCTAssertEqual(annotations[0].rect, CGRect(x: 0.1, y: 0.1, width: 0.5, height: 0.5))
        XCTAssertEqual(annotations[2].points, [CGPoint(x: 0.025, y: 0.05), CGPoint(x: 0.25, y: 0.25)])
        XCTAssertEqual(annotations[3].points, [CGPoint(x: 0, y: 0), CGPoint(x: 0, y: 0.5)])
        XCTAssertEqual(annotations[5].text, "Hi")
        XCTAssertEqual(annotations[5].fontSize, 20 * 800 / 400, accuracy: 0.001)
        XCTAssertEqual(annotations[6].text, "1")
        XCTAssertEqual(annotations[7].text, "2")
        XCTAssertEqual(annotations[8].text, "🎉")
        XCTAssertTrue(annotations[9].isOpaqueRedaction)
        XCTAssertEqual(annotations[9].redactionBlurPreset, .heavy)
    }

    func testLineWidthIsImagePixelsOnWideImages() throws {
        let wide = CGSize(width: 1800, height: 900)
        let bounds: [String: Any] = ["x": 10, "y": 10, "width": 200, "height": 100]
        let annotations = try AutomationAnnotations.parse([
            ["type": "rectangle", "bounds": bounds, "lineWidth": 8],
            ["type": "arrow", "bounds": bounds, "lineWidth": 8],
            ["type": "rectangle", "bounds": bounds],
            ["type": "text", "bounds": bounds, "text": "Hi", "fontSize": 20],
        ] as [Any], imagePixelSize: wide)

        XCTAssertEqual(annotations[0].lineWidth, 8)
        XCTAssertEqual(annotations[1].lineWidth, 8)
        XCTAssertEqual(annotations[2].lineWidth, AnnotationStrokeMath.defaultWidth(forImagePixelWidth: 1800))
        XCTAssertEqual(annotations[2].lineWidth, 8)
        XCTAssertEqual(annotations[3].fontSize, 20 * 800 / 1800, accuracy: 0.001)
    }

    func testParsesMagnifyInSourcePixels() throws {
        let bounds = ["x": 100, "y": 20, "width": 80, "height": 80]
        let annotations = try AutomationAnnotations.parse([
            ["type": "magnify", "bounds": bounds],
            ["type": "magnify", "bounds": bounds, "zoom": 3.5, "glassOptics": false],
        ] as [Any], imagePixelSize: imageSize)
        XCTAssertEqual(annotations[0].tool, .magnify)
        XCTAssertEqual(annotations[0].rect, CGRect(x: 0.25, y: 0.1, width: 0.2, height: 0.4))
        XCTAssertEqual(annotations[0].lens, MagnifyLens())
        XCTAssertEqual(annotations[1].lens, MagnifyLens(zoom: 3.5, glassOptics: false))
    }

    func testParsesOneSpotlightAndRejectsInvalidFields() throws {
        let bounds = ["x": 100, "y": 20, "width": 80, "height": 80]
        let annotations = try AutomationAnnotations.parse([
            ["type": "rectangle", "bounds": bounds],
            ["type": "spotlight", "bounds": bounds, "spotlightShape": "ellipse", "spotlightColor": "#336699",
             "spotlightOpacity": 0.25, "spotlightIncludeBackground": false],
        ] as [Any], imagePixelSize: imageSize)
        XCTAssertEqual(annotations[1].tool, .spotlight)
        XCTAssertEqual(annotations[1].rect, CGRect(x: 0.25, y: 0.1, width: 0.2, height: 0.4))
        XCTAssertEqual(annotations[1].spotlight.shape, .ellipse)
        XCTAssertEqual(annotations[1].spotlight.opacity, 0.25, accuracy: 0.0001)
        XCTAssertFalse(annotations[1].spotlight.includesBackground)
        let tint = annotations[1].spotlight.tintColor
        XCTAssertEqual(tint.redComponent, 0x33 / 255, accuracy: 0.001)
        XCTAssertEqual(tint.blueComponent, 0x99 / 255, accuracy: 0.001)
        XCTAssertEqual(tint.alphaComponent, 0.25, accuracy: 0.001)

        let defaults = try AutomationAnnotations.parse([["type": "spotlight", "bounds": bounds]] as [Any], imagePixelSize: imageSize)
        XCTAssertEqual(defaults[0].spotlight, SpotlightStyle())

        let invalid: [[[String: Any]]] = [
            [["type": "spotlight", "bounds": bounds], ["type": "spotlight", "bounds": bounds]],
            [["type": "spotlight", "bounds": bounds, "spotlightShape": "star"]],
            [["type": "spotlight", "bounds": bounds, "spotlightColor": "#12345"]],
            [["type": "spotlight", "bounds": bounds, "spotlightOpacity": 1.5]],
            [["type": "spotlight", "bounds": bounds, "spotlightIncludeBackground": "yes"]],
            [["type": "spotlight", "bounds": bounds, "color": "#FF0000"]],
            [["type": "rectangle", "bounds": bounds, "spotlightOpacity": 0.5]],
        ]
        for (index, value) in invalid.enumerated() {
            XCTAssertThrowsError(try AutomationAnnotations.parse(value, imagePixelSize: imageSize), "case \(index)") { error in
                XCTAssertEqual((error as? AutomationError)?.code, .invalidParams, "case \(index)")
            }
        }
    }

    func testParsesShapesWithClampedParameters() throws {
        let bounds: [String: Any] = ["x": 40, "y": 20, "width": 100, "height": 60]
        let annotations = try AutomationAnnotations.parse([
            ["type": "star", "bounds": bounds, "starPoints": 20, "starInnerRatio": 0.1, "fillColor": "#FF0000"],
            ["type": "triangle", "bounds": bounds],
            ["type": "diamond", "bounds": bounds],
            ["type": "polygon", "bounds": bounds, "polygonSides": 8.4],
            ["type": "heart", "bounds": bounds],
            ["type": "checkmark", "bounds": bounds, "fillColor": "#FF0000"],
            ["type": "xmark", "bounds": bounds],
            ["type": "rectangle", "bounds": bounds, "cornerRadius": 500],
            ["type": "star", "bounds": bounds, "starPoints": 6.5],
        ] as [Any], imagePixelSize: imageSize)

        XCTAssertEqual(annotations.map(\.tool), [.shape, .shape, .shape, .shape, .shape, .shape, .shape, .rectangle, .shape])
        XCTAssertEqual(annotations.prefix(7).map(\.shapeKind), [.star, .triangle, .diamond, .polygon, .heart, .checkmark, .xmark])
        XCTAssertEqual(annotations[0].rect, CGRect(x: 0.1, y: 0.1, width: 0.25, height: 0.3))
        XCTAssertEqual(annotations[0].shapeParameters.starPoints, 12)
        XCTAssertEqual(annotations[0].shapeParameters.starInnerRatio, 0.2, accuracy: 0.0001)
        XCTAssertNotEqual(annotations[0].fillColor, .clear)
        XCTAssertEqual(annotations[3].shapeParameters.polygonSides, 8)
        XCTAssertEqual(annotations[5].fillColor, .clear)
        XCTAssertFalse(annotations[5].isFillableShape)
        XCTAssertEqual(annotations[7].shapeParameters.cornerRadius, 30)
        XCTAssertEqual(annotations[8].shapeParameters.starPoints, 7)
    }

    func testParsesPointerDefaultsAndOverrides() throws {
        let annotations = try AutomationAnnotations.parse([
            ["type": "pointer", "bounds": ["x": 40, "y": 20, "width": 24, "height": 36]],
            ["type": "pointer", "bounds": ["x": 100, "y": 20, "width": 30, "height": 30],
             "pointerStyle": "hand", "lineWidth": 4, "opacity": 0.5, "shadow": false],
        ] as [Any], imagePixelSize: imageSize)

        XCTAssertEqual(annotations.map(\.tool), [.pointer, .pointer])
        XCTAssertEqual(annotations[0].rect, CGRect(x: 0.1, y: 0.1, width: 0.06, height: 0.18))
        XCTAssertEqual(annotations[0].pointer, PointerAppearance())
        XCTAssertEqual(annotations[1].pointer.style, .hand)
        XCTAssertEqual(annotations[1].pointer.strokeWidth, 4)
        XCTAssertEqual(annotations[1].pointer.opacity, 0.5)
        XCTAssertFalse(annotations[1].pointer.shadow.enabled)
    }

    func testCalloutDefaultsAndWrappedHeight() throws {
        let annotation = try XCTUnwrap(AutomationAnnotations.parse([[
            "type": "callout",
            "bounds": ["x": 20, "y": 10, "width": 150, "height": 20],
            "points": [["x": 180, "y": 150]],
            "text": "First line\nSecond line"
        ]] as [Any], imagePixelSize: imageSize).first)
        XCTAssertEqual(annotation.tool, .callout)
        XCTAssertEqual(annotation.calloutShape, .rectangle)
        XCTAssertEqual(annotation.points, [CGPoint(x: 0.45, y: 0.75)])
        XCTAssertGreaterThan(annotation.rect.height * imageSize.height, 20)
        XCTAssertEqual(annotation.fontSize * imageSize.width / 800, 28, accuracy: 0.001)
        XCTAssertEqual(annotation.calloutPointerWidth * imageSize.width / 800, 24, accuracy: 0.001)
        XCTAssertEqual(annotation.textBoxStyle.padding * imageSize.width / 800, 8, accuracy: 0.001)
        XCTAssertEqual(annotation.textBoxStyle.cornerRadius * imageSize.width / 800, 6, accuracy: 0.001)
        XCTAssertEqual(annotation.textBoxStyle.borderWidth, 0)
    }

    func testCalloutShapeAppliesItsThemeInSourcePixelsAndHonorsOverrides() throws {
        let base: [String: Any] = [
            "type": "callout", "bounds": ["x": 40, "y": 20, "width": 180, "height": 80],
            "points": [["x": 260, "y": 130]], "text": "Hi", "fontSize": 12
        ]
        let annotations = try AutomationAnnotations.parse([
            base.merging(["calloutShape": "thought"]) { _, new in new },
            base.merging(["calloutShape": "oval", "lineWidth": 4, "fillColor": "#FFFFFF"]) { _, new in new }
        ], imagePixelSize: imageSize)
        let thought = annotations[0], oval = annotations[1]
        let solid = try XCTUnwrap(AutomationAnnotations.parse([base], imagePixelSize: imageSize).first)
        XCTAssertEqual(solid.textBoxStyle.backgroundColor, AutomationAnnotations.calloutKeyColor)
        XCTAssertEqual(solid.color, .white)
        XCTAssertFalse(solid.calloutAutoWidth)
        XCTAssertEqual(thought.textBoxStyle.borderColor, AutomationAnnotations.calloutKeyColor)
        XCTAssertEqual(thought.color, TextBoxStyle.ink)
        XCTAssertEqual(thought.calloutShape, .thought)
        XCTAssertEqual(thought.textBoxStyle.backgroundColor, .white)
        XCTAssertEqual(thought.textBoxStyle.borderWidth * imageSize.width / 800, 3, accuracy: 0.001)
        XCTAssertEqual(oval.calloutShape, .oval)
        XCTAssertEqual(oval.textBoxStyle.borderWidth * imageSize.width / 800, 4, accuracy: 0.001)
        let fill = try XCTUnwrap(NSColor(oval.textBoxStyle.backgroundColor).usingColorSpace(.sRGB))
        XCTAssertEqual(fill.redComponent, 1, accuracy: 0.001)
        XCTAssertEqual(fill.greenComponent, 1, accuracy: 0.001)
        XCTAssertEqual(fill.blueComponent, 1, accuracy: 0.001)
    }

    func testCalloutRejectsInvalidOrUnfitValues() {
        let valid: [String: Any] = [
            "type": "callout", "bounds": ["x": 10, "y": 10, "width": 160, "height": 20],
            "points": [["x": 180, "y": 150]], "text": "Hello"
        ]
        let changes: [[String: Any]] = [
            ["text": " \n"], ["points": []], ["points": [["x": 1, "y": 1], ["x": 2, "y": 2]]],
            ["points": [["x": 401, "y": 1]]], ["pointerWidth": 501], ["cornerRadius": -1],
            ["padding": 501], ["lineWidth": 201], ["fontSize": 1001],
            ["bounds": ["x": 10, "y": 190, "width": 160, "height": 10]],
            ["bounds": ["x": 0, "y": 10, "width": 160, "height": 30], "lineWidth": 2],
            ["padding": 100], ["calloutShape": "none"], ["calloutShape": 1], ["calloutShape": NSNull()]
        ]
        for change in changes {
            let value = valid.merging(change) { _, new in new }
            XCTAssertThrowsError(try AutomationAnnotations.parse([value], imagePixelSize: imageSize), "\(change)")
        }
        XCTAssertThrowsError(try AutomationAnnotations.parse([[
            "type": "rectangle", "bounds": ["x": 10, "y": 10, "width": 100, "height": 100],
            "pointerWidth": 24
        ]], imagePixelSize: imageSize))
        XCTAssertThrowsError(try AutomationAnnotations.parse([[
            "type": "text", "text": "Hi", "bounds": ["x": 10, "y": 10, "width": 100, "height": 50],
            "calloutShape": "oval"
        ]], imagePixelSize: imageSize))
    }

    func testCalloutPreservesAgentMetricsAboveInspectorLimits() throws {
        let size = CGSize(width: 4000, height: 2000)
        let annotation = try XCTUnwrap(AutomationAnnotations.parse([[
            "type": "callout", "bounds": ["x": 100, "y": 100, "width": 1000, "height": 500],
            "points": [["x": 1200, "y": 700]], "text": "Hi",
            "lineWidth": 80, "padding": 100, "cornerRadius": 120, "pointerWidth": 150
        ]] as [Any], imagePixelSize: size).first)
        XCTAssertEqual(annotation.textBoxStyle.borderWidth * size.width / 800, 80, accuracy: 0.001)
        XCTAssertEqual(annotation.textBoxStyle.padding * size.width / 800, 100, accuracy: 0.001)
        XCTAssertEqual(annotation.textBoxStyle.cornerRadius * size.width / 800, 120, accuracy: 0.001)
        XCTAssertEqual(annotation.calloutPointerWidth * size.width / 800, 150, accuracy: 0.001)
    }

    func testRejectsMalformedAnnotations() {
        let bounds: [String: Any] = ["x": 0, "y": 0, "width": 10, "height": 10]
        let invalid: [Any] = [
            [],
            [["type": "hexagon", "bounds": bounds]],
            [["type": "rectangle", "bounds": bounds, "starPoints": 5]],
            [["type": "polygon", "bounds": bounds, "starInnerRatio": 0.5]],
            [["type": "star", "bounds": bounds, "polygonSides": 6]],
            [["type": "star", "bounds": bounds, "starPoints": "five"]],
            [["type": "ellipse", "bounds": bounds, "cornerRadius": 2]],
            [["type": "heart", "bounds": bounds, "cornerRadius": 2]],
            [["type": "rectangle", "bounds": bounds, "cornerRadius": Double.nan]],
            [["type": "rectangle", "bounds": bounds, "cornerRadius": -4]],
            [["type": "rectangle", "bounds": bounds, "cornerRadius": 600]],
            [["type": "rectangle"]],
            [["type": "rectangle", "bounds": ["x": 395, "y": 0, "width": 10, "height": 10]]],
            [["type": "rectangle", "bounds": ["x": -1, "y": 0, "width": 10, "height": 10]]],
            [["type": "rectangle", "bounds": ["x": 0, "y": 0, "width": 0, "height": 10]]],
            [["type": "rectangle", "bounds": bounds, "color": "red"]],
            [["type": "rectangle", "bounds": bounds, "color": "#12345"]],
            [["type": "rectangle", "bounds": bounds, "lineWidth": -1]],
            [["type": "rectangle", "bounds": bounds, "rotation": 1]],
            [["type": "rectangle", "bounds": bounds, "text": "x"]],
            [["type": "pen", "bounds": bounds, "points": [["x": 1, "y": 1]]]],
            [["type": "pen", "bounds": bounds, "points": [["x": 1, "y": 1], ["x": 500, "y": 1]]]],
            [["type": "arrow", "bounds": ["x": 0, "y": 0, "width": 0, "height": 0]]],
            [["type": "text", "bounds": bounds]],
            [["type": "text", "bounds": bounds, "text": "x", "fontSize": 0]],
            [["type": "emoji", "bounds": bounds, "emoji": "ab"]],
            [["type": "redact", "bounds": bounds, "redactionStyle": "smudge"]],
            [["type": "rectangle", "bounds": bounds, "redactionLevel": "light"]],
            [["type": "pointer", "bounds": ["x": 0, "y": 0, "width": 0, "height": 10]]],
            [["type": "magnify", "bounds": ["x": 0, "y": 0, "width": 10, "height": 11]]],
            [["type": "magnify", "bounds": bounds, "zoom": 5.1]],
            [["type": "magnify", "bounds": bounds, "zoom": Double.nan]],
            [["type": "magnify", "bounds": bounds, "glassOptics": 1]],
            [["type": "magnify", "bounds": bounds, "color": "#ffffff"]],
            [["type": "rectangle", "bounds": bounds, "zoom": 2]],
            [["type": "pointer", "bounds": bounds, "pointerStyle": "crosshair"]],
            [["type": "pointer", "bounds": bounds, "opacity": 1.5]],
            [["type": "pointer", "bounds": bounds, "shadow": 1]],
            [["type": "pointer", "bounds": bounds, "text": "a"]],
            [["type": "rectangle", "bounds": bounds, "pointerStyle": "hand"]],
            [["type": "rectangle", "bounds": bounds, "shadow": true]],
        ]
        for (index, annotations) in invalid.enumerated() {
            XCTAssertThrowsError(try AutomationAnnotations.parse(annotations, imagePixelSize: imageSize), "case \(index)") { error in
                XCTAssertEqual((error as? AutomationError)?.code, .invalidParams, "case \(index)")
            }
        }
    }

    func testHexColors() throws {
        let rgb = try XCTUnwrap(AutomationAnnotations.hexComponents("#FF8000"))
        XCTAssertEqual(rgb.red, 1)
        XCTAssertEqual(rgb.green, 128.0 / 255, accuracy: 0.0001)
        XCTAssertEqual(rgb.alpha, 1)
        XCTAssertEqual(try XCTUnwrap(AutomationAnnotations.hexComponents("#80FF0000")).alpha, 128.0 / 255, accuracy: 0.0001)
        XCTAssertNil(AutomationAnnotations.hexComponents("FF0000"))
        XCTAssertNil(AutomationAnnotations.hexComponents("#GG0000"))
    }

    @MainActor
    func testRenderWritesNewImageAndLeavesSourceUntouched() async throws {
        let directory = FileManager.default.temporaryDirectory
            .appendingPathComponent("AutomationAnnotateTests-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: directory) }

        let sourceURL = directory.appendingPathComponent("source.png")
        // Each PNG gets its own bitmap; encoding one rep again after more drawing can repeat its first image.
        func solidPNG(_ color: NSColor) throws -> Data {
            let bitmap = try XCTUnwrap(NSBitmapImageRep(
                bitmapDataPlanes: nil, pixelsWide: 400, pixelsHigh: 200, bitsPerSample: 8, samplesPerPixel: 4,
                hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0
            ))
            let context = try XCTUnwrap(NSGraphicsContext(bitmapImageRep: bitmap)).cgContext
            context.setFillColor(color.cgColor)
            context.fill(CGRect(x: 0, y: 0, width: 400, height: 200))
            return try XCTUnwrap(bitmap.representation(using: .png, properties: [:]))
        }
        try solidPNG(.white).write(to: sourceURL)
        let sourceData = try Data(contentsOf: sourceURL)

        var askedForDestination = false
        let logo = directory.appendingPathComponent("logo.png")
        let logoData = try solidPNG(.red)
        try logoData.write(to: logo)
        let image: [String: Any] = ["type": "image", "imagePath": logo.path,
                                    "bounds": ["x": 200, "y": 50, "width": 100, "height": 50]]
        let resolve: @MainActor (String) throws -> URL = { path in
            try AutomationCommandRouter.studioOverlayMediaURL(path: path, kind: .image, directories: [directory], recentPaths: [])
        }
        let link = directory.appendingPathComponent("link.png")
        try FileManager.default.createSymbolicLink(at: link, withDestinationURL: logo)
        let damaged = directory.appendingPathComponent("bad.png")
        try Data("invalid".utf8).write(to: damaged)
        let invalid: [[String: Any]] = [
            ["type": "callout", "bounds": ["x": 10, "y": 190, "width": 100, "height": 10],
             "points": [["x": 100, "y": 100]], "text": "Does not fit"],
            image.merging(["imagePath": link.path]) { $1 },
            image.merging(["imagePath": damaged.path]) { $1 },
        ]
        for bad in invalid {
            do {
                _ = try await AutomationAnnotations.render(sourceURL: sourceURL, annotationsJSON: [image, bad], resolveImage: resolve) { _ in
                    askedForDestination = true
                    return directory.appendingPathComponent("invalid.png")
                }
                XCTFail("Invalid input succeeded.")
            } catch let error as AutomationError {
                XCTAssertTrue(error.code == .invalidParams || error.code == .notFound)
            }
        }
        XCTAssertFalse(askedForDestination)

        let rendered = try await AutomationAnnotations.render(
            sourceURL: sourceURL,
            annotationsJSON: [
                image,
                ["type": "redact", "bounds": ["x": 0, "y": 0, "width": 100, "height": 100], "redactionStyle": "solid"],
            ] as [Any], resolveImage: resolve
        ) { fileExtension in
            directory.appendingPathComponent("annotated.\(fileExtension)")
        }

        XCTAssertEqual(rendered.count, 2)
        XCTAssertNotEqual(rendered.url, sourceURL)
        XCTAssertEqual(try Data(contentsOf: sourceURL), sourceData)
        let output = try XCTUnwrap(NSBitmapImageRep(data: Data(contentsOf: rendered.url)))
        XCTAssertEqual(output.pixelsWide, 400)
        XCTAssertEqual(output.pixelsHigh, 200)
        XCTAssertEqual(try Data(contentsOf: logo), logoData)
        let center = try XCTUnwrap(output.colorAt(x: 250, y: 75)?.usingColorSpace(.deviceRGB))
        XCTAssertGreaterThan(center.redComponent, 0.9)
        // Color conversion tints the saturated red slightly; the white source would read 1.
        XCTAssertLessThan(center.greenComponent, 0.3)
        // The solid redaction covers the top-left corner of the image.
        let corner = try XCTUnwrap(output.colorAt(x: 2, y: 2)?.usingColorSpace(.deviceRGB))
        XCTAssertLessThan(corner.brightnessComponent, 0.1)
        let far = try XCTUnwrap(output.colorAt(x: output.pixelsWide - 3, y: output.pixelsHigh - 3)?.usingColorSpace(.deviceRGB))
        XCTAssertGreaterThan(far.brightnessComponent, 0.9)
    }
}
