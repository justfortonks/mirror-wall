import Darwin
import Foundation

public enum StreamDeckProtocol {
    static let version = 1
    static let lineLimit = 4096

    public struct Scene: Equatable {
        public let id: UUID
        public let name: String

        public init(id: UUID, name: String) {
            self.id = id
            self.name = name
        }
    }

    public struct Slot: Equatable {
        public let id: Int
        public let name: String
        public let showing: Bool
        public let recording: Bool
        public let problem: Bool

        public init(id: Int, name: String, showing: Bool, recording: Bool, problem: Bool) {
            self.id = id
            self.name = name
            self.showing = showing
            self.recording = recording
            self.problem = problem
        }
    }

    public struct State: Equatable {
        public let scenes: [Scene]
        public let current: UUID?
        public let stageOpen: Bool
        public let standby: Bool
        public let slots: [Slot]

        public init(scenes: [Scene], current: UUID?, stageOpen: Bool, standby: Bool = false, slots: [Slot] = []) {
            self.scenes = scenes
            self.current = current
            self.stageOpen = stageOpen
            self.standby = standby
            self.slots = slots
        }
    }

    public enum SlotTarget: Hashable, Sendable {
        case all
        case one(Int)
    }

    public enum Command: Equatable, Sendable {
        case switchScene(UUID)
        case standby(on: Bool)
        case record(SlotTarget, on: Bool)
        case screenshot(SlotTarget)
    }

    public enum Outcome: Sendable {
        case ok
        case error(CommandError)
    }

    public enum CommandError: String, Sendable {
        case unknownScene = "unknown-scene"
        case unknownSlot = "unknown-slot"
        case noPicture = "no-picture"
        case failed
    }

    struct Discovery: Codable {
        let protocolVersion: Int
        let port: UInt16
        let token: String

        enum CodingKeys: String, CodingKey {
            case protocolVersion = "protocol"
            case port, token
        }
    }

    enum Refusal: String {
        case unsupportedProtocol = "unsupported-protocol"
        case unauthorized
        case badMessage = "bad-message"
    }

    enum Message {
        case hello
        case command(request: Int32, Command)
        case result(request: Int32, Outcome)
        case ignored
        case refused(Refusal)
    }

    private struct Object: Decodable {
        enum Key: CodingKey {}

        init(from decoder: Decoder) throws {
            _ = try decoder.container(keyedBy: Key.self)
        }
    }

    static func parse(_ line: Data, token: String, authenticated: Bool) -> Message {
        let decoder = JSONDecoder()
        guard line.count <= lineLimit, !line.contains(0), let json = String(data: line, encoding: .utf8),
              (try? decoder.decode(Object.self, from: line)) != nil else { return .refused(.badMessage) }
        let fields = fieldTokens(in: json)
        func field<T: Decodable>(_ key: String, as type: T.Type) -> T? {
            guard let value = fields[key] else { return nil }
            return try? decoder.decode(type, from: Data(value.utf8))
        }
        guard let type = field("type", as: String.self) else { return .refused(.badMessage) }

        if !authenticated {
            guard type == "hello" else { return .refused(.badMessage) }
            guard field("protocol", as: Int.self) == version else { return .refused(.unsupportedProtocol) }
            guard let supplied = field("token", as: String.self), tokenMatches(supplied, token) else {
                return .refused(.unauthorized)
            }
            return .hello
        }

        guard ["switch", "standby", "record", "screenshot"].contains(type) else { return .ignored }
        guard let rawRequest = fields["request"], isWholeNumber(rawRequest),
              let request = Int32(rawRequest), request >= 0 else {
            return .refused(.badMessage)
        }
        if type == "switch" {
            guard let id = field("scene", as: UUID.self) else { return .refused(.badMessage) }
            return .command(request: request, .switchScene(id))
        }
        if type == "standby" {
            guard let on = field("on", as: Bool.self) else { return .refused(.badMessage) }
            return .command(request: request, .standby(on: on))
        }

        let on = type == "record" ? field("on", as: Bool.self) : nil
        guard let slot = fields["slot"], slot == "null" || isWholeNumber(slot),
              type != "record" || on != nil else { return .refused(.badMessage) }
        let target: SlotTarget
        if slot == "null" {
            target = .all
        } else if let id = Int(slot) {
            target = .one(id)
        } else {
            return .result(request: request, .error(.unknownSlot))
        }
        if let on {
            return .command(request: request, .record(target, on: on))
        }
        return .command(request: request, .screenshot(target))
    }

    private static func isWholeNumber(_ token: Substring) -> Bool {
        let digits = token.first == "-" ? token.utf8.dropFirst() : token.utf8[...]
        return !digits.isEmpty && digits.allSatisfy { (48...57).contains($0) }
    }

    // Keep the last value and its spelling after JSONDecoder has checked the structure.
    private static let tokens = try! NSRegularExpression(pattern: #""(?:[^"\\]|\\.)*"(?:\s*:)?|[{}\[\]]|[^\s{}\[\]",:]+"#)

    private static func fieldTokens(in json: String) -> [String: Substring] {
        let matches = tokens.matches(in: json, range: NSRange(json.startIndex..., in: json))
        var depth = 0
        var fields: [String: Substring] = [:]
        for (key, value) in zip(matches, matches.dropFirst()) {
            guard let range = Range(key.range, in: json) else { continue }
            let token = json[range]
            switch token {
            case "{", "[": depth += 1
            case "}", "]": depth -= 1
            default:
                guard depth == 1, token.last == ":", let valueRange = Range(value.range, in: json) else { continue }
                let quoted = token.dropLast().trimmingCharacters(in: .whitespacesAndNewlines)
                let name = quoted.contains("\\")
                    ? try? JSONDecoder().decode(String.self, from: Data(quoted.utf8))
                    : String(quoted.unicodeScalars.dropFirst().dropLast())
                if let name { fields[name] = json[valueRange] }
            }
        }
        return fields
    }

    private static func tokenMatches(_ supplied: String, _ token: String) -> Bool {
        let expected = Array(token.utf8)
        let received = Array(supplied.utf8)
        guard received.count == expected.count else { return false }
        return timingsafe_bcmp(received, expected, expected.count) == 0
    }

    static func stateLine(_ state: State) -> Data {
        line([
            "type": "state", "protocol": version,
            "scenes": state.scenes.map { ["id": $0.id.uuidString.lowercased(), "name": $0.name] },
            "current": state.current.map { $0.uuidString.lowercased() as Any } ?? NSNull(),
            "stageOpen": state.stageOpen,
            "standby": state.standby,
            "slots": state.slots.map {
                ["id": $0.id, "name": $0.name, "showing": $0.showing, "recording": $0.recording, "problem": $0.problem]
            }
        ])
    }

    static func refusalLine(_ refusal: Refusal) -> Data {
        var fields: [String: Any] = ["type": "error", "error": refusal.rawValue]
        if refusal == .unsupportedProtocol { fields["protocol"] = version }
        return line(fields)
    }

    static func resultLine(request: Int32, outcome: Outcome) -> Data {
        var fields: [String: Any] = ["type": "result", "request": request]
        switch outcome {
        case .ok:
            fields["ok"] = true
        case .error(let error):
            fields["ok"] = false
            fields["error"] = error.rawValue
        }
        return line(fields)
    }

    private static func line(_ fields: [String: Any]) -> Data {
        // All fields are JSON values.
        var data = try! JSONSerialization.data(withJSONObject: fields)
        data.append(0x0A)
        return data
    }
}
