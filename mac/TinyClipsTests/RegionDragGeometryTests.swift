import XCTest
@testable import TinyClips

final class RegionDragGeometryTests: XCTestCase {
    private let wide = RegionDragGeometry.aspectRatio("16:9")

    private func point(_ x: Int, _ y: Int) -> RegionPixelPoint { RegionPixelPoint(x: x, y: y) }

    private func rect(_ x: Int, _ y: Int, _ width: Int, _ height: Int) -> RegionPixelRect {
        RegionPixelRect(x: x, y: y, width: width, height: height)
    }

    private func region(
        _ anchor: RegionPixelPoint, _ pointer: RegionPixelPoint, fromCenter: Bool = false,
        ratio: RegionAspectRatio? = nil, frame: Int = 100
    ) -> RegionPixelRect {
        RegionDragGeometry.region(
            anchor: anchor, pointer: pointer, fromCenter: fromCenter, ratio: ratio,
            frameWidth: frame, frameHeight: frame
        )
    }

    func testFreeDragSpansAnchorToPointerInAnyDirection() {
        XCTAssertEqual(region(point(10, 20), point(40, 60)), rect(10, 20, 30, 40))
        XCTAssertEqual(region(point(40, 60), point(10, 20)), rect(10, 20, 30, 40))
    }

    func testFreeDragStopsAtTheFrame() {
        XCTAssertEqual(region(point(90, 90), point(150, -20)), rect(90, 0, 10, 90))
    }

    func testFromCenterMirrorsThePointerAroundTheAnchor() {
        XCTAssertEqual(region(point(50, 50), point(60, 55), fromCenter: true), rect(40, 45, 20, 10))
        XCTAssertEqual(region(point(50, 50), point(40, 45), fromCenter: true), rect(40, 45, 20, 10))
    }

    func testFromCenterStopsWhereEitherSideWouldLeaveTheFrame() {
        // 10 px of room to the left limits the width on both sides.
        XCTAssertEqual(region(point(10, 50), point(40, 70), fromCenter: true), rect(0, 30, 20, 40))
    }

    func testLockedRatioCoversThePointerOnItsLongerSide() {
        XCTAssertEqual(region(point(0, 0), point(30, 10), ratio: RegionDragGeometry.square), rect(0, 0, 30, 30))
        XCTAssertEqual(region(point(0, 0), point(160, 20), ratio: wide, frame: 400), rect(0, 0, 160, 90))
        XCTAssertEqual(region(point(0, 0), point(10, 90), ratio: wide, frame: 400), rect(0, 0, 160, 90))
    }

    func testLockedRatioKeepsItsSignTowardsThePointer() {
        XCTAssertEqual(
            region(point(100, 100), point(90, 70), ratio: RegionDragGeometry.square, frame: 200),
            rect(70, 70, 30, 30)
        )
    }

    func testLockedRatioShrinksInsteadOfLeavingTheFrame() {
        // A square from (80, 10) towards (100, 60) has only 20 px to the right.
        XCTAssertEqual(region(point(80, 10), point(100, 60), ratio: RegionDragGeometry.square), rect(80, 10, 20, 20))
        // From the centre, the nearest frame side limits both halves.
        XCTAssertEqual(
            region(point(10, 50), point(40, 90), fromCenter: true, ratio: RegionDragGeometry.square),
            rect(0, 40, 20, 20)
        )
    }

    func testEveryRatioStaysInsideTheFrameNearItsEdges() {
        for ratio in RegionDragGeometry.aspectRatios {
            for fromCenter in [false, true] {
                let result = RegionDragGeometry.region(
                    anchor: point(1900, 20), pointer: point(1920, 1080), fromCenter: fromCenter, ratio: ratio,
                    frameWidth: 1920, frameHeight: 1080
                )
                XCTAssertGreaterThanOrEqual(result.x, 0, ratio.id)
                XCTAssertGreaterThanOrEqual(result.y, 0, ratio.id)
                XCTAssertLessThanOrEqual(result.x + result.width, 1920, ratio.id)
                XCTAssertLessThanOrEqual(result.y + result.height, 1080, ratio.id)
            }
        }
    }

    private func move(
        _ region: RegionPixelRect, _ anchor: RegionPixelPoint, _ corner: RegionPixelPoint, _ dx: Int, _ dy: Int
    ) -> (anchor: RegionPixelPoint, corner: RegionPixelPoint) {
        RegionDragGeometry.moveRegion(region, anchor: anchor, corner: corner, dx: dx, dy: dy, frameWidth: 100, frameHeight: 100)
    }

    func testMoveRegionMovesAnchorAndCornerTogether() {
        let moved = move(rect(10, 20, 30, 40), point(10, 20), point(40, 60), 5, -2)
        XCTAssertEqual(moved.anchor, point(15, 18))
        XCTAssertEqual(moved.corner, point(45, 58))
    }

    func testMoveRegionKeepsItsSizeAtTheFrameOnEitherSide() {
        // Towards the anchor's side: the anchor reaches the frame first, and the corner must stop too.
        let towardsAnchor = move(rect(10, 20, 30, 40), point(10, 20), point(40, 60), -50, -50)
        XCTAssertEqual(towardsAnchor.anchor, point(0, 0))
        XCTAssertEqual(towardsAnchor.corner, point(30, 40))
        XCTAssertEqual(region(towardsAnchor.anchor, towardsAnchor.corner), rect(0, 0, 30, 40))
        // Towards the corner's side.
        let towardsCorner = move(rect(10, 20, 30, 40), point(10, 20), point(40, 60), 80, 80)
        XCTAssertEqual(region(towardsCorner.anchor, towardsCorner.corner), rect(70, 60, 30, 40))
    }

    func testMoveRegionUsesTheShapedRegionForTheFrame() {
        // From the centre the region reaches past the corner on the far side of the anchor.
        let shaped = region(point(30, 50), point(50, 60), fromCenter: true)
        XCTAssertEqual(shaped, rect(10, 40, 40, 20))
        let moved = move(shaped, point(30, 50), point(50, 60), -30, 0)
        XCTAssertEqual(region(moved.anchor, moved.corner, fromCenter: true), rect(0, 40, 40, 20))
    }

    func testOppositeCornerIsDiagonalFromThePointerWithThePixelInside() {
        let region = rect(10, 20, 30, 40)
        let topLeft = RegionDragGeometry.oppositeCorner(of: region, pointer: point(40, 60))
        XCTAssertEqual(topLeft.edge, point(10, 20))
        XCTAssertEqual(topLeft.pixel, point(10, 20))
        let bottomRight = RegionDragGeometry.oppositeCorner(of: region, pointer: point(10, 20))
        XCTAssertEqual(bottomRight.edge, point(40, 60))
        XCTAssertEqual(bottomRight.pixel, point(39, 59))
        let topRight = RegionDragGeometry.oppositeCorner(of: region, pointer: point(10, 60))
        XCTAssertEqual(topRight.edge, point(40, 20))
        XCTAssertEqual(topRight.pixel, point(39, 20))
    }

    func testCornerPixelIsInsideTheRegionAtTheEdge() {
        let region = rect(10, 20, 30, 40)
        XCTAssertEqual(RegionDragGeometry.cornerPixel(of: region, at: point(40, 60)), point(39, 59))
        XCTAssertEqual(RegionDragGeometry.cornerPixel(of: region, at: point(10, 20)), point(10, 20))
        XCTAssertEqual(RegionDragGeometry.cornerPixel(of: region, at: point(40, 20)), point(39, 20))
        // A pointer beyond the region (a locked ratio or the frame stopped it) stays inside.
        XCTAssertEqual(RegionDragGeometry.cornerPixel(of: region, at: point(90, 5)), point(39, 20))
        XCTAssertEqual(RegionDragGeometry.cornerPixel(of: rect(10, 20, 0, 0), at: point(10, 20)), point(10, 20))
    }

    func testSavedRatioFallsBackToSquare() {
        let cases: [(String?, Int, Int)] = [("16:9", 16, 9), ("9:16", 9, 16), (nil, 1, 1), ("21:9", 1, 1)]
        for (id, width, height) in cases {
            let ratio = RegionDragGeometry.aspectRatio(id)
            XCTAssertEqual(ratio.width, width, id ?? "nil")
            XCTAssertEqual(ratio.height, height, id ?? "nil")
        }
        XCTAssertEqual(RegionDragGeometry.aspectRatios.map(\.id), ["1:1", "16:9", "9:16", "4:3", "3:2"])
    }
}
