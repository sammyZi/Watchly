package com.torrentviewer.core

import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.json.JSONArray
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.net.InetAddress

class PluginsTest {
    private fun run(code: String, ep: Ep? = null): JSONArray = runBlocking { withTimeout(20_000) { PluginRuntime.streams("test", code, 603, ep != null, ep) } }

    @Test fun links() {
        assertEquals("https://host/x/manifest.json", pluginManifest("host/x/"))
        assertEquals("https://host/x/manifest.json?k=1", pluginManifest("https://host/x/manifest.json?k=1"))
        assertNull(pluginManifest("file:///etc/x"))
    }

    @Test fun repository() {
        val r = toPluginRepo(
            "https://host/x/manifest.json",
            """{"name":"Mine","version":"1.2","scrapers":[
                {"id":"a","name":"A","filename":"providers/a.js","supportedTypes":["movie"]},
                {"id":"b","name":"B","filename":"https://other/b.js"},
                {"id":"off","filename":"c.js","enabled":false},
                {"id":"ios","filename":"d.js","supportedPlatforms":["ios"]},
                {"id":"not","filename":"e.js","disabledPlatforms":["Android"]}]}""",
        )!!
        assertEquals(listOf("https://host/x/providers/a.js", "https://other/b.js"), r.plugins.map { it.link })
        assertEquals(listOf("movie"), r.plugins[0].types)
        assertEquals(listOf("movie", "tv"), r.plugins[1].types)
        assertNull(toPluginRepo("https://host/manifest.json", """{"name":"An addon","resources":["stream"]}"""))
        assertNull(toPluginRepo("https://host/manifest.json", "<html>"))
    }

    @Test fun streams() {
        val hash = "a".repeat(40)
        val hits = toStreamHits(
            pluginStreams(
                JSONArray(
                    """[{"name":"Src","title":"Film 2020","url":"https://cdn/x.mp4","quality":"1080p","size":"1.5 GB","headers":{"Referer":"https://src/","Range":"bytes=0-"}},
                        {"title":"Magnet 720p","url":"magnet:?xt=urn:btih:$hash&tr=udp%3A%2F%2Ft%3A1","seeders":12},
                        {"title":"Nothing to play"}]""",
                ),
            ),
            "movie", "Src",
        )
        assertEquals(2, hits.size)
        assertTrue(hits[0].direct)
        assertEquals("1080p", hits[0].quality)
        assertEquals((1.5 * 1024 * 1024 * 1024).toLong(), hits[0].size)
        assertEquals(mapOf("Referer" to "https://src/"), hits[0].headers)
        assertEquals(hash, hits[1].id)
        assertEquals(12, hits[1].seeders)
        assertTrue("udp://t:1" in trackersOf(hits[1].uri))
    }

    /** What plugins lean on: arguments, async, timers, cheerio, crypto-js, URL and text encoding. */
    @Test fun runs() {
        val got = run(
            """
            const cheerio = require('cheerio');
            const CryptoJS = require('crypto-js');
            async function getStreams(id, type, season, episode) {
                await new Promise(done => setTimeout(done, 20));
                setTimeout(() => {}, 60000); // one left running must not hold the answer up
                const page = cheerio.load('<ul><li class="s" data-u="/1">One</li><li class="s" data-u="/2">Two</li></ul>');
                const out = [];
                page('.s').each((i, el) => out.push({
                    title: page(el).text(), url: new URL(page(el).attr('data-u'), 'https://host/a').href,
                    md5: CryptoJS.MD5('x').toString(), args: [id, type, season, episode].join(), text: new TextDecoder().decode(new TextEncoder().encode('é')),
                }));
                return out;
            }
            module.exports = { getStreams };
            """,
            Ep(2, 3),
        ).objects()
        assertEquals(listOf("One", "Two"), got.map { it.getString("title") })
        assertEquals("https://host/2", got[1].getString("url"))
        assertEquals("9dd4e461268c8034f5c8564e155c67a6", got[0].getString("md5"))
        assertEquals("603,tv,2,3", got[0].getString("args"))
        assertEquals("é", got[0].getString("text"))
    }

    @Test fun aFailureIsThrown() {
        assertEquals("nope", runCatching { run("module.exports.getStreams = async () => { throw new Error('nope') }") }.exceptionOrNull()?.message)
        assertTrue(runCatching { run("this is not javascript") }.isFailure)
        assertTrue(runCatching { run("var x = 1") }.isFailure)
    }

    /** A script that never ends must not hold up the search that asked. */
    @Test fun anEndlessPluginIsLeftBehind() = runBlocking {
        val gone = kotlinx.coroutines.withTimeoutOrNull(500) { PluginRuntime.streams("stuck", "while (true) {}", 1, false, null) }
        assertNull(gone)
    }

    @Test fun theHomeNetworkIsOutOfReach() {
        for (a in listOf("127.0.0.1", "10.0.0.1", "192.168.1.1", "172.16.0.1", "169.254.1.1", "0.0.0.0", "100.64.0.1", "::1", "fd00::1", "fe80::1", "::ffff:192.168.1.1", "64:ff9b::192.168.1.1", "2002:c0a8:101::1")) assertTrue(a, isHomeAddress(InetAddress.getByName(a)))
        for (a in listOf("1.1.1.1", "172.32.0.1", "100.128.0.1", "2606:4700::1111", "64:ff9b::1.1.1.1")) assertFalse(a, isHomeAddress(InetAddress.getByName(a)))
        for (l in listOf("http://localhost:8096/x", "http://nas.local/x", "http://192.168.1.2/x", "http://[::1]/x")) assertTrue(l, isHomeLink(l))
        for (l in listOf("https://host.example/x", "https://1.1.1.1/x", "https://localhost.example/x")) assertFalse(l, isHomeLink(l))
        assertEquals(1, pluginStreams(JSONArray("""[{"url":"http://192.168.1.1/a.mp4"},{"url":"https://host.example/a.mp4"}]""")).length())
        java.net.ServerSocket(0, 5, InetAddress.getByName("127.0.0.1")).use { s ->
            val got = run("module.exports.getStreams = async () => [{ status: (await fetch('http://127.0.0.1:${s.localPort}/')).status }]")
            assertEquals(0, got.getJSONObject(0).getInt("status"))
        }
    }
}
