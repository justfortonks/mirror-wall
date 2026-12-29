import CoreFoundation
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
        case switchScene(request: Int32, scene: UUID)
        case ignored
        case refused(Refusal)
    }

    private struct Fields: Decodable {
        let type: String
        let version: Int?
        let token: String?
        let scene: UUID?
        let request: Int32?

        enum CodingKeys: String, CodingKey {
            case type, token, scene, request
            case version = "protocol"
        }

        init(from decoder: Decoder) throws {
            let object = try decoder.container(keyedBy: CodingKeys.self)
            type = try object.decode(String.self, forKey: .type)
            version = try? object.decode(Int.self, forKey: .version)
            token = try? object.decode(String.self, forKey: .token)
            scene = try? object.decode(UUID.self, forKey: .scene)
            request = try? object.decode(Int32.self, forKey: .request)
        }
    }

    static func parse(_ line: Data, token: String, authenticated: Bool) -> Message {
        guard line.count <= lineLimit, !line.contains(0), String(data: line, encoding: .utf8) != nil,
              let fields = try? JSONDecoder().decode(Fields.self, from: line) else { return .refused(.badMessage) }

        if !authenticated {
            guard fields.type == "hello" else { return .refused(.badMessage) }
            guard fields.version == version else { return .refused(.unsupportedProtocol) }
            guard let supplied = fields.token, tokenMatches(supplied, token) else {
                return .refused(.unauthorized)
            }
            return .hello
        }

        guard fields.type == "switch" else { return .ignored }
        // JSONDecoder also accepts decimal and exponent forms for integer fields.
        guard let id = fields.scene, let request = fields.request, request >= 0,
              let object = try? JSONSerialization.jsonObject(with: line) as? [String: Any],
              let number = object["request"] as? NSNumber, CFGetTypeID(number) == CFNumberGetTypeID(),
              !CFNumberIsFloatType(number), number.int64Value == Int64(request) else {
            return .refused(.badMessage)
        }
        return .switchScene(request: request, scene: id)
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

    static func resultLine(request: Int32, ok: Bool) -> Data {
        var fields: [String: Any] = ["type": "result", "request": request, "ok": ok]
        if !ok { fields["error"] = "unknown-scene" }
        return line(fields)
    }

    private static func line(_ fields: [String: Any]) -> Data {
        // All fields are JSON values.
        var data = try! JSONSerialization.data(withJSONObject: fields)
        data.append(0x0A)
        return data
    }
}
