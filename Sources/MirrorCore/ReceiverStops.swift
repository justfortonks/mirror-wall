import Dispatch

/// Owned by the UI thread. Slot numbers determine the ports and can outlive the Slot object.
/// A stop can involve both a receiver process and a UDP reader. Neither may need the UI thread
/// to finish, since the app waits for all of them at exit.
public final class ReceiverStops {
    private var stops: [Int: DispatchGroup] = [:]
    private let writers = DispatchGroup()
    private var cleanup: [() -> Void] = []

    public init() {}

    public func track(slot: Int, writesClients: Bool = false, _ work: @escaping () -> Void) {
        let group = stops[slot] ?? DispatchGroup()
        stops[slot] = group
        if writesClients { writers.enter() }
        DispatchQueue.global(qos: .userInitiated).async(group: group) { [writers] in
            work()
            if writesClients { writers.leave() }
        }
    }

    /// Recheck on delivery. A second restart or PIN change may have intervened.
    public func whenReady(slot: Int, _ launch: @escaping () -> Void) {
        if let group = stops[slot], group.wait(timeout: .now()) == .timedOut {
            group.notify(queue: .main) { self.whenReady(slot: slot, launch) }
        } else if !cleanup.isEmpty {
            // The cleanup notification is already queued ahead of this one.
            writers.notify(queue: .main) { self.whenReady(slot: slot, launch) }
        } else {
            launch()
        }
    }

    /// Pairing lists must be cleared after the last write and before any replacement starts.
    public func beforeRelaunch(_ action: @escaping () -> Void) {
        cleanup.append(action)
        if cleanup.count == 1 { finishCleanup() }
    }

    private func finishCleanup() {
        guard !cleanup.isEmpty else { return }
        guard writers.wait(timeout: .now()) == .success else {
            writers.notify(queue: .main) { self.finishCleanup() }
            return
        }
        let actions = cleanup
        cleanup.removeAll()
        actions.forEach { $0() }
    }

    /// One deadline across all slots, leaving quit free to finish recordings.
    public func waitForAll(timeout: DispatchTimeInterval = .seconds(10)) {
        let deadline = DispatchTime.now() + timeout
        for group in stops.values {
            if group.wait(timeout: deadline) == .timedOut { break }
        }
        finishCleanup()
    }
}
