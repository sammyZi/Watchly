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
    /** Who was asked, in order; the copy with a "+wait" when it was to fetch what it hasn't. */
    private val asked = mutableListOf<String>()
    /** What each answers: a status, or null for no answer at all. */
    private var service: Int? = 200
    private var copy: Int? = 200
    private var copyWaiting: Int? = 200
    private var marked = true
    private var copyBody = { "[copy]".toResponseBody() }
    /** What asking our server throws. */
    private var down: Exception? = null

    private val internet = Interceptor { chain ->
        val url = chain.request().url
        val ours = url.host == "ours.example"
        val wait = chain.request().header("x-watchly-wait") != null
        asked += if (!ours) "service" else if (wait) "copy+wait" else "copy"
        if (ours && "tmdb" in url.encodedPath) assertEquals("/cache/api.tmdb.org/3/movie/11?language=hi&api_key=k", "${url.encodedPath}?${url.encodedQuery}")
        if (ours) down?.let { throw it }
        val code = (if (!ours) service else if (wait) copyWaiting else copy) ?: throw IOException("no answer")
        Response.Builder().request(chain.request()).protocol(Protocol.HTTP_1_1).code(code).message("")
            .apply { if (ours && marked) header(Spare.MARK, "1") }.body(if (code == 204) "".toResponseBody() else if (ours) copyBody() else "service".toResponseBody()).build()
    }
    private var server = "https://ours.example/"
    private val client = OkHttpClient.Builder().addInterceptor(Spare({ server }) { clock }).addInterceptor(internet).build()

    private fun get(url: String = film): String {
        asked.clear()
        return client.newCall(Request.Builder().url(url).build()).execute().use { "${it.code} ${it.body.string().trim('[', ']')}" }
    }

    @Test fun keptItComesFromTheCopyAlone() {
        assertEquals("200 copy", get())
        assertEquals(listOf("copy"), asked)
    }

    @Test fun notKeptTheServiceIsAsked() {
        copy = 204
        assertEquals("200 service", get())
        assertEquals(listOf("copy", "service"), asked)
    }

    @Test fun aNetworkThatCutsTheServiceOffGoesThroughTheCopyForAWhile() {
        copy = 204
        service = null
        assertEquals("200 copy", get())
        assertEquals(listOf("copy", "service", "copy+wait"), asked)
        // One trip from then on, no waiting for a cut-off each time.
        assertEquals("200 copy", get())
        assertEquals(listOf("copy+wait"), asked)
        clock += Spare.WHILE_MS + 1
        service = 200
        assertEquals("200 service", get())
    }

    @Test fun refusedForTooManyRequestsToo() {
        copy = 204
        service = 429
        assertEquals("200 copy", get())
    }

    @Test fun withoutTheCopyEverythingIsAsItWas() {
        copy = null
        copyWaiting = null
        assertEquals("200 service", get())
        // Not looked in again for a while.
        assertEquals("200 service", get())
        assertEquals(listOf("service"), asked)
        service = 429
        assertEquals("429 service", get())
        service = null
        assertThrows(IOException::class.java) { get() }
        clock += Spare.AWAY_MS + 1
        copy = 200
        assertEquals("200 copy", get())
    }

    @Test fun whateverGoesWrongWithOursTheServiceAnswers() {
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
            down = null; marked = true; copy = 200; copyBody = { "[copy]".toResponseBody() }
            clock += Spare.DAY_MS
            assertEquals("200 copy", get())
            break_()
            assertEquals("case $i", "200 service", get())
        }
    }

    @Test fun nothingIsSentWhileItIsDownAndEachTimeForLonger() {
        down = IOException("down")
        service = null
        for (minutes in Spare.AWAY_STEPS + 60) {
            assertThrows(IOException::class.java) { get() }
            assertEquals(listOf("copy", "service"), asked)
            clock += minutes * 60_000L - 1
            // Not for a network that blocks the service, nor a picture, nor the daily count either.
            for (url in listOf(film, poster, "https://ours.example/ping")) {
                assertThrows(IOException::class.java) { get(url) }
                assertEquals(0, asked.count { it.startsWith("copy") })
            }
            clock += 1
        }
        down = null
        assertEquals("200 copy", get())
    }

    @Test fun aDayUsedUpIsLeftAloneUntilTheNext() {
        clock = 5 * Spare.DAY_MS + 3600_000L
        copy = 429
        marked = false
        copyBody = { "error code: 1027".toResponseBody() }
        assertEquals("200 service", get())
        clock = 6 * Spare.DAY_MS - 1
        assertEquals("200 service", get())
        assertEquals(listOf("service"), asked)
        clock++
        copy = 200
        marked = true
        copyBody = { "[copy]".toResponseBody() }
        assertEquals("200 copy", get())
    }

    @Test fun thisDeviceBeingOfflineIsNotHeldAgainstIt() {
        down = UnknownHostException()
        repeat(5) { assertEquals("200 service", get()); clock += Spare.OFFLINE_MS }
        down = null
        assertEquals("200 copy", get())
    }

    @Test fun oneDeviceDoesNotUseUpEveryonesDay() {
        repeat(Spare.MOST_LOOKS) { get() }
        assertEquals("200 service", get())
        assertEquals(listOf("service"), asked)
        // A blocked one still gets there.
        service = null
        assertEquals("200 copy", get())
        service = 200
        clock += Spare.DAY_MS
        assertEquals("200 copy", get())
    }

    @Test fun aPathTheCopyDoesNotTakeLeavesTheRestAlone() {
        copy = 400
        assertEquals("200 service", get())
        copy = 200
        assertEquals("200 copy", get())
    }

    @Test fun picturesAreAskedOfTheirOwnHostFirst() {
        assertEquals("200 service", get(poster))
        assertEquals(listOf("service"), asked)
        service = 429
        assertEquals("200 copy", get(poster))
        assertEquals(listOf("service", "copy+wait"), asked)
        assertEquals("200 copy", get(poster))
        assertEquals(listOf("copy+wait"), asked)
    }

    @Test fun missingIsMissingAndNotRefused() {
        copy = 204
        service = 404
        assertEquals("404 service", get())
        assertEquals(listOf("copy", "service"), asked)
        service = null
        copyWaiting = 404
        assertEquals("404 copy", get())
    }

    @Test fun whatIsTypedIsNotLookedFor() {
        assertEquals("200 service", get("https://v3-cinemeta.strem.io/catalog/movie/top/search=dune.json"))
        assertEquals(listOf("service"), asked)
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
