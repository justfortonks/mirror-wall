package com.justfortonks.mirrorwall.cast

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.security.GeneralSecurityException

/**
 * Pairing and encryption against fixed test values. The Mac (CastSecurityTests) and Windows
 * (CastSecurityTests.cs) tests use the same values, so the three apps agree byte for byte.
 */
class CastSecurityTest {
    private fun hex(text: String): ByteArray = text.chunked(2).map { it.toInt(16).toByte() }.toByteArray()

    private val phoneStaticPrivate = hex("1f2e3d4c5b6a79881f2e3d4c5b6a79881f2e3d4c5b6a79881f2e3d4c5b6a7988")
    private val phoneStatic = hex("04bd7c73b88b2e9b4ceda62022b2da8be13193a5b56edc26e7df7842e24cd0b5eb0605ada7bda83ac6a2b80d7e314040fa47ff16b83bac85cedb014451bb7ce71a")
    private val computerStatic = hex("04160b0615159ebbdf7fd4b1194d42b2986c6b2cccad799521b8b326292b6419b393a20e124ad2a56ecea74f8dae84d8d91d0f5ac4a33f221226d1681cd12552ca")
    private val phoneEphemeralPrivate = hex("3c4d5e6f708192a3b4c5d6e7f8091a2b3c4d5e6f708192a3b4c5d6e7f8091a2b")
    private val phoneEphemeral = hex("04d4e95bc5425dc08b0a8cc533b88484b4ae8b47394b5dabfb952ddd0c70b64c4df075e7aef6442ff15fde787a01dae0ce23efcac388ab0615af08b68b19007a5a")
    private val computerEphemeralPrivate = hex("5a6b7c8d9eafb0c1d2e3f405162738495a6b7c8d9eafb0c1d2e3f40516273849")
    private val computerEphemeral = hex("040132b87429f06441e250ca72618ab444279ff4f25f9a7e989e0161deaeae06e06feb1e62948c423902653dbf92296a86b781bf9b8121186eb086501787c1ecd0")
    private val hello = """{"protocol":2,"name":"HC50","model":"Zebra HC50","deviceID":"android-test"}""".toByteArray()
    private val th1 = hex("1550153c87ce3dd6e6b501a9201fbbeb8cce936f38885615411b843f9498478e")
    private val computerSignature = hex("3046022100d28a5476a03a6bec1af2b21a4f572c3bf207babf8eed73379a71fae682dc544f022100a1d344a83e61193c9faa25af6ffeebd351baf2c510389bceec5966c55423d3d2")
    private val th2 = hex("c82cd5a3d2e105c5b19fa5377ce1b3f750c0f7f39c20cb0d6bc934d8606695a4")
    private val phoneSignature = hex("3046022100b3e576dbafdb13c3247b6e058361cc9ef872c99626bee3601752ca310c2a361f0221008d17f20cd98f767de46cbf7299f3d140210e1e8104a5a373d1424e1b025a7bfe")
    private val shared = hex("d8ec2df5e0704e49ce936d31226f41cb9f4fbadae8fc40bcf21a65142eef4ddf")
    private val phoneToComputer = hex("685fd9a840e77270b28b95f1a20d091f760b35c97ad44d2afd35246cafff04ae")
    private val computerToPhone = hex("300082a504bcbdf7ad35435f3d8bfa743ce389ea413f37337795853b1e963ad4")

    @Test
    fun readsAndWritesPublicKeys() {
        val key = CastSecurity.publicKey(phoneStatic)
        assertArrayEquals(phoneStatic, CastSecurity.publicKeyBytes(key))
        val fresh = CastSecurity.newKeyPair()
        assertArrayEquals(
            CastSecurity.publicKeyBytes(fresh.public),
            CastSecurity.publicKeyBytes(CastSecurity.publicKey(CastSecurity.publicKeyBytes(fresh.public))),
        )
    }

    @Test(expected = GeneralSecurityException::class)
    fun refusesAPointOffTheCurve() {
        val bad = phoneStatic.copyOf()
        bad[64] = (bad[64].toInt() xor 1).toByte()
        CastSecurity.publicKey(bad)
    }

    @Test
    fun matchesTheTranscripts() {
        assertArrayEquals(th1, CastSecurity.transcript1(hello, computerStatic, computerEphemeral))
        assertArrayEquals(th2, CastSecurity.transcript2(th1, computerSignature))
    }

    @Test
    fun checksSignatures() {
        assertTrue(CastSecurity.verify(computerStatic, computerSignature, th1))
        assertTrue(CastSecurity.verify(phoneStatic, phoneSignature, th2))
        assertFalse(CastSecurity.verify(phoneStatic, computerSignature, th1))
        assertFalse(CastSecurity.verify(computerStatic, computerSignature, th2))
        assertFalse(CastSecurity.verify(computerStatic, byteArrayOf(1, 2, 3), th1))
        val mine = CastSecurity.sign(CastSecurity.privateKey(phoneStaticPrivate), th2)
        assertTrue(CastSecurity.verify(phoneStatic, mine, th2))
    }

    @Test
    fun agreesOnTheSessionKeys() {
        val phoneSide = CastSecurity.sharedSecret(CastSecurity.privateKey(phoneEphemeralPrivate), computerEphemeral)
        val computerSide = CastSecurity.sharedSecret(CastSecurity.privateKey(computerEphemeralPrivate), phoneEphemeral)
        assertArrayEquals(shared, phoneSide)
        assertArrayEquals(shared, computerSide)
        val keys = CastSecurity.sessionKeys(shared, th2)
        assertArrayEquals(phoneToComputer, keys.phoneToComputer)
        assertArrayEquals(computerToPhone, keys.computerToPhone)
    }

    @Test
    fun sealsAndOpensMessages() {
        val heartbeat = CastProtocol.message(CastProtocol.HEARTBEAT)
        val phone = CastSecurity.Channel(phoneToComputer)
        assertArrayEquals(hex("053a559643550b60a0edff5195a79f183b327779b7"), phone.seal(heartbeat))
        assertArrayEquals(hex("cb0897f03cd6aacf9cbbb92936aec7c4b830c24a65"), phone.seal(heartbeat))
        val welcome = hex("810000002a7b22736c6f74223a224d6972726f722057616c6c2031222c226d61784672616d6552617465223a33307d")
        val fromComputer = CastSecurity.Channel(computerToPhone)
        val sealedWelcome = hex("fadba6610489645d542b9aaea03640cee12d35afff8262b3b6878b034085ceeb5305dc01bf49bbfe4358b40ff644818cd9c5e3515620adef5808d486d69f61")
        assertArrayEquals(welcome, fromComputer.open(sealedWelcome))
    }

    @Test(expected = GeneralSecurityException::class)
    fun refusesATamperedMessage() {
        val sealed = hex("053a559643550b60a0edff5195a79f183b327779b7")
        sealed[0] = (sealed[0].toInt() xor 1).toByte()
        CastSecurity.Channel(phoneToComputer).open(sealed)
    }

    @Test
    fun commitsToTheCode() {
        val bits = (0 until CastSecurity.CODE_ROUNDS).joinToString("") { CastSecurity.codeBit(123456, it).toString() }
        assertEquals("00000010010001111000", bits)
        assertArrayEquals(
            hex("5c037b88df1f8bbccf76c8aaa20ec0e63fce738eb5d0a2b14a433a4df548d662"),
            CastSecurity.commitment(true, hex("00112233445566778899aabbccddeeff"), phoneStatic, computerStatic, 0, 0),
        )
        assertArrayEquals(
            hex("f0b3dde62edc5b41ca267f83f9011c51b81f981ae0926f13ce69b35cb82577b8"),
            CastSecurity.commitment(false, hex("ffeeddccbbaa99887766554433221100"), phoneStatic, computerStatic, 5, 0),
        )
    }

    @Test
    fun readsTypedCodes() {
        assertEquals(123456, CastSecurity.parseCode("123 456"))
        assertEquals(7, CastSecurity.parseCode("000007"))
        assertNull(CastSecurity.parseCode("12345"))
        assertNull(CastSecurity.parseCode("12345a"))
    }

    @Test
    fun readsASecureAnswerAndWholeMessages() {
        val payload = """{"key":"a","ephemeral":"b","signature":"c","paired":false,"computer":"Studio Mac"}""".toByteArray()
        val answer = CastProtocol.readAnswer(
            java.io.DataInputStream(java.io.ByteArrayInputStream(CastProtocol.message(0x90, byteArrayOf(1)) + CastProtocol.message(CastProtocol.SECURE, payload))),
        )
        assertEquals(CastProtocol.SECURE, answer.type)
        val ping = CastProtocol.decode(CastProtocol.message(CastProtocol.PING, byteArrayOf(1, 2, 3, 4, 5, 6, 7, 8)))
        assertEquals(CastProtocol.PING, ping.type)
        assertArrayEquals(byteArrayOf(1, 2, 3, 4, 5, 6, 7, 8), ping.payload)
    }

    @Test(expected = java.io.IOException::class)
    fun refusesAMessageWithTheWrongLength() {
        CastProtocol.decode(byteArrayOf(0x05, 0, 0, 0, 2, 1))
    }

    @Test
    fun readsThePairingLink() {
        assertEquals(123456, PairLink.parse("mirrorwall://pair?code=123456"))
        assertEquals(42, PairLink.parse("mirrorwall://pair?code=000042&slot=Mirror%20Wall%201"))
        assertNull(PairLink.parse("mirrorwall://connect?host=10.0.0.5&port=7350"))
        assertNull(PairLink.parse("mirrorwall://pair?code=12"))
    }
}
