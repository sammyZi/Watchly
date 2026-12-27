package com.torrentviewer.core

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue

/** A title's decade as the filters have it: 2020, 2010… and 0 for all before 1990. */
val DECADES = listOf(2020 to "2020s", 2010 to "2010s", 2000 to "2000s", 1990 to "1990s", 0 to "Before 1990")

fun decadeOf(t: Title) = t.year?.take(4)?.toIntOrNull()?.let { if (it < 1990) 0 else it / 10 * 10 }

/**
 * Home's "Press me": a film, series or anime at random, of the genre, rating and years asked for. Held here,
 * not on its page, so that coming back from the title finds the page as it was.
 */
object PressMe {
    const val ANIME = "anime"
    val KINDS = listOf("movie" to "Films", "tv" to "Series", ANIME to "Anime")
    val RATINGS = listOf<Pair<Double?, String>>(null to "Any rating", 6.0 to "IMDb 6+", 7.0 to "IMDb 7+", 8.0 to "IMDb 8+", 9.0 to "IMDb 9+")
    val YEARS = listOf<Pair<Int?, String>>(null to "Any year") + DECADES
    /** The ones the anime catalogue has too, by the same names. */
    private val ANIME_GENRES = listOf("Action", "Adventure", "Comedy", "Crime", "Drama", "Family", "Fantasy", "Horror", "Mystery", "Romance", "Sci-Fi", "Thriller")

    fun genresOf(kind: String) = if (kind == ANIME) ANIME_GENRES else GENRES - ANIME_GENRE

    var kind by mutableStateOf("movie")
        private set
    var genre by mutableStateOf<String?>(null)
    var atLeast by mutableStateOf<Double?>(null)
    var decade by mutableStateOf<Int?>(null)

    var found by mutableStateOf<Title?>(null)
        private set
    /** Why there is nothing to show, when there isn't. */
    var note by mutableStateOf<String?>(null)
        private set
    var busy by mutableStateOf(false)
        private set
    private var last: String? = null

    fun ask(kind: String) {
        this.kind = kind
        if (genre !in genresOf(kind)) genre = null
    }

    /** From Home: a fresh one, not the one found last time. */
    fun clear() {
        found = null
        note = null
    }

    /** Another one. What was played here or watched elsewhere is no suggestion. */
    suspend fun press() {
        if (busy) return
        busy = true
        try {
            val pool = Meta.pool(kind, genre)
            val there = syncedNow()
            val seen = there.films + there.episodes.filterValues { it.isNotEmpty() }.keys + History.items.value.mapNotNull { it.imdb }
            found = pick(pool.filter { it.imdb !in seen && fits(it, atLeast, decade) }, last)
            found?.let { last = it.imdb }
            note = if (found != null) null else if (pool.isEmpty()) "Check the connection and try again." else "Nothing matches the filters"
        } finally {
            busy = false
        }
    }

    fun fits(t: Title, atLeast: Double?, decade: Int?) =
        (atLeast == null || (t.imdbScore ?: 0.0) >= atLeast) && (decade == null || decadeOf(t) == decade)

    /** One at random, and not the [last] again while there is another. */
    fun pick(from: List<Title>, last: String?): Title? = from.filter { it.imdb != last }.ifEmpty { from }.randomOrNull()
}
