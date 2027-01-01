package com.torrentviewer.core

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject

/**
 * A franchise. [films] is release order; [story], when not empty, the order events happen in. [more]:
 * another is on the way. [fromTmdb]: not from the list, so its page has to credit TMDB. [genres]: its
 * films', once [WatchOrders.tag] has them.
 */
data class WatchOrder(val id: String, val name: String, val films: List<String>, val story: List<String> = emptyList(), val more: Boolean = false, val fromTmdb: Boolean = false, val genres: List<String> = emptyList()) {
    /** Medium posters straight from the id: a card needs no title loaded first. */
    fun posters(count: Int = 3) = films.take(count).map { "https://images.metahub.space/poster/medium/$it/img" }

    /** The first film's backdrop, behind the card. */
    val art get() = "https://images.metahub.space/background/medium/${films.first()}/img"

    /** "spider man", "spiderman" and "Spider-Man" are one name: only letters and digits count. */
    fun matches(query: String): Boolean {
        fun squash(s: String) = s.lowercase().filter(Char::isLetterOrDigit)
        return squash(query) in squash(name)
    }
}

/** A hand-kept list in watch-orders.json: no key, works offline, and the order is one a person chose. */
object WatchOrders {
    val all: List<WatchOrder> by lazy {
        val text = WatchOrders::class.java.getResourceAsStream("/watch-orders.json")!!.bufferedReader().use { it.readText() }
        parseWatchOrders(text)
    }

    /** The first order a film belongs to, for the link on its page. */
    fun of(imdb: String): WatchOrder? = all.firstOrNull { imdb in it.films }

    private const val GENRES = "order-genres"
    /** Cinemeta often gives one film a single genre: The Dark Knight's first is only Crime. */
    private const val FILMS_ASKED = 2
    private const val AT_ONCE = 4
    /** Home gets to load first: on a 2GB TV this was competing with it for the CPU. */
    private const val SETTLE_MS = 5_000L

    private fun keptGenres() = runCatching { JSONObject(Kv.cached(GENRES) ?: "{}") }.getOrDefault(JSONObject())

    private fun withGenres(kept: JSONObject) = all.map { it.copy(genres = kept.strings(it.id)) }

    // What was kept is there from the first frame: the TV ranks its row once, as it comes on screen.
    private val _tagged by lazy { MutableStateFlow(withGenres(keptGenres())) }

    /** [all] with the genres known so far. */
    val tagged: StateFlow<List<WatchOrder>> get() = _tagged

    /** Each franchise's genres, from its first films. Asked for once and kept: a film's genres don't change. */
    suspend fun tag() = withContext(Dispatchers.Default) {
        val kept = keptGenres()
        val missing = all.filterNot { kept.has(it.id) }
        if (missing.isEmpty()) return@withContext
        delay(SETTLE_MS)
        missing.chunked(AT_ONCE).forEach { batch ->
            batch.map { o ->
                async { o.id to o.films.take(FILMS_ASKED).flatMap { Meta.genresOf(it) }.distinct() }
            }.awaitAll().filter { it.second.isNotEmpty() }.forEach { (id, genres) -> kept.put(id, JSONArray(genres)) }
            Kv.cache(GENRES, kept.toString())
        }
        _tagged.value = withGenres(kept)
    }
}

fun parseWatchOrders(json: String): List<WatchOrder> =
    JSONObject(json).getJSONArray("orders").objects().map {
        WatchOrder(it.getString("id"), it.getString("name"), it.strings("films"), it.strings("story"), it.optBoolean("more"))
    }

/**
 * Franchises for one viewer: those [begun] and not finished, then [genres] taking turns, so one with many
 * franchises can't crowd out the others, then the rest. Those all [seen] go last.
 */
fun rankOrders(orders: List<WatchOrder>, genres: List<String>, seen: Set<String> = emptySet(), begun: Set<String> = emptySet()): List<WatchOrder> {
    val open = orders.filterNot { o -> o.films.all { it in seen } }
    val going = open.filter { o -> o.films.any { it in begun } }
    val chosen = turns(genres.map { g -> open.filter { g in it.genres } })
    return (going + chosen + open + orders).distinct()
}

/** The row on Home: only what fits the viewer; everything when nothing does, or the genres haven't come yet. */
fun homeOrders(orders: List<WatchOrder>, genres: List<String>, seen: Set<String>, begun: Set<String>, size: Int = 12): List<WatchOrder> {
    val ranked = rankOrders(orders, genres, seen, begun)
    val fits = ranked.filter { o -> !o.films.all { it in seen } && (o.genres.any { it in genres } || o.films.any { it in begun }) }
    return (if (genres.isEmpty() || orders.all { it.genres.isEmpty() }) ranked else fits.ifEmpty { ranked }).take(size)
}

/** A TMDB collection: what is out, oldest first, by TMDB id; [more] when a part has no date yet or one still to come. */
data class TmdbCollection(val name: String, val parts: List<Int>, val more: Boolean)

/** [today] as yyyy-MM-dd, which sorts as it reads. */
fun parseCollection(json: String, today: String): TmdbCollection {
    val o = JSONObject(json)
    val parts = o.getJSONArray("parts").objects()
    val out = parts.filter { it.optString("release_date").let { d -> d.isNotBlank() && d <= today } }.sortedBy { it.optString("release_date") }
    return TmdbCollection(o.optString("name").removeSuffix(" Collection"), out.map { it.optInt("id") }, out.size < parts.size)
}

/**
 * Any film's collection, for what the list doesn't have. Release order only, and films only: TMDB has
 * no collections of series. A few small calls the first time, then a week from what was kept, an
 * answer of none included.
 */
object Tmdb {
    /**
     * TMDB under the name fewer networks block. Some providers, several in India, cut themoviedb.org off, and every call
     * simply never answered: no suggestions, cast or ratings. Where this one is cut off too, [Spare] has a copy.
     */
    private const val API = "https://api.tmdb.org/3"
    private const val API_OTHER = "https://api.themoviedb.org/3"
    private const val KEEP_MS = 7 * 24 * 60 * 60 * 1000L

    /** From the app's build; empty leaves this out. */
    var key = ""

    /** Kept on the device ([Kv.kept]): cast, people, studios, collections and episodes. Not the week's trends, which [Meta] keeps. */
    private suspend fun get(path: String): String =
        if (path.startsWith("/trending/")) ask(path) else Kv.kept("tmdb:$path") { ask(path) }

    /**
     * What [read] makes of its answers, off the main thread; null when it can't. For a page, which gives [old]: made of
     * what is kept, however long ago, that is there at once, and it is asked again only if some of it is over a day old.
     */
    private suspend fun <T : Any> soon(old: ((T) -> Unit)?, read: suspend (get: suspend (String) -> String) -> T?): T? = withContext(Dispatchers.Default) {
        if (old != null) {
            var late = false
            val kept = runCatching { read { path -> Kv.cached("tmdb:$path")!!.also { if (Kv.old("tmdb:$path")) late = true } } }.getOrNull()
            if (kept != null && !late) return@withContext kept
            kept?.let(old)
        }
        runCatching { read { get(it) } }.getOrNull()
    }

    private suspend fun ask(path: String): String {
        val query = "$path${if ('?' in path) '&' else '?'}api_key=$key"
        return try {
            Net.get(API + query, 10_000, quiet = true)
        } catch (e: HttpException) {
            // It answered. The other name is the same service and would say the same.
            throw e
        } catch (e: java.io.IOException) {
            Net.get(API_OTHER + query, 6_000, quiet = true)
        }
    }

    /** This run's answers: a film's page is often opened twice, going back and forth. */
    private val titles = java.util.concurrent.ConcurrentHashMap<String, TmdbTitle>()

    private val ids = java.util.concurrent.ConcurrentHashMap<String, Int>()

    /** TMDB's own number for a title, which plugins know it by; null with no key, or when TMDB doesn't know it. */
    suspend fun idOf(imdb: String, kind: String): Int? {
        if (key.isEmpty()) return null
        ids[imdb]?.let { return it }
        return JSONObject(get("/find/$imdb?external_source=imdb_id")).optJSONArray(if (kind == "tv") "tv_results" else "movie_results")
            ?.optJSONObject(0)?.optInt("id")?.takeIf { it > 0 }?.also { ids[imdb] = it }
    }

    /** A title's rating, cast and recommendations; null with no key, when TMDB doesn't know it, or can't be reached. */
    suspend fun title(imdb: String, kind: String, old: ((TmdbTitle) -> Unit)? = null): TmdbTitle? {
        if (key.isEmpty()) return null
        titles[imdb]?.let { return it }
        return soon(old) { get ->
            val found = JSONObject(get("/find/$imdb?external_source=imdb_id"))
            val tv = kind == "tv"
            found.optJSONArray(if (tv) "tv_results" else "movie_results")?.optJSONObject(0)?.optInt("id")?.let { id ->
                parseTmdbTitle(get(if (tv) "/tv/$id?append_to_response=credits,content_ratings,recommendations,reviews,videos" else "/movie/$id?append_to_response=credits,release_dates,recommendations,reviews,videos"), if (tv) "tv" else "movie")
            }
        }?.also { titles[imdb] = it }
    }

    /** What is asked of TMDB for the app's language; null in English, which is what everything comes in. */
    private fun wordsIn(): String? = when (val tag = I18n.language) {
        null, "en" -> null
        "pt" -> "pt-BR"
        "zh" -> "zh-CN"
        else -> tag
    }

    private val plots = java.util.concurrent.ConcurrentHashMap<String, String>()
    private val episodeWords = java.util.concurrent.ConcurrentHashMap<String, Map<Int, Pair<String?, String?>>>()

    /** A title's story in the app's language; null in English, or when TMDB has none in it. */
    suspend fun plot(imdb: String, kind: String): String? {
        val lang = wordsIn() ?: return null
        plots["$imdb:$lang"]?.let { return it }
        return withContext(Dispatchers.Default) {
            runCatching {
                val id = idOf(imdb, kind) ?: return@runCatching null
                JSONObject(get("/${if (kind == "tv") "tv" else "movie"}/$id?language=$lang")).str("overview")?.also { plots["$imdb:$lang"] = it }
            }.getOrNull()
        }
    }

    /** A season's episodes in the app's language: see [parseEpisodeWords]. Empty in English. */
    suspend fun episodeWords(imdb: String, season: Int): Map<Int, Pair<String?, String?>> {
        val lang = wordsIn() ?: return emptyMap()
        val slot = "$imdb:$season:$lang"
        episodeWords[slot]?.let { return it }
        return withContext(Dispatchers.Default) {
            runCatching {
                val id = idOf(imdb, "tv") ?: return@runCatching emptyMap()
                parseEpisodeWords(get("/tv/$id/season/$season?language=$lang")).also { episodeWords[slot] = it }
            }.getOrDefault(emptyMap())
        }
    }

    /** A page (from 1) of what [studio] made, or its network shows, narrowed as [studioQuery] says. [kind] is "movie" or "tv". Throws when TMDB can't be reached. */
    suspend fun madeBy(studio: Studio, kind: String, page: Int, genre: String? = null, decade: Int? = null, atLeast: Int? = null): List<TmdbCard> = withContext(Dispatchers.Default) {
        parseCards(get(studioQuery(studio, kind, page, genre, decade, atLeast)), kind)
    }

    /** A series' episodes, and whatever else [meta] lacks, where Cinemeta has none: see [fillSeries]. As it was with no key, or when TMDB doesn't know it. */
    suspend fun fillSeries(meta: JSONObject, imdb: String) {
        val id = idOf(imdb, "tv") ?: return
        val show = JSONObject(get("/tv/$id"))
        val numbers = show.optJSONArray("seasons")?.objects().orEmpty().map { it.optInt("season_number") }
        // TMDB adds at most twenty to one answer.
        val seasons = numbers.chunked(20).flatMap { some ->
            val got = JSONObject(get("/tv/$id?append_to_response=" + some.joinToString(",") { "season/$it" }))
            some.mapNotNull { got.optJSONObject("season/$it") }
        }
        fillSeries(meta, imdb, show, seasons)
    }

    private val stills = java.util.concurrent.ConcurrentHashMap<String, Map<Int, String>>()

    /**
     * A series season's episode stills, by episode number: metahub, where Cinemeta's stills point, has none past
     * season 1 for much of anime (Jujutsu Kaisen's 2–4 answer 404), and every episode showed the show's backdrop.
     * Empty with no key, or when TMDB can't be reached.
     */
    suspend fun stills(imdb: String, season: Int, old: ((Map<Int, String>) -> Unit)? = null): Map<Int, String> {
        if (key.isEmpty()) return emptyMap()
        stills["$imdb:$season"]?.let { return it }
        return soon(old) { get ->
            JSONObject(get("/find/$imdb?external_source=imdb_id")).optJSONArray("tv_results")?.optJSONObject(0)?.optInt("id")
                ?.let { id -> parseStills(get("/tv/$id/season/$season")) }
        }?.also { stills["$imdb:$season"] = it }.orEmpty()
    }

    private val posters = java.util.concurrent.ConcurrentHashMap<String, String>()

    /** [poster]'s answer, when it is in already. */
    fun knownPoster(imdb: String): String? = posters[imdb]

    /**
     * A title's poster without its lettering, for a tall screen: a wide picture cut to one is a strip of its middle.
     * The usual poster when TMDB has none, or can't be reached.
     */
    suspend fun poster(t: Title): String? {
        posters[t.imdb]?.let { return it }
        val plain = try {
            idOf(t.imdb, t.kind)?.let { parsePlainPoster(get("/${if (t.kind == "tv") "tv" else "movie"}/$it/images?include_image_language=null")) }
        } catch (e: java.io.IOException) {
            return t.poster
        } catch (e: org.json.JSONException) {
            null
        }
        return (plain ?: t.poster)?.also { posters[t.imdb] = it }
    }

    private val people = java.util.concurrent.ConcurrentHashMap<Int, TmdbPerson>()

    /** Already asked for this run: going back to a person's page lands where it was, not on an empty one. */
    fun knownPerson(id: Int): TmdbPerson? = people[id]

    suspend fun person(id: Int, old: ((TmdbPerson) -> Unit)? = null): TmdbPerson? {
        if (key.isEmpty()) return null
        people[id]?.let { return it }
        return soon(old) { get -> parseTmdbPerson(get("/person/$id?append_to_response=combined_credits")) }?.also { people[id] = it }
    }

    /** What the app knows a card by; null if TMDB has none for it, and it can't be opened. */
    suspend fun imdbOf(card: TmdbCard): String? {
        val slot = "${card.kind}/${card.id}"
        return imdbs[slot] ?: runCatching { JSONObject(get("/$slot/external_ids")).str("imdb_id") }.getOrNull()?.also { imdbs[slot] = it }
    }
    private val imdbs = java.util.concurrent.ConcurrentHashMap<String, String>()

    /** What's trending on TMDB this week, as titles by their IMDb id (one without is left out); empty with no key. */
    suspend fun trending(kind: String): List<Title> {
        if (key.isEmpty()) return emptyList()
        val type = if (kind == "tv") "tv" else "movie"
        val found = parseTrending(get("/trending/$type/week"), kind)
        return coroutineScope {
            found.map { t -> async { runCatching { JSONObject(get("/$type/${t.imdb}/external_ids")).str("imdb_id") }.getOrNull()?.let { t.copy(imdb = it) } } }.awaitAll()
        }.filterNotNull()
    }

    private fun slot(imdb: String) = "tmdb-order:$imdb"

    private fun keep(imdb: String, order: WatchOrder?) = Kv.setGlobal(
        slot(imdb),
        JSONObject().put("at", System.currentTimeMillis()).apply {
            order?.let { put("id", it.id).put("name", it.name).put("films", JSONArray(it.films)).put("more", it.more) }
        }.toString(),
    )

    /** The order this film belongs to, or null for none, for no key, and when TMDB can't be reached. */
    suspend fun orderOf(imdb: String): WatchOrder? {
        if (key.isEmpty()) return null
        runCatching { JSONObject(Kv.global(slot(imdb)) ?: "") }.getOrNull()?.takeIf { System.currentTimeMillis() - it.optLong("at") < KEEP_MS }?.let { kept ->
            return if (kept.has("id")) WatchOrder(kept.getString("id"), kept.getString("name"), kept.strings("films"), more = kept.optBoolean("more"), fromTmdb = true) else null
        }
        return withContext(Dispatchers.Default) { runCatching { fetch(imdb).also { keep(imdb, it) } }.getOrNull() }
    }

    private suspend fun fetch(imdb: String): WatchOrder? {
        val movie = JSONObject(get("/find/$imdb?external_source=imdb_id")).optJSONArray("movie_results")?.optJSONObject(0)?.optInt("id") ?: return null
        val collection = JSONObject(get("/movie/$movie")).optJSONObject("belongs_to_collection")?.optInt("id") ?: return null
        val found = parseCollection(get("/collection/$collection"), isoNow().take(10))
        val films = coroutineScope {
            found.parts.map { part -> async { runCatching { JSONObject(get("/movie/$part/external_ids")).str("imdb_id") }.getOrNull() } }.awaitAll()
        }.filterNotNull()
        return WatchOrder("tmdb-$collection", found.name, films, more = found.more, fromTmdb = true).takeIf { films.size >= 2 && imdb in films }
    }
}

/** Films seen through: played here past [WATCHED_AT], or marked on a connected account. */
fun watchedFilms(history: List<Item>, library: StremioLibrary): Set<String> =
    library.films + history.filter { it.ratio >= WATCHED_AT }.mapNotNull { it.imdb }

/** The first in [order] not seen yet; null once all of them are. */
fun nextUp(order: List<String>, seen: Set<String>): String? = order.firstOrNull { it !in seen }

/** "3 films", then how far along, or that more are coming. */
fun orderLine(order: WatchOrder, seen: Set<String>): String {
    val done = order.films.count { it in seen }
    return listOfNotNull(
        "${order.films.size} films",
        "$done watched".takeIf { done > 0 },
        "more coming".takeIf { order.more },
    ).joinToString("  ·  ")
}

/** "19h 12m": what the order adds up to. */
fun totalRuntime(titles: List<Title>): String? {
    val minutes = titles.sumOf { (runtimeSeconds(it.runtime) / 60).toInt() }
    return if (minutes > 0) "${minutes / 60}h ${minutes % 60}m" else null
}
