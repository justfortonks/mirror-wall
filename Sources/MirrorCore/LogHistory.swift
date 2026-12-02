import Foundation

/// Keeps old slot logs for a month. The current log stays at Logs/slot-N.log; when a slot starts
/// again, or a new day begins, it moves to Logs/History as "slot-N 2026-11-30 14.57.54.log" (when
/// it started), and history older than 30 days, or beyond 1 GB, is deleted.
public enum LogHistory {
    public static let maxAge: TimeInterval = 30 * 24 * 60 * 60
    public static let maxBytes = 1_000_000_000
    public static let folderName = "History"

    /// A finished log's name in the history folder.
    public static func archivedName(slot: Int, started: Date) -> String {
        "slot-\(slot) \(nameFormatter.string(from: started)).log"
    }

    /// When a log began, from the time stamp its first line starts with
    /// ("2026-11-30 14:57:54.025 Started: …"), if it has one.
    public static func startDate(firstLine: String) -> Date? {
        guard firstLine.count >= 23 else { return nil }
        return lineFormatter.date(from: String(firstLine.prefix(23)))
    }

    /// A history file, for choosing what to delete.
    public struct Entry: Equatable {
        public let name: String
        public let modified: Date
        public let bytes: Int

        public init(name: String, modified: Date, bytes: Int) {
            self.name = name
            self.modified = modified
            self.bytes = bytes
        }
    }

    /// The history files to delete: those last written more than `maxAge` ago, then the oldest
    /// until the rest fit in `maxBytes`.
    public static func expired(_ entries: [Entry], now: Date, maxAge: TimeInterval = maxAge, maxBytes: Int = maxBytes) -> [String] {
        let newestFirst = entries.sorted { $0.modified > $1.modified }
        var kept = 0
        var expired: [String] = []
        for entry in newestFirst {
            if now.timeIntervalSince(entry.modified) > maxAge || kept + entry.bytes > maxBytes {
                expired.append(entry.name)
            } else {
                kept += entry.bytes
            }
        }
        return expired
    }

    /// Moves the log at `log` into `history`, named for when it started, then deletes expired
    /// history. Does nothing if there's no log there yet.
    public static func archive(_ log: URL, slot: Int, into history: URL, now: Date = Date()) {
        let files = FileManager.default
        guard files.fileExists(atPath: log.path) else { return }
        try? files.createDirectory(at: history, withIntermediateDirectories: true)
        let attributes = try? files.attributesOfItem(atPath: log.path)
        if (attributes?[.size] as? NSNumber)?.intValue == 0 {
            try? files.removeItem(at: log)
        } else {
            let started = firstLine(of: log).flatMap(startDate(firstLine:))
                ?? (attributes?[.modificationDate] as? Date) ?? now
            var destination = history.appendingPathComponent(archivedName(slot: slot, started: started))
            var copy = 2
            while files.fileExists(atPath: destination.path) {
                destination = history.appendingPathComponent(archivedName(slot: slot, started: started)
                    .replacingOccurrences(of: ".log", with: " (\(copy)).log"))
                copy += 1
            }
            try? files.moveItem(at: log, to: destination)
        }
        prune(history, now: now)
    }

    /// Deletes history files that are too old, or too many.
    public static func prune(_ history: URL, now: Date = Date()) {
        let files = FileManager.default
        let keys: [URLResourceKey] = [.contentModificationDateKey, .fileSizeKey]
        guard let urls = try? files.contentsOfDirectory(at: history, includingPropertiesForKeys: keys) else { return }
        let entries = urls.filter { $0.pathExtension == "log" }.compactMap { url -> Entry? in
            guard let values = try? url.resourceValues(forKeys: Set(keys)) else { return nil }
            return Entry(name: url.lastPathComponent, modified: values.contentModificationDate ?? now, bytes: values.fileSize ?? 0)
        }
        for name in expired(entries, now: now) {
            try? files.removeItem(at: history.appendingPathComponent(name))
        }
    }

    private static func firstLine(of url: URL) -> String? {
        guard let handle = try? FileHandle(forReadingFrom: url) else { return nil }
        defer { try? handle.close() }
        guard let data = try? handle.read(upToCount: 64) else { return nil }
        return String(decoding: data, as: UTF8.self)
    }

    /// The time stamp that starts each log line.
    public static let lineFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyy-MM-dd HH:mm:ss.SSS"
        return formatter
    }()

    private static let nameFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyy-MM-dd HH.mm.ss"
        return formatter
    }()
}
