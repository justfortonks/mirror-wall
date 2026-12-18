package com.justfortonks.mirrorwall.cast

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
