import CryptoKit
import XCTest
@testable import MirrorCore

/// Pairing and encryption against fixed test values. The Windows (CastSecurityTests.cs) and Android
/// (CastSecurityTest.kt) tests use the same values, so the three apps agree byte for byte.
final class CastSecurityTests: XCTestCase {
    private func hex(_ text: String) -> [UInt8] {
        var bytes: [UInt8] = []
        var index = text.startIndex
        while index < text.endIndex {
            let next = text.index(index, offsetBy: 2)
            bytes.append(UInt8(text[index..<next], radix: 16)!)
            index = next
        }
        return bytes
    }

    private lazy var phoneStaticPrivate = hex("1f2e3d4c5b6a79881f2e3d4c5b6a79881f2e3d4c5b6a79881f2e3d4c5b6a7988")
    private lazy var phoneStatic = hex("04bd7c73b88b2e9b4ceda62022b2da8be13193a5b56edc26e7df7842e24cd0b5eb0605ada7bda83ac6a2b80d7e314040fa47ff16b83bac85cedb014451bb7ce71a")
    private lazy var computerStaticPrivate = hex("0a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f9")
    private lazy var computerStatic = hex("04160b0615159ebbdf7fd4b1194d42b2986c6b2cccad799521b8b326292b6419b393a20e124ad2a56ecea74f8dae84d8d91d0f5ac4a33f221226d1681cd12552ca")
    private lazy var phoneEphemeralPrivate = hex("3c4d5e6f708192a3b4c5d6e7f8091a2b3c4d5e6f708192a3b4c5d6e7f8091a2b")
    private lazy var phoneEphemeral = hex("04d4e95bc5425dc08b0a8cc533b88484b4ae8b47394b5dabfb952ddd0c70b64c4df075e7aef6442ff15fde787a01dae0ce23efcac388ab0615af08b68b19007a5a")
    private lazy var computerEphemeralPrivate = hex("5a6b7c8d9eafb0c1d2e3f405162738495a6b7c8d9eafb0c1d2e3f40516273849")
    private lazy var computerEphemeral = hex("040132b87429f06441e250ca72618ab444279ff4f25f9a7e989e0161deaeae06e06feb1e62948c423902653dbf92296a86b781bf9b8121186eb086501787c1ecd0")
    private let hello = Array(#"{"protocol":2,"name":"HC50","model":"Zebra HC50","deviceID":"android-test"}"#.utf8)
    private lazy var th1 = hex("1550153c87ce3dd6e6b501a9201fbbeb8cce936f38885615411b843f9498478e")
    private lazy var computerSignature = hex("3046022100d28a5476a03a6bec1af2b21a4f572c3bf207babf8eed73379a71fae682dc544f022100a1d344a83e61193c9faa25af6ffeebd351baf2c510389bceec5966c55423d3d2")
    private lazy var th2 = hex("c82cd5a3d2e105c5b19fa5377ce1b3f750c0f7f39c20cb0d6bc934d8606695a4")
    private lazy var phoneSignature = hex("3046022100b3e576dbafdb13c3247b6e058361cc9ef872c99626bee3601752ca310c2a361f0221008d17f20cd98f767de46cbf7299f3d140210e1e8104a5a373d1424e1b025a7bfe")
    private lazy var shared = hex("d8ec2df5e0704e49ce936d31226f41cb9f4fbadae8fc40bcf21a65142eef4ddf")
    private lazy var phoneToComputer = hex("685fd9a840e77270b28b95f1a20d091f760b35c97ad44d2afd35246cafff04ae")
    private lazy var computerToPhone = hex("300082a504bcbdf7ad35435f3d8bfa743ce389ea413f37337795853b1e963ad4")

    func testKeysTravelAsUncompressedPoints() throws {
        let key = try P256.Signing.PrivateKey(rawRepresentation: computerStaticPrivate)
        XCTAssertEqual(Array(key.publicKey.x963Representation), computerStatic)
        XCTAssertNoThrow(try CastSecurity.signingKey(phoneStatic))
        var bad = phoneStatic
        bad[64] ^= 1
        XCTAssertThrowsError(try CastSecurity.signingKey(bad))
        XCTAssertThrowsError(try CastSecurity.signingKey(Array(phoneStatic.prefix(33))))
    }

    func testMatchesTheTranscripts() {
        XCTAssertEqual(CastSecurity.transcript1(hello: hello, computerKey: computerStatic, computerEphemeral: computerEphemeral), th1)
        XCTAssertEqual(CastSecurity.transcript2(th1, computerSignature: computerSignature), th2)
    }

    func testChecksSignatures() throws {
        XCTAssertTrue(CastSecurity.verify(key: computerStatic, signature: computerSignature, data: th1))
        XCTAssertTrue(CastSecurity.verify(key: phoneStatic, signature: phoneSignature, data: th2))
        XCTAssertFalse(CastSecurity.verify(key: phoneStatic, signature: computerSignature, data: th1))
        XCTAssertFalse(CastSecurity.verify(key: computerStatic, signature: computerSignature, data: th2))
        XCTAssertFalse(CastSecurity.verify(key: computerStatic, signature: [1, 2, 3], data: th1))
        let mine = try CastSecurity.sign(try P256.Signing.PrivateKey(rawRepresentation: computerStaticPrivate), th1)
        XCTAssertTrue(CastSecurity.verify(key: computerStatic, signature: mine, data: th1))
    }

    func testAgreesOnTheSessionKeys() throws {
        let phoneSide = try CastSecurity.sharedSecret(try P256.KeyAgreement.PrivateKey(rawRepresentation: phoneEphemeralPrivate), other: computerEphemeral)
        let computerSide = try CastSecurity.sharedSecret(try P256.KeyAgreement.PrivateKey(rawRepresentation: computerEphemeralPrivate), other: phoneEphemeral)
        XCTAssertEqual(phoneSide, shared)
        XCTAssertEqual(computerSide, shared)
        let keys = CastSecurity.sessionKeys(sharedSecret: shared, transcript2: th2)
        XCTAssertEqual(keys.phoneToComputer, phoneToComputer)
        XCTAssertEqual(keys.computerToPhone, computerToPhone)
    }

    func testSealsAndOpensMessages() throws {
        let welcome = hex("810000002a7b22736c6f74223a224d6972726f722057616c6c2031222c226d61784672616d6552617465223a33307d")
        let toPhone = CastChannel(key: computerToPhone)
        XCTAssertEqual(try toPhone.seal(welcome), hex("fadba6610489645d542b9aaea03640cee12d35afff8262b3b6878b034085ceeb5305dc01bf49bbfe4358b40ff644818cd9c5e3515620adef5808d486d69f61"))
        let fromPhone = CastChannel(key: phoneToComputer)
        XCTAssertEqual(try fromPhone.open(hex("053a559643550b60a0edff5195a79f183b327779b7")), CastMessage.heartbeat.encoded())
        XCTAssertEqual(try fromPhone.open(hex("cb0897f03cd6aacf9cbbb92936aec7c4b830c24a65")), CastMessage.heartbeat.encoded())
        // The same message again (a replay) doesn't open: the counter has moved on.
        XCTAssertThrowsError(try fromPhone.open(hex("cb0897f03cd6aacf9cbbb92936aec7c4b830c24a65")))
        var tampered = hex("053a559643550b60a0edff5195a79f183b327779b7")
        tampered[0] ^= 1
        XCTAssertThrowsError(try CastChannel(key: phoneToComputer).open(tampered))
    }

    func testCommitsToTheCode() {
        let bits = (0..<CastSecurity.codeRounds).map { String(CastSecurity.codeBit(123456, round: $0)) }.joined()
        XCTAssertEqual(bits, "00000010010001111000")
        XCTAssertEqual(
            CastSecurity.commitment(fromPhone: true, nonce: hex("00112233445566778899aabbccddeeff"), phoneKey: phoneStatic, computerKey: computerStatic, round: 0, bit: 0),
            hex("5c037b88df1f8bbccf76c8aaa20ec0e63fce738eb5d0a2b14a433a4df548d662")
        )
        XCTAssertEqual(
            CastSecurity.commitment(fromPhone: false, nonce: hex("ffeeddccbbaa99887766554433221100"), phoneKey: phoneStatic, computerKey: computerStatic, round: 5, bit: 0),
            hex("f0b3dde62edc5b41ca267f83f9011c51b81f981ae0926f13ce69b35cb82577b8")
        )
        XCTAssertEqual(CastSecurity.formatCode(42), "000 042")
        XCTAssertEqual(CastSecurity.pairLink(code: 42), "mirrorwall://pair?code=000042")
    }

    func testReaderKeepsTheHelloAsSentAndRoundTripsTheNewMessages() throws {
        let reader = CastReader()
        let payload = hello
        let message = [CastMessageType.hello.rawValue] + withUnsafeBytes(of: UInt32(payload.count).bigEndian, Array.init) + payload
        _ = try reader.push(message)
        XCTAssertEqual(reader.helloPayload, hello)

        let secure = CastHello(protocol: 2, name: "HC50", model: "Zebra HC50", deviceID: "d", secure: CastHelloSecure(key: "a", ephemeral: "b", require: true, known: ["c"]))
        let messages: [CastMessage] = [
            .hello(secure),
            .secure(CastSecure(key: "k", ephemeral: "e", signature: "s", paired: false, computer: "Studio Mac")),
            .pairCommit(round: 3, commitment: Array(repeating: 7, count: 32)),
            .computerPairCommit(round: 3, commitment: Array(repeating: 8, count: 32)),
            .pairReveal(round: 3, nonce: Array(repeating: 9, count: 16)),
            .computerPairReveal(round: 3, nonce: Array(repeating: 10, count: 16)),
            .proof(phoneSignature),
            .sealed(Array(repeating: 1, count: 21)),
            .computerSealed(Array(repeating: 2, count: 30)),
        ]
        let decoded = try CastReader().push(messages.flatMap { $0.encoded() })
        XCTAssertEqual(decoded, messages)
        XCTAssertEqual(try CastReader.decodeMessage(CastMessage.heartbeat.encoded()), .heartbeat)
        XCTAssertThrowsError(try CastReader().push([0x09, 0, 0, 0, 2, 0, 1]))
    }

    /// A hello from an app before pairing has no `secure`, and Mirror Wall's JSON leaves it out too.
    func testAnOlderHelloHasNoKeys() throws {
        let json = String(decoding: CastMessage.hello(CastHello(name: "a", model: "b", deviceID: "c")).encoded().dropFirst(5), as: UTF8.self)
        XCTAssertFalse(json.contains("secure"), json)
    }
}
