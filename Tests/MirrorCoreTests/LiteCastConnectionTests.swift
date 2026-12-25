import XCTest
@testable import MirrorCore

final class LiteCastConnectionTests: XCTestCase {
    func testCastPauseLastsUntilResumeIncludingAfterMorePictures() {
        var connection = LiteConnection(at: 0)
        connection.castConnected(name: "Android", at: 1)
        XCTAssertEqual(connection.phase, .connecting)
        XCTAssertEqual(connection.phoneName, "Android")
        connection.castPaused(true)
        connection.receivedPicture(at: 2)
        connection.receivedPicture(at: 80)
        XCTAssertEqual(connection.phase, .paused)
        XCTAssertTrue(connection.hasPicture)

        connection.castPaused(false)
        XCTAssertEqual(connection.phase, .live)
        connection.castDisconnected(at: 81)
        XCTAssertEqual(connection.phase, .disconnected)
        XCTAssertNil(connection.phoneName)
        XCTAssertFalse(connection.hasPicture)
    }

    func testCastSilenceRequiresAnAnsweredPingAndUsesTenSecondsOfInactivity() {
        var connection = LiteConnection(at: 0)
        connection.castConnected(name: "Android", at: 1)
        connection.castHeartbeat(ping: 1, at: 2)
        connection.castPong(0, at: 3)
        XCTAssertEqual(connection.checkSilence(at: 40), .none)

        connection.castHeartbeat(ping: 2, at: 41)
        connection.castPong(2, at: 42)
        connection.castHeartbeat(ping: 3, at: 45)
        XCTAssertEqual(connection.checkSilence(at: 55), .none)
        XCTAssertEqual(connection.checkSilence(at: 55.1), .restart)
        XCTAssertEqual(connection.phase, .disconnected)
        XCTAssertFalse(connection.isCasting)
    }

    func testCastAttemptDismissesNetworkHintWithoutTakingSlot() {
        var connection = LiteConnection(at: 0)
        XCTAssertTrue(connection.showsNetworkHint(at: 30))
        connection.castAttempted()
        XCTAssertFalse(connection.hasPhone)
        XCTAssertFalse(connection.showsNetworkHint(at: 31))
        connection.castConnected(name: "Android", at: 32)
        connection.castDisconnected(at: 33)
        XCTAssertTrue(connection.showsNetworkHint(at: 63))
    }
}
