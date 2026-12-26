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

    func testOddRetinaPixelSurvivesHandoffToClickColorKeysAndFirstArrow() throws {
        let frame = CGRect(x: 0, y: 0, width: 100, height: 100)
        let display = RegionCursorPosition.Display(frame: frame, scale: 2)
        let geometry = RegionMagnifierGeometry(screenFrame: frame, contentRect: frame, scale: 2)
        let cursor = CGPoint(x: 50, y: 60)
        var slow = try pointer(0.12)
        _ = slow.next(display.pixel(forGlobal: cursor))
        let target = try XCTUnwrap(slow.next(point(108, 80)))
        var position = RegionCursorPosition()
        position.remember(target, cursor: display.pixel(forGlobal: cursor), on: display)
        slow.reset()

        // Capture the key-down location before asynchronous geometry preparation.
        let start = try XCTUnwrap(position.adjustedLocation(at: cursor, on: display))
        XCTAssertEqual(start, CGPoint(x: 50.5, y: 60))
        let clicked = geometry.imagePixel(forViewPoint: start)
        XCTAssertEqual(clicked, CGPoint(x: 101, y: 80))
        let colorAim = geometry.selectionPoint(forViewPoint: start, picksPixel: true)
        XCTAssertEqual(geometry.imagePixel(forSelectionPixel: colorAim), clicked) // Return or Space
        var selection = RegionKeyboardSelection(
            point: geometry.selectionPoint(forViewPoint: start), width: 200, height: 200
        )
        selection.placeCorner(confirm: false)
        XCTAssertEqual(selection.anchor, point(101, 80))
        selection.move(dx: 1, dy: 0)
        XCTAssertEqual(selection.point, point(102, 80))

        XCTAssertNil(position.adjustedLocation(at: cursor, on: .init(frame: frame, scale: 1)))
        XCTAssertNil(position.adjustedLocation(at: cursor, on: .init(frame: frame.offsetBy(dx: -100, dy: 0), scale: 2)))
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
