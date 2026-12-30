import XCTest
@testable import MirrorCore

final class StageReadinessTests: XCTestCase {
    func testNextSceneUsesSceneOrderWithoutWrapping() {
        let first = SavedStageLayout(name: "First", arrangement: StageArrangement())
        let second = SavedStageLayout(name: "Second", arrangement: StageArrangement())
        let third = SavedStageLayout(name: "Third", arrangement: StageArrangement())
        let scenes = [first, second, third]

        XCTAssertEqual(nextStageScene(in: scenes, currentID: nil), first)
        XCTAssertEqual(nextStageScene(in: scenes, currentID: UUID()), first)
        XCTAssertEqual(nextStageScene(in: scenes, currentID: first.id), second)
        XCTAssertEqual(nextStageScene(in: [third, first, second], currentID: third.id), first)
        XCTAssertNil(nextStageScene(in: scenes, currentID: third.id))
        XCTAssertNil(nextStageScene(in: [], currentID: nil))
    }

    func testReadinessUsesLiveArrangementForCurrentSceneAndIgnoresHiddenItems() {
        let phone = StageItem(kind: .phone, key: "1", label: "Slot 1", name: "Demo phone")
        let hidden = StageItem(kind: .window, key: "mail", label: "Mail", hidden: true)
        let saved = SavedStageLayout(name: "Saved", arrangement: StageArrangement(items: [phone]), locked: true)
        let live = StageArrangement(items: [hidden])

        XCTAssertEqual(StageReadiness.summarize(scene: saved, currentID: saved.id, current: live) { _ in
            XCTFail("Hidden items should not be checked")
            return .window(hasAccess: true, .drawn)
        }, .empty)
        XCTAssertEqual(StageReadiness.summarize(scene: saved, currentID: nil, current: live) { item in
            XCTAssertEqual(item, phone)
            return .phone(slotExists: true, hasPicture: false)
        }, .waiting([.init(name: "Demo phone", reason: .noPhone)]))
    }

    func testReadinessReportsIssuesInSourceOrderAndReadyWhenTheyClear() {
        let scene = SavedStageLayout(name: "Demo", arrangement: StageArrangement(items: [
            StageItem(kind: .window, key: "window", label: "Window"),
            StageItem(kind: .phone, key: "1", label: "Phone"),
            StageItem(kind: .camera, key: "camera", label: "Camera")
        ]))
        func summary(ready: Bool) -> StageReadiness {
            StageReadiness.summarize(scene: scene, currentID: nil, current: StageArrangement()) { item in
                switch item.kind {
                case .window: return .window(hasAccess: true, ready ? .drawn : .minimized)
                case .phone: return .phone(slotExists: true, hasPicture: true)
                case .camera: return .camera(isConnected: true, hasAccess: ready, hasFailed: false)
                }
            }
        }

        XCTAssertEqual(summary(ready: false), .waiting([
            .init(name: "Window", reason: .minimized), .init(name: "Camera", reason: .noAccess)
        ]))
        XCTAssertEqual(summary(ready: true), .ready)
    }

    func testSourceReasons() {
        let cases: [(StageReadiness.Source, StageReadiness.Reason?)] = [
            (.phone(slotExists: false, hasPicture: false), .slotRemoved),
            (.phone(slotExists: true, hasPicture: false), .noPhone),
            (.phone(slotExists: true, hasPicture: true), nil),
            (.window(hasAccess: true, .notChosen), .notChosen),
            (.window(hasAccess: true, .notOpen), .notOpen),
            (.window(hasAccess: true, .minimized), .minimized),
            (.window(hasAccess: true, .drawn), nil),
            (.window(hasAccess: false, .drawn), .noAccess),
            (.camera(isConnected: false, hasAccess: true, hasFailed: false), .notPluggedIn),
            (.camera(isConnected: true, hasAccess: false, hasFailed: false), .noAccess),
            (.camera(isConnected: true, hasAccess: true, hasFailed: true), .notPluggedIn),
            (.camera(isConnected: true, hasAccess: true, hasFailed: false), nil)
        ]
        for (source, reason) in cases {
            XCTAssertEqual(source.issue, reason, "\(source)")
        }
    }

    func testRememberedWindowLookupUsesBestMatchWithoutReusingAWindow() {
        let memory: [String: RememberedWindow] = [
            "short": .init(program: "Notes", titles: ["Demo"]),
            "exact": .init(program: "Notes", titles: ["Demo Notes"])
        ]
        let candidates: [WindowCandidate] = [
            .init(id: "1", program: "Notes", title: "Demo Notes"),
            .init(id: "2", program: "Notes", title: "Groceries")
        ]

        let matches = WindowMatcher.matches(for: ["short", "exact"], memory: memory, candidates: candidates)
        XCTAssertEqual(matches.map(\.key), ["exact"])
        XCTAssertEqual(matches.map(\.candidate), [candidates[0]])
    }
}
