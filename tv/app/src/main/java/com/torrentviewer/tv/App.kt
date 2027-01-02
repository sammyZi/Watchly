package com.torrentviewer.tv

import com.torrentviewer.core.*
import android.net.Uri
import android.os.Build
import androidx.activity.compose.BackHandler
import androidx.annotation.DrawableRes
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.animation.slideOutVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.background
import androidx.compose.foundation.focusGroup
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.ui.focus.focusProperties
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.MutableState
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveableStateHolder
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.blur
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.FocusDirection
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onKeyEvent
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.tween
import androidx.compose.runtime.key
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.focus.focusRestorer
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import com.composables.icons.lucide.R as L
import dev.chrisbanes.haze.hazeEffect
import dev.chrisbanes.haze.hazeSource

enum class Tab(val label: String, @DrawableRes val icon: Int) {
    SEARCH("Search", L.drawable.lucide_ic_search),
    HOME("Home", L.drawable.lucide_ic_house),
    LIBRARY("Library", L.drawable.lucide_ic_history),
    NOTIFICATIONS("Notifications", L.drawable.lucide_ic_bell),
    SETTINGS("Settings", L.drawable.lucide_ic_settings),
}

/** A page opened over the tabs. They stack: a film, its franchise, another film, an actor; Back takes one off. */
private sealed interface Stop {
    val key: String
    data class Film(val title: Title) : Stop { override val key get() = title.imdb }
    data object Orders : Stop { override val key get() = "orders" }
    data class Order(val order: WatchOrder) : Stop { override val key get() = "order:${order.id}" }
    data class Person(val id: Int, val name: String) : Stop { override val key get() = "person:$id" }
    data class Studio(val studio: com.torrentviewer.core.Studio) : Stop { override val key get() = "studio:${studio.key}" }
    data class Genre(val genre: String) : Stop { override val key get() = "genre:$genre" }
    data class Top(val kind: String) : Stop { override val key get() = "top" }
    data object Random : Stop { override val key get() = "random" }
    data object Addons : Stop { override val key get() = "addons" }
    data object Calendar : Stop { override val key get() = "calendar" }
    data class Shelf(val shelf: com.torrentviewer.tv.Shelf) : Stop { override val key get() = "shelf:${shelf.key}" }
}

/** A stremio:// link that wants to add an addon, until the viewer says yes or no. */
private var pendingAddon by mutableStateOf<String?>(null)

/** The TV's own red, Netflix's, lit for across the room: the accent until another is picked. */
val TV_RED = Color(0xFFE50914)

@Composable
fun App(watch: Watch, incoming: MutableState<Uri?>) {
    // The accent picked in Settings, or the TV's own red. Derived, so other settings don't recompose the whole app.
    val settings = com.torrentviewer.core.SettingsStore.value.collectAsState()
    val accent by remember { androidx.compose.runtime.derivedStateOf { settings.value.accent } }
    Ink.accent = if (accent == 0) TV_RED else Color(accent)
    val tinted by remember { androidx.compose.runtime.derivedStateOf { settings.value.tintPages } }
    Ink.tinted = tinted
    MaterialTheme(colorScheme = darkColorScheme(primary = Ink.accent, background = Ink.bg, surface = Ink.surface)) {
        // The one full-screen background. Pages draw none of their own and the window none
        // at all: every extra full-screen fill was another pass for a TV GPU already behind.
        Box(Modifier.fillMaxSize().background(Ink.bg)) {
            Shell(watch, incoming)
            UpdateProgress(watch, Modifier.align(Alignment.TopCenter))
            Toast(watch)
            // An addon decides what the app is offered to play, so one from a link is added only on a yes.
            pendingAddon?.let { link ->
                Sheet(
                    title = "Add this addon?",
                    options = listOf(
                        Option(true, "Add ${addonHost(link) ?: "this addon"}", "Only add addons you trust: it chooses what you are offered to play."),
                        Option(false, "Cancel"),
                    ),
                    selected = null,
                    onPick = { yes ->
                        pendingAddon = null
                        if (yes) AppScope.launch {
                            watch.notes.tryEmit(runCatching { Addons.add(link) }.fold({ "Added ${it.name} — see Settings → Addons" }, { it.message ?: "Couldn't add that addon" }))
                        }
                    },
                    onDismiss = { pendingAddon = null },
                )
            }
        }
    }
}

/** A new version is said once, then waits in Settings, where the remote can reach it. This only shows the download. */
@Composable
private fun UpdateProgress(watch: Watch, modifier: Modifier = Modifier) {
    val release by Updates.release.collectAsState()
    val progress by Updates.progress.collectAsState()
    LaunchedEffect(release) { release?.let { watch.notes.tryEmit("Version ${it.version} is ready — see Settings") } }
    val r = release ?: return
    val p = progress ?: return
    Column(modifier.padding(top = Safe.y).width(420.dp).background(Ink.surface, RoundedCornerShape(14.dp)).padding(horizontal = 18.dp, vertical = 12.dp)) {
        Text("Downloading update", style = Type.body.copy(fontWeight = FontWeight.SemiBold))
        Text("Version ${r.version}  ·  ${(p * 100).toInt()}%", style = Type.meta.copy(color = Ink.faint))
        ProgressLine(p, Modifier.padding(top = 8.dp))
    }
}

/** The date of the legal text last accepted. */
private const val AGREED = "tv:agreed"

/** The first-launch tour has been seen (or skipped). */
private const val TOURED = "tv:toured"

@Composable
private fun Shell(watch: Watch, incoming: MutableState<Uri?>) {
    // Before anything else, for everyone, and again whenever the words change: what was accepted is
    // kept by its date, so a new date in legal.json asks again.
    var accepted by remember { mutableStateOf(Kv.global(AGREED)) }
    if (accepted != Legal.UPDATED) {
        Agreement(changed = accepted != null) {
            if (accepted != null) com.torrentviewer.core.DailyCount.notNew()
            Kv.setGlobal(AGREED, Legal.UPDATED)
            accepted = Legal.UPDATED
        }
        return
    }

    // After the terms: nothing is asked of GitHub until they are accepted.
    val appContext = androidx.compose.ui.platform.LocalContext.current.applicationContext
    LaunchedEffect(Unit) { Updates.check(appContext, BuildConfig.VERSION_NAME, "Watchly-tv-", BuildConfig.DEBUG) }
    androidx.lifecycle.compose.LifecycleResumeEffect(Unit) {
        com.torrentviewer.core.DailyCount.send("tv", BuildConfig.VERSION_NAME, BuildConfig.DEBUG)
        onPauseOrDispose {}
    }
    // Subtitles from OpenSubtitles out of the box, through Stremio's addon.
    LaunchedEffect(Unit) { Addons.seedSubtitles() }
    LaunchedEffect(Unit) { Plugins.refreshIfStale() }

    val profiles by Profiles.list.collectAsState()
    var who by remember { mutableStateOf<Profile?>(null) }
    // An edit to the profile in use — its name, face or colour — shows at once.
    LaunchedEffect(profiles) {
        who = who?.let { w -> profiles.find { it.id == w.id } ?: w }
        // Kids switched on or off for the profile in use: at once, not at the next switch.
        who?.let(Kids::use)
    }
    var switching by remember { mutableStateOf(false) }
    var tab by remember { mutableStateOf(Tab.HOME) }
    var joiningParty by remember { mutableStateOf(false) }
    var stops by remember { mutableStateOf(emptyList<Stop>()) }
    val open = { stop: Stop -> stops = stops + stop }
    /** What a phone asked for with "Play on TV", until its page has begun it. */
    var wanted by remember { mutableStateOf<RemoteHost.Wanted?>(null) }
    val openTitle = { t: Title -> open(Stop.Film(t)) }
    val openOrder = { o: WatchOrder -> open(Stop.Order(o)) }
    val back = { stops = stops.dropLast(1) }
    // A detail page keeps its season and episode while the player is up, and when gone back to.
    val pages = rememberSaveableStateHolder()
    // A new one for another profile, and as kids mode is switched: a kids profile must not inherit a grown-up's
    // rows and hero, nor the reverse.
    val home = remember(who?.id, Kids.on) { HomeState() }

    fun enter(profile: Profile) {
        watch.dropOpening()
        // Before anything is read: every store call below goes through this profile.
        Kv.useProfile(profile.id, profile.isGuest)
        Party.profileName = profile.name
        com.torrentviewer.core.SettingsStore.load()
        History.load()
        SavedStore.load()
        com.torrentviewer.core.Marks.load()
        com.torrentviewer.core.Inbox.load()
        Stremio.load(profile.id, profile.isGuest)
        com.torrentviewer.core.Nuvio.load(profile.id, profile.isGuest)
        com.torrentviewer.core.WATCH_TRACKERS.forEach { it.load(profile.id, profile.isGuest) }
        com.torrentviewer.core.AniList.load(profile.id, profile.isGuest)
        Kids.use(profile)
        who = profile
        switching = false
    }

    // Back from the TV's home screen, another app or the screensaver: asked again, as at a launch, since
    // whoever has the remote now may not be whoever left. A resumed activity kept the last profile, so
    // only a cold start asked. Not over a film on screen: that is somebody coming back to it.
    val lifecycle = androidx.lifecycle.compose.LocalLifecycleOwner.current.lifecycle
    androidx.compose.runtime.DisposableEffect(lifecycle) {
        var away = false
        val observer = androidx.lifecycle.LifecycleEventObserver { _, event ->
            when (event) {
                androidx.lifecycle.Lifecycle.Event.ON_STOP -> away = true
                androidx.lifecycle.Lifecycle.Event.ON_START -> if (away) {
                    away = false
                    if (who != null && watch.phase != Phase.PLAYING) {
                        // The last profile's pages go with it: a kids profile must not land on a grown-up's title.
                        stops = emptyList()
                        tab = Tab.HOME
                        switching = false
                        // Nor on a film still opening for whoever left.
                        watch.dropOpening()
                        who = null
                    }
                }
                else -> Unit
            }
        }
        lifecycle.addObserver(observer)
        onDispose { lifecycle.removeObserver(observer) }
    }

    // Engine failures would otherwise be invisible: the player just goes away.
    LaunchedEffect(Unit) { watch.engine.errors.collect { watch.fail(it) } }
    // An addon's YouTube or outside link: whichever app on the TV takes it.
    val context = androidx.compose.ui.platform.LocalContext.current
    LaunchedEffect(Unit) {
        watch.opens.collect { link ->
            runCatching { context.startActivity(android.content.Intent(android.content.Intent.ACTION_VIEW, android.net.Uri.parse(link))) }
                .onFailure { watch.notes.tryEmit("No app on this TV can open that link") }
        }
    }

    // Another app handed us a torrent, or a stremio:// addon link.
    val opening = rememberCoroutineScope()
    LaunchedEffect(incoming.value, who) {
        val uri = incoming.value ?: return@LaunchedEffect
        if (who == null) return@LaunchedEffect
        incoming.value = null
        // A magnet is anything at all: a kids profile plays only what it can browse to.
        if (Kids.on) return@LaunchedEffect watch.note("A kids profile can't open torrents or addons from other apps.")
        stops = emptyList()
        val raw = uri.toString()
        if (raw.startsWith("stremio://", ignoreCase = true)) {
            // Asked first, over everything: any web page can send one of these links.
            pendingAddon = raw
            return@LaunchedEffect
        }
        if (!isTorrentSource(raw)) return@LaunchedEffect
        // Not in this effect: clearing [incoming] above restarts it, which cancelled the read of the file.
        val owner = who
        opening.launch {
            val path = runCatching { withContext(Dispatchers.IO) { watch.engine.importSource(raw) } }
                .getOrElse { return@launch watch.note(it.message ?: "Couldn't read that file.") }
            if (who?.id != owner?.id) return@launch
            val item = History.put(Item(path, titleOf(raw), System.currentTimeMillis()))
            watch.resume(item)
        }
    }

    // The tour, once, on a fresh install — after the profile, so its genres belong to someone.
    // Anyone with a profile or a library already knows the app.
    var toured by remember { mutableStateOf(Kv.global(TOURED) != null || Profiles.list.value.isNotEmpty() || History.items.value.isNotEmpty()) }
    var whatsNew by remember { mutableStateOf(whatsNewDue(existing = toured)) }

    // Who is watching, decided before anything else — even with one profile, since
    // whoever picked up the remote is not necessarily whoever put it down.
    if (who == null || switching) {
        ProfilesScreen(
            profiles = profiles,
            onPick = ::enter,
            onCancel = if (who != null) ({ switching = false }) else null,
            onRemoved = { if (who?.id == it.id) who = null },
        )
        return
    }
    if (!toured) {
        Welcome {
            Kv.setGlobal(TOURED, "1")
            toured = true
        }
        return
    }

    // A guest opens whatever the party's leader plays — once the viewer has said yes to the party —
    // and again when the leader moves on to the next episode or another film.
    val room = Party.room
    var joinOffer by remember { mutableStateOf<PartyState?>(null) }
    // A guest's "Pick my own source": the film's page, its sources there to choose from.
    var ownFor by remember { mutableStateOf<com.torrentviewer.core.PartyMedia?>(null) }
    LaunchedEffect(ownFor) {
        val m = ownFor ?: return@LaunchedEffect
        com.torrentviewer.core.Meta.title(m.imdb ?: return@LaunchedEffect, m.kind ?: "movie")?.let(openTitle)
        ownFor = null
    }
    LaunchedEffect(room, room?.accepted, room?.ownSource) {
        if (room == null || room.leader) return@LaunchedEffect
        var opened: String? = null
        launch {
            room.ended.collect {
                // Still at the join sheet: it says "closed" itself.
                if (!room.accepted) return@collect
                Party.leave(ended = true)
                joinOffer = null
                watch.notes.tryEmit("The watch party has ended — Rejoin is in Settings → Watch party.")
            }
        }
        // Rejoined a party that has long closed: nothing to wait for.
        launch {
            snapshotFlow { room.over }.collect { over ->
                if (over && room.accepted && opened == null) {
                    Party.leave(ended = true)
                    Party.last = null
                    watch.notes.tryEmit("That watch party has closed.")
                }
            }
        }
        room.states.collect { s ->
            if (!room.accepted) {
                joinOffer = s
                return@collect
            }
            // A guest on a copy of their own picks it on the film's page, not here.
            if (room.ownSource || s.media.file == opened) return@collect
            opened = s.media.file
            watch.openParty(s)
        }
    }

    // A phone's "Play on TV": over a film too, which ends where it is. Not in a watch party, whose film is everyone's.
    androidx.compose.runtime.DisposableEffect(room == null) {
        val play = { w: RemoteHost.Wanted ->
            RemoteHost.film?.at?.invoke()?.takeIf { it > 0 }?.let(watch::savePosition)
            if (watch.phase != Phase.IDLE) watch.exit()
            joiningParty = false
            stops = listOf(Stop.Film(w.title))
            wanted = w
        }
        if (room == null) RemoteHost.watch = play
        onDispose { if (RemoteHost.watch === play) RemoteHost.watch = null }
    }

    if (watch.phase == Phase.PLAYING) {
        PlayerScreen(watch)
        return
    }

    // After an update, or asked for again from Settings.
    if (whatsNew || whatsNewAgain) {
        WhatsNew {
            whatsNewSeen()
            whatsNew = false
            whatsNewAgain = false
        }
        return
    }

    // The phone remote's Home and Search buttons.
    androidx.compose.runtime.DisposableEffect(Unit) {
        val go = { to: String ->
            joiningParty = false
            stops = emptyList()
            tab = if (to == "search") Tab.SEARCH else Tab.HOME
        }
        RemoteHost.go = go
        onDispose { if (RemoteHost.go === go) RemoteHost.go = null }
    }

    val top = stops.lastOrNull()
    BackHandler(top != null) { back() }
    BackHandler(top == null && tab != Tab.HOME) { tab = Tab.HOME }

    val rail = remember { FocusRequester() }
    /** The page as one focus group that remembers its last card — where Right from the rail goes. */
    val page = remember { FocusRequester() }
    val focusManager = LocalFocusManager.current
    // What the rail and the panels opened from here frost over: the page.
    val pageHaze = dev.chrisbanes.haze.rememberHazeState()
    var railOpen by remember { mutableStateOf(false) }
    // The page feeds the frost only while something frosts it: a haze source draws the whole page into a layer
    // every frame, and this TV's GPU lagged scrolling Home with it always on.
    val frost = railOpen || watch.choose != null || joinOffer != null || Party.room?.let { !it.leader && !it.accepted && it.over } == true
    // Focus handed back to the app (a TV keyboard closing) returns where it was, not to the first stop: the rail.
    Box(Modifier.fillMaxSize().focusRestorer(page).focusGroup()) {
        // One page at a time, and no fade: a page's alpha draws the whole screen offscreen for
        // every frame of it, which this TV's GPU can't do at speed, just as the page is busiest.
        val pageKey = top?.key ?: tab.name
        key(pageKey) {
        // One focus ring per page, gliding from card to card; the rail, the player and the sheets keep their own.
        // Per page, not one for all: opening a film, Home's card let go of the ring just as Play took it,
        // so it glided in from where that card was instead of appearing on Play.
        val focusRing = rememberFocusRing()
        androidx.compose.runtime.CompositionLocalProvider(LocalFocusRing provides focusRing) {
            Box(
                Modifier.fillMaxSize()
                    // The ring glides only where the remote moved it; see FocusRing.moved.
                    .onPreviewKeyEvent { e ->
                        if (e.type == KeyEventType.KeyDown && (e.key == Key.DirectionLeft || e.key == Key.DirectionRight || e.key == Key.DirectionUp || e.key == Key.DirectionDown)) focusRing?.moved()
                        false
                    }
                    // The pages only: the player counts a held arrow's repeats to seek faster.
                    .pacedArrows()
                    .focusRequester(page)
                    .focusRestorer()
                    .focusGroup()
                    // Left off the edge of a page always reaches the rail, whatever lies between.
                    .onPreviewKeyEvent { e ->
                        if (top != null || e.type != KeyEventType.KeyDown || e.key != Key.DirectionLeft) return@onPreviewKeyEvent false
                        if (!focusManager.moveFocus(FocusDirection.Left)) runCatching { rail.requestFocus() }
                        true
                    }
                    // An arrow with nothing that way stops here. Passed on, the system looked for somewhere
                    // else to put the focus: Down under the last source of a film came round to Play at the top.
                    // After whatever has the focus has had the key — a text box moves its cursor with these.
                    .onKeyEvent { e ->
                        val way = when (e.key) {
                            Key.DirectionUp -> FocusDirection.Up
                            Key.DirectionDown -> FocusDirection.Down
                            Key.DirectionRight -> FocusDirection.Right
                            else -> return@onKeyEvent false
                        }
                        if (e.type == KeyEventType.KeyDown) focusManager.moveFocus(way)
                        true
                    }
                    // Last in the chain, so turning it on and off leaves the focus nodes above alone.
                    .then(if (frost) Modifier.hazeSource(pageHaze) else Modifier),
            ) {
                if (top != null) {
                    // A page opening, or the one under it coming back, fades up from just under full size —
                    // the phone's transition, on the incoming page alone: the TV's GPU can't afford two at once.
                    androidx.compose.runtime.key(stops.size, top.key) {
                        val shown = remember { androidx.compose.animation.core.Animatable(0f) }
                        LaunchedEffect(Unit) { shown.animateTo(1f, tween(220, easing = androidx.compose.animation.core.FastOutSlowInEasing)) }
                        Box(Modifier.fillMaxSize().graphicsLayer {
                            alpha = shown.value
                            scaleX = 0.97f + 0.03f * shown.value
                            scaleY = scaleX
                        }) {
                            pages.SaveableStateProvider(top.key) {
                                when (top) {
                                    is Stop.Film -> DetailScreen(top.title, watch, onBack = back, onOrder = openOrder, onOpen = openTitle, onPerson = { open(Stop.Person(it.id, it.name)) }, onStudio = { open(Stop.Studio(it)) }, onAddons = { open(Stop.Addons) }, wanted = wanted?.takeIf { it.title.imdb == top.title.imdb }, onBegun = { wanted = null })
                                    Stop.Addons -> AddonsScreen()
                                    Stop.Orders -> WatchOrdersScreen(onOpen = openOrder)
                                    is Stop.Order -> WatchOrderScreen(top.order, onOpen = openTitle)
                                    is Stop.Person -> PersonScreen(top.id, top.name, onOpen = openTitle)
                                    is Stop.Studio -> StudioScreen(top.studio, onOpen = openTitle)
                                    is Stop.Genre -> GenreScreen(top.genre, onOpen = openTitle)
                                    is Stop.Top -> TopScreen(top.kind, onOpen = openTitle)
                                    Stop.Random -> PressMeScreen(onOpen = openTitle)
                                    Stop.Calendar -> CalendarScreen(home.upcoming, onOpen = openTitle)
                                    is Stop.Shelf -> ShelfScreen(top.shelf, onOpen = openTitle)
                                }
                            }
                        }
                    }
                } else {
                    when (tab) {
                        Tab.HOME -> androidx.compose.runtime.key(home) { HomeScreen(home, watch, onOpen = openTitle, onTop = { open(Stop.Top(it)) }, onStudio = { open(Stop.Studio(it)) }, onShelf = { open(Stop.Shelf(it)) }, onCalendar = { open(Stop.Calendar) }) }
                        // Kept while a title found by it is open, and gone back to.
                        Tab.SEARCH -> pages.SaveableStateProvider("search:${who?.id}") { SearchScreen(watch, onOpen = openTitle, onStudio = { open(Stop.Studio(it)) }, onGenre = { open(Stop.Genre(it)) }) }
                        Tab.LIBRARY -> LibraryScreen(watch, who!!, onOpen = openTitle, onCalendar = { open(Stop.Calendar) })
                        Tab.NOTIFICATIONS -> NotificationsScreen(onOpen = openTitle)
                        Tab.SETTINGS -> SettingsScreen(who!!, onSwitchProfile = { switching = true }, onEditHome = { home.editing = true; tab = Tab.HOME })
                    }
                }
            }
        }
        FocusRingLayer(focusRing)
        }
        EpisodeAlertsLoop(who?.id) { watch.notes.tryEmit(it) }
        val settingsNow by com.torrentviewer.core.SettingsStore.value.collectAsState()
        // Joining by code, from the rail: not three pages into Settings.
        val canJoin = Party.available && settingsNow.partyOn && !com.torrentviewer.core.Kids.on && Party.room == null
        if (top == null) NavRail(tab, who!!, rail, page, onTab = { tab = it }, onProfile = { switching = true }, haze = pageHaze, onOpen = { railOpen = it }, onJoin = if (canJoin) ({ joiningParty = true }) else null,
            // Not for kids: it picks from every film there is. Back lands on it again; the other pages take the remote themselves.
            onRandom = if (Kids.on) null else ({ if (tab == Tab.HOME) home.restore = "rail"; com.torrentviewer.core.PressMe.clear(); open(Stop.Random) }),
            landing = home.restore == "rail", onLanded = { home.restore = null })
        if (joiningParty) JoinPartyScreen(who!!) { joiningParty = false }

        if (watch.phase == Phase.INSPECTING) Opening(watch)

        watch.choose?.let { (item, meta) ->
            Sheet(
                title = "Which file?",
                haze = pageHaze,
                options = meta.files.filter { it.isVideo }.map { Option(it.index, it.name, bytes(it.size)) },
                selected = null,
                empty = "This torrent holds no video.",
                onPick = { watch.pick(item, meta, it) },
                onDismiss = { watch.dismissChoice() },
            )
        }

        // An invite for a party that has ended or has no one in it: say so, rather than wait for ever.
        Party.room?.takeIf { !it.leader && !it.accepted && it.over }?.let {
            Sheet(
                title = "This watch party is closed",
                haze = pageHaze,
                options = listOf(Option(true, "Close", "Its host has left, or ended it. Ask them for a new link.")),
                selected = null,
                onPick = { Party.leave() },
                onDismiss = { Party.leave() },
            )
        }

        // What an invite would play, shown and asked about before anything starts.
        joinOffer?.takeIf { Party.room?.over != true }?.let { s ->
            val r = Party.room
            if (r == null || r.leader) {
                joinOffer = null
                return@let
            }
            Sheet(
                title = "Join ${s.by.ifBlank { "this" }}'s watch party?",
                haze = pageHaze,
                options = listOfNotNull(
                    Option(0, "Join and watch ${s.media.title}", "${maxOf(r.people, r.members.size)} watching · ${if (s.playing) "playing" else "paused"} at ${clock(s.pos)}"),
                    // The leader's torrent may be slow here: any release of the same film keeps in step.
                    if (s.media.imdb != null) Option(1, "Pick my own source", "Another release of ${s.media.title}, kept in step") else null,
                    Option(2, "Not now"),
                ),
                selected = null,
                onPick = { pick ->
                    joinOffer = null
                    when (pick) {
                        0 -> r.accepted = true
                        1 -> {
                            r.ownSource = true
                            r.accepted = true
                            ownFor = s.media
                        }
                        else -> Party.leave()
                    }
                },
                onDismiss = {
                    joinOffer = null
                    Party.leave()
                },
            )
        }
    }
}

/**
 * The navigation rail. Floats over the page so a backdrop runs the full width, and
 * opens with labels only while the remote is in it.
 */
@Composable
private fun NavRail(tab: Tab, who: Profile, current: FocusRequester, page: FocusRequester, onTab: (Tab) -> Unit, onProfile: () -> Unit, haze: dev.chrisbanes.haze.HazeState? = null, onOpen: (Boolean) -> Unit = {}, onJoin: (() -> Unit)? = null, onRandom: (() -> Unit)? = null, landing: Boolean = false, onLanded: () -> Unit = {}) {
    var focused by remember { mutableStateOf(false) }
    /** Snapping shut to hand focus to the page: the open rail lies over the page's
     *  first column, so focus search from it found nothing to the right. */
    var leaving by remember { mutableStateOf(false) }
    val open = focused && !leaving
    LaunchedEffect(open) { onOpen(open) }
    val animated by animateDpAsState(if (open) 230.dp else NAV_W, Motion.spatial(), label = "rail")
    val width = if (leaving) NAV_W else animated
    val scope = rememberCoroutineScope()
    fun leave() {
        leaving = true
        scope.launch {
            // Two frames: one to lay the collapsed rail out, one for focus to see it.
            withFrameNanos { }
            withFrameNanos { }
            // Straight back to the card that was left, not a geometric guess from the rail. Only if the rail
            // still has it: a new page may have taken it already — Search's box, whose keyboard this shut again.
            if (focused) runCatching { page.requestFocus() }
            leaving = false
        }
    }
    // Open, it frosts the page behind it, the frost fading out towards the page as the shade does.
    val page = Ink.bg
    Box(
        Modifier.fillMaxHeight().width(if (open) 640.dp else NAV_W + 24.dp)
            .then(
                if (open && haze != null) Modifier.hazeEffect(haze) {
                    backgroundColor = page
                    tints = emptyList()
                    blurRadius = 28.dp
                    // No grain: Haze's noise read as dots over the page.
                    noiseFactor = 0f
                    // Half resolution: this TV's GPU, which an offscreen page every frame already strained.
                    inputScale = dev.chrisbanes.haze.HazeInputScale.Fixed(0.5f)
                    mask = Brush.horizontalGradient(0f to Color.Black, 0.5f to Color.Black, 1f to Color.Transparent)
                } else Modifier,
            )
            .background(
                if (open && haze != null) Brush.horizontalGradient(0f to page.copy(alpha = 0.72f), 0.45f to page.copy(alpha = 0.55f), 1f to Color.Transparent)
                else if (open) Brush.horizontalGradient(0f to page, 0.45f to page.copy(alpha = 0.9f), 1f to Color.Transparent)
                else Brush.horizontalGradient(0f to page.copy(alpha = 0.85f), 1f to Color.Transparent),
            ),
    ) {
        Column(
            Modifier.width(width).fillMaxHeight().padding(start = 14.dp, top = Safe.y, bottom = Safe.y)
                .onPreviewKeyEvent { e ->
                    if (e.type == KeyEventType.KeyDown && e.key == Key.DirectionRight) {
                        leave()
                        true
                    } else {
                        false
                    }
                }
                .onFocusChanged { focused = it.hasFocus }
                .focusRestorer(current)
                .focusGroup(),
            verticalArrangement = Arrangement.spacedBy(6.dp),
        ) {
            Focusable(onProfile, Modifier.padding(bottom = 26.dp), RoundedCornerShape(10.dp), 1.08f) { focused ->
                Row(Modifier.padding(4.dp), verticalAlignment = Alignment.CenterVertically) {
                    Avatar(who, 36.dp)
                    if (open) {
                        Spacer(Modifier.width(14.dp))
                        Text(who.name, style = Type.label.copy(color = if (focused) Ink.text else Ink.muted, fontWeight = FontWeight.SemiBold), maxLines = 1)
                    }
                }
            }
            Spacer(Modifier.weight(1f))
            val unread = unreadNotifications()
            Tab.entries.forEach { t ->
                val on = t == tab
                Focusable(
                    // Choosing a page goes into it, and the rail closes behind.
                    onClick = {
                        onTab(t)
                        leave()
                    },
                    modifier = Modifier.fillMaxWidth(),
                    shape = RoundedCornerShape(8.dp),
                    scale = 1f,
                    ring = false,
                    requester = if (on) current else null,
                ) { focused ->
                    val tint = when {
                        focused -> Color.Black
                        on -> Ink.text
                        else -> Ink.faint
                    }
                    Row(
                        Modifier.background(if (focused) Color.White else Color.Transparent).height(44.dp).fillMaxWidth().padding(horizontal = 12.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Box {
                            Lc(t.icon, tint = tint, size = 21.dp)
                            // Something unseen in Notifications: a dot on the bell, in the accent.
                            if (t == Tab.NOTIFICATIONS && unread > 0) Box(Modifier.align(Alignment.TopEnd).size(8.dp).clip(androidx.compose.foundation.shape.CircleShape).background(Ink.accent))
                        }
                        if (open) {
                            Spacer(Modifier.width(16.dp))
                            Text(if (t == Tab.NOTIFICATIONS && unread > 0) "${t.label} ($unread)" else t.label, style = Type.label.copy(color = tint, fontWeight = if (on || focused) FontWeight.Bold else FontWeight.Medium))
                        }
                    }
                    // The red tick on the page you are on.
                    if (on && !focused) Box(Modifier.align(Alignment.CenterStart).width(3.dp).height(20.dp).clip(RoundedCornerShape(2.dp)).background(Ink.accent))
                }
            }
            // Under the pages, apart from them: actions, not places. The page one opens takes focus itself.
            if (onRandom != null || onJoin != null) Box(Modifier.padding(vertical = 8.dp, horizontal = 12.dp).fillMaxWidth().height(1.dp).background(Ink.stroke))
            onRandom?.let { random ->
                val button = remember { FocusRequester() }
                RailAction("Can't decide?", L.drawable.lucide_ic_dices, open, random, button)
                if (remember { landing }) {
                    button.claim()
                    LaunchedEffect(Unit) { onLanded() }
                }
            }
            onJoin?.let { join -> RailAction("Join a party", L.drawable.lucide_ic_users, open, { join(); leave() }) }
            Spacer(Modifier.weight(1.4f))
        }
    }
}

@Composable
private fun RailAction(label: String, @DrawableRes icon: Int, open: Boolean, onClick: () -> Unit, requester: FocusRequester? = null) =
    Focusable(onClick, Modifier.fillMaxWidth(), RoundedCornerShape(8.dp), scale = 1f, ring = false, requester = requester) { focused ->
        Row(
            Modifier.background(if (focused) Color.White else Color.Transparent).height(44.dp).fillMaxWidth().padding(horizontal = 12.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Lc(icon, tint = if (focused) Color.Black else Ink.accent, size = 21.dp)
            if (open) {
                Spacer(Modifier.width(16.dp))
                Text(label, style = Type.label.copy(color = if (focused) Color.Black else Ink.text, fontWeight = FontWeight.SemiBold))
            }
        }
    }

/** Resolving a torrent is a DHT round trip — seconds. Say so, over the title's own art. */
@Composable
private fun Opening(watch: Watch) {
    BackHandler { watch.cancel() }
    val title = watch.title
    Box(Modifier.fillMaxSize().background(Color.Black)) {
        title?.art?.let {
            Artwork(it, title.title, Modifier.fillMaxSize().then(if (Build.VERSION.SDK_INT >= 31) Modifier.blur(18.dp) else Modifier))
        }
        Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.7f)))
        Column(Modifier.align(Alignment.Center), horizontalAlignment = Alignment.CenterHorizontally) {
            if (title != null) TitleMark(title, Modifier.widthIn(max = 460.dp).padding(bottom = 28.dp), maxHeight = 96.dp)
            Spinner()
            Text("Opening…", Modifier.padding(top = 18.dp), style = Type.title)
            Text("Finding peers and reading the file list", Modifier.padding(top = 4.dp), style = Type.meta)
        }
    }
}

@Composable
private fun Toast(watch: Watch) {
    var note by remember { mutableStateOf<String?>(null) }
    LaunchedEffect(Unit) {
        watch.notes.collect {
            note = it
            launch {
                delay(7000)
                if (note == it) note = null
            }
        }
    }
    Box(Modifier.fillMaxSize().padding(bottom = Safe.y, end = Safe.x), contentAlignment = Alignment.BottomEnd) {
        AnimatedVisibility(note != null, enter = fadeIn() + slideInVertically { it / 2 }, exit = fadeOut() + slideOutVertically { it / 2 }) {
            Row(
                Modifier.widthIn(max = 520.dp).clip(RoundedCornerShape(10.dp)).background(Ink.surface2).padding(horizontal = 18.dp, vertical = 14.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Lc(L.drawable.lucide_ic_circle_alert, tint = Ink.accent, size = 20.dp)
                Spacer(Modifier.width(12.dp))
                Text(note.orEmpty(), style = Type.label)
            }
        }
    }
}

data class Option<T>(val value: T, val label: String, val hint: String? = null)

/**
 * A choice, down the right edge. Cycling in place would give the viewer no way to
 * see what the options were.
 */
@Composable
fun <T> Sheet(
    title: String,
    options: List<Option<T>>,
    selected: T?,
    onPick: (T) -> Unit,
    onDismiss: () -> Unit,
    /** Ticked, where several can be; [selected] is then null. */
    ticked: Set<T> = emptySet(),
    empty: String? = null,
    busy: Boolean = false,
    /** The page this panel sits beside, to frost over; none, the solid panel. Never a source the panel is inside. */
    haze: dev.chrisbanes.haze.HazeState? = null,
) {
    BackHandler(onBack = onDismiss)
    val first = remember { FocusRequester() }
    var shown by remember { mutableStateOf(false) }
    LaunchedEffect(Unit) { shown = true }
    val surface = Ink.surface
    Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.45f)), contentAlignment = Alignment.CenterEnd) {
        AnimatedVisibility(shown, enter = slideInHorizontally(Motion.spatial()) { it } + fadeIn(), exit = slideOutHorizontally { it } + fadeOut()) {
            Column(
                Modifier.fillMaxHeight().width(440.dp)
                    // While it is up the remote stays in it: focus that slipped out landed on the
                    // player behind, and OK there paused or sought instead of picking. Back closes it.
                    .focusProperties { onExit = { cancelFocusChange() } }
                    .focusGroup()
                    .then(
                        if (haze == null) Modifier.background(Brush.horizontalGradient(listOf(surface.copy(alpha = 0.96f), Color(0xF2101010))))
                        else Modifier.hazeEffect(haze) {
                            backgroundColor = surface
                            tints = listOf(dev.chrisbanes.haze.HazeTint(surface.copy(alpha = 0.74f)))
                            blurRadius = 28.dp
                            noiseFactor = 0f
                            inputScale = dev.chrisbanes.haze.HazeInputScale.Fixed(0.5f)
                        },
                    )
                    .padding(start = 28.dp, end = Safe.x, top = Safe.y + 8.dp, bottom = Safe.y),
            ) {
                Text(title, style = Type.display.copy(fontSize = 24.sp), modifier = Modifier.padding(bottom = 18.dp))
                when {
                    busy && options.isEmpty() -> Box(Modifier.fillMaxWidth().padding(top = 40.dp), contentAlignment = Alignment.Center) { Spinner(size = 44.dp) }
                    options.isEmpty() -> Note(empty ?: "Nothing to choose from.")
                    else -> {
                        val start = options.indexOfFirst { it.value == selected }.coerceAtLeast(0)
                        // Opened at the selected row: a lazy list only builds what is on screen, and a
                        // row further down (Croatian, in the subtitle languages) had nothing to focus.
                        val list = rememberLazyListState(initialFirstVisibleItemIndex = (start - 3).coerceAtLeast(0))
                        LazyColumn(state = list, verticalArrangement = Arrangement.spacedBy(4.dp), modifier = Modifier.focusRestorer(first)) {
                            itemsIndexed(options) { i, option ->
                                val on = option.value == selected || option.value in ticked
                                Focusable(
                                    onClick = { onPick(option.value) },
                                    modifier = Modifier.fillMaxWidth(),
                                    shape = RoundedCornerShape(8.dp),
                                    scale = 1.02f,
                                    ring = false,
                                    requester = if (i == start) first else null,
                                ) { focused ->
                                    Row(
                                        Modifier.background(if (focused) Color.White else Color.Transparent).fillMaxWidth().padding(horizontal = 16.dp, vertical = 12.dp),
                                        verticalAlignment = Alignment.CenterVertically,
                                    ) {
                                        Box(Modifier.size(22.dp)) {
                                            if (on) Lc(L.drawable.lucide_ic_check, tint = if (focused) Color.Black else Ink.text, size = 20.dp)
                                        }
                                        Spacer(Modifier.width(12.dp))
                                        Column(Modifier.weight(1f)) {
                                            Text(
                                                option.label,
                                                style = Type.label.copy(color = if (focused) Color.Black else if (on) Ink.text else Ink.muted, fontWeight = if (on) FontWeight.Bold else FontWeight.Medium),
                                                maxLines = 2,
                                                overflow = TextOverflow.Ellipsis,
                                            )
                                            option.hint?.let { Text(it, style = Type.meta.copy(color = if (focused) Color.Black.copy(alpha = 0.6f) else Ink.faint), maxLines = 1, overflow = TextOverflow.Ellipsis) }
                                        }
                                    }
                                }
                            }
                            if (busy) item { Box(Modifier.fillMaxWidth().padding(16.dp), contentAlignment = Alignment.Center) { Spinner(size = 28.dp) } }
                        }
                        first.claim()
                    }
                }
            }
        }
    }
}

