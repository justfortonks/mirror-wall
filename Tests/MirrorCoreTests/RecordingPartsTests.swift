import XCTest
import MirrorCore

final class RecordingPartsTests: XCTestCase {
    func testFirstRequestAfterVideoDoesNotSplitTheMovie() {
        var parts = RecordingParts()
        let earlyVideo = RecordingSource(name: "Slot", deviceID: "", session: 1)
        let identified = RecordingSource(name: "Demo", deviceID: "a", session: 1)
        XCTAssertEqual(parts.beginFile(for: earlyVideo), 1)
        XCTAssertFalse(parts.needsNewFile(for: identified))
    }

    func testFastHandoffStartsANewFileEvenWithTheSamePhoneName() {
        var parts = RecordingParts()
        let first = RecordingSource(name: "HC50", deviceID: "a", session: 1)
        let replacement = RecordingSource(name: "HC50", deviceID: "b", session: 2)
        XCTAssertEqual(parts.beginFile(for: first), 1)
        XCTAssertFalse(parts.needsNewFile(for: first))
        XCTAssertTrue(parts.needsNewFile(for: replacement))
        XCTAssertEqual(parts.beginFile(for: replacement), 1)
    }

    func testReconnectingTheSamePhoneSplitsTheMovieAndKeepsItsNumbering() {
        var parts = RecordingParts()
        let first = RecordingSource(name: "Demo", deviceID: "a", session: 1)
        let next = RecordingSource(name: "Demo", deviceID: "a", session: 2)
        XCTAssertEqual(parts.beginFile(for: first), 1)
        XCTAssertTrue(parts.needsNewFile(for: next))
        XCTAssertEqual(parts.beginFile(for: next), 2)
        XCTAssertFalse(parts.needsNewFile(for: next))
    }
}
