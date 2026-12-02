package com.justfortonks.mirrorwall.cast

import java.net.URLDecoder

/**
 * What a slot's QR code says (docs/mirror-wall-cast.md, "QR code"):
 * `mirrorwall://connect?host=192.168.4.23&host=10.0.0.5&port=7450&name=Mirror%20Wall%202`.
 * It only says where the slot is, so the phone can connect without the address being typed. Every
 * address the computer has is listed; the phone uses the first one it can reach.
 */
class ConnectLink(val hosts: List<String>, val port: Int, val name: String) {
    companion object {
        private const val PREFIX = "mirrorwall://connect?"

        /** The link in `text`, or null if it isn't a Mirror Wall one (or lacks an address or a port). */
        fun parse(text: String?): ConnectLink? {
            val trimmed = text?.trim() ?: return null
            if (!trimmed.startsWith(PREFIX, ignoreCase = true)) return null
            val hosts = mutableListOf<String>()
            var port: Int? = null
            var name: String? = null
            for (pair in trimmed.substring(PREFIX.length).split('&')) {
                val key = pair.substringBefore('=')
                val value = try {
                    URLDecoder.decode(pair.substringAfter('=', ""), "UTF-8")
                } catch (_: IllegalArgumentException) {
                    continue
                }
                when (key) {
                    "host" -> if (value.isNotBlank()) hosts.add(value.trim())
                    "port" -> port = value.toIntOrNull()?.takeIf { it in 1..65535 }
                    "name" -> name = value.takeIf { it.isNotBlank() }
                }
            }
            val usablePort = port ?: return null
            if (hosts.isEmpty()) return null
            return ConnectLink(hosts, usablePort, name ?: "${hosts[0]}:$usablePort")
        }
    }
}

/**
 * What the QR code in Mirror Wall's pairing window says (docs/mirror-wall-cast.md, "Pairing"):
 * `mirrorwall://pair?code=123456`. It only saves typing the six digits.
 */
object PairLink {
    private const val PREFIX = "mirrorwall://pair?"

    /** The pairing code in `text`, or null if it isn't a pairing link with a six-digit code. */
    fun parse(text: String?): Int? {
        val trimmed = text?.trim() ?: return null
        if (!trimmed.startsWith(PREFIX, ignoreCase = true)) return null
        for (pair in trimmed.substring(PREFIX.length).split('&')) {
            if (pair.substringBefore('=') == "code") return CastSecurity.parseCode(pair.substringAfter('=', ""))
        }
        return null
    }
}
