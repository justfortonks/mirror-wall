package com.justfortonks.mirrorwall.cast

import android.app.Activity
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.ServiceInfo
import android.hardware.display.DisplayManager
import android.hardware.display.VirtualDisplay
import android.media.MediaFormat
import android.media.projection.MediaProjection
import android.media.projection.MediaProjectionManager
import android.net.ConnectivityManager
import android.net.Network
import android.net.wifi.WifiManager
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.PowerManager
import android.os.SystemClock
import android.widget.Toast
import android.util.DisplayMetrics
import android.view.Display
import org.json.JSONArray
import org.json.JSONObject
import java.io.BufferedOutputStream
import java.io.DataInputStream
import java.io.IOException
import java.net.InetSocketAddress
import java.net.Socket
import java.net.SocketTimeoutException
import java.nio.ByteBuffer
import java.security.KeyPair
import java.security.MessageDigest
import java.util.Base64
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit

/** What the app shows about sharing. Read and changed on the main thread. */
object CastStatus {
    var sharing = false
        private set
    var text = ""
        private set
    var listener: (() -> Unit)? = null
    /** While a computer waits for this phone to enter its pairing code: the computer's name. */
    var pairingWith: String? = null
        private set
    private var takeCode: ((Int?) -> Unit)? = null

    fun set(sharing: Boolean, text: String) {
        this.sharing = sharing
        this.text = text
        listener?.invoke()
    }

    /** Activity callbacks can arrive after the service has started sharing. Only the
     * service can end that session or replace its status. */
    fun showWhenIdle(message: String) {
        if (sharing) return
        text = message
        listener?.invoke()
    }

    /** Asks for the code `computer` shows; `take` gets it, or null if pairing is cancelled. */
    fun askForCode(computer: String, take: (Int?) -> Unit) {
        pairingWith = computer
        takeCode = take
        listener?.invoke()
    }

    /** The code scanned or typed, or null to cancel. */
    fun answerCode(code: Int?) {
        val take = takeCode ?: return
        takeCode = null
        pairingWith = null
        listener?.invoke()
        take(code)
    }

    /** The connection that asked has ended: nothing to answer any more. */
    fun stopAskingForCode() {
        if (takeCode == null && pairingWith == null) return
        takeCode = null
        pairingWith = null
        listener?.invoke()
    }
}

/** The secure handshake or pairing failed, or was cancelled: shown on the phone, not retried. */
private class HandshakeFailure(message: String) : IOException(message)

/**
 * Shares the screen with one Mirror Wall slot: connects, says hello, and once welcomed sends the
 * screen until stopped, turned away, or Android ends the capture. If the connection drops (the
 * Mac restarted the slot, say), it keeps the capture and reconnects to the same slot for a while.
 */
class CastService : Service() {
    companion object {
        const val EXTRA_HOST = "host"
        const val EXTRA_PORT = "port"
        const val EXTRA_SLOT = "slot"
        const val EXTRA_RESULT_CODE = "resultCode"
        const val EXTRA_RESULT_DATA = "resultData"
        const val ACTION_STOP = "com.justfortonks.mirrorwall.cast.STOP"
        const val ACTION_UPDATE_SCREEN_LOCK = "com.justfortonks.mirrorwall.cast.UPDATE_SCREEN_LOCK"
        /** The app's "Send Log to Computer" button: sends the log now, over the connection sharing is using. */
        const val ACTION_SEND_LOG = "com.justfortonks.mirrorwall.cast.SEND_LOG"

        private const val CHANNEL = "sharing"
        private const val NOTIFICATION_ID = 1
        /** Longest side sent in H.264; matches what iPhones send. */
        private const val MAX_LONG_SIDE = 1920
        /** Longest side sent in H.265 (Sharper Picture); matches iPhones again. */
        private const val MAX_LONG_SIDE_HEVC = 2160
        /** Pictures waiting to go out before the oldest are dropped to stay live. */
        private const val MAX_QUEUED = 12
        /** How long to keep trying after the connection drops. */
        private const val RECONNECT_FOR_MS = 60_000L
        private const val RECONNECT_EVERY_MS = 2_000L
        /**
         * Mirror Wall answers each 2-second heartbeat with a ping. Once one has arrived, this long
         * with nothing from Mirror Wall means the connection is dead, even if Android hasn't noticed.
         */
        private const val SILENCE_MEANS_LOST_MS = 10_000
        /** After the network fell behind, how long it must keep up before the picture is sharpened again. */
        private const val RAISE_BIT_RATE_AFTER_MS = 10_000L
        /** How long to wait for the pairing code; Mirror Wall gives up a little later. */
        private const val CODE_WAIT_SECONDS = 140L
        /** The most of the log sent to Mirror Wall: the last lines, where the latest news is. */
        private const val LOG_LINES = 400
        private const val LOG_BYTES = 128 * 1024
        /** What the Send Log button sends: as much as Mirror Wall keeps (256 KB). */
        private const val LOG_LINES_BUTTON = 5000
        private const val LOG_BYTES_BUTTON = 250 * 1024
        private val END = ByteArray(0)
        private const val CANCELLED = -1
    }

    private val main = Handler(Looper.getMainLooper())
    private var projection: MediaProjection? = null
    private var display: VirtualDisplay? = null
    @Volatile private var encoder: ScreenEncoder? = null
    /** The current connection attempt, including while it waits for a welcome. */
    private var link: Link? = null
    private var host = ""
    private var port = 0
    private var pickedSlot = ""
    private var slotName = ""
    private var sessionWasSecure = false
    private var frameRate = 30
    private var sharpPicture = false
    private var hevcFailed = false
    /** The newest protocol version the computer said it speaks; 1 until it has welcomed this phone. */
    private var computerProtocol = 1
    /** Pictures go to this link after its welcome. Set on the main thread. */
    @Volatile private var welcomedLink: Link? = null
    /** When the connection dropped, while reconnecting. */
    private var lostAt: Long? = null
    private var stopped = false
    /** Holds the screen on while sharing, if the app's switch says to. */
    private var screenLock: PowerManager.WakeLock? = null
    /** Keep the processor and Wi-Fi awake while sharing, even with the screen off. */
    private var cpuLock: PowerManager.WakeLock? = null
    private var wifiLock: WifiManager.WifiLock? = null
    @Volatile private var screenOff = false
    @Volatile private var waitingForKeyframe = false
    /** What the encoder is asked for now; below its usual rate while the network can't keep up. */
    private var bitRate = 0
    /** When the network last fell behind, or the bit rate was last raised. */
    private var bitRateChangedAt = 0L

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent == null || intent.action == ACTION_STOP) {
            AppLog.write(if (intent == null) "Service restarted without a capture; stopping" else "Stop tapped")
            finish("Stopped sharing")
            return START_NOT_STICKY
        }
        if (intent.action == ACTION_SEND_LOG) {
            sendLogNow()
            return START_NOT_STICKY
        }
        if (intent.action == ACTION_UPDATE_SCREEN_LOCK) {
            if (display != null) updateScreenLock() else if (projection == null) stopSelf()
            return START_NOT_STICKY
        }
        if (projection != null) return START_NOT_STICKY // already sharing

        host = intent.getStringExtra(EXTRA_HOST) ?: return START_NOT_STICKY
        port = intent.getIntExtra(EXTRA_PORT, 0)
        pickedSlot = intent.getStringExtra(EXTRA_SLOT) ?: host
        slotName = pickedSlot
        AppLog.write("Sharing to $slotName at $host:$port")
        // Android requires the notification before the capture starts.
        startForeground(NOTIFICATION_ID, notification("Connecting to $slotName…"), ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION)

        val data: Intent? = if (Build.VERSION.SDK_INT >= 33) {
            intent.getParcelableExtra(EXTRA_RESULT_DATA, Intent::class.java)
        } else {
            @Suppress("DEPRECATION") intent.getParcelableExtra(EXTRA_RESULT_DATA)
        }
        val manager = getSystemService(MediaProjectionManager::class.java)
        val projection = data?.let { manager.getMediaProjection(intent.getIntExtra(EXTRA_RESULT_CODE, Activity.RESULT_CANCELED), it) }
        if (projection == null) {
            finish("Android didn't allow screen sharing")
            return START_NOT_STICKY
        }
        projection.registerCallback(object : MediaProjection.Callback() {
            override fun onStop() {
                AppLog.write("Android ended the screen capture")
                main.post { finish("Sharing stopped") }
            }
        }, main)
        this.projection = projection
        CastStatus.set(true, "Connecting to $slotName…")
        connect()
        return START_NOT_STICKY
    }

    override fun onDestroy() {
        if (!stopped) AppLog.write("Service destroyed by Android while sharing")
        finish(null)
        super.onDestroy()
    }

    /** Swiping the app away from Recents doesn't stop sharing; the notification's Stop does. */
    override fun onTaskRemoved(rootIntent: Intent?) {
        AppLog.write("App swiped away from Recents; still sharing")
    }

    override fun onTrimMemory(level: Int) {
        AppLog.write("Android asked for memory back (level $level)")
    }

    private fun connect() {
        AppLog.write("Connecting to $host:$port")
        val requireSecure = Pairing.requiresSecureConnection(Pairing.computers(this), pickedSlot, host, port, sessionWasSecure)
        link = Link(host, port, requireSecure).also { it.start() }
    }

    /**
     * One connection to the slot: hello, the answer, then a sender thread for queued messages and
     * a reader for pings until the connection ends. Reports back on the main thread.
     */
    private inner class Link(private val host: String, private val port: Int, private val requireSecure: Boolean) {
        val outbox = LinkedBlockingQueue<ByteArray>()
        @Volatile private var socket: Socket? = null
        @Volatile private var closed = false
        /** Set once a secure handshake is done: everything sent is sealed with it (sender thread only). */
        @Volatile private var sealer: CastSecurity.Channel? = null
        /** And everything received is opened with this (reader thread only). */
        private var opener: CastSecurity.Channel? = null
        /** The verified computer key, set only after its sealed welcome. */
        private var welcomedComputerKey: String? = null
        /** Where the pairing code goes while the handshake waits for it; CANCELLED ends the wait. */
        private val code = LinkedBlockingQueue<Int>()

        fun start() = Thread({ run() }, "Mirror Wall connection").start()

        /**
         * Hangs up, after the log (if there is one) and a goodbye if `bye`. Safe from any thread.
         * The log goes ahead of the goodbye so Mirror Wall has the story of why sharing ended.
         */
        fun close(bye: Boolean, log: ByteArray? = null) {
            if (closed) return
            closed = true
            outbox.clear()
            if (bye) {
                if (log != null) outbox.offer(log)
                outbox.offer(CastProtocol.message(CastProtocol.BYE))
            }
            outbox.offer(END)
            code.offer(CANCELLED)
            // Longer when there's a log to get out first; the sender closes sooner once it's done.
            main.postDelayed({ closeSocket() }, if (log != null) 3000 else 1000)
        }

        private fun closeSocket() {
            try {
                socket?.close()
            } catch (_: IOException) {
            }
        }

        /**
         * Connects the usual way; if that fails and the phone is on a Wi-Fi network Android isn't
         * using for the internet (one without internet, such as a computer's hotspot, while mobile
         * data carries everything else), tries again through that Wi-Fi.
         */
        private fun open(): Socket {
            try {
                return open(null)
            } catch (error: IOException) {
                val wifi = if (closed) null else getSystemService(ConnectivityManager::class.java).otherWifi()
                if (wifi == null) throw error
                AppLog.write("Couldn't connect the usual way (${error.message}); trying through Wi-Fi")
                return open(wifi)
            }
        }

        private fun open(network: Network?): Socket {
            val socket = network?.socketFactory?.createSocket() ?: Socket()
            this.socket = socket
            if (closed) throw IOException("Stopped")
            socket.tcpNoDelay = true
            socket.sendBufferSize = 256 * 1024
            try {
                socket.connect(InetSocketAddress(host, port), 5000)
            } catch (error: IOException) {
                closeSocket()
                throw error
            }
            return socket
        }

        private fun run() {
            var gotWelcome = false
            try {
                // A working keystore is required for a target that has already welcomed us securely.
                val identity = try {
                    Pairing.identity()
                } catch (error: Exception) {
                    AppLog.error("Couldn't get this phone's pairing key", error)
                    null
                }
                if (identity == null && requireSecure) throw encryptionRequired()
                val socket = open()
                val output = BufferedOutputStream(socket.getOutputStream(), 64 * 1024)
                val input = DataInputStream(socket.getInputStream())
                val ephemeral = identity?.let { CastSecurity.newKeyPair() }
                val hello = JSONObject()
                    .put("protocol", CastProtocol.VERSION)
                    .put("name", Phone.name(this@CastService))
                    .put("model", Phone.model())
                    .put("deviceID", Phone.id(this@CastService))
                if (identity != null && ephemeral != null) {
                    val secure = JSONObject()
                        .put("key", base64(CastSecurity.publicKeyBytes(identity.public)))
                        .put("ephemeral", base64(CastSecurity.publicKeyBytes(ephemeral.public)))
                        .put("known", JSONArray(Pairing.fingerprints(this@CastService)))
                    if (requireSecure) secure.put("require", true)
                    hello.put("secure", secure)
                }
                val helloBytes = hello.toString().toByteArray()
                output.write(CastProtocol.message(CastProtocol.HELLO, helloBytes))
                output.flush()

                socket.soTimeout = 8000
                var answer = CastProtocol.readAnswer(input)
                if (answer.type == CastProtocol.SECURE) {
                    if (identity == null || ephemeral == null) throw HandshakeFailure("This phone couldn't make its pairing key. Share the log with whoever looks after Mirror Wall.")
                    answer = secureHandshake(answer, helloBytes, identity, ephemeral, socket, input, output)
                }
                socket.soTimeout = 0
                when (answer.type) {
                    CastProtocol.BUSY -> {
                        val reason = JSONObject(String(answer.payload)).optString("reason", "$slotName is busy.")
                        AppLog.write("Turned away: $reason")
                        main.post { turnedAway(this, reason) }
                        closeSocket()
                        return
                    }
                    CastProtocol.WELCOME -> {
                        val computerKey = welcomedComputerKey
                        if (requireSecure && computerKey == null) throw encryptionRequired()
                        val welcome = JSONObject(String(answer.payload))
                        if (computerKey != null) {
                            Pairing.rememberTargets(this@CastService, computerKey, pickedSlot, welcome.optString("slot", slotName), host, port)
                        }
                        gotWelcome = true
                        main.post { welcomed(this, welcome, computerKey != null) }
                    }
                    else -> throw IOException("Mirror Wall answered unexpectedly")
                }

                Thread({ send(output) }, "Mirror Wall sender").start()
                while (true) {
                    var message = CastProtocol.read(input)
                    val opener = opener
                    if (opener != null) {
                        // Secure: everything from Mirror Wall comes sealed.
                        if (message.type != CastProtocol.COMPUTER_SEALED) throw IOException("Mirror Wall sent something unsealed")
                        message = CastProtocol.decode(opener.open(message.payload))
                    }
                    // A ping carries Mirror Wall's 8-byte clock; anything bigger isn't echoed back.
                    if (message.type == CastProtocol.PING && message.payload.size == 8) {
                        outbox.offer(CastProtocol.message(CastProtocol.PONG, message.payload))
                        // This Mirror Wall pings (0.90 didn't), so silence from now on means it's gone.
                        if (socket.soTimeout == 0) socket.soTimeout = SILENCE_MEANS_LOST_MS
                    }
                }
            } catch (failure: HandshakeFailure) {
                closeSocket()
                outbox.offer(END)
                main.post { CastStatus.stopAskingForCode() }
                if (!closed) {
                    AppLog.write("Didn't connect: ${failure.message}")
                    main.post { turnedAway(this, failure.message ?: "Couldn't connect to $slotName.") }
                }
            } catch (caught: Exception) {
                main.post { CastStatus.stopAskingForCode() }
                val error = if (caught is SocketTimeoutException && gotWelcome) {
                    IOException("nothing heard from Mirror Wall for ${SILENCE_MEANS_LOST_MS / 1000} s")
                } else {
                    caught
                }
                closeSocket()
                // Wake the sender thread, which may be waiting on an empty outbox that nothing will
                // fill now, so it ends too instead of being left behind by every reconnect.
                outbox.offer(END)
                if (!closed) {
                    AppLog.error("Connection to $host:$port ended", error)
                    main.post { lost(this, gotWelcome, error.message) }
                }
            }
        }

        private fun encryptionRequired() = HandshakeFailure(
            "$slotName was encrypted before and isn't now, so this phone didn't share to it. Update Mirror Wall on that computer, then share again.",
        )

        /**
         * The secure handshake ("Pairing and encryption" in docs/mirror-wall-cast.md): checks the
         * computer's signature, pairs if the computer doesn't know this phone yet (with the code the
         * person scans or types), proves this phone's key, and from then on seals everything. Returns
         * Mirror Wall's real answer: welcome or busy.
         */
        private fun secureHandshake(
            secure: CastProtocol.Message,
            hello: ByteArray,
            identity: KeyPair,
            ephemeral: KeyPair,
            socket: Socket,
            input: DataInputStream,
            output: BufferedOutputStream,
        ): CastProtocol.Message {
            val offer = JSONObject(String(secure.payload))
            val computer = offer.optString("computer").ifBlank { slotName }
            val computerKey: ByteArray
            val computerEphemeral: ByteArray
            val signature: ByteArray
            try {
                computerKey = Base64.getDecoder().decode(offer.getString("key"))
                computerEphemeral = Base64.getDecoder().decode(offer.getString("ephemeral"))
                signature = Base64.getDecoder().decode(offer.getString("signature"))
            } catch (error: Exception) {
                throw IOException("Mirror Wall sent a secure answer this app can't read")
            }
            val transcript1 = CastSecurity.transcript1(hello, computerKey, computerEphemeral)
            if (!CastSecurity.verify(computerKey, signature, transcript1)) {
                throw HandshakeFailure("$computer couldn't prove who it is, so this phone didn't share to it.")
            }
            val transcript2 = CastSecurity.transcript2(transcript1, signature)
            val computerKeyText = base64(computerKey)
            if (offer.optBoolean("paired")) {
                if (!Pairing.isPaired(this@CastService, computerKeyText)) {
                    throw HandshakeFailure("$computer isn't one this phone paired with. Forget this phone in Mirror Wall's Settings on that computer, then pair again.")
                }
            } else {
                val code = askForCode(computer, socket)
                pair(code, computer, CastSecurity.publicKeyBytes(identity.public), computerKey, input, output)
                Pairing.add(this@CastService, computerKeyText, computer)
                AppLog.write("Paired with $computer")
            }
            output.write(CastProtocol.message(CastProtocol.PROOF, CastSecurity.sign(identity.private, transcript2)))
            output.flush()
            val keys = CastSecurity.sessionKeys(CastSecurity.sharedSecret(ephemeral.private, computerEphemeral), transcript2)
            sealer = CastSecurity.Channel(keys.phoneToComputer)
            val opener = CastSecurity.Channel(keys.computerToPhone)
            this.opener = opener
            AppLog.write("Connected securely to $computer")
            while (true) {
                val message = CastProtocol.read(input)
                if (requireSecure && message.type == CastProtocol.WELCOME) throw encryptionRequired()
                when (message.type) {
                    // Turned away before the keys were in use (the proof wasn't accepted).
                    CastProtocol.BUSY -> return message
                    CastProtocol.COMPUTER_SEALED -> {
                        val inner = CastProtocol.decode(opener.open(message.payload))
                        if (inner.type == CastProtocol.WELCOME) welcomedComputerKey = computerKeyText
                        if (inner.type == CastProtocol.WELCOME || inner.type == CastProtocol.BUSY) return inner
                    }
                    else -> throw IOException("Mirror Wall sent something unsealed")
                }
            }
        }

        /** Waits for the person to scan or type the code `computer` shows. */
        private fun askForCode(computer: String, socket: Socket): Int {
            AppLog.write("$computer asks to pair: waiting for its code")
            code.clear()
            main.post {
                update("Pair with $computer: scan or type the code it shows")
                CastStatus.askForCode(computer) { answer -> code.offer(answer ?: CANCELLED) }
            }
            val answer = code.poll(CODE_WAIT_SECONDS, TimeUnit.SECONDS)
            main.post { CastStatus.stopAskingForCode() }
            if (closed) throw IOException("Stopped")
            if (answer == null) throw HandshakeFailure("Pairing took too long. Share again to get a new code.")
            if (answer == CANCELLED) throw HandshakeFailure("Pairing cancelled.")
            main.post { update("Pairing with $computer…") }
            socket.soTimeout = 8000
            return answer
        }

        /**
         * Checks the code with the computer, one bit a round, each side committing to its bit
         * before either shows it, so a stranger in between can't learn the code and pass.
         */
        private fun pair(code: Int, computer: String, phoneKey: ByteArray, computerKey: ByteArray, input: DataInputStream, output: BufferedOutputStream) {
            for (round in 0 until CastSecurity.CODE_ROUNDS) {
                val bit = CastSecurity.codeBit(code, round)
                val nonce = CastSecurity.newNonce()
                val mine = CastSecurity.commitment(true, nonce, phoneKey, computerKey, round, bit)
                output.write(CastProtocol.message(CastProtocol.PAIR_COMMIT, byteArrayOf(round.toByte()) + mine))
                output.flush()
                val theirs = expect(input, CastProtocol.COMPUTER_PAIR_COMMIT, round, CastSecurity.COMMITMENT_SIZE)
                output.write(CastProtocol.message(CastProtocol.PAIR_REVEAL, byteArrayOf(round.toByte()) + nonce))
                output.flush()
                val theirNonce = expect(input, CastProtocol.COMPUTER_PAIR_REVEAL, round, CastSecurity.NONCE_SIZE)
                val expected = CastSecurity.commitment(false, theirNonce, phoneKey, computerKey, round, bit)
                if (!MessageDigest.isEqual(expected, theirs)) {
                    throw HandshakeFailure("That code doesn't match the one on $computer. Share again to get a new code.")
                }
            }
        }

        /** The next message, which must be `type` for `round`; a busy ends pairing with its reason. */
        private fun expect(input: DataInputStream, type: Int, round: Int, size: Int): ByteArray {
            val message = CastProtocol.read(input)
            if (requireSecure && message.type == CastProtocol.WELCOME) throw encryptionRequired()
            if (message.type == CastProtocol.BUSY) {
                throw HandshakeFailure(JSONObject(String(message.payload)).optString("reason", "Pairing didn't work."))
            }
            if (message.type != type || message.payload.size != 1 + size || message.payload[0].toInt() != round) {
                throw IOException("Mirror Wall sent something unexpected while pairing")
            }
            return message.payload.copyOfRange(1, message.payload.size)
        }

        // Sender thread: writes queued messages in order, flushing whenever it catches up.
        private fun send(output: BufferedOutputStream) {
            try {
                while (true) {
                    val message = outbox.take()
                    if (message === END) break
                    val sealer = sealer
                    output.write(if (sealer == null) message else CastProtocol.message(CastProtocol.SEALED, sealer.seal(message)))
                    if (outbox.isEmpty()) output.flush()
                }
                output.flush()
            } catch (_: Exception) {
            } finally {
                closeSocket()
            }
        }
    }

    private fun base64(bytes: ByteArray): String = Base64.getEncoder().encodeToString(bytes)

    // Main thread from here on, except where noted.

    private fun welcomed(link: Link, welcome: JSONObject, secure: Boolean) {
        if (link !== this.link || stopped) return
        lostAt = null
        if (secure) sessionWasSecure = true
        slotName = welcome.optString("slot", slotName)
        frameRate = welcome.optInt("maxFrameRate", 30).coerceIn(15, 60)
        sharpPicture = welcome.optBoolean("sharpPicture", false)
        computerProtocol = welcome.optInt("protocol", 1)
        AppLog.write("Welcomed by $slotName (protocol $computerProtocol, up to $frameRate fps, Sharper Picture ${if (sharpPicture) "on" else "off"})")
        startCapture(link)
        if (stopped) return
        // Mirror Wall keeps a copy of the log with its own, so nobody has to share it by hand.
        logMessage("connected")?.let { link.outbox.offer(it) }
    }

    /**
     * The phone's recent log as a message for Mirror Wall, which saves it next to its own logs
     * (protocol 3 and later). Null if this Mirror Wall wouldn't know what to do with it.
     */
    private fun logMessage(why: String, maxLines: Int = LOG_LINES, maxBytes: Int = LOG_BYTES): ByteArray? {
        if (computerProtocol < CastProtocol.LOG_VERSION) return null
        AppLog.write("Sending the recent log to Mirror Wall ($why)")
        val text = AppLog.recent(maxLines, maxBytes)
        if (text.isEmpty()) return null
        return CastProtocol.message(CastProtocol.LOG, text.toByteArray())
    }

    /**
     * The app's Send Log to Computer button: sends as much of the log as Mirror Wall keeps, now,
     * over the connection sharing is using, and says what happened. While sharing is connecting
     * or reconnecting the log goes by itself once Mirror Wall welcomes the phone.
     */
    private fun sendLogNow() {
        fun say(text: String) = Toast.makeText(this, text, Toast.LENGTH_LONG).show()
        if (projection == null) {
            // Started just for this button, with nothing to send over.
            say("Not sharing. The log goes to Mirror Wall each time sharing starts and ends.")
            stopSelf()
            return
        }
        val link = link
        when {
            link == null || link !== welcomedLink -> say("Not connected to $slotName right now. The log goes as soon as it is.")
            computerProtocol < CastProtocol.LOG_VERSION -> say("$slotName is an older Mirror Wall that can't take logs. Update it, or use Share Log.")
            else -> {
                val message = logMessage("Send Log to Computer tapped", LOG_LINES_BUTTON, LOG_BYTES_BUTTON)
                if (message == null) {
                    say("There is no log to send yet.")
                } else {
                    link.outbox.offer(message)
                    say("Sent the log to $slotName.")
                }
            }
        }
    }

    private fun turnedAway(link: Link, reason: String) {
        if (link !== this.link) return
        finish(reason)
    }

    /** The connection failed or dropped. Reconnect if it had been sharing; otherwise give up. */
    private fun lost(link: Link, wasWelcomed: Boolean, error: String?) {
        if (link !== this.link || stopped) return
        welcomedLink = null
        this.link = null
        val now = SystemClock.elapsedRealtime()
        if (lostAt == null && !wasWelcomed && encoder == null) {
            finish("Couldn't reach $slotName ($error)")
            return
        }
        val since = lostAt ?: now.also { lostAt = it }
        if (now - since > RECONNECT_FOR_MS) {
            AppLog.write("Gave up reconnecting after ${RECONNECT_FOR_MS / 1000} s")
            finish("Lost the connection to $slotName")
            return
        }
        update("Reconnecting to $slotName…")
        AppLog.write("Reconnecting in ${RECONNECT_EVERY_MS / 1000} s")
        main.postDelayed({ if (!stopped && this.link == null) connect() }, RECONNECT_EVERY_MS)
    }

    /** Gives each new connection a fresh surface, even if nothing on the screen is moving. */
    private fun startCapture(link: Link) {
        val projection = projection ?: return
        val size = replaceEncoder(captureSize(), link) ?: return
        val encoder = encoder ?: return
        if (display == null) {
            display = projection.createVirtualDisplay(
                "Mirror Wall", size.width, size.height, size.dpi,
                DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR, encoder.inputSurface, null, main,
            )
            getSystemService(DisplayManager::class.java).registerDisplayListener(rotationListener, main)
            val screenEvents = IntentFilter().apply {
                addAction(Intent.ACTION_SCREEN_OFF)
                addAction(Intent.ACTION_SCREEN_ON)
            }
            if (Build.VERSION.SDK_INT >= 33) {
                registerReceiver(screenReceiver, screenEvents, Context.RECEIVER_NOT_EXPORTED)
            } else {
                registerReceiver(screenReceiver, screenEvents)
            }
            main.postDelayed(heartbeat, 2000)
            updateScreenLock()
            keepAwake()
        }
        if (screenOff) link.outbox.offer(CastProtocol.message(CastProtocol.PAUSED))
        sentTurns = -1
        sendOrientation()
        update(if (screenOff) "Screen off: $slotName shows it as paused" else "Sharing to $slotName")
    }

    /**
     * Keeps the screen from timing out while sharing, as a phone that locks pauses the slot. Only a
     * screen wake lock can do this from a service; it's deprecated but still honoured, and needs
     * no prompt. The power button still turns the screen off.
     */
    private fun updateScreenLock() {
        if (!Phone.keepsScreenOn(this)) {
            releaseScreenLock()
        } else if (!screenOff) {
            @Suppress("DEPRECATION")
            val lock = screenLock ?: getSystemService(PowerManager::class.java)
                .newWakeLock(PowerManager.SCREEN_BRIGHT_WAKE_LOCK or PowerManager.ON_AFTER_RELEASE, "MirrorWallCast:sharing")
                .apply { setReferenceCounted(false) }
                .also { screenLock = it }
            if (!lock.isHeld) lock.acquire()
        }
    }

    private fun releaseScreenLock() {
        screenLock?.let { if (it.isHeld) it.release() }
        screenLock = null
    }

    /**
     * Keeps the processor running and Wi-Fi out of power saving while sharing, so the phone keeps
     * sending with the screen off and Wi-Fi doesn't add delay between pictures.
     */
    private fun keepAwake() {
        if (cpuLock == null) {
            cpuLock = getSystemService(PowerManager::class.java)
                .newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "MirrorWallCast:sending")
                .apply {
                    setReferenceCounted(false)
                    acquire()
                }
        }
        if (wifiLock == null) {
            wifiLock = getSystemService(WifiManager::class.java)
                .createWifiLock(WifiManager.WIFI_MODE_FULL_LOW_LATENCY, "MirrorWallCast:sending")
                .apply {
                    setReferenceCounted(false)
                    acquire()
                }
        }
    }

    /** A new encoder drawn into by the virtual display. Returns the size actually used. */
    private fun replaceEncoder(size: CaptureSize, link: Link? = welcomedLink): CaptureSize? {
        val display = display
        display?.surface = null
        val old = encoder
        encoder = null
        old?.stop()
        welcomedLink = link
        AppLog.write("Encoding ${if (size.mime == MediaFormat.MIMETYPE_VIDEO_HEVC) "H.265" else "H.264"} ${size.width}×${size.height} at up to $frameRate fps")
        val encoder = try {
            ScreenEncoder(size.mime, size.width, size.height, frameRate, ::picture) { source, error ->
                main.post {
                    if (source === this.encoder && !stopped) {
                        encoderFailed(source.mime, "The video encoder stopped", error)?.let { replaceEncoder(it) }
                    }
                }
            }
        } catch (error: Exception) {
            val fallback = encoderFailed(size.mime, "Couldn't start the video encoder", error) ?: return null
            return replaceEncoder(fallback, link)
        }
        this.encoder = encoder
        bitRate = encoder.bitRate
        waitingForKeyframe = true
        if (display != null) {
            display.resize(size.width, size.height, size.dpi)
            display.surface = encoder.inputSurface
        }
        return size
    }

    private fun encoderFailed(mime: String, message: String, error: Exception): CaptureSize? {
        AppLog.error(message, error)
        if (mime == MediaFormat.MIMETYPE_VIDEO_HEVC) {
            hevcFailed = true
            AppLog.write("Using H.264 for the rest of this share")
            return captureSize()
        }
        finish("$message (${error.message})")
        return null
    }

    /** Encoder thread: queues a picture, dropping the backlog if the network can't keep up. */
    private fun picture(source: ScreenEncoder, captureMicros: Long, prefix: ByteArray?, data: ByteBuffer, isKeyframe: Boolean) {
        val link = welcomedLink
        if (source !== encoder) return
        if (screenOff || link == null) {
            waitingForKeyframe = true
            return
        }
        val outbox = link.outbox
        if (outbox.size > MAX_QUEUED) {
            // Only pictures are dropped: heartbeats, pongs, paused and orientation must still arrive.
            val before = outbox.size
            outbox.removeIf { it.isNotEmpty() && it[0] == CastProtocol.VIDEO.toByte() }
            AppLog.write("Network falling behind: dropped ${before - outbox.size} queued pictures")
            waitingForKeyframe = true
            main.post { if (source === encoder && link === welcomedLink) networkFellBehind() }
        }
        if (waitingForKeyframe) {
            if (!isKeyframe) {
                source.requestKeyframe()
                return
            }
            waitingForKeyframe = false
        }
        outbox.offer(CastProtocol.video(captureMicros, prefix, data))
    }

    /** Pictures had to be dropped: send smaller ones, down to a quarter of the usual bit rate. */
    private fun networkFellBehind() {
        val encoder = encoder ?: return
        bitRateChangedAt = SystemClock.elapsedRealtime()
        val lower = maxOf(encoder.bitRate / 4, bitRate * 6 / 10)
        if (lower == bitRate) return
        bitRate = lower
        encoder.changeBitRate(lower)
        AppLog.write("Lowered the picture's bit rate to ${lower / 1000} kbps")
    }

    /** Once the network has kept up for a while, works back up to the usual bit rate in steps. */
    private fun restoreBitRate() {
        val encoder = encoder ?: return
        if (bitRate >= encoder.bitRate || welcomedLink == null) return
        val now = SystemClock.elapsedRealtime()
        if (now - bitRateChangedAt < RAISE_BIT_RATE_AFTER_MS) return
        bitRateChangedAt = now
        bitRate = minOf(encoder.bitRate, bitRate * 5 / 4)
        encoder.changeBitRate(bitRate)
        AppLog.write("Raised the picture's bit rate to ${bitRate / 1000} kbps")
    }

    private val heartbeat = object : Runnable {
        override fun run() {
            welcomedLink?.outbox?.offer(CastProtocol.message(CastProtocol.HEARTBEAT))
            restoreBitRate()
            // A turn the display listener missed is caught here.
            matchScreenShape()
            main.postDelayed(this, 2000)
        }
    }

    private val screenReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) {
            when (intent.action) {
                Intent.ACTION_SCREEN_OFF -> {
                    AppLog.write("Screen off")
                    screenOff = true
                    welcomedLink?.outbox?.offer(CastProtocol.message(CastProtocol.PAUSED))
                    if (lostAt == null) update("Screen off: $slotName shows it as paused")
                }
                Intent.ACTION_SCREEN_ON -> {
                    AppLog.write("Screen on")
                    screenOff = false
                    // The power button released the hold on the screen; take it again.
                    updateScreenLock()
                    welcomedLink?.outbox?.offer(CastProtocol.message(CastProtocol.RESUMED))
                    waitingForKeyframe = true
                    encoder?.requestKeyframe()
                    if (lostAt == null) update("Sharing to $slotName")
                }
            }
        }
    }

    /**
     * Turning the phone changes the screen's shape: a new encoder at the new size. The display
     * can report the change before its size has turned (pressing Home in landscape, when the
     * home screen turns the phone back to portrait), so the shape is checked again a moment later.
     */
    private val rotationListener = object : DisplayManager.DisplayListener {
        override fun onDisplayChanged(displayId: Int) {
            if (displayId != Display.DEFAULT_DISPLAY) return
            matchScreenShape()
            main.removeCallbacks(recheckShape)
            main.postDelayed(recheckShape, 300)
            main.postDelayed(recheckShape, 1000)
        }

        override fun onDisplayAdded(displayId: Int) {}
        override fun onDisplayRemoved(displayId: Int) {}
    }

    private val recheckShape = Runnable { matchScreenShape() }

    /** Quarter turns left last told to Mirror Wall; -1 when it hasn't been told on this connection. */
    private var sentTurns = -1

    /** Tells Mirror Wall which way up the phone is, so its frame can turn the same way. */
    private fun sendOrientation() {
        @Suppress("DEPRECATION")
        val turns = getSystemService(DisplayManager::class.java).getDisplay(Display.DEFAULT_DISPLAY)?.rotation ?: return
        val outbox = welcomedLink?.outbox ?: return
        if (turns == sentTurns) return
        sentTurns = turns
        outbox.offer(CastProtocol.message(CastProtocol.ORIENTATION, byteArrayOf(turns.toByte())))
    }

    /** A new encoder if the screen is now a different size from what's being sent. */
    private fun matchScreenShape() {
        if (stopped) return
        sendOrientation()
        val old = encoder ?: return
        val size = captureSize()
        if (size.mime == old.mime && size.width == old.width && size.height == old.height) return
        AppLog.write("Screen turned: ${old.width}×${old.height} → ${size.width}×${size.height}")
        replaceEncoder(size)
    }

    private class CaptureSize(val mime: String, val width: Int, val height: Int, val dpi: Int)

    /**
     * The screen scaled to fit the codec's longest side, in multiples of 16 (encoders prefer it).
     * H.265 when Sharper Picture is on and the phone can encode it at that size.
     */
    private fun captureSize(): CaptureSize {
        val metrics = DisplayMetrics()
        @Suppress("DEPRECATION")
        getSystemService(DisplayManager::class.java).getDisplay(Display.DEFAULT_DISPLAY).getRealMetrics(metrics)
        fun fit(longSide: Int): Pair<Int, Int> {
            val scale = minOf(1.0, longSide.toDouble() / maxOf(metrics.widthPixels, metrics.heightPixels))
            fun side(pixels: Int) = maxOf(16, (pixels * scale).toInt() / 16 * 16)
            return side(metrics.widthPixels) to side(metrics.heightPixels)
        }
        if (sharpPicture && !hevcFailed) {
            val (width, height) = fit(MAX_LONG_SIDE_HEVC)
            if (ScreenEncoder.canEncodeHEVC(width, height)) {
                return CaptureSize(MediaFormat.MIMETYPE_VIDEO_HEVC, width, height, metrics.densityDpi)
            }
        }
        val (width, height) = fit(MAX_LONG_SIDE)
        return CaptureSize(MediaFormat.MIMETYPE_VIDEO_AVC, width, height, metrics.densityDpi)
    }

    /** Ends sharing and the service. `reason` is shown in the app; null when nothing needs saying. */
    private fun finish(reason: String?) {
        if (stopped) return
        stopped = true
        val welcomed = welcomedLink
        welcomedLink = null
        AppLog.write("Stopped sharing${reason?.let { ": $it" } ?: ""}")
        main.removeCallbacks(heartbeat)
        main.removeCallbacks(recheckShape)
        if (display != null) {
            getSystemService(DisplayManager::class.java).unregisterDisplayListener(rotationListener)
            try {
                unregisterReceiver(screenReceiver)
            } catch (_: IllegalArgumentException) {
            }
        }
        releaseScreenLock()
        cpuLock?.let { if (it.isHeld) it.release() }
        cpuLock = null
        wifiLock?.let { if (it.isHeld) it.release() }
        wifiLock = null
        display?.release()
        display = null
        encoder?.stop()
        encoder = null
        projection?.stop()
        projection = null
        welcomed?.close(bye = true, log = logMessage("sharing ended"))
        if (link !== welcomed) link?.close(bye = false)
        link = null
        CastStatus.stopAskingForCode()
        CastStatus.set(false, reason ?: "")
        stopForeground(STOP_FOREGROUND_REMOVE)
        stopSelf()
    }

    private fun update(text: String) {
        CastStatus.set(true, text)
        getSystemService(NotificationManager::class.java).notify(NOTIFICATION_ID, notification(text))
    }

    private fun notification(text: String): Notification {
        val manager = getSystemService(NotificationManager::class.java)
        manager.createNotificationChannel(NotificationChannel(CHANNEL, "Screen sharing", NotificationManager.IMPORTANCE_LOW))
        val open = PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        val stop = PendingIntent.getService(this, 1, Intent(this, CastService::class.java).setAction(ACTION_STOP), PendingIntent.FLAG_IMMUTABLE)
        return Notification.Builder(this, CHANNEL)
            .setSmallIcon(R.drawable.ic_cast)
            .setContentTitle("Mirror Wall Cast")
            .setContentText(text)
            .setContentIntent(open)
            .setOngoing(true)
            .addAction(Notification.Action.Builder(null, "Stop", stop).build())
            .build()
    }
}
