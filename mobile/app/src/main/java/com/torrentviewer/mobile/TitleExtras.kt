package com.torrentviewer.mobile

import android.annotation.SuppressLint
import android.content.pm.ActivityInfo
import android.webkit.WebResourceRequest
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.activity.compose.BackHandler
import androidx.activity.compose.LocalActivity
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.grid.rememberLazyGridState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import android.graphics.Bitmap
import coil3.compose.AsyncImage
import coil3.request.ImageRequest
import coil3.request.transformations
import coil3.size.Size
import coil3.transform.Transformation
import com.composables.icons.lucide.R as L
import com.torrentviewer.core.logoOnDark
import com.torrentviewer.core.DECADES
import com.torrentviewer.core.studioGenres
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.rememberScrollState
import androidx.compose.runtime.CompositionLocalProvider
import com.torrentviewer.core.Artwork
import com.torrentviewer.core.Ink
import com.torrentviewer.core.Lc
import com.torrentviewer.core.Note
import com.torrentviewer.core.Review
import com.torrentviewer.core.Spinner
import com.torrentviewer.core.Studio
import com.torrentviewer.core.Title
import com.torrentviewer.core.Tmdb
import com.torrentviewer.core.TmdbCard
import com.torrentviewer.core.Type
import com.torrentviewer.core.reviewLinks
import dev.chrisbanes.haze.hazeSource
import kotlinx.coroutines.CancellationException

private val YOUTUBE_ID = Regex("[A-Za-z0-9_-]{6,20}")

/**
 * A trailer over the page, in YouTube's own player, which is the one way it may be shown. Turning the phone fills
 * the screen with it. Some trailers may only be watched on YouTube: the button there is always at hand.
 */
@SuppressLint("SetJavaScriptEnabled")
@Composable
fun TrailerDialog(id: String, name: String, onDismiss: () -> Unit) {
    val context = LocalContext.current
    val activity = LocalActivity.current
    // The rest of the app stays upright.
    DisposableEffect(Unit) {
        activity?.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_FULL_SENSOR
        onDispose { activity?.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_PORTRAIT }
    }
    Dialog(onDismiss, DialogProperties(usePlatformDefaultWidth = false, decorFitsSystemWindows = false)) {
        Box(Modifier.fillMaxSize().background(Color.Black)) {
            var web by remember { mutableStateOf<WebView?>(null) }
            // Off the screen, it is silent.
            androidx.lifecycle.compose.LifecycleResumeEffect(web) {
                web?.onResume()
                onPauseOrDispose { web?.onPause() }
            }
            if (YOUTUBE_ID.matches(id)) AndroidView(
                factory = {
                    WebView(it).apply {
                        setBackgroundColor(android.graphics.Color.BLACK)
                        settings.javaScriptEnabled = true
                        settings.mediaPlaybackRequiresUserGesture = false
                        settings.allowFileAccess = false
                        webViewClient = object : WebViewClient() {
                            // The player's own links leave for YouTube; nothing else takes this page's place.
                            override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean {
                                if (!request.isForMainFrame) return false
                                val host = request.url.host.orEmpty()
                                if (request.url.scheme == "https" && (host == "youtu.be" || host == "youtube.com" || host.endsWith(".youtube.com"))) openUrl(context, request.url.toString())
                                return true
                            }
                        }
                        // YouTube refuses a page that doesn't say whose it is: an app says so by its package.
                        loadDataWithBaseURL(
                            "https://${context.packageName}",
                            """<html><head><meta name="viewport" content="width=device-width"></head><body style="margin:0;background:#000">
                            <iframe style="border:0;width:100vw;height:100vh" referrerpolicy="strict-origin-when-cross-origin" allow="autoplay; encrypted-media"
                            src="https://www.youtube.com/embed/$id?autoplay=1&playsinline=1&rel=0&fs=0"></iframe></body></html>""",
                            "text/html", "utf-8", null,
                        )
                        web = this
                    }
                },
                modifier = Modifier.fillMaxSize().safeDrawingPadding().padding(vertical = if (isWide()) 0.dp else 64.dp),
                onRelease = { it.destroy() },
            )
            Row(Modifier.align(Alignment.TopStart).fillMaxWidth().safeDrawingPadding().padding(8.dp), verticalAlignment = Alignment.CenterVertically) {
                RoundIcon(L.drawable.lucide_ic_x, onDismiss)
                // Turned, the picture is under here: the buttons alone.
                Text(if (isWide()) "" else name, Modifier.weight(1f).padding(horizontal = 12.dp), style = Type.label.copy(color = Color.White, fontWeight = FontWeight.SemiBold), maxLines = 1, overflow = TextOverflow.Ellipsis)
                RoundIcon(L.drawable.lucide_ic_external_link, {
                    onDismiss()
                    openUrl(context, "https://www.youtube.com/watch?v=$id")
                })
            }
        }
    }
}

/** What viewers wrote on TMDB, read here; then the sites with more. */
@Composable
fun ReviewsSheet(title: Title, reviews: List<Review>, onDismiss: () -> Unit) {
    val context = LocalContext.current
    BottomSheet("Reviews of ${title.title}", onDismiss) {
        LazyColumn(contentPadding = PaddingValues(bottom = 12.dp)) {
            items(reviews) { r ->
                var whole by rememberSaveable(r.text) { mutableStateOf(false) }
                Tap({ whole = !whole }, Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 6.dp), RoundedCornerShape(14.dp)) {
                    Column(Modifier.fillMaxWidth().background(Ink.text.copy(alpha = 0.06f)).padding(14.dp)) {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Text(r.author, Modifier.weight(1f, fill = false), style = Type.label.copy(fontWeight = FontWeight.SemiBold), maxLines = 1, overflow = TextOverflow.Ellipsis)
                            r.score?.let {
                                Lc(L.drawable.lucide_ic_star, Modifier.padding(start = 10.dp, end = 4.dp), tint = Ink.imdb, size = 14.dp)
                                Text("$it/10", style = Type.meta.copy(color = Ink.text, fontWeight = FontWeight.SemiBold))
                            }
                            r.on?.let { Text(it, Modifier.padding(start = 10.dp), style = Type.meta.copy(color = Ink.faint, fontSize = 12.sp), maxLines = 1) }
                        }
                        Text(r.text, Modifier.padding(top = 6.dp), style = Type.body.copy(fontSize = 14.sp, color = Ink.muted), maxLines = if (whole) Int.MAX_VALUE else 5, overflow = TextOverflow.Ellipsis)
                    }
                }
            }
            if (reviews.isNotEmpty()) item {
                Text("From TMDB. More on these sites:", Modifier.padding(start = 20.dp, top = 14.dp, bottom = 4.dp), style = Type.meta.copy(color = Ink.faint))
            }
            items(reviewLinks(title)) { (site, url) ->
                Tap({
                    onDismiss()
                    openUrl(context, url)
                }, Modifier.fillMaxWidth(), RoundedCornerShape(0.dp)) {
                    Row(Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 13.dp), verticalAlignment = Alignment.CenterVertically) {
                        // Each site's own logo, by its domain, from Google's favicon service.
                        Artwork("https://www.google.com/s2/favicons?sz=64&domain=${android.net.Uri.parse(url).host}", site, Modifier.size(24.dp).clip(RoundedCornerShape(5.dp)), scale = ContentScale.Fit, fill = false)
                        Text(site, Modifier.weight(1f).padding(start = 12.dp), style = Type.label)
                        Lc(L.drawable.lucide_ic_external_link, tint = Ink.faint, size = 16.dp)
                    }
                }
            }
        }
    }
}

/** Dark under a studio's logo on either page: see [logoOnDark]. */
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

/** Its logo in its own colours, or its name when there is none to show. */
@Composable
private fun StudioPlate(s: Studio, modifier: Modifier, logo: Modifier) {
    val context = LocalContext.current
    var none by remember(s.logo) { mutableStateOf(s.logo == null) }
    Box(modifier.background(PLATE), contentAlignment = Alignment.Center) {
        if (!none) AsyncImage(
            remember(s.logo) { ImageRequest.Builder(context).data(s.logo).transformations(LogoOnDark).build() },
            s.name, logo, contentScale = ContentScale.Fit, onError = { none = true },
        )
        else Text(s.name, Modifier.padding(horizontal = 12.dp), style = Type.label.copy(fontSize = 13.sp, color = Color.White, fontWeight = FontWeight.SemiBold, textAlign = TextAlign.Center), maxLines = 2, overflow = TextOverflow.Ellipsis)
    }
}

/** Studios or networks by their logos, each opening what else is theirs. [margin]: the page's own at its sides, which the row runs on through. */
@Composable
fun StudioRow(heading: String, studios: List<Studio>, onStudio: (Studio) -> Unit, modifier: Modifier = Modifier, margin: Dp = 0.dp) {
    Column(modifier) {
        Text(heading, Modifier.padding(bottom = 10.dp), style = Type.title.copy(fontSize = 17.sp, fontWeight = FontWeight.Bold))
        LazyRow(Modifier.bleed(margin), contentPadding = PaddingValues(horizontal = margin), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            items(studios, key = { "${it.network}:${it.id}" }) { s ->
                Tap({ onStudio(s) }, Modifier.width(128.dp).height(72.dp), RoundedCornerShape(12.dp)) {
                    StudioPlate(s, Modifier.fillMaxSize(), Modifier.width(84.dp).height(36.dp))
                }
            }
        }
    }
}

/** What each studio's page has loaded this run, by studio and kind, with the last page of it: coming back from a film lands where it was. */
private val loadedStudios = HashMap<String, Pair<Int, List<TmdbCard>>>()

/** Everything a studio made or a network shows, best known first. */
@Composable
fun StudioScreen(studio: Studio, onOpen: (Title) -> Unit, onBack: () -> Unit) {
    BackHandler(onBack = onBack)
    var kind by rememberSaveable(studio.id) { mutableStateOf(if (studio.network) "tv" else "movie") }
    // Null is any.
    var genrePicked by rememberSaveable(studio.id) { mutableStateOf<String?>(null) }
    var decade by rememberSaveable(studio.id) { mutableStateOf<Int?>(null) }
    var atLeast by rememberSaveable(studio.id) { mutableStateOf<Int?>(null) }
    var picking by remember { mutableStateOf<String?>(null) }
    // One films have and series don't is off while series show.
    val genre = genrePicked?.takeIf { it in studioGenres(kind) }
    val slot = "${studio.network}:${studio.id}:$kind:$genre:$decade:$atLeast"
    var loaded by remember(slot) { mutableStateOf(loadedStudios[slot] ?: (0 to emptyList())) }
    var ended by remember(slot) { mutableStateOf(false) }
    var failed by remember(slot) { mutableStateOf(false) }
    val grid = rememberLazyGridState()
    val open = rememberCardOpener(onOpen)
    val nearEnd by remember { derivedStateOf { (grid.layoutInfo.visibleItemsInfo.lastOrNull()?.index ?: 0) >= grid.layoutInfo.totalItemsCount - 12 } }
    LaunchedEffect(slot, loaded.first, nearEnd, failed) {
        if (ended || failed || !nearEnd && loaded.first > 0) return@LaunchedEffect
        try {
            val next = Tmdb.madeBy(studio, kind, loaded.first + 1, genre, decade, atLeast)
            if (next.isEmpty()) ended = true
            else loaded = (loaded.first + 1 to (loaded.second + next).distinctBy { it.id }).also { loadedStudios[slot] = it }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            failed = true
        }
    }
    val haze = dev.chrisbanes.haze.rememberHazeState()
    Box(Modifier.fillMaxSize()) {
        LazyVerticalGrid(
            POSTER,
            Modifier.fillMaxSize().hazeSource(haze),
            grid,
            contentPadding = PaddingValues(start = EDGE, end = EDGE, bottom = 32.dp + LocalTabBarInset.current),
            horizontalArrangement = Arrangement.spacedBy(12.dp),
            verticalArrangement = Arrangement.spacedBy(16.dp),
        ) {
            item(span = { GridItemSpan(maxLineSpan) }, key = "head") {
                Column(Modifier.statusBarsPadding().padding(top = 56.dp)) {
                    StudioPlate(studio, Modifier.fillMaxWidth().height(132.dp).clip(RoundedCornerShape(16.dp)), Modifier.width(180.dp).height(64.dp))
                    Row(
                        Modifier.padding(top = 14.dp).bleed(EDGE).horizontalScroll(rememberScrollState()).padding(horizontal = EDGE),
                        horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically,
                    ) {
                        // A network has series alone.
                        if (!studio.network) {
                            Chip("Films", kind == "movie", onClick = { kind = "movie" })
                            Chip("Series", kind == "tv", onClick = { kind = "tv" })
                            Box(Modifier.padding(horizontal = 2.dp).width(1.dp).height(20.dp).background(Ink.stroke))
                        }
                        Chip(genre ?: "Any genre", genre != null, onClick = { picking = "genre" })
                        Chip(DECADES.find { it.first == decade }?.second ?: "Any year", decade != null, onClick = { picking = "year" })
                        // TMDB's score, as that is what it can narrow by: the cards' own come one at a time, after.
                        Chip(atLeast?.let { "TMDB $it+" } ?: "Any rating", atLeast != null, onClick = { picking = "rating" })
                        if (genre != null || decade != null || atLeast != null) Chip("Clear", false, icon = L.drawable.lucide_ic_x, onClick = { genrePicked = null; decade = null; atLeast = null })
                    }
                }
            }
            items(loaded.second, key = { "${it.kind}:${it.id}" }) { card ->
                TmdbPoster(card, { open(card) }, Modifier.fillMaxWidth())
            }
            if (loaded.first == 0 && !ended && !failed) items(12) { CardPlaceholder(Modifier.fillMaxWidth()) }
            item(span = { GridItemSpan(maxLineSpan) }, key = "foot") {
                when {
                    failed -> Column(Modifier.padding(vertical = 16.dp)) {
                        Note("TMDB can't be reached. Check the connection and try again.")
                        Button("Try again", { failed = false }, Modifier.padding(top = 12.dp))
                    }
                    !ended -> if (loaded.first > 0) Box(Modifier.fillMaxWidth().padding(vertical = 24.dp), contentAlignment = Alignment.Center) { Spinner(size = 28.dp) }
                    loaded.second.isEmpty() -> Note("Nothing here.", Modifier.padding(vertical = 16.dp))
                }
            }
        }
        FrostBackBar(haze, grid.scrolled(), studio.name, onBack)
    }
    CompositionLocalProvider(LocalPageHaze provides haze) {
        val close = { picking = null }
        when (picking) {
            "genre" -> Sheet("Genre", listOf(Option<String?>(null, "Any genre")) + studioGenres(kind).map { Option<String?>(it, it) }, genre, { genrePicked = it; close() }, close)
            "year" -> Sheet("Year", listOf(Option<Int?>(null, "Any year")) + DECADES.map { (y, label) -> Option<Int?>(y, label) }, decade, { decade = it; close() }, close)
            "rating" -> Sheet("Top rated",listOf(Option<Int?>(null, "Any rating")) + listOf(6, 7, 8).map { Option<Int?>(it, "TMDB $it+") }, atLeast, { atLeast = it; close() }, close)
        }
    }
}
