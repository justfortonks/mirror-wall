import Foundation

/// Names for Mac windows that Mirror Wall puts on the Stage or sends to OBS, where Syphon Client
/// lists them after "[Mirror Wall]".
public enum WindowFeedName {
    /// The longest name made from a window's title, so a browser tab's page title doesn't make
    /// an unreadable entry in OBS's list.
    public static let longestTitle = 60

    /// "Screen Sharing – Studio Mac" from the app's name and the window's title; just the app's
    /// name when the window has no title, or the title is the app's name; "Window" when macOS
    /// gave neither.
    public static func make(app: String?, title: String?) -> String {
        let app = clean(app)
        var title = clean(title)
        if let long = title, long.count > longestTitle {
            title = String(long.prefix(longestTitle)).trimmingCharacters(in: .whitespaces) + "…"
        }
        if let app, let title, title != app { return "\(app) – \(title)" }
        return app ?? title ?? "Window"
    }

    /// `name`, or `name 2`, `name 3`… when it's already taken, so two windows from the same app
    /// stay apart in OBS's list.
    public static func unique(_ name: String, among taken: [String]) -> String {
        guard taken.contains(name) else { return name }
        var number = 2
        while taken.contains("\(name) \(number)") { number += 1 }
        return "\(name) \(number)"
    }

    /// Reuses a saved scene's key for the same window before looking for a free key. A key on the
    /// Stage belongs to its own item, and a saved key for a different window stays reserved.
    public static func choose(_ name: String, here: Set<String>, elsewhere: Set<String>, holds: (String) -> Bool) -> String {
        let prefix = name + " "
        let family = elsewhere.subtracting(here).compactMap { key -> (number: Int, key: String)? in
            if key == name { return (1, key) }
            guard key.hasPrefix(prefix), let number = Int(key.dropFirst(prefix.count)),
                  number >= 2, key == "\(prefix)\(number)" else { return nil }
            return (number, key)
        }
        for (_, key) in family.sorted(by: { $0.number < $1.number }) where holds(key) { return key }

        // Every reserved key in this family has already been checked for reuse.
        var number = 1
        while true {
            let key = number == 1 ? name : "\(prefix)\(number)"
            if !here.contains(key), !elsewhere.contains(key) { return key }
            number += 1
        }
    }

    private static func clean(_ text: String?) -> String? {
        guard let trimmed = text?.trimmingCharacters(in: .whitespacesAndNewlines), !trimmed.isEmpty else { return nil }
        return trimmed
    }
}
