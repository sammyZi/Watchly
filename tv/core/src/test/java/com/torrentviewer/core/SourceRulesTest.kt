package com.torrentviewer.core

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class SourceRulesTest {
    private fun hit(name: String, seeders: Int = 50, gb: Double = 0.0, id: String = name, group: String? = null, own: Boolean = false, uri: String = "magnet:?xt=urn:btih:x") =
        Hit(id, name, uri, seeders, 0, (gb * 1024 * 1024 * 1024).toLong(), quality(name), "tv", Scope.EPISODE, null, perFileSize = true, group = group, own = own)

    private fun played(name: String, uri: String = "magnet:?xt=urn:btih:gone", group: String? = null) =
        Item(uri, name, 1, imdb = "tt1", quality = quality(name), group = group)

    @Test fun cameraCopiesWhateverTheySay() {
        listOf("Film.2024.1080p.HDCAM.x264", "Film 2024 CAMRip", "Film.2024.CAM", "Film.2024.720p.HDTS", "Film.2024.TELESYNC.1080p").forEach { assertEquals(it, CAMERA_COPY, gradeOf(hit(it))) }
        // The film called Cam, and words with cam in them.
        listOf("Cam.2018.1080p.WEB", "Camera.Obscura.2017.1080p", "Cambridge.2020.1080p").forEach { assertEquals(it, "1080p", gradeOf(hit(it))) }
        assertEquals(OTHER_GRADE, gradeOf(hit("Film.2024.DVDRip")))
    }

    @Test fun filters() {
        val none = emptyList<String>()
        assertTrue(allowed(hit("Film.2160p", gb = 60.0), none, 0))
        assertFalse(allowed(hit("Film.2160p"), listOf("4K"), 0))
        assertFalse(allowed(hit("Film.1080p", gb = 11.0), none, 10))
        assertTrue(allowed(hit("Film.1080p", gb = 9.9), none, 10))
        // Nobody said how big, or it is the viewer's own.
        assertTrue(allowed(hit("Film.1080p"), none, 2))
        assertTrue(allowed(hit("Film.2160p", gb = 60.0, own = true), listOf("4K"), 10))
    }

    @Test fun nextEpisodeIsLikeTheLast() {
        val list = listOf(hit("Show.S01E02.2160p", 900), hit("Show.S01E02.1080p.Hindi", 500), hit("Show.S01E02.1080p", 300), hit("Show.S01E02.720p", 200))
        assertEquals("Show.S01E02.1080p", likeLast(list, played("Show.S01E01.1080p"))[0].name)
        assertEquals("Show.S01E02.1080p.Hindi", likeLast(list, played("Show.S01E01.1080p.Hindi"))[0].name)
        // All still there, the rest as they were.
        assertEquals(list.map { it.name }.toSet(), likeLast(list, played("Show.S01E01.720p")).map { it.name }.toSet())
        assertEquals("Show.S01E02.2160p", likeLast(list, played("Show.S01E01.720p"))[1].name)
        assertEquals(list, likeLast(list, null))
    }

    @Test fun theAddonsOwnNextComesBeforeALikeness() {
        val list = listOf(hit("Show.S01E02.1080p.A", 900), hit("Show.S01E02.1080p.B", 60, group = "b"))
        assertEquals("Show.S01E02.1080p.B", likeLast(list, played("Show.S01E01.1080p.B", group = "b"))[0].name)
        // The pack that is playing before either.
        val hash = "a".repeat(40)
        val pack = hit("Show.S01.720p", 9, id = hash)
        assertEquals(pack, likeLast(list + pack, played("Show.S01.720p", "magnet:?xt=urn:btih:$hash"))[0])
    }

    @Test fun neverOneThatHasNoSeeds() {
        val list = listOf(hit("Show.S01E02.2160p", 900), hit("Show.S01E02.1080p", 1))
        assertEquals(list, likeLast(list, played("Show.S01E01.1080p")))
    }

    @Test fun setupPage() {
        fun addon(hints: String) = toAddon("https://a.example/key", JSONObject("""{"id":"a","name":"A","resources":["stream"],"types":["movie"]$hints}"""))!!
        assertNull(addon("").setupPage)
        assertEquals("https://a.example/key/configure", addon(""","behaviorHints":{"configurable":true}""").setupPage)
    }
}
