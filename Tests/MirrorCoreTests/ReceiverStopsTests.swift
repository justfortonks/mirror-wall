import MirrorCore
import XCTest

final class ReceiverStopsTests: XCTestCase {
    func testReusedSlotWaitsForBothProcessAndSocketButOtherSlotsCanStart() {
        let stops = ReceiverStops()
        let process = DispatchSemaphore(value: 0)
        let socket = DispatchSemaphore(value: 0)
        stops.track(slot: 1) { process.wait() }
        stops.track(slot: 1) { socket.wait() }
        let launched = expectation(description: "replacement")
        var starts: [Int] = []
        stops.whenReady(slot: 1) {
            starts.append(1)
            launched.fulfill()
        }
        stops.whenReady(slot: 2) { starts.append(2) }
        XCTAssertEqual(starts, [2])
        process.signal()
        socket.signal()
        wait(for: [launched], timeout: 2)
        XCTAssertEqual(starts, [2, 1])
    }

    func testPairingCleanupPrecedesLaunchEvenForAnAlreadyStoppedSlot() {
        let stops = ReceiverStops()
        let writer = DispatchSemaphore(value: 0)
        stops.track(slot: 1, writesClients: true) { writer.wait() }
        let launched = expectation(description: "replacement")
        var cleared = false
        stops.beforeRelaunch { cleared = true }
        stops.whenReady(slot: 2) {
            XCTAssertTrue(cleared)
            launched.fulfill()
        }
        XCTAssertFalse(cleared)
        writer.signal()
        wait(for: [launched], timeout: 2)
    }

    func testQuitTimeoutLeavesPairingCleanupPendingUntilWriterExits() {
        let stops = ReceiverStops()
        let writer = DispatchSemaphore(value: 0)
        stops.track(slot: 1, writesClients: true) { _ = writer.wait(timeout: .now() + 2) }
        var cleared = false
        stops.beforeRelaunch { cleared = true }
        stops.waitForAll(timeout: .seconds(0))
        XCTAssertFalse(cleared)
        writer.signal()
        stops.waitForAll()
        XCTAssertTrue(cleared)
    }

    func testQuitFinishesCleanupWithoutPumpingTheMainQueue() {
        let stops = ReceiverStops()
        let writer = DispatchSemaphore(value: 0)
        stops.track(slot: 1, writesClients: true) { writer.wait() }
        var cleared = false
        stops.beforeRelaunch { cleared = true }
        writer.signal()
        stops.waitForAll()
        XCTAssertTrue(cleared)
    }
}
