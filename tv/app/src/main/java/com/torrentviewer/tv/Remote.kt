package com.torrentviewer.tv

import android.app.Activity
import android.content.Context
import android.media.AudioManager
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.provider.Settings
import android.view.InputDevice
import android.view.KeyCharacterMap
import android.view.KeyEvent
import android.view.View
import android.view.inputmethod.InputMethodManager
import androidx.activity.findViewTreeOnBackPressedDispatcherOwner
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import com.torrentviewer.core.AppScope
import com.torrentviewer.core.Ink
import com.torrentviewer.core.Kv
import com.torrentviewer.core.REMOTE_PORT
import com.torrentviewer.core.REMOTE_SERVICE
import com.torrentviewer.core.Ep
import com.torrentviewer.core.RemoteAsk
import com.torrentviewer.core.RemoteLink
import com.torrentviewer.core.Type
import com.torrentviewer.core.remoteKeyId
import com.torrentviewer.core.remoteLink
import com.torrentviewer.core.remoteSecret
import com.torrentviewer.core.remoteServiceName
import com.torrentviewer.core.Title
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicInteger
import kotlin.concurrent.thread
import com.composables.icons.lucide.R as L

/**
 * The TV's side of a phone as its remote: see [RemoteLink] for the line between them. Listens on the home network only
 * while Watchly is on screen, so a phone can find it and ask to be paired: see [RemoteAsk]. A phone's arrows go to
 * the window in front as key presses of the app's own, so every page and the player answer them as the TV's remote;
 * what it types goes to the [field] with the focus, whole, past the TV's keyboard.
 * All but the sockets is on the main thread.
 */
object RemoteHost {
    /** The text box with the focus: [open] to type in, or only being passed. A new [id] each time one takes it. */
    class Box(val hint: String, val secret: Boolean, val digits: Boolean, val open: () -> Boolean, val value: () -> String, val onValue: (String) -> Unit, val onSubmit: () -> Unit) {
        val id = ++made
        private companion object { var made = 0 }
    }

    /** What the player has on. */
    class Film(
        val title: String, val sub: String, val art: String?, val next: Boolean,
        val at: () -> Double, val duration: () -> Double, val paused: () -> Boolean,
        val toggle: () -> Unit, val seek: (Double) -> Unit, val goNext: () -> Unit,
    )

    /** A paired phone. */
    data class Phone(val key: String, val name: String)

    var field: Box? = null
    var film: Film? = null
    /** Opens "home" or "search"; null where the shell isn't up: over a film, or while asking who is watching. */
    var go: ((String) -> Unit)? = null

    /** What a phone's "Play on TV" asks for: [ep] of a series, from [at] seconds in, where it was left there. */
    class Wanted(val title: Title, val ep: Ep?, val at: Double?)

    /** Opens it and plays it; null while the TV can't: asking who is watching, or in a watch party. */
    var watch: ((Wanted) -> Unit)? = null

    private const val PHONES = "remote:phones"
    private const val ID = "remote:id"
    /** The phone says something every 4 seconds. */
    private const val QUIET_MS = 12_000
    private const val CALLERS = 8

    private val main = Handler(Looper.getMainLooper())
    private var activity: Activity? = null
    @Volatile private var server: ServerSocket? = null
    private var telling: Job? = null
    private var listener: NsdManager.RegistrationListener? = null
    private val callers = AtomicInteger()
    /** [aside]: a phone with a title's page open, there for its "Play on TV", and not in use as the remote. */
    private class Line(val phone: Phone, val link: RemoteLink, val aside: Boolean)

    private val links = CopyOnWriteArrayList<Line>()
    /** The code on screen, and who is told when a phone has used it. */
    @Volatile private var offer: Pair<String, (String) -> Unit>? = null
    private var heardAt = 0L

    /** A phone that found this TV by itself, waiting for the digits [code] to be typed on it. */
    class Asking(val name: String, val code: String, val client: Socket)

    private val _asking = MutableStateFlow<Asking?>(null)
    val asking: StateFlow<Asking?> get() = _asking
    /** Codes mistyped, or guessed at. ponytail: past [WRONG_MOST] no phone can ask until Watchly is started again; the QR still pairs. */
    private val wrong = AtomicInteger()
    private const val WRONG_MOST = 12

    private val id by lazy { Kv.global(ID) ?: remoteSecret(8).also { Kv.setGlobal(ID, it) } }
    private val _phones by lazy {
        MutableStateFlow(runCatching { JSONArray(Kv.global(PHONES) ?: "[]").let { a -> (0 until a.length()).map { i -> a.getJSONObject(i).let { Phone(it.getString("key"), it.getString("name")) } } } }.getOrDefault(emptyList()))
    }
    val phones: StateFlow<List<Phone>> get() = _phones

    /** A phone is being used right now: a text box it lands on leaves the TV's keyboard down. */
    val driving get() = links.any { !it.aside } && SystemClock.elapsedRealtime() - heardAt < 10_000

    fun start(on: Activity) {
        activity = on
        listen()
    }

    fun stop() {
        close()
        activity = null
    }

    /** The page address for the QR, with a key of its own; null when the TV has no network. */
    fun offer(onPaired: (String) -> Unit): String? {
        val ip = lanAddress() ?: return null
        listen()
        val port = server?.localPort ?: return null
        val key = remoteSecret(16)
        offer = key to onPaired
        // After the #, which a browser keeps to itself: the key is read off the screen, and never sent.
        // The id is for Watchly's own scanner, which has no page to tell it.
        return "http://$ip:$port/r#$key$id"
    }

    fun withdraw() {
        offer = null
    }

    fun forget(phone: Phone) {
        change { list -> list.filter { it.key != phone.key } }
        links.filter { it.phone.key == phone.key }.forEach { it.link.close() }
    }

    @Synchronized
    private fun change(how: (List<Phone>) -> List<Phone>) {
        val list = how(_phones.value)
        _phones.value = list
        Kv.setGlobal(PHONES, JSONArray(list.map { JSONObject().put("key", it.key).put("name", it.name) }).toString())
    }

    /* ------------------------------------------------------------ the line */

    private fun bind(port: Int) = runCatching { ServerSocket().apply { reuseAddress = true; bind(InetSocketAddress(port), 4) } }.getOrNull()

    private fun listen() {
        if (server != null) return
        val socket = bind(REMOTE_PORT) ?: bind(0) ?: return
        server = socket
        thread(name = "remote") {
            while (!socket.isClosed) {
                val client = try { socket.accept() } catch (e: Exception) { break }
                if (callers.incrementAndGet() > CALLERS) {
                    callers.decrementAndGet()
                    runCatching { client.close() }
                    continue
                }
                thread(name = "remote-phone") {
                    runCatching { client.use(::answer) }
                    callers.decrementAndGet()
                }
            }
        }
        announce(socket.localPort)
        telling = AppScope.launch {
            var last = ""
            var saidAt = 0L
            var on = 0
            while (true) {
                // Nobody touches the TV's own remote meanwhile, and its screensaver would come on.
                activity?.window?.decorView?.keepScreenOn = links.any { !it.aside }
                val now = SystemClock.elapsedRealtime()
                if (links.isNotEmpty()) {
                    val state = state()
                    val text = state.toString()
                    // Said again every 2 seconds, so the phone can tell a quiet TV from one that has gone.
                    if (text != last || links.size != on || now - saidAt > 2000) {
                        last = text
                        saidAt = now
                        withContext(Dispatchers.IO) { links.forEach { l -> runCatching { l.link.send(state) }.onFailure { l.link.close() } } }
                    }
                }
                on = links.size
                delay(200)
            }
        }
    }

    private fun close() {
        telling?.cancel()
        activity?.window?.decorView?.keepScreenOn = false
        runCatching { server?.close() }
        server = null
        links.forEach { it.link.close() }
        _asking.value?.let { a -> runCatching { a.client.close() } }
        listener?.let { l -> runCatching { nsd()?.unregisterService(l) } }
        listener = null
    }

    private fun nsd() = activity?.applicationContext?.getSystemService(Context.NSD_SERVICE) as? NsdManager

    /** For a phone to list it by, and to find it again when the router has given it another address. */
    private fun announce(port: Int) {
        val info = NsdServiceInfo().apply {
            serviceName = remoteServiceName(id)
            setAttribute("name", tvName().take(60))
            serviceType = REMOTE_SERVICE
            setPort(port)
        }
        val l = object : NsdManager.RegistrationListener {
            override fun onServiceRegistered(info: NsdServiceInfo) = Unit
            override fun onRegistrationFailed(info: NsdServiceInfo, error: Int) = Unit
            override fun onServiceUnregistered(info: NsdServiceInfo) = Unit
            override fun onUnregistrationFailed(info: NsdServiceInfo, error: Int) = Unit
        }
        runCatching { nsd()?.registerService(info, NsdManager.PROTOCOL_DNS_SD, l) }.onSuccess { listener = l }
    }

    private fun tvName() = activity?.let { runCatching { Settings.Global.getString(it.contentResolver, "device_name") }.getOrNull() }?.takeIf { it.isNotBlank() } ?: Build.MODEL ?: "TV"

    /** One caller, on a thread of its own: the camera's browser for the page, or a phone for as long as it stays. */
    private fun answer(client: Socket) {
        client.soTimeout = 5000
        client.tcpNoDelay = true
        val first = RemoteLink.readLine(client.getInputStream(), 512)
        if (first.startsWith("GET ")) return page(client, first)
        RemoteAsk.name(first)?.let { return pair(client, it) }
        var key = ""
        val link = RemoteLink.answer(client, first) { id ->
            (_phones.value.map { it.key } + listOfNotNull(offer?.first)).firstOrNull { remoteKeyId(it) == id }?.also { key = it }
        } ?: return
        link.use {
            // Read, so sealed with the key: only now is it the phone it says it is.
            val hello = link.read()
            val phone = Phone(key, hello.optString("name").trim().take(40).ifEmpty { "Phone" })
            client.soTimeout = QUIET_MS
            val entry = Line(phone, link, hello.optBoolean("aside"))
            main.post {
                if (_phones.value.none { it.key == key }) {
                    // The code was taken off the screen in the meantime.
                    if (offer?.first != key) return@post link.close()
                    change { it + phone }
                    offer?.second?.invoke(phone.name)
                    offer = null
                }
                if (!entry.aside) heardAt = SystemClock.elapsedRealtime()
                links += entry
            }
            val held = HashSet<String>()
            try {
                while (true) {
                    val m = link.read()
                    if (m.optString("t") != "ping") main.post { if (entry in links) hear(m, held) }
                }
            } finally {
                main.post {
                    links -= entry
                    // Gone with a finger still on an arrow.
                    held.toList().forEach { press(it, up = true, repeat = 0, held) }
                }
            }
        }
    }

    /** The digits on the screen for [name] to type, until it has, gives up or takes too long. One phone at a time. */
    private fun pair(client: Socket, name: String) {
        if (wrong.get() >= WRONG_MOST) return
        val ask = Asking(name, "%04d".format(java.util.Locale.ROOT, java.security.SecureRandom().nextInt(10_000)), client)
        if (!_asking.compareAndSet(null, ask)) return
        try {
            RemoteAsk.answer(client, id, ask.code, onWrong = { wrong.incrementAndGet() }) { key ->
                wrong.set(0)
                change { it + Phone(key, name) }
            }
        } finally {
            _asking.value = null
        }
    }

    private fun page(client: Socket, request: String) {
        // The headers, read to their end: closed with some unread, the answer can be lost.
        while (RemoteLink.readLine(client.getInputStream(), 8192).isNotEmpty()) Unit
        val ip = client.localAddress.hostAddress.orEmpty()
        val open = offer != null && request.split(' ').getOrNull(1) == "/r"
        val link = remoteLink(id, tvName(), ip, client.localPort)
        val body = if (open) {
            // The link is percent-encoded throughout, so it can't end the string it is in.
            "<h1>Phone remote</h1><p>Use this phone as the remote for Watchly on your TV.</p><a id=a>Open Watchly on this phone</a>" +
                "<p><small>Watchly needs to be installed on this phone, and up to date.</small></p>" +
                "<script>document.getElementById('a').href='$link'+location.hash.slice(1,33)</script>"
        } else "<h1>Nothing here</h1><p>This code isn't open on the TV any more. Open Settings, then Phone remote, on the TV and scan it again.</p>"
        val html = """<!doctype html><html><head><meta charset=utf-8><meta name=viewport content="width=device-width,initial-scale=1"><title>Watchly TV</title><style>
body{margin:0;padding:28px 20px;background:#0b0b0d;color:#f2f2f2;font:16px/1.45 system-ui,sans-serif}h1{font-size:22px;margin:0 0 6px}small{color:#8a8a90}
a{display:block;margin-top:18px;padding:14px;border-radius:10px;background:#e50914;color:#fff;font-weight:600;text-align:center;text-decoration:none}</style></head><body>$body</body></html>""".toByteArray()
        client.getOutputStream().run {
            write("HTTP/1.1 ${if (open) "200 OK" else "404 Not Found"}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: ${html.size}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n".toByteArray())
            write(html)
            flush()
        }
    }

    /** What the phone shows: the film on, the box being typed in, and which of its buttons do something here. */
    private fun state() = JSONObject().put("name", tvName()).put("nav", go != null).put("titles", watch != null).put("volume", audio()?.isVolumeFixed == false)
        .put("field", field?.let { f ->
            // A password already in the box stays on the TV.
            JSONObject().put("id", f.id).put("hint", f.hint).put("secret", f.secret).put("digits", f.digits).put("open", f.open()).put("value", if (f.secret) "" else f.value())
        })
        .put("film", film?.let { f ->
            // To the second, so nothing is sent between two of them.
            JSONObject().put("title", f.title).put("sub", f.sub).put("art", f.art).put("next", f.next).put("paused", f.paused())
                .put("at", f.at().toLong()).put("duration", f.duration().toLong())
        })

    /* ----------------------------------------------------- what it is told */

    private fun hear(m: JSONObject, held: MutableSet<String>) {
        heardAt = SystemClock.elapsedRealtime()
        when (m.optString("t")) {
            "key" -> press(m.optString("k"), m.optBoolean("up"), m.optInt("n").coerceIn(0, 10_000), held)
            // For the box it was typed for: the focus may have moved on since.
            "text" -> field?.takeIf { it.id == m.optInt("id") }?.onValue?.invoke(m.optString("v").take(2000))
            "submit" -> field?.takeIf { it.id == m.optInt("id") }?.let {
                it.onSubmit()
                hideKeyboard()
            }
            "go" -> go?.invoke(m.optString("to"))
            "watch" -> wanted(m)?.let { watch?.invoke(it) }
            "play" -> film?.toggle?.invoke()
            "next" -> film?.goNext?.invoke()
            "seek" -> m.optDouble("to").takeIf { it.isFinite() }?.let { film?.seek?.invoke(it) }
            "volume" -> audio()?.adjustStreamVolume(
                AudioManager.STREAM_MUSIC,
                when (m.optInt("by")) { 1 -> AudioManager.ADJUST_RAISE; -1 -> AudioManager.ADJUST_LOWER; else -> AudioManager.ADJUST_TOGGLE_MUTE },
                AudioManager.FLAG_SHOW_UI,
            )
        }
    }

    private fun wanted(m: JSONObject): Wanted? {
        val id = m.optString("id").takeIf { it.isNotBlank() && it.length <= 200 } ?: return null
        val kind = if (m.optString("kind") == "movie") "movie" else "tv"
        val title = Title(
            id, kind, m.optString("title").take(300), poster = m.optString("poster").takeIf { it.startsWith("https://") },
            type = m.optString("type").take(40).ifEmpty { if (kind == "movie") "movie" else "series" },
        )
        return Wanted(title, if (m.has("episode")) Ep(m.optInt("season"), m.optInt("episode")) else null, m.optDouble("at").takeIf { it.isFinite() && it > 0 })
    }

    private fun audio() = activity?.getSystemService(Context.AUDIO_SERVICE) as? AudioManager

    private val KEYS = mapOf(
        "up" to KeyEvent.KEYCODE_DPAD_UP, "down" to KeyEvent.KEYCODE_DPAD_DOWN, "left" to KeyEvent.KEYCODE_DPAD_LEFT,
        "right" to KeyEvent.KEYCODE_DPAD_RIGHT, "ok" to KeyEvent.KEYCODE_DPAD_CENTER,
    )

    /** The app's window in front, a trailer's or a review's over the page included; null when another app's is over it. */
    private fun front(): View? {
        val page = activity?.window?.decorView ?: return null
        val all = if (Build.VERSION.SDK_INT >= 29) android.view.inspector.WindowInspector.getGlobalWindowViews() else listOf(page)
        return all.lastOrNull { it.hasWindowFocus() }
    }

    private fun keyboardUp(root: View) = ViewCompat.getRootWindowInsets(root)?.isVisible(WindowInsetsCompat.Type.ime()) == true

    private fun hideKeyboard() {
        val root = front() ?: return
        (root.context.getSystemService(Context.INPUT_METHOD_SERVICE) as? InputMethodManager)?.hideSoftInputFromWindow(root.windowToken, 0)
    }

    /** A remote or anything else with arrows this TV has; the keyboard every device has when it has none. */
    private fun remoteId() = InputDevice.getDeviceIds().firstOrNull { id ->
        InputDevice.getDevice(id)?.let { !it.isVirtual && it.supportsSource(InputDevice.SOURCE_DPAD) } == true
    } ?: KeyCharacterMap.VIRTUAL_KEYBOARD

    private fun press(name: String, up: Boolean, repeat: Int, held: MutableSet<String>) {
        val root = front() ?: return
        if (name == "back") {
            if (up || repeat > 0) return
            if (keyboardUp(root)) return hideKeyboard()
            // Android no longer makes a Back of a key press handed to a window; this is what it asks instead. Not when
            // nothing here would take it: that leaves Watchly, and a phone can't open it again.
            root.findViewTreeOnBackPressedDispatcherOwner()?.onBackPressedDispatcher?.takeIf { it.hasEnabledCallbacks() }?.onBackPressed()
            return
        }
        val code = KEYS[name] ?: return
        // An up with no down before it is somebody else's: the page changed under the finger, or it was let go already.
        if (up) { if (!held.remove(name)) return } else held += name
        val now = SystemClock.uptimeMillis()
        // As the TV's own remote: a text box takes a keyboard's arrows to move its cursor, and never let go of the focus.
        val event = KeyEvent(now, now, if (up) KeyEvent.ACTION_UP else KeyEvent.ACTION_DOWN, code, if (up) 0 else repeat, 0, remoteId(), 0, 0, InputDevice.SOURCE_DPAD)
        // With the focus nowhere, Android's own handling of a real arrow gives it to the page; one handed over skips that.
        if (!root.dispatchKeyEvent(event) && !up && root.findFocus() == null) root.requestFocus()
    }
}

/** The digits a phone is asked for, over whatever is on; nothing here to press, so the remote stays where it was. */
@Composable
internal fun RemoteCode() {
    val ask = RemoteHost.asking.collectAsState().value ?: return
    Box(Modifier.fillMaxSize().padding(top = 40.dp), contentAlignment = Alignment.TopCenter) {
        Column(Modifier.clip(RoundedCornerShape(20.dp)).background(Color(0xF2141416)).padding(horizontal = 40.dp, vertical = 22.dp), horizontalAlignment = Alignment.CenterHorizontally) {
            Text("Type this code on ${ask.name}", style = Type.label.copy(color = Ink.muted))
            Text(ask.code, Modifier.padding(top = 8.dp), style = Type.display.copy(fontSize = 52.sp, letterSpacing = 14.sp, color = Color.White))
        }
    }
}

/** Settings' Phone remote: the phones that have been paired, and the code that pairs another. */
@Composable
internal fun RemotePage() {
    val phones by RemoteHost.phones.collectAsState()
    var open by remember { mutableStateOf(false) }
    var note by remember { mutableStateOf<String?>(null) }
    Section("Phone remote", "Use Watchly on your phone as the remote for this TV, and its keyboard to type and search. Works while Watchly is open on the TV, with both on the same Wi-Fi.") {
        Column {
            Text("In Watchly on your phone, go to Settings → TV remote and choose this TV. Or scan a code:", Modifier.padding(bottom = 14.dp).widthIn(max = 720.dp), style = Type.body)
            TvButton(if (open) "Cancel" else "Add a phone", { open = !open; note = null }, icon = if (open) L.drawable.lucide_ic_x else L.drawable.lucide_ic_smartphone, primary = !open)
            androidx.activity.compose.BackHandler(open) { open = false }
            if (open) {
                var address by remember { mutableStateOf<String?>(null) }
                var tried by remember { mutableStateOf(false) }
                DisposableEffect(Unit) {
                    address = RemoteHost.offer { name ->
                        note = "$name is a remote for this TV now."
                        open = false
                    }
                    tried = true
                    onDispose { RemoteHost.withdraw() }
                }
                Row(Modifier.padding(top = 14.dp), verticalAlignment = Alignment.CenterVertically) {
                    address?.let { Qr(it, 168.dp) }
                    Spacer(Modifier.width(22.dp))
                    Text(
                        when {
                            address != null -> "Scan with your phone's camera and tap \"Open Watchly on this phone\" on the page that opens. Your phone needs to be on the same Wi-Fi as the TV."
                            tried -> "The TV isn't on a network a phone can reach."
                            else -> "Opening…"
                        },
                        Modifier.widthIn(max = 520.dp),
                        style = Type.meta.copy(color = Ink.muted),
                    )
                }
            }
            note?.let { Text(it, Modifier.padding(top = 10.dp), style = Type.meta.copy(color = Ink.muted)) }
            phones.forEach { p ->
                Row(Modifier.padding(top = 16.dp), verticalAlignment = Alignment.CenterVertically) {
                    com.torrentviewer.core.Lc(L.drawable.lucide_ic_smartphone, tint = Ink.muted, size = 20.dp)
                    Text(p.name, Modifier.padding(horizontal = 14.dp).widthIn(max = 420.dp), style = Type.label, maxLines = 1)
                    TvButton("Remove", { RemoteHost.forget(p) })
                }
            }
        }
    }
}
