package com.torrentviewer.core

import android.util.Log
import com.dokar.quickjs.binding.asyncFunction
import com.dokar.quickjs.binding.define
import com.dokar.quickjs.binding.function
import com.dokar.quickjs.quickJs
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.asCoroutineDispatcher
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.runInterruptible
import kotlinx.coroutines.withContext
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.MediaType.Companion.toMediaTypeOrNull
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okio.ByteString.Companion.decodeBase64
import okio.ByteString.Companion.toByteString
import org.json.JSONArray
import org.json.JSONObject
import org.jsoup.Jsoup
import org.jsoup.nodes.Document
import org.jsoup.nodes.Element
import java.io.IOException
import java.net.Inet6Address
import java.net.InetAddress
import java.net.NetworkInterface
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit

/** The viewer's own network, or this phone: not a plugin's to reach. */
internal fun isHomeAddress(a: InetAddress): Boolean {
    if (a.isLoopbackAddress || a.isSiteLocalAddress || a.isLinkLocalAddress || a.isAnyLocalAddress || a.isMulticastAddress) return true
    val b = a.address.map { it.toInt() and 0xff }
    // 100.64.0.0/10: a provider's own network, or a VPN's.
    if (b.size == 4) return b[0] == 0 || (b[0] == 100 && b[1] in 64..127)
    // An IPv4 address inside an IPv6 one: NAT64's and 6to4's.
    fun inside(at: Int) = isHomeAddress(InetAddress.getByAddress(a.address.copyOfRange(at, at + 4)))
    if (b[0] and 0xfe == 0xfc) return true
    if (b.take(4) == listOf(0, 0x64, 0xff, 0x9b)) return inside(12)
    if (b[0] == 0x20 && b[1] == 0x02) return inside(2)
    // What shares this device's own network has a public address too.
    return runCatching { NetworkInterface.getNetworkInterfaces().toList() }.getOrDefault(emptyList())
        .any { n -> n.inetAddresses.toList().any { it is Inet6Address && !it.isLinkLocalAddress && it.address.take(8) == a.address.take(8) } }
}

/** A link to the home network by its own host. ponytail: a name or a redirect that leads there is the player's to follow, as any addon's is. */
internal fun isHomeLink(url: String): Boolean {
    val host = url.toHttpUrlOrNull()?.host ?: return false
    return host == "localhost" || host.endsWith(".localhost") || host.endsWith(".local") ||
        // An address as it is, which getByName reads without asking a name server.
        ((':' in host || host.all { it.isDigit() || it == '.' }) && runCatching { isHomeAddress(InetAddress.getByName(host)) }.getOrDefault(true))
}

/**
 * Runs one Nuvio plugin: somebody's JavaScript, alone in a QuickJS of its own that is thrown away after. It has the
 * language, and what resources/plugins/world.js adds through the functions here: the web, HTML parsing and a console.
 * No files, nothing of the app's, and no address on the home network.
 *
 * After NuvioMobile's and NuvioTV's plugin runtimes (https://github.com/NuvioMedia, GPL-3.0), which plugins are written for.
 */
internal object PluginRuntime {
    private const val TAG = "plugins"
    private const val MEMORY = 128L * 1024 * 1024
    private const val BODY_MAX = 2L * 1024 * 1024
    private const val DOCS_MAX = 8
    private const val BROWSER = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36"

    // Four at once, below the screen's own work.
    // ponytail: a plugin stuck in an endless loop keeps its thread until the app closes; an interrupt handler if one does.
    private val threads = Executors.newFixedThreadPool(4) { job ->
        Thread({ runCatching { android.os.Process.setThreadPriority(android.os.Process.THREAD_PRIORITY_BACKGROUND) }; job.run() }, "plugin").apply { isDaemon = true }
    }.asCoroutineDispatcher()

    private val client: OkHttpClient by lazy {
        Net.client.newBuilder().connectTimeout(15, TimeUnit.SECONDS).readTimeout(20, TimeUnit.SECONDS)
            // What a plugin asks, and with whose key, is no business of our server's.
            .apply { interceptors().removeAll { it is Spare } }
            // At the connection, so a name or a redirect that leads home is stopped too.
            .addNetworkInterceptor { chain ->
                val to = chain.connection()?.route()?.socketAddress?.address
                if (to == null || isHomeAddress(to)) throw IOException("Not an address a plugin may ask")
                chain.proceed(chain.request())
            }.build()
    }

    private fun resource(name: String) = PluginRuntime::class.java.getResourceAsStream("/plugins/$name")!!.use { it.readBytes().decodeToString() }
    private val world by lazy { resource("world.js") }
    private val crypto by lazy { resource("crypto-js.js") }

    /** What [code]'s getStreams answers, as it is; throws what it threw. Its caller sets how long it may take. */
    suspend fun streams(name: String, code: String, tmdb: Int, series: Boolean, ep: Ep?): JSONArray {
        val answer = CompletableDeferred<String>()
        // Not this coroutine's child: a script that never lets go must not hold up the search that asked.
        val job = CoroutineScope(threads).launch {
            try {
                run(name, code, JSONArray(listOf(tmdb.toString(), if (series) "tv" else "movie", ep?.season, ep?.episode)), answer)
                answer.completeExceptionally(IOException("$name gave no answer"))
            } catch (e: Throwable) {
                answer.completeExceptionally(e)
            }
        }
        // Its timers and slower requests may still be going when it has answered.
        return try { JSONArray(answer.await()) } finally { job.cancel() }
    }

    private suspend fun run(name: String, code: String, args: JSONArray, answer: CompletableDeferred<String>) = quickJs(threads.limitedParallelism(1)) {
        memoryLimit = MEMORY
        define("console") {
            for (level in listOf("log", "info", "debug", "warn", "error")) function(level) { said ->
                Log.d(TAG, "$name: ${said.joinToString(" ").take(500)}")
                null
            }
        }
        function("__answer") { a -> answer.complete(a.text(0)); null }
        function("__fail") { a -> answer.completeExceptionally(IOException(a.text(0))); null }
        asyncFunction("__plugin_sleep") { a: Array<Any?> -> delay((a.getOrNull(0) as? Number)?.toLong()?.coerceIn(0, 60_000) ?: 0); null }
        asyncFunction("__native_fetch") { a: Array<Any?> -> fetch(a.text(0), a.text(1), a.text(2), a.text(3), a.text(4), a.getOrNull(5) != false) }
        function("__parse_url") { a -> parseUrl(a.text(0)) }
        function("__crypto_utf8_to_hex") { a -> a.text(0).toByteArray().joinToString("") { "%02x".format(it) } }
        function("__crypto_hex_to_utf8") { a -> a.text(0).chunked(2).map { it.toInt(16).toByte() }.toByteArray().decodeToString() }
        val html = Html()
        function("__cheerio_load") { a -> html.load(a.text(0)) }
        function("__cheerio_select") { a -> html.select(a.text(0), html.docs[a.text(0)], a.text(1)) }
        function("__cheerio_find") { a -> html.select(a.text(0), html.found[a.text(1)], a.text(2)) }
        function("__cheerio_text") { a -> a.text(1).split(',').mapNotNull { html.found[it]?.text() }.joinToString(" ") }
        function("__cheerio_html") { a -> (if (a.text(1).isEmpty()) html.docs[a.text(0)] else html.found[a.text(1)])?.html().orEmpty() }
        function("__cheerio_inner_html") { a -> html.found[a.text(1)]?.html().orEmpty() }
        function("__cheerio_attr") { a -> html.found[a.text(1)]?.attr(a.text(2))?.ifEmpty { null } ?: "__UNDEFINED__" }
        function("__cheerio_next") { a -> html.beside(a.text(0), html.found[a.text(1)]?.nextElementSibling()) }
        function("__cheerio_prev") { a -> html.beside(a.text(0), html.found[a.text(1)]?.previousElementSibling()) }

        evaluate<Any?>("var global = globalThis, window = globalThis, self = globalThis; var SCRAPER_ID = ${JSONObject.quote(name)}, SCRAPER_SETTINGS = {};")
        evaluate<Any?>(world)
        // Large, and most plugins do without it.
        if ("crypto" in code || "CryptoJS" in code) evaluate<Any?>(crypto)
        evaluate<Any?>("var module = { exports: {} }; var exports = module.exports;\n(function() {\n$code\n})();")
        evaluate<Any?>(
            """
            (async function() {
                try {
                    var getStreams = module.exports.getStreams || globalThis.getStreams;
                    if (!getStreams) throw new Error('No getStreams in this plugin');
                    var args = $args.map(function(a) { return a === null ? undefined : a; });
                    __answer(JSON.stringify((await getStreams.apply(null, args)) || []));
                } catch (e) { __fail(String(e && e.message || e)); }
            })();
            """,
        )
    }

    private fun Array<Any?>.text(i: Int) = getOrNull(i)?.toString().orEmpty()

    private suspend fun fetch(url: String, method: String, headers: String, kind: String, body: String, follow: Boolean): String = try {
        withContext(Dispatchers.IO) {
            val given = JSONObject(headers)
            val sent = given.keys().asSequence().associateWith { given.optString(it) }
                // OkHttp unpacks only what it asked to have packed.
                .filterKeys { !it.equals("Accept-Encoding", ignoreCase = true) }
            fun header(name: String) = sent.entries.firstOrNull { it.key.equals(name, ignoreCase = true) }?.value
            val bytes = when (kind) { "base64" -> body.decodeBase64()?.toByteArray(); "text" -> body.toByteArray(); else -> null }
            val verb = method.uppercase()
            val needsBody = verb in setOf("POST", "PUT", "PATCH")
            val request = Request.Builder().url(url).apply {
                sent.forEach { (k, v) -> header(k, v) }
                if (header("User-Agent") == null) header("User-Agent", BROWSER)
            }.method(
                verb,
                if (needsBody || bytes != null && verb == "DELETE") (bytes ?: ByteArray(0)).toRequestBody((header("Content-Type") ?: "application/x-www-form-urlencoded").toMediaTypeOrNull()) else null,
            ).build()
            val call = (if (follow) client else client.newBuilder().followRedirects(false).followSslRedirects(false).build()).newCall(request)
            // Stopped with the plugin, not left to its timeout.
            runInterruptible {
                call.execute().use { r ->
                    val got = r.body.source().apply { request(BODY_MAX) }.buffer.let { it.readByteArray(minOf(it.size, BODY_MAX)) }
                    JSONObject().put("ok", r.isSuccessful).put("status", r.code).put("statusText", r.message).put("url", r.request.url.toString())
                        .put("body", String(got, r.body.contentType()?.charset() ?: Charsets.UTF_8)).put("bodyBase64", got.toByteString().base64())
                        .put("headers", JSONObject().also { o -> r.headers.names().forEach { n -> o.put(n.lowercase(), r.headers.values(n).joinToString(", ")) } })
                        .toString()
                }
            }
        }
    } catch (e: Exception) {
        if (e is kotlinx.coroutines.CancellationException) throw e
        JSONObject().put("ok", false).put("status", 0).put("statusText", e.message ?: "Fetch failed").put("url", url).put("body", "").put("bodyBase64", "").put("headers", JSONObject()).toString()
    }

    private fun parseUrl(s: String): String {
        val u = runCatching { java.net.URL(s) }.getOrNull()
        val port = u?.port?.takeIf { it > 0 }?.toString().orEmpty()
        return JSONObject().put("protocol", u?.let { "${it.protocol}:" }.orEmpty())
            .put("host", u?.host.orEmpty() + if (port.isEmpty()) "" else ":$port").put("hostname", u?.host.orEmpty()).put("port", port)
            .put("pathname", u?.path?.ifEmpty { null } ?: "/").put("search", u?.query?.let { "?$it" }.orEmpty()).put("hash", u?.ref?.let { "#$it" }.orEmpty())
            .toString()
    }

    /** The pages a plugin has open, and the elements it has picked out of them, by the ids its cheerio knows them by. */
    private class Html {
        val docs = LinkedHashMap<String, Document>()
        val found = HashMap<String, Element>()
        private var next = 0

        fun load(html: String): String {
            val id = "d${next++}"
            docs[id] = Jsoup.parse(html)
            if (docs.size > DOCS_MAX) docs.keys.first().let { old -> docs.remove(old); found.keys.removeAll { it.startsWith("$old:") } }
            return id
        }

        private fun keep(doc: String, e: Element) = "$doc:${next++}".also { found[it] = e }

        fun select(doc: String, from: Element?, selector: String): String = JSONArray(
            // cheerio's :contains("x") is jsoup's :contains(x).
            runCatching { from?.select(CONTAINS.replace(selector, ":contains($1)")).orEmpty() }.getOrDefault(emptyList()).map { keep(doc, it) },
        ).toString()

        fun beside(doc: String, e: Element?) = e?.let { keep(doc, it) } ?: "__NONE__"
    }

    private val CONTAINS = Regex(""":contains\(["']([^"']+)["']\)""")
}
