import MirrorCore
import XCTest

final class ReceiverRestartBudgetTests: XCTestCase {
    func testFastExitDoesNotRestartOrUseTheBudget() {
        var budget = ReceiverRestartBudget()
        XCTAssertFalse(budget.allowRestart(at: 5, receiverUptime: 5))
        for now in [15.0, 25, 35, 45, 55] {
            XCTAssertTrue(budget.allowRestart(at: now, receiverUptime: 10))
        }
        XCTAssertFalse(budget.allowRestart(at: 65, receiverUptime: 10))
    }

    func testRestartsExpireIndividuallyAfterTwoMinutes() {
        var budget = ReceiverRestartBudget()
        for now in [10.0, 20, 30, 40, 50] {
            XCTAssertTrue(budget.allowRestart(at: now, receiverUptime: 10))
        }
        XCTAssertFalse(budget.allowRestart(at: 129.9, receiverUptime: 10))
        XCTAssertTrue(budget.allowRestart(at: 130, receiverUptime: 10))
        XCTAssertFalse(budget.allowRestart(at: 136, receiverUptime: 6))
        XCTAssertTrue(budget.allowRestart(at: 140, receiverUptime: 10))
    }

    func testFreshStartClearsTheBudget() {
        var budget = ReceiverRestartBudget()
        for now in [10.0, 20, 30, 40, 50] {
            XCTAssertTrue(budget.allowRestart(at: now, receiverUptime: 10))
        }
        budget.reset()
        XCTAssertTrue(budget.allowRestart(at: 60, receiverUptime: 10))
    }
}
