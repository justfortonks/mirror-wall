package com.justfortonks.mirrorwall.cast

import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class CastStatusTest {
    @After
    fun resetStatus() {
        CastStatus.stopAskingForCode()
        CastStatus.set(false, "")
    }

    @Test
    fun lateScannerErrorKeepsTheActiveShareAndStopControl() {
        CastStatus.set(true, "Sharing to Demo")
        CastStatus.showWhenIdle("Invalid QR code")
        assertTrue(CastStatus.sharing)
        assertEquals("Sharing to Demo", CastStatus.text)
    }

    @Test
    fun aFailedScanStillAllowsThePairingCodeToBeTyped() {
        CastStatus.set(true, "Pair with Demo")
        var answer: Int? = null
        CastStatus.askForCode("Demo") { answer = it }
        CastStatus.showWhenIdle("Scan failed")
        assertEquals("Demo", CastStatus.pairingWith)
        CastStatus.answerCode(123456)
        assertEquals(123456, answer)
        assertTrue(CastStatus.sharing)
    }

    @Test
    fun errorsAreVisibleAfterTheServiceStops() {
        CastStatus.set(true, "Sharing to Demo")
        CastStatus.set(false, "Stopped")
        CastStatus.showWhenIdle("Invalid QR code")
        assertFalse(CastStatus.sharing)
        assertEquals("Invalid QR code", CastStatus.text)
    }
}
