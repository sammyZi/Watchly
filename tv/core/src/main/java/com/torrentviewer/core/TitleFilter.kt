package com.torrentviewer.core

import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit

// What Search and the Library work out the same way on the phone and the TV.

/** What Search narrows titles by; null is any. Serializable, to be kept while a title it found is open. */
data class TitleFilter(
    val kind: String? = null, val genre: String? = null, val decade: Int? = null, val atLeast: Int? = null, val sort: Sort = Sort.POPULAR,
) : java.io.Serializable {
    val on get() = this != TitleFilter()
    /** Going by rating: the best of the genre, or of everything, not only what's popular this week. */
    val byRating get() = sort == Sort.RATING || atLeast != null

    /** Nothing typed, a genre or a rating picked: that shelf, films and series together unless one is chosen. Null with neither. */
    suspend fun browse(): List<Title>? {
        val g = (if (byRating) TOP_SHELF + genre.orEmpty() else genre) ?: return null
        return coroutineScope {
            val films = async { if (kind == null || kind == "movie") Meta.catalog("movie", g) else emptyList() }
            val series = async { if (kind == null || kind == "tv") Meta.catalog("tv", g) else emptyList() }
            Kids.only(filmsAndSeries(films.await(), series.await()))
        }
    }

    /** [browsing]: the titles are the genre's own shelf, so they are all of it; a search result says so in its genres. */
    fun of(titles: List<Title>, browsing: Boolean): List<Title> = sortTitles(
        titles.filter { t ->
            (kind == null || t.kind == kind) && (decade == null || decadeOf(t) == decade) &&
                (atLeast == null || (t.imdbScore ?: 0.0) >= atLeast) && (genre == null || browsing || genre in t.genres)
        },
        sort,
    )
}

/**
 * A search's answers carry no IMDb score (a catalogue's do): with a rating asked for, each one's is looked up — kept
 * once known, four at a time — or "IMDb 7+" found nothing at all. The same list when none had one to find.
 */
suspend fun rated(titles: List<Title>): List<Title> {
    val gate = Semaphore(4)
    return coroutineScope {
        titles.map { t ->
            async {
                if (t.rating != null || !t.imdb.startsWith("tt")) t
                else gate.withPermit { Meta.ratingOf(t.imdb, t.kind)?.let { t.copy(rating = it) } ?: t }
            }
        }.awaitAll()
    }
}

/** Each signed-in account and tracker by its name, with what it has as watched. */
@Composable
fun rememberAccounts(): List<Pair<String, StremioLibrary>> = listOf(
    "Stremio" to (Stremio.connected.collectAsState().value to Stremio.library.collectAsState().value),
    "Nuvio" to (Nuvio.connected.collectAsState().value to Nuvio.library.collectAsState().value),
    Simkl.name to (Simkl.connected.collectAsState().value to Simkl.library.collectAsState().value),
    Mdblist.name to (Mdblist.connected.collectAsState().value to Mdblist.library.collectAsState().value),
    AniList.NAME to (AniList.connected.collectAsState().value to AniList.library.collectAsState().value),
).filter { (_, s) -> s.first }.map { (name, s) -> name to s.second }

/** The Library's History by whose it is: what was played on this device, none of the accounts'. */
const val THIS_DEVICE = "phone"

/**
 * What the accounts have watched that isn't in this device's [history], each title once with the first account that has
 * it; one account's whole list, [from] picked; nothing of theirs for [THIS_DEVICE]. Null is everything.
 */
fun watchedOnAccounts(accounts: List<Pair<String, StremioLibrary>>, history: List<Item>, from: String?): List<Pair<Seen, String>> = when (from) {
    null -> accounts.flatMap { (name, lib) -> lib.notIn(history).map { it to name } }.distinctBy { it.first.imdb }
    THIS_DEVICE -> emptyList()
    else -> accounts.find { it.first == from }?.let { (name, lib) -> lib.notIn(emptyList()).map { it to name } }.orEmpty()
}.let { all -> Kids.only(all) { Title(it.first.imdb, it.first.kind, it.first.title) } }

/** Where an account's title stands, for its card: "Up next · S2:E4", "3 Nov · 40% in", "Watched". [paused]: its spot, if left part-way. */
fun Seen.standing(paused: Paused?): String = when {
    // No progress: the next episode up, from AniList.
    paused != null && paused.progress <= 0 -> listOfNotNull("Up next", paused.ep?.let { "S${it.season}:E${it.episode}" }).joinToString("  ·  ")
    paused != null -> listOfNotNull(last, "${paused.progress.toInt()}% in").joinToString("  ·  ")
    kind == "movie" -> "Watched"
    else -> last?.let { "Last watched $it" } ?: "Watched"
}
