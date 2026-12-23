package com.torrentviewer.core

import org.junit.Assert.assertEquals
import org.junit.Test

class FirstBlocksTest {
    private val piece = 16L * 1024 * 1024
    private val block = 16_384L

    /** Read back the way our libtorrent does: piece, first block, how many. */
    private fun read(at: Long, bytes: Long) = firstBlocks(at, bytes, piece).map { (p, t) -> val b = -(t + 1_000_000_000); Triple(p, b / 8192, b % 8192) }

    @Test fun anEpisodeStartingLateInAPieceRunsOnIntoTheNext() =
        assertEquals(listOf(Triple(3, 1000, 24), Triple(4, 0, 104)), read(3 * piece + 1000 * block, 128 * block))

    @Test fun anIndexOfAFewKilobytesIsAFewBlocks() =
        assertEquals(listOf(Triple(7, 597, 3)), read(7 * piece + 600 * block - 38_668, 38_668))

    @Test fun nothingWantedIsNothingAsked() = assertEquals(emptyList<Triple<Int, Int, Int>>(), read(0, 0))
}
