package com.torrentviewer.core

import android.util.Log
import kotlinx.coroutines.Job
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import org.json.JSONArray
import org.json.JSONObject
import java.io.IOException

/** What the viewer is shown to connect: [userCode] typed at [uri], or [uriComplete] opened as is. */
data class DeviceCode(val deviceCode: String, val userCode: String, val uri: String, val uriComplete: String, val expiresIn: Int, val interval: Int)

/** Stremio's link sign-in: a short code, and its page on link.stremio.com where a signed-in viewer approves it. */
fun parseLink(json: String): DeviceCode {
    val o = JSONObject(json).let { it.optJSONObject("result") ?: it }
    val code = o.getString("code")
    // ponytail: ten minutes is a guess at the code's life; the poll stops there and the viewer asks again.
    return DeviceCode(code, code, "https://link.stremio.com", o.str("link") ?: "https://link.stremio.com/$code", 600, 3)
}

/** The account's key once the code is approved; null while it waits (Stremio answers an error until then). */
fun parseLinkRead(json: String): String? = runCatching { JSONObject(json).optJSONObject("result")?.str("authKey") }.getOrNull()

/** "tt0944947:1:2" → S1E2; null for a film's id or one that names no episode. */
fun epOfVideo(videoId: String?): Ep? {
    val parts = videoId?.split(':') ?: return null
    if (parts.size < 3) return null
    val s = parts[parts.size - 2].toIntOrNull() ?: return null
    val e = parts.last().toIntOrNull() ?: return null
    return Ep(s, e)
}

/** How far in counts as watched: an episode's end credits — an anime's ending song — aren't worth waiting for. */
const val WATCHED_AT = 0.8

/**
 * What this device has watched through ([WATCHED_AT], as [Watch] marks it), by id. An episode
 * is known by its file's S/E; a file named only by its number through the show can't say, so it's left out.
 */
fun localWatched(items: List<Item>): StremioLibrary {
    val films = mutableSetOf<String>()
    val episodes = mutableMapOf<String, MutableSet<Ep>>()
    for (item in items) {
        val imdb = item.imdb ?: continue
        for ((index, at) in item.positions) {
            val of = item.durations[index]?.takeIf { it > 0 } ?: continue
            if (at / of < WATCHED_AT) continue
            if (item.kind == "movie") films += imdb
            else item.episodeAt(index, emptyList())?.let { episodes.getOrPut(imdb) { mutableSetOf() } += it }
        }
    }
    return StremioLibrary(films, episodes)
}

/**
 * Where the viewer stopped, on any device: [progress] is 0–100, [seconds] the spot itself when known. [ep]
 * is null for a film. [at] is when it was left (Stremio's lastWatched, ms; 0 when it doesn't say).
 */
data class Paused(val imdb: String, val title: String, val year: String?, val ep: Ep?, val progress: Double, val seconds: Double? = null, val at: Long = 0L) {
    val kind get() = if (ep == null) "movie" else "tv"
}

/**
 * Its own spot is saved here the moment it is left, and sent up then too: within this of each other, both
 * are this device's own stop. Calibration knob: two devices' clocks can differ by a few seconds as well.
 */
private const val SPOT_SLACK_MS = 30_000L

/**
 * Titles played here and then carried on with on another device: that device's later spot, for this one's
 * history — as (uri, file index, seconds). Started on the phone and watched on to the 1h mark on the TV,
 * the phone went back to where it had stopped, its own spot always winning over Stremio's. Only the same
 * film or episode: one further on in a series is another file, perhaps another release.
 */
fun newerElsewhere(library: StremioLibrary, items: List<Item>, slackMs: Long = SPOT_SLACK_MS): List<Triple<String, Int, Double>> =
    latestPerTitle(items).mapNotNull { item ->
        val id = item.imdb ?: return@mapNotNull null
        val i = item.lastFileIndex ?: return@mapNotNull null
        val ep = if (item.kind == "movie") null else item.files?.find { it.index == i }?.name?.let(::parseEpisode) ?: return@mapNotNull null
        val there = library.paused.find { it.imdb == id && it.ep == ep } ?: return@mapNotNull null
        val seconds = there.seconds ?: return@mapNotNull null
        if (there.at <= item.playedAt(i) + slackMs) return@mapNotNull null
        if (kotlin.math.abs(seconds - (item.positions[i] ?: 0.0)) < 1.0) null else Triple(item.uri, i, seconds)
    }

/**
 * Watched on further on another device: its spot here too, for Continue Watching and the next resume.
 * The old byte spot was for the old time, so it goes.
 */
internal fun takeNewerSpots(library: StremioLibrary) {
    for ((uri, index, seconds) in newerElsewhere(library, History.items.value)) {
        History.setPosition(uri, index, seconds)
        History.patch(uri) { it.copy(byteAts = it.byteAts - index) }
        Log.i("stremio", "spot from another device: ${seconds.toInt()}s")
    }
}

/** A title in the viewer's Stremio library: [last] is "S01E05" for a show, [at] an ISO time, newest sorting first. */
data class Seen(val imdb: String, val title: String, val year: String?, val kind: String, val at: String, val last: String? = null)

/** What Stremio knows: films watched through, episodes, what was left part-way, and the library itself. */
data class StremioLibrary(
    val films: Set<String> = emptySet(),
    val episodes: Map<String, Set<Ep>> = emptyMap(),
    val paused: List<Paused> = emptyList(),
    /** The library, newest first. */
    val seen: List<Seen> = emptyList(),
    /** When each title was last played through, on any device, and not left part-way since. */
    val finishedAt: Map<String, Long> = emptyMap(),
) {
    /** Played here, then finished on another device: this device's own spot is out of date. A play here since keeps it. */
    fun finishedSince(item: Item): Boolean {
        val imdb = item.imdb ?: return false
        if ((finishedAt[imdb] ?: 0L) > item.lastPlayed) return true
        // A series moved on there: the episode left here is watched there, and a later one is left part-way since —
        // which (Nuvio) takes the show's finish time away, so the check above missed it and 14 still said Resume.
        val ep = item.leftOnEp() ?: return false
        return ep in episodes[imdb].orEmpty() && paused.any { it.imdb == imdb && it.ep != ep && it.at > item.lastPlayed }
    }

    /** With [more] watched, title by title. */
    internal fun withEpisodes(more: Map<String, Set<Ep>>) = copy(episodes = episodes + more.mapValues { (id, eps) -> episodes[id].orEmpty() + eps })

    /**
     * What is left part-way on other devices and not on this one, for Continue Watching: titles never played here, and
     * those gone on with there since ([finishedSince]) — a series on to its next episode had no card here at all.
     */
    fun goneOnWith(paused: List<Paused>, items: List<Item>): List<Paused> {
        val here = latestPerTitle(items)
        return paused.filter { p -> here.none { it.imdb == p.imdb && !(finishedSince(it) && p.at > it.lastPlayed) } }.distinctBy { it.imdb }
    }

    fun pausedAt(imdb: String, ep: Ep?): Double? = paused.find { it.imdb == imdb && it.ep == ep }?.progress

    fun pausedSeconds(imdb: String, ep: Ep?): Double? = paused.find { it.imdb == imdb && it.ep == ep }?.seconds

    /**
     * What the Library adds below this device's own history: Stremio's titles that [items] never played —
     * a reinstall, another device — paused ones first, as they are the ones to go back to.
     */
    fun notIn(items: List<Item>): List<Seen> {
        val here = items.mapNotNull { it.imdb }.toSet()
        val left = paused.map { Seen(it.imdb, it.title, it.year, it.kind, "", it.ep?.let { e -> "S%02dE%02d".format(e.season, e.episode) }) }
        return (left + seen).filter { it.imdb !in here }.distinctBy { it.imdb }
    }
}

/**
 * datastoreGet's library items. Watched through is `timesWatched` or `flaggedWatched`; part-way is a
 * `timeOffset` short of [WATCHED_AT]; the library is what is neither `removed` nor only `temp` (seen once).
 * Of a series this has the episode last played; the others are in its `watched` ([watchedEps]), which [Stremio.pull] adds.
 */
fun parseLibrary(json: String): StremioLibrary {
    val items = runCatching { JSONObject(json).optJSONArray("result")?.objects() }.getOrNull().orEmpty()
    val films = mutableSetOf<String>()
    val episodes = mutableMapOf<String, MutableSet<Ep>>()
    val paused = mutableListOf<Pair<String, Paused>>()
    val seen = mutableListOf<Seen>()
    val finished = mutableMapOf<String, Long>()
    for (it in items) {
        val id = it.str("_id") ?: continue
        val kind = kindOfType(it.optString("type", "movie"))
        val state = it.optJSONObject("state") ?: JSONObject()
        val name = it.optString("name")
        val at = state.str("lastWatched") ?: it.optString("_mtime")
        val through = state.optInt("timesWatched") > 0 || state.optInt("flaggedWatched") > 0
        val ep = if (kind == "tv") epOfVideo(state.str("video_id")) else null
        if (through && kind == "movie") films += id
        val offset = state.optLong("timeOffset")
        val duration = state.optLong("duration")
        val part = if (duration > 0) offset.toDouble() / duration else 0.0
        if (through && ep != null && part == 0.0) episodes.getOrPut(id) { mutableSetOf() } += ep
        if (through && part == 0.0) isoMs(at)?.let { ms -> finished[id] = ms }
        if (offset > 0 && part >= 0.02 && part < WATCHED_AT && (kind == "movie" || ep != null)) {
            paused += at to Paused(id, name, null, ep, part * 100, offset / 1000.0, isoMs(at) ?: 0L)
        }
        if (!it.optBoolean("removed") && !it.optBoolean("temp")) seen += Seen(id, name, null, kind, at, ep?.let { e -> "S%02dE%02d".format(e.season, e.episode) })
    }
    return StremioLibrary(films, episodes, paused.sortedByDescending { it.first }.map { it.second }, seen.sortedByDescending { it.at }, finished)
}

private fun utc(pattern: String) = java.text.SimpleDateFormat(pattern, java.util.Locale.US).apply { timeZone = java.util.TimeZone.getTimeZone("UTC") }

internal fun isoNow(now: Long = System.currentTimeMillis()): String = utc("yyyy-MM-dd'T'HH:mm:ss.SSS'Z'").format(java.util.Date(now))

/** Stremio's times, with or without the milliseconds; null for anything else. */
fun isoMs(s: String?): Long? {
    s ?: return null
    for (p in listOf("yyyy-MM-dd'T'HH:mm:ss.SSS'Z'", "yyyy-MM-dd'T'HH:mm:ss'Z'")) runCatching { utc(p).parse(s)?.time }.getOrNull()?.let { return it }
    return null
}

/**
 * What this device played that Stremio hasn't heard of — from before signing in, or while offline: per
 * title its latest play, past [WATCHED_AT] as watched, else its paused spot. Stremio's own item wins when
 * it was watched since; the play's own time goes up as lastWatched, so the next open doesn't send it again.
 * [remote] is the account's library by id. A play with no id (a pasted link) or episode can't be placed.
 */
fun backlog(items: List<Item>, remote: Map<String, JSONObject>): List<JSONObject> = latestPerTitle(items).mapNotNull { item ->
    val id = item.imdb ?: return@mapNotNull null
    val i = item.lastFileIndex ?: return@mapNotNull null
    val at = item.positions[i] ?: return@mapNotNull null
    val of = item.durations[i]?.takeIf { it > 0 } ?: return@mapNotNull null
    val r = at / of
    if (r < 0.02) return@mapNotNull null
    val old = remote[id]
    if ((isoMs(old?.optJSONObject("state")?.str("lastWatched")) ?: 0L) >= item.at) return@mapNotNull null
    val film = item.kind == "movie"
    val ep = if (film) null else item.files?.find { it.index == i }?.name?.let(::parseEpisode) ?: return@mapNotNull null
    libraryItem(old, id, item.label.substringBefore(" · "), if (film) "movie" else "series", item.poster, now = item.at) { s ->
        s.put("lastWatched", isoNow(item.at))
        if (ep != null) s.put("video_id", "$id:${ep.season}:${ep.episode}")
        if (r >= WATCHED_AT) s.put("timesWatched", s.optInt("timesWatched") + 1).put("flaggedWatched", 1).put("timeOffset", 0)
        else s.put("timeOffset", (at * 1000).toLong()).put("duration", (of * 1000).toLong())
    }
}

/**
 * A library item as Stremio's own apps read it: [old] as stored with [change] made to its state, or a new
 * one with every field present and typed — an item missing one could break the viewer's library there.
 * A new item is `temp` (in Continue Watching only) unless [inLibrary] says otherwise.
 */
fun libraryItem(old: JSONObject?, id: String, name: String, type: String, poster: String?, inLibrary: Boolean? = null, now: Long = System.currentTimeMillis(), change: (JSONObject) -> Unit = {}): JSONObject {
    val stamp = isoNow(now)
    val o = old?.let { JSONObject(it.toString()) } ?: JSONObject()
        .put("_id", id).put("name", name).put("type", type).put("poster", poster ?: JSONObject.NULL).put("posterShape", "poster")
        .put("removed", false).put("temp", true).put("_ctime", stamp)
        .put("behaviorHints", JSONObject().put("defaultVideoId", JSONObject.NULL).put("featuredVideoId", JSONObject.NULL).put("hasScheduledVideos", false))
    val state = o.optJSONObject("state") ?: JSONObject()
    for ((k, v) in listOf("timeWatched" to 0, "timeOffset" to 0, "overallTimeWatched" to 0, "timesWatched" to 0, "flaggedWatched" to 0, "duration" to 0)) if (!state.has(k)) state.put(k, v)
    for (k in listOf("lastWatched", "video_id", "watched")) if (!state.has(k)) state.put(k, JSONObject.NULL)
    if (!state.has("noNotif")) state.put("noNotif", false)
    change(state)
    o.put("state", state).put("_mtime", stamp)
    if (inLibrary != null) o.put("removed", !inLibrary).put("temp", false)
    return o
}

/** How long a change can have waited to be sent and still be the last word: clocks differ from device to device. */
private const val STREMIO_LATE_MS = 5 * 60_000L

/** The episodes a queued change ([changed]) ticks or unticks. */
internal fun epsIn(row: JSONObject): Set<Ep> = row.strings("eps").mapNotNull { epOfVideo("tt:$it") }.toSet()

/**
 * The library item [old] with one change made here ([row], as Stremio.update queues it). One that waited for
 * the network leaves the state alone if the title was watched since, on another device; not its episodes' own
 * ticks, which say nothing of each other. Those need the series' [videos].
 */
internal fun changed(old: JSONObject?, row: JSONObject, now: Long, videos: List<StremioVideo> = emptyList()): JSONObject {
    val at = row.getLong("at")
    val since = now - at > STREMIO_LATE_MS && (isoMs(old?.optJSONObject("state")?.str("lastWatched")) ?: 0L) > at
    val inLibrary = if (row.has("inLibrary")) row.getBoolean("inLibrary") else null
    return libraryItem(old, row.getString("id"), row.optString("name"), row.getString("type"), row.str("poster"), inLibrary, now) { s ->
        val only = row.optJSONArray("only")
        withWatched(s.str("watched"), videos, epsIn(row), row.optBoolean("on"))?.let { s.put("watched", it) }
        if (since || (only != null && (0 until only.length()).none { only.getString(it) == s.str("video_id") })) return@libraryItem
        row.optJSONObject("state")?.let { change -> change.keys().forEach { s.put(it, change.get(it)) } }
        if (row.optBoolean("played")) s.put("timesWatched", s.optInt("timesWatched") + 1)
    }
}

/** Stremio's own addons Watchly has its own of, so never brings across (nor takes away). */
private val STREMIO_OWN = setOf("com.linvo.cinemeta", "org.stremio.local")

/**
 * An entry of the account's collection that is Stremio's business, not Watchly's: protected, one Watchly
 * has its own of, or on the viewer's own machine (a local server Watchly can't reach). Never imported here,
 * and never removed from there.
 */
fun stremioKeeps(entry: JSONObject): Boolean =
    entry.optJSONObject("flags")?.optBoolean("protected") == true ||
        entry.optJSONObject("manifest")?.optString("id") in STREMIO_OWN ||
        rx("^https?://(127\\.0\\.0\\.1|localhost)").containsMatchIn(entry.optString("transportUrl"))

/** One of Watchly's addons as an entry in a Stremio account's collection. */
fun descriptor(a: Addon): JSONObject = JSONObject()
    .put("transportUrl", "${a.url}/manifest.json").put("transportName", "http")
    .put("manifest", JSONObject(a.manifest)).put("flags", JSONObject().put("official", false).put("protected", false))

/**
 * The account's collection with this device's changes: only what was [removed] here goes, what it hadn't is
 * added at the end, and those both have take [mine]'s order in the places they already held. Every entry it
 * had stays exactly as Stremio sent it — one this device never had was added elsewhere, and is not ours to take.
 */
fun mirrored(collection: List<JSONObject>, mine: List<Addon>, removed: Set<String>): List<JSONObject> {
    fun base(e: JSONObject) = addonBase(e.optString("transportUrl"))
    val left = collection.filter { stremioKeeps(it) || base(it) !in removed }
    val order = mine.withIndex().associate { (i, a) -> a.url to i }
    fun shared(e: JSONObject) = !stremioKeeps(e) && base(e) in order
    val ours = left.filter(::shared).sortedBy { order[base(it)] }.iterator()
    val had = left.mapNotNull(::base).toSet()
    return left.map { if (shared(it)) ours.next() else it } + mine.filter { it.url !in had }.map(::descriptor)
}

/**
 * [up] with My List added to the account's library: each title saved here that isn't in it — absent,
 * removed, or only seen once (temp) — goes in, unless it was sent before ([sent]): one taken out
 * there on purpose stays out. Nothing is ever removed this way. Merged into [up], by id.
 */
fun withMyList(up: Map<String, JSONObject>, remote: Map<String, JSONObject>, saved: List<Saved>, sent: Set<String>): Map<String, JSONObject> {
    val out = up.toMutableMap()
    for (s in saved) {
        if (s.list != "later" || s.imdb in sent) continue
        val now = out[s.imdb] ?: remote[s.imdb]
        if (now != null && !now.optBoolean("removed") && !now.optBoolean("temp")) continue
        out[s.imdb] = libraryItem(now, s.imdb, s.title, if (s.kind == "movie") "movie" else "series", s.poster, inLibrary = true)
    }
    return out
}

/**
 * The viewer's Stremio account: sign in by a code approved on link.stremio.com (no password here, and
 * the TV needs no keyboard), then the library, where films were left and what was finished come and go
 * both ways, and the account's addons come across. The key is per profile, encrypted like the SubDL key;
 * the guest's stays in memory.
 */
object Stremio {
    private const val API = "https://api.strem.io/api"
    private const val LINK = "https://link.stremio.com/api"

    /** Always: Stremio needs no key of ours, unlike Simkl did. Kept for the screens that ask. */
    val available = true

    private val _connected = MutableStateFlow(false)
    val connected: StateFlow<Boolean> = _connected

    /** The account's email, for "Signed in as". */
    private val _email = MutableStateFlow<String?>(null)
    val email: StateFlow<String?> = _email

    /** Pulled once per profile per launch, so a reinstall gets its library and paused films back. */
    private val _library = MutableStateFlow(StremioLibrary())
    val library: StateFlow<StremioLibrary> = _library

    private var profile = ""
    /** The profile [email] and [connected] speak for. */
    val profileId get() = profile
    private var guest = false
    private var key: String? = null

    private fun slot(id: String) = "stremio:$id"

    /** Per profile: My List titles already put in the account's library, so one removed there stays removed. */
    private const val LIST_SENT = "stremio-list-sent"

    private fun listSent(): Set<String> = runCatching { JSONArray(Kv.get(LIST_SENT) ?: "[]").let { a -> (0 until a.length()).map(a::getString).toSet() } }.getOrDefault(emptySet())

    /** On every profile switch, like History.load. */
    fun load(id: String, isGuest: Boolean) {
        profile = id
        guest = isGuest
        val stored = if (isGuest) null else Secrets.get(slot(id))?.let { runCatching { JSONObject(it) }.getOrNull() }
        key = stored?.str("authKey")
        _email.value = stored?.str("email")
        _connected.value = key != null
        _library.value = StremioLibrary()
        if (isGuest) outbox.clear(id)
        pull()
        if (listening) return
        listening = true
        // Back online: what couldn't be sent goes.
        AppScope.launch { Net.online.collect { if (it) flush() } }
    }

    private var listening = false

    /** One library item read, changed and written back ([changed]), one at a time: two reads before either write lost one. */
    private val outbox = Outbox("stremio-queue") { row, owner ->
        val old = call("datastoreGet", JSONObject().put("collection", "libraryItem").put("ids", JSONArray().put(row.getString("id"))).put("all", false), owner)
            .optJSONArray("result")?.objects()?.firstOrNull()
        val eps = epsIn(row)
        // Cinemeta not answering doesn't hold the change back: what was watched goes up at the next pull ([sendEpisodes]).
        val videos = if (eps.isEmpty()) emptyList() else videosOf(row.getString("id"), old?.optJSONObject("state")?.str("watched"), eps).orEmpty()
        call("datastorePut", JSONObject().put("collection", "libraryItem").put("changes", JSONArray().put(changed(old, row, System.currentTimeMillis(), videos))), owner)
        val on = row.optBoolean("on")
        if (eps.isNotEmpty() && (videos.isNotEmpty() || !on)) tell(owner, mapOf(row.getString("id") to eps), on)
    }

    /** The series' videos, for [field]'s bits and [eps]; null when they can't be had. */
    private suspend fun videosOf(id: String, field: String?, eps: Set<Ep> = emptySet()): List<StremioVideo>? = try {
        Meta.stremioVideos(id) { all -> watchedEps(field, all) != null && all.map { it.ep }.containsAll(eps) }
    } catch (e: Exception) {
        if (e is kotlinx.coroutines.CancellationException) throw e
        null
    }

    /** Per profile: the episodes watched here that the account was told of, so one unticked on another device isn't ticked again. */
    private const val TOLD = "stremio-told"

    private fun told(owner: String): Map<String, Set<Ep>> = runCatching {
        val o = JSONObject((if (owner == profile) Kv.get(TOLD) else Kv.getFor(owner, TOLD)) ?: "{}")
        o.keys().asSequence().associateWith { id -> o.strings(id).mapNotNull { epOfVideo("tt:$it") }.toSet() }
    }.getOrDefault(emptyMap())

    @Synchronized private fun tell(owner: String, eps: Map<String, Set<Ep>>, on: Boolean = true) {
        val all = told(owner).toMutableMap().also { m -> eps.forEach { (id, e) -> m[id] = if (on) m[id].orEmpty() + e else m[id].orEmpty() - e } }
        val text = JSONObject(all.mapValues { (_, e) -> JSONArray(e.map { "${it.season}:${it.episode}" }) }).toString()
        if (owner == profile) Kv.set(TOLD, text) else if (owner != GUEST.id) Kv.setFor(owner, TOLD, text)
    }

    /** Each series' `watched` as last read, and the episodes in it: most are the same at the next pull. */
    private val readBefore = java.util.concurrent.ConcurrentHashMap<String, Pair<String, Set<Ep>>>()

    private fun fieldsOf(items: Map<String, JSONObject>): Map<String, String> = items.filter { (id, o) -> id.startsWith("tt") && o.optString("type") == "series" }
        .mapNotNull { (id, o) -> o.optJSONObject("state")?.str("watched")?.let { id to it } }.toMap()

    /** The episodes watched of each series among [items]: what is known already, or ([ask]) with its list of videos asked for. */
    private suspend fun episodesIn(items: Map<String, JSONObject>, ask: Boolean): Map<String, Set<Ep>> = coroutineScope {
        // A few at a time: a big library is hundreds of series, and a long one's list is megabytes to read on a 2GB TV.
        val turn = Semaphore(4)
        fieldsOf(items).map { (id, field) ->
            async {
                val eps = readBefore[id]?.takeIf { it.first == field }?.second
                    ?: (if (ask) turn.withPermit { videosOf(id, field) }?.let { watchedEps(field, it) }?.also { readBefore[id] = field to it } else null)
                eps?.let { id to it }
            }
        }.awaitAll().filterNotNull().toMap()
    }

    /**
     * Every episode watched here that the account was never told of: it was only sent the last one, so a series gone
     * on with on another device had its earlier episodes unwatched there. Only of series in the account already, and
     * through the [outbox], so none of these writes undoes another change. [there] is what the account has ([episodesIn]).
     */
    private suspend fun sendEpisodes(owner: String, items: Map<String, JSONObject>, there: Map<String, Set<Ep>>) {
        val before = told(owner)
        val new = (localWatched(History.items.value) + Marks.library.value).episodes
            .filterKeys { items[it]?.optString("type") == "series" }
            .mapValues { (id, eps) -> eps - before[id].orEmpty() }.filterValues { it.isNotEmpty() }
        if (owner != profile) return
        tell(owner, new.mapValues { (id, eps) -> eps.intersect(there[id].orEmpty()) }.filterValues { it.isNotEmpty() })
        // Not one whose list of videos can't be had, or hasn't got them: its item would be written again, for nothing, at every pull.
        val missing = new.mapValues { (id, eps) -> eps - there[id].orEmpty() }.filter { (id, eps) ->
            val field = items[id]?.optJSONObject("state")?.str("watched")
            eps.isNotEmpty() && videosOf(id, field, eps)?.let { l -> watchedEps(field, l) != null && l.any { it.ep in eps } } == true
        }
        if (missing.isEmpty()) return
        for ((id, eps) in missing) outbox.add(owner, JSONObject().put("id", id).put("name", "").put("type", "series").put("at", System.currentTimeMillis())
            .put("eps", JSONArray(eps.map { "${it.season}:${it.episode}" })).put("on", true))
        outbox.flush(owner)
        Log.i("stremio", "sent ${missing.values.sumOf { it.size }} episodes watched here, of ${missing.size} series")
    }

    private fun flush() {
        if (key == null) return
        val owner = profile
        AppScope.launch { runCatching { outbox.flush(owner) }.onFailure { Log.w("stremio", "waiting to be sent: ${it.message}") } }
    }

    /** One call to Stremio's API; a session it no longer knows signs this profile out. */
    private suspend fun call(method: String, body: JSONObject, owner: String = profile): JSONObject {
        val k = (if (owner == profile) key else stored(owner)) ?: throw IOException("Not signed in")
        val o = JSONObject(Net.postJson("$API/$method", body.put("authKey", k).toString(), 30_000, quiet = true))
        o.optJSONObject("error")?.let { e ->
            if (e.optInt("code") == 1) save(null, null, owner)
            throw HttpException(400, e.optString("message", "Stremio said no"))
        }
        return o
    }

    private fun stored(id: String) = Secrets.get(slot(id))?.let { runCatching { JSONObject(it).str("authKey") }.getOrNull() }

    /** Memory only for the guest watching; [owner]'s own entry otherwise, and live if it is the one watching. */
    private fun save(next: String?, email: String?, owner: String = profile) {
        if (!(guest && owner == profile)) Secrets.put(slot(owner), next?.let { JSONObject().put("authKey", it).put("email", email).toString() })
        // The next account signed in to is not the one these were for.
        if (next == null) outbox.clear(owner)
        if (owner == profile) {
            key = next
            _email.value = email
            _connected.value = next != null
            if (next == null) _library.value = StremioLibrary()
        }
    }

    fun forget(id: String) = Secrets.put(slot(id), null)

    /** Any profile's, not only the one watching — the profile editor connects whichever it has open. */
    fun isConnected(id: String) = if (id == profile) key != null else stored(id) != null

    /**
     * The viewer's library and paused playbacks — and, up the other way, whatever this device played that
     * the account hasn't got ([backlog]), in one write. Every open and every sign-in, so plays from before
     * signing in, or offline, need no remembering. Off the network, it all stays as it was.
     */
    fun pull() {
        if (key == null) return
        val owner = profile
        AppScope.launch {
            runCatching {
                // First, or what comes back undoes what was changed here with no network.
                outbox.flush(owner)
                val got = call("datastoreGet", JSONObject().put("collection", "libraryItem").put("ids", JSONArray()).put("all", true), owner)
                val theirs = got.optJSONArray("result")?.objects().orEmpty().associateBy { it.optString("_id") }
                val played = backlog(History.items.value, theirs).associateBy { it.optString("_id") }
                // My List from before signing in goes into the library once; after that, toggles go up as they happen.
                val listed = SavedStore.items.value.filter { it.list == "later" }
                val up = withMyList(played, theirs, listed, listSent())
                if (owner != profile) return@runCatching
                if (up.isNotEmpty()) {
                    call("datastorePut", JSONObject().put("collection", "libraryItem").put("changes", JSONArray(up.values)), owner)
                    Log.i("stremio", "sent ${up.size}: ${played.size} from this device's history, the rest from My List")
                }
                if (owner == profile) Kv.set(LIST_SENT, JSONArray(listSent() + listed.map { it.imdb }).toString())
                val merged = theirs + up
                if (owner == profile) {
                    val library = parseLibrary(JSONObject().put("result", JSONArray(merged.values)).toString()).withEpisodes(episodesIn(merged, ask = false))
                    takeNewerSpots(library)
                    _library.value = library
                    // The series not read before, as their lists of videos come.
                    val all = episodesIn(merged, ask = true)
                    if (owner != profile || key == null) return@runCatching
                    _library.value = _library.value.withEpisodes(all)
                    Log.i("stremio", "watched there: ${all.values.sumOf { it.size }} episodes of ${all.size} series; ${fieldsOf(merged).size - all.size} series couldn't be read")
                    sendEpisodes(owner, merged, all)
                }
            }.onFailure { Log.w("stremio", "pull: ${it.message}") }
        }
    }

    suspend fun start(): DeviceCode = parseLink(Net.get("$LINK/create?type=Create", 15_000, quiet = true))

    /**
     * Polls until approved (true), or the code runs out (false). Approved, the account's addons come
     * across and its library is pulled. The caller can cancel.
     */
    suspend fun await(code: DeviceCode, owner: String = profile): Boolean {
        val deadline = System.currentTimeMillis() + code.expiresIn * 1000L
        while (System.currentTimeMillis() < deadline) {
            delay(code.interval * 1000L)
            val authKey = runCatching { parseLinkRead(Net.get("$LINK/read?type=Read&code=${enc(code.deviceCode)}", 15_000, quiet = true)) }.getOrNull()
                ?: continue
            val email = runCatching {
                JSONObject(Net.postJson("$API/getUser", JSONObject().put("type", "GetUser").put("authKey", authKey).toString(), 15_000, quiet = true))
                    .optJSONObject("result")?.str("email")
            }.getOrNull()
            save(authKey, email, owner)
            if (owner == profile) {
                pull()
                runCatching { importAddons() }
            }
            return true
        }
        return false
    }

    private suspend fun collection(owner: String = profile): List<JSONObject> =
        call("addonCollectionGet", JSONObject().put("type", "AddonCollectionGet").put("update", true), owner)
            .optJSONObject("result")?.optJSONArray("addons")?.objects() ?: throw IOException("Stremio sent no addons")

    /**
     * The account's installed addons, added here (one already here is left be) — less what [stremioKeeps].
     * Adding them changes this list, so the account then gets this device's too ([addonsChanged]): signing
     * in leaves both sides with everything either had. How many came across.
     */
    suspend fun importAddons(owner: String = profile): Int = Addons.merge(collection(owner).filterNot(::stremioKeeps).mapNotNull { a ->
        val manifest = a.optJSONObject("manifest") ?: return@mapNotNull null
        // One removed here that the account hasn't been told of yet isn't brought back.
        toAddon(addonBase(a.optString("transportUrl"))?.takeIf { it !in removedAddons(owner) } ?: return@mapNotNull null, manifest)
    })

    /**
     * This device's addon changes put into the account's collection ([mirrored]) — the button, and every change
     * here. Only what differs is written. How many of this device's addons the account now has.
     */
    suspend fun pushAddons(owner: String = profile): Int {
        val gone = removedAddons(owner)
        val all = collection(owner)
        val next = mirrored(all, Addons.list.value, gone)
        if (next.map { it.optString("transportUrl") } != all.map { it.optString("transportUrl") }) {
            call("addonCollectionSet", JSONObject().put("type", "AddonCollectionSet").put("addons", JSONArray(next)), owner)
            Log.i("stremio", "account addons now ${next.size}, ${Addons.list.value.size} of them this device's")
        }
        // Told; one removed while this was being sent waits for the next.
        if (gone.isNotEmpty()) synchronized(this) { Kv.setFor(owner, REMOVED, JSONArray(removedAddons(owner) - gone).toString()) }
        return Addons.list.value.size
    }

    /** Per profile: addons removed here that the account hasn't been told of yet. */
    private const val REMOVED = "stremio-addons-removed"

    private fun removedAddons(owner: String): Set<String> =
        runCatching { JSONArray(Kv.getFor(owner, REMOVED) ?: "[]").let { a -> (0 until a.length()).map(a::getString).toSet() } }.getOrDefault(emptySet())

    private var addonsJob: Job? = null

    /**
     * This device's list changed — added, removed, moved: the account follows, a moment later, so a burst of
     * changes (an import) is one write. What went is remembered until the account has been told, so a removal
     * made offline still reaches it.
     */
    fun addonsChanged(before: List<Addon>, now: List<Addon>) {
        if (key == null) return
        val owner = profile
        val here = now.map { it.url }.toSet()
        synchronized(this) {
            val gone = removedAddons(owner)
            val next = gone + before.map { it.url } - here
            if (next != gone) Kv.setFor(owner, REMOVED, JSONArray(next).toString())
        }
        addonsJob?.cancel()
        addonsJob = AppScope.launch {
            delay(1500)
            runCatching { pushAddons(owner) }.onFailure { Log.w("stremio", "addons: ${it.message}") }
        }
    }

    fun disconnect(owner: String = profile) {
        val gone = if (owner == profile) key else stored(owner)
        save(null, null, owner)
        // The next account signed in to was never this one's to take addons from, nor sent My List.
        Kv.setFor(owner, REMOVED, "[]")
        Kv.setFor(owner, LIST_SENT, "[]")
        Kv.setFor(owner, TOLD, "{}")
        gone ?: return
        AppScope.launch { runCatching { Net.postJson("$API/logout", JSONObject().put("type", "Logout").put("authKey", gone).toString(), quiet = true) } }
    }

    /**
     * One library item changed ([changed]), in the background so Stremio being down never troubles playback:
     * [state] put into its state, only while its last played is one of [only], if given, and [played] once more.
     */
    private fun update(id: String, name: String, type: String, poster: String?, inLibrary: Boolean? = null, state: JSONObject? = null, only: Set<String>? = null, played: Boolean = false, eps: List<Ep> = emptyList()) {
        if (key == null) return
        outbox.add(profile, JSONObject().put("eps", JSONArray(eps.map { "${it.season}:${it.episode}" })).put("on", played).put("id", id).put("name", name).put("type", type).put("poster", poster).put("inLibrary", inLibrary)
            .put("state", state).put("only", only?.let { JSONArray(it.toList()) }).put("played", played).put("at", System.currentTimeMillis()))
        flush()
    }

    private fun typeOf(kind: String?) = if (kind == "movie") "movie" else "series"

    /** A film or an episode finished: watched once more, and no longer part-way. */
    fun watched(at: Item, season: Int?, episode: Int?) = watchedAll(at, listOf(if (season != null && episode != null) Ep(season, episode) else null))

    /**
     * Several at once (a season, a whole series): one write, with the last of them as the one last played.
     * A write each was a thousand calls for One Piece.
     */
    fun watchedAll(at: Item, eps: List<Ep?>) {
        val imdb = at.imdb ?: return
        if (key == null || eps.isEmpty()) return
        val episodes = eps.filterNotNull().toSet()
        _library.value = _library.value.let { l ->
            l.copy(
                films = if (null in eps) l.films + imdb else l.films,
                episodes = if (episodes.isEmpty()) l.episodes else l.episodes + (imdb to (l.episodes[imdb].orEmpty() + episodes)),
                paused = l.paused.filterNot { it.imdb == imdb && it.ep in eps },
            )
        }
        val last = eps.last()
        val state = JSONObject().put("flaggedWatched", 1).put("timeOffset", 0).put("lastWatched", isoNow())
        if (last != null) state.put("video_id", "$imdb:${last.season}:${last.episode}")
        update(imdb, at.label.substringBefore(" · "), typeOf(at.kind), at.poster, state = state, played = true, eps = eps.filterNotNull())
    }

    /** Unticked here: not watched on Stremio either. A series' last play goes too when it was one of them. */
    fun unwatched(title: Title, ep: Ep?) = unwatchedAll(title, listOf(ep))

    /** Several at once: one write, as [watchedAll]. */
    fun unwatchedAll(title: Title, eps: List<Ep?>) {
        val imdb = title.imdb
        if (key == null || eps.isEmpty()) return
        _library.value = (_library.value - StremioLibrary(films = if (null in eps) setOf(imdb) else emptySet(), episodes = mapOf(imdb to eps.filterNotNull().toSet())))
            .let { it.copy(finishedAt = it.finishedAt - imdb) }
        val ids = eps.filterNotNull().map { "$imdb:${it.season}:${it.episode}" }.toSet()
        update(
            imdb, title.title, typeOf(if (null in eps) "movie" else "tv"), title.poster,
            state = JSONObject().put("timesWatched", 0).put("flaggedWatched", 0).put("timeOffset", 0), only = ids.takeIf { null !in eps }, eps = eps.filterNotNull(),
        )
    }

    /** Left part-way: Stremio keeps the spot, and Continue Watching on any device picks it up. */
    fun pause(at: Item, ep: Ep?, seconds: Double, duration: Double) {
        val imdb = at.imdb ?: return
        if (key == null || duration <= 0) return
        val title = at.label.substringBefore(" · ")
        _library.value = _library.value.let { l -> l.copy(paused = listOf(Paused(imdb, title, null, ep, seconds / duration * 100, seconds, System.currentTimeMillis())) + l.paused.filterNot { it.imdb == imdb && it.ep == ep }) }
        val state = JSONObject().put("timeOffset", (seconds * 1000).toLong()).put("duration", (duration * 1000).toLong()).put("lastWatched", isoNow())
        if (ep != null) state.put("video_id", "$imdb:${ep.season}:${ep.episode}")
        update(imdb, title, typeOf(at.kind), at.poster, state = state)
    }

    /** My List here is the library there: added or taken out together. */
    fun setInLibrary(title: Title, on: Boolean) {
        if (key == null) return
        // Here at once, as My List shows it, not at the next pull.
        _library.value = _library.value.let { l ->
            l.copy(seen = if (on) listOf(Seen(title.imdb, title.title, title.year, title.kind, isoNow())) + l.seen.filterNot { it.imdb == title.imdb } else l.seen.filterNot { it.imdb == title.imdb })
        }
        // Sent now, so taken out there later it stays out: the next pull put it back.
        if (on) Kv.set(LIST_SENT, JSONArray(listSent() + title.imdb).toString())
        update(title.imdb, title.title, title.type, title.poster, inLibrary = on)
    }
}
