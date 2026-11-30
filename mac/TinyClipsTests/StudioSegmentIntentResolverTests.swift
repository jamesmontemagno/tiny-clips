import XCTest
@testable import TinyClips

final class StudioSegmentIntentResolverTests: XCTestCase {
    private let laptop = StudioDisplayCandidate(names: ["Built-in Display", "Display 1"], width: 2880, height: 1800)
    private let dell = StudioDisplayCandidate(names: ["DELL U2723QE", "Display 2"], width: 3840, height: 2160)
    private let otherDell = StudioDisplayCandidate(names: ["DELL U2723QE", "Display 3"], width: 3840, height: 2160)

    func testHintPrefersOneExactNameOverSubstrings() {
        let names = ["Studio Mic Pro", "Studio Mic", "Headset"]

        XCTAssertEqual(StudioSegmentIntentResolver.matchHint("studio mic", in: names) { [$0] }, .matched(1))
        XCTAssertEqual(StudioSegmentIntentResolver.matchHint("head", in: names) { [$0] }, .matched(2))
        XCTAssertEqual(StudioSegmentIntentResolver.matchHint("mic", in: names) { [$0] }, .ambiguous(2))
        XCTAssertEqual(StudioSegmentIntentResolver.matchHint("webcam", in: names) { [$0] }, .noMatch)
        XCTAssertEqual(StudioSegmentIntentResolver.matchHint("  ", in: names) { [$0] }, .unspecified)
    }

    func testTwoExactNamesAreAmbiguousEvenWhenASubstringIsUnique() {
        let names = ["Camera", "Camera", "Camera Hub"]

        XCTAssertEqual(StudioSegmentIntentResolver.matchHint("camera", in: names) { [$0] }, .ambiguous(2))
    }

    func testDisplayIsMatchedByNameThenByIndex() {
        let byName = resolve(screen(StudioPlanDisplay(name: "dell u2723qe", index: 0)), laptop, dell)
        let byIndex = resolve(screen(StudioPlanDisplay(name: "Studio Display", index: 1)), laptop, dell)
        let byLabel = resolve(screen(StudioPlanDisplay(name: "Built-in Display")), laptop, dell)

        XCTAssertEqual(byName.displayIndex, 1)
        XCTAssertEqual(byIndex.displayIndex, 1)
        XCTAssertEqual(byLabel.displayIndex, 0)
        for resolution in [byName, byIndex, byLabel] {
            XCTAssertTrue(resolution.isTargetResolved)
            XCTAssertTrue(resolution.notices.isEmpty)
        }
    }

    func testMissingOrAmbiguousDisplayAsksTheUserInsteadOfSubstituting() {
        let missing = resolve(screen(StudioPlanDisplay(name: "Studio Display")), laptop, dell)
        let gone = resolve(screen(StudioPlanDisplay(index: 2)), laptop, dell)
        let ambiguous = resolve(screen(StudioPlanDisplay(name: "DELL U2723QE")), laptop, dell, otherDell)

        XCTAssertEqual(missing.notices, ["The display “Studio Display” isn't connected. Choose a display."])
        XCTAssertEqual(gone.notices, ["Display 3 isn't connected. Choose a display."])
        XCTAssertEqual(ambiguous.notices, ["2 displays match “DELL U2723QE”. Choose a display."])
        for resolution in [missing, gone, ambiguous] {
            XCTAssertNil(resolution.displayIndex)
            XCTAssertTrue(resolution.targetUnavailable)
            XCTAssertFalse(resolution.isTargetResolved)
        }
    }

    func testUnnamedDisplayIsOnlyChosenWhenThereIsOne() {
        let single = resolve(screen(nil), laptop)
        let several = resolve(screen(nil), laptop, dell)
        let ask = resolve(StudioPlanCapture(mode: .ask), laptop)

        XCTAssertEqual(single.displayIndex, 0)
        XCTAssertNil(several.displayIndex)
        XCTAssertFalse(several.targetUnavailable)
        XCTAssertTrue(several.notices.isEmpty)
        XCTAssertEqual(ask.mode, .ask)
        XCTAssertFalse(ask.isTargetResolved)
    }

    func testWindowNeedsExactlyOneMatch() {
        let windows = [
            StudioWindowCandidate(title: "README.md - Visual Studio Code", appName: "Visual Studio Code"),
            StudioWindowCandidate(title: "App.swift - Visual Studio Code", appName: "Visual Studio Code"),
            StudioWindowCandidate(title: "TinyClips — Xcode", appName: "Xcode 26"),
        ]

        let unique = resolveWindow(StudioPlanWindow(appName: "visual studio code", titleContains: "readme"), windows)
        let bySubstring = resolveWindow(StudioPlanWindow(appName: "code 26"), windows)
        let ambiguous = resolveWindow(StudioPlanWindow(appName: "Visual Studio Code"), windows)
        let none = resolveWindow(StudioPlanWindow(appName: "Safari", titleContains: "Docs"), windows)
        let byTitle = resolveWindow(StudioPlanWindow(titleContains: "Notes"), windows)
        let unnamed = resolveWindow(StudioPlanWindow(), windows)

        XCTAssertEqual(unique.windowIndex, 0)
        XCTAssertEqual(bySubstring.windowIndex, 2)
        XCTAssertEqual(ambiguous.notices, ["2 windows match “Visual Studio Code”. Choose a window."])
        XCTAssertEqual(none.notices, ["No open window matches “Safari” with “Docs” in its title. Choose a window."])
        XCTAssertEqual(byTitle.notices, ["No open window matches “Notes” in its title. Choose a window."])
        XCTAssertTrue(none.targetUnavailable)
        XCTAssertNil(unnamed.windowIndex)
        XCTAssertFalse(unnamed.targetUnavailable)
        XCTAssertTrue(unnamed.notices.isEmpty)
    }

    func testRegionBecomesPixelsOnItsDisplay() {
        let capture = StudioPlanCapture(
            mode: .region,
            display: StudioPlanDisplay(index: 1),
            region: StudioPlanRegion(x: 0.25, y: 0.5, width: 0.5, height: 0.25)
        )

        let resolution = resolve(capture, laptop, dell)

        XCTAssertEqual(resolution.displayIndex, 1)
        XCTAssertEqual(resolution.region, StudioPixelRect(x: 960, y: 1080, width: 1920, height: 540))
        XCTAssertTrue(resolution.isTargetResolved)
    }

    func testRegionPixelsStayOnTheDisplay() {
        let edge = StudioPlanRegion(x: 0.9999, y: 0, width: 0.0001, height: 1)

        XCTAssertEqual(StudioSegmentIntentResolver.pixels(of: edge, width: 100, height: 100),
                       StudioPixelRect(x: 99, y: 0, width: 1, height: 100))
        XCTAssertNil(StudioSegmentIntentResolver.pixels(
            of: StudioPlanRegion(x: 0.5, y: 0.5, width: 0.001, height: 0.5), width: 100, height: 100))
        XCTAssertNil(StudioSegmentIntentResolver.pixels(
            of: StudioPlanRegion(x: 0, y: 0, width: 0, height: 1), width: 100, height: 100))
    }

    func testDevicesAreMatchedByNameAndUnmatchedOnesAreSaid() {
        let segment = StudioPlanSegment(
            id: "s1",
            capture: StudioPlanCapture(mode: .screen, display: StudioPlanDisplay(name: "Studio Display")),
            recording: StudioPlanRecording(
                microphone: true,
                microphoneDevice: "Shure",
                systemAudio: false,
                camera: true,
                cameraDevice: "Camera"
            )
        )
        let environment = StudioSegmentEnvironment(
            displays: [laptop],
            microphones: [
                StudioDeviceCandidate(id: "", name: "System default (Shure MV7)"),
                StudioDeviceCandidate(id: "mic-1", name: "Shure MV7"),
                StudioDeviceCandidate(id: "mic-2", name: "MacBook Pro Microphone"),
            ],
            cameras: [
                StudioDeviceCandidate(id: "cam-1", name: "FaceTime HD Camera"),
                StudioDeviceCandidate(id: "cam-2", name: "Logitech Camera"),
            ]
        )

        let resolution = StudioSegmentIntentResolver.resolve(segment, in: environment)

        XCTAssertEqual(resolution.recordMicrophone, true)
        XCTAssertEqual(resolution.recordSystemAudio, false)
        XCTAssertEqual(resolution.webcamEnabled, true)
        XCTAssertEqual(resolution.microphoneDeviceID, "mic-1")
        XCTAssertNil(resolution.webcamDeviceID)
        XCTAssertTrue(resolution.targetUnavailable)
        XCTAssertEqual(resolution.targetNotice, "The display “Studio Display” isn't connected. Choose a display.")
        XCTAssertEqual(resolution.deviceNotices, ["2 cameras match “Camera”. Choose one before recording."])
        XCTAssertEqual(resolution.notices.count, 2)
    }

    func testDeviceNoticesStandAloneWithoutATargetNotice() {
        let segment = StudioPlanSegment(id: "s1", recording: StudioPlanRecording(microphoneDevice: "Yeti"))
        let resolution = StudioSegmentIntentResolver.resolve(
            segment, in: StudioSegmentEnvironment(displays: [laptop], microphones: [StudioDeviceCandidate(id: "m", name: "Shure")]))

        XCTAssertNil(resolution.targetNotice)
        XCTAssertNil(resolution.recordMicrophone)
        XCTAssertEqual(resolution.deviceNotices, ["No microphone matches “Yeti”. Choose one before recording."])
    }

    func testCameraSegmentHasNoTargetToResolveButStillMatchesDevices() {
        let segment = StudioPlanSegment(
            id: "s1",
            capture: StudioPlanCapture(
                mode: .camera,
                display: StudioPlanDisplay(name: "Not connected"),
                window: StudioPlanWindow(appName: "Safari"),
                region: StudioPlanRegion(x: 0, y: 0, width: 0.5, height: 0.5)
            ),
            recording: StudioPlanRecording(microphone: true, microphoneDevice: "Shure", camera: true, cameraDevice: "Logitech")
        )
        let environment = StudioSegmentEnvironment(
            displays: [],
            microphones: [StudioDeviceCandidate(id: "mic-1", name: "Shure MV7")],
            cameras: [StudioDeviceCandidate(id: "cam-2", name: "Logitech Camera")]
        )

        let resolution = StudioSegmentIntentResolver.resolve(segment, in: environment)

        XCTAssertEqual(resolution.mode, .camera)
        XCTAssertNil(resolution.displayIndex)
        XCTAssertNil(resolution.windowIndex)
        XCTAssertNil(resolution.region)
        XCTAssertFalse(resolution.targetUnavailable)
        XCTAssertFalse(resolution.isTargetResolved)
        XCTAssertNil(resolution.targetNotice)
        XCTAssertEqual(resolution.microphoneDeviceID, "mic-1")
        XCTAssertEqual(resolution.webcamDeviceID, "cam-2")
        XCTAssertEqual(resolution.deviceNotices, [])
    }

    func testCueNamesTheSegmentAndItsPlace() {
        let named = StudioSegmentRecordingRequest(segment: StudioPlanSegment(id: "s2", title: " Demo ", script: "Hello"), number: 2, count: 5)
        let untitled = StudioSegmentRecordingRequest(segment: StudioPlanSegment(id: "s3", script: "  "), number: 3, count: 5)

        XCTAssertEqual(named.cue, "Segment 2 of 5 — Demo")
        XCTAssertEqual(named.script, "Hello")
        XCTAssertEqual(untitled.cue, "Segment 3 of 5 — Untitled segment")
        XCTAssertNil(untitled.script)
    }

    func testDisplayNamesFallBackToBuiltInAndNumber() {
        XCTAssertEqual(StudioDisplayCandidate.names(index: 1, localizedName: " DELL U2723QE ", isBuiltIn: false),
                       ["DELL U2723QE", "Display 2"])
        XCTAssertEqual(StudioDisplayCandidate.names(index: 0, localizedName: "Built-in Retina Display", isBuiltIn: true),
                       ["Built-in Retina Display", "Built-in Display", "Display 1"])
        XCTAssertEqual(StudioDisplayCandidate.names(index: 2, localizedName: nil, isBuiltIn: false), ["Display 3"])
    }

    private func screen(_ display: StudioPlanDisplay?) -> StudioPlanCapture {
        StudioPlanCapture(mode: .screen, display: display)
    }

    private func resolve(_ capture: StudioPlanCapture, _ displays: StudioDisplayCandidate...) -> StudioSegmentResolution {
        StudioSegmentIntentResolver.resolve(
            StudioPlanSegment(id: "s1", capture: capture),
            in: StudioSegmentEnvironment(displays: displays)
        )
    }

    private func resolveWindow(_ window: StudioPlanWindow, _ windows: [StudioWindowCandidate]) -> StudioSegmentResolution {
        StudioSegmentIntentResolver.resolve(
            StudioPlanSegment(id: "s1", capture: StudioPlanCapture(mode: .window, window: window)),
            in: StudioSegmentEnvironment(displays: [laptop], windows: windows)
        )
    }
}
