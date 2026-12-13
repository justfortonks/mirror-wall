import Foundation

// Finding a window again after Mirror Wall (or the app the window belongs to) has been closed and
// opened. A window's ID doesn't survive that, so what's kept is which app it belonged to and what
// its title said, and the new window that fits best is taken. The Windows app's WindowMatcher.cs,
// with the same rules.

/// What Mirror Wall remembers about a window on the Stage, to find it again at the next launch.
public struct RememberedWindow: Codable, Equatable, Sendable {
    /// The most titles kept for one window.
    public static let mostTitles = 4

    /// The app the window belongs to: its bundle ID ("com.apple.ScreenSharing"), or its name when
    /// macOS didn't give one. Compared without regard to case.
    public var program: String
    /// The app's name as people know it ("Screen Sharing"), for saying what's being looked for.
    public var programName: String?
    /// What the window's title has said, newest first. A browser window's changes with its tab.
    public var titles: [String]

    public init(program: String, programName: String? = nil, titles: [String] = []) {
        self.program = program
        self.programName = programName
        self.titles = titles
    }

    /// The same, with the window's title now at the front (when it isn't already).
    public func withTitle(_ title: String) -> RememberedWindow {
        let trimmed = title.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty, titles.first != trimmed else { return self }
        var copy = self
        copy.titles = Array(([trimmed] + titles.filter { $0 != trimmed }).prefix(Self.mostTitles))
        return copy
    }
}

/// A window that's open now, to be matched against what was remembered.
public struct WindowCandidate: Equatable, Sendable {
    /// Whatever the caller uses to tell it from the others (a window ID, say).
    public var id: String
    public var program: String
    public var title: String

    public init(id: String, program: String, title: String) {
        self.id = id
        self.program = program
        self.title = title
    }
}

/// A remembered title match, ranked by how recently the title was seen.
public struct WindowMatch: Equatable, Sendable {
    public var candidate: WindowCandidate
    public var score: Int
}

public enum WindowMatcher {
    /// An unmatched or ambiguous window stays off Stage until the person chooses it.
    public static func find(_ memory: RememberedWindow, in candidates: [WindowCandidate]) -> WindowCandidate? {
        match(memory, in: candidates)?.candidate
    }

    public static func match(_ memory: RememberedWindow, in candidates: [WindowCandidate]) -> WindowMatch? {
        var best: WindowMatch?
        var tied = false
        for candidate in candidates where candidate.program.caseInsensitiveCompare(memory.program) == .orderedSame {
            let rank = score(memory, title: candidate.title)
            guard rank > 0 else { continue }
            if rank > (best?.score ?? 0) {
                best = WindowMatch(candidate: candidate, score: rank)
                tied = false
            } else if rank == best?.score {
                tied = true
            }
        }
        return tied ? nil : best
    }

    /// How well a window's title says it's the remembered window, 0 to 100: the best of the
    /// remembered titles, the newest slightly ahead.
    public static func score(_ memory: RememberedWindow, title: String) -> Int {
        var best = 0
        for (index, remembered) in memory.titles.enumerated() {
            best = max(best, titleScore(remembered, title) - index)
        }
        return best
    }

    /// Ignore cosmetic changes only. Shared words can belong to a different document.
    public static func titleScore(_ remembered: String, _ current: String) -> Int {
        let rememberedTrimmed = remembered.trimmingCharacters(in: .whitespacesAndNewlines)
        let currentTrimmed = current.trimmingCharacters(in: .whitespacesAndNewlines)
        if rememberedTrimmed.caseInsensitiveCompare(currentTrimmed) == .orderedSame {
            return rememberedTrimmed.isEmpty ? 0 : 100
        }
        let a = normalize(remembered)
        let b = normalize(current)
        return !a.isEmpty && a == b ? 95 : 0
    }

    /// Lower case, without a leading count in brackets, unsaved marks or doubled spaces.
    public static func normalize(_ title: String) -> String {
        var text = title.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        if text.hasPrefix("("), let close = text.firstIndex(of: ")") {
            let position = text.distance(from: text.startIndex, to: close)
            let inside = text[text.index(after: text.startIndex)..<close]
            if position > 1, position <= 6, inside.allSatisfy({ $0.isASCII && $0.isNumber }) {
                text = String(text[text.index(after: close)...]).trimmingCharacters(in: .whitespaces)
            }
        }
        text = text.trimmingCharacters(in: CharacterSet(charactersIn: "*•● "))
        return text.split(whereSeparator: { $0.isWhitespace }).joined(separator: " ")
    }
}
