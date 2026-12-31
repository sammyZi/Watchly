@file:OptIn(androidx.compose.foundation.ExperimentalFoundationApi::class)

package com.torrentviewer.tv
import com.torrentviewer.core.*

import androidx.compose.animation.animateColorAsState
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.foundation.gestures.LocalBringIntoViewSpec
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.draw.clip
import androidx.compose.foundation.focusGroup
import androidx.compose.ui.focus.FocusDirection
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusProperties
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.produceState
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.layout.requiredWidth
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.LocalFocusManager
import kotlinx.coroutines.Job
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import com.composables.icons.lucide.R as L

/* ---------------------------------------------------------------- input */

/** A text box the remote can land on; OK opens the television's keyboard. */
@Composable
fun Field(
    value: String,
    onValue: (String) -> Unit,
    placeholder: String,
    modifier: Modifier = Modifier,
    requester: FocusRequester? = null,
    secret: Boolean = false,
    digits: Boolean = false,
    onSubmit: () -> Unit = {},
    /** The keyboard's action key: Done, or Search on the search page. */
    imeAction: ImeAction = ImeAction.Done,
    leading: Int? = null,
    /** False: landing on it leaves the keyboard down until OK — for boxes passed on the way down a page. */
    keyboardOnFocus: Boolean = true,
    trailing: @Composable () -> Unit = {},
) {
    var focused by remember { mutableStateOf(false) }
    val ring by animateColorAsState(if (focused) Color.White else Color.Transparent, Motion.effects(), label = "ring")
    // Passed on the way down a page, the box itself takes focus and the text field stays shut until
    // OK: some TV keyboards ignore showKeyboardOnFocus = false and opened at every key box.
    var editing by remember { mutableStateOf(keyboardOnFocus) }
    val text = remember { FocusRequester() }
    LaunchedEffect(editing) { if (editing && !keyboardOnFocus) runCatching { text.requestFocus() } }
    // A phone used as the remote types into whichever box has the focus.
    val valueNow by rememberUpdatedState(value)
    val onValueNow by rememberUpdatedState(onValue)
    val onSubmitNow by rememberUpdatedState(onSubmit)
    if (focused) DisposableEffect(Unit) {
        val box = RemoteHost.Box(placeholder, secret, digits, { editing }, { valueNow }, { onValueNow(it) }, { onSubmitNow() })
        RemoteHost.field = box
        onDispose { if (RemoteHost.field === box) RemoteHost.field = null }
    }
    Row(
        modifier.height(54.dp).clip(RoundedCornerShape(8.dp)).background(Color.White.copy(alpha = if (focused) 0.16f else 0.09f)).border(2.dp, ring, RoundedCornerShape(8.dp))
            .onFocusChanged { focused = it.hasFocus }
            .then(
                if (keyboardOnFocus) Modifier
                else Modifier.focusProperties { canFocus = !editing }.clickable(remember { MutableInteractionSource() }, indication = null) { editing = true },
            )
            .padding(horizontal = 18.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        leading?.let {
            Lc(it, tint = if (focused) Ink.text else Ink.faint, size = 22.dp)
            Spacer(Modifier.width(14.dp))
        }
        Box(Modifier.weight(1f)) {
            if (value.isEmpty()) Text(placeholder, style = Type.title.copy(color = Ink.faint, fontWeight = FontWeight.Medium))
            BasicTextField(
                value = value,
                onValueChange = onValue,
                singleLine = true,
                textStyle = Type.title.copy(fontWeight = FontWeight.Medium, letterSpacing = if (secret) 8.sp else 0.sp),
                cursorBrush = SolidColor(Ink.accent),
                visualTransformation = if (secret) PasswordVisualTransformation() else VisualTransformation.None,
                keyboardOptions = KeyboardOptions(keyboardType = if (digits) KeyboardType.NumberPassword else KeyboardType.Text, imeAction = imeAction, showKeyboardOnFocus = keyboardOnFocus && !RemoteHost.driving),
                // Then what the key does anyway: Done puts the keyboard away.
                keyboardActions = KeyboardActions(onAny = { onSubmit(); defaultKeyboardAction(imeAction) }),
                modifier = Modifier.fillMaxWidth()
                    .then(if (requester != null) Modifier.focusRequester(requester) else Modifier)
                    .focusRequester(text)
                    .focusProperties { canFocus = editing }
                    // Left again: shut until the next OK.
                    .onFocusChanged { if (!it.isFocused && editing && !keyboardOnFocus) editing = false },
            )
        }
        trailing()
    }
}


/* --------------------------------------------------------------- search */

/** The last search and what it found, for coming back from a title: the same cards at once, the remote on the one opened. */
private object LastSearch {
    var key: List<Any?>? = null
    var results: List<Title>? = null
    var hits: List<Hit>? = null
    var opened: String? = null
}

/**
 * Results arrive as the letters do — the remote's keyboard is slow — and both films
 * and series are searched at once. The Torrents switch searches release names instead.
 */
@OptIn(ExperimentalLayoutApi::class)
@Composable
fun SearchScreen(watch: Watch, onOpen: (Title) -> Unit, onStudio: (Studio) -> Unit, onGenre: (String) -> Unit) {
    var query by rememberSaveable { mutableStateOf("") }
    // Off again whenever kids mode changes, so a kids profile never lands on the torrent list.
    var torrents by rememberSaveable(Kids.on) { mutableStateOf(false) }
    var filter by rememberSaveable { mutableStateOf(TitleFilter()) }
    var quality by rememberSaveable { mutableStateOf<String?>(null) }
    var order by rememberSaveable { mutableStateOf(HitOrder.BEST) }
    val narrowing = remember { Narrowing() }
    val browsing = query.trim().length < 2
    /** With nothing typed, the shelf the filters ask for; a search only narrows what it found by them. */
    val shelf = if (browsing && !torrents) Triple(filter.genre, filter.kind, filter.byRating) else null
    val searchKey = listOf<Any?>(query.trim(), torrents, Kids.on, shelf)
    var results by remember { mutableStateOf(LastSearch.results.takeIf { LastSearch.key == searchKey }) }
    var hits by remember { mutableStateOf(LastSearch.hits.takeIf { LastSearch.key == searchKey }) }
    /** Back from this one, which is among what was found: the remote goes to its card, not to the search box. */
    val opened = remember { LastSearch.opened.takeIf { id -> id != null && results?.any { it.imdb == id } == true }.also { LastSearch.opened = null } }
    var busy by remember { mutableStateOf(false) }
    var recents by remember { mutableStateOf(Searches.load()) }
    val field = remember { FocusRequester() }
    /** With nothing asked yet the page is somewhere to look around: this week's titles, studios, genres. */
    val blank = !torrents && browsing && filter.genre == null && !filter.byRating
    var popular by remember { mutableStateOf(popularNow()) }
    LaunchedEffect(Unit) {
        if (popular.isNotEmpty()) return@LaunchedEffect
        coroutineScope { listOf("movie", "tv").forEach { launch { Meta.catalog(it, TRENDING_SHELF) } } }
        popular = popularNow()
    }
    /** What on it opened another page; back from that, the remote goes to it. */
    var left by rememberSaveable { mutableStateOf<String?>(null) }
    val aim = remember { left.takeIf { blank } }
    LaunchedEffect(Unit) { left = null }
    val aimed = remember { FocusRequester() }
    if (aim != null) aimed.claim() else if (opened == null) field.claim()
    val keyboard = androidx.compose.ui.platform.LocalSoftwareKeyboardController.current
    /** On the first card or release in the results, when there are any. */
    val firstResult = remember { FocusRequester() }
    /** Search pressed: to the first result when it is in, which may be a moment after. */
    var toResults by remember { mutableStateOf(opened != null) }
    // Voice: the TV's own listening screen, whose words are searched for as if typed and Search pressed.
    val context = androidx.compose.ui.platform.LocalContext.current
    val listen = remember {
        android.content.Intent(android.speech.RecognizerIntent.ACTION_RECOGNIZE_SPEECH)
            .putExtra(android.speech.RecognizerIntent.EXTRA_LANGUAGE_MODEL, android.speech.RecognizerIntent.LANGUAGE_MODEL_WEB_SEARCH)
    }
    val canListen = remember { listen.resolveActivity(context.packageManager) != null }
    val voice = androidx.activity.compose.rememberLauncherForActivityResult(androidx.activity.result.contract.ActivityResultContracts.StartActivityForResult()) { heard ->
        heard.data?.getStringArrayListExtra(android.speech.RecognizerIntent.EXTRA_RESULTS)?.firstOrNull()?.trim()?.takeIf { it.isNotEmpty() }?.let {
            query = it
            recents = Searches.remember(it)
            toResults = true
        }
    }
    /** What the results shown were searched for. */
    var resultsFor by remember { mutableStateOf((query.trim() to torrents).takeIf { results != null || hits != null }) }
    LaunchedEffect(toResults, resultsFor, busy) {
        if (!toResults || busy) return@LaunchedEffect
        if (browsing && results.isNullOrEmpty()) return@LaunchedEffect run { toResults = false }
        // Not the last query's cards, about to be swapped out from under the focus.
        if (resultsFor != query.trim() to torrents) return@LaunchedEffect
        val any = (if (torrents) hits else results) ?: return@LaunchedEffect
        // The card may be a frame or two from being laid out. Cleared after, not before: the recent searches
        // stay up until then, or the chip pressed went with them and focus fell back to the box, keyboard and all.
        if (any.isNotEmpty()) repeat(5) {
            if (runCatching { firstResult.requestFocus() }.getOrDefault(false)) return@repeat
            delay(32)
        }
        toResults = false
    }

    LaunchedEffect(query, torrents, shelf) {
        val q = query.trim()
        if (LastSearch.key == searchKey && (results != null || hits != null)) {
            busy = false
            return@LaunchedEffect
        }
        fun keep() {
            LastSearch.key = searchKey
            LastSearch.results = results
            LastSearch.hits = hits
        }
        if (q.length < 2) {
            hits = null
            busy = !torrents
            results = if (torrents) null else filter.browse()
            resultsFor = (q to torrents).takeIf { results != null }
            busy = false
            keep()
            return@LaunchedEffect
        }
        delay(450)
        busy = true
        // A kids profile has no torrent search (a release name can't be vetted) and sees family titles only.
        if (torrents && !Kids.on) {
            hits = searchStreams(q) { hits = it }
        } else {
            // Films, series and every addon catalogue that searches, as Stremio asks them all: most wanted first.
            results = Kids.only(Meta.searchAll(q))
        }
        resultsFor = q to torrents
        busy = false
        keep()
    }
    // A rating asked for of a search's answers, which carry none: looked up.
    var rating by remember { mutableStateOf(false) }
    LaunchedEffect(results, filter.atLeast) {
        val list = results ?: return@LaunchedEffect
        if (filter.atLeast == null || list.none { it.rating == null && it.imdb.startsWith("tt") }) return@LaunchedEffect
        rating = true
        // Cleared however it ends: the filter taken off mid-lookup cancels this.
        val scored = try { rated(list) } finally { rating = false }
        // Unchanged when none had a score to find: no new list, so this doesn't run again for it.
        if (scored != list) {
            results = scored
            if (LastSearch.key == searchKey) LastSearch.results = scored
        }
    }
    val titles = remember(results, filter, browsing) { results?.let { filter.of(it, browsing) } }
    val releases = remember(hits, quality, order) { hits?.filter { quality == null || it.quality == quality }?.ordered(order) }
    val filters = if (torrents) listOf(
        Narrow("Quality", "Any quality", listOf("4K", "1080p", "720p").map { it to it }, quality) { quality = it as String? },
        Narrow("Order", HitOrder.BEST.label, HitOrder.entries.drop(1).map { it to it.label }, order.takeIf { it != HitOrder.BEST }) { order = it as HitOrder? ?: HitOrder.BEST },
    ) else listOf(
        Narrow("Films & series", "Films & series", KINDS, filter.kind) { filter = filter.copy(kind = it as String?) },
        Narrow("Genre", "Any genre", (if (Kids.on) KIDS_GENRES else GENRES).map { it to it }, filter.genre) { filter = filter.copy(genre = it as String?) },
        Narrow("Year", "Any year", DECADES, filter.decade) { filter = filter.copy(decade = it as Int?) },
        Narrow("Top rated", "Any rating", listOf(6, 7, 8, 9).map { it to "IMDb $it+" }, filter.atLeast) { filter = filter.copy(atLeast = it as Int?) },
        Narrow("Sort", "Best match", Sort.entries.drop(1).map { it to it.label }, filter.sort.takeIf { it != Sort.POPULAR }) { filter = filter.copy(sort = it as Sort? ?: Sort.POPULAR) },
    )
    // A filter's list closed: back on its button.
    LaunchedEffect(narrowing.choosing) {
        if (narrowing.choosing == null) narrowing.chosen?.let { i ->
            repeat(5) {
                if (narrowing.pills[i].take()) return@LaunchedEffect
                delay(32)
            }
        }
    }

    // The page holds still while focus moves between cards already on screen, and scrolls
    // only enough to show the next one with its title. Pinning every row to the top shoved
    // the whole page, header and all, on each move.
    CompositionLocalProvider(LocalBringIntoViewSpec provides rememberMinimalScroll(60.dp)) {
    LazyVerticalGrid(
        columns = GridCells.Adaptive(140.dp),
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(start = GUTTER, end = Safe.x, top = Safe.y, bottom = 120.dp),
        horizontalArrangement = Arrangement.spacedBy(16.dp),
        verticalArrangement = Arrangement.spacedBy(20.dp),
    ) {
        item(span = { GridItemSpan(maxLineSpan) }) {
            Column {
                Text("Search", Modifier.padding(bottom = 18.dp), style = Type.display)
                // Down is the first filter, and from the filters the first result: the box is wide, and the focus
                // search took what was under its middle.
                val anyResult = if (torrents) !releases.isNullOrEmpty() else !titles.isNullOrEmpty()
                Row(Modifier.focusProperties { down = narrowing.pills[0] }, verticalAlignment = Alignment.CenterVertically) {
                    Field(
                        query,
                        { query = it },
                        if (torrents) "A film, or a link to play" else "Movies, shows, anime",
                        Modifier.weight(1f).widthIn(max = 640.dp),
                        requester = field,
                        leading = L.drawable.lucide_ic_search,
                        // On to the results, as the keyboard's Search key means: left in the box with the keyboard
                        // gone, the TV handed focus back to the screen's first stop, and the rail opened.
                        // On to the first card as soon as there is one: left in the box with the keyboard gone,
                        // the TV handed focus back to the box and the keyboard came up again.
                        onSubmit = {
                            recents = Searches.remember(query)
                            keyboard?.hide()
                            toResults = true
                        },
                        imeAction = ImeAction.Search,
                        trailing = { if (busy || rating) Spinner(size = 22.dp) },
                    )
                    if (canListen) {
                        Spacer(Modifier.width(14.dp))
                        Chip("Voice search", false, onClick = { runCatching { voice.launch(listen) } }, icon = L.drawable.lucide_ic_mic)
                    }
                    if (!Kids.on) {
                        Spacer(Modifier.width(14.dp))
                        Chip("Streams", torrents, onClick = { torrents = !torrents; results = null; hits = null; narrowing.chosen = null }, icon = L.drawable.lucide_ic_layers)
                    }
                }
                NarrowRow(filters, narrowing, Modifier.padding(top = 18.dp).focusProperties { down = if (anyResult) firstResult else FocusRequester.Default })
                if (recents.isNotEmpty() && (toResults || results == null && hits == null)) {
                    Text("Recent searches", Modifier.padding(top = 30.dp, bottom = 12.dp), style = Type.title.copy(fontWeight = FontWeight.Bold))
                    val recentLead = remember { FocusRequester() }
                    // On to a second line, or the last ones and Clear were off the side of the screen.
                    FlowRow(Modifier.focusRow(recentLead), horizontalArrangement = Arrangement.spacedBy(10.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                        recents.forEachIndexed { i, r -> Chip(r, false, onClick = { query = r; toResults = true }, icon = L.drawable.lucide_ic_history, requester = recentLead.takeIf { i == 0 }) }
                        Chip("Clear", false, onClick = { recents = Searches.clear() })
                    }
                }
                val heading = when {
                    torrents && releases != null -> if (releases.isEmpty()) if (busy) "Searching…" else if (hits!!.isNotEmpty()) "No releases match the filters" else "No releases for “${query.trim()}”" else "${releases.size} releases for “${query.trim()}”" + if (busy) "  ·  finding more…" else ""
                    !torrents && titles != null -> when {
                        titles.isNotEmpty() -> if (browsing) filter.genre ?: "Top results" else "Top results"
                        results!!.isNotEmpty() -> "Nothing matches the filters"
                        browsing -> "Nothing here."
                        else -> "Nothing found for “${query.trim()}”"
                    }
                    else -> null
                }
                heading?.let { Text(it, Modifier.padding(top = 30.dp), style = Type.title.copy(fontWeight = FontWeight.Bold)) }
            }
        }
        if (blank && !toResults) {
            // The rails run through the page's margins, to the screen's edge.
            val rail = Modifier.bleed(GUTTER, Safe.x).padding(top = 10.dp)
            if (popular.isNotEmpty()) item(key = "popular", span = { GridItemSpan(maxLineSpan) }) {
                CardRail("Popular right now", rail, GUTTER) {
                    items(popular, key = { it.imdb }) { t ->
                        PosterCard(t, { left = t.imdb; onOpen(t) }, sub = t.year?.take(4), requester = aimed.takeIf { t.imdb == aim })
                    }
                }
            }
            // TMDB knows whose is whose, so not without it.
            if (!Kids.on && Tmdb.key.isNotEmpty()) listOf("Networks", "Studios").forEach { name ->
                item(key = name, span = { GridItemSpan(maxLineSpan) }) {
                    StudioRail(name, STUDIOS.filter { it.network == (name == "Networks") }, { left = it.key; onStudio(it) }, rail, GUTTER, aim, aimed)
                }
            }
            item(key = "genres", span = { GridItemSpan(maxLineSpan) }) { Text("Genres", Modifier.padding(top = 10.dp), style = Type.title.copy(fontWeight = FontWeight.Bold)) }
            val across = 4 // Tiles in a row.
            items((if (Kids.on) KIDS_GENRES else GENRES).chunked(across), key = { "genre:${it.first()}" }, span = { GridItemSpan(maxLineSpan) }) { row ->
                Row(horizontalArrangement = Arrangement.spacedBy(16.dp)) {
                    row.forEach { g ->
                        Focusable({ left = g; onGenre(g) }, Modifier.weight(1f).aspectRatio(2f), RoundedCornerShape(12.dp), 1.05f, requester = aimed.takeIf { g == aim }) { GenreFace(g) }
                    }
                    repeat(across - row.size) { Spacer(Modifier.weight(1f)) }
                }
            }
        } else if (torrents) {
            items(releases.orEmpty(), key = { it.id }, span = { GridItemSpan(maxLineSpan) }) { hit ->
                Source(hit, requester = firstResult.takeIf { hit.id == releases?.firstOrNull()?.id }) {
                    recents = Searches.remember(query)
                    watch.stream(hit, null)
                }
            }
        } else {
            val lead = opened?.takeIf { id -> titles?.any { it.imdb == id } == true } ?: titles?.firstOrNull()?.imdb
            items(titles.orEmpty(), key = { it.imdb }) { t ->
                PosterCard(t, onClick = {
                    recents = Searches.remember(query)
                    LastSearch.opened = t.imdb
                    onOpen(t)
                }, sub = listOfNotNull(if (t.isSeries) "Series" else "Film", t.year?.take(4)).joinToString("  ·  "), requester = firstResult.takeIf { t.imdb == lead })
            }
        }
    }
    }
    NarrowSheet(filters, narrowing)
}

/* -------------------------------------------------------------- library */

/** Every release a title was played from, each with its size and where it was left; picking one resumes it. */
@Composable
fun ReleasesSheet(all: List<Item>, watch: Watch, onDismiss: () -> Unit) {
    Sheet(
        title = all.first().label.substringBefore(" · "),
        options = all.map {
            val hint = listOfNotNull(it.playedSize()?.let(::bytes), it.seeders?.let { s -> "$s seeds" }, it.leftLabel() ?: "Not started")
            Option(it.uri, it.torrentName ?: it.title, hint.joinToString("  ·  "))
        },
        selected = latestPerTitle(all).first().uri,
        onPick = { uri ->
            onDismiss()
            all.find { it.uri == uri }?.let { watch.resume(it) }
        },
        onDismiss = onDismiss,
    )
}

/** Played from more than one release: ask which, each resuming where it was left. */
fun releasesOf(history: List<Item>, item: Item) = com.torrentviewer.core.releaseChoices(history, item)

/** Everything opened before, newest first — the only way back to a magnet watched once. */
@Composable
fun LibraryScreen(watch: Watch, me: Profile, onOpen: (Title) -> Unit, onCalendar: () -> Unit) {
    val history by History.items.collectAsState()
    // Each signed-in account and tracker, with what it has as watched.
    val accounts = rememberAccounts()
    /** Whose: null is everything, [THIS_DEVICE] what was played and saved on this TV, else an account's name. */
    var from by rememberSaveable(me.id) { mutableStateOf<String?>(null) }
    if (from != null && from != THIS_DEVICE && accounts.none { it.first == from }) from = null
    var pickingFrom by remember { mutableStateOf(false) }
    val fromButton = remember { FocusRequester() }
    val here = from == null || from == THIS_DEVICE
    // One card per title, however many releases it was played from.
    val allItems = if (here) latestPerTitle(history) else emptyList()
    // After a reinstall this TV's history is empty; what the accounts have still belongs here.
    val allFromAccounts = remember(accounts, history, from, Kids.on, Kids.allowed) { watchedOnAccounts(accounts, history, from) }
    val allPaused = accounts.flatMap { it.second.paused }
    val synced by com.torrentviewer.core.Synced.collectAsState(com.torrentviewer.core.syncedNow())
    val saved by SavedStore.items.collectAsState()
    // My List, as the phone's: this TV's list with the Stremio and Nuvio libraries, each title once (the trackers' are what was
    // watched). Films seen through, here or on an account: off My List, in Watched.
    val allListed = remember(accounts, saved, synced, history, from, Kids.on, Kids.allowed) {
        val lists = accounts.filter { (it.first == "Stremio" || it.first == "Nuvio") && (from == null || it.first == from) }
        myList(if (here) saved else emptyList(), lists.flatMap { it.second.seen }, watchedFilms(history, synced))
    }
    val allLiked = if (here) likedTitles(saved) else emptyList()
    val allWatched = remember(accounts, synced, history, from, Kids.on, Kids.allowed) {
        watchedShelf(if (here) history else emptyList(), if (from == null) synced else accounts.find { it.first == from }?.second ?: StremioLibrary())
    }
    /** Movies or Series alone (null: both): a long library is a long way down to the other half otherwise. */
    var kind by remember { mutableStateOf<Boolean?>(null) }
    fun keep(series: Boolean) = kind == null || kind == series
    val items = allItems.filter { keep(it.kind == "tv") }
    val fromAccounts = allFromAccounts.filter { keep(it.first.kind == "tv") }
    val listed = allListed.filter { keep(it.isSeries) }
    val liked = allLiked.filter { keep(it.isSeries) }
    val watchedList = allWatched.filter { keep(it.isSeries) }
    /** Every title in the library once, wherever it shows: films, then series. */
    val (films, series) = remember(allItems, allFromAccounts, allListed, allLiked, allWatched) {
        val all = allItems.map { (it.imdb ?: it.titleKey) to (it.kind == "tv") } + allFromAccounts.map { it.first.imdb to (it.first.kind == "tv") } +
            (allListed + allLiked + allWatched).map { it.imdb to it.isSeries }
        all.toMap().values.let { v -> v.count { !it } to v.count { it } }
    }
    var focusedUri by remember { mutableStateOf<String?>(null) }
    val first = remember { FocusRequester() }
    var releases by remember { mutableStateOf<List<Item>?>(null) }
    var clearing by remember { mutableStateOf(false) }
    val stremio by Stremio.connected.collectAsState()
    /** Per profile; the guest is offered nothing it would lose on exit. */
    var stremioLater by remember(me.id) { mutableStateOf(me.isGuest || Kv.get(STREMIO_LATER) != null) }

    CompositionLocalProvider(LocalBringIntoViewSpec provides rememberEdgeScroll(110.dp)) {
    LazyVerticalGrid(
        columns = GridCells.Adaptive(CARD_W + 10.dp),
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(start = GUTTER, end = Safe.x, top = Safe.y, bottom = 120.dp),
        horizontalArrangement = Arrangement.spacedBy(16.dp),
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        item(span = { GridItemSpan(maxLineSpan) }) {
            Row(Modifier.padding(bottom = 6.dp), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text("Library", style = Type.display)
                    Text("Everything you have played, with where you stopped.", style = Type.meta)
                }
                TvButton("Calendar", onCalendar, icon = L.drawable.lucide_ic_calendar)
                if (allItems.isNotEmpty()) TvButton("Clear all", { clearing = true }, Modifier.padding(start = 12.dp), icon = L.drawable.lucide_ic_trash_2)
            }
        }
        // Whose, with an account signed in; how many of each, and either alone at a press.
        if (films + series > 0 || accounts.isNotEmpty()) item(span = { GridItemSpan(maxLineSpan) }) {
            Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                if (accounts.isNotEmpty()) Chip(
                    when (from) { null -> "Everywhere"; THIS_DEVICE -> "This TV"; else -> from!! }, from != null, { pickingFrom = true },
                    requester = fromButton, trailing = L.drawable.lucide_ic_chevron_down,
                )
                Chip("All ${films + series}", kind == null, onClick = { kind = null })
                Chip("Movies $films", kind == false, onClick = { kind = false })
                Chip("Series $series", kind == true, onClick = { kind = true })            }
        }
        // Where the history is, the history's sync is offered.
        if (Stremio.available && !stremio && !stremioLater) item(span = { GridItemSpan(maxLineSpan) }) {
            StremioSection(me, onLater = {
                Kv.set(STREMIO_LATER, "1")
                stremioLater = true
            })
        }
        if (items.isEmpty() && fromAccounts.isEmpty()) item(span = { GridItemSpan(maxLineSpan) }) {
            Note(if (here) "Nothing here yet. Anything you play turns up in this list." else "Nothing watched on $from yet.", Modifier.padding(top = 20.dp))
        }
        items(items, key = { it.uri }) { item ->
            Column {
                Focusable(
                    onClick = { releasesOf(history, item).let { all -> if (all.size > 1) releases = all else watch.resume(item) } },
                    modifier = Modifier.fillMaxWidth().aspectRatio(16f / 9f),
                    shape = RoundedCornerShape(8.dp),
                    scale = 1.08f,
                    requester = if (item == items.first()) first else null,
                    onFocus = { focusedUri = item.uri },
                ) {
                    CardArt(item.backdrop ?: item.imdb?.let { "https://images.metahub.space/background/medium/$it/img" } ?: remoteArt(item.poster), item.label)
                    Box(Modifier.fillMaxSize().background(androidx.compose.ui.graphics.Brush.verticalGradient(0.4f to Color.Transparent, 1f to Color.Black.copy(alpha = 0.85f))))
                    Column(Modifier.align(Alignment.BottomStart).padding(10.dp)) {
                        Text(item.label, style = Type.label.copy(fontWeight = FontWeight.Bold), maxLines = 1, overflow = TextOverflow.Ellipsis)
                        val ep = item.lastFileIndex?.let { i -> item.files?.find { it.index == i } }?.let { parseEpisode(it.name) }
                        val count = releasesOf(history, item).size
                        Text(
                            listOfNotNull(ep?.let { "S${it.season}:E${it.episode}" }, ago(item.at), item.playedSize()?.let(::bytes), if (count > 1) "$count releases" else null).joinToString("  ·  "),
                            style = Type.meta.copy(fontSize = 11.sp), maxLines = 1,
                        )
                        if (item.ratio > 0) {
                            Spacer(Modifier.height(5.dp))
                            ProgressLine(item.ratio.toFloat())
                        }
                    }
                }
                // Only under the card the remote is on: forty remove buttons is forty stops.
                if (focusedUri == item.uri) {
                    Chip("Remove", false, onClick = { History.dropTitle(item.titleKey, watch.engine) }, modifier = Modifier.padding(top = 10.dp), icon = L.drawable.lucide_ic_trash_2)
                }
            }
        }
        if (from == null && fromAccounts.isNotEmpty()) item(span = { GridItemSpan(maxLineSpan) }) {
            Text("From your accounts  ·  ${fromAccounts.size}", Modifier.padding(top = 14.dp), style = Type.title.copy(fontWeight = FontWeight.Bold))
        }
        // Never played on this TV: no release to resume, so the title opens; one picked there starts at the account's spot.
        items(fromAccounts, key = { "account:${it.first.imdb}" }) { (s, source) ->
            val paused = allPaused.find { it.imdb == s.imdb }
            Focusable(
                onClick = { onOpen(Title(s.imdb, s.kind, s.title, year = s.year)) },
                modifier = Modifier.fillMaxWidth().aspectRatio(16f / 9f),
                shape = RoundedCornerShape(8.dp),
                scale = 1.08f,
                requester = if (items.isEmpty() && s == fromAccounts.first().first) first else null,
            ) {
                CardArt("https://images.metahub.space/background/medium/${s.imdb}/img", s.title)
                Box(Modifier.fillMaxSize().background(androidx.compose.ui.graphics.Brush.verticalGradient(0.4f to Color.Transparent, 1f to Color.Black.copy(alpha = 0.85f))))
                Column(Modifier.align(Alignment.BottomStart).padding(10.dp)) {
                    Text(s.title, style = Type.label.copy(fontWeight = FontWeight.Bold), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Text("${s.standing(paused)}  ·  on $source", style = Type.meta.copy(fontSize = 11.sp), maxLines = 1)
                    paused?.takeIf { it.progress > 0 }?.let {
                        Spacer(Modifier.height(5.dp))
                        ProgressLine((it.progress / 100).toFloat())
                    }
                }
            }
        }
        // Saved here, on the phone, or in the Stremio or Nuvio app, and what was liked: the title's page opens.
        listOf("My List" to listed, "Liked" to liked).forEach { (name, titles) ->
        if (titles.isNotEmpty()) item(span = { GridItemSpan(maxLineSpan) }) {
            Text("$name  ·  ${titles.size}", Modifier.padding(top = 14.dp), style = Type.title.copy(fontWeight = FontWeight.Bold))
        }
        items(titles, key = { "$name:${it.imdb}" }) { t ->
            Focusable(
                onClick = { onOpen(t) },
                modifier = Modifier.fillMaxWidth().aspectRatio(16f / 9f),
                shape = RoundedCornerShape(8.dp),
                scale = 1.08f,
                requester = if (items.isEmpty() && fromAccounts.isEmpty() && titles === (if (listed.isEmpty()) liked else listed) && t == titles.first()) first else null,
            ) {
                CardArt("https://images.metahub.space/background/medium/${t.imdb}/img", t.title, t.poster)
                Box(Modifier.fillMaxSize().background(androidx.compose.ui.graphics.Brush.verticalGradient(0.4f to Color.Transparent, 1f to Color.Black.copy(alpha = 0.85f))))
                Column(Modifier.align(Alignment.BottomStart).padding(10.dp)) {
                    Text(t.title, style = Type.label.copy(fontWeight = FontWeight.Bold), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Text(listOfNotNull(if (t.isSeries) "Series" else "Film", t.year).joinToString("  ·  "), style = Type.meta.copy(fontSize = 11.sp), maxLines = 1)
                }
            }
        }
        }
        if (watchedList.isNotEmpty()) item(span = { GridItemSpan(maxLineSpan) }) {
            Text("Watched  ·  ${watchedList.size}", Modifier.padding(top = 14.dp), style = Type.title.copy(fontWeight = FontWeight.Bold))
        }
        // Films seen through, here or on an account, newest first.
        items(watchedList, key = { "watched:${it.imdb}" }) { t ->
            Focusable(onClick = { onOpen(t) }, modifier = Modifier.fillMaxWidth().aspectRatio(16f / 9f), shape = RoundedCornerShape(8.dp), scale = 1.08f) {
                CardArt("https://images.metahub.space/background/medium/${t.imdb}/img", t.title, t.poster)
                Box(Modifier.fillMaxSize().background(androidx.compose.ui.graphics.Brush.verticalGradient(0.4f to Color.Transparent, 1f to Color.Black.copy(alpha = 0.85f))))
                Column(Modifier.align(Alignment.BottomStart).padding(10.dp)) {
                    if (t.title.isNotEmpty()) Text(t.title, style = Type.label.copy(fontWeight = FontWeight.Bold), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Text("Watched", style = Type.meta.copy(fontSize = 11.sp, color = Ink.good), maxLines = 1)
                }
            }
        }
    }
    }
    if (items.isNotEmpty() || fromAccounts.isNotEmpty() || listed.isNotEmpty() || liked.isNotEmpty()) first.claim(Unit)
    releases?.let { all -> ReleasesSheet(all, watch) { releases = null } }
    if (pickingFrom) Sheet(
        title = "Showing",
        options = listOf(Option<String?>(null, "Everywhere"), Option<String?>(THIS_DEVICE, "This TV")) + accounts.map { Option<String?>(it.first, it.first) },
        selected = from,
        onPick = { pickingFrom = false; from = it },
        onDismiss = { pickingFrom = false },
    )
    // The list closed: back on its button.
    var pickedFrom by remember { mutableStateOf(false) }
    LaunchedEffect(pickingFrom) {
        if (pickingFrom) pickedFrom = true
        else if (pickedFrom) repeat(5) { if (fromButton.take()) return@LaunchedEffect else delay(32) }
    }
    if (clearing) Sheet(
        title = "Clear everything you have played?",
        options = listOf(Option(false, "Cancel"), Option(true, "Clear all", "Resume points and downloaded subtitles go too")),
        selected = null,
        onPick = {
            clearing = false
            if (it) History.clear(watch.engine)
        },
        onDismiss = { clearing = false },
    )
}

/* ------------------------------------------------------------- settings */

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun SettingsScreen(who: Profile, onSwitchProfile: () -> Unit, onEditHome: () -> Unit) {
    val settings by SettingsStore.value.collectAsState()
    val profiles by Profiles.list.collectAsState()
    val me = profiles.find { it.id == who.id } ?: who
    var pin by remember { mutableStateOf("") }
    val subdl by Secrets.subdl.collectAsState()
    var key by remember { mutableStateOf("") }
    val torbox by TorBox.key.collectAsState()
    var torboxKey by remember { mutableStateOf("") }
    /** The account the saved key opens, or why it doesn't; null while asking. */
    var torboxAccount by remember { mutableStateOf<String?>(null) }
    LaunchedEffect(torbox) {
        torboxAccount = null
        if (torbox.isNotEmpty()) torboxAccount = runCatching { TorBox.account() }.getOrElse { "Not working: ${it.message}" }
    }
    val first = remember { FocusRequester() }
    fun set(next: Settings) = SettingsStore.save(next)
    /** The page open, by its title; null is the list of them. */
    var page by androidx.compose.runtime.saveable.rememberSaveable { mutableStateOf<String?>(null) }
    var query by androidx.compose.runtime.saveable.rememberSaveable { mutableStateOf("") }
    val update by Updates.release.collectAsState()
    val downloading by Updates.progress.collectAsState()
    val servers by MediaServers.list.collectAsState()
    val repos by Plugins.list.collectAsState()
    val context = androidx.compose.ui.platform.LocalContext.current
    fun say(note: String) = Services.watch.notes.tryEmit(note)
    androidx.activity.compose.BackHandler(page != null) { page = null }
    val scroll = rememberScrollState()
    /** Where the list was scrolled to, and which row opened the page: coming back lands on that row, not the top. */
    var listAt by remember { mutableStateOf(0) }
    var opened by remember { mutableStateOf<String?>(null) }
    /** "audio" or "subs" while that language list is up. */
    var picking by remember { mutableStateOf<String?>(null) }
    LaunchedEffect(Unit) { androidx.compose.runtime.snapshotFlow { scroll.value }.collect { if (page == null) listAt = it } }
    LaunchedEffect(page) {
        if (page != null) {
            opened = page
            scroll.scrollTo(0)
        } else if (listAt > 0) {
            // The list is longer than the page just left: wait for it to be measured, or the scroll is cut short.
            androidx.compose.runtime.snapshotFlow { scroll.maxValue }.first { it >= listAt }
            scroll.scrollTo(listAt)
        }
    }
    LaunchedEffect(picking) { if (picking == null) runCatching { first.requestFocus() } }

    Box(Modifier.fillMaxSize()) {
    Column(
        Modifier.fillMaxSize()
            // In from the rail: a box on the left won the focus search and opened the keyboard.
            // Nothing to land on when a search matched nothing: the search box takes it, as it would.
            .focusProperties { onEnter = { runCatching { first.requestFocus() } } }
            .focusGroup()
            .verticalScroll(scroll)
            .padding(start = GUTTER, end = Safe.x, top = Safe.y, bottom = 120.dp),
    ) {
        if (page == null) {
            Text("Settings", style = Type.display)
            // Up here, not at the foot: the D-pad only scrolls as far as the last thing it can focus.
            Text(
                "Version ${BuildConfig.VERSION_NAME} · built " +
                    java.text.SimpleDateFormat("d MMM yyyy, HH:mm", java.util.Locale.US).format(java.util.Date(BuildConfig.BUILD_TIME)),
                Modifier.padding(top = 4.dp),
                style = Type.meta.copy(color = Ink.faint),
            )
            Text(
                "This product uses the TMDB API but is not endorsed or certified by TMDB.",
                Modifier.padding(top = 2.dp, bottom = 18.dp),
                style = Type.meta.copy(color = Ink.faint, fontSize = 11.sp),
            )
            Field(query, { query = it }, "Search settings", Modifier.widthIn(max = 760.dp).fillMaxWidth().padding(bottom = 14.dp), leading = L.drawable.lucide_ic_search, keyboardOnFocus = false)
            SettingsList(
                listOfNotNull(
                    update?.let { r ->
                        val p = downloading
                        listOf(
                            if (p != null) Entry(L.drawable.lucide_ic_x, "Cancel the update", "Downloading version ${r.version}  ·  ${(p * 100).toInt()}%", tint = Ink.accent, onClick = Updates::cancel)
                            else Entry(L.drawable.lucide_ic_download, "Update available", "Version ${r.version}  ·  ${bytes(r.size)}", "new version upgrade", Ink.accent) { Updates.download(context, r, ::say) },
                        )
                    },
                    listOf(
                        Entry(L.drawable.lucide_ic_user, "Account", "Profile, PIN, Stremio and Nuvio", "lock sign in login") { page = "Account" },
                        Entry(L.drawable.lucide_ic_users, "Switch profile", "Change to a different profile", onClick = onSwitchProfile),
                    ),
                    listOf(
                        Entry(L.drawable.lucide_ic_palette, "Appearance", "Language, accent colour and home screen genres", "theme language accent colour tint spoilers stories hide watched") { page = "Appearance" },
                        Entry(L.drawable.lucide_ic_chart_no_axes_column, "Your stats", "Hours watched, favourites and streaks", "statistics year recap hours") { page = "Your stats" },
                    ),
                    listOfNotNull(
                        Entry(L.drawable.lucide_ic_radio, "Streaming", "Storage, buffer and trackers", "cache magnet source quality largest size filter cam 4k 1080p") { page = "Streaming" },
                        Entry(L.drawable.lucide_ic_play, "Playback", "Player and skip intro", "vlc media3 subtitles font content warnings still watching external app") { page = "Playback" },
                        Entry(L.drawable.lucide_ic_flask_conical, "Experimental", "New things to try, starting with an equalizer", "sound audio bass voices tuning eq labs") { page = "Experimental" },
                        if (Party.available && !Kids.on) Entry(L.drawable.lucide_ic_popcorn, "Watch party", "Join one, and how yours runs", "together friends group sync invite") { page = "Watch party" } else null,
                        // A kids profile plays what it can browse to; where streams come from is the grown-ups' call.
                        if (Kids.on) null else Entry(L.drawable.lucide_ic_puzzle, "Addons", "Where streams and subtitles come from", "stremio debrid") { page = "Addons" },
                        if (Kids.on) null else Entry(L.drawable.lucide_ic_server, "Media servers", if (servers.isEmpty()) "Play from your own Jellyfin, Emby or Plex" else servers.joinToString(" · ") { it.name }, "jellyfin emby plex library nas home") { page = "Media servers" },
                        if (Kids.on) null else Entry(L.drawable.lucide_ic_blocks, "Plugins", if (repos.isEmpty()) "Find streams with Nuvio plugins" else repos.joinToString(" · ") { it.name }, "nuvio repository scrapers providers streams") { page = "Plugins" },
                    ),
                    listOfNotNull(
                        Entry(L.drawable.lucide_ic_link, "Integrations", "Simkl, MDBList and AniList", "tracking watched sync anime anilist") { page = "Integrations" },
                        Entry(L.drawable.lucide_ic_key, "Services", "SubDL and TorBox keys", "subtitles api") { page = "Services" },
                        Entry(L.drawable.lucide_ic_gamepad_2, "Phone remote", "Control this TV and type on it from Watchly on your phone", "remote control keyboard typing pair qr scan") { page = "Phone remote" },
                        // Overwrites the profile's library: a kids profile can't.
                        if (Kids.on) null else Entry(L.drawable.lucide_ic_smartphone, "Copy from phone", "Settings, lists and history from Watchly on your phone", "qr scan transfer backup restore sync") { page = "Copy from phone" },
                    ),
                    listOf(
                        Entry(L.drawable.lucide_ic_refresh_cw, "Check for updates", "You have version ${BuildConfig.VERSION_NAME}", "new version upgrade") { Updates.checkNow(::say) },
                        Entry(L.drawable.lucide_ic_globe, "Watchly website", "Downloads for every device, and how Watchly works", "site download homepage") { page = "Watchly website" },
                    ),
                    listOf(
                        Entry(L.drawable.lucide_ic_scale, "Legal notice", "Watchly is a media player only", "disclaimer copyright dmca") { page = "Legal notice" },
                        Entry(L.drawable.lucide_ic_shield, "Privacy policy", "What stays here and what is sent", "data") { page = "Privacy policy" },
                        Entry(L.drawable.lucide_ic_file_text, "Terms and conditions", "The rules for using Watchly", "agreement licence") { page = "Terms and conditions" },
                    ),
                    if (hasWhatsNew) listOf(
                        Entry(L.drawable.lucide_ic_sparkles, "What's new", "New in version ${BuildConfig.VERSION_NAME}", "update changelog release notes features") { whatsNewAgain = true },
                    ) else null,
                ),
                query,
                first,
                opened,
            )
        } else {
            Row(Modifier.padding(bottom = 24.dp), verticalAlignment = Alignment.CenterVertically) {
                TvButton("Settings", { page = null }, icon = L.drawable.lucide_ic_arrow_left, requester = first)
                Spacer(Modifier.width(18.dp))
                Text(page.orEmpty(), style = Type.display)
            }
        }

        if (page == "Your stats") StatsPage()
        if (page == "Phone remote") RemotePage()
        // Few TVs have a browser: the phone opens it.
        if (page == "Watchly website") Row(verticalAlignment = Alignment.CenterVertically) {
            Qr(com.torrentviewer.core.WEBSITE, 168.dp)
            Column(Modifier.padding(start = 24.dp).widthIn(max = 520.dp)) {
                Text("Scan this with your phone, or open this address in a browser", style = Type.meta.copy(color = Ink.faint))
                Text(com.torrentviewer.core.WEBSITE.removePrefix("https://").removeSuffix("/"), Modifier.padding(top = 8.dp), style = Type.title.copy(fontWeight = FontWeight.Bold))
            }
        }
        if (page == "Legal notice") LegalText(com.torrentviewer.core.Legal.NOTICE)
        if (page == "Privacy policy") {
            var counted by remember { mutableStateOf(com.torrentviewer.core.DailyCount.on) }
            Section("Count this device", "On days you open Watchly, it adds one to a total of devices in each country. No ID is sent, and nothing about what you watch.") {
                Options(listOf(true, false), counted, { if (it) "On" else "Off" }) { com.torrentviewer.core.DailyCount.on = it; counted = it }
            }
            LegalText(com.torrentviewer.core.Legal.PRIVACY)
        }
        if (page == "Terms and conditions") LegalText(com.torrentviewer.core.Legal.TERMS)

        if (page == "Integrations") {
            Text(
                "What you finish here is marked watched on your accounts, and what they have watched shows here. You sign in on your phone, so your password never comes to Watchly.",
                Modifier.padding(bottom = 24.dp).widthIn(max = 760.dp),
                style = Type.meta.copy(color = Ink.faint),
            )
            WATCH_TRACKERS.forEach { TrackerSection(it) }
            AniListSection()
        }

        if (page == "Account") {
        StremioSection(me)
        NuvioSection(me)

        Section("Profile", if (me.isGuest) "Guest keeps nothing — history and My List go when the app closes." else "Library, My List and resume points belong to this profile.") {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Avatar(me, 44.dp)
                Spacer(Modifier.width(16.dp))
                TvButton("Watching as ${me.name} — switch", onSwitchProfile, icon = L.drawable.lucide_ic_users)
            }
        }

        if (!me.isGuest) {
            Section(
                "Profile PIN",
                if (me.pin != null) "Asked for before this profile opens. Remove it to unlock."
                else "Four digits, asked for before this profile opens. A lock for a shared TV — not a password.",
            ) {
                // A lock that anyone holding the remote could lift is no lock: changing or removing it
                // asks for the PIN there is now.
                val locked = me.pin != null
                var current by remember { mutableStateOf("") }
                var pinHint by remember(me.id, me.hint) { mutableStateOf(me.hint.orEmpty()) }
                var tries by remember { mutableStateOf(0) }
                val wait = pinWaitSeconds(me.id, tries)
                // One try per press, and each counts, as on the way in: or this box would be the one to guess at.
                fun unlocked(): Boolean {
                    if (!locked) return true
                    if (wait > 0) return false // The line below the box says so.
                    if (Profiles.tryPin(me.id, current)) return true
                    tries++
                    current = ""
                    say("That's not the PIN")
                    return false
                }
                Column {
                    if (locked) {
                        Text("Current PIN", Modifier.padding(bottom = 6.dp), style = Type.overline)
                        Field(current, { current = it.filter(Char::isDigit).take(4) }, "• • • •", Modifier.width(180.dp), secret = true, digits = true, keyboardOnFocus = false)
                        if (wait > 0) Text(tooManyTries(wait), Modifier.padding(top = 6.dp), style = Type.meta.copy(color = Ink.danger))
                        Text("New PIN", Modifier.padding(top = 14.dp, bottom = 6.dp), style = Type.overline)
                    }
                    Field(pin, { pin = it.filter(Char::isDigit).take(4) }, "– – – –", Modifier.width(180.dp), secret = true, digits = true, keyboardOnFocus = false)
                    Text("Hint (optional)", Modifier.padding(top = 14.dp, bottom = 6.dp), style = Type.overline)
                    Field(pinHint, { pinHint = it.take(60) }, "Everyone can see it", Modifier.widthIn(max = 460.dp).fillMaxWidth(), keyboardOnFocus = false)
                    Row(Modifier.padding(top = 16.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                        TvButton(if (locked) "Change PIN" else "Set PIN", {
                            when {
                                locked && current.length != 4 -> say("Enter the current PIN first")
                                pin.length != 4 -> say("Enter four digits for the new PIN")
                                pin in pinHint -> say("The hint can't contain the PIN")
                                unlocked() -> {
                                    Profiles.setPin(me.id, pin, pinHint)
                                    pin = ""
                                    current = ""
                                    say("PIN set for ${me.name}")
                                }
                            }
                        }, icon = L.drawable.lucide_ic_lock)
                        if (locked) TvButton("Remove PIN", {
                            when {
                                current.length != 4 -> say("Enter the current PIN to remove it")
                                unlocked() -> {
                                    Profiles.setPin(me.id, "")
                                    current = ""
                                    say("PIN removed")
                                }
                            }
                        }, icon = L.drawable.lucide_ic_lock_open)
                    }
                }
            }
        }

        }

        if (page == "Addons") AddonsSection()
        if (page == "Media servers") MediaServersPage()
        if (page == "Plugins") PluginsPage()

        if (page == "Streaming") {
        Section("Source quality", "Switch off what you never want to be offered. CAM is a film recorded in a cinema; Other doesn't say what it is.") {
            val gradeLead = remember { FocusRequester() }
            Row(Modifier.focusRow(gradeLead), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                com.torrentviewer.core.GRADES.forEachIndexed { i, g ->
                    val on = g !in settings.hiddenGrades
                    Chip(g, on, onClick = { set(settings.withGrade(g)) }, requester = gradeLead.takeIf { i == 0 })
                }
            }
        }

        Section("Largest source", "Bigger files are left out. One whose size isn't known still shows, and so do your own media server's files.") {
            Options(com.torrentviewer.core.SIZE_CAPS, settings.maxSourceGb, { com.torrentviewer.core.sizeCapLabel(it) }) { set(settings.copy(maxSourceGb = it)) }
        }

        Section(
            "Storage for one film",
            "How much of a film may sit on this TV at once. When it fills, what you've watched is let go to make room, all but the last couple of minutes. Auto uses the free space, keeping 1.5 GB spare.",
        ) {
            Options(CACHE_CAPS, settings.cacheCapMb, { cacheCapLabel(it) }) { set(settings.copy(cacheCapMb = it)) }
        }

        Section("Buffer before playing", "Larger starts slower but is steadier on a weak swarm.") {
            Options(listOf(1, 4, 8, 16), settings.prepareMb, { "$it MB" }) { set(settings.copy(prepareMb = it)) }
        }

        Section("Extra trackers","Attach public trackers to bare magnet links so they resolve faster.") {
            Options(listOf(true, false), settings.addTrackers, { if (it) "On" else "Off" }) { set(settings.copy(addTrackers = it)) }
        }
        }

        if (page == "Playback") {
        Section(
            "Player",
            "Media3 keeps 4K smooth with subtitles on, and hands a file it can't play to VLC by itself. VLC from the start plays the most formats and full ASS styling, but a weak TV can drop frames each time a subtitle changes.",
        ) {
            Options(listOf(false, true), settings.vlcPlayer, { if (it) "VLC" else "Media3" }) { set(settings.copy(vlcPlayer = it)) }
        }

        Section("Play in another app", "Every film and episode opens in the player you pick, streamed through Watchly. What it says of where you stopped is kept, if it says anything. Watch parties and casting stay in Watchly.") {
            Chip(if (settings.externalPlayer.isEmpty()) "Watchly's own player" else appName(context, settings.externalPlayer), settings.externalPlayer.isNotEmpty(), onClick = { picking = "app-player" })
        }

        Section("Faster start", "While a title's page is open, the video Play would open starts loading, so it begins almost at once.") {
            Options(listOf(true, false), settings.warmUp, { if (it) "On" else "Off" }) { set(settings.copy(warmUp = it)) }
        }

        Section("Are you still watching?", "After three episodes in a row with nobody touching the player, it asks before going on.") {
            Options(listOf(true, false), settings.stillWatching, { if (it) "On" else "Off" }) { set(settings.copy(stillWatching = it)) }
        }

        Section("Content warnings", "As a film or episode starts: its age rating, and how much violence, language and the like viewers say it has.") {
            Options(listOf(true, false), settings.contentWarnings, { if (it) "On" else "Off" }) { set(settings.copy(contentWarnings = it)) }
        }

        Section("Skip intro", "Where an episode's intro is known, jump past it by itself instead of showing the Skip intro button. Once per episode — rewind to watch it.") {
            Options(listOf(true, false), settings.autoSkipIntro, { if (it) "Automatically" else "Show the button" }) { set(settings.copy(autoSkipIntro = it)) }
        }

        Section("Languages", "A matching track comes on by itself when a video opens; picking one yourself wins. Online subtitle search looks in the subtitle language.") {
            val langLead = remember { FocusRequester() }
            Row(Modifier.focusRow(langLead), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                Chip("Audio: " + if (settings.audioLang.isEmpty()) "file's default" else langName(settings.audioLang), settings.audioLang.isNotEmpty(), onClick = { picking = "audio" }, requester = langLead)
                Chip("Subtitles: " + if (settings.subLang.isEmpty()) "off" else langName(settings.subLang), settings.subLang.isNotEmpty(), onClick = { picking = "subs" })
                // Only once there is a first for it to stand in for.
                if (settings.subLang.isNotEmpty()) Chip("If missing: " + if (settings.subLang2.isEmpty()) "off" else langName(settings.subLang2), settings.subLang2.isNotEmpty(), onClick = { picking = "subs2" })
            }
        }

        Section("Subtitle style", "Size, colour and a box behind the words. Media3 shows a change on the next line; VLC from the next video.") {
            val style = settings.subtitles
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Options(SUB_SIZES.keys.toList(), style.size, { it.replaceFirstChar(Char::uppercase) }) { set(settings.copy(subtitles = style.copy(size = it))) }
                val colourLead = remember { FocusRequester() }
                Row(Modifier.focusRow(colourLead), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    Chip("White", !style.yellow, onClick = { set(settings.copy(subtitles = style.copy(yellow = false))) }, requester = colourLead.takeIf { !style.yellow })
                    Chip("Yellow", style.yellow, onClick = { set(settings.copy(subtitles = style.copy(yellow = true))) }, requester = colourLead.takeIf { style.yellow })
                    Chip("Box behind", style.box, onClick = { set(settings.copy(subtitles = style.copy(box = !style.box))) })
                }
                // The box takes the place of an edge.
                if (!style.box) Options(SUB_EDGES.keys.toList(), style.edge, { SUB_EDGES[it].orEmpty() }) { set(settings.copy(subtitles = style.copy(edge = it))) }
            }
        }

        Section("Subtitle position", "How far up the picture the words sit.") {
            Options(SUB_RAISES.keys.toList(), settings.subtitles.raise, { SUB_RAISES[it].orEmpty() }) { set(settings.copy(subtitles = settings.subtitles.copy(raise = it))) }
        }

        Section("Subtitle font", "Media3 only: VLC keeps its own font.") {
            Options(listOf("", "serif"), settings.subtitles.font, { if (it.isEmpty()) "Standard" else "Serif" }) { set(settings.copy(subtitles = settings.subtitles.copy(font = it))) }
        }

        Section("Hide sound descriptions", "Leaves out what is there for those who can't hear, such as [door creaks] and who is speaking. Media3 only.") {
            Options(listOf(true, false), settings.hideSounds, { if (it) "On" else "Off" }) { set(settings.copy(hideSounds = it)) }
        }
        }

        if (page == "Experimental") Section(
            "Equalizer",
            if (equalizerWorks) "Changes how films sound on this TV and what is plugged into it. Sound that a soundbar or receiver decodes itself stays as it is. Switch between sounds while a film plays, beside its audio tracks."
            else "This TV can't run the equalizer.",
        ) {
            val soundLead = remember { FocusRequester() }
            if (equalizerWorks) Column {
                FlowRow(Modifier.widthIn(max = 900.dp).focusRow(soundLead), horizontalArrangement = Arrangement.spacedBy(10.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    // Your own opens its ten bars: up and down move a band there, which on this page is the way on.
                    SOUNDS.forEach { s ->
                        Chip(s?.label ?: "Off", settings.sound == s, onClick = { set(settings.withSound(s)); if (s == EqPreset.OWN) picking = "eq" }, requester = soundLead.takeIf { settings.sound == s })
                    }
                }
                settings.sound?.let { Text(it.about, Modifier.padding(top = 12.dp), style = Type.meta.copy(color = Ink.muted)) }
            }
        }

        if (page == "Watch party") {
        val inParty = Party.room
        Section("Watch party", "Off, the player has no party button and links from your phone are turned away. Turning it off leaves any party you're in.") {
            Options(listOf(true, false), settings.partyOn, { if (it) "On" else "Off" }) {
                set(settings.copy(partyOn = it))
                if (!it) {
                    Party.leave()
                    Party.last = null
                }
            }
        }
        if (settings.partyOn) {
        // Left one — by Back, Leave, or its leader ending it: the way back in.
        Party.last?.takeIf { inParty == null }?.let { last ->
            Section(
                if (last.leader) "You ended your watch party" else if (last.ended) "The watch party has ended" else "You left the watch party",
                if (last.leader) "Reopen it — the link everyone has still works." else "Rejoin to watch together again.",
            ) {
                Row(Modifier.padding(top = 12.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    TvButton(if (last.leader) "Reopen the party" else "Rejoin the party", { Party.rejoin() }, icon = L.drawable.lucide_ic_users, primary = true)
                    TvButton("Forget it", { Party.last = null })
                }
            }
        }
        Section(
            "Join a watch party",
            if (inParty != null) "You're in a party now. Leave it from the party button in the player."
            else "Type the 8-character code the leader shares. An older invite link? Scan the code below with your phone and paste it there. The TV asks before it plays anything.",
        ) {
            // A Column: the section's own Box laid the button over the QR it opens.
            Column {
                if (inParty == null) {
                    var code by remember { mutableStateOf("") }
                    var said by remember { mutableStateOf<String?>(null) }
                    Row(Modifier.padding(top = 12.dp), horizontalArrangement = Arrangement.spacedBy(10.dp), verticalAlignment = Alignment.CenterVertically) {
                        Field(code, { code = it.take(12); said = null }, "K7Q2-M9XD", Modifier.widthIn(max = 260.dp).fillMaxWidth())
                        TvButton("Join", {
                            said = if (Party.join(code) == null) "That isn't a party code — it's 8 letters and numbers, like K7Q2-M9XD." else "Joining — look at the TV."
                        }, icon = L.drawable.lucide_ic_users, primary = true)
                    }
                    said?.let { Text(it, Modifier.padding(top = 8.dp), style = Type.meta.copy(color = Ink.faint)) }
                    PhoneKey("watch party link", label = "Paste the link from your phone") { link ->
                        if (Party.join(link) == null) "That isn't a whole watch party link — copy all of it." else "Joining — look at the TV."
                    }
                } else TvButton("Leave the party", { Party.leave() }, Modifier.padding(top = 12.dp), icon = L.drawable.lucide_ic_log_out)
            }
        }

        Section("Your name", "What the others see. Left blank, it is the profile's name, ${me.name}.") {
            Field(settings.partyName, { set(settings.copy(partyName = it.take(PARTY_NAME_MAX))) }, me.name, Modifier.widthIn(max = 420.dp).fillMaxWidth())
        }

        Section("Guests' requests", "When you lead a party and a guest asks to pause, play or jump.") {
            Options(PARTY_ASKS, settings.partyAsks, { mapOf("ask" to "Ask me", "allow" to "Allow at once", "off" to "Ignore")[it].orEmpty() }) { set(settings.copy(partyAsks = it)) }
        }

        Section("Wait for slow connections", "When you lead, the film pauses for anyone whose stream stops to load, for this long at most.") {
            Options(PARTY_WAITS, settings.partyWaitSec, { if (it == 0) "Don't wait" else if (it < 60) "$it s" else "${it / 60} min" }) { set(settings.copy(partyWaitSec = it)) }
        }

        Section("On the picture", "Chat messages and reactions over the film while the party panel is shut.") {
            val pictureLead = remember { FocusRequester() }
            Row(Modifier.focusRow(pictureLead), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                Chip("Chat messages", settings.partyShowChat, onClick = { set(settings.copy(partyShowChat = !settings.partyShowChat)) }, requester = pictureLead)
                Chip("Reactions", settings.partyShowReactions, onClick = { set(settings.copy(partyShowReactions = !settings.partyShowReactions)) })
            }
        }

        Section("Smooth catch-up", "As a guest, a small gap to the leader closes by playing up to 8% faster or slower. Off, the player jumps instead.") {
            Options(listOf(true, false), settings.partySmooth, { if (it) "On" else "Off" }) { set(settings.copy(partySmooth = it)) }
        }
        }
        }

        if (page == "Services") {
        Section(
            "SubDL key",
            if (subdl.isNotEmpty()) "Saved, encrypted on this TV — Find subtitles searches SubDL too. Enter another to replace it."
            else "A free key from subdl.com adds its subtitles to Find subtitles. It stays encrypted on this TV.",
        ) {
            Column {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Field(key, { key = it.trim() }, if (subdl.isNotEmpty()) "••••••••••••" else "Your SubDL API key", Modifier.width(420.dp), secret = true, keyboardOnFocus = false)
                Spacer(Modifier.width(14.dp))
                TvButton(if (key.isNotEmpty()) "Save key" else "Enter a key", {
                    if (key.isNotEmpty()) {
                        Secrets.setSubdl(key)
                        key = ""
                    }
                }, icon = L.drawable.lucide_ic_key)
                if (subdl.isNotEmpty()) {
                    Spacer(Modifier.width(10.dp))
                    TvButton("Remove", { Secrets.setSubdl("") })
                }
            }
            PhoneKey("SubDL key") { Secrets.setSubdl(it); "Saved — your SubDL key is on the TV now. You can close this page." }
            }
        }

        Section(
            "TorBox",
            if (torbox.isNotEmpty()) "Releases TorBox has cached say Instant, and play from its servers — no peers to wait for, seek anywhere. Anything else streams from the swarm as before."
            else "With a torbox.app API key, releases TorBox has cached play from its servers instead of from peers. The key is under Settings on torbox.app, and stays encrypted on this TV.",
        ) {
            // A column: a section's box draws its children on top of each other.
            Column {
            if (torbox.isNotEmpty()) {
                Text(
                    torboxAccount ?: "Checking the key…",
                    Modifier.padding(bottom = 12.dp),
                    style = Type.meta.copy(color = if (torboxAccount?.startsWith("Not working") == true) Ink.danger else Ink.muted),
                )
            }
            Row(verticalAlignment = Alignment.CenterVertically) {
                Field(torboxKey, { torboxKey = it.trim() }, if (torbox.isNotEmpty()) "••••••••••••" else "Your TorBox API key", Modifier.width(420.dp), secret = true, keyboardOnFocus = false)
                Spacer(Modifier.width(14.dp))
                TvButton(if (torboxKey.isNotEmpty()) "Save key" else "Enter a key", {
                    if (torboxKey.isNotEmpty()) {
                        TorBox.setKey(torboxKey)
                        torboxKey = ""
                    }
                }, icon = L.drawable.lucide_ic_key)
                if (torbox.isNotEmpty()) {
                    Spacer(Modifier.width(10.dp))
                    TvButton("Remove", { TorBox.setKey("") })
                }
            }
            PhoneKey("TorBox key") { TorBox.setKey(it); "Saved — your TorBox key is on the TV now. You can close this page." }
            }
        }

        }

        if (page == "Copy from phone") Section(
            "Copy from phone",
            "Brings this profile's history, resume points, lists, searches, addons and every setting from Watchly on your phone, replacing what is here. The SubDL and TorBox keys stay put — they are not sent.",
        ) {
            var note by remember { mutableStateOf<String?>(null) }
            Column {
                Text("The same page saves a backup of this TV to your phone, and restores one from a file. It opens in Watchly on any device, and holds your addon links: keep it to yourself.", Modifier.padding(bottom = 12.dp).widthIn(max = 760.dp), style = Type.meta.copy(color = Ink.faint))
                PhoneKey("backup", label = "Show QR code", fromApp = "Copy everything from Watchly on this phone", everything = true) { text ->
                    runCatching { Backup.restore(text) }
                        .fold({ "Copied from your phone ($it kinds of data). You can close this page." }, { it.message ?: "That didn't read." })
                        .also { note = it }
                }
                note?.let { Text(it, Modifier.padding(top = 10.dp), style = Type.meta.copy(color = Ink.muted)) }
            }
        }

        if (page == "Appearance") Section("App language", "Watchly's words in your language. Titles and descriptions come from the catalogues as they are.") {
            val picked = remember { com.torrentviewer.core.I18n.picked(context) }
            val name = com.torrentviewer.core.I18n.LANGUAGES[picked]
                ?: (com.torrentviewer.core.tr("Device language") + "  ·  " + (com.torrentviewer.core.I18n.LANGUAGES[java.util.Locale.getDefault().language] ?: "English"))
            Chip(name, true, onClick = { picking = "app" }, icon = L.drawable.lucide_ic_languages)
        }
        if (page == "Appearance") Section("Accent colour", "The colour of buttons, highlights and progress bars, in place of the red.") {
            AccentRow(settings.accent) { set(settings.copy(accent = it)) }
        }
        if (page == "Appearance") Section(
            "Title page",
            when { settings.cinematic -> "A soft, blurred copy of the title's picture behind the page."; settings.artTint -> "The page takes on the colours of its picture."; else -> "The theme's own background." },
        ) {
            Options(listOf("Cinematic", "Colours from artwork", "Plain"), when { settings.cinematic -> "Cinematic"; settings.artTint -> "Colours from artwork"; else -> "Plain" }, { it }) {
                set(settings.copy(cinematic = it == "Cinematic", artTint = if (it == "Cinematic") settings.artTint else it != "Plain"))
            }
        }
        if (page == "Appearance") Section("Tint the pages", "Backgrounds and cards take on a little of the accent colour too.") {
            Options(listOf(true, false), settings.tintPages, { if (it) "On" else "Off" }) { set(settings.copy(tintPages = it)) }
        }
        if (page == "Appearance") Section("Hide spoilers", "Episodes you haven't begun keep their picture blurred, and their name and story hidden.") {
            Options(listOf(true, false), settings.hideSpoilers, { if (it) "On" else "Off" }) { set(settings.copy(hideSpoilers = it)) }
        }
        if (page == "Appearance") Section("Hide watched titles", "Films you've seen and series you've started are left out as you browse. Search and your Library still show them.") {
            Options(listOf(true, false), settings.hideWatched, { if (it) "On" else "Off" }) { set(settings.copy(hideWatched = it)) }
        }
        if (page == "Appearance") Section("Stories in your language", "What a film or episode is about, and episodes' names, where TMDB has them translated.") {
            Options(listOf(true, false), settings.localDetails, { if (it) "On" else "Off" }) { set(settings.copy(localDetails = it)) }
        }
        if (page == "Appearance") Section("Home screen rows", "Move rows up or down, or switch them off. Each profile keeps its own.") {
            TvButton("Edit Home", onEditHome, icon = L.drawable.lucide_ic_rows_3)
        }
        if (page == "Appearance") Section("Genres on the home screen", "Only the genres picked here get rows on the home screen. Leave all off to build it from what you have watched.") {
            FlowRow(horizontalArrangement = Arrangement.spacedBy(10.dp), verticalArrangement = Arrangement.spacedBy(10.dp), modifier = Modifier.widthIn(max = 900.dp)) {
                GENRES.forEach { g ->
                    val on = g in settings.genres
                    Chip(g, on, icon = if (on) L.drawable.lucide_ic_check else null, onClick = {
                        set(settings.copy(genres = if (on) settings.genres - g else settings.genres + g))
                    })
                }
            }
        }
    }
    // Every language, each in its own words with its name in the reader's under it; picking one starts the screens again in it.
    if (picking == "app") {
        val i18n = com.torrentviewer.core.I18n
        val picked = remember { i18n.picked(context) }
        Sheet(
            title = "App language",
            options = listOf(Option("", "Device language", i18n.LANGUAGES[java.util.Locale.getDefault().language] ?: "English")) +
                i18n.LANGUAGES.map { (tag, name) -> Option(tag, name, com.torrentviewer.core.tr(LANGUAGE_NAMES[tag] ?: name).takeIf { it != name }) },
            selected = picked,
            onPick = { tag ->
                picking = null
                if (tag != picked) {
                    i18n.pick(context, tag)
                    (context as? android.app.Activity)?.recreate()
                }
            },
            onDismiss = { picking = null },
        )
    } else if (picking == "eq") EqualizerPanel(settings, ::set, { picking = null }, behind = Ink.bg)
    else picking?.let { which ->
        Sheet(
            title = when (which) { "audio" -> "Audio language"; "subs" -> "Subtitle language"; "subs2" -> "Second subtitle language"; else -> "Play in another app" },
            options = if (which == "app-player") listOf(Option("", "Watchly's own player")) + remember { videoApps(context) }.map { (pkg, name) -> Option(pkg, name) }
            else listOf(Option("", if (which == "audio") "The file's default" else "Off")) + LANGS.map { Option(it.code, it.name) },
            selected = when (which) { "audio" -> settings.audioLang; "subs" -> settings.subLang; "subs2" -> settings.subLang2; else -> settings.externalPlayer },
            onPick = {
                set(when (which) { "audio" -> settings.copy(audioLang = it); "subs" -> settings.copy(subLang = it); "subs2" -> settings.copy(subLang2 = it); else -> settings.copy(externalPlayer = it) })
                picking = null
            },
            onDismiss = { picking = null },
        )
    }
    }
    first.claim(page)
}

/** Each app language's English name, translated in the sheet to the reader's. */
private val LANGUAGE_NAMES = mapOf(
    "en" to "English", "es" to "Spanish", "pt" to "Portuguese (Brazil)", "fr" to "French", "de" to "German", "it" to "Italian",
    "ru" to "Russian", "tr" to "Turkish", "ar" to "Arabic", "hi" to "Hindi", "id" to "Indonesian", "ja" to "Japanese", "ko" to "Korean", "zh" to "Chinese",
)

/** One line of the settings list; [words] are what else it answers to in the search. */
private class Entry(@androidx.annotation.DrawableRes val icon: Int, val title: String, val hint: String, val words: String = "", val tint: Color? = null, val onClick: () -> Unit) {
    fun matches(query: String) = listOf(title, hint, words).any { it.contains(query, ignoreCase = true) }
}

/** The phone's settings list for the remote: cards of rows, run together into one by a search. [first] is its first row. */
@Composable
private fun SettingsList(groups: List<List<Entry>>, query: String, first: FocusRequester, opened: String?) {
    val q = query.trim()
    val shown = if (q.isEmpty()) groups else listOf(groups.flatten().filter { it.matches(q) }).filter { it.isNotEmpty() }
    if (shown.isEmpty()) Text("No settings match", Modifier.padding(start = 4.dp, bottom = 12.dp), style = Type.meta.copy(color = Ink.faint))
    // The row that opened the page just left takes the focus back; else the first.
    val top = shown.flatten().let { all -> all.find { it.title == opened } ?: all.firstOrNull() }
    shown.forEach { group ->
        // Not clipped: that would cut off the focus ring.
        Column(Modifier.padding(bottom = 14.dp).widthIn(max = 760.dp).fillMaxWidth().background(Ink.surface, RoundedCornerShape(18.dp)).padding(6.dp)) {
            group.forEach { e ->
                Focusable(e.onClick, Modifier.fillMaxWidth(), RoundedCornerShape(12.dp), 1.02f, requester = first.takeIf { e === top }) {
                    Row(Modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 9.dp), verticalAlignment = Alignment.CenterVertically) {
                        Box(Modifier.size(40.dp).clip(RoundedCornerShape(10.dp)).background(Ink.text.copy(alpha = 0.08f)), contentAlignment = Alignment.Center) {
                            Lc(e.icon, tint = e.tint ?: Ink.text, size = 20.dp)
                        }
                        Column(Modifier.padding(start = 16.dp)) {
                            Text(e.title, style = Type.body.copy(fontWeight = FontWeight.SemiBold), maxLines = 1, overflow = TextOverflow.Ellipsis)
                            Text(e.hint, style = Type.meta.copy(color = Ink.faint), maxLines = 1, overflow = TextOverflow.Ellipsis)
                        }
                    }
                }
            }
        }
    }
}

/** A tracking account: its logo, and Connect, which puts up a QR of its own page with the code filled in. */
/**
 * AniList, for anime. The TV has no browser for AniList's page, so the phone signs it in: the QR opens Watchly
 * on the phone, which asks, then sends its own AniList sign-in over the home network.
 */
@Composable
private fun AniListSection() {
    val a = com.torrentviewer.core.AniList
    val connected by a.connected.collectAsState()
    val user by a.user.collectAsState()
    Column(Modifier.padding(bottom = 30.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Artwork(
                "https://www.google.com/s2/favicons?sz=64&domain=${a.SITE}", a.NAME,
                Modifier.size(44.dp).clip(RoundedCornerShape(10.dp)), scale = androidx.compose.ui.layout.ContentScale.Fit, fill = false,
            )
            Column(Modifier.width(360.dp).padding(horizontal = 16.dp)) {
                Text(a.NAME, style = Type.title.copy(fontWeight = FontWeight.Bold))
                Text(
                    if (connected) user?.let { "Connected as $it" } ?: "Connected" else "Anime only · signed in from your phone",
                    style = Type.meta.copy(color = if (connected) Ink.good else Ink.faint),
                )
            }
            if (connected) TvButton("Disconnect", { a.disconnect() }, icon = L.drawable.lucide_ic_link)
        }
        if (!connected) PhoneKey("AniList sign-in", label = "Sign in with phone", fromApp = "Send AniList sign-in from Watchly on this phone", asks = "anilist") { text ->
            a.signInFrom(text)
        }
    }
}

@Composable
private fun TrackerSection(t: Tracker) {
    val connected by t.connected.collectAsState()
    var code by remember { mutableStateOf<DeviceCode?>(null) }
    var note by remember { mutableStateOf<String?>(null) }
    var job by remember { mutableStateOf<Job?>(null) }
    val scope = rememberCoroutineScope()
    // Back while the QR is up closes it right here, rather than leaving the page.
    androidx.activity.compose.BackHandler(code != null) { job?.cancel() }

    fun connect() {
        note = null
        job?.cancel()
        job = scope.launch {
            try {
                val c = t.start()
                code = c
                if (!t.await(c)) note = "That didn't go through — connect again for a new code."
            } catch (e: Exception) {
                if (e !is kotlinx.coroutines.CancellationException) note = e.message ?: "Couldn't reach ${t.name}."
            } finally {
                code = null
            }
        }
    }

    Column(Modifier.padding(bottom = 30.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            // By its domain, from Google's favicon service, as the review sites are.
            Artwork(
                "https://www.google.com/s2/favicons?sz=64&domain=${t.site}", t.name,
                Modifier.size(44.dp).clip(RoundedCornerShape(10.dp)), scale = androidx.compose.ui.layout.ContentScale.Fit, fill = false,
            )
            Column(Modifier.width(360.dp).padding(horizontal = 16.dp)) {
                Text(t.name, style = Type.title.copy(fontWeight = FontWeight.Bold))
                Text(
                    when {
                        !t.available -> "Not set up in this build"
                        connected -> "Connected"
                        code != null -> "Waiting for your approval…"
                        else -> "Not connected"
                    },
                    style = Type.meta.copy(color = if (connected) Ink.good else Ink.faint),
                )
            }
            // One button that changes its label: a focused button taken away left focus nowhere.
            if (t.available) TvButton(
                when { connected -> "Disconnect"; code != null -> "Cancel"; else -> "Connect" },
                { when { connected -> t.disconnect(); code != null -> job?.cancel(); else -> connect() } },
                icon = when { connected -> L.drawable.lucide_ic_link; code != null -> L.drawable.lucide_ic_x; else -> L.drawable.lucide_ic_smartphone },
            )
        }
        code?.let { c ->
            Row(Modifier.padding(top = 16.dp), verticalAlignment = Alignment.CenterVertically) {
                Qr(c.uriComplete, 168.dp)
                Spacer(Modifier.width(24.dp))
                Column(Modifier.widthIn(max = 560.dp)) {
                    Text("Scan with your phone's camera and approve, or enter this code on ${t.site}", style = Type.meta.copy(color = Ink.faint))
                    Text(c.userCode, Modifier.padding(vertical = 8.dp), style = Type.display)
                    Text("This page notices by itself once you've approved.", style = Type.meta.copy(color = Ink.faint))
                }
            }
        }
        note?.let { Text(it, Modifier.padding(top = 10.dp), style = Type.meta.copy(color = Ink.faint)) }
    }
}

@Composable
private fun AddonsSection() = Section(
    "Your addons",
    "Add an addon by its link — a public one, your debrid service's, or your own media server's. Watchly comes with none.",
) { AddonsList() }

/** Settings → Addons opened from a title with nothing to ask: Back returns to the title, which then looks again. */
@Composable
fun AddonsScreen() {
    val first = remember { FocusRequester() }
    LaunchedEffect(Unit) {
        for (attempt in 1..5) {
            if (first.take()) break
            kotlinx.coroutines.delay(32)
        }
    }
    Column(
        Modifier.fillMaxSize().focusRequester(first).focusGroup().verticalScroll(rememberScrollState())
            .padding(start = ORDER_LEFT, end = Safe.x, top = Safe.y, bottom = 120.dp),
    ) { AddonsSection() }
}

/**
 * The viewer's addons, each a row of buttons the D-pad can reach, then the ways to add one: pasted
 * from a phone (links run long, and often carry a key), or typed for a short one.
 */
@Composable
private fun AddonsList() {
    val addons by Addons.list.collectAsState()
    var link by remember { mutableStateOf("") }
    var note by remember { mutableStateOf<String?>(null) }
    val scope = rememberCoroutineScope()
    /** A setup page to open on a phone, shown as a QR: a TV has no browser to open it in. */
    var setup by remember { mutableStateOf<String?>(null) }
    androidx.activity.compose.BackHandler(setup != null) { setup = null }
    suspend fun add(raw: String): String = runCatching { Addons.add(raw) }.fold({ setup = null; "Added ${it.name}." }, {
        (it as? com.torrentviewer.core.NeedsSetup)?.let { needs -> setup = needs.page }
        it.message ?: "Couldn't add that addon."
    })
    Column {
        addons.forEachIndexed { i, a ->
            Row(Modifier.padding(bottom = 10.dp), verticalAlignment = Alignment.CenterVertically) {
                // What the buttons leave: at a fixed 420 the row overran the page and Remove was squeezed to an empty pill.
                Column(Modifier.weight(1f)) {
                    Text(a.name, style = Type.label.copy(fontWeight = FontWeight.SemiBold, color = if (a.on) Ink.text else Ink.faint), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    // The host only: the rest of the link can be the viewer's own key.
                    Text("${a.host}   ·   ${a.offers}", style = Type.meta.copy(color = Ink.faint), maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
                Spacer(Modifier.width(14.dp))
                if (a.setupPage != null) {
                    TvButton("Set up", { setup = if (setup == a.setupPage) null else Addons.setUp(a) }, icon = L.drawable.lucide_ic_settings_2)
                    Spacer(Modifier.width(10.dp))
                }
                TvButton(if (a.on) "On" else "Off", { Addons.toggle(a.url) }, icon = if (a.on) L.drawable.lucide_ic_circle_check else L.drawable.lucide_ic_circle)
                Spacer(Modifier.width(10.dp))
                // Kept at the ends, where they do nothing, rather than taken away: focus never lands on nothing.
                TvButton("Up", { Addons.move(a.url, -1) }, icon = L.drawable.lucide_ic_chevron_up)
                Spacer(Modifier.width(10.dp))
                TvButton("Down", { Addons.move(a.url, 1) }, icon = L.drawable.lucide_ic_chevron_down)
                Spacer(Modifier.width(10.dp))
                TvButton("Remove", { Addons.remove(a.url) }, icon = L.drawable.lucide_ic_trash_2)
            }
        }
        // Not its address in words: it can hold the viewer's key.
        setup?.let { page ->
            Row(Modifier.padding(top = 6.dp, bottom = 14.dp), verticalAlignment = Alignment.CenterVertically) {
                Qr(page, 168.dp)
                Spacer(Modifier.width(22.dp))
                Text(
                    "Scan with your phone's camera to set the addon up there. Copy the link it gives you, then send it here with Copy addons from phone, below.",
                    Modifier.widthIn(max = 520.dp), style = Type.meta.copy(color = Ink.muted),
                )
            }
        }
        Row(Modifier.padding(top = 6.dp), verticalAlignment = Alignment.CenterVertically) {
            Field(link, { link = it.trim() }, "https://…/manifest.json", Modifier.width(420.dp), keyboardOnFocus = false)
            Spacer(Modifier.width(14.dp))
            TvButton(if (link.isNotEmpty()) "Add addon" else "Type a link", {
                if (link.isNotEmpty()) scope.launch {
                    note = "Checking…"
                    note = add(link)
                    if (note!!.startsWith("Added")) link = ""
                }
            }, icon = L.drawable.lucide_ic_plus)
        }
        note?.let { Text(it, Modifier.padding(top = 10.dp), style = Type.meta.copy(color = Ink.muted)) }
        // One QR for both: the phone app sends its whole list (JSON), or a single link is pasted.
        PhoneKey("addon link", several = true, label = "Copy addons from phone", fromApp = "Copy all addons from Watchly on this phone") { text ->
            (if (text.trimStart().startsWith("[")) runCatching { Addons.importLinks(text) }.getOrElse { "That list didn't read." } else add(text))
                .also { s -> note = s }
        }
    }
}

/** The Library's Stremio card was put off with "Not now"; Settings still offers it. */
private const val STREMIO_LATER = "stremio:later"

/**
 * A key or link pasted on a phone rather than typed with the remote: a QR of a page the TV serves on
 * the home network ([KeyDrop]), open only while this shows. [onKey]'s answer goes back to the phone;
 * it closes once one arrives, unless [several] (addons: paste one after another). [fromApp] is the
 * page's button that has the phone app send what it has instead.
 */
@Composable
internal fun PhoneKey(
    what: String, several: Boolean = false, label: String = "Paste from phone", fromApp: String? = null, everything: Boolean = false, asks: String? = null,
    /** A sign-in on the phone instead of a pasted key: see KeyDrop.onLogin. */
    onLogin: (suspend (String, String) -> String)? = null,
    /** And one to a media server: KeyDrop.onServer. */
    onServer: (suspend (String, String, String) -> String)? = null,
    onKey: suspend (String) -> String = { "" },
) {
    var open by remember { mutableStateOf(false) }
    // One button that changes its label, not a button swapped for another: a focused button taken
    // away left focus nowhere, and the page sent it back to the top.
    TvButton(if (open) (if (several) "Done" else "Cancel") else label, { open = !open }, Modifier.padding(top = 12.dp), icon = if (open) L.drawable.lucide_ic_x else L.drawable.lucide_ic_smartphone)
    // Back closes the QR here, rather than leaving the page and losing the place on it.
    androidx.activity.compose.BackHandler(open) { open = false }
    if (!open) return
    var address by remember { mutableStateOf<String?>(null) }
    var tried by remember { mutableStateOf(false) }
    DisposableEffect(Unit) {
        // A sign-in that worked shuts the QR, as a key that was taken does; one that failed leaves it up to try again.
        val drop = KeyDrop(what, fromApp, everything, asks, onLogin?.let { login -> { e: String, p: String -> login(e, p).also { if (!several) open = false } } }, onServer?.let { login -> { a: String, u: String, p: String -> login(a, u, p).also { open = false } } }) {
            onKey(it).also { if (!several) open = false }
        }
        address = drop.open()
        tried = true
        onDispose { drop.close() }
    }
    Row(Modifier.padding(top = 14.dp), verticalAlignment = Alignment.CenterVertically) {
        address?.let { Qr(it, 168.dp) }
        Spacer(Modifier.width(22.dp))
        Column(Modifier.widthIn(max = 520.dp)) {
            Text(
                when {
                    address != null && (onLogin != null || onServer != null) -> "Scan with your phone's camera and sign in on the page that opens — your phone's saved password works there. Your phone needs to be on the same Wi-Fi as the TV."
                    address != null && fromApp != null -> "Scan with your phone's camera and tap \"$fromApp\" on the page that opens — or paste one $what there. Your phone needs to be on the same Wi-Fi as the TV."
                    address != null -> "Scan with your phone's camera, paste your $what on the page that opens, and tap Save. Your phone needs to be on the same Wi-Fi as the TV."
                    tried -> "The TV isn't on a network a phone can reach."
                    else -> "Opening…"
                },
                style = Type.meta.copy(color = Ink.muted),
            )
            address?.let { Text(it, Modifier.padding(top = 6.dp), style = Type.meta.copy(color = Ink.faint)) }
        }
    }
}

/** [text] as a QR code: black squares on white, with the one-module quiet zone a camera needs. */
@Composable
fun Qr(text: String, size: androidx.compose.ui.unit.Dp) {
    val matrix = remember(text) {
        com.google.zxing.qrcode.QRCodeWriter().encode(text, com.google.zxing.BarcodeFormat.QR_CODE, 0, 0, mapOf(com.google.zxing.EncodeHintType.MARGIN to 1))
    }
    androidx.compose.foundation.Canvas(Modifier.size(size).clip(RoundedCornerShape(8.dp)).background(Color.White)) {
        val cell = this.size.width / matrix.width
        for (y in 0 until matrix.height) for (x in 0 until matrix.width) {
            if (matrix[x, y]) drawRect(Color.Black, androidx.compose.ui.geometry.Offset(x * cell, y * cell), androidx.compose.ui.geometry.Size(cell, cell))
        }
    }
}

/**
 * Sign in to Stremio by its link code: a QR of link.stremio.com with the code in it, where the viewer
 * signs in on their phone and approves; this page notices, then brings the account's addons. No
 * password, and no typing with the remote.
 * [onLater] makes it the Library's card, with a Not now; without it, a Settings section.
 * [requester] is its first button, where focus lands coming in from the rail.
 */
@Composable
fun StremioSection(me: Profile, onLater: (() -> Unit)? = null, requester: FocusRequester? = null) {
    val connected by Stremio.connected.collectAsState()
    var code by remember { mutableStateOf<DeviceCode?>(null) }
    var note by remember { mutableStateOf<String?>(null) }
    var job by remember { mutableStateOf<Job?>(null) }
    val scope = rememberCoroutineScope()
    // Back while the QR is up closes it right here, rather than leaving the page (which went back to its top).
    androidx.activity.compose.BackHandler(code != null) { job?.cancel() }
    val main = requester ?: remember { FocusRequester() }

    fun importAddons() {
        note = "Bringing your addons…"
        scope.launch {
            note = runCatching { Stremio.importAddons(me.id) }.fold(
                { if (it == 0) "Every addon is here already." else "Added $it addon${if (it == 1) "" else "s"}." },
                { it.message ?: "Couldn't reach Stremio." },
            )
        }
    }

    fun connect() {
        note = null
        job?.cancel()
        job = scope.launch {
            try {
                val c = Stremio.start()
                code = c
                if (!Stremio.await(c)) note = "That code ran out — sign in again for a new one."
            } catch (e: Exception) {
                if (e !is kotlinx.coroutines.CancellationException) note = e.message ?: "Couldn't reach Stremio."
            } finally {
                code = null
            }
        }
    }

    val email by Stremio.email.collectAsState()
    val hint = when {
        connected -> "Signed in${email?.let { " as $it" }.orEmpty()} — your Stremio library and where you stopped are here, My List is your library there, and what you finish is marked watched."
        me.isGuest -> "Your Stremio library, Continue Watching and addons on this TV. As Guest it's forgotten when the app closes."
        else -> "Your Stremio library, Continue Watching and addons on this TV, kept in step both ways. You sign in on your phone — no password on the TV."
    }
    val body: @Composable () -> Unit = {
        Column {
            val c = code
            if (c != null) Row(Modifier.padding(bottom = 14.dp), verticalAlignment = Alignment.CenterVertically) {
                // Scanned, it opens Stremio's page with the code in it; the address is for typing on any device.
                Qr(c.uriComplete, 168.dp)
                Spacer(Modifier.width(24.dp))
                Column(Modifier.widthIn(max = 560.dp)) {
                    Text("Scan with your phone's camera, sign in to Stremio and approve — or go to", style = Type.meta.copy(color = Ink.faint))
                    Text(c.uriComplete.removePrefix("https://"), Modifier.padding(vertical = 8.dp), style = Type.display)
                    Text("This page notices by itself once you've approved.", style = Type.meta.copy(color = Ink.faint))
                }
            }
            Row(verticalAlignment = Alignment.CenterVertically) {
                // One button that changes its label and action, not one swapped for another: a focused
                // button taken away left focus nowhere, and the rail opened.
                TvButton(
                    when { connected -> "Import addons"; c != null -> "Cancel"; else -> "Sign in to Stremio" },
                    { when { connected -> importAddons(); c != null -> job?.cancel(); else -> connect() } },
                    icon = when { connected -> L.drawable.lucide_ic_puzzle; c != null -> L.drawable.lucide_ic_x; else -> L.drawable.lucide_ic_link },
                    requester = main,
                )
                if (connected) {
                    Spacer(Modifier.width(10.dp))
                    // The other way: the account's list made this TV's, for every device that signs in after.
                    TvButton("Send my addons to Stremio", {
                        note = "Sending your addons…"
                        scope.launch {
                            note = runCatching { Stremio.pushAddons(me.id) }.fold(
                                { "Your Stremio account now has this TV's $it addon${if (it == 1) "" else "s"}." },
                                { it.message ?: "Couldn't reach Stremio." },
                            )
                        }
                    }, icon = L.drawable.lucide_ic_upload)
                    Spacer(Modifier.width(10.dp))
                    // Gone once pressed: focus goes back to the first button, not off to the rail.
                    TvButton("Sign out", { Stremio.disconnect(); main.requestFocus() }, icon = L.drawable.lucide_ic_link)
                }
                if (!connected && c == null) onLater?.let {
                    Spacer(Modifier.width(10.dp))
                    TvButton("Not now", it)
                }
            }
            note?.let { Text(it, Modifier.padding(top = 10.dp), style = Type.meta.copy(color = Ink.faint)) }
        }
    }
    if (onLater == null) Section("Stremio account", hint, logo = "stremio.com", content = body)
    else Column(Modifier.fillMaxWidth().background(Ink.surface, RoundedCornerShape(14.dp)).padding(24.dp)) {
        Text("Bring your Stremio library", style = Type.title.copy(fontWeight = FontWeight.Bold))
        Text(hint, Modifier.padding(top = 4.dp, bottom = 16.dp).widthIn(max = 760.dp), style = Type.meta.copy(color = Ink.faint))
        body()
    }
}

/**
 * Sign in to Nuvio: email and password typed with the remote — Nuvio has no link code — sent only to
 * Nuvio. Signed in, the account's addons come across, and its library and where films were left.
 */
@Composable
fun NuvioSection(me: Profile) {
    val connected by com.torrentviewer.core.Nuvio.connected.collectAsState()
    val signedAs by com.torrentviewer.core.Nuvio.email.collectAsState()
    var email by remember { mutableStateOf("") }
    var password by remember { mutableStateOf("") }
    var busy by remember { mutableStateOf(false) }
    var note by remember { mutableStateOf<String?>(null) }
    val nuvioProfile by com.torrentviewer.core.Nuvio.profileName.collectAsState()
    /** The account's profiles, while asking which one this TV watches as. */
    var choices by remember { mutableStateOf<List<com.torrentviewer.core.NuvioProfile>?>(null) }
    val scope = rememberCoroutineScope()
    val main = remember { FocusRequester() }
    val firstChoice = remember { FocusRequester() }
    // The buttons it replaces are gone: focus to the first profile, not off to the rail.
    LaunchedEffect(choices) { if (choices != null) runCatching { firstChoice.requestFocus() } }

    fun signIn() {
        if (busy) return
        if ('@' !in email || password.isEmpty()) {
            note = "Enter your Nuvio email and password."
            return
        }
        busy = true
        note = null
        scope.launch {
            try {
                val all = com.torrentviewer.core.Nuvio.signIn(email, password)
                password = ""
                if (all.size > 1) choices = all
            } catch (e: Exception) {
                if (e !is kotlinx.coroutines.CancellationException) note = e.message ?: "Couldn't reach Nuvio."
            } finally {
                busy = false
            }
        }
    }

    val hint = when {
        connected -> "Signed in${signedAs?.let { " as $it" }.orEmpty()}${nuvioProfile?.let { ", watching as $it" }.orEmpty()} — where you stopped on Nuvio is in Continue Watching, My List is your Nuvio library, and what you finish is marked watched."
        me.isGuest -> "Your Nuvio library, Continue Watching and addons on this TV. As Guest it's forgotten when the app closes."
        else -> "Your Nuvio library, Continue Watching and addons on this TV, kept in step both ways. Your password goes only to Nuvio."
    }
    Section("Nuvio account", hint, logo = "nuvio.tv") {
        Column {
            val open = choices
            if (connected && open != null) {
                Text("Which Nuvio profile is this?", Modifier.padding(bottom = 12.dp), style = Type.label.copy(fontWeight = FontWeight.SemiBold))
                Row {
                    open.forEachIndexed { i, p ->
                        if (i > 0) Spacer(Modifier.width(10.dp))
                        TvButton(p.name, {
                            scope.launch {
                                com.torrentviewer.core.Nuvio.choose(p)
                                choices = null
                                main.requestFocus()
                            }
                        }, icon = if (p.name == nuvioProfile) L.drawable.lucide_ic_check else L.drawable.lucide_ic_user, requester = if (i == 0) firstChoice else null)
                    }
                }
                return@Column
            }
            if (!connected) {
                Row(Modifier.widthIn(max = 760.dp)) {
                    Field(email, { email = it.trim() }, "Email", Modifier.weight(1f), requester = main, leading = L.drawable.lucide_ic_mail, imeAction = androidx.compose.ui.text.input.ImeAction.Next, keyboardOnFocus = false)
                    Spacer(Modifier.width(12.dp))
                    Field(password, { password = it }, "Password", Modifier.weight(1f), secret = true, leading = L.drawable.lucide_ic_lock, onSubmit = ::signIn, keyboardOnFocus = false)
                }
                Spacer(Modifier.height(14.dp))
            }
            Row(verticalAlignment = Alignment.CenterVertically) {
                if (connected) {
                    TvButton("Import addons", {
                        note = "Bringing your addons…"
                        scope.launch {
                            note = runCatching { com.torrentviewer.core.Nuvio.importAddons(me.id) }.fold(
                                { if (it == 0) "Every addon is here already." else "Added $it addon${if (it == 1) "" else "s"}." },
                                { it.message ?: "Couldn't reach Nuvio." },
                            )
                        }
                    }, icon = L.drawable.lucide_ic_puzzle, requester = main)
                    Spacer(Modifier.width(10.dp))
                    TvButton("Change Nuvio profile", {
                        note = null
                        scope.launch {
                            runCatching { com.torrentviewer.core.Nuvio.profiles() }.fold(
                                { if (it.size > 1) choices = it else note = "This Nuvio account has one profile." },
                                { note = it.message ?: "Couldn't reach Nuvio." },
                            )
                        }
                    }, icon = L.drawable.lucide_ic_users)
                    Spacer(Modifier.width(10.dp))
                    TvButton("Sign out", { com.torrentviewer.core.Nuvio.disconnect(); note = null }, icon = L.drawable.lucide_ic_link)
                } else TvButton(if (busy) "Signing in…" else "Sign in to Nuvio", ::signIn, icon = L.drawable.lucide_ic_log_in)
            }
            // No typing with the remote: a QR, and the email and password typed on the phone, which hands them to the TV.
            if (!connected) PhoneKey("Nuvio sign-in", label = "Sign in with your phone", onLogin = { e, p ->
                val all = com.torrentviewer.core.Nuvio.signIn(e, p)
                if (all.size > 1) choices = all
                note = null
                "Signed in to Nuvio as $e." + if (all.size > 1) " Pick which Nuvio profile on the TV." else " You can close this page."
            })
            note?.let { Text(it, Modifier.padding(top = 10.dp), style = Type.meta.copy(color = Ink.faint)) }
        }
    }
}

/**
 * The accents as swatches, the remote coming into the row on the one in force. No sliders for a remote:
 * a custom colour shows only when one came over from the phone.
 */
@Composable
private fun AccentRow(current: Int, onPick: (Int) -> Unit) {
    val tiles = (if (ACCENTS.none { it.second == current }) listOf("Custom" to current) else emptyList()) + ACCENTS
    val lead = remember { FocusRequester() }
    val at = tiles.indexOfFirst { it.second == current }.coerceAtLeast(0)
    Row(Modifier.focusRow(lead), horizontalArrangement = Arrangement.spacedBy(14.dp)) {
        tiles.forEachIndexed { i, (name, argb) ->
            val color = if (argb == 0) TV_RED else Color(argb)
            val on = argb == current
            Focusable({ onPick(argb) }, shape = RoundedCornerShape(14.dp), scale = 1.08f, ring = false, requester = lead.takeIf { i == at }) { focused ->
                Column(Modifier.background(if (focused) Color.White.copy(alpha = 0.1f) else Color.Transparent).padding(horizontal = 12.dp, vertical = 10.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                    Box(
                        Modifier.size(56.dp).border(3.dp, if (focused) Color.White else if (on) color else Color.Transparent, CircleShape).padding(6.dp)
                            .clip(CircleShape).background(color),
                        contentAlignment = Alignment.Center,
                    ) {
                        if (on) Lc(L.drawable.lucide_ic_check, tint = if (color.luminance() > 0.5f) Color(0xFF141414) else Color.White, size = 22.dp)
                    }
                    Text(name, Modifier.padding(top = 8.dp), style = Type.meta.copy(color = if (on || focused) Ink.text else Ink.muted, fontWeight = if (on) FontWeight.Bold else FontWeight.Medium))
                }
            }
        }
    }
}

/** [logo]: a service's domain, for its logo beside the title — an account's section. */
@Composable
internal fun Section(title: String, hint: String, logo: String? = null, content: @Composable () -> Unit) {
    Column(Modifier.padding(bottom = 34.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            logo?.let {
                com.torrentviewer.core.ServiceLogo(it, title, 36.dp)
                Spacer(Modifier.width(14.dp))
            }
            Text(title, style = Type.title.copy(fontWeight = FontWeight.Bold))
        }
        Text(hint, Modifier.padding(top = 4.dp, bottom = 14.dp).widthIn(max = 760.dp), style = Type.meta.copy(color = Ink.faint))
        // Right off a row's end found the section below; left still reaches the rail by the page's own key handler.
        Box(
            Modifier.focusProperties {
                onExit = { if (requestedFocusDirection == FocusDirection.Left || requestedFocusDirection == FocusDirection.Right) cancelFocusChange() }
            }.focusGroup(),
        ) { content() }
    }
}

/* ------------------------------------------------------------- profiles */

private sealed interface ProfilesMode {
    data object Pick : ProfilesMode
    data object Manage : ProfilesMode
    data class Edit(val profile: Profile?) : ProfilesMode
    /** [then] what the PIN of [profile] opens. */
    class Pin(val profile: Profile, val then: () -> Unit) : ProfilesMode
}

/** Who's watching — every launch, since the TV is the one screen a household shares. */
@Composable
fun ProfilesScreen(profiles: List<Profile>, onPick: (Profile) -> Unit, onCancel: (() -> Unit)?, onRemoved: (Profile) -> Unit) {
    var mode by remember { mutableStateOf<ProfilesMode>(if (profiles.isEmpty()) ProfilesMode.Edit(null) else ProfilesMode.Pick) }
    /** [then], once [by]'s PIN is right; at once without a [by]. */
    fun locked(by: Profile?, then: () -> Unit) = if (by == null) then() else mode = ProfilesMode.Pin(by, then)
    androidx.activity.compose.BackHandler(mode != ProfilesMode.Pick || onCancel != null) {
        when {
            mode != ProfilesMode.Pick && profiles.isNotEmpty() -> mode = ProfilesMode.Pick
            onCancel != null -> onCancel()
        }
    }
    /** Everything of theirs goes with it, so it is asked. */
    var deleting by remember { mutableStateOf<Profile?>(null) }
    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
        ProfilesPosterWall()
        when (val m = mode) {
            ProfilesMode.Pick, ProfilesMode.Manage -> Picker(profiles, m == ProfilesMode.Manage, onCancel,
                open = { p ->
                    if (m == ProfilesMode.Manage) locked(p.takeIf { it.pin != null } ?: Profiles.guard(profiles)) { mode = ProfilesMode.Edit(p) }
                    else locked(p.takeIf { it.pin != null }) { onPick(p) }
                },
                onAdd = { locked(Profiles.guard(profiles)) { mode = ProfilesMode.Edit(null) } },
                onManage = { mode = if (m == ProfilesMode.Manage) ProfilesMode.Pick else ProfilesMode.Manage },
                onGuest = { locked(Profiles.guard(profiles)) { onPick(GUEST) } },
            )
            is ProfilesMode.Edit -> Editor(m.profile, canCancel = profiles.isNotEmpty(),
                onSave = { name, icon, colour, kids ->
                    if (m.profile == null) onPick(Profiles.add(name, icon, colour, kids))
                    else {
                        Profiles.edit(m.profile.id, name, icon, colour, kids)
                        mode = ProfilesMode.Pick
                    }
                },
                onDelete = { deleting = m.profile },
                onCancel = { mode = ProfilesMode.Pick },
            )
            is ProfilesMode.Pin -> PinPad(m.profile, onOk = m.then, onBack = { mode = ProfilesMode.Pick })
        }
        deleting?.let { p ->
            Sheet(
                title = "Delete ${p.name}?",
                options = listOf(Option(false, "Cancel"), Option(true, "Delete profile")),
                selected = null,
                onPick = { yes ->
                    deleting = null
                    if (yes) {
                        Profiles.remove(p.id)
                        onRemoved(p)
                        mode = ProfilesMode.Pick
                    }
                },
                onDismiss = { deleting = null },
            )
        }
    }
}

@Composable
private fun Picker(
    profiles: List<Profile>,
    managing: Boolean,
    onCancel: (() -> Unit)?,
    open: (Profile) -> Unit,
    onAdd: () -> Unit,
    onManage: () -> Unit,
    onGuest: () -> Unit,
) {
    val first = remember { FocusRequester() }
    Column(horizontalAlignment = Alignment.CenterHorizontally) {
        Text(if (managing) "Manage profiles" else "Who's watching?", style = Type.hero.copy(fontSize = 44.sp))
        Spacer(Modifier.height(44.dp))
        // Back up from the buttons under them: the profile the remote was on, not the one in the middle.
        val adding = !managing && profiles.size < 6
        val count = profiles.size + (if (managing) 0 else 1) + (if (adding) 1 else 0)
        val gap = if (count > 5) 16.dp else 28.dp
        // As big as fits: with five profiles and more the row was wider than the screen.
        val width = ((androidx.compose.ui.platform.LocalConfiguration.current.screenWidthDp.dp - Safe.x * 2 - gap * (count - 1)) / count.coerceAtLeast(1)).coerceAtMost(140.dp)
        val face = width - 10.dp
        Row(if (profiles.isNotEmpty() || !managing) Modifier.focusRow(first) else Modifier, horizontalArrangement = Arrangement.spacedBy(gap)) {
            profiles.forEachIndexed { i, p -> Tile(p.name, width, { open(p) }, if (i == 0) first else null) { Avatar(p, face); if (managing || p.pin != null) Badge(if (managing) L.drawable.lucide_ic_pencil else L.drawable.lucide_ic_lock) } }
            if (!managing) Tile("Guest", width, onGuest, if (profiles.isEmpty()) first else null) { Avatar(GUEST, face) }
            if (adding) Tile("Add profile", width, onAdd) {
                Box(Modifier.size(face).background(Ink.surface, RoundedCornerShape(16.dp)), contentAlignment = Alignment.Center) { Lc(L.drawable.lucide_ic_plus, tint = Ink.muted, size = 48.dp) }
            }
        }
        Spacer(Modifier.height(48.dp))
        Row(horizontalArrangement = Arrangement.spacedBy(14.dp)) {
            TvButton(if (managing) "Done" else "Manage profiles", onManage, icon = if (managing) L.drawable.lucide_ic_check else L.drawable.lucide_ic_pencil)
            if (onCancel != null && !managing) TvButton("Back", onCancel)
        }
    }
    first.claim(managing)
}

/** Who's watching's backdrop, as the phone's: three rows of posters drifting opposite ways, tilted, under a wash of the page colour. */
@Composable
private fun ProfilesPosterWall() {
    val films by produceState(Meta.peekCatalog("movie", null).orEmpty()) { value = Meta.catalog("movie") }
    val series by produceState(Meta.peekCatalog("tv", null).orEmpty()) { value = Meta.catalog("tv") }
    val posters = (films.take(14) + series.take(14)).filter { it.poster != null }
    if (posters.isEmpty()) return
    val drift = rememberInfiniteTransition(label = "wall")
    val t = drift.animateFloat(0f, 1f, infiniteRepeatable(tween(90_000, easing = LinearEasing), RepeatMode.Restart), label = "drift")
    Box(Modifier.fillMaxSize()) {
        Column(
            Modifier.fillMaxSize().graphicsLayer { rotationZ = -8f; scaleX = 1.35f; scaleY = 1.35f },
            verticalArrangement = Arrangement.spacedBy(14.dp, Alignment.CenterVertically),
        ) {
            posters.chunked((posters.size + 2) / 3).take(3).forEachIndexed { r, row ->
                val card = 150.dp
                // Twice over, so the second copy is in place as the first slides out: a seamless loop.
                val span = (card + 12.dp) * row.size
                Row(
                    // The drift read in the layer only: each frame moves the rows, it doesn't recompose them — this TV's GPU.
                    Modifier.requiredWidth(span * 2).graphicsLayer {
                        val p = if (r % 2 == 0) t.value else 1 - t.value
                        translationX = span.toPx() / 2 - span.toPx() * p
                    },
                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    (row + row).forEach { title ->
                        Artwork(title.poster, title.title, Modifier.width(card).aspectRatio(2f / 3f).clip(RoundedCornerShape(12.dp)))
                    }
                }
            }
        }
        Box(Modifier.fillMaxSize().background(Ink.bg.copy(alpha = 0.7f)))
    }
}

@Composable
private fun androidx.compose.foundation.layout.BoxScope.Badge(icon: Int) {
    Box(Modifier.align(Alignment.BottomEnd).padding(8.dp).size(30.dp).clip(RoundedCornerShape(8.dp)).background(Color.Black.copy(alpha = 0.6f)), contentAlignment = Alignment.Center) {
        Lc(icon, tint = Color.White, size = 16.dp)
    }
}

@Composable
private fun Tile(name: String, width: androidx.compose.ui.unit.Dp, onClick: () -> Unit, requester: FocusRequester? = null, face: @Composable androidx.compose.foundation.layout.BoxScope.() -> Unit) {
    var focused by remember { mutableStateOf(false) }
    Column(horizontalAlignment = Alignment.CenterHorizontally, modifier = Modifier.width(width)) {
        Focusable(onClick, Modifier, RoundedCornerShape(16.dp), 1.1f, requester = requester, onFocus = { focused = true }) { f ->
            LaunchedEffect(f) { focused = f }
            Box { face() }
        }
        Text(name, Modifier.padding(top = 14.dp), style = Type.title.copy(color = if (focused) Ink.text else Ink.faint, fontWeight = if (focused) FontWeight.Bold else FontWeight.Medium), maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun Editor(profile: Profile?, canCancel: Boolean, onSave: (String, String, String, Boolean) -> Unit, onDelete: () -> Unit, onCancel: () -> Unit) {
    var name by remember { mutableStateOf(profile?.name.orEmpty()) }
    var icon by remember { mutableStateOf(profile?.let { p -> p.icon?.takeIf { it.startsWith("/") } ?: personOf(p) } ?: PROFILE_ICONS[0]) }
    var colour by remember { mutableStateOf(profile?.colour ?: COLOURS[0]) }
    var kids by remember { mutableStateOf(profile?.kids ?: false) }
    val field = remember { FocusRequester() }
    val context = androidx.compose.ui.platform.LocalContext.current
    val scope = rememberCoroutineScope()
    var link by remember { mutableStateOf("") }
    var failed by remember { mutableStateOf(false) }
    Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(horizontal = Safe.x, vertical = Safe.y)) {
        Avatar(Profile("preview", name.ifBlank { "?" }, colour, icon), 160.dp)
        Spacer(Modifier.width(48.dp))
        Column(Modifier.width(520.dp)) {
            // Taller than a TV screen since Kids: the form scrolls with focus, Save stays in sight below it.
            Column(Modifier.weight(1f, fill = false).verticalScroll(rememberScrollState())) {
                Text(if (profile == null) "Add a profile" else "Edit profile", style = Type.display)
                Text(if (profile == null) "Its own library, My List and resume points." else "Change the name, the face or the colour.", Modifier.padding(top = 4.dp, bottom = 20.dp), style = Type.meta)
                Field(name, { name = it.take(20) }, "Name", Modifier.fillMaxWidth(), requester = field)
                Text("ICON", Modifier.padding(top = 22.dp, bottom = 10.dp), style = Type.overline)
                FlowRow(horizontalArrangement = Arrangement.spacedBy(10.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    PROFILE_ICONS.forEach { a ->
                        Focusable({ icon = a }, Modifier.size(56.dp), RoundedCornerShape(12.dp), 1.12f) {
                            AvatarImage(a, colorOf(colour), 56.dp)
                            if (a == icon) Box(Modifier.fillMaxSize().border(3.dp, Ink.accent, RoundedCornerShape(12.dp)))
                        }
                    }
                }
                Row(Modifier.padding(top = 14.dp), verticalAlignment = Alignment.CenterVertically) {
                    Field(link, { link = it.trim() }, "Link to an image", Modifier.width(340.dp), keyboardOnFocus = false)
                    Spacer(Modifier.width(12.dp))
                    TvButton(if (link.isNotEmpty()) "Use link" else "Type a link", {
                        if (link.isNotEmpty()) scope.launch {
                            val saved = savedPicture(context, link)
                            failed = saved == null
                            if (saved != null) {
                                icon = saved
                                link = ""
                            }
                        }
                    }, icon = L.drawable.lucide_ic_link)
                }
                PhoneKey("image link") { pasted ->
                    savedPicture(context, pasted.trim())?.let {
                        icon = it
                        "Saved — that picture is on the TV now. You can close this page."
                    } ?: "Couldn't load that picture."
                }
                if (failed) Text("Couldn't load that picture.", Modifier.padding(top = 8.dp), style = Type.meta.copy(color = Ink.danger))
                Text("COLOUR", Modifier.padding(top = 20.dp, bottom = 10.dp), style = Type.overline)
                val colourLead = remember { FocusRequester() }
                val colourAt = COLOURS.indexOf(colour).coerceAtLeast(0)
                Row(Modifier.focusRow(colourLead), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                    COLOURS.forEachIndexed { i, c ->
                        Focusable({ colour = c }, Modifier.size(42.dp), CircleShape, 1.15f, requester = colourLead.takeIf { i == colourAt }) {
                            Box(Modifier.fillMaxSize().background(colorOf(c)), contentAlignment = Alignment.Center) {
                                if (c == colour) Lc(L.drawable.lucide_ic_check, tint = Color.White, size = 20.dp)
                            }
                        }
                    }
                }
                Text("KIDS", Modifier.padding(top = 20.dp, bottom = 10.dp), style = Type.overline)
                val kidsLead = remember { FocusRequester() }
                Row(Modifier.focusRow(kidsLead), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    Chip("Kids profile", kids, onClick = { kids = true }, icon = if (kids) L.drawable.lucide_ic_check else null, requester = kidsLead.takeIf { kids })
                    Chip("Everything", !kids, onClick = { kids = false }, requester = kidsLead.takeIf { !kids })
                }
                Text(
                    if (kids) "Family films and series only. No addons, stream search or links from other apps — give your own profile a PIN so it stays that way."
                    else "Every title, addons and stream search included.",
                    Modifier.padding(top = 8.dp),
                    style = Type.meta.copy(color = Ink.faint),
                )
            }
            Row(Modifier.padding(top = 24.dp), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                TvButton("Save", { onSave(name, icon, colour, kids) }, icon = L.drawable.lucide_ic_check, primary = true)
                if (canCancel) TvButton("Cancel", onCancel)
                if (profile != null) TvButton("Delete profile", onDelete, icon = L.drawable.lucide_ic_trash_2)
            }
        }
    }
    field.claim()
}

@Composable
private fun PinPad(profile: Profile, onOk: () -> Unit, onBack: () -> Unit) {
    var pin by remember { mutableStateOf("") }
    var wrong by remember { mutableStateOf(false) }
    var tries by remember { mutableStateOf(0) }
    var hinted by remember { mutableStateOf(false) }
    val wait = pinWaitSeconds(profile.id, tries)
    val field = remember { FocusRequester() }
    Column(horizontalAlignment = Alignment.CenterHorizontally) {
        Avatar(profile, 110.dp)
        Text(profile.name, Modifier.padding(top = 16.dp), style = Type.display)
        Text(if (wait > 0) tooManyTries(wait) else if (wrong) "That's not the PIN. Try again." else "Enter your PIN to open this profile.", Modifier.padding(top = 6.dp, bottom = 22.dp), style = Type.body.copy(color = if (wrong || wait > 0) Ink.danger else Ink.muted), textAlign = TextAlign.Center)
        Field(pin, { v ->
            if (wait > 0) return@Field
            val digits = v.filter(Char::isDigit).take(4)
            pin = digits
            wrong = false
            // Opens on the fourth digit — nobody wants to reach for OK after a PIN.
            if (digits.length == 4) {
                if (Profiles.tryPin(profile.id, digits)) onOk() else {
                    wrong = true
                    tries++
                    pin = ""
                }
            }
        }, "• • • •", Modifier.width(220.dp), requester = field, secret = true, digits = true)
        if (hinted) profile.hint?.let { Text(it, Modifier.padding(top = 16.dp).widthIn(max = 420.dp), style = Type.body, textAlign = TextAlign.Center) }
        Spacer(Modifier.height(24.dp))
        val back = remember { FocusRequester() }
        Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            if (profile.hint != null && !hinted) TvButton("Show hint", {
                // Gone once pressed: the remote goes on to what stays.
                runCatching { back.requestFocus() }
                hinted = true
            })
            TvButton("Back", onBack, requester = back)
        }
    }
    field.claim()
}

