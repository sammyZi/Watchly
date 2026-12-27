package com.torrentviewer.core

/** A named point in a film. [at] in seconds. */
data class Chapter(val at: Double, val name: String)

/** The chapter playing at [at]; null before the first, or with none. */
fun chapterAt(chapters: List<Chapter>, at: Double): Chapter? = chapters.lastOrNull { it.at <= at + 0.5 }

/**
 * The chapters of a Matroska file from its first bytes, [head]: Media3 plays the file but passes over them.
 * They sit ahead of the picture, so what the player reads to open the file holds them. Nothing when the file is no
 * Matroska, has none, or keeps them further in than [head] goes.
 */
fun matroskaChapters(head: ByteArray): List<Chapter> = runCatching {
    var found: List<Chapter> = emptyList()
    each(head, 0, head.size) { id, from, to ->
        if (id == SEGMENT) each(head, from, minOf(to, head.size)) { inner, a, b ->
            if (inner == CHAPTERS && b <= head.size) found = editions(head, a, b)
            inner != CLUSTER && inner != CHAPTERS
        }
        id != SEGMENT
    }
    found
}.getOrDefault(emptyList())

private const val SEGMENT = 0x18538067L
private const val CLUSTER = 0x1F43B675L
private const val CHAPTERS = 0x1043A770L

/** The first edition that has chapters: a disc's other cuts are further editions. */
private fun editions(b: ByteArray, from: Int, to: Int): List<Chapter> {
    var out: List<Chapter> = emptyList()
    each(b, from, to) { id, a, z ->
        if (id == 0x45B9L) out = atoms(b, a, z)
        out.isEmpty()
    }
    // One chapter is the whole film: nothing to go to.
    return out.sortedBy { it.at }.takeIf { it.size > 1 }.orEmpty()
}

private fun atoms(b: ByteArray, from: Int, to: Int): List<Chapter> {
    val out = ArrayList<Chapter>()
    each(b, from, to) { id, a, z ->
        if (id == 0xB6L) {
            var ns = 0L
            var name = ""
            var hidden = false
            each(b, a, z) { part, pa, pz ->
                when (part) {
                    0x91L -> ns = number(b, pa, pz)
                    0x98L -> hidden = number(b, pa, pz) == 1L
                    0x80L -> each(b, pa, pz) { word, wa, wz ->
                        if (word == 0x85L && name.isEmpty()) name = String(b, wa, wz - wa, Charsets.UTF_8).trimEnd('\u0000').trim()
                        true
                    }
                }
                true
            }
            if (!hidden) out += Chapter(ns / 1e9, name)
        }
        true
    }
    return out.mapIndexed { i, c -> if (c.name.isEmpty()) c.copy(name = "Chapter ${i + 1}") else c }
}

private fun number(b: ByteArray, from: Int, to: Int): Long = (from until to).fold(0L) { n, i -> (n shl 8) or (b[i].toLong() and 0xFF) }

/** Each element between [from] and [to], as its id and where its contents start and end, until [visit] says false. */
private fun each(b: ByteArray, from: Int, to: Int, visit: (id: Long, start: Int, end: Int) -> Boolean) {
    var at = from
    while (at < to) {
        val idLength = Integer.numberOfLeadingZeros(b[at].toInt() and 0xFF) - 23
        if (idLength > 4 || at + idLength >= to) return
        val id = number(b, at, at + idLength)
        at += idLength
        val sizeLength = Integer.numberOfLeadingZeros(b[at].toInt() and 0xFF) - 23
        if (sizeLength > 8 || at + sizeLength > to) return
        val all = (1L shl (7 * sizeLength)) - 1
        val size = number(b, at, at + sizeLength) and all
        at += sizeLength
        // All ones is "not said": a stream still being written, whose contents run on.
        val end = if (size == all || at + size > Int.MAX_VALUE) Int.MAX_VALUE else (at + size).toInt()
        if (!visit(id, at, end) || end <= at && size != 0L) return
        at = end
    }
}
