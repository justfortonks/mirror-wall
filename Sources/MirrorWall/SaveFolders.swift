import AppKit

/// Where recordings and screenshots are saved: ~/Documents/MirrorWall/Recordings and
/// ~/Documents/MirrorWall/Screenshots unless another folder is chosen in Settings. A chosen folder
/// that can't be reached (an unplugged drive) falls back to the default.
enum SaveFolders {
    enum Kind {
        case recordings, screenshots

        /// The UserDefaults key holding a chosen folder's path.
        var key: String {
            switch self {
            case .recordings: return "recordingsFolder"
            case .screenshots: return "screenshotsFolder"
            }
        }

        var defaultFolder: URL {
            let documents = FileManager.default.urls(for: .documentDirectory, in: .userDomainMask).first
                ?? FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Documents")
            let base = documents.appendingPathComponent("MirrorWall")
            switch self {
            case .recordings: return base.appendingPathComponent("Recordings")
            case .screenshots: return base.appendingPathComponent("Screenshots")
            }
        }
    }

    static var recordings: URL { folder(.recordings) }
    static var screenshots: URL { folder(.screenshots) }

    static func folder(_ kind: Kind) -> URL {
        if let path = UserDefaults.standard.string(forKey: kind.key), !path.isEmpty {
            let url = URL(fileURLWithPath: path, isDirectory: true)
            if (try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)) != nil {
                return url
            }
        }
        return kind.defaultFolder
    }

    /// Asks for a folder to save to from now on.
    @MainActor
    static func choose(_ kind: Kind) {
        let panel = NSOpenPanel()
        panel.title = kind == .recordings ? "Save recordings to" : "Save screenshots to"
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.canCreateDirectories = true
        panel.allowsMultipleSelection = false
        panel.directoryURL = folder(kind)
        guard panel.runModal() == .OK, let url = panel.url else { return }
        UserDefaults.standard.set(url.path, forKey: kind.key)
    }

    static func reset(_ kind: Kind) {
        UserDefaults.standard.removeObject(forKey: kind.key)
    }

    static func showInFinder(_ kind: Kind) {
        let url = folder(kind)
        try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        NSWorkspace.shared.open(url)
    }

    /// Opens the slots' logs folder (~/Library/Logs/MirrorWall), for sending logs along.
    static func showLogsInFinder() {
        let url = Slot.logsFolder
        try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        NSWorkspace.shared.open(url)
    }
}

/// Hands out file names nothing else is using, so two phones with the same name (Android phones
/// are often just called by their model, such as "HC50") recorded or screenshotted in the same
/// second don't write over each other: "HC50 2026-12-02 09.41.07", then "HC50 2026-12-02 09.41.07 2".
enum UniqueFileNames {
    private static let lock = NSLock()
    /// Every name handed out since launch, as a full path without its extension. A recording's
    /// file is only created when it starts writing, so the folder alone can't say it's taken.
    private static var claimed = Set<String>()

    /// The first of `stem`, "`stem` 2", "`stem` 3"… that no file in `folder` has (with
    /// `fileExtension`) and no earlier call has handed out. Safe from any thread.
    static func claim(_ stem: String, in folder: URL, fileExtension: String) -> String {
        lock.withLock { () -> String in
            var candidate = stem
            var number = 2
            while claimed.contains(folder.appendingPathComponent(candidate).path)
                    || FileManager.default.fileExists(atPath: folder.appendingPathComponent(candidate + "." + fileExtension).path) {
                candidate = "\(stem) \(number)"
                number += 1
            }
            claimed.insert(folder.appendingPathComponent(candidate).path)
            return candidate
        }
    }
}
