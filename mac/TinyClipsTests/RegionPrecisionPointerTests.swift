import XCTest
@testable import TinyClips

final class RegionPrecisionPointerTests: XCTestCase {
    private func point(_ x: Int, _ y: Int) -> RegionPixelPoint { RegionPixelPoint(x: x, y: y) }

    private func pointer(_ factor: Double) throws -> RegionPrecisionPointer {
        try XCTUnwrap(RegionPrecisionPointer(factor: factor))
    }

    func testFirstMoveStartsAtTheCursorWithoutWarping() {
        var pointer = RegionPrecisionPointer()

        XCTAssertNil(pointer.next(point(100, 200)))
        XCTAssertTrue(pointer.isActive)
        XCTAssertEqual(pointer.factor, 0.125)
    }

    func testMovesAreScaledAndTheWarpEventIsNotScaledAgain() throws {
        var pointer = try pointer(0.25)
        _ = pointer.next(point(100, 100))

        XCTAssertEqual(pointer.next(point(108, 96)), point(102, 99))
        // The warp produces a move event at the warped position: nothing more to do.
        XCTAssertNil(pointer.next(point(102, 99)))
    }

    func testSmallMovesAccumulateUntilTheyReachAWholePixel() throws {
        var pointer = try pointer(0.25)
        _ = pointer.next(point(10, 10))

        // One-pixel moves are pulled back to the start until they add up to a whole pixel.
        XCTAssertEqual(pointer.next(point(11, 10)), point(10, 10))
        XCTAssertEqual(pointer.next(point(11, 10)), point(10, 10))
        XCTAssertNil(pointer.next(point(11, 10)))
        XCTAssertEqual(pointer.next(point(12, 10)), point(11, 10))
    }

    func testTremorNearAPixelBoundaryDoesNotFlipBack() throws {
        var pointer = try pointer(0.25)
        _ = pointer.next(point(10, 10))
        _ = pointer.next(point(11, 10))
        _ = pointer.next(point(11, 10))
        XCTAssertNil(pointer.next(point(11, 10))) // 10.75: now on pixel 11

        // A one-pixel shake back (10.5) stays on 11; a second one (10.25) returns to 10.
        XCTAssertEqual(pointer.next(point(10, 10)), point(11, 10))
        XCTAssertNil(pointer.next(point(10, 10)))
    }

    func testResetAndRebaseStartFromTheCursorAgain() throws {
        var pointer = try pointer(0.5)
        _ = pointer.next(point(0, 0))
        _ = pointer.next(point(10, 0))

        pointer.rebase(point(50, 50))
        XCTAssertEqual(pointer.next(point(54, 50)), point(52, 50))

        pointer.reset()
        XCTAssertFalse(pointer.isActive)
        XCTAssertNil(pointer.next(point(300, 300)))
    }

    func testRebaseIsIgnoredWhileInactive() {
        var pointer = RegionPrecisionPointer()
        pointer.rebase(point(5, 5))
        XCTAssertFalse(pointer.isActive)
    }

    func testRejectsFactorsOutsideZeroToOne() {
        for factor in [0, -1, 1.5, .nan, .infinity] {
            XCTAssertNil(RegionPrecisionPointer(factor: factor), "\(factor)")
        }
        XCTAssertNotNil(RegionPrecisionPointer(factor: 1))
    }
}
