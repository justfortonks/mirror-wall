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
        public let slots: [Slot]

        public init(scenes: [Scene], current: UUID?, stageOpen: Bool, slots: [Slot] = []) {
            self.scenes = scenes
            self.current = current
            self.stageOpen = stageOpen
            self.slots = slots
        }
    }

    public enum SlotTarget: Hashable, Sendable {
        case all
        case one(Int)
    }

    public enum Command: Equatable, Sendable {
        case switchScene(UUID)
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

    private struct Fields: Decodable {
        let type: String
        let version: Int?
        let token: String?
        let scene: UUID?
        let on: Bool?

        enum CodingKeys: String, CodingKey {
            case type, token, scene, on
            case version = "protocol"
        }

        init(from decoder: Decoder) throws {
            let object = try decoder.container(keyedBy: CodingKeys.self)
            type = try object.decode(String.self, forKey: .type)
            version = try? object.decode(Int.self, forKey: .version)
            token = try? object.decode(String.self, forKey: .token)
            scene = try? object.decode(UUID.self, forKey: .scene)
            on = try? object.decode(Bool.self, forKey: .on)
        }
    }

    static func parse(_ line: Data, token: String, authenticated: Bool) -> Message {
        guard line.count <= lineLimit, !line.contains(0), let json = String(data: line, encoding: .utf8),
              let fields = try? JSONDecoder().decode(Fields.self, from: line) else { return .refused(.badMessage) }

        if !authenticated {
            guard fields.type == "hello" else { return .refused(.badMessage) }
            guard fields.version == version else { return .refused(.unsupportedProtocol) }
            guard let supplied = fields.token, tokenMatches(supplied, token) else {
                return .refused(.unauthorized)
            }
            return .hello
        }

        guard ["switch", "record", "screenshot"].contains(fields.type) else { return .ignored }
        let numbers = numberFields(in: json)
        guard let rawRequest = numbers.request, isWholeNumber(rawRequest),
              let request = Int32(rawRequest), request >= 0 else {
            return .refused(.badMessage)
        }
        if fields.type == "switch" {
            guard let id = fields.scene else { return .refused(.badMessage) }
            return .command(request: request, .switchScene(id))
        }

        guard let slot = numbers.slot, slot == "null" || isWholeNumber(slot),
              fields.type != "record" || fields.on != nil else { return .refused(.badMessage) }
        let target: SlotTarget
        if slot == "null" {
            target = .all
        } else if let id = Int(slot) {
            target = .one(id)
        } else {
            return .result(request: request, .error(.unknownSlot))
        }
        if let on = fields.on, fields.type == "record" {
            return .command(request: request, .record(target, on: on))
        }
        return .command(request: request, .screenshot(target))
    }

    private static func isWholeNumber(_ token: Substring) -> Bool {
        let digits = token.first == "-" ? token.utf8.dropFirst() : token.utf8[...]
        return !digits.isEmpty && digits.allSatisfy { (48...57).contains($0) }
    }

    // Keep the number's spelling after JSONDecoder has checked the structure.
    private static let tokens = try! NSRegularExpression(pattern: #""(?:[^"\\]|\\.)*"(?:\s*:)?|[{}\[\]]|[^\s{}\[\]",:]+"#)

    private static func numberFields(in json: String) -> (request: Substring?, slot: Substring?) {
        let matches = tokens.matches(in: json, range: NSRange(json.startIndex..., in: json))
        var depth = 0
        var request: Substring?
        var slot: Substring?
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
                    : String(quoted.dropFirst().dropLast())
                if name == "request", request == nil { request = json[valueRange] }
                if name == "slot", slot == nil { slot = json[valueRange] }
            }
        }
        return (request, slot)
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
