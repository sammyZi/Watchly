package com.torrentviewer.tv

import com.torrentviewer.core.*
import androidx.compose.foundation.background
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.foundation.gestures.LocalBringIntoViewSpec
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.runtime.key
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.focusRestorer
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.repeatOnLifecycle
import kotlinx.coroutines.launch
import com.composables.icons.lucide.R as L
import dev.chrisbanes.haze.hazeSource

/** The exact strings quality() returns, best first. */
private val QUALITY_ORDER = listOf("4K", "1080p", "720p", "CAM")

/** The tabs under a title's buttons, in the order they stand. */
private enum class Section(val label: String) {
    SOURCES("Sources"), EPISODES("Episodes"), FRANCHISE("Collection"), CAST("Cast"), SIMILAR("More like this"), REVIEWS("Reviews"), STUDIOS("Studios"), NETWORK("Network")
}

/** Past forty it is D-pad scrolling nobody finishes. */
private const val MAX_SOURCES = 40

/**
 * Sources shown before "Show all": the best few, right under Play. At the very bottom, under the
 * franchise, the cast and what's like it, a new viewer never found them. Calibration knob.
 */
private const val FIRST_SOURCES = 5

@OptIn(androidx.compose.foundation.ExperimentalFoundationApi::class)
@Composable
fun DetailScreen(initial: Title, watch: Watch, onBack: () -> Unit, onOrder: (WatchOrder) -> Unit, onOpen: (Title) -> Unit, onPerson: (CastMember) -> Unit, onStudio: (Studio) -> Unit, onAddons: () -> Unit, wanted: RemoteHost.Wanted? = null, onBegun: () -> Unit = {}) {
    val scope = rememberCoroutineScope()
    var title by remember(initial.imdb) { mutableStateOf(initial) }
    /** The whole title has been asked for: a series with no episodes now has none to choose. */
    var looked by remember(initial.imdb) { mutableStateOf(false) }
    LaunchedEffect(initial.imdb) {
        // A score the card had and the full answer lacks stays.
        fun took(t: Title) { title = if (t.rating == null) t.copy(rating = initial.rating) else t }
        Meta.title(initial.imdb, initial.kind, ::took)?.let(::took)
        looked = true
    }
    // Rating, cast and what's like it. Without a key or a connection the page is as it was.
    val tmdb by produceState<TmdbTitle?>(null, initial.imdb) { value = Tmdb.title(initial.imdb, initial.kind) { value = it } ?: value }
    val certificate = tmdb?.certificate
    if (Kids.on && tooOldForKids(certificate)) {
        TooOldForKids(title, certificate.orEmpty(), onBack)
        return
    }
    val inOrder by produceState(WatchOrders.of(initial.imdb), initial.imdb) {
        if (value == null && initial.kind != "tv") value = Tmdb.orderOf(initial.imdb)
    }
    val people = tmdb?.cast.orEmpty()
    val similar = tmdb?.similar.orEmpty().takeUnless { Kids.on }.orEmpty()
    val reviews = tmdb?.reviews.orEmpty().takeUnless { Kids.on }.orEmpty()
    val studios = tmdb?.studios.orEmpty().takeUnless { Kids.on }.orEmpty()
    /** The YouTube id of the trailer playing over the page. */
    var trailer by remember { mutableStateOf<String?>(null) }
    val saved by SavedStore.items.collectAsState()
    // On this TV's list or in the Stremio or Nuvio library: ticked, and the tick takes it off everywhere.
    val accounts by com.torrentviewer.core.Synced.collectAsState(com.torrentviewer.core.syncedNow())
    val inList = com.torrentviewer.core.inMyList(title.imdb, saved, accounts)
    val liked = saved.any { it.imdb == title.imdb && it.list == "favorite" }
    // Its new episodes are news no more: Home's row counts from here.
    LaunchedEffect(title.imdb, title.episodes.size) { NewEpisodes.markSeen(title) }

    val seasons = remember(title.episodes) { title.seasons() }
    val history by History.items.collectAsState()
    /** Where this series was left: the episode after the last one finished, or the one stopped part-way. */
    // What Stremio has seen counts too: after a reinstall, this TV's own history is empty.
    val stremio by WatchedEverywhere.collectAsState(Stremio.library.value)
    val continueAt = remember(history, title.episodes, stremio) { continueEpisode(title, history, stremio) }
    var season by rememberSaveable(title.imdb) { mutableStateOf<Int?>(null) }
    // Not while the episode list is still loading: that would throw away the season being come back to.
    LaunchedEffect(seasons) {
        if (seasons.isNotEmpty() && (season == null || season !in seasons)) season = continueAt?.season?.takeIf { it in seasons } ?: seasons.first()
    }
    // Long-running anime: every episode by its number through the show, a hundred at a time.
    val through = title.numberedThrough
    val numbered = remember(title.episodes) {
        if (!through) emptyMap() else absoluteNumbers(title.episodes).mapKeys { it.key.id }
    }
    val blocks = remember(title.episodes, through) { if (through) title.episodes.filter { it.season > 0 }.chunked(100) else emptyList() }
    var block by rememberSaveable(title.imdb) { mutableStateOf(0) }
    // Opens on the hundred the series was left in.
    LaunchedEffect(blocks) {
        if (block == 0) continueAt?.let { c -> blocks.indexOfFirst { b -> b.any { it.id == c.id } }.takeIf { it > 0 }?.let { block = it } }
    }
    val episodes = if (through) blocks.getOrNull(block).orEmpty() else title.episodes.filter { it.season == season }
    // TMDB's stills for the season, where Cinemeta's (metahub's) are missing: a card tries its own first.
    val stills by produceState(emptyMap<Int, String>(), title.imdb, season) {
        value = season?.takeIf { title.isSeries }?.let { Tmdb.stills(title.imdb, it) { kept -> value = kept } }.orEmpty()
    }
    val progress = remember(history, title.imdb, stremio, title.episodes) { episodeProgress(history, title.imdb, stremio, title.episodes) }
    val prefs by SettingsStore.value.collectAsState()
    // The story and the episodes in the app's language, where TMDB has them; until then, and without, as they came.
    val plotHere by produceState<String?>(null, title.imdb, prefs.localDetails) {
        value = if (prefs.localDetails) Tmdb.plot(title.imdb, title.kind) else null
    }
    val words by produceState(emptyMap<Int, Pair<String?, String?>>(), title.imdb, season, prefs.localDetails) {
        // The last season's go first: they would stand under this one's numbers while it loads.
        value = emptyMap()
        value = season?.takeIf { title.isSeries && prefs.localDetails }?.let { Tmdb.episodeWords(title.imdb, it) }.orEmpty()
    }

    var episode by remember(title.imdb) { mutableStateOf<Episode?>(null) }
    // Back from the player: the episode that was picked, once the list is in.
    var episodeId by rememberSaveable(title.imdb) { mutableStateOf<String?>(null) }
    var hits by remember(title.imdb) { mutableStateOf<List<Hit>?>(null) }
    var busy by remember(title.imdb) { mutableStateOf(false) }
    var quality by remember(title.imdb) { mutableStateOf<String?>(null) }
    /** Which request the visible sources belong to; answers arrive out of order. */
    var ticket by remember { mutableIntStateOf(0) }
    val qualities = hits.orEmpty().mapNotNull { it.quality }.distinct().sortedBy { QUALITY_ORDER.indexOf(it).let { i -> if (i < 0) 9 else i } }
    /** The addon picked to list sources from; null is every addon. */
    var addon by remember(title.imdb) { mutableStateOf<String?>(null) }
    val addons = hits.orEmpty().map { it.addon }.filter { it.isNotEmpty() }.distinct()
    /** How the sources are listed; Play stays with the best match. */
    var sorted by rememberSaveable { mutableStateOf(HitOrder.BEST) }
    var pickingOrder by remember { mutableStateOf(false) }
    val shown = hits.orEmpty().filter { (quality == null || it.quality == quality) && (addon == null || it.addon == addon) }
    val addonList by Addons.list.collectAsState()
    /** Nothing on this TV to ask for sources: the page says how to add some. Not to a kids profile, which can't. */
    val noSources = remember(addonList, hits) { !Addons.hasStreams } && shown.isEmpty() && !Kids.on
    /** The releases' language, by its code; empty is any language. */
    var lang by rememberSaveable(title.imdb) { mutableStateOf("") }
    fun searchLang() = LANGS.find { it.code == lang }
    var pickingLang by remember { mutableStateOf(false) }
    /** A season or the whole series, waiting on a yes: what the sheet asks, which episodes, and on or off. */
    var bulk by remember { mutableStateOf<Triple<String, List<Ep>, Boolean>?>(null) }

    val list = rememberLazyListState()
    val play = remember { FocusRequester() }
    val firstSource = remember { FocusRequester() }
    /** Every source, not only the first few; again for each episode and quality. */
    var allSources by remember(title.imdb, episode?.id, quality, addon, sorted) { mutableStateOf(false) }
    /** The first source past the few: where "Show all" leaves the remote. */
    val nextSource = remember { FocusRequester() }
    /** The tab on show, by its name; kept over a page a card on it opened. */
    var section by rememberSaveable(title.imdb) { mutableStateOf("") }
    /** An episode was picked: its sources are what the remote wants next, past the rows above them. */
    var toSources by remember { mutableStateOf(false) }
    /** The rail a card on it opened another page from, kept over that page; back here, focus goes to it. */
    var leftFrom by androidx.compose.runtime.saveable.rememberSaveable { mutableStateOf<String?>(null) }
    /** Which rail this visit came back to; null is arriving, or back from the player, which belong at the top with Play. */
    val backTo = remember { leftFrom }
    LaunchedEffect(Unit) { leftFrom = null }
    // Coming back from the player, the list comes back where it was, down in the sources: to the
    // top, with Play. Here rather than in the head item, which isn't composed down there.
    LaunchedEffect(title.imdb) { if (backTo == null) list.scrollToItem(0) }

    /** Where the series was left on this TV, by what was played here alone: a sync moves nobody off the episode picked. */
    val playedTo = remember(history, title.episodes) { continueEpisode(title, history)?.id.orEmpty() }
    /** The same at the last look; null before the first. */
    var leftAt by rememberSaveable(title.imdb) { mutableStateOf<String?>(null) }
    // Back from the player, the page goes on to where that got to: five episodes later, Play, the season and
    // the sources still stood at the first. Nothing played since: the episode that was picked, once the list is in.
    LaunchedEffect(title.episodes, playedTo) {
        if (title.episodes.isEmpty()) return@LaunchedEffect
        val at = title.episodes.find { it.id == playedTo }
        if (leftAt != null && leftAt != playedTo && at != null && at.season > 0) {
            if (episodeId != at.id) {
                ticket++
                busy = false
                hits = null
                episode = null
                episodeId = null
            }
            season = at.season
            blocks.indexOfFirst { b -> b.any { it.id == at.id } }.takeIf { it >= 0 }?.let { block = it }
        }
        if (episode == null) episode = title.episodes.find { it.id == episodeId }
        leftAt = playedTo
    }

    fun findSources(ep: Episode?): kotlinx.coroutines.Deferred<List<Hit>> {
        val mine = ++ticket
        busy = true
        hits = null
        quality = null
        addon = null
        episode = ep
        episodeId = ep?.id
        val run: suspend (OnHits) -> List<Hit> = { onHits ->
            try {
                if (ep != null) searchEpisode(title, ep.season, ep.episode, onHits, searchLang())
                else searchStreams(title.title, title.imdb, title.year?.take(4), lang = searchLang(), onHits = onHits, type = title.type)
            } finally {
                if (mine == ticket) busy = false
            }
        }
        return scope.quickest(run) { partial -> if (mine == ticket) hits = partial }.also { d ->
            scope.launch { val all = d.await(); if (mine == ticket && hits.isNullOrEmpty()) hits = all }
        }
    }

    /** Something to ask, or not yet: an addon added while the page is open has it look again. */
    val canAsk = remember(addonList) { Addons.hasStreams }
    // A film has one thing to look for: look on arrival.
    val film = remember(title.imdb) { mutableStateOf<kotlinx.coroutines.Deferred<List<Hit>>?>(null) }
    LaunchedEffect(title.imdb, title.kind, lang, canAsk) { if (!title.isSeries) film.value = findSources(null) }

    /** What the big button plays: the episode being looked at, where the series was left, or the first of the season. */
    val upNext = episode ?: continueAt ?: episodes.firstOrNull()

    // Open at the top, logo and buttons in view, with Play. Once for the page: as part of the head
    // item it ran again each time the list brought that item back, and took the remote out of the
    // sources and up to Play with it.
    if (backTo == null) LaunchedEffect(title.imdb, upNext != null) {
        for (attempt in 1..5) {
            if (play.take()) break
            kotlinx.coroutines.delay(32)
        }
        // After the focus, whatever it scrolled.
        list.scrollToItem(0)
    }

    /** Nothing found; with a language picked, that is the likely reason, so it says so. */
    fun noneFound(what: String) = when {
        !Addons.hasStreams -> Addons.NONE_YET
        com.torrentviewer.core.filtersHidAll || lang.isEmpty() -> com.torrentviewer.core.noSourcesFor(what)
        else -> "No $what in ${langName(lang)} — change the language and try again."
    }

    /** Play's episode has its sources looked for as the page opens, so the button needn't start by searching. */
    val early = remember(title.imdb) { mutableStateOf<Pair<String, kotlinx.coroutines.Deferred<List<Hit>>>?>(null) }
    /** The [ticket] of the request it was taken up for: the rows that land after that are the page's. */
    var earlyTicket by remember(title.imdb) { mutableIntStateOf(-1) }
    /** The episode that look found nothing for: Play is grey for it. */
    var earlyNone by remember(title.imdb) { mutableStateOf<String?>(null) }
    LaunchedEffect(title.imdb, upNext?.id, lang, canAsk) {
        early.value = null
        earlyNone = null
        if (upNext != null) {
            val asked = scope.quickest({ searchEpisode(title, upNext.season, upNext.episode, it, searchLang()) }) { rows ->
                if (ticket == earlyTicket && episode?.id == upNext.id) hits = rows
            }
            early.value = upNext.id to asked
            if (asked.await().isEmpty()) earlyNone = upNext.id
        }
    }
    // What the big button would open, made ready behind the page, as on the phone: see Watch.warm. Let go with the app off screen.
    val soon = shown.firstOrNull()
    val lifecycle = androidx.lifecycle.compose.LocalLifecycleOwner.current.lifecycle
    LaunchedEffect(soon?.uri, early.value) {
        lifecycle.repeatOnLifecycle(androidx.lifecycle.Lifecycle.State.STARTED) {
            if (soon != null) watch.warm(soon, title, episode)
            else early.value?.let { (id, asked) -> asked.await().firstOrNull()?.let { watch.warm(it, title, title.episodes.find { e -> e.id == id }) } }
        }
    }

    /** [fromTop]: Start over — from its start, whatever this TV or Stremio kept. */
    fun playEpisode(ep: Episode, fromTop: Boolean = false, at: Double? = null) = scope.launch {
        val asked = early.value?.takeIf { it.first == ep.id }?.second
        val ready = when {
            episode?.id == ep.id && shown.isNotEmpty() -> shown
            asked != null -> {
                // Under way since the page opened, so ahead of a search begun now; the button says so meanwhile.
                val mine = ++ticket
                earlyTicket = mine
                episode = ep
                episodeId = ep.id
                hits = null
                quality = null
                addon = null
                busy = true
                val found = try { asked.await() } finally { if (mine == ticket) busy = false }
                // Another episode or season was picked while it looked.
                if (mine != ticket) return@launch
                if (found.isNotEmpty() && hits.isNullOrEmpty()) hits = found
                found.ifEmpty { findSources(ep).await() }
            }
            else -> findSources(ep).await()
        }
        ready.firstOrNull()?.let {
            if (fromTop) watch.streamFromTop(it, title, episodeTag(ep.season, ep.episode), ep) else watch.streamAt(at, it, title, episodeTag(ep.season, ep.episode), ep)
        } ?: watch.notes.tryEmit(noneFound(episodeTag(ep.season, ep.episode)))
    }

    // "Play on TV" on a phone: as Play pressed here, on the episode the phone had, from where it was left there. A kids
    // profile gets the page alone, as its age rating may not be in yet.
    LaunchedEffect(wanted, title.episodes.size) {
        if (wanted == null || (title.isSeries && title.episodes.isEmpty() && !Kids.on)) return@LaunchedEffect
        // First: this ends the effect, so the rest is the page's.
        onBegun()
        if (Kids.on) return@LaunchedEffect
        val ep = wanted.ep?.let { w -> title.episodes.find { it.season == w.season && it.episode == w.episode } } ?: upNext
        if (title.isSeries) ep?.let { playEpisode(it, at = wanted.at) }
        else scope.launch {
            (film.value ?: findSources(null)).await().firstOrNull()?.let { watch.streamAt(wanted.at, it, title) } ?: watch.notes.tryEmit(noneFound(title.title))
        }
    }

    // What the language panel frosts over: the page, apart from the panel itself.
    val pageHaze = dev.chrisbanes.haze.rememberHazeState()
    // Colours from artwork: the page in the picture's tone, level behind the art (so its scrims meet it
    // seamlessly) and deepening below it.
    val settingsNow by SettingsStore.value.collectAsState()
    val context = androidx.compose.ui.platform.LocalContext.current
    val art = title.wide ?: title.poster
    // Cinematic: a blurred copy of the picture behind the whole page, as on the phone.
    val cinematic = settingsNow.cinematic && art != null
    val artTint = settingsNow.artTint && !cinematic
    val backdrop by produceState<androidx.compose.ui.graphics.ImageBitmap?>(null, art, cinematic) {
        value = if (cinematic && art != null) blurredBackdrop(context, art) else null
    }
    val backdropIn = remember { mutableStateOf(false) }
    LaunchedEffect(backdrop) {
        backdropIn.value = false
        kotlinx.coroutines.delay(400) // CinematicBackdrop's fade, and a little
        backdropIn.value = true
    }
    val tone by produceState<Int?>(null, art, artTint) {
        value = if (artTint && art != null) artTone(context, art) else null
    }
    val tones = tone?.let { pageTones(it, Ink.isDark, Ink.pureBlack) }
    // Read only as they are drawn. Read here, the whole page was rebuilt for every frame of the change, just as it opened.
    val pageTop = androidx.compose.animation.animateColorAsState(tones?.first ?: Ink.bg, androidx.compose.animation.core.tween(600), label = "pageTop")
    val pageFoot = androidx.compose.animation.animateColorAsState(tones?.second ?: Ink.bg, androidx.compose.animation.core.tween(600), label = "pageFoot")
    Box(Modifier.fillMaxSize()) {
        // Only while the panel is up: a haze source draws the page into a layer every frame, which lagged this TV.
        Box(Modifier.fillMaxSize().then(if (pickingLang || pickingOrder || bulk != null) Modifier.hazeSource(pageHaze) else Modifier)) {
        // The page's colour and the picture over it: one finished picture, once the colour has settled.
        if (cinematic) Box(Modifier.fillMaxSize().baked { backdropIn.value }) {
            CinematicBackdrop(backdrop)
            Artwork(title.wide, title.title, Modifier.align(Alignment.TopEnd).fillMaxWidth(0.8f).fillMaxHeight(0.82f).featherWide(), fill = false)
        } else if (artTint) Box(
            Modifier.fillMaxSize().baked { pageTop.value == (tones?.first ?: Ink.bg) && pageFoot.value == (tones?.second ?: Ink.bg) }
                .drawBehind { drawRect(androidx.compose.ui.graphics.Brush.verticalGradient(0f to pageTop.value, 0.82f to pageTop.value, 1f to pageFoot.value)) },
        ) {
            Artwork(title.wide, title.title, Modifier.align(Alignment.TopEnd).fillMaxWidth(0.8f).fillMaxHeight(0.82f).heroScrims { pageTop.value }, fill = false)
        } else Artwork(title.wide, title.title, Modifier.align(Alignment.TopEnd).fillMaxWidth(0.8f).fillMaxHeight(0.82f).baked { true }.heroScrims(), fill = false)

        // Scroll only what would be off-screen: the TV default pivots focus to a third of
        // the way down, which pushed the logo off the top when the page opened.
        // With the overscan's margin: a source at the foot of the list is not flush with the screen's edge.
        CompositionLocalProvider(LocalBringIntoViewSpec provides rememberMinimalScroll(Safe.y)) {
        // The page moves a section at a time, as Netflix's does: the header in full at the
        // top, or the season row and its episodes in full. A free scroll left both cut in
        // half after going down to the episodes and back up.
        val hasEpisodes = title.isSeries && seasons.isNotEmpty()
        // Under the buttons, one row of tabs and one section at a time, as the big streaming apps
        // lay a title out: what to play first, then the franchise, the cast and what's like it.
        // Stacked down the page, the sources were below three rails and a new viewer never got there.
        val tabs = listOfNotNull(
            if (title.isSeries) Section.EPISODES else Section.SOURCES,
            Section.FRANCHISE.takeIf { inOrder != null },
            Section.CAST.takeIf { people.isNotEmpty() },
            Section.SIMILAR.takeIf { similar.isNotEmpty() },
            Section.REVIEWS.takeIf { reviews.isNotEmpty() },
            (if (title.isSeries) Section.NETWORK else Section.STUDIOS).takeIf { studios.isNotEmpty() },
        )
        val current = tabs.firstOrNull { it.name == section } ?: tabs.first()
        val playing = current == Section.EPISODES || current == Section.SOURCES
        val listed = if (playing) shown.ordered(sorted).take(if (allSources) MAX_SOURCES else FIRST_SOURCES) else emptyList()
        val hidden = if (playing) minOf(shown.size, MAX_SOURCES) - listed.size else 0
        val tabsAt = 1
        val sourcesAt = tabsAt + 1 + (if (hasEpisodes && current == Section.EPISODES) 1 else 0)
        val topPad = with(LocalDensity.current) { (Safe.y + 72.dp).roundToPx() }
        // "Show all" goes as the rest come in: the remote goes on to the first of them.
        LaunchedEffect(allSources) {
            if (!allSources) return@LaunchedEffect
            for (attempt in 1..10) {
                if (nextSource.take()) break
                kotlinx.coroutines.delay(50)
            }
        }
        LaunchedEffect(toSources, shown.isNotEmpty()) {
            if (!toSources || shown.isEmpty()) return@LaunchedEffect
            list.scrollToItem(sourcesAt, topPad)
            // The first source is composed a frame or two after the scroll.
            for (attempt in 1..10) {
                if (firstSource.take()) break
                kotlinx.coroutines.delay(50)
            }
            toSources = false
        }
        fun pin(index: Int) {
            // Past the list's top padding (the room above the logo), or the section above
            // would still show its last lines over this one.
            val to = if (index == 0) 0 else topPad
            scope.launch {
                val row = list.layoutInfo.visibleItemsInfo.firstOrNull { it.index == index } ?: return@launch list.animateScrollToItem(index, to)
                // To where scrollToItem(index, to) would leave it: an offset of -to, in the list's own terms.
                val by = (row.offset + to).toFloat()
                if (kotlin.math.abs(by) < 1f) return@launch
                // Above the focused card's own bring-into-view, which asks for a small scroll a moment later: at the
                // same priority that one cancelled this part-way, the page stopping half-way down and nudged back —
                // the flicker going down from a season to its episodes, the cards left at the screen's foot.
                list.scroll(androidx.compose.foundation.MutatePriority.UserInput) {
                    var gone = 0f
                    androidx.compose.animation.core.animate(0f, by) { v, _ -> gone += scrollBy(v - gone) }
                }
            }
        }
        // Room below the last section, so any section can snap to the top of the screen.
        LazyColumn(state = list, contentPadding = PaddingValues(top = Safe.y + 72.dp, bottom = 420.dp), modifier = Modifier.fillMaxSize()) {
            item(key = "head") {
                Column(Modifier.onFocusEnter { pin(0) }) {
                    Column(Modifier.padding(start = Safe.x + 12.dp, end = Safe.x).widthIn(max = 600.dp)) {
                        MarkAndStudio(title, studios, Modifier, maxWidth = 440.dp, maxHeight = 110.dp, Type.hero, apart = 12.dp) { s ->
                            // Straight on the page, as on the phone: the ring shows where the remote is.
                            Focusable({ onStudio(s) }, Modifier.widthIn(max = 132.dp).height(61.dp), RoundedCornerShape(10.dp), 1.08f) {
                                StudioPlate(s, Modifier.fillMaxHeight().padding(horizontal = 12.dp), Modifier.height(38.dp), bare = true)
                            }
                        }
                        // With MDBList connected, every site's score on a line of its own, as on the phone.
                        val (mdblist, sites) = rememberSiteRatings(title)
                        if (mdblist && (title.rating != null || sites.isNotEmpty())) androidx.compose.foundation.layout.FlowRow(
                            Modifier.padding(top = 16.dp), horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp),
                        ) {
                            title.rating?.let { ScoreChip { ImdbBadge(it) } }
                            sites.forEach { ScoreChip { SiteScore(it) } }
                        }
                        Facts(title.copy(rating = title.rating.takeUnless { mdblist }), Modifier.padding(top = if (mdblist) 10.dp else 16.dp))
                        if (title.isAnime) AniListLine(title.imdb, if (title.isSeries) season else null)
                        val finished = history.filter { it.imdb == title.imdb && it.ratio >= WATCHED_AT }.maxOfOrNull { it.at }
                        val seen = !title.isSeries && (finished != null || title.imdb in stremio.films)
                        if (seen || certificate != null) Row(Modifier.padding(top = 12.dp), horizontalArrangement = Arrangement.spacedBy(10.dp), verticalAlignment = Alignment.CenterVertically) {
                            certificate?.let { CertificateBadge(it) }
                            if (seen) WatchedBadge(finished)
                        }
                        (plotHere ?: title.plot)?.let { Text(it, Modifier.padding(top = 12.dp), style = Type.body.copy(color = Ink.text.copy(alpha = 0.82f)), maxLines = if (noSources) 2 else if (mdblist || title.isAnime) 3 else 4, overflow = TextOverflow.Ellipsis) }
                        if (noSources) {
                            // In the place of the people, or the buttons under it were off the screen.
                            Text("No sources added yet", Modifier.padding(top = 16.dp), style = Type.label.copy(fontWeight = FontWeight.SemiBold))
                            Text(
                                // Names no addon, and points to none: which one is the viewer's own choice.
                                "Watchly is only a player and comes with no sources. Check the internet for a streaming addon you trust, then add its link here. Only watch what you have the right to watch.",
                                Modifier.padding(top = 4.dp), style = Type.meta.copy(color = Ink.muted),
                            )
                        } else {
                            if (title.cast.isNotEmpty()) People("Starring", title.cast.take(4).joinToString(", "))
                            if (title.directors.isNotEmpty()) Crew(if (title.isSeries) "Creators" else "Director", title.directors.take(2), tmdb?.directors.orEmpty(), onPerson.takeUnless { Kids.on })
                            title.awards?.let { People("Awards", it) }
                        }
                    }
                    // Back up from the seasons or the cast: the button the remote left, or Play — not whichever sits above.
                    Row(
                        // With a resume there are six buttons, which all in words ran off the screen: past Play they are icons that
                        // open as the remote comes to them. It still scrolls, for a long Play in a longer language.
                        // Safe.y of the lead is inside the scroll: the page's scroll keeps that much by the focused
                        // button, so back on Play the row is back in line with the text.
                        Modifier.padding(start = Safe.x + 12.dp - Safe.y, top = 24.dp).focusRow(play)
                            .horizontalScroll(rememberScrollState()).padding(start = Safe.y, end = Safe.x),
                        horizontalArrangement = Arrangement.spacedBy(14.dp),
                    ) {
                        if (!title.isSeries) {
                            // Not looked yet is still looking: or the button showed grey for the page's first frame.
                            val looking = busy || hits == null
                            val none = shown.isEmpty() && !looking
                            // Never disabled: a disabled view cannot hold focus, and the remote would open elsewhere.
                            TvButton(
                                // Left part-way here or on Stremio: Resume — the release picked starts at that spot.
                                label = when {
                                    shown.isNotEmpty() -> resumeLabel(title.imdb, history, stremio) ?: "Play"
                                    looking -> "Finding sources…"
                                    else -> "No sources"
                                },
                                onClick = { shown.firstOrNull()?.let { watch.stream(it, title) } ?: watch.notes.tryEmit(if (looking) "Still finding sources…" else noneFound(title.title)) },
                                icon = L.drawable.lucide_ic_play,
                                primary = !none,
                                faint = none,
                                requester = play,
                            )
                            // Part-way, here or on another device: from the start instead.
                            if (shown.isNotEmpty() && resumeLabel(title.imdb, history, stremio) != null) TvButton(
                                label = "Start over",
                                onClick = { watch.streamFromTop(shown.first(), title) },
                                icon = L.drawable.lucide_ic_rotate_ccw,
                                small = true,
                            )
                        } else if (upNext != null) {
                            val picked = episode?.id == upNext.id
                            val none = shown.isEmpty() && !(busy && picked) && (noSources || earlyNone == upNext.id || picked && hits != null)
                            TvButton(
                                label = if (busy && picked && shown.isEmpty()) "Finding sources…"
                                    else if (none) "No sources"
                                    else {
                                        val which = if (through) "episode ${numbered[upNext.id] ?: upNext.episode}" else "S${upNext.season}:E${upNext.episode}"
                                        resumeLabel(title.imdb, history, stremio, Ep(upNext.season, upNext.episode), title.episodes)
                                            ?.let { "Resume $which" + it.removePrefix("Resume") } ?: "Play $which"
                                    },
                                onClick = { playEpisode(upNext) }, // Grey, it looks once more, and says so if there are still none.
                                icon = L.drawable.lucide_ic_play,
                                primary = !none,
                                faint = none,
                                requester = play,
                            )
                            if (resumeLabel(title.imdb, history, stremio, Ep(upNext.season, upNext.episode), title.episodes) != null) TvButton(
                                label = "Start over",
                                onClick = { playEpisode(upNext, fromTop = true) },
                                icon = L.drawable.lucide_ic_rotate_ccw,
                                small = true,
                            )
                        }
                        if (noSources) TvButton("Add an addon", onAddons, icon = L.drawable.lucide_ic_puzzle, primary = true)
                        TvButton(
                            label = if (inList) "In My List" else "My List",
                            onClick = { SavedStore.toggle(title) },
                            icon = if (inList) L.drawable.lucide_ic_check else L.drawable.lucide_ic_plus,
                            requester = if (title.isSeries && upNext == null) play else null,
                            small = true,
                        )
                        TvButton(if (liked) "Liked" else "Like", { SavedStore.toggle(title, "favorite") }, icon = L.drawable.lucide_ic_heart, small = true, lit = liked)
                        (title.trailer ?: tmdb?.trailer)?.let { id -> TvButton("Trailer", { trailer = id }, icon = L.drawable.lucide_ic_film, small = true) }
                        // Ticked: watched here and on every account; unticked: off them all. A series' is the episode Play is on.
                        val markEp = if (title.isSeries) upNext?.let { Ep(it.season, it.episode) } else null
                        if (!title.isSeries || markEp != null) {
                            val done = if (markEp == null) title.imdb in com.torrentviewer.core.watchedFilms(history, stremio) else com.torrentviewer.core.isWatched(progress[markEp] ?: 0.0)
                            TvButton(
                                label = when {
                                    done -> "Watched"
                                    markEp == null || upNext == null -> "Mark watched"
                                    else -> "Mark ${if (through) "episode ${numbered[upNext.id] ?: upNext.episode}" else "S${upNext.season}:E${upNext.episode}"} watched"
                                },
                                onClick = { com.torrentviewer.core.Marks.set(title, markEp, !done) },
                                icon = L.drawable.lucide_ic_circle_check,
                                small = true,
                                lit = done,
                            )
                        }
                        TvButton(
                            label = "Language: " + if (lang.isEmpty()) "Any" else langName(lang),
                            onClick = { pickingLang = true },
                            icon = L.drawable.lucide_ic_languages,
                            small = true,
                            lit = lang.isNotEmpty(),
                        )
                    }
                }
            }

            item(key = "tabs") {
                // Up from a section, or down from Play: the tab on show. Moving along the row changes it.
                val lead = remember { FocusRequester() }
                Row(
                    // Not pinned on the way in: from Play the row is one step down, and sliding the whole
                    // section to the top for it threw the page about. A rail or the episodes pin it, and
                    // then the row is at the very top of the screen: Safe.y keeps it clear of the overscan.
                    Modifier.padding(start = Safe.x - 4.dp, end = Safe.x, top = Safe.y).focusRow(lead),
                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    tabs.forEach { tab -> SectionTab(tab.label, tab == current, lead.takeIf { tab == current }) { section = tab.name } }
                }
            }

            if (hasEpisodes && current == Section.EPISODES) {
                // Seasons and episodes are one section, so both are on screen together.
                item(key = "episodes") {
                    Column(Modifier.onFocusEnter { pin(tabsAt) }.padding(top = 14.dp)) {
                        // Up from an episode, or down from Play, is the season on show — not the chip that
                        // happens to sit over the card, which is how the remote came to read "Season 6" under
                        // Season 2's episodes. The row opens at that season too: a resume in season 15 used to
                        // open on Season 1.
                        val seasonLead = remember { FocusRequester() }
                        val seasonAt = (if (through) block else seasons.indexOf(season)).coerceAtLeast(0)
                        val seasonRow = rememberLazyListState(seasonAt)
                        // The season is settled a moment after the page opens; its chip has to be in the row to be landed on.
                        LaunchedEffect(seasonAt) { if (seasonRow.layoutInfo.visibleItemsInfo.none { it.index == seasonAt }) seasonRow.scrollToItem(seasonAt) }
                        LazyRow(Modifier.focusRestorer(seasonLead), state = seasonRow, contentPadding = PaddingValues(start = Safe.x + 12.dp, end = Safe.x), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                            // Retire whatever search is out: it belongs to the season being left.
                            fun leave() {
                                ticket++
                                busy = false
                                hits = null
                                episode = null
                                // Else the next look at the list picked it again, over the season now on show.
                                episodeId = null
                            }
                            if (through) items(blocks.indices.toList()) { b ->
                                Chip("${numbered[blocks[b].first().id]}–${numbered[blocks[b].last().id]}", b == block, onClick = { block = b; leave() }, requester = seasonLead.takeIf { b == seasonAt })
                            } else itemsIndexed(seasons) { i, s ->
                                Chip(seasonName(s), s == season, onClick = { season = s; leave() }, requester = seasonLead.takeIf { i == seasonAt })
                            }
                            // The season on show, out episodes as one: ticked, they are watched everywhere; unticked, off everywhere.
                            if (!through) season?.let { s ->
                                item(key = "season-watched") {
                                    val out = remember(title.episodes, s) { com.torrentviewer.core.Marks.outIn(title, s) }
                                    val done = out.isNotEmpty() && out.all { com.torrentviewer.core.isWatched(progress[it] ?: 0.0) }
                                    if (out.isNotEmpty()) Chip(if (done) "Season $s watched" else "Mark season $s watched", done, onClick = { bulk = Triple(if (done) "Unmark season $s?" else "Mark season $s watched?", out, !done) })
                                }
                            }
                            item(key = "series-watched") {
                                val out = remember(title.episodes) { com.torrentviewer.core.Marks.outIn(title, null) }
                                val done = out.isNotEmpty() && out.all { com.torrentviewer.core.isWatched(progress[it] ?: 0.0) }
                                if (out.isNotEmpty()) Chip(if (done) "Series watched" else "Mark series watched", done, onClick = { bulk = Triple(if (done) "Unmark all of ${title.title}?" else "Mark all of ${title.title} watched?", out, !done) })
                            }
                        }
                        key(season, block) {
                            val fallback = remember { FocusRequester() }
                            // Open, and landed on, at the episode Play is for: thirty in, the row still began at the first.
                            val current = episodes.indexOfFirst { it.id == upNext?.id }.coerceAtLeast(0)
                            val row = rememberLazyListState(current)
                            LaunchedEffect(current) { if (row.layoutInfo.visibleItemsInfo.none { it.index == current }) row.scrollToItem(current) }
                            LazyRow(
                                Modifier.padding(top = 18.dp).focusRestorer(fallback),
                                state = row,
                                contentPadding = PaddingValues(start = Safe.x + 12.dp, end = Safe.x),
                                horizontalArrangement = Arrangement.spacedBy(16.dp),
                            ) {
                                itemsIndexed(episodes, key = { _, e -> e.id }) { i, ep ->
                                    EpisodeCard(
                                        ep,
                                        number = numbered[ep.id] ?: ep.episode,
                                        fallback = stills[ep.episode].takeIf { ep.season == season } ?: title.wide,
                                        selected = episode?.id == ep.id,
                                        busy = busy && episode?.id == ep.id,
                                        seen = progress[Ep(ep.season, ep.episode)] ?: 0.0,
                                        words = words[ep.episode].takeIf { ep.season == season },
                                        hideUnseen = prefs.hideSpoilers,
                                        requester = if (i == current) fallback else null,
                                        // Focus goes on to the sources as they land.
                                        onClick = {
                                            findSources(ep)
                                            toSources = true
                                        },
                                    )
                                }
                            }
                        }
                    }
                }
            }

            // A film's sources sit under the tabs; an episode's, under the episodes, with their own heading.
            val underEpisodes = hasEpisodes && current == Section.EPISODES
            // An episode's sources take the screen, as the episodes above them did. A film's are a list
            // straight under the tabs: the page moves a row at a time with the remote, no further.
            val pinSources = if (underEpisodes) Modifier.onFocusEnter { pin(sourcesAt) } else Modifier
            // Said by the buttons already when there is nothing to ask.
            if (playing && !noSources) item(key = "sources-head") {
                Column(pinSources.padding(start = Safe.x + 12.dp, end = Safe.x, top = if (underEpisodes) 26.dp else 14.dp)) {
                    if (title.isSeries) episode?.let {
                        Text("Sources for S${it.season}:E${it.episode}", Modifier.padding(bottom = 4.dp), style = Type.title.copy(fontWeight = FontWeight.Bold))
                    }
                    // For whoever is here the first time: what this list is, and that Play already chose.
                    if (!title.isSeries || episode != null) Text(
                        "Play starts the best one. Or pick a version here — size, quality, language.",
                        Modifier.padding(bottom = 12.dp),
                        style = Type.meta.copy(color = Ink.faint),
                    )
                    if (qualities.size > 1) {
                        // Up from the releases, which are as wide as the page: the quality on show.
                        Options(listOf<String?>(null) + qualities, quality, { it ?: "All" }, Modifier.padding(bottom = 14.dp)) { quality = it }
                    }
                    if (addons.size > 1) {
                        // Which addon a source came from, to list one addon's alone.
                        Options(listOf<String?>(null) + addons, addon, { it ?: "All addons" }, Modifier.padding(bottom = 14.dp)) { addon = it }
                    }
                    if (shown.size > 1) Chip(sorted.label, sorted != HitOrder.BEST, { pickingOrder = true }, Modifier.padding(bottom = 14.dp), icon = L.drawable.lucide_ic_arrow_up_down)
                    when {
                        busy && shown.isEmpty() -> Row(verticalAlignment = Alignment.CenterVertically) {
                            Spinner(size = 28.dp)
                            Text("   Asking your addons…", style = Type.body)
                        }
                        busy -> Note("${shown.size} so far · finding more…", Modifier.padding(bottom = 10.dp))
                        hits?.isEmpty() == true -> Note(
                            when {
                                !Addons.hasStreams -> Addons.NONE_YET
                                com.torrentviewer.core.filtersHidAll -> com.torrentviewer.core.noSourcesFor(title.title)
                                lang.isNotEmpty() -> "Nothing found in ${langName(lang)}. Change the language and try again."
                                else -> "Nothing found. Try another episode, or add another addon under Settings → Addons."
                            },
                        )
                        hits == null && title.isSeries -> Note(if (looked && seasons.isEmpty()) "No episodes found for this series." else "Choose an episode to see what is available.")
                    }
                }
            }
            itemsIndexed(listed, key = { _, it -> "src-" + it.id }) { i, hit ->
                // Arriving from above, the list starts at its heading rather than half in view.
                Source(
                    hit,
                    (if (i == 0) pinSources else Modifier).padding(start = Safe.x + 12.dp, end = Safe.x, bottom = 8.dp),
                    runtimeSeconds(title.runtime),
                    when (i) { 0 -> firstSource; FIRST_SOURCES -> nextSource; else -> null },
                ) {
                    watch.stream(hit, title, episode?.let { episodeTag(it.season, it.episode) }, episode)
                }
            }
            if (hidden > 0) item(key = "sources-more") {
                TvButton(
                    label = "Show all ${listed.size + hidden} sources",
                    onClick = { allSources = true },
                    modifier = Modifier.padding(start = Safe.x + 12.dp, top = 6.dp),
                    icon = L.drawable.lucide_ic_chevron_down,
                )
            }

            // The other tabs: one rail each, under the tab that names it.
            val order = inOrder
            if (current == Section.FRANCHISE && order != null) item(key = "franchise") {
                val here = remember { FocusRequester() }
                FranchiseRail(order, title.imdb, { leftFrom = "franchise"; onOrder(order) }, { leftFrom = "franchise"; onOpen(it) }, Modifier.focusRequester(here).onFocusEnter { pin(tabsAt) }.padding(top = 16.dp))
                if (backTo == "franchise") here.claim()
            }
            if (current == Section.CAST) item(key = "cast") {
                val here = remember { FocusRequester() }
                PeopleRail(people, onPerson.takeUnless { Kids.on }?.let { open -> { p: CastMember -> leftFrom = "cast"; open(p) } }, Modifier.focusRequester(here).onFocusEnter { pin(tabsAt) }.padding(top = 16.dp), heading = false)
                if (backTo == "cast") here.claim()
            }
            if (current == Section.SIMILAR) item(key = "similar") {
                val here = remember { FocusRequester() }
                SimilarRail(similar, { leftFrom = "similar"; onOpen(it) }, Modifier.focusRequester(here).onFocusEnter { pin(tabsAt) }.padding(top = 16.dp), heading = false)
                if (backTo == "similar") here.claim()
            }
            if (current == Section.REVIEWS) item(key = "reviews") {
                ReviewRail(reviews, Modifier.onFocusEnter { pin(tabsAt) }.padding(top = 16.dp))
            }
            if (current == Section.STUDIOS || current == Section.NETWORK) item(key = "studios") {
                val here = remember { FocusRequester() }
                StudioRail(null, studios, { leftFrom = "studios"; onStudio(it) }, Modifier.focusRequester(here).onFocusEnter { pin(tabsAt) }.padding(top = 16.dp))
                if (backTo == "studios") here.claim()
            }
        }
        }

        }

        trailer?.let { TrailerDialog(it, { note -> watch.notes.tryEmit(note) }) { trailer = null } }

        bulk?.let { (question, eps, on) ->
            Sheet(
                haze = pageHaze,
                title = question,
                options = listOf(
                    Option(true, if (on) "Mark ${eps.size} episodes watched" else "Unmark ${eps.size} episodes", "Stremio, Nuvio, AniList, Simkl and MDBList too"),
                    Option(false, "Cancel"),
                ),
                selected = null,
                onPick = { yes ->
                    bulk = null
                    if (yes) {
                        com.torrentviewer.core.Marks.setAll(title, eps, on)
                        watch.notes.tryEmit(if (on) "${eps.size} episodes marked watched" else "${eps.size} episodes unmarked")
                    }
                },
                onDismiss = { bulk = null },
            )
        }

        if (pickingOrder) Sheet("Sort sources", HitOrder.entries.map { Option(it, it.label) }, sorted, { sorted = it; pickingOrder = false }, { pickingOrder = false }, haze = pageHaze)

        if (pickingLang) {
            Sheet(
                haze = pageHaze,
                title = "Release language",
                options = listOf(Option("", "Any language")) + LANGS.map { Option(it.code, it.name) },
                selected = lang,
                onPick = {
                    pickingLang = false
                    lang = it
                    // A film looks again by itself; a series, for the episode on show.
                    if (title.isSeries) episode?.let(::findSources)
                },
                onDismiss = { pickingLang = false },
            )
        }
    }
}

/**
 * One tab of a title's sections. Landing on it shows its section, as tabs do on a television: there
 * is nothing to press. The one on show keeps an underline once the remote has gone down into it.
 */
@Composable
private fun SectionTab(label: String, on: Boolean, requester: FocusRequester?, onShow: () -> Unit) {
    Focusable(onShow, Modifier, RoundedCornerShape(8.dp), 1.04f, ring = false, requester = requester, onFocus = onShow) { focused ->
        Column(
            Modifier.background(if (focused) Color.White else Color.Transparent).padding(start = 16.dp, end = 16.dp, top = 9.dp, bottom = 6.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            Text(
                label,
                style = Type.label.copy(color = if (focused) Color.Black else if (on) Ink.text else Ink.muted, fontWeight = if (on || focused) FontWeight.Bold else FontWeight.Medium),
                maxLines = 1,
            )
            Box(Modifier.padding(top = 5.dp).width(26.dp).height(3.dp).background(if (on && !focused) Ink.accent else Color.Transparent, RoundedCornerShape(2.dp)))
        }
    }
}

/** An anime's AniList line: its score, studio, when the next episode airs, and how far along the viewer's list is. Nothing while it loads or isn't known there. */
@Composable
private fun AniListLine(imdb: String, season: Int?) {
    val info by produceState<AniList.Info?>(null, imdb, season) { value = runCatching { AniList.info(imdb, season) }.getOrNull() }
    val connected by AniList.connected.collectAsState()
    val i = info ?: return
    Row(Modifier.padding(top = 10.dp), verticalAlignment = Alignment.CenterVertically) {
        Artwork(
            "https://www.google.com/s2/favicons?sz=64&domain=${AniList.SITE}", AniList.NAME,
            Modifier.width(18.dp).height(18.dp), scale = androidx.compose.ui.layout.ContentScale.Fit, fill = false,
        )
        Text("  " + listOfNotNull(i.facts(), if (connected) i.onList() else null).joinToString("  ·  "), style = Type.meta.copy(color = Ink.text.copy(alpha = 0.82f)), maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

@Composable
private fun People(label: String, value: String) {
    Row(Modifier.padding(top = 8.dp)) {
        Text("$label: ", style = Type.meta.copy(color = Ink.faint))
        Text(value, style = Type.meta.copy(color = Ink.muted), maxLines = 2, overflow = TextOverflow.Ellipsis)
    }
}

/** "Director: A, B", each name opening their page once TMDB has told us who they are; the remote can land on it. Long names wrap. */
@OptIn(androidx.compose.foundation.layout.ExperimentalLayoutApi::class)
@Composable
private fun Crew(label: String, names: List<String>, known: List<CastMember>, onPerson: ((CastMember) -> Unit)?) {
    androidx.compose.foundation.layout.FlowRow(Modifier.padding(top = 8.dp)) {
        Text("$label: ", Modifier.padding(vertical = 3.dp), style = Type.meta.copy(color = Ink.faint))
        names.forEachIndexed { i, name ->
            if (i > 0) Text(", ", Modifier.padding(vertical = 3.dp), style = Type.meta.copy(color = Ink.faint))
            val person = known.firstOrNull { sameName(it.name, name) }
            if (person != null && onPerson != null)
                Focusable({ onPerson(person) }, Modifier, RoundedCornerShape(6.dp), 1.06f) {
                    Text(name, Modifier.padding(horizontal = 6.dp, vertical = 3.dp), style = Type.meta.copy(color = Ink.text, textDecoration = androidx.compose.ui.text.style.TextDecoration.Underline))
                }
            else Text(name, Modifier.padding(vertical = 3.dp), style = Type.meta.copy(color = Ink.muted))
        }
    }
}

/** Netflix's episode tile: the still, a number and name, and the synopsis under it. */
@Composable
private fun EpisodeCard(
    ep: Episode, number: Int, fallback: String?, selected: Boolean, busy: Boolean, seen: Double,
    /** Its name and story in the app's language, where there are any. */
    words: Pair<String?, String?>?,
    /** One not begun yet keeps its picture, name and story to itself. */
    hideUnseen: Boolean,
    requester: FocusRequester?, onClick: () -> Unit,
) {
    val hidden = hideUnseen && seen < STARTED
    val name = words?.first ?: ep.name
    Column(Modifier.width(240.dp)) {
        Focusable(
            onClick,
            Modifier.fillMaxWidth().aspectRatio(16f / 9f),
            RoundedCornerShape(8.dp),
            1.07f,
            requester = requester,
        ) {
            SpoilerArt(ep.thumbnail ?: fallback, name, fallback, hidden)
            if (busy) Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.5f)), contentAlignment = Alignment.Center) { Spinner(size = 30.dp) }
            if (selected && !busy) Box(Modifier.align(Alignment.BottomStart).fillMaxWidth().height(4.dp).background(Ink.accent))
            // How far it got, as on Continue watching; watched through, the bar runs green end to end.
            else if (seen >= WATCHED_AT) Box(Modifier.align(Alignment.BottomStart).fillMaxWidth().height(4.dp).background(Ink.good))
            else if (seen > 0.02) Box(Modifier.align(Alignment.BottomStart).fillMaxWidth().height(4.dp).background(Color.White.copy(alpha = 0.3f))) {
                Box(Modifier.fillMaxWidth(seen.toFloat()).fillMaxHeight().background(Ink.accent))
            }
        }
        Row(Modifier.padding(top = 10.dp), verticalAlignment = Alignment.CenterVertically) {
            if (!hidden) {
                Text("$number", style = Type.title.copy(color = Ink.muted, fontWeight = FontWeight.Bold))
                Spacer(Modifier.width(10.dp))
            }
            Text(if (hidden) "Episode $number" else name, Modifier.weight(1f, fill = false), style = Type.label.copy(fontWeight = FontWeight.SemiBold), maxLines = 1, overflow = TextOverflow.Ellipsis)
            if (seen >= WATCHED_AT) Lc(L.drawable.lucide_ic_circle_check, Modifier.padding(start = 8.dp), tint = Ink.good, size = 18.dp)
        }
        (if (hidden) "Hidden until you watch it." else words?.second ?: ep.overview)?.let { Text(it, Modifier.padding(top = 4.dp), style = Type.meta.copy(color = Ink.faint), maxLines = 2, overflow = TextOverflow.Ellipsis) }
    }
}

/** Past this a release outruns most home connections — and a 100 Mb/s TV port outright. */
private const val HEAVY_MBPS = 40.0
private const val TOO_HEAVY_MBPS = 80.0

/**
 * One release: what it is, how big, and how well it will stream — in words, not a seed count.
 * With [runtimeSeconds], a release too big to stream as it plays says what it needs.
 */
@Composable
fun Source(hit: Hit, modifier: Modifier = Modifier, runtimeSeconds: Double = 0.0, requester: FocusRequester? = null, onClick: () -> Unit) {
    val grade = health(hit.seeders)
    // Cached on TorBox: it plays from TorBox's servers, so the swarm's health says nothing.
    val torbox by TorBox.key.collectAsState()
    val cached by TorBox.cached.collectAsState()
    LaunchedEffect(hit.id, torbox) { if (!hit.direct) TorBox.check(hit.id) }
    val instant = !hit.direct && torbox.isNotEmpty() && hit.id.lowercase() in cached
    // A pack's size is many episodes; only a single file's size over the runtime is a bitrate.
    val mbps = if (runtimeSeconds > 0 && hit.size > 0 && (hit.scope == Scope.EPISODE || hit.perFileSize)) hit.size * 8 / runtimeSeconds / 1_000_000 else 0.0
    val choppy = androidx.compose.runtime.remember(hit.release) { com.torrentviewer.core.Decoders.choppy(hit.release) }
    val tint = when (grade) {
        Health.FAST, Health.GOOD -> Ink.good
        Health.WEAK -> Ink.warn
        Health.DEAD -> Ink.danger
    }
    Focusable(onClick, modifier.fillMaxWidth().widthIn(max = 860.dp), RoundedCornerShape(8.dp), 1.015f, ring = false, requester = requester) { focused ->
        Row(
            Modifier.background(if (focused) Color.White else Ink.surface.copy(alpha = 0.92f)).fillMaxWidth().padding(horizontal = 18.dp, vertical = 12.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            hit.quality?.let {
                Text(
                    it,
                    Modifier.background(if (focused) Color.Black else Color.White.copy(alpha = 0.12f), RoundedCornerShape(4.dp)).padding(horizontal = 8.dp, vertical = 3.dp),
                    style = Type.overline.copy(color = Color.White, letterSpacing = 0.5.sp),
                )
                Spacer(Modifier.width(14.dp))
            }
            Column(Modifier.weight(1f)) {
                Text(hit.name, style = Type.label.copy(color = if (focused) Color.Black else Ink.text), maxLines = 1, overflow = TextOverflow.Ellipsis)
                Text(
                    // A film's scope is "Episode" only by default — it says nothing there.
                    listOfNotNull(
                        hit.scope.label.takeIf { hit.kind == "tv" || hit.scope != Scope.EPISODE },
                        bytes(hit.size).takeIf { hit.size > 0 },
                        "${hit.seeders} seeds".takeIf { !hit.direct && !hit.external },
                        // Only once a tracker has counted them: addons send seeds alone.
                        "${hit.leechers} peers".takeIf { hit.leechers > 0 },
                        hit.addon.ifEmpty { null },
                    ).joinToString("   ·   "),
                    style = Type.meta.copy(color = if (focused) Color.Black.copy(alpha = 0.6f) else Ink.faint),
                )
            }
            Spacer(Modifier.width(14.dp))
            Column(horizontalAlignment = Alignment.End) {
                Text(
                    when { hit.external -> "Opens app"; hit.direct -> "Direct"; instant -> "Instant"; else -> grade.label },
                    style = Type.meta.copy(color = if (focused) Color.Black else if (hit.external) Ink.muted else if (hit.direct || instant) Ink.good else tint, fontWeight = FontWeight.Bold),
                )
                if (instant) Text("TorBox", style = Type.meta.copy(color = if (focused) Color.Black.copy(alpha = 0.6f) else Ink.faint))
                if (mbps >= HEAVY_MBPS) {
                    Text(
                        "Needs ${mbps.toInt()} Mb/s",
                        style = Type.meta.copy(color = if (focused) Color.Black.copy(alpha = 0.7f) else if (mbps >= TOO_HEAVY_MBPS) Ink.danger else Ink.warn),
                    )
                }
                // Video this TV can only decode in software (no hardware AV1, or past its size): it drops frames.
                choppy?.let { Text("Choppy here ($it)", style = Type.meta.copy(color = if (focused) Color.Black.copy(alpha = 0.7f) else Ink.danger)) }
            }
        }
    }
}

