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

/**
 * What a title's page shows, from Watchly's own copy (party/cache.js) before the service it comes from: a tenth of a
 * second against TMDB's one. What isn't kept there it says at once, and fetches for the next one, while the service
 * itself is asked here.
 *
 * And from the copy alone when this network won't have the service. Some mobile networks, several in India, cut a
 * connection as soon as it names TMDB: no cast, directors or networks until a VPN was on. Others are refused for the
 * many phones that share their IP address. Such a host is asked for through the copy only, for [WHILE_MS].
 *
 * Pictures are asked of their own host first: a page has dozens, and the free plan's day of requests is for everyone.
 *
 * Nothing our server does may be felt. When it is down, slow, out of its day's requests or answering nonsense, nothing
 * at all is sent to it for a while ([failed]), the daily count included, and everything is as it would be without this.
 */
internal class Spare(private val server: () -> String = { Party.server }, private val now: () -> Long = System::currentTimeMillis) : Interceptor {
    /** Until when each host is out of reach from here. */
    private val refusing = ConcurrentHashMap<String, Long>()
    /** Until when nothing is sent to our server, and how many times running it has failed. */
    @Volatile private var away = 0L
    private var failures = 0
    private var lookDay = 0L
    private var looks = 0

    override fun intercept(chain: Interceptor.Chain): Response {
        val asked = chain.request()
        val ours = server().toHttpUrlOrNull() ?: return chain.proceed(asked)
        if (asked.url.host == ours.host) return toOurs(chain, asked)
        val copy = copyOf(asked) ?: return chain.proceed(asked)
        val host = asked.url.host
        val refused = now() < (refusing[host] ?: 0L)
        // What is typed into Search is never kept, so there is nothing to look for.
        if (refused || host !in PICTURES && "search=" !in asked.url.encodedPath && mayLook()) {
            fromCopy(chain, copy, wait = refused)?.let { return it }
            refusing.remove(host)
        }

        var answer: Response? = null
        var failure: IOException? = null
        try {
            answer = chain.withConnectTimeout(minOf(chain.connectTimeoutMillis(), DIRECT_WAIT_MS), TimeUnit.MILLISECONDS).proceed(asked)
        } catch (e: IOException) {
            // Scrolled off, or the page left: nothing was refused.
            if (chain.call().isCanceled()) throw e
            failure = e
        }
        if (refused || now() < away || answer != null && answer.code !in REFUSALS) return answer ?: throw failure!!
        // Read before it is let go: the caller may still get it.
        val refusal = answer?.let { it.newBuilder().body(it.peekBody(MAX_REFUSAL)).build().also { _ -> it.close() } }
        val kept = fromCopy(chain, copy, wait = true) ?: return refusal ?: throw failure!!
        refusing[host] = now() + WHILE_MS
        return kept
    }

    /**
     * The copy's answer, a title or picture there is none of (404) too; null when it has nothing. With [wait] it
     * fetches what it doesn't have; without, it says so and does that behind our back. Read to its end here: one that
     * breaks off half way is no answer either, and the service is still to be asked.
     */
    private fun fromCopy(chain: Interceptor.Chain, copy: Request, wait: Boolean): Response? {
        if (now() < away) return null
        val request = if (wait) copy.newBuilder().header("x-watchly-wait", "1").build() else copy
        try {
            chain.withConnectTimeout(if (wait) 5_000 else LOOK_MS, TimeUnit.MILLISECONDS)
                .withReadTimeout(if (wait) 10_000 else LOOK_MS, TimeUnit.MILLISECONDS).proceed(request).use { answer ->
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

    /** So many looks a device each day: past them the services are asked as before, and watch parties keep their requests. */
    @Synchronized private fun mayLook(): Boolean {
        val day = now() / DAY_MS
        if (day != lookDay) {
            lookDay = day
            looks = 0
        }
        return now() >= away && looks++ < MOST_LOOKS
    }

    private fun copyOf(asked: Request): Request? {
        if (asked.method != "GET" || asked.url.host !in DETAILS && asked.url.host !in PICTURES) return null
        val url = "${server().trimEnd('/')}/cache/${asked.url.host}${asked.url.encodedPath}".toHttpUrlOrNull() ?: return null
        return asked.newBuilder().url(url.newBuilder().encodedQuery(asked.url.encodedQuery).build()).build()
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
        const val MOST_LOOKS = 400
        /** A look in the copy is only worth it while it is quick. */
        private const val LOOK_MS = 2_000
        private const val DIRECT_WAIT_MS = 6_000
        private const val MAX_REFUSAL = 64 * 1024L
    }
}

internal fun looksJson(s: String) = s.trimStart().firstOrNull().let { it == '{' || it == '[' }
