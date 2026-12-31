package com.torrentviewer.core

import android.content.Context
import android.graphics.Bitmap
import androidx.compose.animation.Crossfade
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.produceState
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.graphics.BlendMode
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.CompositingStrategy
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import coil3.request.allowHardware
import com.composables.icons.lucide.R as L
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

// What a title's page shows on the phone and the TV alike.

/** How releases are listed, in Search and under a title: the ranking (seeds, then fit), or by size or seeders. */
enum class HitOrder(val label: String) { BEST("Best match"), BIGGEST("Biggest"), SMALLEST("Smallest"), SEEDERS("Most seeders") }

fun List<Hit>.ordered(order: HitOrder): List<Hit> = when (order) {
    HitOrder.BEST -> this
    HitOrder.BIGGEST -> sortedByDescending { it.size }
    HitOrder.SMALLEST -> sortedBy { it.size }
    HitOrder.SEEDERS -> sortedByDescending { it.seeders }
}

/** The seasons to pick from: the specials (season 0) after the rest. */
fun Title.seasons(): List<Int> = episodes.map { it.season }.distinct().sortedBy { if (it == 0) Int.MAX_VALUE else it }

fun seasonName(season: Int): String = if (season == 0) "Specials" else "Season $season"

/* -------------------------------------------------------------- scores */

/** Every other site's score with MDBList connected, and whether it is: IMDb's then joins them, out of the facts line. */
@Composable
fun rememberSiteRatings(title: Title): Pair<Boolean, List<SiteRating>> {
    val connected by Mdblist.connected.collectAsState()
    val sites by produceState(emptyList<SiteRating>(), title.imdb, connected) {
        value = if (connected) siteRatings(title.imdb, title.kind) else emptyList()
    }
    return connected to sites
}

/** One score in a soft pill, all the same height. */
@Composable
fun ScoreChip(content: @Composable () -> Unit) {
    Box(
        Modifier.height(30.dp).clip(CircleShape).background(Ink.text.copy(alpha = 0.08f)).padding(horizontal = 10.dp),
        contentAlignment = Alignment.Center,
    ) { content() }
}

/**
 * A site's logo and its score. RT's audience score has its popcorn, as on the site; Metacritic's
 * users' score a people mark by the logo.
 */
@Composable
fun SiteScore(r: SiteRating) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        if (r.audience && r.domain == "rottentomatoes.com") Lc(L.drawable.lucide_ic_popcorn, tint = Color(0xFFFFB600), size = 16.dp)
        else {
            // By its domain, from Google's favicon service, as the review links are.
            Artwork(
                "https://www.google.com/s2/favicons?sz=64&domain=${r.domain}", r.site,
                Modifier.size(16.dp).clip(RoundedCornerShape(4.dp)), scale = ContentScale.Fit, fill = false,
            )
            if (r.audience) Lc(L.drawable.lucide_ic_users, Modifier.padding(start = 3.dp), tint = Ink.muted, size = 12.dp)
        }
        Spacer(Modifier.width(6.dp))
        Text(r.score, style = Type.meta.copy(color = Ink.text, fontWeight = FontWeight.SemiBold), maxLines = 1, softWrap = false)
    }
}

/* ------------------------------------------------------------- AniList */

/** "86%  ·  its studio  ·  Episode 5 in 3d": an anime's own line on its page. */
fun AniList.Info.facts(now: Long = System.currentTimeMillis()): String = listOfNotNull(
    score?.let { "$it%" },
    studio,
    when {
        nextEpisode != null && nextAt != null -> "Episode $nextEpisode ${airsIn(nextAt, now)}"
        status == "FINISHED" -> episodes?.let { "$it episodes" } ?: "Finished"
        status == "NOT_YET_RELEASED" -> "Not out yet"
        else -> null
    },
).ifEmpty { listOf(AniList.NAME) }.joinToString("  ·  ")

/** Where it stands on the viewer's own list, for one signed in; null when it isn't on it. */
fun AniList.Info.onList(): String? = when {
    listStatus == "COMPLETED" -> "Completed on your list"
    (progress ?: 0) > 0 -> "On your list · $progress${episodes?.let { " of $it" }.orEmpty()} watched"
    listStatus != null -> "On your list"
    else -> null
}

/** "in 3d", "in 5h", "in 20m", "out now" — when an episode airs. */
internal fun airsIn(at: Long, now: Long): String {
    val mins = (at - now) / 60_000
    return when {
        mins <= 0 -> "out now"
        mins < 60 -> "in ${mins}m"
        mins < 1440 -> "in ${mins / 60}h"
        else -> "in ${mins / 1440}d"
    }
}

/* ----------------------------------------------------------- cinematic */

/** "Cinematic": the title's picture, blurred and washed with the page so the words over it read. */
@Composable
fun CinematicBackdrop(image: ImageBitmap?, modifier: Modifier = Modifier) {
    val page = Ink.bg
    // Light pages keep dark words: a heavier wash than dark pages need.
    val (top, mid, foot) = if (Ink.isDark) Triple(0.34f, 0.48f, 0.64f) else Triple(0.55f, 0.68f, 0.8f)
    Box(modifier.fillMaxSize()) {
        Crossfade(image, animationSpec = tween(320), label = "backdrop") { b ->
            if (b != null) Image(b, null, Modifier.fillMaxSize(), contentScale = ContentScale.Crop)
        }
        Box(Modifier.fillMaxSize().background(Brush.verticalGradient(0f to page.copy(alpha = top), 0.55f to page.copy(alpha = mid), 1f to page.copy(alpha = foot))))
    }
}

/** A wide picture melting into the backdrop at its left and foot: the art fades out, rather than a colour painted over it. */
fun Modifier.featherWide(): Modifier = graphicsLayer { compositingStrategy = CompositingStrategy.Offscreen }.drawWithContent {
    drawContent()
    drawRect(Brush.horizontalGradient(0f to Color.Transparent, 0.25f to Color.Black.copy(alpha = 0.15f), 1f to Color.Black, endX = size.width * 0.55f), blendMode = BlendMode.DstIn)
    drawRect(Brush.verticalGradient(0f to Color.Black, 1f to Color.Transparent, startY = size.height * 0.45f, endY = size.height), blendMode = BlendMode.DstIn)
}

/** A tiny copy of the picture, box-blurred: stretched to the screen it is a soft wash. */
suspend fun blurredBackdrop(context: Context, url: String): ImageBitmap? = runCatching {
    suspend fun load(from: String) = (coil3.SingletonImageLoader.get(context).execute(
        coil3.request.ImageRequest.Builder(context).data(from).size(128).allowHardware(false).build(),
    ).image as? coil3.BitmapImage)?.bitmap
    val bitmap = load(smallArt(url)) ?: load(url) ?: return@runCatching null
    withContext(Dispatchers.Default) {
        val w = bitmap.width
        val h = bitmap.height
        val px = IntArray(w * h)
        bitmap.getPixels(px, 0, w, 0, 0, w, h)
        val scratch = IntArray(px.size)
        val r = (minOf(w, h) / 12).coerceAtLeast(2)
        // Three box passes each way come out close to a gaussian.
        repeat(3) {
            blurPass(px, scratch, w, h, r, horizontal = true)
            blurPass(scratch, px, w, h, r, horizontal = false)
        }
        Bitmap.createBitmap(px, w, h, Bitmap.Config.ARGB_8888).asImageBitmap()
    }
}.getOrNull()

/** One running-sum box blur of radius [r] along every row (or column), edges clamped. */
private fun blurPass(src: IntArray, dst: IntArray, w: Int, h: Int, r: Int, horizontal: Boolean) {
    val len = if (horizontal) w else h
    val step = if (horizontal) 1 else w
    val n = 2 * r + 1
    repeat(if (horizontal) h else w) { line ->
        val start = if (horizontal) line * w else line
        var a = 0; var red = 0; var g = 0; var b = 0
        for (o in -r..r) {
            val p = src[start + o.coerceIn(0, len - 1) * step]
            a += p ushr 24; red += (p shr 16) and 255; g += (p shr 8) and 255; b += p and 255
        }
        repeat(len) { i ->
            dst[start + i * step] = ((a / n) shl 24) or ((red / n) shl 16) or ((g / n) shl 8) or (b / n)
            val out = src[start + (i - r).coerceAtLeast(0) * step]
            val inn = src[start + (i + r + 1).coerceAtMost(len - 1) * step]
            a += (inn ushr 24) - (out ushr 24)
            red += ((inn shr 16) and 255) - ((out shr 16) and 255)
            g += ((inn shr 8) and 255) - ((out shr 8) and 255)
            b += (inn and 255) - (out and 255)
        }
    }
}
