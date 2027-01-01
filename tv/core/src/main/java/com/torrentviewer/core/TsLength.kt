package com.torrentviewer.core

import java.net.HttpURLConnection
import java.net.URL

/*
 * How long a .ts or .m2ts runs (broadcasts, and the films on a Blu-ray). Nothing in the file says so, and libVLC
 * only works it out from a file on disk: over http it says 0, and then takes no jump to a time. The clock stamped
 * into the stream is read at both ends instead.
 */

/** Stamps are a tenth of a second apart at most: 2MB at a disc's full speed. Of the end, less is asked for first, as it may have to be downloaded. */
private const val TS_HEAD = 2 * 1024 * 1024
private val TS_TAILS = listOf(256 * 1024, TS_HEAD)

/** The clock is 33 bits, at 90 a millisecond, and goes round to 0. */
private const val TS_WRAP = 1L shl 33

internal class TsStamp(val pid: Int, val clock: Long)

/** The first clock stamp in [b], or the last; only [pid]'s own if given, as each programme in a broadcast has its own clock. */
internal fun tsStamp(b: ByteArray, last: Boolean = false, pid: Int? = null): TsStamp? {
    // A disc puts 4 bytes before each packet of 188. The cut can fall anywhere, so find where packets begin.
    for (size in intArrayOf(188, 192)) {
        val start = (0 until size).firstOrNull { o -> (0 until 8).all { b.getOrNull(o + it * size) == 0x47.toByte() } } ?: continue
        fun at(i: Int) = b[i].toInt() and 0xff
        val packets = start..b.size - 188 step size
        for (p in if (last) packets.reversed() else packets) {
            if (at(p) != 0x47 || at(p + 3) and 0x20 == 0 || at(p + 4) < 7 || at(p + 5) and 0x10 == 0) continue
            val of = (at(p + 1) and 0x1f shl 8) or at(p + 2)
            if (pid != null && of != pid) continue
            return TsStamp(of, (at(p + 6).toLong() shl 25) or (at(p + 7).toLong() shl 17) or (at(p + 8).toLong() shl 9) or (at(p + 9).toLong() shl 1) or (at(p + 10).toLong() shr 7))
        }
    }
    return null
}

/**
 * The running time of the file at [url] in ms, or 0 if it can't be told (a live channel has no end to read). Waits on the network, and is asked before
 * the player opens the file: the stream's server lets go of a waiting reader once another connects.
 */
internal fun tsLength(url: String, headers: Map<String, String>): Long {
    var size = 0L
    fun part(range: String): ByteArray {
        val c = URL(url).openConnection() as HttpURLConnection
        try {
            headers.forEach { (k, v) -> c.setRequestProperty(k, v) }
            c.setRequestProperty("Range", "bytes=$range")
            c.connectTimeout = 15_000
            // The end of a torrent's file may have to come first. Without it the film still plays, only with no length.
            c.readTimeout = 20_000
            if (c.responseCode != 206) return ByteArray(0)
            size = c.getHeaderField("Content-Range")?.substringAfterLast('/')?.toLongOrNull() ?: 0L
            return c.inputStream.use { it.readBytes() }
        } finally {
            c.disconnect()
        }
    }
    val first = tsStamp(part("0-${TS_HEAD - 1}")) ?: return 0
    if (size <= TS_HEAD) return 0
    val end = TS_TAILS.firstNotNullOfOrNull { tsStamp(part("${size - it}-${size - 1}"), last = true, pid = first.pid) } ?: return 0
    return Math.floorMod(end.clock - first.clock, TS_WRAP) / 90
}

/**
 * Where in the file, 0 to 1, [ms] is: a jump libVLC does take. Measured from the spot playing now ([atMs], [atSpot]),
 * not from the start: a film's quiet and busy parts take different room, and a skip of 10 seconds landed minutes away.
 */
internal fun tsSpot(ms: Long, atMs: Long, atSpot: Float, lengthMs: Long): Float {
    val spot = when {
        atMs !in 1 until lengthMs || atSpot <= 0f || atSpot >= 1f -> ms.toDouble() / lengthMs
        ms < atMs -> atSpot.toDouble() * ms / atMs
        else -> atSpot + (1.0 - atSpot) * (ms - atMs) / (lengthMs - atMs)
    }
    return spot.coerceIn(0.0, 0.999).toFloat()
}
