package com.torrentviewer.core

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.util.concurrent.ConcurrentHashMap

data class Episode(
    /** Cinemeta's own "tt10986410:1:2". */
    val id: String,
    val season: Int,
    val episode: Int,
    val name: String,
    val overview: String?,
    val thumbnail: String?,
    val released: String?,
)

/** A browsable title, from Stremio's public Cinemeta (no API key needed). */
data class Title(
    val imdb: String,
    /** "movie" or "tv". */
    val kind: String,
    val title: String,
    val year: String? = null,
    val rating: String? = null,
    val genres: List<String> = emptyList(),
    val poster: String? = null,
    val plot: String? = null,
    val cast: List<String> = emptyList(),
    val directors: List<String> = emptyList(),
    val awards: String? = null,
    val backdrop: String? = null,
    val logo: String? = null,
    val runtime: String? = null,
    /** YouTube video id, from /meta only. */
    val trailer: String? = null,
    /** Cinemeta's release date, an ISO timestamp ("2026-12-18T00:00:00.000Z"): a film's comes to Upcoming. */
    val released: String? = null,
    /** Series only, and only from /meta — a catalog row carries no episode list. */
    val episodes: List<Episode> = emptyList(),
    /** Its Stremio type — "movie", "series", "channel", "tv" or an addon's own — which addons are asked by. */
    val type: String = if (kind == "movie") "movie" else "series",
) {
    val isSeries get() = kind == "tv"
    val art get() = backdrop ?: poster

    /** 16:9 art for a landscape card; MetaHub carries a background for nearly every IMDb id. */
    val wide get() = backdrop ?: poster?.takeIf { !imdb.startsWith("tt") } ?: "https://images.metahub.space/background/medium/$imdb/img"

    /** Cinemeta files anime under "Animation"; an anime source answers nothing for a Western cartoon anyway. */
    val isAnime get() = genres.any { it == ANIME_GENRE || it == "Animation" }

    /** One Piece's thousand episodes in arc "seasons": listed by the number everyone knows them by instead. */
    val numberedThrough get() = isAnime && episodes.count { it.season > 0 } > 100

    /** "2021 · 2h 35m · Sci-Fi · Drama" */
    fun facts(): List<String> = listOfNotNull(year?.take(9), runtime?.let(::runtimeLabel)) + genres.take(3)
}

/**
 * Cinemeta gives some series a runtime of "1 min". Shown, a title page read "2005–2010 · 1 min";
 * worse, it is what a stream's bitrate is worked out from before the file's own length is known,
 * and a 1 GB episode over 60 s is a film nobody's line could play. Under five minutes is not kept.
 */
internal fun plausibleRuntime(runtime: String): Boolean =
    rx("(\\d+)\\s*min", RegexOption.IGNORE_CASE).matchEntire(runtime.trim())?.groupValues?.get(1)?.toIntOrNull()?.let { it >= 5 } ?: true

/** "107 min" as "1h 47m" from the hour up; anything else as it came. */
fun runtimeLabel(runtime: String): String {
    val minutes = rx("(\\d+)\\s*min", RegexOption.IGNORE_CASE).matchEntire(runtime.trim())?.groupValues?.get(1)?.toInt() ?: return runtime
    return when {
        minutes < 60 -> runtime
        minutes % 60 == 0 -> "${minutes / 60}h"
        else -> "${minutes / 60}h ${minutes % 60}m"
    }
}

/** Not a Cinemeta genre: asking for it switches to the Kitsu anime catalogue. */
const val ANIME_GENRE = "Anime"

/** Before a genre, or alone for all of them: [Meta.catalog] answers with the best by IMDb rating. */
const val TOP_SHELF = "top:"

/** As a genre: TMDB's trending this week, not Cinemeta's all-time popular; that list stands in with no TMDB. */
const val TRENDING_SHELF = "trending"

/** The IMDb rating as a number; null when it has none yet. */
val Title.imdbScore get() = rating?.toDoubleOrNull()

private const val TOP_SIZE = 60

/** Best first, each title once. Unrated titles can't be ranked, so they aren't. */
fun bestRated(titles: List<Title>): List<Title> =
    titles.filter { it.imdbScore != null }.distinctBy { it.imdb }.sortedByDescending { it.imdbScore }.take(TOP_SIZE)

/** One from each list in turn: no list crowds out the others. */
fun <T> turns(lists: List<List<T>>): List<T> =
    (0 until (lists.maxOfOrNull { it.size } ?: 0)).flatMap { i -> lists.mapNotNull { it.getOrNull(i) } }

/** [turns], each title once. */
fun interleave(lists: List<List<Title>>): List<Title> = turns(lists).distinctBy { it.imdb }

/** A chart over several genres: each gets its share of the [size] places, then they rank by rating together. */
fun mixTop(lists: List<List<Title>>, size: Int): List<Title> = interleave(lists).take(size).sortedByDescending { it.imdbScore }

val GENRES = listOf(
    ANIME_GENRE, "Action", "Adventure", "Animation", "Comedy", "Crime", "Documentary", "Drama", "Family", "Fantasy",
    "History", "Horror", "Mystery", "Romance", "Sci-Fi", "Sport", "Thriller", "War", "Western",
)

fun kindOfGenre(genre: String) = if (genre == ANIME_GENRE) "tv" else "movie"

/**
 * The viewer's addon catalogue to show in place of a Cinemeta row of [type] while Cinemeta refuses: the
 * first, in their order, that lists without being asked anything — or, for a [genre] row, one that takes a
 * genre. A Cinemeta addon is no help, as it is the one refusing.
 */
fun standIn(addons: List<Addon>, type: String, genre: String?): Pair<Addon, AddonCatalog>? =
    addons.filter { it.on && "cinemeta" !in it.url }.firstNotNullOfOrNull { a ->
        a.catalogs.firstOrNull { it.type == type && if (genre == null) !it.required else it.genres }?.let { a to it }
    }

object Meta {
    private const val BASE = "https://v3-cinemeta.strem.io/meta"
    /** Popularity shelves, asked for directly to save a redirect per rail. */
    private const val CATALOG = "https://cinemeta-catalogs.strem.io/top/catalog"
    /** Search has to go through the front door, which actually reads the query. */
    private const val SEARCH = "https://v3-cinemeta.strem.io/catalog"
    private const val ANIME = "https://anime-kitsu.strem.fun/catalog/series/kitsu-anime-trending.json"
    private const val ANIME_TOP = "https://anime-kitsu.strem.fun/catalog/series/kitsu-anime-rating"
    private const val ANIME_POPULAR = "https://anime-kitsu.strem.fun/catalog/series/kitsu-anime-popular"
    /** 300 of the most popular: past that a genre has nothing left rated high enough to rank. */
    private const val TOP_PAGES = 6

    /** A day: charts move slowly and ratings slower. */
    private const val TTL = 24 * 60 * 60 * 1000L
    /** An addon's list can be of what came out in the last hour: kept a day, it looked as if it never changed. */
    private const val RENEW_AFTER = 20 * 60 * 1000L
    /** Bumped whenever Title gains a field, so old snapshots are never read back. */
    private const val STORE = "meta:tv7:"

    private val memory = ConcurrentHashMap<String, Any>()
    /** When each of those is from: an app left open for days, as on a TV, kept its first day's shelves. */
    private val fetchedAt = ConcurrentHashMap<String, Long>()

    /**
     * Calibration knobs. Cinemeta limits by IP, and on mobile data one IP is shared by a whole carrier's
     * worth of phones: a cold start used to send it dozens of requests at once, and the rest of them were
     * refused. A few at a time, and once it says too many, none for a while.
     */
    private const val CINEMETA_AT_ONCE = 4
    private const val CINEMETA_REST_MS = 60_000L
    private val cinemetaGate = Semaphore(CINEMETA_AT_ONCE)
    @Volatile private var cinemetaRestUntil = 0L

    /** Every Cinemeta request, through [cinemetaGate]; refused at once while it is resting. Other hosts pass straight through. */
    private suspend fun cinemeta(url: String, quiet: Boolean = false): String {
        if ("cinemeta" !in url) return Net.get(url, quiet = quiet)
        fun resting() = System.currentTimeMillis() < cinemetaRestUntil
        if (resting()) throw java.io.IOException("Cinemeta asked to wait")
        return cinemetaGate.withPermit {
            if (resting()) throw java.io.IOException("Cinemeta asked to wait")
            try {
                Net.get(url, quiet = quiet)
            } catch (e: HttpException) {
                if (e.code == 429) {
                    cinemetaRestUntil = System.currentTimeMillis() + maxOf(e.retryAfterMs, CINEMETA_REST_MS)
                    android.util.Log.w("meta", "Cinemeta said too many requests: resting ${maxOf(e.retryAfterMs, CINEMETA_REST_MS) / 1000}s")
                }
                throw e
            }
        }
    }

    /**
     * Memory over disk over network; a stale disk copy is served if the fetch fails. Off the main
     * thread past the memory: callers are on it, and a chart alone parses megabytes of JSON, which
     * on the TV held pages still and left a third of the frames late. A stale copy goes to [old] at once, for a page
     * to show until the answer is in.
     */
    private suspend fun <T> remember(key: String, read: (String) -> T, write: (T) -> String, ttl: Long = TTL, old: ((T) -> Unit)? = null, fetch: suspend () -> T): T {
        @Suppress("UNCHECKED_CAST")
        (memory[key] as T?)?.let { if (System.currentTimeMillis() - (fetchedAt[key] ?: 0L) < ttl) return it }
        return withContext(Dispatchers.Default) {
            var stale: T? = null
            Kv.cached(STORE + key)?.let { raw ->
                runCatching {
                    val o = JSONObject(raw)
                    val value = read(o.getString("value"))
                    if (System.currentTimeMillis() - o.getLong("at") < ttl) {
                        memory[key] = value as Any
                        fetchedAt[key] = o.getLong("at")
                        return@withContext value
                    }
                    stale = value
                }
            }
            stale?.let { old?.invoke(it) }
            try {
                val value = fetch()
                memory[key] = value as Any
                fetchedAt[key] = System.currentTimeMillis()
                Kv.cache(STORE + key, JSONObject().put("at", System.currentTimeMillis()).put("value", write(value)).toString())
                value
            } catch (e: Exception) {
                stale ?: throw e
            }
        }
    }

    /** Shelves already in memory, for painting a remount on its first frame. */
    @Suppress("UNCHECKED_CAST")
    fun peekCatalog(kind: String, genre: String?): List<Title>? = memory["shelf:$kind:${genre.orEmpty()}"] as List<Title>?

    /**
     * A [genre] starting [ADDON_SHELF] is one of the viewer's addons' catalogues, by [Addons.shelves]' key.
     * A Cinemeta row it can't get, with no copy kept, is filled from the viewer's own catalogue addon
     * instead ([standIn]) — not kept, so Cinemeta is asked again once it has rested. [old] is given yesterday's row,
     * if that is what is kept, while today's is asked for.
     */
    suspend fun catalog(kind: String, genre: String? = null, old: ((List<Title>) -> Unit)? = null): List<Title> =
        shelf(kind, genre, old = old).ifEmpty { if (genre == TRENDING_SHELF) catalog(kind) else if (genre == ANIME_GENRE || genre?.startsWith(ADDON_SHELF) == true || genre?.startsWith(TOP_SHELF) == true) emptyList() else standInShelf(kind, genre) }

    /**
     * An addon's or a media server's row as it is now, asked for again once it is [RENEW_AFTER] old; as it was if that
     * fails. [catalog] still answers with the day's copy, so a row is up at once and this then puts right what changed.
     */
    suspend fun renewed(kind: String, genre: String): List<Title> = shelf(kind, genre, RENEW_AFTER)

    private suspend fun standInShelf(kind: String, genre: String?): List<Title> = runCatching {
        val key = "standin:$kind:${genre.orEmpty()}"
        @Suppress("UNCHECKED_CAST")
        (memory[key] as List<Title>?)?.let { return@runCatching it }
        val (a, c) = standIn(Addons.list.value, if (kind == "tv") "series" else "movie", genre) ?: return@runCatching emptyList()
        val metas = JSONObject(Net.get("${a.url}/catalog/${c.type}/${enc(c.id)}${genre?.let { "/genre=${enc(it)}" }.orEmpty()}.json", quiet = true)).optJSONArray("metas")
        toTitles(metas ?: JSONArray(), kindOfType(c.type), anyId = true, type = c.type).also { if (it.isNotEmpty()) memory[key] = it }
    }.getOrDefault(emptyList())

    private suspend fun shelf(kind: String, genre: String?, ttl: Long = TTL, old: ((List<Title>) -> Unit)? = null): List<Title> = runCatching {
        // Kitsu's catalogue is series: asked for as films too (Search's anime filter, films and series), the same
        // anime came back labelled films, won the de-duplication, and opened as film pages with no seasons.
        // Before the cache, as what was kept under that key is that list.
        if (genre == ANIME_GENRE && kind != "tv") return@runCatching emptyList()
        remember("shelf:$kind:${genre.orEmpty()}", ::titlesFrom, ::titlesJson, ttl, old) {
            if (genre?.startsWith(ADDON_SHELF) == true) {
                MediaServers.shelf(genre)?.let { (server, library) -> return@remember MediaServers.newest(server, library) }
                val (addon, list) = Addons.shelf(genre) ?: error("addon gone")
                val metas = JSONObject(Net.get("${addon.url}/catalog/${list.type}/${enc(list.id)}.json", quiet = true)).optJSONArray("metas") ?: JSONArray()
                return@remember toTitles(metas, kindOfType(list.type), anyId = true, type = list.type)
            }
            if (genre?.startsWith(TOP_SHELF) == true) return@remember topRated(kind, genre.removePrefix(TOP_SHELF).ifEmpty { null })
            // Thrown, not kept empty: no key or no answer, and Cinemeta's popular list stands in.
            if (genre == TRENDING_SHELF) return@remember Tmdb.trending(kind).ifEmpty { error("no trending") }
            val type = if (kind == "tv") "series" else "movie"
            val url = if (genre == ANIME_GENRE) ANIME else "$CATALOG/$type/top${genre?.let { "/genre=${enc(it)}" }.orEmpty()}.json"
            toTitles(JSONObject(cinemeta(url)).optJSONArray("metas") ?: JSONArray(), kind)
        }
    }.getOrDefault(emptyList())

    /**
     * IMDb's best of a genre. Cinemeta has no list by rating (its imdbRating catalogue is new releases), so
     * this reads well down the popular list and ranks that: being popular is what rules out a 9.8 from forty votes.
     */
    private suspend fun topRated(kind: String, genre: String?): List<Title> = coroutineScope {
        val type = if (kind == "tv") "series" else "movie"
        val pages = if (genre == ANIME_GENRE && kind == "tv") (0 until 5).map { "$ANIME_TOP/skip=${it * 20}.json" }
        else {
            val named = (if (genre == ANIME_GENRE) "Animation" else genre)?.let { "genre=${enc(it)}&" }.orEmpty()
            (0 until TOP_PAGES).map { "$CATALOG/$type/top/${named}skip=${it * 50}.json" }
        }
        read(pages, kind).let(::bestRated).also { check(it.isNotEmpty()) { "no top list" } }
    }

    /** Several pages of a catalogue at once, in their order; one that fails just leaves its titles out. */
    private suspend fun read(pages: List<String>, kind: String): List<Title> = coroutineScope {
        pages.map { url ->
            async { runCatching { toTitles(JSONObject(cinemeta(url, quiet = true)).optJSONArray("metas") ?: JSONArray(), kind) }.getOrDefault(emptyList()) }
        }.awaitAll().flatten()
    }

    /**
     * What [PressMe] picks from: a few hundred of the most popular films ("movie"), series ("tv") or anime of a [genre],
     * whatever they are rated. [deep] looks twice as far down: few have several genres at once. Kept while the app runs.
     */
    suspend fun pool(kind: String, genre: String?, deep: Boolean = false): List<Title> {
        val key = "pool:$kind:${genre.orEmpty()}:$deep"
        @Suppress("UNCHECKED_CAST")
        (memory[key] as List<Title>?)?.let { return it }
        val named = genre?.let { "genre=${enc(it)}&" }.orEmpty()
        val pages = if (kind == PressMe.ANIME) (0 until 10).map { "$ANIME_POPULAR/${named}skip=${it * 20}.json" }
        else (0 until if (deep) 2 * TOP_PAGES else TOP_PAGES).map { "$CATALOG/${if (kind == "tv") "series" else "movie"}/top/${named}skip=${it * 50}.json" }
        return read(pages, if (kind == PressMe.ANIME) "tv" else kind).distinctBy { it.imdb }.also { if (it.isNotEmpty()) memory[key] = it }
    }

    /** The chart for several [genres] at once. */
    suspend fun topOf(kind: String, genres: List<String>): List<Title> = mixTop(genres.map { catalog(kind, TOP_SHELF + it) }, TOP_SIZE)

    /** The same, if every genre's list is already in memory. */
    fun peekTopOf(kind: String, genres: List<String>): List<Title>? =
        mixTop(genres.map { peekCatalog(kind, TOP_SHELF + it) ?: return null }, TOP_SIZE)

    /**
     * A card's title in full, for its IMDb rating and art; not kept, as the whole answer is. While Cinemeta
     * rests, TMDB's own rating from the card stands in, so the row still has its scores.
     */
    private suspend fun cardTitle(card: TmdbCard): Title? {
        val imdb = Tmdb.imdbOf(card) ?: return null
        val type = if (card.kind == "tv") "series" else "movie"
        return runCatching { toTitles(JSONArray().put(JSONObject(cinemeta("$BASE/$type/$imdb.json", quiet = true)).getJSONObject("meta").put("imdb_id", imdb)), card.kind).first() }
            .getOrElse { Title(imdb, card.kind, card.title, year = card.year, rating = card.rating, poster = card.poster) }
    }

    /**
     * What to watch next, from TMDB's recommendations for the viewer's own titles ([seeds], newest first,
     * as IMDb id and kind). Empty with no key. Kept a day, for that set of titles.
     */
    suspend fun forYou(seeds: List<Pair<String, String>>): ForYou = runCatching {
        remember("foryou:" + seeds.joinToString(",") { it.first }, ::forYouFrom, ::forYouJson) {
            coroutineScope {
                val asked = seeds.map { (imdb, kind) -> async { title(imdb, kind)?.title to Tmdb.title(imdb, kind)?.similar.orEmpty() } }.awaitAll()
                val plan = planForYou(asked.mapNotNull { (name, cards) -> name?.takeIf { it.isNotEmpty() && cards.isNotEmpty() }?.let { it to cards } })
                val gate = Semaphore(8)
                val found = (plan.picks.map { it.first } + plan.rails.flatMap { it.second }).distinct()
                    .map { card -> async { gate.withPermit { card to cardTitle(card) } } }.awaitAll()
                    .mapNotNull { (card, title) -> title?.takeIf(::worthSuggesting)?.let { card to it } }.toMap()
                ForYou(
                    plan.picks.mapNotNull { (card, because) -> found[card]?.let { Pick(it, because) } },
                    plan.rails.map { (name, cards) -> name to cards.mapNotNull { found[it] } },
                ).also { check(it.picks.isNotEmpty()) { "nothing to suggest" } }
            }
        }
    }.getOrDefault(ForYou())

    /**
     * A title's full entry: from the viewer's meta addons first, in their order and by the types they
     * list for the id, so an addon's own ids ("kitsu:…", a channel's) open too; Cinemeta for an IMDb id
     * none of them knows. A page gives [old]: it opens on a copy of any age, and is put right by the answer.
     */
    suspend fun title(imdb: String, kind: String, old: ((Title) -> Unit)? = null): Title? = runCatching {
        // "title2": what was kept under "title" may be such a stub film for a series.
        remember("title2:$kind:$imdb", { titlesFrom(it).first() }, { titlesJson(listOf(it)) }, old = old) {
            fromAddons(imdb, kind)?.let { return@remember it }
            require(imdb.startsWith("tt")) { "no meta addon for $imdb" }
            val type = if (kind == "tv") "series" else "movie"
            val meta = JSONObject(cinemeta("$BASE/$type/$imdb.json")).optJSONObject("meta") ?: JSONObject()
            meta.put("imdb_id", imdb)
            // Cinemeta lists some series it has nothing for (Air Crash Investigation is "{}"): the page had no episodes to choose.
            if (kind == "tv" && toEpisodes(meta.optJSONArray("videos")).isEmpty()) try {
                Tmdb.fillSeries(meta, imdb)
            } catch (e: java.io.IOException) {
                android.util.Log.w("meta", "no episodes for $imdb: ${e.message}")
            }
            // Not kept as the answer for a day: nobody had it, or TMDB couldn't be reached.
            check(meta.has("name")) { "nothing known of $imdb" }
            toTitles(JSONArray().put(meta), kind, withEpisodes = true).first().let { if (it.numberedThrough) withStills(it) else it }
        }
    }.getOrNull()

    /**
     * A series' videos in Stremio's order, for [watchedEps] and [withWatched]: Cinemeta's own, not a page's. A copy up to
     * a week old does while it [fits]; else it is asked for again, an hour apart. Throws when it can't be had.
     */
    suspend fun stremioVideos(imdb: String, fits: (List<StremioVideo>) -> Boolean): List<StremioVideo> {
        suspend fun within(ttl: Long) = remember("videos:$imdb", { raw ->
            JSONArray(raw).let { a -> List(a.length()) { i -> a.getJSONArray(i).let { v -> StremioVideo(v.getString(0), Ep(v.getInt(1), v.getInt(2))) } } }
        }, { list -> JSONArray(list.map { JSONArray(listOf(it.id, it.ep.season, it.ep.episode)) }).toString() }, ttl) {
            stremioVideos(JSONObject(cinemeta("$BASE/series/$imdb.json", quiet = true)).optJSONObject("meta")?.optJSONArray("videos"))
        }
        return within(7 * TTL).takeIf(fits) ?: within(TTL / 24)
    }

    /** Just a film's genres, for [WatchOrders.tag]: no addons asked, and nothing built or kept but the names. */
    suspend fun genresOf(imdb: String): List<String> = runCatching {
        val meta = JSONObject(cinemeta("$BASE/movie/$imdb.json", quiet = true)).getJSONObject("meta")
        (meta.optJSONArray("genre") ?: meta.optJSONArray("genres"))?.let { g -> (0 until g.length()).map { g.optString(it) } }.orEmpty()
    }.getOrDefault(emptyList())

    /**
     * Just a title's IMDb score, for a search filtered by rating: Cinemeta's search answers carry none, so "IMDb 7+"
     * found nothing. Nothing built but the number, kept as [title] is; null when IMDb has none.
     */
    suspend fun ratingOf(imdb: String, kind: String): String? = runCatching {
        remember("rating:$imdb", { it }, { it }) {
            val type = if (kind == "tv") "series" else "movie"
            JSONObject(cinemeta("$BASE/$type/$imdb.json", quiet = true)).getJSONObject("meta").optString("imdbRating")
        }.takeIf { it.isNotBlank() }
    }.getOrNull()

    private suspend fun fromAddons(id: String, kind: String): Title? {
        val first = if (kind == "tv") "series" else "movie"
        for (a in Addons.list.value) for (type in a.metaTypes(id, first)) {
            val meta = runCatching { a.get("meta", type, id).optJSONObject("meta") }.getOrNull() ?: continue
            // Kept under the id it was asked by: History, My List and the page all know it so.
            meta.put("imdb_id", id)
            val real = meta.str("type") ?: type
            val got = toTitles(JSONArray().put(meta), kindOfType(real), withEpisodes = true, anyId = true, type = real).firstOrNull() ?: continue
            // A series asked for comes back only as a series with its episodes. An addon that wouldn't answer it as
            // one, asked again as a film, gave a stub film of the same id — and every anime opened as a film page,
            // sources and no seasons. Cinemeta, or the next addon, has the series.
            if ((kind == "tv" && !got.isSeries) || (got.isSeries && got.episodes.isEmpty())) continue
            return got
        }
        return null
    }

    /** Every addon catalogue that takes a search, at once; one failing is normal. */
    suspend fun searchAddons(query: String): List<Title> = coroutineScope {
        Addons.searchable().map { (a, c) ->
            async {
                runCatching {
                    val metas = JSONObject(Net.get("${a.url}/catalog/${c.type}/${enc(c.id)}/search=${enc(query)}.json", quiet = true)).optJSONArray("metas")
                    toTitles(metas ?: JSONArray(), kindOfType(c.type), anyId = true, type = c.type)
                }.getOrDefault(emptyList())
            }
        }.awaitAll().flatten()
    }

    /**
     * Long anime: Cinemeta's episode stills are mostly 404s, TVmaze has nearly every one.
     * TVmaze counts seasons by year and recaps as episodes, so they pair up by air date
     * (a day either way: Cinemeta's is UTC, TVmaze's local) — 1165 of One Piece's 1179.
     */
    private suspend fun withStills(t: Title): Title = runCatching {
        val show = JSONObject(Net.get("https://api.tvmaze.com/lookup/shows?imdb=${t.imdb}", quiet = true)).getInt("id")
        val byDay = JSONArray(Net.get("https://api.tvmaze.com/shows/$show/episodes", quiet = true)).objects()
            .mapNotNull { o -> o.optJSONObject("image")?.str("medium")?.let { o.optString("airdate") to it } }
            .groupBy({ it.first }, { it.second }).mapValues { ArrayDeque(it.value) }
        val day = java.text.SimpleDateFormat("yyyy-MM-dd", java.util.Locale.US).apply { timeZone = java.util.TimeZone.getTimeZone("UTC") }
        t.copy(episodes = t.episodes.map { e ->
            val aired = e.released?.take(10)?.takeIf { e.season > 0 }?.let { runCatching { day.parse(it) }.getOrNull() } ?: return@map e
            listOf(0, 1, -1).firstNotNullOfOrNull { byDay[day.format(java.util.Date(aired.time + it * 86_400_000L))]?.removeFirstOrNull() }
                ?.let { e.copy(thumbnail = it) } ?: e
        })
    }.getOrDefault(t)

    /**
     * IMDb ids in Cinemeta's Family catalogues, most popular first: 1000 films and 500 series.
     * Those go by IMDb's full genre list; a title's own is cut to three, and Toy Story's has no Family.
     * Cached a day like the shelves, as ids only.
     */
    suspend fun familyIds(): Set<String> = runCatching {
        remember("family-ids", { raw -> JSONArray(raw).let { a -> (0 until a.length()).map(a::getString).toSet() } }, { JSONArray(it.toList()).toString() }) {
            coroutineScope {
                // Fifty to a page; a page that fails just leaves its titles out.
                val pages = (0 until 20).map { "movie" to it * 50 } + (0 until 10).map { "series" to it * 50 }
                pages.map { (type, skip) ->
                    async {
                        runCatching {
                            JSONObject(cinemeta("$CATALOG/$type/top/genre=Family&skip=$skip.json", quiet = true))
                                .optJSONArray("metas")?.objects().orEmpty().mapNotNull { it.str("imdb_id") ?: it.str("id") }
                        }.getOrDefault(emptyList())
                    }
                }.awaitAll().flatten().toSet().also { check(it.isNotEmpty()) { "no family titles" } }
            }
        }
    }.getOrDefault(emptySet())

    /** Not persisted: queries are one-off. */
    suspend fun search(query: String, kind: String): List<Title> = runCatching {
        val key = "find:$kind:${query.lowercase()}"
        @Suppress("UNCHECKED_CAST")
        (memory[key] as List<Title>?) ?: run {
            val type = if (kind == "tv") "series" else "movie"
            toTitles(JSONObject(cinemeta("$SEARCH/$type/top/search=${enc(query)}.json")).optJSONArray("metas") ?: JSONArray(), kind)
                .also { memory[key] = it }
        }
    }.getOrDefault(emptyList())

    /**
     * Cinemeta's most popular films or series, most popular first, as IMDb ids: [POPULAR_PAGES] of its popular
     * list, kept a day. What search ranks by, so one wanted by everyone outranks one that only shares its name.
     * A page that fails just leaves its titles out.
     */
    suspend fun popularIds(kind: String): List<String> = runCatching {
        remember("popular-ids:$kind", { raw -> JSONArray(raw).let { a -> (0 until a.length()).map(a::getString) } }, { JSONArray(it).toString() }) {
            val type = if (kind == "tv") "series" else "movie"
            coroutineScope {
                (0 until POPULAR_PAGES).map { page ->
                    async {
                        runCatching {
                            JSONObject(cinemeta("$CATALOG/$type/top/skip=${page * 50}.json", quiet = true))
                                .optJSONArray("metas")?.objects().orEmpty().mapNotNull { it.str("imdb_id") ?: it.str("id") }
                        }.getOrDefault(emptyList())
                    }
                }.awaitAll().flatten().distinct().also { check(it.isNotEmpty()) { "no popular titles" } }
            }
        }
    }.getOrDefault(emptyList())

    /**
     * Search, most wanted first: films, series and the viewer's addon catalogues together, by [rankSearch]
     * over Cinemeta's popular lists. Asked at once; a list that fails is just left out.
     */
    suspend fun searchAll(query: String, addons: Boolean = true): List<Title> = coroutineScope {
        val films = async { search(query, "movie") }
        val series = async { search(query, "tv") }
        val mine = async { if (addons) searchAddons(query) else emptyList() }
        val popular = async { popularIds("movie") to popularIds("tv") }
        val (popularFilms, popularSeries) = popular.await()
        rankSearch(query, films.await(), series.await(), mine.await(), popularFilms, popularSeries)
    }

    /** What a torrent is, from its release name alone. Null rather than a guess. */
    suspend fun resolve(releaseName: String): Title? = coroutineScope {
        val query = searchableName(releaseName)
        if (query.length < 2) return@coroutineScope null
        val year = yearOf(releaseName)
        val kind = if (isSeries(releaseName)) "tv" else "movie"
        val likely = async { search(query, kind) }
        val other = async { search(query, if (kind == "tv") "movie" else "tv") }
        bestMatch(likely.await(), query, year) ?: bestMatch(other.await(), query, year)
    }

    /** Genres the viewer's own titles are mostly made of, each with the kind it was watched as. */
    suspend fun watchedGenres(seen: List<Pair<String, String>>, limit: Int = 3): List<Pair<String, String>> = coroutineScope {
        val titles = seen.map { (imdb, kind) -> async { title(imdb, kind) } }.awaitAll().filterNotNull()
        topGenres(titles, limit)
    }
}

enum class Sort(val label: String) { POPULAR("Popular"), RATING("Top rated"), YEAR("Newest"), TITLE("A–Z") }

/** A title missing the field goes last, not as zero — unrated is unknown, not bad — in the catalogue's own order. */
fun sortTitles(titles: List<Title>, sort: Sort): List<Title> {
    fun key(t: Title) = (if (sort == Sort.RATING) t.rating else t.year?.take(4))?.toDoubleOrNull()
    return when (sort) {
        Sort.POPULAR -> titles
        Sort.TITLE -> titles.sortedBy { it.title.lowercase() }
        else -> titles.sortedWith(compareBy(nullsLast(reverseOrder())) { t: Title -> key(t) })
    }
}

/** Every genre counts; ties keep input order. Each carries the kind it was mostly seen as. */
fun topGenres(titles: List<Title>, limit: Int = 3): List<Pair<String, String>> {
    val tally = LinkedHashMap<String, IntArray>()
    for (t in titles) for (g in t.genres) {
        val at = tally.getOrPut(g) { IntArray(2) }
        at[0]++
        if (t.kind == "movie") at[1]++
    }
    return tally.entries.sortedByDescending { it.value[0] }.take(limit)
        .map { (g, at) -> g to if (at[1] * 2 >= at[0]) "movie" else "tv" }
}

/** Words alone, without accents: "Amélie" is found by "amelie". Any alphabet's letters are letters. */
private fun norm(s: String) = java.text.Normalizer.normalize(s.lowercase(), java.text.Normalizer.Form.NFD)
    .replace(rx("\\p{Mn}+"), "").replace(rx("[^\\p{L}\\p{N}]+"), " ").trim()

/** How far down Cinemeta's popular lists [Meta.popularIds] reads: 50 to a page. */
const val POPULAR_PAGES = 4

/**
 * Search results, most wanted first. Each list comes in Cinemeta's own order, roughly by popularity, but a
 * film's place and a series' place say nothing about each other, and sorting on the name alone put an
 * obscure exact match over the film everyone meant. So each title scores:
 *  - its place in its own list (an addon's after Cinemeta's),
 *  - less for being on Cinemeta's popular lists, by how high — the strongest pull, and the one that is
 *    the same for a film and a series,
 *  - less for naming what was typed: most for the whole name, some for its start, none for a word inside;
 *    a little more when the name doesn't hold it at all (Cinemeta matched it on something else).
 * Lowest first; ties keep films and series alternating. Calibration knobs, all of them.
 */
fun rankSearch(
    query: String,
    films: List<Title>,
    series: List<Title>,
    addons: List<Title> = emptyList(),
    popularFilms: List<String> = emptyList(),
    popularSeries: List<String> = emptyList(),
): List<Title> {
    fun bare(s: String) = norm(s).removePrefix("the ")
    val q = bare(query)
    val popular = HashMap<String, Int>()
    popularFilms.forEachIndexed { i, id -> popular.putIfAbsent(id, i) }
    popularSeries.forEachIndexed { i, id -> popular.merge(id, i, ::minOf) }
    val reach = (POPULAR_PAGES * 50).toDouble()
    fun score(t: Title, place: Int): Double {
        val name = bare(t.title)
        val match = when {
            q.isEmpty() -> 0.0
            name == q -> -3.0
            name.startsWith(q) -> -1.0
            " $name ".contains(" $q ") -> 0.0
            q in name -> 0.5
            else -> 1.5
        }
        val pull = popular[t.imdb]?.let { -10.0 * (1 - it / reach) } ?: 0.0
        return place + match + pull
    }
    // Films and series alternate, then the addons: the order ties fall back to.
    val order = (0 until maxOf(films.size, series.size)).flatMap { i -> listOfNotNull(films.getOrNull(i)?.let { it to i }, series.getOrNull(i)?.let { it to i }) } +
        addons.mapIndexed { i, t -> t to i + 3 }
    return order.distinctBy { it.first.imdb }
        .mapIndexed { at, (t, place) -> Triple(t, score(t, place), at) }
        .sortedWith(compareBy({ it.second }, { it.third }))
        .map { it.first }
}

/**
 * The candidate that is actually the thing asked for, or nothing. Cinemeta answers
 * *something* for any query: same name wins, a prefix (sequel) is second, a name
 * missing a word is out, and a film's year settles ties.
 */
fun bestMatch(titles: List<Title>, query: String, year: String?): Title? {
    val want = norm(query)
    if (want.isEmpty()) return null
    val words = want.split(' ')
    var best: Pair<Title, Int>? = null
    for (t in titles) {
        val got = norm(t.title)
        var score = when {
            got == want -> 100
            got.startsWith(want) -> 60
            words.all { it in got.split(' ') } -> 45
            else -> continue
        }
        if (year != null && t.kind == "movie" && t.year != null) score += if (t.year.take(4) == year) 25 else -30
        if (best == null || score > best.second) best = t to score
    }
    return best?.takeIf { it.second >= 45 }?.first
}

/**
 * Rows without art are unusable on a shelf. One row per id. Episodes only from /meta.
 * Cinemeta's own lists keep IMDb ids only; an addon's ([anyId]) are whatever it uses.
 */
fun toTitles(metas: JSONArray, kind: String, withEpisodes: Boolean = false, anyId: Boolean = false, type: String? = null): List<Title> {
    val seen = HashSet<String>()
    return metas.objects().mapNotNull { m ->
        val id = m.str("imdb_id") ?: m.str("id") ?: return@mapNotNull null
        if (!anyId && !rx("^tt\\d+$").matches(id) || m.str("poster") == null && !withEpisodes || !seen.add(id)) return@mapNotNull null
        val stremioType = m.str("type") ?: type ?: if (kind == "movie") "movie" else "series"
        val name = m.optString("name")
        Title(
            imdb = id,
            kind = kind,
            type = stremioType,
            title = name,
            // A series' releaseInfo is a range ("2020–2023"); the leading year matters.
            year = m.str("year") ?: m.str("releaseInfo") ?: m.str("released")?.take(4),
            rating = m.str("imdbRating"),
            genres = (m.optJSONArray("genre") ?: m.optJSONArray("genres"))?.let { g -> (0 until g.length()).map { g.optString(it) } }.orEmpty(),
            poster = m.str("poster"),
            plot = m.str("description"),
            cast = m.strings("cast"),
            directors = m.strings("director"),
            awards = m.str("awards"),
            backdrop = m.str("background"),
            logo = m.str("logo"),
            runtime = m.str("runtime")?.takeIf(::plausibleRuntime),
            trailer = trailerOf(m),
            released = m.str("released"),
            episodes = if (!withEpisodes) emptyList() else toEpisodes(m.optJSONArray("videos")).ifEmpty {
                // A type of an addon's own with no videos plays its own id, as one "episode".
                if (kind == "tv" && stremioType != "series") listOf(Episode(id, 1, 1, name, null, null, null)) else emptyList()
            },
        )
    }
}

/* ---------------------------------------------------------- cast, awards */

private val photos = ConcurrentHashMap<String, String>()

/**
 * An actor's photo, by name, from Wikipedia — Cinemeta lists the cast without pictures. The same
 * source as the Windows app, through Wikipedia's public API; its page images are freely licensed
 * ones only. A name whose page isn't clearly a performer's (a disambiguation, or someone else with
 * that name) gets none, and keeps its initials. Null when there is none.
 */
suspend fun castPhoto(name: String): String? {
    photos[name]?.let { return it.ifEmpty { null } }
    val answer = try {
        Kv.kept("face:$name", 7 * 24 * 3600_000L) { Net.get("https://en.wikipedia.org/w/api.php?action=query&format=json&redirects=1&prop=pageimages%7Cdescription&pithumbsize=250&titles=${enc(name)}", quiet = true, headers = mapOf("User-Agent" to WIKI_AGENT)) }
    } catch (e: java.io.IOException) {
        // Not reached is not "has none": asked again the next time the name is on screen.
        return null
    }
    val found = runCatching { photoFrom(JSONObject(answer)) }.getOrNull()
    photos[name] = found.orEmpty()
    return found
}

private val PERFORMER = Regex(
    "\\b(actor|actress|comedian|performer|voice|entertainer|singer|rapper|model|filmmaker|director|presenter|personality|wrestler)\\b",
    RegexOption.IGNORE_CASE,
)

/** The thumbnail of the page in a Wikipedia answer whose description names a performer, or null. */
fun photoFrom(answer: JSONObject): String? {
    val pages = answer.optJSONObject("query")?.optJSONObject("pages") ?: return null
    return pages.keys().asSequence().mapNotNull { pages.optJSONObject(it) }
        .firstOrNull { PERFORMER.containsMatchIn(it.str("description").orEmpty()) }
        ?.optJSONObject("thumbnail")?.str("source")
}

/** "Won 2 Oscars. 120 wins & 200 nominations total" — the headline, and the two counts. */
data class Awards(val headline: String?, val wins: Int?, val nominations: Int?)

fun awardsOf(text: String): Awards {
    val wins = rx("(\\d+) wins?", RegexOption.IGNORE_CASE).find(text)?.groupValues?.get(1)?.toIntOrNull()
    val noms = rx("(\\d+) nominations?", RegexOption.IGNORE_CASE).find(text)?.groupValues?.get(1)?.toIntOrNull()
    // The headline is the sentence about a named prize, not the tally.
    val headline = text.split('.').map { it.trim() }.firstOrNull { it.isNotEmpty() && !rx("^\\d+ (wins?|nominations?)", RegexOption.IGNORE_CASE).containsMatchIn(it) }
    return Awards(headline, wins, noms)
}

/** Two shapes in the wild: `trailerStreams` on newer records, `trailers` (with clips mixed in) on older ones. */
fun trailerOf(m: JSONObject): String? = m.str("trailer")
    ?: m.optJSONArray("trailerStreams")?.objects()?.firstNotNullOfOrNull { it.str("ytId") }
    ?: m.optJSONArray("trailers")?.objects()?.firstOrNull { it.optString("type") == "Trailer" }?.str("source")

/** Where to read what other people thought: IMDb by id, the rest by search, since a guessed slug is worse than a search page. */
fun reviewLinks(title: Title): List<Pair<String, String>> {
    val q = enc("${title.title} ${title.year?.take(4).orEmpty()}".trim())
    return listOf(
        "IMDb" to "https://www.imdb.com/title/${title.imdb}/reviews",
        "Rotten Tomatoes" to "https://www.rottentomatoes.com/search?search=$q",
        "Metacritic" to "https://www.metacritic.com/search/$q/",
        "Letterboxd" to "https://letterboxd.com/search/$q/",
    )
}

/**
 * The episode's number counted straight through the show, the way anime is released:
 * Jujutsu Kaisen S2E5 is "- 29". Specials (and an "episode 0" inside a season) don't count.
 * A season whose numbers already carry on past the last one's (S21 starting at 892) is taken as is.
 *
 * A season starting over at 1 carries on from the highest number reached before it, not from
 * how many entries came before: the metadata of a thousand-episode show lists an episode twice
 * here and skips one there, and counting entries put every later episode one off ("1001" fetched 1002).
 */
fun absoluteNumber(episodes: List<Episode>, season: Int, number: Int): Int? {
    if (season <= 0 || number <= 0) return null
    if (episodes.none { it.season == season && it.episode > 0 }) return null
    var last = 0
    for ((s, inSeason) in episodes.filter { it.season in 1..season && it.episode > 0 }.groupBy { it.season }.toSortedMap()) {
        val offset = if (inSeason.minOf { it.episode } > last) 0 else last
        if (s == season) return offset + number
        last = maxOf(last, offset + inSeason.maxOf { it.episode })
    }
    return null
}

/** An episode as the player names it: long anime by its number through the show ("Episode 1071"), else "S21:E5". */
fun episodeLabel(title: Title?, season: Int, episode: Int): String =
    title?.takeIf { it.numberedThrough }?.let { absoluteNumber(it.episodes, season, episode) }?.let { "Episode $it" } ?: "S$season:E$episode"

/** [episodeLabel] from a file's name; an anime release that names no season ("One Piece - 1071") goes by its bare number. */
fun fileEpisodeLabel(title: Title?, name: String): String? =
    parseEpisode(name)?.let { episodeLabel(title, it.season, it.episode) }
        ?: parseAbsolute(name)?.takeIf { title?.isSeries != false }?.let { "Episode $it" }

/** [absoluteNumber] for every regular episode in one pass: per episode it is quadratic, a second a call on One Piece. */
fun absoluteNumbers(episodes: List<Episode>): Map<Episode, Int> {
    var last = 0
    return episodes.filter { it.season > 0 && it.episode > 0 }.groupBy { it.season }.toSortedMap().flatMap { (_, inSeason) ->
        val offset = if (inSeason.minOf { it.episode } > last) 0 else last
        last = maxOf(last, offset + inSeason.maxOf { it.episode })
        inSeason.map { it to offset + it.episode }
    }.toMap()
}

/**
 * Broadcast order. Season 0 (specials) keeps its own group. A channel's videos carry no
 * numbers: they become one season, numbered in the addon's own order.
 */
fun toEpisodes(videos: JSONArray?): List<Episode> {
    val all = videos?.objects().orEmpty()
    val numbered = all.filter { it.has("season") && it.has("episode") && it.optInt("season", -1) >= 0 }
    if (numbered.isEmpty()) return all.filter { it.str("id") != null }.mapIndexed { i, v ->
        Episode(v.getString("id"), 1, i + 1, v.str("title") ?: v.str("name") ?: "Video ${i + 1}", v.str("overview") ?: v.str("description"), v.str("thumbnail"), v.str("released"))
    }
    return numbered.map {
        val s = it.optInt("season")
        val e = it.optInt("episode")
        Episode(
            id = it.str("id") ?: "$s:$e",
            season = s,
            episode = e,
            name = it.str("name") ?: it.str("title") ?: "Episode $e",
            overview = it.str("overview") ?: it.str("description"),
            thumbnail = it.str("thumbnail"),
            released = it.str("released"),
        )
    }.sortedWith(compareBy({ it.season }, { it.episode })).let(::seasonsFromOne)
}

private val IMDB_EPISODE = Regex("""(tt\d+):\d+:\d+""")

/**
 * Cinemeta numbers some shows' seasons by year (Megastructures' 2004, MythBusters' 2003), where releases and addons
 * count from 1: no source was ever found for them. An addon's own ids are its own to number.
 */
private fun seasonsFromOne(episodes: List<Episode>): List<Episode> {
    val years = episodes.map { it.season }.filter { it > 0 }.distinct()
    if (years.isEmpty() || years.any { it < 1900 } || !episodes.all { IMDB_EPISODE.matches(it.id) }) return episodes
    return episodes.map { e ->
        if (e.season == 0) e else (years.indexOf(e.season) + 1).let { n -> e.copy(season = n, id = "${e.id.substringBefore(':')}:$n:${e.episode}") }
    }
}

internal fun titlesJson(list: List<Title>): String = JSONArray(list.map { t ->
    JSONObject().put("imdb_id", t.imdb).put("kind", t.kind).put("type", t.type).put("name", t.title).put("year", t.year).put("imdbRating", t.rating)
        .put("genre", JSONArray(t.genres)).put("poster", t.poster).put("description", t.plot).put("cast", JSONArray(t.cast))
        .put("director", JSONArray(t.directors)).put("awards", t.awards).put("background", t.backdrop).put("logo", t.logo)
        .put("runtime", t.runtime).put("trailer", t.trailer).put("released", t.released)
        .put("videos", JSONArray(t.episodes.map { e ->
            JSONObject().put("id", e.id).put("season", e.season).put("episode", e.episode).put("name", e.name)
                .put("overview", e.overview).put("thumbnail", e.thumbnail).put("released", e.released)
        }))
}).toString()

internal fun titlesFrom(raw: String): List<Title> {
    val a = JSONArray(raw)
    return a.objects().flatMap { o -> toTitles(JSONArray().put(o), o.optString("kind", "movie"), withEpisodes = true, anyId = true) }
}
