import Foundation

public func nextStageScene(in scenes: [SavedStageLayout], currentID: UUID?) -> SavedStageLayout? {
    guard let index = scenes.firstIndex(where: { $0.id == currentID }) else { return scenes.first }
    return scenes.dropFirst(index + 1).first
}

public enum StageReadiness: Equatable {
    public enum Reason: String, Equatable {
        case noPhone = "No phone"
        case slotRemoved = "Slot removed"
        case minimized = "Minimized"
        case notOpen = "Not open"
        case notChosen = "Not chosen"
        case noAccess = "No access"
        case notPluggedIn = "Not plugged in"
    }

    public struct Issue: Equatable {
        public let name: String
        public let reason: Reason
    }

    public enum Window: Equatable, Sendable {
        case notChosen, notOpen, minimized, drawn
    }

    public enum Source {
        case phone(slotExists: Bool, hasPicture: Bool)
        case window(hasAccess: Bool, Window)
        case camera(isConnected: Bool, hasAccess: Bool, hasFailed: Bool)

        public var issue: Reason? {
            switch self {
            case .phone(let slotExists, let hasPicture):
                if !slotExists { return .slotRemoved }
                return hasPicture ? nil : .noPhone
            case .window(let hasAccess, let window):
                guard hasAccess else { return .noAccess }
                switch window {
                case .notChosen: return .notChosen
                case .notOpen: return .notOpen
                case .minimized: return .minimized
                case .drawn: return nil
                }
            case .camera(let isConnected, let hasAccess, let hasFailed):
                if !isConnected { return .notPluggedIn }
                if !hasAccess { return .noAccess }
                return hasFailed ? .notPluggedIn : nil
            }
        }
    }

    case empty
    case ready
    case waiting([Issue])

    public static func summarize(
        scene: SavedStageLayout, currentID: UUID?, current: StageArrangement, facts: (StageItem) -> Source
    ) -> Self {
        let items = (scene.id == currentID ? current : scene.arrangement).items.filter { !$0.isHidden }
        guard !items.isEmpty else { return .empty }
        let issues = items.compactMap { item in facts(item).issue.map { Issue(name: item.displayName, reason: $0) } }
        return issues.isEmpty ? .ready : .waiting(issues)
    }
}

extension WindowMatcher {
    /// Give each open window to the remembered window it fits best.
    public static func matches(
        for keys: [String], memory: [String: RememberedWindow], candidates: [WindowCandidate]
    ) -> [(key: String, candidate: WindowCandidate)] {
        var pending = keys
        var free = candidates
        var matches: [(String, WindowCandidate)] = []
        while !pending.isEmpty, !free.isEmpty {
            var best: (key: String, match: WindowMatch)?
            for key in pending {
                guard let remembered = memory[key] else { continue }
                // A leftover window may be unrelated when we remember several from the same app.
                let onlyOne = memory.values.filter { $0.program.caseInsensitiveCompare(remembered.program) == .orderedSame }.count == 1
                if let match = match(remembered, in: free, allowOnlyWindow: onlyOne), match.score > (best?.match.score ?? -1) {
                    best = (key, match)
                }
            }
            guard let best else { break }
            free.removeAll { $0.id == best.match.candidate.id }
            pending.removeAll { $0 == best.key }
            matches.append((best.key, best.match.candidate))
        }
        return matches
    }
}
