import XCTest
@testable import MirrorCore

final class LiteReceiverTests: XCTestCase {
    func testReceiverNameUsesWholeCharactersAndFitsFiftyBytes() {
        XCTAssertEqual(LiteReceiver.name(for: ""), "Mirror Wall - Computer")
        XCTAssertEqual(LiteReceiver.name(for: "MacBook Air"), "Mirror Wall - MacBook Air")
        let ascii = String(repeating: "x", count: 36)
        XCTAssertEqual(LiteReceiver.name(for: ascii + "y").utf8.count, 50)

        let composed = "👩🏽‍💻"
        let preceding = String(repeating: "a", count: 36 - composed.utf8.count)
        XCTAssertEqual(LiteReceiver.name(for: preceding + composed + "x"), "Mirror Wall - " + preceding + composed)
        XCTAssertEqual(LiteReceiver.name(for: preceding + "x" + composed), "Mirror Wall - " + preceding + "x")
    }

    func testPINFormattingAndGeneration() {
        XCTAssertEqual(LiteReceiver.formatPIN(0), "0000")
        XCTAssertEqual(LiteReceiver.formatPIN(7), "0007")
        XCTAssertEqual(LiteReceiver.formatPIN(9999), "9999")
        for previous in ["0000", "0234", "9999"] {
            for _ in 0..<20 {
                let pin = LiteReceiver.makePIN(excluding: previous)
                XCTAssertEqual(pin.utf8.count, 4)
                XCTAssertTrue(pin.utf8.allSatisfy { (48...57).contains($0) })
                XCTAssertNotEqual(pin, previous)
            }
        }
    }

    func testRotatesOnFifthFailureWhileIdleAndKeepsTheSameDeviceID() {
        var receiver = LiteReceiver(computerName: "Mac")
        let initialPIN = receiver.pin
        let deviceID = receiver.deviceID
        for attempt in 1...4 {
            XCTAssertFalse(receiver.authenticationFailed(isMirroring: false))
            XCTAssertEqual(receiver.failedAttempts, attempt)
            XCTAssertEqual(receiver.pin, initialPIN)
        }
        for _ in 0..<5 {
            XCTAssertFalse(receiver.authenticationFailed(isMirroring: true))
            XCTAssertEqual(receiver.failedAttempts, 4)
            XCTAssertEqual(receiver.pin, initialPIN)
        }
        XCTAssertTrue(receiver.authenticationFailed(isMirroring: false))
        XCTAssertEqual(receiver.failedAttempts, 0)
        XCTAssertNotEqual(receiver.pin, initialPIN)
        XCTAssertEqual(receiver.deviceID, deviceID)
        XCTAssertFalse(receiver.authenticationFailed(isMirroring: false))
        XCTAssertEqual(receiver.failedAttempts, 1)
    }

    func testArgumentsRequireDigestPasswordAndForwardOnlyLocalVideo() throws {
        let receiver = LiteReceiver(computerName: "Mac")
        let args = receiver.arguments(basePort: 8330, rtpPort: 52110)
        let address = receiver.deviceID.split(separator: ":").compactMap { UInt8($0, radix: 16) }
        XCTAssertEqual(address.count, 6)
        XCTAssertEqual(try XCTUnwrap(address.first) & 0x03, 0x02)
        XCTAssertEqual(Array(LiteReceiver.airPlayBasePorts), [8310, 8320, 8330, 8340, 8350, 8360, 8370, 8380, 8390])
        XCTAssertTrue(args.contains("-pw"))
        XCTAssertFalse(args.contains("-pin"))
        XCTAssertEqual(args, [
            "-n", "Mirror Wall - Mac", "-nh", "-p", "8330", "-m", receiver.deviceID,
            "-vsync", "no", "-as", "0", "-d", "1", "-fps", "30", "-nc", "no", "-pw", receiver.pin,
            "-vrtp", "config-interval=1 ! udpsink sync=false host=127.0.0.1 port=52110",
        ])
    }
}
