import Foundation
import MirrorCore
import XCTest

final class BetaNotesTests: XCTestCase {
    func testWrappedBulletsIgnoreIntroAndStopAtBlankLines() {
        let markdown = """
        # Beta notes
        Publisher instructions.

        - Try this,
          then check the result.
        - Try that.

        Ignore this paragraph.
        - Try one more thing.
        """
        XCTAssertEqual(BetaNotes.parse(markdown).items, [
            "Try this, then check the result.", "Try that.", "Try one more thing.",
        ])
    }

    func testCRLFAndBoldMarkers() {
        let markdown = "Intro\r\n- Open **Presenter View**\r\n  and check **NEXT**.\r\n\r\nIgnore this.\r\n- **Done**.\r\n"
        let notes = BetaNotes.parse(markdown)
        XCTAssertEqual(notes.items, ["Open Presenter View and check NEXT.", "Done."])
        XCTAssertEqual(notes.text, "Open Presenter View and check NEXT.\nDone.")
    }

    func testNoBulletsAndEmptyBullets() {
        XCTAssertTrue(BetaNotes.parse("# Beta notes\nJust instructions.").items.isEmpty)
        XCTAssertTrue(BetaNotes.parse("- \n\n- **\n").items.isEmpty)
    }

    func testShouldShowOnlyNewListsOnBeta() {
        let notes = BetaNotes.parse("- Try this.\n- Try that.")
        XCTAssertFalse(notes.shouldShow(isBeta: false, lastShown: nil))
        XCTAssertFalse(BetaNotes.parse("").shouldShow(isBeta: true, lastShown: nil))
        XCTAssertFalse(notes.shouldShow(isBeta: true, lastShown: "Try this.\nTry that."))
        XCTAssertTrue(notes.shouldShow(isBeta: true, lastShown: nil))
        XCTAssertTrue(notes.shouldShow(isBeta: true, lastShown: "Try this.\nTry something else."))
    }

    func testRepositoryNotesExcludePublisherInstructions() throws {
        let url = URL(fileURLWithPath: #filePath).deletingLastPathComponent().appendingPathComponent("../../BETA_NOTES.md")
        let markdown = try String(contentsOf: url, encoding: .utf8)
        let firstBullet = markdown.range(of: #"(?m)^[\p{Zs}\t]*- "#, options: .regularExpression)
        let list = String(markdown[(firstBullet?.lowerBound ?? markdown.endIndex)...])
        XCTAssertEqual(BetaNotes.parse(markdown).items, BetaNotes.parse(list).items)
    }
}
