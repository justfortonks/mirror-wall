import Foundation

/// The name and credentials a Lite receiver keeps for the life of the app.
public struct LiteReceiver {
    private static let prefix = "Mirror Wall - "
    public static let airPlayBasePorts = stride(from: UInt16(8310), through: 8390, by: 10)

    public let name: String
    public let deviceID: String
    public private(set) var pin: String
    public private(set) var failedAttempts = 0

    public init(computerName: String) {
        name = Self.name(for: computerName)
        var random = SystemRandomNumberGenerator()
        var bytes = (0..<6).map { _ in UInt8.random(in: .min ... .max, using: &random) }
        // A locally administered address, for a single device.
        bytes[0] = (bytes[0] & 0xFC) | 0x02
        deviceID = bytes.map { String(format: "%02X", $0) }.joined(separator: ":")
        pin = Self.makePIN()
    }

    public static func name(for computerName: String) -> String {
        let computer = fittingName(computerName, byteLimit: 50 - prefix.utf8.count)
        return prefix + (computer.isEmpty ? "Computer" : computer)
    }

    public static func formatPIN(_ value: Int) -> String {
        String(format: "%04d", value)
    }

    public static func makePIN(excluding previousPIN: String? = nil) -> String {
        var random = SystemRandomNumberGenerator()
        // Draw directly from the remaining values when rotating an existing PIN.
        if let previousPIN, let previous = Int(previousPIN), (0..<10_000).contains(previous) {
            let draw = Int.random(in: 0..<9_999, using: &random)
            return formatPIN(draw >= previous ? draw + 1 : draw)
        }
        return formatPIN(Int.random(in: 0..<10_000, using: &random))
    }

    /// Returns true when a new PIN needs to take effect in a fresh receiver.
    public mutating func authenticationFailed(isMirroring: Bool) -> Bool {
        guard !isMirroring else { return false }
        failedAttempts += 1
        guard failedAttempts == 5 else { return false }
        failedAttempts = 0
        pin = Self.makePIN(excluding: pin)
        return true
    }

    public func arguments(basePort: UInt16, rtpPort: UInt16) -> [String] {
        [
            "-n", name, "-nh", "-p", String(basePort), "-m", deviceID, "-vsync", "no",
            "-as", "0", "-d", "1", "-fps", "30", "-nc", "no", "-pw", pin,
            "-vrtp", "config-interval=1 ! udpsink sync=false host=127.0.0.1 port=\(rtpPort)",
        ]
    }
}

/// Keeps whole characters while fitting the UTF-8 limit used on the wire or in a file name.
func fittingName(_ name: String, byteLimit: Int) -> String {
    var bytes = 0
    return String(name.prefix { character in
        bytes += String(character).utf8.count
        return bytes <= byteLimit
    })
}
