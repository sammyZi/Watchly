package com.torrentviewer.core

import java.io.File

// Apart from TorrentStream.kt, whose file class loads libtorrent: rollCut is unit-tested on the JVM.

/** libholes: frees a stretch of a file in place, its size unchanged. */
internal object Holes {
    private val loaded = runCatching { System.loadLibrary("holes") }.isSuccess

    @JvmStatic private external fun punchHole(path: String, offset: Long, length: Long): Int

    /** 0 once freed; otherwise -errno, or -1 when the library is missing. */
    fun punch(file: File, offset: Long, length: Long): Int = if (loaded) punchHole(file.path, offset, length) else -1
}

/** A stretch a roll frees: file bytes [from, to), and the pieces they touch, which the torrent no longer has. */
internal data class Cut(val from: Long, val to: Long, val pieces: IntRange)

/**
 * What goes of a pack's other file at [offset] (torrent bytes), [size] long, when a start is kept that claims the
 * torrent bytes in [keep] ([from, to) each): null, all of it (delete it); else its own byte ranges [from, to) outside
 * them — the share of a boundary piece, or the next episode's head, stays, as the kept start claims those pieces.
 */
internal fun besideCuts(offset: Long, size: Long, keep: List<Pair<Long, Long>>): List<Pair<Long, Long>>? {
    val end = offset + size
    val inside = keep.map { (a, b) -> maxOf(a, offset) to minOf(b, end) }.filter { it.first < it.second }.sortedBy { it.first }
    if (inside.isEmpty()) return null
    val cuts = mutableListOf<Pair<Long, Long>>()
    var at = offset
    for ((a, b) in inside) {
        if (a > at) cuts += (at - offset) to (a - offset)
        at = maxOf(at, b)
    }
    if (at < end) cuts += (at - offset) to size
    return cuts
}

/**
 * [cuts], down to the pieces in [held]: one still coming in keeps its blocks, which the torrent goes on counting on.
 * [fileStart] is where the file begins in the torrent.
 */
internal fun heldCuts(cuts: List<Cut>, held: Set<Int>, fileStart: Long, pieceLen: Long): List<Cut> = cuts.flatMap { cut ->
    val runs = mutableListOf<IntRange>()
    for (p in cut.pieces) if (p in held) {
        val last = runs.lastOrNull()
        if (last?.last == p - 1) runs[runs.lastIndex] = last.first..p else runs += p..p
    }
    runs.map { Cut(maxOf(cut.from, it.first * pieceLen - fileStart), minOf(cut.to, (it.last + 1) * pieceLen - fileStart), it) }
}

/** The start of a file a roll leaves alone: a player that reopens reads the header there before it can seek. */
private const val ROLL_HEAD_BYTES = 8L * 1024 * 1024

/**
 * Where a roll cuts: all of the file but its head, file bytes [keepFrom]..[keepTo] and the tail
 * from piece [tailFrom] (the index players seek by). What lies ahead goes too: after a seek back,
 * the stretch left behind further on would otherwise sit there, the cap stay full, and the roll
 * come round again and again. Cuts meet the kept pieces on piece boundaries.
 */
internal fun rollCuts(fileStart: Long, fileLen: Long, keepFrom: Long, keepTo: Long, tailFrom: Int, pieceLen: Long): List<Cut> {
    // Pieces [a, b) as file bytes.
    fun cut(a: Long, b: Long): Cut? {
        val from = maxOf(0, a * pieceLen - fileStart)
        val to = minOf(fileLen, b * pieceLen - fileStart)
        return if (to > from) Cut(from, to, a.toInt() until b.toInt()) else null
    }
    val from = (fileStart + maxOf(0, keepFrom)) / pieceLen
    val to = (fileStart + keepTo) / pieceLen + 1
    val headEnd = (fileStart + minOf(ROLL_HEAD_BYTES, fileLen) - 1) / pieceLen + 1
    return listOfNotNull(cut(headEnd, from), cut(maxOf(to, headEnd), tailFrom.toLong()))
}
