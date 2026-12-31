@file:OptIn(androidx.compose.foundation.ExperimentalFoundationApi::class)

package com.torrentviewer.tv

import android.annotation.SuppressLint
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.webkit.WebResourceRequest
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.compose.foundation.background
import androidx.compose.foundation.focusable
import androidx.compose.foundation.gestures.LocalBringIntoViewSpec
import androidx.compose.foundation.gestures.animateScrollBy
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyGridState
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.grid.rememberLazyGridState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.focusRestorer
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.layout.layout
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.composables.icons.lucide.R as L
import com.torrentviewer.core.ADDON_SHELF
import com.torrentviewer.core.DECADES
import com.torrentviewer.core.Ink
import com.torrentviewer.core.Kids
import com.torrentviewer.core.Lc
import com.torrentviewer.core.Sort
import com.torrentviewer.core.TOP_SHELF
import com.torrentviewer.core.TRENDING_SHELF
import com.torrentviewer.core.sortTitles
import com.torrentviewer.core.Meta
import com.torrentviewer.core.Note
import com.torrentviewer.core.Review
import com.torrentviewer.core.Spinner
import com.torrentviewer.core.Studio
import com.torrentviewer.core.StudioPlate
import com.torrentviewer.core.Title
import com.torrentviewer.core.Tmdb
import com.torrentviewer.core.TmdbCard
import com.torrentviewer.core.Type
import com.torrentviewer.core.decadeOf
import com.torrentviewer.core.filmsAndSeries
import com.torrentviewer.core.imdbScore
import com.torrentviewer.core.studioGenres
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/* -------------------------------------------------------------- trailer */

private val YOUTUBE_ID = Regex("[A-Za-z0-9_-]{6,20}")

/** YouTube's own player, the one way a trailer may be shown, with what the remote asks of it. It says how it went by going to an address of ours. */
private fun trailerPage(id: String) = """<html><head><meta name="viewport" content="width=device-width">
<style>body{margin:0;background:#000;overflow:hidden}iframe,#p{border:0;width:100vw;height:100vh}</style></head><body><div id="p"></div><script>
var p;
function onYouTubeIframeAPIReady(){p=new YT.Player('p',{videoId:'$id',playerVars:{autoplay:1,playsinline:1,rel:0,fs:0},events:{
onReady:function(){p.playVideo()},onStateChange:function(e){if(e.data===0)location.href='watchly:ended'},onError:function(){location.href='watchly:refused'}}})}
function toggle(){if(p&&p.getPlayerState)p.getPlayerState()===1?p.pauseVideo():p.playVideo()}
function by(s){if(p&&p.seekTo)p.seekTo(Math.max(0,p.getCurrentTime()+s),true)}
</script><script src="https://www.youtube.com/iframe_api"></script></body></html>"""

/** The trailer in the TV's YouTube app: for one that may only be watched there, or a TV with no browser part to show it in. */
private fun openInYouTube(context: Context, id: String): Boolean =
    runCatching { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse("https://www.youtube.com/watch?v=$id")).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) }.isSuccess

/** A trailer over the page: OK pauses, left and right go ten seconds, Back closes it. [onNote]: it can't be shown at all. */
@SuppressLint("SetJavaScriptEnabled")
@Composable
fun TrailerDialog(id: String, onNote: (String) -> Unit, onDismiss: () -> Unit) {
    val context = LocalContext.current
    fun elsewhere() {
        if (!openInYouTube(context, id)) onNote("This trailer only plays in YouTube, which isn't on this TV.")
        onDismiss()
    }
    val here = remember { YOUTUBE_ID.matches(id) && context.packageManager.hasSystemFeature(PackageManager.FEATURE_WEBVIEW) }
    if (!here) {
        LaunchedEffect(Unit) { elsewhere() }
        return
    }
    Dialog(onDismiss, DialogProperties(usePlatformDefaultWidth = false, decorFitsSystemWindows = false)) {
        var web by remember { mutableStateOf<WebView?>(null) }
        val remote = remember { FocusRequester() }
        // Off the screen, it is silent.
        androidx.lifecycle.compose.LifecycleResumeEffect(web) {
            web?.onResume()
            onPauseOrDispose { web?.onPause() }
        }
        Box(
            Modifier.fillMaxSize().background(Color.Black).focusRequester(remote)
                .onKeyEvent { e ->
                    val ask = when (e.key) {
                        Key.DirectionCenter, Key.Enter, Key.NumPadEnter, Key.MediaPlayPause, Key.MediaPlay, Key.MediaPause -> "toggle()"
                        Key.DirectionLeft, Key.MediaRewind -> "by(-10)"
                        Key.DirectionRight, Key.MediaFastForward -> "by(10)"
                        else -> return@onKeyEvent false
                    }
                    if (e.type == KeyEventType.KeyDown) web?.evaluateJavascript(ask, null)
                    true
                }
                .focusable(),
            contentAlignment = Alignment.Center,
        ) {
            Spinner(size = 44.dp)
            AndroidView(
                factory = {
                    WebView(it).apply {
                        setBackgroundColor(android.graphics.Color.TRANSPARENT)
                        // The remote stays with the page's own keys above: in the web page it had to be walked to Play.
                        isFocusable = false
                        settings.javaScriptEnabled = true
                        settings.mediaPlaybackRequiresUserGesture = false
                        settings.allowFileAccess = false
                        webViewClient = object : WebViewClient() {
                            // Nothing takes this page's place.
                            override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean {
                                if (!request.isForMainFrame) return false
                                when (request.url.toString()) {
                                    "watchly:ended" -> onDismiss()
                                    "watchly:refused" -> elsewhere()
                                }
                                return true
                            }
                        }
                        // YouTube refuses a page that doesn't say whose it is: an app says so by its package.
                        loadDataWithBaseURL("https://${context.packageName}", trailerPage(id), "text/html", "utf-8", null)
                        web = this
                    }
                },
                modifier = Modifier.fillMaxSize(),
                onRelease = { it.destroy() },
            )
        }
        remote.claim()
    }
}

/* ---------------------------------------------------------------- rails */

/** Out over the page's margins, which a rail runs through: held to them, its first card's ring and its last cards were cut. */
fun Modifier.bleed(start: Dp, end: Dp) = layout { measurable, constraints ->
    val left = start.roundToPx()
    val across = constraints.maxWidth + left + end.roundToPx()
    val placed = measurable.measure(constraints.copy(minWidth = across, maxWidth = across))
    layout(constraints.maxWidth, placed.height) { placed.place(-left, 0) }
}

/** One row of cards, [left] in from the screen's edge, that glides under the remote; Up or Down into it is where it was left. */
@Composable
fun CardRail(heading: String?, modifier: Modifier = Modifier, left: Dp = ORDER_LEFT, state: LazyListState = rememberLazyListState(), cards: LazyListScope.() -> Unit) {
    Column(modifier.fillMaxWidth()) {
        heading?.let { Text(it, Modifier.padding(start = left, bottom = 12.dp), style = Type.title.copy(fontWeight = FontWeight.Bold)) }
        CompositionLocalProvider(LocalBringIntoViewSpec provides rememberEdgeScroll(ORDER_ROW_LEAD)) {
            LazyRow(
                Modifier.padding(start = left - ORDER_ROW_LEAD).focusRestorer(),
                state,
                contentPadding = PaddingValues(start = ORDER_ROW_LEAD, end = Safe.x),
                horizontalArrangement = Arrangement.spacedBy(16.dp),
                content = cards,
            )
        }
    }
}

/** What a studio goes by among others: a network and a studio may share a number. */
val Studio.key get() = "$network:$id"

/** Studios or networks by their logos, each opening what else is theirs. [aim]: the one [target] is to land on. */
@Composable
fun StudioRail(heading: String?, studios: List<Studio>, onStudio: (Studio) -> Unit, modifier: Modifier = Modifier, left: Dp = ORDER_LEFT, aim: String? = null, target: FocusRequester? = null, state: LazyListState = rememberLazyListState()) =
    CardRail(heading, modifier, left, state) {
        items(studios, key = { it.key }) { s ->
            Focusable({ onStudio(s) }, Modifier.width(136.dp).height(72.dp), RoundedCornerShape(10.dp), 1.08f, requester = target.takeIf { s.key == aim }) {
                StudioPlate(s, Modifier.fillMaxSize(), Modifier.width(92.dp).height(38.dp))
            }
        }
    }

/** What viewers wrote on TMDB; OK opens one to read it whole. */
@Composable
fun ReviewRail(reviews: List<Review>, modifier: Modifier = Modifier) {
    var reading by remember { mutableStateOf<Review?>(null) }
    CardRail(null, modifier) {
        items(reviews) { r ->
            Focusable({ reading = r }, Modifier.width(380.dp).height(190.dp), RoundedCornerShape(12.dp), 1.04f) {
                Column(Modifier.fillMaxSize().background(Ink.surface.copy(alpha = 0.92f)).padding(18.dp)) {
                    ReviewHead(r)
                    Text(r.text, Modifier.padding(top = 8.dp), style = Type.meta.copy(color = Ink.muted), maxLines = 6, overflow = TextOverflow.Ellipsis)
                }
            }
        }
    }
    reading?.let { r -> ReviewDialog(r) { reading = null } }
}

@Composable
private fun ReviewHead(r: Review) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        Text(r.author, Modifier.weight(1f, fill = false), style = Type.label.copy(fontWeight = FontWeight.SemiBold), maxLines = 1, overflow = TextOverflow.Ellipsis)
        r.score?.let {
            Lc(L.drawable.lucide_ic_star, Modifier.padding(start = 12.dp, end = 5.dp), tint = Ink.imdb, size = 16.dp)
            Text("$it/10", style = Type.meta.copy(color = Ink.text, fontWeight = FontWeight.SemiBold))
        }
        r.on?.let { Text(it, Modifier.padding(start = 12.dp), style = Type.meta.copy(color = Ink.faint), maxLines = 1) }
    }
}

/** One review whole, in a window of its own, so closing it leaves the remote on its card. Up and down read on. */
@Composable
private fun ReviewDialog(r: Review, onDismiss: () -> Unit) {
    Dialog(onDismiss, DialogProperties(usePlatformDefaultWidth = false)) {
        val scroll = rememberScrollState()
        val scope = rememberCoroutineScope()
        val remote = remember { FocusRequester() }
        Column(
            Modifier.width(780.dp).padding(vertical = Safe.y).clip(RoundedCornerShape(16.dp)).background(Ink.surface).focusRequester(remote)
                .onKeyEvent { e ->
                    val way = when (e.key) {
                        Key.DirectionUp -> -1
                        Key.DirectionDown -> 1
                        else -> return@onKeyEvent false
                    }
                    if (e.type == KeyEventType.KeyDown) scope.launch { scroll.animateScrollBy(way * scroll.viewportSize * 0.4f) }
                    true
                }
                .focusable().padding(32.dp),
        ) {
            ReviewHead(r)
            Text(r.text, Modifier.padding(top = 14.dp).weight(1f, fill = false).verticalScroll(scroll), style = Type.body)
        }
        remote.claim()
    }
}

/* ----------------------------------------------------- studios and genres */

/** One thing a page of posters is narrowed by. [none]: what it says with nothing picked; null where one always is. */
class Narrow(val title: String, val none: String?, val choices: List<Pair<Any, String>>, val now: Any?, val pick: (Any?) -> Unit) {
    val label get() = choices.find { it.first == now }?.second ?: none.orEmpty()
}

val KINDS = listOf<Pair<Any, String>>("movie" to "Films", "tv" to "Series")

/** A line of filters: each one's button, whose list is open, and the last that was, which the remote goes back to. */
class Narrowing {
    val pills = List(6) { FocusRequester() }
    var choosing by mutableStateOf<Int?>(null)
    var chosen by mutableStateOf<Int?>(null)
}

/** The filters' buttons, and Clear once any narrows anything. */
@Composable
fun NarrowRow(filters: List<Narrow>, state: Narrowing, modifier: Modifier = Modifier) {
    Row(modifier.focusRow(state.pills[0]), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
        filters.forEachIndexed { i, f ->
            Chip(f.label, f.none != null && f.now != null, { state.choosing = i; state.chosen = i }, requester = state.pills[i], trailing = L.drawable.lucide_ic_chevron_down)
        }
        if (filters.any { it.none != null && it.now != null }) Chip("Clear", false, onClick = {
            state.chosen = 0
            state.pills[0].requestFocus()
            filters.forEach { if (it.none != null) it.pick(null) }
        }, icon = L.drawable.lucide_ic_x)
    }
}

/** The open filter's list, over the page. */
@Composable
fun NarrowSheet(filters: List<Narrow>, state: Narrowing) {
    val f = filters.getOrNull(state.choosing ?: return) ?: return
    Sheet(
        title = f.title,
        options = listOfNotNull(f.none?.let { Option<Any?>(null, it) }) + f.choices.map { (v, label) -> Option<Any?>(v, label) },
        selected = f.now,
        onPick = { state.choosing = null; f.pick(it) },
        onDismiss = { state.choosing = null },
    )
}

/** Posters under a line of filters, each with its list. [cards]: its items, given the requester for the card to land on. */
@Composable
private fun NarrowedGrid(grid: LazyGridState, filters: List<Narrow>, empty: Boolean, head: @Composable () -> Unit, cards: androidx.compose.foundation.lazy.grid.LazyGridScope.(FocusRequester) -> Unit) {
    val narrowing = remember { Narrowing() }
    val target = remember { FocusRequester() }
    Box(Modifier.fillMaxSize()) {
        CompositionLocalProvider(LocalBringIntoViewSpec provides rememberMinimalScroll(60.dp)) {
            LazyVerticalGrid(
                GridCells.Adaptive(140.dp),
                Modifier.fillMaxSize(),
                grid,
                contentPadding = PaddingValues(start = ORDER_LEFT, end = Safe.x, top = Safe.y + 12.dp, bottom = 80.dp),
                horizontalArrangement = Arrangement.spacedBy(16.dp),
                verticalArrangement = Arrangement.spacedBy(20.dp),
            ) {
                item(span = { GridItemSpan(maxLineSpan) }, key = "head") {
                    Column {
                        head()
                        NarrowRow(filters, narrowing, Modifier.padding(top = 18.dp))
                    }
                }
                cards(target)
            }
        }
        NarrowSheet(filters, narrowing)
    }
    // Opened: the first poster once there is one, the filters until then. A list closed: back on its button.
    LaunchedEffect(empty, narrowing.choosing) {
        if (narrowing.choosing != null) return@LaunchedEffect
        val to = narrowing.chosen?.let { narrowing.pills[it] } ?: if (empty) narrowing.pills[0] else target
        repeat(5) {
            if (to.take()) return@LaunchedEffect
            delay(32)
        }
    }
}

private fun androidx.compose.foundation.lazy.grid.LazyGridScope.line(key: String, content: @Composable () -> Unit) =
    item(span = { GridItemSpan(maxLineSpan) }, key = key) { content() }

/** What each studio's page has loaded this run, by studio and filters, with the last page of it: coming back from a film lands where it was. */
private val loadedStudios = HashMap<String, Pair<Int, List<TmdbCard>>>()

/** Everything a studio made or a network shows, best known first. */
@Composable
fun StudioScreen(studio: Studio, onOpen: (Title) -> Unit) {
    var kind by rememberSaveable { mutableStateOf(if (studio.network) "tv" else "movie") }
    // Null is any.
    var genrePicked by rememberSaveable { mutableStateOf<String?>(null) }
    var decade by rememberSaveable { mutableStateOf<Int?>(null) }
    var atLeast by rememberSaveable { mutableStateOf<Int?>(null) }
    // One films have and series don't is off while series show.
    val genre = genrePicked?.takeIf { it in studioGenres(kind) }
    val slot = "${studio.key}:$kind:$genre:$decade:$atLeast"
    var loaded by remember(slot) { mutableStateOf(loadedStudios[slot] ?: (0 to emptyList())) }
    var ended by remember(slot) { mutableStateOf(false) }
    var failed by remember(slot) { mutableStateOf(false) }
    /** The card that opened a title, to come back to. */
    var last by rememberSaveable { mutableStateOf<Int?>(null) }
    val aim = remember { last }
    val open = rememberCardOpener(onOpen)
    val grid = rememberLazyGridState()
    val nearEnd by remember { derivedStateOf { (grid.layoutInfo.visibleItemsInfo.lastOrNull()?.index ?: 0) >= grid.layoutInfo.totalItemsCount - 14 } }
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
    val cards = loaded.second
    NarrowedGrid(
        grid,
        listOfNotNull(
            // A network has series alone.
            Narrow("Films & series", null, KINDS, kind) { kind = it as String }.takeIf { !studio.network },
            Narrow("Genre", "Any genre", studioGenres(kind).map { it to it }, genre) { genrePicked = it as String? },
            Narrow("Year", "Any year", DECADES, decade) { decade = it as Int? },
            // TMDB's score, as that is what it can narrow by: the cards' own come one at a time, after.
            Narrow("Top rated", "Any rating", listOf(6, 7, 8).map { it to "TMDB $it+" }, atLeast) { atLeast = it as Int? },
        ),
        cards.isEmpty(),
        head = {
            Row(verticalAlignment = Alignment.CenterVertically) {
                StudioPlate(studio, Modifier.width(210.dp).height(118.dp).clip(RoundedCornerShape(12.dp)), Modifier.width(140.dp).height(60.dp))
                Text(studio.name, Modifier.padding(start = 24.dp), style = Type.display, maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
        },
    ) { target ->
        val lead = aim?.takeIf { id -> cards.any { it.id == id } } ?: cards.firstOrNull()?.id
        items(cards, key = { "${it.kind}:${it.id}" }) { card ->
            PosterCard(card.asTitle(), { last = card.id; open(card) }, sub = card.year, requester = target.takeIf { card.id == lead }, card = card)
        }
        line("foot") {
            when {
                failed -> Column {
                    Note("TMDB can't be reached. Check the connection and try again.")
                    TvButton("Try again", { failed = false }, Modifier.padding(top = 12.dp))
                }
                !ended -> Spinner(size = 32.dp)
                cards.isEmpty() -> Note("Nothing here.")
            }
        }
    }
}

/** One of Home's rows whole, in the phone's four orders. */
@Composable
fun ShelfScreen(shelf: Shelf, onOpen: (Title) -> Unit) {
    var sort by rememberSaveable { mutableStateOf(Sort.POPULAR) }
    var last by rememberSaveable { mutableStateOf<String?>(null) }
    val aim = remember { last }
    // Top rated is the genre's real best, not just its fifty most popular reordered. An addon's list, or the week's trending, is only itself.
    val source = if (sort == Sort.RATING && shelf.genre?.startsWith(ADDON_SHELF) != true && shelf.genre != TRENDING_SHELF) TOP_SHELF + shelf.genre.orEmpty() else shelf.genre
    var titles by remember(source) { mutableStateOf(Meta.peekCatalog(shelf.kind, source)) }
    LaunchedEffect(source) { if (titles.isNullOrEmpty()) titles = Meta.catalog(shelf.kind, source) }
    val shown = remember(titles, sort) { sortTitles(com.torrentviewer.core.unwatched(Kids.only(titles.orEmpty())), sort) }
    NarrowedGrid(
        rememberLazyGridState(),
        listOf(Narrow("Sort", null, Sort.entries.map { it to it.label }, sort) { sort = it as Sort }),
        shown.isEmpty(),
        head = { Text(shelf.title, style = Type.display) },
    ) { target ->
        val lead = aim?.takeIf { id -> shown.any { it.imdb == id } } ?: shown.firstOrNull()?.imdb
        items(shown, key = { it.imdb }) { t ->
            PosterCard(t, { last = t.imdb; onOpen(t) }, sub = t.year?.take(4), requester = target.takeIf { t.imdb == lead })
        }
        if (titles == null) line("wait") { Spinner(size = 36.dp) }
        else if (shown.isEmpty()) line("none") { Note("Nothing on this shelf right now.") }
    }
}

/** A genre's films and series, most watched first, narrowed by kind, years and IMDb score. */
@Composable
fun GenreScreen(genre: String, onOpen: (Title) -> Unit) {
    var kind by rememberSaveable { mutableStateOf<String?>(null) }
    var decade by rememberSaveable { mutableStateOf<Int?>(null) }
    var atLeast by rememberSaveable { mutableStateOf<Int?>(null) }
    var last by rememberSaveable { mutableStateOf<String?>(null) }
    val aim = remember { last }
    val all by produceState(filmsAndSeries(Meta.peekCatalog("movie", genre).orEmpty(), Meta.peekCatalog("tv", genre).orEmpty()).ifEmpty { null }, genre) {
        coroutineScope {
            val films = async { Meta.catalog("movie", genre) }
            value = filmsAndSeries(shows = Meta.catalog("tv", genre), films = films.await())
        }
    }
    val shown = remember(all, kind, decade, atLeast) {
        all.orEmpty().filter { t -> (kind == null || t.kind == kind) && (decade == null || decadeOf(t) == decade) && atLeast.let { it == null || (t.imdbScore ?: 0.0) >= it } }
    }
    NarrowedGrid(
        rememberLazyGridState(),
        listOf(
            Narrow("Films & series", "Films & series", KINDS, kind) { kind = it as String? },
            Narrow("Year", "Any year", DECADES, decade) { decade = it as Int? },
            Narrow("Top rated", "Any rating", listOf(6, 7, 8, 9).map { it to "IMDb $it+" }, atLeast) { atLeast = it as Int? },
        ),
        shown.isEmpty(),
        head = { Text(genre, style = Type.display) },
    ) { target ->
        val lead = aim?.takeIf { id -> shown.any { it.imdb == id } } ?: shown.firstOrNull()?.imdb
        items(shown, key = { it.imdb }) { t ->
            PosterCard(
                t, { last = t.imdb; onOpen(t) },
                sub = listOfNotNull(if (t.isSeries) "Series" else "Film", t.year?.take(4)).joinToString("  ·  "),
                requester = target.takeIf { t.imdb == lead },
            )
        }
        if (all == null) line("wait") { Spinner(size = 36.dp) }
        else if (shown.isEmpty()) line("none") { Note(if (all!!.isEmpty()) "Nothing here." else "Nothing matches the filters") }
    }
}
