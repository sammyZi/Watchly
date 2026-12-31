package com.torrentviewer.core

import android.graphics.Bitmap
import androidx.compose.animation.core.Animatable
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.widthIn
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.blur
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.DpSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import coil3.compose.AsyncImage
import coil3.request.ImageRequest
import coil3.request.transformations
import coil3.size.Size
import coil3.transform.Transformation
import kotlinx.coroutines.delay

// Pieces of the title, search and profile pages that the phone and the TV draw alike.

/** A film everyone knows for each genre's tile, by its IMDb id. */
private val GENRE_ART = mapOf(
    "Anime" to "tt9335498", "Action" to "tt2911666", "Adventure" to "tt0082971", "Animation" to "tt4633694", "Comedy" to "tt2278388",
    "Crime" to "tt0068646", "Documentary" to "tt7775622", "Drama" to "tt0111161", "Family" to "tt0099785", "Fantasy" to "tt0241527",
    "History" to "tt15398776", "Horror" to "tt1396484", "Mystery" to "tt8946378", "Romance" to "tt3783958", "Sci-Fi" to "tt0816692",
    "Sport" to "tt0075148", "Thriller" to "tt0114369", "War" to "tt8579674", "Western" to "tt1853728",
)
/** The tiles a kids profile gets: none whose scene isn't for them. */
val KIDS_GENRES = listOf("Animation", "Family", "Adventure", "Fantasy")

/** Over a genre's still: darker towards the name, and never quite black, or a night scene's tile is lost on the page. */
private val GENRE_SHADE = Brush.verticalGradient(0f to Color.White.copy(alpha = 0.1f), 0.45f to Color(0x33202024), 1f to Color(0xE0202024))

/** A genre to browse: a scene everyone knows, with its name at the foot. Fills what it is put in. */
@Composable
fun GenreFace(genre: String) {
    Box(Modifier.fillMaxSize().background(Color(0xFF202024))) {
        Artwork("https://images.metahub.space/background/small/${GENRE_ART[genre]}/img", "", Modifier.fillMaxSize(), fill = false)
        Box(Modifier.fillMaxSize().background(GENRE_SHADE))
        Text(tr(genre), Modifier.align(Alignment.BottomStart).padding(horizontal = 12.dp, vertical = 9.dp), style = Type.label.copy(fontSize = 16.sp, color = Color.White, fontWeight = FontWeight.Bold), maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

/** This week's films and series turn about, from what is in memory; empty until [Meta.catalog] has been asked. */
fun popularNow(): List<Title> = unwatched(Kids.only(interleave(listOf("movie", "tv").map { Meta.peekCatalog(it, TRENDING_SHELF).orEmpty() }))).take(20)

/**
 * A genre's films and series turn about, so both lead: one after the other, the series only began past every film.
 * Cinemeta's film lists carry some series too (Cyberpunk: Edgerunners): those go from the films, or the film's copy
 * could come first and open with no seasons.
 */
fun filmsAndSeries(films: List<Title>, shows: List<Title>): List<Title> {
    val ids = shows.mapTo(HashSet()) { it.imdb }
    return unwatched(Kids.only(interleave(listOf(shows, films.filter { it.imdb !in ids }))))
}

/** Dark under a studio's logo, on a light page too: see [logoOnDark]. */
private val PLATE = Brush.linearGradient(listOf(Color(0xFF34343A), Color(0xFF1B1B1F)))

private object LogoOnDark : Transformation() {
    override val cacheKey = "logo-on-dark"
    override suspend fun transform(input: Bitmap, size: Size): Bitmap {
        val pixels = IntArray(input.width * input.height)
        input.getPixels(pixels, 0, input.width, 0, 0, input.width, input.height)
        logoOnDark(pixels)
        return Bitmap.createBitmap(pixels, input.width, input.height, Bitmap.Config.ARGB_8888)
    }
}

/** Its logo in its own colours, or its name when there is none to show. [bare]: straight on the page, with no plate under it. */
@Composable
fun StudioPlate(s: Studio, modifier: Modifier, logo: Modifier, bare: Boolean = false) {
    val context = LocalContext.current
    var none by remember(s.logo) { mutableStateOf(s.logo == null) }
    // Logos come made for white paper: on a light page, with no plate, it is right as it is.
    val onDark = !bare || Ink.isDark
    Box(if (bare) modifier else modifier.background(PLATE), contentAlignment = Alignment.Center) {
        if (!none) AsyncImage(
            remember(s.logo, onDark) { ImageRequest.Builder(context).data(s.logo).apply { if (onDark) transformations(LogoOnDark) }.build() },
            s.name, logo, contentScale = ContentScale.Fit, onError = { none = true },
        )
        else Text(s.name, Modifier.padding(horizontal = if (bare) 0.dp else 12.dp), style = Type.label.copy(fontSize = 13.sp, color = if (onDark) Color.White else Ink.text, fontWeight = FontWeight.SemiBold, textAlign = TextAlign.Center), maxLines = 2, overflow = TextOverflow.Ellipsis)
    }
}

/** The title's mark with its network or first studio beside it: [plate] draws that one, [apart] from the title. */
@Composable
fun MarkAndStudio(title: Title, studios: List<Studio>, modifier: Modifier, maxWidth: Dp, maxHeight: Dp, style: TextStyle, apart: Dp, plate: @Composable (Studio) -> Unit) {
    val studio = studios.firstOrNull { it.logo != null }?.takeUnless { Kids.on }
    // Not before the title's own logo: it would sit at the far side, then jump in.
    var shown by remember(title.logo) { mutableStateOf(false) }
    Row(modifier, verticalAlignment = Alignment.CenterVertically) {
        TitleMark(title, Modifier.weight(1f, fill = false).widthIn(max = maxWidth), maxHeight, style) { shown = true }
        if (shown && studio != null) {
            // Not AnimatedVisibility, which cuts off what the TV's focus grows past its edge.
            val fade = remember { Animatable(0f) }
            LaunchedEffect(Unit) { fade.animateTo(1f) }
            Box(Modifier.padding(start = apart).graphicsLayer { alpha = fade.value }) { plate(studio) }
        }
    }
}

/** The pause screen's: the title's mark with its network's or first studio's logo, straight on the picture and only to look at. */
@Composable
fun PausedMark(title: Title, maxHeight: Dp, style: TextStyle, logo: DpSize, apart: Dp) {
    val studios by produceState(emptyList<Studio>(), title.imdb) { value = Tmdb.title(title.imdb, title.kind)?.studios.orEmpty() }
    MarkAndStudio(title, studios, Modifier, Dp.Infinity, maxHeight, style, apart) { StudioPlate(it, Modifier.widthIn(max = logo.width), Modifier.height(logo.height), bare = true) }
}

/** The scores looked up this run, by what each card is known by. */
private val scores = HashMap<String, String>()

/** A card's IMDb score where its list came without one. Asked once the card has stayed in view a moment, so a fling past asks nothing. */
@Composable
fun imdbScore(card: String, kind: String, imdb: suspend () -> String?): String? {
    val score by produceState(scores[card], card) {
        if (value != null) return@produceState
        delay(300)
        value = imdb()?.takeIf { it.startsWith("tt") }?.let { Meta.ratingOf(it, kind) }?.also { scores[card] = it }
    }
    return score
}

/** Below this an episode hasn't been begun. */
const val STARTED = 0.02

/** An episode's picture, blurred past telling while [hidden]. Before Android 12 there is no blur: no picture then. */
@Composable
fun SpoilerArt(url: String?, name: String, fallback: String?, hidden: Boolean) {
    if (hidden && android.os.Build.VERSION.SDK_INT < 31) Box(Modifier.fillMaxSize().background(Ink.surface2))
    else Artwork(url, if (hidden) "" else name, Modifier.fillMaxSize().then(if (hidden) Modifier.blur(18.dp) else Modifier), fallback = fallback)
}

/** Seconds until [id]'s PIN may be tried again, counting down; looked at afresh after each of [tries]. */
@Composable
fun pinWaitSeconds(id: String, tries: Int): Int {
    var left by remember(id, tries) { mutableStateOf(Profiles.pinWaitLeft(id)) }
    LaunchedEffect(id, tries) {
        while (left > 0) {
            delay(500)
            left = Profiles.pinWaitLeft(id)
        }
    }
    return ((left + 999) / 1000).toInt()
}

fun tooManyTries(seconds: Int) = "Too many wrong tries. Try again in ${clock(seconds.toDouble())}"
