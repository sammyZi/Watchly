package com.torrentviewer.core

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import org.json.JSONArray
import org.json.JSONObject
import java.io.File

/** One source in a repository: a script that finds streams. [id] is its own across every repository. */
data class Plugin(val id: String, val name: String, val about: String, val version: String, val link: String, val types: List<String>)

/** A Nuvio plugin repository, added by its manifest link. Watchly ships none. */
data class PluginRepo(val url: String, val manifest: String, val name: String, val version: String, val plugins: List<Plugin>) {
    val host: String get() = runCatching { java.net.URI(url).host }.getOrNull() ?: "?"
}

/** "host/x", "https://host/x/manifest.json?k=1" → the manifest's own link; null for any other scheme. */
fun pluginManifest(raw: String): String? {
    val s = raw.trim().substringBefore('#').let { if ("://" in it) it else "https://$it" }
    val query = s.substringAfter('?', "").let { if (it.isEmpty()) "" else "?$it" }
    val base = addonBase(s.substringBefore('?')) ?: return null
    return "$base/manifest.json$query"
}

/** A manifest as a repository; null when it isn't one. Plugins that rule Android out, or are switched off in it, are left out. */
internal fun toPluginRepo(url: String, manifest: String): PluginRepo? {
    val m = runCatching { JSONObject(manifest) }.getOrNull() ?: return null
    val name = m.str("name") ?: return null
    val base = url.substringBefore('?').removeSuffix("/manifest.json")
    val plugins = m.optJSONArray("scrapers")?.objects().orEmpty().mapNotNull { p ->
        val id = p.str("id") ?: return@mapNotNull null
        val file = p.str("filename") ?: return@mapNotNull null
        val on = p.strings("supportedPlatforms").map(String::lowercase)
        if (!p.optBoolean("enabled", true) || (on.isNotEmpty() && "android" !in on) || p.strings("disabledPlatforms").any { it.equals("android", ignoreCase = true) }) return@mapNotNull null
        val link = if (rx("^https?://", RegexOption.IGNORE_CASE).containsMatchIn(file)) file else "$base/${file.trimStart('/')}"
        Plugin("$url|$id", p.str("name") ?: id, p.str("description").orEmpty(), p.str("version").orEmpty(), link, p.strings("supportedTypes").ifEmpty { listOf("movie", "tv") }.map(String::lowercase))
    }
    return if (plugins.isEmpty()) null else PluginRepo(url, manifest, name, m.str("version").orEmpty(), plugins)
}

/** What a plugin answers, put as an addon's streams are, for [toStreamHits] to read: one parser for both. */
internal fun pluginStreams(answer: JSONArray): JSONArray = JSONArray(
    answer.objects().mapNotNull { r ->
        // Some give { url: { url: … } }.
        val url = r.optJSONObject("url")?.str("url") ?: r.str("url")
        val hash = r.str("infoHash") ?: url?.let(::magnetHash)
        // Nor is the player to ask the home network for a plugin.
        if (hash == null && (url == null || isHomeLink(url))) return@mapNotNull null
        val headers = r.optJSONObject("headers")?.let { h -> h.keys().asSequence().filter { !it.equals("Range", ignoreCase = true) && h.str(it) != null }.associateWith { h.getString(it) } }.orEmpty()
        val title = (r.str("title") ?: r.str("name") ?: "Stream").replace('\n', ' ')
        JSONObject()
            .put("name", listOfNotNull(r.str("name"), r.str("quality")).joinToString(" "))
            .put("title", "$title\n" + listOfNotNull(r.optInt("seeders").takeIf { it > 0 }?.let { "\uD83D\uDC64 $it" }, r.str("size")?.let { "\uD83D\uDCBE $it" }).joinToString(" "))
            .putOpt("infoHash", hash).putOpt("url", url).put("sources", JSONArray(trackersOf(url.orEmpty()).map { "tracker:$it" }))
            .apply { if (headers.isNotEmpty()) put("behaviorHints", JSONObject().put("proxyHeaders", JSONObject().put("request", JSONObject(headers)))) }
    },
)

/**
 * The viewer's plugin repositories, in their order, and which of their plugins are on. Their scripts are kept as files
 * and run by [PluginRuntime]; streams they find join the addons' own. On this device only.
 */
object Plugins {
    private const val KEY = "plugins"
    /** Scripts go stale with the sites they read: fetched again this often, as Nuvio does. */
    private const val STALE_MS = 6 * 60 * 60 * 1000L
    /** Longer than an addon has: a plugin asks several pages in turn. */
    private const val RUN_MS = 45_000L

    private val _list = MutableStateFlow<List<PluginRepo>>(emptyList())
    val list: StateFlow<List<PluginRepo>> = _list
    private val _off = MutableStateFlow<Set<String>>(emptySet())
    /** The ids of those switched off. */
    val off: StateFlow<Set<String>> = _off
    val any get() = _list.value.any { r -> r.plugins.any { it.id !in _off.value } }

    private lateinit var dir: File
    private var fetchedAt = 0L

    fun load(dir: File) {
        this.dir = dir
        val o = runCatching { JSONObject(Kv.global(KEY) ?: "{}") }.getOrDefault(JSONObject())
        _off.value = o.strings("off").toSet()
        fetchedAt = o.optLong("at")
        _list.value = o.optJSONArray("repos")?.objects().orEmpty().mapNotNull { r -> toPluginRepo(r.optString("url"), r.optString("manifest")) }
    }

    @Synchronized
    private fun save(list: List<PluginRepo> = _list.value, off: Set<String> = _off.value) {
        _list.value = list
        _off.value = off
        Kv.setGlobal(KEY, JSONObject().put("at", fetchedAt).put("off", JSONArray(off.toList())).put("repos", JSONArray(list.map { JSONObject().put("url", it.url).put("manifest", it.manifest) })).toString())
    }

    private fun file(p: Plugin) = File(dir, java.security.MessageDigest.getInstance("SHA-256").digest(p.id.toByteArray()).joinToString("") { "%02x".format(it) } + ".js")

    /** Fetches a repository and its scripts and keeps it; one already here is brought up to date in place. Throws with a message to show. */
    suspend fun add(raw: String): PluginRepo {
        val url = pluginManifest(raw)
        require(url != null) { "That isn't a repository link" }
        val host = java.net.URI(url).host
        val body = try {
            Net.get(url, quiet = true)
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            throw IllegalArgumentException(if (e is HttpException) (if (e.code == 404) "No repository at that link — check it" else "$host answered ${e.code}") else "Couldn't reach $host")
        }
        val repo = toPluginRepo(url, body) ?: throw IllegalArgumentException("Not a plugin repository")
        dir.mkdirs()
        val got = coroutineScope {
            repo.plugins.map { p ->
                async { runCatching { Net.get(p.link, quiet = true) }.onSuccess { code -> File(dir, file(p).name + ".new").let { it.writeText(code); it.renameTo(file(p)) } }.isSuccess }
            }.awaitAll()
        }
        require(got.any { it } || repo.plugins.any { file(it).exists() }) { "Couldn't fetch that repository's plugins" }
        val gone = _list.value.find { it.url == url }?.plugins.orEmpty().filter { old -> repo.plugins.none { it.id == old.id } }
        gone.forEach { file(it).delete() }
        val now = _list.value
        save(if (now.any { it.url == url }) now.map { if (it.url == url) repo else it } else now + repo)
        return repo
    }

    /** Every repository again; one that can't be reached stays as it was. How many answered. */
    suspend fun refresh(): Int {
        val answered = _list.value.count { r ->
            try { add(r.url); true } catch (e: CancellationException) { throw e } catch (_: Exception) { false }
        }
        if (answered > 0) { fetchedAt = System.currentTimeMillis(); save() }
        return answered
    }

    suspend fun refreshIfStale() {
        if (_list.value.isNotEmpty() && System.currentTimeMillis() - fetchedAt > STALE_MS) refresh()
    }

    fun remove(url: String) {
        val r = _list.value.find { it.url == url } ?: return
        r.plugins.forEach { file(it).delete() }
        save(_list.value - r, _off.value - r.plugins.map { it.id }.toSet())
    }

    fun toggle(id: String) = save(off = if (id in _off.value) _off.value - id else _off.value + id)

    /** What to ask for a film ("tt0133093") or an episode ("tt0944947:1:2"): each plugin that is on and finds that kind. */
    fun sources(id: String): List<Source> {
        val (imdb, ep) = videoId(id) ?: return emptyList()
        val series = ep != null
        return _list.value.flatMap { r -> r.plugins.map { r.url to it } }.filter { (_, p) -> p.id !in _off.value && p.types.any { if (series) it in SERIES else it == "movie" } }.map { (repo, p) ->
            Source(p.name, RUN_MS) {
                // Plugins know titles by TMDB's number.
                val tmdb = Tmdb.idOf(imdb, if (series) "tv" else "movie") ?: error("no TMDB id")
                toStreamHits(pluginStreams(PluginRuntime.streams(p.name, file(p).readText(), tmdb, series, ep)), if (series) "tv" else "movie", p.name, repo)
            }
        }
    }

    private val SERIES = setOf("tv", "series", "show", "other")
}
