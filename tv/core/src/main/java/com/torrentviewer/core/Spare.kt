package com.torrentviewer.core

import java.io.IOException
import java.net.UnknownHostException
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.TimeUnit
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.Interceptor
import okhttp3.Request
import okhttp3.Response
import okhttp3.ResponseBody.Companion.toResponseBody
import org.json.JSONObject

/**
 * What a title's page shows, through Watchly's own server (party/cache.js) where this network won't have the service it
 * comes from. Some mobile networks, several in India, cut a connection as soon as it names TMDB: no cast, directors or
 * networks until a VPN was on. Others are refused for the many phones that share their IP address.
 *
 * Only then: the free plan's day of requests is for everyone, and with each app asking there first it would be used up
 * by a few hundred people. A host that refused is asked for there alone for [WHILE_MS], and for a day once it is found
 * cut off a second time, on this [network]; the first word from the service itself ends it.
 *
 * Nothing our server does may be felt. When it is down, slow, out of its day's requests or answering nonsense, nothing
 * at all is sent to it for a while ([failed]), the daily count included, and everything is as it would be without this.
 */
internal class Spare(
    private val server: () -> String = { Party.server },
    private val network: () -> String = { here() },
    private val load: () -> String? = { Kv.cached(KEPT) },
    private val save: (String) -> Unit = { Kv.cache(KEPT, it) },
    private val now: () -> Long = System::currentTimeMillis,
) : Interceptor {
    /** Until when each host is out of reach, by [slot]; one whose time is up stays until the service answers. */
    private val refusing by lazy {
        ConcurrentHashMap<String, Long>().also { all -> runCatching { JSONObject(load() ?: "{}").let { o -> o.keys().forEach { all[it] = o.getLong(it) } } } }
    }
    /** Until when nothing is sent to our server, and how many times running it has failed. */
    @Volatile private var away = 0L
    private var failures = 0

    override fun intercept(chain: Interceptor.Chain): Response {
        val asked = chain.request()
        val ours = server().toHttpUrlOrNull() ?: return chain.proceed(asked)
        if (asked.url.host == ours.host) return toOurs(chain, asked)
        val copy = copyOf(asked) ?: return chain.proceed(asked)
        val host = asked.url.host
        // Which network this is, is only looked up when it matters.
        val until = if (refusing.isEmpty()) null else refusing[slot(host)]
        val refused = until != null && now() < until
        if (refused) fromCopy(chain, copy)?.let { return it }

        var answer: Response? = null
        var failure: IOException? = null
        try {
            answer = chain.withConnectTimeout(minOf(chain.connectTimeoutMillis(), DIRECT_WAIT_MS), TimeUnit.MILLISECONDS).proceed(asked)
        } catch (e: IOException) {
            // Scrolled off, or the page left: nothing was refused.
            if (chain.call().isCanceled()) throw e
            failure = e
        }
        if (answer != null && answer.code !in REFUSALS) {
            if (until != null) refuse(host, null)
            return answer
        }
        if (refused || now() < away) return answer ?: throw failure!!
        // Read before it is let go: the caller may still get it.
        val refusal = answer?.let { it.newBuilder().body(it.peekBody(MAX_REFUSAL)).build().also { _ -> it.close() } }
        val kept = fromCopy(chain, copy) ?: return refusal ?: throw failure!!
        refuse(host, now() + if (until != null && failure != null) DAY_MS else WHILE_MS)
        return kept
    }

    private fun slot(host: String) = "$host ${network()}"

    /** On disk too: the next start of the app would wait for each cut-off again. */
    @Synchronized private fun refuse(host: String, until: Long?) {
        if (until == null) refusing.remove(slot(host)) else refusing[slot(host)] = until
        save(JSONObject(refusing as Map<*, *>).toString())
    }

    /**
     * Our server's answer, fetched there if it isn't kept, and a title or picture there is none of (404) too; null when
     * it has nothing. Read to its end here: one that breaks off half way is no answer either.
     */
    private fun fromCopy(chain: Interceptor.Chain, copy: Request): Response? {
        if (now() < away) return null
        try {
            chain.withConnectTimeout(5_000, TimeUnit.MILLISECONDS)
                .withReadTimeout(10_000, TimeUnit.MILLISECONDS).proceed(copy).use { answer ->
                    if (answer.header(MARK) == null) {
                        failed(allDay = dayUsedUp(answer))
                        return null
                    }
                    val type = answer.body.contentType()
                    val body = answer.body.bytes()
                    synchronized(this) { failures = 0 }
                    val good = answer.code == 200 && body.isNotEmpty() && (copy.url.pathSegments[1] in PICTURES || looksJson(body.decodeToString(0, minOf(20, body.size))))
                    return if (good || answer.code == 404) answer.newBuilder().body(body.toResponseBody(type)).build() else null
                }
        } catch (e: Exception) {
            if (e is IOException && chain.call().isCanceled()) throw e
            failed(offline = e is UnknownHostException)
            return null
        }
    }

    /** The daily count: not sent while our server is away. */
    private fun toOurs(chain: Interceptor.Chain, asked: Request): Response {
        if (now() < away) throw IOException("Our server is away")
        val answer = try {
            chain.proceed(asked)
        } catch (e: IOException) {
            if (!chain.call().isCanceled()) failed(offline = e is UnknownHostException)
            throw e
        }
        if (answer.code == 429 || answer.code >= 500) failed(allDay = dayUsedUp(answer))
        return answer
    }

    /** Cloudflare's error 1027: the free plan's requests are used up until midnight, UTC. */
    private fun dayUsedUp(answer: Response) = answer.code >= 400 && runCatching { "1027" in answer.peekBody(MAX_REFUSAL).string() }.getOrDefault(false)

    /**
     * Left alone for a minute, then five, then twenty-five, then an hour at a time; [allDay] until its day starts anew.
     * This device being [offline] says nothing about our server, and passes sooner.
     */
    @Synchronized private fun failed(allDay: Boolean = false, offline: Boolean = false) {
        val t = now()
        // The rest of a page's requests, sent before the first of them failed.
        if (t < away) return
        away = when {
            offline -> t + OFFLINE_MS
            allDay -> (t / DAY_MS + 1) * DAY_MS
            else -> t + AWAY_MS * AWAY_STEPS[minOf(failures++, AWAY_STEPS.lastIndex)]
        }
    }

    private fun copyOf(asked: Request): Request? {
        if (asked.method != "GET" || asked.url.host !in DETAILS && asked.url.host !in PICTURES) return null
        val url = "${server().trimEnd('/')}/cache/${asked.url.host}${asked.url.encodedPath}".toHttpUrlOrNull() ?: return null
        return asked.newBuilder().url(url.newBuilder().encodedQuery(asked.url.encodedQuery).build()).header("x-watchly-wait", "1").build()
    }

    companion object {
        /** The hosts cache.js knows; its list of paths is the narrower one. TMDB's first name is not here: [Tmdb] tries both. */
        private val DETAILS = setOf(
            "v3-cinemeta.strem.io", "cinemeta-catalogs.strem.io", "anime-kitsu.strem.fun", "api.tmdb.org",
            "api.tiffara.com", "api.tvmaze.com", "en.wikipedia.org",
        )
        private val PICTURES = setOf(
            "images.metahub.space", "episodes.metahub.space", "image.tmdb.org", "static.tvmaze.com",
            "upload.wikimedia.org", "thumb.wikimedia.org",
        )
        private val REFUSALS = setOf(403, 429, 451, 502, 503)
        const val MARK = "x-watchly-cache"
        const val DAY_MS = 24 * 3600_000L
        /** Calibration knobs: how long before the service itself, and our server, are tried again. */
        const val WHILE_MS = 10 * 60_000L
        const val AWAY_MS = 60_000L
        val AWAY_STEPS = listOf(1, 5, 25, 60)
        const val OFFLINE_MS = 10_000L
        private const val KEPT = "refusing"

        /**
         * This network, near enough: its kind and its name servers, which are the provider's on mobile data and the VPN's
         * on one. Its name would take the location permission. Set in [Kv.init]; never leaves the device.
         */
        @Volatile var here: () -> String = { "" }
        private const val DIRECT_WAIT_MS = 6_000
        private const val MAX_REFUSAL = 64 * 1024L
    }
}

internal fun looksJson(s: String) = s.trimStart().firstOrNull().let { it == '{' || it == '[' }
