package com.torrentviewer.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File

class TsLengthTest {
    /** [seconds] of packets, 1000 a second, each tenth with a clock stamp; [disc] puts a Blu-ray's 4 bytes before each. */
    private fun film(seconds: Int, disc: Boolean, from: Long): ByteArray {
        val size = if (disc) 192 else 188
        val b = ByteArray(seconds * 1000 * size)
        for (i in 0 until seconds * 1000) {
            val p = i * size + size - 188
            b[p] = 0x47
            b[p + 1] = 0x10
            b[p + 2] = 0x11
            b[p + 3] = 0x10
            if (i % 10 != 0) continue
            val clock = (from + i * 90L) % (1L shl 33)
            b[p + 3] = 0x30
            b[p + 4] = 7
            b[p + 5] = 0x10
            b[p + 6] = (clock shr 25).toByte()
            b[p + 7] = (clock shr 17).toByte()
            b[p + 8] = (clock shr 9).toByte()
            b[p + 9] = (clock shr 1).toByte()
            b[p + 10] = (clock shl 7).toByte()
        }
        return b
    }

    private fun length(film: ByteArray, name: String): Long {
        val file = File.createTempFile("film", name).apply { writeBytes(film) }
        val server = LocalFileServer(file, film.size.toLong(), { true }, { _, _ -> }, {}, readable = { _, want -> want })
        server.start()
        return try { tsLength(server.url, emptyMap()) } finally { server.stop(); file.delete() }
    }

    @Test fun readsTheLengthOffTheStreamsOwnClock() {
        assertEquals(59_990, length(film(60, disc = false, from = 12345), ".ts"))
        assertEquals(59_990, length(film(60, disc = true, from = 12345), ".m2ts"))
        // The clock goes round to 0 on the way.
        assertEquals(59_990, length(film(60, disc = true, from = (1L shl 33) - 900_000), ".m2ts"))
        assertEquals(0, length(ByteArray(5_000_000) { it.toByte() }, ".ts"))
    }

    @Test fun aSkipIsMeasuredFromTheSpotPlaying() {
        // An hour in, yet only a quarter of the file used: 10 seconds on is near here, not at half.
        val at = tsSpot(3_610_000, 3_600_000, 0.25f, 7_200_000)
        assertTrue("$at", at > 0.25f && at < 0.26f)
        assertTrue(tsSpot(3_590_000, 3_600_000, 0.25f, 7_200_000) in 0.24f..0.2499f)
        assertEquals(0.5f, tsSpot(3_600_000, 0, 0f, 7_200_000), 0.001f)
        assertEquals(0f, tsSpot(0, 3_600_000, 0.25f, 7_200_000), 0f)
    }
}
