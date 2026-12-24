package com.torrentviewer.core

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.net.HttpURLConnection
import java.net.URL
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicLong

class LocalFileServerTest {
    private val size = 20 * 1024 * 1024 + 123
    private val bytes = ByteArray(size).also { java.util.Random(7).nextBytes(it) }

    private fun <T> served(readable: (Long, Int) -> Int, use: (String) -> T): T {
        val file = File.createTempFile("film", ".mkv").apply { writeBytes(bytes) }
        val server = LocalFileServer(file, size.toLong(), { error("not asked with readable given") }, { _, _ -> }, {}, readable = readable)
        server.start()
        return try { use(server.url) } finally { server.stop(); file.delete() }
    }

    private fun get(url: String, range: String? = null) =
        (URL(url).openConnection() as HttpURLConnection).apply { range?.let { setRequestProperty("Range", it) } }.inputStream.use { it.readBytes() }

    /** Each question waits for the torrent's network thread, so there are to be few. */
    @Test fun whatIsOnDiskIsAskedAboutSeldom() {
        val asked = AtomicInteger()
        served({ _, want -> asked.incrementAndGet(); want }) { assertArrayEquals(bytes, get(it)) }
        assertTrue("asked ${asked.get()} times", asked.get() <= 6)
    }

    @Test fun nothingIsSentBeforeItArrives() {
        // What is still to come reads as "0 here", and the file grows by odd amounts, as blocks do.
        val arrived = AtomicLong(0)
        val from = 1_000_003L
        val got = served({ at, want -> (arrived.addAndGet(700_001) - at).coerceIn(0, want.toLong()).toInt() }) { get(it, "bytes=$from-") }
        assertArrayEquals(bytes.copyOfRange(from.toInt(), size), got)
    }

    @Test fun aShortRangeIsJustThat() = assertEquals(10, served({ _, want -> want }) { get(it, "bytes=5-14") }.size)
}
