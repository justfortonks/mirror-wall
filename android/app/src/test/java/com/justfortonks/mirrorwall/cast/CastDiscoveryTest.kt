package com.justfortonks.mirrorwall.cast

import org.junit.Assert.assertEquals
import org.junit.Test

class CastDiscoveryTest {
    @Test
    fun triesTheMacsTXTAddressesBeforeNSDAddresses() {
        val txt = "192.168.6.5,10.0.0.7".toByteArray()
        val nsdHosts = listOf("10.0.0.8", "192.168.6.5", "10.0.0.8")
        assertEquals(listOf("192.168.6.5", "10.0.0.7", "10.0.0.8"), CastDiscovery.candidates(txt, nsdHosts))
    }

    @Test
    fun triesLinkLocalIPv4LastAndDropsIPv6WhenIPv4IsAvailable() {
        val txt = "169.254.1.2,fe80::1234,10.0.0.7".toByteArray()
        val nsdHosts = listOf("169.254.1.2", "192.168.6.5", "fe80::1%wlan0", "fd00::1", "169.254.1.3")
        assertEquals(listOf("10.0.0.7", "192.168.6.5", "169.254.1.2", "169.254.1.3"), CastDiscovery.candidates(txt, nsdHosts))
    }

    @Test
    fun ignoresGarbledTXTAndKeepsWellFormedEntries() {
        val txt = byteArrayOf(0xFF.toByte()) + ", bad,10.0.0.256,10.0.00.7, , 192.168.6.5 ".toByteArray()
        val nsdHosts = listOf("10.0.0.8")
        assertEquals(listOf("192.168.6.5", "10.0.0.8"), CastDiscovery.candidates(txt, nsdHosts))
        assertEquals(nsdHosts, CastDiscovery.candidates(byteArrayOf(0xFF.toByte()), nsdHosts))
    }

    @Test
    fun fallsBackToTheNSDHostWithoutTXTAddresses() {
        val host = listOf("192.168.6.5")
        assertEquals(host, CastDiscovery.candidates(null, host))
        assertEquals(host, CastDiscovery.candidates(byteArrayOf(), host))
        assertEquals(listOf("169.254.112.159"), CastDiscovery.candidates(null, listOf("169.254.112.159")))
        assertEquals(emptyList<String>(), CastDiscovery.candidates(null, emptyList()))
    }

    @Test
    fun keepsAnIPv6OnlyServiceFromAnOlderMac() {
        val host = "fe80::1%wlan0"
        assertEquals(listOf(host), CastDiscovery.candidates(null, listOf(host, host)))
    }

    @Test
    fun triesTheMacsUsableAddressBeforeTheFailedLinkLocalAddress() {
        val txt = "192.168.6.5".toByteArray()
        val nsdHosts = listOf("169.254.112.159")
        assertEquals(listOf("192.168.6.5", "169.254.112.159"), CastDiscovery.candidates(txt, nsdHosts))
    }
}
