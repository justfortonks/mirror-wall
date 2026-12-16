import Foundation

/// Remembers each kind of save folder independently, for this run only.
public struct LiteSaveFolders {
    public enum Kind {
        case screenshots, recordings
    }

    private var folders: [Kind: URL] = [:]

    public init() {}

    public mutating func folder(
        for kind: Kind,
        isWritable: (URL) -> Bool = Self.isWritableDirectory,
        choose: () -> URL?
    ) -> URL? {
        if let saved = folders[kind], isWritable(saved) { return saved }
        folders[kind] = nil
        guard let chosen = choose(), isWritable(chosen) else { return nil }
        folders[kind] = chosen
        return chosen
    }

    public static func isWritableDirectory(_ url: URL) -> Bool {
        var directory: ObjCBool = false
        return FileManager.default.fileExists(atPath: url.path, isDirectory: &directory)
            && directory.boolValue && FileManager.default.isWritableFile(atPath: url.path)
    }

    /// A phone supplies its own name. Keep it in one visible file-name component and leave
    /// room for the timestamp, extension and a suffix when the name is already taken.
    public static func fileBaseName(_ phoneName: String?) -> String {
        let forbidden = CharacterSet(charactersIn: "/\\:*?\"<>|").union(.controlCharacters)
        let safe = (phoneName ?? "").unicodeScalars.map { forbidden.contains($0) ? "-" : String($0) }.joined()
            .trimmingCharacters(in: .whitespacesAndNewlines.union(CharacterSet(charactersIn: ".")))
        guard safe.unicodeScalars.contains(where: { !forbidden.contains($0) && $0 != "-" }) else { return "iPhone" }
        let name = fittingName(safe, byteLimit: 180)
        return name.isEmpty ? "iPhone" : name
    }
}
