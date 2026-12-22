import XCTest
@testable import MirrorCore

final class WindowMatcherTests: XCTestCase {
    func testSharedKeyRequiresThePickedWindowToBeTheOnlyStrongMatch() {
        let memory = RememberedWindow(program: "app", titles: ["Inbox"])
        let picked = WindowCandidate(id: "1", program: "APP", title: "(3) Inbox")
        let otherProgram = WindowCandidate(id: "2", program: "other", title: "Inbox")
        let partial = WindowCandidate(id: "3", program: "app", title: "My Inbox")
        let duplicate = WindowCandidate(id: "4", program: "app", title: "(3) Inbox")

        XCTAssertTrue(WindowMatcher.isOnlyStrongMatch(memory, picked: picked, in: [picked, otherProgram, partial]))
        XCTAssertFalse(WindowMatcher.isOnlyStrongMatch(memory, picked: picked, in: [picked, duplicate]))
        XCTAssertFalse(WindowMatcher.isOnlyStrongMatch(memory, picked: picked, in: [duplicate]))
        XCTAssertFalse(WindowMatcher.isOnlyStrongMatch(memory, picked: picked, in: []))
        XCTAssertFalse(WindowMatcher.isOnlyStrongMatch(memory, picked: partial, in: [partial]))
        XCTAssertFalse(WindowMatcher.isOnlyStrongMatch(memory, picked: otherProgram, in: [otherProgram]))
    }

    private func remember(_ program: String, _ titles: String...) -> RememberedWindow {
        RememberedWindow(program: program, programName: program, titles: titles)
    }

    private func open(_ id: String, _ program: String, _ title: String) -> WindowCandidate {
        WindowCandidate(id: id, program: program, title: title)
    }

    func testTheSameTitleIsTheBestMatch() {
        let memory = remember("com.google.Chrome", "Inbox - me@example.com - Gmail - Google Chrome")
        let found = WindowMatcher.find(memory, in: [
            open("1", "com.google.Chrome", "Docs - Google Chrome"),
            open("2", "com.google.Chrome", "Inbox - me@example.com - Gmail - Google Chrome"),
        ], allowOnlyWindow: false)
        XCTAssertEqual(found?.id, "2")
    }

    func testOtherAppsNeverMatch() {
        let memory = remember("com.apple.Notes", "Shopping")
        XCTAssertNil(WindowMatcher.find(memory, in: [open("1", "com.apple.Pages", "Shopping")], allowOnlyWindow: true))
    }

    func testAppsAreComparedWithoutCase() {
        let memory = remember("com.Google.Chrome", "Maps")
        XCTAssertEqual(WindowMatcher.find(memory, in: [open("1", "com.google.chrome", "Maps")], allowOnlyWindow: false)?.id, "1")
    }

    func testCountsAndUnsavedMarksDontMakeADifferentWindow() {
        XCTAssertEqual(WindowMatcher.titleScore("Inbox - Mail", "(3) Inbox - Mail"), 95)
        XCTAssertEqual(WindowMatcher.titleScore("report.docx - Word", "*report.docx - Word"), 95)
        XCTAssertEqual(WindowMatcher.titleScore("Inbox - Mail", "inbox  -  mail"), 95)
        XCTAssertEqual(WindowMatcher.titleScore("Inbox - Mail", "Inbox - Mail"), 100)
    }

    func testTwoPagesInOneBrowserAreNotAlikeForSharingItsName() {
        XCTAssertLessThan(WindowMatcher.titleScore("Gmail - Microsoft Edge", "Docs - Microsoft Edge"), WindowMatcher.minimumScore)
        XCTAssertLessThan(WindowMatcher.titleScore("Chat | John | Microsoft Teams", "Chat | Jane | Microsoft Teams"), WindowMatcher.minimumScore)
    }

    func testAnEditedTitleStillMatchesByItsWords() {
        let score = WindowMatcher.titleScore("Quarterly Report - Google Docs - Google Chrome", "Quarterly Report (Draft) - Google Docs - Google Chrome")
        XCTAssertGreaterThanOrEqual(score, WindowMatcher.minimumScore)
        XCTAssertGreaterThanOrEqual(WindowMatcher.titleScore("Q4 Report - Google Docs - Google Chrome", "Quarterly Report - Google Docs - Google Chrome"), WindowMatcher.minimumScore)
    }

    func testOneTitleInsideAnotherIsALikelyMatch() {
        XCTAssertEqual(WindowMatcher.titleScore("Studio Mac", "Studio Mac — Screen Sharing"), 70)
    }

    func testABrowserWindowWhoseTabChangedIsTakenWhenItsTheOnlyOne() {
        let memory = remember("com.google.Chrome", "Gmail - Google Chrome")
        let only = [open("7", "com.google.Chrome", "Maps - Google Chrome")]
        XCTAssertEqual(WindowMatcher.find(memory, in: only, allowOnlyWindow: true)?.id, "7")
        // Not when the caller says another window is looking for the same app too.
        XCTAssertNil(WindowMatcher.find(memory, in: only, allowOnlyWindow: false))
        // And not when there's more than one to choose from and none fits.
        XCTAssertNil(WindowMatcher.find(memory, in: only + [open("8", "com.google.Chrome", "News - Google Chrome")], allowOnlyWindow: true))
    }

    func testAnOlderTitleStillFindsTheWindow() {
        let memory = remember("com.google.Chrome", "Maps - Google Chrome", "Gmail - Google Chrome")
        let found = WindowMatcher.find(memory, in: [
            open("1", "com.google.Chrome", "News - Google Chrome"),
            open("2", "com.google.Chrome", "Gmail - Google Chrome"),
        ], allowOnlyWindow: false)
        XCTAssertEqual(found?.id, "2")
    }

    func testListedFirstWinsATie() {
        let memory = remember("app", "Same")
        let found = WindowMatcher.find(memory, in: [open("front", "app", "Same"), open("back", "app", "Same")], allowOnlyWindow: false)
        XCTAssertEqual(found?.id, "front")
    }

    func testANoMatchIsNil() {
        XCTAssertNil(WindowMatcher.find(remember("app", "One"), in: [], allowOnlyWindow: true))
        XCTAssertNil(WindowMatcher.find(remember("app", ""), in: [open("1", "app", ""), open("2", "app", "x")], allowOnlyWindow: false))
    }

    func testTheWindowsTitleGoesToTheFrontOfWhatsRemembered() {
        let memory = remember("app", "A", "B")
        XCTAssertEqual(memory.withTitle("C").titles, ["C", "A", "B"])
        XCTAssertEqual(memory.withTitle("B").titles, ["B", "A"])
        XCTAssertEqual(memory.withTitle("A"), memory)
        XCTAssertEqual(memory.withTitle("   "), memory)
        XCTAssertEqual(remember("x", "1", "2", "3", "4").withTitle("5").titles, ["5", "1", "2", "3"])
    }

    func testWhatsRememberedSurvivesBeingSaved() throws {
        let memory = RememberedWindow(program: "com.google.Chrome", programName: "Google Chrome", titles: ["Gmail", "Maps"])
        let back = try JSONDecoder().decode(RememberedWindow.self, from: JSONEncoder().encode(memory))
        XCTAssertEqual(back, memory)
    }
}
