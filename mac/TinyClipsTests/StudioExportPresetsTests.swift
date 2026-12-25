import XCTest
@testable import TinyClips

final class StudioExportPresetsTests: XCTestCase {
    private struct Size: Decodable {
        var width: Double
        var height: Double
    }

    private struct Fixture: Decodable {
        struct SizeCase: Decodable {
            var natural: Size
            var resolution: String
            var expected: Size
        }

        struct OfferedCase: Decodable {
            var natural: Size
            var expected: [String]
        }

        struct BitrateCase: Decodable {
            var width: Double
            var height: Double
            var frameRate: Double
            var codec: String
            var quality: String
            var expected: Int
        }

        struct EstimateCase: Decodable {
            var videoBitrate: Int
            var duration: Double
            var hasSound: Bool
            var expected: Int64
        }

        var sizes: [SizeCase]
        var offered: [OfferedCase]
        var bitrates: [BitrateCase]
        var estimates: [EstimateCase]
    }

    private func fixture() throws -> Fixture {
        // This file lives at <repo>/mac/TinyClipsTests/, so the repository root is three levels up.
        let url = URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .appendingPathComponent("shared/studio/fixtures/export/presets.json")
        return try JSONDecoder().decode(Fixture.self, from: Data(contentsOf: url))
    }

    func testSharedFixtureSizes() throws {
        for testCase in try fixture().sizes {
            let resolution = try XCTUnwrap(StudioExportResolution(rawValue: testCase.resolution))
            let size = StudioExportPresets.size(
                naturalWidth: testCase.natural.width,
                naturalHeight: testCase.natural.height,
                resolution: resolution
            )
            XCTAssertEqual(size.width, testCase.expected.width, "\(testCase.natural) at \(testCase.resolution)")
            XCTAssertEqual(size.height, testCase.expected.height, "\(testCase.natural) at \(testCase.resolution)")
        }
    }

    func testSharedFixtureOfferedResolutions() throws {
        for testCase in try fixture().offered {
            let offered = StudioExportPresets.resolutionOptions(
                naturalWidth: testCase.natural.width,
                naturalHeight: testCase.natural.height
            ).map(\.resolution.rawValue)
            XCTAssertEqual(offered, testCase.expected, "\(testCase.natural)")
        }
    }

    func testSharedFixtureBitrates() throws {
        for testCase in try fixture().bitrates {
            let quality = try XCTUnwrap(StudioExportQuality(rawValue: testCase.quality))
            let bitrate = StudioExportPresets.videoBitrate(
                width: testCase.width,
                height: testCase.height,
                framesPerSecond: testCase.frameRate,
                isHEVC: testCase.codec == "hevc",
                quality: quality
            )
            XCTAssertEqual(bitrate, testCase.expected, "\(testCase)")
        }
    }

    func testSharedFixtureEstimates() throws {
        for testCase in try fixture().estimates {
            let bytes = StudioExportPresets.estimatedBytes(
                videoBitrate: testCase.videoBitrate,
                duration: testCase.duration,
                hasSound: testCase.hasSound
            )
            XCTAssertEqual(bytes, testCase.expected, "\(testCase)")
        }
    }

    func testOptionsOfferTheSavedChoiceAndSayWhatItComesTo() {
        var options = model(width: 3840, height: 2160, saved: .default)

        XCTAssertEqual(options.choice, .default)
        XCTAssertEqual(options.detailsText, "1920 × 1080 · 30 fps · H.264")

        let chosen = StudioExportChoice(resolution: .p720, quality: .small)
        options.choice = chosen

        XCTAssertEqual(options.detailsText, "1280 × 720 · 30 fps · H.264")
        XCTAssertEqual(options.choiceToRemember, chosen)
    }

    func testOptionsOnASmallCanvasOfferSourceAndKeepTheSavedResolutionUnlessItIsChanged() {
        var options = model(width: 1280, height: 720, saved: .default)

        XCTAssertEqual(options.choice.resolution, .source)
        XCTAssertEqual(options.choiceToRemember.resolution, .p1080)

        options.choice.resolution = .p480

        XCTAssertEqual(options.choiceToRemember.resolution, .p480)
    }

    func testOnlySizesPastThe4KFrameAreCheckedWithTheEncoder() {
        XCTAssertTrue(StudioExportPresets.fitsFourK(width: 3840, height: 2160))
        XCTAssertTrue(StudioExportPresets.fitsFourK(width: 2160, height: 3840))
        XCTAssertFalse(StudioExportPresets.fitsFourK(width: 3840, height: 2162))
        XCTAssertFalse(StudioExportPresets.fitsFourK(width: 5120, height: 2880))
    }

    func testOptionsOfferEveryQualityFromBestToSmallest() {
        let qualities = model(width: 1920, height: 1080, saved: .default).qualities

        XCTAssertEqual(qualities.map(\.quality), [.best, .high, .standard, .small])
        XCTAssertEqual(qualities.map(\.estimatedBytes), qualities.map(\.estimatedBytes).sorted(by: >))
    }

    func testDefaultChoiceIs1080pAtHighQuality() {
        XCTAssertEqual(StudioExportChoice.default, StudioExportChoice(resolution: .p1080, quality: .high))
    }

    @MainActor
    func testAnAgentsChoiceFallsBackToTheSavedOneWhenLeftOutOrNull() throws {
        let saved = StudioExportChoice(resolution: .p720, quality: .small)

        XCTAssertEqual(try AutomationCommandRouter.studioExportChoice([:], saved: saved), saved)
        XCTAssertEqual(try AutomationCommandRouter.studioExportChoice(["resolution": NSNull(), "quality": NSNull()], saved: saved), saved)
        XCTAssertEqual(
            try AutomationCommandRouter.studioExportChoice(["resolution": "source", "quality": "best"], saved: saved),
            StudioExportChoice(resolution: .source, quality: .best)
        )
        XCTAssertThrowsError(try AutomationCommandRouter.studioExportChoice(["resolution": "8k"], saved: saved))
        XCTAssertThrowsError(try AutomationCommandRouter.studioExportChoice(["quality": 3], saved: saved))
    }

    func testAStoredChoiceThatIsNotKnownCountsAsTheDefault() {
        XCTAssertEqual(StudioExportResolution(stored: "720p"), .p720)
        XCTAssertEqual(StudioExportResolution(stored: "8k"), StudioExportChoice.default.resolution)
        XCTAssertEqual(StudioExportQuality(stored: "small"), .small)
        XCTAssertEqual(StudioExportQuality(stored: "nice"), StudioExportChoice.default.quality)
        XCTAssertEqual(CaptureSettings.studioExportResolutionKey, "studioExportResolution")
    }

    // MARK: Audio

    func testAudioBitratesMatchEachQuality() {
        XCTAssertEqual(StudioExportQuality.allCases.map(StudioAudioExportPresets.bitrate), [192_000, 160_000, 128_000, 96_000])
        XCTAssertEqual(StudioAudioExportPresets.bitrateText(160_000), "160 kbps")
        XCTAssertEqual(StudioAudioExportChoice.default, StudioAudioExportChoice(format: .m4a, quality: .high))
    }

    func testAudioSizeEstimates() {
        XCTAssertEqual(StudioAudioExportPresets.estimatedBytes(format: .m4a, quality: .high, duration: 60), 1_200_000)
        XCTAssertEqual(StudioAudioExportPresets.estimatedBytes(format: .m4a, quality: .small, duration: 10), 120_000)
        // A WAV has no quality: 48 kHz × 2 channels × 2 bytes, plus its 44-byte header.
        XCTAssertEqual(StudioAudioExportPresets.estimatedBytes(format: .wav, quality: .small, duration: 60), 11_520_044)
        XCTAssertEqual(StudioAudioExportPresets.estimatedBytes(format: .wav, quality: .best, duration: 60), 11_520_044)
        XCTAssertEqual(StudioAudioExportPresets.estimatedBytes(format: .m4a, quality: .high, duration: -.infinity), 0)
        XCTAssertEqual(StudioAudioExportPresets.estimatedBytes(format: .wav, quality: .high, duration: .nan), 44)
    }

    func testAWavPastFourGigabytesIsTooLarge() {
        XCTAssertFalse(StudioAudioExportPresets.wavIsTooLarge(duration: 22_000))
        XCTAssertTrue(StudioAudioExportPresets.wavIsTooLarge(duration: 22_400))

        var options = StudioAudioExportOptionsModel(duration: 30_000, saved: .default)
        XCTAssertFalse(options.isTooLarge)
        options.choice.format = .wav
        XCTAssertTrue(options.isTooLarge)
    }

    func testAudioOptionsOfferEveryBitrateFromBestToSmallest() {
        let options = StudioAudioExportOptionsModel(duration: 60, saved: StudioAudioExportChoice(format: .wav, quality: .standard))

        XCTAssertEqual(options.qualities.map(\.quality), [.best, .high, .standard, .small])
        XCTAssertEqual(options.qualities.map(\.estimatedBytes), [1_440_000, 1_200_000, 960_000, 720_000])
        XCTAssertEqual(options.estimatedBytes, 11_520_044)
    }

    func testAudioFormatComesFromTheExtensionAndMP3IsLeftToWindows() {
        XCTAssertEqual(StudioAudioExportFileKind(pathExtension: "m4a"), .format(.m4a))
        XCTAssertEqual(StudioAudioExportFileKind(pathExtension: "WAV"), .format(.wav))
        XCTAssertEqual(StudioAudioExportFileKind(pathExtension: "Mp3"), .mp3)
        XCTAssertEqual(StudioAudioExportFileKind(pathExtension: "mp4"), .unsupported)
        XCTAssertEqual(StudioAudioExportFileKind(pathExtension: ""), .unsupported)
        XCTAssertEqual(StudioAudioExportFormat.m4a.fileExtension, "m4a")
        XCTAssertFalse(StudioAudioExportFormat.wav.hasQuality)
    }

    func testAStoredAudioChoiceThatIsNotKnownCountsAsTheDefault() {
        XCTAssertEqual(StudioAudioExportFormat(stored: "wav"), .wav)
        XCTAssertEqual(StudioAudioExportFormat(stored: "mp3"), .m4a)
        XCTAssertEqual(StudioAudioExportChoice.quality(stored: "best"), .best)
        XCTAssertEqual(StudioAudioExportChoice.quality(stored: "loud"), .high)
    }

    func testAProjectHasSoundUnlessItIsMutedOrRecordedWithout() {
        func project(audio: StudioAudio = StudioAudio(), tracks: [String]?) -> StudioProject {
            StudioProject(
                id: "sound",
                sources: StudioSources(screen: StudioScreenSource(width: 64, height: 48, duration: 60, audioTracks: tracks)),
                audio: audio
            )
        }

        XCTAssertTrue(StudioAudioExportPresets.hasSound(project(tracks: nil)))
        XCTAssertTrue(StudioAudioExportPresets.hasSound(project(tracks: ["system"])))
        XCTAssertFalse(StudioAudioExportPresets.hasSound(project(tracks: [])))
        XCTAssertFalse(StudioAudioExportPresets.hasSound(project(audio: StudioAudio(muted: true), tracks: ["system"])))

        let options = StudioAudioExportOptionsModel(project: project(tracks: nil), timelineMap: nil, saved: .default)
        XCTAssertEqual(options.duration, 60)
        XCTAssertEqual(options.estimatedBytes, 1_200_000)
    }

    @MainActor
    func testAnAgentsAudioExportNeedsAnM4AOrWavAndAKnownQuality() throws {
        let folder = URL(fileURLWithPath: "/Users/someone/Movies", isDirectory: true)
        XCTAssertEqual(try AutomationCommandRouter.studioAudioExportFormat(outputURL: folder.appendingPathComponent("a.M4A")), .m4a)
        XCTAssertEqual(try AutomationCommandRouter.studioAudioExportFormat(outputURL: folder.appendingPathComponent("a.wav")), .wav)
        XCTAssertThrowsError(try AutomationCommandRouter.studioAudioExportFormat(outputURL: folder.appendingPathComponent("a.mp3"))) { error in
            XCTAssertEqual((error as? AutomationError)?.code, .notSupported)
            XCTAssertTrue((error as? AutomationError)?.message.contains("Windows") == true)
        }
        XCTAssertThrowsError(try AutomationCommandRouter.studioAudioExportFormat(outputURL: folder.appendingPathComponent("a.mp4"))) { error in
            XCTAssertEqual((error as? AutomationError)?.code, .invalidParams)
        }

        XCTAssertEqual(try AutomationCommandRouter.studioAudioExportQuality([:], saved: .small), .small)
        XCTAssertEqual(try AutomationCommandRouter.studioAudioExportQuality(["quality": NSNull()], saved: .small), .small)
        XCTAssertEqual(try AutomationCommandRouter.studioAudioExportQuality(["quality": "best"], saved: .small), .best)
        XCTAssertThrowsError(try AutomationCommandRouter.studioAudioExportQuality(["quality": "loud"], saved: .small)) { error in
            XCTAssertEqual((error as? AutomationError)?.code, .invalidParams)
        }
        XCTAssertThrowsError(try AutomationCommandRouter.studioAudioExportQuality(["quality": 3], saved: .small))
    }

    @MainActor
    func testAnAgentsFrameExportNeedsANewPngInTheVideoFolderAndATimeInsideTheVideo() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }
        let existing = folder.appendingPathComponent("taken.png")
        try Data([0]).write(to: existing)

        let fresh = folder.appendingPathComponent("Frame.PNG")
        XCTAssertEqual(try AutomationCommandRouter.studioFrameOutputURL(rawPath: fresh.path, videoFolder: folder).lastPathComponent, "Frame.PNG")
        for path in [folder.appendingPathComponent("Frame.jpg").path, folder.appendingPathComponent("Nested/Frame.png").path] {
            XCTAssertThrowsError(try AutomationCommandRouter.studioFrameOutputURL(rawPath: path, videoFolder: folder)) { error in
                XCTAssertEqual((error as? AutomationError)?.code, .invalidParams)
                XCTAssertTrue((error as? AutomationError)?.message.contains("PNG directly inside") == true)
            }
        }
        XCTAssertThrowsError(try AutomationCommandRouter.studioFrameOutputURL(rawPath: existing.path, videoFolder: folder)) { error in
            XCTAssertEqual((error as? AutomationError)?.code, .invalidParams)
            XCTAssertTrue((error as? AutomationError)?.message.contains("already exists") == true)
        }

        XCTAssertEqual(try AutomationCommandRouter.studioFrameTime(0, duration: 12), 0)
        XCTAssertEqual(try AutomationCommandRouter.studioFrameTime(4.5, duration: 12), 4.5)
        XCTAssertEqual(try AutomationCommandRouter.studioFrameTime(12, duration: 12), 12, "The length draws the last frame.")
        let badTimes: [Any?] = [-0.1, 12.01, Double.nan, Double.infinity, "3", true, nil]
        for time in badTimes {
            XCTAssertThrowsError(try AutomationCommandRouter.studioFrameTime(time, duration: 12)) { error in
                XCTAssertEqual((error as? AutomationError)?.code, .invalidParams)
                XCTAssertEqual((error as? AutomationError)?.message, "time must be from 0 up to the video's length (12.0 s).")
            }
        }
    }

    private func model(width: Double, height: Double, saved: StudioExportChoice) -> StudioExportOptionsModel {
        StudioExportOptionsModel(
            naturalWidth: width,
            naturalHeight: height,
            framesPerSecond: 30,
            isHEVC: false,
            duration: 10,
            hasSound: false,
            saved: saved
        )
    }
}
