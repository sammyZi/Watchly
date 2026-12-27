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
    /** All of these in the one title; none is every genre. */
    var genres by mutableStateOf(emptySet<String>())
    var atLeast by mutableStateOf<Double?>(null)
    var decade by mutableStateOf<Int?>(null)

    var found by mutableStateOf<Title?>(null)
        private set
    /** Why there is nothing to show, when there isn't. */
    var note by mutableStateOf<String?>(null)
        private set
    var busy by mutableStateOf(false)
        private set
    /** Every one suggested since the app was opened: skipped, it is not suggested again. */
    private val shown = mutableListOf<String>()
    /** The ones before [found], to go back to. */
    private val past = mutableListOf<Title>()

    fun ask(kind: String) {
        this.kind = kind
        genres = genres intersect genresOf(kind).toSet()
    }

    /** One of the page's four buttons: what it is set to, whether that leaves something out ([on]), and its list. [many]: several can be ticked. */
    class Filter(val name: String, val now: String, val on: Boolean, val options: List<String>, val picked: Set<String> = setOf(now), val many: Boolean = false, val pick: (String) -> Unit)

    private fun <T> filter(name: String, all: List<Pair<T, String>>, now: T, pick: (T) -> Unit) =
        Filter(name, all.first { it.first == now }.second, name != KIND && now != all[0].first, all.map { it.second }) { label -> pick(all.first { it.second == label }.first) }

    private const val KIND = "Can't decide?"
    private const val ANY = "Any genre"
    val filters
        get() = listOf(
            filter(KIND, KINDS, kind, ::ask),
            Filter("Genre", genres.firstOrNull()?.let { if (genres.size > 1) "$it +${genres.size - 1}" else it } ?: ANY, genres.isNotEmpty(), listOf(ANY) + genresOf(kind), genres.ifEmpty { setOf(ANY) }, many = true) {
                genres = if (it == ANY) emptySet() else if (it in genres) genres - it else genres + it
            },
            filter("IMDb rating", RATINGS, atLeast) { atLeast = it },
            filter("Year", YEARS, decade) { decade = it },
        )

    /** From Home: a fresh one, not the one found last time. */
    fun clear() {
        found = null
        note = null
        past.clear()
    }

    /** The one before this one again; false: there is none. */
    fun back(): Boolean {
        found = past.removeLastOrNull() ?: return false
        return true
    }

    /** Another one: the one found is skipped. What was played here or watched elsewhere is no suggestion. */
    suspend fun press() {
        if (busy) return
        busy = true
        try {
            val there = syncedNow()
            val seen = there.films + there.episodes.filterValues { it.isNotEmpty() }.keys + History.items.value.mapNotNull { it.imdb }
            var pool: List<Title>
            var left: List<Title>
            // Another kind or genre picked meanwhile: that one is what is wanted now.
            do {
                val asked = kind to genres
                pool = emptyList()
                left = emptyList()
                // One with all the genres is in the list of each: the others' are only looked through once the first has no more.
                for (genre in asked.second.ifEmpty { setOf(null) }.shuffled()) {
                    pool = pool + Meta.pool(asked.first, genre, deep = asked.second.size > 1)
                    left = pool.filter { it.imdb !in seen && fits(it, atLeast, decade) && hasAll(it, asked.second) }.distinctBy { it.imdb }
                    if (left.any { it.imdb !in shown }) break
                }
            } while (asked != kind to genres)
            // The genres asked for first: the page names three of what can be six.
            val next = pick(left, shown)?.let { t -> t.copy(genres = t.genres.sortedByDescending { it in genres }) }
            if (next != null) found?.let { past += it }
            found = next
            note = if (found != null) null else if (pool.isEmpty()) "Check the connection and try again." else "Nothing matches the filters"
        } finally {
            busy = false
        }
    }

    /** One genre is its list's own word for it; of several, the title has to name every one. */
    fun hasAll(t: Title, genres: Set<String>) = genres.size < 2 || t.genres.containsAll(genres)

    fun fits(t: Title, atLeast: Double?, decade: Int?) =
        (atLeast == null || (t.imdbScore ?: 0.0) >= atLeast) && (decade == null || decadeOf(t) == decade)

    /** One at random that is not [shown] yet, and it is from then on. All of them shown: from the start, but not the last again. */
    fun pick(from: List<Title>, shown: MutableList<String>): Title? {
        if (from.isEmpty()) return null
        if (from.all { it.imdb in shown }) shown.retainAll(listOf(shown.last()))
        return from.filter { it.imdb !in shown }.ifEmpty { from }.random().also { shown += it.imdb }
    }
}
