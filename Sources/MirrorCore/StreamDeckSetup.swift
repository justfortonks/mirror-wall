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

        fileprivate var identifier: String {
            parts.map { $0.isEmpty ? "0" : $0 }.joined(separator: ".")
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

    public static func decide(app: App, installedPlugin: Version?, bundledPlugin: Version?,
                              installedContent: String? = nil, bundledContent: String? = nil) -> Decision {
        guard case .installed(let version) = app else { return .appMissing }
        if let version, version < minimumAppVersion { return .appTooOld(version) }
        guard let installedPlugin else { return .installPlugin }
        if let bundledPlugin, installedPlugin < bundledPlugin,
           bundledContent == nil || installedContent != bundledContent { return .updatePlugin }
        return .ready
    }

    public static func launchUpdateID(enabled: Bool, decision: Decision, bundledPlugin: Version?,
                                      bundledContent: String?, declined: String?) -> String? {
        guard enabled, decision == .updatePlugin, let bundledPlugin else { return nil }
        let id = bundledContent ?? bundledPlugin.identifier
        return id == declined ? nil : id
    }

    public enum InstallWait: Equatable {
        case idle
        case waiting(Version, deadline: TimeInterval, updating: Bool)
        case timedOut
        case updateTimedOut

        public var isWaiting: Bool {
            if case .waiting = self { return true }
            return false
        }

        public var enablesSupportOnSuccess: Bool {
            if case .waiting(_, _, updating: false) = self { return true }
            return false
        }

        public var statusText: String? {
            switch self {
            case .idle: return nil
            case .waiting(_, _, updating: false): return "Waiting for the Stream Deck app to install the plugin…"
            case .waiting(_, _, updating: true): return "Waiting for the Stream Deck app to update the plugin…"
            case .timedOut: return "The plugin wasn't installed. Turn this on to try again."
            case .updateTimedOut: return "The plugin wasn't updated. Turn this off and on to try again."
            }
        }

        public mutating func begin(version: Version, now: TimeInterval, updating: Bool = false) {
            guard !isWaiting else { return }
            self = .waiting(version, deadline: now + 120, updating: updating)
        }

        public mutating func cancel() { self = .idle }

        // True once the required version has appeared.
        public mutating func poll(installed: Version?, now: TimeInterval) -> Bool {
            guard case .waiting(let required, let deadline, let updating) = self else { return false }
            if let installed, installed >= required {
                self = .idle
                return true
            }
            if now >= deadline { self = updating ? .updateTimedOut : .timedOut }
            return false
        }
    }
}
