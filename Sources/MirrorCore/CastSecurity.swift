import CryptoKit
import Foundation

/// Pairing and encryption for Mirror Wall Cast ("Pairing and encryption" in
/// docs/mirror-wall-cast.md). The Windows app and the Android app do exactly the same; the tests
/// hold all three to the same test values.
///
/// Keys are P-256. A public key travels as its 65-byte uncompressed point; signatures are ECDSA with
/// SHA-256 in DER; the session keys come from ECDH of the two one-time keys, through HKDF-SHA256;
/// messages are sealed with AES-256-GCM.
public enum CastSecurity {
    /// A pairing code is 0 to 999999, shown as six digits; it's checked one bit a round.
    public static let codeLimit = 1_000_000
    public static let codeRounds = 20
    public static let nonceSize = 16
    public static let commitmentSize = 32

    public enum ConnectionDecision: Equatable {
        case plain
        case secure(paired: Bool)
        case pairingRequired
        case pairedPhoneRequiresEncryption
    }

    /// A saved key or device ID keeps the connection encrypted. Only recognition on both sides
    /// lets the phone skip the code; it still has to prove it holds the saved key.
    public static func connectionDecision(
        for hello: CastHello, requirePairing: Bool, pairedKeys: Set<String>,
        pairedDeviceIDs: Set<String>, computerFingerprint: String
    ) -> ConnectionDecision {
        let knownDevice = pairedDeviceIDs.contains(hello.deviceID)
        guard hello.protocol >= 2, let offer = hello.secure else {
            if requirePairing { return .pairingRequired }
            if knownDevice { return .pairedPhoneRequiresEncryption }
            return .plain
        }
        let held = pairedKeys.contains(offer.key)
        guard requirePairing || offer.require == true || held || knownDevice else { return .plain }
        return .secure(paired: held && offer.known?.contains(computerFingerprint) == true)
    }

    private static let transcriptLabel = Array("Mirror Wall Cast secure 1".utf8)
    private static let keysLabel = Array("Mirror Wall Cast keys 1".utf8)
    private static let phoneLabel = Array("Mirror Wall Cast pair phone".utf8)
    private static let computerLabel = Array("Mirror Wall Cast pair computer".utf8)

    public enum Failure: Error, Equatable {
        case badKey
        case badSignature
        case badCommitment
        case cannotOpen
    }

    /// A public key from its 65-byte uncompressed point. Throws if it isn't a point on P-256.
    public static func signingKey(_ bytes: [UInt8]) throws -> P256.Signing.PublicKey {
        guard bytes.count == 65, bytes[0] == 4 else { throw Failure.badKey }
        do { return try P256.Signing.PublicKey(x963Representation: bytes) } catch { throw Failure.badKey }
    }

    /// What the computer signs: the hello exactly as the phone sent it, and the computer's two keys.
    public static func transcript1(hello: [UInt8], computerKey: [UInt8], computerEphemeral: [UInt8]) -> [UInt8] {
        sha256(transcriptLabel, length(hello.count), hello, computerKey, computerEphemeral)
    }

    /// What the phone signs, and the session keys' salt: the first transcript and the computer's
    /// signature.
    public static func transcript2(_ transcript1: [UInt8], computerSignature: [UInt8]) -> [UInt8] {
        sha256(transcript1, length(computerSignature.count), computerSignature)
    }

    /// An ECDSA signature (DER) over `data`.
    public static func sign(_ key: P256.Signing.PrivateKey, _ data: [UInt8]) throws -> [UInt8] {
        Array(try key.signature(for: data).derRepresentation)
    }

    /// Whether `signature` (DER) is `key`'s over `data`. False for anything malformed.
    public static func verify(key: [UInt8], signature: [UInt8], data: [UInt8]) -> Bool {
        guard let publicKey = try? signingKey(key),
              let parsed = try? P256.Signing.ECDSASignature(derRepresentation: signature) else { return false }
        return publicKey.isValidSignature(parsed, for: data)
    }

    /// ECDH: the shared point's x coordinate, 32 bytes.
    public static func sharedSecret(_ own: P256.KeyAgreement.PrivateKey, other: [UInt8]) throws -> [UInt8] {
        guard other.count == 65, other[0] == 4,
              let key = try? P256.KeyAgreement.PublicKey(x963Representation: other) else { throw Failure.badKey }
        let secret = try own.sharedSecretFromKeyAgreement(with: key)
        return secret.withUnsafeBytes { Array($0) }
    }

    public struct SessionKeys: Equatable {
        public var phoneToComputer: [UInt8]
        public var computerToPhone: [UInt8]
    }

    public static func sessionKeys(sharedSecret: [UInt8], transcript2: [UInt8]) -> SessionKeys {
        let key = HKDF<SHA256>.deriveKey(
            inputKeyMaterial: SymmetricKey(data: sharedSecret),
            salt: transcript2,
            info: keysLabel,
            outputByteCount: 64
        )
        let bytes = key.withUnsafeBytes { Array($0) }
        return SessionKeys(phoneToComputer: Array(bytes[0..<32]), computerToPhone: Array(bytes[32..<64]))
    }

    /// The bit of the pairing code checked in `round` (0 to 19, lowest bit first).
    public static func codeBit(_ code: Int, round: Int) -> UInt8 {
        UInt8((code >> round) & 1)
    }

    /// One side's commitment to a bit of the code, binding both long-term keys.
    public static func commitment(fromPhone: Bool, nonce: [UInt8], phoneKey: [UInt8], computerKey: [UInt8], round: Int, bit: UInt8) -> [UInt8] {
        let message = (fromPhone ? phoneLabel : computerLabel) + phoneKey + computerKey + [UInt8(truncatingIfNeeded: round), bit]
        return Array(HMAC<SHA256>.authenticationCode(for: message, using: SymmetricKey(data: nonce)))
    }

    public static func newNonce() -> [UInt8] {
        var generator = SystemRandomNumberGenerator()
        return (0..<nonceSize).map { _ in UInt8.random(in: 0...255, using: &generator) }
    }

    /// A new pairing code, 0 to 999999.
    public static func newCode() -> Int {
        var generator = SystemRandomNumberGenerator()
        return Int.random(in: 0..<codeLimit, using: &generator)
    }

    /// The code as shown: six digits in two groups, "012 345".
    public static func formatCode(_ code: Int) -> String {
        let digits = String(format: "%06d", code)
        return "\(digits.prefix(3)) \(digits.suffix(3))"
    }

    /// What the pairing window's QR code says; Mirror Wall Cast scans it instead of the code being typed.
    public static func pairLink(code: Int) -> String {
        "mirrorwall://pair?code=" + String(format: "%06d", code)
    }

    /// A short ID for a computer's key, so the phone can say which computers it knows.
    public static func fingerprint(_ key: [UInt8]) -> [UInt8] {
        Array(SHA256.hash(data: key).prefix(8))
    }

    private static func sha256(_ parts: [UInt8]...) -> [UInt8] {
        var hash = SHA256()
        for part in parts { hash.update(data: part) }
        return Array(hash.finalize())
    }

    private static func length(_ count: Int) -> [UInt8] {
        withUnsafeBytes(of: UInt32(count).bigEndian, Array.init)
    }
}

/// Seals or opens one direction's messages: AES-256-GCM, the nonce counting up from 0.
/// Not thread-safe: one queue per direction.
public final class CastChannel {
    private let key: SymmetricKey
    private var counter: UInt64 = 0

    public init(key: [UInt8]) {
        self.key = SymmetricKey(data: key)
    }

    public func seal(_ plain: [UInt8]) throws -> [UInt8] {
        let box = try AES.GCM.seal(plain, using: key, nonce: nextNonce())
        return Array(box.ciphertext) + Array(box.tag)
    }

    public func open(_ sealed: [UInt8]) throws -> [UInt8] {
        guard sealed.count >= 16 else { throw CastSecurity.Failure.cannotOpen }
        do {
            let box = try AES.GCM.SealedBox(nonce: nextNonce(), ciphertext: Array(sealed.dropLast(16)), tag: Array(sealed.suffix(16)))
            return Array(try AES.GCM.open(box, using: key))
        } catch {
            throw CastSecurity.Failure.cannotOpen
        }
    }

    private func nextNonce() throws -> AES.GCM.Nonce {
        let bytes: [UInt8] = [0, 0, 0, 0] + withUnsafeBytes(of: counter.bigEndian, Array.init)
        counter += 1
        return try AES.GCM.Nonce(data: bytes)
    }
}
