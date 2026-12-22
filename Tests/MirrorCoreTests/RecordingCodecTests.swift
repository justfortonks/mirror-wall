import XCTest
import MirrorCore

final class RecordingCodecTests: XCTestCase {
    func testEarlyHEVCFailureFallsBackToH264() {
        var codec = RecordingCodec()
        XCTAssertTrue(codec.useHEVC)
        codec.fileFailed(hevc: true, pictures: RecordingCodec.startedPictures - 1)
        XCTAssertFalse(codec.useHEVC)
    }

    func testEarlyH264FailureTriesHEVCAgain() {
        var codec = RecordingCodec()
        codec.fileFailed(hevc: true, pictures: 0)
        codec.fileFailed(hevc: false, pictures: 0)
        XCTAssertTrue(codec.useHEVC)
    }

    func testFailureAfterStartingKeepsTheCurrentPreference() {
        var codec = RecordingCodec()
        XCTAssertEqual(RecordingCodec.startedPictures, 30)
        codec.fileFailed(hevc: true, pictures: 30)
        XCTAssertTrue(codec.useHEVC)
        codec.fileFailed(hevc: true, pictures: 0)
        codec.fileFailed(hevc: false, pictures: 31)
        XCTAssertFalse(codec.useHEVC)
    }
}
