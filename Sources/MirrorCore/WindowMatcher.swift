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

/// The window that fits, and how well (0 to 100; 0 for the app's only window taken without its
/// title fitting).
public struct WindowMatch: Equatable, Sendable {
    public var candidate: WindowCandidate
    public var score: Int
}

public enum WindowMatcher {
    /// The least a title's score can be for its window to be taken.
    public static let minimumScore = 30

    /// The picked window must be an exact or cosmetic title match from the remembered program
    /// before it can take over a saved scene's missing window.
    public static func isStrongMatch(_ memory: RememberedWindow, _ candidate: WindowCandidate) -> Bool {
        candidate.program.caseInsensitiveCompare(memory.program) == .orderedSame && score(memory, title: candidate.title) >= 95
    }

    /// A shared key is safe to reuse only when the pick is the sole strong match still open.
    public static func isOnlyStrongMatch(_ memory: RememberedWindow, picked: WindowCandidate, in candidates: [WindowCandidate]) -> Bool {
        guard isStrongMatch(memory, picked) else { return false }
        let matches = candidates.filter { isStrongMatch(memory, $0) }
        return matches.count == 1 && matches[0].id == picked.id
    }

    /// The open window that's most likely the remembered one, or nil if none is.
    /// `allowOnlyWindow`: take the app's one open window even when its title says something quite
    /// different (a browser window whose tab changed). The caller says no when more than one
    /// remembered window is looking for the same app.
    public static func find(_ memory: RememberedWindow, in candidates: [WindowCandidate], allowOnlyWindow: Bool) -> WindowCandidate? {
        match(memory, in: candidates, allowOnlyWindow: allowOnlyWindow)?.candidate
    }

    /// The same, with how well it fits, so several remembered windows looking at once can give each
    /// open window to the one it fits best.
    public static func match(_ memory: RememberedWindow, in candidates: [WindowCandidate], allowOnlyWindow: Bool) -> WindowMatch? {
        let same = candidates.filter { $0.program.caseInsensitiveCompare(memory.program) == .orderedSame }
        var best: WindowCandidate?
        var bestScore = 0
        for candidate in same {
            let candidateScore = score(memory, title: candidate.title)
            // The first of equals wins: callers list windows front to back.
            if candidateScore > bestScore {
                best = candidate
                bestScore = candidateScore
            }
        }
        if let best, bestScore >= minimumScore { return WindowMatch(candidate: best, score: bestScore) }
        if allowOnlyWindow, same.count == 1 { return WindowMatch(candidate: same[0], score: 0) }
        return nil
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

    /// How alike two titles are, 0 to 100. The same title is 100. The same but for case, a count of
    /// unread things before it ("(3) Inbox") or an unsaved mark is 95. One inside the other is 70.
    /// Otherwise it's the share of words they have, ignoring what both have (a browser's name at the
    /// end, say), so two pages in one browser aren't alike for being in it.
    public static func titleScore(_ remembered: String, _ current: String) -> Int {
        let rememberedTrimmed = remembered.trimmingCharacters(in: .whitespacesAndNewlines)
        let currentTrimmed = current.trimmingCharacters(in: .whitespacesAndNewlines)
        if rememberedTrimmed.caseInsensitiveCompare(currentTrimmed) == .orderedSame {
            return rememberedTrimmed.isEmpty ? 0 : 100
        }
        let a = normalize(remembered)
        let b = normalize(current)
        if a.isEmpty || b.isEmpty { return 0 }
        if a == b { return 95 }
        if min(a.count, b.count) >= 4, a.range(of: b) != nil || b.range(of: a) != nil { return 70 }

        var first = segments(a)
        var second = segments(b)
        var shared = 0
        while first.count > 1, second.count > 1, first.last == second.last {
            first.removeLast()
            second.removeLast()
            shared += 1
        }
        while first.count > 1, second.count > 1, first.first == second.first {
            first.removeFirst()
            second.removeFirst()
            shared += 1
        }
        let wordsA = words(first)
        let wordsB = words(second)
        if wordsA.isEmpty || wordsB.isEmpty { return 0 }
        let alike = Double(wordsA.intersection(wordsB).count) / Double(wordsA.union(wordsB).count)
        return Int(80 * alike) + min(shared, 3) * 5
    }

    private static let separators = [" - ", " – ", " — ", " | ", " · ", " • "]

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

    private static func segments(_ normalized: String) -> [String] {
        var text = normalized
        for separator in separators { text = text.replacingOccurrences(of: separator, with: "\u{1}") }
        return text.components(separatedBy: "\u{1}")
            .map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty }
    }

    /// The words (letters and digits together), leaving out numbers on their own.
    private static func words(_ segments: [String]) -> Set<String> {
        var found = Set<String>()
        var current = ""
        func finish() {
            if !current.isEmpty, !current.allSatisfy({ $0.isASCII && $0.isNumber }) { found.insert(current) }
            current = ""
        }
        for segment in segments {
            for letter in segment {
                if letter.isLetter || letter.isNumber { current.append(letter) } else { finish() }
            }
            finish()
        }
        return found
    }
}
