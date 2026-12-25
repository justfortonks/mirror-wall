package com.justfortonks.mirrorwall.cast

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class PairingTest {
    @Test fun oldRecordsStillLoadWithoutRequiringEncryptionForUnknownTargets() {
        val computers = Pairing.decodeComputers("""[{"key":"old-key","name":"Desktop","pairedAt":123}]""")
        assertEquals(listOf(Pairing.Computer("old-key", "Desktop", 123)), computers)
        assertFalse(Pairing.requiresSecureConnection(computers, "Desktop", "192.168.1.2", 7350, false))
    }

    @Test fun eitherSlotNameOrTheSameHostOnAnyPortRequiresEncryption() {
        val computers = Pairing.decodeComputers(
            """[{"key":"key","name":"Desktop","pairedAt":123,"targets":["Picked slot","Welcomed slot","desktop.local:7350"]}]""",
        )
        assertTrue(Pairing.requiresSecureConnection(computers, "picked slot", "new.local", 7450, false))
        assertTrue(Pairing.requiresSecureConnection(computers, "Welcomed slot", "new.local", 7450, false))
        assertTrue(Pairing.requiresSecureConnection(computers, "Renamed slot", "Desktop.local", 7350, false))
        assertTrue(Pairing.requiresSecureConnection(computers, "Other slot", "DESKTOP.local", 7450, false))
        assertFalse(Pairing.requiresSecureConnection(computers, "Other slot", "other.local", 7350, false))
    }

    @Test fun aColonInASlotNameStillRequiresADirectNameMatch() {
        val computers = listOf(Pairing.Computer("key", "Desktop", 123, setOf("desktop.local:Stage", "desktop.local:")))
        assertTrue(Pairing.requiresSecureConnection(computers, "desktop.local:stage", "other.local", 7450, false))
        assertFalse(Pairing.requiresSecureConnection(computers, "Other slot", "desktop.local", 7450, false))
    }

    @Test fun anIpv6EndpointKeepsTheWholeHostWhenThePortChanges() {
        val computers = listOf(Pairing.Computer("key", "Desktop", 123)
            .withTargets("Picked slot", "Welcomed slot", "2001:db8::1234", 7350))
        assertTrue(Pairing.requiresSecureConnection(computers, "Other slot", "2001:DB8::1234", 7450, false))
        assertFalse(Pairing.requiresSecureConnection(computers, "Other slot", "2001:db8::1235", 7450, false))
    }

    @Test fun aSecureWelcomeAddsNewTargetsWithoutLosingEarlierOnes() {
        val computer = Pairing.Computer("key", "Desktop", 123)
            .withTargets("Picked slot", "Welcomed slot", "192.168.1.2", 7350)
            .withTargets("Welcomed slot", "Another slot", "192.168.1.3", 7450)
        assertEquals(
            setOf("Picked slot", "Welcomed slot", "192.168.1.2:7350", "Another slot", "192.168.1.3:7450"),
            computer.targets,
        )
    }

    @Test fun aSecureSessionRequiresEncryptionOnReconnectEvenWithoutRememberedTargets() {
        assertTrue(Pairing.requiresSecureConnection(emptyList(), "Slot", "new.local", 7350, true))
        assertFalse(Pairing.requiresSecureConnection(emptyList(), "Slot", "new.local", 7350, false))
    }
}
