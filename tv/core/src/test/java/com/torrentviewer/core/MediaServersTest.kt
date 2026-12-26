package com.torrentviewer.core

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class MediaServersTest {
    private fun server(kind: ServerKind) = MediaServer(kind, "id", "Home", listOf("http://nas:8096"), "me", "u1", "se cret", listOf(ServerLibrary("1", "Films", false)))

    @Test fun addresses() {
        assertEquals(listOf("https://nas:8096", "http://nas:8096"), serverAddresses(" nas:8096/web/index.html#!/home "))
        assertEquals(listOf("http://192.168.1.5:8096/jf"), serverAddresses("http://192.168.1.5:8096/jf/"))
        assertEquals(emptyList<String>(), serverAddresses("ftp://nas"))
        assertEquals(emptyList<String>(), serverAddresses("https://me:pw@nas"))
        assertEquals(emptyList<String>(), serverAddresses(""))
    }

    @Test fun ids() {
        assertEquals("tt0944947" to Ep(1, 2), videoId("tt0944947:1:2"))
        assertEquals("tt0133093" to null, videoId("tt0133093"))
        assertNull(videoId("kitsu:12:3"))
    }

    @Test fun sameTitle() {
        val t = Title("tt0133093", "movie", "The Matrix", year = "1999")
        assertTrue(isTitle("tt0133093", "Matrix", 0, "tt0133093", t))
        assertFalse(isTitle("tt0234215", "The Matrix", 1999, "tt0133093", t))
        assertTrue(isTitle(null, "the matrix", 1999, "tt0133093", t))
        assertTrue(isTitle(null, "The Matrix (1999)", 1999, "tt0133093", t))
        assertFalse(isTitle(null, "The Matrix", 2021, "tt0133093", t))
        assertFalse(isTitle(null, "The Matrix", 0, "tt0133093", t.copy(year = null)))
    }

    @Test fun jellyfin() {
        val s = server(ServerKind.JELLYFIN)
        val hits = jellyHits(
            s, JSONObject(
                """{"Id":"i1","Name":"The Matrix","MediaSources":[
                    {"Id":"a","Path":"/films/The.Matrix.1999.mkv","Size":8000,"MediaStreams":[{"Type":"Audio"},{"Type":"Video","Width":1920,"Height":800}]},
                    {"Id":"b","Name":"4K","Size":9000,"MediaStreams":[{"Type":"Video","Width":3840,"Height":1600}]}]}""",
            ), "movie", "tt0133093",
        )
        assertEquals(listOf("The.Matrix.1999.mkv", "4K"), hits.map { it.name })
        assertEquals(listOf("1080p", "4K"), hits.map { it.quality })
        assertTrue(hits.all { it.direct })
        // The token is no part of what History, and so a backup, keeps.
        assertFalse(hits.any { "se" + "%20cret" in it.uri || "se cret" in it.uri })
        assertEquals("/Videos/i1/stream?static=true&mediaSourceId=a&ApiKey=se%20cret", MediaServers.signedPath(s, hits[0].uri.removePrefix(s.url)))
    }

    @Test fun plex() {
        assertEquals("tt1", plexImdb(JSONObject("""{"Guid":[{"id":"tmdb://5"},{"id":"imdb://tt1"}]}""")))
        assertEquals("tt2", plexImdb(JSONObject("""{"guid":"com.plexapp.agents.imdb://tt2?lang=en"}""")))
        assertNull(plexImdb(JSONObject("""{"guid":"plex://movie/5d"}""")))
        val s = server(ServerKind.PLEX)
        val hits = plexHits(
            s, JSONObject(
                """{"title":"Film","Media":[{"width":1280,"height":534,"Part":[{"key":"/library/parts/9/1/file.mkv","file":"D:\\Films\\Film.mkv","size":70}]},
                    {"Part":[{"key":"/a"},{"key":"/b"}]}]}""",
            ), "movie", "tt1",
        )
        assertEquals("Film.mkv", hits.single().name)
        assertEquals("720p", hits.single().quality)
        assertEquals("/library/parts/9/1/file.mkv?X-Plex-Token=se%20cret", MediaServers.signedPath(s, hits.single().uri.removePrefix(s.url)))
    }

    @Test fun plexServers() {
        val s = parsePlexServers(
            """[{"name":"NAS","provides":"server","clientIdentifier":"m1","accessToken":"t","connections":[
                    {"uri":"https://relay.plex.direct:443","relay":true,"local":false},
                    {"uri":"http://1.2.3.4:32400","local":false,"address":"1.2.3.4","port":32400},
                    {"uri":"https://5-6-7-8.plex.direct:32400","local":false},
                    {"uri":"https://192-168-1-9.plex.direct:32400","local":true,"address":"192.168.1.9","port":32400}]},
                {"name":"A phone","provides":"player","clientIdentifier":"p","accessToken":"t","connections":[]}]""",
            "me",
        ).single()
        assertEquals(
            listOf("https://192-168-1-9.plex.direct:32400", "http://192.168.1.9:32400", "https://5-6-7-8.plex.direct:32400", "https://relay.plex.direct:443"), s.urls,
        )
    }

    @Test fun keptAsItWas() {
        val s = server(ServerKind.EMBY).copy(on = false)
        assertEquals(s, MediaServer.from(JSONObject(s.toJson().toString())))
    }
}
