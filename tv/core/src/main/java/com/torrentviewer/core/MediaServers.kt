package com.torrentviewer.core

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import org.json.JSONArray
import org.json.JSONObject
import java.util.concurrent.ConcurrentHashMap

enum class ServerKind(val label: String, val domain: String) {
    JELLYFIN("Jellyfin", "jellyfin.org"), EMBY("Emby", "emby.media"), PLEX("Plex", "plex.tv")
}

/** A film or series library on a server: a row on Home, its newest first. */
data class ServerLibrary(val id: String, val name: String, val series: Boolean)

/**
 * The viewer's own Jellyfin, Emby or Plex. [urls] are the addresses it answers at, home first: Plex lists several,
 * the others have the one typed. What is played is kept under the first of them and without the [token], which only
 * [MediaServers.signed] adds: History goes into backups.
 */
data class MediaServer(
    val kind: ServerKind,
    val id: String,
    val name: String,
    val urls: List<String>,
    val user: String,
    val userId: String,
    val token: String,
    val libraries: List<ServerLibrary>,
    val on: Boolean = true,
) {
    val url get() = urls.first()

    fun shelfKey(l: ServerLibrary) = ADDON_SHELF + "server|$id|${l.id}".hashCode().toUInt().toString(36)

    fun toJson(): JSONObject = JSONObject()
        .put("kind", kind.name).put("id", id).put("name", name).put("urls", JSONArray(urls)).put("user", user)
        .put("userId", userId).put("token", token).put("on", on)
        .put("libraries", JSONArray(libraries.map { JSONObject().put("id", it.id).put("name", it.name).put("series", it.series) }))

    companion object {
        fun from(o: JSONObject) = MediaServer(
            ServerKind.valueOf(o.getString("kind")), o.getString("id"), o.getString("name"),
            o.strings("urls").also { require(it.isNotEmpty()) }, o.optString("user"), o.optString("userId"), o.getString("token"),
            o.optJSONArray("libraries")?.objects().orEmpty().map { ServerLibrary(it.getString("id"), it.getString("name"), it.optBoolean("series")) },
            o.optBoolean("on", true),
        )
    }
}

/** "192.168.1.5:8096/web/index.html" → the addresses to try: as typed, or https then http when it didn't say. */
fun serverAddresses(raw: String): List<String> {
    val s = raw.trim()
    if (s.isEmpty()) return emptyList()
    return (if ("://" in s) listOf(s) else listOf("https://$s", "http://$s"))
        .map { it.substringBefore('#').substringBefore('?').trimEnd('/').removeSuffix("/index.html").removeSuffix("/web").trimEnd('/') }
        .filter { u -> rx("^https?://", RegexOption.IGNORE_CASE).containsMatchIn(u) && runCatching { java.net.URI(u) }.getOrNull()?.let { it.host != null && it.userInfo == null } == true }
}

/** Is this the title asked for? By its IMDb id; one the server has none for, by its exact name, or its folder's "Name (2012)", and year. */
internal fun isTitle(imdbHere: String?, nameHere: String?, yearHere: Int, imdb: String, title: Title): Boolean =
    if (imdbHere != null) imdbHere == imdb
    else nameHere?.removeSuffix(" ($yearHere)").equals(title.title, ignoreCase = true) && yearHere > 0 && yearHere.toString() == title.year?.take(4)

private fun jellyImdb(o: JSONObject): String? = o.optJSONObject("ProviderIds")?.let { p ->
    p.keys().asSequence().firstOrNull { it.equals("imdb", ignoreCase = true) }?.let(p::str)
}

/** "imdb://tt0133093", or the older agents' "com.plexapp.agents.imdb://tt0133093?lang=en". */
internal fun plexImdb(o: JSONObject): String? =
    (o.optJSONArray("Guid")?.objects().orEmpty().mapNotNull { it.str("id") } + listOfNotNull(o.str("guid")))
        .firstNotNullOfOrNull { rx("""imdb://(tt\d+)""").find(it)?.groupValues?.get(1) }

private fun fileName(path: String?) = path?.split('/', '\\')?.last()?.takeIf { it.isNotBlank() }

/** By width too: a wide film's 1080p is 800 lines high. */
internal fun qualityOf(width: Int, height: Int): String? = when {
    width >= 3200 || height >= 1600 -> "4K"
    width >= 1800 || height >= 1000 -> "1080p"
    width >= 1200 || height >= 700 -> "720p"
    else -> null
}

private fun serverHit(s: MediaServer, link: String, name: String, size: Long, quality: String?, kind: String, imdb: String) =
    Hit(id = link, name = name, uri = link, seeders = 0, leechers = 0, size = size, quality = quality ?: quality(name), kind = kind, scope = scopeOf(name), imdb = imdb, perFileSize = true, addon = s.name, own = true)

/** A Jellyfin or Emby film or episode as its files: one to each version the server keeps. */
internal fun jellyHits(s: MediaServer, item: JSONObject, kind: String, imdb: String): List<Hit> =
    item.optJSONArray("MediaSources")?.objects().orEmpty().mapNotNull { m ->
        val source = m.str("Id") ?: return@mapNotNull null
        val video = m.optJSONArray("MediaStreams")?.objects().orEmpty().firstOrNull { it.optString("Type") == "Video" }
        serverHit(
            s, "${s.url}/Videos/${enc(item.getString("Id"))}/stream?static=true&mediaSourceId=${enc(source)}",
            fileName(m.str("Path")) ?: m.str("Name") ?: item.optString("Name"), m.optLong("Size"),
            video?.let { qualityOf(it.optInt("Width"), it.optInt("Height")) }, kind, imdb,
        )
    }

/** The same for Plex. A film cut in two files is left out: it would play half. */
internal fun plexHits(s: MediaServer, item: JSONObject, kind: String, imdb: String): List<Hit> =
    item.optJSONArray("Media")?.objects().orEmpty().mapNotNull { m ->
        val part = m.optJSONArray("Part")?.objects().orEmpty().singleOrNull() ?: return@mapNotNull null
        val key = part.str("key")?.takeIf { it.startsWith("/") } ?: return@mapNotNull null
        serverHit(s, s.url + key, fileName(part.str("file")) ?: item.optString("title"), part.optLong("size"), qualityOf(m.optInt("width"), m.optInt("height")), kind, imdb)
    }

/** Signed in to on Plex's own page: [page] to open, then [MediaServers.awaitPlex]. */
data class PlexPin(val id: Long, val page: String, val expires: Long)

/**
 * The viewer's own media servers: what they hold plays from them, among a title's other sources, and each
 * library is a row on Home. Kept encrypted, on this device only.
 */
object MediaServers {
    private const val KEY = "media-servers"
    private const val DEVICE = "media-server-device"
    private const val PLEX_TV = "https://plex.tv/api/v2"
    /** An address is asked again after this long: the phone leaves home, and Plex is reached another way. */
    private const val REACH_MS = 60_000L
    private const val PROBE_MS = 5_000
    private const val SHELF_SIZE = 60

    private val _list = MutableStateFlow<List<MediaServer>>(emptyList())
    val list: StateFlow<List<MediaServer>> = _list
    val any get() = _list.value.any { it.on }

    private val reached = ConcurrentHashMap<String, Pair<Long, String>>()

    fun load() {
        _list.value = runCatching { JSONArray(Secrets.get(KEY) ?: "[]").objects().mapNotNull { runCatching { MediaServer.from(it) }.getOrNull() } }.getOrDefault(emptyList())
    }

    @Synchronized
    private fun change(edit: (List<MediaServer>) -> List<MediaServer>) {
        _list.value = edit(_list.value)
        Secrets.put(KEY, _list.value.takeIf { it.isNotEmpty() }?.let { l -> JSONArray(l.map(MediaServer::toJson)).toString() })
    }

    private fun keep(s: MediaServer) {
        reached.remove(s.id)
        change { l -> if (l.any { it.id == s.id }) l.map { if (it.id == s.id) s else it } else l + s }
    }

    fun toggle(id: String) = change { l -> l.map { if (it.id == id) it.copy(on = !it.on) else it } }

    fun remove(id: String) = change { l -> l.filterNot { it.id == id } }

    /** What the servers know this device by: a random one, made once. */
    private val device: String by lazy { Kv.global(DEVICE) ?: java.util.UUID.randomUUID().toString().also { Kv.setGlobal(DEVICE, it) } }

    /* ---------------------------------------------------------- requests */

    private fun jellyHeaders(kind: ServerKind, token: String?) = mapOf(
        (if (kind == ServerKind.EMBY) "X-Emby-Authorization" else "Authorization") to
            "MediaBrowser Client=\"Watchly\", Device=\"Android\", DeviceId=\"$device\", Version=\"2\"" + token?.let { ", Token=\"$it\"" }.orEmpty(),
    )

    private fun plexHeaders(token: String?) = mapOf(
        "Accept" to "application/json", "X-Plex-Product" to "Watchly", "X-Plex-Version" to "2",
        "X-Plex-Client-Identifier" to device, "X-Plex-Platform" to "Android", "X-Plex-Device" to "Android",
    ) + token?.let { mapOf("X-Plex-Token" to it) }.orEmpty()

    private suspend fun ask(s: MediaServer, path: String): JSONObject = JSONObject(
        Net.get(reach(s) + path, quiet = true, headers = if (s.kind == ServerKind.PLEX) plexHeaders(s.token) else jellyHeaders(s.kind, s.token)),
    ).let { if (s.kind == ServerKind.PLEX) it.getJSONObject("MediaContainer") else it }

    /**
     * The address [s] answers at now. Plex's are asked without the token who they are first: away from home the
     * same 192.168 address can be somebody else's machine.
     */
    private suspend fun reach(s: MediaServer): String {
        if (s.kind != ServerKind.PLEX) return s.url
        reached[s.id]?.let { (at, url) -> if (System.currentTimeMillis() - at < REACH_MS) return url }
        val url = firstThatIs(s.id, s.urls) ?: throw java.io.IOException("${s.name} can't be reached")
        reached[s.id] = System.currentTimeMillis() to url
        return url
    }

    /** The first of [urls], in their order, that is the Plex server [id]. All asked at once. */
    private suspend fun firstThatIs(id: String, urls: List<String>): String? = coroutineScope {
        val asked = urls.map { u ->
            async {
                runCatching { JSONObject(Net.get("$u/identity", PROBE_MS, quiet = true, headers = plexHeaders(null))).getJSONObject("MediaContainer").str("machineIdentifier") == id }.getOrDefault(false)
            }
        }
        urls.indices.firstOrNull { asked[it].await() }?.let(urls::get).also { asked.forEach { it.cancel() } }
    }

    /** [link] as the player opens it: a server's own gets the address that answers now, and its token. Any other is left be. */
    suspend fun signed(link: String): String {
        val s = _list.value.find { link.startsWith(it.url + "/") } ?: return link
        val base = runCatching { reach(s) }.getOrElse { return link }
        return base + signedPath(s, link.removePrefix(s.url))
    }

    internal fun signedPath(s: MediaServer, path: String): String {
        val name = when (s.kind) { ServerKind.PLEX -> "X-Plex-Token"; ServerKind.JELLYFIN -> "ApiKey"; ServerKind.EMBY -> "api_key" }
        return "$path${if ('?' in path) '&' else '?'}$name=${enc(s.token)}"
    }

    /* ----------------------------------------------------------- sign in */

    /** Jellyfin or Emby, whichever answers at [address]. Throws with a message to show. */
    suspend fun signIn(address: String, user: String, password: String): MediaServer {
        val urls = serverAddresses(address)
        require(urls.isNotEmpty()) { "Enter your server's address" }
        require(user.isNotBlank()) { "Enter your username" }
        val (url, info) = urls.firstNotNullOfOrNull { u ->
            try {
                JSONObject(Net.get("$u/System/Info/Public", quiet = true)).takeIf { it.str("Id") != null }?.let { u to it }
            } catch (e: CancellationException) {
                throw e
            } catch (_: Exception) {
                null
            }
        } ?: throw IllegalArgumentException("No Jellyfin or Emby server answered there")
        val kind = if (info.optString("ProductName").contains("Jellyfin", ignoreCase = true)) ServerKind.JELLYFIN else ServerKind.EMBY
        val got = try {
            JSONObject(Net.postJson("$url/Users/AuthenticateByName", JSONObject().put("Username", user.trim()).put("Pw", password).toString(), quiet = true, headers = jellyHeaders(kind, null)))
        } catch (e: HttpException) {
            throw IllegalArgumentException(if (e.code == 401 || e.code == 403) "Wrong username or password" else "The server answered ${e.code}")
        } catch (e: java.io.IOException) {
            throw IllegalArgumentException("Couldn't reach the server")
        }
        val who = got.getJSONObject("User")
        val s = MediaServer(kind, info.getString("Id"), info.str("ServerName") ?: kind.label, listOf(url), who.optString("Name"), who.getString("Id"), got.getString("AccessToken"), emptyList())
        return s.copy(libraries = libraries(s)).also(::keep)
    }

    suspend fun startPlex(): PlexPin {
        val o = JSONObject(Net.postJson("$PLEX_TV/pins?strong=true", "", headers = plexHeaders(null)))
        val page = "https://app.plex.tv/auth#?clientID=${enc(device)}&code=${enc(o.getString("code"))}&context%5Bdevice%5D%5Bproduct%5D=Watchly"
        return PlexPin(o.getLong("id"), page, System.currentTimeMillis() + o.optLong("expiresIn", 900) * 1000)
    }

    /** Waits for the viewer to allow it on Plex's page, then adds every server of theirs that answers. Throws with a message to show. */
    suspend fun awaitPlex(pin: PlexPin): List<MediaServer> {
        var account: String? = null
        while (account == null) {
            require(System.currentTimeMillis() < pin.expires) { "That took too long — try again" }
            delay(2_000)
            // One missed answer is no refusal: the phone is on Plex's page meanwhile, and changes networks.
            account = try {
                JSONObject(Net.get("$PLEX_TV/pins/${pin.id}", quiet = true, headers = plexHeaders(null))).str("authToken")
            } catch (_: java.io.IOException) {
                null
            }
        }
        val user = runCatching { JSONObject(Net.get("$PLEX_TV/user", quiet = true, headers = plexHeaders(account))) }.getOrNull()
        val found = parsePlexServers(Net.get("https://clients.plex.tv/api/v2/resources?includeHttps=1&includeRelay=1", headers = plexHeaders(account)), user?.str("username") ?: user?.str("title").orEmpty())
        require(found.isNotEmpty()) { "That Plex account has no servers" }
        val added = coroutineScope { found.map { s -> async { runCatching { s.copy(libraries = libraries(s)) }.getOrNull() } }.awaitAll() }.filterNotNull()
        require(added.isNotEmpty()) { "Your Plex server isn't answering — is it on?" }
        added.forEach(::keep)
        return added
    }

    /* ----------------------------------------------------------- library */

    private suspend fun libraries(s: MediaServer): List<ServerLibrary> = when (s.kind) {
        ServerKind.PLEX -> ask(s, "/library/sections").optJSONArray("Directory")?.objects().orEmpty().mapNotNull { d ->
            val type = d.optString("type").takeIf { it == "movie" || it == "show" } ?: return@mapNotNull null
            ServerLibrary(d.getString("key"), d.optString("title"), type == "show")
        }
        else -> ask(s, if (s.kind == ServerKind.EMBY) "/Users/${enc(s.userId)}/Views" else "/UserViews?userId=${enc(s.userId)}")
            .optJSONArray("Items")?.objects().orEmpty().mapNotNull { v ->
                val type = v.optString("CollectionType").takeIf { it == "movies" || it == "tvshows" } ?: return@mapNotNull null
                ServerLibrary(v.getString("Id"), v.optString("Name"), type == "tvshows")
            }
    }

    private suspend fun jellyItems(s: MediaServer, query: String): List<JSONObject> =
        ask(s, if (s.kind == ServerKind.EMBY) "/Users/${enc(s.userId)}/Items?$query" else "/Items?userId=${enc(s.userId)}&$query").optJSONArray("Items")?.objects().orEmpty()

    /** Home rows, as [Addons.shelves] gives them. */
    fun shelves(): List<Triple<String, String, String>> = _list.value.filter { it.on }.flatMap { s ->
        s.libraries.map { l -> Triple("${l.name} · ${s.name}", if (l.series) "tv" else "movie", s.shelfKey(l)) }
    }

    fun shelf(key: String): Pair<MediaServer, ServerLibrary>? =
        _list.value.firstNotNullOfOrNull { s -> s.libraries.find { s.shelfKey(it) == key }?.let { s to it } }

    /** A library's newest. Those with no IMDb id are left out: there is no page to open for them. */
    suspend fun newest(s: MediaServer, l: ServerLibrary): List<Title> {
        val kind = if (l.series) "tv" else "movie"
        fun title(imdb: String?, name: String?, year: Int) =
            if (imdb == null || name == null) null else Title(imdb, kind, name, year = year.takeIf { it > 0 }?.toString(), poster = "https://images.metahub.space/poster/medium/$imdb/img")
        return if (s.kind == ServerKind.PLEX) {
            ask(s, "/library/sections/${enc(l.id)}/all?type=${if (l.series) 2 else 1}&includeGuids=1&sort=addedAt:desc&X-Plex-Container-Start=0&X-Plex-Container-Size=$SHELF_SIZE")
                .optJSONArray("Metadata")?.objects().orEmpty().mapNotNull { title(plexImdb(it), it.str("title"), it.optInt("year")) }
        } else {
            jellyItems(s, "ParentId=${enc(l.id)}&Recursive=true&IncludeItemTypes=${if (l.series) "Series" else "Movie"}&SortBy=DateCreated&SortOrder=Descending&Fields=ProviderIds,ProductionYear&Limit=$SHELF_SIZE")
                .mapNotNull { title(jellyImdb(it), it.str("Name"), it.optInt("ProductionYear")) }
        }.distinctBy { it.imdb }
    }

    /** Where to look for a film ("tt0133093") or an episode ("tt0944947:1:2"): each server that is on. */
    fun sources(id: String): List<Source> {
        val (imdb, ep) = videoId(id) ?: return emptyList()
        return _list.value.filter { it.on }.map { s -> Source(s.name) { find(s, imdb, ep) } }
    }

    private suspend fun find(s: MediaServer, imdb: String, ep: Ep?): List<Hit> {
        val kind = if (ep != null) "tv" else "movie"
        val title = Meta.title(imdb, kind) ?: return emptyList()
        return if (s.kind == ServerKind.PLEX) {
            val found = s.libraries.filter { it.series == (ep != null) }.flatMap { l ->
                ask(s, "/library/sections/${enc(l.id)}/all?type=${if (ep != null) 2 else 1}&includeGuids=1&title=${enc(title.title)}")
                    .optJSONArray("Metadata")?.objects().orEmpty().filter { isTitle(plexImdb(it), it.str("title"), it.optInt("year"), imdb, title) }
            }
            val items = if (ep == null) found else found.flatMap { show ->
                ask(s, "/library/metadata/${enc(show.getString("ratingKey"))}/allLeaves").optJSONArray("Metadata")?.objects().orEmpty()
                    .filter { it.optInt("parentIndex", -1) == ep.season && it.optInt("index", -1) == ep.episode }
            }
            items.flatMap { plexHits(s, it, kind, imdb) }
        } else {
            // Emby finds by the id itself; Jellyfin only by name.
            suspend fun by(query: String) = jellyItems(s, "$query&Recursive=true&IncludeItemTypes=${if (ep != null) "Series" else "Movie"}&Fields=ProviderIds,ProductionYear,MediaSources&Limit=50")
                .filter { isTitle(jellyImdb(it), it.str("Name"), it.optInt("ProductionYear"), imdb, title) }
            val found = (if (s.kind == ServerKind.EMBY) by("AnyProviderIdEquals=imdb.$imdb") else emptyList())
                .ifEmpty { by("SearchTerm=${enc(title.title)}") }
            val listed = if (ep == null) found else found.flatMap { show ->
                ask(s, "/Shows/${enc(show.getString("Id"))}/Episodes?userId=${enc(s.userId)}&season=${ep.season}&Fields=MediaSources").optJSONArray("Items")?.objects().orEmpty()
                    .filter { e ->
                        val first = e.optInt("IndexNumber", -1)
                        // One file can hold two episodes: "S01E01-E02".
                        e.optInt("ParentIndexNumber", -1) == ep.season && ep.episode in first..maxOf(first, e.optInt("IndexNumberEnd", first))
                    }
            }
            // In a list Emby gives one version of each; asked for by itself, an item has them all.
            val items = if (s.kind == ServerKind.EMBY) listed.map { ask(s, "/Users/${enc(s.userId)}/Items/${enc(it.getString("Id"))}") } else listed
            items.flatMap { jellyHits(s, it, kind, imdb) }
        }
    }
}

/** plex.tv's list of what an account can use: the servers, home addresses first and Plex's slow relay last. */
internal fun parsePlexServers(json: String, user: String): List<MediaServer> = JSONArray(json).objects().mapNotNull { r ->
    if ("server" !in r.optString("provides").split(',')) return@mapNotNull null
    val id = r.str("clientIdentifier") ?: return@mapNotNull null
    val token = r.str("accessToken") ?: return@mapNotNull null
    val urls = r.optJSONArray("connections")?.objects().orEmpty()
        .sortedBy { if (it.optBoolean("relay")) 2 else if (it.optBoolean("local")) 0 else 1 }
        .flatMap { c ->
            val local = c.optBoolean("local") && !c.optBoolean("relay")
            // Many routers won't look up *.plex.direct for a home address, so the plain one is tried too. Never outside home: it isn't encrypted.
            val plain = c.str("address")?.takeIf { local && c.optInt("port") > 0 }?.let { "http://${if (':' in it) "[$it]" else it}:${c.optInt("port")}" }
            listOfNotNull(c.str("uri")?.trimEnd('/')?.takeIf { local || it.startsWith("https://") }, plain)
        }.distinct()
    if (urls.isEmpty()) null else MediaServer(ServerKind.PLEX, id, r.str("name") ?: "Plex", urls, user, "", token, emptyList())
}
