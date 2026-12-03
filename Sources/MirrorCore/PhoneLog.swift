import Foundation

/// An Android phone's recent log. Mirror Wall Cast (protocol 3 and later) sends it when it
/// connects and when it stops sharing, and it's saved next to the slots' logs as
/// "phone-<name>-<id>.log", so nobody has to photograph the phone's screen or share the log by hand.
public enum PhoneLog {
    /// The most of a phone's log kept: its end, where the latest news is.
    public static let maxBytes = 256 * 1024
    /// How many phones' logs are kept; the least recently updated are deleted past this.
    public static let maxFiles = 50
    /// What a saved log's file name starts with.
    public static let filePrefix = "phone-"

    /// "phone-HC50 Front Desk-3f9a.log": the phone's name made safe for a file name, then the last
    /// four letters or digits of its ID, because Android phones are often all just called by their
    /// model and must not write over each other.
    public static func fileName(phoneName: String, deviceID: String) -> String {
        func isSafe(_ character: Character) -> Bool {
            character.isLetter || character.isNumber || character == " " || character == "-" || character == "_"
        }
        let safe = String(phoneName.map { isSafe($0) ? $0 : Character("_") })
        var name = String(safe.trimmingCharacters(in: .whitespaces).prefix(40)).trimmingCharacters(in: .whitespaces)
        if name.isEmpty { name = "Android phone" }
        let suffix = String(deviceID.filter { $0.isLetter || $0.isNumber }.suffix(4)).lowercased()
        return filePrefix + name + (suffix.isEmpty ? "" : "-" + suffix) + ".log"
    }

    /// The log as text: the end of `payload` (UTF-8) if it's more than `maxBytes`, starting at the
    /// beginning of a line, with Windows line ends and stray NULs gone.
    public static func text(from payload: [UInt8]) -> String {
        var bytes = payload
        if bytes.count > maxBytes {
            bytes = Array(bytes.suffix(maxBytes))
            if let newline = bytes.firstIndex(of: 0x0A) { bytes = Array(bytes[(newline + 1)...]) }
        }
        var text = String(decoding: bytes, as: UTF8.self)
            .replacingOccurrences(of: "\r\n", with: "\n")
            .replacingOccurrences(of: "\0", with: "")
        while text.hasSuffix("\n") { text.removeLast() }
        return text
    }

    public static func lineCount(_ text: String) -> Int {
        text.isEmpty ? 0 : text.split(separator: "\n", omittingEmptySubsequences: false).count
    }

    /// The saved file: two lines saying whose log it is and when it came, then the phone's lines.
    /// The phone chooses its own name and model, so line ends in them are turned into spaces.
    public static func fileContents(phoneName: String, model: String, slot: String, received: Date, log: String) -> String {
        [
            "Mirror Wall Cast log from \(oneLine(phoneName)) (\(oneLine(model)))",
            "Received \(stamp(received)) by \(oneLine(slot)): the last \(lineCount(log)) lines the phone kept",
            String(repeating: "-", count: 40),
            log,
            "",
        ].joined(separator: "\n")
    }

    public struct Saved: Equatable {
        public let url: URL
        public let lines: Int
    }

    /// Saves a phone's log in `folder`, replacing that phone's last one, and deletes the oldest
    /// phone logs beyond `maxFiles`. Returns nil, writing nothing, if the log is empty.
    @discardableResult
    public static func save(
        payload: [UInt8], phoneName: String, model: String, deviceID: String, slot: String,
        into folder: URL, received: Date = Date()
    ) throws -> Saved? {
        let log = text(from: payload)
        guard !log.isEmpty else { return nil }
        let files = FileManager.default
        try files.createDirectory(at: folder, withIntermediateDirectories: true)
        let url = folder.appendingPathComponent(fileName(phoneName: phoneName, deviceID: deviceID))
        let contents = fileContents(phoneName: phoneName, model: model, slot: slot, received: received, log: log)
        try contents.write(to: url, atomically: true, encoding: .utf8)
        prune(folder)
        return Saved(url: url, lines: lineCount(log))
    }

    /// Deletes the least recently updated phone logs once there are more than `maxFiles`, so a
    /// stranger on the network making up phone names can't fill the disk.
    public static func prune(_ folder: URL, keep: Int = maxFiles) {
        let files = FileManager.default
        guard let urls = try? files.contentsOfDirectory(at: folder, includingPropertiesForKeys: [.contentModificationDateKey]) else { return }
        let phoneLogs = urls.filter { $0.lastPathComponent.hasPrefix(filePrefix) && $0.pathExtension == "log" }
        guard phoneLogs.count > keep else { return }
        let dated = phoneLogs.map { url in
            (url, (try? url.resourceValues(forKeys: [.contentModificationDateKey]))?.contentModificationDate ?? .distantPast)
        }
        for (url, _) in dated.sorted(by: { $0.1 > $1.1 }).dropFirst(keep) {
            try? files.removeItem(at: url)
        }
    }

    private static func oneLine(_ text: String) -> String {
        String(text.map { character -> Character in
            character.isNewline || (character.asciiValue ?? 32) < 32 ? " " : character
        })
    }

    private static func stamp(_ date: Date) -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyy-MM-dd HH:mm:ss"
        return formatter.string(from: date)
    }
}
