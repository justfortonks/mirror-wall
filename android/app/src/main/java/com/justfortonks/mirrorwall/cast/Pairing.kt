package com.justfortonks.mirrorwall.cast

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import org.json.JSONArray
import org.json.JSONObject
import java.security.KeyPair
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.security.spec.ECGenParameterSpec
import java.util.Base64

/**
 * This phone's side of pairing ("Pairing and encryption" in docs/mirror-wall-cast.md): its own
 * long-term key, kept in the Android Keystore so it never leaves the phone, and the computers it
 * has paired with.
 */
object Pairing {
    private const val ALIAS = "mirrorwall-cast-identity"
    private const val PREFS = "pairing"

    /** A computer this phone has paired with. */
    data class Computer(val key: String, val name: String, val pairedAt: Long, val targets: Set<String> = emptySet()) {
        internal fun withTargets(pickedSlot: String, welcomedSlot: String, host: String, port: Int): Computer =
            copy(targets = targets + listOf(pickedSlot, welcomedSlot, "$host:$port").filter { it.isNotBlank() })
    }

    /** A previously encrypted target or a reconnect in a secure session must stay encrypted. */
    internal fun requiresSecureConnection(
        computers: List<Computer>, pickedSlot: String, host: String, port: Int, sessionWasSecure: Boolean,
    ): Boolean {
        val address = "$host:$port"
        return sessionWasSecure || computers.any { computer ->
            computer.targets.any { target ->
                val portSuffix = target.substringAfterLast(':', "")
                target.equals(pickedSlot, ignoreCase = true) || target.equals(address, ignoreCase = true) ||
                    (portSuffix.isNotEmpty() && portSuffix.all { it in '0'..'9' } &&
                        target.substringBeforeLast(':').equals(host, ignoreCase = true))
            }
        }
    }

    /** This phone's key pair, made the first time it's needed. */
    @Synchronized
    fun identity(): KeyPair {
        val store = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (store.getEntry(ALIAS, null) as? KeyStore.PrivateKeyEntry)?.let {
            return KeyPair(it.certificate.publicKey, it.privateKey)
        }
        val generator = KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC, "AndroidKeyStore")
        generator.initialize(
            KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_SIGN or KeyProperties.PURPOSE_VERIFY)
                .setAlgorithmParameterSpec(ECGenParameterSpec("secp256r1"))
                .setDigests(KeyProperties.DIGEST_SHA256)
                .build(),
        )
        return generator.generateKeyPair()
    }

    /** The computers this phone has paired with, newest first. */
    @Synchronized
    fun computers(context: Context): List<Computer> {
        val text = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getString("computers", null) ?: return emptyList()
        return decodeComputers(text)
    }

    internal fun decodeComputers(text: String): List<Computer> {
        return try {
            val array = JSONArray(text)
            (0 until array.length()).map { index ->
                val item = array.getJSONObject(index)
                val targets = item.optJSONArray("targets")?.let { stored ->
                    (0 until stored.length()).mapNotNull { stored.optString(it).takeIf(String::isNotBlank) }.toSet()
                }.orEmpty()
                Computer(
                    item.getString("key"), item.optString("name"), item.optLong("pairedAt"),
                    targets,
                )
            }
        } catch (_: Exception) {
            emptyList()
        }
    }

    fun isPaired(context: Context, key: String): Boolean = computers(context).any { it.key == key }

    /** The fingerprints of the computers' keys, base64, for the hello's `known`. */
    fun fingerprints(context: Context): List<String> =
        computers(context).mapNotNull { computer ->
            try {
                Base64.getEncoder().encodeToString(CastSecurity.fingerprint(Base64.getDecoder().decode(computer.key)))
            } catch (_: IllegalArgumentException) {
                null
            }
        }

    /** Remembers a computer this phone just paired with. One that paired again replaces its old entry. */
    @Synchronized
    fun add(context: Context, key: String, name: String) {
        val computers = computers(context)
        val targets = computers.firstOrNull { it.key == key }?.targets.orEmpty()
        val list = computers.filter { it.key != key }.toMutableList()
        list.add(0, Computer(key, name, System.currentTimeMillis(), targets))
        save(context, list)
    }

    /** Only a secure welcome can teach us which slot names and address belong to a paired computer. */
    @Synchronized
    fun rememberTargets(context: Context, key: String, pickedSlot: String, welcomedSlot: String, host: String, port: Int) {
        val computers = computers(context)
        val updated = computers.map { computer ->
            if (computer.key == key) computer.withTargets(pickedSlot, welcomedSlot, host, port) else computer
        }
        if (updated != computers) save(context, updated)
    }

    private fun save(context: Context, list: List<Computer>) {
        val array = JSONArray()
        for (computer in list) {
            array.put(JSONObject().put("key", computer.key).put("name", computer.name).put("pairedAt", computer.pairedAt)
                .put("targets", JSONArray(computer.targets)))
        }
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().putString("computers", array.toString()).apply()
    }
}
