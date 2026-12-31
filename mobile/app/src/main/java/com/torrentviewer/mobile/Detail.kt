package com.torrentviewer.mobile

import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.net.Uri
import androidx.compose.foundation.background
import androidx.compose.foundation.basicMarquee
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.animation.core.tween
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.foundation.layout.size
import com.torrentviewer.core.awardsOf
import com.torrentviewer.core.CertificateBadge
import com.torrentviewer.core.castPhoto
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.torrentviewer.core.Artwork
import com.torrentviewer.core.Ep
import com.torrentviewer.core.Episode
import com.torrentviewer.core.Facts
import com.torrentviewer.core.Health
import com.torrentviewer.core.Hit
import com.torrentviewer.core.History
import com.torrentviewer.core.latestPerTitle
import com.torrentviewer.core.Ink
import com.torrentviewer.core.LANGS
import com.torrentviewer.core.langName
import com.torrentviewer.core.grain
import com.torrentviewer.core.Lc
import com.torrentviewer.core.Meta
import com.torrentviewer.core.NewEpisodes
import com.torrentviewer.core.Note
import com.torrentviewer.core.OnHits
import com.torrentviewer.core.SavedStore
import com.torrentviewer.core.Scope
import com.torrentviewer.core.Spinner
import com.torrentviewer.core.Title
import com.torrentviewer.core.TorBox
import com.torrentviewer.core.Type
import com.torrentviewer.core.Watch
import com.torrentviewer.core.STARTED
import com.torrentviewer.core.SpoilerArt
import com.torrentviewer.core.bytes
import com.torrentviewer.core.episodeTag
import com.torrentviewer.core.episodeProgress
import com.torrentviewer.core.health
import com.torrentviewer.core.heroScrims
import com.torrentviewer.core.quickest
import com.torrentviewer.core.reviewLinks
import com.torrentviewer.core.runtimeSeconds
import com.torrentviewer.core.searchEpisode
import com.torrentviewer.core.absoluteNumbers
import com.torrentviewer.core.continueEpisode
import com.torrentviewer.core.parseEpisode
import com.torrentviewer.core.seasonsIn
import com.torrentviewer.core.searchStreams
import com.torrentviewer.core.Addons
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.launch
import com.composables.icons.lucide.R as L
import androidx.compose.ui.layout.layout
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.draw.blur
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.graphics.BlendMode
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.CompositingStrategy
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.lifecycle.repeatOnLifecycle
import coil3.request.allowHardware
import dev.chrisbanes.haze.hazeEffect
import dev.chrisbanes.haze.hazeSource

/** How far below the bar its frost reaches as it thins out: just past it, so it reads as the bar's edge. */
private val FROST_TAIL = 6.dp

/** The exact strings quality() returns, best first. */
private val QUALITY_ORDER = listOf("4K", "1080p", "720p", "CAM")

/** Episodes listed before "Show all". */
private const val FIRST_EPISODES = 10

/** Past this the list is noise; the best are at the top. */
private const val MAX_SOURCES = 60

fun openUrl(context: Context, url: String) {
    try {
        context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url)).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
    } catch (_: ActivityNotFoundException) {
    }
}

/**
 * One title: the TV's page on a phone. Upright, the backdrop heads the page with the logo
 * on it; turned, it sits behind on the right and the words run down the left, as on the TV.
 */
@OptIn(androidx.compose.foundation.layout.ExperimentalLayoutApi::class)
@Composable
fun DetailScreen(initial: Title, watch: Watch, onOrder: (com.torrentviewer.core.WatchOrder) -> Unit, onOpen: (Title) -> Unit, onPerson: (com.torrentviewer.core.CastMember) -> Unit, onStudio: (com.torrentviewer.core.Studio) -> Unit, onAddons: () -> Unit, onBack: () -> Unit, startSeason: Int? = null) {
    val scope = rememberCoroutineScope()
    val context = LocalContext.current
    var title by remember(initial.imdb) { mutableStateOf(initial) }
    LaunchedEffect(initial.imdb) { Meta.title(initial.imdb, initial.kind) { title = it }?.let { title = it } }
    // Rating, cast and what's like it. Without a key or a connection the page is as it was.
    val tmdb by produceState<com.torrentviewer.core.TmdbTitle?>(null, initial.imdb) {
        value = com.torrentviewer.core.Tmdb.title(initial.imdb, initial.kind) { value = it } ?: value
    }
    val certificate = tmdb?.certificate
    if (com.torrentviewer.core.Kids.on && com.torrentviewer.core.tooOldForKids(certificate)) {
        TooOldForKids(title, certificate.orEmpty(), onBack)
        return
    }
    val saved by SavedStore.items.collectAsState()
    val history by History.items.collectAsState()
    // On this phone's list or in the Stremio or Nuvio library: ticked, and the tick takes it off everywhere.
    val accounts by com.torrentviewer.core.Synced.collectAsState(com.torrentviewer.core.syncedNow())
    val inList = com.torrentviewer.core.inMyList(title.imdb, saved, accounts)
    val liked = saved.any { it.imdb == title.imdb && it.list == "favorite" }

    val seasons = remember(title.episodes) { title.episodes.map { it.season }.filter { it > 0 }.distinct().sorted() }
    /** Where this series was left: the episode after the last one finished, or the one stopped part-way. */
    // What Stremio has seen counts too: after a reinstall, this phone's own history is empty.
    // And what Simkl and MDBList have seen, from any app that tells them.
    val stremio by com.torrentviewer.core.WatchedEverywhere.collectAsState(com.torrentviewer.core.Stremio.library.value)
    val continueAt = remember(history, title.episodes, stremio) { continueEpisode(title, history, stremio) }
    // Opened from a new-episode notification: that season, rather than where the viewer was.
    var season by rememberSaveable(title.imdb) { mutableStateOf(startSeason) }
    // Not while the episode list is still loading: that would throw away the season being come back to.
    LaunchedEffect(seasons) {
        if (seasons.isNotEmpty() && (season == null || season !in seasons)) season = continueAt?.season?.takeIf { it in seasons } ?: seasons.first()
    }
    val episodes = title.episodes.filter { it.season == season }
    // TMDB's stills for the season, where Cinemeta's (metahub's) are missing: a row tries its own first.
    val stills by produceState(emptyMap<Int, String>(), title.imdb, season) {
        value = season?.takeIf { title.isSeries }?.let { com.torrentviewer.core.Tmdb.stills(title.imdb, it) { kept -> value = kept } }.orEmpty()
    }
    val prefs by com.torrentviewer.core.SettingsStore.value.collectAsState()
    // The story and the episodes in the app's language, where TMDB has them; until then, and without, as they came.
    val plotHere by produceState<String?>(null, title.imdb, prefs.localDetails) {
        value = if (prefs.localDetails) com.torrentviewer.core.Tmdb.plot(title.imdb, title.kind) else null
    }
    val words by produceState(emptyMap<Int, Pair<String?, String?>>(), title.imdb, season, prefs.localDetails) {
        // The last season's go first: they would stand under this one's numbers while it loads.
        value = emptyMap()
        value = season?.takeIf { title.isSeries && prefs.localDetails }?.let { com.torrentviewer.core.Tmdb.episodeWords(title.imdb, it) }.orEmpty()
    }
    // Long-running anime: every episode by its number through the show, a hundred at a time.
    val through = title.numberedThrough
    val numbered = remember(title.episodes) {
        if (!through) emptyList() else absoluteNumbers(title.episodes).toList()
    }
    val blocks = remember(numbered) { numbered.chunked(100) }
    var block by rememberSaveable(title.imdb) { mutableStateOf(0) }
    // Opens on the hundred the series was left in.
    LaunchedEffect(blocks) {
        if (block == 0) continueAt?.let { c -> blocks.indexOfFirst { b -> b.any { it.first.id == c.id } }.takeIf { it > 0 }?.let { block = it } }
    }
    var numberQuery by rememberSaveable(title.imdb) { mutableStateOf("") }
    val progress = remember(history, title.imdb, stremio, title.episodes) { episodeProgress(history, title.imdb, stremio, title.episodes) }

    var episode by remember(title.imdb) { mutableStateOf<Episode?>(null) }
    // Back from the player: the episode that was picked, once the list is in.
    var episodeId by rememberSaveable(title.imdb) { mutableStateOf<String?>(null) }
    var hits by remember(title.imdb) { mutableStateOf<List<Hit>?>(null) }
    var busy by remember(title.imdb) { mutableStateOf(false) }
    var quality by remember(title.imdb) { mutableStateOf<String?>(null) }
    /** The addon picked to list sources from; null is every addon. */
    var addon by remember(title.imdb) { mutableStateOf<String?>(null) }
    /** Which request the visible sources belong to; answers arrive out of order. */
    var ticket by remember { mutableIntStateOf(0) }
    val shown = hits.orEmpty().filter { (quality == null || it.quality == quality) && (addon == null || it.addon == addon) }
    // Read as state: an account's addons can arrive while the page is open.
    val addons by Addons.list.collectAsState()
    /** Nothing on this phone to ask for sources: the page says how to add some. Not to a kids profile, which can't. */
    val noSources = remember(addons, hits) { !Addons.hasStreams } && shown.isEmpty() && !com.torrentviewer.core.Kids.on
    var sheet by remember { mutableStateOf(false) }
    /** Download on a film or an episode: its releases, to pick one from. */
    var downloadSheet by remember { mutableStateOf(false) }
    var reviews by remember { mutableStateOf(false) }
    /** The YouTube id of the trailer playing over the page. */
    var trailer by remember { mutableStateOf<String?>(null) }
    /** The releases' language, by its code; empty is any language. */
    var lang by rememberSaveable(title.imdb) { mutableStateOf("") }
    fun searchLang() = LANGS.find { it.code == lang }
    var pickingLang by remember { mutableStateOf(false) }
    /** How the sources are listed: kept from title to title, as a preference. */
    var order by rememberSaveable { mutableStateOf(HitOrder.BEST) }
    var pickingOrder by remember { mutableStateOf(false) }
    var expanded by remember(title.imdb) { mutableStateOf(false) }
    var allEpisodes by rememberSaveable(title.imdb, season) { mutableStateOf(false) }
    /** "Download season" open: the season, and its packs (null while still looking). */
    var seasonPacks by remember(title.imdb) { mutableStateOf<Pair<Int, List<Hit>?>?>(null) }
    val list = rememberLazyListState()

    /** Where the series was left on this phone, by what was played here alone: a sync moves nobody off the episode picked. */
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
            blocks.indexOfFirst { b -> b.any { it.first.id == at.id } }.takeIf { it >= 0 }?.let { block = it }
        }
        if (episode == null) episode = title.episodes.find { it.id == episodeId }
        leftAt = playedTo
    }

    fun findSources(ep: Episode?): Deferred<List<Hit>> {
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

    /** Keep a release on the phone, in the Downloads tab. */
    fun keep(hit: Hit, ep: Episode?) {
        Downloads.add(downloadJob(hit, title, ep))
        watch.notes.tryEmit("Downloading ${ep?.let { "${title.title} · ${episodeTag(it.season, it.episode)}" } ?: title.title} — see Downloads")
    }

    /** Nothing found; with a language picked, that is the likely reason, so it says so. */
    fun noneFound(what: String) = when {
        !Addons.hasStreams -> Addons.NONE_YET
        lang.isEmpty() -> "No sources found for $what."
        else -> "No $what in ${langName(lang)} — change the language and try again."
    }

    /** An episode's Download: its releases to pick from, as a film's. */
    fun downloadEpisode(ep: Episode) {
        // The one just watched is the episode already, with no releases looked for: an empty sheet.
        if (episode?.id != ep.id || hits == null) findSources(ep)
        downloadSheet = true
    }

    /**
     * A whole season in one go: the best pack that is that season, else a complete-series
     * pack — the download then takes only that season's episodes out of it.
     */
    /** A season pack is this season alone, or a complete series that holds it; the download takes only this season's episodes. */
    fun packsOf(hits: List<Hit>, s: Int) = hits.filter {
        !it.direct && ((it.scope == Scope.SEASON && parseEpisode(it.release) == null && s in seasonsIn(it.release)) || it.scope == Scope.COMPLETE)
    }

    /** The season's packs, listed to pick one from, as they arrive. */
    fun downloadSeason(s: Int) {
        seasonPacks = s to null
        scope.launch {
            val first = title.episodes.firstOrNull { it.season == s }?.episode ?: 1
            val all = runCatching {
                searchEpisode(title, s, first, { partial -> if (seasonPacks?.first == s) seasonPacks = s to packsOf(partial, s) }, searchLang())
            }.getOrDefault(emptyList())
            if (seasonPacks?.first == s) seasonPacks = s to packsOf(all, s)
        }
    }

    fun keepSeason(hit: Hit, s: Int) {
        seasonPacks = null
        Downloads.add(downloadJob(hit, title).copy(season = s))
        watch.notes.tryEmit("Downloading season $s of ${title.title} — see Downloads")
    }

    // Opening a series' page is seeing what is out: its new-episode count starts again from here.
    LaunchedEffect(title.imdb, title.episodes.size) { NewEpisodes.markSeen(title) }

    /** Something to ask, or not yet: an addon added while the page is open has it look again. */
    val canAsk = remember(addons) { Addons.hasStreams }
    // A film has one thing to look for: look on arrival.
    LaunchedEffect(title.imdb, title.kind, lang, canAsk) { if (!title.isSeries) findSources(null) }

    /** What the big button plays: the episode last looked at, where the series was left, or the first of the season. */
    val upNext = episode ?: continueAt ?: if (through) numbered.firstOrNull()?.first else episodes.firstOrNull()

    /** The Watched tick: on, watched here and on every account; off, taken off them all. */
    fun toggleWatched(ep: Ep?, done: Boolean) = com.torrentviewer.core.Marks.set(title, ep, !done)
    /** A season or the whole series, waiting on a yes: what the sheet asks, which episodes, and on or off. */
    var bulk by remember { mutableStateOf<Triple<String, List<Ep>, Boolean>?>(null) }
    /** What the tick by Play marks: the film, or every episode of the series that is out. */
    val allOut = remember(title.episodes) { com.torrentviewer.core.Marks.outIn(title, null) }
    val filmsSeen = remember(history, stremio) { com.torrentviewer.core.watchedFilms(history, stremio) }
    val titleDone = if (title.isSeries) allOut.isNotEmpty() && allOut.all { com.torrentviewer.core.isWatched(progress[it] ?: 0.0) } else title.imdb in filmsSeen
    /** Play (or Resume) with the Watched tick at its right. */
    @Composable
    fun WithTick(button: @Composable (Modifier) -> Unit) = Row(verticalAlignment = Alignment.CenterVertically) {
        button(Modifier.weight(1f))
        if (!title.isSeries || allOut.isNotEmpty()) Tap({ if (title.isSeries) bulk = Triple(if (titleDone) "Unmark all of ${title.title}?" else "Mark all of ${title.title} watched?", allOut, !titleDone) else com.torrentviewer.core.Marks.set(title, null, !titleDone) }, Modifier.padding(start = 10.dp), CircleShape) {
            Box(Modifier.size(48.dp).background(if (titleDone) Ink.good else Ink.text.copy(alpha = 0.1f), CircleShape), contentAlignment = Alignment.Center) {
                Lc(L.drawable.lucide_ic_circle_check, tint = if (titleDone) Color.White else Ink.text, size = 24.dp)
            }
        }
    }

    /** Play's episode has its sources looked for as the page opens, so the button needn't start by searching. */
    val early = remember(title.imdb) { mutableStateOf<Pair<String, Deferred<List<Hit>>>?>(null) }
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
    val last = remember(history, title.imdb) { latestPerTitle(history.filter { it.imdb == title.imdb }).firstOrNull() }
    /** Part-way through, on this phone: the big button is Resume, on that release. An episode left at its end credits is watched. */
    val resumable = last?.takeIf { !stremio.finishedSince(it) && it.ratio > 0.02 && it.ratio < (if (title.isSeries) com.torrentviewer.core.WATCHED_AT else 0.95) }
    // What the big button would open, made ready behind the page: see Watch.warm. Let go with the app off screen.
    val soon = shown.firstOrNull()
    val lifecycle = androidx.lifecycle.compose.LocalLifecycleOwner.current.lifecycle
    LaunchedEffect(resumable?.uri, soon?.uri, early.value) {
        lifecycle.repeatOnLifecycle(androidx.lifecycle.Lifecycle.State.STARTED) {
            when {
                resumable != null -> watch.warm(resumable)
                soon != null -> watch.warm(soon, title, episode)
                else -> early.value?.let { (id, asked) -> asked.await().firstOrNull()?.let { watch.warm(it, title, title.episodes.find { e -> e.id == id }) } }
            }
        }
    }

    fun playEpisode(ep: Episode) = scope.launch {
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
        ready.firstOrNull()?.let { watch.stream(it, title, episodeTag(ep.season, ep.episode), ep) }
            ?: watch.notes.tryEmit(noneFound(episodeTag(ep.season, ep.episode)))
    }

    val wide = isWide()
    // What the frosted bar blurs: the page scrolling under it.
    val haze = dev.chrisbanes.haze.rememberHazeState()
    // "Colours from artwork": the whole page one plain colour from its picture. The art's own
    // scrims fade it out to see-through, so it melts into whatever is behind — here, that colour.
    val settingsNow by com.torrentviewer.core.SettingsStore.value.collectAsState()
    // "Cinematic": the page over a blurred, darkened copy of its picture; the hero fades into it.
    val art = title.wide ?: title.poster
    val cinematic = settingsNow.cinematic && art != null
    val artTint = settingsNow.artTint && !settingsNow.cinematic
    val backdrop by produceState<ImageBitmap?>(null, art, cinematic) {
        value = if (cinematic && art != null) blurredBackdrop(context, art) else null
    }
    val tone by androidx.compose.runtime.produceState<Int?>(null, title.wide, title.poster, artTint) {
        value = if (artTint) (title.wide ?: title.poster)?.let { com.torrentviewer.core.artTone(context, it) } else null
    }
    val tones = tone?.let { com.torrentviewer.core.pageTones(it, Ink.isDark, Ink.pureBlack) }
    val pageTop by androidx.compose.animation.animateColorAsState(tones?.first ?: Ink.bg, tween(600), label = "pageTop")
    Box(Modifier.fillMaxSize().then(if (artTint) Modifier.background(pageTop) else Modifier)) {
      // The frosted bar blurs all of this, the backdrop too, so it reads as part of the page.
      Box(Modifier.fillMaxSize().hazeSource(haze)) {
        if (cinematic) CinematicBackdrop(backdrop)
        if (wide) HeroArt(title, Modifier.align(Alignment.TopEnd).fillMaxWidth(0.7f).fillMaxHeight(0.9f).then(if (cinematic) Modifier.featherWide() else Modifier.heroScrims(if (artTint) pageTop else null)))

        LazyColumn(state = list, contentPadding = PaddingValues(bottom = 32.dp + LocalTabBarInset.current), modifier = Modifier.fillMaxSize()) {
            item(key = "head") {
                if (!wide) {
                    // Taller than square, poster-like (at 1:1 the art read cut short over the title), and a touch
                    // more than it was, so the picture has room above the logo.
                    Box(Modifier.fillMaxWidth().aspectRatio(0.85f)) {
                        HeroArt(title, Modifier.fillMaxSize().bottomScrim(0.6f))
                        // 232 leaves the studio its room on a narrow phone, so the title doesn't shrink as it arrives.
                        MarkAndStudio(title, tmdb?.studios.orEmpty(), onStudio, Modifier.align(Alignment.BottomStart).padding(horizontal = EDGE), maxWidth = 232.dp, maxHeight = 72.dp)
                    }
                }
                Column(
                    Modifier.padding(horizontal = EDGE).then(
                        if (wide) Modifier.statusBarsPadding().padding(top = 56.dp).widthIn(max = 460.dp) else Modifier.padding(top = 10.dp),
                    ),
                ) {
                    if (wide) MarkAndStudio(title, tmdb?.studios.orEmpty(), onStudio, Modifier.padding(bottom = 12.dp), maxWidth = 320.dp, maxHeight = 80.dp)
                    // With MDBList connected, every site's score on a line of its own: IMDb from Cinemeta, the rest
                    // through the account. Without it IMDb stays at the head of the facts line, as it was.
                    val mdblist by com.torrentviewer.core.Mdblist.connected.collectAsState()
                    val sites by produceState(emptyList<com.torrentviewer.core.SiteRating>(), title.imdb, mdblist) {
                        value = if (mdblist) com.torrentviewer.core.siteRatings(title.imdb, title.kind) else emptyList()
                    }
                    // Even chips, onto a second line where the screen runs out.
                    if (mdblist && (title.rating != null || sites.isNotEmpty())) androidx.compose.foundation.layout.FlowRow(
                        Modifier.fillMaxWidth().padding(bottom = 14.dp),
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                        verticalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        title.rating?.let { ScoreChip { com.torrentviewer.core.ImdbBadge(it) } }
                        sites.forEach { ScoreChip { SiteScore(it) } }
                    }
                    // Under them, year, runtime and the certificate; the genres on a line of their own, as on the home hero —
                    // in the facts line, the runtime arriving with the full entry wrapped them to a second line and the page jumped.
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Facts(title.copy(rating = title.rating.takeUnless { mdblist }, genres = emptyList()), Modifier.weight(1f, fill = false))
                        androidx.compose.animation.AnimatedVisibility(certificate != null, enter = androidx.compose.animation.fadeIn(tween(220))) {
                            certificate?.let { CertificateBadge(it, Modifier.padding(start = 12.dp)) }
                        }
                    }
                    if (title.genres.isNotEmpty()) Text(
                        title.genres.take(3).joinToString("  •  ") { com.torrentviewer.core.tr(it) },
                        Modifier.padding(top = 6.dp),
                        style = Type.meta.copy(color = Ink.text.copy(alpha = 0.68f)),
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                    if (title.isAnime) AniListRow(title.imdb, if (title.isSeries) season else null)
                    // The list first, as someone chose its order; TMDB for any other film. A series has its seasons.
                    val inOrder by produceState(com.torrentviewer.core.WatchOrders.of(title.imdb), title.imdb) {
                        if (value == null && !title.isSeries) value = com.torrentviewer.core.Tmdb.orderOf(title.imdb)
                    }
                    Spacer(Modifier.height(16.dp))
                    // Part-way through — whichever release or episode was last played — Resume leads, Start over under it.
                    when {
                        resumable != null -> {
                            val resume = @Composable { m: Modifier ->
                                Button("Resume" + (whereLeft(resumable)?.let { "  ·  $it" } ?: ""), { watch.resume(resumable) }, m, icon = L.drawable.lucide_ic_play, primary = true)
                            }
                            WithTick(resume)
                            Button("Start over", { watch.startOver(resumable) }, Modifier.fillMaxWidth().padding(top = 8.dp), icon = L.drawable.lucide_ic_rotate_ccw)
                        }
                        // Left part-way on Stremio, never here: still Resume — the release picked starts at that spot —
                        // and Start over under it, as for one left here.
                        !title.isSeries -> {
                            val resuming = shown.isNotEmpty() && com.torrentviewer.core.resumeLabel(title.imdb, history, stremio) != null
                            // Not looked yet is still looking: or the button showed grey for the page's first frame.
                            val looking = busy || hits == null
                            val none = shown.isEmpty() && !looking
                            WithTick { m ->
                                Button(
                                    label = when {
                                        shown.isNotEmpty() -> com.torrentviewer.core.resumeLabel(title.imdb, history, stremio) ?: "Play"
                                        looking -> "Finding sources…"
                                        else -> "No sources"
                                    },
                                    onClick = { shown.firstOrNull()?.let { watch.stream(it, title) } ?: watch.notes.tryEmit(if (looking) "Still finding sources…" else noneFound(title.title)) },
                                    modifier = m,
                                    icon = L.drawable.lucide_ic_play,
                                    primary = !none,
                                    tint = if (none) Ink.faint else Ink.text, // Grey, and a tap still says why.
                                )
                            }
                            if (resuming) Button("Start over", { watch.streamFromTop(shown.first(), title) }, Modifier.fillMaxWidth().padding(top = 8.dp), icon = L.drawable.lucide_ic_rotate_ccw)
                        }
                        upNext != null -> WithTick { m ->
                            val picked = episode?.id == upNext.id
                            val none = shown.isEmpty() && !(busy && picked) && (noSources || earlyNone == upNext.id || picked && hits != null)
                            Button(
                                label = if (busy && picked && shown.isEmpty()) "Finding sources…"
                                    else if (none) "No sources"
                                    else {
                                        val which = if (through) "episode ${numbered.find { it.first.id == upNext.id }?.second ?: upNext.episode}" else "S${upNext.season}:E${upNext.episode}"
                                        com.torrentviewer.core.resumeLabel(title.imdb, history, stremio, com.torrentviewer.core.Ep(upNext.season, upNext.episode))
                                            ?.let { "Resume $which" + it.removePrefix("Resume") } ?: "Play $which"
                                    },
                                onClick = { playEpisode(upNext) }, // Grey, it looks once more, and says so if there are still none.
                                modifier = m,
                                icon = L.drawable.lucide_ic_play,
                                primary = !none,
                                tint = if (none) Ink.faint else Ink.text,
                            )
                        }
                    }
                    if (noSources) NoSourcesCard(onAddons)
                    (plotHere ?: title.plot)?.let { plot ->
                        Tap({ expanded = !expanded }, Modifier.padding(top = 14.dp), RoundedCornerShape(0.dp)) {
                            Text(plot,style = Type.body.copy(color = Ink.text.copy(alpha = 0.85f)), maxLines = if (expanded) Int.MAX_VALUE else 4, overflow = TextOverflow.Ellipsis)
                        }
                    }
                    if (title.directors.isNotEmpty()) Crew(if (title.isSeries) "Creators" else "Director", title.directors.take(2), tmdb?.directors.orEmpty(), onPerson.takeUnless { com.torrentviewer.core.Kids.on })
                    // However many actions there are, they share the width evenly.
                    Row(Modifier.fillMaxWidth().padding(top = 14.dp)) {
                        val share = Modifier.weight(1f)
                        // Green tick for My List, red heart for Like — each fills its disc when on.
                        Action(if (inList) L.drawable.lucide_ic_check else L.drawable.lucide_ic_plus, if (inList) "In My List" else "My List", { SavedStore.toggle(title) }, modifier = share, on = inList, onColor = Ink.good)
                        Action(L.drawable.lucide_ic_heart, if (liked) "Liked" else "Like", { SavedStore.toggle(title, "favorite") }, modifier = share, on = liked, onColor = Ink.accent)
                        if (!title.isSeries) Action(L.drawable.lucide_ic_download, "Download", { downloadSheet = true }, modifier = share)
                        (title.trailer ?: tmdb?.trailer)?.let { id -> Action(L.drawable.lucide_ic_film, "Trailer", { trailer = id }, modifier = share) }
                        Action(L.drawable.lucide_ic_message_square_text, "Reviews", { reviews = true }, modifier = share)
                    }
                    Chip(
                        "Language: " + if (lang.isEmpty()) "Any" else langName(lang), lang.isNotEmpty(),
                        onClick = { pickingLang = true }, modifier = Modifier.padding(top = 14.dp), icon = L.drawable.lucide_ic_languages,
                    )
                    inOrder?.let { order -> FranchiseRail(order, title.imdb, { onOrder(order) }, onOpen, Modifier.padding(top = 20.dp)) }
                    val people = tmdb?.cast.orEmpty()
                    if (people.isNotEmpty()) PeopleRow(people, onPerson.takeUnless { com.torrentviewer.core.Kids.on })
                    else if (title.cast.isNotEmpty()) CastRow(title.cast)
                    title.awards?.let { AwardsCard(it) }
                    val studios = tmdb?.studios.orEmpty()
                    if (studios.isNotEmpty() && !com.torrentviewer.core.Kids.on) StudioRow(if (title.isSeries) "Network" else "Studios", studios, onStudio, Modifier.padding(top = 20.dp))
                    // Not for kids: recommendations have no rating until they're opened.
                    val similar = tmdb?.similar.orEmpty()
                    if (similar.isNotEmpty() && !com.torrentviewer.core.Kids.on) SimilarRail(similar, onOpen, Modifier.padding(top = 20.dp))
                }
            }

            if (title.isSeries && through) {
                item(key = "numbered") {
                    Column(Modifier.padding(top = 22.dp).widthIn(max = 720.dp)) {
                        Text("Episodes", Modifier.padding(start = EDGE, bottom = 12.dp), style = Type.title.copy(fontWeight = FontWeight.Bold))
                        LazyRow(contentPadding = PaddingValues(horizontal = EDGE), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            items(blocks.indices.toList()) { b ->
                                Chip("${blocks[b].first().second}–${blocks[b].last().second}", b == block && numberQuery.isEmpty(), onClick = { block = b; numberQuery = "" })
                            }
                        }
                        Field(
                            numberQuery, { numberQuery = it.filter(Char::isDigit).take(4) }, "Episode number",
                            Modifier.padding(horizontal = EDGE).padding(top = 10.dp, bottom = 6.dp).fillMaxWidth(),
                            digits = true, leading = L.drawable.lucide_ic_search,
                        )
                    }
                }
                val shown = if (numberQuery.isEmpty()) blocks.getOrNull(block).orEmpty() else numbered.filter { it.second.toString().startsWith(numberQuery) }.take(100)
                items(shown, key = { "ep-" + it.first.id }) { (ep, n) ->
                    EpisodeRow(
                        ep,
                        number = n,
                        // Its number here runs through the show, not TMDB's season: only a story from the same season is its own.
                        words = words[ep.episode].takeIf { ep.season == season },
                        hideUnseen = prefs.hideSpoilers,
                        fallback = title.wide,
                        busy = busy && episode?.id == ep.id,
                        selected = episode?.id == ep.id,
                        seen = progress[Ep(ep.season, ep.episode)] ?: 0.0,
                        modifier = Modifier.widthIn(max = 720.dp),
                        onPlay = { playEpisode(ep) },
                        onSources = {
                            if (episode?.id != ep.id || hits == null) findSources(ep)
                            sheet = true
                        },
                        onDownload = { downloadEpisode(ep) },
                        onWatched = { toggleWatched(Ep(ep.season, ep.episode), com.torrentviewer.core.isWatched(progress[Ep(ep.season, ep.episode)] ?: 0.0)) },
                    )
                }
            } else if (title.isSeries && seasons.isNotEmpty()) {
                item(key = "seasons") {
                    Column(Modifier.padding(top = 22.dp)) {
                        Text("Episodes", Modifier.padding(start = EDGE, bottom = 12.dp), style = Type.title.copy(fontWeight = FontWeight.Bold))
                        LazyRow(contentPadding = PaddingValues(horizontal = EDGE), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            items(seasons) { s ->
                                Chip("Season $s", s == season, onClick = {
                                    season = s
                                    // Retire whatever search is out: it belongs to the season being left.
                                    ticket++
                                    busy = false
                                    hits = null
                                    episode = null
                                    // Else the next look at the list picked it again, over the season now on show.
                                    episodeId = null
                                })
                            }
                        }
                        season?.let { s ->
                            // The season's episodes that are out, watched or not as one: the tick marks or unmarks them all.
                            val seasonOut = remember(title.episodes, s) { com.torrentviewer.core.Marks.outIn(title, s) }
                            val seasonDone = seasonOut.isNotEmpty() && seasonOut.all { com.torrentviewer.core.isWatched(progress[it] ?: 0.0) }
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                Tap({ downloadSeason(s) }, Modifier.padding(start = EDGE - 4.dp, top = 8.dp), RoundedCornerShape(6.dp)) {
                                    Row(Modifier.padding(horizontal = 4.dp, vertical = 6.dp), verticalAlignment = Alignment.CenterVertically) {
                                        Lc(L.drawable.lucide_ic_download, tint = Ink.muted, size = 16.dp)
                                        Text("  Download season $s", style = Type.meta.copy(fontWeight = FontWeight.SemiBold))
                                    }
                                }
                                if (seasonOut.isNotEmpty()) Tap({ bulk = Triple(if (seasonDone) "Unmark season $s?" else "Mark season $s watched?", seasonOut, !seasonDone) }, Modifier.padding(start = 8.dp, top = 8.dp), RoundedCornerShape(6.dp)) {
                                    Row(Modifier.padding(horizontal = 4.dp, vertical = 6.dp), verticalAlignment = Alignment.CenterVertically) {
                                        Lc(L.drawable.lucide_ic_circle_check, tint = if (seasonDone) Ink.good else Ink.muted, size = 16.dp)
                                        Text(
                                            if (seasonDone) "  Season $s watched" else "  Mark season $s watched",
                                            style = Type.meta.copy(fontWeight = FontWeight.SemiBold, color = if (seasonDone) Ink.good else Ink.text),
                                            maxLines = 1,
                                        )
                                    }
                                }
                            }
                        }
                    }
                }
                // Ten at a time: a long season is a wall of rows otherwise.
                items(if (allEpisodes) episodes else episodes.take(FIRST_EPISODES), key = { "ep-" + it.id }) { ep ->
                    EpisodeRow(
                        ep,
                        words = words[ep.episode],
                        hideUnseen = prefs.hideSpoilers,
                        fallback = stills[ep.episode] ?: title.wide,
                        busy = busy && episode?.id == ep.id,
                        selected = episode?.id == ep.id,
                        seen = progress[Ep(ep.season, ep.episode)] ?: 0.0,
                        modifier = Modifier.widthIn(max = 720.dp),
                        onPlay = { playEpisode(ep) },
                        onSources = {
                            if (episode?.id != ep.id || hits == null) findSources(ep)
                            sheet = true
                        },
                        onDownload = { downloadEpisode(ep) },
                        onWatched = { toggleWatched(Ep(ep.season, ep.episode), com.torrentviewer.core.isWatched(progress[Ep(ep.season, ep.episode)] ?: 0.0)) },
                    )
                }
                if (!allEpisodes && episodes.size > FIRST_EPISODES) item(key = "all-episodes") {
                    Button(
                        "Show all ${episodes.size} episodes",
                        { allEpisodes = true },
                        Modifier.padding(horizontal = EDGE, vertical = 8.dp).fillMaxWidth().widthIn(max = 720.dp),
                        icon = L.drawable.lucide_ic_list_video,
                    )
                }
            } else if (!noSources) { // The card by Play has said so.
                sources(title, episode, hits, shown, busy, quality, { quality = it }, addon, { addon = it }, order, { pickingOrder = true }, Modifier.widthIn(max = 720.dp), language = searchLang()?.name, onDownload = { keep(it, null) }) { hit -> watch.stream(hit, title) }
            }
        }
      }
        // Over the art, a round back button; once the page scrolls under it, the bar frosts in with the name —
        // the page behind it blurred and washed with its own colour, thinning out over a short tail below the
        // bar rather than stopping at a hard line (OpenTune's collapsed bar).
        val scrolled by remember { derivedStateOf { list.firstVisibleItemIndex > 0 || list.firstVisibleItemScrollOffset > 420 } }
        val frost by androidx.compose.animation.core.animateFloatAsState(if (scrolled) 1f else 0f, androidx.compose.animation.core.tween(260), label = "frost")
        StatusIconsOverArt(!wide && !scrolled)
        if (frost > 0f) {
            val page = if (artTint) pageTop else Ink.bg
            val density = androidx.compose.ui.platform.LocalDensity.current.density
            var tall by remember { androidx.compose.runtime.mutableIntStateOf(0) }
            Box(Modifier.fillMaxWidth()) {
                Box(
                    Modifier.matchParentSize()
                        .layout { measurable, constraints ->
                            // Drawn taller than the bar by the tail; the bar's own size is unchanged.
                            val h = constraints.maxHeight + FROST_TAIL.roundToPx()
                            val p = measurable.measure(constraints.copy(minHeight = h, maxHeight = h))
                            layout(constraints.maxWidth, constraints.maxHeight) { p.place(0, 0) }
                        }
                        .onSizeChanged { tall = it.height }
                        .hazeEffect(haze) {
                            alpha = frost
                            backgroundColor = page
                            // Over the cinematic backdrop, already washed dark: a light touch, or the bar reads as black.
                            tints = listOf(dev.chrisbanes.haze.HazeTint(page.copy(alpha = if (cinematic) 0.12f else 0.55f)))
                            blurRadius = 26.dp
                            noiseFactor = if (Ink.pureBlack) 0f else 0.03f
                            // The whole effect fades over the tail, its fill too: fading only the blur left a line.
                            val fadeFrom = if (tall > 0) ((tall - FROST_TAIL.value * density * 1.6f) / tall).coerceIn(0f, 1f) else 0.8f
                            mask = androidx.compose.ui.graphics.Brush.verticalGradient(0f to Color.Black, fadeFrom to Color.Black, 1f to Color.Transparent)
                        },
                )
                Row(Modifier.fillMaxWidth().graphicsLayer { alpha = frost }.statusBarsPadding().padding(horizontal = 8.dp, vertical = 6.dp), verticalAlignment = Alignment.CenterVertically) {
                    RoundIcon(L.drawable.lucide_ic_arrow_left, onBack)
                    Text(title.title, Modifier.padding(start = 12.dp), style = Type.title.copy(fontWeight = FontWeight.Bold), maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
            }
        }
        if (!scrolled) BackButton(onBack)
    }

    // The sheets below frost over the page — the episode's sources, the language — as its bar does.
    androidx.compose.runtime.CompositionLocalProvider(LocalPageHaze provides haze) {
    // An episode's releases come up over the page, rather than at the foot of a long list.
    if (sheet) {
        val ep = episode
        val hidden = ep != null && prefs.hideSpoilers && (progress[Ep(ep.season, ep.episode)] ?: 0.0) < STARTED
        BottomSheet(ep?.let { "S${it.season}:E${it.episode}" + if (hidden) "" else " · ${words[it.episode]?.first ?: it.name}" } ?: "Sources", onDismiss = { sheet = false }) {
            LazyColumn {
                sources(title, ep, hits, shown, busy, quality, { quality = it }, addon, { addon = it }, order, { pickingOrder = true }, Modifier, heading = false, language = searchLang()?.name, onDownload = { hit ->
                    sheet = false
                    keep(hit, ep)
                }) { hit ->
                    sheet = false
                    watch.stream(hit, title, ep?.let { episodeTag(it.season, it.episode) }, ep)
                }
            }
        }
    }
    // Download lists the releases to pick from, rather than keeping whichever came first.
    if (downloadSheet) {
        val ep = episode
        BottomSheet(ep?.let { "Download ${episodeTag(it.season, it.episode)}: pick a release" } ?: "Download: pick a release", onDismiss = { downloadSheet = false }) {
            LazyColumn {
                sources(title, ep, hits, shown, busy, quality, { quality = it }, addon, { addon = it }, order, { pickingOrder = true }, Modifier, heading = false, language = searchLang()?.name, onDownload = { hit ->
                    downloadSheet = false
                    keep(hit, ep)
                }) { hit ->
                    // A link streams only; the download engine is a torrent client.
                    if (hit.direct || hit.external) watch.notes.tryEmit("That one is a link and streams only. Pick a torrent to download.")
                    else {
                        downloadSheet = false
                        keep(hit, ep)
                    }
                }
            }
        }
    }

    // "Download season": the packs to choose from, best first; a tap keeps that one.
    seasonPacks?.let { (s, packs) ->
        BottomSheet("Season $s packs", onDismiss = { seasonPacks = null }) {
            when {
                packs == null -> Row(Modifier.padding(horizontal = 20.dp, vertical = 16.dp), verticalAlignment = Alignment.CenterVertically) {
                    Spinner(size = 24.dp)
                    Text("   Asking your addons…", style = Type.body)
                }
                packs.isEmpty() -> Note(
                    if (lang.isEmpty()) "No season $s pack found yet — download the episodes one by one."
                    else "No season $s pack in ${langName(lang)} — change the language and try again, or download the episodes one by one.",
Modifier.padding(horizontal = 20.dp, vertical = 12.dp))
                else -> LazyColumn {
                    // An addon's size is the one episode file it pointed into the pack: the season is about that many times it.
                    val eps = title.episodes.count { it.season == s }
                    items(packs.take(MAX_SOURCES), key = { "pack-" + it.id }) { hit ->
                        val season = if (hit.perFileSize && hit.size > 0 && eps > 1) "about ${bytes(hit.size * eps)} for $eps episodes" else null
                        // Under the pack's own name, not the one episode file the addon pointed into it.
                        Source(hit.copy(name = hit.release), Modifier.padding(start = EDGE, end = EDGE, bottom = 8.dp), sizeLabel = season, onDownload = { keepSeason(hit, s) }) { keepSeason(hit, s) }
                    }
                }
            }
        }
    }

    bulk?.let { (question, eps, on) ->
        Sheet(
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

    if (pickingLang) {
        Sheet(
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

    // Last of the sheets: over the sources sheet it is opened from.
    if (pickingOrder) {
        Sheet("Sort sources", HitOrder.entries.map { Option(it, it.label) }, order, { order = it; pickingOrder = false }, { pickingOrder = false })
    }

    // Nobody checks what reviewers write: a kids profile gets the sites' links, as before.
    if (reviews) ReviewsSheet(title, if (com.torrentviewer.core.Kids.on) emptyList() else tmdb?.reviews.orEmpty()) { reviews = false }
    }
    trailer?.let { TrailerDialog(it, title.title) { trailer = null } }
}

/** Under Play while there is nothing to play from: how to add sources, and the way there. */
@Composable
private fun NoSourcesCard(onAddons: () -> Unit) {
    Column(Modifier.padding(top = 14.dp).fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(Ink.text.copy(alpha = 0.08f)).padding(14.dp)) {
        Text("No sources added yet", style = Type.label.copy(fontWeight = FontWeight.SemiBold))
        Text(
            // Names no addon, and points to none: which one is the viewer's own choice.
            "Watchly is only a player and comes with no sources. Check the internet for a streaming addon you trust, then add its link here. Only watch what you have the right to watch.",
            Modifier.padding(top = 4.dp, bottom = 12.dp), style = Type.meta.copy(color = Ink.muted),
        )
        Button("Add an addon", onAddons, Modifier.fillMaxWidth(), icon = L.drawable.lucide_ic_puzzle)
    }
}

/** The releases: a heading, the quality pills, then one row each. */
private fun LazyListScope.sources(
    title: Title,
    episode: Episode?,
    hits: List<Hit>?,
    shown: List<Hit>,
    busy: Boolean,
    quality: String?,
    onQuality: (String?) -> Unit,
    addon: String?,
    onAddon: (String?) -> Unit,
    /** The list's order, and its chip asking for another; Play still takes the best match. */
    order: HitOrder,
    onSort: () -> Unit,
    modifier: Modifier,
    heading: Boolean = true,
    /** The language picked, by name: an empty list then says to change it. */
    language: String? = null,
    onDownload: (Hit) -> Unit,
    onPlay: (Hit) -> Unit,
) {
    val qualities = hits.orEmpty().mapNotNull { it.quality }.distinct().sortedBy { QUALITY_ORDER.indexOf(it).let { i -> if (i < 0) 9 else i } }
    item(key = "sources-head") {
        Column(modifier.padding(start = EDGE, end = EDGE, top = if (heading) 26.dp else 4.dp)) {
            if (heading) Text("Sources", Modifier.padding(bottom = 10.dp), style = Type.title.copy(fontWeight = FontWeight.Bold))
            if (qualities.size > 1 || shown.size > 1) {
                Row(Modifier.padding(bottom = 12.dp).horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    if (shown.size > 1) Chip(order.label, order != HitOrder.BEST, onClick = onSort, icon = L.drawable.lucide_ic_arrow_up_down)
                    if (qualities.size > 1) {
                        Chip("All", quality == null, onClick = { onQuality(null) })
                        qualities.forEach { q -> Chip(q, quality == q, onClick = { onQuality(q) }) }
                    }
                }
            }
            // Which addon a source came from, to list one addon's alone.
            val addons = hits.orEmpty().map { it.addon }.filter { it.isNotEmpty() }.distinct()
            if (addons.size > 1) {
                Row(Modifier.padding(bottom = 12.dp).horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    Chip("All addons", addon == null, onClick = { onAddon(null) })
                    addons.forEach { a -> Chip(a, addon == a, onClick = { onAddon(a) }) }
                }
            }
            when {
                busy && shown.isEmpty() -> Row(Modifier.padding(vertical = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                    Spinner(size = 24.dp)
                    Text("   Asking your addons…", style = Type.body)
                }
                busy -> Note("${shown.size} so far · finding more…", Modifier.padding(bottom = 8.dp))
                hits?.isEmpty() == true -> Note(
                    when {
                        !Addons.hasStreams -> Addons.NONE_YET
                        language != null -> "Nothing found in $language. Change the language and try again."
                        else -> "Nothing found. Try another episode, or add another addon in Settings → Addons."
                    },
                )
                hits == null && episode == null && title.isSeries -> Note("Choose an episode to see what is available.")
            }
        }
    }
    items(shown.ordered(order).take(MAX_SOURCES), key = { "src-" + it.id }) { hit ->
        Source(hit, modifier.padding(start = EDGE, end = EDGE, bottom = 8.dp), runtimeSeconds(title.runtime), onDownload = { onDownload(hit) }) { onPlay(hit) }
    }
}

@Composable
private fun People(label: String, value: String) {
    Row(Modifier.padding(top = 8.dp)) {
        Text("$label: ", style = Type.meta.copy(color = Ink.faint))
        Text(value, style = Type.meta.copy(color = Ink.muted), maxLines = 2, overflow = TextOverflow.Ellipsis)
    }
}

/** "Director: A, B", each name opening their page once TMDB has told us who they are. Long names wrap to a new line. */
@OptIn(androidx.compose.foundation.layout.ExperimentalLayoutApi::class)
@Composable
private fun Crew(label: String, names: List<String>, known: List<com.torrentviewer.core.CastMember>, onPerson: ((com.torrentviewer.core.CastMember) -> Unit)?) {
    androidx.compose.foundation.layout.FlowRow(Modifier.padding(top = 2.dp)) {
        Text("$label: ", Modifier.padding(vertical = 6.dp), style = Type.meta.copy(color = Ink.faint))
        names.forEachIndexed { i, name ->
            if (i > 0) Text(", ", Modifier.padding(vertical = 6.dp), style = Type.meta.copy(color = Ink.faint))
            val person = known.firstOrNull { com.torrentviewer.core.sameName(it.name, name) }
            if (person != null && onPerson != null)
                Text(name, Modifier.clickable { onPerson(person) }.padding(vertical = 6.dp), style = Type.meta.copy(color = Ink.text, textDecoration = androidx.compose.ui.text.style.TextDecoration.Underline))
            else Text(name, Modifier.padding(vertical = 6.dp), style = Type.meta.copy(color = Ink.muted))
        }
    }
}

/** The cast as faces: a round photo over each name, scrolled sideways. Photos arrive one by one; initials until they do. */
@Composable
private fun CastRow(names: List<String>) {
    Column(Modifier.padding(top = 18.dp)) {
        Text("Cast", Modifier.padding(bottom = 10.dp), style = Type.title.copy(fontSize = 16.sp, fontWeight = FontWeight.Bold))
        LazyRow(horizontalArrangement = Arrangement.spacedBy(14.dp)) {
            items(names.take(12)) { name ->
                val photo by produceState<String?>(null, name) { value = castPhoto(name) }
                Column(Modifier.width(72.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                    Box(Modifier.size(64.dp).clip(CircleShape).background(Ink.surface2), contentAlignment = Alignment.Center) {
                        Text(name.split(' ').mapNotNull { it.firstOrNull()?.uppercase() }.take(2).joinToString(""), style = Type.label.copy(fontWeight = FontWeight.Bold, color = Ink.muted))
                        photo?.let { Artwork(it, name, Modifier.fillMaxSize(), fill = false) }
                    }
                    // Always two lines: the row would change height, and move the page under it, as a long name scrolled away.
                    Text(name, Modifier.padding(top = 6.dp), style = Type.meta.copy(fontSize = 12.sp, color = Ink.text, textAlign = TextAlign.Center), minLines = 2, maxLines = 2, overflow = TextOverflow.Ellipsis)
                }
            }
        }
    }
}

/** Awards as a card: a trophy, the headline prize, and the tally as two pills. */
@Composable
private fun AwardsCard(text: String) {
    val a = remember(text) { awardsOf(text) }
    Row(
        Modifier.padding(top = 18.dp).fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(Ink.text.copy(alpha = 0.08f)).grain().padding(14.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(Modifier.size(42.dp).clip(CircleShape).background(Ink.imdb.copy(alpha = 0.16f)), contentAlignment = Alignment.Center) {
            Lc(L.drawable.lucide_ic_trophy, tint = Ink.imdb, size = 22.dp)
        }
        Column(Modifier.weight(1f).padding(start = 12.dp)) {
            Text(a.headline ?: if (a.wins == null && a.nominations == null) text else "Awards", style = Type.label.copy(fontWeight = FontWeight.SemiBold), maxLines = 2, overflow = TextOverflow.Ellipsis)
            if (a.wins != null || a.nominations != null) {
                Row(Modifier.padding(top = 6.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    a.wins?.let { Pill("$it ${if (it == 1) "win" else "wins"}", Ink.imdb) }
                    a.nominations?.let { Pill("$it ${if (it == 1) "nomination" else "nominations"}", Ink.muted) }
                }
            }
        }
    }
}

/** One score in a soft pill, all the same height. */
@Composable
private fun ScoreChip(content: @Composable () -> Unit) {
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
private fun SiteScore(r: com.torrentviewer.core.SiteRating) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        if (r.audience && r.domain == "rottentomatoes.com") Lc(L.drawable.lucide_ic_popcorn, tint = Color(0xFFFFB600), size = 16.dp)
        else {
            // By its domain, from Google's favicon service, as the review links are.
            Artwork(
                "https://www.google.com/s2/favicons?sz=64&domain=${r.domain}", r.site,
                Modifier.size(16.dp).clip(RoundedCornerShape(4.dp)), scale = androidx.compose.ui.layout.ContentScale.Fit, fill = false,
            )
            if (r.audience) Lc(L.drawable.lucide_ic_users, Modifier.padding(start = 3.dp), tint = Ink.muted, size = 12.dp)
        }
        Spacer(Modifier.width(6.dp))
        Text(r.score, style = Type.meta.copy(color = Ink.text, fontWeight = FontWeight.SemiBold), maxLines = 1, softWrap = false)
    }
}

@Composable
private fun Pill(text: String, tint: Color) {
    Text(text, Modifier.clip(CircleShape).background(tint.copy(alpha = 0.14f)).padding(horizontal = 10.dp, vertical = 3.dp), style = Type.meta.copy(fontSize = 12.sp, color = tint, fontWeight = FontWeight.SemiBold))
}

/** Netflix's phone episode row: still on the left, number and name beside it, the synopsis under both. */
@Composable
private fun EpisodeRow(
    ep: Episode, number: Int = ep.episode,
    /** Its name and story in the app's language, where there are any. */
    words: Pair<String?, String?>?,
    /** One not begun yet keeps its picture, name and story to itself. */
    hideUnseen: Boolean,
    fallback: String?, busy: Boolean, selected: Boolean, seen: Double, modifier: Modifier, onPlay: () -> Unit, onSources: () -> Unit, onDownload: () -> Unit, onWatched: () -> Unit,
) {
    var peek by rememberSaveable(ep.id) { mutableStateOf(false) }
    val hidden = hideUnseen && seen < STARTED && !peek
    val name = words?.first ?: ep.name
    val story = words?.second ?: ep.overview
    Column(modifier.padding(horizontal = EDGE, vertical = 10.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Tap(onPlay, Modifier.width(132.dp).aspectRatio(16f / 9f), RoundedCornerShape(6.dp)) {
                Box {
                    SpoilerArt(ep.thumbnail ?: fallback, name, fallback, hidden)
                    Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = if (busy) 0.5f else 0.2f)), contentAlignment = Alignment.Center) {
                        if (busy) Spinner(size = 26.dp)
                        else Box(Modifier.clip(CircleShape).background(Color.Black.copy(alpha = 0.55f)).padding(8.dp)) { Lc(L.drawable.lucide_ic_play, tint = Color.White, size = 16.dp) }
                    }
                    if (selected && !busy) Box(Modifier.align(Alignment.BottomStart).fillMaxWidth().height(3.dp).background(Ink.accent))
                    // How far it got, as on Continue watching; watched through says so beside the name instead.
                    else if (seen > 0.02 && seen < com.torrentviewer.core.WATCHED_AT) Box(Modifier.align(Alignment.BottomStart).fillMaxWidth().height(3.dp).background(Color.White.copy(alpha = 0.3f))) {
                        Box(Modifier.fillMaxWidth(seen.toFloat()).fillMaxHeight().background(Ink.accent))
                    }
                }
            }
            Column(Modifier.weight(1f).padding(start = 12.dp)) {
                Text(if (hidden) "Episode $number" else "$number. $name", style = Type.label.copy(fontWeight = FontWeight.SemiBold), maxLines = 2, overflow = TextOverflow.Ellipsis)
                // Watched shows as the green tick on the right; the date stays on one line however narrow the row.
                ep.released?.take(10)?.let { Text(it, Modifier.padding(top = 2.dp), style = Type.meta.copy(color = Ink.faint, fontSize = 12.sp), maxLines = 1, softWrap = false) }
            }
            // Every release for this episode, to pick one by hand.
            Tap(onSources, shape = CircleShape) { Lc(L.drawable.lucide_ic_list_video, Modifier.padding(8.dp), tint = Ink.muted, size = 22.dp) }
            Tap(onDownload, shape = CircleShape) { Lc(L.drawable.lucide_ic_download, Modifier.padding(8.dp), tint = Ink.muted, size = 22.dp) }
            // Watched as Stremio is told (an anime's ending song isn't worth waiting through), green; a tap marks it
            // watched without playing it, or takes a mark made here off.
            Tap(onWatched, shape = CircleShape) { Lc(L.drawable.lucide_ic_circle_check, Modifier.padding(8.dp), tint = if (seen >= com.torrentviewer.core.WATCHED_AT) Ink.good else Ink.muted, size = 22.dp) }
        }
        if (hidden) Tap({ peek = true }, shape = RoundedCornerShape(6.dp)) { Text("Hidden until you watch it. Tap to show.", Modifier.padding(top = 6.dp, bottom = 4.dp), style = Type.meta.copy(color = Ink.faint, fontSize = 12.sp)) }
        else story?.let { Text(it, Modifier.padding(top = 6.dp), style = Type.meta.copy(color = Ink.faint, fontSize = 12.sp), maxLines = 2, overflow = TextOverflow.Ellipsis) }
    }
}

/** Past this a release outruns most home connections. */
private const val HEAVY_MBPS = 40.0
private const val TOO_HEAVY_MBPS = 80.0

/**
 * An anime's AniList line: its score, studio and when the next episode airs, and how far along the viewer's
 * AniList list is, for the season on show. A tap opens it on AniList. Nothing while it loads or isn't known there.
 */
@Composable
private fun AniListRow(imdb: String, season: Int?) {
    val info by produceState<com.torrentviewer.core.AniList.Info?>(null, imdb, season) {
        value = runCatching { com.torrentviewer.core.AniList.info(imdb, season) }.getOrNull()
    }
    val connected by com.torrentviewer.core.AniList.connected.collectAsState()
    val browser = androidx.compose.ui.platform.LocalUriHandler.current
    androidx.compose.animation.AnimatedVisibility(info != null, enter = androidx.compose.animation.fadeIn(tween(220)) + androidx.compose.animation.expandVertically()) {
        val i = info ?: return@AnimatedVisibility
        val facts = listOfNotNull(
            i.score?.let { "$it%" },
            i.studio,
            when {
                i.nextEpisode != null && i.nextAt != null -> "Episode ${i.nextEpisode} ${airsIn(i.nextAt ?: 0)}"
                i.status == "FINISHED" -> i.episodes?.let { "$it episodes" } ?: "Finished"
                i.status == "NOT_YET_RELEASED" -> "Not out yet"
                else -> null
            },
        )
        val list = when {
            !connected -> null
            i.listStatus == "COMPLETED" -> "Completed on your list"
            (i.progress ?: 0) > 0 -> "On your list · ${i.progress}${i.episodes?.let { " of $it" }.orEmpty()} watched"
            i.listStatus != null -> "On your list"
            else -> null
        }
        Tap({ runCatching { browser.openUri(i.url) } }, Modifier.padding(top = 12.dp).fillMaxWidth(), RoundedCornerShape(10.dp)) { pressed ->
            Row(
                Modifier.fillMaxWidth().background(Ink.text.copy(alpha = if (pressed) 0.12f else 0.06f)).padding(horizontal = 12.dp, vertical = 9.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Artwork(
                    "https://www.google.com/s2/favicons?sz=64&domain=${com.torrentviewer.core.AniList.SITE}", "AniList",
                    Modifier.size(22.dp).clip(RoundedCornerShape(5.dp)), scale = androidx.compose.ui.layout.ContentScale.Fit, fill = false,
                )
                Column(Modifier.weight(1f).padding(horizontal = 10.dp)) {
                    Text(facts.ifEmpty { listOf("AniList") }.joinToString("  ·  "), style = Type.meta.copy(color = Ink.text, fontWeight = FontWeight.SemiBold), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    list?.let { Text(it, style = Type.meta.copy(fontSize = 12.sp, color = if (i.listStatus == "COMPLETED") Ink.good else Ink.faint), maxLines = 1) }
                }
                Lc(L.drawable.lucide_ic_external_link, tint = Ink.muted, size = 16.dp)
            }
        }
    }
}

/** "in 3d", "in 5h", "in 20m", "today" — when an episode airs. */
private fun airsIn(at: Long, now: Long = System.currentTimeMillis()): String {
    val mins = (at - now) / 60_000
    return when {
        mins <= 0 -> "out now"
        mins < 60 -> "in ${mins}m"
        mins < 1440 -> "in ${mins / 60}h"
        else -> "in ${mins / 1440}d"
    }
}

/**
 * One release: what it is, how big, and how well it will stream — in words, not a seed count.
 * With [runtimeSeconds], a release too big to stream as it plays says what it needs.
 */
@Composable
fun Source(hit: Hit, modifier: Modifier = Modifier, runtimeSeconds: Double = 0.0, sizeLabel: String? = null, onDownload: (() -> Unit)? = null, onClick: () -> Unit) {
    val grade = health(hit.seeders)
    // Cached on TorBox: it plays from TorBox's servers, so the swarm's health says nothing.
    val torbox by TorBox.key.collectAsState()
    val cached by TorBox.cached.collectAsState()
    LaunchedEffect(hit.id, torbox) { if (!hit.direct) TorBox.check(hit.id) }
    val instant = !hit.direct && torbox.isNotEmpty() && hit.id.lowercase() in cached
    // A pack's size is many episodes; only a single file's size over the runtime is a bitrate.
    val mbps = if (runtimeSeconds > 0 && hit.size > 0 && (hit.scope == Scope.EPISODE || hit.perFileSize)) hit.size * 8 / runtimeSeconds / 1_000_000 else 0.0
    // Video this phone can only decode in software (4K AV1 on a phone without AV1 hardware): it drops frames.
    val choppy = remember(hit.release) { com.torrentviewer.core.Decoders.choppy(hit.release) }
    val tint = when (grade) {
        Health.FAST, Health.GOOD -> Ink.good
        Health.WEAK -> Ink.warn
        Health.DEAD -> Ink.danger
    }
    val status = when { hit.external -> "Opens app"; hit.direct -> "Direct"; instant -> "Instant"; else -> grade.label }
    val statusTint = if (hit.external) Ink.muted else if (hit.direct || instant) Ink.good else tint
    val shape = RoundedCornerShape(14.dp)
    Tap(onClick, modifier.fillMaxWidth(), shape) { pressed ->
        // See-through over the sheet's frost, so the card is glass too: a thin wash, not a slab, and no outline.
        Row(
            Modifier.background(Ink.text.copy(alpha = if (pressed) 0.12f else 0.06f), shape)
                .padding(start = 14.dp, end = 6.dp, top = 12.dp, bottom = 12.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Column(Modifier.weight(1f)) {
                // The whole width for the name, two lines of it: the codec and group at its end tell releases apart.
                Text(hit.name, style = Type.label.copy(fontSize = 14.sp, lineHeight = 18.sp), maxLines = 2, overflow = TextOverflow.Ellipsis)
                Row(Modifier.padding(top = 7.dp), verticalAlignment = Alignment.CenterVertically) {
                    hit.quality?.let { SourceTag(it) }
                    // A film's scope is "Episode" only by default — it says nothing there, nor on an episode's own list.
                    when (hit.scope) {
                        Scope.SEASON -> SourceTag("Pack")
                        Scope.COMPLETE -> SourceTag("Complete")
                        Scope.EPISODE -> {}
                    }
                    Text(
                        listOfNotNull(
                            sizeLabel ?: bytes(hit.size).takeIf { hit.size > 0 },
                            "${hit.seeders} seeds".takeIf { !hit.direct && !hit.external },
                            hit.addon.takeIf { it.isNotEmpty() },
                        ).joinToString("  ·  "),
                        Modifier.weight(1f),
                        style = Type.meta.copy(color = Ink.faint, fontSize = 12.sp),
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                    Box(Modifier.padding(start = 8.dp, end = 5.dp).size(6.dp).background(statusTint, CircleShape))
                    Text(status, style = Type.meta.copy(fontSize = 12.sp, color = statusTint, fontWeight = FontWeight.Bold), maxLines = 1)
                }
                // Only what would spoil the stream, on its own line, and only when there is something to say.
                val warning = listOfNotNull(
                    choppy?.let { "Choppy here ($it)" to Ink.danger },
                    if (mbps >= HEAVY_MBPS) "Needs ${mbps.toInt()} Mb/s" to (if (mbps >= TOO_HEAVY_MBPS) Ink.danger else Ink.warn) else null,
                ).firstOrNull()
                warning?.let { (text, color) -> Text(text, Modifier.padding(top = 4.dp), style = Type.meta.copy(fontSize = 11.sp, color = color)) }
            }
            // The download engine is a torrent client; a link is streamed only.
            if (onDownload != null && !hit.direct && !hit.external) Tap(onDownload, Modifier.padding(start = 2.dp), CircleShape) { Lc(L.drawable.lucide_ic_download, Modifier.padding(8.dp), tint = Ink.muted, size = 19.dp) }
            else Spacer(Modifier.width(8.dp))
        }
    }
}

/** A release's quality or kind, as a small pill ahead of its size. */
@Composable
private fun SourceTag(text: String) {
    Text(
        text,
        Modifier.padding(end = 6.dp).background(Ink.text.copy(alpha = 0.09f), RoundedCornerShape(5.dp)).padding(horizontal = 6.dp, vertical = 2.dp),
        style = Type.meta.copy(fontSize = 11.sp, color = Ink.text, fontWeight = FontWeight.SemiBold),
        maxLines = 1,
    )
}

/** "Cinematic": the title's picture, blurred and washed with the page so the words over it read. */
@Composable
private fun CinematicBackdrop(image: ImageBitmap?) {
    val page = Ink.bg
    // Light pages keep dark words: a heavier wash than dark pages need.
    val (top, mid, foot) = if (Ink.isDark) Triple(0.34f, 0.48f, 0.64f) else Triple(0.55f, 0.68f, 0.8f)
    Box(Modifier.fillMaxSize()) {
        androidx.compose.animation.Crossfade(image, animationSpec = tween(320), label = "backdrop") { b ->
            if (b != null) androidx.compose.foundation.Image(b, null, Modifier.fillMaxSize(), contentScale = ContentScale.Crop)
        }
        Box(Modifier.fillMaxSize().background(Brush.verticalGradient(0f to page.copy(alpha = top), 0.55f to page.copy(alpha = mid), 1f to page.copy(alpha = foot))))
    }
}

/** The turned hero melting into the backdrop at its left and foot: the art fades out, rather than a colour painted over it. */
private fun Modifier.featherWide(): Modifier = graphicsLayer { compositingStrategy = CompositingStrategy.Offscreen }.drawWithContent {
    drawContent()
    drawRect(Brush.horizontalGradient(0f to Color.Transparent, 0.25f to Color.Black.copy(alpha = 0.15f), 1f to Color.Black, endX = size.width * 0.55f), blendMode = BlendMode.DstIn)
    drawRect(Brush.verticalGradient(0f to Color.Black, 1f to Color.Transparent, startY = size.height * 0.45f, endY = size.height), blendMode = BlendMode.DstIn)
}

/** The page's picture: its small copy at once, the full one over it as it lands. */
@Composable
internal fun HeroArt(title: Title, modifier: Modifier) = Box(modifier) {
    val full = title.wide
    val small = com.torrentviewer.core.smallArt(full)
    if (small != full) coil3.compose.AsyncImage(small, null, Modifier.fillMaxSize(), contentScale = androidx.compose.ui.layout.ContentScale.Crop)
    Artwork(full, title.title, Modifier.fillMaxSize(), fill = false)
}

/** A tiny copy of the picture, box-blurred: stretched to the screen it is a soft wash. */
private suspend fun blurredBackdrop(context: Context, url: String): ImageBitmap? = runCatching {
    suspend fun load(from: String) = (coil3.SingletonImageLoader.get(context).execute(
        coil3.request.ImageRequest.Builder(context).data(from).size(128).allowHardware(false).build(),
    ).image as? coil3.BitmapImage)?.bitmap
    val bitmap = load(com.torrentviewer.core.smallArt(url)) ?: load(url) ?: return@runCatching null
    kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.Default) {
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
        android.graphics.Bitmap.createBitmap(px, w, h, android.graphics.Bitmap.Config.ARGB_8888).asImageBitmap()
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
