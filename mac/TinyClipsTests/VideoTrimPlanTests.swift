import AVFoundation
import ImageIO
import XCTest
@testable import TinyClips

final class VideoEditorInputTests: XCTestCase {
    typealias Selection = VideoEditorInput.Selection
    private var fixture: URL {
        URL(fileURLWithPath: #filePath).deletingLastPathComponent()
            .appendingPathComponent("Fixtures/StudioRendering/held-frames.mp4")
    }

    func testExclusiveScheduleAndMediaLengthLimits() throws {
        let selection = try Selection(start: 2.350, end: 3.383, duration: 3.7, framesPerSecond: 10)
        XCTAssertEqual(selection.start, 2.35)
        XCTAssertEqual(selection.starts, (0...10).map { Double($0) / 10 })
        XCTAssertEqual(selection.duration - selection.starts[10], 0.033, accuracy: 1e-9)
        let full = try Selection(start: 1.25, end: 31.25, duration: 45, framesPerSecond: 30)
        XCTAssertEqual(full.starts.count, 900)
        XCTAssertEqual(full.starts.last ?? 0, 899.0 / 30, accuracy: 1e-9)
        let capped = try Selection(start: 1.25, end: 31.25, duration: 45, framesPerSecond: 60)
        XCTAssertEqual(capped.starts, full.starts)
        let single = try Selection(start: 0, end: 0.0000123, duration: 1, framesPerSecond: 10)
        XCTAssertEqual(single.starts, [.zero])
        XCTAssertEqual(single.duration, 0.0000123, accuracy: 1e-9)
        XCTAssertThrowsError(try Selection(start: 1.25, end: 31.2500001, duration: 45, framesPerSecond: 10)) {
            XCTAssertTrue($0.localizedDescription.contains("30 seconds or less"))
        }
        for end in [Double.nan, 1, 3] {
            XCTAssertThrowsError(try Selection(start: 1, end: end, duration: 2, framesPerSecond: 10))
        }
    }

    func testNoSampleAtOutWhenTheFramePeriodSpansFractionalTicks() throws {
        let start = 2.0 / 7
        let end = 4.0 / 7
        let exact = try Selection(start: start, end: end, duration: 1, framesPerSecond: 7)
        XCTAssertEqual(exact.starts, [0, 1.0 / 7])
        let longer = try Selection(start: start, end: end + 0.0000001, duration: 1, framesPerSecond: 7)
        XCTAssertEqual(longer.starts.count, 3)
        let decimal = try Selection(start: 0.7, end: 0.8, duration: 1, framesPerSecond: 10)
        XCTAssertEqual(decimal.starts, [0])
    }

    func testHeldFramesStayUprightAndReplayForFitWithoutIncludingOut() async throws {
        let input = VideoEditorInput(url: fixture, identity: try StudioProjectStore.shared.videoSourceIdentity(at: fixture))
        let held = try await input.frame(at: VideoEditorInput.time(2.399))
        XCTAssertEqual(held.actualTime.seconds, 0.240, accuracy: 1e-6)
        let last = try await input.frame(at: VideoEditorInput.time(3.7))
        XCTAssertEqual(last.actualTime.seconds, 3.6, accuracy: 1e-6)
        XCTAssertEqual(last.image.width, 32)
        XCTAssertEqual(last.image.height, 64)

        // The rotated VFR movie holds green from 0.240, blue from 2.400, yellow from 3.383.
        let selection = try Selection(start: 2.350, end: 3.383, duration: 3.7, framesPerSecond: 10)
        let source = try await input.gif(selection, maxWidth: 16, onClose: {})
        defer { source.close() }
        XCTAssertEqual(source.width, 16)
        XCTAssertEqual(source.height, 32)
        XCTAssertEqual(source.count, 11)
        XCTAssertEqual(try XCTUnwrap(source.delays.last), 0.033, accuracy: 1e-9)
        let reader = source.reader()
        func dominantChannel(_ image: CGImage) throws -> Int {
            let context = try XCTUnwrap(CGContext(data: nil, width: 1, height: 1, bitsPerComponent: 8, bytesPerRow: 4,
                                                space: CGColorSpaceCreateDeviceRGB(),
                                                bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue | CGBitmapInfo.byteOrder32Big.rawValue))
            context.draw(image, in: CGRect(x: 0, y: 0, width: 1, height: 1))
            let bytes = try XCTUnwrap(context.data).assumingMemoryBound(to: UInt8.self)
            return try XCTUnwrap((0..<3).max { bytes[$0] < bytes[$1] })
        }
        XCTAssertEqual(try dominantChannel(reader.read(0)), 1)
        XCTAssertEqual(try dominantChannel(reader.read(1)), 2)
        XCTAssertEqual(try dominantChannel(reader.read(10)), 2)
        XCTAssertEqual(try dominantChannel(source.reader().read(0)), 1)
        XCTAssertEqual(try dominantChannel(reader.read(0)), 1)
        let edit = GifEdit(source: source, range: 0...10, speed: 1, crop: nil)
        guard case .winner(let gif) = try GifFitter.measure(edit, limit: .init(bytes: 1_000_000, priority: .sharpText)) else {
            return XCTFail("The short selection should fit.")
        }
        XCTAssertTrue(gif.file.loops)
        XCTAssertEqual(gif.file.frames.compactMap(\.delay), [10, 93])
        let fitted = GifFrameReader(file: gif.file)
        XCTAssertEqual(try dominantChannel(fitted.read(0)), 1)
        XCTAssertEqual(try dominantChannel(fitted.read(1)), 2)
        source.close()
        XCTAssertThrowsError(try reader.read(0))

        let beforeBlue = try Selection(start: 2.3999999996, end: 2.5, duration: 3.7, framesPerSecond: 10)
        let boundary = try await input.gif(beforeBlue, maxWidth: 640, onClose: {})
        defer { boundary.close() }
        XCTAssertEqual(try dominantChannel(boundary.reader().read(0)), 1)
    }

    func testTemporaryRecordingAndPrivateAnnotationHaveIndependentLifetimes() async throws {
        let files = FileManager.default
        let root = files.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try files.createDirectory(at: root, withIntermediateDirectories: true)
        defer { try? files.removeItem(at: root) }
        let url = root.appendingPathComponent(TinyClipsTemporaryFiles.makeURL(fileExtension: "mp4").lastPathComponent)
        try files.copyItem(at: fixture, to: url)
        let take = TinyClipsTemporaryFiles.protectEditorFile(url)
        defer { take.release() }
        let input = VideoEditorInput(url: url, identity: try StudioProjectStore.shared.videoSourceIdentity(at: url))
        let png = try await input.annotation(at: VideoEditorInput.time(3.7), root: root)
        defer { png.discard() }
        let image = try XCTUnwrap(CGImageSourceCreateWithURL(png.url as CFURL, nil))
        XCTAssertEqual(CGImageSourceGetType(image) as String?, "public.png")
        let frame = try XCTUnwrap(CGImageSourceCreateImageAtIndex(image, 0, nil))
        XCTAssertEqual(frame.width, 32)
        XCTAssertEqual(frame.height, 64)
        XCTAssertEqual(try TinyClipsTemporaryFiles.purge(root: root).protectedCount, 2)
        png.discard()
        XCTAssertFalse(files.fileExists(atPath: png.url.path))
        let single = try Selection(start: 0, end: 0.02, duration: 3.7, framesPerSecond: 10)
        let gif = try await input.gif(single, maxWidth: 640, onClose: {})
        defer { gif.close() }
        XCTAssertEqual(gif.count, 1)
        XCTAssertEqual(gif.width, 32)
        take.release()
        XCTAssertEqual(try TinyClipsTemporaryFiles.purge(root: root).protectedCount, 1)
        gif.close()
        XCTAssertEqual(try TinyClipsTemporaryFiles.purge(root: root).removedCount, 1)
        try Data([1]).write(to: url)
        do {
            _ = try await input.frame(at: .zero)
            XCTFail("Replaced media must not be decoded.")
        } catch is StudioEditorInputError {}
    }
}

final class VideoTrimPlanTests: XCTestCase {
    private func plan(
        start: Double = 0,
        end: Double = 20,
        speed: Double = 1,
        removeAudio: Bool = false,
        hasAudioTrack: Bool = true,
        saved: Bool = true,
        keepBoth: Bool = false
    ) -> VideoTrimPlan {
        VideoTrimPlan(
            duration: 20,
            start: start,
            end: end,
            speed: speed,
            removeAudio: removeAudio,
            hasAudioTrack: hasAudioTrack,
            sourceIsSaved: saved,
            keepFullRecording: keepBoth,
            folderName: "Movies / TinyClips"
        )
    }

    func testSavedRecordingWithoutEditsIsDoneAndWritesNothing() {
        let plan = plan()
        XCTAssertEqual(plan.action, .done)
        XCTAssertEqual(plan.primaryTitle, "Done")
        XCTAssertFalse(plan.action.writesEdit)
        XCTAssertEqual(plan.resultSummary, "MP4 · 20 s · Already saved")
        XCTAssertNil(plan.fileStemSuffix)
    }

    func testSavedRecordingWithEditsSavesACopyAndKeepsOriginal() {
        let plan = plan(start: 4, end: 12)
        XCTAssertEqual(plan.action, .saveCopy)
        XCTAssertEqual(plan.primaryTitle, "Save a Copy")
        XCTAssertEqual(plan.resultSummary, "MP4 · 8 s · 1x · Audio included")
        XCTAssertEqual(plan.originalPolicy, "Original kept. New file in Movies / TinyClips.")
        XCTAssertEqual(plan.fileStemSuffix, "trimmed")
    }

    func testUnsavedTakeActionsFollowTheSaveTable() {
        XCTAssertEqual(plan(saved: false).action, .saveRecording)
        XCTAssertEqual(plan(start: 2, saved: false).action, .saveSelectionOnly)
        XCTAssertEqual(plan(speed: 1.25, saved: false).action, .saveEditedOnly)
        XCTAssertEqual(plan(removeAudio: true, saved: false).primaryTitle, "Save Edited Video Only")
        XCTAssertEqual(plan(start: 2, saved: false, keepBoth: true).action, .saveBoth)
        // Keeping both only applies once there is an edit that could lose footage.
        XCTAssertEqual(plan(saved: false, keepBoth: true).action, .saveRecording)
        XCTAssertFalse(plan(saved: false).offersKeepFullRecording)
        XCTAssertTrue(plan(start: 2, saved: false).offersKeepFullRecording)
        XCTAssertFalse(plan(start: 2).offersKeepFullRecording)
    }

    func testSelectionOnlyNamesNoSuffixButSaveBothDistinguishesTheEdit() {
        XCTAssertNil(plan(start: 2, saved: false).fileStemSuffix)
        XCTAssertEqual(plan(start: 2, removeAudio: true, saved: false, keepBoth: true).fileStemSuffix, "trimmed, no audio")
    }

    func testOutputSpeedDividesTheSelectionAndKeepsAudio() {
        let plan = plan(start: 0, end: 10, speed: 2)
        XCTAssertEqual(plan.outputDuration, 5, accuracy: 0.0001)
        XCTAssertEqual(plan.resultSummary, "MP4 · 5 s · 2x · Audio included")
        XCTAssertEqual(plan.previewNote, "Preview muted. Saved audio plays at 2x.")
        XCTAssertEqual(plan.fileStemSuffix, "trimmed")
    }

    func testSpeedLabelsAreExact() {
        XCTAssertEqual(VideoTrimPlan.speedOptions.map(VideoTrimPlan.speedLabel), ["0.5x", "0.75x", "1x", "1.25x", "1.5x", "2x"])
    }

    private func handoff(_ plan: VideoTrimPlan, at playhead: Double = 5) throws -> StudioTrimmerHandoff {
        let url = URL(fileURLWithPath: "/video.mp4")
        let source = StudioVideoSourceIdentity(path: url.path, size: 42, modifiedAt: Date(timeIntervalSince1970: 0))
        return try StudioTrimmerHandoff(url: url, source: source, plan: plan, playhead: playhead, frame: 1.0 / 30)
    }

    func testStudioSpeedChoiceUsesSourceClockAndDoesNotInferMuteFromPreview() throws {
        var selection = plan(start: 2, end: 8, speed: 2)
        let transfer = try handoff(selection)
        XCTAssertTrue(transfer.needsSoundChoice)
        let sound = StudioTimeMap(sourceDuration: selection.duration, edits: transfer.edits(useSelectedSpeed: false))
        let fast = StudioTimeMap(sourceDuration: selection.duration, edits: transfer.edits(useSelectedSpeed: true))
        XCTAssertEqual(sound.outputDuration, 6)
        XCTAssertEqual(sound.sourceToOutput(transfer.initialSourceTime), 3)
        XCTAssertEqual(fast.outputDuration, 3)
        XCTAssertEqual(fast.sourceToOutput(transfer.initialSourceTime), 1.5)

        selection.audioKnown = false
        XCTAssertTrue(try handoff(selection).needsSoundChoice)
        selection.removeAudio = true
        XCTAssertFalse(try handoff(selection).needsSoundChoice)
        let silent = try handoff(plan(start: 2.0005, end: 8, speed: 1.1, hasAudioTrack: false))
        XCTAssertFalse(silent.needsSoundChoice)
        XCTAssertEqual(silent.edits(useSelectedSpeed: true).speed, [StudioSpeedRange(start: 2.0005, end: 8, rate: 1.1)])
        XCTAssertFalse(try handoff(plan(start: 2, end: 2.1, speed: 2)).canKeepSpeed)
    }

    func testStudioPlayheadRespectsExclusiveOutEvenAtTheEndOfTheVideo() throws {
        let selection = plan(start: 2, end: 8)
        XCTAssertEqual(try handoff(plan()).initialSourceTime, 5)
        XCTAssertEqual(try handoff(selection, at: 1).initialSourceTime, 2)
        XCTAssertEqual(try handoff(selection, at: 8).initialSourceTime, 8 - 1.0 / 30, accuracy: 1e-9)
        XCTAssertEqual(try handoff(selection, at: 20).initialSourceTime, 8 - 1.0 / 30, accuracy: 1e-9)
        XCTAssertEqual(try handoff(plan(end: 8.01), at: 9).initialSourceTime, 8, accuracy: 1e-9)
        XCTAssertThrowsError(try handoff(selection, at: .nan))
        XCTAssertThrowsError(try handoff(plan(start: 2, end: 2.01)))
        XCTAssertThrowsError(try handoff(plan(speed: .infinity)))
    }

    func testRemovingAudioWithoutATrackIsNotAnEdit() {
        let plan = plan(removeAudio: true, hasAudioTrack: false)
        XCTAssertFalse(plan.isEdited)
        XCTAssertEqual(plan.action, .done)
        XCTAssertNil(plan.previewNote)
    }

    func testClampingMovesOnlyTheMovingEdge() {
        XCTAssertEqual(VideoTrimRange.clampStart(-1, end: 10, duration: 20).value, 0)
        XCTAssertEqual(VideoTrimRange.clampStart(-1, end: 10, duration: 20).limit, .sourceStart)
        let start = VideoTrimRange.clampStart(15, end: 10, duration: 20)
        XCTAssertEqual(start.value, 9.9, accuracy: 0.0001)
        XCTAssertEqual(start.limit, .minimumLength)
        XCTAssertEqual(VideoTrimRange.clampEnd(25, start: 4, duration: 20).limit, .sourceEnd)
        XCTAssertEqual(VideoTrimRange.clampEnd(1, start: 4, duration: 20).value, 4.1, accuracy: 0.0001)
        XCTAssertNil(VideoTrimRange.clampEnd(8, start: 4, duration: 20).limit)
    }

    func testMinimumLengthNeverExceedsAShortSource() {
        XCTAssertEqual(VideoTrimRange.minimumLength(duration: 0.05), 0.05, accuracy: 0.0001)
        XCTAssertEqual(VideoTrimRange.clampEnd(0, start: 0, duration: 0.05).value, 0.05, accuracy: 0.0001)
    }

    func testPlaybackResumesInsideTheSelectionAndRestartsOutsideIt() {
        XCTAssertEqual(VideoTrimRange.playbackStart(position: 6, start: 4, end: 12), 6)
        XCTAssertEqual(VideoTrimRange.playbackStart(position: 2, start: 4, end: 12), 4)
        XCTAssertEqual(VideoTrimRange.playbackStart(position: 12, start: 4, end: 12), 4)
    }

    func testFrameStepsLandOnSourceFrameStarts() {
        let frame = 1.0 / 60.0
        XCTAssertEqual(VideoTrimRange.stepFrame(from: 0, by: 1, frame: frame, duration: 20), frame, accuracy: 1e-9)
        XCTAssertEqual(VideoTrimRange.stepFrame(from: 0.5 * frame + frame, by: -1, frame: frame, duration: 20), frame, accuracy: 1e-9)
        XCTAssertEqual(VideoTrimRange.stepFrame(from: 0, by: -1, frame: frame, duration: 20), 0)
        XCTAssertLessThan(VideoTrimRange.stepFrame(from: 20, by: 1, frame: frame, duration: 20), 20)
        XCTAssertEqual(VideoTrimRange.frameDuration(nil), 1.0 / 30.0, accuracy: 1e-9)
    }

    func testFormatting() {
        XCTAssertEqual(VideoTrimRange.formatTime(8.5), "0:08.500")
        XCTAssertEqual(VideoTrimRange.formatTime(3723.25), "1:02:03.250")
        XCTAssertEqual(VideoTrimRange.formatLength(8), "8 s")
        XCTAssertEqual(VideoTrimRange.formatLength(64.2), "1 min 4.2 s")
    }

    func testOnlyConfirmedSilenceReplacesTheAudioControl() {
        var plan = plan(start: 2, speed: 2, hasAudioTrack: false)
        XCTAssertTrue(plan.hasNoAudio)
        XCTAssertEqual(plan.resultSummary, "MP4 · 9 s · 2x · No audio")
        XCTAssertNil(plan.previewNote)

        plan.audioKnown = false
        XCTAssertFalse(plan.hasNoAudio)
        XCTAssertEqual(plan.resultSummary, "MP4 · 9 s · 2x · Audio as recorded")
        XCTAssertEqual(plan.previewNote, "Preview muted. Any recorded audio is saved at 2x.")
        plan.removeAudio = true
        XCTAssertTrue(plan.removesAudio)
        XCTAssertEqual(plan.resultSummary, "MP4 · 9 s · 2x · Audio removed")
        XCTAssertNil(plan.previewNote)
    }

    func testCloseFollowsOwnershipEvenAfterOnlyTheFullRecordingSaves() {
        var plan = plan(start: 2, saved: false, keepBoth: true)
        XCTAssertEqual(plan.action, .saveBoth)
        XCTAssertEqual(plan.closeTitle, "Discard…")

        plan.sourceIsSaved = true
        XCTAssertEqual(plan.action, .saveCopy)
        XCTAssertEqual(plan.closeTitle, "Close")
        plan.start = 0
        XCTAssertEqual(plan.action, .done)
        XCTAssertNil(plan.closeTitle)
    }

    func testUnreadableUnsavedTakeCanStillBeSavedAsCaptured() {
        let plan = VideoTrimPlan(duration: 0, start: 0, end: 0, hasAudioTrack: false, sourceIsSaved: false)
        XCTAssertEqual(plan.action, .saveRecording)
        XCTAssertEqual(plan.resultSummary, "MP4 · Saved as captured")
        XCTAssertFalse(plan.hasNoAudio)
        XCTAssertEqual(plan.closeTitle, "Discard…")
        let saved = VideoTrimPlan(duration: 0, start: 0, end: 0, sourceIsSaved: true)
        XCTAssertEqual(saved.action, .done)
        XCTAssertEqual(saved.resultSummary, "MP4 · Already saved")
    }

    func testEnvelopeTakesTheLoudestTrack() {
        let peaks = StudioSourceAudioPeaks(tracks: [[0.1, 0.2, 0.9, 0.1], [0.5, 0.1, 0.1, 0.1]], duration: 2)
        XCTAssertEqual(peaks.envelope(count: 2), [0.5, 0.9])
        XCTAssertEqual(StudioSourceAudioPeaks(tracks: [], duration: 2).envelope(count: 3), [0, 0, 0])
    }
}

final class RecordingMomentsTests: XCTestCase {
    func testPlayableMomentsMatchTheSharedProjectRulesFixture() throws {
        let url = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .deletingLastPathComponent().appendingPathComponent("shared/studio/fixtures/validation/project-rules.json")
        let fixture = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: url)) as? [String: Any])
        let moments = try XCTUnwrap(fixture["moments"] as? [String: Any])
        let actual = RecordingMoments.playable(
            try XCTUnwrap(moments["raw"] as? [Double]),
            videoEnd: try XCTUnwrap(moments["duration"] as? Double),
            frame: try XCTUnwrap(moments["frameDuration"] as? Double)
        )

        XCTAssertEqual(actual, try XCTUnwrap(moments["expected"] as? [Double]))
    }

    func testPlayableMomentsAreSortedDistinctAndNeverPastTheLastFrame() {
        let moments = RecordingMoments.playable(
            [7, .nan, 2.004, -1, 2, 12, 30],
            videoEnd: 10, frame: 0.5
        )
        // The picture stops at 10 s; marks at 12 and 30 both land on its last frame.
        XCTAssertEqual(moments, [2, 7, 9.5])
        XCTAssertEqual(RecordingMoments.playable([1], videoEnd: 0, frame: 0.5), [])
        XCTAssertEqual(RecordingMoments.playable([0.01], videoEnd: 0.02, frame: 1.0 / 30), [0])
    }

    func testMomentsClampedOntoTheSameBoundaryStayReachable() {
        // 3 s clamps to 1.01, one tolerance after 1 s: navigation could never tell them apart.
        XCTAssertEqual(RecordingMoments.playable([1, 3], videoEnd: 1.51, frame: 0.5), [1])
        XCTAssertEqual(RecordingMoments.playable([1, 3], videoEnd: 1.52, frame: 0.5), [1, 1.02])
    }

    func testJumpsSkipTheMomentAtThePlayhead() {
        let moments = [2.0, 7.0, 9.5]
        XCTAssertEqual(RecordingMoments.next(after: 0, in: moments), 0)
        XCTAssertEqual(RecordingMoments.next(after: 2, in: moments), 1)
        XCTAssertEqual(RecordingMoments.next(after: 9.5, in: moments), nil)
        XCTAssertEqual(RecordingMoments.previous(before: 7, in: moments), 0)
        XCTAssertEqual(RecordingMoments.previous(before: 2, in: moments), nil)
        XCTAssertEqual(RecordingMoments.announcement(index: 1, count: 3, at: 7), "Moment 2 of 3, 0:07.000.")
    }

    func testClearedAnnouncementSaysHowManyMarksWereTakenOut() {
        XCTAssertEqual(RecordingMoments.clearedAnnouncement(count: 1), "Cleared 1 mark.")
        XCTAssertEqual(RecordingMoments.clearedAnnouncement(count: 3), "Cleared 3 marks.")
    }

    func testWebcamLeadInMovesMarksAndDropsThoseBeforeIt() {
        XCTAssertEqual(RecordingMoments.rebased([1, 2, 6], leadingTrim: 2), [0, 4])
        XCTAssertEqual(RecordingMoments.rebased([1, 6], leadingTrim: 0), [1, 6])
    }

    func testNoPlayableTimeUntilAFrameIsWritten() throws {
        let first = CMTime(seconds: 10, preferredTimescale: 600)
        let now = CMTime(seconds: 13, preferredTimescale: 600)
        XCTAssertNil(RecordingTimelineMath.playableTime(
            now: now, firstSampleTime: first, hasWrittenVideoFrame: false,
            totalPausedDuration: .zero, pauseStartedAt: nil
        ))
        XCTAssertNil(RecordingTimelineMath.playableTime(
            now: now, firstSampleTime: nil, hasWrittenVideoFrame: true,
            totalPausedDuration: .zero, pauseStartedAt: nil
        ))
        let time = try XCTUnwrap(RecordingTimelineMath.playableTime(
            now: now, firstSampleTime: first, hasWrittenVideoFrame: true,
            totalPausedDuration: CMTime(seconds: 1, preferredTimescale: 600), pauseStartedAt: nil
        ))
        XCTAssertEqual(time.seconds, 2, accuracy: 1e-9)
    }

    private var heldFrames: URL {
        URL(fileURLWithPath: #filePath).deletingLastPathComponent()
            .appendingPathComponent("Fixtures/StudioRendering/held-frames.mp4")
    }

    /// The fixture holds each frame until the screen changes, like a still screen, and its last
    /// frame starts 0.1 s before the end. Marks made later, up to Stop, must still show a frame.
    func testMarksDuringHeldFramesAndAfterTheLastFrameShowRecordedFrames() async throws {
        let url = heldFrames
        let asset = AVURLAsset(url: url)
        let videoEnd = try await RecordingMoments.videoEnd(of: asset)
        let tracks = try await asset.loadTracks(withMediaType: .video)
        let track = try XCTUnwrap(tracks.first)
        let frame = VideoTrimRange.frameDuration(try await track.load(.minFrameDuration).seconds)

        let moments = RecordingMoments.playable([1.5, 3.65, 5, 60], videoEnd: videoEnd, frame: frame)
        XCTAssertEqual(moments.count, 2)
        XCTAssertEqual(moments[0], 1.5)
        XCTAssertLessThanOrEqual(try XCTUnwrap(moments.last), videoEnd - frame + 1e-9)

        let input = VideoEditorInput(url: url, identity: try StudioProjectStore.shared.videoSourceIdentity(at: url))
        let held = try await input.frame(at: VideoEditorInput.time(moments[0]))
        XCTAssertEqual(held.actualTime.seconds, 0.24, accuracy: 1e-6)
        let last = try await input.frame(at: VideoEditorInput.time(moments[1]))
        XCTAssertEqual(last.actualTime.seconds, 3.6, accuracy: 1e-6)
    }

    /// A still screen stops sending frames while the microphone goes on, so the movie lasts
    /// longer than its picture. A mark in that sound-only tail opens on the last frame.
    func testMarksInASoundOnlyTailLandBeforeThePictureEnds() async throws {
        let source = AVURLAsset(url: heldFrames)
        let composition = AVMutableComposition()
        let videoTracks = try await source.loadTracks(withMediaType: .video)
        let audioTracks = try await source.loadTracks(withMediaType: .audio)
        let sourceVideo = try XCTUnwrap(videoTracks.first)
        let sourceAudio = try XCTUnwrap(audioTracks.first)
        let video = try XCTUnwrap(composition.addMutableTrack(withMediaType: .video, preferredTrackID: kCMPersistentTrackID_Invalid))
        let audio = try XCTUnwrap(composition.addMutableTrack(withMediaType: .audio, preferredTrackID: kCMPersistentTrackID_Invalid))
        let pictureEnd = CMTime(seconds: 2, preferredTimescale: 600)
        try video.insertTimeRange(CMTimeRange(start: .zero, duration: pictureEnd), of: sourceVideo, at: .zero)
        try audio.insertTimeRange(try await sourceAudio.load(.timeRange), of: sourceAudio, at: .zero)

        let duration = try await composition.load(.duration).seconds
        let videoEnd = try await RecordingMoments.videoEnd(of: composition)
        XCTAssertEqual(duration, 3.7, accuracy: 1e-3)
        XCTAssertEqual(videoEnd, 2, accuracy: 1e-3)
        XCTAssertEqual(RecordingMoments.playable([1, 3], videoEnd: videoEnd, frame: 0.1), [1, 1.9])
    }
}
