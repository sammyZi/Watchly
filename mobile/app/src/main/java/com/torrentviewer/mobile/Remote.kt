package com.torrentviewer.mobile

import android.content.Context
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import android.os.Build
import android.os.SystemClock
import android.provider.Settings
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.waitForUpOrCancellation
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.runtime.Composable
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
import androidx.compose.ui.composed
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.onClick
import androidx.compose.ui.semantics.role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.LifecycleStartEffect
import com.torrentviewer.core.Artwork
import com.torrentviewer.core.Ink
import com.torrentviewer.core.Kv
import com.torrentviewer.core.Lc
import com.torrentviewer.core.NotPaired
import com.torrentviewer.core.REMOTE_SERVICE
import com.torrentviewer.core.RemoteLink
import com.torrentviewer.core.RemoteTv
import com.torrentviewer.core.Spinner
import com.torrentviewer.core.Type
import com.torrentviewer.core.clock
import com.torrentviewer.core.remoteServiceName
import com.torrentviewer.core.tr
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import org.json.JSONArray
import org.json.JSONObject
import java.io.IOException
import java.net.Inet4Address
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread
import com.composables.icons.lucide.R as L

/** The TVs this phone is a remote for, the one used last first. This phone's, not a profile's. */
object RemoteTvs {
    private const val KEY = "remote:tvs"
    private val _list by lazy {
        MutableStateFlow(
            runCatching {
                JSONArray(Kv.global(KEY) ?: "[]").let { a -> (0 until a.length()).map(a::getJSONObject) }
                    .map { RemoteTv(it.getString("id"), it.getString("name"), it.getString("host"), it.getInt("port"), it.getString("key")) }
            }.getOrDefault(emptyList()),
        )
    }
    val list: StateFlow<List<RemoteTv>> get() = _list

    /** Paired just now, picked, or found somewhere new. */
    @Synchronized
    fun use(tv: RemoteTv) = save(listOf(tv) + _list.value.filter { it.id != tv.id })

    /** Where [tv] was found, or what it calls itself now; its place in the list is as it was. Nothing if it was removed. */
    @Synchronized
    fun update(tv: RemoteTv) = save(_list.value.map { if (it.key == tv.key) tv else it })

    @Synchronized
    fun forget(tv: RemoteTv) = save(_list.value.filter { it.key != tv.key })

    private fun save(next: List<RemoteTv>) {
        if (next == _list.value) return
        _list.value = next
        Kv.setGlobal(KEY, JSONArray(next.map { JSONObject().put("id", it.id).put("name", it.name).put("host", it.host).put("port", it.port).put("key", it.key) }).toString())
    }
}

/** What the TV last said of itself. */
private class TvNow(o: JSONObject) {
    /** A text box with the focus there; [open], being typed in rather than passed over. */
    class Box(o: JSONObject) {
        val id = o.optInt("id")
        val hint = o.optString("hint")
        val secret = o.optBoolean("secret")
        val digits = o.optBoolean("digits")
        val open = o.optBoolean("open")
        val value = o.optString("value")
    }

    class Film(o: JSONObject) {
        val title = o.optString("title")
        val sub = o.optString("sub")
        val art = o.optString("art").ifEmpty { null }
        val next = o.optBoolean("next")
        val paused = o.optBoolean("paused")
        val at = o.optLong("at").toFloat()
        val duration = o.optLong("duration").toFloat()
    }

    val nav = o.optBoolean("nav")
    val volume = o.optBoolean("volume")
    val field = o.optJSONObject("field")?.let(::Box)
    val film = o.optJSONObject("film")?.let(::Film)
}

/** The line to one TV while its remote is on screen: made again whenever it drops, wherever the TV has moved to. */
private class RemoteSession(context: Context, private var tv: RemoteTv) {
    /** Null until the TV answers, and again when it has gone. */
    var now by mutableStateOf<TvNow?>(null)
        private set
    /** The TV answered that it doesn't know this phone. */
    var refused by mutableStateOf(false)
        private set
    /** When an arrow was last pressed: a text box one lands on is being passed, not typed in. */
    var arrowAt = 0L
        private set

    private val app = context.applicationContext
    private val myName = runCatching { Settings.Global.getString(app.contentResolver, "device_name") }.getOrNull()?.takeIf { it.isNotBlank() } ?: Build.MODEL ?: "Phone"
    private val sender = Executors.newSingleThreadScheduledExecutor()
    @Volatile private var link: RemoteLink? = null
    @Volatile private var closed = false
    private val waiting = Object()
    private var finder: NsdManager.DiscoveryListener? = null

    init {
        sender.scheduleWithFixedDelay({ tell(JSONObject().put("t", "ping")) }, 4, 4, TimeUnit.SECONDS)
        thread(name = "remote") { run() }
    }

    private fun run() {
        while (!closed) {
            try {
                RemoteLink.call(tv, QUIET_MS).use { l ->
                    l.send(JSONObject().put("name", myName))
                    var last = l.read()
                    link = l
                    // Closed while it was being made: nobody else will.
                    if (closed) return
                    stopFinding()
                    refused = false
                    while (true) {
                        now = TvNow(last)
                        val name = last.optString("name")
                        if (name.isNotEmpty() && name != tv.name) moved(tv.copy(name = name))
                        last = l.read()
                    }
                }
            } catch (e: NotPaired) {
                refused = true
            } catch (e: IOException) {
                // Watchly shut on the TV, the TV off, or the Wi-Fi gone: asked for again below.
            } finally {
                link = null
                now = null
            }
            if (closed) return
            find()
            synchronized(waiting) { if (!closed) waiting.wait(RETRY_MS) }
        }
    }

    private fun moved(to: RemoteTv) {
        tv = to
        RemoteTvs.update(to)
    }

    private fun nsd() = app.getSystemService(Context.NSD_SERVICE) as? NsdManager

    /** Looks for the TV by its name on the network, as the router may have given it another address. */
    @Synchronized
    private fun find() {
        if (finder != null || closed) return
        val name = remoteServiceName(tv.id)
        val l = object : NsdManager.DiscoveryListener {
            override fun onServiceFound(info: NsdServiceInfo) {
                // The network may have added a number to it: "Watchly-… (2)".
                if (!info.serviceName.startsWith(name)) return
                @Suppress("DEPRECATION")
                runCatching {
                    nsd()?.resolveService(info, object : NsdManager.ResolveListener {
                        override fun onResolveFailed(info: NsdServiceInfo, error: Int) = Unit
                        override fun onServiceResolved(info: NsdServiceInfo) {
                            val at = (if (Build.VERSION.SDK_INT >= 34) info.hostAddresses else listOfNotNull(info.host)).firstOrNull { it is Inet4Address }?.hostAddress ?: return
                            if (closed || at == tv.host && info.port == tv.port) return
                            moved(tv.copy(host = at, port = info.port))
                            synchronized(waiting) { waiting.notifyAll() }
                        }
                    })
                }
            }
            override fun onServiceLost(info: NsdServiceInfo) = Unit
            override fun onDiscoveryStarted(type: String) = Unit
            override fun onDiscoveryStopped(type: String) = Unit
            override fun onStartDiscoveryFailed(type: String, error: Int) = Unit
            override fun onStopDiscoveryFailed(type: String, error: Int) = Unit
        }
        runCatching { nsd()?.discoverServices(REMOTE_SERVICE, NsdManager.PROTOCOL_DNS_SD, l) }.onSuccess { finder = l }
    }

    @Synchronized
    private fun stopFinding() {
        finder?.let { l -> runCatching { nsd()?.stopServiceDiscovery(l) } }
        finder = null
    }

    fun close() {
        closed = true
        synchronized(waiting) { waiting.notifyAll() }
        stopFinding()
        // After what was just pressed has gone out.
        runCatching { sender.execute { link?.close() } }
        sender.shutdown()
    }

    private fun tell(m: JSONObject) {
        val l = link ?: return
        runCatching { l.send(m) }.onFailure { l.close() }
    }

    private fun say(what: String, more: JSONObject.() -> Unit = {}) {
        val m = JSONObject().put("t", what).apply(more)
        runCatching { sender.execute { tell(m) } }
    }

    fun key(name: String, up: Boolean, repeat: Int = 0) {
        if (name != "ok" && name != "back") arrowAt = SystemClock.elapsedRealtime()
        else if (!up) arrowAt = 0
        say("key") { put("k", name).put("up", up).put("n", repeat) }
    }

    fun text(id: Int, text: String) = say("text") { put("id", id).put("v", text) }
    fun submit(id: Int) = say("submit") { put("id", id) }
    fun go(to: String) {
        arrowAt = 0
        say("go") { put("to", to) }
    }
    fun play() = say("play")
    fun next() = say("next")
    fun seek(to: Float) = say("seek") { put("to", to.toDouble()) }
    fun volume(by: Int) = say("volume") { put("by", by) }

    private companion object {
        /** The TV says something every 2 seconds. */
        const val QUIET_MS = 7_000
        const val RETRY_MS = 1_500L
    }
}

/** The phone as the TV's remote: arrows, what is on, volume, and its keyboard for whatever box the TV has open. */
@Composable
fun RemoteScreen(onBack: () -> Unit) {
    BackHandler(onBack = onBack)
    val tvs by RemoteTvs.list.collectAsState()
    var picked by rememberSaveable { mutableStateOf<String?>(null) }
    var menu by remember { mutableStateOf(false) }
    val tv = tvs.find { it.id == picked } ?: tvs.firstOrNull()
    Column(
        Modifier.fillMaxSize().statusBarsPadding().navigationBarsPadding().imePadding().padding(horizontal = EDGE),
    ) {
        Row(Modifier.fillMaxWidth().padding(vertical = 6.dp), verticalAlignment = Alignment.CenterVertically) {
            RoundIcon(L.drawable.lucide_ic_arrow_left, onBack)
            Text(tv?.name ?: "TV remote", Modifier.weight(1f).padding(horizontal = 12.dp), style = Type.title.copy(fontWeight = FontWeight.Bold), maxLines = 1, overflow = TextOverflow.Ellipsis)
            if (tv != null) Tap({ menu = true }, Modifier.semantics { contentDescription = tr("Your TVs") }, CircleShape) { Lc(L.drawable.lucide_ic_settings_2, Modifier.padding(9.dp), size = 22.dp) }
        }
        if (tv == null) PairFirst()
        else androidx.compose.runtime.key(tv.key) { Remote(tv) }
    }
    if (menu && tv != null) Sheet(
        title = "Your TVs",
        options = tvs.map { Option(it.id, it.name) } + Option("remove", "Remove this TV", "To use it again, scan its code again"),
        selected = tv.id,
        onPick = { id ->
            menu = false
            if (id == "remove") {
                RemoteTvs.forget(tv)
                picked = null
            } else tvs.find { it.id == id }?.let {
                picked = id
                RemoteTvs.use(it)
            }
        },
        onDismiss = { menu = false },
    )
}

@Composable
private fun PairFirst() {
    Column(Modifier.fillMaxSize().padding(horizontal = 12.dp), horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.Center) {
        Lc(L.drawable.lucide_ic_tv, tint = Ink.faint, size = 56.dp)
        Text("Use this phone as your TV's remote", Modifier.padding(top = 20.dp, bottom = 18.dp), style = Type.title.copy(fontWeight = FontWeight.Bold))
        listOf(
            "Open Watchly on your Android TV and go to Settings → Phone remote.",
            "Choose Add a phone. A code comes up.",
            "Scan it with this phone's camera, on the same Wi-Fi as the TV.",
        ).forEachIndexed { i, step ->
            Row(Modifier.fillMaxWidth().padding(vertical = 8.dp)) {
                Box(Modifier.size(24.dp).clip(CircleShape).background(Ink.accent), contentAlignment = Alignment.Center) {
                    Text("${i + 1}", style = Type.meta.copy(color = Ink.onAccent, fontWeight = FontWeight.Bold))
                }
                Text(step, Modifier.padding(start = 14.dp), style = Type.body)
            }
        }
    }
}

@Composable
private fun Remote(tv: RemoteTv) {
    val context = LocalContext.current
    var session by remember { mutableStateOf<RemoteSession?>(null) }
    // Only while it is on screen: the TV stays awake for a phone on the line.
    LifecycleStartEffect(tv.key) {
        val s = RemoteSession(context, tv)
        session = s
        onStopOrDispose {
            s.close()
            session = null
        }
    }
    val s = session ?: return
    val now = s.now
    Column(Modifier.fillMaxSize(), horizontalAlignment = Alignment.CenterHorizontally) {
        if (now == null) Row(Modifier.padding(vertical = 14.dp), verticalAlignment = Alignment.CenterVertically) {
            if (!s.refused) Spinner(size = 20.dp)
            Text(
                if (s.refused) "This TV no longer knows this phone. Scan the code in its Settings → Phone remote again." else "Looking for your TV. Open Watchly on it, with this phone on the same Wi-Fi.",
                Modifier.padding(start = 12.dp),
                style = Type.meta,
            )
        }
        now?.field?.let { box -> androidx.compose.runtime.key(box.id) { TypeBox(box, s) } }
        now?.film?.let { FilmCard(it, s) }
        val live = Modifier.alpha(if (now == null) 0.35f else 1f)
        BoxWithConstraints(Modifier.weight(1f).fillMaxWidth(), contentAlignment = Alignment.Center) {
            val side = minOf(maxWidth, maxHeight - 24.dp, 320.dp)
            // With the keyboard up there may be no room for it.
            if (side >= 140.dp) Pad(live.size(side), s)
        }
        Row(live.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            Press(L.drawable.lucide_ic_undo_2, "Back", Modifier.weight(1f), onUp = { s.key("back", up = true) }) { n -> if (n == 0) s.key("back", up = false) }
            // A film on, these would end it: Back does that.
            if (now?.nav != false) {
                Press(L.drawable.lucide_ic_house, "Home", Modifier.weight(1f)) { n -> if (n == 0) s.go("home") }
                Press(L.drawable.lucide_ic_search, "Search", Modifier.weight(1f)) { n -> if (n == 0) s.go("search") }
            }
        }
        if (now?.volume != false) Row(live.fillMaxWidth().padding(top = 10.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            Press(L.drawable.lucide_ic_volume_1, "Volume down", Modifier.weight(1f)) { n -> if (n % 2 == 0) s.volume(-1) }
            Press(L.drawable.lucide_ic_volume_x, "Mute", Modifier.weight(1f)) { n -> if (n == 0) s.volume(0) }
            Press(L.drawable.lucide_ic_volume_2, "Volume up", Modifier.weight(1f)) { n -> if (n % 2 == 0) s.volume(1) }
        }
        Spacer(Modifier.height(16.dp))
    }
}

/** The TV's text box, typed in here. What is typed here is what counts from then on: the TV only follows. */
@Composable
private fun TypeBox(box: TvNow.Box, s: RemoteSession) {
    var typed by remember { mutableStateOf(box.value) }
    val focus = remember { FocusRequester() }
    LaunchedEffect(box.open) { if (box.open && SystemClock.elapsedRealtime() - s.arrowAt > 1000) runCatching { focus.requestFocus() } }
    Field(
        typed,
        {
            typed = it.take(2000)
            s.text(box.id, typed)
        },
        tr(box.hint),
        Modifier.fillMaxWidth().padding(vertical = 8.dp).focusRequester(focus),
        secret = box.secret,
        digits = box.digits,
        onSubmit = { s.submit(box.id) },
        leading = L.drawable.lucide_ic_keyboard,
        action = ImeAction.Done,
    )
}

@Composable
private fun FilmCard(film: TvNow.Film, s: RemoteSession) {
    /** Where the bar was dragged or skipped to, until the TV has got there. */
    var aim by remember { mutableStateOf<Float?>(null) }
    var dragging by remember { mutableStateOf(false) }
    LaunchedEffect(aim, dragging) {
        if (aim == null || dragging) return@LaunchedEffect
        delay(1500)
        aim = null
    }
    val at = aim ?: film.at
    fun skip(by: Int) {
        val to = (at + by).coerceIn(0f, maxOf(0f, film.duration - 1))
        aim = to
        s.seek(to)
    }
    Column(Modifier.fillMaxWidth().padding(vertical = 8.dp).clip(RoundedCornerShape(18.dp)).background(Ink.surface).padding(14.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Artwork(film.art, film.title, Modifier.width(44.dp).height(66.dp).clip(RoundedCornerShape(8.dp)))
            Column(Modifier.weight(1f).padding(start = 14.dp)) {
                Text(film.title, style = Type.label.copy(fontWeight = FontWeight.Bold), maxLines = 1, overflow = TextOverflow.Ellipsis)
                if (film.sub.isNotEmpty()) Text(film.sub, Modifier.padding(top = 2.dp), style = Type.meta, maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
        }
        // No length: still opening, or live.
        if (film.duration > 0) {
            Slider(
                value = at.coerceIn(0f, film.duration),
                onValueChange = {
                    dragging = true
                    aim = it
                },
                onValueChangeFinished = {
                    dragging = false
                    aim?.let(s::seek)
                },
                valueRange = 0f..film.duration,
                colors = SliderDefaults.colors(thumbColor = Ink.accent, activeTrackColor = Ink.accent, inactiveTrackColor = Ink.stroke),
                modifier = Modifier.semantics { contentDescription = tr("Where the film is") },
            )
            Row {
                Text(clock(at.toDouble()), Modifier.weight(1f), style = Type.meta)
                Text(clock(film.duration.toDouble()), style = Type.meta)
            }
        }
        Row(Modifier.fillMaxWidth().padding(top = 4.dp), horizontalArrangement = Arrangement.spacedBy(10.dp, Alignment.CenterHorizontally), verticalAlignment = Alignment.CenterVertically) {
            val round = Modifier.size(48.dp)
            if (film.duration > 0) Press(L.drawable.lucide_ic_rotate_ccw, "Back 10 seconds", round, CircleShape, words = false) { n -> if (n == 0) skip(-10) }
            Press(if (film.paused) L.drawable.lucide_ic_play else L.drawable.lucide_ic_pause, if (film.paused) "Play" else "Pause", Modifier.size(60.dp), CircleShape, words = false, primary = true) { n -> if (n == 0) s.play() }
            if (film.duration > 0) Press(L.drawable.lucide_ic_rotate_cw, "Forward 10 seconds", round, CircleShape, words = false) { n -> if (n == 0) skip(10) }
            if (film.next) Press(L.drawable.lucide_ic_skip_forward, "Next episode", round, CircleShape, words = false) { n -> if (n == 0) s.next() }
        }
    }
}

/** The arrows round OK. */
@Composable
private fun Pad(modifier: Modifier, s: RemoteSession) {
    Box(modifier.clip(CircleShape).background(Ink.surface)) {
        @Composable
        fun BoxScope.Arrow(icon: Int, name: String, label: String, where: Alignment) = Press(
            icon, label, Modifier.align(where).fillMaxSize(0.34f), CircleShape, words = false, fill = Color.Transparent,
            onUp = { s.key(name, up = true) },
        ) { n -> s.key(name, up = false, repeat = n) }
        Arrow(L.drawable.lucide_ic_chevron_up, "up", "Up", Alignment.TopCenter)
        Arrow(L.drawable.lucide_ic_chevron_left, "left", "Left", Alignment.CenterStart)
        Arrow(L.drawable.lucide_ic_chevron_right, "right", "Right", Alignment.CenterEnd)
        Arrow(L.drawable.lucide_ic_chevron_down, "down", "Down", Alignment.BottomCenter)
        // Down once, however long it is held: the TV times a long press itself.
        var pressed by remember { mutableStateOf(false) }
        Box(
            Modifier.align(Alignment.Center).fillMaxSize(0.32f).clip(CircleShape).background(if (pressed) Ink.accent else Ink.surface2)
                .held("OK", { pressed = it }, onUp = { s.key("ok", up = true) }) { n -> if (n == 0) s.key("ok", up = false) },
            contentAlignment = Alignment.Center,
        ) { Text("OK", style = Type.title.copy(fontWeight = FontWeight.Bold, color = if (pressed) Ink.onAccent else Ink.text)) }
    }
}

/** One of the remote's buttons: see [held]. [words]: its name under the icon. */
@Composable
private fun Press(
    icon: Int, label: String, modifier: Modifier = Modifier, shape: Shape = RoundedCornerShape(18.dp), words: Boolean = true,
    primary: Boolean = false, fill: Color = Ink.surface, onUp: () -> Unit = {}, onDown: (Int) -> Unit,
) {
    var pressed by remember { mutableStateOf(false) }
    val tint = if (primary) Ink.onAccent else Ink.text
    Column(
        modifier.clip(shape).background(if (primary) Ink.accent else fill).background(if (pressed) tint.copy(alpha = 0.14f) else Color.Transparent)
            .held(label, { pressed = it }, onUp, onDown)
            .then(if (words) Modifier.padding(vertical = 10.dp) else Modifier),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.Center,
    ) {
        Lc(icon, tint = tint, size = if (words) 22.dp else 26.dp)
        if (words) Text(label, Modifier.padding(top = 4.dp), style = Type.meta, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

/**
 * A button that acts as the finger lands, not as it lifts, and goes on while it is held, as a remote's do: [onDown]
 * with 0, then 1, 2, 3… A tap from a screen reader is one press.
 */
private fun Modifier.held(label: String, onPressed: (Boolean) -> Unit, onUp: () -> Unit, onDown: (Int) -> Unit): Modifier = composed {
    val haptics = LocalHapticFeedback.current
    // The gesture outlives a recomposition: always the latest.
    val pressedNow by rememberUpdatedState(onPressed)
    val upNow by rememberUpdatedState(onUp)
    val downNow by rememberUpdatedState(onDown)
    semantics(mergeDescendants = true) {
        role = Role.Button
        contentDescription = tr(label)
        onClick {
            downNow(0)
            upNow()
            true
        }
    }.pointerInput(Unit) {
        coroutineScope {
            val scope = this
            awaitEachGesture {
                awaitFirstDown().consume()
                haptics.performHapticFeedback(HapticFeedbackType.TextHandleMove)
                pressedNow(true)
                downNow(0)
                val repeats = scope.launch {
                    delay(400)
                    var n = 1
                    while (true) {
                        downNow(n++)
                        delay(80)
                    }
                }
                try {
                    waitForUpOrCancellation()
                } finally {
                    repeats.cancel()
                    upNow()
                    pressedNow(false)
                }
            }
        }
    }
}
