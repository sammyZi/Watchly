package com.torrentviewer.core

import org.json.JSONArray
import org.json.JSONObject

private const val IMAGES = "https://image.tmdb.org/t/p"

/** Talk shows and news: an actor's every guest spot, and nothing anyone is looking for. */
private val NOT_SHOWS = setOf(10767, 10763)

data class CastMember(val id: Int, val name: String, val role: String?, val photo: String?)

/**
 * A title known by TMDB's id: its IMDb id, which the app goes by, is asked for only when it's opened.
 * [rating] is TMDB's own score out of ten, "7.5", when it has one: in the answer already, so it costs nothing.
 */
data class TmdbCard(val id: Int, val kind: String, val title: String, val poster: String?, val year: String?, val rating: String? = null)

/** Who made a film, or the [network] a series is on: each has a page of what else is theirs. */
data class Studio(val id: Int, val name: String, val logo: String?, val network: Boolean)

/** A viewer's review; [score] is theirs out of ten, "8", when they gave one. */
data class Review(val author: String, val score: String?, val text: String, val on: String?)

/**
 * [directors]: who made it, for their pages — a film's director, a series' creators.
 * [trailer]: a YouTube video id, for a title Cinemeta has none for.
 */
data class TmdbTitle(
    val certificate: String?, val cast: List<CastMember>, val similar: List<TmdbCard>, val directors: List<CastMember> = emptyList(),
    val studios: List<Studio> = emptyList(), val reviews: List<Review> = emptyList(), val trailer: String? = null,
)

/** The best known, to browse from without a title of theirs open. TMDB's numbers for them. */
val STUDIOS = listOf(
    Studio(213, "Netflix", "wwemzKWzjKYJFfCeiB57q3r4Bcm", true), Studio(49, "HBO", "tuomPhY2UtuPTqqFnKMVHvSb724", true),
    Studio(2739, "Disney+", "1edZOYAfoyZyZ3rklNSiUpXX30Q", true), Studio(1024, "Prime Video", "w7HfLNm9CWwRmAMU58udl2L7We7", true),
    Studio(2552, "Apple TV", "bngHRFi794mnMq34gfVcm9nDxN1", true), Studio(453, "Hulu", "pqUTCleNUiTLAVlelGxUgWn1ELh", true),
    Studio(174, "AMC", "pmvRmATOCaDykE6JrVoeYxlFHw3", true), Studio(4, "BBC One", "uJjcCg3O4DMEjM0xtno9OWFciRP", true),
    Studio(420, "Marvel Studios", "mIkZDuulwMPzESbzF9lg3rD8CcO", false), Studio(3, "Pixar", "1TjvGVDMYsj6JBxOAkUHpPEwLf7", false),
    Studio(41077, "A24", "1ZXsGaFPgrgS6ZZGS37AqD5uU12", false), Studio(10342, "Studio Ghibli", "uFuxPEZRUcBTEiYIxjHJq62Vr77", false),
    Studio(174, "Warner Bros. Pictures", "zhD3hhtKB5qyv7ZeL4uLpNxgMVU", false), Studio(33, "Universal Pictures", "8lvHyhjr8oUKOOy2dKXoALWKdp0", false),
    Studio(2, "Walt Disney Pictures", "wdrCwmRnLFJhEoH8GSfymY85KHT", false), Studio(1, "Lucasfilm Ltd.", "tlVSws0RvvtPBwViUyOFAO0vcQS", false),
).map { it.copy(logo = image(LOGO, "/${it.logo}.png")) }

/** TMDB's numbers for the app's genres, films' and series': it has none for sport, and fewer for series. */
private val FILM_GENRES = mapOf(
    ANIME_GENRE to 16, "Action" to 28, "Adventure" to 12, "Animation" to 16, "Comedy" to 35, "Crime" to 80, "Documentary" to 99, "Drama" to 18, "Family" to 10751,
    "Fantasy" to 14, "History" to 36, "Horror" to 27, "Mystery" to 9648, "Romance" to 10749, "Sci-Fi" to 878, "Thriller" to 53, "War" to 10752, "Western" to 37,
)
private val SERIES_GENRES = mapOf(
    ANIME_GENRE to 16, "Action" to 10759, "Adventure" to 10759, "Animation" to 16, "Comedy" to 35, "Crime" to 80, "Documentary" to 99, "Drama" to 18, "Family" to 10751,
    "Fantasy" to 10765, "Mystery" to 9648, "Sci-Fi" to 10765, "War" to 10768, "Western" to 37,
)

/** The genres a studio's or network's page can be narrowed to. */
fun studioGenres(kind: String): List<String> = (if (kind == "tv") SERIES_GENRES else FILM_GENRES).keys.toList()

/** What to ask TMDB for a page of [studio]'s, best known first; [genre] one of [studioGenres], [decade] one of [DECADES], [atLeast] of its own score. */
fun studioQuery(studio: Studio, kind: String, page: Int, genre: String? = null, decade: Int? = null, atLeast: Int? = null): String {
    val tv = kind == "tv"
    val date = if (tv) "first_air_date" else "primary_release_date"
    return buildString {
        append("/discover/${if (tv) "tv" else "movie"}?${if (studio.network) "with_networks" else "with_companies"}=${studio.id}&sort_by=popularity.desc&include_adult=false&page=$page")
        (if (tv) SERIES_GENRES else FILM_GENRES)[genre]?.let { append("&with_genres=$it") }
        if (genre == ANIME_GENRE) append("&with_original_language=ja")
        // 0 is everything before 1990.
        decade?.let { append(if (it == 0) "&$date.lte=1989-12-31" else "&$date.gte=$it-01-01&$date.lte=${it + 9}-12-31") }
        // A ten from three voters is no ten.
        atLeast?.let { append("&vote_average.gte=$it&vote_count.gte=50") }
    }
}

private const val LOGO = "w500"

/**
 * A studio's logo, as ARGB [pixels], made to read on a dark plate: its colours stay its own, the dim ones lifted, and
 * the black goes white. One with no colour, drawn mostly in black, is turned about whole, so what is white in it still shows.
 */
fun logoOnDark(pixels: IntArray) {
    fun most(p: Int) = maxOf(p shr 16 and 255, p shr 8 and 255, p and 255)
    fun coloured(p: Int) = most(p).let { it >= 60 && it - minOf(p shr 16 and 255, p shr 8 and 255, p and 255) >= it * 0.3f }
    val solid = pixels.filter { it ushr 24 >= 128 }
    val (colour, plain) = solid.partition(::coloured)
    val hasColour = colour.size > solid.size / 20
    val turned = !hasColour && plain.count { most(it) < 128 } > plain.size / 2
    for (i in pixels.indices) {
        val p = pixels[i]
        val alpha = p and (255 shl 24)
        if (alpha == 0) continue
        if (coloured(p)) {
            val top = most(p)
            fun up(shift: Int) = ((p shr shift and 255) * maxOf(top, 210) / top) shl shift
            pixels[i] = alpha or up(16) or up(8) or up(0)
        } else if (turned) pixels[i] = p xor 0xFFFFFF
        else if (hasColour && most(p) < 128) pixels[i] = alpha or 0xFFFFFF
    }
}

/** "Jonathan Demme" and "jonathan demme" are one name: only letters and digits count. */
fun sameName(a: String, b: String): Boolean {
    fun squash(s: String) = s.lowercase().filter(Char::isLetterOrDigit)
    return squash(a).isNotEmpty() && squash(a) == squash(b)
}

data class TmdbPerson(val name: String, val photo: String?, val knownFor: String?, val about: String?, val credits: List<TmdbCard>)

/** The first of a title's posters with no words on it; null when there is none. */
fun parsePlainPoster(json: String): String? =
    image("w780", JSONObject(json).optJSONArray("posters")?.optJSONObject(0)?.str("file_path"))

private fun image(size: String, path: String?) = path?.takeIf { it.isNotBlank() }?.let { "$IMAGES/$size$it" }

private fun cardOf(o: JSONObject, kind: String): TmdbCard? {
    val poster = image("w342", o.str("poster_path")) ?: return null
    val name = o.str("title") ?: o.str("name") ?: return null
    // A score from a handful of votes says little: none rather than a 10 from three people.
    val rating = o.optDouble("vote_average").takeIf { it > 0 && o.optInt("vote_count") >= 50 }?.let { "%.1f".format(java.util.Locale.US, it) }
    return TmdbCard(o.optInt("id"), kind, name, poster, (o.str("release_date") ?: o.str("first_air_date"))?.take(4), rating)
}

/**
 * A /trending answer as titles, each still under TMDB's id in [Title.imdb] until the IMDb one is asked for.
 * No rating: the cards' badge is IMDb's, and TMDB's score is not that.
 */
fun parseTrending(json: String, kind: String): List<Title> {
    val results = JSONObject(json).optJSONArray("results") ?: return emptyList()
    return (0 until results.length()).mapNotNull { i ->
        val o = results.optJSONObject(i) ?: return@mapNotNull null
        val card = cardOf(o, kind) ?: return@mapNotNull null
        Title(card.id.toString(), kind, card.title, card.year, poster = card.poster, plot = o.str("overview"), backdrop = image("w1280", o.str("backdrop_path")))
    }
}

/** The US rating: the one set every title has. */
private fun certificateOf(o: JSONObject, kind: String): String? {
    if (kind == "tv") {
        return o.optJSONObject("content_ratings")?.optJSONArray("results")?.objects().orEmpty()
            .firstOrNull { it.optString("iso_3166_1") == "US" }?.str("rating")
    }
    return o.optJSONObject("release_dates")?.optJSONArray("results")?.objects().orEmpty()
        .firstOrNull { it.optString("iso_3166_1") == "US" }
        ?.optJSONArray("release_dates")?.objects().orEmpty()
        .firstNotNullOfOrNull { it.str("certification") }
}

/** /movie or /tv with credits, its ratings and recommendations appended. [kind] is "movie" or "tv". */
fun parseTmdbTitle(json: String, kind: String): TmdbTitle {
    val o = JSONObject(json)
    val cast = o.optJSONObject("credits")?.optJSONArray("cast")?.objects().orEmpty().take(14).map {
        CastMember(it.optInt("id"), it.optString("name"), it.str("character"), image("w185", it.str("profile_path")))
    }
    val similar = o.optJSONObject("recommendations")?.optJSONArray("results")?.objects().orEmpty()
        .filterNot { it.optBoolean("adult") }.mapNotNull { cardOf(it, kind) }.take(15)
    val directors = (o.optJSONObject("credits")?.optJSONArray("crew")?.objects().orEmpty().filter { it.optString("job") == "Director" } +
        o.optJSONArray("created_by")?.objects().orEmpty())
        .map { CastMember(it.optInt("id"), it.optString("name"), null, null) }.distinctBy { it.id }
    // A series by its network: its production companies are names nobody looks for.
    val studios = o.optJSONArray(if (kind == "tv") "networks" else "production_companies")?.objects().orEmpty()
        .mapNotNull { s -> s.str("name")?.let { Studio(s.optInt("id"), it, image(LOGO, s.str("logo_path")), kind == "tv") } }.distinctBy { it.id }.take(6)
    val reviews = o.optJSONObject("reviews")?.optJSONArray("results")?.objects().orEmpty().mapNotNull { r ->
        val text = plainReview(r.optString("content")).ifEmpty { return@mapNotNull null }
        val score = r.optJSONObject("author_details")?.optDouble("rating")?.takeIf { it > 0 }?.let { "%.1f".format(java.util.Locale.US, it).removeSuffix(".0") }
        Review(r.str("author") ?: "Someone", score, text, r.str("created_at")?.take(10))
    }
    val videos = o.optJSONObject("videos")?.optJSONArray("results")?.objects().orEmpty().filter { it.optString("site") == "YouTube" }
    val trailer = (videos.filter { it.optString("type") == "Trailer" }.let { all -> all.firstOrNull { it.optBoolean("official") } ?: all.firstOrNull() }
        ?: videos.firstOrNull { it.optString("type") == "Teaser" })?.str("key")
    return TmdbTitle(certificateOf(o, kind), cast, similar, directors, studios, reviews, trailer)
}

/** A review without the marks it was written with: "**bold**", "<em>", "[a link](https://…)". */
private fun plainReview(text: String): String =
    text.replace(Regex("<[^>]{1,200}>"), "").replace(Regex("""\[([^\]]+)]\(\S+?\)"""), "$1")
        .replace(Regex("""\*\*|__"""), "").replace("\r", "").replace(Regex("\n{3,}"), "\n\n").trim()

/** A page of /discover: what a studio made or a network shows. */
fun parseCards(json: String, kind: String): List<TmdbCard> =
    JSONObject(json).optJSONArray("results")?.objects().orEmpty().filterNot { it.optBoolean("adult") }.mapNotNull { cardOf(it, kind) }

/** A season's episodes in another language, by number: each one's name and story, null where TMDB has none in it. */
fun parseEpisodeWords(json: String): Map<Int, Pair<String?, String?>> =
    JSONObject(json).optJSONArray("episodes")?.objects().orEmpty().associate { e ->
        val n = e.optInt("episode_number")
        // Untranslated, it is named "Folge 5" or "第5話": the English name says more.
        val name = e.str("name")?.takeIf { Regex("""\d+""").findAll(it).singleOrNull()?.value != "$n" || it.count(Char::isLetter) > 8 }
        n to (name to e.str("overview"))
    }

/** /person with combined_credits appended: what they're in, best known first, each title once. */
fun parseTmdbPerson(json: String): TmdbPerson {
    val o = JSONObject(json)
    val all = o.optJSONObject("combined_credits")
    // What they acted in, and what they directed or created: a director's page is the second.
    val credits = (all?.optJSONArray("cast")?.objects().orEmpty() + all?.optJSONArray("crew")?.objects().orEmpty().filter { it.optString("job") in setOf("Director", "Creator") })
        .filterNot { it.optBoolean("adult") }
        .filter { c -> c.optString("media_type") in setOf("movie", "tv") && c.optJSONArray("genre_ids")?.let { g -> (0 until g.length()).none { g.optInt(it) in NOT_SHOWS } } != false }
        .sortedByDescending { it.optDouble("popularity") }
        .mapNotNull { cardOf(it, it.optString("media_type")) }
        .distinctBy { it.kind to it.id }
        .take(60)
    return TmdbPerson(o.optString("name"), image("w342", o.str("profile_path")), o.str("known_for_department"), o.str("biography"), credits)
}

/** Above these a kids profile stops. A title with no rating at all goes by the genre rule, as before. */
private val KIDS_CERTIFICATES = setOf("G", "PG", "TV-Y", "TV-Y7", "TV-Y7-FV", "TV-G", "TV-PG")

fun tooOldForKids(certificate: String?): Boolean = certificate != null && certificate !in KIDS_CERTIFICATES

/**
 * TMDB's [show] and its [seasons] written into [meta] as Cinemeta would have sent them, for [toTitles] to read: the episodes,
 * under the ids addons know them by, and what else isn't there already. No rating: the pages' is IMDb's, and TMDB's is not that.
 */
internal fun fillSeries(meta: JSONObject, imdb: String, show: JSONObject, seasons: List<JSONObject>) {
    val episodes = seasons.flatMap { it.optJSONArray("episodes")?.objects().orEmpty() }
    fun fill(name: String, value: Any?) { if (value != null && meta.isNull(name)) meta.put(name, value) }
    fill("name", show.str("name"))
    fill("description", show.str("overview"))
    fill("poster", image("w500", show.str("poster_path")))
    fill("background", image("w1280", show.str("backdrop_path")))
    fill("releaseInfo", show.str("first_air_date")?.take(4))
    fill("genres", show.optJSONArray("genres")?.objects()?.mapNotNull { it.str("name") }?.let(::JSONArray))
    fill("runtime", episodes.firstNotNullOfOrNull { e -> e.optInt("runtime").takeIf { it > 0 } }?.let { "$it min" })
    meta.put("videos", JSONArray(episodes.map { e ->
        val season = e.optInt("season_number")
        val number = e.optInt("episode_number")
        JSONObject().put("id", "$imdb:$season:$number").put("season", season).put("episode", number).put("name", e.str("name"))
            .put("overview", e.str("overview")).put("thumbnail", image("w300", e.str("still_path"))).put("released", e.str("air_date")?.let { "${it}T00:00:00.000Z" })
    }))
}

/** TMDB's season: each episode's still, by its number, at a size for a row's thumbnail. */
fun parseStills(json: String): Map<Int, String> =
    JSONObject(json).optJSONArray("episodes")?.let { all ->
        (0 until all.length()).mapNotNull { i ->
            val e = all.optJSONObject(i) ?: return@mapNotNull null
            image("w300", e.optString("still_path").takeIf { !e.isNull("still_path") })?.let { e.optInt("episode_number") to it }
        }.toMap()
    }.orEmpty()
