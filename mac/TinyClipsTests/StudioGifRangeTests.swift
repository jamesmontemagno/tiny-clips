import XCTest
@testable import TinyClips

final class StudioGifRangeTests: XCTestCase {
    func testAHighlightRangeBecomesTheGifRange() {
        XCTAssertEqual(StudioGifRange(2.5..<7), StudioGifRange(start: 2.5, end: 7))
    }

    func testClampedKeepsTheRangeInsideTheVideo() {
        XCTAssertEqual(StudioGifRange(start: -2, end: 80).clamped(to: 60), StudioGifRange(start: 0, end: 60))
        XCTAssertEqual(StudioGifRange(start: .infinity, end: 4).clamped(to: 60), StudioGifRange(start: 0, end: 4))
    }

    func testProblemNeedsTheEndAfterTheStart() {
        XCTAssertEqual(StudioGifRange(start: 4, end: 4).problem, "Set the end after the start.")
        XCTAssertEqual(StudioGifRange(start: 5, end: 4).problem, "Set the end after the start.")
        XCTAssertEqual(StudioGifRange(start: 5, end: 4).length, 0)
    }

    func testProblemAllowsThirtySecondsButNotMore() {
        XCTAssertNil(StudioGifRange(start: 0.1, end: 30.1).problem)
        XCTAssertNil(StudioGifRange(start: 10, end: 40).problem)
        XCTAssertEqual(StudioGifRange(start: 10, end: 40.1).problem, "Choose 30 seconds or less.")
    }
}