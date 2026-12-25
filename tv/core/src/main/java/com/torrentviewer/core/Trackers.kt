package com.torrentviewer.core

import android.util.Log
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.withLock
import org.json.JSONArray
import org.json.JSONObject
import java.io.IOException

private const val DAY_MS = 24 * 60 * 60 * 1000L

/** Far past any real library; a cursor that never ends must not spend the day's requests. */
private const val MAX_PAGES = 30

data class TrackerTokens(val access: String, val refresh: String?, val expires: Long)

/** A device code answer, in the RFC 8628 shape Simkl and MDBList both give. */
fun parseDeviceCode(json: String): DeviceCode {
    val o = JSONObject(json)
    val uri = o.getString("verification_uri")
    return DeviceCode(o.getString("device_code"), o.getString("user_code"), uri, o.str("verification_uri_complete") ?: uri, o.optInt("expires_in", 300), o.optInt("interval", 5))
}

fun parseTokens(json: String, now: Long = System.currentTimeMillis()): TrackerTokens? = runCatching {
    val o = JSONObject(json)
    o.str("access_token")?.let { TrackerTokens(it, o.str("refresh_token"), now + o.optLong("expires_in", 7 * 24 * 3600L) * 1000) }
}.getOrNull()

fun oauthError(json: String): String? = runCatching { JSONObject(json).str("error") }.getOrNull()

/**
 * One film or episode, watched at [at]: the body Simkl's /sync/history and MDBList's /sync/watched both take.
 * [animeSeasons] has Simkl route these season numbers to its own anime entries; on a show that isn't anime it does nothing.
 */
fun historyBody(imdb: String, ep: Ep?, at: String?, animeSeasons: Boolean = false): JSONObject = historyBodies(imdb, listOf(ep), at, animeSeasons).single()

/** Calibration knob: how long a rate-limited queue waits before its next go. */
const val RATE_LIMIT_WAIT_MS = 30_000L

/** Calibration knob: episodes to one /sync/history body. */
const val HISTORY_BATCH = 500

/** The film, or the episodes [HISTORY_BATCH] to a body, each body one show with its seasons. */
fun historyBodies(imdb: String, eps: List<Ep?>, at: String?, animeSeasons: Boolean = false): List<JSONObject> {
    val ids = JSONObject().put("imdb", imdb)
    val film = if (null in eps) listOf(JSONObject().put("movies", JSONArray().put(JSONObject().put("ids", ids).put("watched_at", at)))) else emptyList()
    return film + eps.filterNotNull().chunked(HISTORY_BATCH).map { some ->
        val seasons = some.groupBy { it.season }.map { (s, list) ->
            JSONObject().put("number", s).put("episodes", JSONArray(list.map { JSONObject().put("number", it.episode).put("watched_at", at) }))
        }
        val show = JSONObject().put("ids", JSONObject().put("imdb", imdb)).put("seasons", JSONArray(seasons))
        if (animeSeasons) show.put("use_tvdb_anime_seasons", true)
        JSONObject().put("shows", JSONArray().put(show))
    }
}

/** Everything watched on either side; the paused and library lists come from Stremio and Nuvio. */
operator fun StremioLibrary.plus(other: StremioLibrary) = copy(
    films = films + other.films,
    episodes = (episodes.keys + other.episodes.keys).associateWith { episodes[it].orEmpty() + other.episodes[it].orEmpty() },
    paused = (paused + other.paused).sortedByDescending { it.at },
    seen = seen + other.seen,
    finishedAt = (finishedAt.keys + other.finishedAt.keys).associateWith { maxOf(finishedAt[it] ?: 0L, other.finishedAt[it] ?: 0L) },
)

/** Stremio's and Nuvio's accounts together: where films were left, the library, and what was finished. */
val Synced: Flow<StremioLibrary> = combine(Stremio.library, Nuvio.library, Marks.library) { a, b, c -> a + b + c }

fun syncedNow() = Stremio.library.value + Nuvio.library.value + Marks.library.value

/** Simkl's /sync/all-items, any of its types. Anime episodes carry the season numbers the rest of the app uses under `tvdb`. */
fun parseSimkl(json: String): StremioLibrary {
    val o = runCatching { JSONObject(json) }.getOrNull() ?: return StremioLibrary()
    val films = mutableSetOf<String>()
    val episodes = mutableMapOf<String, MutableSet<Ep>>()
    val seen = mutableListOf<Seen>()
    for (type in listOf("movies", "shows", "anime")) o.optJSONArray(type)?.objects().orEmpty().forEach { item ->
        val media = item.optJSONObject("movie") ?: item.optJSONObject("show")
        val imdb = media?.optJSONObject("ids")?.str("imdb") ?: return@forEach
        val at = item.str("last_watched_at").orEmpty()
        if (type == "movies" || item.str("anime_type") == "movie") {
            if (item.str("status") == "completed") {
                films += imdb
                media.str("title")?.let { seen += Seen(imdb, it, media.str("year"), "movie", at) }
            }
            return@forEach
        }
        item.optJSONArray("seasons")?.objects().orEmpty().forEach { s ->
            s.optJSONArray("episodes")?.objects().orEmpty().forEach { e ->
                if (e.optBoolean("watched", true)) {
                    val tvdb = e.optJSONObject("tvdb")
                    episodes.getOrPut(imdb) { mutableSetOf() } +=
                        if (tvdb != null) Ep(tvdb.optInt("season"), tvdb.optInt("episode")) else Ep(s.optInt("number"), e.optInt("number"))
                }
            }
        }
        if (episodes[imdb].isNullOrEmpty()) return@forEach
        media.str("title")?.let { seen += Seen(imdb, it, media.str("year"), "tv", at, furthest(episodes[imdb])) }
    }
    return StremioLibrary(films = films, episodes = episodes, seen = seen.sortedByDescending { it.at })
}

/** A show's furthest episode watched, as Stremio's library writes it ("S01E05"). */
internal fun furthest(eps: Set<Ep>?): String? = eps?.maxWithOrNull(compareBy({ it.season }, { it.episode }))?.let { "S%02dE%02d".format(it.season, it.episode) }

/** One page of MDBList's /sync/watched, and the cursor to the next. */
fun parseMdblist(json: String): Pair<StremioLibrary, String?> {
    val o = runCatching { JSONObject(json) }.getOrNull() ?: return StremioLibrary() to null
    val seen = mutableListOf<Seen>()
    val films = o.optJSONArray("movies")?.objects().orEmpty().mapNotNull { row ->
        val m = row.optJSONObject("movie") ?: return@mapNotNull null
        val imdb = m.optJSONObject("ids")?.str("imdb") ?: return@mapNotNull null
        m.str("title")?.let { seen += Seen(imdb, it, m.str("year"), "movie", row.str("watched_at").orEmpty()) }
        imdb
    }.toSet()
    val episodes = mutableMapOf<String, MutableSet<Ep>>()
    o.optJSONArray("episodes")?.objects().orEmpty().forEach { row ->
        val e = row.optJSONObject("episode") ?: return@forEach
        val show = e.optJSONObject("show")
        val imdb = show?.optJSONObject("ids")?.str("imdb") ?: return@forEach
        episodes.getOrPut(imdb) { mutableSetOf() } += Ep(e.optInt("season"), e.optInt("number"))
        show.str("title")?.let { seen += Seen(imdb, it, show.str("year"), "tv", row.str("watched_at").orEmpty()) }
    }
    // One row a show, its latest watch; the furthest episode is filled in once every page is in.
    return StremioLibrary(films = films, episodes = episodes, seen = seen) to o.optJSONObject("pagination")?.str("next_cursor")
}

fun watchedJson(l: StremioLibrary): String = JSONObject()
    .put("films", JSONArray(l.films))
    .put("episodes", JSONObject(l.episodes.mapValues { (_, eps) -> JSONArray(eps.map { "${it.season}:${it.episode}" }) }))
    // The titles too, for the Library's list of each account: a service only asked again once something moved.
    .put("seen", JSONArray(l.seen.map { JSONObject().put("imdb", it.imdb).put("title", it.title).put("year", it.year).put("kind", it.kind).put("at", it.at).put("last", it.last) }))
    .toString()

fun parseWatched(json: String?): StremioLibrary = runCatching {
    val o = JSONObject(json ?: return StremioLibrary())
    val films = o.getJSONArray("films").let { a -> (0 until a.length()).map(a::getString).toSet() }
    val saved = o.getJSONObject("episodes")
    val episodes = saved.keys().asSequence().associateWith { imdb ->
        saved.getJSONArray(imdb).let { a -> (0 until a.length()).map { i -> a.getString(i).split(":").let { Ep(it[0].toInt(), it[1].toInt()) } }.toSet() }
    }
    val seen = o.optJSONArray("seen")?.objects().orEmpty().mapNotNull { s ->
        Seen(s.str("imdb") ?: return@mapNotNull null, s.str("title") ?: return@mapNotNull null, s.str("year"), s.str("kind") ?: "movie", s.str("at").orEmpty(), s.str("last"))
    }
    StremioLibrary(films = films, episodes = episodes, seen = seen)
}.getOrDefault(StremioLibrary())

/**
 * A watch-tracking account, signed in on its own site by a device code, one per profile.
 * What is finished here goes into a saved queue and is sent from it, so a finish with no network
 * goes the next time there is one; what is watched there comes back as [library].
 */
class Tracker(
    val name: String,
    /** For its logo. */
    val site: String,
    private val api: String,
    private val devicePath: String,
    private val tokenPath: String,
    private val revokePath: String,
    private val historyPath: String,
    private val activitiesPath: String,
    private val scope: String,
    /** Simkl wants the app named on every call, and takes the anime flag. */
    private val isSimkl: Boolean = false,
    private val read: suspend (get: suspend (String) -> String) -> StremioLibrary,
) {
    /** From the app's build; empty leaves this service out. */
    var clientId = ""
    val available get() = clientId.isNotEmpty()

    private val _connected = MutableStateFlow(false)
    val connected: StateFlow<Boolean> = _connected

    private val _library = MutableStateFlow(StremioLibrary())
    val library: StateFlow<StremioLibrary> = _library

    private var profile = ""
    private var guest = false
    private var tokens: TrackerTokens? = null
    private var flushing = false
    private var listening = false

    private val key = name.lowercase()
    private val queueKey = "$key-queue"
    private val libraryKey = "$key-library"
    // "2": libraries saved before the titles were kept are read again once, though nothing moved there.
    private val activitiesKey = "$key-activities2"

    private fun slot(id: String) = "$key:$id"

    private fun url(path: String) = api + path + if (isSimkl) "${if ('?' in path) '&' else '?'}client_id=${enc(clientId)}&app-name=watchly&app-version=2" else ""

    private fun auth(t: TrackerTokens) = mapOf("Authorization" to "Bearer ${t.access}")

    /** On every profile switch, like [Stremio.load]. After Kv has the profile. */
    fun load(id: String, isGuest: Boolean) {
        profile = id
        guest = isGuest
        tokens = if (isGuest) null else Secrets.get(slot(id))?.let { s ->
            runCatching { JSONObject(s).let { TrackerTokens(it.getString("access"), it.str("refresh"), it.getLong("expires")) } }.getOrNull()
        }
        _connected.value = tokens != null
        _library.value = if (tokens != null) parseWatched(Kv.get(libraryKey)) else StremioLibrary()
        if (!listening) {
            listening = true
            // Back online: true again on Net, and true at once on the first collect.
            AppScope.launch { Net.online.collect { if (it) flush() } }
        } else flush()
        pull()
    }

    /** Memory only for the guest. */
    private fun save(next: TrackerTokens?) {
        tokens = next
        _connected.value = next != null
        if (!guest) store(profile, next)
        if (next == null) {
            _library.value = StremioLibrary()
            listOf(queueKey, libraryKey, activitiesKey).forEach { Kv.set(it, null) }
        }
    }

    private fun store(owner: String, next: TrackerTokens?) =
        Secrets.put(slot(owner), next?.let { JSONObject().put("access", it.access).put("refresh", it.refresh).put("expires", it.expires).toString() })

    fun forget(id: String) = Secrets.put(slot(id), null)

    /** A read as the signed-in account; null when none is. */
    suspend fun get(path: String): String? = authed { Net.get(url(path), 15_000, quiet = true, headers = auth(it)) }

    suspend fun start(): DeviceCode = parseDeviceCode(Net.postForm(url(devicePath), mapOf("client_id" to clientId, "scope" to scope)))

    /** Polls until approved (true), or refused or out of time (false). The caller can cancel. */
    suspend fun await(code: DeviceCode): Boolean {
        val deadline = System.currentTimeMillis() + code.expiresIn * 1000L
        var wait = code.interval
        while (System.currentTimeMillis() < deadline) {
            delay(wait * 1000L)
            val answer = try {
                Net.postForm(url(tokenPath), mapOf("grant_type" to "urn:ietf:params:oauth:grant-type:device_code", "client_id" to clientId, "device_code" to code.deviceCode))
            } catch (e: HttpException) {
                when (oauthError(e.body)) {
                    "slow_down" -> wait += 5
                    "access_denied", "expired_token", "invalid_client", "invalid_grant" -> return false
                }
                continue
            } catch (_: IOException) {
                continue
            }
            parseTokens(answer)?.let {
                save(it)
                pull()
                return true
            }
        }
        return false
    }

    fun disconnect() {
        val gone = tokens ?: return
        save(null)
        AppScope.launch { runCatching { Net.postForm(url(revokePath), mapOf("token" to gone.access, "client_id" to clientId)) } }
    }

    private val renewing = kotlinx.coroutines.sync.Mutex()

    /** Tokens expire: a refused refresh means the viewer took the app away there, so it signs out here too. */
    private suspend fun refreshed(used: TrackerTokens, owner: String): TrackerTokens? = renewing.withLock {
        // Switched while waiting: the tokens held now are another profile's.
        val old = tokens?.takeIf { owner == profile } ?: return null
        // Another call renewed them while this one waited. The refresh token [used] is spent, and asking with it
        // again was refused, which signed the viewer out.
        if (old.access != used.access) return old
        val asGuest = guest
        val refresh = old.refresh ?: return null.also { save(null) }
        val next = try {
            parseTokens(Net.postForm(url(tokenPath), mapOf("grant_type" to "refresh_token", "client_id" to clientId, "refresh_token" to refresh)))
        } catch (e: HttpException) {
            if ((e.code == 400 || e.code == 401) && owner == profile) save(null)
            null
        }?.let { it.copy(refresh = it.refresh ?: refresh) } ?: return null
        // The profile was switched meanwhile: kept for the one that asked, whose old refresh token is spent,
        // and never put in the new one's place.
        if (owner != profile) {
            if (!asGuest) store(owner, next)
            return null
        }
        return next.also(::save)
    }

    /** [call] with a live token, renewed first if it is nearly out or turns out refused. Null once signed out. */
    private suspend fun <T> authed(call: suspend (TrackerTokens) -> T): T? {
        val now = tokens ?: return null
        val owner = profile
        val t = (if (now.expires - System.currentTimeMillis() < DAY_MS) refreshed(now, owner) else now) ?: return null
        return try {
            call(t)
        } catch (e: HttpException) {
            // Refused after a switch: the tokens held now are another profile's.
            if (e.code != 401 || owner != profile) throw e
            call(refreshed(t, owner) ?: return null)
        }
    }

    private fun queued(): List<String> = runCatching { JSONArray(Kv.get(queueKey) ?: "[]").let { a -> (0 until a.length()).map(a::getString) } }.getOrDefault(emptyList())

    private fun setQueue(bodies: List<String>) = Kv.set(queueKey, if (bodies.isEmpty()) null else JSONArray(bodies).toString())

    /** Sends the queue in order; no network or a busy service leaves the rest for next time. */
    private fun flush() {
        if (flushing || tokens == null) return
        flushing = true
        val owner = profile
        AppScope.launch {
            try {
                while (owner == profile) {
                    val body = queued().firstOrNull() ?: break
                    try {
                        // "-" first: a removal (the Watched button unticked), to the same path's /remove.
                        val path = if (body.startsWith("-")) "$historyPath/remove" else historyPath
                        authed { Net.postJson(url(path), body.removePrefix("-"), 30_000, quiet = true, headers = auth(it)) } ?: break
                    } catch (e: HttpException) {
                        if (owner != profile) break
                        // Rate-limited: wait it out and go on, so a long queue finishes in the background
                        // rather than a few at each launch.
                        if (e.code == 429) { kotlinx.coroutines.delay(RATE_LIMIT_WAIT_MS); continue }
                        if (e.code >= 500) break
                        Log.w(key, "dropped a watch it refused: ${e.code}")
                    } catch (_: IOException) {
                        break
                    }
                    // The queue is the current profile's: after a switch its first watch, never sent, would go. The
                    // one just sent stays in its own and is sent twice, which these services take as one.
                    if (owner != profile) break
                    setQueue(queued().drop(1))
                }
            } finally {
                flushing = false
                // Turned away by this one while it ran for the profile before.
                if (owner != profile) flush()
            }
        }
    }

    /**
     * What is watched there. Asks first whether anything moved, as both services require, then
     * reads it all and keeps it for the next launch.
     * ponytail: a full read when anything moved, so finishing a film costs one at next launch; Simkl's date_from deltas if libraries get huge.
     */
    fun pull() {
        if (tokens == null) return
        val owner = profile
        AppScope.launch {
            runCatching {
                val activities = authed { Net.get(url(activitiesPath), 15_000, quiet = true, headers = auth(it)) } ?: return@runCatching
                if (activities == Kv.get(activitiesKey)) return@runCatching
                val got = read { path -> authed { Net.get(url(path), 60_000, quiet = true, headers = auth(it)) } ?: throw IOException("Signed out") }
                if (owner != profile || tokens == null) return@runCatching
                _library.value = got
                Kv.set(libraryKey, watchedJson(got))
                Kv.set(activitiesKey, activities)
            }.onFailure { Log.w(key, "pull: ${it.message}") }
        }
    }

    /** A film or an episode finished. */
    fun watched(at: Item, season: Int?, episode: Int?) = watchedAll(at, listOf(if (season != null && episode != null) Ep(season, episode) else null))

    /** Several at once (a season, a whole series): a body per [HISTORY_BATCH] episodes, not one each, which hit the rate limit. */
    fun watchedAll(at: Item, eps: List<Ep?>) {
        val imdb = at.imdb ?: return
        if (tokens == null || eps.isEmpty()) return
        val now = isoNow()
        setQueue(queued() + historyBodies(imdb, eps, now, isSimkl).map { it.toString() })
        flush()
    }

    /** Unticked here: off the account's history, every play of it. */
    fun unwatched(imdb: String, ep: Ep?) = unwatchedAll(imdb, listOf(ep))

    fun unwatchedAll(imdb: String, eps: List<Ep?>) {
        if (tokens == null || eps.isEmpty()) return
        _library.value = _library.value - StremioLibrary(films = if (null in eps) setOf(imdb) else emptySet(), episodes = mapOf(imdb to eps.filterNotNull().toSet()))
        setQueue(queued() + historyBodies(imdb, eps, null, isSimkl).map { "-$it" })
        flush()
    }
}

val Simkl = Tracker(
    "Simkl", "simkl.com", "https://api.simkl.com", "/oauth2/device", "/oauth2/token", "/oauth2/revoke", "/sync/history", "/sync/activities", "media:read media:write", isSimkl = true,
) { get ->
    parseSimkl(get("/sync/all-items/movies/completed?extended=ids_only")) +
        parseSimkl(get("/sync/all-items/shows?extended=full&include_all_episodes=yes")) +
        parseSimkl(get("/sync/all-items/anime?extended=full_anime_seasons&include_all_episodes=yes"))
}

val Mdblist = Tracker(
    "MDBList", "mdblist.com", "https://api.mdblist.com", "/oauth/device-authorization/", "/oauth/token/", "/oauth/revoke_token/", "/sync/watched", "/sync/last_activities", "write",
) { get ->
    var all = StremioLibrary()
    for (type in listOf("movie", "episode")) {
        var cursor: String? = null
        for (page in 1..MAX_PAGES) {
            val (got, next) = parseMdblist(get("/sync/watched?mediatype=$type&limit=1000" + cursor?.let { "&cursor=${enc(it)}" }.orEmpty()))
            all += got
            cursor = next ?: break
        }
    }
    all.copy(seen = all.seen.sortedByDescending { it.at }.distinctBy { it.imdb }.map { s -> if (s.kind == "tv") s.copy(last = furthest(all.episodes[s.imdb])) else s })
}

val WATCH_TRACKERS = listOf(Simkl, Mdblist)

/**
 * One site's score for a title, as it shows: Rotten Tomatoes' "93%". [domain] is for its logo; [audience]
 * marks the viewers' score where the site has a critics' one too, so the two logos tell apart.
 */
data class SiteRating(val site: String, val domain: String, val score: String, val audience: Boolean = false)

/** MDBList's source, then the site as it shows, with whether its score is a percentage. IMDb is left out: Cinemeta gives it already. */
private val RATING_SITES = listOf(
    "tomatoes" to (SiteRating("Rotten Tomatoes", "rottentomatoes.com", "") to true),
    "popcorn" to (SiteRating("RT Audience", "rottentomatoes.com", "", audience = true) to true),
    "metacritic" to (SiteRating("Metacritic", "metacritic.com", "") to false),
    "metacriticuser" to (SiteRating("Metacritic Users", "metacritic.com", "", audience = true) to false),
    "letterboxd" to (SiteRating("Letterboxd", "letterboxd.com", "") to false),
    "trakt" to (SiteRating("Trakt", "trakt.tv", "") to true),
    "tmdb" to (SiteRating("TMDB", "themoviedb.org", "") to true),
    "myanimelist" to (SiteRating("MyAnimeList", "myanimelist.net", "") to false),
    "rogerebert" to (SiteRating("Roger Ebert", "rogerebert.com", "") to false),
)

/** The `ratings` of MDBList's title lookup, the sites it has a score from, in [RATING_SITES]' order. */
fun parseMdblistRatings(json: String): List<SiteRating> {
    val got = runCatching { JSONObject(json).optJSONArray("ratings")?.objects() }.getOrNull().orEmpty()
        .associate { it.optString("source") to it.optDouble("value") }
    return RATING_SITES.mapNotNull { (source, site) ->
        val v = got[source]?.takeIf { !it.isNaN() && it > 0 } ?: return@mapNotNull null
        val n = if (v % 1.0 == 0.0) v.toLong().toString() else "%.1f".format(java.util.Locale.US, v)
        site.first.copy(score = if (site.second) "$n%" else n)
    }
}

// ponytail: memory only, a page reopened in the same run asks nothing; Kv with a week's expiry if the 1,000 a day runs short.
private val siteRatingsCache = java.util.concurrent.ConcurrentHashMap<String, List<SiteRating>>()

/** Every other site's score, through the MDBList account; empty with none signed in, or no network. */
suspend fun siteRatings(imdb: String, kind: String): List<SiteRating> {
    siteRatingsCache[imdb]?.let { return it }
    val json = runCatching { Mdblist.get("/imdb/${if (kind == "tv") "show" else "movie"}/$imdb") }
        .onFailure { Log.w("mdblist", "ratings: ${it.message}") }.getOrNull() ?: return emptyList()
    return parseMdblistRatings(json).also { siteRatingsCache[imdb] = it }
}

/** Calibration knob: how soon coming back to the app asks the accounts again. */
private const val REFRESH_MS = 60_000L
private var refreshedAt = 0L

/**
 * Coming back to the app: what another device did meanwhile. A TV app stays open for days, so asking
 * only at launch left a film finished on the phone part-watched here.
 */
fun refreshWatched() {
    val now = System.currentTimeMillis()
    if (now - refreshedAt < REFRESH_MS) return
    refreshedAt = now
    Stremio.pull()
    Nuvio.pull()
    WATCH_TRACKERS.forEach { it.pull() }
    AniList.pull()
}

/** Stremio's and Nuvio's libraries with what the tracking accounts say has been watched. */
val WatchedEverywhere: Flow<StremioLibrary> = combine(Synced, Simkl.library, Mdblist.library, AniList.library) { a, b, c, d -> a + b + c + d }
