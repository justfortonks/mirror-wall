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
    class Computer(val key: String, val name: String, val pairedAt: Long)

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

    /** Share only with computers paired with this phone. Off by default. */
    fun requiresPairing(context: Context): Boolean =
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getBoolean("require", false)

    fun setRequiresPairing(context: Context, on: Boolean) {
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().putBoolean("require", on).apply()
    }

    /** The computers this phone has paired with, newest first. */
    @Synchronized
    fun computers(context: Context): List<Computer> {
        val text = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getString("computers", null) ?: return emptyList()
        return try {
            val array = JSONArray(text)
            (0 until array.length()).map { index ->
                val item = array.getJSONObject(index)
                Computer(item.getString("key"), item.optString("name"), item.optLong("pairedAt"))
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
        val list = computers(context).filter { it.key != key }.toMutableList()
        list.add(0, Computer(key, name, System.currentTimeMillis()))
        save(context, list)
    }

    @Synchronized
    fun forget(context: Context, key: String) {
        save(context, computers(context).filter { it.key != key })
    }

    private fun save(context: Context, list: List<Computer>) {
        val array = JSONArray()
        for (computer in list) {
            array.put(JSONObject().put("key", computer.key).put("name", computer.name).put("pairedAt", computer.pairedAt))
        }
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().putString("computers", array.toString()).apply()
    }
}
