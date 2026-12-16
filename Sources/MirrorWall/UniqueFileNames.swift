import Foundation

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
