package com.justfortonks.mirrorwall.cast

import android.app.Activity
import android.app.AlertDialog
import android.content.Intent
import android.content.pm.PackageManager
import android.media.projection.MediaProjectionConfig
import android.media.projection.MediaProjectionManager
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.text.InputType
import android.view.Gravity
import android.view.View
import android.view.ViewGroup.LayoutParams.MATCH_PARENT
import android.view.ViewGroup.LayoutParams.WRAP_CONTENT
import android.view.inputmethod.EditorInfo
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.Switch
import android.widget.TextView
import com.google.mlkit.vision.barcode.common.Barcode
import com.google.mlkit.vision.codescanner.GmsBarcodeScannerOptions
import com.google.mlkit.vision.codescanner.GmsBarcodeScanning
import java.net.InetSocketAddress
import java.net.Socket

/**
 * Lists the Mirror Wall slots on the network; tapping one shares the screen to it. A slot can
 * also be reached by address, for networks that block discovery.
 */
class MainActivity : Activity() {
    private data class Slot(val name: String, val host: String, val port: Int)

    private lateinit var status: TextView
    private lateinit var stopButton: Button
    private lateinit var slotList: LinearLayout
    private lateinit var emptyHint: TextView
    private lateinit var nameField: EditText
    private lateinit var addressField: EditText
    private lateinit var backgroundRow: LinearLayout
    private lateinit var pairedList: LinearLayout
    /** The dialog asking for a computer's pairing code, while one is open. */
    private var pairingDialog: AlertDialog? = null

    private val slots = sortedMapOf<String, Slot>(String.CASE_INSENSITIVE_ORDER)
    private var nsd: NsdManager? = null
    private var discovering = false
    /** Services found but not yet resolved; NsdManager resolves one at a time. */
    private val toResolve = ArrayDeque<NsdServiceInfo>()
    private var resolving = false
    /** Where sharing goes once Android allows it. */
    private var pending: Slot? = null
    /** Asked this time the app opened to run in the background, so it isn't asked at every share. */
    private var askedBackground = false

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        buildViews()
        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(android.Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(arrayOf(android.Manifest.permission.POST_NOTIFICATIONS), 2)
        }
        openedWithLink(intent)
    }

    /** A slot's QR code opened from the camera app (mirrorwall://connect?…). */
    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        openedWithLink(intent)
    }

    private fun openedWithLink(intent: Intent?) {
        val data: Uri = intent?.data ?: return
        // Only once per tap: a rotation re-delivers the same intent.
        intent.data = null
        scanned(data.toString())
    }

    override fun onStart() {
        super.onStart()
        CastStatus.listener = { showStatus() }
        showStatus()
        showPaired()
        showBackground()
        startDiscovery()
    }

    override fun onStop() {
        stopDiscovery()
        CastStatus.listener = null
        super.onStop()
    }

    override fun onDestroy() {
        pairingDialog?.dismiss()
        pairingDialog = null
        super.onDestroy()
    }

    // MARK: Sharing

    private fun share(slot: Slot) {
        Phone.setName(this, nameField.text.toString())
        pending = slot
        // Battery saving can end sharing on an idle phone; ask once before the first share.
        if (!askedBackground && !Background.isUnrestricted(this)) {
            askedBackground = true
            AppLog.write("Asking to run in the background")
            @Suppress("DEPRECATION")
            startActivityForResult(Background.requestIntent(this), 3)
            return
        }
        askToCapture()
    }

    private fun askToCapture() {
        val manager = getSystemService(MediaProjectionManager::class.java)
        // Always the whole screen, not a single app: a wall of phones should show what each shows.
        val intent = if (Build.VERSION.SDK_INT >= 34) {
            manager.createScreenCaptureIntent(MediaProjectionConfig.createConfigForDefaultDisplay())
        } else {
            manager.createScreenCaptureIntent()
        }
        @Suppress("DEPRECATION")
        startActivityForResult(intent, 1)
    }

    @Deprecated("Deprecated in Java")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        @Suppress("DEPRECATION")
        super.onActivityResult(requestCode, resultCode, data)
        if (requestCode == 3) {
            AppLog.write("Run in the background: ${if (Background.isUnrestricted(this)) "allowed" else "not allowed"}")
            showBackground()
            if (pending != null) askToCapture()
            return
        }
        val slot = pending ?: return
        pending = null
        if (requestCode != 1 || resultCode != RESULT_OK || data == null) {
            AppLog.write("Screen sharing not allowed on the phone")
            CastStatus.set(false, "Sharing needs Android's permission each time.")
            return
        }
        startForegroundService(
            Intent(this, CastService::class.java)
                .putExtra(CastService.EXTRA_HOST, slot.host)
                .putExtra(CastService.EXTRA_PORT, slot.port)
                .putExtra(CastService.EXTRA_SLOT, slot.name)
                .putExtra(CastService.EXTRA_RESULT_CODE, resultCode)
                .putExtra(CastService.EXTRA_RESULT_DATA, data),
        )
    }

    private fun stopSharing() {
        startService(Intent(this, CastService::class.java).setAction(CastService.ACTION_STOP))
    }

    /** Opens Google's code scanner, which has its own camera screen, for a slot's QR code. */
    private fun scanQrCode() {
        AppLog.write("Scanning a QR code")
        val options = GmsBarcodeScannerOptions.Builder().setBarcodeFormats(Barcode.FORMAT_QR_CODE).build()
        GmsBarcodeScanning.getClient(this, options).startScan()
            .addOnSuccessListener { barcode -> scanned(barcode.rawValue) }
            .addOnCanceledListener { AppLog.write("QR scan cancelled") }
            .addOnFailureListener { error ->
                AppLog.error("QR scan failed", error)
                CastStatus.set(false, "Couldn't scan (${error.message}). Type the address instead.")
            }
    }

    /**
     * What a scanned (or opened) QR code says to do: a slot's link (mirrorwall://connect) shares to
     * it; a pairing code (mirrorwall://pair) answers the computer waiting for it.
     */
    private fun scanned(text: String?) {
        val code = PairLink.parse(text)
        if (code != null) {
            if (CastStatus.pairingWith == null) {
                AppLog.write("Scanned a pairing code, but no computer is waiting for one")
                CastStatus.set(CastStatus.sharing, "That's a pairing code. Share to the slot first; scan it when this app asks.")
            } else {
                AppLog.write("Pairing code scanned")
                CastStatus.answerCode(code)
            }
            return
        }
        if (CastStatus.pairingWith != null) {
            AppLog.write("Scanned something other than a pairing code")
            showPairingDialog(rescan = "That isn't the pairing code. Scan the QR code in Mirror Wall's pairing window.")
            return
        }
        shareToLink(text)
    }

    /**
     * Shares to the slot a scanned (or opened) QR code names. The code lists every address the
     * computer has; the first that answers is used, or the first listed if none does (sharing then
     * says what went wrong).
     */
    private fun shareToLink(text: String?) {
        val link = ConnectLink.parse(text)
        if (link == null) {
            AppLog.write("That QR code isn't from Mirror Wall")
            CastStatus.set(false, "That QR code isn't from Mirror Wall. Scan the one in a slot's Android Address window.")
            return
        }
        if (CastStatus.sharing) return
        AppLog.write("QR code names ${link.name} at ${link.hosts.joinToString()} port ${link.port}")
        CastStatus.set(false, "Looking for ${link.name}…")
        Thread({
            val host = link.hosts.firstOrNull { answers(it, link.port) } ?: link.hosts.first()
            runOnUiThread { share(Slot(link.name, host, link.port)) }
        }, "Mirror Wall QR").start()
    }

    private fun answers(host: String, port: Int): Boolean = try {
        Socket().use { it.connect(InetSocketAddress(host, port), 1500) }
        true
    } catch (_: Exception) {
        false
    }

    private fun shareToTypedAddress() {
        val text = addressField.text.toString().trim()
        if (text.isEmpty()) return
        Phone.setLastAddress(this, text)
        // "192.168.1.20" means slot 1; "192.168.1.20:7450" names the slot's port.
        val host = text.substringBefore(':')
        val port = text.substringAfter(':', "7350").toIntOrNull() ?: 7350
        share(Slot(text, host, port))
    }

    // MARK: Finding slots

    private fun startDiscovery() {
        if (discovering) return
        val nsd = getSystemService(NsdManager::class.java)
        this.nsd = nsd
        discovering = true
        nsd.discoverServices(CastProtocol.SERVICE_TYPE, NsdManager.PROTOCOL_DNS_SD, discovery)
    }

    private fun stopDiscovery() {
        if (!discovering) return
        discovering = false
        try {
            nsd?.stopServiceDiscovery(discovery)
        } catch (_: IllegalArgumentException) {
        }
    }

    private val discovery = object : NsdManager.DiscoveryListener {
        override fun onServiceFound(service: NsdServiceInfo) {
            runOnUiThread {
                toResolve.addLast(service)
                resolveNext()
            }
        }

        override fun onServiceLost(service: NsdServiceInfo) {
            runOnUiThread {
                slots.remove(service.serviceName)
                showSlots()
            }
        }

        override fun onDiscoveryStarted(serviceType: String) {}
        override fun onDiscoveryStopped(serviceType: String) {}
        override fun onStartDiscoveryFailed(serviceType: String, errorCode: Int) {
            runOnUiThread { discovering = false }
        }

        override fun onStopDiscoveryFailed(serviceType: String, errorCode: Int) {}
    }

    @Suppress("DEPRECATION")
    private fun resolveNext() {
        if (resolving) return
        val service = toResolve.removeFirstOrNull() ?: return
        resolving = true
        nsd?.resolveService(service, object : NsdManager.ResolveListener {
            override fun onServiceResolved(info: NsdServiceInfo) {
                runOnUiThread {
                    info.host?.hostAddress?.let { host ->
                        slots[info.serviceName] = Slot(info.serviceName, host, info.port)
                        showSlots()
                    }
                    resolving = false
                    resolveNext()
                }
            }

            override fun onResolveFailed(info: NsdServiceInfo, errorCode: Int) {
                runOnUiThread {
                    resolving = false
                    resolveNext()
                }
            }
        })
    }

    // MARK: Background and log

    private fun showBackground() {
        backgroundRow.visibility = if (Background.isUnrestricted(this)) View.GONE else View.VISIBLE
    }

    private fun shareLog() {
        AppLog.write("Sharing the log")
        val send = Intent(Intent.ACTION_SEND)
            .setType("text/plain")
            .putExtra(Intent.EXTRA_SUBJECT, "Mirror Wall Cast log from ${Phone.name(this)}")
            .putExtra(Intent.EXTRA_STREAM, LogProvider.URI)
            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        startActivity(Intent.createChooser(send, "Share the log"))
    }

    private fun showLog() {
        val text = TextView(this).apply {
            text = AppLog.tail(300).ifEmpty { "Nothing logged yet." }
            textSize = 11f
            setTextIsSelectable(true)
            typeface = android.graphics.Typeface.MONOSPACE
            val pad = (12 * resources.displayMetrics.density).toInt()
            setPadding(pad, pad, pad, pad)
        }
        val scroll = ScrollView(this).apply { addView(text) }
        AlertDialog.Builder(this)
            .setTitle("Log")
            .setView(scroll)
            .setPositiveButton("Close", null)
            .setNeutralButton("Share") { _, _ -> shareLog() }
            .show()
        scroll.post { scroll.fullScroll(View.FOCUS_DOWN) }
    }

    // MARK: Views

    private fun showStatus() {
        status.text = CastStatus.text.ifEmpty { "Pick a Mirror Wall slot to share this screen." }
        stopButton.visibility = if (CastStatus.sharing) View.VISIBLE else View.GONE
        slotList.isEnabled = !CastStatus.sharing
        for (index in 0 until slotList.childCount) slotList.getChildAt(index).isEnabled = !CastStatus.sharing
        if (CastStatus.pairingWith != null) {
            if (pairingDialog == null) showPairingDialog()
        } else {
            pairingDialog?.dismiss()
            pairingDialog = null
            showPaired()
        }
    }

    /**
     * Asks for the code the computer shows: scanning its QR code first, typing the six digits
     * under it if scanning isn't possible.
     */
    private fun showPairingDialog(rescan: String? = null) {
        val computer = CastStatus.pairingWith ?: return
        pairingDialog?.dismiss()
        val pad = (16 * resources.displayMetrics.density).toInt()
        val column = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(pad, pad / 2, pad, 0)
        }
        column.addView(TextView(this).apply {
            text = rescan ?: "$computer is showing a pairing window with a QR code. Scan it to pair this phone. You only do this once for each computer."
        })
        column.addView(Button(this).apply {
            text = "Scan QR code"
            isAllCaps = false
            setOnClickListener { scanQrCode() }
        }, LinearLayout.LayoutParams(MATCH_PARENT, WRAP_CONTENT).apply { topMargin = pad / 2 })
        column.addView(TextView(this).apply {
            text = "Can't scan it? Type the six-digit code shown under it:"
            setPadding(0, pad, 0, 0)
        })
        val field = EditText(this).apply {
            hint = "123 456"
            inputType = InputType.TYPE_CLASS_NUMBER
            setSingleLine()
            textSize = 22f
        }
        column.addView(field)
        val dialog = AlertDialog.Builder(this)
            .setTitle("Pair with $computer")
            .setView(column)
            .setPositiveButton("Pair", null)
            .setNegativeButton("Cancel") { _, _ ->
                AppLog.write("Pairing cancelled on the phone")
                pairingDialog = null
                CastStatus.answerCode(null)
            }
            .setCancelable(false)
            .create()
        dialog.setOnShowListener {
            dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener {
                val code = CastSecurity.parseCode(field.text.toString())
                if (code == null) {
                    field.error = "Six digits, as shown on the computer"
                    return@setOnClickListener
                }
                AppLog.write("Pairing code typed")
                pairingDialog = null
                dialog.dismiss()
                CastStatus.answerCode(code)
            }
        }
        pairingDialog = dialog
        dialog.show()
    }

    /** The computers this phone is paired with, each with a Forget button. */
    private fun showPaired() {
        if (!::pairedList.isInitialized) return
        pairedList.removeAllViews()
        val computers = Pairing.computers(this)
        if (computers.isEmpty()) {
            pairedList.addView(TextView(this).apply {
                text = "None yet."
                textSize = 12f
            })
        }
        for (computer in computers) {
            val row = LinearLayout(this).apply { gravity = Gravity.CENTER_VERTICAL }
            row.addView(TextView(this).apply { text = computer.name.ifBlank { "A computer" } }, LinearLayout.LayoutParams(0, WRAP_CONTENT, 1f))
            row.addView(Button(this).apply {
                text = "Forget"
                isAllCaps = false
                setOnClickListener {
                    AppLog.write("Forgot ${computer.name}")
                    Pairing.forget(this@MainActivity, computer.key)
                    showPaired()
                }
            })
            pairedList.addView(row)
        }
    }

    private fun showSlots() {
        slotList.removeAllViews()
        emptyHint.visibility = if (slots.isEmpty()) View.VISIBLE else View.GONE
        for (slot in slots.values) {
            slotList.addView(Button(this).apply {
                text = slot.name
                isAllCaps = false
                isEnabled = !CastStatus.sharing
                setOnClickListener { share(slot) }
            }, LinearLayout.LayoutParams(MATCH_PARENT, WRAP_CONTENT))
        }
    }

    private fun buildViews() {
        val pad = (16 * resources.displayMetrics.density).toInt()
        val column = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(pad, pad, pad, pad)
        }
        fun heading(text: String) = TextView(this).apply {
            this.text = text
            textSize = 14f
            setPadding(0, pad, 0, pad / 4)
        }

        status = TextView(this).apply { textSize = 18f }
        column.addView(status)
        stopButton = Button(this).apply {
            text = "Stop sharing"
            setOnClickListener { stopSharing() }
        }
        column.addView(stopButton)

        backgroundRow = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(0, pad / 2, 0, 0)
            addView(TextView(this@MainActivity).apply {
                text = "Battery saving can stop sharing while the phone is idle."
            })
            addView(Button(this@MainActivity).apply {
                text = "Allow running in the background"
                isAllCaps = false
                setOnClickListener {
                    @Suppress("DEPRECATION")
                    startActivityForResult(Background.requestIntent(this@MainActivity), 3)
                }
            })
        }
        column.addView(backgroundRow)

        column.addView(heading("Mirror Wall slots on this network"))
        emptyHint = TextView(this).apply {
            text = "Looking… Mirror Wall must be open on a Mac or PC on the same Wi-Fi."
        }
        column.addView(emptyHint)
        slotList = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        column.addView(slotList)

        column.addView(heading("Slot not listed? Scan its QR code"))
        column.addView(TextView(this).apply {
            text = "On the Mac or PC, open the slot's ⋯ menu and choose Android Address."
            textSize = 12f
        })
        column.addView(Button(this).apply {
            text = "Scan QR code"
            isAllCaps = false
            setOnClickListener { scanQrCode() }
        })
        column.addView(heading("Or type the address it shows"))
        val addressRow = LinearLayout(this).apply { gravity = Gravity.CENTER_VERTICAL }
        addressField = EditText(this).apply {
            hint = "Address from Mirror Wall (address:port)"
            setText(Phone.lastAddress(this@MainActivity))
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_URI
            imeOptions = EditorInfo.IME_ACTION_GO
            setSingleLine()
            setOnEditorActionListener { _, _, _ -> shareToTypedAddress(); true }
        }
        addressRow.addView(addressField, LinearLayout.LayoutParams(0, WRAP_CONTENT, 1f))
        addressRow.addView(Button(this).apply {
            text = "Share"
            setOnClickListener { shareToTypedAddress() }
        })
        column.addView(addressRow)

        column.addView(heading("This phone's name on Mirror Wall"))
        nameField = EditText(this).apply {
            setText(Phone.name(this@MainActivity))
            setSingleLine()
        }
        column.addView(nameField)

        column.addView(Switch(this).apply {
            text = "Keep the screen on while sharing"
            isChecked = Phone.keepsScreenOn(this@MainActivity)
            setPadding(0, pad, 0, 0)
            setOnCheckedChangeListener { _, on -> Phone.setKeepsScreenOn(this@MainActivity, on) }
        })

        column.addView(heading("Paired computers"))
        column.addView(Switch(this).apply {
            text = "Only share with paired computers"
            isChecked = Pairing.requiresPairing(this@MainActivity)
            setOnCheckedChangeListener { _, on ->
                AppLog.write("Only share with paired computers: ${if (on) "on" else "off"}")
                Pairing.setRequiresPairing(this@MainActivity, on)
            }
        })
        column.addView(TextView(this).apply {
            text = "Off, the default: this phone shares with any Mirror Wall, as before. A computer that requires pairing asks for its code once. Computers this phone is paired with are checked every time, and the picture is encrypted on the way. On: this phone shares only with paired computers, pairing with a new one the first time. Pairing needs an up-to-date Mirror Wall on the computer."
            textSize = 12f
        })
        pairedList = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(0, pad / 2, 0, 0)
        }
        column.addView(pairedList)

        column.addView(heading("Troubleshooting"))
        val logRow = LinearLayout(this)
        logRow.addView(Button(this).apply {
            text = "Show Log"
            isAllCaps = false
            setOnClickListener { showLog() }
        })
        logRow.addView(Button(this).apply {
            text = "Share Log"
            isAllCaps = false
            setOnClickListener { shareLog() }
        })
        column.addView(logRow)

        column.addView(TextView(this).apply {
            text = "Version ${packageManager.getPackageInfo(packageName, 0).versionName}"
            textSize = 12f
            setPadding(0, pad, 0, 0)
        })

        setContentView(ScrollView(this).apply {
            fitsSystemWindows = true
            addView(column)
        })
        showSlots()
    }
}
