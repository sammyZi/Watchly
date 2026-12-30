package com.torrentviewer.mobile

import android.app.PictureInPictureParams
import android.content.Context
import android.content.pm.ActivityInfo
import android.os.Build
import android.provider.Settings as SystemSettings
import android.util.Log
import android.util.Rational
import android.view.WindowManager
import androidx.activity.compose.BackHandler
import androidx.activity.compose.LocalActivity
import androidx.annotation.DrawableRes
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.LinearOutSlowInEasing
import androidx.compose.foundation.layout.IntrinsicSize
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.snap
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideInVertically
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.basicMarquee
import androidx.compose.foundation.border
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.wrapContentHeight
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.MutableState
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableDoubleStateOf
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.blur
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.zIndex
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.torrentviewer.core.Artwork
import com.torrentviewer.core.TORBOX_STALL_MS
import com.torrentviewer.core.NeedsVlc
import com.torrentviewer.core.TORBOX_STALL_NOTE
import com.torrentviewer.core.Ep
import com.torrentviewer.core.Episode
import com.torrentviewer.core.History
import com.torrentviewer.core.Stremio
import com.torrentviewer.core.WatchedEverywhere
import com.torrentviewer.core.episodeProgress
import com.torrentviewer.core.isWatched
import com.torrentviewer.core.seasonWatched
import com.torrentviewer.core.ExoView
import com.torrentviewer.core.Facts
import com.torrentviewer.core.Secrets
import com.torrentviewer.core.Ink
import com.torrentviewer.core.Intro
import com.torrentviewer.core.IntroDb
import com.torrentviewer.core.Intros
import com.torrentviewer.core.Kv
import com.torrentviewer.core.Span
import com.torrentviewer.core.skipAt
import com.torrentviewer.core.Chapter
import com.torrentviewer.core.chapterAt
import com.torrentviewer.core.ContentGuide
import com.torrentviewer.core.ContentWarning
import com.torrentviewer.core.AUDIO_MOST
import com.torrentviewer.core.AUDIO_STEP
import com.torrentviewer.core.STARTED
import com.torrentviewer.core.STILL_AFTER
import com.torrentviewer.core.SpoilerArt
import com.torrentviewer.core.Warnings
import com.torrentviewer.core.appName
import com.torrentviewer.core.playIntent
import com.torrentviewer.core.playedElsewhere
import com.torrentviewer.core.seekTint
import com.torrentviewer.core.soundOut
import com.torrentviewer.core.Tmdb
import com.torrentviewer.core.Lc
import com.torrentviewer.core.LocalFileServer
import com.google.android.gms.cast.MediaSeekOptions
import com.google.android.gms.cast.framework.CastSession
import com.google.android.gms.cast.framework.SessionManagerListener
import android.net.Uri
import java.io.File
import com.torrentviewer.core.Motion
import com.torrentviewer.core.Note
import com.torrentviewer.core.Progress
import com.torrentviewer.core.ProgressLine
import com.torrentviewer.core.SavedSub
import com.torrentviewer.core.SettingsStore
import com.torrentviewer.core.resizeSubtitles
import com.torrentviewer.core.Spinner
import com.torrentviewer.core.Stats
import com.torrentviewer.core.Sub
import com.torrentviewer.core.findSubtitles
import com.torrentviewer.core.LANGS
import com.torrentviewer.core.langName
import com.torrentviewer.core.Title
import com.torrentviewer.core.TitleMark
import com.torrentviewer.core.TorrentFile
import com.torrentviewer.core.Tracks
import com.torrentviewer.core.Type
import com.torrentviewer.core.Video
import com.torrentviewer.core.VlcView
import com.torrentviewer.core.Watch
import com.torrentviewer.core.Party
import com.torrentviewer.core.PartyAsk
import com.torrentviewer.core.PartyDriver
import com.torrentviewer.core.PartyPlayer
import com.torrentviewer.core.Floater
import com.torrentviewer.core.partyMedia
import com.torrentviewer.core.PARTY_REACTIONS
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.ime
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.layout.heightIn
import androidx.compose.ui.unit.Dp
import com.torrentviewer.core.bytes
import com.torrentviewer.core.clock
import com.torrentviewer.core.episodeTag
import com.torrentviewer.core.eqGains
import com.torrentviewer.core.episodeLabel
import com.torrentviewer.core.fileEpisodeLabel
import com.torrentviewer.core.left
import com.torrentviewer.core.parseEpisode
import com.torrentviewer.core.isOut
import com.torrentviewer.core.sameTrack
import com.torrentviewer.core.searchEpisode
import com.torrentviewer.core.searchStreams
import com.torrentviewer.core.Hit
import com.torrentviewer.core.OnHits
import com.torrentviewer.core.searchableName
import com.torrentviewer.core.trackForLang
import com.torrentviewer.core.speed
import com.torrentviewer.core.swipeSeconds
import com.torrentviewer.core.startPercent
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.videolan.libvlc.MediaPlayer
import java.text.DateFormat
import java.util.Date
import kotlin.math.abs
import kotlin.math.roundToInt
import com.composables.icons.lucide.R as L

/** How long the controls stay up after the last touch. */
private const val HIDE_MS = 4000L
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
/** Sleep timer steps, in minutes; -1 is "at the end of this episode". */
private val SLEEP = listOf(0, 15, 30, 60, -1)
/** The Up Next card: long enough to cancel before the credits, short enough not to sit over the last scene. */
private const val UP_NEXT_SECONDS = 30
/** Next pressed this far in counts the episode watched: see goNext. */
private const val NEXT_FINISHES = 0.7
/** How long an episode that hasn't shown a picture yet ignores Next: see goNext. */
private const val NEXT_SETTLE_MS = 8_000L
/** Press and hold the picture: this speed until the finger lifts, as YouTube does. */
private const val HOLD_RATE = 2f
/** Long enough that a slow tap is still a tap. */
private const val HOLD_MS = 450L
/** A second tap inside this is a double tap, so a single one waits it out. */
private const val DOUBLE_TAP_MS = 220L
/** libVLC's own buffer by bitrate; three seconds rides out a torrent's bursts. */
private fun cacheMsFor(bytesPerSecond: Double) = if (bytesPerSecond > 4_000_000) 6000 else 3000
/** Seeks further than this also aim the torrent at the target before the player asks for it. */
private const val AIM_SECONDS = 30.0
/** A stream that ends this far from its runtime gave up; reopen it, at most this many times. */
private const val EARLY_END_SECONDS = 60.0
private const val MAX_RECOVERIES = 3
/** No new time this long means stalled: the stream blocks below anything the player reports. */
private const val STALL_MS = 1200L
/** The bar stops holding a seek target this long after it, landed or not. */
private const val SEEK_HOLD_MS = 45_000L
/** A seek with no new connection and the player still starved this long reopens the stream. */
private const val SEEK_CHECK_MS = 2500L

/** Its stretch of the bar. Apart from each other, and from the played part's red, to colour-blind eyes too. */
private val Span.tint
    get() = when (this) {
        Span.RECAP -> Color(0xFF22B8CF)
        Span.INTRO -> Color(0xFFFFC93C)
        Span.CREDITS -> Color(0xFFA970FF)
    }

/** A seek that has not landed:the player goes on reporting the old time until it does. */
private class Seeking(val target: Double, val from: Double, val since: Long, val connections: Long)

private enum class Panel { CHAPTERS, TRACKS, SPEED, ASPECT, FIND, LANG, MORE, EPISODES, PARTY, SOURCES, EQUALIZER }

private data class Flash(val seconds: Int, val id: Long)

private data class Hud(@DrawableRes val icon: Int?, val text: String, val tint: Color = Color.White, val id: Long = System.nanoTime())

private fun rateLabel(r: Float) = "${r.toString().removeSuffix(".0")}×"

private fun delta(seconds: Double): String {
    val n = abs(seconds).toLong()
    return "${if (seconds < 0) "−" else "+"}${n / 60}:%02d".format(n % 60)
}

@Composable
fun PlayerScreen(watch: Watch) {
    Fullscreen()
    // Over video the page is always dark, whatever the app's theme; it comes back on the way out.
    DisposableEffect(Unit) {
        val was = Ink.isDark
        Ink.use(true)
        onDispose { Ink.use(was) }
    }
    // Survives the next episode starting: "pause in 30 minutes" means from when it was set.
    val sleep = remember { mutableIntStateOf(0) }
    val sleepEnds = remember { mutableLongStateOf(0L) }
    // The lock too: whoever it keeps off the screen is still there when the next episode starts.
    val lock = remember { mutableStateOf(false) }
    // Episodes that went by without a touch: counted through them, so it can't be the player's own.
    val untouched = remember { mutableIntStateOf(0) }
    // The film over in the mini window: that closes, or it showed a tiny Home.
    val activity = LocalActivity.current
    DisposableEffect(Unit) { onDispose { if (Pip.active && watch.phase != com.torrentviewer.core.Phase.PLAYING) activity?.moveTaskToBack(true) } }
    // Everything else resets per file — a new episode is a new player.
    key(watch.playId) { Player(watch, sleep, sleepEnds, lock, untouched) }
}

/**
 * Landscape, bars hidden — for as long as the player is up. The video keeps the screen on while it plays. The rest of the app is
 * portrait only (the manifest says so), and that is where it goes back to. Brightness goes back to the system's after.
 */
@Composable
private fun Fullscreen() {
    val activity = LocalActivity.current ?: return
    val view = LocalView.current
    DisposableEffect(Unit) {
        activity.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
        val bars = WindowCompat.getInsetsController(activity.window, view)
        bars.systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        bars.hide(WindowInsetsCompat.Type.systemBars())
        onDispose {
            bars.show(WindowInsetsCompat.Type.systemBars())
            activity.window.attributes = activity.window.attributes.apply { screenBrightness = WindowManager.LayoutParams.BRIGHTNESS_OVERRIDE_NONE }
            activity.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_PORTRAIT
        }
    }
}

/**
 * One short buzz, from the motor itself: View haptics follow the system's touch-feedback
 * setting, which some phones (this vivo) leave off — the hold for 2× went silent there.
 */
private fun buzz(context: Context) {
    val vibrator = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
        (context.getSystemService(Context.VIBRATOR_MANAGER_SERVICE) as? android.os.VibratorManager)?.defaultVibrator
    } else {
        @Suppress("DEPRECATION")
        context.getSystemService(Context.VIBRATOR_SERVICE) as? android.os.Vibrator
    } ?: return
    runCatching {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) vibrator.vibrate(android.os.VibrationEffect.createOneShot(35, android.os.VibrationEffect.DEFAULT_AMPLITUDE))
        else @Suppress("DEPRECATION") vibrator.vibrate(35)
    }
}

/** The window's brightness 0–1, starting from the system's own level. */
private fun brightnessOf(activity: android.app.Activity): Float {
    val own = activity.window.attributes.screenBrightness
    if (own >= 0) return own
    return runCatching { SystemSettings.System.getInt(activity.contentResolver, SystemSettings.System.SCREEN_BRIGHTNESS) / 255f }.getOrDefault(0.5f)
}

@Composable
private fun Player(watch: Watch, sleepState: MutableState<Int>, sleepEndsState: MutableState<Long>, lock: MutableState<Boolean>, untouched: MutableState<Int>) {
    var sleep by sleepState
    var sleepEnds by sleepEndsState
    val engine = watch.engine
    val scope = rememberCoroutineScope()
    val context = LocalContext.current
    val activity = LocalActivity.current
    val ready by engine.ready.collectAsState()
    // A State, not a value: read where it is shown, so a tick does not recompose the player.
    val progressState = engine.progress.collectAsState()
    val title = watch.title
    val file = watch.playingFile
    // Again once the show's episode list is in: opened before it, the file looked like no episode at all.
    val episode = remember(file, title) { watch.playingEpisode(file) }
    val next = watch.next
    /** No next file in this torrent: the show's next episode, found online when asked for. */
    val onlineNext = remember(title, episode, next) {
        if (next != null || title == null || episode == null) null
        else title.episodes.indexOfFirst { it.id == episode.id }.takeIf { it >= 0 }?.let { title.episodes.getOrNull(it + 1) }
            // One not out yet has nothing to find.
            ?.takeIf { it.isOut() }
    }
    val nextEpisode = remember(next, title) { watch.episodeOf(next) } ?: onlineNext
    /** The next one's name and picture give something away, and the viewer asked for neither. */
    val hideNext = SettingsStore.value.collectAsState().value.hideSpoilers
    val startAt = remember { watch.startAt() }
    val bitrate = remember { file?.size?.let { size -> watch.item?.durations?.get(watch.playingIndex)?.takeIf { it > 0 }?.let { size / it } } ?: 0.0 }
    /** Intros are per show; a film has no recurring titles. */
    val show = remember(title, file) {
        if (title?.isSeries == true || parseEpisode(file?.name.orEmpty()) != null) title?.imdb ?: watch.item?.imdb ?: title?.title else null
    }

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
    var lastTouch by remember { mutableLongStateOf(0L) }
    var panel by remember { mutableStateOf<Panel?>(null) }
    var info by remember { mutableStateOf(false) }
    var stats by remember { mutableStateOf<Stats?>(null) }
    /** Bytes downloaded straight on from the playhead; -1 when it isn't a torrent. */
    var ahead by remember { mutableStateOf(-1L) }
    var tracks by remember { mutableStateOf<Tracks?>(null) }
    var subtitle by remember { mutableStateOf<Int?>(null) }
    var audio by remember { mutableStateOf<Int?>(null) }
    // Speed and picture carry from one video to the next.
    var rate by remember { mutableFloatStateOf(SettingsStore.value.value.playbackRate) }
    var scale by remember { mutableIntStateOf(SCALES.indexOfFirst { it.second == SettingsStore.value.value.playerScale }.coerceAtLeast(0)) }
    /** Audio, subtitles: the preferred language already tried, or the viewer already chose. */
    val langDone = remember { booleanArrayOf(false, false) }
    /** What was on when the other player took over, until that one has listed as much: its [Tracks.spuId] and [Tracks.audioId]. */
    var kept by remember { mutableStateOf<Tracks?>(null) }
    /** Subtitle offset in ms; positive shows them later. */
    var subDelay by remember { mutableLongStateOf(0L) }
    /** What subtitle sync last did, and whether it worked: shown in the subtitle panel. */
    var syncNote by remember { mutableStateOf<Pair<String, Boolean>?>(null) }
    /** The line a tap last moved, never moved again by the next tap: see SubtitleSync.match. */
    var syncedLine by remember { mutableStateOf<Long?>(null) }
    val cast = remember { castContext(context) }
    var castSession by remember { mutableStateOf(cast?.sessionManager?.currentCastSession?.takeIf { it.isConnected }) }
    var castPaused by remember { mutableStateOf(false) }
    var noNext by remember { mutableStateOf(false) }
    /** Played to its end, and waiting on the next one's sources: with none found it is over. */
    var ended by remember { mutableStateOf(false) }
    var scrub by remember { mutableStateOf<Double?>(null) }
    var hud by remember { mutableStateOf<Hud?>(null) }
    var flash by remember { mutableStateOf<Flash?>(null) }
    var external by remember { mutableStateOf(watch.savedSubs()) }
    var found by remember { mutableStateOf<List<Sub>?>(null) }
    var finding by remember { mutableStateOf(false) }
    var advanced by remember { mutableStateOf(false) }
    val openedAt = remember { android.os.SystemClock.elapsedRealtime() }
    var locked by lock
    /** Fetch the whole file, or only the next few minutes past the playhead; remembered for the next video. */
    var wholeFile by remember { mutableStateOf(SettingsStore.value.value.wholeFile.also { engine.wholeFile = it }) }
    /** Locked, with the lock icon up in its corner. */
    var lockShown by remember { mutableStateOf(false) }
    var boosting by remember { mutableStateOf(false) }
    /** This episode's recap and intro once IntroDB answers; until then, an intro marked on this phone before. */
    var skips by remember { mutableStateOf(listOfNotNull(show?.let(Intros::get))) }
    var chapters by remember { mutableStateOf<List<Chapter>>(emptyList()) }
    /** Up as the episode ends: is anyone still watching? */
    var askStill by remember { mutableStateOf(false) }
    var nightMode by remember { mutableStateOf(SettingsStore.value.value.nightMode) }
    val eqGains = SettingsStore.value.collectAsState().value.eqGains
    LaunchedEffect(eqGains) { view.value?.equalizer = eqGains }
    /** What the sound comes out of, and how much later than the picture it plays there. */
    var soundTo by remember { mutableStateOf("phone") }
    var audioDelay by remember { mutableLongStateOf(0L) }
    /** Handed to the app picked in Settings instead of playing here; its name, for the card. */
    var outside by remember { mutableStateOf(SettingsStore.value.value.externalPlayer.takeIf { it.isNotEmpty() && Party.room == null }) }
    val pip = Pip.active
    val waiting = ready == null || !loaded
    /** The watch party this phone is in, if any, and its side of this player — shared with the TV. */
    val room = Party.room
    val wp = remember { PartyDriver(watch) }
    val guest = wp.guest
    // Paused, the screen may go off as anywhere else, but not in a party: that pause may be someone else's, and a dark phone stops its film.
    val screen = LocalView.current
    val partying = room != null
    DisposableEffect(partying) {
        screen.keepScreenOn = partying
        onDispose { screen.keepScreenOn = false }
    }
    /** Playing, but no new time for a while: starved, even where the player doesn't say buffering. */
    var stalled by remember { mutableStateOf(false) }

    fun show() {
        controls = true
        lastTouch = System.currentTimeMillis()
    }

    fun say(text: String, @DrawableRes icon: Int? = null, tint: Color = Color.White) {
        hud = Hud(icon, text, tint)
    }

    /** Before the other player takes over mid-film: the subtitle and sound that were on, found again in its own list. */
    fun handOver() {
        kept = tracks?.copy(spuId = subtitle ?: -1, audioId = audio ?: -1)
        if (tracks == null) langDone.fill(false)
        // Track ids are the backend's own.
        tracks = null
        subtitle = null
        audio = null
    }

    /** The subtitle files to sync against: the torrent's own and any downloaded. */
    fun subtitleFilesNow(): List<String> = ready?.subtitleFiles.orEmpty() + external.map { it.path }

    /** Put a sync's delay in, and say what it did in the panel and over the picture. */
    fun applySync(ms: Long) {
        if (kotlin.math.abs(ms - subDelay) < 150) {
            syncNote = "Already in sync." to true
            return
        }
        engine.note("player: subtitle tap sync set the delay to ${ms}ms (was ${subDelay}ms)")
        subDelay = ms
        val seconds = "%.1f".format(kotlin.math.abs(ms) / 1000.0)
        val what = if (ms >= 0) "$seconds s later" else "$seconds s earlier"
        syncNote = "Synced. Subtitles now show $what." to true
        say("Subtitles synced: $what", L.drawable.lucide_ic_circle_check)
        if (view.value?.setSubtitleDelay(ms) == false) {
            say("Switching to VLC to bring subtitles earlier", L.drawable.lucide_ic_captions)
            handOver()
            vlc = true
        }
    }

    fun togglePause() {
        val v = view.value ?: return
        // In a party, Play and Pause may be the party's: asked, or "go on without them".
        if (wp.onTogglePause()) {
            show()
            return
        }
        v.setPaused(!v.isPaused)
        paused = v.isPaused
        show()
    }

    /** Out of the player — and off the TV, whose stream stops with us, and out of the party (ended, for its leader). */
    fun leave() {
        if (castSession != null) runCatching { cast?.sessionManager?.endCurrentSession(true) }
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
                watch.notes.tryEmit("No sources found for $tag.")
                advanced = false
                onNone()
            } else {
                watch.stream(hit, t, tag, ep)
            }
        }
    }

    /** [done]: from the credits, so this one is watched however early they began. */
    fun goNext(done: Boolean = false) {
        // A guest goes on when the leader does.
        if (advanced || guest) return
        // Next is a new player, its guard down, with its Next button where the last one was: a second tap
        // while the episode was still opening went on again — Next on 13 played 15. Not until this one
        // shows a picture, or has been opening a good while (a stuck one can still be skipped).
        if (!loaded && android.os.SystemClock.elapsedRealtime() - openedAt < NEXT_SETTLE_MS) return
        // Next late in an episode is done with it: an anime's ending and preview are skipped before the watched mark.
        val left = if (duration > 0 && (done || at / duration >= NEXT_FINISHES)) duration else at
        val sibling = next
        if (sibling != null) {
            advanced = true
            watch.playSibling(sibling, left)
            return
        }
        findEpisode(onlineNext ?: return, left) {
            noNext = true
            if (ended) watch.exit()
        }
    }

    /** On by itself as an episode ends — but not all night: see [STILL_AFTER]. */
    fun autoNext() {
        if (advanced || askStill || guest) return
        val more = next != null || (onlineNext != null && !noNext)
        if (more && SettingsStore.value.value.stillWatching && untouched.value >= STILL_AFTER - 1 && Party.room == null && castSession == null) {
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
        panel = null
        if (advanced || ep.id == episode?.id) return
        val sibling = watch.fileOf(ep) ?: return findEpisode(ep)
        advanced = true
        if (at > 0) watch.savePosition(at)
        watch.playSibling(sibling)
    }

    fun mediaCard() {
        if (castSession != null) return
        MediaCard.update(
            title = title?.title ?: watch.item?.label ?: "Watchly",
            subtitle = episode?.let { "${episodeLabel(title, it.season, it.episode)}  “${it.name}”" },
            paused = paused || !loaded,
            positionMs = (at * 1000).toLong(),
            durationMs = (duration * 1000).toLong(),
            rate = rate,
            hasNext = (next != null || onlineNext != null) && !noNext,
        )
    }

    val seeking = remember { mutableStateOf<Seeking?>(null) }
    val seekCheck = remember { mutableStateOf<Job?>(null) }

    /** [party]: a jump the watch party decided on — any other a guest is asked about first. */
    fun seekTo(seconds: Double, party: Boolean = false) {
        if (!party && wp.onSeek(seconds)) return
        val target = seconds.coerceIn(0.0, maxOf(0.0, if (duration > 0) duration - 1 else seconds))
        val v = view.value ?: return
        val from = at
        at = target
        ended = false
        val ms = (target * 1000).toLong()
        if (duration > 0 && abs(target - from) > AIM_SECONDS) scope.launch(Dispatchers.IO) { engine.setPosition(target / duration) }
        // Starved, the player would act on the seek only once the piece it is blocked on
        // arrives — seconds, or a minute in a thin swarm. Reopening there does not wait.
        val reopen = engine.starved()
        val s = Seeking(target, from, System.currentTimeMillis(), engine.connections())
        seeking.value = s
        if (reopen) v.reload(ms) else v.seekTo(ms)
        mediaCard()
        wp.tell()
        seekCheck.value?.cancel()
        if (reopen) return
        // It can starve just after the check; if the seek has gone nowhere, reopen then.
        seekCheck.value = scope.launch {
            delay(SEEK_CHECK_MS)
            if (seeking.value === s && engine.connections() == s.connections && engine.starved()) view.value?.reload(ms)
        }
    }

    /** Taps in a row in one direction add up to one running total, as on YouTube. */
    fun skip(seconds: Int) {
        val now = System.currentTimeMillis()
        val prev = flash
        val sum = if (prev != null && now - prev.id < 1000 && (prev.seconds < 0) == (seconds < 0)) prev.seconds + seconds else seconds
        flash = Flash(sum, now)
        seekTo(at + seconds)
    }

    fun cycleSleep() {
        val i = (sleep + 1) % SLEEP.size
        sleep = i
        sleepEnds = System.currentTimeMillis() + SLEEP[i] * 60_000L
        say(
            when {
                SLEEP[i] == 0 -> "Sleep timer off"
                SLEEP[i] < 0 -> "Stop after this episode"
                else -> "Pause in ${SLEEP[i]} min"
            },
            L.drawable.lucide_ic_moon,
        )
    }

    /* ------------------------------------------------------------ pip */

    fun pipParams(): PictureInPictureParams? {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return null
        val b = PictureInPictureParams.Builder()
        // The film's shape, inside the range Android accepts (it throws outside 1:2.39–2.39:1).
        view.value?.stats()?.takeIf { it.width > 0 && it.height > 0 }?.let { s ->
            val ratio = (s.width.toDouble() / s.height).coerceIn(1 / 2.39, 2.39)
            b.setAspectRatio(Rational((ratio * 1000).toInt(), 1000))
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            // Only from the PiP button: Home pauses the film instead (the ON_STOP observer below).
            b.setAutoEnterEnabled(false)
            b.setSeamlessResizeEnabled(false)
        }
        return b.build()
    }
    val canPip = remember { Pip.supported(context) }
    DisposableEffect(Unit) {
        onDispose {
            if (canPip && Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                runCatching { activity?.setPictureInPictureParams(PictureInPictureParams.Builder().setAutoEnterEnabled(false).build()) }
            }
        }
    }
    LaunchedEffect(pip) {
        if (pip) {
            controls = false
            panel = null
        }
    }

    /* ------------------------------------------------------------ media card */

    // The shade's and the lock screen's controls, and a headset's buttons. Casting, the
    // Cast SDK shows its own.
    val local = castSession == null
    val hasNext = (next != null || onlineNext != null) && !noNext
    val nextNow by rememberUpdatedState {
        untouched.value = 0
        goNext()
    }
    val seekNow by rememberUpdatedState { s: Double -> seekTo(s) }
    DisposableEffect(local) {
        val remote = object : MediaCard.Remote {
            override fun play() {
                if (wp.onRemotePlay()) return
                view.value?.setPaused(false)
                paused = false
            }
            override fun pause() {
                view.value?.setPaused(true)
                paused = true
                if (at > 0) watch.savePosition(at)
            }
            override fun next() = nextNow()
            override fun seek(ms: Long) = seekNow(ms / 1000.0)
        }
        if (local) MediaCard.start(context, remote)
        onDispose { MediaCard.stop(remote) }
    }
    // The system runs the card's clock on from each update; this keeps it honest through stalls.
    LaunchedEffect(local, title, episode, paused, loaded, duration, rate, hasNext) {
        if (!local) return@LaunchedEffect
        while (true) {
            mediaCard()
            delay(10_000)
        }
    }
    LaunchedEffect(local, title) {
        if (local) MediaCard.artwork(title?.poster ?: watch.item?.poster)
    }

    /* ------------------------------------------------------------ watch party */

    // The party's side of this player, the same code as the TV's: core/PartyDriver.
    val partyPlayer = remember {
        // The player's own state by other names: inside the object, `paused` or `say` would be the object's.
        val pausedNow = { paused }
        val loadedNow = { loaded }
        val boostingNow = { boosting }
        val rateNow = { rate }
        val seekingNow = { seeking.value != null }
        val starvedNow = { buffering || (stalled && !paused) }
        val pause = { on: Boolean ->
            view.value?.setPaused(on)
            paused = on
        }
        val show = { r: Float -> rate = r }
        val tell = { text: String, icon: Int? -> say(text, icon) }
        object : PartyPlayer {
            override fun time() = (view.value?.time ?: 0L) / 1000.0
            override val spot get() = at
            override val paused get() = pausedNow()
            override val loaded get() = loadedNow()
            override val starved get() = starvedNow()
            override val seeking get() = seekingNow()
            override val boosting get() = boostingNow()
            // Holding for 2× counts: the room goes at the speed the leader's film really runs at.
            override val rate get() = if (boostingNow()) HOLD_RATE else rateNow()
            override val fileName get() = file?.name
            override fun setPaused(on: Boolean) = pause(on)
            override fun steerRate(r: Float) {
                view.value?.setRate(r)
            }
            override fun showRate(r: Float) = show(r)
            override fun jump(seconds: Double) = seekTo(seconds, party = true)
            override fun say(text: String, icon: Int?) = tell(text, icon)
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

    /**
     * Shares the film's artwork with the party code: the code and where to type it as the text, the poster as
     * the picture. With no art to be had (offline, no poster) it is the text alone. A room from an older link has
     * no code, and shares that link.
     */
    fun invite(r: com.torrentviewer.core.Room) {
        val film = r.film ?: watch.partyMedia()
        val art = film?.poster ?: film?.imdb?.takeIf { it.startsWith("tt") }?.let { "https://images.metahub.space/poster/medium/$it/img" }
        scope.launch {
            val uri = art?.let { url ->
                withContext(Dispatchers.IO) {
                    runCatching {
                        val file = File(context.cacheDir, "party-art.jpg")
                        val c = java.net.URL(url).openConnection().apply { connectTimeout = 5000; readTimeout = 5000 }
                        c.getInputStream().use { i -> file.outputStream().use { o -> i.copyTo(o) } }
                        androidx.core.content.FileProvider.getUriForFile(context, "${context.packageName}.files", file)
                    }.getOrNull()
                }
            }
            val text = r.code?.let { c ->
                "Join my watch party${film?.title?.let { " for $it" }.orEmpty()} in Watchly — code ${Party.showCode(c)}\n(the party button at the top of Home)"
            } ?: r.link
            val send = android.content.Intent(android.content.Intent.ACTION_SEND).putExtra(android.content.Intent.EXTRA_TEXT, text)
            if (uri != null) {
                send.setType("image/jpeg").putExtra(android.content.Intent.EXTRA_STREAM, uri)
                send.clipData = android.content.ClipData.newRawUri("", uri)
                send.addFlags(android.content.Intent.FLAG_GRANT_READ_URI_PERMISSION)
            } else send.setType("text/plain")
            runCatching { context.startActivity(android.content.Intent.createChooser(send, "Invite to the watch party")) }
        }
    }

    /** The button opens the panel: with no party yet it offers "Start a watch party", and nothing opens until it is pressed. */
    fun partyButton() {
        if (room == null && watch.partyMedia() == null) {
            watch.notes.tryEmit("Only a torrent can be watched together — this one is a file or a plain link.")
            return
        }
        panel = Panel.PARTY
    }

    /** The party starts and its panel shows the code; sharing is the Invite button's, when it's wanted. */
    fun startParty() {
        val media = watch.partyMedia()
        if (room != null || media == null) return
        Party.host(media)
    }

    /* ------------------------------------------------------------ effects */

    // This episode's or film's recap and intro.
    val imdb = title?.imdb ?: watch.item?.imdb
    val introEp = remember(episode, file) { episode?.let { Ep(it.season, it.episode) } ?: parseEpisode(file?.name.orEmpty()) }
    LaunchedEffect(imdb, introEp) {
        if (imdb == null) return@LaunchedEffect
        val found = if (introEp != null) IntroDb.skips(imdb, introEp.season, introEp.episode) else if (title?.isSeries == false) IntroDb.skips(imdb) else emptyList()
        // No intro among them: one marked before still stands.
        if (found.isNotEmpty()) skips = found + if (found.none { it.span == Span.INTRO }) skips.filter { it.span == Span.INTRO } else emptyList()
    }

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

    /* ------------------------------------------------------------ cast */

    DisposableEffect(cast) {
        val manager = cast?.sessionManager
        val listener = object : SessionManagerListener<CastSession> {
            override fun onSessionStarted(session: CastSession, sessionId: String) { castSession = session }
            override fun onSessionResumed(session: CastSession, wasSuspended: Boolean) { castSession = session }
            override fun onSessionEnded(session: CastSession, error: Int) { castSession = null }
            override fun onSessionStartFailed(session: CastSession, error: Int) { watch.notes.tryEmit("Couldn't connect to that device.") }
            override fun onSessionStarting(session: CastSession) {}
            override fun onSessionEnding(session: CastSession) {}
            override fun onSessionResuming(session: CastSession, sessionId: String) {}
            override fun onSessionResumeFailed(session: CastSession, error: Int) {}
            override fun onSessionSuspended(session: CastSession, reason: Int) {}
        }
        manager?.addSessionManagerListener(listener, CastSession::class.java)
        onDispose { manager?.removeSessionManagerListener(listener, CastSession::class.java) }
    }
    // The film goes to the TV through this phone: its processor and Wi-Fi stay up with the screen off, or it stops a few minutes in.
    val casting = castSession != null
    DisposableEffect(casting) {
        val locks = if (!casting) null else runCatching {
            val app = context.applicationContext
            val wake = (app.getSystemService(android.content.Context.POWER_SERVICE) as android.os.PowerManager)
                .newWakeLock(android.os.PowerManager.PARTIAL_WAKE_LOCK, "watchly:cast").apply { acquire(6 * 60 * 60 * 1000L) }
            @Suppress("DEPRECATION")
            val wifi = (app.getSystemService(android.content.Context.WIFI_SERVICE) as android.net.wifi.WifiManager)
                .createWifiLock(android.net.wifi.WifiManager.WIFI_MODE_FULL_HIGH_PERF, "watchly:cast").apply { acquire() }
            wake to wifi
        }.getOrNull()
        onDispose {
            runCatching { locks?.first?.release() }
            runCatching { locks?.second?.release() }
        }
    }
    // A finished download has no network address: serve it while it is on the TV.
    val fileServer = remember { mutableStateOf<LocalFileServer?>(null) }
    DisposableEffect(Unit) { onDispose { fileServer.value?.stop() } }
    var casted by remember { mutableStateOf(false) }
    LaunchedEffect(castSession, ready) {
        val s = castSession ?: return@LaunchedEffect
        val r = ready ?: return@LaunchedEffect
        val url = r.lanUrl ?: if (r.url.startsWith("file:")) {
            val f = File(Uri.parse(r.url).path ?: return@LaunchedEffect)
            (fileServer.value ?: LocalFileServer(f, f.length(), { true }, { _, _ -> }, {}, lan = true).also {
                it.start()
                fileServer.value = it
            }).lanUrl
        } else null
        if (url == null) {
            watch.notes.tryEmit("Casting needs Wi-Fi — there is no address to hand the TV.")
            return@LaunchedEffect
        }
        val client = s.remoteMediaClient ?: return@LaunchedEffect
        // Two copies playing at once is the one thing nobody wants.
        view.value?.setPaused(true)
        paused = true
        controls = false
        client.load(castRequest(url, r.name, title?.title ?: watch.item?.label.orEmpty(), title?.art, at)).setResultCallback {
            if (!it.status.isSuccess) watch.notes.tryEmit("This file could not be played")
        }
        casted = true
        // The receiver's clock is the one that counts now; kept in `at`, so it is saved and local playback picks up from it.
        while (true) {
            delay(500)
            client.approximateStreamPosition.takeIf { it > 0 }?.let { at = it / 1000.0 }
            client.streamDuration.takeIf { it > 0 }?.let { duration = it / 1000.0 }
            castPaused = client.isPaused
        }
    }
    // The session ended: carry on here from where the TV got to.
    LaunchedEffect(castSession) {
        if (castSession != null || !casted) return@LaunchedEffect
        casted = false
        seekTo(at)
        view.value?.setPaused(false)
        paused = false
    }

    // Headphones in or out: each has its own delay. Told of what is there now as it begins.
    DisposableEffect(Unit) {
        val audioManager = context.getSystemService(Context.AUDIO_SERVICE) as android.media.AudioManager
        val listener = object : android.media.AudioDeviceCallback() {
            private fun look() {
                soundTo = soundOut(audioManager) ?: "phone"
                audioDelay = Kv.global("audio-delay:$soundTo")?.toLongOrNull()?.coerceIn(-AUDIO_MOST, AUDIO_MOST) ?: 0L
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
    // What the film holds, as it starts from the top; not again on Resume.
    var warnings by remember { mutableStateOf<Pair<String?, List<ContentWarning>>?>(null) }
    LaunchedEffect(loaded, imdb) {
        if (!loaded || imdb == null || at > 60 || !SettingsStore.value.value.contentWarnings) return@LaunchedEffect
        val held = ContentGuide.of(imdb).take(3)
        val certificate = Tmdb.title(imdb, title?.kind ?: if (introEp != null) "tv" else "movie")?.certificate
        if (held.isEmpty() && certificate == null) return@LaunchedEffect
        warnings = certificate to held
    }

    // Home without PiP, the lock button, or closing the PiP window: stop, and keep the spot.
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    DisposableEffect(lifecycle) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_STOP) view.value?.let { v ->
                v.setPaused(true)
                paused = true
                if (at > 0) watch.savePosition(at)
            }
            // Back from another app — sharing a party's invite, say — paused: the controls up, not a black
            // picture that looked like nothing was there, where Back (to get somewhere) ended the party.
            if (event == Lifecycle.Event.ON_START && loaded && paused) show()
        }
        lifecycle.addObserver(observer)
        onDispose { lifecycle.removeObserver(observer) }
    }

    // A film begins with nothing over it, even after a tap while it was opening; paused, it needs its Play button.
    LaunchedEffect(loaded) { if (loaded) { if (paused) show() else controls = false } }
    // Whether, not where: read as it moves, all of the player was made anew at each step of the finger.
    val scrubbing by remember { derivedStateOf { scrub != null } }
    LaunchedEffect(controls, lastTouch, paused, scrubbing, panel) {
        if (!controls || scrubbing || panel != null) return@LaunchedEffect
        delay(HIDE_MS)
        controls = false
    }
    // Stays up under a finger held still mid-swipe.
    val hudUp by remember { derivedStateOf { hud != null } }
    LaunchedEffect(Unit) {
        snapshotFlow { hud.takeIf { scrub == null } }.collectLatest {
            if (it != null) {
                delay(1800)
                hud = null
            }
        }
    }
    LaunchedEffect(lockShown) {
        if (lockShown) {
            delay(4000)
            lockShown = false
        }
    }
    // The engine goes all out for one piece only while the film is short, and for speed the rest of the time. A TV it is cast to never says.
    LaunchedEffect(Unit) {
        while (true) {
            engine.playerShort = castSession != null || buffering || (stalled && !paused) || view.value?.short == true
            delay(250)
        }
    }
    // Restarted by every new time; only an absence of them fires it.
    LaunchedEffect(ready, paused) {
        stalled = false
        if (ready == null || paused) return@LaunchedEffect
        snapshotFlow { at }.collectLatest {
            stalled = false
            delay(STALL_MS)
            stalled = true
        }
    }
    // Saved every few seconds, so a dead battery still remembers the spot.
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
    // A timed sleep: pause where we are and keep the place, as leaving the app does.
    LaunchedEffect(sleep, sleepEnds) {
        if (SLEEP[sleep] <= 0) return@LaunchedEffect
        delay((sleepEnds - System.currentTimeMillis()).coerceAtLeast(0))
        view.value?.setPaused(true)
        paused = true
        if (at > 0) watch.savePosition(at)
        sleep = 0
        say("Sleep timer — paused", L.drawable.lucide_ic_moon)
    }

    val stopAfter = SLEEP[sleep] < 0
    // Derived, so the clock only recomposes what shows it.
    val offerNext by remember(next, onlineNext, stopAfter) {
        derivedStateOf { (next != null || onlineNext != null) && !noNext && !stopAfter && loaded && duration > 0 && duration - at <= UP_NEXT_SECONDS }
    }
    // Well before the end — 70% through, or ten minutes left — the next episode is made ready.
    val nearEnd by remember { derivedStateOf { loaded && duration > 0 && (at / duration >= 0.7 || duration - at <= 600) } }
    LaunchedEffect(nearEnd, next, onlineNext) {
        if (nearEnd && !noNext && (next != null || onlineNext != null)) watch.warmNext(next, onlineNext)
    }
    LaunchedEffect(offerNext) {
        if (!offerNext) return@LaunchedEffect
        snapshotFlow { duration - at }.first { it <= 0.5 }
        autoNext()
    }
    /** The recap, the intro or the credits, while it is on. */
    val skip by remember(next, onlineNext, stopAfter, guest) {
        derivedStateOf { if (loaded) skipAt(skips, at, duration, next = (next != null || onlineNext != null) && !noNext && !stopAfter && !guest) else null }
    }
    // Once per intro: scrubbing back into it to watch it is not undone.
    var autoSkipped by remember(skips) { mutableStateOf(false) }
    LaunchedEffect(skip) {
        val i = skip ?: return@LaunchedEffect
        // Never a recap: after months away it is what the viewer needs, so that is always the button.
        // A guest's would only ask the leader, whose own skip brings everyone along.
        if (i.span != Span.INTRO || autoSkipped || guest || !SettingsStore.value.value.autoSkipIntro) return@LaunchedEffect
        autoSkipped = true
        seekTo(i.end)
        say("Skipped intro", L.drawable.lucide_ic_chevrons_right)
    }

    /* ---------------------------------------------------- TorBox stall */

    // A TorBox stream that hasn't moved goes to Watchly's own engine: a video this phone can't
    // decode left VLC silent, with no error to fall back on, and the film never started. Counted
    // again from the switch to VLC: Media3's failed attempt used 4–6 s of VLC's time.
    // In another app nothing moves here, and that is no stall.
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

    /* ------------------------------------------------------------ input */

    BackHandler {
        when {
            panel != null -> panel = null
            locked -> lockShown = true
            else -> leave()
        }
    }

    // Tap toggles the controls and a double tap skips, so a single tap waits out the double-tap window.
    val pendingTap = remember { mutableStateOf<Job?>(null) }
    fun tapped(x: Float, width: Float) {
        // Locked: a tap shows the lock in its corner, the next one hides it again.
        if (locked) {
            lockShown = !lockShown
            return
        }
        val waitingTap = pendingTap.value
        if (waitingTap?.isActive == true) {
            waitingTap.cancel()
            pendingTap.value = null
            skip(if (x < width / 2) -SKIP else SKIP)
            return
        }
        pendingTap.value = scope.launch {
            delay(DOUBLE_TAP_MS)
            if (controls) controls = false else show()
        }
    }

    /** The window's brightness 0–1, shown on the rail and moved by it or a left-edge swipe. */
    var brightness by remember { mutableFloatStateOf(activity?.let(::brightnessOf) ?: 0.5f) }
    fun setBrightness(level: Float) {
        val b = level.coerceIn(0.01f, 1f)
        brightness = b
        activity?.window?.let { win -> win.attributes = win.attributes.apply { screenBrightness = b } }
        lastTouch = System.currentTimeMillis()
    }

    val gestures = Modifier.pointerInput(Unit) {
        awaitEachGesture {
            val down = awaitFirstDown()
            // Read live: this block is set up once and outlives the composition it came from.
            if (Pip.active || engine.ready.value == null || !loaded) return@awaitEachGesture
            val slop = viewConfiguration.touchSlop
            val w = size.width.toFloat()
            val h = size.height.toFloat()
            val x0 = down.position.x
            val y0 = down.position.y
            // What this press turns out to be: a tap, a hold, a side drag, or nothing.
            // Holding for 2× only with the controls down, so a held button never speeds the film up;
            // never for a party guest, whose speed is the leader's.
            val partyGuest = Party.room?.leader == false
            val kind = withTimeoutOrNull(if (paused || locked || controls || partyGuest) Long.MAX_VALUE else HOLD_MS) {
                while (true) {
                    val c = awaitPointerEvent().changes.firstOrNull { it.id == down.id } ?: return@withTimeoutOrNull "up"
                    // A button over the picture took this one.
                    if (!c.pressed) return@withTimeoutOrNull if (c.isConsumed) "none" else "up"
                    val dx = c.position.x - x0
                    val dy = c.position.y - y0
                    if (abs(dy) > slop && abs(dy) > abs(dx)) {
                        return@withTimeoutOrNull when {
                            locked -> "none"
                            x0 < w * 0.4f -> "bright"
                            else -> "none"
                        }
                    }
                    if (abs(dx) > slop) return@withTimeoutOrNull if (locked || duration <= 0) "none" else "seek"
                }
            } ?: "hold"
            when (kind) {
                "up" -> tapped(x0, w)
                "hold" -> {
                    // Double speed until the finger lifts.
                    boosting = true
                    view.value?.setRate(HOLD_RATE)
                    buzz(context)
                    do {
                        val e = awaitPointerEvent()
                    } while (e.changes.any { it.pressed })
                    view.value?.setRate(rate)
                    boosting = false
                }
                "bright" -> {
                    val from = brightness
                    while (true) {
                        val c = awaitPointerEvent().changes.firstOrNull { it.id == down.id } ?: break
                        if (!c.pressed) break
                        c.consume()
                        // The full sweep is most of the screen's height, as VLC has it.
                        setBrightness(from - (c.position.y - y0) / (h * 0.7f))
                        say("${(brightness * 100).roundToInt()}%", L.drawable.lucide_ic_sun)
                    }
                }
                "seek" -> {
                    // Shown while the finger moves, sought once when it lifts: each seek costs a torrent a wait.
                    val from = at
                    var lifted = false
                    while (true) {
                        val c = awaitPointerEvent().changes.firstOrNull { it.id == down.id } ?: break
                        if (!c.pressed) {
                            // Already consumed: the system took the touch, for its back gesture.
                            lifted = !c.isConsumed
                            break
                        }
                        c.consume()
                        val to = (from + swipeSeconds((c.position.x - x0) / w, duration)).coerceIn(0.0, maxOf(0.0, duration - 1))
                        scrub = to
                        say("${delta(to - from)}  (${clock(to)})", if (to < from) L.drawable.lucide_ic_chevrons_left else L.drawable.lucide_ic_chevrons_right, seekTint(to - from))
                    }
                    // Barely moved, or brought back to where it began: no seek.
                    scrub?.let { if (lifted && abs(it - from) >= 2) seekTo(it) else hud = null }
                    scrub = null
                }
                else -> do {
                    val e = awaitPointerEvent()
                } while (e.changes.any { it.pressed })
            }
        }
    }

    /* ------------------------------------------------------------ layout */

    // Any touch at all, a button's too, is someone there.
    val noticed = Modifier.pointerInput(Unit) {
        awaitEachGesture {
            awaitFirstDown(requireUnconsumed = false, pass = androidx.compose.ui.input.pointer.PointerEventPass.Initial)
            untouched.value = 0
        }
    }
    Box(Modifier.fillMaxSize().background(Color.Black).then(noticed).then(gestures)) {
        key(vlc) {
            AndroidView(
                factory = { ctx ->
                    (if (vlc) VlcView(ctx) else ExoView(ctx)).also { v ->
                        // A fallback keeps the viewer's speed and picture.
                        v.setRate(rate)
                        v.subtitleStyle = SettingsStore.value.value.subtitles
                        v.setSubtitleDelay(subDelay)
                        v.hideSounds = SettingsStore.value.value.hideSounds
                        v.nightMode = nightMode
                        v.setAudioDelay(audioDelay)
                        // Paused, or playing on a TV by Cast: the player taking over doesn't start aloud here.
                        if (paused) v.setPaused(true)
                        v.setScale(SCALES[scale].first)
                        v.onNote = { engine.note("player: $it") }
                        v.equalizer = SettingsStore.value.value.eqGains
                        if (!vlc) v.onUnsupported = { message ->
                            Log.w("Player", "Media3 gave up ($message), falling back to VLC")
                            watch.engine.note("player: Media3 gave up ($message), falling back to VLC")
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
                                if (startAt > 0 && !watch.startIsMeasured()) scope.launch(Dispatchers.IO) { engine.aimStart(minOf(0.99, startAt / duration)) }
                            }
                        }
                        v.onTime = time@{ ms ->
                            // On a TV: its clock is kept in `at`, and this player, paused, still reports its own.
                            if (castSession != null) return@time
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
                        v.onPlaying = { paused = !it }
                        v.onTracks = { t ->
                            tracks = t
                            // What is really on screen: a subtitle just downloaded is turned on by the view itself.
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
                            // The preferred languages, once each, the first time the file lists any.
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
                            // A stream that gave up mid-film looks like the end: reopen where it stopped.
                            when {
                                duration > 0 && at < duration - EARLY_END_SECONDS && recoveries < MAX_RECOVERIES -> {
                                    recoveries++
                                    v.reload((at * 1000).toLong())
                                }
                                // The sleep timer said this episode was the last.
                                SLEEP[sleep] < 0 -> {
                                    sleep = 0
                                    watch.exit()
                                }
                                (next != null || onlineNext != null) && !noNext -> {
                                    ended = true
                                    autoNext()
                                }
                                else -> watch.exit()
                            }
                        }
                        v.onFailed = { message ->
                            watch.engine.note("player: failed — $message")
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
            )
        }

        // Debounced: a torrent stream flickers "buffering", and only a wait of a full second is worth a spinner.
        val wanting = !waiting && (buffering || stalled) && !paused
        var spinning by remember { mutableStateOf(false) }
        LaunchedEffect(wanting) { if (!wanting) spinning = false else { delay(1000); spinning = true } }
        AnimatedVisibility(spinning && !scrubbing, Modifier.align(Alignment.Center), enter = fadeIn(tween(300, 400)), exit = fadeOut()) {
            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                Spinner(size = if (pip) 32.dp else 56.dp)
                if (!pip) progressState.value?.let { Text("${speed(it.speed)}  ·  ${it.peers} peers", Modifier.padding(top = 12.dp), style = Type.meta.copy(color = Color.White)) }
            }
        }

        // In PiP the window is the picture and nothing else.
        if (pip) return@Box

        PausedCard(paused && !controls && panel == null && !waiting && !locked, title, episode, watch.item?.label.orEmpty(), { at }, duration)

        AnimatedVisibility(controls && !waiting && !locked, enter = fadeIn(tween(200)), exit = fadeOut(tween(300))) {
            Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.3f))) {
                Box(Modifier.fillMaxWidth().height(120.dp).background(Brush.verticalGradient(listOf(Color.Black.copy(alpha = 0.75f), Color.Transparent))))
                Box(Modifier.align(Alignment.BottomCenter).fillMaxWidth().height(190.dp).background(Brush.verticalGradient(listOf(Color.Transparent, Color.Black.copy(alpha = 0.88f)))))
                Box(Modifier.fillMaxSize().windowInsetsPadding(WindowInsets.safeDrawing).padding(horizontal = 12.dp, vertical = 6.dp)) {
                    TopBar(
                        title, episode, file, progressState.value, duration, { at }, rate,
                        canCast = cast != null,
                        party = room?.let { maxOf(it.people, it.members.size) } ?: 0,
                        unread = room?.unread ?: 0,
                        onParty = if (Party.enabled) ::partyButton else null,
                        onBack = ::leave,
                        // Another release of what is playing, from where it is; not a guest's, who follows the leader's.
                        onSources = if (title != null && !guest) ({ panel = Panel.SOURCES }) else null,
                        onLock = {
                            locked = true
                            controls = false
                            lockShown = true
                        },
                    )
                    BrightnessRail(brightness, ::setBrightness, Modifier.align(Alignment.CenterStart))
                    Row(Modifier.align(Alignment.Center), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(44.dp)) {
                        RoundIcon(L.drawable.lucide_ic_rotate_ccw, { skip(-SKIP); show() }, size = 52.dp)
                        RoundIcon(if (paused) L.drawable.lucide_ic_play else L.drawable.lucide_ic_pause, ::togglePause, size = 72.dp)
                        RoundIcon(L.drawable.lucide_ic_rotate_cw, { skip(SKIP); show() }, size = 52.dp)
                    }
                    Column(Modifier.align(Alignment.BottomStart).fillMaxWidth()) {
                        SeekBar(
                            at = { scrub ?: at },
                            playing = { at },
                            duration = duration,
                            chapters = chapters,
                            skips = skips,
                            scrubbing = scrubbing,
                            onScrub = { scrub = it },
                            onCommit = {
                                lastTouch = System.currentTimeMillis()
                                scrub?.let(::seekTo)
                                scrub = null
                            },
                        )
                        // Icons alone, just the few reached for mid-film; the rest under More.
                        Row(Modifier.fillMaxWidth().padding(top = 2.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(18.dp, Alignment.CenterHorizontally)) {
                            watch.prev?.takeIf { !guest }?.let { prev -> BarButton(L.drawable.lucide_ic_skip_back, "Previous") { watch.playSibling(prev, at) } }
                            BarButton(L.drawable.lucide_ic_gauge, "Speed (${rateLabel(rate)})", on = rate != 1f) { panel = Panel.SPEED }
                            BarButton(L.drawable.lucide_ic_captions, "Audio & subtitles", on = subtitle != null) { panel = Panel.TRACKS }
                            // Once it is in use; until then it is under More.
                            if (eqGains != null && com.torrentviewer.core.equalizerWorks) BarButton(L.drawable.lucide_ic_sliders_vertical, "Equalizer") { panel = Panel.EQUALIZER }
                            if (canPip) BarButton(L.drawable.lucide_ic_picture_in_picture_2, "Mini player") {
                                pipParams()?.let { p -> runCatching { activity?.enterPictureInPictureMode(p) } }
                            }
                            BarButton(L.drawable.lucide_ic_ellipsis, "More", on = scale != 0 || SLEEP[sleep] != 0 || wholeFile) { panel = Panel.MORE }
                            if (title?.episodes.orEmpty().isNotEmpty()) BarButton(L.drawable.lucide_ic_list, "Episodes") { panel = Panel.EPISODES }
                            if (next != null || onlineNext != null) BarButton(L.drawable.lucide_ic_skip_forward, "Next episode", onClick = ::goNext)
                        }
                    }
                }
            }
        }

        if (!waiting) SeekFlash(flash)

        // Skip recap or intro, bottom-right, where Up Next will sit later. The last one's word stays while it fades.
        val lastSkip = remember { arrayOf(skip) }
        skip?.let { lastSkip[0] = it }
        AnimatedVisibility(
            skip != null && !offerNext && !locked && panel == null,
            Modifier.align(Alignment.BottomEnd).windowInsetsPadding(WindowInsets.safeDrawing).padding(end = 20.dp, bottom = if (controls) 120.dp else 28.dp),
            enter = fadeIn() + slideInHorizontally { it / 3 },
            exit = fadeOut(),
        ) {
            Tap({ skip?.let { if (it.span == Span.CREDITS && it.toTheEnd(duration)) goNext(done = true) else seekTo(it.end) } }, shape = CircleShape) {
                Row(Modifier.background(Color.White).padding(horizontal = 18.dp, vertical = 11.dp), verticalAlignment = Alignment.CenterVertically) {
                    Lc(L.drawable.lucide_ic_chevrons_right, tint = Color.Black, size = 18.dp)
                    Text("  " + ((skip ?: lastSkip[0])?.span ?: Span.INTRO).label, style = Type.label.copy(color = Color.Black, fontWeight = FontWeight.Bold))
                }
            }
        }

        // Locked: just the lock, in the corner; tapping it unlocks.
        AnimatedVisibility(locked && lockShown, Modifier.align(Alignment.TopStart).windowInsetsPadding(WindowInsets.safeDrawing).padding(12.dp), enter = fadeIn(), exit = fadeOut()) {
            RoundIcon(L.drawable.lucide_ic_lock, {
                locked = false
                lockShown = false
                show()
            }, size = 48.dp)
        }

        // A short word for anything that happened without the bar: "Added EN", "60%". Over the panels
        // too: said from the subtitle panel, it came up behind it and was never read.
        AnimatedVisibility(hudUp && !waiting, Modifier.zIndex(10f).align(Alignment.TopCenter).windowInsetsPadding(WindowInsets.safeDrawing).padding(top = 20.dp), enter = fadeIn() + slideInVertically { -it }, exit = fadeOut()) {
            val h = hud ?: return@AnimatedVisibility
            Row(Modifier.clip(CircleShape).background(Color.Black.copy(alpha = 0.78f)).padding(horizontal = 18.dp, vertical = 9.dp), verticalAlignment = Alignment.CenterVertically) {
                h.icon?.let {
                    Lc(it, tint = h.tint, size = 16.dp)
                    Spacer(Modifier.width(8.dp))
                }
                Text(h.text, style = Type.label.copy(color = h.tint, fontWeight = FontWeight.SemiBold))
            }
        }

        // The party held for someone loading, on every screen in it; the leader can go on without them.
        val heldFor = wp.heldFor
        if (heldFor.isNotEmpty() && wp.ask == null) {
            val others = heldFor - wp.me
            Row(
                Modifier.zIndex(11f).align(Alignment.TopCenter).windowInsetsPadding(WindowInsets.safeDrawing).padding(top = 64.dp)
                    .clip(RoundedCornerShape(12.dp)).background(Color.Black.copy(alpha = 0.85f)).padding(start = 16.dp, end = 6.dp, top = 6.dp, bottom = 6.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Spinner(size = 18.dp)
                Text(
                    when {
                        others.isEmpty() -> "  Everyone is waiting while yours loads"
                        wp.me in heldFor -> "  Waiting for you and ${others.joinToString()}"
                        else -> "  Waiting for ${others.joinToString()} to load"
                    },
                    Modifier.padding(vertical = 9.dp),
                    style = Type.label.copy(color = Color.White, fontWeight = FontWeight.SemiBold),
                )
                Spacer(Modifier.width(10.dp))
                if (room?.leader == true) Tap(wp::goOnWithout, shape = CircleShape) {
                    Text("Go on", Modifier.background(Ink.accent).padding(horizontal = 14.dp, vertical = 9.dp), style = Type.label.copy(color = Ink.onAccent, fontWeight = FontWeight.Bold))
                }
            }
        }

        // Guest: whose pause or jump this is.
        wp.choice?.let { c ->
            val jumpTo = c.seekTo
            Column(
                Modifier.zIndex(12f).align(Alignment.Center).clip(RoundedCornerShape(14.dp)).background(Color(0xF2101012)).padding(16.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                Text(if (jumpTo != null) "Jump to ${clock(jumpTo)}" else "Pause", style = Type.title.copy(color = Color.White, fontWeight = FontWeight.Bold))
                val verb = if (jumpTo != null) "jump" else "pause"
                Text(
                    if (wp.leaderState?.asks == false) "Only the leader can $verb the party — or $verb just for you, and catch up after."
                    else "Just for you, or ask the leader to $verb for everyone?",
                    Modifier.padding(top = 4.dp, bottom = 14.dp).widthIn(max = 300.dp),
                    style = Type.meta.copy(color = Color.White.copy(alpha = 0.7f)),
                    textAlign = TextAlign.Center,
                )
                Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    Tap(wp::justMe, shape = CircleShape) {
                        Row(Modifier.background(Color.White.copy(alpha = 0.12f)).padding(horizontal = 16.dp, vertical = 11.dp), verticalAlignment = Alignment.CenterVertically) {
                            Lc(L.drawable.lucide_ic_user, tint = Color.White, size = 18.dp)
                            Text("  Just me", style = Type.label.copy(color = Color.White, fontWeight = FontWeight.SemiBold))
                        }
                    }
                    if (wp.leaderState?.asks != false) Tap(wp::everyone, shape = CircleShape) {
                        Row(Modifier.background(Ink.accent).padding(horizontal = 16.dp, vertical = 11.dp), verticalAlignment = Alignment.CenterVertically) {
                            Lc(L.drawable.lucide_ic_users, tint = Ink.onAccent, size = 18.dp)
                            Text("  Everyone", style = Type.label.copy(color = Ink.onAccent, fontWeight = FontWeight.Bold))
                        }
                    }
                }
            }
        }

        // Guest on its own: the way back to the party, always in reach.
        if (guest && wp.detached && !locked) Row(
            Modifier.zIndex(11f).align(Alignment.BottomCenter).windowInsetsPadding(WindowInsets.safeDrawing).padding(bottom = if (controls) 132.dp else 22.dp)
                .clip(CircleShape).background(Color.Black.copy(alpha = 0.8f)).padding(start = 16.dp, end = 5.dp, top = 5.dp, bottom = 5.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Lc(L.drawable.lucide_ic_user, tint = Color(0xFF7AA7FF), size = 16.dp)
            Text("  On your own", style = Type.meta.copy(color = Color.White))
            Spacer(Modifier.width(10.dp))
            Tap(wp::catchUp, shape = CircleShape) {
                Text("Catch up", Modifier.background(Ink.accent).padding(horizontal = 14.dp, vertical = 8.dp), style = Type.label.copy(color = Ink.onAccent, fontWeight = FontWeight.Bold))
            }
        }

        // Leader: a guest asking to pause, play or jump.
        wp.ask?.let { a ->
            val what = when (a.what) {
                "pause" -> "pause"
                "play" -> "play"
                else -> "jump to ${clock(a.pos)}"
            }
            Row(
                Modifier.zIndex(11f).align(Alignment.TopCenter).windowInsetsPadding(WindowInsets.safeDrawing).padding(top = 64.dp)
                    .clip(RoundedCornerShape(12.dp)).background(Color.Black.copy(alpha = 0.85f)).padding(start = 18.dp, end = 6.dp, top = 6.dp, bottom = 6.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Lc(L.drawable.lucide_ic_users, tint = Ink.accent, size = 18.dp)
                Text("  ${a.from} asks to $what", style = Type.label.copy(color = Color.White, fontWeight = FontWeight.SemiBold))
                Spacer(Modifier.width(10.dp))
                Tap({ wp.ask = null }, shape = CircleShape) {
                    Text("No", Modifier.padding(horizontal = 12.dp, vertical = 9.dp), style = Type.label.copy(color = Color.White.copy(alpha = 0.7f)))
                }
                Tap({ wp.ask = null; wp.allow(a) }, shape = CircleShape) {
                    Text("Allow", Modifier.background(Ink.accent).padding(horizontal = 14.dp, vertical = 9.dp), style = Type.label.copy(color = Ink.onAccent, fontWeight = FontWeight.Bold))
                }
            }
        }

        // Reactions, rising and fading over the picture.
        wp.floating.forEach { f -> key(f.id) { FloatingReaction(f) { wp.floating.remove(f) } } }

        // A chat line from someone, bottom left, while the panel is shut; a tap opens the panel.
        val peek = wp.chatPeek
        AnimatedVisibility(
            peek != null && panel == null && !locked,
            Modifier.align(Alignment.BottomStart).windowInsetsPadding(WindowInsets.safeDrawing).padding(start = 16.dp, bottom = if (controls) 130.dp else 24.dp),
            enter = fadeIn() + slideInHorizontally { -it / 3 },
            exit = fadeOut(),
        ) {
            val p = peek ?: return@AnimatedVisibility
            Tap({ wp.chatPeek = null; panel = Panel.PARTY }, shape = RoundedCornerShape(12.dp)) {
                Row(Modifier.widthIn(max = 320.dp).background(Color.Black.copy(alpha = 0.78f)).padding(horizontal = 12.dp, vertical = 9.dp), verticalAlignment = Alignment.CenterVertically) {
                    p.from?.let { NameDot(it, 24.dp) }
                    Column(Modifier.padding(start = 10.dp)) {
                        p.from?.let { Text(it, style = Type.meta.copy(color = Color.White.copy(alpha = 0.7f), fontWeight = FontWeight.Bold)) }
                        Text(p.text, style = Type.label.copy(color = Color.White), maxLines = 2, overflow = TextOverflow.Ellipsis)
                    }
                }
            }
        }
        if (boosting) {
            Row(Modifier.align(Alignment.TopCenter).windowInsetsPadding(WindowInsets.safeDrawing).padding(top = 20.dp).clip(CircleShape).background(Color.Black.copy(alpha = 0.7f)).padding(horizontal = 16.dp, vertical = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                Lc(L.drawable.lucide_ic_fast_forward, tint = Color.White, size = 16.dp)
                Text("  ${rateLabel(HOLD_RATE)}", style = Type.label.copy(fontWeight = FontWeight.Bold))
            }
        }

        AnimatedVisibility(info && !waiting, Modifier.align(Alignment.TopStart).windowInsetsPadding(WindowInsets.safeDrawing).padding(start = if (controls) 64.dp else 16.dp, top = if (controls) 64.dp else 16.dp), enter = fadeIn(), exit = fadeOut()) {
            StatsPanel(stats, progressState.value, file, duration, ahead)
        }

        // As Netflix opens a film: its certificate, and what it holds. Once the controls are out of the way: the brightness rail is in the same corner.
        warnings?.let { (certificate, list) ->
            Warnings(
                certificate, list, clear = !controls && !waiting && !info && panel == null && !hudUp,
                onDone = { warnings = null },
                Modifier.align(Alignment.TopStart).windowInsetsPadding(WindowInsets.safeDrawing).padding(start = 24.dp, top = 24.dp),
            )
        }

        if (askStill) StillWatching(
            title?.title ?: watch.item?.label.orEmpty(),
            onGoOn = {
                untouched.value = 0
                askStill = false
                goNext()
            },
            onStop = ::leave,
        )

        if (offerNext && !locked && !askStill) {
            UpNext(
                name = nextEpisode?.let { "E${it.episode}" + if (hideNext) "" else " · ${it.name}" } ?: next?.let { searchableName(it.name).ifBlank { it.name } }.orEmpty(),
                still = nextEpisode?.thumbnail?.takeUnless { hideNext } ?: title?.backdrop,
                fallback = title?.backdrop,
                seconds = { (duration - at).toInt().coerceAtLeast(0) },
                onPlay = ::goNext,
                onCancel = { noNext = true },
                modifier = Modifier.align(Alignment.BottomEnd).windowInsetsPadding(WindowInsets.safeDrawing).padding(end = 16.dp, bottom = 16.dp),
            )
        }

        AnimatedVisibility(waiting, enter = fadeIn(), exit = fadeOut(tween(500))) {
            Loading(title, episode, file, ready != null, !waiting, progressState.value, watch.via, watch.askingTorBox, { view.value?.startFill ?: 0f }, onBack = ::leave)
        }

        // Playing in the app picked in Settings: this keeps the stream going for it.
        if (outside != null && ready != null) PlayingElsewhere(
            appName(context, outside.orEmpty()),
            onHere = { outside = null },
            onBack = ::leave,
        )

        // On the TV now: this screen becomes its remote.
        castSession?.let { s ->
            CastingCard(
                device = s.castDevice?.friendlyName ?: "TV",
                title = title,
                episode = episode,
                label = watch.item?.label.orEmpty(),
                at = at,
                duration = duration,
                skips = skips,
                paused = castPaused,
                onToggle = { s.remoteMediaClient?.let { c -> if (c.isPaused) c.play() else c.pause() } },
                onSeek = { to -> s.remoteMediaClient?.seek(MediaSeekOptions.Builder().setPosition((to.coerceAtLeast(0.0) * 1000).toLong()).build()) },
                onStop = { runCatching { cast?.sessionManager?.endCurrentSession(true) } },
                onBack = ::leave,
            )
        }

        /** Online subtitles in the chosen language — again whenever it is changed from the sheet. */
        fun findSubs() {
            panel = Panel.FIND
            finding = true
            found = null
            scope.launch {
                found = runCatching {
                    // OpenSubtitles needs no key; SubDL joins in once the viewer has given theirs.
                    // The episode the player shows; a name like "Show - 29" says no season by itself.
                    val ep = introEp
                    findSubtitles(
                        query = title?.title ?: searchableName(file?.name.orEmpty()),
                        imdb = title?.imdb ?: watch.item?.imdb,
                        season = ep?.season,
                        episode = ep?.episode,
                        type = if (ep != null || title?.isSeries == true) "tv" else "movie",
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
                delay = subDelay,
                onDelay = { ms ->
                    engine.note("player: subtitle delay set to ${ms}ms")
                    subDelay = ms
                    // Media3 can only hold subtitles back; earlier is VLC's, picked up where the film is.
                    if (view.value?.setSubtitleDelay(ms) == false) {
                        say("Switching to VLC to bring subtitles earlier", L.drawable.lucide_ic_captions)
                        handOver()
                        vlc = true
                    }
                },
                audio = audio ?: tracks?.defaultAudio,
                nightMode = nightMode,
                onNightMode = {
                    nightMode = !nightMode
                    view.value?.nightMode = nightMode
                    SettingsStore.save(SettingsStore.value.value.copy(nightMode = nightMode))
                },
                equalizer = eqGains != null,
                onEqualizer = { panel = Panel.EQUALIZER },
                audioDelay = audioDelay,
                soundTo =soundTo.takeIf { it != "phone" },
                onAudioDelay = { ms ->
                    audioDelay = ms.coerceIn(-AUDIO_MOST, AUDIO_MOST)
                    view.value?.setAudioDelay(audioDelay)
                    Kv.setGlobal("audio-delay:$soundTo", audioDelay.toString())
                },
                subSize = SettingsStore.value.collectAsState().value.subtitles.size,
                onSubSize = { step -> view.value?.subtitleStyle = SettingsStore.resizeSubtitles(step) },
                // Picking one yourself wins over the preferred language.
                onSubtitle = {
                    langDone[1] = true
                    kept = null
                    subtitle = it
                    engine.note("player: subtitle picked: ${it?.let { id -> tracks?.subtitles?.find { s -> s.id == id }?.name ?: "#$id" } ?: "off"} (${if (vlc) "VLC" else "Media3"}, delay ${subDelay}ms)")
                    view.value?.setSubtitleTrack(it)
                },
                onAudio = {
                    langDone[0] = true
                    kept = null
                    audio = it
                    view.value?.setAudioTrack(it)
                },
                onFind = ::findSubs,
                // Only a subtitle file has lines to read; one built into the video is timed with − and +.
                canSync = subtitle != null && (ready?.subtitleFiles.orEmpty().isNotEmpty() || external.isNotEmpty()),
                syncNote = syncNote,
                onSyncLine = {
                    // As a line begins: the subtitle file's nearest line is moved to this moment.
                    val pressMs = (at * 1000).toLong()
                    val files = subtitleFilesNow()
                    scope.launch {
                        val best = withContext(Dispatchers.IO) {
                            files.mapNotNull { f -> runCatching { com.torrentviewer.core.SubtitleSync.match(com.torrentviewer.core.SubtitleSync.starts(java.io.File(f).readText()), pressMs, subDelay, syncedLine) }.getOrNull() }
                                .minByOrNull { it.distanceMs }
                        }
                        // Said in the panel itself, under the button that was pressed.
                        if (best == null) {
                            syncNote = "No other line near that moment. Tap just as someone starts speaking." to false
                        } else {
                            syncedLine = best.lineMs
                            applySync(best.delayMs)
                        }
                    }
                },
                onDismiss = { panel = null },
            )
            Panel.SPEED -> Sheet(
                title = "Playback speed",
                options = RATES.map { Option(it, rateLabel(it), if (it == 1f) "Normal" else null) },
                selected = rate,
                onPick = {
                    panel = null
                    if (guest) {
                        say("The leader sets the speed in a watch party", L.drawable.lucide_ic_users)
                        return@Sheet
                    }
                    rate = it
                    view.value?.setRate(it)
                    SettingsStore.save(SettingsStore.value.value.copy(playbackRate = it))
                },
                onDismiss = { panel = null },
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
                onDismiss = { panel = null },
            )
            Panel.CHAPTERS -> Sheet(
                title = "Chapters",
                options = chapters.map { Option(it, it.name, clock(it.at)) },
                selected = chapterAt(chapters, at),
                onPick = {
                    panel = null
                    seekTo(it.at)
                },
                onDismiss = { panel = null },
            )
            // Sleep and download are toggles: the sheet stays up, its hint showing the new setting.
            Panel.MORE -> Sheet(
                title = "More",
                options = listOfNotNull(
                    Option("chapters", "Chapters", chapterAt(chapters, at)?.name).takeIf { chapters.isNotEmpty() },
                    Option("picture", "Picture", SCALES[scale].second),
                    Option("equalizer", "Equalizer", if (eqGains == null) "Off" else SettingsStore.value.value.eqPreset.label).takeIf { com.torrentviewer.core.equalizerWorks },
                    Option(
                        "sleep", "Sleep timer",
                        when {
                            SLEEP[sleep] == 0 -> "Off"
                            SLEEP[sleep] < 0 -> "End of episode"
                            else -> "${maxOf(1L, (sleepEnds - System.currentTimeMillis() + 59_999) / 60_000)} min left"
                        },
                    ),
                    Option("download", "Download ahead", if (wholeFile) "Whole file" else "Next 5 minutes"),
                    Option("player", "Player", if (vlc) "VLC" else "Media3"),
                    Option("stats", "Stats", if (info) "On" else "Off"),
                    Option("open", "Open in another player"),
                ),
                selected = null,
                onPick = { what ->
                    when (what) {
                        "chapters" -> panel = Panel.CHAPTERS
                        "picture" -> panel = Panel.ASPECT
                        "equalizer" -> panel = Panel.EQUALIZER
                        "sleep" -> cycleSleep()
                        // Shut, so the numbers it turns on are in sight over the film.
                        "stats" -> {
                            info = !info
                            panel = null
                        }
                        "download" -> {
                            wholeFile = !wholeFile
                            engine.wholeFile = wholeFile
                            SettingsStore.save(SettingsStore.value.value.copy(wholeFile = wholeFile))
                            say(if (wholeFile) "Downloading the whole file" else "Downloading the next 5 minutes", if (wholeFile) L.drawable.lucide_ic_hard_drive else L.drawable.lucide_ic_clock)
                        }
                        // The other player, from where the film is (key(vlc) reopens at [at]); kept for this file next time.
                        "player" -> {
                            panel = null
                            val toVlc = !vlc
                            engine.note("player: switched by hand to ${if (toVlc) "VLC" else "Media3"}")
                            file?.let { if (toVlc) NeedsVlc.add(it.name, it.size) else NeedsVlc.remove(it.name, it.size) }
                            say("Switching to ${if (toVlc) "VLC" else "Media3"}", L.drawable.lucide_ic_tv)
                            handOver()
                            vlc = toVlc
                        }
                        "open" -> {
                            panel = null
                            ready?.let { r ->
                                if (openExternally(context, r.url, r.name, at)) {
                                    view.value?.setPaused(true)
                                    paused = true
                                } else watch.notes.tryEmit("No other player on this phone can open it.")
                            }
                        }
                    }
                },
                onDismiss = { panel = null },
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
                            say("Added ${sub.language}", L.drawable.lucide_ic_captions)
                        }.onFailure { watch.notes.tryEmit(it.message ?: "Couldn't fetch that subtitle") }
                    }
                },
                onDismiss = { panel = null },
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
            Panel.EQUALIZER -> EqualizerPanel(SettingsStore.value.collectAsState().value, SettingsStore::save) { panel = null }
            Panel.EPISODES -> title?.let { EpisodesPanel(it, episode, ::playEpisode) { panel = null } }
            Panel.SOURCES -> title?.let { t ->
                SourcesPanel(t, episode, playing = watch.item?.uri, runtime = duration, onPick = { hit ->
                    panel = null
                    if (advanced) return@SourcesPanel
                    // A link that opens in another app leaves this film playing, its Next and Episodes still working.
                    advanced = !hit.external
                    // The spot first: the new release picks it up from this one (Watch.carried).
                    if (at > 0) watch.savePosition(at)
                    say("Switching stream…", L.drawable.lucide_ic_layers)
                    watch.stream(hit, t, episode?.let { episodeTag(it.season, it.episode) }, episode)
                }) { panel = null }
            }
            // A party just left shuts its panel (Leave does) rather than turn into the offer to start one.
            Panel.PARTY -> room?.let { r ->
                PartyPanel(
                    r,
                    heldFor = wp.heldFor,
                    onInvite = { invite(r) },
                    onGoOn = wp::goOnWithout,
                    onLeave = {
                        panel = null
                        Party.leave()
                    },
                    onDismiss = { panel = null },
                )
            } ?: StartPartyPanel(title?.title ?: watch.item?.label ?: "this film", ::startParty) { panel = null }
            null -> Unit
        }
    }
}

/**
 * The party button with no party yet: what a watch party is, and one button to begin it. Nothing is
 * opened or shared until it is pressed — a tap on the button alone used to start a room at once.
 */
@Composable
private fun StartPartyPanel(film: String, onStart: () -> Unit, onDismiss: () -> Unit) {
    BackHandler(onBack = onDismiss)
    Box(Modifier.fillMaxSize()) {
        Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.35f)).pointerInput(Unit) { awaitEachGesture { awaitFirstDown().consume(); onDismiss() } })
        Column(
            Modifier.align(Alignment.CenterEnd).fillMaxHeight().widthIn(max = 460.dp).fillMaxWidth(0.9f)
                .background(Color(0xF2101012)).pointerInput(Unit) { awaitEachGesture { awaitFirstDown().consume() } }
                .windowInsetsPadding(WindowInsets.safeDrawing).padding(start = 18.dp, end = 10.dp, top = 8.dp, bottom = 8.dp),
        ) {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Text("Watch party", Modifier.weight(1f), style = Type.label.copy(color = Color.White, fontWeight = FontWeight.Bold))
                PanelIcon(L.drawable.lucide_ic_x, "Close", onDismiss)
            }
            Column(Modifier.weight(1f).fillMaxWidth().padding(end = 8.dp), verticalArrangement = Arrangement.Center, horizontalAlignment = Alignment.CenterHorizontally) {
                Lc(L.drawable.lucide_ic_users, tint = Color.White.copy(alpha = 0.6f), size = 44.dp)
                Text("Watch $film together", Modifier.padding(top = 18.dp), style = Type.title.copy(color = Color.White, fontWeight = FontWeight.SemiBold), textAlign = TextAlign.Center)
                Text(
                    "Start a party and share its code. Everyone who joins with it plays the film in step with you, with chat and reactions. No account, and only play, pause and the spot are shared — encrypted.",
                    Modifier.padding(top = 8.dp).widthIn(max = 340.dp),
                    style = Type.meta.copy(color = Color.White.copy(alpha = 0.7f)),
                    textAlign = TextAlign.Center,
                )
                Button("Start a watch party", onStart, Modifier.padding(top = 28.dp).widthIn(min = 240.dp), icon = L.drawable.lucide_ic_users, primary = true)
            }
        }
    }
}

/**
 * The watch party down the right of the picture, as the episode list sits: who is here and what each
 * player is doing, who the film is held for, reactions, and the chat. The picture stays in view.
 */
@Composable
private fun PartyPanel(
    room: com.torrentviewer.core.Room,
    heldFor: List<String>,
    onInvite: () -> Unit,
    onGoOn: () -> Unit,
    onLeave: () -> Unit,
    onDismiss: () -> Unit,
) {
    BackHandler(onBack = onDismiss)
    var draft by remember { mutableStateOf("") }
    val people = room.members.values.sortedWith(compareByDescending<com.torrentviewer.core.Member> { it.leader }.thenByDescending { it.me }.thenBy { it.name.lowercase() })
    val list = rememberLazyListState()
    LaunchedEffect(room.chat.size) {
        room.unread = 0
        if (room.chat.isNotEmpty()) list.animateScrollToItem(room.chat.lastIndex)
    }
    fun send() {
        room.say(draft)
        draft = ""
    }
    var tab by remember { mutableStateOf("chat") }
    val settings by SettingsStore.value.collectAsState()
    // Turned, the keyboard takes most of the screen: then only the conversation and the box stay.
    val typing = WindowInsets.ime.getBottom(androidx.compose.ui.platform.LocalDensity.current) > 0
    val faint = Color.White.copy(alpha = 0.55f)
    Box(Modifier.fillMaxSize()) {
        Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.35f)).pointerInput(Unit) { awaitEachGesture { awaitFirstDown().consume(); onDismiss() } })
        Column(
            Modifier.align(Alignment.CenterEnd).fillMaxHeight().widthIn(max = 460.dp).fillMaxWidth(0.9f)
                .background(Color(0xF2101012)).pointerInput(Unit) { awaitEachGesture { awaitFirstDown().consume() } }
                .windowInsetsPadding(WindowInsets.safeDrawing).imePadding().padding(start = 14.dp, end = 10.dp, top = 8.dp, bottom = 8.dp),
        ) {
            if (!typing) {
                // One line: what this is, how many, and its three actions as icons.
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text(if (room.leader) "Your watch party" else "Watch party", style = Type.label.copy(color = Color.White, fontWeight = FontWeight.Bold))
                        Text(
                            if (room.connected) "${people.size.coerceAtLeast(room.people)} watching · encrypted" else "Reconnecting…",
                            style = Type.meta.copy(color = if (room.connected) faint else Ink.warn, fontSize = 12.sp),
                        )
                    }
                    PanelIcon(L.drawable.lucide_ic_user_plus, "Invite", onInvite)
                    PanelIcon(L.drawable.lucide_ic_log_out, if (room.leader) "End party" else "Leave", onLeave)
                    PanelIcon(L.drawable.lucide_ic_x, "Close", onDismiss)
                }
                // The code is how others join: typed into Watchly, it is the room and its key. A tap copies it.
                room.code?.let { code ->
                    val clip = androidx.compose.ui.platform.LocalClipboardManager.current
                    Tap({ clip.setText(androidx.compose.ui.text.AnnotatedString(Party.showCode(code))) }, Modifier.padding(top = 8.dp).fillMaxWidth(), RoundedCornerShape(10.dp)) { pressed ->
                        Row(
                            Modifier.fillMaxWidth().background(Color.White.copy(alpha = if (pressed) 0.16f else 0.08f)).padding(horizontal = 12.dp, vertical = 8.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Text("Party code", Modifier.weight(1f), style = Type.meta.copy(color = faint, fontSize = 12.sp))
                            Text(Party.showCode(code), style = Type.title.copy(color = Color.White, fontWeight = FontWeight.Bold, letterSpacing = 2.sp))
                            Lc(L.drawable.lucide_ic_copy, Modifier.padding(start = 10.dp), tint = faint, size = 16.dp)
                        }
                    }
                }

                if (heldFor.isNotEmpty()) Row(
                    Modifier.padding(top = 6.dp).fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(Ink.warn.copy(alpha = 0.16f)).padding(start = 12.dp, end = 4.dp, top = 2.dp, bottom = 2.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Spinner(size = 14.dp, color = Ink.warn)
                    Text("  Waiting for ${heldFor.joinToString()}", Modifier.weight(1f).padding(vertical = 6.dp), style = Type.meta.copy(color = Color.White), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    if (room.leader) Tap(onGoOn, shape = CircleShape) {
                        Text("Go on", Modifier.padding(horizontal = 12.dp, vertical = 6.dp), style = Type.label.copy(color = Ink.warn, fontWeight = FontWeight.Bold))
                    }
                }

                // Chat and People each get the whole height, rather than sharing it.
                Row(Modifier.padding(top = 8.dp, bottom = 6.dp).fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(Color.White.copy(alpha = 0.07f)).padding(3.dp)) {
                    listOf("chat" to "Chat", "people" to "People · ${people.size.coerceAtLeast(room.people)}").forEach { (key, label) ->
                        val on = tab == key
                        Tap({ tab = key }, Modifier.weight(1f), RoundedCornerShape(8.dp)) {
                            Text(
                                label,
                                Modifier.fillMaxWidth().background(if (on) Color.White.copy(alpha = 0.16f) else Color.Transparent).padding(vertical = 7.dp),
                                style = Type.meta.copy(color = if (on) Color.White else faint, fontWeight = if (on) FontWeight.Bold else FontWeight.Medium),
                                textAlign = TextAlign.Center,
                            )
                        }
                    }
                }
            }

            if (tab == "people" && !typing) {
                Column(Modifier.weight(1f).verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    people.forEach { m -> PersonRow(m) }
                    if (people.size <= 1) Text("No one else yet — tap the invite button above.", style = Type.meta.copy(color = faint))
                    Text("ON THE PICTURE", Modifier.padding(top = 8.dp), style = Type.overline.copy(color = faint))
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        Chip("Chat messages", settings.partyShowChat, onClick = { SettingsStore.save(settings.copy(partyShowChat = !settings.partyShowChat)) }, compact = true)
                        Chip("Reactions", settings.partyShowReactions, onClick = { SettingsStore.save(settings.copy(partyShowReactions = !settings.partyShowReactions)) }, compact = true)
                    }
                }
            } else {
                LazyColumn(Modifier.weight(1f).fillMaxWidth(), state = list, verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    if (room.chat.isEmpty()) item {
                        Column(Modifier.fillMaxWidth().padding(top = 24.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                            Lc(L.drawable.lucide_ic_message_circle, tint = faint, size = 28.dp)
                            Text("Say hello", Modifier.padding(top = 8.dp), style = Type.label.copy(color = Color.White, fontWeight = FontWeight.SemiBold))
                            Text("Only the people in this party see it, and it's gone when the party ends.", Modifier.padding(top = 2.dp), style = Type.meta.copy(color = faint), textAlign = TextAlign.Center)
                        }
                    }
                    items(room.chat) { ChatRow(it) }
                }
                if (!typing) Row(Modifier.padding(top = 4.dp).fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                    PARTY_REACTIONS.forEach { e ->
                        Tap({ room.react(e) }, Modifier.semantics { contentDescription = "React $e" }, CircleShape) {
                            Text(e, Modifier.padding(5.dp), fontSize = 20.sp)
                        }
                    }
                }
                Row(Modifier.padding(top = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                    Field(draft, { draft = it.take(com.torrentviewer.core.Party.CHAT_MAX) }, "Message", Modifier.weight(1f), onSubmit = ::send, action = androidx.compose.ui.text.input.ImeAction.Send)
                    Tap(::send, Modifier.padding(start = 4.dp).semantics { contentDescription = "Send" }, CircleShape) {
                        Box(Modifier.size(44.dp).background(if (draft.isBlank()) Color.White.copy(alpha = 0.1f) else Ink.accent), contentAlignment = Alignment.Center) {
                            Lc(L.drawable.lucide_ic_send_horizontal, tint = Color.White, size = 20.dp)
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun PanelIcon(@DrawableRes icon: Int, label: String, onClick: () -> Unit) {
    Tap(onClick, Modifier.semantics { contentDescription = label }, CircleShape) { Lc(icon, Modifier.padding(9.dp), tint = Color.White, size = 20.dp) }
}

@Composable
private fun PersonRow(m: com.torrentviewer.core.Member) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        NameDot(m.name, 32.dp)
        Column(Modifier.padding(start = 10.dp).weight(1f)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(m.name + if (m.me) " (you)" else "", style = Type.label.copy(color = Color.White, fontWeight = FontWeight.SemiBold), maxLines = 1, overflow = TextOverflow.Ellipsis)
                if (m.leader) Lc(L.drawable.lucide_ic_crown, Modifier.padding(start = 6.dp), tint = Color(0xFFF5C542), size = 14.dp)
            }
            val (word, colour) = when (m.status) {
                "watching" -> "Watching" to Ink.good
                "paused" -> "Paused" to Color.White.copy(alpha = 0.55f)
                "loading" -> "Loading…" to Ink.warn
                "behind" -> "Watching on their own" to Color(0xFF7AA7FF)
                else -> "Opening the film…" to Color.White.copy(alpha = 0.55f)
            }
            Text(word, style = Type.meta.copy(color = colour))
        }
    }
}

@Composable
private fun ChatRow(line: com.torrentviewer.core.ChatLine) {
    val from = line.from
    if (from == null) {
        Text(line.text, Modifier.fillMaxWidth(), style = Type.meta.copy(color = Color.White.copy(alpha = 0.5f)), textAlign = TextAlign.Center)
        return
    }
    Row(Modifier.fillMaxWidth(), horizontalArrangement = if (line.mine) Arrangement.End else Arrangement.Start, verticalAlignment = Alignment.Top) {
        if (!line.mine) NameDot(from, 24.dp)
        Column(
            Modifier.padding(start = if (line.mine) 40.dp else 8.dp, end = if (line.mine) 0.dp else 40.dp).clip(RoundedCornerShape(12.dp))
                .background(if (line.mine) Ink.accent.copy(alpha = 0.85f) else Color.White.copy(alpha = 0.1f)).padding(horizontal = 11.dp, vertical = 7.dp),
        ) {
            if (!line.mine) Text(from, style = Type.meta.copy(color = Color.White.copy(alpha = 0.65f), fontWeight = FontWeight.Bold))
            Text(line.text, style = Type.label.copy(color = Color.White))
        }
    }
}

/** A round initial in a colour of its own per name, so the same person looks the same on every phone. */
@Composable
internal fun NameDot(name: String, size: Dp) {
    val hues = listOf(0xFFE5484D, 0xFF3E63DD, 0xFF30A46C, 0xFFF76B15, 0xFF8E4EC6, 0xFF12A594, 0xFFD6409F, 0xFFFFB224)
    val c = Color(hues[(name.hashCode() and Int.MAX_VALUE) % hues.size])
    Box(Modifier.size(size).clip(CircleShape).background(c), contentAlignment = Alignment.Center) {
        Text(name.trim().take(1).uppercase(), style = Type.label.copy(color = Color.White, fontWeight = FontWeight.Bold, fontSize = (size.value * 0.45f).sp))
    }
}

/** One reaction rising up the picture and fading, with who sent it under it. */
@Composable
private fun FloatingReaction(f: Floater, onDone: () -> Unit) {
    val rise = remember { Animatable(0f) }
    LaunchedEffect(Unit) {
        rise.animateTo(1f, tween(2600))
        onDone()
    }
    BoxWithConstraints(Modifier.fillMaxSize()) {
        val w = constraints.maxWidth
        val h = constraints.maxHeight
        Column(
            Modifier.offset { androidx.compose.ui.unit.IntOffset((w * f.x).toInt(), (h * (0.8f - 0.55f * rise.value)).toInt()) }
                .graphicsLayer { alpha = 1f - rise.value * rise.value },
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            Text(f.emoji, fontSize = 34.sp)
            Text(f.from, style = Type.meta.copy(color = Color.White, fontSize = 11.sp))
        }
    }
}

/** The episode over after a few with nobody touching the player: asked, rather than play on to an empty room. */
@Composable
private fun StillWatching(name: String, onGoOn: () -> Unit, onStop: () -> Unit) {
    BackHandler(onBack = onStop)
    Box(Modifier.zIndex(12f).fillMaxSize().background(Color.Black.copy(alpha = 0.8f)).pointerInput(Unit) { awaitEachGesture { awaitFirstDown().consume() } }, contentAlignment = Alignment.Center) {
        Column(Modifier.widthIn(max = 380.dp).padding(24.dp), horizontalAlignment = Alignment.CenterHorizontally) {
            Text("Are you still watching?", style = Type.display.copy(fontSize = 24.sp, color = Color.White), textAlign = TextAlign.Center)
            Text(name, Modifier.padding(top = 6.dp, bottom = 22.dp), style = Type.body.copy(color = Color.White.copy(alpha = 0.7f)), textAlign = TextAlign.Center)
            Button("Keep watching", onGoOn, Modifier.fillMaxWidth(), icon = L.drawable.lucide_ic_play, primary = true)
            Button("I'm done", onStop, Modifier.fillMaxWidth().padding(top = 10.dp))
        }
    }
}

/** While another app plays the film from this phone's stream. */
@Composable
private fun PlayingElsewhere(app: String, onHere: () -> Unit, onBack: () -> Unit) {
    Box(Modifier.zIndex(12f).fillMaxSize().background(Color.Black).pointerInput(Unit) { awaitEachGesture { awaitFirstDown().consume() } }, contentAlignment = Alignment.Center) {
        Column(Modifier.widthIn(max = 380.dp).padding(24.dp), horizontalAlignment = Alignment.CenterHorizontally) {
            Lc(L.drawable.lucide_ic_external_link, tint = Color.White.copy(alpha = 0.6f), size = 36.dp)
            Text("Playing in $app", Modifier.padding(top = 16.dp), style = Type.title.copy(color = Color.White, fontWeight = FontWeight.Bold), textAlign = TextAlign.Center)
            Text("Watchly keeps the stream going for it. Leave this open until you're done.", Modifier.padding(top = 6.dp, bottom = 22.dp), style = Type.meta.copy(color = Color.White.copy(alpha = 0.7f)), textAlign = TextAlign.Center)
            Button("Play here instead", onHere, Modifier.fillMaxWidth(), icon = L.drawable.lucide_ic_play, primary = true)
            Button("Stop", onBack, Modifier.fillMaxWidth().padding(top = 10.dp))
        }
    }
}

/** Best first: Change stream's quality chips. */
private val QUALITY_ORDER = listOf("4K", "2160p", "1080p", "720p", "480p")

/**
 * Change stream: the other releases of what is playing, down the right of the picture as Episodes is, found
 * as a title's page finds them; picking one plays it from where this one was. The one playing is left out.
 */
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
    /** The qualities on offer, best first, as a title's page lists them; null shows them all. */
    var quality by remember { mutableStateOf<String?>(null) }
    val qualities = remember(others) { others.mapNotNull { it.quality }.distinct().sortedBy { q -> QUALITY_ORDER.indexOf(q).takeIf { it >= 0 } ?: QUALITY_ORDER.size } }
    val shown = others.filter { quality == null || it.quality == quality }
    Box(Modifier.fillMaxSize()) {
        // The picture stays in view beside the list; a tap on it closes the list.
        Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.35f)).pointerInput(Unit) { awaitEachGesture { awaitFirstDown().consume(); onDismiss() } })
        Column(
            Modifier.align(Alignment.CenterEnd).fillMaxHeight().widthIn(max = 480.dp).fillMaxWidth(0.94f)
                .background(Color.Black.copy(alpha = 0.92f)).pointerInput(Unit) { awaitEachGesture { awaitFirstDown().consume() } }
                .windowInsetsPadding(WindowInsets.safeDrawing).padding(start = 16.dp, end = 12.dp, top = 12.dp),
        ) {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Text("Change stream", Modifier.weight(1f), style = Type.title.copy(color = Color.White, fontWeight = FontWeight.Bold))
                if (busy) Spinner(size = 20.dp)
                Tap(onDismiss, shape = CircleShape) { Lc(L.drawable.lucide_ic_x, Modifier.padding(8.dp), tint = Color.White, size = 22.dp) }
            }
            // Dark chips of its own: the page's Chip takes the theme's colours, which over the film may be light.
            if (qualities.size > 1) Row(Modifier.padding(top = 6.dp).horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                (listOf<String?>(null) + qualities).forEach { q ->
                    val on = q == quality
                    Tap({ quality = q }, shape = RoundedCornerShape(50)) {
                        Text(
                            q ?: "All",
                            Modifier.background(if (on) Ink.accent else Color.White.copy(alpha = 0.12f)).padding(horizontal = 14.dp, vertical = 7.dp),
                            style = Type.label.copy(color = Color.White, fontWeight = if (on) FontWeight.Bold else FontWeight.Medium),
                        )
                    }
                }
            }
            if (!busy && shown.isEmpty()) Text(if (others.isEmpty()) "No other release found." else "None in $quality.", Modifier.padding(top = 16.dp), style = Type.body.copy(color = Color.White.copy(alpha = 0.7f)))
            LazyColumn(Modifier.padding(top = 10.dp).weight(1f), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                // The title's page's own row: quality, the name scrolling through, size, seeds, the add-on, how fast
                // it should go, TorBox's Instant. The player keeps the dark palette, so it reads over the film.
                items(shown, key = { it.id }) { hit -> Source(hit, runtimeSeconds = runtime) { onPick(hit) } }
                item { Spacer(Modifier.height(16.dp)) }
            }
        }
    }
}

/** Every episode of the show down the right of the picture, by season, the one playing in view; picking one plays it. */
@Composable
private fun EpisodesPanel(title: Title, playing: Episode?, onPlay: (Episode) -> Unit, onDismiss: () -> Unit) {
    BackHandler(onBack = onDismiss)
    val history by History.items.collectAsState()
    val library by WatchedEverywhere.collectAsState(Stremio.library.value)
    val seen = remember(history, library, title.episodes) { episodeProgress(history, title.imdb, library, title.episodes) }
    // Specials after the seasons.
    val seasons = remember(title.episodes) { title.episodes.map { it.season }.distinct().sortedBy { if (it == 0) Int.MAX_VALUE else it } }
    var season by remember { mutableStateOf(playing?.season ?: seasons.first()) }
    Box(Modifier.fillMaxSize()) {
        // The picture stays in view beside the list; a tap on it closes the list.
        Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.35f)).pointerInput(Unit) { awaitEachGesture { awaitFirstDown().consume(); onDismiss() } })
        Column(
            Modifier.align(Alignment.CenterEnd).fillMaxHeight().widthIn(max = 400.dp).fillMaxWidth(0.9f)
                .background(Color.Black.copy(alpha = 0.92f)).pointerInput(Unit) { awaitEachGesture { awaitFirstDown().consume() } }
                .windowInsetsPadding(WindowInsets.safeDrawing).padding(start = 16.dp, end = 12.dp, top = 12.dp),
        ) {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Text("Episodes", Modifier.weight(1f), style = Type.title.copy(color = Color.White, fontWeight = FontWeight.Bold))
                Tap(onDismiss, shape = CircleShape) { Lc(L.drawable.lucide_ic_x, Modifier.padding(8.dp), tint = Color.White, size = 22.dp) }
            }
            if (seasons.size > 1) Row(Modifier.padding(top = 4.dp, bottom = 4.dp).horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                seasons.forEach { s ->
                    // A green tick on a season watched through.
                    val done = seasonWatched(title.episodes, s, seen)
                    Chip(if (s == 0) "Specials" else "Season $s", s == season, onClick = { season = s }, trailing = L.drawable.lucide_ic_check.takeIf { done }, trailingTint = Ink.good)
                }
            }
            key(season) {
                val shown = remember { title.episodes.filter { it.season == season } }
                // TMDB's stills where metahub's are missing, as on the title's page (JJK past season 1).
                val stills by androidx.compose.runtime.produceState(emptyMap<Int, String>(), title.imdb, season) { value = com.torrentviewer.core.Tmdb.stills(title.imdb, season) }
                val list = rememberLazyListState(shown.indexOfFirst { it.id == playing?.id }.coerceAtLeast(0))
                LazyColumn(Modifier.padding(top = 6.dp).weight(1f), state = list, verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    items(shown, key = { it.id }) { ep ->
                        EpisodeRow(ep, stills[ep.episode] ?: title.wide, ep.id == playing?.id, seen[Ep(ep.season, ep.episode)] ?: 0.0) { onPlay(ep) }
                    }
                }
            }
        }
    }
}

@Composable
private fun EpisodeRow(ep: Episode, fallback: String?, here: Boolean, seen: Double, onClick: () -> Unit) {
    val watched = isWatched(seen)
    val hidden = !here && seen < STARTED && SettingsStore.value.collectAsState().value.hideSpoilers
    Tap(onClick, Modifier.fillMaxWidth(), RoundedCornerShape(8.dp)) {
        Row(Modifier.fillMaxWidth().background(if (here) Color.White.copy(alpha = 0.12f) else Color.Transparent).padding(6.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.width(128.dp).aspectRatio(16f / 9f).clip(RoundedCornerShape(6.dp)).background(Color.Black)) {
                SpoilerArt(ep.thumbnail ?: fallback, ep.name, fallback, hidden)
                if (seen > 0 && !watched) ProgressLine(seen.toFloat(), Modifier.align(Alignment.BottomStart))
                if (watched) Box(Modifier.align(Alignment.TopEnd).padding(4.dp).size(18.dp).clip(CircleShape).background(Ink.good), contentAlignment = Alignment.Center) {
                    Lc(L.drawable.lucide_ic_check, tint = Color.White, size = 12.dp)
                }
            }
            Column(Modifier.padding(start = 12.dp).weight(1f)) {
                Text(
                    if (hidden) "Episode ${ep.episode}" else "${ep.episode}. ${ep.name}",
                    style = Type.label.copy(color = Color.White, fontSize = 14.sp, fontWeight = FontWeight.SemiBold),
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis,
                )
                if (watched) Row(Modifier.padding(top = 2.dp), verticalAlignment = Alignment.CenterVertically) {
                    Lc(L.drawable.lucide_ic_check, tint = Ink.good, size = 13.dp)
                    Text(" Watched", style = Type.meta.copy(color = Ink.good, fontSize = 12.sp, fontWeight = FontWeight.SemiBold))
                }
                if (here) Text("Now playing", Modifier.padding(top = 2.dp), style = Type.meta.copy(color = Color.White.copy(alpha = 0.7f), fontSize = 12.sp))
            }
        }
    }
}

/* ---------------------------------------------------------------- pieces */

@Composable
private fun TopBar(
    title: Title?,
    episode: Episode?,
    file: TorrentFile?,
    progress: Progress?,
    duration: Double,
    at: () -> Double,
    rate: Float,
    canCast: Boolean,
    /** How many are in the watch party, 0 outside one. */
    party: Int,
    /** Chat lines not yet seen: a dot on the party button. */
    unread: Int,
    onParty: (() -> Unit)?,
    onBack: () -> Unit,
    /** Change stream: null where there is no title to find another release of. */
    onSources: (() -> Unit)?,
    onLock: () -> Unit,
) {
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        RoundIcon(L.drawable.lucide_ic_arrow_left, onBack)
        Column(Modifier.weight(1f).padding(start = 12.dp)) {
            Text(title?.title ?: searchableName(file?.name.orEmpty()).ifBlank { file?.name.orEmpty() }, style = Type.title.copy(fontWeight = FontWeight.Bold), maxLines = 1, overflow = TextOverflow.Ellipsis)
            val ep = episode?.let { "${episodeLabel(title, it.season, it.episode)}  ${it.name}" } ?: file?.let { fileEpisodeLabel(title, it.name) }
            val ends = if (duration > 0) "Ends at " + DateFormat.getTimeInstance(DateFormat.SHORT).format(Date(System.currentTimeMillis() + ((duration - at()) / rate * 1000).toLong())) else null
            Text(listOfNotNull(ep, ends).joinToString("  ·  "), style = Type.meta, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        progress?.let {
            Row(Modifier.padding(end = 6.dp).clip(CircleShape).background(Color.White.copy(alpha = 0.12f)).padding(horizontal = 12.dp, vertical = 5.dp), verticalAlignment = Alignment.CenterVertically) {
                Lc(L.drawable.lucide_ic_download, tint = Ink.muted, size = 13.dp)
                Text(" ${speed(it.speed)}", style = Type.meta.copy(color = Color.White))
                Spacer(Modifier.width(10.dp))
                Lc(L.drawable.lucide_ic_users, tint = Ink.muted, size = 13.dp)
                Text(" ${it.peers}", style = Type.meta.copy(color = Color.White))
            }
        }
        if (onParty != null) Tap(onParty, Modifier.semantics { contentDescription = "Watch party" }, CircleShape) {
            Row(Modifier.padding(9.dp), verticalAlignment = Alignment.CenterVertically) {
                Box {
                    Lc(L.drawable.lucide_ic_users, tint = if (party > 0) Ink.accent else Color.White, size = 22.dp)
                    if (unread > 0) Box(Modifier.align(Alignment.TopEnd).offset(x = 4.dp, y = (-3).dp).size(8.dp).clip(CircleShape).background(Ink.accent))
                }
                if (party > 0) Text(" $party", style = Type.label.copy(color = Color.White, fontWeight = FontWeight.Bold))
            }
        }
        if (canCast) AndroidView(factory = ::castButton, modifier = Modifier.size(42.dp))
        // Where the stats were; they are under More now.
        if (onSources != null) Tap(onSources, Modifier.semantics { contentDescription = "Change stream" }, CircleShape) {
            Lc(L.drawable.lucide_ic_layers, Modifier.padding(9.dp), tint = Color.White, size = 22.dp)
        }
        Tap(onLock, shape = CircleShape) { Lc(L.drawable.lucide_ic_lock, Modifier.padding(9.dp), tint = Color.White, size = 22.dp) }
    }
}

/** Brightness, in sight with the controls: drag along it or tap a point on it. Short, so it clears both bars turned. */
@Composable
private fun BrightnessRail(level: Float, onChange: (Float) -> Unit, modifier: Modifier) {
    Column(modifier.padding(start = 6.dp), horizontalAlignment = Alignment.CenterHorizontally) {
        Lc(L.drawable.lucide_ic_sun, tint = Color.White, size = 18.dp)
        Canvas(
            Modifier.padding(vertical = 8.dp).size(width = 36.dp, height = 120.dp).pointerInput(Unit) {
                fun levelAt(y: Float) = 1f - (y / size.height).coerceIn(0f, 1f)
                awaitEachGesture {
                    val down = awaitFirstDown()
                    // Taken, or the picture under it would read it as a tap too.
                    down.consume()
                    onChange(levelAt(down.position.y))
                    while (true) {
                        val c = awaitPointerEvent().changes.firstOrNull { it.id == down.id } ?: break
                        if (!c.pressed) break
                        c.consume()
                        onChange(levelAt(c.position.y))
                    }
                }
            },
        ) {
            val w = 4.dp.toPx()
            val x = (size.width - w) / 2
            val filled = size.height * level
            drawRoundRect(Color.White.copy(alpha = 0.28f), Offset(x, 0f), Size(w, size.height), CornerRadius(w / 2))
            drawRoundRect(Color.White, Offset(x, size.height - filled), Size(w, filled), CornerRadius(w / 2))
            drawCircle(Color.White, 7.dp.toPx(), Offset(size.width / 2, size.height - filled))
        }
        Text("${(level * 100).roundToInt()}%", style = Type.meta.copy(color = Color.White, fontSize = 11.sp))
    }
}

/** A bar button: the icon alone, a red dot when on; [label] is what a screen reader says. */
@Composable
private fun BarButton(@DrawableRes icon: Int, label: String, on: Boolean = false, onClick: () -> Unit) {
    Tap(onClick, Modifier.semantics { contentDescription = label }, CircleShape) {
        Box(Modifier.padding(12.dp)) {
            Lc(icon, tint = Color.White, size = 22.dp)
            if (on) Box(Modifier.align(Alignment.TopEnd).offset(x = 4.dp, y = (-3).dp).size(6.dp).clip(CircleShape).background(Ink.accent))
        }
    }
}

/**
 * The TV's bar under a finger: the played part red, a knob that swells while held, the
 * time so far and left either side, and while dragging a bubble with the target and the jump.
 * Dragged, the played part goes white and the stretch jumped is [seekTint]'s: red on red said nothing.
 * Nothing in it changes size under the finger: the times did with each digit, and the bar with them, and a chapter's
 * name went from one line to two and back.
 * The recap, intro and credits are each a stretch of their own colour: [tint].
 */
@Composable
private fun SeekBar(at: () -> Double, playing: () -> Double, duration: Double, chapters: List<Chapter>, skips: List<Intro>, scrubbing: Boolean, onScrub: (Double) -> Unit, onCommit: () -> Unit) {
    val fraction = if (duration > 0) (at() / duration).toFloat().coerceIn(0f, 1f) else 0f
    // Under a finger it is where the finger is: easing towards it, begun again at each step, trailed and shook.
    val shown by animateFloatAsState(fraction, if (scrubbing) snap() else tween(420, easing = FastOutSlowInEasing), label = "head")
    val lift by animateFloatAsState(if (scrubbing) 1f else 0.4f, tween(200, easing = FastOutSlowInEasing), label = "lift")
    val red = Ink.accent
    val jump = seekTint(at() - playing())
    Row(Modifier.fillMaxWidth().height(40.dp), verticalAlignment = Alignment.CenterVertically) {
        SteadyTime(clock(at()), clock(duration), Modifier.padding(start = 6.dp, end = 12.dp), Alignment.CenterEnd)
        BoxWithConstraints(Modifier.weight(1f).fillMaxHeight(), contentAlignment = Alignment.CenterStart) {
            val width = maxWidth
            Canvas(
                Modifier.fillMaxSize().pointerInput(duration) {
                    if (duration <= 0) return@pointerInput
                    awaitEachGesture {
                        val down = awaitFirstDown()
                        // Taken, or the picture under the bar would read it as a tap too.
                        down.consume()
                        onScrub((down.position.x / size.width).coerceIn(0f, 1f) * duration)
                        while (true) {
                            val c = awaitPointerEvent().changes.firstOrNull { it.id == down.id } ?: break
                            if (!c.pressed) break
                            c.consume()
                            onScrub((c.position.x / size.width).coerceIn(0f, 1f) * duration)
                        }
                        onCommit()
                    }
                },
            ) {
                val thick = (3 + 3 * lift).dp.toPx()
                val top = (size.height - thick) / 2
                val r = CornerRadius(thick / 2)
                drawRoundRect(Color.White.copy(alpha = 0.28f), Offset(0f, top), Size(size.width, thick), r)
                if (scrubbing && duration > 0) {
                    val was = (playing() / duration).toFloat().coerceIn(0f, 1f)
                    drawRoundRect(Color.White, Offset(0f, top), Size(size.width * minOf(was, shown), thick), r)
                    drawRect(jump, Offset(size.width * minOf(was, shown), top), Size(size.width * abs(shown - was), thick))
                } else drawRoundRect(red, Offset(0f, top), Size(size.width * shown, thick), r)
                // Over the played part too, so each stays where it is once passed. Credits in the first half are a mistake in the data, as in skipAt.
                if (duration > 0) skips.forEach { s ->
                    if (s.start >= duration || (s.span == Span.CREDITS && s.start < duration / 2)) return@forEach
                    val from = (size.width * s.start / duration).toFloat()
                    val to = (size.width * minOf(s.end, duration) / duration).toFloat()
                    // A few seconds of a long film is still a dot, not a hair.
                    drawRoundRect(s.span.tint, Offset(minOf(from, size.width - thick), top), Size(maxOf(to - from, thick), thick), r)
                }
                // A gap where each chapter begins.
                if (duration > 0) chapters.forEach { c ->
                    if (c.at > 1 && c.at < duration) drawRect(Color.Black, Offset((size.width * c.at / duration).toFloat() - 1.dp.toPx(), top), Size(2.dp.toPx(), thick))
                }
                val knob = 8.dp.toPx() * (0.6f + 0.6f * lift)
                val held = if (scrubbing) jump else red
                drawCircle(held, knob, Offset(size.width * shown, size.height / 2))
            }
            // Qualified: inside the Row the RowScope overload would be picked and refused.
            // Unbounded: the bubble is taller than the 40dp bar, which squashed its last line.
            androidx.compose.animation.AnimatedVisibility(
                scrubbing,
                Modifier.align(Alignment.BottomStart).offset { IntOffset((width * shown - 55.dp).coerceIn(0.dp, maxOf(0.dp, width - 110.dp)).roundToPx(), (-44).dp.roundToPx()) }.width(110.dp)
                    .wrapContentHeight(Alignment.Bottom, unbounded = true),
                enter = fadeIn(tween(140)) + scaleIn(tween(180, easing = FastOutSlowInEasing), 0.8f, TransformOrigin(0.5f, 1f)),
                exit = fadeOut(tween(220)) + scaleOut(tween(220), 0.9f, TransformOrigin(0.5f, 1f)),
            ) {
                Column(horizontalAlignment = Alignment.CenterHorizontally) {
                    chapterAt(chapters, at())?.let { Text(it.name, Modifier.padding(bottom = 4.dp), style = Type.meta.copy(color = Color.White, fontWeight = FontWeight.SemiBold, textAlign = TextAlign.Center), maxLines = 1, overflow = TextOverflow.Ellipsis) }
                    Text(clock(at()), Modifier.clip(RoundedCornerShape(6.dp)).background(Color.White).padding(horizontal = 10.dp, vertical = 3.dp), style = Type.label.copy(color = Color.Black, fontWeight = FontWeight.Bold, fontFeatureSettings = "tnum"))
                    Text(delta(at() - playing()), Modifier.padding(top = 2.dp), style = Type.meta.copy(color = jump,fontWeight = FontWeight.SemiBold))
                }
            }
        }
        SteadyTime(if (duration > 0) "-" + clock(duration - at()) else "--:--", "-" + clock(duration), Modifier.padding(start = 12.dp, end = 6.dp), Alignment.CenterStart)
    }
}

/** [text] in the room its [longest] takes, so that what is beside it stays put as it counts. */
@Composable
private fun SteadyTime(text: String, longest: String, modifier: Modifier, align: Alignment) {
    val style = Type.meta.copy(color = Color.White, fontWeight = FontWeight.SemiBold, fontFeatureSettings = "tnum")
    Box(modifier, contentAlignment = align) {
        // Zeros: the widest digit, where a font has no digits of one width.
        Text(longest.replace(Regex("[0-9]"), "0"), Modifier.graphicsLayer { alpha = 0f }.clearAndSetSemantics { }, style = style, maxLines = 1)
        Text(text, style = style, maxLines = 1, softWrap = false)
    }
}

/**
 * The double-tap as YouTube shows it, and as the Expo build did: half the picture darkened
 * in a shape bulging in from the edge that was tapped, two overlapped chevrons, and the
 * running total ("40 seconds" for four taps). Full strength while the taps keep coming,
 * then it fades.
 */
@Composable
private fun SeekFlash(flash: Flash?) {
    var last by remember { mutableStateOf(flash) }
    val strength = remember { Animatable(0f) }
    LaunchedEffect(flash?.id) {
        val f = flash ?: return@LaunchedEffect
        last = f
        strength.snapTo(1f)
        delay(300)
        strength.animateTo(0f, tween(350))
    }
    val f = last ?: return
    if (strength.value <= 0f) return
    val forward = f.seconds >= 0
    val chevron = if (forward) L.drawable.lucide_ic_chevron_right else L.drawable.lucide_ic_chevron_left
    Box(Modifier.fillMaxSize().graphicsLayer { alpha = strength.value }) {
        Column(
            Modifier.align(if (forward) Alignment.CenterEnd else Alignment.CenterStart).fillMaxHeight().fillMaxWidth(0.5f)
                // The outer edge flush with the screen, the inner one round.
                .clip(if (forward) RoundedCornerShape(topStartPercent = 50, bottomStartPercent = 50) else RoundedCornerShape(topEndPercent = 50, bottomEndPercent = 50))
                // Darkens rather than washes out: a white veil vanishes over a bright scene.
                .background(Color(0x73000000)),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.Center,
        ) {
            // Overlapped, so the two read as one arrowhead.
            Row {
                Lc(chevron, tint = Color.White, size = 22.dp)
                Lc(chevron, Modifier.offset(x = (-10).dp), tint = Color.White, size = 22.dp)
            }
            Text("${abs(f.seconds)} seconds", Modifier.padding(top = 2.dp), style = Type.meta.copy(color = Color.White, fontSize = 13.sp, fontWeight = FontWeight.Medium))
        }
    }
}

/** Paused for a while: what you are watching, over a dimmed frame — Netflix's pause screen, as on the TV. */
@Composable
private fun PausedCard(visible: Boolean, title: Title?, episode: Episode?, label: String, playhead: () -> Double, duration: Double) {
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
            Column(Modifier.align(Alignment.CenterStart).windowInsetsPadding(WindowInsets.safeDrawing).padding(start = 32.dp, end = 24.dp).widthIn(max = 460.dp)) {
                Text("You're watching", style = Type.label.copy(color = Ink.muted, fontWeight = FontWeight.Medium))
                Spacer(Modifier.height(8.dp))
                if (title != null) com.torrentviewer.core.PausedMark(title, 64.dp, Type.display, androidx.compose.ui.unit.DpSize(80.dp, 30.dp), 16.dp) else Text(label, style = Type.display, maxLines = 2)
                episode?.let { Text("${episodeLabel(title, it.season, it.episode)}  “${it.name}”", Modifier.padding(top = 10.dp), style = Type.title, maxLines = 1, overflow = TextOverflow.Ellipsis) }
                if (title != null) Facts(title.copy(genres = title.genres.take(2)), Modifier.padding(top = 10.dp))
                (episode?.overview ?: title?.plot)?.let { Text(it, Modifier.padding(top = 10.dp), style = Type.body.copy(fontSize = 14.sp, color = Ink.text.copy(alpha = 0.8f)), maxLines = 3, overflow = TextOverflow.Ellipsis) }
                // Where the film is, and how much is left of it — the reason to glance at a paused screen.
                if (duration > 0) {
                    val at = playhead()
                    val remaining = (duration - at).coerceAtLeast(0.0)
                    Column(Modifier.padding(top = 18.dp).fillMaxWidth()) {
                        ProgressLine((at / duration).toFloat(), height = 4.dp)
                        Row(Modifier.fillMaxWidth().padding(top = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                            Text("${clock(at)} of ${clock(duration)}", Modifier.weight(1f), style = Type.label.copy(fontWeight = FontWeight.SemiBold))
                            Text(left(remaining), style = Type.label.copy(color = Ink.muted))
                        }
                        val ends = remember(at, duration) { DateFormat.getTimeInstance(DateFormat.SHORT).format(Date(System.currentTimeMillis() + (remaining * 1000).toLong())) }
                        Text("Ends at $ends if you resume now", Modifier.padding(top = 4.dp), style = Type.meta.copy(color = Ink.faint))
                    }
                }
                Text("PAUSED", Modifier.padding(top = 16.dp), style = Type.overline.copy(color = Ink.muted, fontSize = 12.sp))
            }
        }
    }
}

/**
 * The picture behind a screen that waits: the show's backdrop at once — Details just had it, so it is in the
 * cache — and the episode's own still over it once that loads. Tried still-first, a missing still (metahub has
 * none past season 1 for much of anime) left the screen black until its 404 came back.
 */
@Composable
private fun LoadingArt(title: Title?, episode: Episode?, label: String, blur: androidx.compose.ui.unit.Dp) {
    val soft = Modifier.fillMaxSize().then(if (Build.VERSION.SDK_INT >= 31) Modifier.blur(blur) else Modifier)
    title?.art?.let { Artwork(it, label, soft, fill = false) }
    // No placeholder of its own: until (unless) it lands, the backdrop shows through.
    episode?.thumbnail?.let { Artwork(it, label, soft, fill = false) }
}

/** Before the first frame: the title's own backdrop, its logo, and a ring that fills — the TV's loading screen. */
@Composable
private fun Loading(title: Title?, episode: Episode?, file: TorrentFile?, starting: Boolean, done: Boolean, progress: Progress?, via: String?, asking: Boolean, startFill: () -> Float, onBack: () -> Unit) {
    val percent = startPercent(starting, progress.takeIf { via == null }, done, startFill)
    val ring by animateFloatAsState(percent / 100f, Motion.spatial(), label = "ring")
    Box(Modifier.fillMaxSize().background(Color.Black)) {
        LoadingArt(title, episode, title?.title.orEmpty(), 10.dp)
        Box(Modifier.fillMaxSize().background(Brush.horizontalGradient(0f to Color.Black.copy(alpha = 0.92f), 0.7f to Color.Black.copy(alpha = 0.6f), 1f to Color.Black.copy(alpha = 0.45f))))
        Box(Modifier.fillMaxSize().windowInsetsPadding(WindowInsets.safeDrawing).padding(horizontal = 12.dp, vertical = 8.dp)) {
            RoundIcon(L.drawable.lucide_ic_arrow_left, onBack)
            Row(Modifier.align(Alignment.CenterStart).padding(start = 20.dp, end = 12.dp), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    if (title != null) TitleMark(title, Modifier.widthIn(max = 380.dp), maxHeight = 76.dp, style = Type.display)
                    else Text(searchableName(file?.name.orEmpty()).ifBlank { file?.name.orEmpty() }, style = Type.display, maxLines = 2)
                    (episode?.let { "${episodeLabel(title, it.season, it.episode)}  ${it.name}" } ?: file?.let { fileEpisodeLabel(title, it.name) })
                        ?.let { Text(it, Modifier.padding(top = 10.dp), style = Type.title, maxLines = 1, overflow = TextOverflow.Ellipsis) }
                    Row(Modifier.padding(top = 18.dp), verticalAlignment = Alignment.CenterVertically) {
                        val live = via != null || (progress?.peers ?: 0) > 0
                        Box(Modifier.size(8.dp).clip(CircleShape).background(if (live) Ink.good else Ink.faint))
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
                            style = Type.label.copy(color = Ink.muted, fontSize = 14.sp),
                        )
                    }
                }
                Box(Modifier.size(96.dp), contentAlignment = Alignment.Center) {
                    val red = Ink.accent
                    Canvas(Modifier.fillMaxSize()) {
                        val stroke = 5.dp.toPx()
                        val inset = Offset(stroke / 2, stroke / 2)
                        val arc = Size(size.width - stroke, size.height - stroke)
                        drawArc(Color.White.copy(alpha = 0.12f), 0f, 360f, false, inset, arc, style = Stroke(stroke))
                        drawArc(red, -90f, 360f * ring, false, inset, arc, style = Stroke(stroke, cap = StrokeCap.Round))
                    }
                    Text("$percent%", style = Type.title.copy(fontSize = 20.sp, fontWeight = FontWeight.Bold))
                }
            }
        }
    }
}

/** Near the end: the next episode's still, its name, and a button that fills as the countdown runs. */
@Composable
private fun UpNext(name: String, still: String?, fallback: String?, seconds: () -> Int, onPlay: () -> Unit, onCancel: () -> Unit, modifier: Modifier) {
    var visible by remember { mutableStateOf(false) }
    LaunchedEffect(Unit) { visible = true }
    AnimatedVisibility(visible, modifier, enter = fadeIn() + slideInHorizontally { it / 3 }) {
        Row(Modifier.clip(RoundedCornerShape(12.dp)).background(Color(0xF2141414)).padding(12.dp), verticalAlignment = Alignment.CenterVertically) {
            Artwork(still, name, Modifier.width(150.dp).aspectRatio(16f / 9f).clip(RoundedCornerShape(6.dp)), fallback = fallback)
            // As wide as its buttons need: a fixed 210dp broke "Cancel" over two lines at a large font size.
            Column(Modifier.padding(start = 14.dp)) {
                Text("NEXT EPISODE", style = Type.overline.copy(color = Ink.muted))
                Text(name, Modifier.padding(top = 4.dp, bottom = 10.dp).widthIn(max = 230.dp), style = Type.label.copy(fontWeight = FontWeight.SemiBold), maxLines = 2, overflow = TextOverflow.Ellipsis)
                Row(verticalAlignment = Alignment.CenterVertically) {
                    val left = seconds()
                    val fill by animateFloatAsState(1f - left / UP_NEXT_SECONDS.toFloat(), tween(900), label = "fill")
                    Tap(onPlay, shape = CircleShape) {
                        Box(Modifier.background(Color.White).height(38.dp).width(120.dp)) {
                            Box(Modifier.fillMaxHeight().fillMaxWidth(fill.coerceIn(0f, 1f)).background(Color.Black.copy(alpha = 0.14f)))
                            Row(Modifier.align(Alignment.Center), verticalAlignment = Alignment.CenterVertically) {
                                Lc(L.drawable.lucide_ic_play, tint = Color.Black, size = 15.dp)
                                Text("  Play  ${left}s", style = Type.label.copy(fontSize = 14.sp, color = Color.Black, fontWeight = FontWeight.Bold))
                            }
                        }
                    }
                    Spacer(Modifier.width(8.dp))
                    Tap(onCancel, shape = CircleShape) {
                        Box(Modifier.background(Color.White.copy(alpha = 0.14f)).height(38.dp).padding(horizontal = 16.dp), contentAlignment = Alignment.Center) {
                            Text("Cancel", style = Type.label.copy(fontSize = 14.sp, fontWeight = FontWeight.SemiBold), maxLines = 1, softWrap = false)
                        }
                    }
                }
            }
        }
    }
}

/** Playing on a TV: the title over its blurred art, and this screen as the remote. */
@Composable
private fun CastingCard(
    device: String,
    title: Title?,
    episode: Episode?,
    label: String,
    at: Double,
    duration: Double,
    skips: List<Intro>,
    paused: Boolean,
    onToggle: () -> Unit,
    onSeek: (Double) -> Unit,
    onStop: () -> Unit,
    onBack: () -> Unit,
) {
    var scrub by remember { mutableStateOf<Double?>(null) }
    Box(Modifier.fillMaxSize().background(Color.Black).pointerInput(Unit) { awaitEachGesture { awaitFirstDown().consume() } }) {
        LoadingArt(title, episode, label, 16.dp)
        Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.7f)))
        Box(Modifier.fillMaxSize().windowInsetsPadding(WindowInsets.safeDrawing).padding(horizontal = 12.dp, vertical = 8.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                RoundIcon(L.drawable.lucide_ic_arrow_left, onBack)
                Lc(L.drawable.lucide_ic_cast, Modifier.padding(start = 14.dp), tint = Ink.accent, size = 20.dp)
                Text("  Playing on $device", style = Type.label.copy(fontWeight = FontWeight.SemiBold))
            }
            Column(Modifier.align(Alignment.Center).padding(horizontal = 24.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                if (title != null) TitleMark(title, Modifier.widthIn(max = 340.dp), maxHeight = 70.dp, style = Type.display) else Text(label, style = Type.display, maxLines = 2)
                episode?.let { Text("${episodeLabel(title, it.season, it.episode)}  ${it.name}", Modifier.padding(top = 8.dp), style = Type.title, maxLines = 1, overflow = TextOverflow.Ellipsis) }
                Row(Modifier.padding(top = 22.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(36.dp)) {
                    RoundIcon(L.drawable.lucide_ic_rotate_ccw, { onSeek(at - SKIP) }, size = 50.dp)
                    RoundIcon(if (paused) L.drawable.lucide_ic_play else L.drawable.lucide_ic_pause, onToggle, size = 66.dp)
                    RoundIcon(L.drawable.lucide_ic_rotate_cw, { onSeek(at + SKIP) }, size = 50.dp)
                }
            }
            Column(Modifier.align(Alignment.BottomStart).fillMaxWidth()) {
                SeekBar(at = { scrub ?: at }, playing = { at }, duration = duration, chapters = emptyList(), skips = skips, scrubbing = scrub != null, onScrub = { scrub = it }, onCommit = {
                    scrub?.let(onSeek)
                    scrub = null
                })
                Tap(onStop, Modifier.align(Alignment.End).padding(top = 4.dp), CircleShape) {
                    Text("Stop casting", Modifier.background(Color.White.copy(alpha = 0.14f)).padding(horizontal = 14.dp, vertical = 8.dp), style = Type.label.copy(fontSize = 14.sp, fontWeight = FontWeight.SemiBold))
                }
            }
        }
    }
}

/** Audio and subtitles as Netflix's phone app has them: side by side over the dimmed film, Cancel and Apply at the foot. */
@Composable
private fun TracksPanel(
    tracks: Tracks?,
    subtitle: Int?,
    delay: Long,
    onDelay: (Long) -> Unit,
    audio: Int?,
    nightMode: Boolean,
    onNightMode: () -> Unit,
    equalizer: Boolean,
    onEqualizer: () -> Unit,
    audioDelay: Long,
    /** The headphones or speaker the delay is kept for; null is the phone itself. */
    soundTo: String?,
    onAudioDelay: (Long) -> Unit,
    subSize: String,
    onSubSize: (Int) -> Unit,
    onSubtitle: (Int?) -> Unit,
    onAudio: (Int) -> Unit,
    onFind: () -> Unit,
    canSync: Boolean,
    syncNote: Pair<String, Boolean>?,
    onSyncLine: () -> Unit,
    onDismiss: () -> Unit,
) {
    // Timing, size and sound leave the lists for a bar at the top: they are judged by the film itself.
    var adjusting by remember { mutableStateOf<String?>(null) }
    if (adjusting == "subtitles" && subtitle != null) {
        SubtitleBar(delay, onDelay, subSize, onSubSize, canSync, syncNote, onSyncLine, onBack = { adjusting = null }, onDismiss)
        return
    }
    if (adjusting == "sound") {
        SoundBar(nightMode, onNightMode, equalizer, onEqualizer, audioDelay, soundTo, onAudioDelay, onBack = { adjusting = null }, onDismiss)
        return
    }
    BackHandler(onBack = onDismiss)
    // Picked here, played once applied. Another found or chosen meanwhile starts them over.
    var pickedSub by remember(subtitle) { mutableStateOf(subtitle) }
    var pickedAudio by remember(audio) { mutableStateOf(audio) }
    fun apply() {
        if (pickedSub != subtitle) onSubtitle(pickedSub)
        pickedAudio?.let { if (it != audio) onAudio(it) }
    }
    Column(
        Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.86f)).pointerInput(Unit) { awaitEachGesture { awaitFirstDown().consume() } }
            .windowInsetsPadding(WindowInsets.safeDrawing).padding(start = 32.dp, end = 32.dp, top = 20.dp, bottom = 12.dp),
    ) {
        Row(Modifier.weight(1f), horizontalArrangement = Arrangement.spacedBy(40.dp)) {
            val sounds = tracks?.audio.orEmpty()
            Choices("Audio", sounds.indexOfFirst { it.id == audio } - 1, Modifier.weight(1f)) {
                if (sounds.isEmpty()) item { Note("No audio tracks reported yet.") }
                items(sounds) { t -> TrackRow(t.name, t.id == pickedAudio) { pickedAudio = t.id } }
            }
            val words = tracks?.subtitles.orEmpty()
            // "Off" comes first, so a track's own number is already the line above it.
            Choices("Subtitles", words.indexOfFirst { it.id == subtitle }, Modifier.weight(1f)) {
                item { TrackRow("Off", pickedSub == null) { pickedSub = null } }
                items(words) { t -> TrackRow(t.name, t.id == pickedSub) { pickedSub = t.id } }
            }
        }
        Row(Modifier.fillMaxWidth().padding(top = 10.dp), verticalAlignment = Alignment.CenterVertically) {
            // Each goes on with what is picked, as if it had been applied. They slide where a language's words are long.
            Row(Modifier.weight(1f).horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                TextAction(L.drawable.lucide_ic_search, "Find online") { apply(); onFind() }
                if (pickedSub != null) TextAction(L.drawable.lucide_ic_sliders_horizontal, "Timing and size") { apply(); adjusting = "subtitles" }
                TextAction(L.drawable.lucide_ic_volume_2, "Sound") { apply(); adjusting = "sound" }
            }
            Spacer(Modifier.width(12.dp))
            FootButton("Cancel", Color(0xFF333333), Color.White, onDismiss)
            Spacer(Modifier.width(10.dp))
            FootButton("Apply", Color.White, Color.Black) { apply(); onDismiss() }
        }
    }
}

/** One list under its heading, opened on line [from], the one above the one picked: a file can hold dozens. */
@Composable
private fun Choices(heading: String, from: Int, modifier: Modifier, lines: androidx.compose.foundation.lazy.LazyListScope.() -> Unit) {
    Column(modifier) {
        Text(heading, Modifier.padding(bottom = 8.dp), style = Type.display.copy(fontSize = 20.sp), maxLines = 1)
        LazyColumn(Modifier.weight(1f), state = rememberLazyListState(from.coerceAtLeast(0)), content = lines)
    }
}

/** An icon and its word with nothing drawn round them, as the player's own buttons are. */
@Composable
private fun TextAction(@DrawableRes icon: Int, label: String, onClick: () -> Unit) {
    Tap(onClick, shape = RoundedCornerShape(4.dp)) { pressed ->
        Row(Modifier.heightIn(min = 44.dp).padding(end = 16.dp), verticalAlignment = Alignment.CenterVertically) {
            val ink = Color.White.copy(alpha = if (pressed) 1f else 0.8f)
            Lc(icon, tint = ink, size = 18.dp)
            Text(label, Modifier.padding(start = 8.dp), style = Type.label.copy(fontSize = 14.sp, color = ink, fontWeight = FontWeight.Medium), maxLines = 1, softWrap = false)
        }
    }
}

@Composable
private fun FootButton(label: String, fill: Color, ink: Color, onClick: () -> Unit) {
    Tap(onClick, shape = CircleShape) { pressed ->
        Box(Modifier.background(fill.copy(alpha = if (pressed) 0.8f else 1f)).height(44.dp).widthIn(min = 92.dp).padding(horizontal = 18.dp), contentAlignment = Alignment.Center) {
            Text(label, style = Type.label.copy(color = ink, fontWeight = FontWeight.Bold), maxLines = 1, softWrap = false)
        }
    }
}

/** Controls on a bar at the top of the picture, the film in the clear below it: a tap there closes it. */
@Composable
private fun OverBar(onBack: () -> Unit, onDismiss: () -> Unit, steppers: @Composable () -> Unit, under: @Composable androidx.compose.foundation.layout.RowScope.() -> Unit) {
    BackHandler(onBack = onBack)
    Box(Modifier.fillMaxSize().pointerInput(Unit) { awaitEachGesture { awaitFirstDown().consume(); onDismiss() } }.windowInsetsPadding(WindowInsets.safeDrawing).padding(12.dp)) {
        Column(
            Modifier.align(Alignment.TopCenter).widthIn(max = 620.dp).fillMaxWidth().clip(RoundedCornerShape(8.dp)).background(Color.Black.copy(alpha = 0.86f))
                .pointerInput(Unit) { awaitEachGesture { awaitFirstDown().consume() } }.padding(10.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                PanelIcon(L.drawable.lucide_ic_arrow_left, "Back", onBack)
                Row(Modifier.weight(1f), horizontalArrangement = Arrangement.SpaceEvenly) { steppers() }
                PanelIcon(L.drawable.lucide_ic_x, "Close", onDismiss)
            }
            Row(Modifier.padding(top = 8.dp), verticalAlignment = Alignment.CenterVertically, content = under)
        }
    }
}

/** Night mode, the equalizer and the sound's timing, heard on the film as they change. */
@Composable
private fun SoundBar(
    nightMode: Boolean,
    onNightMode: () -> Unit,
    equalizer: Boolean,
    onEqualizer: () -> Unit,
    delay: Long,
    soundTo: String?,
    onDelay: (Long) -> Unit,
    onBack: () -> Unit,
    onDismiss: () -> Unit,
) = OverBar(onBack, onDismiss, steppers = {
    // Sound against picture, as the subtitles' own timing: the value resets it.
    Stepper(
        "Timing", "%+.2f s".format(delay / 1000.0), delay != 0L,
        L.drawable.lucide_ic_minus, "Sound earlier", { onDelay(delay - AUDIO_STEP) },
        L.drawable.lucide_ic_plus, "Sound later", { onDelay(delay + AUDIO_STEP) },
        onReset = { onDelay(0) },
    )
}) {
    PanelButton(L.drawable.lucide_ic_moon, "Night mode", on = nightMode, onClick = onNightMode)
    if (com.torrentviewer.core.equalizerWorks) {
        Spacer(Modifier.width(8.dp))
        PanelButton(L.drawable.lucide_ic_sliders_vertical, "Equalizer", on = equalizer, onClick = onEqualizer)
    }
    soundTo?.let { Text("Kept for $it.", Modifier.weight(1f, fill = false).padding(horizontal = 12.dp), style = Type.meta.copy(color = Color.White.copy(alpha = 0.55f)), maxLines = 2, overflow = TextOverflow.Ellipsis) }
}

/** The subtitles' timing and size, the words themselves in the clear below them. */
@Composable
private fun SubtitleBar(
    delay: Long,
    onDelay: (Long) -> Unit,
    size: String,
    onSize: (Int) -> Unit,
    canSync: Boolean,
    note: Pair<String, Boolean>?,
    onSyncLine: () -> Unit,
    onBack: () -> Unit,
    onDismiss: () -> Unit,
) = OverBar(onBack, onDismiss, steppers = {
    // A tenth of a second a tap, the value resets it.
    Stepper(
        "Timing", "%+.1f s".format(delay / 1000.0), delay != 0L,
        L.drawable.lucide_ic_minus, "Subtitles earlier", { onDelay(delay - 100) },
        L.drawable.lucide_ic_plus, "Subtitles later", { onDelay(delay + 100) },
        onReset = { onDelay(0) },
    )
    Stepper(
        "Size", size.replaceFirstChar(Char::uppercase), false,
        L.drawable.lucide_ic_a_arrow_down, "Smaller subtitles", { onSize(-1) },
        L.drawable.lucide_ic_a_arrow_up, "Bigger subtitles", { onSize(1) },
    )
}) {
    // The by-ear way, and what the last tap of it did.
    if (canSync) PanelButton(L.drawable.lucide_ic_ear, "Tap when someone speaks", onClick = onSyncLine)
    val line = if (canSync) note?.first else "Built into the video: use − and +."
    line?.let {
        val ink = if (!canSync) Color.White.copy(alpha = 0.55f) else if (note?.second == true) Color(0xFF22C55E) else Color(0xFFF59E0B)
        Text(it, Modifier.weight(1f, fill = false).padding(horizontal = 12.dp), style = Type.meta.copy(color = ink), maxLines = 2, overflow = TextOverflow.Ellipsis)
    }
}

/** A value between its two buttons, under what it is ([label]). [onReset]: a tap on the value puts it back; [changed] lights it. */
@Composable
private fun Stepper(
    label: String, value: String, changed: Boolean,
    @DrawableRes less: Int, lessLabel: String, onLess: () -> Unit,
    @DrawableRes more: Int, moreLabel: String, onMore: () -> Unit,
    onReset: (() -> Unit)? = null,
) {
    @Composable
    fun Step(@DrawableRes icon: Int, name: String, onClick: () -> Unit) = Tap(onClick, Modifier.semantics { contentDescription = com.torrentviewer.core.tr(name) }, CircleShape) { pressed ->
        Box(Modifier.size(44.dp).background(Color.White.copy(alpha = if (pressed) 0.24f else 0.1f)), contentAlignment = Alignment.Center) { Lc(icon, tint = Color.White, size = 20.dp) }
    }
    Row(verticalAlignment = Alignment.CenterVertically) {
        Step(less, lessLabel, onLess)
        @Composable
        fun Value() = Column(Modifier.widthIn(min = 84.dp).padding(horizontal = 8.dp, vertical = 4.dp), horizontalAlignment = Alignment.CenterHorizontally) {
            Text(label, style = Type.meta.copy(color = Color.White.copy(alpha = 0.55f)), maxLines = 1)
            Text(value, style = Type.label.copy(fontWeight = FontWeight.Bold, color = if (changed) Ink.accent else Color.White), maxLines = 1)
        }
        if (onReset != null) Tap(onReset, shape = RoundedCornerShape(8.dp)) { Value() } else Value()
        Step(more, moreLabel, onMore)
    }
}

/** [on]: white, for what can be switched on and off. */
@Composable
private fun PanelButton(@DrawableRes icon: Int, label: String, on: Boolean = false, onClick: () -> Unit) {
    Tap(onClick, Modifier.semantics { selected = on }, RoundedCornerShape(4.dp)) { pressed ->
        val ink = if (on) Color.Black else Color.White
        Row(
            Modifier.background(Color.White.copy(alpha = if (on) 1f else if (pressed) 0.24f else 0.14f)).heightIn(min = 44.dp).padding(horizontal = 14.dp),
            horizontalArrangement = Arrangement.Center, verticalAlignment = Alignment.CenterVertically,
        ) {
            Lc(icon, tint = ink, size = 18.dp)
            Text(label, Modifier.padding(start = 10.dp), style = Type.label.copy(color = ink, fontWeight = FontWeight.SemiBold), maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
    }
}

/** A line to pick as Netflix lists them: plain words, a tick before the one that's [on]. What follows a track's name — "AC3 6 ch" — is said fainter beside it. */
@Composable
internal fun TrackRow(label: String, on: Boolean, onClick: () -> Unit) {
    val detail = label.substringAfterLast(" · ", "")
    Tap(onClick, Modifier.fillMaxWidth().semantics { selected = on }, RoundedCornerShape(4.dp)) { pressed ->
        Row(Modifier.fillMaxWidth().heightIn(min = 44.dp).padding(vertical = 6.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.width(32.dp)) { if (on) Lc(L.drawable.lucide_ic_check, tint = Color.White, size = 20.dp) }
            Text(
                if (detail.isEmpty()) label else label.substringBeforeLast(" · "), Modifier.weight(1f, fill = false),
                style = Type.label.copy(color = Color.White.copy(alpha = if (on || pressed) 1f else 0.6f), fontWeight = if (on) FontWeight.Bold else FontWeight.Medium),
                maxLines = 2, overflow = TextOverflow.Ellipsis,
            )
            if (detail.isNotEmpty()) Text(detail, Modifier.padding(start = 10.dp).widthIn(max = 130.dp), style = Type.meta.copy(color = Color.White.copy(alpha = 0.45f)), maxLines = 1, overflow = TextOverflow.Ellipsis)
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
            // "Arriving" is the swarm's rate: the player's own input is reads from the phone's
            // loopback server, which run far faster than the torrent and said nothing about it.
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
    Column(Modifier.widthIn(max = 460.dp).clip(RoundedCornerShape(10.dp)).background(Color.Black.copy(alpha = 0.78f)).padding(horizontal = 14.dp, vertical = 10.dp)) {
        rows.forEach { (label, value) ->
            Row(Modifier.padding(vertical = 2.dp)) {
                Text(label, Modifier.width(70.dp), style = Type.meta.copy(color = Ink.faint, fontSize = 12.sp))
                // The file's name is long and is the one worth reading whole: it scrolls rather than being cut.
                val scroll = if (label == "File") Modifier.basicMarquee(iterations = Int.MAX_VALUE, initialDelayMillis = 1500, repeatDelayMillis = 2000, velocity = 40.dp) else Modifier
                Text(value, scroll, style = Type.meta.copy(color = Color.White, fontSize = 12.sp), maxLines = 1, overflow = if (label == "File") TextOverflow.Clip else TextOverflow.Ellipsis)
            }
        }
    }
}
