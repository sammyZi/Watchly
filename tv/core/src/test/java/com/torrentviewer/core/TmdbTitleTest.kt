package com.torrentviewer.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class TmdbTitleTest {
    private val film = """{
      "release_dates":{"results":[
        {"iso_3166_1":"GB","release_dates":[{"certification":"12A"}]},
        {"iso_3166_1":"US","release_dates":[{"certification":""},{"certification":"PG-13"}]}]},
      "credits":{"cast":[{"id":2219,"name":"Tobey Maguire","character":"Peter Parker","profile_path":"/a.jpg"},{"id":2,"name":"No Photo"}]},
      "recommendations":{"results":[
        {"id":1,"title":"Batman","poster_path":"/b.jpg","release_date":"1989-06-23"},
        {"id":2,"title":"No Poster"},
        {"id":3,"title":"Adult","poster_path":"/c.jpg","adult":true}]}}"""

    @Test fun aFilmsRatingCastAndRecommendations() {
        val t = parseTmdbTitle(film, "movie")
        assertEquals("PG-13", t.certificate)
        assertEquals(CastMember(2219, "Tobey Maguire", "Peter Parker", "https://image.tmdb.org/t/p/w185/a.jpg"), t.cast[0])
        assertNull(t.cast[1].photo)
        assertEquals(listOf(TmdbCard(1, "movie", "Batman", "https://image.tmdb.org/t/p/w342/b.jpg", "1989")), t.similar)
    }

    @Test fun aCardCarriesTmdbsScoreWhenEnoughVoted() {
        val json = """{"recommendations":{"results":[
            {"id":1,"title":"A","poster_path":"/a.jpg","vote_average":7.46,"vote_count":900},
            {"id":2,"title":"B","poster_path":"/b.jpg","vote_average":10.0,"vote_count":3},
            {"id":3,"title":"C","poster_path":"/c.jpg"}]}}"""
        assertEquals(listOf("7.5", null, null), parseTmdbTitle(json, "movie").similar.map { it.rating })
    }

    @Test fun studiosReviewsAndTheTrailer() {
        val film = parseTmdbTitle("""{"production_companies":[{"id":3,"name":"Pixar","logo_path":"/p.png"},{"id":9,"name":"Nobody","logo_path":null}],
            "reviews":{"results":[
              {"author":"Ann","author_details":{"rating":8.0},"content":"**Good**, see [this](https://x.y/z).\r\n\r\n\r\n<em>Go.</em>","created_at":"2024-02-03T10:00:00Z"},
              {"author":"Bob","author_details":{"rating":null},"content":"  "}]},
            "videos":{"results":[{"site":"YouTube","type":"Teaser","key":"tease"},{"site":"Vimeo","type":"Trailer","key":"no"},
              {"site":"YouTube","type":"Trailer","key":"fan"},{"site":"YouTube","type":"Trailer","key":"real","official":true}]}}""", "movie")
        assertEquals(listOf(Studio(3, "Pixar", "https://image.tmdb.org/t/p/w500/p.png", false), Studio(9, "Nobody", null, false)), film.studios)
        assertEquals(listOf(Review("Ann", "8", "Good, see this.\n\nGo.", "2024-02-03")), film.reviews)
        assertEquals("real", film.trailer)
        val show = parseTmdbTitle("""{"networks":[{"id":49,"name":"HBO"}],"production_companies":[{"id":3,"name":"X"}]}""", "tv")
        assertEquals(listOf(Studio(49, "HBO", null, true)), show.studios)
        assertNull(show.trailer)
    }

    @Test fun aStudiosPageNarrowed() {
        val hbo = Studio(49, "HBO", null, true)
        assertEquals("/discover/tv?with_networks=49&sort_by=popularity.desc&include_adult=false&page=2", studioQuery(hbo, "tv", 2))
        assertEquals("&with_genres=16&with_original_language=ja&first_air_date.gte=2010-01-01&first_air_date.lte=2019-12-31&vote_average.gte=8&vote_count.gte=50",
            studioQuery(hbo, "tv", 1, "Anime", 2010, 8).substringAfter("page=1"))
        assertEquals("&with_genres=27&primary_release_date.lte=1989-12-31", studioQuery(Studio(3, "Pixar", null, false), "movie", 1, "Horror", 0).substringAfter("page=1"))
        // Every genre offered is one of the app's, so it has its words in every language.
        assertTrue(GENRES.containsAll(studioGenres("tv") + studioGenres("movie")))
    }

    @Test fun logosReadOnADarkPlate() {
        fun shown(vararg argb: Long) = argb.map { it.toInt() }.toIntArray().also(::logoOnDark).map { it.toLong() and 0xFFFFFFFFL }
        // Black alone goes white, and the white in it black; nothing stays nothing, and an edge keeps its softness.
        assertEquals(listOf(0xFFFFFFFFL, 0xFFFFFFFFL, 0xFF000000L, 0L, 0x40FFFFFFL), shown(0xFF000000, 0xFF000000, 0xFFFFFFFF, 0L, 0x40000000))
        // With a colour: that stays, black goes white, and white stays.
        assertEquals(listOf(0xFFE50914L, 0xFFFFFFFFL, 0xFFFFFFFFL), shown(0xFFE50914, 0xFF000000, 0xFFFFFFFF))
        // A dim colour is lifted, its hue kept.
        assertEquals(listOf(0xFF002AD2L), shown(0xFF001464))
        // White already.
        assertEquals(listOf(0xFFFFFFFFL), shown(0xFFFFFFFF))
    }

    @Test fun episodesInAnotherLanguage() {
        val words = parseEpisodeWords("""{"episodes":[
            {"episode_number":1,"name":"新しい相棒","overview":"話"},{"episode_number":2,"name":"第2話","overview":""},
            {"episode_number":3,"name":"Folge 3","overview":"Es geht weiter."},{"episode_number":4,"name":"Vier 40"}]}""")
        assertEquals("新しい相棒" to "話", words[1])
        // Not translated: its number is no name.
        assertEquals(null to null, words[2])
        assertEquals(null to "Es geht weiter.", words[3])
        assertEquals("Vier 40" to null, words[4])
    }

    @Test fun aSeriesCinemetaHasNothingForGetsItsEpisodes() {
        val show = org.json.JSONObject("""{"name":"Mayday","overview":"Crashes.","poster_path":"/p.jpg","first_air_date":"2003-09-03","genres":[{"id":99,"name":"Documentary"}]}""")
        val seasons = listOf(
            org.json.JSONObject("""{"episodes":[{"season_number":0,"episode_number":1,"name":"Special"}]}"""),
            org.json.JSONObject("""{"episodes":[{"season_number":1,"episode_number":1,"name":"Racing the Storm","overview":"It lands.","still_path":"/s.jpg","air_date":"2003-09-03","runtime":45}]}"""),
        )
        val meta = org.json.JSONObject().put("imdb_id", "tt0386950")
        fillSeries(meta, "tt0386950", show, seasons)
        val t = toTitles(org.json.JSONArray().put(meta), "tv", withEpisodes = true).single()
        assertEquals(listOf("Mayday", "2003", "45 min", "https://image.tmdb.org/t/p/w500/p.jpg", null), listOf(t.title, t.year, t.runtime, t.poster, t.rating))
        assertEquals(listOf("Documentary"), t.genres)
        assertEquals(listOf(1, 0), t.seasons())
        assertEquals(Episode("tt0386950:1:1", 1, 1, "Racing the Storm", "It lands.", "https://image.tmdb.org/t/p/w300/s.jpg", "2003-09-03T00:00:00.000Z"), t.episodes.last())
        // What Cinemeta did send stays.
        val known = org.json.JSONObject().put("imdb_id", "tt0386950").put("name", "Air Crash Investigation").put("imdbRating", "8.6")
        fillSeries(known, "tt0386950", show, seasons)
        assertEquals(listOf("Air Crash Investigation", "8.6", "Crashes."), listOf("name", "imdbRating", "description").map(known::getString))
    }

    @Test fun aSeriesHasItsRatingElsewhere() {
        val json = """{"content_ratings":{"results":[{"iso_3166_1":"DE","rating":"16"},{"iso_3166_1":"US","rating":"TV-MA"}]}}"""
        assertEquals("TV-MA", parseTmdbTitle(json, "tv").certificate)
    }

    @Test fun noUsRatingIsNone() {
        assertNull(parseTmdbTitle("""{"release_dates":{"results":[{"iso_3166_1":"IN","release_dates":[{"certification":"UA"}]}]}}""", "movie").certificate)
    }

    @Test fun kidsStopAbovePg() {
        listOf("G", "PG", "TV-Y", "TV-Y7", "TV-G", "TV-PG").forEach { assertFalse(it, tooOldForKids(it)) }
        listOf("PG-13", "R", "NC-17", "TV-14", "TV-MA").forEach { assertTrue(it, tooOldForKids(it)) }
    }

    @Test fun aTitleWithNoRatingFallsToTheGenreRule() {
        assertFalse(tooOldForKids(null))
    }

    @Test fun aFilmsDirectorAndASeriesCreatorsAreFound() {
        val film = """{"credits":{"cast":[],"crew":[{"id":7,"name":"Jonathan Demme","job":"Director"},{"id":8,"name":"Someone","job":"Producer"}]}}"""
        assertEquals(listOf(7 to "Jonathan Demme"), parseTmdbTitle(film, "movie").directors.map { it.id to it.name })
        val show = """{"created_by":[{"id":5,"name":"Vince Gilligan"}]}"""
        assertEquals(listOf(5), parseTmdbTitle(show, "tv").directors.map { it.id })
        assertTrue(sameName("jonathan demme", "Jonathan Demme") && !sameName("", ""))
    }

    @Test fun aDirectorsPageHoldsWhatTheyDirected() {
        val json = """{"name":"Jonathan Demme","known_for_department":"Directing","combined_credits":{"cast":[],"crew":[
            {"id":1,"media_type":"movie","title":"Philadelphia","poster_path":"/1.jpg","popularity":50,"job":"Director","genre_ids":[18]},
            {"id":2,"media_type":"movie","title":"Score","poster_path":"/2.jpg","popularity":99,"job":"Composer","genre_ids":[18]}]}}"""
        assertEquals(listOf("Philadelphia"), parseTmdbPerson(json).credits.map { it.title })
    }

    @Test fun seasonsNumberedByYearCountFromOne() {
        fun of(vararg ids: String) = toEpisodes(org.json.JSONArray(ids.map { id ->
            org.json.JSONObject().put("id", id).put("season", id.split(':')[1].toInt()).put("episode", id.split(':')[2].toInt())
        })).map { Triple(it.season, it.episode, it.id) }
        // 2005 had none: the next one on air is still the second.
        assertEquals(
            listOf(Triple(0, 1, "tt1:0:1"), Triple(1, 1, "tt1:1:1"), Triple(1, 2, "tt1:1:2"), Triple(2, 1, "tt1:2:1")),
            of("tt1:2006:1", "tt1:2004:2", "tt1:2004:1", "tt1:0:1"),
        )
        assertEquals(listOf(Triple(1, 1, "tt1:1:1"), Triple(3, 1, "tt1:3:1")), of("tt1:3:1", "tt1:1:1"))
        // An addon's own ids are asked for as they are.
        assertEquals(listOf(Triple(2004, 1, "chan:2004:1")), of("chan:2004:1"))
    }

    @Test fun anActorsCreditsAreBestKnownFirstAndOnceEach() {
        val json = """{"name":"Tobey Maguire","profile_path":"/p.jpg","known_for_department":"Acting","biography":"Born 1975.",
          "combined_credits":{"cast":[
            {"id":1,"media_type":"movie","title":"Small","poster_path":"/1.jpg","popularity":1,"genre_ids":[18]},
            {"id":2,"media_type":"movie","title":"Spider-Man","poster_path":"/2.jpg","popularity":90,"release_date":"2002-05-01","genre_ids":[28]},
            {"id":2,"media_type":"movie","title":"Spider-Man","poster_path":"/2.jpg","popularity":90,"genre_ids":[28]},
            {"id":3,"media_type":"tv","name":"Late Show","poster_path":"/3.jpg","popularity":99,"genre_ids":[10767]}]}}"""
        val p = parseTmdbPerson(json)
        assertEquals("Tobey Maguire", p.name)
        assertEquals(listOf("Spider-Man", "Small"), p.credits.map { it.title })
    }
}
