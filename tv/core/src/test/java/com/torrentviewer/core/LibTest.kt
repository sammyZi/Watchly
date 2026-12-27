package com.torrentviewer.core

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** Ported from the Expo build's lib tests (search, pick, title, magnet, format, subdl). */
class LibTest {
    private fun hit(id: String = "x", name: String = "n", seeders: Int = 0, leechers: Int = 0, size: Long = 0, scope: Scope = Scope.EPISODE, uri: String = "m") =
        Hit(id, name, uri, seeders, leechers, size, null, "movie", scope, null)

    private fun f(index: Int, name: String, size: Long, video: Boolean = true) = TorrentFile(index, name, name, size, video, false)

    @Test fun aSwipeSeeksFinelyThenFar() {
        assertEquals(0.0, swipeSeconds(0f, 7200.0), 0.0)
        assertEquals(31.9, swipeSeconds(0.25f, 7200.0), 0.1)
        assertEquals(600.0, swipeSeconds(1f, 7200.0), 0.1)
        assertEquals(-600.0, swipeSeconds(-1f, 7200.0), 0.1)
        assertEquals(300.0, swipeSeconds(1f, 1200.0), 0.1)
    }

    @Test fun addonManifests() {
        assertEquals("https://a.example/x", addonBase("stremio://a.example/x/manifest.json"))
        assertEquals("https://a.example/x", addonBase("  https://a.example/x/  "))
        assertEquals("https://a.example", addonBase("a.example/manifest.json"))
        assertEquals("http://192.168.1.5:7000/c=1", addonBase("http://192.168.1.5:7000/c=1/manifest.json"))
        assertNull(addonBase("ftp://a.example/manifest.json"))
        assertNull(addonBase("   "))

        val m = JSONObject(
            """{"name":"Mine","types":["movie","series"],"idPrefixes":["tt"],
               "resources":["stream",{"name":"subtitles","types":["movie"]},{"name":"meta","types":["series"],"idPrefixes":["kitsu:"]}]}""",
        )
        val a = toAddon("https://a.example", m)!!
        assertTrue(a.serves("stream", "series", "tt1:1:2"))
        assertFalse(a.serves("stream", "series", "kitsu:1:2"))
        assertTrue(a.serves("subtitles", "movie", "tt1"))
        assertFalse(a.serves("subtitles", "series", "tt1:1:2"))
        assertTrue(a.serves("meta", "series", "kitsu:9"))
        assertFalse(a.copy(on = false).serves("stream", "movie", "tt1"))
        assertEquals("a.example", a.host)
        assertNull(toAddon("https://a.example", JSONObject("""{"name":"Empty","resources":[]}""")))
        assertNull(toAddon("https://a.example", JSONObject("""{"resources":["stream"]}""")))

        // Catalogues: one that needs a genre picked isn't a home row; search is either shape.
        val lists = toAddon(
            "https://a.example",
            JSONObject(
                """{"name":"Lists","resources":["catalog"],"types":["movie"],"catalogs":[
                   {"type":"movie","id":"top","name":"Top","extra":[{"name":"search"},{"name":"skip"}]},
                   {"type":"series","id":"by-genre","name":"Genre","extra":[{"name":"genre","isRequired":true}]},
                   {"type":"channel","id":"old","extraSupported":["search"],"extraRequired":[]}]}""",
            ),
        )!!
        assertEquals(listOf(false, true, false), lists.catalogs.map { it.required })
        assertEquals(listOf(true, false, true), lists.catalogs.map { it.search })
        assertEquals("old", lists.catalogs[2].name)
        // The TV's QR link: sent only to a TV page on the home network.
        val tv = "http://192.168.1.5:40123/" + "ab".repeat(12)
        assertEquals(tv, tvDropUrl("watchly://tv-addons?to=" + java.net.URLEncoder.encode(tv, "UTF-8")))
        assertEquals("http://10.0.0.7:5000/" + "0".repeat(24), tvDropUrl("watchly://tv-addons?to=http%3A%2F%2F10.0.0.7%3A5000%2F" + "0".repeat(24)))
        assertNull(tvDropUrl("watchly://tv-addons?to=" + java.net.URLEncoder.encode("https://evil.example/" + "ab".repeat(12), "UTF-8")))
        assertNull(tvDropUrl("watchly://tv-addons?to=" + java.net.URLEncoder.encode("http://8.8.8.8:80/" + "ab".repeat(12), "UTF-8")))
        assertNull(tvDropUrl("watchly://tv-addons"))
        assertEquals("movie", kindOfType("tv"))
        assertEquals("tv", kindOfType("channel"))
    }

    @Test fun qualityKindHealth() {
        assertEquals("4K", quality("Some.Film.2160p.WEB"))
        assertEquals("720p", quality("Some.Film.720p"))
        assertNull(quality("Some.Film.DVDRip"))
        assertEquals(Health.FAST, health(500))
        assertEquals(Health.GOOD, health(20))
        assertEquals(Health.WEAK, health(1))
        assertEquals(Health.DEAD, health(0))
    }

    @Test fun ranking() {
        assertEquals(listOf("seed", "leech"), rank(listOf(hit("leech", leechers = 20), hit("seed", seeders = 10))).map { it.id })
        assertEquals(
            listOf("exact", "partial"),
            rank(listOf(hit("partial", "The Matrix Pack", 100), hit("exact", "The Matrix Reloaded", 80)), "matrix reloaded").map { it.id },
        )
        assertEquals(
            listOf("pack", "ep", "all"),
            rankEpisode(
                listOf(
                    hit("all", "Show S01-S05", 99, scope = Scope.COMPLETE),
                    hit("ep", "Show S01E02 1080p", 80),
                    hit("pack", "Show S01 COMPLETE", 40, scope = Scope.SEASON),
                ),
                "", 1,
            ).map { it.id },
        )
        val pb = { name: String, seeders: Int -> Hit(name, name, "m", seeders, 0, 0, null, "tv", scopeOf(name), null) }
        val ranked = rankEpisode(
            listOf(
                pb("Prison Break (2005) Season 1-5 S01-S05 1080p BluRay x265 HEVC", 145),
                pb("Prison Break 2005 Season 1 Complete 720p AMZN WEB-DL x264 [i_c]", 73),
                pb("Prison Break 2005 Season 2 Complete 720p AMZN WEB-DL x264 [i_c]", 70),
                pb("Prison.Break.S01E01.ENG.1080p.HD.WEB", 18),
            ),
            "Prison Break", 1,
        )
        assertEquals("Prison Break 2005 Season 1 Complete 720p AMZN WEB-DL x264 [i_c]", ranked[0].name)
        assertTrue(ranked.indexOfFirst { it.scope == Scope.EPISODE } < ranked.indexOfFirst { "Season 2" in it.name })
        // A link plays at once: ahead of any swarm, film or episode.
        val link = hit("link", uri = "https://debrid.example/x.mkv")
        assertEquals("link", rank(listOf(hit("seed", seeders = 900), link)).first().id)
        assertEquals("link", rankEpisode(listOf(hit("pack", "Show S01", 40, scope = Scope.SEASON), link), "", 1).first().id)
    }

    @Test fun scopesAndEpisodes() {
        assertEquals("S01E02", episodeTag(1, 2))
        assertEquals("S10E11", episodeTag(10, 11))
        assertEquals(Scope.EPISODE, scopeOf("Ted Lasso S01E02 1080p WEB-DL"))
        assertEquals(Scope.SEASON, scopeOf("Ted.Lasso.S01E01-E10.1080p"))
        assertEquals(Scope.SEASON, scopeOf("Ted.Lasso.S01.COMPLETE.720p.WEBRip"))
        assertEquals(Scope.SEASON, scopeOf("Ted Lasso (2020) Season 1 S01 1080p"))
        assertEquals(Scope.COMPLETE, scopeOf("Ted Lasso Seasons 1-3 COMPLETE 1080p"))
        assertEquals(Scope.COMPLETE, scopeOf("Ted Lasso Complete Series 1080p"))
        assertEquals(Scope.COMPLETE, scopeOf("Prison Break [S01-S05] 1080p"))
        assertEquals(Scope.EPISODE, scopeOf("Some.Film.2024.1080p.BluRay"))
        assertEquals(Scope.EPISODE, scopeOf("Show Complete Series S02E05"))

        assertEquals(Ep(1, 2), parseEpisode("Ted.Lasso.S01E02.1080p.mkv"))
        assertEquals(Ep(1, 2), parseEpisode("Show S1 E2.mkv"))
        assertEquals(Ep(1, 2), parseEpisode("Show 1x02.mkv"))
        assertEquals(Ep(10, 11), parseEpisode("Show.S10E11.mkv"))
        assertNull(parseEpisode("Some.Film.2024.1080p.mkv"))

        assertEquals(listOf(4), seasonsIn("Stranger.Things.S04.COMPLETE.1080p"))
        assertEquals(listOf(5), seasonsIn("Stranger Things - Season 5 Complete"))
        assertEquals(listOf(5), seasonsIn("Stranger.Things.Season.5.Complete.2025.720p"))
        assertEquals(listOf(4), seasonsIn("Stranger Things S04E01 Chapter One"))
        assertEquals(listOf(1, 2, 3), seasonsIn("Show S01-S03 COMPLETE"))
        assertEquals(listOf(1, 2, 3), seasonsIn("Show Seasons 1-3 COMPLETE"))
        assertEquals(listOf(4), seasonsIn("Stranger Things Season 4 S04 Complete"))
        assertEquals(emptyList<Int>(), seasonsIn("Show Complete Series 1080p"))
        assertEquals(emptyList<Int>(), seasonsIn("The.Matrix.1999.1080p.BluRay.x264"))
        assertEquals(listOf(4), seasonsIn("Show.S04.DDP5.1.Atmos.x265.10bit"))
        assertEquals(emptyList<Int>(), seasonsIn("Ocean's 8 2018 1080p"))
    }

    @Test fun addonStreams() {
        val stream = JSONObject()
            .put("name", "Some addon\n4k HDR")
            .put("title", "The.Matrix.1999.2160p.BluRay.x265\n👤 84 💾 51.3 GB ⚙️ somewhere")
            .put("infoHash", "AA0FD381C944A72CABB3E962D5F727C8694D7DD6")
        val one = toStreamHits(JSONArray().put(stream), "movie", "Some addon").single()
        assertEquals("aa0fd381c944a72cabb3e962d5f727c8694d7dd6", one.id)
        assertTrue(one.uri.startsWith("magnet:?xt=urn:btih:aa0fd381c944a72cabb3e962d5f727c8694d7dd6&dn="))
        assertFalse(one.direct)
        assertEquals("The.Matrix.1999.2160p.BluRay.x265", one.name)
        assertEquals(84, one.seeders)
        assertEquals(Math.round(51.3 * 1024 * 1024 * 1024), one.size)
        assertEquals("4K", one.quality)
        assertEquals("Some addon", one.addon)
        assertEquals(0, toStreamHits(JSONArray().put(JSONObject(stream.toString()).put("title", "Some.Release.720p")), "movie").single().seeders)
        assertEquals(0, toStreamHits(JSONArray().put(JSONObject(stream.toString()).put("infoHash", "nope")), "movie").size)

        // A debrid or own-server link: the file's name and size from behaviorHints, quality from the addon's label.
        val link = toStreamHits(
            JSONArray().put(
                JSONObject().put("name", "Debrid 1080p").put("title", "cached").put("url", "https://d.example/dl/abc")
                    .put("behaviorHints", JSONObject().put("filename", "Show.S01E02.WEB.mkv").put("videoSize", 1234L)),
            ),
            "tv",
        ).single()
        assertTrue(link.direct)
        assertEquals("https://d.example/dl/abc", link.uri)
        assertEquals("Show.S01E02.WEB.mkv", link.name)
        assertEquals(1234L, link.size)
        assertEquals("1080p", link.quality)
        // A link's headers go with it; YouTube and outside pages go to another app; nothing playable is left out.
        val headed = JSONObject().put("title", "x").put("url", "https://d.example/a")
            .put("behaviorHints", JSONObject().put("proxyHeaders", JSONObject().put("request", JSONObject().put("Referer", "https://d.example"))))
        assertEquals(mapOf("Referer" to "https://d.example"), toStreamHits(JSONArray().put(headed), "movie").single().headers)
        val yt = toStreamHits(JSONArray().put(JSONObject().put("title", "trailer").put("ytId", "abc")), "movie").single()
        assertTrue(yt.external)
        assertFalse(yt.direct)
        assertEquals("https://www.youtube.com/watch?v=abc", yt.uri)
        assertEquals(0, toStreamHits(JSONArray().put(JSONObject().put("title", "nothing")), "movie").size)
        // A torrent's own trackers and file index come along.
        val tracked = toStreamHits(
            JSONArray().put(JSONObject(stream.toString()).put("fileIdx", 3).put("sources", JSONArray().put("tracker:udp://t.example:1337/announce").put("dht:abc"))),
            "movie",
        ).single()
        assertEquals(3, tracked.fileIdx)
        assertTrue(tracked.uri.contains("t.example"))

        // A common addon shape: the pack on the first line, the episode file it found in behaviorHints.
        // It's a season pack, by the pack's name; the file's name stays for playing.
        val packed = toStreamHits(
            JSONArray().put(
                JSONObject(stream.toString()).put("title", "Show.S01.1080p.WEB-DL\nShow.S01E01.1080p.WEB-DL.mkv\n👤 40 💾 1.2 GB ⚙️ somewhere")
                    .put("behaviorHints", JSONObject().put("filename", "Show.S01E01.1080p.WEB-DL.mkv")),
            ),
            "tv",
        ).single()
        assertEquals("Show.S01E01.1080p.WEB-DL.mkv", packed.name)
        assertEquals("Show.S01.1080p.WEB-DL", packed.release)
        assertEquals(Scope.SEASON, packed.scope)
        assertEquals("Show.S01.1080p.WEB-DL", rankEpisode(listOf(packed), "", 1).single().release)
        // A single episode's release on the first line stays an episode.
        val single = toStreamHits(
            JSONArray().put(
                JSONObject(stream.toString()).put("title", "Show.S01E02.1080p.WEB-DL\n👤 40")
                    .put("behaviorHints", JSONObject().put("filename", "Show.S01E02.1080p.WEB-DL.mkv")),
            ),
            "tv",
        ).single()
        assertEquals(Scope.EPISODE, single.scope)
        assertEquals("Show.S01E02.1080p.WEB-DL.mkv", single.release)

        // Pasted links: a magnet goes to the swarm, a video URL plays as it is, words are a search.
        assertTrue(linkHit("http://192.168.1.5:8096/Videos/1/stream.mkv")!!.direct)
        assertFalse(linkHit("magnet:?xt=urn:btih:aa0fd381c944a72cabb3e962d5f727c8694d7dd6&dn=X")!!.direct)
        assertNull(linkHit("The Matrix"))
    }

    @Test fun merging() {
        val merged = merge(listOf(listOf(hit("a", seeders = 5, size = 100), hit("b", seeders = 1)), listOf(hit("a", seeders = 900))))
        assertEquals(2, merged.size)
        assertEquals(900, merged.first { it.id == "a" }.seeders)
        assertEquals(100L, merged.first { it.id == "a" }.size)
    }

    @Test fun picking() {
        assertEquals(0, pickFile(listOf(f(0, "Movie.1080p.mkv", 8_000_000_000), f(1, "sample.mkv", 40_000_000), f(2, "Movie.nfo", 900, false))))
        val pack = listOf(f(0, "Show.S01E01.1080p.mkv", 2_000_000_000), f(1, "Show.S01E02.1080p.mkv", 1_000_000_000), f(2, "Show.S01E03.1080p.mkv", 3_000_000_000))
        assertEquals(1, pickFile(pack, "S01E02"))
        assertEquals(1, pickFile(listOf(f(0, "Show.1x02.mkv", 5), f(1, "Show.S1E2.mkv", 9)), "S01E02"))
        assertNull(pickFile(pack, "S09E09"))
        assertEquals(0, pickFile(listOf(f(0, "episode.mkv", 500)), "S09E09"))
        assertNull(pickFile(listOf(f(0, "readme.txt", 10, false))))

        val season = listOf(f(0, "Show.S01E10.mkv", 100), f(1, "Show.S01E02.mkv", 100), f(2, "Show.S01E01.mkv", 100), f(3, "Show.S02E01.mkv", 100), f(4, "sample.mkv", 5))
        assertEquals("Show.S01E02.mkv", nextEpisode(season, 2)?.name)
        assertEquals("Show.S02E01.mkv", nextEpisode(season, 0)?.name)
        assertNull(nextEpisode(season, 3))
        assertNull(nextEpisode(listOf(f(0, "Dune.2021.1080p.mkv", 100)), 0))
        assertEquals("Show.S01E01.mkv", prevEpisode(season, 1)?.name)
        assertEquals("Show.S01E10.mkv", prevEpisode(season, 3)?.name)
        assertNull(prevEpisode(season, 2))

        // Chernobyl's pack: a short extra numbered like each episode, in a folder saying the season.
        fun inPack(i: Int, name: String, size: Long) = TorrentFile(i, "Chernobyl Season 1/$name", name, size, true, false)
        val extras = listOf(
            inPack(0, "Chernobyl - S01E01 - 1.23.45.mkv", 2_400_000_000), inPack(1, "Elements of Chernobyl Episode 1.mkv", 28_000_000),
            inPack(2, "Chernobyl - S01E02 - Please Remain Calm.mkv", 2_600_000_000), inPack(3, "Elements of Chernobyl Episode 2.mkv", 29_000_000),
        )
        assertEquals(2, nextEpisode(extras, 0)?.index)
        assertEquals(0, prevEpisode(extras, 2)?.index)
        assertEquals(2, nextEpisode(extras, 1)?.index)
    }

    @Test fun anime() {
        assertEquals(1071, parseAbsolute("[Group] One Piece - 1071 (1080p) [ABCD1234].mkv"))
        assertEquals(145, parseAbsolute("Naruto Shippuden Episode 145"))
        assertEquals(29, parseAbsolute("Jujutsu Kaisen S2 [29]"))
        assertEquals(588, parseAbsolute("[group]_One_Piece_588_[720p]"))
        assertNull(parseAbsolute("Show Season 12 [1080p]"))
        assertNull(parseAbsolute("Show.S01E02.mkv"))
        assertEquals(Ep(1, 1071), parseEpisode("One.Piece.S01E1071.1080p"))
        assertEquals(1..24, episodeSpan("[Group] Show (01-24) [Batch]"))
        assertEquals(1144..1155, episodeSpan("[Packs] One Piece EP1144-EP1155 1080p CR WEB-DL DUAL AAC2.0 H.264 [BATCH]"))
        assertEquals(1144..1155, episodeSpan("One Piece S01E1144-E1155 1080p CR WEB-DL DUAL AAC2.0 H 264-GROUP"))
        assertNull(episodeSpan("Show S01-S03 1080p"))
        // One Piece 1150 is Cinemeta's S22E... — absolute 1150.
        assertEquals(true, spanHolds("[Packs] One Piece EP1144-EP1155 [BATCH]", 22, 1, 1150))
        assertEquals(true, spanHolds("One Piece S01E1144-E1155 1080p", 22, 1, 1150))
        assertEquals(false, spanHolds("One Piece S01E1144-E1155 1080p", 22, 1, 1160))
        assertEquals(true, spanHolds("Show S02E01-E10 1080p", 2, 5, 15))
        assertEquals(false, spanHolds("[Group] Show (01-24) [Batch]", 2, 5, 29))
        assertNull(spanHolds("[Other-group] One Piece - 1100 [1080p]", 21, 10, 1100))
        assertEquals(Scope.EPISODE, scopeOf("[Group] One Piece - 1071 (1080p)"))

        // Arc "seasons": S2E3 after an 8-episode S1 is the 11th.
        val eps = (1..8).map { Episode("a$it", 1, it, "", null, null, null) } + (1..5).map { Episode("b$it", 2, it, "", null, null, null) }
        assertEquals(11, absoluteNumber(eps, 2, 3))
        assertEquals(eps.associateWith { absoluteNumber(eps, it.season, it.episode) }, absoluteNumbers(eps))
        // An entry listed twice, or an "episode 0", doesn't push every later episode one on.
        val doubled = eps + Episode("a8again", 1, 8, "", null, null, null) + Episode("b0", 2, 0, "", null, null, null)
        assertEquals(11, absoluteNumber(doubled, 2, 3))
        assertEquals(11, absoluteNumbers(doubled).entries.first { it.key.id == "b3" }.value)
        assertNull(absoluteNumbers(doubled).entries.find { it.key.id == "b0" })
        // One skipped in the list doesn't pull them one back either.
        val skipped = eps.filterNot { it.id == "a4" }
        assertEquals(11, absoluteNumber(skipped, 2, 3))
        assertEquals(skipped.associateWith { absoluteNumber(skipped, it.season, it.episode) }, absoluteNumbers(skipped))
        // A season already carrying on (One Piece's S21 from 892) stays as it is.
        val running = eps + listOf(892, 893).map { Episode("c$it", 3, it, "", null, null, null) }
        assertEquals(893, absoluteNumber(running, 3, 893))
        assertEquals(893, absoluteNumbers(running).entries.first { it.key.id == "c893" }.value)

        // The addons sit one off: asked for 1001, they answer "- 1002"; the neighbour's id has 1001.
        fun hit(name: String) = Hit(name, name, "magnet:?xt=urn:btih:$name", 10, 0, 0, null, "tv", scopeOf(name), null)
        val kept = sameEpisode(
            own = listOf(hit("[Group] One Piece - 1002 (1080p)"), hit("One Piece Season 21 [1080p]"), hit("[Packs] One Piece EP0995-EP1005 [BATCH]")),
            near = listOf(hit("[Group] One Piece - 1001 (1080p)"), hit("[Other-group] One Piece - 1000 [1080p]")),
            season = 21, episode = 110, absolute = 1001,
        ).map { it.name }.toSet()
        assertEquals(setOf("One Piece Season 21 [1080p]", "[Packs] One Piece EP0995-EP1005 [BATCH]", "[Group] One Piece - 1001 (1080p)"), kept)
        // Nothing said to be this one: what the addons gave, rather than nothing.
        val only = listOf(hit("[Group] One Piece - 1002 (1080p)"))
        assertEquals(only, sameEpisode(only, emptyList(), 21, 110, 1001))
        assertEquals("large", SubtitleStyle().resized(1).size)
        assertEquals("huge", SubtitleStyle(size = "huge").resized(1).size)
        assertEquals("small", SubtitleStyle(size = "small").resized(-1).size)
        assertEquals(true, namesEpisode("[Other-group] One Piece - 11 [1080p]", 2, 3, 11))
        assertEquals(false, namesEpisode("[Other-group] One Piece - 3 [1080p]", 2, 3, 11))
        assertEquals("S02E03#11", pickTag(2, 3, 11))
        val pack = listOf(f(0, "One Piece - 10.mkv", 5), f(1, "One Piece - 11.mkv", 5), f(2, "One Piece - 12.mkv", 5))
        assertEquals(1, pickFile(pack, "S02E03#11"))
        assertEquals("One Piece - 12.mkv", nextEpisode(pack, 1)?.name)
    }

    @Test fun titles() {
        assertEquals("Big Buck Bunny 2008", titleOf("magnet:?xt=urn:btih:ABC123&dn=Big+Buck+Bunny%202008"))
        assertEquals("abcdef0123456789", titleOf("magnet:?xt=urn:btih:abcdef0123456789aabb"))
        assertEquals("My Movie.torrent", titleOf("file:///data/cache/My%20Movie.torrent"))
        assertEquals("thing.torrent", titleOf("https://x.org/dl/thing.torrent?key=1"))
        assertEquals("100%", titleOf("magnet:?xt=urn:btih:ABC&dn=100%"))
        assertEquals(hueOf("Spider-Man"), hueOf("Spider-Man"))
        assertTrue(hueOf("Spider-Man") != hueOf("Spider-Man 2"))

        assertEquals("The Matrix", searchableName("The.Matrix.1999.1080p.BluRay.x264-GRP"))
        assertEquals("Ted Lasso", searchableName("Ted Lasso S01E02 1080p WEB-DL"))
        assertEquals("Some Show", searchableName("Some Show Season 2 Complete"))
        assertEquals("Dune Part Two", searchableName("Dune Part Two (2024) 2160p.mkv"))
        assertEquals("Arrival", searchableName("Arrival"))
        assertEquals("Attack On Titan - 01", searchableName("[Some Group] Attack On Titan - 01.mkv"))
        assertEquals("1999", yearOf("The.Matrix.1999.1080p"))
        // A year that is the title, or part of it.
        assertEquals("2012" to "2009", searchableName("2012.(2009).1080p.mkv") to yearOf("2012.(2009).1080p.mkv"))
        assertEquals("Blade Runner 2049" to "2017", searchableName("Blade.Runner.2049.2017.1080p") to yearOf("Blade.Runner.2049.2017.1080p"))
        assertEquals("1923" to null, searchableName("1923.S01E01.1080p") to yearOf("1923.S01E01.1080p"))
        assertNull(yearOf("Ted Lasso S01E02"))
        assertTrue(isSeries("Ted Lasso S01E02 1080p"))
        assertTrue(isSeries("Show Season 2 Complete"))
        assertFalse(isSeries("The.Matrix.1999.1080p"))
    }

    @Test fun magnets() {
        val tr = listOf("udp://a/announce", "udp://b/announce")
        assertEquals("magnet:?xt=urn:btih:ABC&tr=udp%3A%2F%2Fa%2Fannounce&tr=udp%3A%2F%2Fb%2Fannounce", withTrackers("magnet:?xt=urn:btih:ABC", tr))
        val has = "magnet:?xt=urn:btih:ABC&tr=udp%3A%2F%2Fa%2Fannounce"
        assertEquals("$has&tr=udp%3A%2F%2Fb%2Fannounce", withTrackers(has, tr))
        assertEquals(has, withTrackers(has, listOf("udp://a/announce")))
        assertEquals("https://x.org/a.torrent", withTrackers("https://x.org/a.torrent", tr))
        assertTrue(isTorrentSource("magnet:?xt=urn:btih:ABC"))
        assertTrue(isTorrentSource("content://com.android.providers.downloads/1"))
        assertTrue(isTorrentSource("file:///storage/x.torrent"))
        assertTrue(isTorrentSource("https://x.org/a.torrent?k=1"))
        assertFalse(isTorrentSource("https://example.com/page"))
    }

    @Test fun formatting() {
        assertEquals("0:00", clock(0.0))
        assertEquals("1:15", clock(75.0))
        assertEquals("1:01:15", clock(3675.0))
        assertEquals("0:00", clock(-5.0))
        assertEquals("2.5 MB/s", speed(2_500_000))
        assertEquals("45 kB/s", speed(45_000))
        assertEquals("almost done", left(20.0))
        assertEquals("11m left", left(640.0))
        assertEquals("1h 0m left", left(3600.0))
        assertEquals("2h 5m left", left(7500.0))
        assertEquals("just now", ago(1000, now = 1000))
        assertEquals("1h ago", ago(0, now = 90 * 60_000L))
    }

    @Test fun cinemetaMatching() {
        val t = { name: String, kind: String, year: String? -> Title("tt1", kind, name, year) }
        assertEquals("Dune", bestMatch(listOf(t("Dune", "movie", "1984"), t("Dune", "movie", "2021")), "Dune", "2021")?.year?.let { "Dune" })
        assertEquals("2021", bestMatch(listOf(t("Dune", "movie", "1984"), t("Dune", "movie", "2021")), "Dune", "2021")?.year)
        assertNull(bestMatch(listOf(t("Arrival of the Fittest", "movie", null)), "Arrival Day", null))
        assertEquals("Amélie", bestMatch(listOf(t("Amélie", "movie", "2001")), "Amelie", "2001")?.title)
        assertEquals("Дюна", bestMatch(listOf(t("Дюна", "movie", "2021")), "дюна", null)?.title)
        val toGenres = topGenres(listOf(Title("a", "tv", "A", genres = listOf("Drama")), Title("b", "movie", "B", genres = listOf("Drama", "Crime"))))
        assertEquals("Drama", toGenres.first().first)
    }

    @Test fun fetchGoesFiveMinutesAheadWithinHalfTheCap() {
        val mb = 1024L * 1024
        assertEquals(720 * mb, spareBytes(180 * mb, 3 * mb, 2000 * mb, false))
        assertEquals(420 * mb, spareBytes(180 * mb, 3 * mb, 1200 * mb, false))
        // no bitrate known: twice the read-ahead
        assertEquals(128 * mb, spareBytes(128 * mb, 0, 2000 * mb, false))
        // no room, a small cap, or mobile data
        assertEquals(90 * mb, spareBytes(180 * mb, 3 * mb, 0, false))
        assertEquals(64 * mb, spareBytes(128 * mb, 3 * mb, 260 * mb, false))
        assertEquals(90 * mb, spareBytes(180 * mb, 3 * mb, 2000 * mb, true))
    }

    @Test fun aRollKeepsTwoMinutesBehindWithinAQuarterOfTheCap() {
        val mb = 1024L * 1024
        assertEquals(360 * mb, rewindBytes(3 * mb, 4096 * mb))
        assertEquals(1024 * mb, rewindBytes(9 * mb, 4096 * mb))
        assertEquals(128 * mb, rewindBytes(0, 4096 * mb))
        assertEquals(32 * mb, rewindBytes(9 * mb, 0))
        // Behind and ahead together leave room under the cap, or every roll would call for the next: 6GB free, 9MB/s.
        val cap = 4608 * mb
        assertTrue(rewindBytes(9 * mb, cap) + 540 * mb + spareBytes(540 * mb, 9 * mb, cap, false) <= cap * 3 / 4)
    }

    @Test fun aRollFreesOnlyThePiecesHeld() {
        val mb = 1024L * 1024
        val cuts = listOf(Cut(16 * mb, 80 * mb, 1 until 5), Cut(208 * mb, 240 * mb, 13 until 15))
        // Piece 3 is still coming in, 13 was never fetched.
        assertEquals(
            listOf(Cut(16 * mb, 48 * mb, 1..2), Cut(64 * mb, 80 * mb, 4..4), Cut(224 * mb, 240 * mb, 14..14)),
            heldCuts(cuts, setOf(1, 2, 4, 14), 0, 16 * mb),
        )
        // The file starts 8MB into piece 0 and ends within piece 2.
        assertEquals(listOf(Cut(0, 30 * mb, 0..2)), heldCuts(listOf(Cut(0, 30 * mb, 0..2)), setOf(0, 1, 2), 8 * mb, 16 * mb))
    }

    @Test fun rollCutsKeepOnlyTheWindowAndTail() {
        val mb = 1024L * 1024
        // 16MB pieces, a 1600MB file (pieces 0-99, tail from 98), keeping 68..200MB: the head stays,
        // pieces 1-3 go behind, 13-97 ahead.
        assertEquals(
            listOf(Cut(16 * mb, 64 * mb, 1 until 4), Cut(208 * mb, 1568 * mb, 13 until 98)),
            rollCuts(0, 1600 * mb, 68 * mb, 200 * mb, 98, 16 * mb),
        )
        // A file starting mid-piece: its head is the piece it shares, the cut ends on a piece boundary.
        assertEquals(listOf(Cut(8 * mb, 56 * mb, 1 until 4)), rollCuts(8 * mb, 1592 * mb, 60 * mb, 1560 * mb, 98, 16 * mb))
        // Too near the start, the window reaching the tail: nothing to free.
        assertEquals(emptyList<Cut>(), rollCuts(0, 1600 * mb, -12 * mb, 1590 * mb, 98, 16 * mb))
        // 2MB pieces: the head is four of them.
        assertEquals(listOf(Cut(8 * mb, 100 * mb, 4 until 50)), rollCuts(0, 1600 * mb, 100 * mb, 1590 * mb, 796, 2 * mb))
    }

    @Test fun besideCutsSpareOnlyTheSharedPieces() {
        val mb = 1024L * 1024
        // Kept episode's pieces span 1600..2224MB of the pack.
        val span = listOf(1600 * mb to 2224 * mb)
        // An episode well before it: all of it goes.
        assertEquals(null, besideCuts(0, 600 * mb, span))
        // The one before, ending inside its first piece: all but that share.
        assertEquals(listOf(0L to 590 * mb), besideCuts(1010 * mb, 600 * mb, span))
        // The one after, starting inside its last piece: all but that share.
        assertEquals(listOf(4 * mb to 600 * mb), besideCuts(2220 * mb, 600 * mb, span))
        // A subtitle wholly inside a shared piece: nothing goes.
        assertEquals(emptyList<Pair<Long, Long>>(), besideCuts(2221 * mb, 1 * mb, span))
        // The next episode with its head (next piece, 2224..2240) and its index piece (2800..2816) kept too.
        assertEquals(
            listOf(20 * mb to 580 * mb, 596 * mb to 600 * mb),
            besideCuts(2220 * mb, 600 * mb, span + listOf(2224 * mb to 2240 * mb, 2800 * mb to 2816 * mb)),
        )
    }

    @Test fun subtitleEncodings() {
        assertTrue(isUtf8("Où êtes-vous ? Привет".toByteArray()))
        assertFalse(isUtf8("Привет".toByteArray(charset("windows-1251"))))
        assertEquals(listOf("windows-1251", "windows-1256", "windows-1252"), listOf("RU_Film_2020", "Film.2020.arabic", "Film.2020").map(::oldCharset))
    }

    @Test fun subdlRows() {
        val subs = SubDl.toSubs(
            JSONArray()
                .put(JSONObject().put("release_name", "Film.2020.1080p").put("language", "en").put("url", "/subtitle/1.zip"))
                .put(JSONObject().put("name", "no url")),
        )
        assertEquals(1, subs.size)
        assertEquals("EN", subs[0].language)
        assertEquals("https://dl.subdl.com/subtitle/1.zip", subs[0].url)
        assertNull(subs[0].season)
    }

    @Test fun addonSubtitleRows() {
        val subs = toAddonSubs(
            JSONObject("""{"subtitles":[
                {"id":"1","url":"https://subs5.strem.io/a","lang":"eng","subtitleFileName":"Show.S01E01.720p.BluRay.x264-GROUP.srt","movieReleaseName":"Show.S01E01.720p.BluRay.x264-GROUP","season":1,"episode":1},
                {"id":"2","url":"https://subs5.strem.io/b","lang":"ger","subtitleFileName":"film_ger.srt","season":0,"episode":0},
                {"id":"3","lang":"eng"}
            ]}"""),
        )
        assertEquals(2, subs.size)
        assertEquals("EN", subs[0].language)
        assertEquals(1, subs[0].episode)
        // Three letters map to the app's codes; a film's 0/0 is no episode.
        assertEquals("DE", subs[1].language)
        assertEquals("film_ger", subs[1].release)
        assertNull(subs[1].season)
    }

    @Test fun subtitlesRanked() {
        fun sub(release: String, lang: String = "EN") = Sub(release, release, lang, "u/$release", null, null)
        val ranked = rankSubtitles(
            listOf(sub("Show.S01E01.1080p.WEB-OTHER"), sub("Show.S01E01.720p.BluRay.x264-GROUP"), sub("show.s01e01.720p.bluray.x264-group"), sub("Show.S01E01.FR", "FR")),
            "en",
            "Show.S01E01.720p.BluRay.x264-GROUP.mkv",
        )
        // English only, one per release, the release that matches the file first.
        assertEquals(listOf("Show.S01E01.720p.BluRay.x264-GROUP", "Show.S01E01.1080p.WEB-OTHER"), ranked.map { it.release })
        // No release named: each stays, as nothing says two of them are the same.
        assertEquals(2, rankSubtitles(listOf(sub("").copy(url = "a"), sub("").copy(url = "b")), "en", "Film.mkv").size)
        // None in the chosen language: every language, rather than nothing.
        assertEquals(listOf("FR", "EN"), rankSubtitles(listOf(sub("Film.WEB", "EN"), sub("Film.1080p.BluRay", "FR")), "HI", "Film.1080p.BluRay.mkv").map { it.language })
    }

    @Test fun historyRoundTrip() {
        val item = Item(
            uri = "magnet:?xt=urn:btih:abc", title = "Show.S01E02", at = 5, torrentName = "Show",
            files = listOf(StoredFile(0, "Show.S01E02.mkv", 100, true, false, "Show/Show.S01E02.mkv")),
            lastFileIndex = 0, positions = mapOf(0 to 30.0), durations = mapOf(0 to 60.0),
            subtitles = mapOf(0 to listOf(SavedSub("/x.srt", "EN"))), imdb = "tt1", kind = "tv", titleName = "Show · S01E02", seeders = 84,
        )
        val back = Item.from(JSONObject(item.toJson().toString()))
        assertEquals(item, back)
        assertEquals(0.5, back.ratio, 1e-9)
        // The Expo build's JSON, as AsyncStorage held it.
        val legacy = Item.from(JSONObject("""{"uri":"u","title":"t","at":1,"positions":{"3":12.5},"durations":{"3":100}}"""))
        assertEquals(12.5, legacy.positions[3])
        assertNull(legacy.lastFileIndex)
        assertNull(legacy.seeders)
    }

    @Test fun trailersAndSorting() {
        assertEquals("abc", trailerOf(JSONObject("""{"trailerStreams":[{"ytId":"abc"}],"trailers":[{"type":"Trailer","source":"old"}]}""")))
        assertEquals("old", trailerOf(JSONObject("""{"trailers":[{"type":"Clip","source":"clip"},{"type":"Trailer","source":"old"}]}""")))
        assertNull(trailerOf(JSONObject("{}")))
        val t = listOf(Title("tt1", "movie", "b", year = "2001", rating = "7.1"), Title("tt2", "movie", "a"), Title("tt3", "movie", "C", year = "2020–2022", rating = "8"))
        assertEquals(listOf("tt3", "tt1", "tt2"), sortTitles(t, Sort.RATING).map { it.imdb })
        assertEquals(listOf("tt3", "tt1", "tt2"), sortTitles(t, Sort.YEAR).map { it.imdb })
        assertEquals(listOf("tt2", "tt1", "tt3"), sortTitles(t, Sort.TITLE).map { it.imdb })
        assertEquals(t, sortTitles(t, Sort.POPULAR))
    }

    @Test fun languages() {
        val tracks = listOf(Track(1, "Track 1 - [Japanese]"), Track(2, "English (Forced)"), Track(3, "English - SDH"), Track(4, "Director's commentary - it is"))
        assertEquals(3, trackForLang(tracks, "EN")?.id)
        assertEquals(1, trackForLang(tracks, "JA")?.id)
        assertNull(trackForLang(tracks, "IT"))
        assertEquals(2, trackForLang(listOf(Track(2, "eng forced")), "EN")?.id)
        assertEquals("Portuguese (Brazil)", langName("BR_PT"))
        // Three close languages, each found by its own name or code and never taken for another.
        val balkan = listOf(Track(1, "Hrvatski"), Track(2, "srp"), Track(3, "Track 3 - [Bosnian]"), Track(4, "Српски (Forced)"))
        assertEquals(1, trackForLang(balkan, "HR")?.id)
        assertEquals(2, trackForLang(balkan, "SR")?.id)
        assertEquals(3, trackForLang(balkan, "BS")?.id)
        assertEquals(4, trackForLang(listOf(Track(4, "Српски")), "SR")?.id)
        assertEquals("Croatian", langName("HR"))
    }

    /** The switch to the other player mid-film: what was on stays on, whatever that one calls and numbers it. */
    @Test fun sameTrackInTheOtherPlayer() {
        val media3 = listOf(Track(0, "English"), Track(1, "Spanish"), Track(2, "EN Film"))
        val vlc = listOf(Track(3, "English - [English]"), Track(4, "Spanish - [Spanish]"), Track(7, "EN Film"))
        assertEquals(4, sameTrack(media3, 1, vlc)?.id)
        assertEquals(7, sameTrack(media3, 2, vlc)?.id)
        assertNull(sameTrack(media3, -1, vlc))
        // Listed so far: not it yet. Then a list the first is missing from.
        assertNull(sameTrack(media3, 0, listOf(Track(1, "Track 1"))))
        assertEquals(4, sameTrack(media3, 1, listOf(vlc[1], vlc[2]))?.id)
    }

    @Test fun kidsFilter() {
        val family = setOf("tt0114709")
        // Toy Story: Cinemeta cuts its genres to three, none of them Family; the Family catalogue still has it.
        val toyStory = Title("tt0114709", "movie", "Toy Story", genres = listOf("Animation", "Adventure", "Comedy"))
        val paddington = Title("tt1109624", "movie", "Paddington", genres = listOf("Adventure", "Comedy", "Family"))
        val sausageParty = Title("tt1700841", "movie", "Sausage Party", genres = listOf("Animation", "Adventure", "Comedy"))
        assertTrue(allows(toyStory, kids = true, family = family))
        assertTrue(allows(paddington, kids = true, family = family))
        // Animated and a comedy, but not a family film: kept out.
        assertFalse(allows(sausageParty, kids = true, family = family))
        assertTrue(allows(sausageParty, kids = false, family = family))
        // Before the family list arrives, only what says Family itself gets through.
        assertFalse(allows(toyStory, kids = true, family = emptySet()))
    }

    @Test fun backupFiles() {
        val good = """{"app":"watchly","version":1,"data":{"saved":"[]","settings":"{\"prepareMb\":4}","intros":"not json","bogus":"[]"}}"""
        assertEquals(listOf("saved" to "[]", "settings" to "{\"prepareMb\":4}"), Backup.parse(good))
        // What was ticked watched, and Home's own order, come along too.
        assertEquals(3, Backup.parse("""{"app":"watchly","data":{"marked-watched":"{}","homeOrder":"[]","homeHidden":"[]"}}""").size)
        for (bad in listOf("nope", """{"app":"other","data":{}}""", """{"app":"watchly","data":{"intros":"x"}}""")) {
            assertTrue(runCatching { Backup.parse(bad) }.isFailure)
        }
    }

    @Test fun newEpisodeCounts() {
        fun ep(s: Int, e: Int, released: String?) = Episode("$s:$e", s, e, "E$e", null, null, released)
        val now = java.text.SimpleDateFormat("yyyy-MM-dd").parse("2026-06-01")!!.time
        val show = Title("tt9", "tv", "Show", episodes = listOf(ep(0, 1, "2020-01-01"), ep(1, 1, "2026-01-01"), ep(1, 2, "2026-05-01"), ep(1, 3, "2026-09-01"), ep(1, 4, null)))
        assertEquals(2, NewEpisodes.airedCount(show, now))
        val (first, base) = NewEpisodes.compare(listOf(show), emptyMap(), now)
        assertTrue(first.isEmpty())
        assertEquals(2, base["tt9"])
        val (later, _) = NewEpisodes.compare(listOf(show), mapOf("tt9" to 1), now)
        assertEquals(1, later.single().count)
        // The newest to have aired: not the one listed ahead of its date, nor a special.
        assertEquals(2, NewEpisodes.latestAired(show, now)?.episode)
        assertNull(NewEpisodes.latestAired(Title("tt8", "tv", "Soon", episodes = listOf(ep(1, 1, "2027-01-01"))), now))
    }

    @Test fun subtitleSync() {
        val srt = "1\n00:00:05,000 --> 00:00:07,000\nHello\n\n2\n00:01:02,500 --> 00:01:04,000\nBye\n"
        assertEquals(listOf(5_000L, 62_500L), SubtitleSync.starts(srt))
        assertEquals(listOf(62_500L), SubtitleSync.starts("WEBVTT\n\n01:02.500 --> 01:04.000\nHi"))
        assertEquals(listOf(62_500L, 3_723_450L), SubtitleSync.starts("[Events]\nDialogue: 0,0:01:02.50,0:01:05.00,Default,,0,0,0,,Hi\nDialogue: 0,1:02:03.45,1:02:05.00,Default,,0,0,0,,Yo"))
        val starts = SubtitleSync.starts(srt)
        // The line says 62.5 s; pressed at 65 s, less a quarter second of reaction, it was heard at 64.75 s.
        assertEquals(2_250L, SubtitleSync.match(starts, pressMs = 65_000, delayMs = 0)!!.delayMs)
        // Already shifted by 2 s (lines show at 7 s and 64.5 s) and pressed again at 67 s: the delay is
        // worked out afresh against the line the press was nearest, not added to the old one.
        assertEquals(4_250L, SubtitleSync.match(starts, pressMs = 67_000, delayMs = 2_000)!!.delayMs)
        // Tapped again and again for one line: the line already moved is not taken again, so the
        // delay does not grow by the time between taps.
        val first = SubtitleSync.match(starts, pressMs = 65_000, delayMs = 0)!!
        val again = SubtitleSync.match(starts, pressMs = 65_400, delayMs = first.delayMs, anchored = first.lineMs)
        assertTrue(again == null || again.lineMs != first.lineMs)
        // Pressed in the middle of nowhere: no line within reach.
        assertNull(SubtitleSync.match(starts, pressMs = 200_000, delayMs = 0))
        assertNull(SubtitleSync.match(emptyList(), 5_000, 0))
    }

    @Test fun runnableInRelease() {
        val files = listOf(
            "Movie.2020.1080p/Movie.2020.1080p.mkv", "Movie.2020.1080p/Codec Installer.exe", "Movie.2020.1080p/Play.LNK",
            "Movie.2020.1080p/Movie.mp4.exe. ", "Movie.2020.1080p/subs/English.srt", "Movie.2020.1080p/Sample.mp4", "app.apk",
            "Movie.2020.1080p/More films.url",
        )
        assertEquals(
            listOf("Movie.2020.1080p/Codec Installer.exe", "Movie.2020.1080p/Play.LNK", "Movie.2020.1080p/Movie.mp4.exe. ", "app.apk"),
            runnableFiles(files),
        )
        assertEquals(null, runnableWarning(emptyList()))
        assertTrue(runnableWarning(runnableFiles(files))!!.contains("Codec Installer.exe, Play.LNK and 2 more"))
    }

    @Test fun watchStats() {
        val fmt = java.text.SimpleDateFormat("yyyy-MM-dd")
        val now = fmt.parse("2026-11-14")!!.time + 12 * 3600_000L
        val h = 3600.0
        val log = WatchLog.Log(
            base = 10 * h,
            days = mapOf(
                "2025-12-31" to mapOf("tt1" to 5 * h),
                "2026-03-02" to mapOf("tt1" to 2 * h, "tt2" to 1 * h),
                "2026-11-12" to mapOf("tt2" to 1 * h),
                "2026-11-13" to mapOf("tt2" to 2 * h),
                "2026-11-14" to mapOf("tt3" to 0.5 * h),
            ),
            titles = mapOf("tt1" to WatchLog.Seen("A", "tv"), "tt2" to WatchLog.Seen("B", "movie"), "tt3" to WatchLog.Seen("C", "movie")),
        )
        val s = WatchStats.of(log, now)
        assertEquals(10 + 5 + 3 + 1 + 2 + 0.5, s.allTime / h, 1e-9)
        // Last year's evening is not this year's.
        assertEquals(6.5, s.thisYear / h, 1e-9)
        assertEquals(3.5, s.thisMonth / h, 1e-9)
        assertEquals("B", s.top.first().first)
        assertEquals(1, s.shows)
        assertEquals(2, s.films)
        // 12th, 13th and 14th in a row, ending today.
        assertEquals(3, s.streak)
        assertEquals(3, s.longestStreak)
        assertEquals(5, s.activeDays)
        // A series is counted as itself, not as the episode its history entry is named for.
        assertEquals("The Mentalist", WatchLog.showName("The Mentalist · S04E09"))
        assertEquals("Dune · Part Two", WatchLog.showName("Dune · Part Two"))
        // Cinemeta's "1 min" for a series is not a runtime; a real one is kept as it came.
        assertFalse(plausibleRuntime("1 min"))
        assertTrue(plausibleRuntime("43 min"))
        assertTrue(plausibleRuntime("2h 10min"))
        assertEquals("3h 05m", WatchStats.hours(3 * h + 5 * 60))
        assertEquals("42m", WatchStats.hours(42 * 60.0))

        // The accounts' watches: tt2 was timed here and tt9 played here, so neither counts again; tt4 is a film finished
        // on the 13th, tt5 a series with three episodes and no date (all time only).
        val accounts = StremioLibrary(
            films = setOf("tt2", "tt4", "tt9"),
            episodes = mapOf("tt5" to setOf(Ep(1, 1), Ep(1, 2), Ep(1, 3))),
            seen = listOf(Seen("tt4", "Film Four", null, "movie", "")),
            finishedAt = mapOf("tt4" to fmt.parse("2026-11-13")!!.time + 3600_000L),
        )
        val (merged, estimated) = AccountWatches.merge(log, accounts, played = setOf("tt9"))
        assertEquals(AccountWatches.FILM_SECONDS + 3 * AccountWatches.EPISODE_SECONDS, estimated, 1e-9)
        val all = AccountWatches.stats(log, merged, now)
        assertEquals(s.allTime + estimated, all.allTime, 1e-9)
        assertEquals(s.thisMonth + AccountWatches.FILM_SECONDS, all.thisMonth, 1e-9)
        assertEquals("Film Four", merged.titles["tt4"]?.name)
        assertEquals("tt5", merged.titles["tt5"]?.name)
        // tt5 has no day, so it is all time only, not one of this year's series.
        assertEquals(s.shows, all.shows)
        assertEquals(s.films + 1, all.films)
        // Streaks stay as this device timed them.
        assertEquals(s.streak, all.streak)
        assertEquals(s.activeDays, all.activeDays)
    }

    @Test fun aStreakIsTheSameEastAndWestOfLondon() {
        val was = java.util.TimeZone.getDefault()
        try {
            for (zone in listOf("Asia/Kolkata", "America/New_York", "UTC")) {
                java.util.TimeZone.setDefault(java.util.TimeZone.getTimeZone(zone))
                val now = java.text.SimpleDateFormat("yyyy-MM-dd").parse("2026-11-14")!!.time + 12 * 3600_000L
                val log = WatchLog.Log(0.0, mapOf("2026-11-13" to mapOf("tt1" to 3600.0), "2026-11-14" to mapOf("tt1" to 3600.0)), mapOf("tt1" to WatchLog.Seen("A", "tv")))
                assertEquals(zone, 2, WatchStats.of(log, now).streak)
            }
        } finally {
            java.util.TimeZone.setDefault(was)
        }
    }

    @Test fun localVideos() {
        assertTrue(isLocalVideo("/storage/emulated/0/Movies/Watchly/Show/a.mkv"))
        assertTrue(isLocalVideo("file:///storage/x.MP4"))
        assertFalse(isLocalVideo("/data/user/0/app/files/imported/a.torrent"))
        assertFalse(isLocalVideo("magnet:?xt=urn:btih:abc&dn=a.mkv"))
    }

    @Test fun castAndAwards() {
        val answer = JSONObject(
            """{"query":{"pages":{"123":{"title":"Simon Baker","description":"Australian actor (born 1969)",
               "thumbnail":{"source":"https://upload.wikimedia.org/a/200px-Simon_Baker.jpg"}}}}}""",
        )
        assertEquals("https://upload.wikimedia.org/a/200px-Simon_Baker.jpg", photoFrom(answer))
        // Not a performer's page — a disambiguation or another person with the name — and a page with no picture.
        assertNull(photoFrom(JSONObject("""{"query":{"pages":{"1":{"title":"Simon Baker","description":"Topics referred to by the same term","thumbnail":{"source":"https://x/t.jpg"}}}}}""")))
        assertNull(photoFrom(JSONObject("""{"query":{"pages":{"2":{"title":"A","description":"American actress"}}}}""")))
        assertNull(photoFrom(JSONObject("""{"query":{"pages":{"-1":{"title":"Nobody","missing":""}}}}""")))

        assertEquals(Awards("Nominated for 1 Primetime Emmy", 4, 16), awardsOf("Nominated for 1 Primetime Emmy. 4 wins & 16 nominations total"))
        assertEquals(Awards("Won 2 Oscars", 120, 200), awardsOf("Won 2 Oscars. 120 wins & 200 nominations total"))
        assertEquals(Awards(null, 1, 3), awardsOf("1 win & 3 nominations"))
    }

    @Test fun siteRatings() {
        val json = """{"ratings":[{"source":"imdb","value":8.1},{"source":"metacritic","value":74},{"source":"tomatoes","value":93},
            {"source":"letterboxd","value":3.9},{"source":"trakt","value":null},{"source":"popcorn","value":0}]}"""
        assertEquals(
            listOf("Rotten Tomatoes" to "93%", "Metacritic" to "74", "Letterboxd" to "3.9"),
            parseMdblistRatings(json).map { it.site to it.score },
        )
        assertEquals(emptyList<SiteRating>(), parseMdblistRatings("not json"))
    }

    @Test fun onePerTitle() {
        val items = listOf(
            Item("a", "Show.S01E01.720p", at = 1, imdb = "tt1", titleName = "Show · S01E01"),
            Item("b", "Show.S01E02.1080p", at = 5, imdb = "tt1", titleName = "Show · S01E02"),
            Item("c", "Film.2020", at = 3, titleName = "Film"),
            Item("d", "Film.2020.REPACK", at = 4, titleName = "film"),
            Item("magnet:x", "Unknown", at = 2),
        )
        assertEquals(listOf("b", "d", "magnet:x"), latestPerTitle(items).map { it.uri })
    }

    @Test fun anotherReleaseResumes() {
        fun f(name: String) = listOf(StoredFile(0, name, 1, true, false, name))
        val first = Item("a", "Film.720p", at = 1, imdb = "tt5", files = f("Film.720p.mkv"), lastFileIndex = 0, positions = mapOf(0 to 600.0), durations = mapOf(0 to 6000.0))
        val second = Item("b", "Film.1080p", at = 2, imdb = "tt5")
        // The newer release, opened and never started, does not hide the first.
        assertEquals("a", latestPerTitle(listOf(first, second)).single().uri)
        assertEquals(600.0 to 6000.0, carryOver(listOf(first, second), second, "Film.1080p.mkv"))
        // A series carries only to the same episode.
        val ep1 = Item("c", "Show.S01E01", at = 1, imdb = "tt6", files = f("Show.S01E01.mkv"), lastFileIndex = 0, positions = mapOf(0 to 300.0))
        val pack = Item("d", "Show.S01", at = 2, imdb = "tt6")
        assertEquals(300.0 to null, carryOver(listOf(ep1, pack), pack, "Show.S01E01.1080p.mkv"))
        assertNull(carryOver(listOf(ep1, pack), pack, "Show.S01E02.mkv"))
        // Anime by its bare number: 1125 does not start where 1124 was left; another copy of 1124 does.
        val e1124 = Item("e", "[Group] One Piece - 1124 (1080p)", at = 3, imdb = "tt8", kind = "tv", files = f("[Group] One Piece - 1124 (1080p).mkv"), lastFileIndex = 0, positions = mapOf(0 to 1300.0))
        val next = Item("g", "[Other-group] One Piece - 1125", at = 4, imdb = "tt8", kind = "tv")
        assertNull(carryOver(listOf(e1124, next), next, "[Other-group] One Piece - 1125 [1080p].mkv"))
        assertEquals(1300.0 to null, carryOver(listOf(e1124, next), next, "[Other-group] One Piece - 1124 [1080p].mkv"))
        // Watched through: start the new copy from the top.
        assertNull(carryOver(listOf(first.copy(positions = mapOf(0 to 5900.0)), second), second, "Film.1080p.mkv"))
        // One spot per title: a release left at 10 min loses to another played since, at 40 min — and wins over an older one.
        val old = Item("h", "Film.720p", at = 9, imdb = "tt9", files = f("Film.720p.mkv"), lastFileIndex = 0, positions = mapOf(0 to 600.0), played = mapOf(0 to 100L))
        val newer = Item("i", "Film.1080p", at = 5, imdb = "tt9", files = f("Film.1080p.mkv"), lastFileIndex = 0, positions = mapOf(0 to 2400.0), played = mapOf(0 to 200L))
        assertEquals(2400.0 to null, carryOver(listOf(old, newer), old, "Film.720p.mkv", old.playedAt(0)))
        assertNull(carryOver(listOf(old, newer), newer, "Film.1080p.mkv", newer.playedAt(0)))
        // A pack's episode counts, not only the file it played last.
        val pack2 = Item("j", "Show.S01", at = 1, imdb = "tt6", files = f("Show.S01E01.mkv") + StoredFile(1, "Show.S01E02.mkv", 1, true, false, null), lastFileIndex = 1, positions = mapOf(0 to 120.0, 1 to 50.0))
        assertEquals(120.0 to null, carryOver(listOf(pack2, pack), pack, "Show.S01E01.1080p.mkv"))
        // Continue Watching shows the release played last, not the one opened last.
        assertEquals("i", latestPerTitle(listOf(old, newer)).single().uri)
    }

    @Test fun episodesWatched() {
        val files = listOf(StoredFile(0, "Show.S01E01.mkv", 1, true, false, null), StoredFile(1, "Show.S01E02.mkv", 1, true, false, null))
        val pack = Item("a", "Show.S01", at = 1, imdb = "tt6", files = files, positions = mapOf(0 to 1200.0, 1 to 600.0), durations = mapOf(0 to 1200.0, 1 to 2400.0))
        val single = Item("b", "Show.S01E02", at = 2, imdb = "tt6", files = listOf(StoredFile(0, "Show.S01E02.720p.mkv", 1, true, false, null)), positions = mapOf(0 to 1800.0), durations = mapOf(0 to 2400.0))
        val other = Item("c", "Other.S01E01", at = 3, imdb = "tt7", files = listOf(files[0]), positions = mapOf(0 to 10.0), durations = mapOf(0 to 100.0))
        // The furthest release wins; another show's history stays out.
        assertEquals(mapOf(Ep(1, 1) to 1.0, Ep(1, 2) to 0.75), episodeProgress(listOf(pack, single, other), "tt6"))

        // An addon's link names no episode: the one it was played as places it.
        val link = Item("https://debrid.example/x", "1080p", at = 4, imdb = "tt6", titleName = "Show · S01E03", files = listOf(StoredFile(0, "1080p", 1, true, false, "1080p")), positions = mapOf(0 to 2300.0), durations = mapOf(0 to 2400.0))
        assertEquals(2300.0 / 2400.0, episodeProgress(listOf(link), "tt6")[Ep(1, 3)]!!, 1e-9)
        // A pack's file with no episode in its name isn't put on the episode the pack was opened for.
        val extras = Item("d", "Show.S01", at = 5, imdb = "tt6", titleName = "Show · S01E01", files = files + StoredFile(2, "Featurette.mkv", 1, true, false, null), positions = mapOf(2 to 100.0), durations = mapOf(2 to 100.0))
        assertEquals(emptyMap<Ep, Double>(), episodeProgress(listOf(extras), "tt6"))
        // Anime named by the number through the show: placed among the series' episodes.
        val eps = listOf(Episode("tt8:1:1", 1, 1, "One", null, null, null), Episode("tt8:1:2", 1, 2, "Two", null, null, null), Episode("tt8:2:1", 2, 1, "Three", null, null, null))
        val anime = Item("e", "Anime - 03", at = 6, imdb = "tt8", files = listOf(StoredFile(0, "[Group] Anime - 03 [1080p].mkv", 1, true, false, null)), positions = mapOf(0 to 1400.0), durations = mapOf(0 to 1400.0))
        assertEquals(mapOf(Ep(2, 1) to 1.0), episodeProgress(listOf(anime), "tt8", episodes = eps))
    }

    @Test fun introWindow() {
        val intro = Intro(60.0, 150.0)
        assertFalse(intro.covers(57.0))
        assertTrue(intro.covers(58.0))
        assertTrue(intro.covers(148.9))
        assertFalse(intro.covers(149.0))
    }

    @Test fun introDbAnswer() {
        assertEquals(Intro(445.0, 466.5), parseIntroDb("""{"imdb_id":"tt1","season":1,"episode":2,"intro":{"start_sec":445,"end_sec":466.5},"recap":{"start_sec":0,"end_sec":79}}"""))
        // Milliseconds only.
        assertEquals(Intro(60.0, 90.0), parseIntroDb("""{"intro":{"start_sec":null,"start_ms":60000,"end_ms":90000}}"""))
        // A recap but no intro, an empty window, junk.
        assertNull(parseIntroDb("""{"recap":{"start_sec":0,"end_sec":79}}"""))
        assertEquals(Intro(0.0, 79.0, recap = true), parseIntroDb("""{"intro":null,"recap":{"start_sec":0,"end_sec":79}}""", recap = true))
        assertNull(parseIntroDb("""{"intro":{"start_sec":5,"end_sec":79},"recap":null}""", recap = true))
        assertNull(parseIntroDb("""{"intro":{"start_sec":90,"end_sec":90}}"""))
        assertNull(parseIntroDb("not json"))
    }

    @Test fun pressMePicksWhatWasAskedFor() {
        val from = listOf("tt1", "tt2", "tt3").map { Title(it, "movie", it) }
        // A skipped one stays away until all have been shown, and then the last is not the first again.
        repeat(40) {
            val shown = mutableListOf<String>()
            val picked = List(4) { PressMe.pick(from, shown)!!.imdb }
            assertEquals(3, picked.take(3).toSet().size)
            assertTrue(picked[3] != picked[2])
        }
        // The only one there is, again; nothing from nothing.
        assertEquals("tt1", PressMe.pick(from.take(1), mutableListOf("tt1"))!!.imdb)
        assertNull(PressMe.pick(emptyList(), mutableListOf("tt1")))
        val t = Title("tt1", "tv", "x", year = "2019–2022", rating = "7.4")
        assertTrue(PressMe.fits(t, null, null) && PressMe.fits(t, 7.0, 2010))
        assertFalse(PressMe.fits(t, 8.0, null) || PressMe.fits(t, null, 2020))
        // Unrated is not "7 or more"; undated is of no decade; all before 1990 is one.
        assertFalse(PressMe.fits(t.copy(rating = null), 6.0, null) || PressMe.fits(t.copy(year = null), null, 0))
        assertTrue(PressMe.fits(t.copy(year = "1972"), null, 0))
        // Anime hasn't every genre: one it lacks is dropped, one it has is kept.
        PressMe.genres = setOf("War")
        PressMe.ask(PressMe.ANIME)
        assertTrue(PressMe.genres.isEmpty())
        // The page's buttons, by their words: only one that leaves something out is on.
        PressMe.filters[2].pick("IMDb 8+")
        assertEquals(8.0, PressMe.atLeast)
        assertEquals(listOf("Anime", "Any genre", "IMDb 8+", "Any year"), PressMe.filters.map { it.now })
        assertEquals(listOf(false, false, true, false), PressMe.filters.map { it.on })
        PressMe.filters[2].pick("Any rating")
        assertNull(PressMe.atLeast)
        // Several genres: ticked one by one, unticked by the same press, and Any genre unticks them all.
        listOf("Drama", "Horror", "Comedy", "Horror").forEach { PressMe.filters[1].pick(it) }
        assertEquals(setOf("Drama", "Comedy"), PressMe.filters[1].picked)
        assertEquals("Drama +1", PressMe.filters[1].now)
        PressMe.filters[1].pick("Any genre")
        assertEquals(setOf("Any genre"), PressMe.filters[1].picked)
        PressMe.genres = setOf("Comedy")
        PressMe.ask("movie")
        assertEquals(setOf("Comedy"), PressMe.genres)
        // Two genres: a title with both, not one of them.
        val both = t.copy(genres = listOf("Drama", "Horror", "Comedy"))
        assertTrue(PressMe.hasAll(both, setOf("Horror", "Comedy")))
        assertFalse(PressMe.hasAll(both, setOf("Horror", "War")))
        assertTrue(PressMe.hasAll(t, emptySet()) && PressMe.hasAll(t, setOf("War")))
    }

    @Test fun plainPosterIsTheFirstWithoutWords() {
        assertEquals("https://image.tmdb.org/t/p/w780/a.jpg", parsePlainPoster("""{"id":1,"posters":[{"iso_639_1":null,"file_path":"/a.jpg"},{"file_path":"/b.jpg"}]}"""))
        assertNull(parsePlainPoster("""{"id":1,"posters":[]}"""))
    }

    @Test fun theIntroDbAnswer() {
        assertEquals(Intro(314.528, 331.101), parseTheIntroDb("""{"tmdb_id":1396,"intro":[{"start_ms":314528,"end_ms":331101}],"credits":[{"start_ms":2847619,"end_ms":null}]}"""))
        // A film's logos: from the very start.
        assertEquals(Intro(0.0, 38.0), parseTheIntroDb("""{"type":"movie","intro":[{"start_ms":null,"end_ms":38000}]}"""))
        assertEquals(Intro(0.0, 65.0, recap = true), parseTheIntroDb("""{"recap":[{"start_ms":null,"end_ms":65000}]}""", recap = true))
        // Only credits, an intro with no end, junk.
        assertNull(parseTheIntroDb("""{"credits":[{"start_ms":3426502,"end_ms":null}]}"""))
        assertNull(parseTheIntroDb("""{"intro":[{"start_ms":5000,"end_ms":null}]}"""))
        assertNull(parseTheIntroDb("""{"intro":[]}"""))
        assertNull(parseTheIntroDb("not json"))
    }

    @Test fun continuesFromLastWatched() {
        val eps = (1..3).flatMap { s -> (1..4).map { e -> Episode("x:$s:$e", s, e, "", null, null, null) } }
        val show = Title("tt9", "tv", "Show", episodes = eps)
        fun played(name: String, at: Double, of: Double, time: Long) =
            Item(name, name, at = time, imdb = "tt9", files = listOf(StoredFile(0, "$name.mkv", 1, true, false, null)), lastFileIndex = 0, positions = mapOf(0 to at), durations = mapOf(0 to of))
        // Seasons 1 and 2 seen, S3E3 finished last: S3E4 is next, not S1E1.
        val seen = listOf(played("Show.S01E02", 1000.0, 1000.0, 1), played("Show.S03E03", 990.0, 1000.0, 3), played("Show.S02E04", 1000.0, 1000.0, 2))
        assertEquals("x:3:4", continueEpisode(show, seen)?.id)
        // Left part-way: that one again.
        assertEquals("x:3:3", continueEpisode(show, listOf(played("Show.S03E03", 300.0, 1000.0, 5)))?.id)
        // A season's last episode leads into the next season; the show's last leads nowhere.
        assertEquals("x:3:1", continueEpisode(show, listOf(played("Show.S02E04", 1000.0, 1000.0, 1)))?.id)
        assertNull(continueEpisode(show, listOf(played("Show.S03E04", 1000.0, 1000.0, 1))))
        assertNull(continueEpisode(show, emptyList()))
        // Left at the end credits (85%): watched, so Play goes on to the next.
        assertEquals("x:3:4", continueEpisode(show, listOf(played("Show.S03E03", 850.0, 1000.0, 5)))?.id)
    }

    @Test fun addonPicksTheFile() {
        fun f(i: Int, name: String, video: Boolean = true) = TorrentFile(i, "One Piece 700-750/$name", name, 1_000_000L + i, video, false)
        val batch = listOf(f(0, "[Group] One Piece - 722 (1080p).mkv"), f(1, "[Group] One Piece - 723 (1080p).mkv"), f(2, "[Group] One Piece - 724 (1080p).mkv"))
        // Our count through the show says 722; the addon searched out 723's file: the addon's wins.
        assertEquals(1, pickEpisodeFile(batch, pickTag(21, 30, 722), Ep(21, 30), 1))
        // No index from the addon, or one that isn't a video: by name, as before.
        assertEquals(0, pickEpisodeFile(batch, pickTag(21, 30, 722), Ep(21, 30), null))
        assertEquals(0, pickEpisodeFile(batch + f(3, "info.nfo", video = false), pickTag(21, 30, 722), Ep(21, 30), 3))
        // A name that says this very S/E beats an index that points elsewhere.
        val pack = listOf(TorrentFile(0, "Show.S01/Show.S01E01.mkv", "Show.S01E01.mkv", 5, true, false), TorrentFile(1, "Show.S01/Show.S01E02.mkv", "Show.S01E02.mkv", 5, true, false))
        assertEquals(1, pickEpisodeFile(pack, pickTag(1, 2, null), Ep(1, 2), 0))
        // A film: the file the addon meant.
        assertEquals(1, pickEpisodeFile(pack, null, null, 1))
    }

    @Test fun seasonalAnime() {
        // Two seasons of 12.
        val eps = (1..2).flatMap { s -> (1..12).map { e -> Episode("a:$s:$e", s, e, "", null, null, null) } }
        // "S2 - 05", or "- 05" in a season 2 folder, is the fifth of season 2 — not the fifth of the show.
        assertEquals("a:2:5", episodeOfFile(eps, "[Group] Show S2 - 05 (1080p) [ABCD1234].mkv")?.id)
        assertEquals("a:2:5", episodeOfFile(eps, "[Group] Show - 05 (1080p).mkv", folder = "Show Season 2")?.id)
        // Counted through the show: past season 2's end, or no season said.
        assertEquals("a:2:5", episodeOfFile(eps, "Show S2 [17]")?.id)
        assertEquals("a:1:5", episodeOfFile(eps, "[Group] Show - 05.mkv")?.id)

        // An addon's link named by its quality is the episode it was played as.
        val link = Item("https://d.example/x", "1080p", at = 1, imdb = "tt5", titleName = "Show · S02E03", files = listOf(StoredFile(0, "1080p", 1, true, false, "1080p")), lastFileIndex = 0, positions = mapOf(0 to 1250.0), durations = mapOf(0 to 1420.0))
        assertEquals(Ep(2, 3), link.episodeAt(0, eps))
        // Stopped at the ending song (88%): ticked, told to Stremio as watched, and Play goes on to the next.
        assertTrue(episodeProgress(listOf(link), "tt5", episodes = eps)[Ep(2, 3)]!! >= WATCHED_AT)
        assertEquals("a:2:4", continueEpisode(Title("tt5", "tv", "Show", episodes = eps), listOf(link))?.id)
        assertEquals(setOf(Ep(2, 3)), localWatched(listOf(link)).episodes["tt5"])

        // A season pack whose files go by number, the season only in the pack's name: "S01" over "- 02".
        val folder = "[Group] Cyberpunk Edgerunners S01 v2 [BD 1080p HEVC x265 10bit Opus 5.1]"
        val packFiles = (1..10).map { n -> "[Group] Cyberpunk Edgerunners - %02d [BD 1080p HEVC x265 10bit Opus 5.1].mkv".format(n) }
            .mapIndexed { i, name -> StoredFile(i, name, 1, true, false, "$folder/$name") }
        val pack = Item("magnet:?xt=urn:btih:ab&dn=E02", folder, at = 7, imdb = "tt5", torrentName = folder, titleName = "Cyberpunk: Edgerunners · S01E02", files = packFiles, lastFileIndex = 1, positions = mapOf(1 to 1430.0), durations = mapOf(1 to 1490.0))
        assertEquals(mapOf(Ep(1, 2) to 1430.0 / 1490.0), episodeProgress(listOf(pack), "tt5", episodes = eps))
        // The same pack as it really names them: a fixed re-release's "v2" right on the S/E.
        val v2 = pack.copy(files = packFiles.map { it.copy(name = it.name.replace(Regex("- (\\d+)"), "- S01E$1v2")) })
        assertEquals("[Group] Cyberpunk Edgerunners - S01E02v2 [BD 1080p HEVC x265 10bit Opus 5.1].mkv", v2.files!![1].name)
        assertEquals(Ep(1, 2), parseEpisode(v2.files!![1].name))
        assertEquals(mapOf(Ep(1, 2) to 1430.0 / 1490.0), episodeProgress(listOf(v2), "tt5", episodes = eps))
        assertEquals(Scope.EPISODE, scopeOf("Show - S01E02v2 [1080p]"))
        assertEquals(1, seasonSaid("Show - S01E02v2 [1080p]"))
    }

    @Test fun episodeLabels() {
        // Two seasons of 60: S2E5 is episode 65 through the show.
        val eps = (1..2).flatMap { s -> (1..60).map { e -> Episode("x:$s:$e", s, e, "", null, null, null) } }
        val anime = Title("x", "tv", "Long Show", genres = listOf(ANIME_GENRE), episodes = eps)
        assertEquals("Episode 65", episodeLabel(anime, 2, 5))
        assertEquals("S2:E5", episodeLabel(anime.copy(genres = listOf("Drama")), 2, 5))
        assertEquals("S2:E5", episodeLabel(null, 2, 5))
        assertEquals("Episode 65", fileEpisodeLabel(anime, "Long.Show.S02E05.1080p.mkv"))
        assertEquals("Episode 1071", fileEpisodeLabel(null, "[Group] One Piece - 1071 (1080p).mkv"))
        assertNull(fileEpisodeLabel(Title("y", "movie", "Film"), "[Group] One Piece - 1071 (1080p).mkv"))
    }

    @Test fun aSeriesCardOffersOnlyTheEpisodeItWasLeftOnOnceARelease() {
        fun ep(uri: String, name: String, file: String, at: Long) =
            Item(uri, name, at = at, imdb = "tt9", kind = "tv", torrentName = name, files = listOf(StoredFile(0, file, 1, true, false, null)), lastFileIndex = 0)
        val e14 = ep("a", "[Group] Show S02", "Show.S02E14.mkv", 5)
        val e14again = ep("b", "[Group] Show S02", "Show.S02E14.mkv", 4)
        val e14other = ep("c", "Show S02E14 1080p", "Show.S02E14.mkv", 3)
        val e12 = ep("d", "Show S02E12 1080p", "Show.S02E12.mkv", 2)
        val history = listOf(e14, e14again, e14other, e12)
        assertEquals(listOf("a", "c"), releaseChoices(history, e14).map { it.uri })
        // Each episode its own torrent: nothing to ask, the card plays on.
        assertEquals(listOf("d"), releaseChoices(listOf(e14, e12), e12).map { it.uri })
    }

    @Test
    fun aPicturesToneIsItsVividHueNotTheMuddyAverage() {
        // A dark poster with a red third and a little blue: red, as it is, not the grey-brown of the average.
        val red = 0xFFC81E1E.toInt()
        val pixels = IntArray(60) { i -> if (i < 20) red else if (i < 25) 0xFF2040C0.toInt() else 0xFF101010.toInt() }
        assertEquals(red, toneOf(pixels))
        // Black and white: its grey.
        assertEquals(0xFF808080.toInt(), toneOf(IntArray(10) { 0xFF808080.toInt() }))
    }

    @Test
    fun anEpisodeFinishedOnAnotherDeviceIsNoLongerResumedHere() {
        val here = Item("a", "Show S02", at = 100, imdb = "tt9", kind = "tv", files = listOf(StoredFile(0, "Show.S02E14.mkv", 1, true, false, null)), lastFileIndex = 0)
        // 14 watched there, and 17 left part-way there since: Nuvio drops the show's finish time for that.
        val movedOn = StremioLibrary(episodes = mapOf("tt9" to setOf(Ep(2, 14))), paused = listOf(Paused("tt9", "Show", null, Ep(2, 17), 40.0, at = 200)))
        assertTrue(movedOn.finishedSince(here))
        // Watched there, but nothing since this play: a rewatch here still resumes.
        assertFalse(movedOn.copy(paused = listOf(Paused("tt9", "Show", null, Ep(2, 17), 40.0, at = 50))).finishedSince(here))
        // Not watched there at all.
        assertFalse(StremioLibrary(paused = listOf(Paused("tt9", "Show", null, Ep(2, 17), 40.0, at = 200))).finishedSince(here))
    }

    @Test
    fun aWholeSeriesTickedGoesInAFewBodiesAndWhatNuvioMissedIsSentAgain() {
        // One Piece: 1110 episodes in three /sync/history bodies, not 1110.
        val eps = (1..1110).map { Ep(1 + (it - 1) / 100, it) }
        val bodies = historyBodies("tt0388629", eps, "2026-12-05T00:00:00Z")
        assertEquals(3, bodies.size)
        val sent = bodies.sumOf { b -> b.getJSONArray("shows").getJSONObject(0).getJSONArray("seasons").let { s -> (0 until s.length()).sumOf { s.getJSONObject(it).getJSONArray("episodes").length() } } }
        assertEquals(1110, sent)
        // A film is its own body; one episode is one body, as before.
        assertEquals(1, historyBody("tt1", null, null).getJSONArray("movies").length())
        assertEquals(17, historyBody("tt9", Ep(2, 17), null).getJSONArray("shows").getJSONObject(0).getJSONArray("seasons").getJSONObject(0).getJSONArray("episodes").getJSONObject(0).getInt("number"))

        // Ticked here, 60 of them reached Nuvio: the other 1050 go again, named, in order.
        val marked = StremioLibrary(films = setOf("tt1", "tt2"), episodes = mapOf("tt0388629" to eps.toSet()))
        val there = StremioLibrary(films = setOf("tt1"), episodes = mapOf("tt0388629" to eps.take(60).toSet()))
        val rows = markedBacklog(marked, there, { if (it == "tt0388629") "One Piece" else it }, 5L)
        assertEquals(1 + 1050, rows.size)
        assertEquals("tt2", rows[0].getString("content_id"))
        assertEquals("movie", rows[0].getString("content_type"))
        val first = rows[1]
        assertEquals("One Piece", first.getString("title"))
        assertEquals(61, first.getInt("episode"))
        assertEquals("series", first.getString("content_type"))
        // Nothing missing: nothing sent.
        assertTrue(markedBacklog(marked, marked, { it }, 5L).isEmpty())
    }

    @Test
    fun aniListGetsOnlyTheFurthestOfEachOfItsEntries() {
        // A season in two AniList parts (ids 10, 11), an episode of another title (20), and a film not placed (null).
        val targets = listOf(10 to 1, 10 to 2, 11 to 1, null, 10 to 12, 11 to 3, 20 to 5, 11 to 2)
        assertEquals(listOf(false, false, false, true, true, true, true, false), furthestOnly(targets))
        assertEquals(emptyList<Boolean>(), furthestOnly(emptyList()))
    }
}
