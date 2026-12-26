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

    private func translate(_ region: RegionPixelRect, _ dx: Int, _ dy: Int) -> RegionPixelRect {
        RegionDragGeometry.translate(region, dx: dx, dy: dy, frameWidth: 100, frameHeight: 100)
    }

    func testTranslateMovesTheRegion() {
        XCTAssertEqual(translate(rect(10, 20, 30, 40), 5, -2), rect(15, 18, 30, 40))
    }

    func testTranslateKeepsTheSizeAtTheFrameOnEitherSide() {
        XCTAssertEqual(translate(rect(10, 20, 30, 40), -50, -50), rect(0, 0, 30, 40))
        XCTAssertEqual(translate(rect(10, 20, 30, 40), 80, 80), rect(70, 60, 30, 40))
    }

    func testMovingAFittedRegionKeepsItsSize() {
        // From the centre, the left frame edge fits the drag to 20 × 40; moving must not regrow it.
        let centred = region(point(10, 50), point(40, 70), fromCenter: true)
        XCTAssertEqual(centred, rect(0, 30, 20, 40))
        let moved = translate(centred, 1, 0)
        XCTAssertEqual(moved, rect(1, 30, 20, 40))
        let ends = RegionDragGeometry.endpoints(of: moved, anchor: point(10, 50), towards: point(40, 70), fromCenter: true)
        XCTAssertEqual(ends.anchor, point(11, 50))
        XCTAssertEqual(ends.corner, point(21, 70))
        XCTAssertEqual(region(ends.anchor, ends.corner, fromCenter: true), moved)

        // A locked ratio fitted to the right frame edge.
        let square = region(point(80, 10), point(98, 60), ratio: RegionDragGeometry.square)
        XCTAssertEqual(square, rect(80, 10, 20, 20))
        let left = translate(square, -5, 3)
        let squareEnds = RegionDragGeometry.endpoints(of: left, anchor: point(80, 10), towards: point(98, 60), fromCenter: false)
        XCTAssertEqual(squareEnds.anchor, point(75, 13))
        XCTAssertEqual(squareEnds.corner, point(95, 33))
        XCTAssertEqual(region(squareEnds.anchor, squareEnds.corner, ratio: RegionDragGeometry.square), left)
    }

    func testEndpointsKeepTheDraggedSide() {
        let ends = RegionDragGeometry.endpoints(of: rect(10, 20, 30, 40), anchor: point(40, 60), towards: point(5, 5), fromCenter: false)
        XCTAssertEqual(ends.anchor, point(40, 60))
        XCTAssertEqual(ends.corner, point(10, 20))
    }

    func testMovingRoundedRatiosKeepsTheShownSizeThroughSpaceUpWarpAndMouseUp() {
        let frame = CGRect(x: 0, y: 0, width: 400, height: 400)
        let grid = RegionMagnifierGeometry(screenFrame: frame, contentRect: frame, scale: 1)
        for (id, width, height, centered) in [
            ("16:9", 99, 56, false), ("16:9", 99, 56, true), ("4:3", 98, 74, false), ("3:2", 103, 69, false),
        ] {
            let ratio = RegionDragGeometry.aspectRatio(id)
            // In the centered case the left edge of the frame limits the drag.
            let anchor = point(centered ? width : 100, 100)
            var drag = RegionDrag(at: grid.viewPoint(forSelectionPoint: anchor), geometry: grid)
            let pointer = grid.viewPoint(forSelectionPoint: point(centered ? 300 : 100 + width, 120))
            drag.update(to: pointer, moving: false, fromCenter: centered, ratio: ratio)
            let before = centered ? rect(0, 100 - height, width * 2, height * 2) : rect(100, 100, width, height)
            XCTAssertEqual(drag.region, before, id)
            let movedPoint = CGPoint(x: pointer.x + 5, y: pointer.y - 3)
            drag.update(to: movedPoint, moving: true, fromCenter: centered, ratio: ratio)
            let moved = rect(before.x + 5, before.y + 3, before.width, before.height)
            XCTAssertEqual(drag.region, moved, id)
            let warped = grid.viewPoint(forSelectionPoint: drag.corner)
            drag.rebasePointer(to: warped)
            drag.update(to: warped, moving: false, fromCenter: centered, ratio: ratio)
            XCTAssertEqual(drag.region, moved, id)
            drag.update(to: warped, moving: false, fromCenter: centered, ratio: ratio)
            XCTAssertEqual(drag.region, moved, id)
            drag.update(to: CGPoint(x: warped.x + 2, y: warped.y), moving: false, fromCenter: centered, ratio: ratio)
            XCTAssertNotEqual(drag.region, moved, id)
        }
    }

    func testLiveSamplerReprojectsAnInProgressDragWithoutMovingIt() throws {
        let frame = CGRect(x: 0, y: 0, width: 800, height: 600)
        let provisional = RegionMagnifierGeometry(screenFrame: frame, contentRect: frame, scale: 1)
        let resolved = RegionMagnifierGeometry(screenFrame: frame, contentRect: frame, scale: 2)
        let start = CGPoint(x: 200, y: 500), end = CGPoint(x: 450, y: 300)
        var drag = RegionDrag(at: start, geometry: provisional)
        drag.update(to: end, moving: false, fromCenter: false, ratio: nil)
        let before = provisional.viewRect(forSelectionRect: try XCTUnwrap(drag.region))
        drag.resolveGeometry(resolved, at: end)
        drag.update(to: end, moving: false, fromCenter: false, ratio: nil)
        let after = try XCTUnwrap(drag.region)
        XCTAssertEqual(after, rect(400, 200, 500, 400))
        XCTAssertEqual(resolved.viewRect(forSelectionRect: after), before)
        XCTAssertEqual(resolved.imageBoundary(forSelectionPoint: drag.corner), CGPoint(x: 900, y: 600))
        XCTAssertEqual(RegionDragGeometry.cornerPixel(of: after, at: drag.corner), point(899, 599))
        drag.update(to: CGPoint(x: 450.5, y: 300), moving: false, fromCenter: false, ratio: nil)
        XCTAssertEqual(drag.region, rect(400, 200, 501, 400))
    }

    func testLateScaleChangeKeepsTheMovedCornerOffsetAndFittedSize() {
        let frame = CGRect(x: 0, y: 0, width: 400, height: 400)
        let provisional = RegionMagnifierGeometry(screenFrame: frame, contentRect: frame, scale: 1)
        let resolved = RegionMagnifierGeometry(screenFrame: frame, contentRect: frame, scale: 2)
        var drag = RegionDrag(at: CGPoint(x: 100, y: 300), geometry: provisional)
        drag.update(to: CGPoint(x: 199, y: 280), moving: false, fromCenter: false, ratio: wide)
        let moved = CGPoint(x: 204, y: 277)
        drag.update(to: moved, moving: true, fromCenter: false, ratio: wide)
        drag.resolveGeometry(resolved, at: moved)
        XCTAssertEqual(drag.pointer, point(408, 246))
        XCTAssertEqual(drag.corner, point(408, 318))
        drag.update(to: moved, moving: false, fromCenter: false, ratio: wide)
        XCTAssertEqual(drag.region, rect(210, 206, 198, 112))
        drag.update(to: moved, moving: false, fromCenter: false, ratio: RegionDragGeometry.square)
        XCTAssertEqual(drag.region, rect(210, 206, 198, 198))
    }

    func testNearestCornerIsWhereTheRegionEnds() {
        // A square stops at y = 30 while the pointer is at y = 60.
        XCTAssertEqual(RegionDragGeometry.nearestCorner(of: rect(80, 10, 20, 20), to: point(98, 60)), point(100, 30))
        XCTAssertEqual(RegionDragGeometry.nearestCorner(of: rect(10, 20, 30, 40), to: point(10, 20)), point(10, 20))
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
