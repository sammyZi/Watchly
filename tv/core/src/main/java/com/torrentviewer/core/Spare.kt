package com.torrentviewer.core

import java.io.IOException
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.TimeUnit
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.Interceptor
import okhttp3.Request
import okhttp3.Response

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
 * With no copy to be had, everything is as it would be without this.
 */
internal class Spare(private val server: () -> String = { Party.server }, private val now: () -> Long = System::currentTimeMillis) : Interceptor {
    /** Until when each host is out of reach from here. */
    private val refusing = ConcurrentHashMap<String, Long>()
    /** Until when the copy is not looked in first: it did not answer, or the day's requests are used up. */
    @Volatile private var away = 0L

    override fun intercept(chain: Interceptor.Chain): Response {
        val asked = chain.request()
        val copy = copyOf(asked) ?: return chain.proceed(asked)
        val host = asked.url.host
        val refused = now() < (refusing[host] ?: 0L)
        // What is typed into Search is never kept, so there is nothing to look for.
        if (refused || now() >= away && host !in PICTURES && "search=" !in asked.url.encodedPath) {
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
        if (refused || answer != null && answer.code !in REFUSALS) return answer ?: throw failure!!
        // Read before it is let go: the caller may still get it.
        val refusal = answer?.let { it.newBuilder().body(it.peekBody(MAX_REFUSAL)).build().also { _ -> it.close() } }
        val kept = fromCopy(chain, copy, wait = true) ?: return refusal ?: throw failure!!
        refusing[host] = now() + WHILE_MS
        return kept
    }

    /**
     * The copy's answer, a title or picture there is none of (404) too; null when it has nothing. With [wait] it
     * fetches what it doesn't have; without, it says so and does that behind our back.
     */
    private fun fromCopy(chain: Interceptor.Chain, copy: Request, wait: Boolean): Response? {
        val request = if (wait) copy.newBuilder().header("x-watchly-wait", "1").build() else copy
        val answer = try {
            chain.withConnectTimeout(if (wait) 6_000 else LOOK_MS, TimeUnit.MILLISECONDS)
                .withReadTimeout(if (wait) 12_000 else LOOK_MS, TimeUnit.MILLISECONDS).proceed(request)
        } catch (e: IOException) {
            if (chain.call().isCanceled()) throw e
            away = now() + AWAY_MS
            return null
        }
        if (answer.header(MARK) == null) away = now() + AWAY_MS
        else if (answer.code == 200 || answer.code == 404) return answer
        answer.close()
        return null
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
        /** Calibration knobs: how long before the service itself, and the copy, are tried again. */
        const val WHILE_MS = 10 * 60_000L
        const val AWAY_MS = 60_000L
        /** A look in the copy is only worth it while it is quick. */
        private const val LOOK_MS = 2_500
        private const val DIRECT_WAIT_MS = 6_000
        private const val MAX_REFUSAL = 64 * 1024L
    }
}
