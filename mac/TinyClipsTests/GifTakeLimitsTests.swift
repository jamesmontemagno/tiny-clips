import XCTest
@testable import TinyClips

final class GifTakeLimitsTests: XCTestCase {
    private let gib: UInt64 = 1 << 30

    func testCapacityMatchesPolicyTable() {
        let cases: [(width: Int, height: Int, ram: UInt64, slots: Int, manual: Double, five: Bool, ten: Bool)] = [
            (640, 360, 16, 900, 90, true, true),
            (1920, 1080, 16, 129, 12.9, true, true),
            (1920, 1080, 8, 64, 6.4, true, false),
            (2560, 1440, 16, 72, 7.2, true, false),
            (3840, 2160, 16, 32, 3.2, false, false),
        ]
        for item in cases {
            let capacity = GifCapacity.calculate(
                pixelWidth: item.width, pixelHeight: item.height, framesPerSecond: 10, physicalMemory: item.ram * gib
            )
            XCTAssertEqual(capacity.slots, item.slots, "\(item)")
            XCTAssertEqual(capacity.manualLimitSeconds, item.manual, accuracy: 1e-6)
            XCTAssertEqual(capacity.fits(.fiveSeconds), item.five, "\(item)")
            XCTAssertEqual(capacity.fits(.tenSeconds), item.ten, "\(item)")
            XCTAssertTrue(capacity.fits(.manual))
        }
    }

    func testFourKAtFiveFpsAllowsFiveSeconds() {
        let capacity = GifCapacity.calculate(pixelWidth: 3840, pixelHeight: 2160, framesPerSecond: 5, physicalMemory: 16 * gib)

        XCTAssertTrue(capacity.fits(.fiveSeconds))
        XCTAssertFalse(capacity.fits(.tenSeconds))
        XCTAssertEqual(capacity.manualLabel, "Manual · up to 6 s")
        XCTAssertEqual(GifTakeText.spokenSeconds(capacity.manualLimitSeconds), "6 seconds")
        XCTAssertEqual(GifTakeText.seconds(0.6), "<1 s")
    }

    func testRowPaddingCountsTowardFrameBytes() {
        XCTAssertEqual(GifCapacity.estimatedBytesPerFrame(pixelWidth: 1920, pixelHeight: 1080), 1920 * 1080 * 4)
        XCTAssertEqual(GifCapacity.estimatedBytesPerFrame(pixelWidth: 1001, pixelHeight: 2), 4032 * 2)
        XCTAssertEqual(GifCapacity.captureFramesPerSecond(for: 7.5), 7)
    }

    func testExactFitAndOneFrameShort() {
        XCTAssertEqual(GifCapacity.byteBudget(physicalMemory: 16_000 * 16), 16_000)
        XCTAssertTrue(GifCapacity.calculate(bytesPerFrame: 1000, framesPerSecond: 3, physicalMemory: 16_000 * 16).fits(.fiveSeconds))

        let short = GifCapacity.calculate(bytesPerFrame: 1000, framesPerSecond: 3.2, physicalMemory: 15_000 * 16)
        XCTAssertEqual(short.slots, 15)
        XCTAssertFalse(short.fits(.fiveSeconds))
        XCTAssertEqual(
            short.unavailableReason(for: .fiveSeconds),
            "Up to 4 s at 3.2 fps. For 5 s, select a smaller region or lower the GIF frame rate."
        )
    }

    func testNoRoomForOneFrameBlocksEveryChoice() {
        let capacity = GifCapacity.calculate(bytesPerFrame: 1_000_000, framesPerSecond: 10, physicalMemory: 8_000_000)

        XCTAssertFalse(capacity.canRecord)
        XCTAssertNil(capacity.plan(for: .manual))
        XCTAssertNotNil(capacity.unavailableReason(for: .manual))
    }

    func testSteadyTenFpsKeepsFiftyFramesForFiveSeconds() throws {
        let plan = try XCTUnwrap(
            GifCapacity.calculate(pixelWidth: 640, pixelHeight: 360, framesPerSecond: 10, physicalMemory: 16 * gib).plan(for: .fiveSeconds)
        )
        var gate = GifFrameGate(plan: plan)
        var starts: [TimeInterval] = []

        // A 3 ms-jittered stream that keeps running past the end, as a late timer would.
        for tick in 0..<60 {
            let t = max(0, Double(tick) * 0.1 + (tick.isMultiple(of: 2) ? 0.003 : -0.003))
            if case .accept(let stamp) = gate.offer(activeTime: t, frameBytes: 100) {
                starts.append(stamp)
            }
        }

        XCTAssertEqual(starts.count, 50)
        XCTAssertTrue(gate.isClosed)
        XCTAssertEqual(starts.last ?? 0, 4.9, accuracy: 1e-9)
        let timing = GifFrameTiming.delays(starts: starts, boundary: plan.limitSeconds)
        XCTAssertEqual(timing.count, 50)
        XCTAssertTrue(timing.allSatisfy { $0.delayCentiseconds == 10 })
        XCTAssertEqual(timing.reduce(0) { $0 + $1.delayCentiseconds }, 500)
    }

    func testRejectsSecondSampleInOneSlotAndStampsLateFramesWithTheirTime() throws {
        let plan = try XCTUnwrap(
            GifCapacity.calculate(pixelWidth: 640, pixelHeight: 360, framesPerSecond: 10, physicalMemory: 16 * gib).plan(for: .manual)
        )
        var gate = GifFrameGate(plan: plan)

        XCTAssertEqual(gate.offer(activeTime: 0.02, frameBytes: 1), .accept(0))
        XCTAssertEqual(gate.offer(activeTime: 0.04, frameBytes: 1), .reject)
        // A static screen sends nothing for 1.2 s; the next frame keeps its real time.
        XCTAssertEqual(gate.offer(activeTime: 1.3, frameBytes: 1), .accept(1.3))
    }

    func testBytesRunningOutStopsAtThatFrameBeforeTheFrameCap() {
        let plan = GifTakePlan(duration: .manual, limitSeconds: 90, maxFrames: 900, framesPerSecond: 10, byteBudget: 250)
        var gate = GifFrameGate(plan: plan)

        XCTAssertEqual(gate.offer(activeTime: 0, frameBytes: 100), .accept(0))
        XCTAssertEqual(gate.offer(activeTime: 0.1, frameBytes: 100), .accept(0.1))
        XCTAssertEqual(gate.offer(activeTime: 0.2, frameBytes: 100), .limitReached(.capacity, boundary: 0.2))
        XCTAssertEqual(gate.count, 2)
        XCTAssertEqual(gate.offer(activeTime: 0.3, frameBytes: 1), .reject)
    }

    func testAProposalThatIsNeverCommittedLeavesTheSlotOpen() {
        let plan = GifTakePlan(duration: .manual, limitSeconds: 90, maxFrames: 2, framesPerSecond: 10, byteBudget: 1_000)
        var gate = GifFrameGate(plan: plan)

        // The frame fails to convert, so it is proposed but never committed.
        XCTAssertEqual(gate.propose(activeTime: 0), .accept(0))
        XCTAssertEqual(gate.count, 0)
        XCTAssertEqual(gate.propose(activeTime: 0.01), .accept(0))
        XCTAssertEqual(gate.commit(stamp: 0, activeTime: 0.01, frameBytes: 100), .accept(0))
        XCTAssertEqual(gate.offer(activeTime: 0.1, frameBytes: 100), .accept(0.1))
        XCTAssertTrue(gate.isClosed)
    }

    func testCommitChargesTheActualRetainedBytesRatherThanTheEstimate() {
        // Each frame was planned at 100 bytes, but the converted image holds 160 with row padding.
        let plan = GifTakePlan(duration: .manual, limitSeconds: 90, maxFrames: 900, framesPerSecond: 10, byteBudget: 300)
        var gate = GifFrameGate(plan: plan)

        XCTAssertEqual(gate.commit(stamp: 0, activeTime: 0, frameBytes: 160), .accept(0))
        XCTAssertEqual(gate.propose(activeTime: 0.1), .accept(0.1))
        XCTAssertEqual(gate.commit(stamp: 0.1, activeTime: 0.12, frameBytes: 160), .limitReached(.capacity, boundary: 0.12))
        XCTAssertEqual(gate.count, 1)
        XCTAssertEqual(gate.propose(activeTime: 0.2), .reject)
    }

    func testFrameAfterTheEndReportsTheLimitAtThePlannedEnd() throws {
        let plan = try XCTUnwrap(
            GifCapacity.calculate(pixelWidth: 640, pixelHeight: 360, framesPerSecond: 10, physicalMemory: 16 * gib).plan(for: .fiveSeconds)
        )
        var gate = GifFrameGate(plan: plan)
        _ = gate.offer(activeTime: 0, frameBytes: 1)

        XCTAssertEqual(gate.offer(activeTime: 5.4, frameBytes: 1), .limitReached(.duration, boundary: 5))
    }

    func testThirtyFpsAddsUpToTheRealDuration() {
        let starts = (0..<150).map { Double($0) / 30 }

        let timing = GifFrameTiming.delays(starts: starts, boundary: 5)

        XCTAssertEqual(timing.count, 150)
        XCTAssertEqual(timing.reduce(0) { $0 + $1.delayCentiseconds }, 500)
        XCTAssertTrue(timing.allSatisfy { (3...4).contains($0.delayCentiseconds) })
    }

    func testShortFramesFoldIntoTheMinimum() {
        // A frame every 6 ms: several land in one centisecond and fold together.
        let starts = (0..<100).map { Double($0) * 0.006 }

        let timing = GifFrameTiming.delays(starts: starts, boundary: 0.3)

        XCTAssertEqual(timing.count, 15)
        XCTAssertTrue(timing.allSatisfy { $0.delayCentiseconds == 2 })
        XCTAssertEqual(timing.reduce(0) { $0 + $1.delayCentiseconds }, 30)
    }

    func testHoldsTheLastFrameThroughTheStopAndDropsAnyAfterIt() {
        let timing = GifFrameTiming.delays(starts: [0, 0.1, 2.5, 3.1], boundary: 3)

        XCTAssertEqual(timing.map(\.sourceIndex), [0, 1, 2])
        XCTAssertEqual(timing.map(\.delayCentiseconds), [10, 240, 50])
    }

    func testASingleVeryShortFrameUsesTheMinimum() {
        let timing = GifFrameTiming.delays(starts: [0], boundary: 0.004)

        XCTAssertEqual(timing.map(\.delayCentiseconds), [2])
    }

    func testDelaysSurviveTheCaptureDataRoundTrip() throws {
        let timing = GifFrameTiming.delays(starts: [0, 0.1, 2.5], boundary: 3)
        let image = try XCTUnwrap(CGContext(
            data: nil, width: 2, height: 2, bitsPerComponent: 8, bytesPerRow: 0,
            space: CGColorSpaceCreateDeviceRGB(),
            bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue
        )?.makeImage())

        let data = try GifCaptureData(
            frames: timing.map { _ in image },
            frameDelays: timing.map { Double($0.delayCentiseconds) / 100 },
            maxWidth: 64
        )

        XCTAssertEqual(data.timing.duration, 3, accuracy: 1e-9)
    }

    func testFractionalLimitTicksAtWholeElapsedSeconds() {
        let plan = GifTakePlan(duration: .manual, limitSeconds: 12.9, maxFrames: 129, framesPerSecond: 10, byteBudget: 1)
        XCTAssertEqual(GifTakeText.remainingLabel(elapsed: 0, plan: plan), "12 s to limit")
        XCTAssertEqual(GifTakeText.remainingLabel(elapsed: 0.999, plan: plan), "12 s to limit")
        XCTAssertEqual(GifTakeText.remainingLabel(elapsed: 1, plan: plan), "11 s to limit")
        XCTAssertEqual(GifTakeText.remainingLabel(elapsed: 11.999, plan: plan), "1 s to limit")
        XCTAssertEqual(GifTakeText.remainingLabel(elapsed: 12, plan: plan), "<1 s to limit")
        XCTAssertEqual(GifTakeText.remainingLabel(elapsed: 13, plan: plan), "0 s to limit")
    }

    func testText() {
        let preset = GifTakePlan(duration: .fiveSeconds, limitSeconds: 5, maxFrames: 50, framesPerSecond: 10, byteBudget: 1)
        let manual = GifTakePlan(duration: .manual, limitSeconds: 0.6, maxFrames: 6, framesPerSecond: 10, byteBudget: 1)

        XCTAssertEqual(GifTakeText.remainingLabel(elapsed: 2.8, plan: preset), "3 s left")
        XCTAssertEqual(GifTakeText.remainingLabel(elapsed: 0.25, plan: manual), "<1 s to limit")
        XCTAssertEqual(GifTakeText.finishingTitle(reason: .duration, duration: .fiveSeconds), "5 s complete")
        XCTAssertEqual(GifTakeText.finishingTitle(reason: .capacity, duration: .manual), "GIF limit reached")
        XCTAssertEqual(GifTakeText.finishingAnnouncement(reason: .duration, duration: .tenSeconds), "10 seconds complete. Finishing GIF.")
    }
}
