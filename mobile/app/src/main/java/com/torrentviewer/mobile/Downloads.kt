package com.torrentviewer.mobile

import com.torrentviewer.core.Note
import com.torrentviewer.core.Inbox
import android.app.ActivityManager
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.ConnectivityManager
import android.net.Uri
import android.net.wifi.WifiManager
import android.os.Build
import android.os.Environment
import android.os.IBinder
import android.os.PowerManager
import android.provider.Settings
import android.util.Log
import androidx.core.app.NotificationCompat
import com.torrentviewer.core.History
import com.torrentviewer.core.Kv
import com.torrentviewer.core.SettingsStore
import com.torrentviewer.core.TorrentFile
import com.torrentviewer.core.VIDEO
import com.torrentviewer.core.bytes
import com.torrentviewer.core.objects
import com.torrentviewer.core.parseEpisode
import com.torrentviewer.core.pickFile
import com.torrentviewer.core.seasonsIn
import com.torrentviewer.core.speed
import com.torrentviewer.core.str
import com.torrentviewer.core.withTrackers
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import org.json.JSONArray
import org.json.JSONObject
import org.libtorrent4j.Priority
import org.libtorrent4j.SessionHandle
import org.libtorrent4j.SessionManager
import org.libtorrent4j.SessionParams
import org.libtorrent4j.SettingsPack
import org.libtorrent4j.Sha1Hash
import org.libtorrent4j.TorrentFlags
import org.libtorrent4j.TorrentHandle
import org.libtorrent4j.TorrentInfo
import org.libtorrent4j.swig.error_code
import org.libtorrent4j.swig.libtorrent
import org.libtorrent4j.swig.settings_pack
import java.io.File
import java.net.URL

/**
 * One download as stored — the Expo build's "torrent-active-download" queue and field
 * names, so a transfer in flight carries over the upgrade.
 */
data class DownloadJob(
    val uri: String,
    /** The release's name. */
    val title: String,
    /** "The Matrix" or "Show · S01E02": the label, and (before the dot) the folder. */
    val titleName: String? = null,
    val poster: String? = null,
    val imdb: String? = null,
    val kind: String? = null,
    /** Episodes wanted out of a pack ("S01E02"); none takes the main video. */
    val tags: List<String> = emptyList(),
    /** A whole season out of a pack. */
    val season: Int? = null,
    /** Chosen file indexes, once the metadata has said which they are. */
    val files: List<Int> = emptyList(),
    /** Indexes already copied out to Movies/Watchly. */
    val saved: List<Int> = emptyList(),
    val paused: Boolean = false,
    /** Resume pressed while waiting for Wi-Fi: carry on over mobile data. */
    val mobileData: Boolean = false,
    /** This download's own order; null follows the default in Settings. */
    val sequential: Boolean? = null,
    /** Episodes of a pack unticked by hand: kept out when the files are chosen again on restart. */
    val skipped: List<Int> = emptyList(),
) {
    val label get() = titleName ?: title

    fun toJson(): JSONObject = JSONObject().put("uri", uri).put("title", title).put("titleName", titleName).put("poster", poster)
        .put("imdb", imdb).put("kind", kind).put("tags", JSONArray(tags)).put("season", season)
        .put("fileIndices", JSONArray(files)).put("savedIndices", JSONArray(saved)).put("paused", paused).put("mobileData", mobileData).put("sequential", sequential)
        .put("skipped", JSONArray(skipped))

    companion object {
        fun from(o: JSONObject): DownloadJob {
            fun ints(k: String) = o.optJSONArray(k)?.let { a -> (0 until a.length()).map { a.optInt(it) } }.orEmpty().filter { it >= 0 }
            val auto = o.opt("auto") as? String
            return DownloadJob(
                uri = o.getString("uri"),
                title = o.optString("title").ifBlank { "Download" },
                titleName = o.str("titleName"),
                poster = o.str("poster"),
                imdb = o.str("imdb"),
                kind = o.str("kind"),
                tags = (o.optJSONArray("tags")?.let { a -> (0 until a.length()).map { a.optString(it) } }.orEmpty() + listOfNotNull(auto)).distinct(),
                season = if (o.has("season") && !o.isNull("season")) o.optInt("season") else null,
                files = ints("fileIndices"),
                saved = ints("savedIndices"),
                skipped = ints("skipped"),
                paused = o.optBoolean("paused"),
                mobileData = o.optBoolean("mobileData"),
                sequential = if (o.has("sequential") && !o.isNull("sequential")) o.optBoolean("sequential") else null,
            )
        }
    }
}

enum class DlState(val label: String) { RESOLVING("Finding peers"), DOWNLOADING("Downloading"), PAUSED("Paused"), WIFI("Waiting for Wi-Fi"), FAILED("Failed") }

/** One file of a download; in a pack, [wanted] false is an episode the viewer skipped. */
data class DlFile(val index: Int, val name: String, val size: Long, val done: Long, val saved: Boolean, val wanted: Boolean = true)

data class LiveDownload(
    val job: DownloadJob,
    val state: DlState,
    val files: List<DlFile> = emptyList(),
    val speed: Int = 0,
    val peers: Int = 0,
    val error: String? = null,
) {
    // Skipped episodes count for nothing.
    val total get() = files.filter { it.wanted }.sumOf { it.size }
    val done get() = files.filter { it.wanted }.sumOf { if (it.saved) it.size else it.done }
    val ratio get() = if (total > 0) done.toFloat() / total else 0f
}

/** A file kept in Movies/Watchly: the Expo build's "torrent-downloads". */
data class Finished(val name: String, val size: Long, val at: Long, val path: String, val poster: String?, val titleName: String?, val imdb: String?, val kind: String?) {
    val file get() = File(path.removePrefix("file://"))
    val label get() = titleName ?: name
}

/**
 * Downloads: keep a file rather than stream it. Its own libtorrent session, beside the
 * streaming engine's, so a download never fights the player's piece deadlines; finished
 * videos are copied into Movies/Watchly and the torrent's data dropped.
 *
 * ponytail: a second session on a random port, unforwarded unless UPnP opens it — a
 * download runs on outgoing peers alone behind a strict router. One shared session is
 * the upgrade if that matters.
 */
object Downloads {
    private const val TAG = "Downloads"
    private const val QUEUE = "torrent-active-download"
    private const val FINISHED = "torrent-downloads"
    private const val METADATA_SECONDS = 120
    private const val BOOTSTRAP = "router.bittorrent.com:6881,router.utorrent.com:6881,dht.transmissionbt.com:6881,dht.libtorrent.org:25401"

    private val _live = MutableStateFlow<List<LiveDownload>>(emptyList())
    val live: StateFlow<List<LiveDownload>> = _live
    private val _finished = MutableStateFlow<List<Finished>>(emptyList())
    val finished: StateFlow<List<Finished>> = _finished

    private lateinit var app: Context
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val lock = Any()
    private var session: SessionManager? = null
    private val handles = HashMap<String, TorrentHandle>()
    private val errors = HashMap<String, String>()
    private var poller: Job? = null
    private var wake: PowerManager.WakeLock? = null
    /** Wi-Fi drops to power save with the screen off — a few hundred kB/s; this keeps it at full speed. */
    private var wifiLock: WifiManager.WifiLock? = null
    private val sessionFile get() = File(app.filesDir, "downloads.session")
    private var lastNote = ""

    /* ------------------------------------------------------------ settings */

    // Booleans in the same preferences file and under the same names as the Expo build's native side.
    private fun prefs() = app.getSharedPreferences("watchly", Context.MODE_PRIVATE)

    var wifiOnly: Boolean
        get() = prefs().getBoolean("wifiOnly", false)
        set(v) = prefs().edit().putBoolean("wifiOnly", v).apply()

    var sdCard: Boolean
        get() = prefs().getBoolean("sdCard", false)
        set(v) = prefs().edit().putBoolean("sdCard", v).apply()

    /**
     * In order: each file fills from its start, so it can be watched while it downloads — slower,
     * since every peer is asked for the same next pieces. Off (the default), libtorrent asks for
     * the rarest pieces first, which is how a swarm gives its full speed. Episodes of a pack
     * still come one after another either way (file priorities).
     */
    var sequential: Boolean
        get() = prefs().getBoolean("sequential", false)
        set(v) {
            prefs().edit().putBoolean("sequential", v).apply()
            // Downloads given their own order keep it.
            synchronized(lock) { handles.toList() }.forEach { (uri, h) -> applyOrder(uri, h) }
        }

    /** One download in order or fastest, whatever the default. */
    fun setOrder(uri: String, inOrder: Boolean) {
        update(uri) { it.copy(job = it.job.copy(sequential = inOrder)) }
        synchronized(lock) { handles[uri] }?.let { applyOrder(uri, it) }
    }

    fun inOrder(job: DownloadJob) = job.sequential ?: sequential

    private fun applyOrder(uri: String, h: TorrentHandle) {
        val on = _live.value.find { it.job.uri == uri }?.job?.let(::inOrder) ?: sequential
        runCatching { if (on) h.setFlags(TorrentFlags.SEQUENTIAL_DOWNLOAD) else h.unsetFlags(TorrentFlags.SEQUENTIAL_DOWNLOAD) }
    }

    /** Battery optimisation off for the app: some phones (vivo/iQOO, Xiaomi, Oppo) otherwise kill or starve a download with the screen off. */
    fun unrestricted(context: Context = app): Boolean = Build.VERSION.SDK_INT < Build.VERSION_CODES.M ||
        (context.getSystemService(Context.POWER_SERVICE) as PowerManager).isIgnoringBatteryOptimizations(context.packageName)

    /** The system's "let this app run in the background" prompt. */
    fun askUnrestricted(context: Context = app) {
        if (unrestricted(context) || Build.VERSION.SDK_INT < Build.VERSION_CODES.M) return
        runCatching {
            context.startActivity(Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:${context.packageName}")).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        }.onFailure {
            runCatching { context.startActivity(Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) }
        }
    }

    /** The app's own folder on a mounted card: a real path libtorrent can write, needing no permission — gone on uninstall. */
    fun cardRoot(type: String?): File? = app.getExternalFilesDirs(type).drop(1).firstOrNull { it != null && Environment.getExternalStorageState(it) == Environment.MEDIA_MOUNTED }

    val hasCard get() = cardRoot(null) != null

    /** Moving storage under a running transfer would strand its pieces. */
    val busy get() = synchronized(lock) { handles.isNotEmpty() } || _live.value.isNotEmpty()

    private fun pieceDir() = File(if (sdCard) cardRoot(null) ?: app.getExternalFilesDir(null) ?: app.filesDir else app.getExternalFilesDir(null) ?: app.filesDir, "downloads").apply { mkdirs() }

    /** Public Movies/Watchly, visible in the Files app; the card's, if chosen; else the app's own Movies folder. */
    private fun keepDir(): File {
        if (sdCard) cardRoot(Environment.DIRECTORY_MOVIES)?.let { return File(it, "Watchly").apply { mkdirs() } }
        val pub = File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_MOVIES), "Watchly")
        if (runCatching { pub.mkdirs(); pub.exists() && pub.canWrite() }.getOrDefault(false)) return pub
        return File(app.getExternalFilesDir(Environment.DIRECTORY_MOVIES) ?: app.filesDir, "Watchly").apply { mkdirs() }
    }

    /** The torrent's pieces and Movies on one disk, so a finished file is there twice for a while. */
    private fun sharesDisk() = pieceDir().totalSpace == keepDir().totalSpace

    private fun safe(name: String) = name.replace(Regex("[\\\\/:*?\"<>|]+"), "_").trim().ifBlank { "Download" }

    /** Movies/Watchly/<show>/<the torrent's own folders, minus a root named after the torrent>/file.mkv */
    private fun destOf(job: DownloadJob, torrentName: String, path: String): File {
        val parts = path.replace('\\', '/').split('/').filter { it.isNotBlank() }.map(::safe)
        val rest = if (parts.size > 1 && parts.first().equals(safe(torrentName), ignoreCase = true)) parts.drop(1) else parts
        val show = safe(job.titleName?.substringBefore(" · ") ?: torrentName)
        return (listOf(show) + rest).fold(keepDir()) { dir, part -> File(dir, part) }
    }

    /* --------------------------------------------------------------- store */

    private fun readQueue(): List<DownloadJob> = runCatching {
        val raw = Kv.global(QUEUE) ?: return emptyList()
        // The Expo build once kept a single job, not a list.
        val any = org.json.JSONTokener(raw).nextValue()
        when (any) {
            is JSONArray -> any.objects().map(DownloadJob::from)
            is JSONObject -> listOf(DownloadJob.from(any))
            else -> emptyList()
        }
    }.getOrDefault(emptyList())

    private fun writeQueue(jobs: List<DownloadJob>) = Kv.setGlobal(QUEUE, if (jobs.isEmpty()) null else JSONArray(jobs.map { it.toJson() }).toString())

    private fun jobs() = _live.value.map { it.job }

    private fun update(uri: String, change: (LiveDownload) -> LiveDownload) = synchronized(lock) {
        _live.value = _live.value.map { if (it.job.uri == uri) change(it) else it }
        writeQueue(jobs())
    }

    private fun readFinished(): List<Finished> = runCatching {
        JSONArray(Kv.global(FINISHED) ?: "[]").objects().mapNotNull { o ->
            val path = o.str("path") ?: return@mapNotNull null
            Finished(o.optString("name"), o.optLong("size"), o.optLong("at"), path, o.str("poster"), o.str("titleName"), o.str("imdb"), o.str("kind"))
        }
    }.getOrDefault(emptyList())

    private var away = emptyList<Finished>()

    private fun writeFinished(list: List<Finished>) {
        _finished.value = list
        Kv.setGlobal(FINISHED, JSONArray((list + away).map {
            JSONObject().put("name", it.name).put("size", it.size).put("at", it.at).put("path", it.path).put("poster", it.poster)
                .put("titleName", it.titleName).put("imdb", it.imdb).put("kind", it.kind)
        }).toString())
    }

    /* ----------------------------------------------------------------- API */

    fun init(context: Context) {
        if (::app.isInitialized) return
        app = context.applicationContext
        val (here, gone) = readFinished().partition { it.file.exists() }
        _finished.value = here
        // On a card that isn't in the phone just now ("/storage/1234-5678"): not listed, but not forgotten either.
        away = gone.filter { !File(it.file.path.split('/').take(3).joinToString("/")).exists() }
        val queue = readQueue()
        _live.value = queue.map { LiveDownload(it, if (it.paused) DlState.PAUSED else DlState.RESOLVING) }
        queue.forEach(::begin)
    }

    /** Another episode out of a torrent already downloading widens it rather than starting it twice. */
    fun add(job: DownloadJob) {
        // By the torrent, not the link: a pack's link carries the name of the episode it was listed for, and a second
        // one started the same torrent again, over the first.
        val hash = hashOf(job.uri)?.toHex()
        val existing = _live.value.find { it.job.uri == job.uri || (hash != null && hashOf(it.job.uri)?.toHex() == hash) }
        if (existing != null) {
            val uri = existing.job.uri
            update(uri) { it.copy(job = it.job.copy(tags = (it.job.tags + job.tags).distinct(), season = it.job.season ?: job.season)) }
            if (existing.state == DlState.FAILED) {
                val begun = synchronized(lock) { uri in handles }
                resume(uri)
                if (!begun) return
            }
            scope.launch {
                val h = synchronized(lock) { handles[uri] } ?: return@launch
                // Asked for again from its page: an episode skipped earlier is wanted after all.
                runCatching { h.torrentFile() }.getOrNull()?.let { ti ->
                    val files = filesOf(ti)
                    val asked = (job.tags.mapNotNull { pickFile(files, it) } + seasonVideos(job, files)).toSet()
                    update(uri) { it.copy(job = it.job.copy(skipped = it.job.skipped - asked)) }
                }
                choose(uri, h)
            }
            return
        }
        synchronized(lock) {
            _live.value = _live.value + LiveDownload(job, DlState.RESOLVING)
            writeQueue(jobs())
        }
        // Asked once, on the first download: the viewer is right here, having just tapped it.
        if (!prefs().getBoolean("askedBattery", false)) {
            prefs().edit().putBoolean("askedBattery", true).apply()
            askUnrestricted()
        }
        begin(job)
    }

    fun pause(uri: String) {
        synchronized(lock) { handles[uri] }?.let { runCatching { it.pause() } }
        update(uri) { it.copy(job = it.job.copy(paused = true), state = DlState.PAUSED, speed = 0) }
        // Nothing left running: the phone may sleep. The session stays, for Resume.
        if (!running) stopService()
    }

    /** Resume on a download held for Wi-Fi is the viewer choosing mobile data for it. */
    fun resume(uri: String) {
        update(uri) { it.copy(job = it.job.copy(paused = false, mobileData = it.job.mobileData || it.state == DlState.WIFI), state = DlState.DOWNLOADING) }
        val h = synchronized(lock) { handles[uri] }
        if (h != null) {
            startService()
            // One it stopped on stays with the torrent, and it with that, until cleared.
            runCatching { h.swig().clear_error() }
            scope.launch { choose(uri, h) }
        } else _live.value.find { it.job.uri == uri }?.let { begin(it.job) }
    }

    fun cancel(uri: String) {
        val h = synchronized(lock) {
            _live.value = _live.value.filter { it.job.uri != uri }
            writeQueue(jobs())
            handles.remove(uri)
        }
        if (h != null) scope.launch { runCatching { session?.remove(h, SessionHandle.DELETE_FILES) } }
        settle()
    }

    fun delete(f: Finished) {
        runCatching { f.file.delete() }
        // Leaves no empty show folder behind.
        var dir = f.file.parentFile
        val root = keepDir().parentFile
        while (dir != null && dir != root && dir.name != "Watchly" && dir.listFiles().isNullOrEmpty()) {
            dir.delete()
            dir = dir.parentFile
        }
        History.drop(f.file.path, Services.engine)
        writeFinished(_finished.value.filter { it.path != f.path })
    }

    /* -------------------------------------------------------------- engine */

    /**
     * The streaming engine's tuning (see TorrentStream.ensureSession for what each one fixed):
     * libtorrent's defaults dial 30 peers a second with a 15s timeout and keep 500 requests
     * in flight, which left a download crawling at a fraction of what the swarm could give.
     */
    private fun ensureSession(): SessionManager = synchronized(lock) {
        session?.takeIf { it.isRunning }?.let { return it }
        val totalRam = runCatching {
            ActivityManager.MemoryInfo().also { (app.getSystemService(Context.ACTIVITY_SERVICE) as ActivityManager).getMemoryInfo(it) }.totalMem
        }.getOrDefault(Long.MAX_VALUE)
        val peers = if (totalRam < 3L * 1024 * 1024 * 1024) 80 else 200
        val settings = SettingsPack()
            .connectionsLimit(peers)
            .activeDhtLimit(88)
            .downloadRateLimit(0)
            .uploadRateLimit(0)
            .setInteger(settings_pack.int_types.torrent_connect_boost.swigValue(), peers)
            .setInteger(settings_pack.int_types.connection_speed.swigValue(), peers)
            .setInteger(settings_pack.int_types.peer_connect_timeout.swigValue(), 5)
            .setInteger(settings_pack.int_types.request_timeout.swigValue(), 20)
            .setBoolean(settings_pack.bool_types.strict_end_game_mode.swigValue(), false)
            .setInteger(settings_pack.int_types.max_out_request_queue.swigValue(), 1500)
            .setString(settings_pack.string_types.listen_interfaces.swigValue(), "0.0.0.0:0,[::]:0")
            .setString(settings_pack.string_types.dht_bootstrap_nodes.swigValue(), BOOTSTRAP)
            .setBoolean(settings_pack.bool_types.enable_dht.swigValue(), true)
            // Off, as when streaming: it tells everyone on the same Wi-Fi which torrent this is.
            .setBoolean(settings_pack.bool_types.enable_lsd.swigValue(), false)
            .setBoolean(settings_pack.bool_types.enable_upnp.swigValue(), true)
            .setBoolean(settings_pack.bool_types.enable_natpmp.swigValue(), true)
            .setBoolean(settings_pack.bool_types.announce_to_all_trackers.swigValue(), true)
            .setBoolean(settings_pack.bool_types.announce_to_all_tiers.swigValue(), true)
        // The DHT nodes from last time: a cold routing table spent the first minutes finding peers.
        val params = runCatching { if (sessionFile.exists()) SessionParams(sessionFile).also { it.setSettings(settings) } else null }.getOrNull()
            ?: SessionParams(settings)
        val s = SessionManager()
        s.start(params)
        s.startDht()
        session = s
        watchNetwork()
        s
    }

    private fun connectivity() = app.getSystemService(Context.CONNECTIVITY_SERVICE) as? ConnectivityManager

    private fun online() = runCatching { connectivity()?.activeNetwork != null }.getOrDefault(true)

    /** The network the sockets are on, and the one the trackers were last asked on: see TorrentStream.watchNetwork. */
    @Volatile private var onNetwork: android.net.Network? = null
    @Volatile private var askedOn: android.net.Network? = null
    private var watching = false

    /** Another network, or this one back: libtorrent isn't told by Android, and a download sat at 0 kB/s until the app was opened again. */
    private fun watchNetwork() {
        val cm = connectivity() ?: return
        if (watching) return
        onNetwork = cm.activeNetwork
        askedOn = onNetwork
        watching = runCatching {
            cm.registerDefaultNetworkCallback(object : ConnectivityManager.NetworkCallback() {
                override fun onAvailable(network: android.net.Network) {
                    if (network == onNetwork) return
                    onNetwork = network
                    runCatching { session?.reopenNetworkSockets() }
                    // A network that never says it works is asked anyway, a little later.
                    scope.launch { delay(5_000); askForPeers(network) }
                }

                override fun onCapabilitiesChanged(network: android.net.Network, caps: android.net.NetworkCapabilities) {
                    if (caps.hasCapability(android.net.NetworkCapabilities.NET_CAPABILITY_VALIDATED)) askForPeers(network)
                }
            })
        }.isSuccess
    }

    /** Trackers and DHT asked for peers on [network], once; then again shortly, for a tracker that still missed it. */
    private fun askForPeers(network: android.net.Network) {
        if (network != onNetwork || askedOn == network) return
        askedOn = network
        scope.launch {
            repeat(2) {
                val s = session?.takeIf { it.isRunning } ?: return@launch
                runCatching { SessionHandle(s.swig()).torrents() }.getOrNull().orEmpty().filter { it.isValid }.forEach { h ->
                    runCatching {
                        h.forceReannounce(0, -1, TorrentHandle.IGNORE_MIN_INTERVAL)
                        h.forceDHTAnnounce()
                    }
                }
                delay(10_000)
                if (network != onNetwork) return@launch
            }
        }
    }

    private fun hashOf(uri: String): Sha1Hash? = runCatching {
        val ec = error_code()
        val p = libtorrent.parse_magnet_uri(uri, ec)
        if (ec.value() != 0) null else Sha1Hash.parseHex(p.getInfo_hashes().get_best().to_hex())
    }.getOrNull()

    private fun begin(job: DownloadJob) {
        scope.launch {
            try {
                // Not for a paused one picked up at launch.
                if (running) startService()
                val s = ensureSession()
                val uri = if (SettingsStore.value.value.addTrackers) withTrackers(job.uri) else job.uri
                val dir = pieceDir()
                val h: TorrentHandle = if (uri.startsWith("magnet:", true)) {
                    val hash = hashOf(uri) ?: error("That magnet link could not be parsed")
                    if (s.find(hash)?.isValid != true) s.download(uri, dir, TorrentFlags.SEQUENTIAL_DOWNLOAD)
                    // Left in, a torrent nobody is waiting on fetches every file it has once its list comes.
                    fun drop() { s.find(hash)?.let { runCatching { s.remove(it, SessionHandle.DELETE_FILES) } } }
                    var found: TorrentHandle? = null
                    var tries = 0
                    while (tries < METADATA_SECONDS * 2) {
                        // No network is not a dead torrent: that time isn't counted, and it goes on when there is one.
                        if (online()) tries++
                        if (!isActive) return@launch
                        if (_live.value.none { it.job.uri == job.uri }) return@launch drop()
                        val h = s.find(hash)
                        if (h != null && h.isValid && h.status().hasMetadata()) {
                            found = h
                            break
                        }
                        delay(500)
                    }
                    if (found == null) drop()
                    found ?: error("No peers answered. The torrent may be dead, or the network is blocking BitTorrent.")
                } else {
                    val file = if (uri.startsWith("http", true)) File(app.cacheDir, "dl-${uri.hashCode()}.torrent").also { f -> URL(uri).openStream().use { i -> f.outputStream().use { i.copyTo(it) } } } else File(uri.removePrefix("file://"))
                    val ti = TorrentInfo(file)
                    s.download(ti, dir, null, Array(ti.files().numFiles()) { Priority.IGNORE }, null, TorrentFlags.SEQUENTIAL_DOWNLOAD)
                    s.find(ti.infoHash()) ?: error("Couldn't add that torrent")
                }
                // Paused means paused: an auto-managed torrent is resumed by the session's queue.
                runCatching { h.unsetFlags(TorrentFlags.AUTO_MANAGED) }
                // Added in order (the only flags the add takes); rarest-first unless asked.
                applyOrder(job.uri, h)
                // Cancelled as its file list came: cancel() had no handle to remove yet.
                val wanted = synchronized(lock) { _live.value.any { it.job.uri == job.uri }.also { if (it) handles[job.uri] = h } }
                if (!wanted) {
                    runCatching { s.remove(h, SessionHandle.DELETE_FILES) }
                    return@launch
                }
                choose(job.uri, h)
                poll()
            } catch (e: Exception) {
                Log.w(TAG, "download failed: ${e.message}")
                errors[job.uri] = e.message ?: "Couldn't start that download"
                update(job.uri) { it.copy(state = DlState.FAILED, error = errors[job.uri]) }
                settle()
            }
        }
    }

    private fun filesOf(ti: TorrentInfo): List<TorrentFile> {
        val fs = ti.files()
        return (0 until fs.numFiles()).map { i ->
            val path = fs.filePath(i)
            TorrentFile(i, path, fs.fileName(i), fs.fileSize(i), path.substringAfterLast('.', "").lowercase() in VIDEO, false)
        }
    }

    /** Episode order — S01E02 before S01E10 — whatever order the torrent lists its files in; anything else after, as listed. */
    private fun ord(name: String, index: Int): Long = parseEpisode(name)?.let { it.season * 10_000L + it.episode } ?: (100_000_000L + index)

    /** A season's videos, for the pack's full list — skipped ones included, so they can be put back. */
    private fun seasonVideos(job: DownloadJob, files: List<TorrentFile>): List<Int> =
        job.season?.let { s -> files.filter { it.isVideo && (parseEpisode(it.name)?.season == s || s in seasonsIn(it.path)) }.map { it.index } }.orEmpty()

    /**
     * Episodes arrive in order: the next one unsaved at the top priority, the two after it
     * a step down each, the rest of the wanted at the default; skipped and saved are ignored.
     */
    private fun prioritize(h: TorrentHandle, job: DownloadJob, files: List<TorrentFile>) {
        val order = job.files.filter { it !in job.saved && it in files.indices }.sortedBy { ord(files[it].name, it) }
        val prios = Array(files.size) { Priority.IGNORE }
        order.forEachIndexed { rank, i ->
            prios[i] = when (rank) {
                0 -> Priority.TOP_PRIORITY
                1 -> Priority.SIX
                2 -> Priority.FIVE
                else -> Priority.DEFAULT
            }
        }
        runCatching { h.prioritizeFiles(prios) }
    }

    /** Skip an episode of a pack, or put it back. A saved one stays saved either way. */
    fun setWanted(uri: String, index: Int, on: Boolean) {
        val before = _live.value.find { it.job.uri == uri }?.job
        fun nothingLeft(j: DownloadJob?) = j != null && j.files.all { it in j.saved }
        // The tick shows at once; the next poll would otherwise be up to two seconds away.
        update(uri) {
            it.copy(
                job = it.job.copy(
                    files = if (on) (it.job.files + index).distinct() else it.job.files - index,
                    skipped = if (on) it.job.skipped - index else (it.job.skipped + index).distinct(),
                ),
                files = it.files.map { f -> if (f.index == index) f.copy(wanted = on) else f },
            )
        }
        val h = synchronized(lock) { handles[uri] } ?: return
        scope.launch {
            val job = _live.value.find { it.job.uri == uri }?.job ?: return@launch
            val ti = runCatching { h.torrentFile() }.getOrNull() ?: return@launch
            prioritize(h, job, filesOf(ti))
        }
        // Everything still to come unticked: paused, not finished, or the row went with the episodes to pick from.
        val now = _live.value.find { it.job.uri == uri }?.job
        if (!on && now?.paused == false && nothingLeft(now)) pause(uri)
        if (on && before?.paused == true && nothingLeft(before)) resume(uri)
    }

    /** Which files this job wants, now the torrent has said what it holds. */
    /** Downloads already told about a program in their release: once each, not at every resume. */
    private val warnedRunnable = java.util.Collections.synchronizedSet(mutableSetOf<String>())

    private fun choose(uri: String, h: TorrentHandle) {
        val ti = runCatching { h.torrentFile() }.getOrNull() ?: return
        val job = _live.value.find { it.job.uri == uri }?.job ?: return
        val files = filesOf(ti)
        // A program in the release: never downloaded (only the videos are asked for), but said once, as it marks a fake.
        com.torrentviewer.core.runnableFiles(files.map { it.path }).let { runnable ->
            com.torrentviewer.core.runnableWarning(runnable)?.takeIf { warnedRunnable.add(uri) }?.let {
                android.util.Log.w(TAG, "release holds runnable file(s), never downloaded: ${runnable.joinToString()}")
                Services.watch.notes.tryEmit(it)
            }
        }
        val season = seasonVideos(job, files)
        val tagged = job.tags.mapNotNull { pickFile(files, it) }
        // Only for a film: a pack that names none of the episodes asked for had its biggest file saved as one of them.
        val asked = (job.files + season + tagged).distinct().ifEmpty { listOfNotNull(pickFile(files).takeIf { job.tags.isEmpty() && job.season == null || files.count { f -> f.isVideo } == 1 }) }
        if (asked.isEmpty()) {
            // Left in, it fetched everything it holds, for ever, with nothing here to stop it.
            synchronized(lock) { handles.remove(uri) }
            runCatching { session?.remove(h, SessionHandle.DELETE_FILES) }
            update(uri) { it.copy(state = DlState.FAILED, error = if (files.any { f -> f.isVideo }) "Couldn't find that episode in this torrent" else "No video in this torrent") }
            return
        }
        // The season and tags would bring back what was unticked; on a restart they did.
        val wanted = asked - job.skipped.toSet()
        // Said before, not after hours of it. Twice over: each is copied to Movies before the torrent's own goes.
        val fresh = wanted.filter { it !in job.saved && !File(pieceDir(), files[it].path).exists() }.sumOf { files[it].size }
        val need = if (sharesDisk()) fresh * 2 else fresh
        val free = pieceDir().usableSpace
        if (!job.paused && need > free) {
            // Kept, paused, with what it may already have: Resume comes back here and looks again.
            runCatching { h.pause() }
            update(uri) { it.copy(state = DlState.FAILED, error = "Not enough space — it needs ${bytes(need)} and ${bytes(free)} is free. Resume to try again.") }
            return
        }
        prioritize(h, job.copy(files = wanted), files)
        if (job.paused) runCatching { h.pause() } else runCatching { h.resume() }
        update(uri) { it.copy(job = it.job.copy(files = wanted), state = if (job.paused) DlState.PAUSED else DlState.DOWNLOADING) }
    }

    private fun onMetered(): Boolean {
        val cm = app.getSystemService(Context.CONNECTIVITY_SERVICE) as? ConnectivityManager ?: return false
        return runCatching { cm.isActiveNetworkMetered }.getOrDefault(false)
    }

    private fun poll() {
        synchronized(lock) {
            if (poller?.isActive == true) return
            poller = scope.launch {
                while (isActive) {
                    tick()
                    if (synchronized(lock) { handles.isEmpty() } && _live.value.none { it.state == DlState.RESOLVING }) break
                    delay(2000)
                }
                settle()
            }
        }
    }

    private fun tick() {
        val metered = wifiOnly && onMetered()
        for ((uri, h) in synchronized(lock) { handles.toMap() }) {
            val row = _live.value.find { it.job.uri == uri } ?: continue
            // Its copy failed: it waits for Resume.
            if (!h.isValid || row.state == DlState.FAILED) continue
            val ti = runCatching { h.torrentFile() }.getOrNull() ?: continue
            val job = row.job

            // Wi-Fi only: hold on mobile data, pick back up on Wi-Fi, unless told to carry on.
            val hold = metered && !job.mobileData && !job.paused
            if (hold && row.state != DlState.WIFI) runCatching { h.pause() }
            if (!hold && row.state == DlState.WIFI) runCatching { h.resume() }

            val st = runCatching { h.status() }.getOrNull() ?: continue
            val fs = ti.files()
            val progress = runCatching { h.fileProgress(TorrentHandle.PIECE_GRANULARITY) }.getOrNull()
            var saved = job.saved
            // libtorrent stops a torrent it can't write, a full phone above all, and the row said "Downloading 0 kB/s" for ever.
            var failed: String? = st.errorCode().takeIf { it.isError }?.let { "It stopped: ${it.message}. ${bytes(pieceDir().usableSpace)} is free. Resume to try again." }
            for (i in job.files) {
                if (i in saved || progress == null || i !in progress.indices) continue
                val size = fs.fileSize(i)
                if (size <= 0 || progress[i] < size) continue
                // Done: copy it out and keep the label it was downloaded under.
                val src = File(pieceDir(), fs.filePath(i))
                val dest = destOf(job, ti.name(), fs.filePath(i))
                try {
                    dest.parentFile?.mkdirs()
                    if (!(dest.exists() && dest.length() == size)) src.inputStream().use { input -> dest.outputStream().use { input.copyTo(it) } }
                    saved = saved + i
                    val label = if (job.files.size > 1) parseEpisode(fs.fileName(i))?.let { e -> "${job.titleName?.substringBefore(" · ") ?: ti.name()} · S%02dE%02d".format(e.season, e.episode) } ?: fs.fileName(i) else job.label
                    writeFinished(listOf(Finished(fs.fileName(i), size, System.currentTimeMillis(), dest.path, job.poster, label, job.imdb, job.kind)) + _finished.value.filter { it.path != dest.path })
                    Inbox.add(Note("dl:${dest.path}", "Download finished", label, System.currentTimeMillis(), DOWNLOADS_LINK))
                } catch (e: Exception) {
                    Log.w(TAG, "copy failed: ${e.message}")
                    runCatching { dest.delete() }
                    failed = "Downloaded, but couldn't be saved to Movies — it needs ${bytes(size)} free. Resume to try again."
                    break
                }
            }
            // Said, and stopped: tried again at every tick, a full phone copied the same film for ever. What was
            // fetched stays, for Resume; and so does the torrent, for Cancel to delete that with.
            failed?.let { why ->
                runCatching { h.pause() }
                update(uri) { it.copy(job = it.job.copy(saved = saved), state = DlState.FAILED, error = why, speed = 0) }
                continue
            }
            val all = filesOf(ti)
            // One saved: the next episode moves up to the top priority.
            if (saved != job.saved) prioritize(h, job.copy(saved = saved), all)
            // The pack in episode order, skipped episodes included so they can be put back.
            val files = (job.files + seasonVideos(job, all)).distinct().filter { it in all.indices }.sortedBy { ord(all[it].name, it) }
                .map { i -> DlFile(i, fs.fileName(i), fs.fileSize(i), progress?.getOrNull(i) ?: 0, i in saved, i in job.files) }
            val state = when {
                job.paused -> DlState.PAUSED
                hold -> DlState.WIFI
                else -> DlState.DOWNLOADING
            }
            update(uri) { it.copy(job = it.job.copy(saved = saved), state = state, files = files, speed = st.downloadPayloadRate(), peers = st.numPeers()) }

            // Everything wanted is out in Movies: the torrent's own copy can go.
            // As the row stands now, not before a copy that can take minutes: an episode added meanwhile went with
            // it. One just added is only a tag until [choose] has found its file, so the next tick decides.
            val finished = synchronized(lock) {
                val now = _live.value.find { it.job.uri == uri }?.job
                (now != null && !now.paused && now.tags == job.tags && now.season == job.season && now.files.isNotEmpty() && now.files.all { it in saved }).also {
                    if (it) {
                        handles.remove(uri)
                        _live.value = _live.value.filter { row -> row.job.uri != uri }
                        writeQueue(jobs())
                    }
                }
            }
            if (finished) runCatching { session?.remove(h, SessionHandle.DELETE_FILES) }
        }
        notifyProgress()
        // The last one running finished or failed beside a paused one, whose torrent keeps this going.
        if (!running) {
            if (DownloadService.instance != null || wake?.isHeld == true) stopService()
        } else if (online() && _live.value.any { it.state == DlState.RESOLVING || it.state == DlState.DOWNLOADING }) holdAwake()
        // Nothing can come now: the phone may sleep until there is a network again.
        else letSleep()
    }

    val running get() = _live.value.any { it.state == DlState.RESOLVING || it.state == DlState.DOWNLOADING || it.state == DlState.WIFI }

    /** Nothing running: let the service, the wake lock and the session go. */
    private fun settle() {
        if (running) return
        stopService()
        if (synchronized(lock) { handles.isEmpty() }) {
            val s = synchronized(lock) { session.also { session = null } }
            if (s != null) scope.launch {
                runCatching { s.saveState()?.let { sessionFile.writeBytes(it) } }
                runCatching { s.stop() }
            }
        }
    }

    /* ------------------------------------------------- service, notification */

    private const val CHANNEL = "downloads"
    const val NOTE_ID = 7

    private fun startService() {
        runCatching {
            val i = Intent(app, DownloadService::class.java)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) app.startForegroundService(i) else app.startService(i)
        }
        holdAwake()
    }

    private fun holdAwake() {
        if (wake?.isHeld != true) {
            wake = (app.getSystemService(Context.POWER_SERVICE) as PowerManager).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "watchly:downloads").apply {
                setReferenceCounted(false)
                acquire(6 * 60 * 60 * 1000L)
            }
        }
        if (wifiLock?.isHeld != true) runCatching {
            @Suppress("DEPRECATION")
            wifiLock = (app.getSystemService(Context.WIFI_SERVICE) as WifiManager).createWifiLock(WifiManager.WIFI_MODE_FULL_HIGH_PERF, "watchly:downloads").apply {
                setReferenceCounted(false)
                acquire()
            }
        }
    }

    private fun stopService() {
        // Not stopService(): stopped before it reached startForeground, a foreground service
        // crashes the app. One still starting sees nothing running and stops itself.
        DownloadService.instance?.stopSelf()
        letSleep()
        (app.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager).cancel(NOTE_ID)
        lastNote = ""
    }

    private fun letSleep() {
        runCatching { wake?.takeIf { it.isHeld }?.release() }
        runCatching { wifiLock?.takeIf { it.isHeld }?.release() }
    }

    fun notification(context: Context, title: String = "Downloading", text: String? = null, percent: Int = 0): Notification {
        val nm = context.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && nm.getNotificationChannel(CHANNEL) == null) {
            nm.createNotificationChannel(NotificationChannel(CHANNEL, "Downloads", NotificationManager.IMPORTANCE_LOW).apply { setShowBadge(false) })
        }
        // Straight to the Downloads screen, not whichever tab the app was left on.
        val open = context.packageManager.getLaunchIntentForPackage(context.packageName)?.apply {
            flags = Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP
            data = android.net.Uri.parse(DOWNLOADS_LINK)
        }
        val pi = PendingIntent.getActivity(context, 0, open, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
        // The service can outlive the screens, which load the words otherwise.
        com.torrentviewer.core.I18n.ensure(context)
        return NotificationCompat.Builder(context, CHANNEL)
            .setSmallIcon(android.R.drawable.stat_sys_download)
            .setContentTitle(com.torrentviewer.core.tr(title))
            .setContentText(text?.let { com.torrentviewer.core.tr(it) })
            .setProgress(100, percent, percent <= 0)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setContentIntent(pi)
            .setCategory(NotificationCompat.CATEGORY_PROGRESS)
            .build()
    }

    private fun notifyProgress() {
        val rows = _live.value.filter { it.state != DlState.PAUSED && it.state != DlState.FAILED }
        if (rows.isEmpty()) return
        val total = rows.sumOf { it.total }
        val percent = if (total > 0) (rows.sumOf { it.done } * 100 / total).toInt() else 0
        val rate = rows.sumOf { it.speed }
        val waiting = rows.all { it.state == DlState.WIFI }
        val title = (if (waiting) "Waiting for Wi-Fi" else "Downloading") + " · $percent%"
        val left = rows.sumOf { it.total - it.done }
        val eta = if (rate > 0 && left > 0) (left / rate).let { s -> if (s < 3600) "${s / 60 + 1}m left" else "${s / 3600}h ${s % 3600 / 60}m left" } else "— left"
        val text = "${speed(rate)} · $eta · " + if (rows.size > 1) "${rows.size} downloads" else rows.first().job.label
        val key = "$title|${rate / 25_000}|${rows.size}"
        if (key == lastNote) return
        lastNote = key
        (app.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager).notify(NOTE_ID, notification(app, title, text, percent))
    }
}

/** Keeps the process, and so the download, alive with the screen off and the app away. */
class DownloadService : Service() {
    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        // Restarted by the system after the process died: the queue picks itself back up.
        Services.init(applicationContext)
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val note = Downloads.notification(this)
        // Android 12+ refuses this to a service the system restarted with the app away; thrown on, it closed the app.
        runCatching {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) startForeground(Downloads.NOTE_ID, note, ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC)
            else startForeground(Downloads.NOTE_ID, note)
        }.onFailure {
            android.util.Log.w("Downloads", "not allowed in the foreground: ${it.message}")
            stopSelf()
            return START_NOT_STICKY
        }
        instance = this
        if (!Downloads.running) stopSelf()
        return START_STICKY
    }

    override fun onDestroy() {
        instance = null
        super.onDestroy()
    }

    companion object {
        /** Set once it is in the foreground — only then may it be stopped. */
        @Volatile
        var instance: DownloadService? = null
    }

    /** Android 15 caps a data-sync service at six hours a day, and kills an app still in the foreground after this. */
    override fun onTimeout(startId: Int, fgsType: Int) {
        stopForeground(STOP_FOREGROUND_REMOVE)
        stopSelf()
    }
}
