package com.justfortonks.mirrorwall.cast

import java.io.DataInputStream
import java.io.IOException
import java.nio.ByteBuffer

/**
 * Mirror Wall Cast, as the Mac and Windows apps speak it (docs/mirror-wall-cast.md).
 *
 * Every message is a one-byte type, a four-byte big-endian payload length, then the payload.
 */
object CastProtocol {
    /**
     * The newest protocol version this app speaks. Read "Compatibility" in docs/mirror-wall-cast.md
     * before changing anything an older or newer Mirror Wall relies on.
     */
    const val VERSION = 3

    /** The first version whose Mirror Walls save the log message; older ones would only skip it. */
    const val LOG_VERSION = 3

    // Phone to Mirror Wall.
    const val HELLO = 0x01
    const val VIDEO = 0x02
    const val PAUSED = 0x03
    const val RESUMED = 0x04
    const val HEARTBEAT = 0x05
    const val BYE = 0x06
    const val PONG = 0x07
    /** One byte: quarter turns left from upright (Display.getRotation()), sent when it changes. */
    const val ORIENTATION = 0x08
    // Pairing and encryption (version 2): "Pairing and encryption" in docs/mirror-wall-cast.md.
    /** The round number, then this phone's 32-byte commitment to that bit of the code. */
    const val PAIR_COMMIT = 0x09
    /** The round number, then the 16-byte nonce behind this phone's commitment. */
    const val PAIR_REVEAL = 0x0A
    /** This phone's signature over the second transcript. */
    const val PROOF = 0x0B
    /** Any other message, sealed with the phone-to-computer key. */
    const val SEALED = 0x0C
    /** Version 3: the phone's recent log as UTF-8 text, which Mirror Wall saves with its own logs. */
    const val LOG = 0x0D

    // Mirror Wall to phone.
    const val WELCOME = 0x81
    const val BUSY = 0x82
    const val PING = 0x84
    /** JSON: the computer's keys and signature, sent instead of welcome when the connection is secured. */
    const val SECURE = 0x85
    const val COMPUTER_PAIR_COMMIT = 0x86
    const val COMPUTER_PAIR_REVEAL = 0x87
    /** Any other message, sealed with the computer-to-phone key. */
    const val COMPUTER_SEALED = 0x88

    const val SERVICE_TYPE = "_mirrorwall._tcp"
    const val IPS_TXT_KEY = "ips"
    private const val MAX_PAYLOAD = 16 shl 20

    fun message(type: Int, payload: ByteArray = ByteArray(0)): ByteArray =
        ByteBuffer.allocate(5 + payload.size)
            .put(type.toByte())
            .putInt(payload.size)
            .put(payload)
            .array()

    /** One encoded picture: capture time in microseconds, then the H.264 or H.265 access unit (Annex B). */
    fun video(captureMicros: Long, prefix: ByteArray?, data: ByteBuffer): ByteArray {
        val prefixSize = prefix?.size ?: 0
        val length = 8 + prefixSize + data.remaining()
        val buffer = ByteBuffer.allocate(5 + length)
            .put(VIDEO.toByte())
            .putInt(length)
            .putLong(captureMicros)
        if (prefix != null) buffer.put(prefix)
        buffer.put(data)
        return buffer.array()
    }

    class Message(val type: Int, val payload: ByteArray)

    @Throws(IOException::class)
    fun read(input: DataInputStream): Message {
        val type = input.readUnsignedByte()
        val length = input.readInt()
        if (length < 0 || length > MAX_PAYLOAD) throw IOException("Mirror Wall sent something unexpected")
        val payload = ByteArray(length)
        input.readFully(payload)
        return Message(type, payload)
    }

    /** One whole message, as a sealed message holds. */
    @Throws(IOException::class)
    fun decode(bytes: ByteArray): Message {
        if (bytes.size < 5) throw IOException("Mirror Wall sent something unexpected")
        val buffer = ByteBuffer.wrap(bytes)
        val type = buffer.get().toInt() and 0xFF
        if (buffer.int != bytes.size - 5) throw IOException("Mirror Wall sent something unexpected")
        return Message(type, bytes.copyOfRange(5, bytes.size))
    }

    /**
     * Mirror Wall's answer to hello: welcome, busy, or (from version 2) secure. Messages a newer
     * Mirror Wall might send first are skipped.
     */
    @Throws(IOException::class)
    fun readAnswer(input: DataInputStream): Message {
        while (true) {
            val message = read(input)
            if (message.type == WELCOME || message.type == BUSY || message.type == SECURE) return message
        }
    }
}
