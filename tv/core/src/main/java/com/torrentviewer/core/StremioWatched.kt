package com.torrentviewer.core

import okio.ByteString.Companion.decodeBase64
import okio.ByteString.Companion.toByteString
import org.json.JSONArray
import java.io.ByteArrayOutputStream
import java.util.zip.Deflater
import java.util.zip.DeflaterOutputStream
import java.util.zip.InflaterInputStream

/*
 * Which episodes of a series were watched, as a Stremio library item keeps them in `state.watched`:
 * "tt2934286:1:5:5:eJyTZwAAAEAAIA==" is the last one watched, its place among the series' videos (from 1), and a bit
 * for each video, deflated. Stremio's own apps read and write it, so this follows their stremio-watched-bitfield to the letter.
 */

/** One of a series' videos: its [id] in Cinemeta, and the episode it is here, where seasons numbered by year count from 1. */
data class StremioVideo(val id: String, val ep: Ep)

/** Cinemeta's videos in the order Stremio's bits are in: by season, the specials (0) first, then by episode. */
fun stremioVideos(videos: JSONArray?): List<StremioVideo> {
    val all = videos?.objects().orEmpty().filter { it.str("id") != null && it.optInt("season", -1) >= 0 && it.optInt("episode", -1) >= 0 }
        .distinctBy { it.getString("id") }
        .sortedWith(compareBy({ it.optInt("season") }, { it.optInt("episode") }, { it.str("released").orEmpty() }))
    val years = all.map { it.optInt("season") }.filter { it > 0 }.distinct()
    val byYear = years.isNotEmpty() && years.all { it >= 1900 }
    return all.map { v ->
        val season = v.optInt("season")
        StremioVideo(v.getString("id"), Ep(if (byYear && season > 0) years.indexOf(season) + 1 else season, v.optInt("episode")))
    }
}

/** [field] as one flag a video; null when it can't be read, or is about a video that isn't in [videos]. */
private fun bitsOf(field: String?, videos: List<StremioVideo>): BooleanArray? {
    if (field.isNullOrBlank()) return BooleanArray(videos.size)
    val parts = field.split(':')
    val length = parts.getOrNull(parts.size - 2)?.toIntOrNull() ?: return null
    val anchor = parts.dropLast(2).joinToString(":")
    // How Stremio writes that there are no videos.
    if (anchor == "undefined") return BooleanArray(videos.size)
    val at = videos.indexOfFirst { it.id == anchor }
    if (at < 0) return null
    val bytes = runCatching { InflaterInputStream(parts.last().decodeBase64()!!.toByteArray().inputStream()).readBytes() }.getOrNull() ?: return null
    // Videos added before the anchor since it was written move every bit along.
    val moved = length - 1 - at
    return BooleanArray(videos.size) { i -> bytes.getOrNull(Math.floorDiv(i + moved, 8))?.let { it.toInt() shr Math.floorMod(i + moved, 8) and 1 == 1 } ?: false }
}

/** The episodes [field] has as watched; null when [videos] don't fit it. */
fun watchedEps(field: String?, videos: List<StremioVideo>): Set<Ep>? =
    bitsOf(field, videos)?.let { bits -> videos.filterIndexed { i, _ -> bits[i] }.map { it.ep }.toSet() }

/** [field] with [eps] watched, or not ([on]), and every other episode as it was; null when it can't be told: then it is left alone. */
fun withWatched(field: String?, videos: List<StremioVideo>, eps: Set<Ep>, on: Boolean): String? {
    if (videos.isEmpty()) return null
    val bits = bitsOf(field, videos) ?: return null
    videos.forEachIndexed { i, v -> if (v.ep in eps) bits[i] = on }
    val last = bits.lastIndexOf(true).coerceAtLeast(0)
    val bytes = ByteArray((bits.size + 7) / 8)
    bits.forEachIndexed { i, set -> if (set) bytes[i / 8] = (bytes[i / 8].toInt() or (1 shl i % 8)).toByte() }
    val packed = ByteArrayOutputStream().also { out -> DeflaterOutputStream(out, Deflater(6)).use { it.write(bytes) } }.toByteArray()
    return "${videos[last].id}:${last + 1}:${packed.toByteString().base64()}"
}
