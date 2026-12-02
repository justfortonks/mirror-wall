package com.justfortonks.mirrorwall.cast

import java.math.BigInteger
import java.nio.ByteBuffer
import java.security.AlgorithmParameters
import java.security.GeneralSecurityException
import java.security.KeyFactory
import java.security.KeyPair
import java.security.KeyPairGenerator
import java.security.MessageDigest
import java.security.PrivateKey
import java.security.PublicKey
import java.security.SecureRandom
import java.security.Signature
import java.security.interfaces.ECPublicKey
import java.security.spec.ECGenParameterSpec
import java.security.spec.ECParameterSpec
import java.security.spec.ECPoint
import java.security.spec.ECPrivateKeySpec
import java.security.spec.ECPublicKeySpec
import javax.crypto.KeyAgreement
import javax.crypto.Mac
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/**
 * Pairing and encryption for Mirror Wall Cast, as the Mac and Windows apps do it ("Pairing and
 * encryption" in docs/mirror-wall-cast.md). Plain Java cryptography, so the tests run off the phone
 * against the same test values as the Mac and Windows tests.
 *
 * Keys are P-256. A public key travels as its 65-byte uncompressed point; signatures are ECDSA with
 * SHA-256 in DER; the session keys come from ECDH of the two one-time keys, through HKDF-SHA256;
 * messages are sealed with AES-256-GCM.
 */
object CastSecurity {
    /** A pairing code is 0 to 999999, shown as six digits; it's checked one bit a round. */
    const val CODE_LIMIT = 1_000_000
    const val CODE_ROUNDS = 20
    const val NONCE_SIZE = 16
    const val COMMITMENT_SIZE = 32

    private val transcriptLabel = "Mirror Wall Cast secure 1".toByteArray()
    private val keysLabel = "Mirror Wall Cast keys 1".toByteArray()
    private val phoneLabel = "Mirror Wall Cast pair phone".toByteArray()
    private val computerLabel = "Mirror Wall Cast pair computer".toByteArray()

    private val random = SecureRandom()

    // P-256: y² = x³ - 3x + b over p.
    private val p = BigInteger("ffffffff00000001000000000000000000000000ffffffffffffffffffffffff", 16)
    private val b = BigInteger("5ac635d8aa3a93e7b3ebbd55769886bc651d06b0cc53b0f63bce3c3e27d2604b", 16)

    private val curve: ECParameterSpec by lazy {
        AlgorithmParameters.getInstance("EC").run {
            init(ECGenParameterSpec("secp256r1"))
            getParameterSpec(ECParameterSpec::class.java)
        }
    }

    /** A new P-256 key pair, for a connection's one-time key (or a test). */
    fun newKeyPair(): KeyPair = KeyPairGenerator.getInstance("EC").run {
        initialize(ECGenParameterSpec("secp256r1"))
        generateKeyPair()
    }

    /** The 65-byte uncompressed point: 0x04, x, y. */
    fun publicKeyBytes(key: PublicKey): ByteArray {
        val point = (key as ECPublicKey).w
        return byteArrayOf(4) + fixed(point.affineX) + fixed(point.affineY)
    }

    /** A public key from its 65-byte uncompressed point. Throws if it isn't a point on P-256. */
    @Throws(GeneralSecurityException::class)
    fun publicKey(bytes: ByteArray): PublicKey {
        if (bytes.size != 65 || bytes[0] != 4.toByte()) throw GeneralSecurityException("not a P-256 key")
        val x = BigInteger(1, bytes.copyOfRange(1, 33))
        val y = BigInteger(1, bytes.copyOfRange(33, 65))
        if (x >= p || y >= p) throw GeneralSecurityException("not a P-256 key")
        val right = x.pow(3).subtract(x.multiply(BigInteger.valueOf(3))).add(b).mod(p)
        if (y.multiply(y).mod(p) != right) throw GeneralSecurityException("not a P-256 key")
        return KeyFactory.getInstance("EC").generatePublic(ECPublicKeySpec(ECPoint(x, y), curve))
    }

    /** A private key from its 32-byte scalar (tests). */
    fun privateKey(scalar: ByteArray): PrivateKey =
        KeyFactory.getInstance("EC").generatePrivate(ECPrivateKeySpec(BigInteger(1, scalar), curve))

    /** What the computer signs: the hello exactly as the phone sent it, and the computer's two keys. */
    fun transcript1(hello: ByteArray, computerKey: ByteArray, computerEphemeral: ByteArray): ByteArray =
        sha256(transcriptLabel, length(hello.size), hello, computerKey, computerEphemeral)

    /** What the phone signs, and the session keys' salt: the first transcript and the computer's signature. */
    fun transcript2(transcript1: ByteArray, computerSignature: ByteArray): ByteArray =
        sha256(transcript1, length(computerSignature.size), computerSignature)

    fun sign(key: PrivateKey, data: ByteArray): ByteArray = Signature.getInstance("SHA256withECDSA").run {
        initSign(key)
        update(data)
        sign()
    }

    /** Whether `signature` (DER) is `key`'s over `data`. False for anything malformed. */
    fun verify(key: ByteArray, signature: ByteArray, data: ByteArray): Boolean = try {
        Signature.getInstance("SHA256withECDSA").run {
            initVerify(publicKey(key))
            update(data)
            verify(signature)
        }
    } catch (_: GeneralSecurityException) {
        false
    } catch (_: IllegalArgumentException) {
        false
    }

    /** ECDH: the shared point's x coordinate, 32 bytes. */
    @Throws(GeneralSecurityException::class)
    fun sharedSecret(own: PrivateKey, other: ByteArray): ByteArray = KeyAgreement.getInstance("ECDH").run {
        init(own)
        doPhase(publicKey(other), true)
        generateSecret()
    }

    class SessionKeys(val phoneToComputer: ByteArray, val computerToPhone: ByteArray)

    fun sessionKeys(sharedSecret: ByteArray, transcript2: ByteArray): SessionKeys {
        val keys = hkdf(sharedSecret, transcript2, keysLabel, 64)
        return SessionKeys(keys.copyOfRange(0, 32), keys.copyOfRange(32, 64))
    }

    /** HKDF-SHA256 (RFC 5869). */
    fun hkdf(secret: ByteArray, salt: ByteArray, info: ByteArray, size: Int): ByteArray {
        val prk = hmac(salt, secret)
        val out = ByteArray(size)
        var block = ByteArray(0)
        var filled = 0
        var counter = 1
        while (filled < size) {
            block = hmac(prk, block + info + byteArrayOf(counter.toByte()))
            val take = minOf(block.size, size - filled)
            System.arraycopy(block, 0, out, filled, take)
            filled += take
            counter++
        }
        return out
    }

    /** The bit of the pairing code checked in `round` (0 to 19, lowest bit first). */
    fun codeBit(code: Int, round: Int): Int = (code shr round) and 1

    /** One side's commitment to a bit of the code, binding both long-term keys. */
    fun commitment(
        fromPhone: Boolean,
        nonce: ByteArray,
        phoneKey: ByteArray,
        computerKey: ByteArray,
        round: Int,
        bit: Int,
    ): ByteArray = hmac(
        nonce,
        (if (fromPhone) phoneLabel else computerLabel) + phoneKey + computerKey + byteArrayOf(round.toByte(), bit.toByte()),
    )

    fun newNonce(): ByteArray = ByteArray(NONCE_SIZE).also { random.nextBytes(it) }

    /** A short ID for a computer's key, so the phone can say which computers it knows. */
    fun fingerprint(key: ByteArray): ByteArray = sha256(key).copyOf(8)

    /** Parses typed or scanned digits ("123 456", "123456") into a code; null if it isn't six digits. */
    fun parseCode(text: String): Int? {
        val digits = text.filter { !it.isWhitespace() && it != '-' }
        if (digits.length != 6 || !digits.all { it in '0'..'9' }) return null
        return digits.toInt()
    }

    /**
     * Seals or opens one direction's messages: AES-256-GCM, the nonce counting up from 0. Not
     * thread-safe: one thread per direction.
     */
    class Channel(key: ByteArray) {
        private val key = SecretKeySpec(key, "AES")
        private var counter = 0L

        fun seal(plain: ByteArray): ByteArray = crypt(javax.crypto.Cipher.ENCRYPT_MODE, plain)

        @Throws(GeneralSecurityException::class)
        fun open(sealed: ByteArray): ByteArray = crypt(javax.crypto.Cipher.DECRYPT_MODE, sealed)

        private fun crypt(mode: Int, input: ByteArray): ByteArray {
            val nonce = ByteBuffer.allocate(12).putInt(0).putLong(counter++).array()
            return javax.crypto.Cipher.getInstance("AES/GCM/NoPadding").run {
                init(mode, key, GCMParameterSpec(128, nonce))
                doFinal(input)
            }
        }
    }

    private fun hmac(key: ByteArray, data: ByteArray): ByteArray = Mac.getInstance("HmacSHA256").run {
        init(SecretKeySpec(key, "HmacSHA256"))
        doFinal(data)
    }

    private fun sha256(vararg parts: ByteArray): ByteArray = MessageDigest.getInstance("SHA-256").run {
        parts.forEach { update(it) }
        digest()
    }

    private fun length(size: Int): ByteArray = ByteBuffer.allocate(4).putInt(size).array()

    private fun fixed(value: BigInteger): ByteArray {
        val bytes = value.toByteArray()
        return when {
            bytes.size == 32 -> bytes
            bytes.size > 32 -> bytes.copyOfRange(bytes.size - 32, bytes.size)
            else -> ByteArray(32 - bytes.size) + bytes
        }
    }
}
