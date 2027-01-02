package com.torrentviewer.core

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class StremioTest {
    @Test fun linkSignIn() {
        // Both shapes link.stremio.com answers create with.
        val c = parseLink("""{"success":true,"code":"Q0X1","link":"https://link.stremio.com/Q0X1","result":{"success":true,"code":"Q0X1","link":"https://link.stremio.com/Q0X1"}}""")
        assertEquals("Q0X1", c.userCode)
        assertEquals("https://link.stremio.com/Q0X1", c.uriComplete)
        assertEquals("34GW", parseLink("""{"result":{"success":true,"code":"34GW","link":"https://link.stremio.com/34GW"}}""").deviceCode)
        // Waiting is an error; approved carries the key.
        assertNull(parseLinkRead("""{"result":null,"error":{"code":101,"message":"Invalid or expired token"}}"""))
        assertEquals("abc", parseLinkRead("""{"result":{"authKey":"abc"}}"""))
        assertNull(parseLinkRead("not json"))
    }

    @Test fun library() {
        val lib = parseLibrary(
            """{"result":[
              {"_id":"tt1","name":"Film","type":"movie","removed":false,"temp":false,"_mtime":"2026-01-02T00:00:00.000Z",
               "state":{"timeOffset":0,"duration":0,"timesWatched":1,"flaggedWatched":1,"lastWatched":"2026-01-02T00:00:00.000Z"}},
              {"_id":"tt2","name":"Show","type":"series","removed":false,"temp":true,"_mtime":"2026-01-03T00:00:00.000Z",
               "state":{"timeOffset":600000,"duration":2400000,"video_id":"tt2:3:4","lastWatched":"2026-01-03T00:00:00.000Z"}},
              {"_id":"tt3","name":"Gone","type":"movie","removed":true,"temp":false,"state":{"timeOffset":0,"duration":0}},
              {"_id":"tt4","name":"Half film","type":"movie","removed":false,"temp":false,"_mtime":"2026-01-01T00:00:00.000Z",
               "state":{"timeOffset":3000000,"duration":6000000,"lastWatched":"2026-01-01T00:00:00.000Z"}}
            ]}""",
        )
        assertEquals(setOf("tt1"), lib.films)
        // Newest first; a show's spot is its episode's.
        assertEquals(listOf("tt2", "tt4"), lib.paused.map { it.imdb })
        assertEquals(Ep(3, 4), lib.paused[0].ep)
        assertEquals(25.0, lib.pausedAt("tt2", Ep(3, 4))!!, 0.001)
        assertEquals(600.0, lib.pausedSeconds("tt2", Ep(3, 4))!!, 0.001)
        // The library: not removed, not only seen once (temp).
        assertEquals(listOf("tt1", "tt4"), lib.seen.map { it.imdb })
        assertEquals(StremioLibrary(), parseLibrary("{}"))
    }

    @Test fun earlierHistoryGoesUp() {
        val t = isoMs("2026-01-10T00:00:00.000Z")!!
        fun played(uri: String, imdb: String?, kind: String, file: String, at: Double, of: Double, opened: Long = t) = Item(
            uri = uri, title = file, at = opened, lastFileIndex = 0,
            files = listOf(StoredFile(0, file, 1, true, false, file)),
            positions = mapOf(0 to at), durations = mapOf(0 to of), imdb = imdb, kind = kind, titleName = "Name",
        )
        val items = listOf(
            played("a", "tt1", "movie", "Film.mkv", 6000.0, 6000.0), // finished
            played("b", "tt2", "tv", "Show.S02E03.mkv", 600.0, 2400.0), // part-way
            played("c", "tt3", "movie", "Old.mkv", 100.0, 6000.0, opened = t - 1000), // Stremio's is newer
            played("d", null, "movie", "pasted.mkv", 100.0, 6000.0), // no id
            played("e", "tt5", "movie", "Barely.mkv", 10.0, 6000.0), // not started
            played("f", "tt6", "tv", "nonumber.mkv", 600.0, 2400.0), // which episode?
        )
        val remote = mapOf("tt3" to JSONObject("""{"_id":"tt3","state":{"lastWatched":"2026-01-10T00:00:00.000Z","timeOffset":5}}"""))
        val up = backlog(items, remote).associateBy { it.getString("_id") }
        assertEquals(setOf("tt1", "tt2"), up.keys)
        val film = up.getValue("tt1").getJSONObject("state")
        assertEquals(1, film.getInt("timesWatched"))
        assertEquals(0, film.getInt("timeOffset"))
        assertEquals("2026-01-10T00:00:00.000Z", film.getString("lastWatched"))
        val show = up.getValue("tt2")
        assertEquals("series", show.getString("type"))
        assertEquals("tt2:2:3", show.getJSONObject("state").getString("video_id"))
        assertEquals(600_000L, show.getJSONObject("state").getLong("timeOffset"))
        // Sent once: the same play against what it wrote is not sent again.
        assertTrue(backlog(items, up).none { it.getString("_id") in up.keys })
        assertEquals(t, isoMs("2026-01-10T00:00:00Z"))
    }

    @Test fun myListGoesIntoTheLibraryOnce() {
        fun saved(id: String, kind: String = "movie", list: String = "later") = Saved(id, kind, "T$id", null, null, null, list, 0)
        val remote = mapOf(
            "tt1" to JSONObject("""{"_id":"tt1","removed":false,"temp":false}"""), // already in the library
            "tt2" to JSONObject("""{"_id":"tt2","removed":false,"temp":true,"state":{"timeOffset":7}}"""), // only seen once
            "tt3" to JSONObject("""{"_id":"tt3","removed":true,"temp":false}"""), // taken out there…
        )
        val played = mapOf("tt5" to libraryItem(null, "tt5", "Played", "series", null))
        val out = withMyList(
            played, remote,
            listOf(saved("tt1"), saved("tt2"), saved("tt3"), saved("tt4", "tv"), saved("tt5", "tv"), saved("tt6", list = "favorite")),
            sent = setOf("tt3"), // …after it was sent: stays out
        )
        assertEquals(setOf("tt2", "tt4", "tt5"), out.keys)
        for (id in listOf("tt2", "tt4", "tt5")) {
            assertFalse(out.getValue(id).getBoolean("temp"))
            assertFalse(out.getValue(id).getBoolean("removed"))
        }
        // What was there is kept; a series is a series.
        assertEquals(7, out.getValue("tt2").getJSONObject("state").getInt("timeOffset"))
        assertEquals("series", out.getValue("tt4").getString("type"))
    }

    @Test fun accountAddonsFollowThisDevice() {
        val account = listOf(
            JSONObject("""{"transportUrl":"https://v3-cinemeta.strem.io/manifest.json","flags":{"official":true,"protected":true},"manifest":{"id":"com.linvo.cinemeta"}}"""),
            JSONObject("""{"transportUrl":"https://youtube.example/manifest.json","flags":{"official":true,"protected":false},"manifest":{"id":"yt"}}"""),
            JSONObject("""{"transportUrl":"http://127.0.0.1:11470/local-addon/manifest.json","flags":{"official":true,"protected":false},"manifest":{"id":"org.stremio.local"}}"""),
            JSONObject("""{"transportUrl":"https://subs.example/manifest.json","flags":{},"manifest":{"id":"s","x":1}}"""),
        )
        fun mine(url: String, id: String) = toAddon(url, JSONObject("""{"id":"$id","name":"$id","resources":["stream"],"types":["movie"]}"""))!!
        val urls = { l: List<JSONObject> -> l.map { it.getString("transportUrl").removeSuffix("/manifest.json") } }
        // Here: subtitles kept, a streams addon added, YouTube removed.
        val next = mirrored(account, listOf(mine("https://streams.example/c=1", "t"), mine("https://subs.example", "s")), setOf("https://youtube.example"))
        assertEquals(listOf("https://v3-cinemeta.strem.io", "http://127.0.0.1:11470/local-addon", "https://subs.example", "https://streams.example/c=1"), urls(next))
        // What the account had is sent back exactly; the new one is a whole entry Stremio can read.
        assertEquals(account[3].toString(), next[2].toString())
        assertEquals("http", next[3].getString("transportName"))
        assertEquals("t", next[3].getJSONObject("manifest").getString("id"))
        assertFalse(next[3].getJSONObject("flags").getBoolean("protected"))
        // One this device never had stays, whatever is here; both here and there follow this device's order.
        assertEquals(urls(account), urls(mirrored(account, emptyList(), emptySet())))
        assertEquals(
            listOf("https://v3-cinemeta.strem.io", "https://subs.example", "http://127.0.0.1:11470/local-addon", "https://youtube.example"),
            urls(mirrored(account, listOf(mine("https://subs.example", "s"), mine("https://youtube.example", "yt")), emptySet())),
        )
        // Stremio's own are never taken away.
        assertEquals(3, mirrored(account, emptyList(), setOf("https://youtube.example", "https://v3-cinemeta.strem.io")).size)
        assertTrue(stremioKeeps(account[0]) && stremioKeeps(account[2]) && !stremioKeeps(account[1]))
    }

    @Test fun resumeOrPlay() {
        fun played(file: String, at: Double, of: Double) = Item(
            uri = file, title = file, at = 1, lastFileIndex = 0, files = listOf(StoredFile(0, file, 1, true, false, file)),
            positions = mapOf(0 to at), durations = mapOf(0 to of), imdb = "tt1",
        )
        // Here, part-way: the time left.
        assertEquals("Resume  ·  40m left", resumeLabel("tt1", listOf(played("Film.mkv", 1200.0, 3600.0)), StremioLibrary()))
        // Here, watched through, or barely begun: Play.
        assertNull(resumeLabel("tt1", listOf(played("Film.mkv", 3500.0, 3600.0)), StremioLibrary()))
        assertNull(resumeLabel("tt1", emptyList(), StremioLibrary()))
        // Only on Stremio: still Resume, its time left from the spot and percent.
        val elsewhere = StremioLibrary(paused = listOf(Paused("tt1", "Film", null, null, 25.0, 900.0)))
        assertEquals("Resume  ·  45m left", resumeLabel("tt1", emptyList(), elsewhere))
        // An episode: only that episode's spot counts.
        val show = StremioLibrary(paused = listOf(Paused("tt1", "Show", null, Ep(2, 3), 50.0, null)))
        assertEquals("Resume", resumeLabel("tt1", emptyList(), show, Ep(2, 3)))
        assertNull(resumeLabel("tt1", emptyList(), show, Ep(2, 4)))
        assertEquals("Resume  ·  20m left", resumeLabel("tt1", listOf(played("Show.S02E03.mkv", 600.0, 1800.0)), StremioLibrary(), Ep(2, 3)))
        // A link that names no episode is the one it was played as.
        val link = played("1080p", 600.0, 1800.0).copy(titleName = "Dexter · S01E02")
        assertEquals(Ep(1, 2), link.leftOnEp())
        assertEquals("Resume  ·  20m left", resumeLabel("tt1", listOf(link), StremioLibrary(), Ep(1, 2)))
        // A pack's files too, and played on to the third it is the third.
        val pack = played("Dexter 103.mkv", 600.0, 1800.0).copy(titleName = "Dexter · S01E02", files = listOf(StoredFile(0, "Dexter 103.mkv", 1, true, false, ""), StoredFile(1, "Dexter 102.mkv", 1, true, false, "")))
        assertEquals(Ep(1, 3), pack.playedAs(Ep(1, 3)).leftOnEp())
        // What the file itself says comes first; a film has none.
        assertEquals(Ep(1, 4), pack.copy(files = pack.files!!.map { it.copy(name = "Dexter.S01E04.mkv") }).leftOnEp())
        assertNull(played("Film.mkv", 1200.0, 3600.0).copy(titleName = "Film").leftOnEp())
    }

    @Test fun aLaterSpotFromAnotherDeviceWins() {
        val hour = 3_600_000L
        // Left here at 20 minutes, at 1 pm.
        val here = Item(
            uri = "magnet:film", title = "Film", at = 1, lastFileIndex = 0, files = listOf(StoredFile(0, "Film.mkv", 1, true, false, null)),
            positions = mapOf(0 to 1200.0), durations = mapOf(0 to 7200.0), imdb = "tt1", kind = "movie", played = mapOf(0 to 13 * hour),
        )
        // Watched on to the hour on the TV, an hour later: that spot comes here.
        val tv = StremioLibrary(paused = listOf(Paused("tt1", "Film", null, null, 50.0, 3600.0, 14 * hour)))
        assertEquals(listOf(Triple("magnet:film", 0, 3600.0)), newerElsewhere(tv, listOf(here)))
        // This device's own stop, sent up as it left: not another device's.
        val own = StremioLibrary(paused = listOf(Paused("tt1", "Film", null, null, 16.0, 1190.0, 13 * hour + 2_000)))
        assertEquals(emptyList<Triple<String, Int, Double>>(), newerElsewhere(own, listOf(here)))
        // Older than the spot here: kept as it is.
        val older = StremioLibrary(paused = listOf(Paused("tt1", "Film", null, null, 10.0, 600.0, 12 * hour)))
        assertEquals(emptyList<Triple<String, Int, Double>>(), newerElsewhere(older, listOf(here)))
    }

    @Test fun episodeIds() {
        assertEquals(Ep(1, 2), epOfVideo("tt0944947:1:2"))
        assertEquals(Ep(1, 5), epOfVideo("kitsu:123:1:5"))
        assertNull(epOfVideo("tt0944947"))
        assertNull(epOfVideo(null))
    }

    /** "season:episode" of one series as Cinemeta lists them. */
    private fun videos(id: String, vararg eps: String) = stremioVideos(JSONArray(eps.map { e -> e.split(':').let { (s, n) -> JSONObject().put("id", "$id:$e").put("season", s.toInt()).put("episode", n.toInt()) } }))

    @Test fun episodesWatchedOnStremio() {
        // As its own apps write it: 1 to 5 of nine.
        val nine = videos("tt2934286", *Array(9) { "1:${it + 1}" })
        val field = "tt2934286:1:5:5:eJyTZwAAAEAAIA=="
        assertEquals((1..5).map { Ep(1, it) }.toSet(), watchedEps(field, nine))
        assertEquals("tt2934286:1:5:5", withWatched(field, nine, emptySet(), true)!!.substringBeforeLast(':'))
        // All 24 of three seasons, and a season out of order in the list.
        val three = videos("tt7767422", *Array(24) { i -> "${3 - i / 8}:${i % 8 + 1}" })
        assertEquals(24, watchedEps("tt7767422:3:8:24:eJz7//8/AAX9Av4=", three)!!.size)
        // Ticked and unticked: the others stay, and the last one watched is what the rest is counted from.
        val six = withWatched(field, nine, setOf(Ep(1, 7)), true)!!
        assertTrue(six.startsWith("tt2934286:1:7:7:"))
        assertEquals(setOf(1, 2, 3, 4, 5, 7), watchedEps(six, nine)!!.map { it.episode }.toSet())
        assertEquals(setOf(1, 3, 4, 5), watchedEps(withWatched(field, nine, setOf(Ep(1, 2)), false), nine)!!.map { it.episode }.toSet())
        assertEquals(emptySet<Ep>(), watchedEps(withWatched(null, nine, setOf(Ep(1, 2)), false), nine))
        // The specials come first, and two added since move every episode along.
        val before = videos("tt1", "0:1", "1:1", "1:2", "1:3")
        val since = videos("tt1", "1:1", "1:2", "1:3", "0:1", "0:2", "0:3")
        assertEquals(listOf(Ep(0, 1), Ep(0, 2), Ep(0, 3), Ep(1, 1)), since.take(4).map { it.ep })
        assertEquals(setOf(Ep(1, 1), Ep(1, 2)), watchedEps(withWatched(null, before, setOf(Ep(1, 1), Ep(1, 2)), true), since))
        // Seasons numbered by year are 1, 2, 3 here; the ids stay Cinemeta's.
        val years = videos("tt2", "2004:1", "2005:1", "0:1")
        assertEquals(listOf(Ep(0, 1), Ep(1, 1), Ep(2, 1)), years.map { it.ep })
        assertTrue(withWatched(null, years, setOf(Ep(2, 1)), true)!!.startsWith("tt2:2005:1:3:"))
        // Not this list's, or not readable: nothing is known, and it is left as it is.
        assertNull(watchedEps("tt9:1:1:1:eJyTZwAAAEAAIA==", nine))
        assertNull(withWatched("tt2934286:1:5:5:nonsense", nine, setOf(Ep(1, 1)), true))
        assertNull(withWatched(null, emptyList(), setOf(Ep(1, 1)), true))
    }

    @Test fun anEpisodeTickedLateStillCounts() {
        val at = isoMs("2026-11-05T12:00:00Z")!!
        val three = videos("tt1", "1:1", "1:2", "1:3")
        val old = JSONObject("""{"_id":"tt1","type":"series","state":{"lastWatched":"2026-11-05T12:30:00.000Z","video_id":"tt1:1:3","timeOffset":9}}""")
        val row = JSONObject().put("id", "tt1").put("name", "Show").put("type", "series").put("at", at).put("eps", JSONArray(listOf("1:1", "1:2"))).put("on", true)
            .put("state", JSONObject().put("timeOffset", 0).put("video_id", "tt1:1:2"))
        // Episode 3 was begun on another device since: its spot stays, and 1 and 2 are watched.
        val s = changed(old, row, at + 3600_000, three).getJSONObject("state")
        assertEquals(listOf(9, "tt1:1:3"), listOf(s.getInt("timeOffset"), s.getString("video_id")))
        assertEquals(setOf(Ep(1, 1), Ep(1, 2)), watchedEps(s.getString("watched"), three))
        // Only the ticks, of a series already there.
        val ticks = changed(old, JSONObject(row.toString()).apply { remove("state") }, at, three)
        assertEquals("2026-11-05T12:30:00.000Z", ticks.getJSONObject("state").getString("lastWatched"))
        assertEquals(0, ticks.getJSONObject("state").getInt("timesWatched"))
    }

    @Test fun aSeriesGoneOnWithElsewhereKeepsItsCard() {
        val here = Item("a", "Show", at = 100, imdb = "tt1", kind = "tv", files = listOf(StoredFile(0, "Show.S01E01.mkv", 1, true, false, null)), lastFileIndex = 0, positions = mapOf(0 to 175.0), durations = mapOf(0 to 3982.0))
        val third = Paused("tt1", "Show", null, Ep(1, 3), 40.0, at = 200)
        val other = Paused("tt2", "Other", null, Ep(1, 1), 40.0, at = 50)
        val there = StremioLibrary(paused = listOf(third, other)).withEpisodes(mapOf("tt1" to setOf(Ep(1, 1), Ep(1, 2))))
        assertEquals(listOf(third, other), there.goneOnWith(there.paused, listOf(here)))
        // Played here since: this device's own card.
        assertEquals(listOf(other), there.goneOnWith(there.paused, listOf(here.copy(at = 300))))
    }

    @Test fun aChangeThatWaitedForTheNetwork() {
        val at = isoMs("2026-11-05T12:00:00Z")!!
        fun row(vararg also: Pair<String, Any>) = JSONObject().put("id", "tt1").put("name", "Coco").put("type", "movie").put("at", at).also { r -> also.forEach { (k, v) -> r.put(k, v) } }
        fun old(watched: String) = JSONObject("""{"_id":"tt1","removed":false,"temp":false,"state":{"lastWatched":"$watched","video_id":"tt1:1:2","timesWatched":1,"timeOffset":9}}""")
        val spot = "state" to JSONObject().put("timeOffset", 5)
        val hour = 3600_000L
        // Off My List, however late it goes.
        assertTrue(changed(old("2026-11-05T12:30:00.000Z"), row("inLibrary" to false), at + hour).getBoolean("removed"))
        // The spot: only if the title wasn't watched since elsewhere.
        assertEquals(5, changed(old("2026-11-05T11:00:00.000Z"), row(spot, "played" to true), at + hour).getJSONObject("state").getInt("timeOffset"))
        assertEquals(2, changed(old("2026-11-05T11:00:00.000Z"), row(spot, "played" to true), at + hour).getJSONObject("state").getInt("timesWatched"))
        assertEquals(9, changed(old("2026-11-05T12:30:00.000Z"), row(spot), at + hour).getJSONObject("state").getInt("timeOffset"))
        // Unticking an episode that isn't the one last played there leaves it.
        assertEquals(9, changed(old("2026-11-05T11:00:00.000Z"), row(spot, "only" to JSONArray().put("tt1:1:1")), at).getJSONObject("state").getInt("timeOffset"))
        assertEquals(5, changed(old("2026-11-05T11:00:00.000Z"), row(spot, "only" to JSONArray().put("tt1:1:2")), at).getJSONObject("state").getInt("timeOffset"))
    }

    @Test fun libraryItemsWrittenWhole() {
        // New: every field Stremio's apps read, typed, and only in Continue Watching.
        val fresh = libraryItem(null, "tt1", "Film", "movie", null, now = 0L) { it.put("timeOffset", 5000L) }
        assertEquals("tt1", fresh.getString("_id"))
        assertTrue(fresh.isNull("poster"))
        assertTrue(fresh.getBoolean("temp"))
        assertFalse(fresh.getBoolean("removed"))
        assertEquals("1970-01-01T00:00:00.000Z", fresh.getString("_mtime"))
        val s = fresh.getJSONObject("state")
        for (k in listOf("timeWatched", "overallTimeWatched", "timesWatched", "flaggedWatched", "duration")) assertEquals(0, s.getInt(k))
        assertEquals(5000L, s.getLong("timeOffset"))
        assertTrue(s.isNull("video_id"))
        assertFalse(s.getBoolean("noNotif"))
        assertFalse(fresh.getJSONObject("behaviorHints").getBoolean("hasScheduledVideos"))

        // Old: kept as it was but for the change; My List puts it in the library.
        val old = JSONObject("""{"_id":"tt2","name":"Show","type":"series","temp":true,"removed":false,"extra":7,"state":{"timeOffset":10,"timesWatched":2,"video_id":"tt2:1:1"}}""")
        val kept = libraryItem(old, "tt2", "x", "series", null, inLibrary = true) { it.put("timesWatched", it.optInt("timesWatched") + 1) }
        assertEquals(7, kept.getInt("extra"))
        assertEquals("Show", kept.getString("name"))
        assertEquals(3, kept.getJSONObject("state").getInt("timesWatched"))
        assertEquals("tt2:1:1", kept.getJSONObject("state").getString("video_id"))
        assertFalse(kept.getBoolean("temp"))
        assertFalse(kept.getBoolean("removed"))
        assertTrue(libraryItem(old, "tt2", "x", "series", null, inLibrary = false).getBoolean("removed"))
    }

    /** Part-way on the TV at noon. */
    private fun library(state: String) = parseLibrary("""{"result":[{"_id":"tt1","type":"movie","name":"Coco","state":$state}]}""")
    private val played = Item("a", "Coco", at = isoMs("2026-11-05T12:00:00Z")!!, imdb = "tt1")

    @Test fun aFilmFinishedElsewhereAfterThisPlayIsDone() {
        assertTrue(library("""{"timesWatched":1,"lastWatched":"2026-11-05T13:00:00.000Z"}""").finishedSince(played))
    }

    @Test fun aFilmFinishedBeforeThisPlayIsARewatch() {
        assertFalse(library("""{"timesWatched":1,"lastWatched":"2026-11-05T11:00:00.000Z"}""").finishedSince(played))
    }

    @Test fun aFilmLeftPartWayAgainAfterAnEarlierFinishIsNotDone() {
        assertFalse(library("""{"timesWatched":1,"timeOffset":600000,"duration":6000000,"lastWatched":"2026-11-05T13:00:00.000Z"}""").finishedSince(played))
    }
}
