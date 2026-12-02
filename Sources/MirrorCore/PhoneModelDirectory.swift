import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

/// What looking up a model's name came to.
public enum PhoneModelLookup: Equatable {
    /// The name: already saved, or just looked up.
    case found(String)
    /// The lookup service has no page for this model (yet).
    case notFound
    /// Nothing was asked: lookups are switched off, the code isn't an Apple model code, or the
    /// service didn't know it within the last day.
    case skipped
    /// The service couldn't be reached, or answered with something that couldn't be used.
    case failed(String)
}

extension Notification.Name {
    /// Posted on the main queue when `PhoneModelDirectory` learns a name, so anything showing
    /// phone names can redraw.
    public static let phoneModelNamesChanged = Notification.Name("MirrorWallPhoneModelNamesChanged")
}

/// Names for model codes that `phoneModelName`'s built-in table doesn't have: iPhones (and iPads)
/// newer than this copy of Mirror Wall. The first time one connects, its name is asked of AppleDB
/// (https://appledb.dev, a community-kept list of Apple devices) with just the model code, and
/// remembered in a file, so a new phone gets its name without a new Mirror Wall. Nothing is asked
/// for a model the built-in table has, and a failed lookup changes nothing: the phone is shown
/// with its model code, as before.
public final class PhoneModelDirectory: @unchecked Sendable {
    /// Fetches a page: its body and its HTTP status. Tests give it something that doesn't use the network.
    public typealias Fetch = @Sendable (URL) async throws -> (data: Data, status: Int)

    /// The UserDefaults switch for Settings › General › Phone names. Off until the person says yes,
    /// in the one-time question (`needsToAsk`) or in Settings.
    public static let enabledKey = "lookUpPhoneModels"

    /// The UserDefaults flag set once the person has been asked whether to turn lookups on.
    public static let askedKey = "askedAboutPhoneModelLookup"

    /// True until the person has answered the one-time question, which comes the first time a copy
    /// with phone-name lookups opens: a fresh install, or an update from a copy without them.
    public static func needsToAsk(_ defaults: UserDefaults = .standard) -> Bool {
        !defaults.bool(forKey: askedKey)
    }

    /// Remembers the answer to the one-time question and acts on it. Settings can change it later.
    public static func record(answer: Bool, in defaults: UserDefaults = .standard) {
        defaults.set(answer, forKey: enabledKey)
        defaults.set(true, forKey: askedKey)
    }

    /// How long a model AppleDB didn't know is left alone before asking again.
    public static let retryAfterMiss: TimeInterval = 24 * 60 * 60

    /// The directory the app uses, saving to ~/Library/Application Support/Mirror Wall/phone-models.json.
    public static let shared = PhoneModelDirectory(
        file: defaultFile,
        isEnabled: { UserDefaults.standard.bool(forKey: PhoneModelDirectory.enabledKey) }
    )

    private static var defaultFile: URL? {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first?
            .appendingPathComponent("Mirror Wall", isDirectory: true)
            .appendingPathComponent("phone-models.json")
    }

    /// What's saved in the file.
    private struct Saved: Codable {
        /// Model code → name, for every model looked up so far.
        var names: [String: String]
        /// Model code → when (seconds since 1970) AppleDB last said it had no such device.
        var misses: [String: Double]
    }

    private enum Start {
        case done(PhoneModelLookup)
        case running(Task<PhoneModelLookup, Never>)
    }

    private let lock = NSLock()
    private let file: URL?
    private let isEnabled: @Sendable () -> Bool
    private let fetch: Fetch
    private var names: [String: String]
    private var misses: [String: Double]
    /// Lookups under way, so two slots meeting the same new model ask once.
    private var running: [String: Task<PhoneModelLookup, Never>] = [:]

    public init(
        file: URL? = nil,
        isEnabled: @escaping @Sendable () -> Bool = { true },
        fetch: @escaping Fetch = PhoneModelDirectory.fetchOverNetwork
    ) {
        self.file = file
        self.isEnabled = isEnabled
        self.fetch = fetch
        let saved = file
            .flatMap { try? Data(contentsOf: $0) }
            .flatMap { try? JSONDecoder().decode(Saved.self, from: $0) }
        // The file is plain text anyone can edit, so only entries that could have come from here count.
        self.names = (saved?.names ?? [:]).filter {
            PhoneModelDirectory.isModelCode($0.key) && PhoneModelDirectory.isUsable(name: $0.value)
        }
        self.misses = saved?.misses ?? [:]
    }

    /// The name looked up for this code earlier, if any. Never asks the network.
    public func name(for code: String) -> String? {
        lock.withLock { () -> String? in names[code] }
    }

    /// Asks for this model's name if it isn't known, and saves the answer. Safe to call for
    /// every connection: a known model, a model asked about in the last day, a switched-off
    /// lookup and a code that isn't Apple's all return without asking.
    public func lookUp(_ code: String, now: Date = Date()) async -> PhoneModelLookup {
        switch begin(code, now: now) {
        case .done(let result): return result
        case .running(let task): return await task.value
        }
    }

    private func begin(_ code: String, now: Date) -> Start {
        lock.withLock { () -> Start in
            if let name = names[code] { return .done(.found(name)) }
            if let task = running[code] { return .running(task) }
            guard Self.isModelCode(code), isEnabled() else { return .done(.skipped) }
            if let missedAt = misses[code], now.timeIntervalSince1970 - missedAt < Self.retryAfterMiss {
                return .done(.skipped)
            }
            let task = Task { await self.fetchName(code, now: now) }
            running[code] = task
            return .running(task)
        }
    }

    private func fetchName(_ code: String, now: Date) async -> PhoneModelLookup {
        guard let url = Self.lookupURL(for: code) else {
            finish(code, name: nil, miss: false, now: now)
            return .skipped
        }
        let result: PhoneModelLookup
        var miss = false
        do {
            let (data, status) = try await fetch(url)
            if status == 200, let name = Self.name(fromAppleDB: data, code: code) {
                finish(code, name: name, miss: false, now: now)
                return .found(name)
            } else if status == 404 {
                miss = true
                result = .notFound
            } else if status == 200 {
                miss = true
                result = .failed("the answer wasn't a device page Mirror Wall could read")
            } else {
                result = .failed("the lookup service answered \(status)")
            }
        } catch {
            // No connection, say: not the service's last word, so the next connection asks again.
            result = .failed(error.localizedDescription)
        }
        finish(code, name: nil, miss: miss, now: now)
        return result
    }

    private func finish(_ code: String, name: String?, miss: Bool, now: Date) {
        lock.withLock { () -> Void in
            running[code] = nil
            if let name {
                names[code] = name
                misses[code] = nil
            } else if miss {
                misses[code] = now.timeIntervalSince1970
            }
            guard name != nil || miss, let file else { return }
            do {
                try FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
                try JSONEncoder().encode(Saved(names: names, misses: misses)).write(to: file, options: .atomic)
            } catch {
                // The answer still counts for this launch; it's just asked for again next time.
            }
        }
        if name != nil {
            DispatchQueue.main.async { NotificationCenter.default.post(name: .phoneModelNamesChanged, object: nil) }
        }
    }

    // MARK: - Codes, addresses and answers

    /// "iPhone18,5", "iPad14,3": an Apple model code. Anything else is never sent anywhere, since a
    /// phone on the network picks its own model string.
    public static func isModelCode(_ code: String) -> Bool {
        guard let family = family(of: code) else { return false }
        let numbers = code.dropFirst(family.count).split(separator: ",", omittingEmptySubsequences: false)
        return numbers.count == 2 && numbers.allSatisfy { part in
            !part.isEmpty && part.count <= 3 && part.allSatisfy { $0.isASCII && $0.isNumber }
        }
    }

    private static func family(of code: String) -> String? {
        ["iPhone", "iPad", "iPod"].first { code.hasPrefix($0) }
    }

    /// AppleDB's page for one device: https://api.appledb.dev/device/iPhone18,5.json
    public static func lookupURL(for code: String) -> URL? {
        guard isModelCode(code) else { return nil }
        return URL(string: "https://api.appledb.dev/device/\(code).json")
    }

    /// The device's name from AppleDB's page for it, e.g. `{"name":"iPhone 17e","identifier":["iPhone18,5"],…}`
    /// → "iPhone 17e". Nil unless the page is for this very model and the name looks like a phone's.
    public static func name(fromAppleDB data: Data, code: String) -> String? {
        guard data.count <= 100_000,
              let family = family(of: code),
              let device = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              let name = device["name"] as? String else { return nil }
        let identifiers = (device["identifier"] as? [String]) ?? (device["identifier"] as? String).map { [$0] } ?? []
        let cleaned = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard identifiers.contains(code), cleaned.hasPrefix(family), isUsable(name: cleaned) else { return nil }
        return cleaned
    }

    private static func isUsable(name: String) -> Bool {
        !name.isEmpty && name.count <= 60 && !name.unicodeScalars.contains { CharacterSet.controlCharacters.contains($0) }
    }

    /// The real lookup: a plain GET, giving up after 15 seconds.
    public static func fetchOverNetwork(_ url: URL) async throws -> (data: Data, status: Int) {
        var request = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 15)
        request.setValue("Mirror Wall", forHTTPHeaderField: "User-Agent")
        request.setValue("application/json", forHTTPHeaderField: "Accept")
        let (data, response) = try await URLSession.shared.data(for: request)
        return (data, (response as? HTTPURLResponse)?.statusCode ?? 0)
    }
}
