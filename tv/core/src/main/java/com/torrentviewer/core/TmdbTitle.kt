package com.torrentviewer.core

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

/** [directors]: who made it, for their pages — a film's director, a series' creators. */
data class TmdbTitle(val certificate: String?, val cast: List<CastMember>, val similar: List<TmdbCard>, val directors: List<CastMember> = emptyList())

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
    return TmdbTitle(certificateOf(o, kind), cast, similar, directors)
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

/** TMDB's season: each episode's still, by its number, at a size for a row's thumbnail. */
fun parseStills(json: String): Map<Int, String> =
    JSONObject(json).optJSONArray("episodes")?.let { all ->
        (0 until all.length()).mapNotNull { i ->
            val e = all.optJSONObject(i) ?: return@mapNotNull null
            image("w300", e.optString("still_path").takeIf { !e.isNull("still_path") })?.let { e.optInt("episode_number") to it }
        }.toMap()
    }.orEmpty()
