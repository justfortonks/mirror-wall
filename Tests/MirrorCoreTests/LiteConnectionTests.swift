import XCTest
@testable import MirrorCore

final class LiteConnectionTests: XCTestCase {
    func testStartsWithNoPictureUntilFirstDecodedFrame() {
        var connection = LiteConnection(at: 0)
        XCTAssertEqual(connection.receive(line: "Open connections: 1", at: 1), .none)
        XCTAssertEqual(connection.receive(line: "connection request from Sam (Work) (iPhone17,3) with deviceID = 00:11", at: 2), .none)
        XCTAssertEqual(connection.phoneName, "Sam (Work)")
        XCTAssertEqual(connection.phase, .connecting)
        XCTAssertEqual(connection.receive(line: "raop_rtp_mirror starting mirroring", at: 3), .none)
        XCTAssertTrue(connection.isMirroring)
        XCTAssertEqual(connection.phase, .connecting)
        XCTAssertFalse(connection.hasPicture)
        connection.receivedPicture(at: 4)
        XCTAssertEqual(connection.phase, .live)
        XCTAssertTrue(connection.hasPicture)
        XCTAssertEqual(connection.receive(line: "Open connections: 0", at: 5), .restart)
        XCTAssertEqual(connection.phase, .disconnected)
        XCTAssertFalse(connection.hasPicture)
        XCTAssertFalse(connection.isMirroring)
        XCTAssertNil(connection.phoneName)
    }

    func testPausedPictureAndResume() {
        var connection = LiteConnection(at: 0)
        connection.receivedPicture(at: 1)
        XCTAssertEqual(connection.receive(line: "video stream is stopping", at: 2), .none)
        XCTAssertEqual(connection.phase, .paused)
        XCTAssertTrue(connection.hasPicture)
        XCTAssertTrue(connection.isMirroring)
        connection.receivedPicture(at: 3)
        XCTAssertEqual(connection.phase, .paused)
        XCTAssertEqual(connection.receive(line: "video renderer resumed", at: 4), .none)
        XCTAssertEqual(connection.phase, .live)
        XCTAssertEqual(connection.receive(line: "video stream is stopping", at: 5), .none)
        connection.receivedPicture(at: 9)
        XCTAssertEqual(connection.phase, .live)
    }

    func testStillScreenKeepsItsPictureWhenFeedbackContinues() {
        var connection = LiteConnection(at: 0)
        connection.receivedPicture(at: 1)
        XCTAssertEqual(connection.receive(line: "video stream is stopping", at: 2), .none)
        XCTAssertEqual(connection.receive(line: "POST /feedback", at: 72), .none)
        XCTAssertEqual(connection.checkSilence(at: 77), .none)
        XCTAssertEqual(connection.phase, .paused)
        XCTAssertEqual(connection.checkSilence(at: 77.1), .none)
        XCTAssertEqual(connection.phase, .live)
        XCTAssertTrue(connection.hasPicture)
    }

    func testWatchdogUsesBothHeartbeatAndPictureActivity() {
        var connection = LiteConnection(at: 0)
        connection.receivedPicture(at: 1)
        XCTAssertEqual(connection.receive(line: "POST /feedback", at: 8), .none)
        connection.receivedPicture(at: 10)
        XCTAssertEqual(connection.checkSilence(at: 20), .none)
        XCTAssertEqual(connection.checkSilence(at: 20.1), .restart)
        XCTAssertEqual(connection.phase, .disconnected)
        XCTAssertEqual(connection.checkSilence(at: 40), .none)
    }

    func testNetworkHintStartsAfterThirtySecondsWithoutAnAttempt() {
        var connection = LiteConnection(at: 25)
        XCTAssertFalse(connection.showsNetworkHint(at: 54.9))
        XCTAssertTrue(connection.showsNetworkHint(at: 55))
        XCTAssertEqual(connection.receive(line: "Remote: 192.168.1.2", at: 55), .none)
        XCTAssertFalse(connection.showsNetworkHint(at: 85))
        XCTAssertEqual(connection.receive(line: "Client authentication failure", at: 86), .authenticationFailed)
        XCTAssertEqual(connection.receive(line: "Client Authentication Failure (client proof not validated)", at: 87), .authenticationFailed)
        XCTAssertEqual(connection.receive(line: "*** authentication failure: count = 2", at: 87), .none)
        XCTAssertEqual(connection.receive(line: "Open connections: 0", at: 88), .none)
        connection.prepareForPINRotation(at: 89)
        XCTAssertEqual(connection.phase, .waiting)
        XCTAssertFalse(connection.showsNetworkHint(at: 120))
        connection.receivedPicture(at: 90)
        XCTAssertFalse(connection.showsNetworkHint(at: 91))
        XCTAssertEqual(connection.receive(line: "lost connection with client", at: 94), .restart)
        XCTAssertFalse(connection.showsNetworkHint(at: 123.9))
        XCTAssertTrue(connection.showsNetworkHint(at: 124))
    }

    func testEarlyExitFailsAndLaterExitRestarts() {
        var connection = LiteConnection(at: 0)
        XCTAssertEqual(connection.receiverExited(status: 1, after: 5, at: 5), .none)
        XCTAssertEqual(connection.phase, .failed("The receiver stopped (exit status 1)."))
        XCTAssertFalse(connection.showsNetworkHint(at: 60))

        connection = LiteConnection(at: 0)
        XCTAssertEqual(connection.receiverExited(status: 1, after: 6, at: 6), .restart)
        XCTAssertEqual(connection.phase, .waiting)
        connection.receivedPicture(at: 8)
        XCTAssertEqual(connection.receiverExited(status: 2, after: 9, at: 9), .restart)
        XCTAssertEqual(connection.phase, .disconnected)
        XCTAssertFalse(connection.hasPicture)
    }
}
