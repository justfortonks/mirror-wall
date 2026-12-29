import Foundation

public enum StreamDeckSetup {
    public static let downloadsURL = URL(string: "https://www.elgato.com/s/downloads")!
    public static let pluginFolder = "com.justfortonks.mirrorwall.sdPlugin"
    public static let pluginFile = "MirrorWall.streamDeckPlugin"

    public struct Version: Comparable {
        private let parts: [String]

        public init?(_ text: String) {
            let fields = text.split(separator: ".", omittingEmptySubsequences: false)
            guard (1...4).contains(fields.count) else { return nil }
            var parts: [String] = []
            for field in fields {
                guard !field.isEmpty, field.utf8.allSatisfy({ (48...57).contains($0) }) else { return nil }
                parts.append(String(field.drop(while: { $0 == "0" })))
            }
            self.parts = parts + Array(repeating: "", count: 4 - parts.count)
        }

        public static func < (lhs: Version, rhs: Version) -> Bool {
            lhs.parts.lexicographicallyPrecedes(rhs.parts) {
                ($0.utf8.count, $0) < ($1.utf8.count, $1)
            }
        }
    }

    public enum App {
        case notInstalled
        case installed(Version?)
    }

    public enum Decision: Equatable {
        case appMissing
        case appTooOld(Version)
        case installPlugin
        case updatePlugin
        case ready
    }

    private static let minimumAppVersion = Version("7.1")!

    public static func manifestVersion(_ data: Data) -> Version? {
        struct Manifest: Decodable {
            let version: String
            enum CodingKeys: String, CodingKey { case version = "Version" }
        }
        return (try? JSONDecoder().decode(Manifest.self, from: data)).flatMap { Version($0.version) }
    }

    public static func decide(app: App, installedPlugin: Version?, bundledPlugin: Version?) -> Decision {
        guard case .installed(let version) = app else { return .appMissing }
        if let version, version < minimumAppVersion { return .appTooOld(version) }
        guard let installedPlugin else { return .installPlugin }
        if let bundledPlugin, installedPlugin < bundledPlugin { return .updatePlugin }
        return .ready
    }

    public enum InstallWait: Equatable {
        case idle
        case waiting(Version, deadline: TimeInterval)
        case timedOut

        public var isWaiting: Bool {
            if case .waiting = self { return true }
            return false
        }

        public mutating func begin(version: Version, now: TimeInterval) {
            guard !isWaiting else { return }
            self = .waiting(version, deadline: now + 120)
        }

        public mutating func cancel() { self = .idle }

        // True once the required version has appeared.
        public mutating func poll(installed: Version?, now: TimeInterval) -> Bool {
            guard case .waiting(let required, let deadline) = self else { return false }
            if let installed, installed >= required {
                self = .idle
                return true
            }
            if now >= deadline { self = .timedOut }
            return false
        }
    }
}
