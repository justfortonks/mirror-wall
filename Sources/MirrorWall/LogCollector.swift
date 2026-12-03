import AppKit
import MirrorCore

/// File ▸ Collect Logs…: puts the slots' logs, the logs Android phones sent, and the last week of
/// older logs into one zip on the Desktop, and shows it in Finder, ready to attach to a message.
@MainActor
enum LogCollector {
    private static var busy = false

    private struct CollectError: LocalizedError {
        let errorDescription: String?
        init(_ message: String) { errorDescription = message }
    }

    /// `summary` is one line per slot, for the note in the zip saying what Mirror Wall was doing.
    static func collect(summary: [String]) {
        guard !busy else { return }
        busy = true
        let logs = Slot.logsFolder
        let note = makeNote(summary: summary)
        Task {
            defer { busy = false }
            do {
                let zip = try await Task.detached { try LogCollector.makeZip(from: logs, note: note) }.value
                NSWorkspace.shared.activateFileViewerSelecting([zip])
            } catch {
                NSApp.activate(ignoringOtherApps: true)
                let alert = NSAlert()
                alert.alertStyle = .warning
                alert.messageText = "Mirror Wall couldn't collect the logs."
                alert.informativeText = error.localizedDescription + "\n\nThey are still in \(logs.path), which Show Logs in Finder opens."
                alert.addButton(withTitle: "OK")
                alert.runModal()
            }
        }
    }

    /// A text file for the top of the zip: which Mirror Wall made it, on what, and what each kind of file is.
    private static func makeNote(summary: [String]) -> String {
        let info = Bundle.main.infoDictionary ?? [:]
        var version = (info["CFBundleVersion"] as? String).map { "0.\($0)" } ?? "a development build"
        if let beta = info["MirrorWallBeta"] as? String { version += " beta \(beta)" }
        if let commit = info["MirrorWallCommit"] as? String { version += ", commit \(commit)" }
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyy-MM-dd HH:mm:ss"
        var lines = [
            "Mirror Wall logs, collected \(formatter.string(from: Date()))",
            "Mirror Wall \(version) on \(ProcessInfo.processInfo.operatingSystemVersionString)",
            "Computer: \(SlotStore.computerName ?? "unknown")",
            "",
            "Slots when these were collected:",
        ]
        lines += summary.map { "  \($0)" }
        lines += [
            "",
            "slot-N.log is slot N's log since it last started.",
            "phone-<name>-<id>.log is the log an Android phone sent when it connected or stopped sharing.",
            "History holds slot logs from the last \(LogBundle.historyDays) days that were replaced since.",
            "",
        ]
        return lines.joined(separator: "\n")
    }

    /// Zips the logs into the Desktop, or the Documents folder or the logs folder itself if the
    /// Desktop can't be written to (macOS asks the first time).
    nonisolated private static func makeZip(from logs: URL, note: String) throws -> URL {
        let files = FileManager.default
        let now = Date()
        let root = logs.standardizedFileURL.path
        var found: [LogBundle.File] = []
        let keys: [URLResourceKey] = [.isRegularFileKey, .contentModificationDateKey, .fileSizeKey]
        if let enumerator = files.enumerator(at: logs, includingPropertiesForKeys: keys) {
            for case let url as URL in enumerator {
                let path = url.standardizedFileURL.path
                guard path.hasPrefix(root + "/"),
                      let values = try? url.resourceValues(forKeys: Set(keys)), values.isRegularFile == true else { continue }
                found.append(LogBundle.File(
                    path: String(path.dropFirst(root.count + 1)),
                    modified: values.contentModificationDate ?? .distantPast,
                    bytes: values.fileSize ?? 0
                ))
            }
        }

        // Copies first: the logs are still being written, and a zip needs them to hold still.
        let name = LogBundle.name(now: now)
        let staging = files.temporaryDirectory.appendingPathComponent("MirrorWallLogs-\(UUID().uuidString)")
        let bundle = staging.appendingPathComponent(name)
        try files.createDirectory(at: bundle, withIntermediateDirectories: true)
        defer { try? files.removeItem(at: staging) }
        for file in LogBundle.choose(found, now: now) {
            let destination = bundle.appendingPathComponent(file.path)
            try files.createDirectory(at: destination.deletingLastPathComponent(), withIntermediateDirectories: true)
            try? files.copyItem(at: logs.appendingPathComponent(file.path), to: destination)
        }
        try note.write(to: bundle.appendingPathComponent("About these logs.txt"), atomically: true, encoding: .utf8)

        var places: [URL] = []
        if let desktop = files.urls(for: .desktopDirectory, in: .userDomainMask).first { places.append(desktop) }
        if let documents = files.urls(for: .documentDirectory, in: .userDomainMask).first { places.append(documents) }
        places.append(logs)
        var failure: Error?
        for place in places {
            let zip = place.appendingPathComponent(name + ".zip")
            do {
                try run("/usr/bin/ditto", "-c", "-k", "--keepParent", bundle.path, zip.path)
                return zip
            } catch {
                failure = error
            }
        }
        throw failure ?? CollectError("There was nowhere to save the zip.")
    }

    nonisolated private static func run(_ tool: String, _ arguments: String...) throws {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: tool)
        process.arguments = arguments
        let errors = Pipe()
        process.standardError = errors
        try process.run()
        let output = errors.fileHandleForReading.readDataToEndOfFile()
        process.waitUntilExit()
        guard process.terminationStatus == 0 else {
            let text = String(decoding: output, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
            throw CollectError(text.isEmpty ? "\(tool) failed (status \(process.terminationStatus))." : text)
        }
    }
}
