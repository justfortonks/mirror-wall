package com.justfortonks.mirrorwall.cast

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class LogTailTest {
    private val log = (1..10).joinToString("\n") { "line $it" } + "\n"

    @Test
    fun keepsTheLastLines() {
        assertEquals("line 8\nline 9\nline 10", LogTail.last(log, maxLines = 3, maxBytes = 10_000))
        assertEquals(log.trimEnd(), LogTail.last(log, maxLines = 400, maxBytes = 10_000))
    }

    @Test
    fun dropsWholeLinesToFitTheByteLimit() {
        // "line 10" is 7 bytes plus a newline, the others 6 plus a newline: 8 + 7 + 7 = 22.
        assertEquals("line 8\nline 9\nline 10", LogTail.last(log, maxLines = 400, maxBytes = 22))
        assertEquals("line 9\nline 10", LogTail.last(log, maxLines = 400, maxBytes = 21))
    }

    @Test
    fun countsBytesNotCharacters() {
        // Each "é" is two bytes in UTF-8.
        val text = "ééééé\nééééé\n"
        assertEquals("ééééé", LogTail.last(text, maxLines = 10, maxBytes = 11))
        assertEquals("ééééé\nééééé", LogTail.last(text, maxLines = 10, maxBytes = 22))
    }

    @Test
    fun handlesEmptyAndWindowsLineEndings() {
        assertEquals("", LogTail.last("", maxLines = 5, maxBytes = 100))
        assertEquals("a\nb", LogTail.last("a\r\nb\r\n", maxLines = 5, maxBytes = 100))
    }

    @Test
    fun cutsAnAbsurdlyLongLine() {
        val huge = "x".repeat(100_000)
        val tail = LogTail.last("first\n$huge\n", maxLines = 5, maxBytes = 128 * 1024)
        assertTrue(tail.length < 5_000)
        assertTrue(tail.startsWith("first\nxxx"))
    }
}
