package com.torrentviewer.tv

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.runBlocking
import java.io.InputStream
import java.net.Inet4Address
import java.net.InetAddress
import java.net.NetworkInterface
import java.net.ServerSocket
import java.net.Socket
import java.net.URLDecoder
import java.security.SecureRandom
import kotlin.concurrent.thread

/**
 * A key or link pasted on a phone instead of typed with a remote. While open, the TV serves one small
 * page on the home network at an address holding a one-time code — the QR beside the field — and the
 * page posts the text straight back. Nothing goes through the internet; a wrong code gets nothing.
 * [what] names it ("TorBox key", "addon link"); [onKey] runs on the main thread and its answer is what
 * the phone shows, over the form again for another. Whoever opened it closes it.
 * With [fromApp], the page leads with that button: a watchly:// link that opens the phone app, which
 * posts what it has (its addons) to this same address.
 * ponytail: plain HTTP on the home network, as any TV's own pairing page is; TLS would need a
 * certificate the phone trusts.
 */
class KeyDrop(
    private val what: String,
    private val fromApp: String? = null,
    private val everything: Boolean = false,
    /** What the phone app is asked to send instead of its addons ("anilist"): its link says so. */
    private val asks: String? = null,
    /**
     * A sign-in instead of a key: the page asks for an email and a password (a real password box, so the phone's
     * password manager can fill it) and hands both here. The password is never written back into the page.
     */
    private val onLogin: (suspend (email: String, password: String) -> String)? = null,
    /** The same for the viewer's own media server: its address too, and a username rather than an email. */
    private val onServer: (suspend (address: String, user: String, password: String) -> String)? = null,
    private val onKey: suspend (String) -> String = { "" },
) {
    private val token = ByteArray(12).also(SecureRandom()::nextBytes).joinToString("") { "%02x".format(it) }
    @Volatile private var server: ServerSocket? = null
    @Volatile private var address = ""

    /** Opens it; the address for the QR, or null when the TV has no network. */
    fun open(): String? {
        val ip = lanAddress() ?: return null
        val socket = runCatching { ServerSocket(0, 4, InetAddress.getByName(ip)) }.getOrNull() ?: return null
        server = socket
        thread(name = "key-drop") {
            while (!socket.isClosed) {
                val client = try { socket.accept() } catch (e: Exception) { break }
                runCatching { client.use(::answer) }
            }
        }
        address = "http://$ip:${socket.localPort}/$token"
        return address
    }

    fun close() {
        runCatching { server?.close() }
    }

    private fun answer(client: Socket) {
        client.soTimeout = 15_000
        val input = client.getInputStream()
        val head = readHead(input) ?: return
        val lines = head.split("\r\n")
        val parts = lines.first().split(" ")
        if (parts.size < 2) return
        val (method, path) = parts
        val length = lines.firstNotNullOfOrNull { l -> l.takeIf { it.startsWith("content-length:", ignoreCase = true) }?.substringAfter(':')?.trim()?.toIntOrNull() } ?: 0
        val out = client.getOutputStream()
        fun reply(status: String, html: String) {
            val body = html.toByteArray()
            out.write("HTTP/1.1 $status\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: ${body.size}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n".toByteArray())
            out.write(body)
            out.flush()
        }
        // This TV's own backup, to keep on the phone: the file its Settings and the other apps' put back.
        if (everything && method == "GET" && path == "/$token/backup") {
            val body = runBlocking(Dispatchers.Main) { com.torrentviewer.core.Backup.export() }.toByteArray()
            out.write("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Disposition: attachment; filename=\"watchly-tv-backup.json\"\r\nContent-Length: ${body.size}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n".toByteArray())
            out.write(body)
            return out.flush()
        }
        if (path.substringBefore('?') != "/$token") return reply("404 Not Found", page("Nothing here", "<p>This link isn't open on the TV any more. Scan the code on the TV again.</p>"))
        when (method) {
            "GET" -> reply("200 OK", form(null))
            "POST" -> {
                // Room for an addon link carrying its whole config (kilobytes), or the phone's whole library.
                val body = String(readBody(input, minOf(length, if (everything) 8 shl 20 else 65_536)))
                fun field(name: String) = body.split('&').firstOrNull { it.startsWith("$name=") }?.substringAfter('=')
                    ?.let { runCatching { URLDecoder.decode(it, "UTF-8") }.getOrNull() }.orEmpty()
                onServer?.let { login ->
                    val address = field("address").trim()
                    val user = field("email").trim()
                    val said = runCatching { runBlocking(Dispatchers.Main) { login(address, user, field("password")) } }.getOrElse { it.message ?: "That didn't work." }
                    return reply("200 OK", form(said, user, address))
                }
                onLogin?.let { login ->
                    val email = field("email").trim()
                    val password = field("password")
                    if ('@' !in email || password.isEmpty()) return reply("200 OK", form("Enter your email and password.", email))
                    val said = runCatching { runBlocking(Dispatchers.Main) { login(email, password) } }.getOrElse { it.message ?: "That didn't work." }
                    return reply("200 OK", form(said, email))
                }
                val key = field("key").trim()
                if (key.isEmpty()) return reply("200 OK", form("Paste it first."))
                // This thread waits while the TV checks it — an addon's manifest is fetched — so the phone hears how it went.
                val said = runCatching { runBlocking(Dispatchers.Main) { onKey(key) } }.getOrElse { it.message ?: "That didn't work." }
                reply("200 OK", form(said))
            }
            else -> reply("405 Method Not Allowed", page("Not that", "<p>Open the page from the QR code on the TV.</p>"))
        }
    }

    private fun form(note: String?, email: String = "", server: String = "") = if (onLogin != null || onServer != null) page(
        what.replaceFirstChar { it.uppercase() },
        (note?.let { "<p class=note>${escape(it)}</p>" } ?: "") +
            """<form method=post action="/$token"><label for=e>Sign in here and the TV signs in. It goes from this phone to the TV, and from the TV only to the service.</label>""" +
            // ponytail: plain HTTP on the LAN, so it says so; encrypting the form with a key in the QR's fragment is the upgrade.
            "<p><small>This page talks to the TV over your home Wi-Fi without encryption. Use it on your own network, not on public or shared Wi-Fi.</small></p>" +
            (if (onServer == null) "" else """<input name=address autocomplete=off autocapitalize=off spellcheck=false placeholder="Server address" value="${escape(server).replace("\"", "&quot;")}" style="margin-bottom:10px">""") +
            """<input id=e name=email ${if (onServer == null) "type=email placeholder=Email" else "placeholder=Username"} autocomplete=username autocapitalize=off spellcheck=false value="${escape(email).replace("\"", "&quot;")}" autofocus>""" +
            """<input id=p name=password type=password autocomplete=current-password placeholder=Password style="margin-top:10px"><button>Sign in</button></form>""",
    ) else page(
        what.replaceFirstChar { it.uppercase() },
        (note?.let { "<p class=note>${escape(it)}</p>" } ?: "") +
            (fromApp?.let {
                """<a class=app href="watchly://tv-addons?to=${java.net.URLEncoder.encode(address, "UTF-8")}${if (everything) "&all=1" else ""}${asks?.let { a -> "&what=$a" }.orEmpty()}">$it</a>""" +
                    "<p><small>Opens Watchly on this phone, which asks before it sends anything.</small></p>"
            } ?: "") +
            """<form method=post action="/$token"><label for=k>${if (fromApp != null) "Or paste" else "Paste"} your $what, then Save. It goes straight to the TV.</label>""" +
            """<input id=k name=key autocomplete=off autocapitalize=off spellcheck=false autofocus><button>Save</button></form>""" +
            if (!everything) "" else
                """<label for=f>Or put back a backup file. It replaces what this profile has on the TV.</label><input id=f type=file onchange="this.files[0].text().then(function(t){k.value=t;k.form.submit()})">""" +
                    """<a class=app href="/$token/backup">Save a backup of this TV to this phone</a>""",
    )

    private fun page(title: String, body: String) = """<!doctype html><html><head><meta charset=utf-8>
<meta name=viewport content="width=device-width,initial-scale=1"><title>Watchly TV · $title</title><style>
body{margin:0;padding:28px 20px;background:#0b0b0d;color:#f2f2f2;font:16px/1.45 system-ui,sans-serif}
h1{font-size:22px;margin:0 0 6px}small{color:#8a8a90}label{display:block;margin:18px 0 10px;color:#c9c9cf}
input{box-sizing:border-box;width:100%;padding:14px;border-radius:10px;border:1px solid #333;background:#16161a;color:#fff;font:15px ui-monospace,monospace}
button{margin-top:14px;width:100%;padding:14px;border:0;border-radius:10px;background:#e50914;color:#fff;font-size:16px;font-weight:600}
.note{padding:12px 14px;border-radius:10px;background:#1c1c22;color:#f2f2f2}
.app{display:block;margin-top:18px;padding:14px;border-radius:10px;background:#e50914;color:#fff;font-weight:600;text-align:center;text-decoration:none}</style></head><body><small>Watchly TV</small><h1>$title</h1>$body</body></html>"""

    private fun escape(s: String) = s.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")

    /** The request line and headers, up to the blank line; null past 16 KB or a closed socket. */
    private fun readHead(input: InputStream): String? {
        val bytes = StringBuilder()
        while (bytes.length < 16_384) {
            val b = input.read()
            if (b < 0) return null
            bytes.append(b.toChar())
            if (bytes.endsWith("\r\n\r\n")) return bytes.toString()
        }
        return null
    }

    private fun readBody(input: InputStream, length: Int): ByteArray {
        val buf = ByteArray(length)
        var at = 0
        while (at < length) {
            val n = input.read(buf, at, length - at)
            if (n < 0) break
            at += n
        }
        return buf.copyOf(at)
    }
}

/** This TV's address on the home network; null without one. */
internal fun lanAddress(): String? = runCatching {
    NetworkInterface.getNetworkInterfaces().toList()
        .filter { it.isUp && !it.isLoopback }
        .flatMap { it.inetAddresses.toList() }
        .firstOrNull { it is Inet4Address && it.isSiteLocalAddress }
        ?.hostAddress
}.getOrNull()
