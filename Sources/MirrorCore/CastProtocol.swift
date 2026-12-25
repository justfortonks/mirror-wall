import Foundation

public enum CastProtocol {
    public static let serviceType = "_mirrorwall._tcp"
    public static let ipsTXTKey = "ips"
}

/// Mirror Wall Cast: how the Android app sends its screen to a slot (see docs/mirror-wall-cast.md).
///
/// One TCP connection per phone. Every message is a one-byte type, a four-byte big-endian payload
/// length, then the payload. The phone says hello, waits for welcome (or busy), then sends video.
public enum CastMessageType: UInt8 {
    // Phone to Mac.
    case hello = 0x01
    case video = 0x02
    case paused = 0x03
    case resumed = 0x04
    case heartbeat = 0x05
    case bye = 0x06
    /// Answers a ping with the same payload, for measuring the round trip.
    case pong = 0x07
    /// Which way up the phone is held: one byte, quarter turns left from upright (0 to 3, as
    /// Android's display rotation). Sent when sharing starts and whenever it changes; phones from
    /// before 0.125 never send it.
    case orientation = 0x08
    /// Pairing (version 2): one round's commitment to a bit of the code, the round number then 32 bytes.
    case pairCommit = 0x09
    /// Pairing: the round number, then the 16-byte nonce behind the phone's commitment.
    case pairReveal = 0x0A
    /// The phone's signature (DER) over the second transcript, proving it holds its key.
    case proof = 0x0B
    /// Any other message, sealed (AES-256-GCM) with the phone-to-computer key.
    case sealed = 0x0C
    /// Version 3: the phone's recent log as UTF-8 text, saved with the computer's own logs
    /// (`PhoneLog`). An older Mirror Wall skips it.
    case log = 0x0D
    // Mac to phone.
    case welcome = 0x81
    case busy = 0x82
    /// Eight bytes the phone sends straight back in a pong.
    case ping = 0x84
    /// The computer's answer to a hello that asked for a secure connection (version 2).
    case secure = 0x85
    /// Pairing: the computer's commitment for a round, the round number then 32 bytes.
    case computerPairCommit = 0x86
    /// Pairing: the round number, then the 16-byte nonce behind the computer's commitment.
    case computerPairReveal = 0x87
    /// Any other message, sealed with the computer-to-phone key.
    case computerSealed = 0x88
}

/// The newest Mirror Wall Cast version this app speaks. See "Compatibility" in
/// docs/mirror-wall-cast.md before changing anything a phone or an older Mirror Wall relies on.
public let castProtocolVersion = 3

/// The phone's introduction.
public struct CastHello: Codable, Equatable {
    public var `protocol`: Int
    /// The phone's name, e.g. "HC50 Front Desk".
    public var name: String
    /// Maker and model, e.g. "Zebra HC50".
    public var model: String
    /// A stable ID the app makes for the phone, for the allow-list.
    public var deviceID: String
    /// From version 2: the phone's keys, offered for a secure connection. Absent from older apps.
    public var secure: CastHelloSecure?

    public init(protocol: Int = 1, name: String, model: String, deviceID: String, secure: CastHelloSecure? = nil) {
        self.protocol = `protocol`
        self.name = name
        self.model = model
        self.deviceID = deviceID
        self.secure = secure
    }
}

/// The keys a phone offers in its hello (version 2). Mirror Wall answers with `CastSecure` when it
/// requires pairing, when the phone does, or when it has the phone's key or device ID saved.
public struct CastHelloSecure: Codable, Equatable {
    /// The phone's long-term public key (65-byte uncompressed P-256 point), base64.
    public var key: String
    /// A one-time public key for this connection, base64.
    public var ephemeral: String
    /// The phone asks for a secure connection.
    public var require: Bool?
    /// The computers the phone is paired with: each key's `CastSecurity.fingerprint`, base64.
    public var known: [String]?

    public init(key: String, ephemeral: String, require: Bool? = nil, known: [String]? = nil) {
        self.key = key
        self.ephemeral = ephemeral
        self.require = require
        self.known = known
    }
}

/// The computer's half of a secure connection (version 2), sent instead of welcome.
public struct CastSecure: Codable, Equatable {
    /// The computer's long-term public key, base64.
    public var key: String
    /// Its one-time key for this connection, base64.
    public var ephemeral: String
    /// Its signature (DER, base64) over the first transcript.
    public var signature: String
    /// Whether both sides remember each other. If not, pairing comes next.
    public var paired: Bool
    /// The computer's name, shown on the phone while pairing.
    public var computer: String

    public init(key: String, ephemeral: String, signature: String, paired: Bool, computer: String) {
        self.key = key
        self.ephemeral = ephemeral
        self.signature = signature
        self.paired = paired
        self.computer = computer
    }
}

/// The Mac's answer to a hello.
public struct CastWelcome: Codable, Equatable {
    /// The newest protocol version this Mirror Wall speaks. Absent from versions before 0.93, which
    /// speak version 1. Each side uses the lower of the two versions.
    public var `protocol`: Int?
    /// The slot's name.
    public var slot: String
    /// The most frames a second the phone should send.
    public var maxFrameRate: Int
    /// Sharper Picture is on: send H.265 at up to 2160 pixels tall if the phone can.
    public var sharpPicture: Bool?

    public init(slot: String, maxFrameRate: Int, sharpPicture: Bool? = nil, protocol: Int? = castProtocolVersion) {
        self.protocol = `protocol`
        self.slot = slot
        self.maxFrameRate = maxFrameRate
        self.sharpPicture = sharpPicture
    }
}

/// Why the Mac turned a phone away, shown on the phone.
public struct CastBusy: Codable, Equatable {
    public var reason: String

    public init(reason: String) {
        self.reason = reason
    }
}

public enum CastMessage: Equatable {
    case hello(CastHello)
    /// One encoded picture (H.264 access unit, Annex B), captured at `captureMicros` on the phone's
    /// steady clock.
    case video(captureMicros: Int64, accessUnit: [UInt8])
    /// The phone's screen turned off.
    case paused
    case resumed
    case heartbeat
    case bye
    case pong(UInt64)
    /// Quarter turns left from upright: 1 is sideways with the phone's top on the left.
    case orientation(Int)
    case welcome(CastWelcome)
    case busy(CastBusy)
    case ping(UInt64)
    // Pairing and encryption (version 2).
    case pairCommit(round: Int, commitment: [UInt8])
    case pairReveal(round: Int, nonce: [UInt8])
    case proof([UInt8])
    case sealed([UInt8])
    /// The phone's log, as the bytes it sent (UTF-8 text; see `PhoneLog.text(from:)`).
    case log([UInt8])
    case secure(CastSecure)
    case computerPairCommit(round: Int, commitment: [UInt8])
    case computerPairReveal(round: Int, nonce: [UInt8])
    case computerSealed([UInt8])

    /// The message as sent over the connection.
    public func encoded() -> [UInt8] {
        let type: CastMessageType
        var payload: [UInt8] = []
        let encoder = JSONEncoder()
        switch self {
        case .hello(let hello):
            type = .hello
            payload = Array((try? encoder.encode(hello)) ?? Data())
        case .video(let micros, let accessUnit):
            type = .video
            payload = withUnsafeBytes(of: micros.bigEndian, Array.init) + accessUnit
        case .paused: type = .paused
        case .resumed: type = .resumed
        case .heartbeat: type = .heartbeat
        case .bye: type = .bye
        case .pong(let value):
            type = .pong
            payload = withUnsafeBytes(of: value.bigEndian, Array.init)
        case .ping(let value):
            type = .ping
            payload = withUnsafeBytes(of: value.bigEndian, Array.init)
        case .orientation(let turns):
            type = .orientation
            payload = [UInt8(turns & 3)]
        case .welcome(let welcome):
            type = .welcome
            payload = Array((try? encoder.encode(welcome)) ?? Data())
        case .busy(let busy):
            type = .busy
            payload = Array((try? encoder.encode(busy)) ?? Data())
        case .pairCommit(let round, let bytes):
            type = .pairCommit
            payload = [UInt8(truncatingIfNeeded: round)] + bytes
        case .pairReveal(let round, let bytes):
            type = .pairReveal
            payload = [UInt8(truncatingIfNeeded: round)] + bytes
        case .proof(let bytes):
            type = .proof
            payload = bytes
        case .sealed(let bytes):
            type = .sealed
            payload = bytes
        case .log(let bytes):
            type = .log
            payload = bytes
        case .secure(let secure):
            type = .secure
            payload = Array((try? encoder.encode(secure)) ?? Data())
        case .computerPairCommit(let round, let bytes):
            type = .computerPairCommit
            payload = [UInt8(truncatingIfNeeded: round)] + bytes
        case .computerPairReveal(let round, let bytes):
            type = .computerPairReveal
            payload = [UInt8(truncatingIfNeeded: round)] + bytes
        case .computerSealed(let bytes):
            type = .computerSealed
            payload = bytes
        }
        let length = UInt32(payload.count).bigEndian
        return [type.rawValue] + withUnsafeBytes(of: length, Array.init) + payload
    }
}

/// Splits a Mirror Wall Cast byte stream into messages, however the bytes arrive.
///
/// Not thread-safe: feed it from one thread.
public final class CastReader {
    public enum Failure: Error, Equatable {
        case tooLarge(Int)
        case malformed(UInt8)
    }

    /// No picture comes anywhere near this; anything bigger means the stream is out of step.
    public static let maxPayload = 16 << 20
    public var payloadLimit: Int
    /// The last hello's payload exactly as it came, which a secure connection's transcript covers.
    public private(set) var helloPayload: [UInt8]?
    private var buffer: [UInt8] = []
    private var start = 0

    public init(payloadLimit: Int = CastReader.maxPayload) {
        self.payloadLimit = payloadLimit
    }

    /// Call after the connection has used the hello to decide its handshake.
    public func discardHelloPayload() {
        helloPayload = nil
    }

    /// Adds bytes and returns the messages they complete. Unknown message types are skipped, so a
    /// newer phone app can add messages. Throws if the stream can't be followed any more.
    public func push(_ bytes: [UInt8]) throws -> [CastMessage] {
        buffer.append(contentsOf: bytes)
        var messages: [CastMessage] = []
        while buffer.count - start >= 5 {
            let type = buffer[start]
            let length = buffer[(start + 1)...(start + 4)].reduce(0) { $0 << 8 | Int($1) }
            guard length <= payloadLimit else { throw Failure.tooLarge(length) }
            guard buffer.count - start >= 5 + length else { break }
            let payload = Array(buffer[(start + 5)..<(start + 5 + length)])
            start += 5 + length
            if type == CastMessageType.hello.rawValue { helloPayload = payload }
            if let message = try Self.decode(type: type, payload: payload) {
                messages.append(message)
            }
        }
        // Drop what's been read once it's worth the copy.
        if start > 1 << 16 || start == buffer.count {
            buffer.removeFirst(start)
            start = 0
        }
        return messages
    }

    /// One whole message (as a sealed message holds), or nil for a type this app doesn't know.
    public static func decodeMessage(_ bytes: [UInt8]) throws -> CastMessage? {
        guard bytes.count >= 5 else { throw Failure.malformed(bytes.first ?? 0) }
        let length = bytes[1...4].reduce(0) { $0 << 8 | Int($1) }
        guard length == bytes.count - 5 else { throw Failure.malformed(bytes[0]) }
        return try decode(type: bytes[0], payload: Array(bytes[5...]))
    }

    private static func decode(type rawType: UInt8, payload: [UInt8]) throws -> CastMessage? {
        guard let type = CastMessageType(rawValue: rawType) else { return nil }
        let decoder = JSONDecoder()
        do {
            switch type {
            case .hello: return .hello(try decoder.decode(CastHello.self, from: Data(payload)))
            case .welcome: return .welcome(try decoder.decode(CastWelcome.self, from: Data(payload)))
            case .busy: return .busy(try decoder.decode(CastBusy.self, from: Data(payload)))
            case .video:
                guard payload.count >= 8 else { throw Failure.malformed(rawType) }
                let micros = payload[0..<8].reduce(Int64(0)) { $0 << 8 | Int64($1) }
                return .video(captureMicros: micros, accessUnit: Array(payload[8...]))
            case .paused: return .paused
            case .resumed: return .resumed
            case .heartbeat: return .heartbeat
            case .bye: return .bye
            case .pong, .ping:
                guard payload.count == 8 else { throw Failure.malformed(rawType) }
                let value = payload.reduce(UInt64(0)) { $0 << 8 | UInt64($1) }
                return type == .pong ? .pong(value) : .ping(value)
            case .orientation:
                guard let turns = payload.first else { throw Failure.malformed(rawType) }
                return .orientation(Int(turns & 3))
            case .secure: return .secure(try decoder.decode(CastSecure.self, from: Data(payload)))
            case .pairCommit, .computerPairCommit:
                guard payload.count == 1 + CastSecurity.commitmentSize else { throw Failure.malformed(rawType) }
                let round = Int(payload[0])
                let bytes = Array(payload[1...])
                return type == .pairCommit ? .pairCommit(round: round, commitment: bytes) : .computerPairCommit(round: round, commitment: bytes)
            case .pairReveal, .computerPairReveal:
                guard payload.count == 1 + CastSecurity.nonceSize else { throw Failure.malformed(rawType) }
                let round = Int(payload[0])
                let bytes = Array(payload[1...])
                return type == .pairReveal ? .pairReveal(round: round, nonce: bytes) : .computerPairReveal(round: round, nonce: bytes)
            case .proof:
                guard !payload.isEmpty, payload.count <= 128 else { throw Failure.malformed(rawType) }
                return .proof(payload)
            case .log: return .log(payload)
            case .sealed, .computerSealed:
                guard payload.count >= 16 else { throw Failure.malformed(rawType) }
                return type == .sealed ? .sealed(payload) : .computerSealed(payload)
            }
        } catch let failure as Failure {
            throw failure
        } catch {
            throw Failure.malformed(rawType)
        }
    }
}

/// The NAL units in an Annex B byte stream (each after a 00 00 01 or 00 00 00 01 start code),
/// without their start codes.
public func annexBNALUnits(_ bytes: [UInt8]) -> [[UInt8]] {
    var units: [[UInt8]] = []
    var unitStart: Int?
    var index = 0
    while index + 2 < bytes.count {
        if bytes[index] == 0, bytes[index + 1] == 0, bytes[index + 2] == 1 {
            if let unitStart {
                var end = index
                // A four-byte start code's leading zero belongs to it, not to the unit before.
                if end > unitStart, bytes[end - 1] == 0 { end -= 1 }
                if end > unitStart { units.append(Array(bytes[unitStart..<end])) }
            }
            index += 3
            unitStart = index
        } else {
            index += 1
        }
    }
    if let unitStart, unitStart < bytes.count {
        units.append(Array(bytes[unitStart...]))
    }
    return units
}

/// The codec of a frame that starts with a parameter set (every keyframe from the phone does):
/// an H.264 SPS, or an H.265 VPS or SPS. Nil for other frames.
///
/// An H.265 header is matched on both its bytes (layer 0, temporal ID 1), because its first byte
/// alone can be an ordinary H.264 picture's: 0x41 is both an H.265 VPS and an H.264 P slice.
public func castCodec(of nalUnits: [[UInt8]]) -> VideoCodec? {
    guard let first = nalUnits.first, first.count >= 2 else { return nil }
    if first[0] & 0x80 == 0, first[0] & 0x1F == H264NALType.sps.rawValue, first[0] & 0x60 != 0 {
        return .h264
    }
    if (first[0] == HEVCNALType.vps << 1 || first[0] == HEVCNALType.sps << 1), first[1] == 0x01 {
        return .hevc
    }
    return nil
}

/// Converts the phone's capture time to the 90 kHz clock the renderer and recorder use for RTP.
public func castRTPTimestamp(captureMicros: Int64) -> UInt32 {
    UInt32(truncatingIfNeeded: captureMicros &* 9 / 100)
}
