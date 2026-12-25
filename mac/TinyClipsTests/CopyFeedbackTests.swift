import XCTest
@testable import TinyClips

final class CopyFeedbackTests: XCTestCase {
    func testOnlyTheLatestConfirmationCanExpire() {
        var state = CopyConfirmationState<String>()
        let first = state.show("clip")
        let second = state.show("link")

        state.expire(first)
        XCTAssertEqual(state.value, "link", "An older timer must not hide a newer confirmation")

        state.expire(second)
        XCTAssertNil(state.value)
    }

    func testRepeatingTheSameCopyRestartsTheConfirmation() {
        var state = CopyConfirmationState<String>()
        let first = state.show("clip")
        let second = state.show("clip")

        state.expire(first)
        XCTAssertEqual(state.value, "clip")

        state.expire(second)
        XCTAssertNil(state.value)
    }
}
