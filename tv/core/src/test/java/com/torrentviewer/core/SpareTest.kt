package com.torrentviewer.core

import java.io.IOException
import java.net.UnknownHostException
import okhttp3.Interceptor
import okhttp3.OkHttpClient
import okhttp3.Protocol
import okhttp3.Request
import okhttp3.Response
import okhttp3.ResponseBody.Companion.asResponseBody
import okhttp3.ResponseBody.Companion.toResponseBody
import okio.Buffer
import okio.ForwardingSource
import okio.buffer
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Test

class SpareTest {
    private val film = "https://api.tmdb.org/3/movie/11?language=hi&api_key=k"
    private val poster = "https://images.metahub.space/poster/medium/tt1160419/img"
    private var clock = 0L
    /** Who was asked, in order. */
    private val asked = mutableListOf<String>()
    /** What each answers: a status, or null for no answer at all. */
    private var service: Int? = 200
    private var copy: Int? = 200
    private var kept: String? = null
    private var network = "wifi"
    private var marked = true
    private var copyBody = { "[copy]".toResponseBody() }
    /** What asking our server throws. */
    private var down: Exception? = null

    private val internet = Interceptor { chain ->
        val url = chain.request().url
        val ours = url.host == "ours.example"
        asked += if (ours) "copy" else "service"
        if (ours && "cache" in url.encodedPath) assertEquals("1", chain.request().header("x-watchly-wait"))
        if (ours && "tmdb" in url.encodedPath) assertEquals("/cache/api.tmdb.org/3/movie/11?language=hi&api_key=k", "${url.encodedPath}?${url.encodedQuery}")
        if (ours) down?.let { throw it }
        val code = (if (ours) copy else service) ?: throw IOException("no answer")
        Response.Builder().request(chain.request()).protocol(Protocol.HTTP_1_1).code(code).message("")
            .apply { if (ours && marked) header(Spare.MARK, "1") }.body(if (ours) copyBody() else "service".toResponseBody()).build()
    }
    private var server = "https://ours.example/"
    private fun started() = OkHttpClient.Builder().addInterceptor(Spare({ server }, { network }, { kept }, { kept = it }) { clock }).addInterceptor(internet).build()
    private var client = started()

    private fun get(url: String = film): String {
        asked.clear()
        return client.newCall(Request.Builder().url(url).build()).execute().use { "${it.code} ${it.body.string().trim('[', ']')}" }
    }

    @Test fun ourServerIsLeftAloneWhileTheServiceAnswers() {
        repeat(3) { assertEquals("200 service", get()) }
        service = 404
        assertEquals("404 service", get())
        assertEquals(listOf("service"), asked)
        assertEquals(null, kept)
    }

    @Test fun aNetworkThatCutsTheServiceOffGoesThroughOurs() {
        service = null
        assertEquals("200 copy", get())
        assertEquals(listOf("service", "copy"), asked)
        // One trip from then on, no waiting for a cut-off each time.
        assertEquals("200 copy", get())
        assertEquals(listOf("copy"), asked)
        clock += Spare.WHILE_MS
        service = 200
        assertEquals("200 service", get())
        // Forgotten: the next time counts as the first.
        service = null
        assertEquals("200 copy", get())
        clock += Spare.WHILE_MS
        assertEquals("200 copy", get())
        assertEquals(listOf("service", "copy"), asked)
    }

    @Test fun cutOffTwiceItIsRememberedForADayOnThatNetwork() {
        service = null
        get()
        clock += Spare.WHILE_MS
        get()
        clock += Spare.DAY_MS - 1
        // The app started anew.
        client = started()
        assertEquals("200 copy", get())
        assertEquals(listOf("copy"), asked)
        network = "mobile"
        service = 200
        assertEquals("200 service", get())
        assertEquals(listOf("service"), asked)
        network = "wifi"
        clock++
        assertEquals("200 service", get())
    }

    @Test fun refusedForTooManyRequestsIsNeverMoreThanAWhile() {
        service = 429
        repeat(3) {
            assertEquals("200 copy", get())
            assertEquals(listOf("service", "copy"), asked)
            clock += Spare.WHILE_MS
        }
    }

    @Test fun withoutOurServerEverythingIsAsItWas() {
        copy = null
        service = 429
        assertEquals("429 service", get())
        // Not looked in again for a while.
        assertEquals("429 service", get())
        assertEquals(listOf("service"), asked)
        service = null
        assertThrows(IOException::class.java) { get() }
        clock += Spare.AWAY_MS + 1
        copy = 200
        assertEquals("200 copy", get())
    }

    @Test fun whateverGoesWrongWithOursTheServiceIsAskedToo() {
        val wrong = listOf<() -> Unit>(
            { down = IOException("connection reset") },
            { down = java.net.SocketTimeoutException() },
            { down = UnknownHostException() },
            { down = IllegalStateException("anything at all") },
            { marked = false },
            { copy = 500; marked = false },
            { copy = 502 },
            { copyBody = { "<h1>Sorry</h1>".toResponseBody() } },
            { copyBody = { "".toResponseBody() } },
            // Breaks off half way.
            { copyBody = { Buffer().writeUtf8("[co").let { half -> (object : ForwardingSource(half) {
                override fun read(sink: Buffer, byteCount: Long) = super.read(sink, byteCount).also { if (it == -1L) throw IOException("cut") }
            }) }.buffer().asResponseBody() } },
        )
        wrong.forEachIndexed { i, break_ ->
            down = null; marked = true; copy = 200; copyBody = { "[copy]".toResponseBody() }; service = null
            clock += Spare.DAY_MS
            assertEquals("200 copy", get())
            // While the service is out of reach here: it is tried again rather than nothing.
            break_()
            service = 200
            assertEquals("case $i", "200 service", get())
            // And its own refusal is what the app sees.
            service = 429
            assertEquals("case $i", "429 service", get())
        }
    }

    @Test fun nothingIsSentWhileItIsDownAndEachTimeForLonger() {
        down = IOException("down")
        service = null
        for (minutes in Spare.AWAY_STEPS + 60) {
            assertThrows(IOException::class.java) { get() }
            assertEquals(listOf("service", "copy"), asked)
            clock += minutes * 60_000L - 1
            // Not for a network that blocks the service, nor a picture, nor the daily count either.
            for (url in listOf(film, poster, "https://ours.example/ping")) {
                assertThrows(IOException::class.java) { get(url) }
                assertEquals(0, asked.count { it == "copy" })
            }
            clock += 1
        }
        down = null
        assertEquals("200 copy", get())
    }

    @Test fun aDayUsedUpIsLeftAloneUntilTheNext() {
        clock = 5 * Spare.DAY_MS + 3600_000L
        service = 429
        copy = 429
        marked = false
        copyBody = { "error code: 1027".toResponseBody() }
        assertEquals("429 service", get())
        clock = 6 * Spare.DAY_MS - 1
        assertEquals("429 service", get())
        assertEquals(listOf("service"), asked)
        clock++
        copy = 200
        marked = true
        copyBody = { "[copy]".toResponseBody() }
        assertEquals("200 copy", get())
    }

    @Test fun thisDeviceBeingOfflineIsNotHeldAgainstEither() {
        down = UnknownHostException()
        service = null
        repeat(5) { assertThrows(IOException::class.java) { get() }; clock += Spare.OFFLINE_MS }
        assertEquals(null, kept)
        down = null
        assertEquals("200 copy", get())
    }

    @Test fun picturesToo() {
        assertEquals("200 service", get(poster))
        assertEquals(listOf("service"), asked)
        service = 429
        assertEquals("200 copy", get(poster))
        assertEquals("200 copy", get(poster))
        assertEquals(listOf("copy"), asked)
    }

    @Test fun missingThereIsMissing() {
        service = null
        copy = 404
        assertEquals("404 copy", get())
    }

    @Test fun otherSitesAndABuildWithNoServerAreLeftAlone() {
        service = 429
        assertEquals("429 service", get("https://api.example/x.json"))
        server = ""
        assertEquals("429 service", get())
        assertEquals(listOf("service"), asked)
    }

    @Test fun theDeviceKeepsSoMuchAndForSoLong() {
        val day = 24 * 3600_000L
        val now = 1000 * day
        val files = listOf(Triple("old", now - 181 * day, 1L), Triple("b", now - 2 * day, 60L), Triple("a", now - day, 60L), Triple("c", now - 3 * day, 60L))
        assertEquals(listOf("c", "old"), Kv.tooMuch(files, now, 150))
        assertEquals(listOf("old"), Kv.tooMuch(files, now, 1000))
    }
}
