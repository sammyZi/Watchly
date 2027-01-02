package com.torrentviewer.core

import android.util.Log
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

enum class Phase { IDLE, INSPECTING, PLAYING }

/**
 * A TorBox stream whose picture hasn't moved in this long goes to Watchly's own engine. No error
 * comes for it: a video the device can't decode left VLC silent, the film never starting. 45 s, not
 * 20: VLC reads an MKV's index at the end, then buffers seconds of a large remux over HTTPS first,
 * which outlasted 20 s on the TV while peers (whose start and end are fetched before the timer) played.
 * Calibration knob: shorter gives up on slow-starting streams, longer leaves a dead one on screen.
 */
const val TORBOX_STALL_MS = 45_000L

/** What the viewer is told then: the swarm may stall the same way if the video is the trouble. */
const val TORBOX_STALL_NOTE = "TorBox didn't start — trying peers. If this won't play either, this release's video may not suit this device: try another."

/** "136 min" → 8160 s: the only duration a never-played torrent has, and bitrate needs one. */
fun runtimeSeconds(runtime: String?): Double =
    rx("(\\d+)\\s*min", RegexOption.IGNORE_CASE).find(runtime.orEmpty())?.groupValues?.get(1)?.toDouble()?.times(60) ?: 0.0

/** A path to a video on disk — a finished download — rather than a magnet, URL or .torrent. */
fun isLocalVideo(uri: String) =
    (uri.startsWith("/") || uri.startsWith("file://")) && uri.substringAfterLast('.', "").lowercase() in setOf("mkv", "mp4", "avi", "mov", "m4v", "webm", "ts", "wmv", "flv", "mpg", "mpeg")

/** How long a page's choice of release must hold before it is warmed, or let go: see [Watch.warm]. */
private const val WARM_SETTLE_MS = 400L

/**
 * How long what a page made ready is kept once the page has closed. Let go at once, a film's page left and opened
 * again before Play started from no peers. The next page's choice takes its place sooner. Calibration knob.
 */
private const val WARM_KEEP_MS = 30_000L

/** The film's start fetched for a page stayed on: the first pieces after the header were what a warmed start waited for next. */
private const val WARM_STAYED_BYTES = 24L * 1024 * 1024

/**
 * How much of a film's start [TorrentStream.warm] fetches, its index besides; 0 for neither. On mobile data ([metered])
 * nothing for a page just opened, only for one [stayed] on, and less; nothing at all where it is not to be [spent].
 */
internal fun warmHead(metered: Boolean, stayed: Boolean, spent: Boolean): Long = when {
    !metered -> if (stayed) WARM_STAYED_BYTES else PREFETCH_HEAD_BYTES
    stayed && spent -> PREFETCH_HEAD_BYTES
    else -> 0
}

private fun bitrateOf(bytes: Long, seconds: Double) = if (bytes > 0 && seconds > 0) bytes / seconds else 0.0

/**
 * One stream at a time: resolve a torrent's files, pick the one meant, play it.
 * The player mounts as soon as `play` starts; the engine announces `ready` later.
 */
class Watch(val engine: TorrentStream) {
    var phase by mutableStateOf(Phase.IDLE)
        private set
    var item by mutableStateOf<Item?>(null)
        private set
    var meta by mutableStateOf<TorrentMeta?>(null)
        private set
    var playingIndex by mutableIntStateOf(0)
        private set
    /** What is playing, for the player's title, logo, synopsis and episode stills. */
    var title by mutableStateOf<Title?>(null)
        private set
    /** Bumped on every play, so the player resets per file. */
    var playId by mutableIntStateOf(0)
        private set
    /** A torrent whose names cannot say which file was asked for. */
    var choose by mutableStateOf<Pair<Item, TorrentMeta>?>(null)
    /** "TorBox" while the playing file streams from there; null is the swarm (or a file on disk). */
    var via by mutableStateOf<String?>(null)
        private set
    /** Asking TorBox for a link, before the swarm is tried — for the loading screen. */
    var askingTorBox by mutableStateOf(false)
        private set

    val notes = MutableSharedFlow<String>(extraBufferCapacity = 4)
    /** Links for another app to open — a YouTube video, an addon's page: the app shell starts them. */
    val opens = MutableSharedFlow<String>(extraBufferCapacity = 1)

    private var source: String? = null
    /** Bumped by every open and exit, so a file list that lands after backing out is dropped. */
    private var gen = 0
    /**
     * [meta]'s files are numbered as TorBox listed them. libtorrent can number them otherwise
     * (it counts padding files), so the swarm is never handed one of these indices — see [swarmIndex].
     */
    private var torboxIndexed = false

    /**
     * Start over: the next file opened plays from its start, whatever this device or Stremio kept. Only
     * setting the spot to 0 made it look never played here, so Stremio's spot was fetched — back where it was.
     */
    private var fromTop = false

    fun startOver(picked: Item) {
        fromTop = true
        resume(picked)
    }

    fun streamFromTop(hit: Hit, from: Title?, tag: String? = null, episode: Episode? = null) {
        fromTop = true
        stream(hit, from, tag, episode)
    }

    /** Play on TV, pressed on a phone: the next file opened starts at the second it was left there, not at this device's own spot. */
    private var startWith: Double? = null

    fun streamAt(seconds: Double?, hit: Hit, from: Title?, tag: String? = null, episode: Episode? = null) {
        startWith = seconds
        stream(hit, from, tag, episode)
    }

    fun fail(message: String) {
        Log.w("watch", message)
        notes.tryEmit(message)
        phase = Phase.IDLE
        fromTop = false
        letGo()
    }

    /** Told to the viewer, and nothing more: a bad link from another app must not close the film that is on. */
    fun note(message: String) {
        notes.tryEmit(message)
    }

    /** Off a film with nothing opened in its place: its torrent went on downloading with no player over it. */
    private fun letGo() {
        if (engine.streaming) engine.stopLater()
    }

    /** "Which file?", asked: nothing plays until it is answered. */
    private fun ask(target: Item, found: TorrentMeta) {
        phase = Phase.IDLE
        choose = target to found
        letGo()
    }

    /** "Which file?" closed without an answer. */
    fun dismissChoice() {
        choose = null
        fromTop = false
    }

    private fun uriOf(raw: String) = if (SettingsStore.value.value.addTrackers) withTrackers(raw) else raw

    /** A release with a program in it is usually fake: said to the viewer, and logged. Only its video and subtitles are ever fetched. */
    private fun warnRunnable(found: TorrentMeta) {
        val runnable = runnableFiles(found.files.map { it.path })
        runnableWarning(runnable)?.let {
            engine.note("release holds runnable file(s), never fetched: ${runnable.joinToString()}")
            notes.tryEmit(it)
        }
    }

    private suspend fun inspect(target: Item): TorrentMeta? {
        val ticket = ++gen
        source = uriOf(target.uri)
        item = target
        meta = null
        phase = Phase.INSPECTING
        // A release TorBox has cached lists its files at once; the swarm can take a minute.
        TorBox.meta(target.uri)?.let { found ->
            if (ticket != gen) return null
            torboxIndexed = true
            meta = found
            warnRunnable(found)
            return found
        }
        return try {
            val found = withContext(Dispatchers.IO) { engine.inspect(source!!, 60) }
            if (ticket != gen) return null
            torboxIndexed = false
            meta = found
            warnRunnable(found)
            found
        } catch (e: Exception) {
            if (ticket != gen) return null
            fail(e.message ?: "Couldn't open that torrent.")
            item = null
            null
        }
    }

    private fun remember(uri: String, found: TorrentMeta, index: Int) {
        History.patch(uri) {
            it.copy(
                torrentName = found.name,
                lastFileIndex = index,
                files = found.files.map { f -> StoredFile(f.index, f.name, f.size, f.isVideo, f.isSubtitle, f.path) },
                torboxFiles = torboxIndexed,
            )
        }
        item = History.find(uri) ?: item
    }

    /**
     * The swarm's own index for the file TorBox numbered [index], by size and name. From then
     * on this release goes by the swarm's numbering: the file list and every saved spot move over.
     */
    private suspend fun swarmIndex(uri: String, index: Int): Int {
        val want = meta?.files?.find { it.index == index } ?: return index
        val real = withContext(Dispatchers.IO) { engine.inspect(uri, 60) }
        fun twin(f: TorrentFile) = real.files.filter { it.size == f.size }.let { same -> same.find { it.name == f.name } ?: same.singleOrNull() }
        val moved = meta?.files.orEmpty().mapNotNull { f -> twin(f)?.let { f.index to it.index } }.toMap()
        val at = moved[index] ?: throw TorrentException("Couldn't find ${want.name} in the torrent.")
        val key = item?.uri
        if (key != null) History.patch(key) {
            fun <T> Map<Int, T>.renumbered() = entries.mapNotNull { (k, v) -> moved[k]?.let { it to v } }.toMap()
            it.copy(
                files = real.files.map { f -> StoredFile(f.index, f.name, f.size, f.isVideo, f.isSubtitle, f.path) },
                torrentName = real.name,
                lastFileIndex = at,
                positions = it.positions.renumbered(),
                durations = it.durations.renumbered(),
                byteAts = it.byteAts.renumbered(),
                subtitles = it.subtitles.renumbered(),
                torboxFiles = false,
            )
        }
        torboxIndexed = false
        meta = real
        playingIndex = at
        item = key?.let(History::find) ?: item
        return at
    }

    /** A chosen release becomes a stream. `tag` (S01E02) picks the file inside a pack. */
    fun stream(hit: Hit, from: Title?, tag: String? = null, episode: Episode? = null) = AppScope.launch {
        if (hit.external) {
            opens.tryEmit(hit.uri)
            return@launch
        }
        title = from
        val fresh = History.put(
            Item(
                uri = hit.uri,
                title = hit.name,
                at = System.currentTimeMillis(),
                // Played straight from search: the index's own IMDb tag, so Stremio can still place it.
                imdb = from?.imdb ?: hit.imdb,
                kind = from?.kind ?: hit.imdb?.let { hit.kind },
                poster = from?.poster,
                backdrop = from?.backdrop,
                titleName = if (episode != null && from != null) "${from.title} · ${episodeTag(episode.season, episode.episode)}" else from?.title,
                seeders = hit.seeders.takeIf { !hit.direct },
                addon = hit.addonUrl.takeIf { hit.direct && it.isNotEmpty() },
                headers = if (hit.direct) hit.headers else emptyMap(),
                quality = hit.quality,
                group = hit.group,
            ),
        )
        if (hit.direct) return@launch playLink(fresh, hit.name, hit.size, hit.headers)
        val found = inspect(fresh) ?: return@launch
        if (found.files.none { it.isVideo }) return@launch fail("This torrent holds no video.")
        // A pack of anime names its files by the number through the show: let that pick too.
        val pick = if (episode != null && from != null) pickTag(episode.season, episode.episode, absoluteNumber(from.episodes, episode.season, episode.episode)) else tag
        // The file the addon meant, by the torrent's own numbering; TorBox numbers its listing its own way,
        // so there the names lead and the addon's index only settles what they can't.
        val index = if (!torboxIndexed) pickEpisodeFile(found.files, pick, episode?.let { Ep(it.season, it.episode) }, hit.fileIdx)
        else pickFile(found.files, pick) ?: hit.fileIdx?.takeIf { i -> found.files.any { it.index == i && it.isVideo } }
        if (index == null) {
            ask(fresh, found)
            return@launch
        }
        remember(fresh.uri, found, index)
        val started = carried(fresh.uri, found, index)
        val size = found.files.find { it.index == index }?.size ?: 0
        val runtime = runtimeSeconds((from ?: title)?.runtime)
        play(index, started.resumeRatio(index, runtime), bitrateOf(size, started.durations[index] ?: runtime))
    }

    /**
     * One spot per title on this device, whichever release opens it: this release's own, unless another
     * release of the title was played since — then that one's. Never played here at all: Stremio's.
     */
    private fun carried(uri: String, found: TorrentMeta, index: Int): Item {
        val now = History.find(uri) ?: return item!!.also { fromTop = false }
        if (fromTop) {
            fromTop = false
            // And its byte spot, which the engine would otherwise still aim at.
            History.setPosition(uri, index, 0.0)
            History.patch(uri) { it.copy(byteAts = it.byteAts - index) }
            return (History.find(uri) ?: now).also { item = it }
        }
        startWith?.let { at ->
            startWith = null
            History.setPosition(uri, index, at)
            History.patch(uri) { it.copy(byteAts = it.byteAts - index) }
            return (History.find(uri) ?: now).also { item = it }
        }
        val name =found.files.find { it.index == index }?.name ?: return now
        val own = (now.positions[index] ?: 0.0) > 0.0
        val (at, duration) = carryOver(History.items.value, now, name, if (own) now.playedAt(index) else -1L)
            ?: return if (own) now else fromStremio(now, index, name)
        History.setPosition(uri, index, at)
        // Its own byte spot was for its own old time: the new time is all that's known now.
        History.patch(uri) { it.copy(byteAts = it.byteAts - index) }
        duration?.let { History.setDuration(uri, index, it) }
        return (History.find(uri) ?: now).also { item = it }
    }

    /**
     * Nothing here has played this title — a reinstall, another device — but Stremio kept where it
     * was paused: the very second, or its percent of the runtime when that's all there is.
     */
    private fun fromStremio(now: Item, index: Int, name: String): Item {
        val imdb = now.imdb ?: return now
        val ep = if (now.kind == "movie") null else (episodeOfFile(title?.episodes.orEmpty(), name)?.let { Ep(it.season, it.episode) } ?: parseEpisode(name) ?: return now)
        val library = syncedNow()
        val at = library.pausedSeconds(imdb, ep) ?: run {
            val percent = library.pausedAt(imdb, ep) ?: return now
            val runtime = runtimeSeconds(title?.runtime).takeIf { it > 0 } ?: return now
            runtime * percent / 100
        }
        History.setPosition(now.uri, index, at)
        return (History.find(now.uri) ?: now).also { item = it }
    }

    /** Start over, or [startWith], for a file or a link: one file, and no [carried] to set its spot. */
    private fun startFromTop(uri: String) {
        startWith?.let { History.setPosition(uri, 0, it) }
        startWith = null
        if (!fromTop) return
        fromTop = false
        History.setPosition(uri, 0, 0.0)
    }

    /**
     * A finished download: a file on disk and no torrent. It goes into History like any
     * other, so it resumes from Continue Watching too; the player is handed its path as
     * though the engine had just announced it.
     */
    fun playFile(path: String, label: String, from: Title? = null, poster: String? = null) = AppScope.launch {
        val file = java.io.File(path.removePrefix("file://"))
        if (!file.exists()) return@launch fail("That file is gone — it may have been deleted or the card removed.")
        val ticket = ++gen
        // As for a link: a film still being let go of would take this one's file off the player.
        withContext(Dispatchers.IO) { engine.stop() }
        if (ticket != gen) return@launch
        source = null
        val stored = StoredFile(0, file.name, file.length(), true, false, file.path)
        val target = History.put(
            Item(
                uri = file.path, title = label, at = System.currentTimeMillis(), torrentName = label, files = listOf(stored),
                lastFileIndex = 0, imdb = from?.imdb, kind = from?.kind, poster = poster ?: from?.poster, backdrop = from?.backdrop, titleName = label,
            ),
        )
        title = from
        item = target
        startFromTop(target.uri)
        // The full entry — logo, episodes — whatever the caller had to hand.
        target.imdb?.let { id -> launch { Meta.title(id, target.kind ?: "movie")?.let { if (item?.uri == target.uri) title = it } } }
        meta = TorrentMeta(label, listOf(TorrentFile(0, file.path, file.name, file.length(), true, false)))
        playingIndex = 0
        via = null
        torboxIndexed = false
        engine.progress.value = null
        engine.ready.value = Ready(android.net.Uri.fromFile(file).toString(), file.name, emptyList())
        playId++
        phase = Phase.PLAYING
    }

    /**
     * A link that plays as it is — an addon's debrid stream, a file on the viewer's own server:
     * one file, no torrent, so the engine only has to let go of whatever it was streaming.
     */
    private suspend fun playLink(target: Item, name: String, size: Long, headers: Map<String, String> = emptyMap()) {
        val ticket = ++gen
        withContext(Dispatchers.IO) { engine.stop() }
        // A media server's is kept without its token, which goes on here.
        val link = MediaServers.signed(target.uri)
        if (ticket != gen) return
        source = null
        History.patch(target.uri) { it.copy(torrentName = name, lastFileIndex = 0, files = listOf(StoredFile(0, name, size, true, false, name))) }
        startFromTop(target.uri)
        item = History.find(target.uri) ?: target
        meta = TorrentMeta(name, listOf(TorrentFile(0, name, name, size, true, false)))
        playingIndex = 0
        via = null
        torboxIndexed = false
        engine.progress.value = null
        // A link that needs headers can't go to a Cast receiver, which won't send them.
        engine.ready.value = Ready(link, name, emptyList(), lanUrl = link.takeIf { headers.isEmpty() }, headers = headers)
        playId++
        phase = Phase.PLAYING
    }

    /** Continue watching: the stored file list goes straight to the engine. */
    fun resume(picked: Item, want: String? = null) = AppScope.launch {
        if (isLocalVideo(picked.uri)) {
            playFile(picked.uri, picked.label, poster = picked.poster)
            return@launch
        }
        // Played again: to the front of Continue watching.
        val target = History.put(picked.copy(at = System.currentTimeMillis()))
        // Art and synopsis for the player, without holding up the stream.
        title = null
        item = target
        target.imdb?.let { id -> launch { Meta.title(id, target.kind ?: "movie")?.let { if (item?.uri == target.uri) title = it } } }
        if (isDirectLink(target.uri)) {
            val hash = linkHash(target.uri)
            if (hash != null && !Addons.stillServes(target.uri, target.addon)) return@launch fromPeers(target, hash)
            return@launch playLink(target, target.torrentName ?: target.label, target.files?.firstOrNull()?.size ?: 0, target.headers)
        }
        // [want]: a watch party's file, by name — the leader's numbering may be TorBox's, not ours.
        val known = if (want != null) target.files?.find { it.name == want }?.index else target.lastFileIndex
        if (known != null && !target.files.isNullOrEmpty() && target.torrentName != null) {
            ++gen
            source = uriOf(target.uri)
            item = target
            val stored = TorrentMeta(target.torrentName, target.files.map { TorrentFile(it.index, it.path ?: it.name, it.name, it.size, it.isVideo, it.isSubtitle) })
            meta = stored
            torboxIndexed = target.torboxFiles
            val size = target.files.find { it.index == known }?.size ?: 0
            // An older release's row resumes where the title was last left, not where that release was.
            val started = carried(target.uri, stored, known)
            play(known, started.resumeRatio(known, runtimeSeconds(title?.runtime)), bitrateOf(size, started.durations[known] ?: 0.0))
            return@launch
        }
        val found = inspect(target) ?: return@launch
        val index = want?.let { n -> found.files.find { it.name == n }?.index } ?: known ?: pickFile(found.files)
        if (index == null) {
            ask(target, found)
            return@launch
        }
        remember(target.uri, found, index)
        val size = found.files.find { it.index == index }?.size ?: 0
        val started = carried(target.uri, found, index)
        play(index, started.resumeRatio(index, runtimeSeconds(title?.runtime)), bitrateOf(size, started.durations[index] ?: 0.0))
    }

    /**
     * Resume on an addon's debrid link whose addon is gone — the addon re-added without its debrid
     * key: the link only asks that service again ("no active subscription"). The same release
     * (the info hash in the link) from peers instead, from the same spot; the dead link's row goes.
     */
    private suspend fun fromPeers(old: Item, hash: String) {
        notes.tryEmit("The addon behind that link was removed — streaming the same release from peers.")
        val name = old.torrentName ?: old.title
        val fresh = History.put(
            Item(
                uri = magnetFor(hash, name), title = name, at = System.currentTimeMillis(), imdb = old.imdb, kind = old.kind,
                poster = old.poster, backdrop = old.backdrop, titleName = old.titleName,
            ),
        )
        val found = inspect(fresh) ?: return
        if (found.files.none { it.isVideo }) return fail("This torrent holds no video.")
        val index = found.files.find { it.isVideo && it.name == name }?.index
            ?: pickFile(found.files, parseEpisode(name)?.let { episodeTag(it.season, it.episode) })
        if (index == null) {
            ask(fresh, found)
            return
        }
        remember(fresh.uri, found, index)
        val started = carried(fresh.uri, found, index)
        History.drop(old.uri, engine)
        val size = found.files.find { it.index == index }?.size ?: 0
        play(index, started.resumeRatio(index, runtimeSeconds(title?.runtime)), bitrateOf(size, started.durations[index] ?: 0.0))
    }

    /** From the "which file?" sheet. */
    fun pick(target: Item, found: TorrentMeta, index: Int) {
        choose = null
        source = uriOf(target.uri)
        item = target
        meta = found
        remember(target.uri, found, index)
        val started = carried(target.uri, found, index)
        val size = found.files.find { it.index == index }?.size ?: 0
        play(index, started.resumeRatio(index, runtimeSeconds(title?.runtime)), bitrateOf(size, started.durations[index] ?: 0.0))
    }

    /**
     * TorBox's link failed mid-film: the same file from Watchly's own engine, from where it got to.
     * False when it wasn't playing from TorBox — then the failure is the player's to report.
     */
    fun leaveTorBox(seconds: Double, note: String = "TorBox stopped — streaming from peers instead."): Boolean {
        if (via == null || phase != Phase.PLAYING) return false
        val current = item ?: return false
        if (seconds > 0) savePosition(seconds)
        engine.note("torbox: leaving at ${seconds.toInt()}s — $note")
        notes.tryEmit(note)
        val started = History.find(current.uri) ?: current
        val size = meta?.files?.find { it.index == playingIndex }?.size ?: 0
        play(playingIndex, started.resumeRatio(playingIndex), bitrateOf(size, started.durations[playingIndex] ?: 0.0), torbox = false)
        return true
    }

    /** [torbox] false goes straight to the swarm: TorBox already failed this file. */
    private fun play(index: Int, startRatio: Double, bitrate: Double, torbox: Boolean = true) {
        val uri = source ?: return
        // Cleared here, not on the engine thread: the player mounts this frame and must
        // not open the previous file's URL while engine.play() is still starting.
        engine.ready.value = null
        engine.progress.value = null
        playingIndex = index
        playId++
        phase = Phase.PLAYING
        via = null
        val ticket = playId
        val s = SettingsStore.value.value
        val file = meta?.files?.find { it.index == index }
        AppScope.launch {
            try {
                if (torbox && file != null && TorBox.on && magnetHash(uri) != null) {
                    askingTorBox = true
                    engine.note("torbox: asking for ${file.name}")
                    val link = try {
                        TorBox.link(uri, file.path, file.size)
                    } catch (e: Exception) {
                        engine.note("torbox: failed — ${e.message}; peers instead")
                        if (ticket == playId) notes.tryEmit("TorBox: ${e.message?.trimEnd('.') ?: "no link"} — streaming from peers instead.")
                        null
                    } finally {
                        if (ticket == playId) askingTorBox = false
                    }
                    if (ticket != playId || phase != Phase.PLAYING) return@launch
                    engine.note(if (link != null) "torbox: playing from ${link.substringBefore('?').take(80)}" else "torbox: not cached; peers instead")
                    if (link != null) {
                        // Whatever the swarm was streaming before (the last episode) goes.
                        withContext(Dispatchers.IO) { engine.stop() }
                        if (ticket != playId || phase != Phase.PLAYING) return@launch
                        via = "TorBox"
                        engine.ready.value = Ready(link, file.name, emptyList(), lanUrl = link)
                        return@launch
                    }
                }
                val at = if (torboxIndexed) swarmIndex(uri, index) else index
                if (ticket != playId || phase != Phase.PLAYING) return@launch
                withContext(Dispatchers.IO) { engine.play(uri, at, PlayOptions(s.prepareMb, startRatio, bitrate, s.cacheCapMb)) }
            } catch (e: Exception) {
                if (ticket == playId) fail(e.message ?: "Couldn't start that stream.")
            }
        }
    }

    val next: TorrentFile? get() = meta?.files?.let { nextEpisode(it, playingIndex) }
    val prev: TorrentFile? get() = meta?.files?.let { prevEpisode(it, playingIndex) }

    /**
     * Same torrent, another file: no inspect. It goes on from where it was left part-way, or from the top.
     * [leftAt]: where the one playing was left, saved to it here — the player's own save on closing comes
     * after [playId] has moved on.
     */
    fun playSibling(to: TorrentFile?, leftAt: Double = 0.0) {
        val current = item ?: return
        to ?: return
        if (leftAt > 0) savePosition(leftAt)
        val spot = current.positions[to.index] ?: 0.0
        val length = current.durations[to.index] ?: 0.0
        // Seen through, or as good as unopened: from the top.
        History.setPosition(current.uri, to.index, if (length <= 0 || isWatched(spot / length)) 0.0 else spot)
        val started = History.find(current.uri) ?: current
        item = started
        play(to.index, started.resumeRatio(to.index), bitrateOf(to.size, length))
    }

    /** The Cinemeta episode a file in this pack is, for its name and still. */
    fun episodeOf(file: TorrentFile?): Episode? {
        val f = file ?: return null
        // A pack's folder or own name may be where the season is said: "Show Season 2/[Group] Show - 05.mkv".
        val folder = listOfNotNull(f.path.substringBeforeLast('/', ""), meta?.name).joinToString(" ")
        return episodeOfFile(title?.episodes ?: return null, f.name, folder)
    }

    /** The file of this torrent that is [ep]: the largest, as a pack's extras can carry its number too. */
    fun fileOf(ep: Episode): TorrentFile? = meta?.files?.filter { it.isVideo && episodeOf(it)?.id == ep.id }?.maxByOrNull { it.size }

    /**
     * The episode [file] is, for the player's heading and Up Next: by its name, else — one file, such as an
     * addon's link named "1080p" — the episode it was played as.
     */
    fun playingEpisode(file: TorrentFile?): Episode? {
        episodeOf(file)?.let { return it }
        if (file == null || meta?.files.orEmpty().size > 1) return null
        val at = item?.titleName?.let(::parseEpisode) ?: return null
        return title?.episodes?.find { it.season == at.season && it.episode == at.episode }
    }

    val playingFile: TorrentFile? get() = meta?.files?.find { it.index == playingIndex }

    private var warmedPlay = -1

    /**
     * Called as an episode nears its end: gets the next one ready, once per play. In this torrent
     * ([file], the next in a pack) its start is fetched behind the playing one ([TorrentStream.prefetch]).
     * Not in it ([online], the show's next episode), its sources are searched now — the search keeps its
     * answer, so Next uses it at once — and the best torrent's file list is fetched ([TorrentStream.warmMeta]),
     * so it opens from disk with its peers found. The data itself waits: the engine streams one torrent.
     */
    fun warmNext(file: TorrentFile?, online: Episode?) {
        if (warmedPlay == playId || phase != Phase.PLAYING) return
        warmedPlay = playId
        if (file != null) {
            AppScope.launch(Dispatchers.IO) { engine.prefetch(file.index) }
            return
        }
        val ep = online ?: return
        val t = title ?: return
        AppScope.launch(Dispatchers.IO) {
            val hit = runCatching { searchEpisode(t, ep.season, ep.episode) }.getOrNull()?.firstOrNull() ?: return@launch
            if (!hit.direct && !hit.external && playId == warmedPlay) engine.warmMeta(hit.uri)
        }
    }

    /**
     * What Play would open, made ready while its page is on show: see [TorrentStream.warm]. Let go when the page
     * closes or its choice changes, unless it is what plays. A link needs none of it, TorBox may have the file, and another engine fetches its own.
     */
    suspend fun warm(hit: Hit, from: Title, episode: Episode?) {
        if (hit.direct || hit.external) return
        val tag = episode?.let { pickTag(it.season, it.episode, absoluteNumber(from.episodes, it.season, it.episode)) }
        keepWarm(hit.uri) { pickEpisodeFile(it.files, tag, episode?.let { e -> Ep(e.season, e.episode) }, hit.fileIdx) }
    }

    /** The same for Resume. The file by its name: a list from TorBox is numbered its own way. */
    suspend fun warm(left: Item) {
        if (isLocalVideo(left.uri) || isDirectLink(left.uri)) return
        val name = left.files?.find { it.index == left.lastFileIndex }?.name
        keepWarm(left.uri) { found -> found.files.find { it.name == name }?.index ?: pickFile(found.files) }
    }

    private suspend fun keepWarm(uri: String, pick: (TorrentMeta) -> Int?) {
        // The first rows of a search reorder as more land: not each one in turn.
        delay(WARM_SETTLE_MS)
        val settings = SettingsStore.value.value
        if (phase != Phase.IDLE || TorBox.on || settings.nuvioEngine || !settings.warmUp) return
        val gone = java.util.concurrent.atomic.AtomicBoolean()
        val shown = java.util.concurrent.atomic.AtomicBoolean(true)
        val warming = AppScope.async(Dispatchers.IO) { engine.warm(uriOf(uri), gone::get, shown::get, pick) }
        try {
            awaitCancellation()
        } finally {
            shown.set(false)
            AppScope.launch(Dispatchers.IO) {
                // The page also goes when Play is pressed, or the same release is asked for again: time for that to say so.
                delay(WARM_KEEP_MS)
                if (phase != Phase.IDLE) return@launch
                gone.set(true)
                engine.cool(warming.await())
            }
        }
    }

    /** The last spot saved in this play, for crediting what was watched since: see [WatchLog]. */
    private var creditedPlay = -1
    private var creditedAt = 0.0

    fun savePosition(seconds: Double) {
        // The player's save as it closes comes after another release is being opened: [item] is that one by
        // now, and the next episode opened at the last one's spot, or near its end and marked watched.
        if (phase != Phase.PLAYING) return
        val at = item ?: return
        // What the picture has moved on since the last save — a pause credits nothing, and a jump
        // (a seek, or the first save of a resume) is not watching, so only a step of up to 30 s counts.
        val step = seconds - creditedAt
        if (creditedPlay == playId && step > 0 && step <= 30) WatchLog.add(at, step)
        creditedPlay = playId
        creditedAt = seconds
        val duration = History.find(at.uri)?.durations?.get(playingIndex) ?: 0.0
        // Nothing on disk to measure when it streams from a link.
        val byteAt = if (via != null || source == null) -1.0 else playheadRatio(engine.readRatio(), aheadSeconds, duration)
        History.setPosition(at.uri, playingIndex, seconds, byteAt)
        // A pack is named for the episode it was opened for: played on to the next, its card still said the first.
        if (meta?.files.orEmpty().size > 1) playingEp(at)?.let { ep -> History.find(at.uri)?.let { if (it.playedAs(ep) != it) History.patch(it.uri) { now -> now.playedAs(ep) } } }
        // For the start the engine keeps of it as it plays.
        if (byteAt >= 0) engine.playheadRatio = byteAt
        markWatched(at, seconds)
    }

    /** How far past the picture the player has read, as it last said. */
    var aheadSeconds = 0.0

    /** The resume point was measured in bytes, so the engine is already aimed better than the running time could. */
    fun startIsMeasured() = item?.let { History.find(it.uri)?.byteAts?.containsKey(playingIndex) } == true

    /** The episode the playing file is, by Cinemeta's list or its name; null for a film or a file that can't say. */
    private fun playingEp(at: Item): Ep? {
        if (at.kind == "movie") return null
        val name = playingFile?.name ?: return null
        // A link named only "1080p": the episode it was played as.
        return episodeOf(playingFile)?.let { Ep(it.season, it.episode) } ?: parseEpisode(name)
            ?: at.titleName?.takeIf { meta?.files.orEmpty().size <= 1 }?.let(::parseEpisode)
    }

    /** Closed part-way: Stremio keeps the spot, for a reinstall or another device. Finished goes as watched instead. */
    private fun pauseOnStremio() {
        val at = item ?: return
        if (marked == playId) return
        val now = History.find(at.uri) ?: return
        val of = now.durations[playingIndex]?.takeIf { it > 0 } ?: return
        val seconds = now.positions[playingIndex] ?: return
        val r = seconds / of
        if (r < 0.02 || r >= WATCHED_AT) return
        val ep = playingEp(at)
        if (at.kind != "movie" && ep == null) return
        Stremio.pause(at, ep, seconds, of)
        Nuvio.pause(at, ep, seconds, of)
    }

    /** The play that has gone to Stremio, so a film is marked once however often its position is saved. */
    private var marked = -1

    /** [WATCHED_AT] in is watched: the credits are not worth waiting for. */
    private fun markWatched(at: Item, seconds: Double) {
        if (marked == playId) return
        val of = History.find(at.uri)?.durations?.get(playingIndex) ?: return
        if (of <= 0 || seconds / of < WATCHED_AT) return
        marked = playId
        val ep = if (at.kind == "movie") null else playingEp(at) ?: return
        Stremio.watched(at, ep?.season, ep?.episode)
        Nuvio.watched(at, ep?.season, ep?.episode)
        WATCH_TRACKERS.forEach { it.watched(at, ep?.season, ep?.episode) }
        AniList.watched(at, ep?.season, ep?.episode)
        // A film seen through comes off My List, here and on the accounts; it is on the Library's Watched shelf now.
        if (ep == null && at.imdb != null) SavedStore.dropFromMyList(Title(at.imdb, "movie", at.label.substringBefore(" · "), poster = at.poster))
    }

    fun saveDuration(seconds: Double) = item?.let { History.setDuration(it.uri, playingIndex, seconds) }

    fun saveSubs(subs: List<SavedSub>) = item?.let { History.setSubs(it.uri, playingIndex, subs) }

    fun savedSubs(): List<SavedSub> = item?.let { History.find(it.uri)?.subtitles?.get(playingIndex) }.orEmpty()

    fun startAt(): Double = item?.let { History.find(it.uri)?.positions?.get(playingIndex) } ?: 0.0

    fun exit() {
        pauseOnStremio()
        // How far in it was left, for the start the engine keeps of it; read before the item goes. In bytes
        // where measured, as a resume aims: the running time's share of a file can be well off its bytes'.
        val left = item?.let { History.find(it.uri) }?.resumeRatio(playingIndex)?.takeIf { it > 0 }
        gen++
        phase = Phase.IDLE
        item = null
        meta = null
        source = null
        via = null
        askingTorBox = false
        fromTop = false
        startWith = null
        engine.stopLater(left)
    }

    /** Back out of "Opening…" before the file list arrives. */
    fun cancel() {
        if (phase == Phase.INSPECTING) exit()
    }

    /** Another profile is taking over: whatever was still being opened belongs to the last one. */
    fun dropOpening() {
        if (phase == Phase.PLAYING) return
        cancel()
        gen++
        dismissChoice()
    }
}
