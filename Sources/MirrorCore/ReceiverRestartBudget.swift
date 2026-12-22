/// Allows up to five unexpected receiver restarts in a rolling two-minute window.
/// Call only for unexpected exits, with times from a steady clock.
public struct ReceiverRestartBudget {
    private var restarts: [Double] = []

    public init() {}

    public mutating func allowRestart(at now: Double, receiverUptime: Double) -> Bool {
        guard receiverUptime > 5 else { return false }
        restarts.removeAll { now - $0 >= 120 }
        guard restarts.count < 5 else { return false }
        restarts.append(now)
        return true
    }

    public mutating func reset() {
        restarts.removeAll()
    }
}
