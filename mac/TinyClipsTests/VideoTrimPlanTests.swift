import XCTest
@testable import TinyClips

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
        XCTAssertEqual(plan.previewNote, "Preview muted; saved video includes audio.")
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

    func testUnknownAudioNeverClaimsOrDeniesSound() {
        var plan = plan(start: 2, speed: 2)
        plan.audioKnown = false
        XCTAssertEqual(plan.resultSummary, "MP4 · 9 s · 2x · Audio as recorded")
        XCTAssertEqual(plan.previewNote, "Preview muted; saved video keeps any recorded audio.")
        plan.removeAudio = true
        XCTAssertTrue(plan.removesAudio)
        XCTAssertEqual(plan.resultSummary, "MP4 · 9 s · 2x · Audio removed")
    }

    func testUnreadableUnsavedTakeCanStillBeSavedAsCaptured() {
        let plan = VideoTrimPlan(duration: 0, start: 0, end: 0, hasAudioTrack: false, sourceIsSaved: false)
        XCTAssertEqual(plan.action, .saveRecording)
        XCTAssertEqual(plan.resultSummary, "MP4 · Saved as captured")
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
