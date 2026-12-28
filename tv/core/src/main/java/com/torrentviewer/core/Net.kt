package com.torrentviewer.core

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import okhttp3.Call
import okhttp3.Dns
import okhttp3.EventListener
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Protocol
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import java.io.IOException
import java.net.Inet4Address
import java.net.Inet6Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Proxy
import java.net.URLEncoder
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean

/** Work that outlives a screen. */
val AppScope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)

/**
 * [body] is what the service said back — an OAuth error is in there, not in the status.
 * [retryAfterMs] is how long it asked to be left alone, with a 429 that says.
 */
class HttpException(val code: Int, message: String, val body: String = "", val retryAfterMs: Long = 0) : IOException(message)

const val USER_AGENT = "WatchlyTV/2"

/**
 * Who is asking, as Wikimedia's User-Agent policy wants it for Wikipedia and its pictures: a name, a
 * version, and where to find the people behind it. A bare name is the kind it throttles first.
 * Only sent there: every other service has been answering the plain one.
 */
const val WIKI_AGENT = "Watchly/2 (https://github.com/sammyZi/Watchly)"

fun enc(s: String): String = URLEncoder.encode(s, "UTF-8").replace("+", "%20")

/**
 * IPv6 where it works, and IPv4 alone for a while once it doesn't. Many networks hand out IPv6 addresses that go
 * nowhere, or are slow to answer: OkHttp starts on IPv4 too after 250ms (RFC 8305), but learns nothing from it, so
 * every new connection — eight at once for a page of artwork — paid for it again.
 */
internal class Routes(private val system: Dns = Dns.SYSTEM, private val now: () -> Long = System::nanoTime) : EventListener(), Dns {
    /** When IPv6 last failed; null, not lately. */
    @Volatile private var failedAt: Long? = null

    override fun lookup(hostname: String): List<InetAddress> {
        val all = system.lookup(hostname)
        val failed = failedAt ?: return all
        if (now() - failed > IPV4_ONLY_NS) {
            failedAt = null
            return all
        }
        return all.filter { it is Inet4Address }.ifEmpty { all }
    }

    /** Also how a connection beaten to it by the other kind ends. IPv4 failing too gives IPv6 its chance back: a network of it alone. */
    override fun connectFailed(call: Call, inetSocketAddress: InetSocketAddress, proxy: Proxy, protocol: Protocol?, ioe: IOException) {
        // A picture scrolled off before it connected says nothing of the network.
        if (!call.isCanceled()) failed(inetSocketAddress.address)
    }

    fun failed(address: InetAddress?) {
        failedAt = if (address is Inet6Address) now() else null
    }

    companion object {
        /** Calibration knob: a new network is given its IPv6 back this long after the old one's failed. */
        const val IPV4_ONLY_NS = 10L * 60 * 1_000_000_000
    }
}

/**
 * HTTP with a timeout and the connectivity bookkeeping. Only a request that never
 * got a status counts as offline — a 404 means the network is fine and the service is not.
 */
object Net {
    private val routes = Routes()

    /**
     * Every request's client, the pictures' too: connections are kept and shared. HttpURLConnection made a new one
     * each time, and sat out the whole timeout on an IPv6 address that didn't answer before trying the next.
     */
    val client: OkHttpClient by lazy { OkHttpClient.Builder().dns(routes).eventListener(routes).addInterceptor(Spare()).build() }

    private const val PROBE = "https://v3-cinemeta.strem.io/manifest.json"
    private val _online = MutableStateFlow(true)
    val online: StateFlow<Boolean> = _online
    private val probing = AtomicBoolean(false)

    /** A service that says "too many requests" is asked again this many times, after a wait. */
    private const val BUSY_RETRIES = 2
    private const val BUSY_WAIT_MS = 800L
    private const val BUSY_WAIT_MAX_MS = 5_000L

    suspend fun get(url: String, timeoutMs: Int = 15_000, quiet: Boolean = false, headers: Map<String, String> = emptyMap()): String =
        request(url, "GET", null, timeoutMs, quiet, headers = headers)

    suspend fun postJson(url: String, body: String, timeoutMs: Int = 15_000, quiet: Boolean = false, headers: Map<String, String> = emptyMap()): String =
        request(url, "POST", body, timeoutMs, quiet, headers = headers)

    suspend fun postForm(url: String, fields: Map<String, String>, timeoutMs: Int = 15_000): String =
        request(url, "POST", fields.entries.joinToString("&") { (k, v) -> "${enc(k)}=${enc(v)}" }, timeoutMs, false, "application/x-www-form-urlencoded")

    /** multipart/form-data, text fields only — what TorBox's create endpoints take. */
    suspend fun postMultipart(url: String, fields: Map<String, String>, timeoutMs: Int = 15_000, quiet: Boolean = false, headers: Map<String, String> = emptyMap()): String {
        val boundary = "watchly${System.nanoTime()}"
        val body = buildString {
            fields.forEach { (k, v) -> append("--$boundary\r\nContent-Disposition: form-data; name=\"$k\"\r\n\r\n$v\r\n") }
            append("--$boundary--\r\n")
        }
        return request(url, "POST", body, timeoutMs, quiet, "multipart/form-data; boundary=$boundary", headers)
    }

    /**
     * A 429 used to be a failure like any other: the shelf, cast list or suggestion that drew it stayed
     * empty until the app was restarted. Now it waits as long as the service asks (a few seconds at
     * most) and asks again, twice.
     */
    private suspend fun request(
        url: String, method: String, body: String?, timeoutMs: Int, quiet: Boolean,
        type: String = "application/json", headers: Map<String, String> = emptyMap(),
    ): String {
        var tries = 0
        while (true) {
            try {
                return once(url, method, body, timeoutMs, quiet, type, headers)
            } catch (e: HttpException) {
                // Asked for longer than we'd wait: asking again sooner only lengthens the ban (Nuvio's
                // sign-in says ten minutes, and each retry was another try against it).
                if (e.code != 429 || tries >= BUSY_RETRIES || e.retryAfterMs > BUSY_WAIT_MAX_MS) throw e
                tries++
                delay(e.retryAfterMs.coerceIn(BUSY_WAIT_MS * tries, BUSY_WAIT_MAX_MS))
            }
        }
    }

    private suspend fun once(
        url: String, method: String, body: String?, timeoutMs: Int, quiet: Boolean,
        type: String, headers: Map<String, String>,
    ): String =
        withContext(Dispatchers.IO) {
            // A bad link or header is that request's failure, as before, not the app's: OkHttp throws another kind.
            val request = try {
                Request.Builder().url(url)
                    .header("User-Agent", USER_AGENT)
                    .header("Accept", "application/json, text/xml, */*")
                    .apply { headers.forEach { (k, v) -> header(k, v) } }
                    .method(method, body?.toByteArray()?.toRequestBody(type.toMediaType()))
                    .build()
            } catch (e: IllegalArgumentException) {
                throw IOException("Not a link that can be asked", e)
            }
            val answer = try {
                client.newBuilder()
                    .connectTimeout(timeoutMs.toLong(), TimeUnit.MILLISECONDS)
                    .readTimeout(timeoutMs.toLong(), TimeUnit.MILLISECONDS)
                    .build().newCall(request).execute()
            } catch (e: IOException) {
                if (!quiet) lost()
                throw e
            }
            answer.use {
                _online.value = true
                if (!it.isSuccessful) {
                    val said = runCatching { it.body.string() }.getOrDefault("")
                    // Seconds; the other form, a date, is rare enough to take the default wait.
                    val wait = it.header("Retry-After")?.trim()?.toLongOrNull()?.times(1000) ?: 0L
                    // The site alone: an addon's address can hold the viewer's key, and this is shown and logged.
                    throw HttpException(it.code, "${it.request.url.host} returned ${it.code}", said, wait)
                }
                it.body.string()
            }
        }

    /** Poll until something answers, then flip back. One loop at a time. */
    private fun lost() {
        _online.value = false
        if (!probing.compareAndSet(false, true)) return
        CoroutineScope(Dispatchers.IO).launch {
            var wait = 2000L
            while (true) {
                delay(wait)
                if (runCatching { request(PROBE, "HEAD", null, 8000, true) }.isSuccess) break
                wait = minOf(wait * 2, 30_000)
            }
            probing.set(false)
            _online.value = true
        }
    }
}
