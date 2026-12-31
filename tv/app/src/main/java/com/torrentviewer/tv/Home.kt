@file:OptIn(androidx.compose.foundation.ExperimentalFoundationApi::class)

package com.torrentviewer.tv
import com.torrentviewer.core.*
import com.composables.icons.lucide.R as L

import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.togetherWith
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.layout.LazyLayoutCacheWindow
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.animation.core.Animatable
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.graphics.CompositingStrategy
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.LinearOutSlowInEasing
import androidx.compose.animation.slideInVertically
import androidx.compose.foundation.gestures.LocalBringIntoViewSpec
import androidx.compose.foundation.gestures.animateScrollBy
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import coil3.SingletonImageLoader
import coil3.request.ImageRequest
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.withTimeoutOrNull
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRestorer
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.runtime.rememberCoroutineScope
import kotlinx.coroutines.launch
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import kotlinx.coroutines.delay

data class Shelf(val title: String, val kind: String, val genre: String? = null, val note: String? = null) {
    val key get() = "$kind:${genre.orEmpty()}"
}

/** The rails every home page ends with, after the viewer's own genres and picks. */
private val SHELVES = listOf(
    Shelf("Trending Movies", "movie", TRENDING_SHELF),
    Shelf("Popular Series", "tv"),
    Shelf("Anime", "tv", ANIME_GENRE),
    Shelf("Sci-Fi", "movie", "Sci-Fi"),
    Shelf("Thrillers", "movie", "Thriller"),
    Shelf("Horror", "movie", "Horror"),
    Shelf("Mystery", "movie", "Mystery"),
    Shelf("Action", "movie", "Action"),
    Shelf("Comedy", "movie", "Comedy"),
    Shelf("Crime", "movie", "Crime"),
    Shelf("Animation", "movie", "Animation"),
    Shelf("Fantasy", "movie", "Fantasy"),
    Shelf("Adventure", "movie", "Adventure"),
    Shelf("Documentaries", "movie", "Documentary"),
    Shelf("Drama Series", "tv", "Drama"),
    Shelf("Crime Series", "tv", "Crime"),
)

/** Survives opening a title, so coming back lands on the same row, same card. */
class HomeState {
    /**
     * The rows either side of the ones on screen stay made: the row below is composed and its pictures
     * asked for before Down gets to it, and the one just left is still there on the way back up. Left
     * to the default, a row was built — a dozen cards and their art — in the frame it was moved to,
     * which is the hitch on every Down.
     */
    @OptIn(androidx.compose.foundation.ExperimentalFoundationApi::class)
    val list = LazyListState(cacheWindow = LazyLayoutCacheWindow(ahead = ROWS_AHEAD, behind = ROWS_BEHIND))
    val rows = HashMap<String, LazyListState>()
    val loaded = mutableStateMapOf<String, List<Title>>()
    var hero by mutableStateOf<Title?>(null)
    /** The card the remote is on. Read only by the billboard's loader, never by the page:
     *  a page that read it redrew every row on every press. */
    var aim by mutableStateOf<Title?>(null)
    /** "row/imdb" of the card that opened a title, to hand focus back to; "rail" for the rail's own button. */
    var restore: String? = null
    var picks by mutableStateOf<List<Shelf>>(emptyList())
    var forYou by mutableStateOf(ForYou())
    var fresh by mutableStateOf<List<NewEpisodes.Fresh>>(emptyList())
    var upcoming by mutableStateOf<List<Coming>>(emptyList())
    /** Edit Home is open: from its button at the foot of the page, or from Settings → Appearance. */
    var editing by mutableStateOf(false)

    /** The same along a row: two cards past each edge are ready before the remote reaches them. [at]: the card it starts from. */
    @OptIn(androidx.compose.foundation.ExperimentalFoundationApi::class)
    fun row(key: String, at: Int = 0) = rows.getOrPut(key) { LazyListState(LazyLayoutCacheWindow(ahead = CARD_W * 2, behind = CARD_W * 2), at) }
}

private fun inProgress(item: Item): Boolean {
    val r = item.ratio
    return r > 0.02 && r < 0.95
}

/** "S2:E4 · 18m left" under a Continue Watching card. */
private fun resumeStamp(item: Item): String? {
    val index = item.lastFileIndex ?: return null
    val file = item.files?.find { it.index == index }
    val ep = parseEpisode(file?.name ?: item.title)?.let { "S${it.season}:E${it.episode}" }
    val leftText = item.durations[index]?.let { d -> item.positions[index]?.let { left(d - it) } }
    return listOfNotNull(ep, leftText).joinToString("  ·  ").ifEmpty { null }
}

@Composable
fun HomeScreen(state: HomeState, watch: Watch, onOpen: (Title) -> Unit, onTop: (String) -> Unit, onStudio: (Studio) -> Unit, onShelf: (Shelf) -> Unit, onCalendar: () -> Unit) {
    val scope = rememberCoroutineScope()
    val history by History.items.collectAsState()
    val saved by SavedStore.items.collectAsState()
    val settings by SettingsStore.value.collectAsState()
    val online by Net.online.collectAsState()

    // Shelves inferred from what has been watched: the lead pick says so.
    LaunchedEffect(history.size, saved.size, online) {
        val seen = (history.mapNotNull { h -> h.imdb?.let { it to (h.kind ?: "movie") } } + saved.map { it.imdb to it.kind }).take(30)
        state.picks = if (seen.isEmpty()) emptyList() else Meta.watchedGenres(seen).mapIndexed { i, (genre, kind) ->
            Shelf(
                if (i == 0) "Because you watched ${genre.lowercase()}" else "More ${genre.lowercase()}",
                kind,
                genre,
            )
        }
    }
    // What TMDB suggests for the titles this profile last played or saved: not for kids, whose rows are the family ones.
    LaunchedEffect(history.size, saved.size, online, Kids.on) {
        val played = history.sortedByDescending { it.at }.mapNotNull { h -> h.imdb?.let { it to (h.kind ?: "movie") } }
        val seeds = (played + saved.map { it.imdb to it.kind }).filter { it.first.startsWith("tt") }.distinctBy { it.first }.take(FOR_YOU_SEEDS)
        if (seeds.isEmpty() || Kids.on) state.forYou = ForYou()
        else Meta.forYou(seeds).takeIf { it.picks.isNotEmpty() }?.let { state.forYou = it }
    }
    // Followed series — watched or saved — with episodes out since their page was last opened; then what's coming: the
    // same series' next episodes, and saved films not out yet.
    LaunchedEffect(history.size, saved.size, online) {
        val (shows, films) = withDates(history, saved)
        state.fresh = runCatching { NewEpisodes.fresh(shows) }.getOrDefault(state.fresh)
        state.upcoming = runCatching { Upcoming.load(shows, films) }.getOrDefault(state.upcoming)
    }
    val chosen = settings.genres.map { Shelf(if (it == ANIME_GENRE) "Anime" else it, kindOfGenre(it), it) }
    val addons by Addons.list.collectAsState()
    val personal = state.forYou.picks.isNotEmpty()
    val servers by MediaServers.list.collectAsState()
    val shelves = remember(chosen, state.picks, Kids.on, addons, servers, personal) {
        if (Kids.on) return@remember KIDS_SHELVES.map { (title, kind, genre) -> Shelf(title, kind, genre) }
        // The viewer's media servers' libraries and addons' own lists lead, as on Stremio's board.
        val mine = (MediaServers.shelves() + Addons.shelves()).map { (title, kind, key) -> Shelf(title, kind, key) }
        val taken = chosen.map { it.key }.toMutableSet()
        // Genres picked: theirs are the only genre rows — not the watched-genre ones, nor the standard list's.
        // Trending and the addons' lists aren't genres, and stay. None picked: every genre.
        val picked = chosen.isNotEmpty()
        // A genre's popular list is no suggestion: it's what TMDB's rows replace, with no key or nothing played.
        val rest = if (personal || picked) emptyList() else state.picks.filter { taken.add(it.key) }
        chosen + mine + rest + SHELVES.filter { it.key !in taken && (!picked || it.genre == null || it.genre == TRENDING_SHELF) }
    }
    // The charts draw on every genre the viewer chose, or on all of them with none chosen.
    val tops = if (Kids.on) emptyList() else listOf("movie", "tv").flatMap { kind ->
        settings.genres.ifEmpty { listOf("") }.map { Shelf("", kind, TOP_SHELF + it) }
    }

    val lifecycle = LocalLifecycleOwner.current.lifecycle
    // Top-down, not all at once: a 2GB television and a burst of parallel fetches do not mix.
    // A kids profile's rows are filtered again once the family list is in.
    LaunchedEffect(shelves, tops, online, Kids.allowed) {
        fun show(shelf: Shelf, titles: List<Title>) {
            val before = state.loaded[shelf.key].orEmpty()
            if (titles.isEmpty() || titles == before) return
            // Not while it would take the card the remote is on away — from here, or, a title showing once
            // on Home, from a row below. An addon's row is looked at again; another waits for the next start.
            val on = state.aim?.imdb
            val here = before.any { it.imdb == on }
            if (before.isNotEmpty() && here != titles.any { it.imdb == on }) return
            state.loaded[shelf.key] = titles
            // A row holds on to the card at its edge: what is new came in before it, out of sight.
            if (!here) state.row(shelf.key, 1).let { if (it.firstVisibleItemIndex == 1) it.requestScrollToItem(1) }
        }
        val first = maxOf(1, chosen.size)
        for (shelf in shelves.take(first) + tops + shelves.drop(first)) {
            if (state.loaded[shelf.key].isNullOrEmpty() || Kids.on) {
                // Yesterday's row at once, while today's is asked for.
                show(shelf, Kids.only(Meta.peekCatalog(shelf.kind, shelf.genre) ?: Meta.catalog(shelf.kind, shelf.genre) { old -> Kids.only(old).let { if (it.isNotEmpty()) state.loaded[shelf.key] = it } }))
            }
        }
        // The addons' and media servers' rows follow what is new there: as Home comes up, and while it stays up.
        lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) {
            while (true) {
                for (shelf in shelves) {
                    show(shelf, Meta.renewed(shelf.kind, shelf.genre?.takeIf { it.startsWith(ADDON_SHELF) } ?: continue))
                }
                delay(RENEW_LOOK_MS)
            }
        }
    }

    // The billboard lags focus by a beat, and swaps only once the next title's full entry,
    // backdrop and logo are in memory — so it cross-fades picture to picture instead of
    // fading to black and popping the art in a moment later.
    val context = LocalContext.current
    LaunchedEffect(Unit) {
        snapshotFlow { state.aim }.collectLatest { t ->
            t ?: return@collectLatest
            delay(220)
            val full = withTimeoutOrNull(1500) { Meta.title(t.imdb, t.kind) } ?: t
            withTimeoutOrNull(1500) {
                val loader = SingletonImageLoader.get(context)
                listOfNotNull(full.wide, full.logo).forEach { loader.execute(ImageRequest.Builder(context).data(it).build()) }
            }
            state.hero = full
        }
    }

    // One card per title — its newest started episode or release — while that one is part-watched.
    val stremio by com.torrentviewer.core.Synced.collectAsState(com.torrentviewer.core.syncedNow())
    val resumable = latestPerTitle(history).filter { inProgress(it) && !stremio.finishedSince(it) }.take(8)
    // Left part-way somewhere this TV never saw — another device, before a reinstall: Stremio kept the spot.
    // With what is being watched on AniList: the episode after the last one marked there.
    val everywhereNow by WatchedEverywhere.collectAsState(stremio)
    val fromStremio = Kids.only(everywhereNow.paused.filter { p -> history.none { it.imdb == p.imdb } }.distinctBy { it.imdb }) { Title(it.imdb, it.kind, it.title) }.take(8)
    val resuming = resumable.isNotEmpty() || fromStremio.isNotEmpty()
    var releases by remember { mutableStateOf<List<Item>?>(null) }
    // This TV's list with the Stremio and Nuvio libraries: a title saved on the phone or in either app shows here too.
    val watchlist = com.torrentviewer.core.myList(saved, stremio.seen, com.torrentviewer.core.watchedFilms(history, stremio))
    // Nothing already played, seen elsewhere or saved is a suggestion.
    val everywhere by WatchedEverywhere.collectAsState(stremio)
    val watched = remember(history, everywhere) { com.torrentviewer.core.watchedIds(history, everywhere) }
    val known = remember(watched, history, saved) { watched + history.mapNotNull { it.imdb } + saved.map { it.imdb } }
    val picks = state.forYou.picks.filter { it.title.imdb !in known }.take(FOR_YOU_PICKS)
    val why = picks.associate { it.title.imdb to "Because you watched ${it.because}" }
    val because = state.forYou.rails.map { (name, titles) -> name to titles.filter { it.imdb !in known } }.filter { it.second.size >= 3 }.distinctBy { it.first }
    val charts = tops.groupBy { it.kind }.map { (kind, parts) ->
        val word = if (kind == "tv") "series" else "movies"
        val heading = if (settings.genres.isEmpty()) "Top $word on IMDb" else "Top IMDb $word in your genres"
        Triple(kind, heading, mixTop(parts.map { s -> state.loaded[s.key].orEmpty().filter { !settings.hideWatched || it.imdb !in watched } }, CHART_SIZE))
    }
    // A title shows once, in the first row it lands in; what's been watched, and what the rows above suggest, not at all.
    val shown = HashSet(watched)
    picks.mapTo(shown) { it.title.imdb }
    because.forEach { (_, titles) -> titles.mapTo(shown) { it.imdb } }
    charts.forEach { (_, _, titles) -> titles.mapTo(shown) { it.imdb } }
    val rows = shelves.associate { s -> s.key to state.loaded[s.key].orEmpty().filter { shown.add(it.imdb) } }
    val visible = shelves.filter { state.loaded[it.key].isNullOrEmpty() || rows[it.key].orEmpty().isNotEmpty() }
    // Before the remote has picked a card: what's suggested, or the first of the chosen genres.
    val fallback = {
        interleave(listOf(picks.map { it.title }) + chosen.map { state.loaded[it.key].orEmpty() }).firstOrNull()
            ?: shelves.firstNotNullOfOrNull { state.loaded[it.key]?.firstOrNull() } ?: watchlist.firstOrNull()
    }
    // Focus lands on the first card the first time only; afterwards it goes back to the opened one.
    val firstKey = remember { if (state.restore == null) "first" else null }
    val aim: (Title) -> Unit = { state.aim = it }

    // Every row Home has right now, by a key that stays put, in Home's own order. The profile's order
    // and the rows it switched off go over it: Edit Home, at the foot of the page.
    val homeRows = mutableListOf<TvRow>()
    if (resuming) homeRows += TvRow("resume", "Continue Watching", "resume") { _, enter, first ->
        Rail("Continue Watching", enter) {
            ResumeRow(state, resumable, fromStremio, first, onResume = { item ->
                releasesOf(history, item).let { all -> if (all.size > 1) releases = all else watch.resume(item) }
            }, onFocus = aim, onOpen = onOpen)
        }
    }
    // Search's two rows, for who wants them here too: off until switched on in Edit Home.
    val studios = if (Tmdb.key.isEmpty()) emptyList() else listOf("networks" to "Networks", "studios" to "Studios").map { (key, name) ->
        TvRow(key, name, "studios") { _, enter, _ ->
            val aim = remember { state.restore?.takeIf { it.startsWith("$key/") }?.removePrefix("$key/") }
            val target = remember { FocusRequester() }
            Rail(name, enter) {
                StudioRail(null, STUDIOS.filter { it.network == (key == "networks") }, { state.restore = "$key/${it.key}"; onStudio(it) }, left = GUTTER, aim = aim, target = target, state = state.row(key))
            }
            if (aim != null) {
                target.claim()
                LaunchedEffect(Unit) { state.restore = null }
            }
        }
    }
    if (state.fresh.isNotEmpty()) homeRows += TvRow("fresh", "New Episodes", "shelf") { _, enter, _ ->
        val out = state.fresh.associate { it.title.imdb to if (it.count == 1) "1 new episode" else "${it.count} new episodes" }
        Rail("New Episodes", enter) { TitleRow(state, "fresh", state.fresh.map { it.title }, false, onFocus = aim, onOpen = onOpen, stamp = { out[it.imdb] }) }
    }
    // Each title once, at its soonest date: "Thu 20 Nov · S2 E1".
    val coming = state.upcoming.distinctBy { it.title.imdb }
    if (coming.isNotEmpty()) homeRows += TvRow("upcoming", "Upcoming", "shelf") { _, enter, _ ->
        val when_ = coming.associate { it.title.imdb to "${Upcoming.label(it.date)}  ·  ${it.what}" }
        Rail("Upcoming", enter) { TitleRow(state, "upcoming", coming.map { it.title }, false, onFocus = aim, onOpen = onOpen, all = "Calendar" to onCalendar, stamp = { when_[it.imdb] }) }
    }
    if (watchlist.isNotEmpty()) homeRows += TvRow("list", "My List", "shelf") { _, enter, first ->
        Rail("My List", enter) { TitleRow(state, "list", watchlist, first, onFocus = aim, onOpen = onOpen) }
    }
    val liked = likedTitles(saved)
    if (liked.isNotEmpty()) homeRows += TvRow("liked", "Liked", "shelf") { _, enter, first ->
        Rail("Liked", enter) { TitleRow(state, "liked", liked, first, onFocus = aim, onOpen = onOpen) }
    }
    if (picks.isNotEmpty()) homeRows += TvRow("picks", "Picked for you", "shelf") { _, enter, _ ->
        Rail("Picked for you", enter) { TitleRow(state, "picks", picks.map { it.title }, false, onFocus = aim, onOpen = onOpen, stamp = { why[it.imdb] }) }
    }
    charts.forEach { (kind, heading, titles) ->
        homeRows += TvRow("chart:$kind", heading, "chart") { _, enter, _ ->
            Rail(heading, enter) {
                if (titles.isEmpty()) Box(Modifier.height(CARD_H).fillMaxWidth()) { Placeholders() }
                else ChartRow(state, "chart:$kind", titles, aim, onOpen, onAll = { onTop(kind) })
            }
        }
    }
    // One switch for them all: which titles they name changes with every film played.
    if (because.isNotEmpty()) homeRows += TvRow("because", "Because you watched…", "shelf", because.size, { "because:${because[it].first}" }) { part, enter, _ ->
        val (name, titles) = because[part]
        Rail("Because you watched $name", enter) { TitleRow(state, "because:$name", titles, false, onFocus = aim, onOpen = onOpen) }
    }
    visible.forEach { shelf ->
        homeRows += TvRow("shelf:${shelf.key}", shelf.title, "shelf", itemKey = { shelf.key }) { _, enter, first ->
            val titles = rows[shelf.key].orEmpty()
            Rail(shelf.title, enter) {
                if (titles.isEmpty()) Box(Modifier.height(CARD_H).fillMaxWidth()) { Placeholders() }
                else TitleRow(state, shelf.key, titles, first, onFocus = aim, onOpen = onOpen, all = "See all" to { onShelf(shelf) })
            }
        }
    }
    /** A row of cards that is there from the start, which the remote can begin on: not the orders, a chart or one still being looked up. */
    fun leads(key: String) = key == "resume" || key == "list" || key == "liked" || key.startsWith("shelf:")
    // Right under the row the remote starts on, Continue Watching mostly: a row over that one is scrolled off, unseen.
    if (!Kids.on) homeRows.addAll(homeRows.indexOfFirst { leads(it.key) } + 1, studios)
    val order = arrangeRows(homeRows.map { it.key }, settings.homeOrder)
    val byKey = homeRows.associateBy { it.key }
    val shownRows = order.filter { !settings.hides(it) }
    // The first time in, focus lands on the top row that can take it.
    val firstRow = shownRows.firstOrNull(::leads)
    var editRow by remember { mutableStateOf<String?>(null) }
    val editAt = shownRows.sumOf { byKey[it]?.parts ?: 0 }
    val editButton = remember { FocusRequester() }

    Box(Modifier.fillMaxSize()) {
        Billboard(state, fallback, Modifier.fillMaxWidth().fillMaxHeight(0.62f))
        // The column never scrolls itself on focus: each row pins itself to the top when
        // entered, and the two fighting made the page lurch.
        CompositionLocalProvider(LocalBringIntoViewSpec provides NoScroll) {
        LazyColumn(
            state = state.list,
            modifier = Modifier.align(Alignment.BottomStart).fillMaxWidth().fillMaxHeight(0.47f),
            contentPadding = PaddingValues(bottom = 120.dp),
            verticalArrangement = Arrangement.spacedBy(18.dp),
        ) {
            // The row the remote is on sits at the top of the list, the one above scrolls
            // off: half a row of cards peeking under the synopsis looked broken.
            // By the spring the rows scroll with, not animateScrollToItem's own curve: the focus ring
            // rides this scroll, and with two different curves it bobbed between the rows.
            fun pin(index: Int) = {
                scope.launch {
                    val row = state.list.layoutInfo.visibleItemsInfo.firstOrNull { it.index == index }
                    if (row != null) state.list.animateScrollBy(row.offset.toFloat(), FocusSpring) else state.list.animateScrollToItem(index)
                }
                Unit
            }
            // Each row pins itself by where it stands on the page, so the index counts every part shown.
            var at = 0
            for (key in shownRows) {
                val row = byKey[key] ?: continue
                repeat(row.parts) { part ->
                    val here = at++
                    item(key = row.itemKey(part), contentType = row.type) { row.content(part, pin(here), firstKey != null && part == 0 && key == firstRow) }
                }
            }
            item(key = "edit", contentType = "edit") {
                Box(Modifier.padding(start = GUTTER, top = 6.dp)) { TvButton("Edit Home", { state.editing = true }, icon = L.drawable.lucide_ic_settings_2, requester = editButton, onFocus = pin(editAt)) }
            }
        }
        }
        if (!online) {
            Text(
                "You're offline — showing what was saved",
                Modifier.align(Alignment.TopEnd).padding(top = Safe.y, end = Safe.x).background(Ink.surface2, RoundedCornerShape(8.dp)).padding(horizontal = 14.dp, vertical = 8.dp),
                style = Type.meta.copy(color = Ink.text),
            )
        }
        releases?.let { all -> ReleasesSheet(all, watch) { releases = null } }
        if (state.editing) {
            val row = editRow
            if (row == null) {
                Sheet(
                    "Edit Home",
                    order.map { Option(it, byKey.getValue(it).name, if (settings.hides(it)) "Off" else null) } + Option(RESET, "Reset Home to default"),
                    null,
                    { picked ->
                        if (picked == RESET) SettingsStore.save(settings.copy(homeOrder = emptyList(), homeHidden = emptyList())) else editRow = picked
                    },
                    {
                        state.editing = false
                        // On to its button at the foot of the page, wherever it was opened from: nothing else has the remote.
                        scope.launch {
                            state.list.scrollToItem(editAt)
                            repeat(10) {
                                if (editButton.take()) return@launch
                                delay(32)
                            }
                        }
                    },
                )
            } else {
                // Stays open on the row, so it moves a step with each press.
                val i = order.indexOf(row)
                val off = settings.hides(row)
                Sheet(
                    byKey[row]?.name ?: "Row",
                    listOfNotNull(
                        Option("up", "Move up").takeIf { i > 0 },
                        Option("down", "Move down").takeIf { i in 0 until order.lastIndex },
                        Option("toggle", if (off) "Show this row" else "Hide this row"),
                    ),
                    null,
                    { picked ->
                        when (picked) {
                            "up" -> SettingsStore.save(settings.copy(homeOrder = movedRow(order, row, -1)))
                            "down" -> SettingsStore.save(settings.copy(homeOrder = movedRow(order, row, 1)))
                            else -> SettingsStore.save(settings.copy(homeHidden = if (row in settings.homeHidden) settings.homeHidden - row else settings.homeHidden + row))
                        }
                    },
                    { editRow = null },
                )
            }
        }
    }
}

private const val RESET = "\u0000reset"

/**
 * One of Home's rows: [key] for the profile's order, [name] for Edit Home. [parts] rows on the page
 * ("Because you watched" is one per title), each with its own list key from [itemKey].
 */
private class TvRow(
    val key: String,
    val name: String,
    val type: String,
    val parts: Int = 1,
    val itemKey: (Int) -> String = { key },
    val content: @Composable (part: Int, onEnter: () -> Unit, first: Boolean) -> Unit,
)

val CARD_W = 210.dp
val CARD_H = 118.dp

/** A row with its heading and gap is about 170dp: a row and a half below what shows, one above. Calibration knob: more is more memory. */
private val ROWS_AHEAD = 260.dp
private val ROWS_BEHIND = 180.dp

/** The viewer's latest titles that suggestions are drawn from, and how many of the best to show. */
private const val FOR_YOU_SEEDS = 4
private const val FOR_YOU_PICKS = 15

private const val CHART_SIZE = 15

/** A focused card grows from its left edge by this: 13dp on a 210dp card, inside [ROW_GAP], so its ring clears the next card. */
private const val CARD_GROW = 1.06f

/** Between a row's cards: the focused card's growth plus room to spare. */
private val ROW_GAP = 18.dp

/** The focused card holds at the row's left edge, where the first card sits. */
@Composable
private fun rowScroll() = with(LocalDensity.current) { ROW_LEAD.toPx() }.let { remember(it) { edgeScroll(it) } }

/** Room left of the focused card for it to grow into — the same as the gap, so the card before it is fully out. */
private val ROW_LEAD = ROW_GAP

@Composable
private fun Rail(heading: String, onEnter: () -> Unit, content: @Composable () -> Unit) {
    var had by remember { mutableStateOf(false) }
    Column(
        Modifier.onFocusChanged {
            if (it.hasFocus && !had) onEnter()
            had = it.hasFocus
        },
    ) {
        Text(heading, Modifier.padding(start = GUTTER, bottom = 10.dp), style = Type.title.copy(fontWeight = FontWeight.Bold))
        content()
    }
}

@Composable
private fun Placeholders() {
    Row(Modifier.padding(start = GUTTER), horizontalArrangement = Arrangement.spacedBy(ROW_GAP)) {
        repeat(5) { Box(Modifier.width(CARD_W).height(CARD_H).background(Ink.surface, RoundedCornerShape(8.dp))) }
    }
}

/** The focused title, big: backdrop to the right, logo and synopsis to the left. */
@Composable
private fun Billboard(state: HomeState, fallback: () -> Title?, modifier: Modifier) {
    // Read here, not in the page: a new hero redraws the billboard and nothing else.
    val title = state.hero ?: fallback()
    // Baked once the picture has faded in and the words have risen: the longer of the two is 650ms.
    val still = remember { mutableStateOf(false) }
    LaunchedEffect(title) {
        still.value = false
        delay(750)
        still.value = true
    }
    Box(modifier.baked { still.value }) {
        // The picture dissolves slowly, one already-loaded backdrop into the next...
        BillboardArt(title, Modifier.align(Alignment.TopEnd).fillMaxHeight().fillMaxWidth(0.78f))
        BillboardWords(title, Modifier.align(Alignment.CenterStart).padding(start = GUTTER, top = Safe.y))
    }
}

/** The words of the billboard go quickly, and the new ones rise into place a beat after their picture. */
@Composable
internal fun BillboardWords(title: Title?, modifier: Modifier, contentAlignment: Alignment = Alignment.TopStart) {
    AnimatedContent(
        title,
        transitionSpec = {
            (fadeIn(tween(380, delayMillis = 120, easing = LinearOutSlowInEasing)) + slideInVertically(tween(480, easing = FastOutSlowInEasing)) { it / 10 }) togetherWith
                fadeOut(tween(160))
        },
        contentKey = { it?.imdb },
        modifier = modifier,
        contentAlignment = contentAlignment,
        label = "words",
    ) { t ->
        if (t != null) {
            Column(Modifier.widthIn(max = 470.dp)) {
                TitleMark(t, Modifier.widthIn(max = 380.dp), maxHeight = 86.dp, style = Type.hero)
                Facts(t, Modifier.padding(top = 14.dp))
                t.plot?.let { Text(it, Modifier.padding(top = 10.dp), style = Type.body.copy(color = Ink.text.copy(alpha = 0.78f)), maxLines = 3, overflow = TextOverflow.Ellipsis) }
            }
        }
    }
}

/**
 * The backdrop, cross-faded by drawing the new picture's alpha straight over the old one.
 * A fading AnimatedContent renders each full-screen picture into an offscreen layer first,
 * and with two full-screen scrims on top this TV's GPU took ~35ms a frame. The scrims are
 * drawn here too, over the picture only — the rest of the screen is plain page already.
 */
@Composable
internal fun BillboardArt(title: Title?, modifier: Modifier) {
    var under by remember { mutableStateOf<Title?>(null) }
    var over by remember { mutableStateOf(title) }
    val fade = remember { Animatable(1f) }
    LaunchedEffect(title?.imdb) {
        if (title?.imdb == over?.imdb) {
            over = title
            return@LaunchedEffect
        }
        under = over
        over = title
        fade.snapTo(0f)
        fade.animateTo(1f, tween(650, easing = LinearOutSlowInEasing))
        under = null
    }
    Box(modifier.heroScrims()) {
        under?.let { Artwork(it.wide, it.title, Modifier.fillMaxSize(), fill = false) }
        over?.let {
            Artwork(
                it.wide,
                it.title,
                Modifier.fillMaxSize().graphicsLayer {
                    alpha = fade.value
                    compositingStrategy = CompositingStrategy.ModulateAlpha
                },
                fill = false,
            )
        }
    }
}

/** [all]: the way to the row's own page, one Left of its first title; the row comes up past it, on that title. */
@Composable
private fun TitleRow(state: HomeState, row: String, titles: List<Title>, claimFirst: Boolean, onFocus: (Title) -> Unit, onOpen: (Title) -> Unit, all: Pair<String, () -> Unit>? = null, stamp: (Title) -> String? = { null }) {
    val fallback = remember { FocusRequester() }
    CompositionLocalProvider(LocalBringIntoViewSpec provides rowScroll()) {
    LazyRow(
        state = state.row(row, if (all == null) 0 else 1),
        // The row starts one gap short of the page edge and clips there: cards that have
        // scrolled past slide out of sight instead of peeking out under the side bar.
        modifier = Modifier.padding(start = GUTTER - ROW_LEAD).focusRestorer(fallback),
        contentPadding = PaddingValues(start = ROW_LEAD, end = Safe.x),
        horizontalArrangement = Arrangement.spacedBy(ROW_GAP),
    ) {
        all?.let { (label, open) -> item(key = "all", contentType = "all") { SeeAll(label, state, "$row/all", remember { FocusRequester() }, open) } }
        itemsIndexed(titles, key = { _, t -> t.imdb }, contentType = { _, _ -> "card" }) { i, t ->
            val here = "$row/${t.imdb}"
            val requester = remember { FocusRequester() }
            val back = state.restore == here
            Focusable(
                onClick = {
                    state.restore = here
                    onOpen(t)
                },
                modifier = Modifier.width(CARD_W).height(CARD_H),
                shape = RoundedCornerShape(8.dp),
                scale = CARD_GROW,
                origin = TransformOrigin(0f, 0.5f),
                requester = if (i == 0 && !back) fallback else requester,
                onFocus = { onFocus(t) },
            ) { focused ->
                LandscapeCard(t.wide, t.title, focused, stamp(t), rating = t.rating)
            }
            if (back) {
                requester.claim()
                LaunchedEffect(Unit) { state.restore = null }
            } else if (claimFirst && i == 0) {
                fallback.claim()
            }
        }
    }
    }
}

/** A row's way into its whole list, first in the row: at the end it would be a dozen presses away. */
@Composable
private fun SeeAll(label: String, state: HomeState, here: String, requester: FocusRequester, onClick: () -> Unit) {
    Focusable(
        onClick = {
            state.restore = here
            onClick()
        },
        modifier = Modifier.width(150.dp).height(CARD_H),
        shape = RoundedCornerShape(8.dp),
        scale = CARD_GROW,
        origin = TransformOrigin(0f, 0.5f),
        requester = requester,
    ) {
        Column(Modifier.fillMaxSize().background(Ink.surface2).padding(14.dp), verticalArrangement = Arrangement.Center) {
            Lc(com.composables.icons.lucide.R.drawable.lucide_ic_list, tint = Ink.text, size = 24.dp)
            Text(label, Modifier.padding(top = 10.dp), style = Type.label.copy(fontWeight = FontWeight.Bold))
        }
    }
    if (state.restore == here) {
        requester.claim()
        LaunchedEffect(Unit) { state.restore = null }
    }
}

/** A chart: each card carries its rank, large and outlined. */
@Composable
private fun ChartRow(state: HomeState, row: String, titles: List<Title>, onFocus: (Title) -> Unit, onOpen: (Title) -> Unit, onAll: () -> Unit) {
    val fallback = remember { FocusRequester() }
    CompositionLocalProvider(LocalBringIntoViewSpec provides rowScroll()) {
    LazyRow(
        state = state.row(row),
        modifier = Modifier.padding(start = GUTTER - ROW_LEAD).focusRestorer(fallback),
        contentPadding = PaddingValues(start = ROW_LEAD, end = Safe.x),
        horizontalArrangement = Arrangement.spacedBy(ROW_GAP),
    ) {
        item(key = "all", contentType = "all") { SeeAll("See all", state, "$row/all", fallback, onAll) }
        itemsIndexed(titles, key = { _, t -> t.imdb }, contentType = { _, _ -> "card" }) { i, t ->
            val here = "$row/${t.imdb}"
            val requester = remember { FocusRequester() }
            Focusable(
                onClick = {
                    state.restore = here
                    onOpen(t)
                },
                modifier = Modifier.width(CARD_W).height(CARD_H),
                shape = RoundedCornerShape(8.dp),
                scale = CARD_GROW,
                origin = TransformOrigin(0f, 0.5f),
                requester = requester,
                onFocus = { onFocus(t) },
            ) { focused ->
                LandscapeCard(t.wide, t.title, focused, rating = t.rating)
                Text(
                    "${i + 1}",
                    Modifier.align(Alignment.TopEnd).padding(end = 8.dp),
                    style = Type.display.copy(color = Color.White.copy(alpha = 0.85f), fontSize = 44.sp, lineHeight = 50.sp, fontWeight = FontWeight.Black, drawStyle = androidx.compose.ui.graphics.drawscope.Stroke(width = 3f)),
                )
            }
            if (state.restore == here) {
                requester.claim()
                LaunchedEffect(Unit) { state.restore = null }
            }
        }
    }
    }
}

/**
 * A backdrop at a card's size. The full one, 1920x1080 and ~780KB, was fetched and decoded for every card —
 * most of what the TV's processor did while Home scrolled; the small one, 480x270 and ~26KB, still covers a card.
 */
@Composable
fun CardArt(url: String?, name: String, fallback: String? = null) =
    Artwork(url?.let(::smallArt), name, Modifier.fillMaxSize(), fallback = fallback ?: url)

/** 16:9 art with the name set over a fade, the way Netflix's boxart reads. */
@Composable
private fun LandscapeCard(art: String?, name: String, focused: Boolean, stamp: String? = null, progress: Float? = null, rating: String? = null) {
    // Not the focused one: it is drawn a little larger than it is, and its name would soften.
    Box(Modifier.fillMaxSize().baked { !focused }) {
        CardArt(art, name)
        rating?.takeIf { it.isNotBlank() }?.let { ImdbMark(it, Modifier.align(Alignment.TopStart).padding(6.dp)) }
        // Only over the bottom half, where the name sits: the top of it was transparent and still cost a fill.
        Box(Modifier.align(Alignment.BottomStart).fillMaxWidth().fillMaxHeight(0.6f).background(Brush.verticalGradient(0f to Color.Transparent, 1f to Color.Black.copy(alpha = if (focused) 0.85f else 0.75f))))
        Column(Modifier.align(Alignment.BottomStart).fillMaxWidth().padding(start = 10.dp, end = 10.dp, bottom = if (progress != null) 6.dp else 8.dp)) {
            Text(name, style = Type.label.copy(fontWeight = FontWeight.Bold), maxLines = 1, overflow = TextOverflow.Ellipsis)
            stamp?.let { Text(it, style = Type.meta.copy(fontSize = 11.sp), maxLines = 1) }
            if (progress != null) {
                Spacer(Modifier.height(6.dp))
                ProgressLine(progress)
            }
        }
    }
}

@Composable
private fun ResumeRow(state: HomeState, items: List<Item>, fromStremio: List<Paused>, claimFirst: Boolean, onResume: (Item) -> Unit, onFocus: (Title) -> Unit, onOpen: (Title) -> Unit) {
    val fallback = remember { FocusRequester() }
    CompositionLocalProvider(LocalBringIntoViewSpec provides rowScroll()) {
    LazyRow(
        state = state.row("resume"),
        modifier = Modifier.padding(start = GUTTER - ROW_LEAD).focusRestorer(fallback),
        contentPadding = PaddingValues(start = ROW_LEAD, end = Safe.x),
        horizontalArrangement = Arrangement.spacedBy(ROW_GAP),
    ) {
        itemsIndexed(items, key = { _, it -> it.uri }) { i, item ->
            Focusable(
                onClick = { onResume(item) },
                modifier = Modifier.width(CARD_W).height(CARD_H),
                shape = RoundedCornerShape(8.dp),
                scale = CARD_GROW,
                origin = TransformOrigin(0f, 0.5f),
                requester = if (i == 0) fallback else null,
                onFocus = {
                    // The billboard shows the show this card belongs to, when it is known.
                    item.imdb?.let { id -> onFocus(Title(id, item.kind ?: "movie", item.titleName?.substringBefore(" · ") ?: item.title, poster = item.poster, backdrop = item.backdrop)) }
                },
            ) { focused ->
                LandscapeCard(item.backdrop ?: item.imdb?.let { "https://images.metahub.space/background/medium/$it/img" } ?: remoteArt(item.poster), item.label, focused, resumeStamp(item), item.ratio.toFloat())
            }
            if (claimFirst && i == 0) fallback.claim()
        }
        // No release to resume from yet: the title opens, and the one picked starts at Stremio's spot.
        itemsIndexed(fromStremio, key = { _, it -> "stremio:${it.imdb}" }) { i, p ->
            val title = Title(p.imdb, p.kind, p.title, year = p.year)
            val first = items.isEmpty() && i == 0
            Focusable(
                onClick = { onOpen(title) },
                modifier = Modifier.width(CARD_W).height(CARD_H),
                shape = RoundedCornerShape(8.dp),
                scale = CARD_GROW,
                origin = TransformOrigin(0f, 0.5f),
                requester = if (first) fallback else null,
                onFocus = { onFocus(title) },
            ) { focused ->
                LandscapeCard(
                    "https://images.metahub.space/background/medium/${p.imdb}/img", p.title, focused,
                    // No progress: AniList's next episode up, not a spot left part-way.
                    if (p.progress <= 0) listOfNotNull("Up next", p.ep?.let { "S${it.season}:E${it.episode}" }).joinToString("  ·  ")
                    else listOfNotNull(p.ep?.let { "S${it.season}:E${it.episode}" }, "${p.progress.toInt()}%").joinToString("  ·  "),
                    (p.progress / 100).toFloat(),
                )
            }
            if (claimFirst && first) fallback.claim()
        }
    }
    }
}

/** Posters, for search results. [card]: what TMDB knows it by, where its IMDb id is still to be asked for. */
@Composable
fun PosterCard(title: Title, onClick: () -> Unit, modifier: Modifier = Modifier, sub: String? = null, requester: FocusRequester? = null, card: TmdbCard? = null) {
    val score = title.rating?.takeIf { it.isNotBlank() } ?: imdbScore(card?.let { "${it.kind}:${it.id}" } ?: title.imdb, title.kind) { if (card != null) Tmdb.imdbOf(card) else title.imdb }
    Column(modifier.width(130.dp)) {
        Focusable(onClick, Modifier.width(130.dp).height(195.dp), RoundedCornerShape(8.dp), 1.08f, requester = requester) {
            Artwork(title.poster, title.title, Modifier.fillMaxSize())
            score?.let { ImdbMark(it, Modifier.align(Alignment.BottomStart).padding(6.dp)) }
        }
        Text(title.title, Modifier.padding(top = 8.dp), style = Type.meta.copy(color = Ink.text, fontWeight = FontWeight.SemiBold), maxLines = 1, overflow = TextOverflow.Ellipsis)
        sub?.let { Text(it, style = Type.meta.copy(color = Ink.faint), maxLines = 1) }
    }
}
