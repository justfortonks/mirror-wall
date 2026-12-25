import Foundation

/// Tracks Lite's single slot from receiver events and Cast messages.
public struct LiteConnection {
    public enum Phase: Equatable {
        case waiting, connecting, live, paused, disconnected
        case failed(String)
    }

    public enum Action: Equatable {
        case none, restart, authenticationFailed
    }

    public static let silenceLimit: TimeInterval = 10
    public static let stillScreenLimit: TimeInterval = 75
    public static let startupLimit: TimeInterval = 5
    public static let networkHintDelay: TimeInterval = 30

    public private(set) var phase: Phase = .waiting
    public private(set) var phoneName: String?
    public private(set) var hasPicture = false
    public private(set) var isMirroring = false
    public private(set) var isCasting = false
    private var attemptedConnection = false
    private var waitingSince: TimeInterval
    private var lastActivity: TimeInterval?
    private var pausedAt: TimeInterval?
    private var castPing: UInt64?
    private var answeredCastPing = false

    /// Times are seconds from a steady clock, such as system uptime.
    public init(at now: TimeInterval, disconnected: Bool = false) {
        phase = disconnected ? .disconnected : .waiting
        waitingSince = now
    }

    public func showsNetworkHint(at now: TimeInterval) -> Bool {
        (phase == .waiting || phase == .disconnected)
            && !attemptedConnection && now - waitingSince >= Self.networkHintDelay
    }

    public mutating func receive(line: String, at now: TimeInterval) -> Action {
        if let event = UxPlayEvent(line: line) {
            return apply(event, at: now)
        }
        if line.range(of: "Client authentication failure", options: .caseInsensitive) != nil {
            attemptedConnection = true
            return .authenticationFailed
        }
        return .none
    }

    public var hasPhone: Bool {
        phase == .connecting || phase == .live || phase == .paused
    }

    /// An Android hello counts as a connection attempt. The slot stays free until proof succeeds.
    public mutating func castAttempted() {
        attemptedConnection = true
    }

    public mutating func castConnected(name: String, at now: TimeInterval) {
        isCasting = true
        attemptedConnection = true
        phoneName = name
        lastActivity = now
        phase = .connecting
    }

    public mutating func castHeartbeat(ping: UInt64, at now: TimeInterval) {
        castPing = ping
        lastActivity = now
    }

    public mutating func castPong(_ ping: UInt64, at now: TimeInterval) {
        guard ping == castPing else { return }
        answeredCastPing = true
        lastActivity = now
    }

    public mutating func castPaused(_ paused: Bool) {
        phase = paused ? .paused : (hasPicture ? .live : .connecting)
    }

    public mutating func castDisconnected(at now: TimeInterval) {
        if isCasting { _ = disconnect(at: now) }
    }

    private mutating func apply(_ event: UxPlayEvent, at now: TimeInterval) -> Action {
        switch event {
        case .clientConnecting(let name, _, _):
            attemptedConnection = true
            phoneName = name
            lastActivity = now
            if !hasPicture && phase != .paused { phase = .connecting }
        case .streamStarted:
            attemptedConnection = true
            isMirroring = true
            lastActivity = now
            pausedAt = nil
            phase = hasPicture ? .live : .connecting
        case .streamPaused:
            guard hasPhone else { return .none }
            if phase != .paused { pausedAt = now }
            phase = .paused
        case .heartbeat:
            if hasPhone { lastActivity = now }
        case .remoteAddress:
            attemptedConnection = true
        case .openConnections(let count) where count > 0:
            attemptedConnection = true
        case .openConnections(0), .lostConnection:
            if hasPhone { return disconnect(at: now) }
        default:
            break
        }
        return .none
    }

    /// The first decoded picture changes Connecting to Live. Give the last few lock-screen
    /// pictures a moment to arrive before letting video alone resume a paused stream.
    public mutating func receivedPicture(at now: TimeInterval) {
        attemptedConnection = true
        hasPicture = true
        isMirroring = true
        lastActivity = max(lastActivity ?? now, now)
        if phase != .paused || (!isCasting && pausedAt.map({ now - $0 > 3 }) == true) {
            phase = .live
            pausedAt = nil
        }
    }

    public mutating func checkSilence(at now: TimeInterval) -> Action {
        guard hasPhone, let lastActivity, !isCasting || answeredCastPing else { return .none }
        if now - lastActivity > Self.silenceLimit { return disconnect(at: now) }
        if phase == .paused, hasPicture, let pausedAt, now - pausedAt > Self.stillScreenLimit {
            phase = .live
            self.pausedAt = nil
        }
        return .none
    }

    public mutating func receiverExited(status: Int32, after runtime: TimeInterval, at now: TimeInterval) -> Action {
        if runtime <= Self.startupLimit {
            fail("The receiver stopped (exit status \(status)).")
            return .none
        }
        if hasPhone || phase == .disconnected { return disconnect(at: now) }
        return .restart
    }

    /// A password failure already counts as an attempt, even when rotation relaunches uxplay.
    public mutating func prepareForPINRotation(at now: TimeInterval) {
        if hasPhone { self = Self(at: now) }
        attemptedConnection = true
    }

    public mutating func fail(_ reason: String) {
        phase = .failed(reason)
        hasPicture = false
        isMirroring = false
        isCasting = false
        phoneName = nil
    }

    private mutating func disconnect(at now: TimeInterval) -> Action {
        self = Self(at: now, disconnected: true)
        return .restart
    }
}
