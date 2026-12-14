import XCTest
@testable import TinyClips

final class CameraTakeTests: XCTestCase {
    private let day: TimeInterval = 24 * 60 * 60

    // MARK: Files

    func testATakeFileIsNamedByItsIDAndRecognizedByItsName() {
        let id = UUID(uuidString: "E621E1F8-C36C-495A-93FC-0C247A3E6E5F")!
        XCTAssertEqual(CameraTakeFiles.newFileName(id: id), "camera-take-e621e1f8-c36c-495a-93fc-0c247a3e6e5f.mp4")
        XCTAssertTrue(CameraTakeFiles.isTakeFile(CameraTakeFiles.newFileName()))
        XCTAssertNotEqual(CameraTakeFiles.newFileName(), CameraTakeFiles.newFileName())
        XCTAssertFalse(CameraTakeFiles.isTakeFile("notes.mp4"))
        XCTAssertFalse(CameraTakeFiles.isTakeFile("camera-take-1.mov"))
        XCTAssertFalse(CameraTakeFiles.isTakeFile("my-camera-take-1.mp4"))
    }

    func testTakesAreKeptInAFolderOfTheirOwnInApplicationSupport() {
        let directory = CameraTakeFiles.defaultDirectory()
        XCTAssertEqual(Array(directory.pathComponents.suffix(2)), ["TinyClips", "StudioCameraTakes"])
    }

    func testOnlyTakeFilesOlderThanAWeekAreStale() {
        let now = Date(timeIntervalSince1970: 2_000_000_000)
        func entry(_ name: String, daysOld: Double) -> CameraTakeFiles.Entry {
            CameraTakeFiles.Entry(
                url: URL(fileURLWithPath: "/Takes/\(name)"),
                modified: now.addingTimeInterval(-daysOld * day)
            )
        }
        let old = entry("camera-take-old.mp4", daysOld: 8)
        let entries = [
            old,
            entry("camera-take-recent.mp4", daysOld: 6),
            entry("camera-take-edge.mp4", daysOld: 7),
            entry("notes.txt", daysOld: 30),
            entry("camera-take-old.mov", daysOld: 30)
        ]
        XCTAssertEqual(CameraTakeFiles.staleEntries(entries, now: now), [old])
        XCTAssertEqual(CameraTakeFiles.staleEntries(entries, now: now, maxAge: 2 * day).count, 3)
    }

    func testPreparingATakeCreatesTheFolderAndClearsOnlyStaleTakes() throws {
        let fileManager = FileManager.default
        let directory = fileManager.temporaryDirectory
            .appendingPathComponent("CameraTakeTests-\(UUID().uuidString)", isDirectory: true)
        defer { try? fileManager.removeItem(at: directory) }
        try fileManager.createDirectory(at: directory, withIntermediateDirectories: true)

        let now = Date()
        let oldTake = directory.appendingPathComponent("camera-take-old.mp4")
        let freshTake = directory.appendingPathComponent("camera-take-fresh.mp4")
        let oldOther = directory.appendingPathComponent("keep-me.txt")
        for url in [oldTake, freshTake, oldOther] {
            XCTAssertTrue(fileManager.createFile(atPath: url.path, contents: Data([0])))
        }
        let eightDaysAgo = now.addingTimeInterval(-8 * day)
        for url in [oldTake, oldOther] {
            try fileManager.setAttributes([.modificationDate: eightDaysAgo], ofItemAtPath: url.path)
        }

        let next = try CameraTakeFiles.prepareNewTakeURL(in: directory, now: now, fileManager: fileManager)

        XCTAssertFalse(fileManager.fileExists(atPath: oldTake.path))
        XCTAssertTrue(fileManager.fileExists(atPath: freshTake.path))
        XCTAssertTrue(fileManager.fileExists(atPath: oldOther.path))
        XCTAssertEqual(next.deletingLastPathComponent().path, directory.path)
        XCTAssertTrue(CameraTakeFiles.isTakeFile(next.lastPathComponent))
        XCTAssertFalse(fileManager.fileExists(atPath: next.path))
    }

    func testPreparingATakeMakesAMissingFolder() throws {
        let fileManager = FileManager.default
        let directory = fileManager.temporaryDirectory
            .appendingPathComponent("CameraTakeTests-\(UUID().uuidString)", isDirectory: true)
            .appendingPathComponent("StudioCameraTakes", isDirectory: true)
        defer { try? fileManager.removeItem(at: directory.deletingLastPathComponent()) }

        _ = try CameraTakeFiles.prepareNewTakeURL(in: directory, fileManager: fileManager)

        var isDirectory: ObjCBool = false
        XCTAssertTrue(fileManager.fileExists(atPath: directory.path, isDirectory: &isDirectory))
        XCTAssertTrue(isDirectory.boolValue)
    }

    // MARK: Size

    func testACameraPictureWithinFullHDIsKeptAsItIs() {
        XCTAssertEqual(CameraTakeSizing.outputSize(width: 1920, height: 1080), .init(width: 1920, height: 1080))
        XCTAssertEqual(CameraTakeSizing.outputSize(width: 1280, height: 720), .init(width: 1280, height: 720))
        XCTAssertEqual(CameraTakeSizing.outputSize(width: 640, height: 480), .init(width: 640, height: 480))
    }

    func testALargerCameraPictureIsScaledDownToFullHD() {
        XCTAssertEqual(CameraTakeSizing.outputSize(width: 3840, height: 2160), .init(width: 1920, height: 1080))
        XCTAssertEqual(CameraTakeSizing.outputSize(width: 4096, height: 3072), .init(width: 1440, height: 1080))
        XCTAssertEqual(CameraTakeSizing.outputSize(width: 2160, height: 3840), .init(width: 1080, height: 1920))
    }

    func testTheSizeIsEvenAndFallsBackWhenTheCameraSaysNothing() {
        XCTAssertEqual(CameraTakeSizing.outputSize(width: 641, height: 481), .init(width: 640, height: 480))
        XCTAssertEqual(CameraTakeSizing.outputSize(width: 0, height: 720), CameraTakeSizing.fallback)
        XCTAssertEqual(CameraTakeSizing.outputSize(width: 1280, height: -1), CameraTakeSizing.fallback)
    }

    // MARK: Elapsed time

    func testElapsedTimeReadsAsMinutesAndSeconds() {
        XCTAssertEqual(CameraTakeTime.format(0), "0:00")
        XCTAssertEqual(CameraTakeTime.format(7.9), "0:07")
        XCTAssertEqual(CameraTakeTime.format(723), "12:03")
        XCTAssertEqual(CameraTakeTime.format(3599), "59:59")
        XCTAssertEqual(CameraTakeTime.format(3600), "1:00:00")
        XCTAssertEqual(CameraTakeTime.format(3723), "1:02:03")
        XCTAssertEqual(CameraTakeTime.format(-5), "0:00")
        XCTAssertEqual(CameraTakeTime.format(.nan), "0:00")
    }

    // MARK: Panel placement

    func testCameraPanelMovesBesideTheTeleprompterWhenVerticalSpaceIsTooShort() {
        let work = CGRect(x: -1920, y: 40, width: 1920, height: 728)
        let frame = CGRect(x: -1203, y: 240, width: 486, height: 444)
        let prompt = CGRect(x: -1260, y: 220, width: 600, height: 184)

        XCTAssertEqual(
            CameraTakePanelPlacement.originClearOf(prompt, for: frame, in: work),
            CGPoint(x: -1758, y: 240)
        )
    }

    func testCameraPanelDoesNotMoveWhenNoClearPositionFits() {
        let work = CGRect(x: 0, y: 0, width: 800, height: 600)
        let frame = CGRect(x: 170, y: 120, width: 460, height: 420)
        let prompt = CGRect(x: 100, y: 200, width: 600, height: 180)

        XCTAssertNil(CameraTakePanelPlacement.originClearOf(prompt, for: frame, in: work))
    }

    // MARK: Setup defaults

    func testAPlanSegmentScriptShowsInTheTeleprompterEvenWithTheSettingOff() {
        XCTAssertEqual(
            RecordingTeleprompter.transcript(script: "First line\nSecond line", globalEnabled: false, saved: "Saved"),
            "First line\nSecond line"
        )
        XCTAssertEqual(RecordingTeleprompter.transcript(script: "Segment", globalEnabled: true, saved: "Saved"), "Segment")
        XCTAssertEqual(RecordingTeleprompter.transcript(script: " \n", globalEnabled: true, saved: " Saved "), "Saved")
        XCTAssertNil(RecordingTeleprompter.transcript(script: nil, globalEnabled: false, saved: "Saved"))
        XCTAssertNil(RecordingTeleprompter.transcript(script: nil, globalEnabled: true, saved: " \n"))
    }

    func testTeleprompterAddsABlankLineWithoutChangingTheScript() {
        let script = "First line\nSecond line"
        let selected = RecordingTeleprompter.transcript(script: script, globalEnabled: false, saved: "Saved")
        XCTAssertEqual(selected.map(RecordingTeleprompter.displayText), "\nFirst line\nSecond line")
        let saved = "Saved transcript"
        let selectedSaved = RecordingTeleprompter.transcript(script: nil, globalEnabled: true, saved: saved)
        XCTAssertEqual(selectedSaved.map(RecordingTeleprompter.displayText), "\nSaved transcript")
        XCTAssertEqual(script, "First line\nSecond line")
        XCTAssertEqual(saved, "Saved transcript")
    }

    @MainActor
    func testPromptStartsAfterLayoutAndKeepsReaderPauseIndependentOfRecording() {
        let reader = TeleprompterScrollState(scrollSpeed: 0, viewportHeight: 100)
        XCTAssertEqual(reader.scrollSpeed, 20)
        reader.setRecordingPaused(false)
        reader.setContentHeight(80)
        XCTAssertFalse(reader.playing, "A script that already fits should stay readable.")
        reader.setContentHeight(400)
        reader.advance(seconds: 1)
        XCTAssertGreaterThan(reader.scrollOffset, 0)
        reader.togglePlayback()
        let pausedAt = reader.scrollOffset
        reader.setRecordingPaused(true)
        reader.setRecordingPaused(false)
        reader.advance(seconds: 1)
        XCTAssertEqual(reader.scrollOffset, pausedAt)

        reader.togglePlayback()
        reader.scrollSpeed = 25
        reader.advance(seconds: 2)
        XCTAssertEqual(reader.scrollOffset, pausedAt + 50)
        reader.setRecordingPaused(true)
        reader.advance(seconds: 1)
        XCTAssertEqual(reader.scrollOffset, pausedAt + 50)
        reader.setRecordingPaused(false)
        reader.advance(seconds: 60)
        XCTAssertEqual(reader.scrollOffset, 300)
        XCTAssertFalse(reader.playing)
        reader.restart()
        XCTAssertEqual(reader.scrollOffset, 0)
        XCTAssertTrue(reader.playing)
        reader.setRecordingPaused(true)
    }

    private func choice(
        planCamera: String? = nil,
        planMicrophone: String? = nil,
        planRecordsMicrophone: Bool? = nil,
        savedCamera: String = "",
        savedMicrophone: String = "",
        remembered: Bool? = nil,
        cameras: [String] = ["cam-a", "cam-b"],
        microphones: [String] = ["mic-a", "mic-b"]
    ) -> CameraTakeSetupChoice {
        CameraTakeSetupDefaults.choice(
            planCameraID: planCamera,
            planMicrophoneID: planMicrophone,
            planRecordsMicrophone: planRecordsMicrophone,
            savedCameraID: savedCamera,
            savedMicrophoneID: savedMicrophone,
            rememberedMicrophoneEnabled: remembered,
            availableCameraIDs: cameras,
            availableMicrophoneIDs: microphones
        )
    }

    func testTheSetupStartsOnTheSystemDevicesWithTheMicrophoneOn() {
        XCTAssertEqual(choice(), CameraTakeSetupChoice(cameraID: "", microphoneID: "", microphoneEnabled: true))
    }

    func testADeviceThePlanNamesWinsOverTheSavedOne() {
        let picked = choice(planCamera: "cam-b", planMicrophone: "mic-b", savedCamera: "cam-a", savedMicrophone: "mic-a")
        XCTAssertEqual(picked.cameraID, "cam-b")
        XCTAssertEqual(picked.microphoneID, "mic-b")
    }

    func testASavedDeviceIsUsedWhenThePlanNamesNoneThatIsHere() {
        let picked = choice(planCamera: "cam-gone", planMicrophone: nil, savedCamera: "cam-a", savedMicrophone: "mic-b")
        XCTAssertEqual(picked.cameraID, "cam-a")
        XCTAssertEqual(picked.microphoneID, "mic-b")
    }

    func testADeviceThatIsNotHereIsNeverChosen() {
        let picked = choice(planCamera: "cam-gone", planMicrophone: "mic-gone", savedCamera: "cam-old", savedMicrophone: "mic-old")
        XCTAssertEqual(picked.cameraID, "")
        XCTAssertEqual(picked.microphoneID, "")
    }

    func testThePlanDecidesTheMicrophoneBeforeTheRememberedToggleDoes() {
        XCTAssertFalse(choice(planRecordsMicrophone: false, remembered: true).microphoneEnabled)
        XCTAssertTrue(choice(planRecordsMicrophone: true, remembered: false).microphoneEnabled)
        XCTAssertFalse(choice(remembered: false).microphoneEnabled)
        XCTAssertTrue(choice(remembered: true).microphoneEnabled)
    }
}
