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

    public struct State: Equatable {
        public let scenes: [Scene]
        public let current: UUID?
        public let stageOpen: Bool

        public init(scenes: [Scene], current: UUID?, stageOpen: Bool) {
            self.scenes = scenes
            self.current = current
            self.stageOpen = stageOpen
        }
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
        case switchScene(request: String, scene: UUID)
        case ignored
        case refused(Refusal)
    }

    private struct Fields: Decodable {
        let type: String
        let version: Int?
        let token: String?
        let scene: UUID?

        enum CodingKeys: String, CodingKey {
            case type, token, scene
            case version = "protocol"
        }

        init(from decoder: Decoder) throws {
            let object = try decoder.container(keyedBy: CodingKeys.self)
            type = try object.decode(String.self, forKey: .type)
            version = try? object.decode(Int.self, forKey: .version)
            token = try? object.decode(String.self, forKey: .token)
            scene = try? object.decode(UUID.self, forKey: .scene)
        }
    }

    static func parse(_ line: Data, token: String, authenticated: Bool) -> Message {
        let decoder = JSONDecoder()
        guard line.count <= lineLimit, !line.contains(0), let text = String(data: line, encoding: .utf8),
              let fields = try? decoder.decode(Fields.self, from: line) else { return .refused(.badMessage) }

        if !authenticated {
            guard fields.type == "hello" else { return .refused(.badMessage) }
            guard fields.version == version else { return .refused(.unsupportedProtocol) }
            guard let supplied = fields.token, tokenMatches(supplied, token) else {
                return .refused(.unauthorized)
            }
            return .hello
        }

        guard fields.type == "switch" else { return .ignored }
        guard let id = fields.scene, let request = requestInteger(in: text, decoder: decoder) else {
            return .refused(.badMessage)
        }
        return .switchScene(request: request, scene: id)
    }

    private static let jsonTokens = try! NSRegularExpression(pattern: #""(?:[^"\\]|\\.)*"|[{}\[\],:]|[^\s{}\[\],:"]+"#)

    // The decoder already checked the JSON. Keep the original integer, even beyond Int's range.
    private static func requestInteger(in text: String, decoder: JSONDecoder) -> String? {
        let raw = text as NSString
        let tokens = jsonTokens.matches(in: text, range: NSRange(location: 0, length: raw.length))
        var depth = 0
        var previous = ""
        for (index, match) in tokens.enumerated() {
            let token = raw.substring(with: match.range)
            if depth == 1, previous == "{" || previous == ",", token.first == "\"",
               (try? decoder.decode(String.self, from: Data(token.utf8))) == "request",
               tokens.indices.contains(index + 2) {
                let value = raw.substring(with: tokens[index + 2].range)
                return value.range(of: #"^-?(0|[1-9][0-9]*)$"#, options: .regularExpression) == nil ? nil : value
            }
            if token == "{" || token == "[" { depth += 1 }
            if token == "}" || token == "]" { depth -= 1 }
            previous = token
        }
        return nil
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
            "stageOpen": state.stageOpen
        ])
    }

    static func refusalLine(_ refusal: Refusal) -> Data {
        var fields: [String: Any] = ["type": "error", "error": refusal.rawValue]
        if refusal == .unsupportedProtocol { fields["protocol"] = version }
        return line(fields)
    }

    static func resultLine(request: String, ok: Bool) -> Data {
        let error = ok ? "" : #","error":"unknown-scene""#
        return Data((#"{"type":"result","request":\#(request),"ok":\#(ok)\#(error)}"# + "\n").utf8)
    }

    private static func line(_ fields: [String: Any]) -> Data {
        // All fields are JSON values.
        var data = try! JSONSerialization.data(withJSONObject: fields)
        data.append(0x0A)
        return data
    }
}
