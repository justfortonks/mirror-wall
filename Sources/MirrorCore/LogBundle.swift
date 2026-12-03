import Foundation

/// Mirror Wall › Collect Logs…: which files go into the zip, and what it's called. The zip holds
/// everything at the top of the logs folder (the slots' current logs, the phones' logs, the
/// window-feed log) and the last week of History, up to a size, so it stays small enough to send.
public enum LogBundle {
    /// How far back History goes into the bundle.
    public static let historyDays = 7
    /// How much of History goes in, newest first.
    public static let maxHistoryBytes = 50_000_000

    /// A file in the logs folder.
    public struct File: Equatable {
        /// Relative to the logs folder, with "/" between folders: "slot-1.log", "History/slot-1 2026-12-01 09.00.00.log".
        public let path: String
        public let modified: Date
        public let bytes: Int

        public init(path: String, modified: Date, bytes: Int) {
            self.path = path
            self.modified = modified
            self.bytes = bytes
        }

        var isHistory: Bool { path.hasPrefix(LogHistory.folderName + "/") }
    }

    /// The files that go in the bundle, sorted by path.
    public static func choose(_ files: [File], now: Date, historyDays: Int = historyDays, maxHistoryBytes: Int = maxHistoryBytes) -> [File] {
        // An earlier bundle left in the logs folder (when the Desktop couldn't be written to) stays out.
        var chosen = files.filter { !$0.isHistory && !$0.path.contains("/") && !$0.path.hasSuffix(".zip") }
        var historyBytes = 0
        let cutoff = now.addingTimeInterval(-Double(historyDays) * 24 * 60 * 60)
        for file in files.filter(\.isHistory).sorted(by: { $0.modified > $1.modified }) where file.modified >= cutoff {
            guard historyBytes + file.bytes <= maxHistoryBytes else { continue }
            historyBytes += file.bytes
            chosen.append(file)
        }
        return chosen.sorted { $0.path < $1.path }
    }

    /// "Mirror Wall Logs 2026-12-03 10.15.20": the folder inside the zip, and the zip's name before ".zip".
    public static func name(now: Date) -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyy-MM-dd HH.mm.ss"
        return "Mirror Wall Logs " + formatter.string(from: now)
    }
}
