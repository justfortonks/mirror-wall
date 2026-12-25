package com.justfortonks.mirrorwall.cast

import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities

/** A connected Wi-Fi network Android isn't using as its default, if any. */
internal fun ConnectivityManager.otherWifi(): Network? {
    val active = activeNetwork
    @Suppress("DEPRECATION")
    return allNetworks.firstOrNull {
        it != active && getNetworkCapabilities(it)?.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) == true
    }
}

internal object CastDiscovery {
    fun candidates(txt: ByteArray?, nsdHosts: List<String>): List<String> {
        val advertised = txt?.toString(Charsets.UTF_8)?.split(',').orEmpty()
        val (linkLocal, usable) = (advertised + nsdHosts)
            .map { it.trim() }
            .filter(::isIPv4)
            .distinct()
            .partition { it.startsWith("169.254.") }
        // Keep the NSD addresses for a service that resolves only to IPv6.
        return (usable + linkLocal).ifEmpty { nsdHosts.filter { ':' in it }.distinct() }
    }

    private fun isIPv4(address: String): Boolean {
        val octets = address.split('.')
        return octets.size == 4 && octets.all { octet ->
            val number = octet.toIntOrNull()
            number != null && number in 0..255 && number.toString() == octet
        }
    }
}
