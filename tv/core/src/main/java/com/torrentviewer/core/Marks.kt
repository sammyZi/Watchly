package com.torrentviewer.core

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import org.json.JSONArray
import org.json.JSONObject

/**
 * The Watched button, per profile. Ticking a film or episode counts it watched here as if played through ([Synced]
 * has it) and tells every account, as finishing it does. Unticking takes it off everywhere: this device's own plays,
 * Stremio, Nuvio, Simkl, MDBList and AniList.
 */
object Marks {
    private const val KEY = "marked-watched"
    private val _library = MutableStateFlow(StremioLibrary())
    val library: StateFlow<StremioLibrary> = _library

    /** On every profile switch, after [Kv.useProfile]. */
    fun load() {
        val o = Kv.get(KEY)?.let { runCatching { JSONObject(it) }.getOrNull() } ?: JSONObject()
        _library.value = StremioLibrary(
            films = o.optJSONArray("films")?.let { a -> (0 until a.length()).map { a.getString(it) }.toSet() }.orEmpty(),
            episodes = o.optJSONObject("episodes")?.let { e ->
                e.keys().asSequence().associateWith { imdb ->
                    e.getJSONArray(imdb).let { a -> (0 until a.length()).mapNotNull { a.getString(it).split(':').takeIf { it.size == 2 }?.let { (s, n) -> Ep(s.toInt(), n.toInt()) } }.toSet() }
                }
            }.orEmpty(),
        )
    }

    /** Ticks [title] (or its episode) watched everywhere, or takes it off everywhere. */
    fun set(title: Title, ep: Ep?, watched: Boolean) = setAll(title, listOf(ep), watched)

    /**
     * Several at once — a season, or the whole series: one save, and AniList told once a season (its progress is
     * a count: up to the last episode, or back to before the first).
     * Each account in a few calls (Nuvio and the trackers 500 episodes to one), and Nuvio sent again on open whatever it lacks.
     */
    fun setAll(title: Title, eps: List<Ep?>, watched: Boolean) {
        if (eps.isEmpty()) return
        val imdb = title.imdb
        val sorted = eps.sortedWith(compareBy({ it?.season ?: 0 }, { it?.episode ?: 0 }))
        val some = StremioLibrary(
            films = if (null in eps) setOf(imdb) else emptySet(),
            episodes = eps.filterNotNull().takeIf { it.isNotEmpty() }?.let { mapOf(imdb to it.toSet()) }.orEmpty(),
        )
        _library.value = if (watched) _library.value + some else _library.value - some
        Kv.set(KEY, JSONObject()
            .put("films", JSONArray(_library.value.films.toList()))
            .put("episodes", JSONObject(_library.value.episodes.filterValues { it.isNotEmpty() }.mapValues { (_, e) -> JSONArray(e.map { "${it.season}:${it.episode}" }) }))
            .toString())
        val perSeason = sorted.groupBy { it?.season }.values.map { if (watched) it.last() else it.first() }
        if (!watched) {
            // This device's own plays of them: back to the start, so nothing here says they were seen.
            History.items.value.filter { it.imdb == imdb }.forEach { item ->
                val files = item.positions.keys.filter { null in eps || item.episodeAt(it, title.episodes) in eps }
                if (files.isNotEmpty()) History.patch(item.uri) { it.copy(positions = it.positions - files.toSet()) }
            }
            Stremio.unwatchedAll(title, sorted)
            Nuvio.unwatchedAll(imdb, sorted)
            WATCH_TRACKERS.forEach { it.unwatchedAll(imdb, sorted) }
            perSeason.forEach { AniList.unwatched(imdb, it) }
            return
        }
        // What the accounts are told on finishing them, from plays that never happened here. All of them in a few
        // calls each: a call an episode was a thousand for One Piece, and the rate limits let 60 through.
        val at = Item("marked:$imdb", title.title, System.currentTimeMillis(), imdb = imdb, kind = if (null in eps) "movie" else "tv", poster = title.poster, titleName = title.title)
        Stremio.watchedAll(at, sorted)
        Nuvio.watchedAll(at, sorted)
        WATCH_TRACKERS.forEach { it.watchedAll(at, sorted) }
        // Every one: AniList's queue keeps the furthest of each of its entries, a season's parts each told.
        AniList.watchedAll(at, sorted)
    }

    /** A season's (or, with null, every season's) episodes that are out: what its tick marks. */
    fun outIn(title: Title, season: Int?, today: String = isoNow().take(10)): List<Ep> =
        title.episodes.filter { it.season > 0 && (season == null || it.season == season) && it.isOut(today) }
            .map { Ep(it.season, it.episode) }
}

/** Aired by [today], or with no date said. */
fun Episode.isOut(today: String = isoNow().take(10)) = released.isNullOrBlank() || released.take(10) <= today

/** [this] less what [gone] has: films, and episodes title by title. */
operator fun StremioLibrary.minus(gone: StremioLibrary) = copy(
    films = films - gone.films,
    episodes = episodes.mapValues { (imdb, eps) -> eps - gone.episodes[imdb].orEmpty() },
)
