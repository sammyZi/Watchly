package com.torrentviewer.core

import android.content.Context
import android.content.SharedPreferences
import android.database.sqlite.SQLiteDatabase
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject

/* ------------------------------------------------------------------ JSON */

/** org.json hands back "" or "null" for a missing field; this is null. */
fun JSONObject.str(key: String): String? = if (!has(key) || isNull(key)) null else optString(key).takeIf { it.isNotBlank() }

fun JSONObject.strings(key: String): List<String> =
    optJSONArray(key)?.let { a -> (0 until a.length()).map { a.optString(it) } }.orEmpty()

fun JSONArray.objects(): List<JSONObject> = (0 until length()).mapNotNull { optJSONObject(it) }

private fun JSONObject.numbers(key: String): Map<Int, Double> =
    optJSONObject(key)?.let { o -> o.keys().asSequence().mapNotNull { k -> k.toIntOrNull()?.let { it to o.optDouble(k) } }.toMap() }.orEmpty()

private fun Map<Int, Double>.json() = JSONObject().also { o -> forEach { (k, v) -> o.put(k.toString(), v) } }

/* ------------------------------------------------------------------ store */

/**
 * Key/value storage, with the Expo build's keys and JSON shapes so its data imports
 * as-is. Everything a viewer accumulates is namespaced by profile; the first profile
 * keeps the bare keys. The guest writes to memory only and leaves nothing behind on exit, its history included.
 */
object Kv {
    private lateinit var prefs: SharedPreferences
    private var profile = ""
    private var guest = false
    private val memory = HashMap<String, String>()

    /** The guest is in use: what it signs in to would be forgotten. */
    val isGuest get() = guest
    private lateinit var cacheDir: java.io.File

    fun init(context: Context) {
        if (::prefs.isInitialized) return
        prefs = context.getSharedPreferences("watchly", Context.MODE_PRIVATE)
        cacheDir = java.io.File(context.filesDir, "meta-cache").apply { mkdirs() }
        tooMuch(cacheDir.listFiles().orEmpty().map { Triple(it, it.lastModified(), it.length()) }, System.currentTimeMillis()).forEach { it.delete() }
        // What older builds kept here. Once gone this finds nothing.
        prefs.all.keys.filter { it.startsWith("meta:") }.takeIf { it.isNotEmpty() }?.let { old ->
            prefs.edit().apply { old.forEach(::remove) }.apply()
        }
        importExpo(context)
        val networks = context.applicationContext.getSystemService(android.net.ConnectivityManager::class.java)
        Spare.here = {
            runCatching { networks.getLinkProperties(networks.activeNetwork)?.let { "${it.interfaceName?.trimEnd { c -> c.isDigit() }} ${it.dnsServers.map { s -> s.hostAddress }.sorted()}" } }.getOrNull().orEmpty()
        }
        Secrets.init(context)
        TorBox.load()
        MediaServers.load()
        Plugins.load(java.io.File(context.filesDir, "plugins"))
    }

    fun useProfile(id: String, isGuest: Boolean) {
        profile = id
        guest = isGuest
        if (isGuest) {
            memory.clear()
            // What older builds kept for the guest on disk. Once gone this finds nothing.
            prefs.all.keys.filter { it.endsWith("@$id") }.takeIf { it.isNotEmpty() }?.let { old -> prefs.edit().apply { old.forEach(::remove) }.apply() }
        }
    }

    private fun at(key: String) = if (profile.isNotEmpty()) "$key@$profile" else key

    /** The first profile, which has what was here before profiles. */
    val onBareKeys get() = profile.isEmpty()

    /** Per-profile. */
    fun get(key: String): String? = at(key).let { if (guest) memory[it] else prefs.getString(it, null) }

    fun set(key: String, value: String?) {
        val k = at(key)
        if (guest) {
            if (value == null) memory.remove(k) else memory[k] = value
            return
        }
        prefs.edit().apply { if (value == null) remove(k) else putString(k, value) }.apply()
    }

    /**
     * Another profile's key, read or written without switching to it: a background check runs
     * while the viewer may be using the app, and switching the profile under them would corrupt
     * what they are doing. [id] is the profile's id, "" for the first. Never for the guest.
     */
    fun getFor(id: String, key: String): String? = prefs.getString(if (id.isNotEmpty()) "$key@$id" else key, null)

    fun setFor(id: String, key: String, value: String) {
        prefs.edit().putString(if (id.isNotEmpty()) "$key@$id" else key, value).apply()
    }

    /** Shared across profiles — the profile list itself, settings, caches. */
    fun global(key: String): String? = prefs.getString(key, null)

    fun setGlobal(key: String, value: String?) {
        prefs.edit().apply { if (value == null) remove(key) else putString(key, value) }.apply()
    }

    private fun cacheFile(key: String) =
        java.io.File(cacheDir, java.security.MessageDigest.getInstance("SHA-1").digest(key.toByteArray()).joinToString("") { "%02x".format(it) })

    /**
     * Big and rebuilt from the network: a file each. The prefs rewrite everything they hold on every
     * change, so with shelves in them each saved resume point serialised megabytes on a 2GB TV.
     */
    fun cached(key: String): String? = runCatching { cacheFile(key).takeIf { it.exists() }?.readText() }.getOrNull()

    /** Kept, and longer ago than [freshMs]. */
    fun old(key: String, freshMs: Long = 24 * 3600_000L) = System.currentTimeMillis() - runCatching { cacheFile(key).lastModified() }.getOrDefault(0L) >= freshMs

    fun cache(key: String, value: String) {
        runCatching {
            val file = cacheFile(key)
            // A name of its own: two asking for one title at once wrote over each other's half-written file.
            val fresh = java.io.File("${file.path}.${java.util.UUID.randomUUID()}").apply { writeText(value) }
            if (!fresh.renameTo(file)) fresh.delete()
        }
    }

    /**
     * What a service answered, as it came: from the file while that is newer than [freshMs], and from an older one
     * when [fetch] can't get it. A title's page opened once is there again on a network that won't have it.
     */
    suspend fun kept(key: String, freshMs: Long = 24 * 3600_000L, fetch: suspend () -> String): String = withContext(Dispatchers.IO) {
        if (!old(key, freshMs)) cached(key)?.let { return@withContext it }
        try {
            // Some other page in its place is not kept, or it would be the answer for a day.
            fetch().also { if (looksJson(it)) cache(key, it) }
        } catch (e: java.io.IOException) {
            cached(key) ?: throw e
        }
    }

    /** Which of [files] (when each is from, and its size) go: older than six months, by TMDB's terms, or the oldest past [most] bytes. */
    internal fun <T> tooMuch(files: List<Triple<T, Long, Long>>, now: Long, most: Long = 100_000_000L): List<T> {
        var total = 0L
        return files.sortedByDescending { it.second }.filter { (_, at, size) ->
            total += size
            total > most || now - at > 180 * 24 * 3600_000L
        }.map { it.first }
    }

    /** Every key that is a profile's own. The first profile has them bare, among the device's, so wiping it goes by this. */
    internal val OWN = setOf(
        "torrent-history", "saved", "searches", "episodes", "intros", "marked-watched", "watch-log",
        "aired-counts", "alerted-counts", "inbox", "inbox-read", GENRES_KEY, HOME_ORDER_KEY, HOME_HIDDEN_KEY,
        "stremio:later", "stremio-list-sent", "stremio-addons-removed", "stremio-queue", "nuvio-queue",
        "anilist-queue", "anilist-library", "anilist-caught-up",
        "simkl-queue", "simkl-library", "simkl-activities2", "mdblist-queue", "mdblist-library", "mdblist-activities2",
        "pinTries",
    )

    fun wipeProfile(id: String) {
        // The next first profile takes the bare keys: left, it opened on the deleted one's library.
        prefs.edit().apply { prefs.all.keys.filter { if (id.isEmpty()) it in OWN else it.endsWith("@$id") }.forEach(::remove) }.apply()
    }

    fun globalKeys(): Set<String> = prefs.all.keys

    /**
     * One-time copy of the React Native build's AsyncStorage (SQLite "RKStorage"),
     * so an in-place upgrade keeps profiles, history and lists. Its cached
     * catalogues are skipped — they refetch.
     */
    private fun importExpo(context: Context) {
        if (prefs.getBoolean("imported-expo", false)) return
        val file = context.getDatabasePath("RKStorage")
        if (file.exists()) {
            runCatching {
                SQLiteDatabase.openDatabase(file.path, null, SQLiteDatabase.OPEN_READONLY).use { db ->
                    db.rawQuery("SELECT key, value FROM catalystLocalStorage", null).use { c ->
                        val edit = prefs.edit()
                        while (c.moveToNext()) {
                            val key = c.getString(0) ?: continue
                            if (key.startsWith("meta:")) continue
                            c.getString(1)?.let { edit.putString(key, it) }
                        }
                        edit.apply()
                    }
                }
            }
        }
        prefs.edit().putBoolean("imported-expo", true).apply()
    }
}

/* -------------------------------------------------------------- settings */

data class Settings(
    /** MB buffered before playback starts. */
    val prepareMb: Int = 1,
    /** Attach public trackers to bare magnets so metadata resolves faster. */
    val addTrackers: Boolean = true,
    /** MB of the film allowed on disk before it rolls over at the playhead; 0 is Auto, the free space. */
    val cacheCapMb: Int = 0,
    /** Genres to lead the home page with, in Cinemeta's spelling. */
    val genres: List<String> = emptyList(),
    /** libVLC from the start instead of Media3, which falls back to it on its own anyway. */
    val vlcPlayer: Boolean = false,
    /** SubDL language code ("EN"): searched online, and a matching built-in track comes on by itself. Empty: off, English search. */
    val subLang: String = "",
    /** Audio track to prefer when a release carries several; empty is the file's default. */
    val audioLang: String = "",
    val subtitles: SubtitleStyle = SubtitleStyle(),
    /** Carried from one video to the next. */
    val playbackRate: Float = 1f,
    /** The player's picture mode, by label ("Best fit"…). */
    val playerScale: String = "Best fit",
    /** Stream by fetching the whole file rather than the next few minutes. */
    val wholeFile: Boolean = false,
    /** "system", "light" or "dark" — the phone's page; the TV is always dark. */
    val themeMode: String = "system",
    /** Dark pages in pure black, for OLED screens — the phone's. */
    val amoled: Boolean = false,
    /** Details takes its colours from the title's artwork — the phone's. */
    val artTint: Boolean = true,
    /** The phone's title page over a blurred, darkened copy of its backdrop (Nuvio's "Cinematic"); wins over [artTint]. */
    val cinematic: Boolean = true,
    /** The accent as ARGB, in place of the red; 0 keeps each app's own red. */
    val accent: Int = 0,
    /** Jump past an episode's intro by itself, rather than offer the button. */
    val autoSkipIntro: Boolean = false,
    /** A notification when a followed series has a new episode out — the phone's. */
    val episodeAlerts: Boolean = true,
    /** Watch parties at all: off, no party button in the player and invite links are turned away. */
    val partyOn: Boolean = true,
    /** What a watch party shows this device as; blank is the profile's name. */
    val partyName: String = "",
    /** Leading a party, a guest's pause, play or jump is: "ask" (Allow / No), "allow" (at once) or "off" (ignored). */
    val partyAsks: String = "ask",
    /** Leading a party, the longest the film is held for someone loading, seconds; 0 never holds it. */
    val partyWaitSec: Int = 0,
    /** As a guest, close a small gap by playing a touch faster or slower; off, only ever jump. */
    val partySmooth: Boolean = true,
    /** A new chat line shows over the picture for a moment while the party panel is shut. */
    val partyShowChat: Boolean = true,
    /** Reactions float up over the picture. */
    val partyShowReactions: Boolean = true,
    /** Home's rows by key, in the order this profile put them; see [arrangeRows]. */
    val homeOrder: List<String> = emptyList(),
    /** Home rows this profile switched over, by key: off, or on for one that starts off. Ask [hides]. */
    val homeHidden: List<String> = emptyList(),
    /** The phone streams torrents on Nuvio's engine instead of Watchly's, to compare them. */
    val nuvioEngine: Boolean = false,
    /** Quiet sounds and voices louder, loud ones as they were: see [Video.nightMode]. */
    val nightMode: Boolean = false,
    /** Experimental, on the phone and the TV: see [Video.equalizer]. [eqOwn] is kept while a ready-made sound is on. */
    val equalizer: Boolean = false,
    val eqPreset: EqPreset = EqPreset.VOICES,
    val eqOwn: List<Int> = EqPreset.OWN.gains,
    /** Like [subLang], for a film without it. */
    val subLang2: String = "",
    /** "[door creaks]" and "JOHN:" left out of the subtitles. */
    val hideSounds: Boolean = false,
    /** After a few episodes with nobody touching the player, ask before going on. */
    val stillWatching: Boolean = false,
    /** What the film holds, shown for a moment as it starts: see [ContentGuide]. */
    val contentWarnings: Boolean = true,
    /** What Play would open is made ready while a title's page is on show: see [Watch.warm]. */
    val warmUp: Boolean = true,
    /** The app every video opens in, by package; empty is Watchly's own player. */
    val externalPlayer: String = "",
    /** Episodes not seen yet: picture blurred, name and story hidden. */
    val hideSpoilers: Boolean = false,
    /** Of [GRADES], the ones never offered; and the biggest file that is, in GB, 0 for any: see [allowed]. */
    val hiddenGrades: List<String> = emptyList(),
    val maxSourceGb: Int = 0,
    /** What has been watched is left out where one browses: see [unwatched]. */
    val hideWatched: Boolean = false,
    /** Stories, and episodes' names, in the app's language where TMDB has them. A title keeps its own name: sources are found by it. */
    val localDetails: Boolean = true,
    /** Pages take on a little of the accent. */
    val tintPages: Boolean = false,
) {
    /** [grade] offered again, or no longer. */
    fun withGrade(grade: String) = copy(hiddenGrades = if (grade in hiddenGrades) hiddenGrades - grade else hiddenGrades + grade)
}

/**
 * Home's row keys in the profile's order. One the saved order doesn't know — a new addon's, or Continue
 * Watching, which wasn't there while the rows were moved — goes in just after the row it follows in
 * Home's own order, not to the bottom. Hidden rows are kept: the editor lists them too.
 */
fun arrangeRows(keys: List<String>, order: List<String>): List<String> {
    val out = order.filter { it in keys }.distinct().toMutableList()
    keys.forEachIndexed { i, key ->
        if (key in out) return@forEachIndexed
        val before = keys.subList(0, i).lastOrNull { it in out }
        out.add(if (before == null) 0 else out.indexOf(before) + 1, key)
    }
    return out
}

/** Home's rows that are off until switched on in Edit Home. */
private val HOME_STARTS_OFF = setOf("networks", "studios")

/** Whether Home's row by this key is switched off. */
fun Settings.hides(row: String) = (row in homeHidden) != (row in HOME_STARTS_OFF)

/** [key] one step up (-1) or down (+1) among [keys] as shown, saved as the full order. */
fun movedRow(keys: List<String>, key: String, step: Int): List<String> {
    val at = keys.indexOf(key)
    val to = at + step
    if (at < 0 || to !in keys.indices) return keys
    return keys.toMutableList().apply { add(to, removeAt(at)) }
}

val PARTY_ASKS = listOf("ask", "allow", "off")
const val PARTY_NAME_MAX = 24
val PARTY_WAITS = listOf(0, 30, 60, 120)

/**
 * Subtitle text; [size] is one of [SUB_SIZES]' keys. The Expo build's names and values. [edge]: one of [SUB_EDGES].
 * [raise]: how far up from its usual place, in hundredths of the picture's height. [font]: "", "serif" or a font file's path.
 */
data class SubtitleStyle(
    val size: String = "normal", val yellow: Boolean = false, val box: Boolean = false,
    val edge: String = "outline", val raise: Int = 0, val font: String = "",
)

val SUB_EDGES = linkedMapOf("outline" to "Outline", "shadow" to "Shadow", "none" to "No outline")
val SUB_RAISES = linkedMapOf(0 to "Bottom", 6 to "A little higher", 12 to "Higher", 20 to "Highest")

/** libVLC's relative font size: the screen height divided by this, so smaller is bigger. */
val SUB_SIZES = linkedMapOf("small" to 20, "normal" to 16, "large" to 12, "huge" to 9)

/** How much bigger than "normal" a picture subtitle is drawn at this size: normal is the disc's own. */
fun SubtitleStyle.pictureScale(): Float = 16f / (SUB_SIZES[size] ?: 16)

/**
 * A picture subtitle's box (x, y, width, height, fractions of the frame) [k] times bigger, kept at the
 * same bottom centre — where a line sits — and inside the frame; it stops growing at the frame's edges.
 */
fun scaledBox(x: Float, y: Float, w: Float, h: Float, k: Float): FloatArray {
    val s = minOf(k, 1f / w, 1f / h)
    val nw = w * s
    val nh = h * s
    val nx = (x + w / 2 - nw / 2).coerceIn(0f, 1f - nw)
    val ny = (y + h - nh).coerceIn(0f, 1f - nh)
    return floatArrayOf(nx, ny, nw, nh)
}

/** One size up (+1) or down (−1), stopping at the ends. */
fun SubtitleStyle.resized(step: Int): SubtitleStyle {
    val sizes = SUB_SIZES.keys.toList()
    return copy(size = sizes[(sizes.indexOf(size) + step).coerceIn(0, sizes.lastIndex)])
}

/** A size step from the player, kept for the next film too. */
fun SettingsStore.resizeSubtitles(step: Int): SubtitleStyle =
    value.value.let { s -> s.subtitles.resized(step).also { save(s.copy(subtitles = it)) } }

/** 0 is Auto. */
val CACHE_CAPS = listOf(0, 2048, 4096, 8192, 16384)

fun cacheCapLabel(mb: Int) = if (mb == 0) "Auto" else "${mb / 1024} GB"

internal const val GENRES_KEY = "genres"
internal const val HOME_ORDER_KEY = "homeOrder"
internal const val HOME_HIDDEN_KEY = "homeHidden"

object SettingsStore {
    private val _value = MutableStateFlow(Settings())
    val value: StateFlow<Settings> = _value

    /** Again at each change of profile, for its favourite genres. */
    fun load() {
        val device = fromJson(runCatching { JSONObject(Kv.global("settings") ?: "{}") }.getOrDefault(JSONObject()))
        _value.value = device.copy(genres = ownGenres(device.genres), homeOrder = ownList(HOME_ORDER_KEY), homeHidden = ownList(HOME_HIDDEN_KEY))
        // In the same stored object, so it comes back with a restored backup too.
        Addons.load()
    }

    /** Each profile's own. [shared] is the list from when the device had one; the first profile keeps it. */
    private fun ownGenres(shared: List<String>): List<String> =
        Kv.get(GENRES_KEY)?.let { stored -> runCatching { JSONArray(stored).let { a -> List(a.length()) { a.getString(it) } } }.getOrNull() }
            ?: if (Kv.onBareKeys) shared else emptyList()

    /** A list kept for the profile alone, like its genres; nothing saved is empty. */
    private fun ownList(key: String): List<String> =
        Kv.get(key)?.let { stored -> runCatching { JSONArray(stored).let { a -> List(a.length()) { a.getString(it) } } }.getOrNull() }.orEmpty()

    /** Also what a backup restores, so nothing in it is trusted to be in range. */
    fun fromJson(o: JSONObject) = Settings(
        prepareMb = o.optInt("prepareMb", 1).coerceAtLeast(1),
        addTrackers = o.optBoolean("addTrackers", true),
        // Renamed from cacheCapMb so the fixed 4 GB everyone had saved gives way to Auto once.
        cacheCapMb = o.optInt("cacheMb", 0).takeIf { it in CACHE_CAPS } ?: 0,
        genres = o.strings("genres"),
        vlcPlayer = o.optBoolean("vlcPlayer", false),
        subLang = o.optString("subLang", ""),
        audioLang = o.optString("audioLang", ""),
        subtitles = SubtitleStyle(
            size = o.optString("subSize").takeIf { it in SUB_SIZES } ?: "normal",
            yellow = o.optString("subColor") == "yellow",
            box = o.optBoolean("subBackground", false),
            edge = o.optString("subEdge").takeIf { it in SUB_EDGES } ?: "outline",
            raise = o.optInt("subRaise", 0).takeIf { it in SUB_RAISES } ?: 0,
            font = o.optString("subFont", ""),
        ),
        playbackRate = o.optDouble("playbackRate", 1.0).toFloat().takeIf { it in 0.25f..4f } ?: 1f,
        playerScale = o.optString("playerScale", "Best fit").ifBlank { "Best fit" },
        wholeFile = o.optBoolean("streamWholeFile", false),
        themeMode = o.optString("themeMode").takeIf { it == "light" || it == "dark" } ?: "system",
        amoled = o.optBoolean("amoled", false),
        artTint = o.optBoolean("artTint", true),
        cinematic = o.optBoolean("cinematic", true),
        accent = o.optInt("accent", 0),
        autoSkipIntro = o.optBoolean("autoSkipIntro", false),
        episodeAlerts = o.optBoolean("episodeAlerts", true),
        partyOn = o.optBoolean("partyOn", true),
        partyName = o.optString("partyName", "").trim().take(PARTY_NAME_MAX),
        partyAsks = o.optString("partyAsks").takeIf { it in PARTY_ASKS } ?: "ask",
        // A key of its own: under the old one every device had saved 60 s, the first default — now Don't wait.
        partyWaitSec = o.optInt("partyHoldSec", 0).takeIf { it in PARTY_WAITS } ?: 0,
        partySmooth = o.optBoolean("partySmooth", true),
        partyShowChat = o.optBoolean("partyShowChat", true),
        partyShowReactions = o.optBoolean("partyShowReactions", true),
        nuvioEngine = o.optBoolean("nuvioEngine", false),
        nightMode = o.optBoolean("nightMode", false),
        equalizer = o.optBoolean("equalizer", false),
        eqPreset = EqPreset.entries.find { it.name == o.optString("eqPreset") } ?: EqPreset.VOICES,
        eqOwn = eqGainsFrom(o.optString("eqOwn")),
        subLang2 = o.optString("subLang2", ""),
        hideSounds = o.optBoolean("hideSounds", false),
        // Not "stillWatching": builds that had it on unasked saved that as if it had been chosen.
        stillWatching = o.optBoolean("askStillWatching", false),
        contentWarnings = o.optBoolean("contentWarnings", true),
        warmUp = o.optBoolean("warmUp", true),
        externalPlayer = o.optString("externalPlayer", ""),
        hideSpoilers = o.optBoolean("hideSpoilers", false),
        hiddenGrades = o.strings("hiddenGrades").filter { it in GRADES },
        maxSourceGb = o.optInt("maxSourceGb", 0).takeIf { it in SIZE_CAPS } ?: 0,
        hideWatched = o.optBoolean("hideWatched", false),
        localDetails = o.optBoolean("localDetails", true),
        tintPages = o.optBoolean("tintPages", false),
    )

    /** Over what is stored, not instead of it: the TV and the phone each keep fields the other never reads. */
    fun save(next: Settings) {
        _value.value = next
        val o = runCatching { JSONObject(Kv.global("settings") ?: "{}") }.getOrDefault(JSONObject())
        o.put("prepareMb", next.prepareMb).put("addTrackers", next.addTrackers)
            .put("cacheMb", next.cacheCapMb).put("vlcPlayer", next.vlcPlayer)
            .put("subLang", next.subLang).put("audioLang", next.audioLang)
            .put("subSize", next.subtitles.size).put("subColor", if (next.subtitles.yellow) "yellow" else "white").put("subBackground", next.subtitles.box)
            .put("playbackRate", next.playbackRate.toDouble()).put("playerScale", next.playerScale).put("streamWholeFile", next.wholeFile).put("themeMode", next.themeMode).put("amoled", next.amoled).put("artTint", next.artTint).put("cinematic", next.cinematic).put("accent", next.accent).put("autoSkipIntro", next.autoSkipIntro).put("episodeAlerts", next.episodeAlerts)
            .put("partyOn", next.partyOn).put("partyName", next.partyName).put("partyAsks", next.partyAsks).put("partyHoldSec", next.partyWaitSec).put("partySmooth", next.partySmooth)
            .put("partyShowChat", next.partyShowChat).put("partyShowReactions", next.partyShowReactions)
            .put("nuvioEngine", next.nuvioEngine)
            .put("equalizer", next.equalizer).put("eqPreset", next.eqPreset.name).put("eqOwn", next.eqOwn.joinToString(","))
            .put("nightMode", next.nightMode).put("subLang2", next.subLang2).put("hideSounds", next.hideSounds)
            .put("subEdge", next.subtitles.edge).put("subRaise", next.subtitles.raise).put("subFont", next.subtitles.font)
            .put("askStillWatching", next.stillWatching).put("contentWarnings", next.contentWarnings).put("warmUp", next.warmUp).put("externalPlayer", next.externalPlayer)
            .put("hiddenGrades", JSONArray(next.hiddenGrades)).put("maxSourceGb", next.maxSourceGb).put("hideWatched", next.hideWatched)
            .put("hideSpoilers", next.hideSpoilers).put("localDetails", next.localDetails).put("tintPages", next.tintPages)
        Kv.setGlobal("settings", o.toString())
        Kv.set(GENRES_KEY, JSONArray(next.genres).toString())
        Kv.set(HOME_ORDER_KEY, JSONArray(next.homeOrder).toString())
        Kv.set(HOME_HIDDEN_KEY, JSONArray(next.homeHidden).toString())
    }
}

/**
 * What the viewer types in that is theirs alone — their SubDL key. AES-GCM under a key that
 * is made in the Android Keystore and never leaves it; only the ciphertext is stored, in a
 * prefs file of its own, out of the settings. If it ever stops decrypting it reads as unset.
 */
object Secrets {
    private const val ALIAS = "watchly-secrets"
    private const val IV = 12
    private lateinit var prefs: SharedPreferences
    private val _subdl = MutableStateFlow("")
    val subdl: StateFlow<String> = _subdl

    fun init(context: Context) {
        if (::prefs.isInitialized) return
        prefs = context.getSharedPreferences("watchly-secrets", Context.MODE_PRIVATE)
        _subdl.value = read("subdl").orEmpty()
    }

    /** Blank forgets it. */
    fun setSubdl(key: String) {
        val k = key.trim()
        write("subdl", k.ifEmpty { null })
        _subdl.value = k
    }

    /** Anything else kept the same way — Stremio's tokens, one entry per profile. Null forgets it. */
    fun get(name: String): String? = read(name)

    fun put(name: String, value: String?) = write(name, value)

    private fun keystoreKey(): javax.crypto.SecretKey {
        val store = java.security.KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (store.getKey(ALIAS, null) as? javax.crypto.SecretKey)?.let { return it }
        val spec = android.security.keystore.KeyGenParameterSpec.Builder(
            ALIAS, android.security.keystore.KeyProperties.PURPOSE_ENCRYPT or android.security.keystore.KeyProperties.PURPOSE_DECRYPT,
        ).setBlockModes(android.security.keystore.KeyProperties.BLOCK_MODE_GCM)
            .setEncryptionPaddings(android.security.keystore.KeyProperties.ENCRYPTION_PADDING_NONE)
            .build()
        return javax.crypto.KeyGenerator.getInstance(android.security.keystore.KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore")
            .apply { init(spec) }.generateKey()
    }

    private fun write(name: String, value: String?) {
        if (value == null) {
            prefs.edit().remove(name).apply()
            return
        }
        val cipher = javax.crypto.Cipher.getInstance("AES/GCM/NoPadding").apply { init(javax.crypto.Cipher.ENCRYPT_MODE, keystoreKey()) }
        val blob = cipher.iv + cipher.doFinal(value.toByteArray())
        prefs.edit().putString(name, android.util.Base64.encodeToString(blob, android.util.Base64.NO_WRAP)).apply()
    }

    private fun read(name: String): String? = runCatching {
        val blob = android.util.Base64.decode(prefs.getString(name, null) ?: return null, android.util.Base64.NO_WRAP)
        val cipher = javax.crypto.Cipher.getInstance("AES/GCM/NoPadding")
            .apply { init(javax.crypto.Cipher.DECRYPT_MODE, keystoreKey(), javax.crypto.spec.GCMParameterSpec(128, blob, 0, IV)) }
        String(cipher.doFinal(blob, IV, blob.size - IV))
    }.getOrNull()
}

/* -------------------------------------------------------------- profiles */

/** How long the [wrong]th wrong PIN in a row shuts the box: not at all for four, then 30 seconds, doubling up to 15 minutes. */
fun pinWait(wrong: Int): Long = if (wrong < 5) 0 else minOf(30_000L shl minOf(wrong - 5, 5), 900_000L)

/** What is left of that wait; never more than the whole of it, or a phone's clock set back would shut the box for days. */
fun pinWaitLeft(wrong: Int, until: Long, now: Long): Long = (until - now).coerceIn(0, pinWait(wrong))

/**
 * [kids]: sees only family titles, and can't search torrents or open magnets itself — see [Kids].
 * [hint]: the owner's own words, there for anyone who meets the PIN.
 */
data class Profile(val id: String, val name: String, val colour: String, val icon: String? = null, val pin: String? = null, val kids: Boolean = false, val hint: String? = null) {
    val isGuest get() = id == GUEST.id
}

val GUEST = Profile("guest", "Guest", "#5b6472")

/** A fixed set, so profiles are told apart by colour as much as by name. */
val COLOURS = listOf("#e50914", "#2b8cff", "#f5a623", "#3ecf8e", "#a855f7", "#ff6b6b")

object Profiles {
    private val _list = MutableStateFlow<List<Profile>>(emptyList())
    val list: StateFlow<List<Profile>> = _list

    fun load() {
        _list.value = runCatching {
            JSONArray(Kv.global("profiles") ?: "[]").objects().map {
                Profile(it.optString("id"), it.optString("name"), it.str("colour") ?: COLOURS[0], it.str("icon"), it.str("pin"), it.optBoolean("kids"), it.str("hint"))
            }
        }.getOrDefault(emptyList())
    }

    private fun write(next: List<Profile>) {
        _list.value = next
        Kv.setGlobal(
            "profiles",
            JSONArray(next.map { JSONObject().put("id", it.id).put("name", it.name).put("colour", it.colour).put("icon", it.icon).put("pin", it.pin).put("kids", it.kids).put("hint", it.hint) }).toString(),
        )
    }

    /** The very first takes the bare keys, so a library from before profiles survives. */
    fun add(name: String, icon: String, colour: String, kids: Boolean = false): Profile {
        val list = _list.value
        val profile = Profile(
            id = if (list.isEmpty()) "" else "p${System.currentTimeMillis().toString(36)}",
            name = name.trim().ifBlank { "Me" },
            colour = colour,
            icon = icon,
            kids = kids,
        )
        write(list + profile)
        return profile
    }

    fun edit(id: String, name: String, icon: String, colour: String, kids: Boolean) =
        write(_list.value.map { if (it.id == id) it.copy(name = name.trim().ifBlank { it.name }, icon = icon, colour = colour, kids = kids) else it })

    /** Four digits sets a lock; anything else clears it. A lock, not security. */
    fun setPin(id: String, pin: String, hint: String = "") {
        val clean = pin.filter(Char::isDigit).take(4).takeIf { it.length == 4 }
        write(_list.value.map { if (it.id == id) it.copy(pin = clean, hint = hint.trim().ifEmpty { null }.takeIf { clean != null }) else it })
    }

    /**
     * Whose PIN Guest, a new profile and changing an unlocked one ask for: with a kids profile here, each was a way out
     * of it. Null, and nothing asked, where there is no kids profile or no grown-up set a PIN.
     */
    fun guard(list: List<Profile>): Profile? = list.firstOrNull { !it.kids && it.pin != null }.takeIf { list.any(Profile::kids) }

    /** [id]'s wrong tries in a row, and when the next may be made. */
    private fun tries(id: String): Pair<Int, Long> {
        val kept = Kv.getFor(id, "pinTries").orEmpty().split(":")
        return (kept[0].toIntOrNull() ?: 0) to (kept.getOrNull(1)?.toLongOrNull() ?: 0L)
    }

    /** Milliseconds until [id]'s PIN may be tried again. */
    fun pinWaitLeft(id: String): Long = tries(id).let { (wrong, until) -> pinWaitLeft(wrong, until, System.currentTimeMillis()) }

    /** Whether [pin] opens [id]. Kept on disk, so closing the app is no way round the wait. */
    // ponytail: by the phone's clock, which can be set forward; elapsedRealtime plus the boot count if that ever matters.
    fun tryPin(id: String, pin: String): Boolean {
        if (pinWaitLeft(id) > 0) return false
        val right = _list.value.find { it.id == id }?.pin == pin
        val wrong = if (right) 0 else tries(id).first + 1
        Kv.setFor(id, "pinTries", "$wrong:${System.currentTimeMillis() + pinWait(wrong)}")
        return right
    }

    fun remove(id: String) {
        write(_list.value.filter { it.id != id })
        Kv.wipeProfile(id)
        Stremio.forget(id)
        Nuvio.forget(id)
        WATCH_TRACKERS.forEach { it.forget(id) }
        AniList.forget(id)
    }
}

/* --------------------------------------------------------------- history */

data class StoredFile(val index: Int, val name: String, val size: Long, val isVideo: Boolean, val isSubtitle: Boolean, val path: String?)

data class SavedSub(val path: String, val label: String)

/** One torrent ever opened, and where each of its files was left. */
data class Item(
    /** Magnet, URL or local .torrent path — the identity. */
    val uri: String,
    val title: String,
    /** Last opened, ms. */
    val at: Long,
    val torrentName: String? = null,
    val files: List<StoredFile>? = null,
    val lastFileIndex: Int? = null,
    /** Seconds, per file index. */
    val positions: Map<Int, Double> = emptyMap(),
    val durations: Map<Int, Double> = emptyMap(),
    /** Where the player was reading at the resume point, 0–1 of the file's bytes. */
    val byteAts: Map<Int, Double> = emptyMap(),
    val subtitles: Map<Int, List<SavedSub>> = emptyMap(),
    val imdb: String? = null,
    val kind: String? = null,
    val poster: String? = null,
    val backdrop: String? = null,
    /** "The Matrix", not "The.Matrix.1999.1080p.BluRay.x264-GRP". */
    val titleName: String? = null,
    /** The swarm when this release was picked from search; null if opened another way. */
    val seeders: Int? = null,
    /** [files] are numbered as TorBox listed them, not as libtorrent does — see [Watch]. */
    val torboxFiles: Boolean = false,
    /** When each file's spot was last saved, ms: which of a title's releases was played last. */
    val played: Map<Int, Long> = emptyMap(),
    /** For an addon's debrid link: the manifest link of the addon it came from — see [Addons.stillServes]. */
    val addon: String? = null,
    /** What the link's server wants with each request, as when it was first played. */
    val headers: Map<String, String> = emptyMap(),
    /** As the source list had them ([Hit.quality], [Hit.group]): what the next episode is matched to. */
    val quality: String? = null,
    val group: String? = null,
) {
    val label get() = titleName ?: title

    /** When this file was last played; an entry from before this was kept says when it was opened. */
    fun playedAt(index: Int): Long = played[index] ?: at

    /** When anything in it was last played. */
    val lastPlayed: Long get() = lastFileIndex?.let(::playedAt) ?: at

    /** 0–1 through the last file played. */
    val ratio: Double
        get() {
            val i = lastFileIndex ?: return 0.0
            val at = positions[i] ?: return 0.0
            val of = durations[i] ?: return 0.0
            return if (of > 0) at / of else 0.0
        }

    /**
     * [runtime] stands in for a file not played far enough to know its length, as a release the
     * spot was carried over to: at 0 an 86GB resume aimed at the start, and only went for its spot
     * 35s in, once the player had loaded.
     */
    fun resumeRatio(index: Int, runtime: Double = 0.0): Double {
        val p = positions[index] ?: return 0.0
        val d = durations[index]?.takeIf { it > 0 } ?: runtime
        if (p <= 0 || d <= 0) return 0.0
        // Measured beats guessed: a 4K MKV resumed at 39% of its time was at 32%
        // of its bytes, so the time guess pre-buffered the wrong spot for 44s.
        return (byteAts[index] ?: (p / d)).coerceIn(0.0, 0.99)
    }

    fun toJson(): JSONObject = JSONObject()
        .put("uri", uri).put("title", title).put("at", at)
        .put("torrentName", torrentName)
        .put("files", files?.let { fs ->
            JSONArray(fs.map { JSONObject().put("index", it.index).put("name", it.name).put("size", it.size).put("isVideo", it.isVideo).put("isSubtitle", it.isSubtitle).put("path", it.path) })
        })
        .put("lastFileIndex", lastFileIndex)
        .put("positions", positions.json())
        .put("durations", durations.json())
        .put("byteAts", byteAts.json())
        .put("subtitles", JSONObject().also { o ->
            subtitles.forEach { (k, v) -> o.put(k.toString(), JSONArray(v.map { JSONObject().put("path", it.path).put("label", it.label) })) }
        })
        .put("imdb", imdb).put("kind", kind).put("poster", poster).put("backdrop", backdrop).put("titleName", titleName)
        .put("seeders", seeders).put("torboxFiles", torboxFiles).put("addon", addon).put("quality", quality).put("group", group)
        .put("headers", headers.takeIf { it.isNotEmpty() }?.let { JSONObject(it) })
        .put("played", JSONObject().also { o -> played.forEach { (k, v) -> o.put(k.toString(), v) } })

    companion object {
        fun from(o: JSONObject) = Item(
            uri = o.getString("uri"),
            title = o.optString("title"),
            at = o.optLong("at"),
            torrentName = o.str("torrentName"),
            files = o.optJSONArray("files")?.objects()?.map {
                StoredFile(it.optInt("index"), it.optString("name"), it.optLong("size"), it.optBoolean("isVideo"), it.optBoolean("isSubtitle"), it.str("path"))
            },
            lastFileIndex = if (o.has("lastFileIndex") && !o.isNull("lastFileIndex")) o.optInt("lastFileIndex") else null,
            positions = o.numbers("positions"),
            durations = o.numbers("durations"),
            byteAts = o.numbers("byteAts"),
            subtitles = o.optJSONObject("subtitles")?.let { s ->
                s.keys().asSequence().mapNotNull { k ->
                    k.toIntOrNull()?.let { i -> i to (s.optJSONArray(k)?.objects()?.map { SavedSub(it.optString("path"), it.optString("label")) }.orEmpty()) }
                }.toMap()
            }.orEmpty(),
            imdb = o.str("imdb"),
            kind = o.str("kind"),
            poster = o.str("poster"),
            backdrop = o.str("backdrop"),
            titleName = o.str("titleName"),
            seeders = if (o.has("seeders") && !o.isNull("seeders")) o.optInt("seeders") else null,
            torboxFiles = o.optBoolean("torboxFiles", false),
            addon = o.str("addon"),
            quality = o.str("quality"),
            group = o.str("group"),
            headers = o.optJSONObject("headers")?.let { h -> h.keys().asSequence().associateWith { h.optString(it) } }.orEmpty(),
            played = o.optJSONObject("played")?.let { p -> p.keys().asSequence().mapNotNull { k -> k.toIntOrNull()?.let { it to p.optLong(k) } }.toMap() }.orEmpty(),
        )
    }
}

/**
 * What a history entry is *of*: the title (by IMDb id, else the name before " · S01E02"),
 * so two releases of one film, or a show's episodes from several torrents, are one title.
 */
val Item.titleKey: String get() = imdb ?: titleName?.substringBefore(" · ")?.lowercase() ?: uri

/**
 * One entry per title, newest first — one card per film or show, wherever it was played from.
 * Of a title's entries, the one played last: a second release opened and closed at once must
 * not hide where the first one was left, nor an older one where the newest was.
 */
fun latestPerTitle(items: List<Item>): List<Item> =
    items.sortedByDescending { it.lastPlayed }.groupBy { it.titleKey }.values
        .map { group -> group.firstOrNull { it.ratio > 0.0 } ?: group.first() }
        .sortedByDescending { it.at }

/**
 * The episode [this] was left on; null for a film. By [episodeAt], else as it was last played ([playedAs]): by the
 * file's name alone, Resume said no episode for a link named "1080p" or a file named "Dexter 102".
 */
fun Item.leftOnEp(episodes: List<Episode> = emptyList()): Ep? = lastFileIndex?.let { i -> episodeAt(i, episodes) ?: titleName?.let(::parseEpisode) }

/** [this] named for [ep], once a pack has played on from the episode it was opened for. */
internal fun Item.playedAs(ep: Ep): Item = titleName?.let { copy(titleName = "${it.substringBefore(" · ")} · ${episodeTag(ep.season, ep.episode)}") } ?: this

/**
 * What a Continue watching card asks between, newest first: the releases its title was played from, the same
 * release once — and for a series only those of the episode [item] was left on. Another episode's torrent is not
 * another version of this one: with none of those, the card just plays on.
 */
fun releaseChoices(history: List<Item>, item: Item): List<Item> {
    val ep = item.leftOnEp()
    return history.filter { it.titleKey == item.titleKey && (ep == null || it.leftOnEp() == ep) }
        .sortedByDescending { it.lastPlayed }
        .distinctBy { it.torrentName ?: it.title }
        .ifEmpty { listOf(item) }
}

/**
 * Where to start [fileName] of [target]: the spot another release of the same title (and, for a
 * series, the same episode) was left, if one was played after [since] — this release's own last
 * play, or -1 when it never was. One spot per title on a device, whichever release opens it.
 * In seconds, with that release's duration. By time, not bytes — releases differ in size.
 */
fun carryOver(items: List<Item>, target: Item, fileName: String, since: Long = -1L): Pair<Double, Double?>? {
    // Anime goes by its bare number ("One Piece - 1125"): without it, every such file was
    // "no episode" alike, and 1125 opened where 1124 was left.
    fun episodeOf(name: String): Any? = parseEpisode(name) ?: parseAbsolute(name)
    val ep = episodeOf(fileName)
    // A series file that says no episode can't be matched to anything.
    if (ep == null && target.kind == "tv") return null
    // Any file of another release that is this one — a pack's episode, not only the last it played.
    val (donor, i) = items.filter { it.uri != target.uri && it.titleKey == target.titleKey }.flatMap { d ->
        val files = if (ep == null) d.files?.filter { it.index == d.lastFileIndex } else d.files?.filter { episodeOf(it.name) == ep }
        files.orEmpty().filter { (d.positions[it.index] ?: 0.0) > 0.0 }.map { d to it.index }
    }.maxByOrNull { (d, i) -> d.playedAt(i) }?.takeIf { (d, i) -> d.playedAt(i) > since } ?: return null
    val duration = donor.durations[i]
    // Watched through is not a place to start a new copy from.
    if (duration != null && donor.positions[i]!! >= duration * 0.95) return null
    return donor.positions[i]!! to duration
}

/**
 * The episode a file in [list] is: by its S/E, else by its number. "Show S2 - 05" — or "- 05" in a
 * "Show Season 2" [folder] — is the fifth of season 2; a number past that season's end, or with no
 * season said ("One Piece - 1071", "Show S2 [29]"), counts through the show.
 */
fun episodeOfFile(list: List<Episode>, name: String, folder: String = ""): Episode? {
    parseEpisode(name)?.let { at -> return list.find { it.season == at.season && it.episode == at.episode } }
    val n = parseAbsolute(name) ?: return null
    (seasonSaid(name) ?: seasonSaid(folder))?.let { s ->
        list.find { it.season == s && it.episode == n }?.let { return it }
    }
    return absoluteNumbers(list).entries.find { it.value == n }?.key
}

/**
 * Which episode file [index] of this release is. A release of one file is the episode it was played as
 * ([Item.titleName] says, "Show · S02E05"), whatever its name — an addon's link is often only "1080p".
 * Otherwise its name, its folder or the release's name, and its number through [episodes].
 */
fun Item.episodeAt(index: Int, episodes: List<Episode>): Ep? {
    if (files.orEmpty().size <= 1) titleName?.let(::parseEpisode)?.let { return it }
    val file = files?.find { it.index == index }
    val name = file?.name ?: title
    parseEpisode(name)?.let { return it }
    val folder = listOfNotNull(file?.path?.substringBeforeLast('/', ""), torrentName).joinToString(" ")
    return episodes.takeIf { it.isNotEmpty() }?.let { episodeOfFile(it, name, folder) }?.let { Ep(it.season, it.episode) }
}

/**
 * "Resume · 40m left" when [imdb] — or its episode [ep] — was left part-way, here or on Stremio
 * (a reinstall, another device); null when Play is the word. Pressing either resumes: [Watch] carries
 * the spot over. The time left only when it is known.
 */
fun resumeLabel(imdb: String, items: List<Item>, stremio: StremioLibrary, ep: Ep? = null, episodes: List<Episode> = emptyList()): String? {
    val local = latestPerTitle(items.filter { it.imdb == imdb }).firstOrNull()?.takeIf { it.ratio > 0.02 && it.ratio < 0.95 && !stremio.finishedSince(it) }
        ?.takeIf { item -> ep == null || item.leftOnEp(episodes) == ep }
    val leftSeconds = if (local != null) {
        val i = local.lastFileIndex!!
        (local.durations[i] ?: 0.0) - (local.positions[i] ?: 0.0)
    } else {
        // A spot with no progress is only the next episode up (AniList's), not something to resume.
        val p = stremio.paused.find { it.imdb == imdb && it.ep == ep && it.progress > 0 } ?: return null
        p.seconds?.takeIf { p.progress > 0 }?.let { it / (p.progress / 100) - it }
    }
    return "Resume" + (leftSeconds?.takeIf { it > 0 }?.let { "  ·  ${left(it)}" } ?: "")
}

/**
 * What a series' Play button offers: the episode last played if it was left part-way,
 * else the one after it. Null when nothing of [title] was played, or it was the last.
 */
fun continueEpisode(title: Title, items: List<Item>, stremio: StremioLibrary = StremioLibrary()): Episode? {
    // Not a spot here that another device has since finished: there, the show moved on.
    val last = items.filter { it.imdb == title.imdb && !stremio.finishedSince(it) }.sortedByDescending { it.at }.firstNotNullOfOrNull { item ->
        val i = item.lastFileIndex ?: return@firstNotNullOfOrNull null
        item.episodeAt(i, title.episodes)?.let { at -> title.episodes.find { it.season == at.season && it.episode == at.episode } }?.let { it to item }
    } ?: return stremioContinue(title, stremio)
    val (ep, item) = last
    val i = item.lastFileIndex!!
    // Watched as Stremio is told: an episode left at its end credits is done, and Play goes on to the next.
    val done = item.durations[i]?.let { d -> d > 0 && (item.positions[i] ?: 0.0) >= d * WATCHED_AT } ?: false
    if (!done) return ep
    val inOrder = title.episodes.filter { it.season > 0 }.sortedWith(compareBy({ it.season }, { it.episode }))
    return inOrder.getOrNull(inOrder.indexOf(ep) + 1)
}

/** Nothing played here: Stremio's paused episode (newest first), else the one after the furthest it has as watched. */
private fun stremioContinue(title: Title, stremio: StremioLibrary): Episode? {
    stremio.paused.firstOrNull { it.imdb == title.imdb && it.ep != null }?.ep?.let { p ->
        title.episodes.find { it.season == p.season && it.episode == p.episode }?.let { return it }
    }
    val seen = stremio.episodes[title.imdb]?.takeIf { it.isNotEmpty() } ?: return null
    val inOrder = title.episodes.filter { it.season > 0 }.sortedWith(compareBy({ it.season }, { it.episode }))
    val furthest = inOrder.indexOfLast { Ep(it.season, it.episode) in seen }
    return if (furthest < 0) null else inOrder.getOrNull(furthest + 1)
}

/**
 * How far through each episode of [imdb] anyone got, 0–1 — the furthest of every release it was
 * played from, and of what Stremio has: watched is 1, paused its percent. A file is placed by its
 * name, its season and its number among [episodes] (anime), or — a release of one file, such as an
 * addon's link named "1080p" — by the episode it was played as: see [Item.episodeAt].
 */
fun episodeProgress(items: List<Item>, imdb: String, stremio: StremioLibrary = StremioLibrary(), episodes: List<Episode> = emptyList()): Map<Ep, Double> {
    val out = mutableMapOf<Ep, Double>()
    stremio.episodes[imdb]?.forEach { out[it] = 1.0 }
    for (p in stremio.paused) if (p.imdb == imdb && p.ep != null) out[p.ep] = maxOf(out[p.ep] ?: 0.0, p.progress / 100)
    for (item in items) if (item.imdb == imdb) for (file in item.files.orEmpty()) {
        val ep = item.episodeAt(file.index, episodes) ?: continue
        val at = item.positions[file.index] ?: continue
        val of = item.durations[file.index]?.takeIf { it > 0 } ?: continue
        out[ep] = maxOf(out[ep] ?: 0.0, (at / of).coerceIn(0.0, 1.0))
    }
    return out
}

/** Watched through, as Stremio is told: an anime's ending song isn't worth waiting through for the tick. */
fun isWatched(progress: Double) = progress >= WATCHED_AT

/**
 * Every episode of [season] that is out [today] (yyyy-MM-dd) has been watched through: the tick on a
 * season in a list. One not out yet doesn't hold it back, and a season with nothing out has none.
 */
fun seasonWatched(episodes: List<Episode>, season: Int, seen: Map<Ep, Double>, today: String = isoNow().take(10)): Boolean {
    val out = episodes.filter { it.season == season && (it.released.isNullOrBlank() || it.released.take(10) <= today) }
    return out.isNotEmpty() && out.all { isWatched(seen[Ep(it.season, it.episode)] ?: 0.0) }
}

/**
 * What is fetched before the player gets the URL, in the order it will ask: the header ([head]
 * pieces of it), then for a resume the file's last piece, then the resume point. A seek can't happen
 * until the player has read the index at the very end: left until after the start, that piece alone
 * cost 10–12s, one wait after another, where fetched here it comes in alongside the others.
 * Not when the [index] is known to be in the header.
 */
internal fun prerollTargets(first: Int, start: Int, count: Int, last: Int, head: Int = 1, index: Boolean = true): List<Int> =
    ((first until first + head) + (if (start != first && index) listOf(last) else emptyList()) + (start until start + count))
        .filter { it <= last }.distinct()

/**
 * Where an MP4 keeps its index (the moov box), from the file's first bytes: 0 until its end when it
 * is up front, its start until the file's end when it follows the media. Null when [head] is not an
 * MP4, or stops short of saying. The player can do nothing until it has read all of it, so knowing
 * where it is at the first block is what lets the pre-roll fetch that and not a guess.
 */
internal fun mp4Index(head: ByteArray, fileSize: Long): LongRange? {
    fun u32(o: Int) = (0..3).fold(0L) { v, i -> (v shl 8) or (head[o + i].toLong() and 0xFF) }
    var at = 0L
    while (at + 16 <= head.size) {
        val o = at.toInt()
        val type = String(head, o + 4, 4, Charsets.ISO_8859_1)
        // 1 is a 64-bit size after the type; 0 is "to the end of the file".
        val size = when (val s = u32(o)) { 1L -> (u32(o + 8) shl 32) or u32(o + 12); 0L -> fileSize - at; else -> s }
        if ((at == 0L && type != "ftyp") || size < 8 || at + size > fileSize) return null
        if (type == "moov") return 0L until at + size
        if (type == "mdat") return if (at + size < fileSize) (at + size) until fileSize else null
        at += size
    }
    return null
}

/**
 * When the player can open. It has work of its own before the first picture (the header, the index,
 * a seek), so it starts on that as soon as the header is here, while the rest still arrives. A new
 * start also waits for the viewer's buffer; a resume's spot is fetched meanwhile, and the player
 * blocks on it if it gets there first.
 */
internal fun readyToOpen(head: Long, headNeed: Long, start: Long, startNeed: Long, resuming: Boolean): Boolean =
    head >= headNeed && (resuming || start >= startNeed)

/** The least film in hand before the picture starts, or goes on after a wait. Calibration knob: lower starts sooner and stalls sooner. */
internal const val START_BUFFER_MS = 3_000L
/** How much of the film to come a slow start is made to cover: the swarm is usually up to speed by then. Calibration knob, as above. */
private const val START_COVERS_MS = 10_000L

/**
 * How much film to have in hand before playing, with [have] ms of it in after a wait of [waited] ms. Playing on one
 * second of it, a film with heavy first scenes showed that second and then waited 28s. One coming in slower than it
 * plays runs dry however it starts, so it gets what it will be short of; one coming in faster starts at the least.
 */
internal fun startBufferMs(have: Long, waited: Long): Long {
    val pace = if (waited <= 0) 1.0 else have.toDouble() / waited
    return ((1 - pace) * START_COVERS_MS).toLong().coerceAtLeast(START_BUFFER_MS)
}

/** A block: the unit a piece is asked for, sent and written in. */
internal const val BLOCK_BYTES = 16 * 1024

/**
 * Bytes of a piece that can be read in one run from byte [from] of it: the blocks written to disk
 * ([done], by block number), from the one holding that byte up to the first still missing. Blocks
 * arrive out of order, so a later one being here says nothing of the ones before it, and the file
 * is sparse: a read into a missing block is zeros, not a wait.
 */
internal fun finishedRun(done: java.util.BitSet, from: Int, pieceSize: Int, blockSize: Int = BLOCK_BYTES): Int {
    if (blockSize <= 0 || from < 0 || from >= pieceSize) return 0
    val first = from / blockSize
    val end = done.nextClearBit(first)
    if (end <= first) return 0
    return (minOf(end.toLong() * blockSize, pieceSize.toLong()) - from).toInt()
}

/**
 * How far ahead the fetch goes in all, once the read-ahead is in: what "Next 5 minutes" says. At two, a TV that got
 * 11MB/s for a film of 2.9 had nothing left to ask for after 40s, and little in hand when the swarm slowed down.
 */
private const val AHEAD_SECONDS = 300L

/**
 * What goes past the read-ahead, to make [AHEAD_SECONDS] in all, or twice the read-ahead when that is more. Within
 * half the [cap], so what is ahead doesn't fill it and set off a roll. On mobile data, or with no cap because
 * there is no room to speak of, half the read-ahead.
 */
internal fun spareBytes(readahead: Long, perSecond: Long, cap: Long, metered: Boolean): Long {
    if (metered || cap <= 0) return readahead / 2
    return maxOf(minOf(maxOf(readahead * 2, perSecond * AHEAD_SECONDS), cap / 2) - readahead, readahead / 2)
}

/** Kept behind the picture, so that going back to hear a line again downloads nothing. Calibration knob. */
private const val REWIND_SECONDS = 120L

/** [REWIND_SECONDS] of film, 128MB when its rate isn't known: within a quarter of the [cap], but never under 32MB. */
internal fun rewindBytes(perSecond: Long, cap: Long): Long {
    val mb = 1024L * 1024
    return maxOf(32 * mb, minOf(maxOf(128 * mb, perSecond * REWIND_SECONDS), cap / 4))
}

/**
 * The width of a narrow fetch: the one in use ([held]) until [wanted] is more than a quarter off it.
 * Wanted follows the download rate, and each new width re-applies the zone, which clears every deadline:
 * a 4K film went 15..24, 15..25, 15..26 and so on, 53 times in two minutes. Calibration knob.
 */
internal fun steadyWidth(held: Int, wanted: Int): Int =
    if (held > 0 && wanted >= held * 3 / 4 && wanted <= held * 5 / 4) held else wanted

/** One connected peer: what it has been asked for, and what it is delivering. */
internal data class PeerLoad(val ip: String, val queued: Int, val bytesPerSecond: Int)

/** Below this a peer holding requests may be sitting on them. Calibration knob: higher drops peers that were only slow. */
private const val STALLED_BYTES_PER_SECOND = 32 * 1024
/** And it must be this far behind the swarm's typical peer. Calibration knob, as above. */
private const val STALLED_SHARE = 4
private const val MAX_DROPPED_AT_ONCE = 4
/** Never thin a small swarm: the holder of a rare piece may be all there is. A torrent with 17 peers went down to 9. */
private const val MIN_PEERS_KEPT = 40

/**
 * Whom to drop when a piece hangs on its last blocks, slowest first. Asking again can't take a block
 * from a peer that holds it: a 2MB piece of a 2GB film sat 14s on its last two blocks at 2MB/s with
 * 94 peers connected. Dropped, a peer's requests go back to the swarm at once. [connected] is how
 * many are really there: [peers] also holds those still being dialled, 176 for 32 connected.
 *
 * Slow is measured against the swarm. Holding requests means a peer has unchoked us, so in a thin
 * swarm these are the very peers sending the film: at 470kB/s from 61 peers every one is under
 * 32KB/s, and dropping 20 of them left 13 peers at 155kB/s for a minute.
 */
internal fun stalledPeers(peers: List<PeerLoad>, connected: Int): List<String> {
    val sending = peers.map { it.bytesPerSecond }.filter { it > 0 }.sorted()
    val typical = sending.getOrElse(sending.size / 2) { 0 }
    val floor = minOf(STALLED_BYTES_PER_SECOND, typical / STALLED_SHARE)
    return peers.filter { it.queued > 0 && it.bytesPerSecond < floor }
        .sortedBy { it.bytesPerSecond }
        .take(minOf(MAX_DROPPED_AT_ONCE, connected - MIN_PEERS_KEPT).coerceAtLeast(0))
        .map { it.ip }
        .distinct()
}

/** A seek lands on the keyframe before the spot, and those can be seconds apart. */
private const val KEYFRAME_SECONDS = 5.0

/**
 * The byte the picture is at, from the one the player is reading: it reads up to 30s or 64MB ahead
 * of what is on screen. Saved as read, a resume fetched pieces 4 past where the seek landed.
 * [read] below 0 is nothing measured.
 */
fun playheadRatio(read: Double, aheadSeconds: Double, duration: Double): Double =
    if (read < 0 || duration <= 0) read else (read - (aheadSeconds + KEYFRAME_SECONDS) / duration).coerceAtLeast(0.0)

/** Prefer a real http(s) URL over a missing or local one. */
/** The size of the file last played from this release — what it took, not the whole pack. */
fun Item.playedSize(): Long? = files?.find { it.index == lastFileIndex }?.size?.takeIf { it > 0 }

/** "1h 19m left", "Watched", or null before it has a position — under a release in a list. */
fun Item.leftLabel(): String? {
    val i = lastFileIndex ?: return null
    val of = durations[i]?.takeIf { it > 0 } ?: return null
    val at = positions[i] ?: return null
    return if (at / of >= 0.95) "Watched" else left(of - at)
}

fun remoteArt(vararg urls: String?): String? = urls.firstOrNull { it != null && rx("^https?://", RegexOption.IGNORE_CASE).containsMatchIn(it) }

object History {
    private const val KEY = "torrent-history"
    private const val MAX = 50
    private val _items = MutableStateFlow<List<Item>>(emptyList())
    val items: StateFlow<List<Item>> = _items

    fun load() {
        _items.value = runCatching { JSONArray(Kv.get(KEY) ?: "[]").objects().map(Item::from) }.getOrDefault(emptyList())
    }

    @Synchronized
    private fun write(items: List<Item>) {
        val capped = items.take(MAX)
        _items.value = capped
        Kv.set(KEY, JSONArray(capped.map { it.toJson() }).toString())
    }

    fun find(uri: String) = _items.value.find { it.uri == uri }

    /** Insert or move to the top, keeping what was known; a sibling episode lends its art. */
    @Synchronized
    fun put(item: Item): Item {
        val rest = _items.value
        val prev = rest.find { it.uri == item.uri }
        val kin = rest.find { x ->
            x.uri != item.uri && remoteArt(x.poster) != null &&
                ((item.imdb != null && x.imdb == item.imdb) || (prev?.imdb != null && x.imdb == prev.imdb) || (item.titleName != null && x.titleName == item.titleName))
        }
        val merged = (prev ?: item).copy(
            title = item.title,
            at = item.at,
            poster = remoteArt(item.poster, prev?.poster, kin?.poster),
            backdrop = remoteArt(item.backdrop, prev?.backdrop, kin?.backdrop),
            imdb = item.imdb ?: prev?.imdb ?: kin?.imdb,
            kind = item.kind ?: prev?.kind ?: kin?.kind,
            titleName = item.titleName ?: prev?.titleName ?: kin?.titleName,
            seeders = item.seeders ?: prev?.seeders,
            addon = item.addon ?: prev?.addon,
            headers = item.headers.ifEmpty { prev?.headers.orEmpty() },
            quality = item.quality ?: prev?.quality,
            group = item.group ?: prev?.group,
        )
        write(listOf(merged) + rest.filter { it.uri != item.uri })
        return merged
    }

    @Synchronized
    fun patch(uri: String, change: (Item) -> Item) = write(_items.value.map { if (it.uri == uri) change(it) else it })

    /** `byteAt` < 0 (no open reader, e.g. on close) keeps the last one seen. */
    fun setPosition(uri: String, index: Int, seconds: Double, byteAt: Double = -1.0) = patch(uri) {
        it.copy(
            lastFileIndex = index,
            positions = it.positions + (index to seconds),
            byteAts = if (byteAt >= 0) it.byteAts + (index to byteAt) else it.byteAts,
            played = it.played + (index to System.currentTimeMillis()),
        )
    }

    fun setDuration(uri: String, index: Int, seconds: Double) = patch(uri) { it.copy(durations = it.durations + (index to seconds)) }

    fun setSubs(uri: String, index: Int, subs: List<SavedSub>) = patch(uri) { it.copy(subtitles = it.subtitles + (index to subs)) }

    fun drop(uri: String, engine: TorrentStream) {
        find(uri)?.let { gone -> engine.deleteSubtitles(gone.subtitles.values.flatten().map { it.path }) }
        write(_items.value.filter { it.uri != uri })
    }

    /** Every entry of one title — each torrent it was played from — with their subtitles. */
    fun dropTitle(key: String, engine: TorrentStream) = _items.value.filter { it.titleKey == key }.forEach { drop(it.uri, engine) }

    fun clear(engine: TorrentStream) {
        engine.deleteSubtitles(_items.value.flatMap { it.subtitles.values.flatten() }.map { it.path })
        write(emptyList())
    }
}

/* ----------------------------------------------------------------- saved */

data class Saved(
    val imdb: String,
    val kind: String,
    val title: String,
    val poster: String?,
    val year: String?,
    val rating: String?,
    val list: String,
    val at: Long,
) {
    fun asTitle() = Title(imdb = imdb, kind = kind, title = title, year = year, rating = rating, poster = poster)
}

/** An account's library title as a card. It carries no poster: Metahub's, by IMDb id. */
fun Seen.asTitle() = Title(imdb, kind, title, year = year, poster = "https://images.metahub.space/poster/medium/$imdb/img")

/**
 * My List wherever it shows: this device's list, then [accounts] — Stremio's and Nuvio's libraries, which are saved
 * lists too — each title once. A title saved on another device or in the Nuvio or Stremio app shows here as well.
 */
fun myList(saved: List<Saved>, accounts: List<Seen>, watched: Set<String> = emptySet()): List<Title> =
    (saved.filter { it.list == "later" }.map { it.asTitle() } + Kids.only(accounts.map { it.asTitle() }))
        // A film seen through is done with: it leaves the list (a series stays until it is).
        .filterNot { it.kind == "movie" && it.imdb in watched }
        .distinctBy { it.imdb }

/** What the viewer liked, wherever it shows. */
fun likedTitles(saved: List<Saved>): List<Title> = saved.filter { it.list == "favorite" }.map { it.asTitle() }

/** On My List: this device's, or a signed-in Stremio or Nuvio library — the tick on a title's page. */
fun inMyList(imdb: String, saved: List<Saved>, accounts: StremioLibrary): Boolean =
    saved.any { it.imdb == imdb && it.list == "later" } || accounts.seen.any { it.imdb == imdb }

/**
 * The Library's Watched shelf, newest first: films seen through, and series with an episode seen through — here or on
 * an account. A title only an account knows is named from its library when it is there; otherwise the card is its poster alone.
 */
fun watchedShelf(history: List<Item>, accounts: StremioLibrary): List<Title> {
    fun poster(id: String) = "https://images.metahub.space/poster/medium/$id/img"
    // Any of its files played to [WATCHED_AT]: a film's one, or one of a series' episodes.
    fun seenThrough(h: Item) = h.positions.any { (i, at) -> (h.durations[i] ?: 0.0).let { of -> of > 0 && at / of >= WATCHED_AT } }
    val here = latestPerTitle(history).filter { it.imdb != null && history.any { h -> h.imdb == it.imdb && seenThrough(h) } }
        .map { it.lastPlayed to Title(it.imdb!!, if (it.kind == "tv") "tv" else "movie", it.label.substringBefore(" · "), poster = it.poster ?: poster(it.imdb)) }
    val names = accounts.seen.associate { it.imdb to it.title }
    val films = accounts.films.map { id -> (accounts.finishedAt[id] ?: 0L) to Title(id, "movie", names[id].orEmpty(), poster = poster(id)) }
    val shows = accounts.episodes.filterValues { it.isNotEmpty() }.keys.map { id -> (accounts.finishedAt[id] ?: 0L) to Title(id, "tv", names[id].orEmpty(), poster = poster(id)) }
    return Kids.only((here + films + shows).sortedByDescending { it.first }.map { it.second }.distinctBy { it.imdb })
}

/** "later" — My List. */
object SavedStore {
    private const val KEY = "saved"
    private val _items = MutableStateFlow<List<Saved>>(emptyList())
    val items: StateFlow<List<Saved>> = _items

    fun load() {
        _items.value = runCatching {
            JSONArray(Kv.get(KEY) ?: "[]").objects().map {
                Saved(it.optString("imdb"), it.optString("kind", "movie"), it.optString("title"), it.str("poster"), it.str("year"), it.str("rating"), it.optString("list", "later"), it.optLong("at"))
            }.sortedByDescending { it.at }
        }.getOrDefault(emptyList())
    }

    fun has(imdb: String, list: String = "later") = _items.value.any { it.imdb == imdb && it.list == list }

    /** Off My List, wherever it is — this device's list and the accounts' libraries. A film seen through goes so. */
    fun dropFromMyList(title: Title) {
        if (inMyList(title.imdb, _items.value, syncedNow())) {
            if (has(title.imdb)) toggle(title) else { Stremio.setInLibrary(title, false); Nuvio.setInLibrary(title, false) }
        }
    }

    fun toggle(title: Title, list: String = "later") {
        val all = _items.value
        val without = all.filter { !(it.imdb == title.imdb && it.list == list) }
        // My List is also the Stremio and Nuvio libraries: a title only there is on the list, and the tick takes it off.
        val adding = without.size == all.size && !(list == "later" && syncedNow().seen.any { it.imdb == title.imdb })
        val next = if (adding) {
            listOf(Saved(title.imdb, title.kind, title.title, title.poster, title.year, title.rating, list, System.currentTimeMillis())) + without
        } else {
            without
        }
        _items.value = next
        // My List is the Stremio library, when an account is signed in.
        if (list == "later") { Stremio.setInLibrary(title, adding); Nuvio.setInLibrary(title, adding) }
        Kv.set(
            KEY,
            JSONArray(next.map {
                JSONObject().put("imdb", it.imdb).put("kind", it.kind).put("title", it.title).put("poster", it.poster)
                    .put("year", it.year).put("rating", it.rating).put("list", it.list).put("at", it.at)
            }).toString(),
        )
    }
}

/* ---------------------------------------------------------------- intros */

/** A stretch worth skipping: its button's words, and what IntroDB and TheIntroDB each call it. */
enum class Span(val label: String, val introDb: String, val theIntroDb: String) {
    RECAP("Skip recap", "recap", "recap"),
    INTRO("Skip intro", "intro", "intro"),
    CREDITS("Skip credits", "outro", "credits"),
}

/** Where an episode's opening titles, "previously on" or end credits sit, in seconds: from IntroDB, or marked on this phone before. */
data class Intro(val start: Double, val end: Double, val span: Span = Span.INTRO) {
    /** Inside it, with a moment's lead so the button is up as an intro starts — never over the last line before the credits. */
    fun covers(at: Double) = at >= start - (if (span == Span.CREDITS) 0 else 2) && at < end - 1

    /** Nothing after it: credits with no scene behind them, whose skip is the next episode. */
    fun toTheEnd(duration: Double) = duration > 0 && end > duration - 15
}

/** What there is a button for at [at]. Credits running to the end with nothing [next] have none: they are the end. */
fun skipAt(skips: List<Intro>, at: Double, duration: Double, next: Boolean): Intro? =
    skips.firstOrNull { it.covers(at) && (it.span != Span.CREDITS || (at > duration / 2 && (next || !it.toTheEnd(duration)))) }

/**
 * Files Media3 couldn't decode on this device, so they open in VLC from then on instead of
 * spending seconds failing in Media3 first. By name and size: the same whether it streams from
 * peers or TorBox, or arrives by another magnet. The device's, not a profile's — it is what this
 * device's decoders can do. The newest 300 are kept.
 */
object NeedsVlc {
    // -2: Media3 has since learnt Dolby Vision from a disc, so what the first list held is tried once more.
    private const val KEY = "needs-vlc-2"
    private const val MOST = 300

    private fun all(): List<String> = runCatching { Kv.global(KEY)?.let { JSONArray(it).let { a -> (0 until a.length()).map(a::getString) } } }.getOrNull().orEmpty()

    fun key(name: String, size: Long) = "$size:$name"

    fun has(name: String, size: Long) = key(name, size) in all()

    fun add(name: String, size: Long) {
        val k = key(name, size)
        val next = (listOf(k) + all().filter { it != k }).take(MOST)
        Kv.setGlobal(KEY, JSONArray(next).toString())
    }

    /** Switched back to Media3 by hand: it opens there next time too — and falls back again if it truly can't. */
    fun remove(name: String, size: Long) {
        val k = key(name, size)
        Kv.setGlobal(KEY, JSONArray(all().filter { it != k }).toString())
    }
}

/**
 * The Expo build's "intros" key: one window per show (imdb id, else its name).
 * ponytail: a cold open that varies in length lands a little early or late; per-episode
 * detection (audio fingerprinting) is the upgrade if that matters.
 */
object Intros {
    private const val KEY = "intros"

    private fun all(): JSONObject = runCatching { JSONObject(Kv.get(KEY) ?: "{}") }.getOrDefault(JSONObject())

    fun get(show: String): Intro? = all().optJSONObject(show)?.let { Intro(it.optDouble("start"), it.optDouble("end")) }

    fun set(show: String, intro: Intro) = Kv.set(KEY, all().put(show, JSONObject().put("start", intro.start).put("end", intro.end)).toString())
}

/**
 * Community-submitted intro windows by IMDb id, from IntroDB (introdb.app) and TheIntroDB
 * (theintrodb.org), neither needing a key. Each has what the other lacks: of 90 episodes tried
 * they timed 51 and 57, and 72 between them. TheIntroDB also has films, with no season asked for.
 */
object IntroDb {
    private const val BASE = "https://api.introdb.app"
    private const val THE_INTRO_DB = "https://api.theintrodb.org/v2/media"
    private val cache = HashMap<String, List<Intro>>()

    private suspend fun ask(url: String, parse: (String, Span) -> Intro?): List<Intro> =
        runCatching { Net.get(url, timeoutMs = 8000, quiet = true).let { json -> Span.entries.mapNotNull { parse(json, it) } } }.getOrDefault(emptyList())

    /** The recap, the intro and the credits, whichever are known, in the order they come. Both are asked at once: a recap is often the first thing on. */
    suspend fun skips(imdb: String, season: Int? = null, episode: Int? = null): List<Intro> {
        if (!imdb.startsWith("tt")) return emptyList()
        val key = "$imdb:$season:$episode"
        synchronized(cache) { cache[key]?.let { return it } }
        val at = if (season == null) "" else "&season=$season&episode=$episode"
        val found = coroutineScope {
            val first = async { if (season == null) emptyList() else ask("$BASE/segments?imdb_id=${enc(imdb)}$at", ::parseIntroDb) }
            val second = async { ask("$THE_INTRO_DB?imdb_id=${enc(imdb)}$at", ::parseTheIntroDb) }
            (first.await() + second.await()).distinctBy { it.span }.sortedBy { it.start }
        }
        if (found.isNotEmpty()) synchronized(cache) { cache[key] = found }
        return found
    }
}

/**
 * The first [span] of a TheIntroDB answer. A start of null is the very beginning, which credits can't be;
 * an end of null is the end of the file, which only credits can be.
 */
fun parseTheIntroDb(json: String, span: Span = Span.INTRO): Intro? {
    val seg = runCatching { JSONObject(json).optJSONArray(span.theIntroDb)?.optJSONObject(0) }.getOrNull() ?: return null
    if (seg.isNull(if (span == Span.CREDITS) "start_ms" else "end_ms")) return null
    val start = if (seg.isNull("start_ms")) 0.0 else seg.optDouble("start_ms") / 1000
    val end = if (seg.isNull("end_ms")) Double.POSITIVE_INFINITY else seg.optDouble("end_ms") / 1000
    return if (start >= 0 && end > start) Intro(start, end, span) else null
}

/** The [span] segment of a /segments answer, in seconds (start_sec, else start_ms). */
fun parseIntroDb(json: String, span: Span = Span.INTRO): Intro? {
    val seg = runCatching { JSONObject(json).optJSONObject(span.introDb) }.getOrNull() ?: return null
    fun seconds(name: String): Double? = when {
        seg.has("${name}_sec") && !seg.isNull("${name}_sec") -> seg.optDouble("${name}_sec")
        seg.has("${name}_ms") && !seg.isNull("${name}_ms") -> seg.optDouble("${name}_ms") / 1000
        else -> null
    }?.takeIf { it.isFinite() }
    val start = seconds("start") ?: return null
    val end = seconds("end") ?: return null
    return if (start >= 0 && end > start) Intro(start, end, span) else null
}

/* -------------------------------------------------------------- searches */

object Searches {
    private const val KEY = "searches"
    private const val MAX = 8

    fun load(): List<String> = runCatching {
        JSONArray(Kv.get(KEY) ?: "[]").let { a -> (0 until a.length()).map { a.optString(it) }.filter { it.isNotBlank() } }
    }.getOrDefault(emptyList()).take(MAX)

    fun remember(query: String): List<String> {
        val q = query.trim()
        if (q.isEmpty()) return load()
        val next = (listOf(q) + load().filter { !it.equals(q, ignoreCase = true) }).take(MAX)
        Kv.set(KEY, JSONArray(next).toString())
        return next
    }

    fun clear(): List<String> {
        Kv.set(KEY, null)
        return emptyList()
    }
}

/**
 * A deadline this far gone or further is none to our libtorrent: what is past it says which blocks of the piece to
 * fetch before anything else (want_first, see libtorrent/build.sh). See [firstBlocks].
 */
private const val FIRST_BLOCKS = -1_000_000_000

/** Said as a deadline: our libtorrent (forget_piece, see libtorrent/build.sh) no longer has the piece, and stays connected. */
internal const val FORGET_PIECE = -2_000_000_000

/**
 * The pieces holding [bytes] of a torrent from its byte [at], each with the deadline that tells our libtorrent to
 * start on just those blocks. A piece is otherwise fetched from its first block on. In a season pack of 16MB pieces
 * an episode began near the end of one, and its index was the last 38KB of another: 22s to the first picture, all but
 * a second or two of it spent on bytes the player had no use for yet.
 */
internal fun firstBlocks(at: Long, bytes: Long, pieceLen: Long): List<Pair<Int, Int>> {
    if (bytes <= 0 || pieceLen <= 0) return emptyList()
    val block = minOf(16_384L, pieceLen)
    return (at / pieceLen..(at + bytes - 1) / pieceLen).map { piece ->
        val from = (maxOf(at, piece * pieceLen) - piece * pieceLen) / block
        val to = (minOf(at + bytes, (piece + 1) * pieceLen) - 1 - piece * pieceLen) / block
        piece.toInt() to (FIRST_BLOCKS - (from * 8192 + minOf(to - from + 1, 8191L))).toInt()
    }
}
