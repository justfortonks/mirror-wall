import XCTest
@testable import MirrorCore

final class WindowMatcherTests: XCTestCase {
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
        ])
        XCTAssertEqual(found?.id, "2")
    }

    func testOtherAppsNeverMatch() {
        let memory = remember("com.apple.Notes", "Shopping")
        XCTAssertNil(WindowMatcher.find(memory, in: [open("1", "com.apple.Pages", "Shopping")]))
    }

    func testAppsAreComparedWithoutCase() {
        let memory = remember("com.Google.Chrome", "Maps")
        XCTAssertEqual(WindowMatcher.find(memory, in: [open("1", "com.google.chrome", "Maps")])?.id, "1")
    }

    func testCountsAndUnsavedMarksDontMakeADifferentWindow() {
        XCTAssertEqual(WindowMatcher.titleScore("Inbox - Mail", "(3) Inbox - Mail"), 95)
        XCTAssertEqual(WindowMatcher.titleScore("report.docx - Word", "*report.docx - Word"), 95)
        XCTAssertEqual(WindowMatcher.titleScore("Inbox - Mail", "inbox  -  mail"), 95)
        XCTAssertEqual(WindowMatcher.titleScore("Inbox - Mail", "Inbox - Mail"), 100)
    }

    func testTwoPagesInOneBrowserAreNotAlikeForSharingItsName() {
        XCTAssertEqual(WindowMatcher.titleScore("Gmail - Microsoft Edge", "Docs - Microsoft Edge"), 0)
        XCTAssertEqual(WindowMatcher.titleScore("Chat | John | Microsoft Teams", "Chat | Jane | Microsoft Teams"), 0)
    }

    func testSimilarTitlesNeedAnExplicitChoice() {
        let memory = remember("browser", "Quarterly Report")
        for title in ["Quarterly Report (Draft)", "Quarterly Report — Private", "Quarterly Expense Report"] {
            XCTAssertNil(WindowMatcher.find(memory, in: [open("1", "browser", title)]))
        }
    }

    func testLastUnmatchedBrowserWindowIsNotAutomaticallyShared() {
        let slides = open("1", "browser", "Team presentation")
        let messages = open("2", "browser", "Private messages")
        let dashboard = remember("browser", "Live dashboard")
        XCTAssertEqual(WindowMatcher.find(remember("browser", slides.title), in: [slides, messages])?.id, "1")
        // The first window is already in use. A retry sees just the unrelated one.
        XCTAssertNil(WindowMatcher.find(dashboard, in: [messages]))
        let returned = open("3", "browser", "Live dashboard")
        XCTAssertEqual(WindowMatcher.find(dashboard, in: [messages, returned])?.id, "3")
    }

    func testAnOlderTitleStillFindsTheWindow() {
        let memory = remember("com.google.Chrome", "Maps - Google Chrome", "Gmail - Google Chrome")
        let found = WindowMatcher.find(memory, in: [
            open("1", "com.google.Chrome", "News - Google Chrome"),
            open("2", "com.google.Chrome", "Gmail - Google Chrome"),
        ])
        XCTAssertEqual(found?.id, "2")
    }

    func testIdenticalTitlesNeedAnExplicitChoice() {
        let memory = remember("app", "Same")
        let found = WindowMatcher.find(memory, in: [open("front", "app", "Same"), open("back", "app", "Same")])
        XCTAssertNil(found)
    }

    func testANoMatchIsNil() {
        XCTAssertNil(WindowMatcher.find(remember("app", "One"), in: []))
        XCTAssertNil(WindowMatcher.find(remember("app", ""), in: [open("1", "app", ""), open("2", "app", "x")]))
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
