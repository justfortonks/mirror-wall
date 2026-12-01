import Foundation

/// Which releases Check for Update offers: Stable only offers the newest regular release; Beta lets
/// you choose between it and every test build published as a GitHub pre-release (tagged
/// v0.N-beta.K). A test build withdrawn with .github/workflows/beta-builds.yml becomes a draft,
/// which GitHub doesn't list to the app.
public enum UpdateChannel: String, CaseIterable {
    case stable, beta
}

/// A build's place in line: its build number (the commit count, as in the version "0.N") and, for
/// a beta, its beta number. A release outranks a beta with the same build number.
public struct BuildNumber: Comparable, Hashable {
    public var build: Int
    /// 7 for "0.112 beta 7"; nil for a regular release.
    public var beta: Int?

    public init(build: Int, beta: Int? = nil) {
        self.build = build
        self.beta = beta
    }

    /// "0.112" or "0.112 beta 7".
    public var version: String { beta.map { "0.\(build) beta \($0)" } ?? "0.\(build)" }

    /// "v0.109" → 0.109; "v0.112-beta.7" → 0.112 beta 7.
    public init?(tag: String) {
        let parts = tag.drop { $0 == "v" }.split(separator: "-", maxSplits: 1)
        guard let first = parts.first else { return nil }
        let numbers = first.split(separator: ".")
        guard numbers.count == 2, numbers[0] == "0", let build = Int(numbers[1]) else { return nil }
        var beta: Int?
        if parts.count == 2 {
            guard parts[1].hasPrefix("beta."), let number = Int(parts[1].dropFirst(5)) else { return nil }
            beta = number
        }
        self.init(build: build, beta: beta)
    }

    public static func < (lhs: BuildNumber, rhs: BuildNumber) -> Bool {
        (lhs.build, lhs.beta ?? .max) < (rhs.build, rhs.beta ?? .max)
    }
}

/// The newest Mirror Wall release on GitHub, as Check for Update sees it: its number, its
/// "What's new" notes and the download for this computer.
public struct LatestRelease: Equatable {
    /// The releases page, for when the app can't install it itself.
    public static let pageURL = URL(string: "https://github.com/justfortonks/mirror-wall/releases")!
    /// GitHub's description of the newest regular release (not a pre-release or draft).
    public static let apiURL = URL(string: "https://api.github.com/repos/justfortonks/mirror-wall/releases/latest")!
    /// GitHub's recent releases, pre-releases (betas) included, newest first.
    public static let listURL = URL(string: "https://api.github.com/repos/justfortonks/mirror-wall/releases?per_page=100")!

    public static func url(for channel: UpdateChannel) -> URL { channel == .beta ? listURL : apiURL }

    public var number: BuildNumber
    /// The "What's new" part of the release notes, without the install instructions.
    public var notes: String
    /// The named file attached to the release, if it has one.
    public var downloadURL: URL?
    /// That file's SHA-256 as GitHub worked it out when it was uploaded (lowercase hex), to check
    /// the download against before installing it. Nil if GitHub didn't give one.
    public var sha256: String?
    /// For a test build, what it's for: the part of its GitHub title after "Mirror Wall 0.N beta K: ".
    public var title: String
    /// When GitHub published it.
    public var published: Date?

    /// 109 for release v0.109.
    public var build: Int { number.build }
    public var version: String { number.version }

    public init(number: BuildNumber, notes: String, downloadURL: URL?, sha256: String? = nil, title: String = "", published: Date? = nil) {
        self.number = number
        self.notes = notes
        self.downloadURL = downloadURL
        self.sha256 = sha256
        self.title = title
        self.published = published
    }

    /// What the Beta channel offers from GitHub's list (`listURL`): every test build that has
    /// `asset`, most recently built first (by beta number, which counts up across branches, unlike
    /// the build number), then the newest regular release. Drafts are left out.
    public static func choices(json: Data, asset: String) -> [LatestRelease] {
        guard let list = try? JSONSerialization.jsonObject(with: json) as? [Any] else { return [] }
        let releases = list.compactMap { item -> LatestRelease? in
            guard let dictionary = item as? [String: Any], dictionary["draft"] as? Bool != true,
                  let data = try? JSONSerialization.data(withJSONObject: dictionary),
                  let release = LatestRelease(json: data, asset: asset), release.downloadURL != nil else { return nil }
            return release
        }
        let betas = releases.filter { $0.number.beta != nil }.sorted { ($0.number.beta ?? 0) > ($1.number.beta ?? 0) }
        let newestRelease = releases.filter { $0.number.beta == nil }.max { $0.number < $1.number }
        return betas + (newestRelease.map { [$0] } ?? [])
    }

    /// Reads GitHub's answer for the newest release; `asset` is the download wanted, e.g.
    /// "MirrorWall.dmg". Nil if it isn't a release this app can compare itself with.
    public init?(json: Data, asset: String) {
        struct Answer: Decodable {
            struct Asset: Decodable {
                var name: String
                var browser_download_url: URL
                /// "sha256:<64 hex digits>".
                var digest: String?
            }
            var tag_name: String
            var name: String?
            var body: String?
            var published_at: String?
            var assets: [Asset]
        }
        guard let answer = try? JSONDecoder().decode(Answer.self, from: json),
              let number = BuildNumber(tag: answer.tag_name) else { return nil }
        let file = answer.assets.first { $0.name == asset }
        self.init(number: number,
                  notes: Self.whatsNew(in: answer.body ?? ""),
                  downloadURL: file?.browser_download_url,
                  sha256: file?.digest.flatMap(Self.sha256(fromDigest:)),
                  title: Self.title(in: answer.name ?? ""),
                  published: answer.published_at.flatMap { ISO8601DateFormatter().date(from: $0) })
    }

    /// "sha256:C6D1…" → "c6d1…"; nil for any other kind of digest or a malformed one.
    public static func sha256(fromDigest digest: String) -> String? {
        let parts = digest.split(separator: ":", maxSplits: 1)
        guard parts.count == 2, parts[0].lowercased() == "sha256" else { return nil }
        let hex = parts[1].lowercased()
        guard hex.count == 64, hex.allSatisfy({ $0.isHexDigit }) else { return nil }
        return hex
    }

    /// "Mirror Wall 0.123 beta 48: Rename a slot's OBS feed" → "Rename a slot's OBS feed"; "" for
    /// a title without that part.
    public static func title(in name: String) -> String {
        guard name.hasPrefix("Mirror Wall "), let colon = name.range(of: ": ") else { return "" }
        return String(name[colon.upperBound...]).trimmingCharacters(in: .whitespaces)
    }

    /// The release notes' "What's new" section (what .github/workflows/release.yml writes before
    /// "## Install"), with markdown headings and bullets turned into plain text.
    public static func whatsNew(in body: String) -> String {
        var lines: [String] = []
        for line in body.replacingOccurrences(of: "\r\n", with: "\n").split(separator: "\n", omittingEmptySubsequences: false) {
            let text = line.trimmingCharacters(in: .whitespaces)
            if text.hasPrefix("## ") {
                if text == "## What's new" { continue }
                break
            }
            if text.hasPrefix("### ") {
                lines.append(String(text.dropFirst(4)))
            } else if text.hasPrefix("- ") {
                lines.append("• " + text.dropFirst(2))
            } else if !text.isEmpty, let last = lines.indices.last, !lines[last].isEmpty {
                lines[last] += " " + text
            } else {
                lines.append(text)
            }
        }
        return lines.joined(separator: "\n")
            .replacingOccurrences(of: "\n\n\n", with: "\n\n")
            .trimmingCharacters(in: .whitespacesAndNewlines)
    }
}
