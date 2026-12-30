import Foundation

public struct BetaNotes {
    public let items: [String]

    public var text: String { items.joined(separator: "\n") }

    public func shouldShow(isBeta: Bool, lastShown: String?) -> Bool {
        // Remember the list so a beta that reuses old notes doesn't show them as new.
        guard isBeta, !items.isEmpty else { return false }
        guard let lastShown else { return true }
        return !text.utf8.elementsEqual(lastShown.utf8)
    }

    public static func parse(_ markdown: String) -> BetaNotes {
        var items: [String] = []
        var bullet: [String]?

        func finishBullet() {
            if let bullet, !bullet.isEmpty { items.append(bullet.joined(separator: " ")) }
        }

        let lines = markdown.replacingOccurrences(of: "\r\n", with: "\n")
            .replacingOccurrences(of: "\r", with: "\n")
            .components(separatedBy: "\n")
        for line in lines {
            var content = line.drop(while: \.isWhitespace)
            if content.hasPrefix("- ") {
                finishBullet()
                bullet = []
                content = content.dropFirst(2)
            } else if content.isEmpty {
                finishBullet()
                bullet = nil
            }
            let text = content.replacingOccurrences(of: "**", with: "")
                .trimmingCharacters(in: .whitespacesAndNewlines)
            if !text.isEmpty { bullet?.append(text) }
        }
        finishBullet()
        return BetaNotes(items: items)
    }
}
