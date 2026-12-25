import Dispatch

/// Owned by the UI thread. Slot numbers determine the ports and can outlive the Slot object.
/// A stop can involve both a receiver process and a UDP reader. Neither may need the UI thread
/// to finish, since the app waits for all of them at exit.
public final class ReceiverStops {
    private var stops: [Int: DispatchGroup] = [:]
    private let writers = DispatchGroup()
    private var cleanup: [() -> Void] = []
    private let waitLimit: DispatchTimeInterval

    public init(waitLimit: DispatchTimeInterval = .seconds(10)) {
        self.waitLimit = waitLimit
    }

    public func track(slot: Int, writesClients: Bool = false, _ work: @escaping () -> Void) {
        let group = stops[slot] ?? DispatchGroup()
        stops[slot] = group
        if writesClients { writers.enter() }
        DispatchQueue.global(qos: .userInitiated).async(group: group) { [writers] in
            work()
            if writesClients { writers.leave() }
        }
    }

    /// Bound one launch attempt on the main queue while keeping the stops tracked.
    public func whenReady(slot: Int, launch: @escaping () -> Void, onTimeout: @escaping () -> Void) {
        let deadline = DispatchTime.now() + waitLimit
        var callbacks: (launch: () -> Void, onTimeout: () -> Void)? = (launch, onTimeout)

        func checkReady() {
            guard let launch = callbacks?.launch else { return }
            // Recheck on delivery in case another restart or PIN change intervened.
            if let group = stops[slot], group.wait(timeout: .now()) == .timedOut {
                group.notify(queue: .main) { checkReady() }
            } else if !cleanup.isEmpty {
                // The cleanup notification is already queued ahead of this one.
                writers.notify(queue: .main) { checkReady() }
            } else {
                callbacks = nil
                launch()
            }
        }

        checkReady()
        if callbacks != nil {
            DispatchQueue.main.asyncAfter(deadline: deadline) {
                guard let onTimeout = callbacks?.onTimeout else { return }
                callbacks = nil
                onTimeout()
            }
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
