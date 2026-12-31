package com.torrentviewer.tv

import com.torrentviewer.core.*
import android.os.Build
import android.util.Log
import android.view.KeyEvent
import androidx.activity.compose.BackHandler
import androidx.annotation.DrawableRes
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.LinearOutSlowInEasing
import androidx.compose.animation.core.spring
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.wrapContentHeight
import androidx.compose.foundation.layout.wrapContentSize
import androidx.compose.ui.focus.focusProperties
import androidx.compose.ui.platform.LocalContext
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.snapshotFlow
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.graphics.TransformOrigin
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.flow.first
import kotlin.math.roundToInt
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.animation.slideOutVertically
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.basicMarquee
import androidx.compose.foundation.clickable
import androidx.compose.foundation.focusGroup
import androidx.compose.foundation.focusable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableDoubleStateOf
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.MutableState
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.blur
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.focusRestorer
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.DpSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.videolan.libvlc.MediaPlayer
import java.text.DateFormat
import java.util.Date
import kotlin.math.abs
import com.composables.icons.lucide.R as L

/** How long the controls stay up after the last press. */
private const val HIDE_MS = 5000L
/** Paused with the controls down this long, the "You're watching" card fades up. */
private const val PAUSE_CARD_MS = 800L
private const val SKIP = 10
private val RATES = listOf(0.5f, 0.75f, 1f, 1.25f, 1.5f, 2f)
private val SCALES = listOf(
    MediaPlayer.ScaleType.SURFACE_BEST_FIT to "Best fit",
    MediaPlayer.ScaleType.SURFACE_FIT_SCREEN to "Zoom to fill",
    MediaPlayer.ScaleType.SURFACE_FILL to "Stretch",
    MediaPlayer.ScaleType.SURFACE_16_9 to "16:9",
    MediaPlayer.ScaleType.SURFACE_4_3 to "4:3",
    MediaPlayer.ScaleType.SURFACE_ORIGINAL to "Original",
)

/** The Up Next card appears this many seconds before the end and counts down. */
private const val UP_NEXT_SECONDS = 30
/** Next pressed this far in counts the episode watched: see goNext. */
private const val NEXT_FINISHES = 0.7
/** How long an episode that hasn't shown a picture yet ignores Next. */
private const val NEXT_SETTLE_MS = 8_000L

/** Sleep timer steps, in minutes; -1 is "at the end of this episode" — the phone's. */
private val SLEEP = listOf(0, 15, 30, 60, -1)

private fun sleepLabel(step: Int, ends: Long) = when {
    SLEEP[step] == 0 -> "Off"
    SLEEP[step] < 0 -> "End of episode"
    else -> "${maxOf(1L, (ends - System.currentTimeMillis() + 59_999) / 60_000)} min left"
}

/** Presses of ‹ › commit after this pause, the way a TV remote expects. */
private const val SCRUB_COMMIT_MS = 700L

/**
 * No frame this long means stalled. The stream blocks inside the socket read, below
 * anything libVLC reports — a clock that stops is the only signal there is.
 */
private const val STALL_MS = 1200L

/**
 * A seek that has not landed. libVLC goes on reporting the old time until it does, and
 * each report dragged the bar back to where the viewer had just left.
 */
private class Seeking(val target: Double, val from: Double, val since: Long, val connections: Long)

/** A seek with no new connection and the player still starved this long reopens the stream. */
private const val SEEK_CHECK_MS = 2500L

/** The bar stops holding a seek target this long after it, landed or not. */
private const val SEEK_HOLD_MS = 45_000L

/** Seeks further than this also aim the torrent at the target before libVLC asks for it. */
private const val AIM_SECONDS = 30.0

/** A stream that ends this far from its runtime gave up; reopen it, at most this many times. */
private const val EARLY_END_SECONDS = 60.0
private const val MAX_RECOVERIES = 3
/** Played this far on from where it was reopened, a stream is well again. */
private const val RECOVERED_SECONDS = 5

/** Held ‹ › walks up these: ten seconds for a tap, two minutes once hunting for a scene. */
private fun stepFor(repeat: Int) = when {
    repeat < 3 -> 10
    repeat < 8 -> 30
    repeat < 16 -> 60
    else -> 120
}

/** libVLC's own buffer by bitrate; three seconds rides out a torrent's bursts. */
private fun cacheMsFor(bytesPerSecond: Double) = if (bytesPerSecond > 4_000_000) 6000 else 3000

private fun delta(seconds: Double): String {
    val n = abs(seconds).toLong()
    return "${if (seconds < 0) "−" else "+"}${n / 60}:%02d".format(n % 60)
}

private enum class Band { SLIDER, TRANSPORT }

private enum class Panel { TRACKS, SPEED, ASPECT, FIND, LANG, EPISODES, PARTY, SOURCES, MORE, CHAPTERS, EQUALIZER }

@Composable
fun PlayerScreen(watch: Watch) {
    // The sleep timer outlives the episode, as on the phone: a timed one still pauses the next.
    val sleep = remember { mutableIntStateOf(0) }
    val sleepEnds = remember { mutableLongStateOf(0L) }
    /** Episodes that came on by themselves since the remote was last touched: see [STILL_AFTER]. */
    val untouched = remember { mutableIntStateOf(0) }
    // Everything else resets per file — a new episode is a new player.
    key(watch.playId) { Player(watch, sleep, sleepEnds, untouched) }
}

@Composable
private fun Player(watch: Watch, sleepState: MutableState<Int>, sleepEndsState: MutableState<Long>, untouched: MutableState<Int>) {
    val context = LocalContext.current
    val engine = watch.engine
    val scope = rememberCoroutineScope()
    val ready by engine.ready.collectAsState()
    // A State, not a value: read where it is shown, so a tick does not recompose the player.
    val progressState = engine.progress.collectAsState()
    val title = watch.title
    val file = watch.playingFile
    // Again once the show's episode list is in: opened before it, the file looked like no episode at all.
    val episode = remember(file, title) { watch.playingEpisode(file) }
    val next = watch.next
    /** No next file in this torrent: the show's next episode, found online when asked for, as on the phone. */
    val onlineNext = remember(title, episode, next) {
        if (next != null || title == null || episode == null) null
        else title.episodes.indexOfFirst { it.id == episode.id }.takeIf { it >= 0 }?.let { title.episodes.getOrNull(it + 1) }
            // One not out yet has nothing to find.
            ?.takeIf { it.isOut() }
    }
    val hasNext = next != null || onlineNext != null
    val nextEpisode = remember(next, title) { watch.episodeOf(next) } ?: onlineNext
    /** The next one's name and picture give something away, and the viewer asked for neither. */
    val hideNext = SettingsStore.value.collectAsState().value.hideSpoilers
    val startAt = remember { watch.startAt() }
    val bitrate = remember { file?.size?.let { size -> watch.item?.durations?.get(watch.playingIndex)?.takeIf { it > 0 }?.let { size / it } } ?: 0.0 }

    val view = remember { mutableStateOf<Video?>(null) }
    /** Media3 unless the setting asks for VLC, or Media3 has already given up on this file — now or any time before. */
    var vlc by remember { mutableStateOf(SettingsStore.value.value.vlcPlayer || file?.let { NeedsVlc.has(it.name, it.size) } == true) }
    var paused by remember { mutableStateOf(false) }
    var at by remember { mutableDoubleStateOf(startAt) }
    /** Where Media3 gave up and VLC took over, until VLC gets past it. */
    var gaveUpAt by remember { mutableStateOf<Double?>(null) }
    var duration by remember { mutableDoubleStateOf(0.0) }
    var loaded by remember { mutableStateOf(false) }
    var buffering by remember { mutableStateOf(true) }
    var controls by remember { mutableStateOf(false) }
    var band by remember { mutableStateOf(Band.TRANSPORT) }
    var panel by remember { mutableStateOf<Panel?>(null) }
    var info by remember { mutableStateOf(false) }
    /** Fetch all of the film ahead, not the next five minutes: kept for the next one. */
    var wholeFile by remember { mutableStateOf(SettingsStore.value.value.wholeFile.also { engine.wholeFile = it }) }
    var stats by remember { mutableStateOf<Stats?>(null) }
    /** Bytes downloaded straight on from the playhead; -1 when it isn't a torrent. */
    var ahead by remember { mutableStateOf(-1L) }
    var tracks by remember { mutableStateOf<Tracks?>(null) }
    var subtitle by remember { mutableStateOf<Int?>(null) }
    var audio by remember { mutableStateOf<Int?>(null) }
    /** Audio, subtitles: the preferred language already tried, or the viewer already chose. */
    val langDone = remember { booleanArrayOf(false, false) }
    /** What was on when the other player took over, until that one has listed as much: its [Tracks.spuId] and [Tracks.audioId]. */
    var kept by remember { mutableStateOf<Tracks?>(null) }
    // Kept, as on the phone: each episode started again at normal speed and best fit.
    var rate by remember { mutableFloatStateOf(SettingsStore.value.value.playbackRate) }
    var scale by remember { mutableIntStateOf(SCALES.indexOfFirst { it.second == SettingsStore.value.value.playerScale }.coerceAtLeast(0)) }
    var noNext by remember { mutableStateOf(false) }
    /** Played to its end, and waiting on the next one's sources: with none found it is over. */
    var ended by remember { mutableStateOf(false) }
    var scrub by remember { mutableStateOf<Double?>(null) }
    var hudAt by remember { mutableLongStateOf(0L) }
    var hud by remember { mutableStateOf<String?>(null) }
    var external by remember { mutableStateOf(watch.savedSubs()) }
    /** Subtitles shown this much later (negative: earlier), as on the phone. */
    var subDelay by remember { mutableLongStateOf(0L) }
    /** The line a press last moved, never moved again by the next: see SubtitleSync.match. */
    var syncedLine by remember { mutableStateOf<Long?>(null) }
    var syncNote by remember { mutableStateOf<String?>(null) }
    /** Index into [SLEEP], and when a timed one runs out: [PlayerScreen]'s, so they carry into the next episode. */
    var sleep by sleepState
    var sleepEnds by sleepEndsState
    var found by remember { mutableStateOf<List<Sub>?>(null) }
    var finding by remember { mutableStateOf(false) }
    var advanced by remember { mutableStateOf(false) }
    val openedAt = remember { android.os.SystemClock.elapsedRealtime() }
    var chapters by remember { mutableStateOf<List<Chapter>>(emptyList()) }
    /** The episode is over, and whether anyone is still there is being asked. */
    var askStill by remember { mutableStateOf(false) }
    var nightMode by remember { mutableStateOf(SettingsStore.value.value.nightMode) }
    val eqGains = SettingsStore.value.collectAsState().value.eqGains
    LaunchedEffect(eqGains) { view.value?.equalizer = eqGains }
    /** What the sound comes out of, null for the TV's own speakers, and how much later than the picture it plays there. */
    var soundTo by remember { mutableStateOf<String?>(null) }
    var audioDelay by remember { mutableLongStateOf(0L) }
    /** Handed to the app picked in Settings instead of playing here. */
    var outside by remember { mutableStateOf(SettingsStore.value.value.externalPlayer.takeIf { it.isNotEmpty() && Party.room == null }) }

    val root = remember { FocusRequester() }
    /** Whether the bar holds focus — plain, read only by the focus retry. */
    val controlFocus = remember { booleanArrayOf(false) }
    val waiting = ready == null || !loaded
    val slider = remember { FocusRequester() }
    val playButton = remember { FocusRequester() }

    // Not state: the hide timer reads it when it wakes. As state, every key press
    // recomposed the whole player, which is what made moving between buttons judder.
    val lastInput = remember { longArrayOf(0L) }
    fun touch() {
        lastInput[0] = System.currentTimeMillis()
    }

    var flash by remember { mutableStateOf<Flash?>(null) }
    /** Taps in a row in one direction add up to one running total. */
    fun flashSeek(seconds: Int, total: Boolean = false) {
        val now = System.currentTimeMillis()
        val prev = flash
        val sum = when {
            total -> seconds
            prev != null && now - prev.id < 1000 && (prev.seconds < 0) == (seconds < 0) -> prev.seconds + seconds
            else -> seconds
        }
        if (sum != 0) flash = Flash(sum, now)
    }

    fun say(text: String) {
        hud = text
        hudAt = System.currentTimeMillis()
    }

    fun show(into: Band = Band.TRANSPORT) {
        if (!controls) band = into
        controls = true
        touch()
    }

    fun hide() {
        controls = false
        touch()
    }

    /** Back out of a panel goes straight to the picture: the controls under it took a second Back. */
    fun closePanel() {
        panel = null
        hide()
    }

    /** The watch party this TV is in, if any, and its side of this player — the phone's code: core/PartyDriver. */
    val room = Party.room
    val wp = remember { PartyDriver(watch) }
    val guest = wp.guest

    /** Before the other player takes over mid-film: the subtitle and sound that were on, found again in its own list. */
    fun handOver() {
        kept = tracks?.copy(spuId = subtitle ?: -1, audioId = audio ?: -1)
        if (tracks == null) langDone.fill(false)
        // Track ids are the backend's own.
        tracks = null
        subtitle = null
        audio = null
    }

    fun togglePause() {
        val v = view.value ?: return
        // In a party, Play and Pause may be the party's: asked, or "go on without them".
        if (wp.onTogglePause()) return
        v.setPaused(!v.isPaused)
        paused = v.isPaused
    }

    /** Timing: Media3 can only hold subtitles back, so earlier switches to VLC, picked up where the film is. */
    fun setDelay(ms: Long) {
        engine.note("player: subtitle delay set to ${ms}ms")
        subDelay = ms
        if (view.value?.setSubtitleDelay(ms) == false) {
            say("Switching to VLC to bring subtitles earlier")
            handOver()
            vlc = true
        }
    }

    /** As a line begins: the subtitle file's nearest line is moved to this moment. */
    fun syncToLine() {
        val pressMs = (at * 1000).toLong()
        val files = ready?.subtitleFiles.orEmpty() + external.map { it.path }
        scope.launch {
            val best = withContext(Dispatchers.IO) {
                files.mapNotNull { f -> runCatching { SubtitleSync.match(SubtitleSync.starts(java.io.File(f).readText()), pressMs, subDelay, syncedLine) }.getOrNull() }
                    .minByOrNull { it.distanceMs }
            }
            when {
                best == null -> syncNote = "No line near that moment. Press just as someone starts speaking."
                kotlin.math.abs(best.delayMs - subDelay) < 150 -> syncNote = "Already in sync."
                else -> {
                    syncedLine = best.lineMs
                    setDelay(best.delayMs)
                    val seconds = "%.1f".format(kotlin.math.abs(best.delayMs) / 1000.0)
                    syncNote = "Synced. Subtitles now show $seconds s ${if (best.delayMs >= 0) "later" else "earlier"}."
                }
            }
        }
    }

    fun cycleSleep() {
        sleep = (sleep + 1) % SLEEP.size
        sleepEnds = System.currentTimeMillis() + SLEEP[sleep] * 60_000L
        say(
            when {
                SLEEP[sleep] == 0 -> "Sleep timer off"
                SLEEP[sleep] < 0 -> "Stop after this episode"
                else -> "Pause in ${SLEEP[sleep]} min"
            },
        )
    }

    /** Out of the film is out of the party — ended, for its leader. */
    fun leave() {
        Party.leave()
        // Before exit() lets go of the film: the save on closing finds none, and a seek just before Back was lost.
        if (at > 0) watch.savePosition(at)
        watch.exit()
    }

    /** An episode not in this torrent: its best stream, found online. */
    fun findEpisode(ep: Episode, leftAt: Double = at, onNone: () -> Unit = {}) {
        val t = title ?: return
        advanced = true
        if (leftAt > 0) watch.savePosition(leftAt)
        val tag = episodeTag(ep.season, ep.episode)
        say("Finding $tag…")
        scope.launch {
            val hit = runCatching { searchEpisode(t, ep.season, ep.episode) }.getOrNull()?.firstOrNull()
            if (hit == null) {
                watch.notes.tryEmit(com.torrentviewer.core.noSourcesFor(tag))
                advanced = false
                onNone()
            } else {
                watch.stream(hit, t, tag, ep)
            }
        }
    }

    /** [done]: the rest of this one was skipped, so it counts as watched however long its credits are. */
    fun goNext(done: Boolean = false) {
        // A guest goes on when the leader does.
        if (!hasNext || advanced || guest) return
        // A new player, its guard down: a second press while the next episode was still opening went on again.
        if (!loaded && android.os.SystemClock.elapsedRealtime() - openedAt < NEXT_SETTLE_MS) return
        // Next late in an episode is done with it: an anime's ending and preview are skipped before the watched mark.
        val left = if (duration > 0 && (done || at / duration >= NEXT_FINISHES)) duration else at
        if (next != null) {
            advanced = true
            watch.playSibling(next, left)
        } else onlineNext?.let {
            findEpisode(it, left) {
                noNext = true
                if (ended) watch.exit()
            }
        }
    }

    /** On by itself as an episode ends — but not all night: see [STILL_AFTER]. */
    fun autoNext() {
        if (!hasNext || advanced || askStill || guest) return
        if (SettingsStore.value.value.stillWatching && untouched.value >= STILL_AFTER - 1 && Party.room == null) {
            askStill = true
            controls = false
            panel = null
            view.value?.setPaused(true)
            paused = true
            if (at > 0) watch.savePosition(at)
            return
        }
        untouched.value++
        goNext()
    }

    /** Picked from the list: from this torrent if it holds the episode, else found online. */
    fun playEpisode(ep: Episode) {
        closePanel()
        if (advanced || ep.id == episode?.id) return
        val sibling = watch.fileOf(ep) ?: return findEpisode(ep)
        advanced = true
        if (at > 0) watch.savePosition(at)
        watch.playSibling(sibling)
    }

    val seeking = remember { mutableStateOf<Seeking?>(null) }
    val seekCheck = remember { mutableStateOf<kotlinx.coroutines.Job?>(null) }
    /** [party]: a jump the watch party decided on — any other a guest is asked about first. */
    fun seekTo(seconds: Double, party: Boolean = false) {
        if (!party && wp.onSeek(seconds)) return
        val target = seconds.coerceIn(0.0, maxOf(0.0, if (duration > 0) duration - 1 else seconds))
        val v = view.value ?: return
        val from = at
        at = target
        ended = false
        val ms = (target * 1000).toLong()
        if (duration > 0 && abs(target - from) > AIM_SECONDS) {
            val ratio = target / duration
            scope.launch(Dispatchers.IO) { engine.setPosition(ratio) }
        }
        // Starved, libVLC would act on the seek only once the piece it is blocked on
        // arrives — seconds, or a minute in a thin swarm. Reopening there does not wait.
        val reopen = engine.starved()
        val s = Seeking(target, from, System.currentTimeMillis(), engine.connections())
        seeking.value = s
        if (reopen) v.reload(ms) else v.seekTo(ms)
        wp.tell()
        seekCheck.value?.cancel()
        if (reopen) return
        // It can starve just after the check; if the seek has gone nowhere, reopen then.
        seekCheck.value = scope.launch {
            delay(SEEK_CHECK_MS)
            if (seeking.value === s && engine.connections() == s.connections && engine.starved()) view.value?.reload(ms)
        }
    }

    // Walk the playhead without moving it: seeking per press would re-aim the torrent a
    // dozen times while ‹ is held and throw away the readahead each time.
    val commit = remember { mutableStateOf<kotlinx.coroutines.Job?>(null) }
    fun nudge(seconds: Int) {
        val from = scrub ?: at
        scrub = (from + seconds).coerceIn(0.0, if (duration > 0) duration else maxOf(0.0, from + seconds))
        // With the bar down this is a skip, and it should feel like one.
        if (!controls) flashSeek(((scrub ?: at) - at).roundToInt(), total = true)
        touch()
        commit.value?.cancel()
        commit.value = scope.launch {
            delay(SCRUB_COMMIT_MS)
            scrub?.let(::seekTo)
            scrub = null
        }
    }

    /* ------------------------------------------------------------ effects */

    // The other app says where it got to, if it says anything: that is this film's spot, and the end of it here.
    // One that answers at once with nothing is still playing, and needs this stream: the card stays.
    val elsewhere = androidx.activity.compose.rememberLauncherForActivityResult(androidx.activity.result.contract.ActivityResultContracts.StartActivityForResult()) { result ->
        val (ms, of) = playedElsewhere(result.data) ?: return@rememberLauncherForActivityResult
        if (of > 0) watch.saveDuration(of / 1000.0)
        at = ms / 1000.0
        watch.savePosition(at)
        watch.exit()
    }

    // The stream arrives: hand it to the player, with the torrent's own subtitle files.
    // From where it is, not startAt: a fallback to VLC picks up mid-film.
    LaunchedEffect(ready, view.value, outside) {
        val r = ready ?: return@LaunchedEffect
        val v = view.value ?: return@LaunchedEffect
        outside?.let { app ->
            // A link whose server wants headers with each request: another app has no way to be told them.
            val opened = r.headers.isEmpty() && playIntent(context, r.url, r.name, at)?.let { runCatching { elsewhere.launch(it.setPackage(app)) }.isSuccess } == true
            if (opened) return@LaunchedEffect
            watch.notes.tryEmit("That player couldn't open it, so it plays here.")
            outside = null
            return@LaunchedEffect
        }
        v.headers = r.headers
        v.open(r.url, (at * 1000).toLong(), cacheMsFor(bitrate), r.subtitleFiles + external.map { it.path })
    }

    // Home leaves the activity stopped, not destroyed: without this the film plays on behind the launcher.
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    DisposableEffect(lifecycle) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_STOP) view.value?.let { v ->
                v.setPaused(true)
                paused = true
            }
        }
        lifecycle.addObserver(observer)
        onDispose { lifecycle.removeObserver(observer) }
    }

    // The TV's speakers, a soundbar, headphones: each has its own delay. Told of what is there now as it begins.
    DisposableEffect(Unit) {
        val audioManager = context.getSystemService(android.content.Context.AUDIO_SERVICE) as android.media.AudioManager
        val listener = object : android.media.AudioDeviceCallback() {
            private fun look() {
                soundTo = soundOut(audioManager)
                audioDelay = Kv.global("audio-delay:${soundTo ?: "tv"}")?.toLongOrNull()?.coerceIn(-AUDIO_MOST, AUDIO_MOST) ?: 0L
                view.value?.setAudioDelay(audioDelay)
            }
            override fun onAudioDevicesAdded(added: Array<out android.media.AudioDeviceInfo>) = look()
            override fun onAudioDevicesRemoved(removed: Array<out android.media.AudioDeviceInfo>) = look()
        }
        audioManager.registerAudioDeviceCallback(listener, android.os.Handler(android.os.Looper.getMainLooper()))
        onDispose { audioManager.unregisterAudioDeviceCallback(listener) }
    }
    LaunchedEffect(loaded, vlc) {
        if (loaded) chapters = withContext(Dispatchers.Default) { view.value?.chapters() }.orEmpty()
    }

    // The bar comes up with the first frame, focus on Play, then steps aside.
    LaunchedEffect(loaded) { if (loaded) show() }
    LaunchedEffect(controls, panel, paused) {
        if (!controls || panel != null) return@LaunchedEffect
        // Paused, the bar steps aside after a while for the "You're watching" card.
        val after = if (paused) 8000L else HIDE_MS
        while (true) {
            val wait = after - (System.currentTimeMillis() - lastInput[0])
            if (wait <= 0) break
            delay(wait)
        }
        controls = false
    }
    LaunchedEffect(hud, hudAt) {
        if (hud != null) {
            delay(2200)
            hud = null
        }
    }
    // Focus follows the bar: up lands on the scrubber, down on the buttons, hidden on the
    // picture. Retried, because the buttons are still being composed on the first frame.
    LaunchedEffect(controls, band, panel, scrub, waiting, askStill) {
        if (panel != null || waiting || askStill) return@LaunchedEffect
        val target = when {
            !controls -> root
            band == Band.SLIDER -> slider
            else -> playButton
        }
        repeat(10) {
            withFrameNanos { }
            if (target.take() && (target == root || controlFocus[0])) return@LaunchedEffect
        }
    }
    // Restarted by every frame; only an absence of them fires it.
    var stalled by remember { mutableStateOf(false) }
    LaunchedEffect(ready, paused) {
        stalled = false
        if (ready == null || paused) return@LaunchedEffect
        snapshotFlow { at }.collectLatest {
            stalled = false
            delay(STALL_MS)
            stalled = true
        }
    }
    // The engine goes all out for one piece only while the film is short, and for speed the rest of the time.
    LaunchedEffect(Unit) {
        while (true) {
            engine.playerShort = buffering || (stalled && !paused) || view.value?.short == true
            delay(250)
        }
    }
    // The party's side of this player, the phone's own code: core/PartyDriver.
    val partyPlayer = remember {
        // The player's own state by other names: inside the object, `paused` or `rate` would be the object's.
        val pausedNow = { paused }
        val loadedNow = { loaded }
        val rateNow = { rate }
        val seekingNow = { seeking.value != null }
        val starvedNow = { buffering || (stalled && !paused) }
        val pause = { on: Boolean ->
            view.value?.setPaused(on)
            paused = on
        }
        val showRate = { r: Float -> rate = r }
        val tell = { text: String -> say(text) }
        object : PartyPlayer {
            override fun time() = (view.value?.time ?: 0L) / 1000.0
            override val spot get() = at
            override val paused get() = pausedNow()
            override val loaded get() = loadedNow()
            override val starved get() = starvedNow()
            override val seeking get() = seekingNow()
            override val boosting get() = false
            override val rate get() = rateNow()
            override val fileName get() = file?.name
            override fun setPaused(on: Boolean) = pause(on)
            override fun steerRate(r: Float) {
                view.value?.setRate(r)
            }
            override fun showRate(r: Float) = showRate(r)
            override fun jump(seconds: Double) = seekTo(seconds, party = true)
            override fun say(text: String, icon: Int?) = tell(text)
            override fun savePosition() {
                if (at > 0) watch.savePosition(at)
            }
        }
    }
    wp.Effects(partyPlayer, panel == Panel.PARTY)
    // The party gone while its panel was up (the leader ended it): the panel shuts, rather than offer to start another.
    val hadRoom = remember { booleanArrayOf(false) }
    LaunchedEffect(room) {
        if (room == null && hadRoom[0] && panel == Panel.PARTY) panel = null
        hadRoom[0] = room != null
    }

    // Saved every few seconds, so a power cut still remembers the spot.
    LaunchedEffect(loaded) {
        while (loaded) {
            delay(5000)
            if (at > 0) watch.savePosition(at)
        }
    }
    // Not once another episode has started: its slot would get this one's spot (playSibling saves this one).
    val playId = remember { watch.playId }
    DisposableEffect(Unit) { onDispose { if (at > 0 && watch.playId == playId) watch.savePosition(at) } }
    LaunchedEffect(info) {
        while (info) {
            stats = view.value?.stats()
            ahead = withContext(Dispatchers.IO) { watch.engine.bytesAhead() }
            delay(1000)
        }
    }

    // Derived, so the 4-a-second clock only recomposes what shows it.
    // Well before the end — 70% through, or ten minutes left — the next episode is made ready.
    val nearEnd by remember { derivedStateOf { loaded && duration > 0 && (at / duration >= 0.7 || duration - at <= 600) } }
    LaunchedEffect(nearEnd, next, onlineNext) { if (nearEnd && !noNext && hasNext) watch.warmNext(next, onlineNext) }
    // A timed sleep: pause where we are and keep the place, as on the phone.
    LaunchedEffect(sleep, sleepEnds) {
        if (SLEEP[sleep] <= 0) return@LaunchedEffect
        delay((sleepEnds - System.currentTimeMillis()).coerceAtLeast(0))
        view.value?.setPaused(true)
        paused = true
        if (at > 0) watch.savePosition(at)
        sleep = 0
        say("Sleep timer — paused")
    }
    // Not when the sleep timer says this episode is the last.
    // Nor to a guest, who goes on when the leader does.
    val offerNext by remember(hasNext, guest) { derivedStateOf { hasNext && !guest && !noNext && SLEEP[sleep] >= 0 && loaded && duration > 0 && duration - at <= UP_NEXT_SECONDS } }
    LaunchedEffect(offerNext) {
        if (!offerNext) return@LaunchedEffect
        snapshotFlow { duration - at }.first { it <= 0.5 }
        autoNext()
    }

    // This episode's or film's recap, intro and credits, once they're answered for; until then, an intro marked before.
    val introKey = remember(title, file) {
        if (title?.isSeries == true || parseEpisode(file?.name.orEmpty()) != null) title?.imdb ?: watch.item?.imdb ?: title?.title else null
    }
    var skips by remember { mutableStateOf(listOfNotNull(introKey?.let(Intros::get))) }
    val imdb = title?.imdb ?: watch.item?.imdb
    val introEp = remember(episode, file) { episode?.let { Ep(it.season, it.episode) } ?: parseEpisode(file?.name.orEmpty()) }
    LaunchedEffect(imdb, introEp) {
        if (imdb == null) return@LaunchedEffect
        val found = if (introEp != null) IntroDb.skips(imdb, introEp.season, introEp.episode) else if (title?.isSeries == false) IntroDb.skips(imdb) else emptyList()
        // No intro among them: one marked before still stands.
        if (found.isNotEmpty()) skips = found + if (found.none { it.span == Span.INTRO }) skips.filter { it.span == Span.INTRO } else emptyList()
    }
    /** The recap, the intro or the credits, while they are on. */
    val skip by remember(hasNext, guest) { derivedStateOf { if (loaded) skipAt(skips, at, duration, hasNext && !noNext && SLEEP[sleep] >= 0 && !guest) else null } }
    // What the film holds, as it starts from the top; not again on Resume.
    var warnings by remember { mutableStateOf<Pair<String?, List<ContentWarning>>?>(null) }
    LaunchedEffect(loaded, imdb) {
        if (!loaded || imdb == null || at > 60 || !SettingsStore.value.value.contentWarnings) return@LaunchedEffect
        val held = ContentGuide.of(imdb).take(3)
        val certificate = Tmdb.title(imdb, title?.kind ?: if (introEp != null) "tv" else "movie")?.certificate
        if (held.isEmpty() && certificate == null) return@LaunchedEffect
        warnings = certificate to held
    }
    // Once per intro: scrubbing back into it to watch it is not undone.
    var autoSkipped by remember(skips) { mutableStateOf(false) }
    LaunchedEffect(skip) {
        val i = skip ?: return@LaunchedEffect
        // Never a recap: after months away it is what the viewer needs, so that is always the button.
        // A guest's would only be asked about; the leader's own skip brings everyone along.
        if (i.span != Span.INTRO || autoSkipped || guest || !SettingsStore.value.value.autoSkipIntro) return@LaunchedEffect
        autoSkipped = true
        seekTo(i.end)
        say("Skipped intro")
    }

    /* -------------------------------------------------------- TorBox stall */

    // A TorBox stream that hasn't moved goes to Watchly's own engine: a video this TV can't decode
    // left VLC silent, with no error to fall back on, and the film never started. Counted again from
    // the switch to VLC: Media3's failed attempt used 4–6 s of VLC's time.
    LaunchedEffect(watch.via, vlc, outside) {
        if (watch.via == null || outside != null) return@LaunchedEffect
        // Time played, not how far on it is: a rewind in these seconds looked like a stream that never moved.
        var last = at
        var played = 0.0
        kotlinx.coroutines.withTimeoutOrNull(TORBOX_STALL_MS) {
            snapshotFlow { at }.first {
                if (it - last in 0.0..3.0) played += it - last
                last = it
                played >= 1
            }
        }
        if (watch.via != null && !paused && played < 1) watch.leaveTorBox(at, TORBOX_STALL_NOTE)
    }

    /* --------------------------------------------------------- phone remote */

    // What is on, on the phone used as the remote, with its own play, seek and next.
    DisposableEffect(title, episode, next, onlineNext, guest) {
        val film = RemoteHost.Film(
            title = title?.title ?: searchableName(file?.name.orEmpty()).ifBlank { file?.name.orEmpty() },
            sub = episode?.let { "${episodeLabel(title, it.season, it.episode)}  ${it.name}" } ?: file?.let { fileEpisodeLabel(title, it.name) }.orEmpty(),
            art = title?.poster ?: watch.item?.poster,
            next = hasNext && !guest,
            at = { scrub ?: at }, duration = { duration }, paused = { paused },
            toggle = { untouched.value = 0; togglePause(); show() },
            seek = { untouched.value = 0; if (loaded) { seekTo(it); show(Band.SLIDER) } },
            goNext = { untouched.value = 0; goNext() },
        )
        RemoteHost.film = film
        onDispose { if (RemoteHost.film === film) RemoteHost.film = null }
    }

    /* ----------------------------------------------------------------- back */

    // BACK closes a panel, then the controls, then the info card — and only then leaves.
    BackHandler {
        when {
            panel != null -> closePanel()
            scrub != null -> {
                commit.value?.cancel()
                scrub = null
            }
            controls -> hide()
            info -> info = false
            else -> leave()
        }
    }

    /* ----------------------------------------------------------------- keys */

    Box(
        Modifier
            .fillMaxSize()
            .background(Color.Black)
            .onPreviewKeyEvent { e ->
                if (e.type != KeyEventType.KeyDown) return@onPreviewKeyEvent false
                val code = e.nativeKeyEvent.keyCode
                val repeat = e.nativeKeyEvent.repeatCount
                untouched.value = 0
                // A card up takes the remote: its buttons, not the film.
                if (panel != null || offerNext || askStill || outside != null || wp.ask != null || wp.choice != null) return@onPreviewKeyEvent false
                when (code) {
                    KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE, KeyEvent.KEYCODE_MEDIA_PLAY, KeyEvent.KEYCODE_MEDIA_PAUSE, KeyEvent.KEYCODE_SPACE -> {
                        togglePause()
                        show()
                        return@onPreviewKeyEvent true
                    }
                    KeyEvent.KEYCODE_MEDIA_FAST_FORWARD -> { nudge(stepFor(repeat)); return@onPreviewKeyEvent true }
                    KeyEvent.KEYCODE_MEDIA_REWIND -> { nudge(-stepFor(repeat)); return@onPreviewKeyEvent true }
                    KeyEvent.KEYCODE_MEDIA_NEXT -> { goNext(); return@onPreviewKeyEvent true }
                    KeyEvent.KEYCODE_MEDIA_PREVIOUS -> { watch.prev?.takeIf { !guest }?.let { watch.playSibling(it, at) }; return@onPreviewKeyEvent true }
                }
                val arrow = code == KeyEvent.KEYCODE_DPAD_LEFT || code == KeyEvent.KEYCODE_DPAD_RIGHT
                val sign = if (code == KeyEvent.KEYCODE_DPAD_LEFT) -1 else 1
                if (!controls) {
                    when (code) {
                        // OK is play/pause with the bar down — or Skip intro while that is up; up/down only peek, as Android TV asks.
                        KeyEvent.KEYCODE_DPAD_CENTER, KeyEvent.KEYCODE_ENTER, KeyEvent.KEYCODE_NUMPAD_ENTER -> {
                            val on = skip
                            // Nothing after the credits: skipping them is the next episode.
                            if (on?.span == Span.CREDITS && on.toTheEnd(duration)) goNext(done = true)
                            else if (on != null) seekTo(on.end)
                            else {
                                togglePause()
                                show()
                            }
                            true
                        }
                        KeyEvent.KEYCODE_DPAD_UP -> { show(Band.SLIDER); true }
                        KeyEvent.KEYCODE_DPAD_DOWN -> { show(Band.TRANSPORT); true }
                        KeyEvent.KEYCODE_DPAD_LEFT, KeyEvent.KEYCODE_DPAD_RIGHT -> { nudge(sign * stepFor(repeat)); true }
                        else -> false
                    }
                } else {
                    touch()
                    when {
                        arrow && (band == Band.SLIDER || scrub != null) -> { nudge(sign * stepFor(repeat)); true }
                        band == Band.SLIDER && (code == KeyEvent.KEYCODE_DPAD_CENTER || code == KeyEvent.KEYCODE_ENTER) -> { togglePause(); true }
                        band == Band.SLIDER && code == KeyEvent.KEYCODE_DPAD_UP -> { hide(); true }
                        else -> false
                    }
                }
            }
            .focusRequester(root)
            .focusable(),
    ) {
        key(vlc) { AndroidView(
            factory = { context ->
                (if (vlc) VlcView(context) else ExoView(context)).also { v ->
                    // A fallback keeps the viewer's speed and picture.
                    v.setRate(rate)
                    // The TV never applied the Settings style: Media3 drew its own default.
                    v.subtitleStyle = SettingsStore.value.value.subtitles
                    v.hideSounds = SettingsStore.value.value.hideSounds
                    v.nightMode = nightMode
                    v.setAudioDelay(audioDelay)
                    v.equalizer = SettingsStore.value.value.eqGains
                    v.setSubtitleDelay(subDelay)
                    // Paused, or playing on a TV by Cast: the player taking over doesn't start aloud here.
                    if (paused) v.setPaused(true)
                    v.setScale(SCALES[scale].first)
                    if (!vlc) v.onUnsupported = { message ->
                        Log.w("Player", "Media3 gave up ($message), falling back to VLC")
                        engine.note("player: Media3 gave up ($message), falling back to VLC")
                        // Said, so a slower start isn't a mystery: VLC takes a few seconds more to open a file.
                        // A note, not the HUD: the loading screen is usually still up and hides the HUD.
                        watch.notes.tryEmit("Switching to VLC — the built-in player can't play this video")
                        gaveUpAt = at
                        // Track ids are the backend's own.
                        tracks = null
                        subtitle = null
                        audio = null
                        langDone.fill(false)
                        vlc = true
                    }
                    var recoveries = 0
                    var recoveredAt = 0.0
                    v.onLoaded = { ms ->
                        // Again after every reopen — only the first is the film starting. 0 is no length: live.
                        val first = duration <= 0 && ms > 0
                        if (ms > 0) duration = ms / 1000.0
                        if (!loaded) {
                            loaded = true
                            engine.noteStarted()
                        }
                        if (first) {
                            watch.saveDuration(duration)
                            // Aim the engine at the resume point now the real runtime is known. Not over a
                            // measured start: running time is a poorer guess, and pulled pieces from behind the picture.
                            if (startAt > 0 && !watch.startIsMeasured()) {
                                val ratio = minOf(0.99, startAt / duration)
                                scope.launch(Dispatchers.IO) { engine.aimStart(ratio) }
                            }
                        }
                    }
                    v.onTime = { ms ->
                        // Without it the saved resume byte is where the player reads, its whole buffer past the
                        // picture: a 4K resume aimed 48MB (25s) late and waited for the pieces it really wanted.
                        watch.aheadSeconds = v.aheadSeconds
                        val t = ms / 1000.0
                        // VLC plays what Media3 couldn't: next time this file opens straight in it. Not at the switch: when the
                        // engine gave both a broken start, a film Media3 plays was sent to VLC from then on.
                        if (gaveUpAt?.let { t > it + 1 } == true) {
                            gaveUpAt = null
                            file?.let { NeedsVlc.add(it.name, it.size) }
                        }
                        val s = seeking.value
                        // Landed once a report is nearer the target than the spot it left.
                        if (s == null || abs(t - s.target) <= abs(t - s.from) || System.currentTimeMillis() - s.since > SEEK_HOLD_MS) {
                            if (s != null) seeking.value = null
                            at = t
                        }
                    }
                    v.onBuffering = { buffering = it }
                    v.onNote = { engine.note("player: $it") }
                    v.onPlaying = { paused = !it }
                    v.onTracks = { t ->
                        tracks = t
                        // The panel says what is really on screen, not what was last picked: a
                        // subtitle just downloaded is turned on by the view itself.
                        subtitle = t.spuId.takeIf { it >= 0 }
                        kept?.let { was ->
                            sameTrack(was.subtitles, was.spuId, t.subtitles)?.takeIf { it.id != subtitle }?.let { s ->
                                subtitle = s.id
                                v.setSubtitleTrack(s.id)
                            }
                            sameTrack(was.audio, was.audioId, t.audio)?.takeIf { it.id != audio }?.let { a ->
                                audio = a.id
                                v.setAudioTrack(a.id)
                            }
                            // VLC lists its tracks a few at a time.
                            if (t.subtitles.size >= was.subtitles.size && t.audio.size >= was.audio.size) kept = null
                        }
                        // The Settings languages, once each, the first time the file lists any.
                        val prefs = SettingsStore.value.value
                        if (!langDone[0] && t.audio.isNotEmpty()) {
                            langDone[0] = true
                            trackForLang(t.audio, prefs.audioLang)?.let { a ->
                                audio = a.id
                                v.setAudioTrack(a.id)
                            }
                        }
                        if (!langDone[1] && t.subtitles.isNotEmpty()) {
                            langDone[1] = true
                            // The second language only where the first isn't.
                            listOf(prefs.subLang, prefs.subLang2).filter { it.isNotEmpty() }.firstNotNullOfOrNull { trackForLang(t.subtitles, it) }?.let { s ->
                                subtitle = s.id
                                v.setSubtitleTrack(s.id)
                            }
                        }
                    }
                    v.onEnded = {
                        // A stream that gave up mid-film looks like the end to libVLC: reopen
                        // where it stopped rather than leave the film or skip to the next one.
                        // It played on since the last time: counted afresh, or the fourth drop of a long film ended it.
                        if (abs(at - recoveredAt) > RECOVERED_SECONDS) recoveries = 0
                        if (duration > 0 && at < duration - EARLY_END_SECONDS && recoveries < MAX_RECOVERIES) {
                            recoveries++
                            recoveredAt = at
                            v.reload((at * 1000).toLong())
                        } else if (hasNext && !noNext && SLEEP[sleep] >= 0) {
                            ended = true
                            autoNext()
                        } else watch.exit()
                    }
                    v.onFailed = { message ->
                        engine.note("player: failed — $message")
                        // From TorBox: on to Watchly's own engine at the same spot, not out of the film.
                        if (!watch.leaveTorBox(at)) {
                            watch.notes.tryEmit(message)
                            watch.exit()
                        }
                    }
                    view.value = v
                }
            },
            modifier = Modifier.fillMaxSize(),
        ) }

        // Debounced: libVLC flickers "buffering" on a torrent stream, and every flicker
        // started the spinner's fade — UI frames composited over the 4K video, which is
        // what made the TV drop video frames. Only a wait of a full second shows it.
        val wanting = !waiting && (buffering || stalled) && !paused
        var spinning by remember { mutableStateOf(false) }
        LaunchedEffect(wanting) {
            if (!wanting) spinning = false else { delay(1000); spinning = true }
        }

        // Mid-film stall: just the ring and the speed.
        AnimatedVisibility(spinning && scrub == null, Modifier.align(Alignment.Center), enter = fadeIn(tween(300, 400)), exit = fadeOut()) {
            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                Spinner(size = 64.dp)
                progressState.value?.let {
                    Text("${speed(it.speed)}  ·  ${it.peers} peers", Modifier.padding(top = 14.dp), style = Type.meta.copy(color = Color.White))
                }
            }
        }

        // The clock as a lambda: read here, every libVLC tick recomposed the whole player.
        PausedCard(paused && !controls && panel == null && !waiting && !askStill, title, episode, watch, { at }, duration)

        // Controls: a scrim top and bottom, title up top, the bar and buttons below.
        val barUp = (controls || scrub != null) && !offerNext && !waiting
        AnimatedVisibility(barUp, enter = fadeIn(tween(220)), exit = fadeOut(tween(320))) {
            Box(Modifier.fillMaxSize()) {
                Box(Modifier.fillMaxWidth().height(200.dp).background(Brush.verticalGradient(listOf(Color.Black.copy(alpha = 0.8f), Color.Transparent))))
                Box(
                    Modifier.align(Alignment.BottomCenter).fillMaxWidth().height(300.dp)
                        .background(Brush.verticalGradient(0f to Color.Transparent, 0.5f to Color.Black.copy(alpha = 0.62f), 1f to Color.Black.copy(alpha = 0.92f))),
                )
                AnimatedVisibility(controls, enter = fadeIn() + slideInVertically { -it / 3 }, exit = fadeOut() + slideOutVertically { -it / 3 }) {
                    TopBar(title, episode, file, progressState.value, duration, { at }, rate)
                }
                Column(Modifier.align(Alignment.BottomStart).fillMaxWidth().padding(horizontal = Safe.x).padding(bottom = Safe.y)) {
                    SeekBar(
                        at = { scrub ?: at },
                        playing = { at },
                        duration = duration,
                        chapters = chapters,
                        skips = skips,
                        scrubbing = scrub != null,
                        modifier = Modifier
                            .focusRequester(slider)
                            .onFocusChanged { if (it.isFocused) band = Band.SLIDER }
                            .focusable(),
                        focused = band == Band.SLIDER && controls,
                    )
                    AnimatedVisibility(controls && scrub == null, enter = fadeIn() + slideInVertically { it / 2 }, exit = fadeOut() + slideOutVertically { it / 2 }) {
                        Row(
                            // Room above the buttons for the names that rise over them.
                            Modifier.fillMaxWidth().padding(top = 40.dp).focusRestorer(playButton).focusGroup(),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            val toTransport = { band = Band.TRANSPORT }
                            Control(if (paused) L.drawable.lucide_ic_play else L.drawable.lucide_ic_pause, if (paused) "Play" else "Pause", requester = playButton, big = true, onFocus = toTransport) { togglePause() }
                            Control(L.drawable.lucide_ic_captions, "Audio & subtitles", on = subtitle != null, onFocus = toTransport) { panel = Panel.TRACKS }
                            if (guest && wp.detached) Control(L.drawable.lucide_ic_users, "Catch up with the party", on = true, onFocus = toTransport) { wp.catchUp() }
                            Control(L.drawable.lucide_ic_rotate_ccw, "Back $SKIP s", badge = "$SKIP", onFocus = toTransport) {
                                seekTo(at - SKIP)
                                flashSeek(-SKIP)
                            }
                            Control(L.drawable.lucide_ic_rotate_cw, "Forward $SKIP s", badge = "$SKIP", onFocus = toTransport) {
                                seekTo(at + SKIP)
                                flashSeek(SKIP)
                            }
                            watch.prev?.takeIf { !guest }?.let { prev -> Control(L.drawable.lucide_ic_skip_back, "Previous episode", onFocus = toTransport) { watch.playSibling(prev, at) } }
                            if (hasNext && !guest) Control(L.drawable.lucide_ic_skip_forward, "Next episode", onFocus = toTransport) { goNext() }
                            if (title?.episodes.orEmpty().isNotEmpty()) Control(L.drawable.lucide_ic_list, "Episodes", onFocus = toTransport) { panel = Panel.EPISODES }
                            Spacer(Modifier.weight(1f))
                            if (Party.enabled && !Kids.on) Control(
                                L.drawable.lucide_ic_users,
                                when {
                                    room != null -> "Watch party · ${maxOf(room.people, room.members.size)}" + if (room.unread > 0) " · new messages" else ""
                                    Party.last != null -> "Rejoin the watch party"
                                    else -> "Watch party"
                                },
                                on = room != null,
                                onFocus = toTransport,
                            ) {
                                if (room == null && Party.last != null) {
                                    // The party just left, back again: a guest straight in, a leader's same room reopened.
                                    Party.rejoin()
                                    panel = Panel.PARTY
                                } else if (room == null) {
                                    // Opens the panel; "Start a watch party" there is what begins one.
                                    if (watch.partyMedia() == null) watch.notes.tryEmit("Only a torrent can be watched together — this one is a file or a plain link.")
                                    else panel = Panel.PARTY
                                } else panel = Panel.PARTY
                            }
                            Control(L.drawable.lucide_ic_gauge, "Speed ${rateLabel(rate)}", on = rate != 1f, onFocus = toTransport) { panel = Panel.SPEED }
                            // Within reach while it is on; turned on from Audio & subtitles or More.
                            if (eqGains != null && equalizerWorks) Control(L.drawable.lucide_ic_sliders_vertical, "Equalizer", on = true, onFocus = toTransport) { panel = Panel.EQUALIZER }
                            // Another release of what is playing, from where it is — as the phone's; not a guest's, who follows the leader.
                            if (title != null && !guest) Control(L.drawable.lucide_ic_layers, "Change stream", onFocus = toTransport) { panel = Panel.SOURCES }
                            // Picture and the stats, under More as on the phone.
                            Control(L.drawable.lucide_ic_ellipsis, "More", on = scale != 0 || info || SLEEP[sleep] != 0 || wholeFile, onFocus = toTransport) { panel = Panel.MORE }
                        }
                    }
                }
            }
        }

        if (!waiting) SeekFlash(flash)

        // Skip recap, intro or credits, bottom-right, drawn as the focused button: with the bar down, OK presses it. The last one's word stays while it fades.
        val lastSkip = remember { arrayOf(skip) }
        skip?.let { lastSkip[0] = it }
        AnimatedVisibility(
            skip != null &&!barUp && !offerNext && panel == null,
            Modifier.align(Alignment.BottomEnd).padding(end = Safe.x, bottom = Safe.y),
            enter = fadeIn() + slideInHorizontally { it / 3 },
            exit = fadeOut(),
        ) {
            Row(Modifier.clip(CircleShape).background(Color.White).padding(horizontal = 22.dp, vertical = 13.dp), verticalAlignment = Alignment.CenterVertically) {
                Lc(L.drawable.lucide_ic_chevrons_right, tint = Color.Black, size = 22.dp)
                Text("  " + ((skip ?: lastSkip[0])?.span ?: Span.INTRO).label, style = Type.label.copy(color = Color.Black, fontWeight = FontWeight.Bold))
            }
        }

        // A short word for anything that happened without the bar: "Added EN".
        AnimatedVisibility(hud != null && !waiting, Modifier.align(Alignment.TopCenter).padding(top = Safe.y + 8.dp), enter = fadeIn() + slideInVertically { -it }, exit = fadeOut()) {
            Text(
                hud.orEmpty(),
                Modifier.clip(CircleShape).background(Color.Black.copy(alpha = 0.78f)).padding(horizontal = 20.dp, vertical = 10.dp),
                style = Type.label.copy(fontWeight = FontWeight.SemiBold),
            )
        }

        AnimatedVisibility(info && !waiting, Modifier.align(Alignment.TopStart).padding(start = Safe.x, top = if (controls) 120.dp else Safe.y), enter = fadeIn(), exit = fadeOut()) {
            StatsPanel(stats, progressState.value, file, duration, ahead)
        }

        // As Netflix opens a film: its certificate, and what it holds. Once the controls are out of the way.
        warnings?.let { (certificate, list) ->
            Warnings(
                certificate, list, clear = !controls && !waiting && !info && panel == null && hud == null && !offerNext,
                onDone = { warnings = null },
                Modifier.align(Alignment.TopStart).padding(start = Safe.x, top = Safe.y),
                scale = 1.5f,
            )
        }

        if (askStill) CardOver(
            "Are you still watching?", title?.title ?: watch.item?.label.orEmpty(),
            "Keep watching", {
                untouched.value = 0
                askStill = false
                goNext()
            },
            "I'm done", ::leave,
        )

        if (offerNext && !askStill) {
            UpNext(
                name = nextEpisode?.let { "E${it.episode}" + if (hideNext) "" else " · ${it.name}" } ?: next?.let { searchableName(it.name).ifBlank { it.name } }.orEmpty(),
                still = nextEpisode?.thumbnail?.takeUnless { hideNext } ?: title?.backdrop,
                fallback = title?.backdrop,
                seconds = { (duration - at).toInt().coerceAtLeast(0) },
                onPlay = { goNext() },
                onCancel = { noNext = true },
                modifier = Modifier.align(Alignment.BottomEnd).padding(end = Safe.x, bottom = Safe.y),
            )
        }

        AnimatedVisibility(waiting, enter = fadeIn(), exit = fadeOut(tween(500))) {
            Loading(title, episode, file, ready != null, !waiting, progressState.value, watch.via, watch.askingTorBox) { view.value?.startFill ?: 0f }
        }

        // Playing in the app picked in Settings: this keeps the stream going for it.
        if (outside != null && ready != null) CardOver(
            "Playing in ${appName(context, outside.orEmpty())}", "Watchly keeps the stream going for it. Leave this open until you're done.",
            "Play here instead", { outside = null },
            "Stop", ::leave,
        )

        /** Online subtitles in the chosen language — again whenever it is changed from the sheet. */
        fun findSubs() {
            panel = Panel.FIND
            finding = true
            found = null
            scope.launch {
                found = runCatching {
                    // OpenSubtitles needs no key; SubDL joins in once the viewer has given theirs.
                    // The episode the player shows; a name like "Show - 29" says no season by itself.
                    val ep = episode?.let { com.torrentviewer.core.Ep(it.season, it.episode) } ?: parseEpisode(file?.name.orEmpty())
                    val series = ep != null || title?.isSeries == true
                    findSubtitles(
                        query = title?.title ?: searchableName(file?.name.orEmpty()),
                        imdb = title?.imdb ?: watch.item?.imdb,
                        season = ep?.season,
                        episode = ep?.episode,
                        type = if (series) "tv" else "movie",
                        language = SettingsStore.value.value.subLang,
                        subdlKey = Secrets.subdl.value.ifBlank { BuildConfig.SUBDL_KEY },
                        fileName = file?.name.orEmpty(),
                    )
                }.getOrElse {
                    watch.notes.tryEmit(it.message ?: "Subtitle search failed")
                    emptyList()
                }
                finding = false
            }
        }

        when (panel) {
            Panel.TRACKS -> TracksPanel(
                tracks = tracks,
                subtitle = subtitle,
                audio = audio ?: tracks?.defaultAudio,
                subSize = SettingsStore.value.collectAsState().value.subtitles.size,
                onSubSize = { step -> view.value?.subtitleStyle = SettingsStore.resizeSubtitles(step) },
                onSubtitle = {
                    langDone[1] = true
                    kept = null
                    subtitle = it
                    view.value?.setSubtitleTrack(it)
                },
                onAudio = {
                    langDone[0] = true
                    kept = null
                    audio = it
                    view.value?.setAudioTrack(it)
                },
                onFind = ::findSubs,
                delay = subDelay,
                onDelay = ::setDelay,
                // Only a subtitle file has lines to read; one built into the video is timed with − and +.
                canSync = subtitle != null && (ready?.subtitleFiles.orEmpty().isNotEmpty() || external.isNotEmpty()),
                syncNote = syncNote,
                onSync = ::syncToLine,
                nightMode = nightMode,
                onNightMode = {
                    nightMode = !nightMode
                    view.value?.nightMode = nightMode
                    SettingsStore.save(SettingsStore.value.value.copy(nightMode = nightMode))
                },
                onEqualizer = { panel = Panel.EQUALIZER },
                audioDelay = audioDelay,
                soundTo = soundTo,
                onAudioDelay = { ms ->
                    audioDelay = ms.coerceIn(-AUDIO_MOST, AUDIO_MOST)
                    view.value?.setAudioDelay(audioDelay)
                    Kv.setGlobal("audio-delay:${soundTo ?: "tv"}", audioDelay.toString())
                },
                onDismiss = ::closePanel,
            )
            Panel.EQUALIZER -> EqualizerPanel(SettingsStore.value.collectAsState().value, SettingsStore::save, ::closePanel)
            Panel.CHAPTERS -> Sheet(
                title = "Chapters",
                options = chapters.map { Option(it, it.name, clock(it.at)) },
                selected = chapterAt(chapters, at),
                onPick = {
                    closePanel()
                    seekTo(it.at)
                },
                onDismiss = ::closePanel,
            )
            Panel.SPEED -> Sheet(
                title = "Playback speed",
                options = RATES.map { Option(it, rateLabel(it), if (it == 1f) "Normal" else null) },
                selected = rate,
                onPick = {
                    panel = null
                    if (!wp.canPickSpeed) {
                        say("The leader sets the speed in a watch party")
                        return@Sheet
                    }
                    rate = it
                    view.value?.setRate(it)
                    SettingsStore.save(SettingsStore.value.value.copy(playbackRate = it))
                },
                onDismiss = ::closePanel,
            )
            Panel.ASPECT -> Sheet(
                title = "Picture",
                options = SCALES.mapIndexed { i, (_, label) -> Option(i, label) },
                selected = scale,
                onPick = {
                    scale = it
                    view.value?.setScale(SCALES[it].first)
                    SettingsStore.save(SettingsStore.value.value.copy(playerScale = SCALES[it].second))
                    panel = null
                },
                onDismiss = ::closePanel,
            )
            Panel.FIND -> Sheet(
                title = "Find subtitles",
                // First, the language searched in — the Settings one — to change it right here.
                options = listOf(Option(-1, "Language: " + SettingsStore.value.value.subLang.ifEmpty { "EN" }.let(::langName), "Change")) +
                    found.orEmpty().mapIndexed { i, s -> Option(i, s.language, s.release.ifEmpty { s.name }) } +
                    listOfNotNull(Option(-2, if (finding) "Searching…" else "Nothing found in this language").takeIf { found.isNullOrEmpty() }),
                selected = null,
                onPick = { i ->
                    if (i == -1) panel = Panel.LANG
                    if (i < 0) return@Sheet
                    val sub = found?.getOrNull(i) ?: return@Sheet
                    panel = null
                    scope.launch {
                        runCatching {
                            val path = withContext(Dispatchers.IO) { engine.saveSubtitle(sub.url, sub.label.replace(Regex("\\W+"), "_")) }
                            if (external.none { it.path == path }) {
                                external = external + SavedSub(path, sub.label)
                                watch.saveSubs(external)
                            }
                            view.value?.addSubtitleFiles(listOf(path), select = true)
                            say("Added ${sub.language}")
                        }.onFailure { watch.notes.tryEmit(it.message ?: "Couldn't fetch that subtitle") }
                    }
                },
                onDismiss = ::closePanel,
            )
            // The same list as Settings → Subtitles, and the same setting: it sticks for the next film.
            Panel.LANG -> Sheet(
                title = "Subtitle language",
                options = LANGS.map { Option(it.code, it.name) },
                selected = SettingsStore.value.value.subLang.ifEmpty { "EN" },
                onPick = { code ->
                    SettingsStore.save(SettingsStore.value.value.copy(subLang = code))
                    findSubs()
                },
                onDismiss = { panel = Panel.FIND },
            )
            Panel.EPISODES -> title?.let { EpisodesPanel(it, episode, ::playEpisode, ::closePanel) }
            Panel.MORE -> Sheet(
                title = "More",
                options = listOfNotNull(
                    Option("chapters", "Chapters", chapterAt(chapters, at)?.name).takeIf { chapters.isNotEmpty() },
                    Option("equalizer", "Equalizer", if (eqGains == null) "Off" else SettingsStore.value.value.eqPreset.label).takeIf { equalizerWorks },
                    Option("picture", "Picture", SCALES[scale].second),
                    Option("download", "Download ahead", if (wholeFile) "Whole file" else "Next 5 minutes"),
                    Option("stats", "Stats", if (info) "On" else "Off"),
                    Option("sleep", "Sleep timer", sleepLabel(sleep, sleepEnds)),
                ),
                selected = null,
                onPick = { what ->
                    when (what) {
                        "chapters" -> panel = Panel.CHAPTERS
                        "equalizer" -> panel = Panel.EQUALIZER
                        "picture" -> panel = Panel.ASPECT
                        "sleep" -> cycleSleep()
                        "download" -> {
                            wholeFile = !wholeFile
                            engine.wholeFile = wholeFile
                            SettingsStore.save(SettingsStore.value.value.copy(wholeFile = wholeFile))
                            say(if (wholeFile) "Downloading the whole file" else "Downloading the next 5 minutes")
                        }
                        // Shut, so the numbers it turns on are in sight over the film.
                        "stats" -> {
                            info = !info
                            closePanel()
                        }
                    }
                },
                onDismiss = ::closePanel,
            )
            Panel.SOURCES -> title?.let { t ->
                SourcesPanel(t, episode, playing = watch.item?.uri, runtime = duration, onPick = { hit ->
                    closePanel()
                    if (advanced) return@SourcesPanel
                    // A link that opens in another app leaves this film playing, its Next and Episodes still working.
                    advanced = !hit.external
                    // The spot first: the new release picks it up from this one (Watch.carried).
                    if (at > 0) watch.savePosition(at)
                    say("Switching stream…")
                    watch.stream(hit, t, episode?.let { episodeTag(it.season, it.episode) }, episode)
                }, onDismiss = ::closePanel)
            }
            Panel.PARTY -> room?.let { r ->
                PartyPanel(r, wp.heldFor, onGoOn = wp::goOnWithout, onLeave = {
                    closePanel()
                    Party.leave()
                }, onDismiss = ::closePanel)
            } ?: StartPartyPanel(title?.title ?: watch.item?.label ?: "this film", { watch.partyMedia()?.let { Party.host(it) } }, ::closePanel)
            null -> Unit
        }

        if (panel == null) PartyCards(wp, root)
    }

    root.claim()
}

private fun rateLabel(r: Float) = "${r.toString().removeSuffix(".0")}×"

/** A question or a notice over the whole picture, its buttons holding the remote; Back is the second. */
@Composable
private fun CardOver(heading: String, words: String, yes: String, onYes: () -> Unit, no: String, onNo: () -> Unit) {
    BackHandler(onBack = onNo)
    val first = remember { FocusRequester() }
    Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.88f)), contentAlignment = Alignment.Center) {
        Column(Modifier.widthIn(max = 560.dp), horizontalAlignment = Alignment.CenterHorizontally) {
            Text(heading, style = Type.display.copy(color = Color.White, textAlign = TextAlign.Center))
            Text(words, Modifier.padding(top = 8.dp, bottom = 26.dp), style = Type.title.copy(color = Color.White.copy(alpha = 0.7f), fontWeight = FontWeight.Medium, textAlign = TextAlign.Center))
            Row(Modifier.focusProperties { onExit = { cancelFocusChange() } }.focusGroup(), horizontalArrangement = Arrangement.spacedBy(14.dp)) {
                TvButton(yes, onYes, icon = L.drawable.lucide_ic_play, primary = true, requester = first)
                TvButton(no, onNo)
            }
        }
    }
    first.claim()
}

/* ----------------------------------------------------------- watch party */

/**
 * The party over the picture: who it waits for, a guest's "just me or everyone?", a guest's ask for
 * the leader, the way back for a guest on its own, reactions rising, a chat line. The two cards take
 * the remote while up — Back says no — and hand focus back to the picture ([root]) when they go.
 */
@Composable
private fun androidx.compose.foundation.layout.BoxScope.PartyCards(wp: PartyDriver, root: FocusRequester) {
    val faint = Color.White.copy(alpha = 0.7f)
    val heldFor = wp.heldFor
    if (heldFor.isNotEmpty() && wp.ask == null && wp.choice == null) {
        val others = heldFor - wp.me
        Row(
            Modifier.align(Alignment.TopCenter).padding(top = Safe.y + 56.dp).clip(RoundedCornerShape(12.dp)).background(Color.Black.copy(alpha = 0.85f)).padding(horizontal = 18.dp, vertical = 10.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Spinner(size = 20.dp)
            Text(
                when {
                    others.isEmpty() -> "  Everyone is waiting while yours loads"
                    wp.me in heldFor -> "  Waiting for you and ${others.joinToString()}"
                    else -> "  Waiting for ${others.joinToString()} to load" + if (wp.leader) " — press Play to go on" else ""
                },
                style = Type.label.copy(color = Color.White, fontWeight = FontWeight.SemiBold),
            )
        }
    }

    wp.choice?.let { c ->
        BackHandler { wp.choice = null }
        val first = remember { FocusRequester() }
        DisposableEffect(Unit) { onDispose { runCatching { root.requestFocus() } } }
        val to = c.seekTo
        val verb = if (to != null) "jump" else "pause"
        Column(
            Modifier.align(Alignment.Center).clip(RoundedCornerShape(16.dp)).background(Color(0xF2101012)).padding(24.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            Text(if (to != null) "Jump to ${clock(to)}" else "Pause", style = Type.title.copy(color = Color.White, fontWeight = FontWeight.Bold))
            Text(
                if (wp.leaderState?.asks == false) "Only the leader can $verb the party — or $verb just for you, and catch up after."
                else "Just for you, or ask the leader to $verb for everyone?",
                Modifier.padding(top = 6.dp, bottom = 18.dp).widthIn(max = 420.dp),
                style = Type.meta.copy(color = faint),
                textAlign = TextAlign.Center,
            )
            Row(horizontalArrangement = Arrangement.spacedBy(14.dp)) {
                TvButton("Just me", wp::justMe, icon = L.drawable.lucide_ic_user, requester = first)
                if (wp.leaderState?.asks != false) TvButton("Everyone", wp::everyone, icon = L.drawable.lucide_ic_users, primary = true)
            }
        }
        first.claim()
    }

    wp.ask?.let { a ->
        BackHandler { wp.ask = null }
        val allow = remember { FocusRequester() }
        DisposableEffect(Unit) { onDispose { runCatching { root.requestFocus() } } }
        val what = when (a.what) {
            "pause" -> "pause"
            "play" -> "play"
            else -> "jump to ${clock(a.pos)}"
        }
        Row(
            Modifier.align(Alignment.TopCenter).padding(top = Safe.y + 56.dp).clip(RoundedCornerShape(14.dp)).background(Color(0xF2101012)).padding(horizontal = 20.dp, vertical = 12.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Lc(L.drawable.lucide_ic_users, tint = Ink.accent, size = 22.dp)
            Text("  ${a.from} asks to $what", style = Type.label.copy(color = Color.White, fontWeight = FontWeight.SemiBold))
            Spacer(Modifier.width(18.dp))
            TvButton("No", { wp.ask = null })
            Spacer(Modifier.width(10.dp))
            TvButton("Allow", {
                wp.ask = null
                wp.allow(a)
            }, primary = true, requester = allow)
        }
        allow.claim()
    }

    if (wp.guest && wp.detached) Row(
        Modifier.align(Alignment.BottomCenter).padding(bottom = Safe.y).clip(CircleShape).background(Color.Black.copy(alpha = 0.8f)).padding(horizontal = 18.dp, vertical = 9.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Lc(L.drawable.lucide_ic_user, tint = Color(0xFF7AA7FF), size = 18.dp)
        Text("  On your own — Catch up is on the bar", style = Type.meta.copy(color = Color.White))
    }

    wp.floating.forEach { f -> key(f.id) { TvFloatingReaction(f) { wp.floating.remove(f) } } }

    val peek = wp.chatPeek
    AnimatedVisibility(peek != null, Modifier.align(Alignment.BottomStart).padding(start = Safe.x, bottom = Safe.y + 40.dp), enter = fadeIn() + slideInHorizontally { -it / 3 }, exit = fadeOut()) {
        val p = peek ?: return@AnimatedVisibility
        Row(Modifier.widthIn(max = 460.dp).clip(RoundedCornerShape(12.dp)).background(Color.Black.copy(alpha = 0.8f)).padding(horizontal = 14.dp, vertical = 10.dp), verticalAlignment = Alignment.CenterVertically) {
            p.from?.let { TvNameDot(it, 30.dp) }
            Column(Modifier.padding(start = 12.dp)) {
                p.from?.let { Text(it, style = Type.meta.copy(color = faint, fontWeight = FontWeight.Bold)) }
                Text(p.text, style = Type.label.copy(color = Color.White), maxLines = 2, overflow = TextOverflow.Ellipsis)
            }
        }
    }
}

/**
 * The Party control with no party yet: what a watch party is, and one button to begin it. Nothing is
 * opened until it is pressed — the control alone used to start a room at once.
 */
@Composable
private fun StartPartyPanel(film: String, onStart: () -> Unit, onDismiss: () -> Unit) {
    BackHandler(onBack = onDismiss)
    val first = remember { FocusRequester() }
    Box(Modifier.fillMaxSize()) {
        Column(
            Modifier.align(Alignment.CenterEnd).fillMaxHeight().width(520.dp).background(Color.Black.copy(alpha = 0.94f))
                .padding(start = 28.dp, end = Safe.x, top = Safe.y, bottom = Safe.y),
            verticalArrangement = Arrangement.Center,
        ) {
            Text("Watch $film together", style = Type.title.copy(color = Color.White, fontWeight = FontWeight.Bold))
            Text(
                "Start a party and share the link or QR code. Everyone who opens it plays the film in step with you, with chat and reactions. No account, and only play, pause and the spot are shared — encrypted.",
                Modifier.padding(top = 10.dp, bottom = 24.dp),
                style = Type.meta.copy(color = Color.White.copy(alpha = 0.6f)),
            )
            TvButton("Start a watch party", onStart, icon = L.drawable.lucide_ic_users, primary = true, requester = first)
        }
    }
    first.claim()
}

/**
 * The party down the right of the picture, as the episode list sits: a QR anyone's phone can join by,
 * who is here and what each is doing, reactions, and the chat — typed with the TV's keyboard.
 */
@Composable
private fun PartyPanel(room: Room, heldFor: List<String>, onGoOn: () -> Unit, onLeave: () -> Unit, onDismiss: () -> Unit) {
    BackHandler(onBack = onDismiss)
    val first = remember { FocusRequester() }
    var draft by remember { mutableStateOf("") }
    val settings by SettingsStore.value.collectAsState()
    val faint = Color.White.copy(alpha = 0.55f)
    val people = room.members.values.sortedWith(compareByDescending<Member> { it.leader }.thenByDescending { it.me }.thenBy { it.name.lowercase() })
    val list = rememberLazyListState()
    LaunchedEffect(room.chat.size) {
        room.unread = 0
        if (room.chat.isNotEmpty()) list.animateScrollToItem(room.chat.lastIndex)
    }
    fun send() {
        room.say(draft)
        draft = ""
    }
    Box(Modifier.fillMaxSize()) {
        Row(
            Modifier.align(Alignment.CenterEnd).fillMaxHeight().width(800.dp).background(Color.Black.copy(alpha = 0.94f))
                .padding(start = 24.dp, end = Safe.x, top = Safe.y, bottom = Safe.y),
        ) {
            Column(Modifier.width(260.dp)) {
                Text(if (room.leader) "Your watch party" else "Watch party", style = Type.title.copy(color = Color.White, fontWeight = FontWeight.Bold))
                Text(
                    if (room.connected) "${maxOf(people.size, room.people)} watching · encrypted" else "Reconnecting…",
                    Modifier.padding(bottom = 14.dp),
                    style = Type.meta.copy(color = if (room.connected) faint else Ink.warn),
                )
                // The code first: typed into Watchly on any phone, TV or PC, it is the room and its key.
                room.code?.let { code ->
                    Text("PARTY CODE", style = Type.overline.copy(color = faint))
                    Text(Party.showCode(code), Modifier.padding(top = 2.dp), style = Type.display.copy(color = Color.White, fontWeight = FontWeight.Bold, letterSpacing = 3.sp))
                    Text("Join with it in Watchly: Settings → Watch party.", Modifier.padding(top = 4.dp, bottom = 14.dp), style = Type.meta.copy(color = faint))
                }
                Qr(room.link, if (room.code != null) 140.dp else 200.dp)
                Text(if (room.code != null) "Or scan with a phone." else "Scan with a phone to join — it opens Watchly.", Modifier.padding(top = 8.dp, bottom = 16.dp), style = Type.meta.copy(color = faint))
                if (heldFor.isNotEmpty()) {
                    Text("Waiting for ${heldFor.joinToString()}", Modifier.padding(bottom = 8.dp), style = Type.meta.copy(color = Ink.warn))
                    if (room.leader) TvButton("Go on without them", onGoOn, Modifier.padding(bottom = 10.dp))
                }
                TvButton(if (room.leader) "End party" else "Leave", onLeave, icon = L.drawable.lucide_ic_log_out)
            }
            Column(Modifier.padding(start = 28.dp).weight(1f)) {
                Text("PEOPLE", Modifier.padding(bottom = 8.dp), style = Type.overline.copy(color = faint))
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    people.take(6).forEach { m -> TvPersonRow(m) }
                    if (people.size > 6) Text("and ${people.size - 6} more", style = Type.meta.copy(color = faint))
                    if (people.size <= 1) Text("No one else yet — scan the code to invite.", style = Type.meta.copy(color = faint))
                }
                Row(Modifier.padding(top = 14.dp).focusRow(first), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    PARTY_REACTIONS.forEachIndexed { i, e ->
                        Focusable({ room.react(e) }, shape = CircleShape, requester = first.takeIf { i == 0 }) {
                            Text(e, Modifier.padding(8.dp), fontSize = 26.sp)
                        }
                    }
                }
                Text("CHAT", Modifier.padding(top = 14.dp, bottom = 8.dp), style = Type.overline.copy(color = faint))
                LazyColumn(Modifier.weight(1f).fillMaxWidth(), state = list, verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    if (room.chat.isEmpty()) item { Text("Say hello. Only the people in this party see it.", style = Type.meta.copy(color = faint)) }
                    itemsIndexed(room.chat) { _, line -> TvChatRow(line) }
                }
                Row(Modifier.padding(top = 10.dp), verticalAlignment = Alignment.CenterVertically) {
                    Field(draft, { draft = it.take(Party.CHAT_MAX) }, "Message", Modifier.weight(1f), onSubmit = ::send)
                    Spacer(Modifier.width(10.dp))
                    TvButton("Send", ::send, icon = L.drawable.lucide_ic_send_horizontal)
                }
                Row(Modifier.padding(top = 12.dp), horizontalArrangement = Arrangement.spacedBy(10.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text("On the picture", style = Type.meta.copy(color = faint))
                    Chip("Chat", settings.partyShowChat, onClick = { SettingsStore.save(settings.copy(partyShowChat = !settings.partyShowChat)) })
                    Chip("Reactions", settings.partyShowReactions, onClick = { SettingsStore.save(settings.copy(partyShowReactions = !settings.partyShowReactions)) })
                }
            }
        }
    }
    first.claim()
}

@Composable
private fun TvPersonRow(m: Member) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        TvNameDot(m.name, 30.dp)
        Text(m.name + if (m.me) " (you)" else "", Modifier.padding(start = 10.dp), style = Type.label.copy(color = Color.White, fontWeight = FontWeight.SemiBold), maxLines = 1)
        if (m.leader) Lc(L.drawable.lucide_ic_crown, Modifier.padding(start = 6.dp), tint = Color(0xFFF5C542), size = 15.dp)
        val (word, colour) = when (m.status) {
            "watching" -> "Watching" to Ink.good
            "paused" -> "Paused" to Color.White.copy(alpha = 0.55f)
            "loading" -> "Loading…" to Ink.warn
            "behind" -> "On their own" to Color(0xFF7AA7FF)
            else -> "Opening…" to Color.White.copy(alpha = 0.55f)
        }
        Text("  ·  $word", style = Type.meta.copy(color = colour))
    }
}

@Composable
private fun TvChatRow(line: ChatLine) {
    val from = line.from
    if (from == null) {
        Text(line.text, style = Type.meta.copy(color = Color.White.copy(alpha = 0.5f)))
        return
    }
    Row(verticalAlignment = Alignment.Top) {
        TvNameDot(from, 26.dp)
        Column(Modifier.padding(start = 10.dp)) {
            Text(if (line.mine) "You" else from, style = Type.meta.copy(color = Color.White.copy(alpha = 0.65f), fontWeight = FontWeight.Bold))
            Text(line.text, style = Type.label.copy(color = Color.White))
        }
    }
}

/** A round initial in a colour of its own per name — the phone's, so the same person looks the same on both. */
@Composable
private fun TvNameDot(name: String, size: androidx.compose.ui.unit.Dp) {
    val hues = listOf(0xFFE5484D, 0xFF3E63DD, 0xFF30A46C, 0xFFF76B15, 0xFF8E4EC6, 0xFF12A594, 0xFFD6409F, 0xFFFFB224)
    Box(Modifier.size(size).clip(CircleShape).background(Color(hues[(name.hashCode() and Int.MAX_VALUE) % hues.size])), contentAlignment = Alignment.Center) {
        Text(name.trim().take(1).uppercase(), style = Type.label.copy(color = Color.White, fontWeight = FontWeight.Bold, fontSize = (size.value * 0.45f).sp))
    }
}

/** One reaction rising up the picture and fading, with who sent it under it. */
@Composable
private fun TvFloatingReaction(f: Floater, onDone: () -> Unit) {
    val rise = remember { androidx.compose.animation.core.Animatable(0f) }
    LaunchedEffect(Unit) {
        rise.animateTo(1f, tween(2600))
        onDone()
    }
    androidx.compose.foundation.layout.BoxWithConstraints(Modifier.fillMaxSize()) {
        val w = constraints.maxWidth
        val h = constraints.maxHeight
        Column(
            Modifier.offset { androidx.compose.ui.unit.IntOffset((w * f.x).toInt(), (h * (0.8f - 0.55f * rise.value)).toInt()) }
                .graphicsLayer { alpha = 1f - rise.value * rise.value },
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            Text(f.emoji, fontSize = 40.sp)
            Text(f.from, style = Type.meta.copy(color = Color.White, fontSize = 13.sp))
        }
    }
}

/* ---------------------------------------------------------------- pieces */

@Composable
private fun TopBar(title: Title?, episode: Episode?, file: TorrentFile?, progress: Progress?, duration: Double, at: () -> Double, rate: Float) {
    Row(Modifier.fillMaxWidth().padding(horizontal = Safe.x, vertical = Safe.y), verticalAlignment = Alignment.Top) {
        Column(Modifier.weight(1f)) {
            val ep = episode?.let { "${episodeLabel(title, it.season, it.episode)}  ${it.name}" }
                ?: file?.let { fileEpisodeLabel(title, it.name) }
            Text(
                title?.title ?: searchableName(file?.name.orEmpty()).ifBlank { file?.name.orEmpty() },
                style = Type.display.copy(fontSize = 26.sp),
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            if (ep != null) Text(ep, Modifier.padding(top = 2.dp), style = Type.title.copy(color = Ink.muted, fontWeight = FontWeight.Medium), maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        Column(horizontalAlignment = Alignment.End) {
            var now by remember { mutableLongStateOf(System.currentTimeMillis()) }
            LaunchedEffect(Unit) {
                while (true) {
                    delay(15_000)
                    now = System.currentTimeMillis()
                }
            }
            val fmt = remember { DateFormat.getTimeInstance(DateFormat.SHORT) }
            Text(fmt.format(Date(now)), style = Type.title.copy(fontWeight = FontWeight.Bold))
            if (duration > 0) {
                val ends = now + ((duration - at()) / rate * 1000).toLong()
                Text("Ends at ${fmt.format(Date(ends))}", style = Type.meta)
            }
            progress?.let {
                Row(Modifier.padding(top = 8.dp).clip(CircleShape).background(Color.White.copy(alpha = 0.12f)).padding(horizontal = 12.dp, vertical = 5.dp), verticalAlignment = Alignment.CenterVertically) {
                    Lc(L.drawable.lucide_ic_download, tint = Ink.muted, size = 13.dp)
                    Text(" ${speed(it.speed)}", style = Type.meta.copy(color = Color.White))
                    Spacer(Modifier.width(10.dp))
                    Lc(L.drawable.lucide_ic_users, tint = Ink.muted, size = 13.dp)
                    Text(" ${it.peers}", style = Type.meta.copy(color = Color.White))
                }
            }
        }
    }
}

/**
 * Netflix's bar: the played part red, what is on disk lighter, a knob that swells
 * when the remote is on it, the time so far on the left and left on the right, and while scrubbing a bubble
 * with where the press has got to and how far that is from now. The played part goes white then, and the stretch
 * jumped is [seekTint]'s: red on red said nothing.
 */
@Composable
private fun SeekBar(at: () -> Double, playing: () -> Double, duration: Double, chapters: List<Chapter>, skips: List<Intro>, scrubbing: Boolean, focused: Boolean, modifier: Modifier) {
    val fraction = if (duration > 0) (at() / duration).toFloat().coerceIn(0f, 1f) else 0f
    // Glides to a seek rather than jumping; follows a held key closely while scrubbing.
    val shown by animateFloatAsState(fraction, if (scrubbing) tween(120, easing = FastOutSlowInEasing) else tween(420, easing = FastOutSlowInEasing), label = "head")
    val lift by animateFloatAsState(if (focused || scrubbing) 1f else 0f, tween(200, easing = FastOutSlowInEasing), label = "lift")
    val red = Ink.accent
    val jump = seekTint(at() - playing())
    // Fixed height: the bubble floats above, so scrubbing never moves the buttons below.
    Row(modifier.fillMaxWidth().height(28.dp), verticalAlignment = Alignment.CenterVertically) {
        Text(
            clock(at()),
            Modifier.padding(end = 18.dp).widthIn(min = 64.dp),
            style = Type.label.copy(fontWeight = FontWeight.SemiBold),
            textAlign = TextAlign.End,
        )
        BoxWithConstraints(Modifier.weight(1f).height(28.dp), contentAlignment = Alignment.CenterStart) {
            val width = maxWidth
            Canvas(Modifier.fillMaxSize()) {
                val thick = (4 + 3 * lift).dp.toPx()
                val top = (size.height - thick) / 2
                val r = CornerRadius(thick / 2)
                drawRoundRect(Color.White.copy(alpha = 0.28f), Offset(0f, top), Size(size.width, thick), r)
                if (scrubbing && duration > 0) {
                    val was = (playing() / duration).toFloat().coerceIn(0f, 1f)
                    drawRoundRect(Color.White, Offset(0f, top), Size(size.width * minOf(was, shown), thick), r)
                    drawRect(jump, Offset(size.width * minOf(was, shown), top), Size(size.width * abs(shown - was), thick))
                } else drawRoundRect(red, Offset(0f, top), Size(size.width * shown, thick), r)
                drawSkips(skips, duration, top, thick)
                // A gap where each chapter begins.
                if (duration > 0) chapters.forEach { c ->
                    if (c.at > 1 && c.at < duration) drawRect(Color.Black, Offset((size.width * c.at / duration).toFloat() - 1.5.dp.toPx(), top), Size(3.dp.toPx(), thick))
                }
                val knob = 10.dp.toPx() * lift
                if (knob > 0.5f) {
                    val held = if (scrubbing) jump else red
                    drawCircle(held, knob, Offset(size.width * shown, size.height / 2))
                }
            }
            androidx.compose.animation.AnimatedVisibility(
                scrubbing,
                // Unbounded: with a chapter's name it is taller than the bar, which squashed it.
                Modifier.align(Alignment.BottomStart).offset(x = (width * shown - 110.dp).coerceIn(0.dp, width - 220.dp), y = (-34).dp).width(220.dp).wrapContentHeight(Alignment.Bottom, unbounded = true),
                enter = fadeIn(tween(140)) + scaleIn(tween(180, easing = FastOutSlowInEasing), 0.8f, TransformOrigin(0.5f, 1f)),
                exit = fadeOut(tween(220)) + scaleOut(tween(220), 0.9f, TransformOrigin(0.5f, 1f)),
            ) {
                Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally) {
                    chapterAt(chapters, at())?.let { Text(it.name, Modifier.padding(bottom = 6.dp), style = Type.label.copy(color = Color.White, fontWeight = FontWeight.SemiBold, textAlign = TextAlign.Center), maxLines = 2, overflow = TextOverflow.Ellipsis) }
                    Text(clock(at()), Modifier.clip(RoundedCornerShape(6.dp)).background(Color.White).padding(horizontal = 12.dp, vertical = 4.dp), style = Type.title.copy(color = Color.Black, fontWeight = FontWeight.Bold))
                    Text(delta(at() - playing()), Modifier.padding(top = 3.dp), style = Type.meta.copy(color = jump, fontWeight = FontWeight.SemiBold))
                }
            }
        }
        Text(
            if (duration > 0) clock(duration - at()) else "--:--",
            Modifier.padding(start = 18.dp).widthIn(min = 64.dp),
            style = Type.label.copy(fontWeight = FontWeight.SemiBold),
        )
    }
}

/**
 * A round control; its name rises above it while the remote is on it.
 *
 * Nothing here changes size or recomposes while it animates: the label floats outside
 * the button's fixed box, and the white fill, the icon colour swap and the scale are all
 * drawn from one 0→1 value in the graphics layer. Laid out inside the button, the label
 * re-measured the whole row on every focus move, and the icons jumped.
 */
@Composable
private fun Control(
    @DrawableRes icon: Int,
    label: String,
    requester: FocusRequester? = null,
    big: Boolean = false,
    on: Boolean = false,
    badge: String? = null,
    onFocus: () -> Unit = {},
    onClick: () -> Unit,
) {
    var focused by remember { mutableStateOf(false) }
    val size = if (big) 60.dp else 50.dp
    val t by animateFloatAsState(if (focused) 1f else 0f, tween(180, easing = FastOutSlowInEasing), label = "focus")
    val iconSize = if (big) 30.dp else 24.dp
    Box(Modifier.padding(horizontal = 6.dp).size(size)) {
        Text(
            label,
            Modifier
                .align(Alignment.TopCenter)
                .wrapContentSize(unbounded = true)
                .graphicsLayer {
                    alpha = t
                    translationY = -(size.toPx() * 0.5f + 26.dp.toPx()) + (1 - t) * 8.dp.toPx()
                }
                .clip(RoundedCornerShape(6.dp))
                .background(Color.Black.copy(alpha = 0.75f))
                .padding(horizontal = 10.dp, vertical = 4.dp),
            style = Type.meta.copy(color = Color.White, fontWeight = FontWeight.SemiBold),
            maxLines = 1,
        )
        Box(
            Modifier
                .fillMaxSize()
                .graphicsLayer {
                    val s = 1f + 0.12f * t
                    scaleX = s
                    scaleY = s
                }
                .then(if (requester != null) Modifier.focusRequester(requester) else Modifier)
                .onFocusChanged {
                    if (it.isFocused != focused) {
                        focused = it.isFocused
                        if (it.isFocused) onFocus()
                    }
                }
                .drawBehind { drawCircle(Color.White.copy(alpha = t)) }
                .clickable(remember { MutableInteractionSource() }, indication = null, onClick = onClick),
            contentAlignment = Alignment.Center,
        ) {
            // Both colours drawn, crossfaded by alpha: no recomposition per animation frame.
            Box(Modifier.graphicsLayer { alpha = 1 - t }, contentAlignment = Alignment.Center) {
                Lc(icon, tint = Color.White, size = iconSize)
                if (badge != null) Text(badge, Modifier.offset(y = 1.dp), style = Type.overline.copy(color = Color.White, fontSize = 8.sp, letterSpacing = 0.sp))
            }
            Box(Modifier.graphicsLayer { alpha = t }, contentAlignment = Alignment.Center) {
                Lc(icon, tint = Color.Black, size = iconSize)
                if (badge != null) Text(badge, Modifier.offset(y = 1.dp), style = Type.overline.copy(color = Color.Black, fontSize = 8.sp, letterSpacing = 0.sp))
            }
            if (on) Box(Modifier.align(Alignment.BottomCenter).padding(bottom = 4.dp).size(5.dp).graphicsLayer { alpha = 1 - t }.clip(CircleShape).background(Ink.accent))
        }
    }
}

data class Flash(val seconds: Int, val id: Long)

/**
 * A seek, felt: a badge on the side it went that spins its arrow, a ring pulsing out
 * behind it, and the running total — taps in a row add up, as on Netflix and YouTube.
 */
@Composable
private fun SeekFlash(flash: Flash?, modifier: Modifier = Modifier) {
    var last by remember { mutableStateOf(flash) }
    var visible by remember { mutableStateOf(false) }
    val spin = remember { Animatable(0f) }
    val pulse = remember { Animatable(0f) }
    LaunchedEffect(flash?.id) {
        val f = flash ?: return@LaunchedEffect
        last = f
        visible = true
        launch { spin.animateTo(spin.value + if (f.seconds < 0) -360f else 360f, tween(520, easing = FastOutSlowInEasing)) }
        launch {
            pulse.snapTo(0f)
            pulse.animateTo(1f, tween(650, easing = LinearOutSlowInEasing))
        }
        delay(950)
        visible = false
    }
    val f = last ?: return
    val forward = f.seconds >= 0
    val tint = seekTint(f.seconds.toDouble())
    Box(modifier.fillMaxSize().padding(horizontal = 150.dp), contentAlignment = if (forward) Alignment.CenterEnd else Alignment.CenterStart) {
        AnimatedVisibility(
            visible,
            enter = fadeIn(tween(120)) + scaleIn(spring(dampingRatio = 0.55f, stiffness = 700f), 0.6f),
            exit = fadeOut(tween(320)) + scaleOut(tween(320), 1.12f),
        ) {
            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                Box(Modifier.size(150.dp), contentAlignment = Alignment.Center) {
                    // The ring that rolls outward on every press.
                    Box(
                        Modifier.size(104.dp).graphicsLayer {
                            val s = 1f + 0.45f * pulse.value
                            scaleX = s
                            scaleY = s
                            alpha = 0.55f * (1f - pulse.value)
                        }.border(2.dp, tint, CircleShape),
                    )
                    Box(Modifier.size(104.dp).clip(CircleShape).background(Color.Black.copy(alpha = 0.55f)), contentAlignment = Alignment.Center) {
                        Lc(
                            if (forward) L.drawable.lucide_ic_rotate_cw else L.drawable.lucide_ic_rotate_ccw,
                            Modifier.graphicsLayer { rotationZ = spin.value },
                            tint = tint,
                            size = 58.dp,
                        )
                        Text("${abs(f.seconds)}", style = Type.label.copy(fontWeight = FontWeight.Bold, fontSize = 13.sp))
                    }
                }
                Text(
                    "${if (forward) "+" else "−"}${abs(f.seconds)} seconds",
                    Modifier.padding(top = 6.dp).clip(CircleShape).background(Color.Black.copy(alpha = 0.55f)).padding(horizontal = 14.dp, vertical = 5.dp),
                    style = Type.label.copy(color = tint, fontWeight = FontWeight.SemiBold),
                )
            }
        }
    }
}

/** Paused for a while: what you are watching, over a dimmed frame — Netflix's pause screen. */
@Composable
private fun PausedCard(visible: Boolean, title: Title?, episode: Episode?, watch: Watch, playhead: () -> Double, duration: Double) {
    var shown by remember { mutableStateOf(false) }
    LaunchedEffect(visible) {
        shown = false
        if (visible) {
            delay(PAUSE_CARD_MS)
            shown = true
        }
    }
    AnimatedVisibility(shown && visible, enter = fadeIn(tween(700)), exit = fadeOut(tween(200))) {
        Box(Modifier.fillMaxSize().background(Brush.horizontalGradient(0f to Color.Black.copy(alpha = 0.88f), 0.6f to Color.Black.copy(alpha = 0.55f), 1f to Color.Black.copy(alpha = 0.3f)))) {
            Column(Modifier.align(Alignment.CenterStart).padding(start = Safe.x + 24.dp).widthIn(max = 560.dp)) {
                Text("You're watching", style = Type.title.copy(color = Ink.muted, fontWeight = FontWeight.Medium))
                Spacer(Modifier.height(10.dp))
                if (title != null) PausedMark(title, 90.dp, Type.hero, DpSize(110.dp, 36.dp), 24.dp) else Text(watch.item?.label.orEmpty(), style = Type.hero)
                episode?.let {
                    Text("${episodeLabel(title, it.season, it.episode)}  “${it.name}”", Modifier.padding(top = 14.dp), style = Type.title)
                }
                val plot = episode?.overview ?: title?.plot
                if (title != null) Facts(title, Modifier.padding(top = 12.dp))
                plot?.let { Text(it, Modifier.padding(top = 12.dp), style = Type.body.copy(color = Ink.text.copy(alpha = 0.8f)), maxLines = 4, overflow = TextOverflow.Ellipsis) }
                // Where the film is, and how much is left of it — the reason to glance at a paused screen.
                if (duration > 0) {
                    val at = playhead()
                    val left = (duration - at).coerceAtLeast(0.0)
                    Column(Modifier.padding(top = 28.dp).width(460.dp)) {
                        ProgressLine((at / duration).toFloat(), height = 4.dp)
                        Row(Modifier.fillMaxWidth().padding(top = 10.dp), verticalAlignment = Alignment.CenterVertically) {
                            Text("${clock(at)} of ${clock(duration)}", Modifier.weight(1f), style = Type.label.copy(fontWeight = FontWeight.SemiBold))
                            Text(left(left), style = Type.label.copy(color = Ink.muted))
                        }
                        val ends = remember(at, duration) { DateFormat.getTimeInstance(DateFormat.SHORT).format(Date(System.currentTimeMillis() + (left * 1000).toLong())) }
                        Text("Ends at $ends if you resume now", Modifier.padding(top = 4.dp), style = Type.meta.copy(color = Ink.faint))
                    }
                }
                Text("Paused", Modifier.padding(top = 22.dp), style = Type.overline.copy(color = Ink.muted, fontSize = 13.sp))
            }
        }
    }
}

/** Before the first frame: the title's own backdrop, its logo, and a ring that fills. */
@Composable
private fun Loading(title: Title?, episode: Episode?, file: TorrentFile?, starting: Boolean, done: Boolean, progress: Progress?, via: String?, asking: Boolean, startFill: () -> Float) {
    val percent = startPercent(starting, progress.takeIf { via == null }, done, startFill)
    val ring by animateFloatAsState(percent / 100f, Motion.spatial(), label = "ring")
    Box(Modifier.fillMaxSize().background(Color.Black)) {
        (episode?.thumbnail ?: title?.art)?.let { art ->
            Artwork(art, title?.title.orEmpty(), Modifier.fillMaxSize().then(if (Build.VERSION.SDK_INT >= 31) Modifier.blur(10.dp) else Modifier), fallback = title?.art)
        }
        Box(Modifier.fillMaxSize().background(Brush.horizontalGradient(0f to Color.Black.copy(alpha = 0.92f), 0.7f to Color.Black.copy(alpha = 0.6f), 1f to Color.Black.copy(alpha = 0.45f))))
        Row(Modifier.align(Alignment.CenterStart).padding(start = Safe.x + 24.dp, end = Safe.x), verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                if (title != null) TitleMark(title, Modifier.widthIn(max = 520.dp), maxHeight = 100.dp)
                else Text(searchableName(file?.name.orEmpty()).ifBlank { file?.name.orEmpty() }, style = Type.hero, maxLines = 2)
                (episode?.let { "${episodeLabel(title, it.season, it.episode)}  ${it.name}" } ?: file?.let { fileEpisodeLabel(title, it.name) })
                    ?.let { Text(it, Modifier.padding(top = 12.dp), style = Type.title) }
                Row(Modifier.padding(top = 22.dp), verticalAlignment = Alignment.CenterVertically) {
                    val live = via != null || (progress?.peers ?: 0) > 0
                    Box(Modifier.size(9.dp).clip(CircleShape).background(if (live) Ink.good else Ink.faint))
                    Spacer(Modifier.width(10.dp))
                    Text(
                        when {
                            // The player opens on the file's first blocks; what it waits on next is still arriving.
                            starting -> when {
                                via != null -> "Starting playback  ·  from $via"
                                progress != null && progress.peers > 0 -> "Starting playback  ·  ${speed(progress.speed)}  ·  ${progress.peers} peers"
                                else -> "Starting playback"
                            }
                            asking -> "Checking TorBox"
                            progress == null -> "Finding peers"
                            progress.peers == 0 -> "Finding peers  ·  ${progress.dhtNodes} DHT nodes"
                            else -> "Buffering  ·  ${speed(progress.speed)}  ·  ${progress.peers} peers"
                        },
                        style = Type.label.copy(color = Ink.muted),
                    )
                }
            }
            Box(Modifier.size(120.dp), contentAlignment = Alignment.Center) {
                val red = Ink.accent
                Canvas(Modifier.fillMaxSize()) {
                    val stroke = 6.dp.toPx()
                    val inset = Offset(stroke / 2, stroke / 2)
                    val arc = Size(size.width - stroke, size.height - stroke)
                    drawArc(Color.White.copy(alpha = 0.12f), 0f, 360f, false, inset, arc, style = Stroke(stroke))
                    drawArc(red, -90f, 360f * ring, false, inset, arc, style = Stroke(stroke, cap = StrokeCap.Round))
                }
                Text("$percent%", style = Type.display.copy(fontSize = 24.sp))
            }
        }
    }
}

/** Ten seconds from the end: the next episode's still, its name, and a button that fills. */
@Composable
private fun UpNext(name: String, still: String?, fallback: String?, seconds: () -> Int, onPlay: () -> Unit, onCancel: () -> Unit, modifier: Modifier) {
    val play = remember { FocusRequester() }
    var visible by remember { mutableStateOf(false) }
    LaunchedEffect(Unit) { visible = true }
    AnimatedVisibility(visible, modifier, enter = fadeIn() + slideInHorizontally { it / 3 }) {
        Row(
            Modifier.clip(RoundedCornerShape(12.dp)).background(Color(0xF2141414)).padding(14.dp).focusGroup(),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Artwork(still, name, Modifier.width(200.dp).aspectRatio(16f / 9f).clip(RoundedCornerShape(8.dp)), fallback = fallback)
            Column(Modifier.padding(start = 18.dp).width(250.dp)) {
                Text("NEXT EPISODE", style = Type.overline.copy(color = Ink.muted))
                Text(name, Modifier.padding(top = 4.dp, bottom = 14.dp), style = Type.title, maxLines = 2, overflow = TextOverflow.Ellipsis)
                Row {
                    val left = seconds()
                    val fill by animateFloatAsState(1f - left / UP_NEXT_SECONDS.toFloat(), tween(900), label = "fill")
                    Focusable(onPlay, shape = CircleShape, scale = 1.05f, ring = false, requester = play) { focused ->
                        Box(Modifier.background(if (focused) Color.White else Color.White.copy(alpha = 0.85f)).height(42.dp).width(150.dp)) {
                            Box(Modifier.fillMaxHeight().fillMaxWidth(fill.coerceIn(0f, 1f)).background(Color.Black.copy(alpha = 0.14f)))
                            Row(Modifier.align(Alignment.Center), verticalAlignment = Alignment.CenterVertically) {
                                Lc(L.drawable.lucide_ic_play, tint = Color.Black, size = 16.dp)
                                Text("  Play  ${left}s", style = Type.label.copy(color = Color.Black, fontWeight = FontWeight.Bold))
                            }
                        }
                    }
                    Spacer(Modifier.width(10.dp))
                    TvButton("Cancel", onCancel)
                }
            }
        }
    }
    play.claim()
}

/** Audio and subtitles side by side, as Netflix lays them out, with the online search at the end. */
@Composable
private fun TracksPanel(
    tracks: Tracks?,
    subtitle: Int?,
    audio: Int?,
    subSize: String,
    onSubSize: (Int) -> Unit,
    onSubtitle: (Int?) -> Unit,
    onAudio: (Int) -> Unit,
    onFind: () -> Unit,
    delay: Long,
    onDelay: (Long) -> Unit,
    canSync: Boolean,
    syncNote: String?,
    onSync: () -> Unit,
    nightMode: Boolean,
    onNightMode: () -> Unit,
    onEqualizer: () -> Unit,
    audioDelay: Long,
    /** What the sound comes out of when not the TV itself: the delay is kept for it. */
    soundTo: String?,
    onAudioDelay: (Long) -> Unit,
    onDismiss: () -> Unit,
) {
    BackHandler(onBack = onDismiss)
    val first = remember { FocusRequester() }
    Box(Modifier.fillMaxSize().background(Brush.verticalGradient(0f to Color.Black.copy(alpha = 0.35f), 0.4f to Color.Black.copy(alpha = 0.85f), 1f to Color.Black.copy(alpha = 0.95f)))) {
        Row(Modifier.align(Alignment.BottomStart).fillMaxWidth().fillMaxHeight(0.72f).padding(horizontal = Safe.x + 24.dp).padding(bottom = Safe.y)) {
            TrackColumn("Audio", Modifier.weight(1f)) {
                val list = tracks?.audio.orEmpty()
                if (list.isEmpty()) item { Note("No audio tracks reported yet.") }
                itemsIndexed(list) { i, t ->
                    TrackRow(t.name, t.id == audio, if (i == 0) first else null) { onAudio(t.id) }
                }
                item {
                    Spacer(Modifier.height(10.dp))
                    TrackRow(if (nightMode) "Night mode on" else "Night mode off", nightMode, null, icon = L.drawable.lucide_ic_moon, onClick = onNightMode)
                    Text("Voices and quiet sounds louder, loud scenes held back.", Modifier.padding(start = 46.dp, bottom = 4.dp), style = Type.meta.copy(color = Ink.muted))
                }
                if (equalizerWorks) item { TrackRow("Equalizer", false, null, icon = L.drawable.lucide_ic_sliders_vertical, onClick = onEqualizer) }
                // Sound against picture, as the subtitles' own timing.
                item { TimingRow("%+.2f s", audioDelay, AUDIO_STEP, onAudioDelay) }
                soundTo?.let { item { Text("Kept for $it.", Modifier.padding(start = 78.dp, top = 4.dp), style = Type.meta.copy(color = Ink.muted), maxLines = 1, overflow = TextOverflow.Ellipsis) } }
            }
            Spacer(Modifier.width(48.dp))
            TrackColumn("Subtitles", Modifier.weight(1f)) {
                item { TrackRow("Off", subtitle == null, if (tracks?.audio.isNullOrEmpty()) first else null) { onSubtitle(null) } }
                itemsIndexed(tracks?.subtitles.orEmpty()) { _, t -> TrackRow(t.name, t.id == subtitle, null) { onSubtitle(t.id) } }
                item {
                    Spacer(Modifier.height(10.dp))
                    TrackRow("Find subtitles online…", false, null, icon = L.drawable.lucide_ic_search, onClick = onFind)
                }
                item {
                    Row(Modifier.padding(start = 14.dp, top = 10.dp), verticalAlignment = Alignment.CenterVertically) {
                        Text("Size", Modifier.width(64.dp), style = Type.title.copy(color = Ink.muted, fontWeight = FontWeight.Medium))
                        SizeStep(L.drawable.lucide_ic_a_arrow_down) { onSubSize(-1) }
                        Text(subSize.replaceFirstChar(Char::uppercase), Modifier.width(96.dp), style = Type.title.copy(fontWeight = FontWeight.Bold), textAlign = TextAlign.Center)
                        SizeStep(L.drawable.lucide_ic_a_arrow_up) { onSubSize(1) }
                    }
                }
                item { TimingRow("%+.1f s", delay, 100, onDelay) }
                if (canSync) item {
                    Spacer(Modifier.height(6.dp))
                    TrackRow("Sync to this line — press as someone starts speaking", false, null, icon = L.drawable.lucide_ic_audio_lines, onClick = onSync)
                    syncNote?.let { Text(it, Modifier.padding(start = 46.dp, top = 4.dp), style = Type.meta.copy(color = Ink.muted)) }
                }
            }
        }
    }
    first.claim()
}

/** Later or earlier than the picture, [step] ms a press; the middle puts it back. */
@Composable
private fun TimingRow(format: String, delay: Long, step: Long, onDelay: (Long) -> Unit) {
    Row(Modifier.padding(start = 14.dp, top = 10.dp), verticalAlignment = Alignment.CenterVertically) {
        Text("Timing", Modifier.width(64.dp), style = Type.title.copy(color = Ink.muted, fontWeight = FontWeight.Medium))
        SizeStep(L.drawable.lucide_ic_minus) { onDelay(delay - step) }
        Focusable({ onDelay(0) }, shape = CircleShape, scale = 1.06f, ring = false) { focused ->
            Text(
                format.format(delay / 1000.0),
                Modifier.width(96.dp).background(if (focused) Color.White else Color.Transparent).padding(vertical = 6.dp),
                style = Type.title.copy(color = if (focused) Color.Black else if (delay != 0L) Ink.accent else Color.White, fontWeight = FontWeight.Bold),
                textAlign = TextAlign.Center,
            )
        }
        SizeStep(L.drawable.lucide_ic_plus) { onDelay(delay + step) }
    }
}

@Composable
private fun SizeStep(@DrawableRes icon: Int, onClick: () -> Unit) {
    Focusable(onClick, shape = CircleShape, scale = 1.1f, ring = false) { focused ->
        Box(Modifier.size(44.dp).background(if (focused) Color.White else Color.White.copy(alpha = 0.12f)), contentAlignment = Alignment.Center) {
            Lc(icon, tint = if (focused) Color.Black else Color.White, size = 22.dp)
        }
    }
}

@Composable
internal fun TrackColumn(heading: String, modifier: Modifier, content: androidx.compose.foundation.lazy.LazyListScope.() -> Unit) {
    Column(modifier) {
        Text(heading, Modifier.padding(start = 14.dp, bottom = 14.dp), style = Type.display.copy(fontSize = 22.sp))
        LazyColumn(Modifier.focusGroup(), verticalArrangement = Arrangement.spacedBy(2.dp), content = content)
    }
}

@Composable
internal fun TrackRow(label: String, on: Boolean, requester: FocusRequester?, @DrawableRes icon: Int? = null, onClick: () -> Unit) {
    Focusable(onClick, Modifier.fillMaxWidth(), RoundedCornerShape(6.dp), 1.02f, ring = false, requester = requester) { focused ->
        Row(Modifier.background(if (focused) Color.White else Color.Transparent).fillMaxWidth().padding(horizontal = 14.dp, vertical = 10.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.size(22.dp)) {
                when {
                    icon != null -> Lc(icon, tint = if (focused) Color.Black else Ink.muted, size = 18.dp)
                    on -> Lc(L.drawable.lucide_ic_check, tint = if (focused) Color.Black else Color.White, size = 20.dp)
                }
            }
            Spacer(Modifier.width(10.dp))
            Text(
                label,
                style = Type.title.copy(color = if (focused) Color.Black else if (on) Color.White else Ink.muted, fontWeight = if (on) FontWeight.Bold else FontWeight.Medium),
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
    }
}

/** What is playing and how it is going — dropped frames climbing means the player is discarding them. */
@Composable
private fun StatsPanel(s: Stats?, progress: Progress?, file: TorrentFile?, duration: Double, ahead: Long) {
    fun mbps(kbps: Double) = "%.1f Mb/s".format(kbps / 1000)
    fun span(seconds: Double): String {
        val t = seconds.toLong()
        return when {
            t >= 3600 -> "${t / 3600}h ${t % 3600 / 60}m"
            t >= 60 -> "${t / 60}m ${t % 60}s"
            else -> "$t s"
        }
    }
    val rows = buildList {
        if (s == null) add("Player" to "Reading…")
        else {
            add("Player" to s.engine)
            add("Video" to listOfNotNull(s.videoCodec, if (s.width > 0) "${s.width}×${s.height}" else null, if (s.fps > 0) "%.3f fps".format(s.fps).replace(".000", "") else null).joinToString("  ·  ").ifEmpty { "—" })
            add("Audio" to listOfNotNull(s.audioCodec, if (s.channels > 0) "${s.channels} ch" else null, if (s.sampleRate > 0) "${s.sampleRate / 1000} kHz" else null, s.language).joinToString("  ·  ").ifEmpty { "—" })
            // "Arriving" is the swarm's rate: the player's own input is reads from the loopback
            // server, which run far faster than the torrent and said nothing about it.
            // Media3 knows a bitrate only where the container states one, and MKV does not: then the file's average.
            val video = s.contentKbps.takeIf { it > 0 }?.let { "${mbps(it)} video" }
                ?: file?.size?.takeIf { it > 0 && duration > 0 }?.let { "${mbps(it * 8 / duration / 1000)} average" }
                ?: "—"
            add("Bitrate" to video + (progress?.let { "  ·  ${mbps(it.speed * 8 / 1000.0)} arriving" } ?: ""))
            add("Frames" to "${s.displayed} shown  ·  ${s.lostFrames} dropped")
            // What's downloaded on from the playhead, in running time at the file's average rate: the
            // player's own buffer is only its read-ahead, a few seconds to half a minute, however much is on disk.
            val downloaded = file?.size?.takeIf { ahead >= 0 && it > 0 && duration > 0 }?.let { "${span(ahead * duration / it)} downloaded" }
            add("Buffer" to listOfNotNull(downloaded, "${s.cacheMs / 1000} s in the player", if (s.lostBuffers > 0) "${s.lostBuffers} audio gaps" else null).joinToString("  ·  "))
        }
        progress?.let { add("Swarm" to "${speed(it.speed)}  ·  ${it.peers} peers  ·  ${it.seeds} seeds") }
        file?.let { add("File" to "${bytes(it.size)}  ·  ${it.name}") }
    }
    Column(Modifier.widthIn(max = 560.dp).clip(RoundedCornerShape(10.dp)).background(Color.Black.copy(alpha = 0.78f)).padding(horizontal = 16.dp, vertical = 12.dp)) {
        rows.forEach { (label, value) ->
            Row(Modifier.padding(vertical = 2.dp)) {
                Text(label, Modifier.width(80.dp), style = Type.meta.copy(color = Ink.faint))
                // The file's name is long and is the one worth reading whole: it scrolls rather than being cut. Once:
                // scrolling on, it redrew the screen over the film 55 times a second.
                val scroll = if (label == "File") Modifier.basicMarquee(iterations = 1, initialDelayMillis = 1500, velocity = 40.dp) else Modifier
                Text(value, scroll, style = Type.meta.copy(color = Color.White), maxLines = 1, overflow = if (label == "File") TextOverflow.Clip else TextOverflow.Ellipsis)
            }
        }
    }
}

/** Best first: Change stream's quality chips. */
private val QUALITY_ORDER = listOf("4K", "2160p", "1080p", "720p", "480p")

/**
 * Change stream, as on the phone: the other releases of what is playing, down the right of the picture as
 * Episodes is, found as a title's page finds them, its rows those of that page; quality chips over them.
 * Picking one plays it from where this one was. The one playing is left out.
 */
@OptIn(androidx.compose.foundation.ExperimentalFoundationApi::class)
@Composable
private fun SourcesPanel(title: Title, episode: Episode?, playing: String?, runtime: Double, onPick: (Hit) -> Unit, onDismiss: () -> Unit) {
    BackHandler(onBack = onDismiss)
    var hits by remember { mutableStateOf<List<Hit>?>(null) }
    var busy by remember { mutableStateOf(true) }
    LaunchedEffect(title.imdb, episode?.id) {
        val onHits: OnHits = { hits = it }
        val all = runCatching {
            if (episode != null) searchEpisode(title, episode.season, episode.episode, onHits)
            else searchStreams(title.title, title.imdb, title.year?.take(4), type = title.type, onHits = onHits)
        }.getOrNull()
        if (all != null) hits = all
        busy = false
    }
    val others = hits.orEmpty().filter { it.uri != playing }
    var quality by remember { mutableStateOf<String?>(null) }
    val qualities = remember(others) { others.mapNotNull { it.quality }.distinct().sortedBy { q -> QUALITY_ORDER.indexOf(q).takeIf { it >= 0 } ?: QUALITY_ORDER.size } }
    val shown = others.filter { quality == null || it.quality == quality }
    val first = remember { FocusRequester() }
    val chips = remember { FocusRequester() }
    Box(Modifier.fillMaxSize()) {
        Column(
            Modifier.align(Alignment.CenterEnd).fillMaxHeight().width(500.dp).background(Color.Black.copy(alpha = 0.92f))
                .padding(start = 20.dp, end = Safe.x, top = Safe.y, bottom = Safe.y),
        ) {
            Row(Modifier.padding(bottom = 10.dp), verticalAlignment = Alignment.CenterVertically) {
                Text("Change stream", Modifier.weight(1f), style = Type.title.copy(color = Color.White, fontWeight = FontWeight.Bold))
                if (busy) Spinner(size = 22.dp)
            }
            if (qualities.size > 1) LazyRow(Modifier.focusRestorer(chips).padding(bottom = 12.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                itemsIndexed(listOf<String?>(null) + qualities) { i, q -> Chip(q ?: "All", q == quality, onClick = { quality = q }, requester = chips.takeIf { i == 0 }) }
            }
            if (!busy && shown.isEmpty()) Text(if (others.isEmpty()) "No other release found." else "None in $quality.", style = Type.body.copy(color = Color.White.copy(alpha = 0.7f)))
            androidx.compose.runtime.CompositionLocalProvider(androidx.compose.foundation.gestures.LocalBringIntoViewSpec provides rememberMinimalScroll(24.dp)) {
                LazyColumn(Modifier.weight(1f).focusRestorer(), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    itemsIndexed(shown, key = { _, h -> h.id }) { i, hit ->
                        Source(hit, runtimeSeconds = runtime, requester = first.takeIf { i == 0 }) { onPick(hit) }
                    }
                }
            }
        }
    }
    // On the first release once there is one; until then, nothing in the panel can take the remote.
    first.claim(shown.firstOrNull()?.id)
}

/** Every episode of the show down the right of the picture, by season, focus on the one playing; OK plays one. */
@OptIn(androidx.compose.foundation.ExperimentalFoundationApi::class)
@Composable
private fun EpisodesPanel(title: Title, playing: Episode?, onPlay: (Episode) -> Unit, onDismiss: () -> Unit) {
    BackHandler(onBack = onDismiss)
    val history by History.items.collectAsState()
    val library by WatchedEverywhere.collectAsState(Stremio.library.value)
    val seen = remember(history, library, title.episodes) { episodeProgress(history, title.imdb, library, title.episodes) }
    val hideUnseen = SettingsStore.value.collectAsState().value.hideSpoilers
    // Specials after the seasons.
    val seasons = remember(title.episodes) { title.episodes.map { it.season }.distinct().sortedBy { if (it == 0) Int.MAX_VALUE else it } }
    val start = remember { playing?.season ?: seasons.first() }
    var season by remember { mutableStateOf(start) }
    val target = remember { FocusRequester() }
    Box(Modifier.fillMaxSize()) {
        Column(
            Modifier.align(Alignment.CenterEnd).fillMaxHeight().width(440.dp).background(Color.Black.copy(alpha = 0.92f))
                .padding(start = 20.dp, end = Safe.x, top = Safe.y, bottom = Safe.y),
        ) {
            Text("Episodes", Modifier.padding(bottom = 10.dp), style = Type.title.copy(color = Color.White, fontWeight = FontWeight.Bold))
            // Up from the list, whose rows are as wide as the panel: the season on show, not the chip over
            // the row's middle. The row opens at that season.
            val seasonLead = remember { FocusRequester() }
            val seasonAt = seasons.indexOf(season).coerceAtLeast(0)
            if (seasons.size > 1) LazyRow(Modifier.focusRestorer(seasonLead).padding(bottom = 12.dp), state = rememberLazyListState(seasonAt), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                itemsIndexed(seasons, key = { _, s -> s }) { i, s ->
                    // A green tick on a season watched through.
                    val done = seasonWatched(title.episodes, s, seen)
                    Chip(if (s == 0) "Specials" else "Season $s", s == season, onClick = { season = s }, requester = seasonLead.takeIf { i == seasonAt }, trailing = L.drawable.lucide_ic_check.takeIf { done }, trailingTint = Ink.good)
                }
            }
            key(season) {
                val shown = remember { title.episodes.filter { it.season == season } }
                // TMDB's stills where metahub's are missing, as on the title's page (JJK past season 1).
                val stills by androidx.compose.runtime.produceState(emptyMap<Int, String>(), title.imdb, season) { value = Tmdb.stills(title.imdb, season) }
                val aim = shown.indexOfFirst { it.id == playing?.id }.coerceAtLeast(0)
                androidx.compose.runtime.CompositionLocalProvider(androidx.compose.foundation.gestures.LocalBringIntoViewSpec provides rememberMinimalScroll(24.dp)) {
                    LazyColumn(Modifier.weight(1f).focusRestorer(), state = rememberLazyListState(aim), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        itemsIndexed(shown, key = { _, e -> e.id }) { i, ep ->
                            val part = seen[Ep(ep.season, ep.episode)] ?: 0.0
                            val hidden = hideUnseen && ep.id != playing?.id && part < STARTED
                            Focusable({ onPlay(ep) }, Modifier.fillMaxWidth(), RoundedCornerShape(8.dp), 1.02f, requester = if (i == aim && season == start) target else null) {
                                Row(Modifier.fillMaxWidth().background(if (ep.id == playing?.id) Color.White.copy(alpha = 0.12f) else Color.Transparent).padding(6.dp), verticalAlignment = Alignment.CenterVertically) {
                                    Box(Modifier.width(132.dp).aspectRatio(16f / 9f).clip(RoundedCornerShape(6.dp)).background(Color.Black)) {
                                        val fallback = stills[ep.episode] ?: title.wide
                                        SpoilerArt(ep.thumbnail ?: fallback, ep.name, fallback, hidden)
                                        if (part > 0 && !isWatched(part)) ProgressLine(part.toFloat(), Modifier.align(Alignment.BottomStart))
                                        if (isWatched(part)) Box(Modifier.align(Alignment.TopEnd).padding(5.dp).size(20.dp).clip(CircleShape).background(Ink.good), contentAlignment = Alignment.Center) {
                                            Lc(L.drawable.lucide_ic_check, tint = Color.White, size = 13.dp)
                                        }
                                    }
                                    Column(Modifier.padding(start = 12.dp).weight(1f)) {
                                        Text(if (hidden) "Episode ${ep.episode}" else "${ep.episode}. ${ep.name}", style = Type.label.copy(color = Color.White, fontWeight = FontWeight.SemiBold), maxLines = 2, overflow = TextOverflow.Ellipsis)
                                        if (isWatched(part)) Row(Modifier.padding(top = 2.dp), verticalAlignment = Alignment.CenterVertically) {
                                            Lc(L.drawable.lucide_ic_check, tint = Ink.good, size = 14.dp)
                                            Text(" Watched", style = Type.meta.copy(color = Ink.good, fontWeight = FontWeight.SemiBold))
                                        }
                                        if (ep.id == playing?.id) Text("Now playing", Modifier.padding(top = 2.dp), style = Type.meta.copy(color = Color.White.copy(alpha = 0.7f)))
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }
    target.claim()
}
