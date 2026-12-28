package com.torrentviewer.core

import android.app.ActivityManager
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Handler
import android.os.HandlerThread
import android.util.Log
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.launch
import org.libtorrent4j.AddTorrentParams
import org.libtorrent4j.AlertListener
import org.libtorrent4j.AnnounceEntry
import org.libtorrent4j.FileStorage
import org.libtorrent4j.PeerInfo
import org.libtorrent4j.Priority
import org.libtorrent4j.SessionHandle
import org.libtorrent4j.SessionManager
import org.libtorrent4j.SessionParams
import org.libtorrent4j.SettingsPack
import org.libtorrent4j.Sha1Hash
import org.libtorrent4j.TcpEndpoint
import org.libtorrent4j.TorrentFlags
import org.libtorrent4j.TorrentHandle
import org.libtorrent4j.TorrentInfo
import org.libtorrent4j.Vectors
import org.libtorrent4j.alerts.Alert
import org.libtorrent4j.alerts.AlertType
import org.libtorrent4j.alerts.BlockFinishedAlert
import org.libtorrent4j.alerts.HashFailedAlert
import org.libtorrent4j.swig.add_torrent_params
import org.libtorrent4j.swig.alert
import org.libtorrent4j.swig.error_code
import org.libtorrent4j.swig.libtorrent
import org.libtorrent4j.swig.address
import org.libtorrent4j.swig.ip_filter
import org.libtorrent4j.swig.peer_info_vector
import org.libtorrent4j.swig.settings_pack
import java.io.File
import java.net.URL
import java.util.BitSet
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicInteger
import java.util.zip.ZipInputStream

/*
 * The streaming engine, ported from the Expo build's TorrentStreamModule with the
 * phone-only parts (downloads, notifications, casting) removed. Every number below
 * was measured on that build; the reasoning lives in its git history.
 */

private const val TAG = "TorrentStream"

/** Public DHT bootstrap nodes — without these a cold session never finds peers. */
private const val BOOTSTRAP =
    "router.bittorrent.com:6881,router.utorrent.com:6881,dht.transmissionbt.com:6881,dht.libtorrent.org:25401"

/** Same categories qBittorrent asks for, minus the noisy *_log ones. */
private val ALERT_MASK = alert.error_notification
    .or_(alert.status_notification)
    .or_(alert.performance_warning)
    .or_(alert.tracker_notification)
    .or_(alert.peer_notification)
    .or_(alert.port_mapping_notification)
    .or_(alert.dht_notification)
    // One alert per 16KB block written: what lets a reader have a piece's blocks as they land.
    .let { if (SERVE_BLOCKS) it.or_(alert.block_progress_notification) else it }
    .to_int()

/** Attached to every torrent — many carry dead trackers or none. */
private val TRACKERS = listOf(
    "udp://tracker.opentrackr.org:1337/announce",
    "udp://open.stealth.si:80/announce",
    "udp://tracker.torrent.eu.org:451/announce",
    "udp://exodus.desync.com:6969/announce",
    "udp://open.demonii.com:1337/announce",
    "udp://explodie.org:6969/announce",
)

val VIDEO = setOf("mp4", "mkv", "avi", "mov", "m4v", "webm", "flv", "wmv", "mpg", "mpeg", "ts", "m2ts")

/** Text subtitle files libVLC can load as slaves. */
val SUBTITLE = setOf("srt", "ass", "ssa", "vtt")

/** A dialogue track is well under 200KB; anything past these is a mistake or a zip bomb. */
private const val MAX_SUBTITLE_BYTES = 2 * 1024 * 1024
private const val MAX_SUBTITLE_DOWNLOAD = 8 * 1024 * 1024
private const val MAX_ZIP_ENTRIES = 100

private fun java.io.InputStream.readCapped(limit: Int): ByteArray? {
    val out = java.io.ByteArrayOutputStream()
    val buf = ByteArray(16 * 1024)
    while (true) {
        val n = read(buf)
        if (n < 0) return out.toByteArray()
        if (out.size() + n > limit) return null
        out.write(buf, 0, n)
    }
}

/** The most peers on a television whose memory ran low mid-film: what it always had, and played fine with. */
private const val FEW_PEERS = 80

private const val MAX_CACHED_PEERS = 200

/** Container index at the end (Matroska Cues, MP4 moov): ~0.5% of the file, bounded. */
private fun tailBytesFor(size: Long) = (size / 200).coerceIn(2L * 1024 * 1024, 16L * 1024 * 1024)

/** Every container puts its header at byte 0. */
private const val HEAD_BYTES = 2L * 1024 * 1024

/**
 * How much of the start the player opens on. It reads where the index is from the first few KB and asks for exactly
 * that, 130KB in one film where the pre-roll's guess is 1MB, and it holds the picture back itself until it has enough
 * film ([startBufferMs]). Opening on [HEAD_BYTES] only put that wait after the first: 8s at 0.5MB/s. Calibration knob.
 */
private const val OPEN_BYTES = 256L * 1024

/**
 * Hand a reader the blocks of a piece as they are written, not the piece once it is whole and
 * hashed. A 4K remux has 8-16MB pieces: waiting for a whole one before the player saw a byte was
 * most of a slow start, and the player wants a few hundred KB of header first, then the index at
 * the far end. Nuvio's engine serves blocks this way. With it the player also opens on
 * [OPEN_BYTES] of header rather than a whole first piece.
 *
 * The cost: a block is only checked as part of its piece, so a corrupt one can reach the player
 * before the hash fails and it is fetched again — a glitch in the picture where there would have
 * been a wait. Testing knob: false is the old whole-piece behaviour throughout.
 */
private const val SERVE_BLOCKS = true

/** How much of the next episode's start [TorrentStream.prefetch] brings: a header and the first frames' worth. */
internal const val PREFETCH_HEAD_BYTES = 8L * 1024 * 1024

/** A .torrent describes the payload; past this it is the wrong file. */
private const val MAX_TORRENT_BYTES = 16L * 1024 * 1024

/** How far ahead of the reader pieces are told to hurry. Bytes, since piece sizes vary 100x. */
private const val WINDOW_BYTES = 32L * 1024 * 1024

/** How far ahead of each reader the torrent may fetch at all; everything else is IGNORE. */
private const val READAHEAD_BYTES = 128L * 1024 * 1024

/** The same buffers in seconds of playback, when the bitrate is known. */
private const val WINDOW_SECONDS = 15
private const val READAHEAD_SECONDS = 60
private const val READAHEAD_MAX = 768L * 1024 * 1024

/** Nothing at all arriving this long before the first frame: dead swarm or blocked network. */
private const val STALL_NO_DATA_MS = 90_000L
private const val SHAKE_INTERVAL_MS = 10_000L

/** Refuse to start below this much free space rather than dying on a write. */
private const val FREE_SPACE_MIN = 512L * 1024 * 1024

/** Kept behind each reader (at LOW) so a short rewind lands on data already paid for. */
private const val REWIND_BYTES = 32L * 1024 * 1024

/** Reader id for a seek the player has not made yet; real ids count up from zero. */
private const val SEEK_READER = -1L

/** A seek aim the player never followed with a connection is dropped after this long. */
private const val SEEK_AIM_MS = 30_000L

/** A reopened player reads this much of the head (header, then its 4MB read-ahead) before it seeks. */
private const val REOPEN_HEAD_BYTES = 16L * 1024 * 1024

/** A closed reader still counts this long — players hop between two spots in one file. */
private const val READER_LINGER_MS = 10_000L

/** After start, rush only as many pieces as the swarm finishes in this long. */
private const val REACH_SECONDS = 16L

/**
 * Blocked on one piece this long with peers connected: re-ask the swarm. At 20s the TV sat
 * out 20s more than once on a 4K film with 70 seeds, the piece one 16KB block short and that
 * block out with a single slow peer; the player's buffer holds only ~8s of 4K.
 */
private const val STUCK_PIECE_MS = 5_000L
/**
 * Every block of the piece is out with a peer, and it still isn't whole: re-ask this soon. A 25GB
 * remux has 16MB+ pieces, and nothing plays until one is finished, so one slow peer on a last block
 * holds up everything. Only blocks already out get asked for twice, so the cost is a few duplicate
 * 16KB blocks. Calibration knob: lower re-asks peers that were about to answer.
 */
private const val LAST_BLOCKS_MS = 1_500L
/**
 * Waiting this long on a piece with this few blocks to go, peers sitting on requests are dropped.
 * A backstop, for when focusing on the piece hasn't done it. Calibration knob: at 1.5s a seek went
 * from 91 peers to 38, took longer, and the blocks stayed where they were.
 */
private const val STALLED_AFTER_MS = 5_000L
/**
 * A piece this close to done is hanging on its last blocks. Calibration knob: at 32, a quarter of a
 * 2MB piece, every piece of a film the swarm could barely keep up with counted, and the read-ahead
 * was switched off for each one, so the next piece started from nothing.
 */
private const val LAST_BLOCKS = 8
/**
 * A kept start ([StartKits]) holds this much before where the film was left — this many seconds of it, within
 * the bounds — and this much after: the player reads ahead before its first picture. Calibration knobs: whole
 * pieces are kept, so with 16MB pieces each side rounds up to one or two of them.
 *
 * Behind by time, not a fixed 8MB: a resume opens at the index's keyframe before its spot, 15-21MB back on an
 * 8MB-piece HEVC film (~40s of it) and 5MB on a 2MB-piece one, and each replay waited 6-9s on that one piece.
 */
private const val START_BEHIND_SECONDS = 60L
private const val START_BEHIND_MIN = 16L * 1024 * 1024
private const val START_BEHIND_MAX = 64L * 1024 * 1024
private const val START_AHEAD_BYTES = 24L * 1024 * 1024
/** A playing film's kept start is checked this often, in poll ticks (0.5s each once playing): ~2s. Calibration knob. */
private const val START_CHECK_TICKS = 4

/** A resume's pre-roll starts this far before its spot, where the player's keyframe is. Calibration knobs. */
private const val START_LEAD_SECONDS = 20L
private const val START_LEAD_MIN = 4L * 1024 * 1024
private const val START_LEAD_MAX = 16L * 1024 * 1024

/** Left past this much of the file, it was watched: no start is kept. */
private const val START_WATCHED = 0.95
/** A reader this near the start is on the header, not the film; as much as the kept start holds of it. */
private const val ROLL_HEAD_KEEP = 8L * 1024 * 1024

/** How long a dropped peer stays out, so it isn't straight back with another block. */
private const val DROP_MS = 120_000L
/**
 * Waiting this long on a piece narrows the fetch to the rushed pieces alone. A reader only waits when
 * it has run out, so steady playback never gets here. Calibration knob.
 */
private const val STARVE_MS = 2_000L
/**
 * Having starved, the fetch stays narrow this long past the last wait. Let go with each piece that
 * landed, it opened to 64 pieces for the 2s until the next wait, the swarm spread over them, and the
 * zone flipped every couple of seconds. Calibration knob: longer holds a recovering swarm back.
 */
private const val NARROW_HOLD_MS = 10_000L
/** The longest the player is kept waiting for the release's own subtitle files once the film could open. Calibration knob. */
private const val SUBS_WAIT_MS = 5_000L
/** Subtitle files up to this go before the film itself: text is ~100KB, and pictures (VobSub) can run to megabytes. */
private const val SUBS_FIRST_BYTES = 512L * 1024

private const val REMOVE_WAIT_MS = 4_000
/** Between letting pieces go and freeing them: blocks of them already being read for a peer go out as they were. */
private const val LET_GO_MS = 300L

/**
 * The deadline of the file's index before the player opens, just behind the head's. A Matroska
 * file keeps its cues at the very end and the player reads them before its first picture, so at a
 * start that piece is the next wait after the header — the one a resume already fetches in pre-roll
 * (prerollTargets), where left until asked for it cost 10–12s. Calibration knob, not yet measured
 * for a fresh start: a thin swarm may want the head alone.
 */
private const val PREROLL_TAIL_MS = 1_500

/**
 * The end of the file fetched before the player opens, when nothing says where the index starts: a
 * Matroska file's cues sit in its last megabyte or two. It used to be the last piece alone, and with
 * pieces of 1MB or less the index began a piece or two before it — 11 of 60 starts in one phone's
 * log then waited 2–15s on a piece nobody had asked for. An MP4 says where its index is ([mp4Index]).
 */
private const val INDEX_BYTES = 2L * 1024 * 1024

/** The most of an MP4's up-front index the pre-roll goes after; past this it is not an index. */
private const val MOOV_MAX = 8L * 1024 * 1024

/** As much of the file's start as [mp4Index] is shown: the box after ftyp is within it. */
private const val SNIFF_BYTES = 64 * 1024

/**
 * A re-asked piece's deadline is this long before the stream started, and a millisecond earlier
 * with each re-ask: ahead of every deadline the zone set, all of which are after the start, and of
 * every piece re-asked before it. libtorrent only compares deadlines, so one in the past is fine.
 */
private const val KICK_AHEAD_MS = 60_000L

/**
 * Taken off the deadline of a piece the player can't go on without. Past 30s late, our libtorrent (player_waits, see
 * libtorrent/build.sh) looks for late blocks to ask a faster peer for every 20ms, not 100. Less than
 * [KICK_AHEAD_MS]: a stuck piece still goes first.
 */
private const val WAITED_ON_MS = 40_000

/** How long [TorrentStream.warm] waits for a magnet's file list before it leaves it to the play. */
private const val WARM_WAIT_MS = 30_000L

/** A page on show this long is being read, not passed by: more of its film is fetched. Calibration knob. */
private const val WARM_STAYED_MS = 5_000L

/**
 * A peer that dropped us or didn't answer is dialled again this many seconds later, times its failures. libtorrent
 * waits 60: with most of a tracker's list dead or full, the live ones missed in the first round were not tried
 * again until the film was a minute in. Peers dropped for holding up a piece stay out anyway ([DROP_MS]).
 * Calibration knob.
 */
private const val REDIAL_SECONDS = 10

/** libtorrent's error for a file, or its part file, ending before what was to be read of it. */
private const val TOO_SHORT = 23

/** How often to look for a torrent's metadata or handle while waiting on it. */
private const val AWAIT_STEP_MS = 50L

/** A new network that never says it works is asked for peers this long after it appeared. */
private const val NET_FALLBACK_MS = 6_000L

/** Asked again this long after, for a tracker whose name still didn't resolve the first time. */
private const val NET_RETRY_MS = 8_000L

/** How long after a network switch dropped peers are redialled without libtorrent's wait. */
private const val REDIAL_FREE_MS = 20_000L
private val REDIAL_TOKEN = Any()

class TorrentException(message: String, cause: Throwable? = null) : Exception(message, cause)

data class TorrentFile(
    val index: Int,
    val path: String,
    val name: String,
    val size: Long,
    val isVideo: Boolean,
    val isSubtitle: Boolean,
)

data class TorrentMeta(val name: String, val files: List<TorrentFile>)

data class Progress(
    /** 0–100 of the head buffer needed to start. */
    val buffer: Int,
    /** 0–100 of the torrent. */
    val progress: Float,
    /** Bytes per second. */
    val speed: Int,
    val seeds: Int,
    val peers: Int,
    val dhtNodes: Int,
    val state: String,
    /** How much of the wait for the picture is over, of 100, once [buffer] is full and the player opens. */
    val opens: Int = 50,
)

/** A film's kept start ([StartKits]), as Settings lists it. [playing]: in the session now, so it can't be cleared. */
data class KeptStart(val hash: String, val name: String, val bytes: Long, val savedAt: Long, val playing: Boolean)

/** [lanUrl]: the stream addressed for a Cast receiver, when the engine serves the network. */
data class Ready(val url: String, val name: String, val subtitleFiles: List<String>, val lanUrl: String? = null, val headers: Map<String, String> = emptyMap())

class PlayOptions(
    /** MB of the head buffered before the player gets the URL; the server blocks past it anyway. */
    val prepareMb: Int = 1,
    /** Where playback begins, 0–1 — buffering a head the viewer skips is dead time. */
    val startRatio: Double = 0.0,
    /** Bytes per second of the file, or 0; sizes the buffers in seconds rather than bytes. */
    val bitrate: Double = 0.0,
    /** MB of the file allowed on disk before it rolls over at the playhead. 0 = no cap. */
    val cacheCapMb: Int = 0,
)

/**
 * One libtorrent session, one stream at a time.
 *
 * `inspect` resolves a torrent's file list; `play` streams one file over a loopback
 * HTTP server that blocks on pieces that have not landed, and announces [ready]
 * once enough of the head (and the resume point) is in. Blocking calls — run them
 * off the main thread.
 */
class TorrentStream(
    private val context: Context,
    /** Incoming peers: the TV takes 6881, the phone 6882, Windows 51413 — a router forwards a port to one device. */
    private val port: Int = 6881,
    /** Serve the stream to the network too, so a Cast receiver can fetch it. The phone casts; the TV is the screen. */
    private val lan: Boolean = false,
) {
    /** (magnet, .torrent bytes or empty, info hash, file index, name) → a URL another engine serves the file on; null streams it here. */
    @Volatile var external: ((String, ByteArray, String, Int, String) -> String?)? = null
    /** Ends [external]'s stream. */
    @Volatile var externalStop: (() -> Unit)? = null
    /** The stream playing now is [external]'s. */
    @Volatile private var externalOn = false

    val progress = MutableStateFlow<Progress?>(null)
    val ready = MutableStateFlow<Ready?>(null)
    val errors = MutableSharedFlow<String>(extraBufferCapacity = 4)

    private val session = SessionManager()

    private var pollThread: HandlerThread? = null
    private var poller: Handler? = null
    private var server: LocalFileServer? = null

    private var info: TorrentInfo? = null
    private var handle: TorrentHandle? = null
    private var infoHashHex: String? = null
    /** The open torrent's, for a watch party's magnet. */
    val infoHash get() = infoHashHex
    private var fileIndex = -1
    private var firstPiece = 0
    private var lastPiece = 0
    /** Where the player will start reading — the resume point. Pre-roll aims here. */
    private var startPiece = 0
    /** The resume spot in the file, in bytes. */
    private var startOffset = 0L
    private var headPiece = 0
    private var tailPiece = 0
    /**
     * Where the index at the file's end starts, as far as is known: the pre-roll fetches from here on.
     * Past [lastPiece] when the index is known to be up front, and then the tail is never rushed.
     */
    private var indexPiece = 0
    /** Bytes of the file's start the player needs before it can do anything, when more than the header: an MP4's index up front. */
    private var headWant = 0L
    /** Bytes of the head [sniff] last looked at; [SNIFF_BYTES] once it is done. */
    private var sniffedBytes = 0
    private var ticks = 0
    private var readyAt = 0L
    private var lastDataAt = 0L
    private var lastShakeAt = 0L
    /** Last byte any reader asked for, kept after its socket closes (seeks, pauses). */
    @Volatile private var lastReaderAt = 0L
    /** This play's first read of the film after a resume — where the player really landed; below zero, none yet. */
    @Volatile private var resumeReadAt = -1L

    private var cacheCapBytes = 0L
    private var lastRollTick = -1000

    private var zoneStarts = emptyList<Int>()
    /**
     * One piece the last applyZone set to IGNORE, or -1. Wanted again means the
     * priorities were rewritten under us — the file-priority update from a fresh
     * add lands after the zone and wants the whole file. Seen on the phone: pieces
     * 0–45 in order at 5MB/s, every request slot full, and the last piece the
     * ready check needs never got one. Checked each tick, so the zone is put back.
     */
    private var zoneIgnored = -1
    private var zoneWidth = -1

    /**
     * Fetch the whole file, not just the minutes past the reader: everything outside the
     * readers' zones is wanted at low priority instead of ignored, and the cache stops
     * rolling (unless the disk runs low). For a thin swarm, or watching on to the end offline.
     */
    @Volatile
    var wholeFile = false
        set(value) {
            field = value
            // The mode lives in the piece priorities: the next tick rewrites them.
            zoneWidth = -1
        }
    private var zoneRushedTail = false
    /** Whether the last zone wanted the rest of the file too (Download ahead → Whole file). */
    private var zoneWhole = false
    private var windowPieces = 4
    private var prepareBytes = 3L * 1024 * 1024
    private var readaheadBytes = READAHEAD_BYTES
    /** Past the read-ahead at LOW ([spareBytes]): nothing near the playhead gives way for it. */
    private var spareAhead = READAHEAD_BYTES / 2
    private var announcedReady = false
    /** The picture is up: until then nothing far ahead is fetched. */
    @Volatile private var pictureUp = false
    /**
     * The player has run out of film, or nearly: the screen keeps this up to date. Only then does one late piece
     * get the whole swarm and slow peers get dropped. While the film runs every peer that sends is worth having.
     */
    @Volatile var playerShort = false
    /** What the viewer asked to have buffered first; 0 at the least there is, which is to start at once. */
    private var waitBytes = 0L
    private var peerSaveTick = 0
    private val deadlined = mutableSetOf<Int>()
    /**
     * Blocks written to disk in pieces not yet whole: torrent (its handle's id) → piece → blocks.
     * Filled by the alert thread and read by the server's; each BitSet is its own lock. Keyed by
     * torrent so a block that lands before play() has its handle is not lost, and so nothing left
     * from the torrent a roll removed is taken for the one it put back.
     */
    private val partial = ConcurrentHashMap<Long, ConcurrentHashMap<Int, BitSet>>()
    private var subtitleFiles = emptyList<String>()
    /** The pieces holding [subtitleFiles]: always wanted. */
    private var subPieces = emptySet<Int>()
    /** [subtitleFiles] by their place in the torrent. */
    private var subIndexes = emptyList<Int>()
    /** When the player could have opened but for the subtitle files; see [SUBS_WAIT_MS]. */
    private var subsWaitFrom = 0L
    /** Video + matching sidecar subs — the only files whose pieces are wanted. */
    private var wantedFiles = intArrayOf()

    /** Bumped on stop() so an in-flight play() does not put the torrent back. */
    @Volatile private var playGen = 0

    /** Byte offset each live HTTP reader is at, keyed by connection id. */
    private val readers = ConcurrentHashMap<Long, Long>()

    /** The bytes last fetched first for each reader: see [aim]. */
    private val aimed = ConcurrentHashMap<Long, LongRange>()
    /** What the pre-roll has asked for first, in order. */
    private var prerollFirst = emptyList<LongRange>()
    /** Where the index starts, or is guessed to; the file's size when it is up front. */
    private var indexFrom = 0L

    /** Server connections already open when [SEEK_READER] was set; one past these replaces it. */
    @Volatile private var seekAfter = 0L
    @Volatile private var seekSetAt = 0L
    /**
     * The piece [SEEK_READER] stands at while it is the resume spot seeded when the player opened,
     * or -1. Still a guess then, and still pre-roll: it keeps to the pre-roll's pieces until the
     * player gets there. Given a reader's whole zone and first rank, a resume spent 22s on four
     * header pieces while 75 pieces came in around piece 369 — and the player then went to 426.
     */
    @Volatile private var seedPiece = -1
    /** The seed the last applyZone narrowed, or -1. */
    private var zoneSeed = -1

    /** Readers that closed recently: connection id → (offset, closed at). */
    private val lately = ConcurrentHashMap<Long, Pair<Long, Long>>()

    private var blockingPiece = -1
    private var blockingSince = 0L
    /** Unlike blockingSince, not reset by the stuck-piece kick. */
    private var blockedFrom = 0L
    /** Peers disconnected for sitting on requests, and when; see [dropStalled]. */
    private val dropped = HashMap<String, Long>()
    /** While a roll has the torrent out of the session: the pieces still safe to read, so the player keeps going. */
    @Volatile private var rollHave: Set<Int>? = null
    /** The index pieces last logged as holding up the player. */
    private var lastIndexWait = emptyList<Int>()
    private var lastKickAt = 0L
    /** Re-asks this stream: see [KICK_AHEAD_MS]. */
    private var kicks = 0L
    /** When peers were last dropped: a hanging piece gets one drop per [STALLED_AFTER_MS], not one per re-ask. */
    private var lastDropAt = 0L
    /** The fetch stays narrow until then; see [NARROW_HOLD_MS]. */
    private var narrowUntil = 0L
    /** The width of the narrow fetch; see [steadyWidth]. */
    private var narrowWidth = 0

    /** Last metadata, valid only while its torrent is still in the session (see forgetMeta). */
    private var cachedUri: String? = null
    private var cached: TorrentInfo? = null

    /** The torrent inspect() added, left running so play() inherits its peers. */
    private var warm: TorrentHandle? = null

    /**
     * Piece data. Not cacheDir: Android sweeps cache directories when space runs low,
     * which would truncate the film mid-playback. Not external storage either: on phones
     * that is FUSE, which can't punch holes (EOPNOTSUPP), so the rolling cache couldn't
     * free in place. Same partition, so the same free space.
     */
    private val saveDir: File
        get() = File(context.filesDir, "torrents").apply { mkdirs() }

    /** Survives stop/restart: .torrent bytes, peer endpoints, DHT routing table. */
    private val cacheRoot: File get() = File(context.filesDir, "torrent-cache").apply { mkdirs() }

    /** On: a stopped film keeps its start on disk ([StartKits]); off, stop wipes everything as before. */
    @Volatile var keepStarts = false
    private val starts by lazy { StartKits(File(cacheRoot, "starts.json")) { saveDir } }

    /** How much all kept starts may take together: 1GB unless set — less on a TV, whose storage is small. */
    var keepStartsCap: Long
        get() = starts.cap
        set(value) {
            starts.cap = value
        }

    /** Every film's kept start, the newest first. Reads files: off the main thread. */
    fun keptStarts(): List<KeptStart> = runCatching {
        val playing = playingHash()
        starts.list().map { KeptStart(it.hash, it.name, it.bytes, it.savedAt, it.hash == playing) }
    }.getOrDefault(emptyList())

    /** Lets one film's kept start go, unless it is playing: its files are in the session. */
    fun clearStart(hash: String) {
        if (hash != playingHash()) runCatching { starts.remove(hash) }
    }

    /** Every kept start but the playing film's. */
    fun clearStarts() {
        val playing = playingHash()
        runCatching { starts.list().filter { it.hash != playing }.forEach { starts.remove(it.hash) } }
    }

    private fun playingHash(): String? = infoHashHex?.takeIf { handle?.isValid == true }
    private val metaDir: File get() = File(cacheRoot, "meta").apply { mkdirs() }
    private val peersDir: File get() = File(cacheRoot, "peers").apply { mkdirs() }
    private val importDir: File get() = File(cacheRoot, "imported").apply { mkdirs() }
    private val subsDir: File get() = File(cacheRoot, "subs").apply { mkdirs() }
    private val sessionFile: File get() = File(cacheRoot, "session.dat")

    init {
        // Nothing is kept between launches but the starts of films stopped part-way; whatever a crash or a kill left behind goes now.
        wipeStreamCache()
        // And of a film the app was closed over, all but its start: a stop would have cut the rest.
        runCatching { starts.trim() }
    }

    /* ---------------------------------------------------------------- API */

    /** Resolve metadata and list the files inside. Slow for cold magnets. */
    fun inspect(uri: String, timeoutSec: Int = 60): TorrentMeta {
        warmGen.incrementAndGet()
        val ti = resolve(uri, timeoutSec)
        cachedUri = uri
        cached = ti
        return metaOf(ti)
    }

    private fun metaOf(ti: TorrentInfo): TorrentMeta {
        val files = ti.files()
        val entries = (0 until files.numFiles()).map { i ->
            val path = files.filePath(i)
            val ext = path.substringAfterLast('.', "").lowercase()
            TorrentFile(i, path, files.fileName(i), files.fileSize(i), ext in VIDEO, ext in SUBTITLE)
        }
        log("inspect: ${ti.name()} — ${entries.size} file(s)")
        return TorrentMeta(ti.name(), entries)
    }

    /**
     * Aim the prefetch window at a point before anyone reads it — resuming an hour in
     * would otherwise fetch the head the player is about to seek past.
     */
    fun setPosition(ratio: Double) {
        val ti = info ?: return
        if (fileIndex < 0) return
        val size = ti.files().fileSize(fileIndex)
        if (size <= 0) return
        val offset = (size * ratio.coerceIn(0.0, 0.999)).toLong()
        // Before the put: pump() must never see the new aim paired with the old count.
        seekAfter = server?.connections() ?: 0L
        seekSetAt = System.currentTimeMillis()
        seedPiece = -1
        readers[SEEK_READER] = offset
        aim(SEEK_READER, offset)
        log("seek: aiming window at ${(ratio * 100).toInt()}% (byte $offset)")
    }

    /**
     * [setPosition] for the resume point, once the film has loaded and its real runtime is known —
     * unless the player is already reading past the header. ExoPlayer loads with the picture up at
     * its spot, so nothing followed the aim: it led for [SEEK_AIM_MS], 75 pieces from the picture on
     * one film, with the stuck-piece watchdog on a piece nobody read. Seen in 13 of 52 starts.
     */
    fun aimStart(ratio: Double) {
        if (readers.any { it.key != SEEK_READER && it.value >= REOPEN_HEAD_BYTES && pieceAt(it.value) < tailPiece }) return
        setPosition(ratio)
    }

    /** Pieces of another file of this torrent kept coming at LOW behind the one playing: see [prefetch]. */
    @Volatile private var prefetchPieces = IntArray(0)

    /**
     * The next episode of a season pack, coming while this one plays: its first [PREFETCH_HEAD_BYTES]
     * and its tail (the index) at LOW, behind everything the player is waiting for, so only bandwidth
     * the swarm has to spare goes to it. The next press of Next then starts from pieces already on
     * disk instead of a cold file: the header and index wait were most of a start. Gone with the next
     * play(), which wants one file and no other.
     */
    fun prefetch(index: Int) {
        val ti = info ?: return
        if (handle == null || index == fileIndex) return
        val files = ti.files()
        if (index < 0 || index >= files.numFiles()) return
        val size = files.fileSize(index)
        val pieceLen = ti.pieceLength().toLong().coerceAtLeast(1L)
        if (size <= 0) return
        val first = ti.mapFile(index, 0, 1).piece()
        val last = ti.mapFile(index, size - 1, 1).piece()
        val head = ((PREFETCH_HEAD_BYTES + pieceLen - 1) / pieceLen).toInt()
        val tail = ((tailBytesFor(size) + pieceLen - 1) / pieceLen).toInt()
        prefetchPieces = ((first..minOf(last, first + head - 1)) + (maxOf(first, last - tail + 1)..last)).distinct().toIntArray()
        // The file wanted too (at LOW, its other pieces left out), so libtorrent writes these into the file itself:
        // for a file not wanted it keeps them in its part file, and the next episode's play — wanting the file — found
        // it empty and fetched its kept head again (E50, 10s). Once written there they stay, whatever the file's priority.
        handle?.let { h ->
            runCatching {
                h.prioritizeFiles(Array(files.numFiles()) { i -> if (i == index) Priority.LOW else if (i in wantedFiles) Priority.DEFAULT else Priority.IGNORE })
                val prios = h.piecePriorities()
                for (p in first..last) if (p in prios.indices && p !in firstPiece..lastPiece) prios[p] = if (p in prefetchPieces) Priority.LOW else Priority.IGNORE
                h.prioritizePieces(prios)
            }
        }
        // Put in with the next zone, which is where the playing file's priorities are written.
        zoneWidth = -1
        log("prefetch: next file's first ${prefetchPieces.size} pieces (${files.fileName(index)})")
    }

    /**
     * A magnet's file list fetched now, while something else plays, so opening it later reads it from
     * disk (and its peers are already found) rather than asking the swarm. Blocking: off the main thread.
     */
    fun warmMeta(uri: String) {
        runCatching { inspect(uri, 20) }.onFailure { log("warm: $uri — ${it.message}") }
    }

    /** Bumped by every [warm], and by every open, play and stop: a warm-up still under way sees it isn't wanted. */
    private val warmGen = AtomicInteger()
    /** Stops under way: they wipe the stream folder, so nothing new may be put in it meanwhile. */
    private val stopping = AtomicInteger()

    /** Plays asked for: one still waiting for a stop gives way to a later one. */
    private val playAsked = AtomicInteger()

    /**
     * The release Play would open, made ready while the viewer is still reading about it: its peers found
     * and connected, its file list kept, and the file's header and index fetched, all a player needs to open:
     * more of it once the page has been on show a while, and on mobile data only then ([warmHead]). Play then
     * adopts the running torrent instead of starting from nothing.
     * Does nothing while something plays, or for a film whose start is kept already ([keepStarts]).
     * Blocking: off the main thread. Returns a token for [cool].
     *
     * @param gone the page it was for has closed: stop waiting for the file list.
     * @param shown the page is still on screen, so that staying on it counts.
     * @param pick the file to be played, of those in the torrent.
     */
    fun warm(uri: String, gone: () -> Boolean = { false }, shown: () -> Boolean = { true }, pick: (TorrentMeta) -> Int?): Int {
        val mine = warmGen.incrementAndGet()
        while (stopping.get() > 0 && mine == warmGen.get()) Thread.sleep(AWAIT_STEP_MS)
        runCatching { warmTorrent(uri, pick, shown) { mine == warmGen.get() && !gone() && handle == null && !externalOn && stopping.get() == 0 } }
            .onFailure { log("warm: ${it.message}") }
        return mine
    }

    /** Whether mobile data may be spent on a film not played yet. The app sets its own. */
    @Volatile var warmOnMobileData: () -> Boolean = { true }

    /** Lets go of what [warm] made ready, unless it was played or replaced since. */
    fun cool(token: Int) = synchronized(this) { if (token == warmGen.get() && handle == null) dropWarm(null) }

    /**
     * A magnet wants no file until it is told which: with its file list in, it asked for everything until the next look
     * at it, and what came of that went to libtorrent's part file. A piece only half there fails to move out of it
     * ("file too short") once the film is wanted, and the film's own file is then never written.
     */
    private fun magnetFlags() = TorrentFlags.SEQUENTIAL_DOWNLOAD.or_(TorrentFlags.DEFAULT_DONT_DOWNLOAD)

    /** Every look at the torrent is under the lock [dropWarm] takes: its metadata is freed with it. */
    private fun warmTorrent(uri: String, pick: (TorrentMeta) -> Int?, shown: () -> Boolean, wanted: () -> Boolean) {
        val clean = normalize(uri)
        val hex = infoHashOf(clean) ?: return
        if ((keepStarts && starts.has(hex)) || saveDir.usableSpace < FREE_SPACE_MIN * 2) {
            // The one before it still goes: without its file list it would fetch everything once that came.
            synchronized(this) { if (wanted()) dropWarm(null) }
            return
        }
        ensureSession()
        val known = loadMeta(clean)
        val hash = known?.infoHash() ?: Sha1Hash.parseHex(hex)
        val since = System.currentTimeMillis()
        val h = synchronized(this) {
            if (!wanted()) return
            dropWarm(hex)
            if (session.find(hash) == null) {
                if (known != null) addKeeping(known, Array(known.files().numFiles()) { Priority.IGNORE }, loadPeers(hex), emptyList())
                else session.download(clean, saveDir, magnetFlags())
            }
            val added = awaitHandle(hash) ?: return
            warm = added
            askAround(added, clean)
            added
        }
        var wants: Array<Priority>? = null
        while (wants == null) {
            if (System.currentTimeMillis() - since > WARM_WAIT_MS) {
                // Not left waiting: its file list landing later, with nobody to say which file, it fetches them all.
                synchronized(this) { if (wanted()) dropWarm(null) }
                return
            }
            Thread.sleep(AWAIT_STEP_MS)
            synchronized(this) {
                if (!wanted()) return
                if (h.status().hasMetadata()) wants = warmPieces(h, hex, pick, stayed = false)
            }
        }
        log("warm: $hex known in ${System.currentTimeMillis() - since}ms, fetching ${wants.count { it != Priority.IGNORE }} piece(s)")
        settle(h, wants, wanted)

        while (System.currentTimeMillis() - since < WARM_STAYED_MS) {
            if (!shown()) return
            Thread.sleep(AWAIT_STEP_MS)
        }
        val more = synchronized(this) {
            if (!wanted() || !shown()) return
            warmPieces(h, hex, pick, stayed = true)
        } ?: return
        log("warm: $hex still on show, fetching ${more.count { it != Priority.IGNORE }} piece(s)")
        settle(h, more, wanted)
    }

    private fun settle(h: TorrentHandle, wants: Array<Priority>, wanted: () -> Boolean) {
        // The files' priorities land after the pieces' and want the whole file again (see zoneIgnored): put back while they settle.
        repeat(10) {
            Thread.sleep(200)
            synchronized(this) {
                if (!wanted()) return
                val now = h.piecePriorities()
                if (now.size == wants.size && now.indices.any { now[it] != Priority.IGNORE && wants[it] == Priority.IGNORE }) h.prioritizePieces(wants)
            }
        }
    }

    /** Keeps the file list, and wants the start and index of the file to be played, as much as [warmHead] says. */
    private fun warmPieces(h: TorrentHandle, hex: String, pick: (TorrentMeta) -> Int?, stayed: Boolean): Array<Priority>? {
        val ti = h.torrentFile()?.takeIf { it.isValid } ?: return null
        if (!File(metaDir, "$hex.torrent").exists()) asTorrentFile(ti).takeIf { it.isNotEmpty() }?.let { persistMeta(hex, it) }
        val files = ti.files()
        val head = warmHead(metered(), stayed, warmOnMobileData())
        val index = if (head == 0L) null else pick(metaOf(ti))?.takeIf { it in 0 until files.numFiles() && files.fileSize(it) > 0 }
        val wants = Array(ti.numPieces()) { Priority.IGNORE }
        var order = emptyList<Int>()
        if (index != null) {
            val size = files.fileSize(index)
            fun pieceOf(offset: Long) = ti.mapFile(index, offset.coerceIn(0, size - 1), 1).piece()
            // As much as the next episode gets: an MP4 with its index up front opens on all of that, 7.5MB in one film.
            order = ((pieceOf(0)..pieceOf(head - 1)) + (pieceOf(size - INDEX_BYTES)..pieceOf(size - 1))).distinct()
            order.forEach { wants[it] = Priority.DEFAULT }
        }
        h.unsetFlags(TorrentFlags.SEQUENTIAL_DOWNLOAD)
        h.prioritizeFiles(Array(files.numFiles()) { if (it == index) Priority.DEFAULT else Priority.IGNORE })
        h.prioritizePieces(wants)
        // In a hurry too, or slow peers sit on them: only a piece with a deadline is asked of a faster peer as well.
        // Set again by play(), which clears these.
        if (index != null) {
            val size = files.fileSize(index)
            fetchFirst(h, files, index, maxOf(0L, size - INDEX_BYTES / 2) until size)
            fetchFirst(h, files, index, 0L until HEAD_BYTES)
        }
        order.forEachIndexed { i, p -> h.setPieceDeadline(p, i * 300 - WAITED_ON_MS) }
        return wants
    }

    /** These bytes of file [index] before anything asked for so far, and before the rest of their pieces. */
    private fun fetchFirst(h: TorrentHandle, files: FileStorage, index: Int, bytes: LongRange) {
        val end = minOf(bytes.last + 1, files.fileSize(index))
        firstBlocks(files.fileOffset(index) + bytes.first, end - bytes.first, files.pieceLength().toLong())
            .asReversed().forEach { (piece, first) -> h.setPieceDeadline(piece, first) }
    }

    /** A reader is at [offset]: what it reads next comes first. Once per [HEAD_BYTES] of it, as this is asked on every read. */
    private fun aim(id: Long, offset: Long) {
        if (aimed[id]?.contains(offset) == true) return
        val h = handle ?: return
        val files = info?.files() ?: return
        val bytes = offset until offset + HEAD_BYTES
        aimed[id] = bytes
        runCatching { fetchFirst(h, files, fileIndex, bytes) }
    }

    /** Mobile data, or a hotspot: not to be spent on what may never be watched. Unknown counts as metered. */
    private fun metered(): Boolean =
        runCatching { context.getSystemService(android.net.ConnectivityManager::class.java).isActiveNetworkMetered }.getOrDefault(true)

    /** Every tracker there is to ask — ours and the magnet's own, which a torrent added from its file list lacks — and the DHT, now. */
    private fun askAround(h: TorrentHandle, uri: String) {
        val existing = runCatching { h.trackers().map { it.url() } }.getOrDefault(emptyList())
        (TRACKERS + trackersOf(uri)).distinct().filterNot { it in existing }.forEach { runCatching { h.addTracker(AnnounceEntry(it)) } }
        h.forceReannounce()
        h.forceDHTAnnounce()
    }

    /** The player is blocked on a piece that has not arrived — a seek now would wait on it. */
    fun starved(): Boolean = server?.starved() == true

    /** Connections the player has opened to the stream so far. */
    fun connections(): Long = server?.connections() ?: 0L

    /** @param resumeFraction how far into the file playback was left, for the start kept of it ([keepStarts]). */
    fun stop(resumeFraction: Double? = null) {
        stopping.incrementAndGet()
        try {
            stopNow(resumeFraction)
        } finally {
            stopping.decrementAndGet()
        }
    }

    /** [stop], off this thread. Counted from now, so a play asked for next waits for it ([play]). */
    fun stopLater(resumeFraction: Double? = null) {
        stopping.incrementAndGet()
        AppScope.launch(Dispatchers.IO) {
            try {
                stopNow(resumeFraction)
            } finally {
                stopping.decrementAndGet()
            }
        }
    }

    /** A film's torrent is here, played or being let go of. */
    val streaming get() = handle != null || externalOn

    /** One at a time: a second one is asked for so that what follows it is not cleared by the first. */
    private val stopLock = Any()

    private fun stopNow(resumeFraction: Double?) = synchronized(stopLock) {
        playGen++
        warmGen.incrementAndGet()
        externalOn = false
        runCatching { externalStop?.invoke() }
        val h = handle?.takeIf { it.isValid }
        handle = null
        // Where the player was reading, taken before the server's shutdown lets every reader go.
        val playingAt = playingNow()
        // Readers and the poll thread both look into the torrent's metadata, which the
        // removal below frees: stop them first, or a tick in flight reads freed memory.
        server?.stop()
        server = null
        stopPolling()
        if (h != null) {
            runCatching { h.unsetFlags(TorrentFlags.AUTO_MANAGED) }
            runCatching { h.pause() }
            // Read before the removal frees the metadata it comes from.
            val start = runCatching { planStart(h, resumeFraction, playingAt) }.onFailure { log("start: not kept — ${it.message}") }.getOrNull()
            info?.let { ti ->
                runCatching { h.prioritizeFiles(Array(ti.files().numFiles()) { Priority.IGNORE }) }
                runCatching { h.prioritizePieces(Array(ti.numPieces()) { Priority.IGNORE }) }
            }
            runCatching { if (start != null) session.remove(h) else session.remove(h, SessionHandle.DELETE_FILES) }
            // Cached metadata may be a view onto this torrent's memory.
            forgetMeta()
            start?.let { runCatching { keepStart(it) }.onFailure { e -> log("start: not kept — ${e.message}") } }
        }
        teardown()
        wipeStreamCache()
        progress.value = null
        ready.value = null
        log("stop: stream removed")
    }

    /** App going away: drop the pieces, keep the DHT table for a warm next launch. */
    fun shutdown() = synchronized(stopLock) {
        warmGen.incrementAndGet()
        teardown()
        wipeStreamCache()
        persistSession()
        if (session.isRunning) session.stop()
    }

    /** Take a private copy of a content:// source; returns a path that keeps working. */
    fun importSource(uri: String): String {
        if (!uri.startsWith("content://", true)) return uri
        val parsed = Uri.parse(uri)
        val dest = File(importDir, "${uri.hashCode().toUInt().toString(16)}.torrent")
        if (dest.exists() && dest.length() > 0) return dest.absolutePath
        runCatching { context.contentResolver.takePersistableUriPermission(parsed, Intent.FLAG_GRANT_READ_URI_PERMISSION) }
        try {
            context.contentResolver.openInputStream(parsed).use { input ->
                requireNotNull(input) { "nothing to read" }
                dest.outputStream().use { input.copyTo(it) }
            }
        } catch (e: SecurityException) {
            dest.delete()
            throw TorrentException("The app that shared this file did not grant access to it.", e)
        } catch (e: Exception) {
            dest.delete()
            throw TorrentException("Could not read the shared file: ${e.message}", e)
        }
        log("import: copied ${dest.length()} bytes to ${dest.name}")
        return dest.absolutePath
    }

    /**
     * Fetch an external subtitle — a bare .srt or a zip holding one — and return a
     * path libVLC can open. Only the bytes of a subtitle entry are ever written, under
     * our own name, so an entry called "../../x" cannot escape the folder.
     */
    fun saveSubtitle(url: String, name: String): String {
        val safe = name.replace(Regex("[^A-Za-z0-9._-]"), "_").take(60).ifBlank { "sub" }
        // A folder for each address: two subtitles by one name ("EN_") were one file, and a film showed another's.
        val home = File(subsDir, url.hashCode().toUInt().toString(16)).apply { mkdirs() }
        val connection = URL(url).openConnection().apply {
            connectTimeout = 15_000
            readTimeout = 30_000
        }
        val bytes = connection.getInputStream().use { it.readCapped(MAX_SUBTITLE_DOWNLOAD) }
            ?: throw TorrentException("That subtitle download is far too large to be one")
        if (bytes.size < 4) throw TorrentException("Subtitle download was empty")

        // "PK" is a zip; anything else is the subtitle itself, named for its format.
        if (bytes[0] != 0x50.toByte() || bytes[1] != 0x4B.toByte()) {
            val head = String(bytes, 0, minOf(bytes.size, 512), Charsets.UTF_8).trimStart('﻿')
            val ext = when {
                head.startsWith("WEBVTT") -> "vtt"
                head.contains("[Script Info]", ignoreCase = true) -> "ass"
                else -> "srt"
            }
            return File(home, "$safe.$ext").also { it.writeBytes(bytes) }.absolutePath
        }
        ZipInputStream(bytes.inputStream()).use { zip ->
            var entry = zip.nextEntry
            var scanned = 0
            while (entry != null && scanned < MAX_ZIP_ENTRIES) {
                scanned++
                val ext = entry.name.substringAfterLast('.', "").lowercase()
                if (!entry.isDirectory && ext in SUBTITLE) {
                    val body = zip.readCapped(MAX_SUBTITLE_BYTES)
                        ?: throw TorrentException("That subtitle unpacks to something far too big")
                    val dest = File(home, "$safe.$ext")
                    dest.writeBytes(body)
                    log("subtitle: ${entry.name} → ${dest.name} (${body.size}B)")
                    return dest.absolutePath
                }
                entry = zip.nextEntry
            }
        }
        throw TorrentException("No subtitle file inside the archive")
    }

    /** Drop downloaded subtitles when their library row goes. Paths outside subs/ are ignored. */
    fun deleteSubtitles(paths: List<String>) {
        val dir = subsDir.absolutePath + File.separator
        for (path in paths) File(path).takeIf { it.absolutePath.startsWith(dir) }?.let {
            it.delete()
            // Its own folder, now empty; one that isn't stays.
            it.parentFile?.delete()
        }
    }

    /* ------------------------------------------------------------- session */

    private val alerts = object : AlertListener {
        private var peersSeen = 0

        /** null means every alert — filtering by swig ids here silently matches nothing. */
        override fun types(): IntArray? = null

        override fun alert(alert: Alert<*>) {
            when (alert.type()) {
                AlertType.PEER_CONNECT -> if (++peersSeen <= 5) log("peer connected (#$peersSeen)")
                AlertType.DHT_BOOTSTRAP,
                AlertType.LISTEN_SUCCEEDED,
                AlertType.LISTEN_FAILED,
                AlertType.TRACKER_REPLY,
                AlertType.TRACKER_ERROR,
                AlertType.TRACKER_WARNING,
                AlertType.METADATA_RECEIVED,
                AlertType.TORRENT_ERROR,
                // Whether UPnP / NAT-PMP actually opened the port on the router — incoming peers depend on it.
                AlertType.PORTMAP,
                AlertType.PORTMAP_ERROR,
                AlertType.FILE_ERROR,
                AlertType.PERFORMANCE -> log("libtorrent: ${alert.message()}")
                AlertType.BLOCK_FINISHED -> (alert as? BlockFinishedAlert)?.let { noteBlock(it) }
                AlertType.HASH_FAILED -> {
                    // Its blocks are thrown away and fetched again; they are not on disk to read.
                    (alert as? HashFailedAlert)?.let { failed ->
                        runCatching { partial[failed.handle().swig().id()]?.remove(failed.pieceIndex()) }
                    }
                    log("libtorrent: ${alert.message()}")
                }
                else -> Unit
            }
        }
    }

    /**
     * Start the session — DHT bootstrap, port mapping — ahead of the first play, so a cold
     * magnet is not also waiting on an empty routing table. Blocking; call it off the main thread.
     */
    fun warmUp() = runCatching { ensureSession() }

    // Synchronized: a warm-up and a first play may both arrive here at once.
    @Synchronized
    private fun memory(): ActivityManager.MemoryInfo? = runCatching {
        ActivityManager.MemoryInfo().also { (context.getSystemService(Context.ACTIVITY_SERVICE) as ActivityManager).getMemoryInfo(it) }
    }.getOrNull()

    /** On a device short of memory: the peers it may have now, [FEW_PEERS] once it ran low. 0 elsewhere. */
    private var tightPeers = 0

    private fun ensureSession() {
        if (session.isRunning) return

        // Peers cost native memory: a 2GB television with 200 connections and a 4K
        // decoder gets killed mid-film. ponytail: two brackets, not a curve.
        val totalRam = memory()?.totalMem ?: Long.MAX_VALUE
        val tight = totalRam < 3L * 1024 * 1024 * 1024
        // Most seeds give 50-100kB/s each, so 100Mbps takes a couple of hundred of them sending; dials in
        // flight come out of the same number. "6GB" phones report a little over 5.
        // 80 gave a television 13MB/s at best on a line that gives a phone several times that.
        val peers = if (tight) 150 else if (totalRam < 5L * 1024 * 1024 * 1024) 200 else 300
        tightPeers = if (tight) peers else 0
        if (tight) log("device has ${totalRam / 1024 / 1024}MB RAM — limiting to $peers peers")

        val settings = SettingsPack()
            .connectionsLimit(peers)
            .activeDhtLimit(88)
            .downloadRateLimit(0)
            .uploadRateLimit(0)
            .setInteger(settings_pack.int_types.alert_mask.swigValue(), ALERT_MASK)
            .setBoolean(settings_pack.bool_types.announce_to_all_trackers.swigValue(), true)
            .setBoolean(settings_pack.bool_types.announce_to_all_tiers.swigValue(), true)
            // Dial everything at once instead of 30 peers a second.
            // One byte in libtorrent: past 255 it wraps round to a small number.
            .setInteger(settings_pack.int_types.torrent_connect_boost.swigValue(), minOf(peers, 255))
            .setInteger(settings_pack.int_types.connection_speed.swigValue(), peers)
            .setInteger(settings_pack.int_types.min_reconnect_time.swigValue(), REDIAL_SECONDS)
            // By default libtorrent holds TCP peers back to leave room for uTP ones, as soon as one uTP peer
            // dials in. We dial over TCP alone, so nearly all of a film comes that way: never held back.
            .setInteger(settings_pack.int_types.mixed_mode_algorithm.swigValue(), settings_pack.bandwidth_mixed_algo_t.prefer_tcp.swigValue())
            // Dials in flight count against the connections limit, and most tracker peers
            // are dead: at 10s the phone tried ~200 a cycle and sat at 6-16 peers for 30s
            // with 400 in hand. A live peer answers within 5s even after two lost SYNs, so
            // this doubles the dial rate without raising the RAM bracket above.
            // 3s, as Nuvio's engine dials: 5s kept a slot on a dead peer for longer than it pays.
            .setInteger(settings_pack.int_types.peer_connect_timeout.swigValue(), 3)
            // TCP out: uTP backs off whenever the line is busy, and costs a phone more CPU.
            .setBoolean(settings_pack.bool_types.enable_outgoing_utp.swigValue(), false)
            // Slow peers must not book a whole piece the player is about to block on; at 0 no
            // peer books one, so every piece is shared among those that have it.
            .setInteger(settings_pack.int_types.whole_pieces_threshold.swigValue(), 0)
            // Priorities from the first block on. Until 4 pieces are in, libtorrent picks at random among all that
            // is wanted, spare ones too, and then has every peer finish what it picked: in one start out of four
            // of our tests the first 4MB piece was not begun until another was done.
            .setInteger(settings_pack.int_types.initial_picker_threshold.swigValue(), 0)
            // Re-request an unanswered block after 4s, not 60. A ceiling: libtorrent times each
            // peer by its own replies. At 20s the phone sat on 255 of 256 blocks for 20s, twice
            // in one start, at 150kB/s with fifteen seeds idle.
            .setInteger(settings_pack.int_types.request_timeout.swigValue(), 4)
            // An idle peer may also ask for the last blocks of a piece another peer is
            // sitting on. With strict end-game a 16MB piece of a 4K remux waited 20s on one
            // block (141 of 142 done) while seventy peers had nothing to do — the stalls,
            // and most of a two-minute start. The cost is a few duplicate 16KB blocks.
            .setBoolean(settings_pack.bool_types.strict_end_game_mode.swigValue(), false)
            // "max outstanding piece requests reached", logged every second at 6-7MB/s: the
            // default queue of 500 is too shallow for distant fast seeds.
            .setInteger(settings_pack.int_types.max_out_request_queue.swigValue(), 1500)
            // Keep a second of requests at each peer, not three: an urgent block joins the back
            // of that queue. After a seek at 5-6MB/s, piece 951 went 387, 389, 390 of 512 blocks
            // in 10s and took 24s, while peers worked through the read-ahead booked before it.
            .setInteger(settings_pack.int_types.request_queue_time.swigValue(), 1)
            // A fast line fills the read-ahead in seconds, and with every wanted piece done
            // libtorrent calls the torrent finished and drops its seeds as "redundant": on
            // the TV, 36 seeds at 6.9MB/s became 0 and 5kB/s just as the zone moved on.
            .setBoolean(settings_pack.bool_types.close_redundant_connections.swigValue(), false)
            .setString(settings_pack.string_types.listen_interfaces.swigValue(), "0.0.0.0:$port,[::]:$port")
            .setString(settings_pack.string_types.dht_bootstrap_nodes.swigValue(), BOOTSTRAP)
            .setBoolean(settings_pack.bool_types.enable_dht.swigValue(), true)
            .setBoolean(settings_pack.bool_types.enable_lsd.swigValue(), true)
            .setBoolean(settings_pack.bool_types.enable_upnp.swigValue(), true)
            .setBoolean(settings_pack.bool_types.enable_natpmp.swigValue(), true)

        val params = try {
            if (sessionFile.exists()) SessionParams(sessionFile).also { it.setSettings(settings) } else SessionParams(settings)
        } catch (e: Exception) {
            log("session: bad cache, starting cold (${e.message})")
            SessionParams(settings)
        }
        session.addListener(alerts)
        session.start(params)
        session.startDht()
        log("session started, dht bootstrapping")
        watchNetwork()
    }

    /** The network the sockets are on; null until the first is seen. */
    @Volatile private var onNetwork: android.net.Network? = null
    private var netWatch: android.net.ConnectivityManager.NetworkCallback? = null

    /** The network the trackers were last asked on, so each new one is asked once it works. */
    @Volatile private var askedOn: android.net.Network? = null
    private val netHandler by lazy { Handler(android.os.Looper.getMainLooper()) }

    /**
     * Wi-Fi to mobile data mid-film: every peer was talking to the old address, and Android hides
     * the change from libtorrent, which waited out each dead connection before dialling again —
     * the speed fell away and only crept back. Told at once, it reopens its sockets; the trackers
     * and the DHT are asked for peers once the new network works. Asked the moment it appeared,
     * its DNS wasn't up yet: every tracker failed "Host not found", backed off, and the film sat
     * on one peer at 56kB/s for 25s.
     */
    private fun watchNetwork() {
        if (netWatch != null) return
        val cm = context.getSystemService(android.net.ConnectivityManager::class.java) ?: return
        val cb = object : android.net.ConnectivityManager.NetworkCallback() {
            override fun onAvailable(network: android.net.Network) {
                val was = onNetwork
                onNetwork = network
                if (was == null) askedOn = network
                if (was == null || was == network || !session.isRunning) return
                log("network changed — reopening sockets, redialling known peers at once")
                redialFreely()
                runCatching { session.reopenNetworkSockets() }
                // A network that never says it is validated (some carriers) is asked anyway, a little later.
                netHandler.postDelayed({ askForPeers(network, "no word it works, asking anyway") }, NET_FALLBACK_MS)
            }

            override fun onCapabilitiesChanged(network: android.net.Network, caps: android.net.NetworkCapabilities) {
                if (caps.hasCapability(android.net.NetworkCapabilities.NET_CAPABILITY_VALIDATED)) askForPeers(network, "new network works")
            }
        }
        runCatching { cm.registerDefaultNetworkCallback(cb) }.onSuccess { netWatch = cb }
    }

    /** Trackers and DHT asked for peers on [network], once; then again shortly, for a tracker that still missed it. */
    private fun askForPeers(network: android.net.Network, why: String) {
        if (network != onNetwork || askedOn == network || !session.isRunning) return
        askedOn = network
        log("$why — asking for peers again")
        reannounce()
        netHandler.postDelayed({ if (onNetwork == network) reannounce() }, NET_RETRY_MS)
    }

    /** libtorrent's own wait before redialling a peer, put back once the switch is over. */
    @Volatile private var reconnectWait = -1

    /**
     * libtorrent won't redial a peer it was connected to for (failures + 1) × 60s, and a switch
     * drops every one at once: 84 seeds at 16MB/s became 3 at under 1MB/s, and they all came back
     * a minute later. For a short while after a switch they are dialled straight away; then the wait
     * returns, so a slow peer dropped for holding up a piece isn't rung again the next second.
     */
    private fun redialFreely() {
        val key = settings_pack.int_types.min_reconnect_time.swigValue()
        runCatching {
            if (reconnectWait < 0) reconnectWait = session.settings().getInteger(key)
            session.applySettings(SettingsPack().setInteger(key, 0))
        }
        netHandler.removeCallbacksAndMessages(REDIAL_TOKEN)
        netHandler.postAtTime({
            if (session.isRunning) runCatching { session.applySettings(SettingsPack().setInteger(key, reconnectWait)) }
        }, REDIAL_TOKEN, android.os.SystemClock.uptimeMillis() + REDIAL_FREE_MS)
    }

    private fun reannounce() {
        handle?.takeIf { it.isValid }?.let { h ->
            runCatching {
                h.forceReannounce(0, -1, TorrentHandle.IGNORE_MIN_INTERVAL)
                h.forceDHTAnnounce()
            }
        }
    }

    private fun persistSession() {
        if (!session.isRunning) return
        runCatching { session.saveState()?.let { sessionFile.writeBytes(it) } }
            .onFailure { Log.w(TAG, "session save failed", it) }
    }

    /* ------------------------------------------------------------ metadata */

    private fun resolve(uri: String, timeoutSec: Int): TorrentInfo {
        // Nothing added to the session here: play() adds it with this file list. A bare magnet used to go in
        // first, and play() then had to wait for peers to send the very list already in hand.
        cached?.takeIf { cachedUri == uri }?.let { return it }

        val clean = normalize(uri)
        loadMeta(clean)?.let {
            cachedUri = uri
            cached = it
            return it
        }
        ensureSession()

        val (ti, bytes) = when {
            // Written back out as a .torrent, so the next open is a disk read, not DHT.
            clean.startsWith("magnet:", true) -> addMagnet(clean, timeoutSec).let { it to asTorrentFile(it) }
            clean.startsWith("content://", true) -> localTorrent(File(importSource(clean))) to ByteArray(0)
            clean.startsWith("http", true) -> downloadTorrent(clean).let { TorrentInfo.bdecode(it) to it }
            else -> localTorrent(File(clean)) to ByteArray(0)
        }
        // Keyed by what loadMeta looks up: on a hybrid v1+v2 torrent the magnet's hash
        // and ti.infoHash() differ.
        if (bytes.isNotEmpty()) persistMeta(infoHashOf(clean) ?: ti.infoHash().toHex(), bytes)
        cachedUri = uri
        cached = ti
        return ti
    }

    /** Add the magnet as a real torrent and keep it, so play() starts with warm peers. */
    private fun addMagnet(magnet: String, timeoutSec: Int): TorrentInfo {
        val hex = infoHashOf(magnet) ?: throw TorrentException("That magnet link could not be parsed")
        val hash = runCatching { Sha1Hash.parseHex(hex) }.getOrNull()
            ?: throw TorrentException("That magnet link has an info-hash we cannot use")
        dropWarm(hex)
        val already = session.find(hash)
        if (already == null || !already.isValid) {
            log("metadata: adding magnet (timeout ${timeoutSec}s)…")
            session.download(magnet, saveDir, magnetFlags())
        }
        val started = System.currentTimeMillis()
        repeat((timeoutSec * 1000L / AWAIT_STEP_MS).toInt()) {
            val h = session.find(hash)
            if (h != null && h.isValid && h.status().hasMetadata()) {
                val ti = runCatching { h.torrentFile() }.getOrNull()
                if (ti != null && ti.isValid) {
                    warm = h
                    // Want nothing until play() picks a file, or a season pack fetches
                    // from piece 0 while the viewer is still choosing.
                    runCatching { h.prioritizeFiles(Array(ti.files().numFiles()) { Priority.IGNORE }) }
                    log("metadata: ready in ${System.currentTimeMillis() - started}ms, ${h.status().numPeers()} peer(s)")
                    return ti
                }
            }
            Thread.sleep(AWAIT_STEP_MS)
        }
        // Itself, not whatever is warm by now: left in, it would fetch every file it has once its list came.
        synchronized(this) {
            if (hex != infoHashHex) session.find(hash)?.takeIf { it.isValid }?.let { h ->
                if (warm?.takeIf { it.isValid }?.infoHash()?.toHex() == h.infoHash().toHex()) warm = null
                runCatching { session.remove(h, SessionHandle.DELETE_FILES) }
            }
        }
        throw TorrentException("No peers answered within ${timeoutSec}s. The torrent may be dead, or the network is blocking BitTorrent.")
    }

    /**
     * A TorrentInfo from a handle is a view onto memory the torrent owns; once the
     * torrent leaves the session it answers with garbage. Any removal invalidates it.
     */
    private fun forgetMeta() {
        cached = null
        cachedUri = null
    }

    /** Let go of a warm torrent that is not the one about to be used, and of the header it may have fetched. */
    @Synchronized
    private fun dropWarm(keepHex: String?) {
        val w = warm ?: return
        val hex = runCatching { w.infoHash().toHex() }.getOrNull()
        if (hex != null && (hex == keepHex || hex == infoHashHex)) {
            if (hex != keepHex) warm = null
            return
        }
        if (w.isValid && hex != infoHashHex) {
            log("session: dropping warm torrent $hex")
            // Not over a kept start, this release's or another's of the same name: those files are its pieces.
            val name = runCatching { w.torrentFile()?.name() }.getOrNull()
            runCatching { if ((hex != null && starts.has(hex)) || name in keptNames()) session.remove(w) else session.remove(w, SessionHandle.DELETE_FILES) }
            forgetMeta()
        }
        warm = null
    }

    /** libtorrent reads the file itself; a 3GB "torrent" read into an array is an OOM. */
    private fun localTorrent(file: File): TorrentInfo {
        if (!file.exists()) throw TorrentException("There is no file at ${file.path}")
        if (file.length() > MAX_TORRENT_BYTES) throw TorrentException("${file.name} is not a .torrent file.")
        return try {
            TorrentInfo(file)
        } catch (e: Exception) {
            throw TorrentException("${file.name} could not be read as a torrent", e)
        }
    }

    private fun downloadTorrent(url: String): ByteArray {
        val limit = MAX_TORRENT_BYTES.toInt()
        URL(url).openStream().use { input ->
            val buffer = ByteArray(limit + 1)
            var filled = 0
            while (filled < buffer.size) {
                val read = input.read(buffer, filled, buffer.size - filled)
                if (read < 0) break
                filled += read
            }
            if (filled > limit) throw TorrentException("That URL is too large to be a .torrent file.")
            return buffer.copyOf(filled)
        }
    }

    private fun loadMeta(uri: String): TorrentInfo? {
        val hash = infoHashOf(uri) ?: return null
        val file = File(metaDir, "$hash.torrent")
        if (!file.exists()) return null
        return try {
            log("metadata: disk cache hit ($hash)")
            TorrentInfo(file)
        } catch (e: Exception) {
            file.delete()
            null
        }
    }

    /** Metadata that arrived over the wire, back in .torrent form; empty if it cannot be. */
    private fun asTorrentFile(ti: TorrentInfo): ByteArray = runCatching {
        val params = AddTorrentParams(add_torrent_params())
        params.setTorrentInfo(ti)
        Vectors.byte_vector2bytes(libtorrent.write_torrent_file_buf_ex(params.swig()))
    }.getOrElse { ByteArray(0) }

    /** [asTorrentFile] with [magnet]'s trackers in its announce list; empty if it cannot be. */
    private fun torrentWithTrackers(magnet: String, ti: TorrentInfo): ByteArray = runCatching {
        val params = AddTorrentParams.parseMagnetUri(magnet)
        params.setTorrentInfo(ti)
        Vectors.byte_vector2bytes(libtorrent.write_torrent_file_buf_ex(params.swig()))
    }.getOrElse { ByteArray(0) }

    private fun persistMeta(hash: String, bytes: ByteArray) {
        runCatching { File(metaDir, "$hash.torrent").takeUnless { it.exists() }?.writeBytes(bytes) }
    }

    private fun infoHashOf(uri: String): String? {
        if (!uri.startsWith("magnet:", true)) return null
        return try {
            val ec = error_code()
            val p = libtorrent.parse_magnet_uri(uri, ec)
            if (ec.value() != 0) null else p.getInfo_hashes().get_best().to_hex()
        } catch (_: Exception) {
            null
        }
    }

    /* --------------------------------------------------------------- peers */

    private fun loadPeers(hash: String): ArrayList<TcpEndpoint> {
        val file = File(peersDir, "$hash.peers")
        val out = ArrayList<TcpEndpoint>()
        if (!file.exists()) return out
        runCatching { file.readLines().forEach { line -> parseEndpoint(line.trim())?.let(out::add) } }
        if (out.isNotEmpty()) log("peers: loaded ${out.size} cached endpoint(s)")
        return out
    }

    private fun persistPeers() {
        val h = handle ?: return
        val hash = infoHashHex ?: return
        if (!h.isValid) return
        runCatching {
            @Suppress("UNCHECKED_CAST")
            val peers = h.peerInfo() as List<PeerInfo>
            val lines = peers.map { it.ip() }.filter { it.isNotBlank() }.distinct().take(MAX_CACHED_PEERS)
            if (lines.isNotEmpty()) File(peersDir, "$hash.peers").writeText(lines.joinToString("\n"))
        }
    }

    /** PeerInfo.ip() formats as tcp://host:port or tcp://[v6]:port. */
    private fun parseEndpoint(raw: String): TcpEndpoint? {
        if (raw.isEmpty()) return null
        val body = raw.removePrefix("tcp://")
        return runCatching {
            if (body.startsWith("[")) {
                val end = body.indexOf(']')
                TcpEndpoint(body.substring(1, end), body.substring(end + 2).toInt())
            } else {
                val idx = body.lastIndexOf(':')
                TcpEndpoint(body.substring(0, idx), body.substring(idx + 1).toInt())
            }
        }.getOrNull()
    }

    /* ------------------------------------------------------------ playback */

    /** Start streaming one file. Returns once the torrent is set up; [ready] follows. */
    fun play(uri: String, index: Int, options: PlayOptions) {
        val startedAt = System.currentTimeMillis()
        // The film closed just before may still be on its way out, and the end of that clears whatever is
        // playing by then: this one was removed from under its loading screen.
        val asked = playAsked.incrementAndGet()
        while (stopping.get() > 0 && asked == playAsked.get()) Thread.sleep(AWAIT_STEP_MS)
        if (asked != playAsked.get()) return
        val gen = ++playGen
        warmGen.incrementAndGet()
        ready.value = null
        progress.value = null
        ensureSession()

        // Resolve before tearing down, so teardown knows whether to keep this torrent.
        val ti = resolve(uri, 60)
        if (gen != playGen) return
        if (!ti.isValid || ti.pieceLength() <= 0 || ti.numPieces() <= 0) {
            forgetMeta()
            throw TorrentException("This torrent's metadata went stale. Open it again.")
        }
        val files = ti.files()
        if (index < 0 || index >= files.numFiles()) throw TorrentException("No file at index $index")

        // Another engine streams it instead (the phone's Nuvio engine): only the file list was ours.
        // It gets the .torrent we already have, with the magnet's trackers, so it doesn't fetch the metadata again.
        val hex = ti.infoHash().toHex()
        val magnet = if (uri.startsWith("magnet:")) uri else "magnet:?xt=urn:btih:$hex"
        external?.invoke(magnet, torrentWithTrackers(magnet, ti), hex, index, files.fileName(index))?.let { url ->
            teardown(keep = "")
            infoHashHex = hex
            // The same lines as ours below, so the two engines compare in one log.
            readyAt = startedAt
            externalOn = true
            if (gen == playGen) ready.value = Ready(url, files.fileName(index), emptyList())
            log("play: ${files.fileName(index)} on the external engine, ready in ${(System.currentTimeMillis() - startedAt) / 1000}s")
            return
        }
        externalOn = false

        // Starts unplayed too long, or past their cap, go.
        if (keepStarts) runCatching { starts.prune() }
        // Sweep what a killed session left before deciding there is no room; short of it, kept starts go too.
        var free = saveDir.usableSpace
        if (free < FREE_SPACE_MIN) {
            if (keepStarts) runCatching { starts.clear() }
            cleanOrphans(ti)
            free = saveDir.usableSpace
        }
        if (free < FREE_SPACE_MIN) throw TorrentException("Only ${free / 1024 / 1024}MB free. Clear some space and try again.")

        teardown(keep = ti.infoHash().toHex())
        if (gen != playGen) return

        val perSecond = options.bitrate.takeIf { it > 0 }?.toLong() ?: 0L
        sourceRate = perSecond
        // Only what the viewer asked for in Settings: the player opens the moment it has a header
        // to read, and buffers as it goes. Contiguous from the start, so two pieces at most.
        prepareBytes = (options.prepareMb.toLong() * 1024 * 1024).coerceAtMost(ti.pieceLength().toLong() * 2)
        waitBytes = if (options.prepareMb > 1) prepareBytes else 0L
        readaheadBytes = maxOf(READAHEAD_BYTES, minOf(perSecond * READAHEAD_SECONDS, READAHEAD_MAX))
        windowPieces = maxOf(2, (maxOf(WINDOW_BYTES, perSecond * WINDOW_SECONDS) / ti.pieceLength()).toInt())
        log(
            "buffers: ${if (perSecond > 0) "${perSecond / 1024}kB/s source" else "bitrate unknown"}, " +
                "${ti.pieceLength() / 1024 / 1024}MB pieces — prepare ${prepareBytes / 1024 / 1024}MB, readahead ${readaheadBytes / 1024 / 1024}MB",
        )

        // No cap (Auto) is the room there is; a cap the volume cannot honour is clamped to it.
        val room = saveDir.usableSpace - FREE_SPACE_MIN * 3
        cacheCapBytes = options.cacheCapMb.toLong() * 1024 * 1024
        if (room > 0 && (cacheCapBytes <= 0L || cacheCapBytes > room)) {
            log("cache cap ${if (cacheCapBytes <= 0L) "auto" else "${cacheCapBytes / 1024 / 1024}MB"} — using the free space, ${room / 1024 / 1024}MB")
            cacheCapBytes = room
        }
        // Too little room for a cap at all: at least no more ahead than half of what is left to fill.
        if (room <= 0) readaheadBytes = minOf(readaheadBytes, maxOf(ti.pieceLength().toLong() * 4, (room + FREE_SPACE_MIN * 2) / 2))
        // A roll deletes the readahead too; never fetch further ahead than the cap keeps.
        if (cacheCapBytes > 0L && readaheadBytes > cacheCapBytes / 2) {
            readaheadBytes = maxOf(ti.pieceLength().toLong() * 4, cacheCapBytes / 2)
        }
        spareAhead = spareBytes(readaheadBytes, perSecond, cacheCapBytes, metered())
        lastRollTick = -1000
        prefetchPieces = IntArray(0)
        info = ti
        infoHashHex = ti.infoHash().toHex()
        fileIndex = index
        announcedReady = false
        pictureUp = false
        resumeReadAt = -1L
        peerSaveTick = 0
        ticks = 0
        zoneStarts = emptyList()
        zoneIgnored = -1
        zoneWidth = -1
        zoneRushedTail = false
        zoneWhole = false
        zoneSeed = -1
        seedPiece = -1
        lately.clear()
        blockingPiece = -1
        lastKickAt = 0L
        kicks = 0L
        lastDropAt = 0L
        narrowUntil = 0L
        narrowWidth = 0

        // Sidecar subs for this file only — a pack can hold hundreds.
        val dir = files.filePath(index).replace("\\", "/").substringBeforeLast("/", "")
        val stem = files.fileName(index).substringBeforeLast('.').lowercase()
        val subHits = (0 until files.numFiles()).filter { i ->
            if (i == index || files.filePath(i).substringAfterLast('.', "").lowercase() !in SUBTITLE) return@filter false
            val subDir = files.filePath(i).replace("\\", "/").substringBeforeLast("/", "")
            val name = files.fileName(i).substringBeforeLast('.').lowercase()
            (subDir == dir || (dir.isNotEmpty() && subDir.startsWith("$dir/"))) && (name == stem || name.startsWith("$stem."))
        }
        subtitleFiles = subHits.map { File(saveDir, files.filePath(it)).absolutePath }
        // Their pieces, fetched whatever the zone: a release's .srt shares its first with the end of the film,
        // which an MP4 with its index up front never reads, and that piece went unasked for.
        subPieces = subHits.flatMap { i ->
            val size = files.fileSize(i)
            if (size <= 0) emptyList() else (ti.mapFile(i, 0, 1).piece()..ti.mapFile(i, size - 1, 1).piece()).toList()
        }.toSet()
        subIndexes = subHits.filter { files.fileSize(it) > 0 }
        subsWaitFrom = 0L
        wantedFiles = (listOf(index) + subHits).toIntArray()
        val priorities = Array(files.numFiles()) { Priority.IGNORE }
        wantedFiles.forEach { priorities[it] = Priority.DEFAULT }
        log("play: ${files.fileName(index)} (${files.fileSize(index)} bytes), ${subHits.size} subtitle file(s)")

        // Adopt the torrent inspect() left running — re-adding drops every peer.
        val fileDir = File(saveDir, files.filePath(index)).parentFile
        val onDisk = fileDir?.exists() == true
        // libtorrent moving pieces out of the part file into a missing folder is ENOENT,
        // which errors the torrent and stalls it at "finding peers".
        runCatching { fileDir?.mkdirs() }
        val running = session.find(ti.infoHash())?.takeIf { it.isValid && sameFiles(it, files.numFiles()) }
        val h = if (running != null) {
            log("play: reusing running torrent (${running.status().numPeers()} peer(s))")
            // Files wiped from under it: libtorrent still believes it has the pieces. A fresh
            // magnet has nothing on disk yet either, and a recheck would drop its warm peers.
            // The blocks went with the files, whether or not a whole piece had.
            if (!onDisk) runCatching { partial.remove(running.swig().id()) }
            if (!onDisk && running.status().totalDone() > 0) runCatching { running.forceRecheck() }
            // The warm-up's, whose pieces would go before the ones the player waits on.
            running.clearPieceDeadlines()
            running.prioritizeFiles(priorities)
            running
        } else {
            // Played before: back with the start it kept, owning those pieces without hashing the file again.
            val kit = if (keepStarts) runCatching { starts.get(infoHashHex!!) }.getOrNull() else null
            cleanOrphans(ti)
            val peers = loadPeers(infoHashHex!!)
            // Not session.download(ti), which leaves it paused for libtorrent's queue to start in its own time.
            addKeeping(ti, priorities, peers, kit?.pieces.orEmpty(), kit?.blocks.orEmpty())
            if (kit != null) {
                log("start: back with ${kit.pieces.size} piece(s) and ${kit.blocks.size} part-done kept from the last play")
                // The next episode's head it held — outside the file it was kept for and the one playing — held on to
                // as if prefetched again: a replay of E50 closed before its end kept none, its sweep took E51's file,
                // and E51 waited 10s on its first piece.
                if (kit.pieceLen > 0 && kit.fileLen > 0) {
                    val kitFile = (kit.fileStart / kit.pieceLen).toInt()..((kit.fileStart + kit.fileLen - 1) / kit.pieceLen).toInt()
                    val size = files.fileSize(index)
                    val playing = ti.mapFile(index, 0, 1).piece()..ti.mapFile(index, maxOf(0, size - 1), 1).piece()
                    prefetchPieces = kit.pieces.filter { it !in kitFile && it !in playing }.toIntArray()
                }
            }
            val added = awaitHandle(ti.infoHash()) ?: throw TorrentException("Torrent could not be added to the session")
            // The server reads a piece still arriving by the blocks it has; these came with the kit, not as alerts.
            kit?.blocks?.takeIf { it.isNotEmpty() }?.let { b ->
                val mine = partial.getOrPut(added.swig().id()) { ConcurrentHashMap() }
                b.forEach { (piece, done) -> mine[piece] = BitSet().apply { done.forEach(::set) } }
            }
            added
        }
        // Piece deadlines do the ordering; sequential mode hands piece 0 to the slowest peer.
        h.unsetFlags(TorrentFlags.SEQUENTIAL_DOWNLOAD)
        synchronized(stopLock) {
            // Stopped while it was being added: that stop had no torrent to take away, and this one would go on
            // downloading with nothing playing. A newer play's is left to it, as it may be this same torrent.
            if (gen != playGen) {
                if (asked == playAsked.get()) runCatching { session.remove(h, SessionHandle.DELETE_FILES) }
                return
            }
            handle = h
        }
        warm = null

        askAround(h, uri)

        val size = files.fileSize(index)
        firstPiece = ti.mapFile(index, 0, 1).piece()
        lastPiece = ti.mapFile(index, maxOf(0, size - 1), 1).piece()
        tailPiece = maxOf(firstPiece, ti.mapFile(index, maxOf(0, size - tailBytesFor(size)), 1).piece())
        indexPiece = maxOf(tailPiece, ti.mapFile(index, maxOf(0, size - INDEX_BYTES), 1).piece())
        indexFrom = maxOf(0L, size - INDEX_BYTES / 2)
        prerollFirst = emptyList()
        aimed.clear()
        headWant = 0L
        sniffedBytes = 0
        // A resume opens at the keyframe before its spot, some seconds back: with 8MB pieces that was the piece
        // before the one aimed at, fetched only once the player asked — 18s of a 50s start on the phone.
        val lead = if (options.startRatio > 0) (perSecond * START_LEAD_SECONDS).coerceIn(START_LEAD_MIN, START_LEAD_MAX) else 0L
        val startAt = ((size * options.startRatio.coerceIn(0.0, 0.99)).toLong() - lead).coerceAtLeast(0L)
        startPiece = ti.mapFile(index, startAt, 1).piece()
        startOffset = startAt
        headPiece = startPiece
        log("play: pieces $firstPiece..$lastPiece, tail from $tailPiece, start $startPiece — setup ${System.currentTimeMillis() - startedAt}ms")

        wantOnly(h, ti, wantedFiles)
        if (running != null) runCatching { letGoOthers(h, ti, wantedFiles) }.onFailure { log("pack: earlier files kept — ${it.message}") }
        readyAt = System.currentTimeMillis()
        lastDataAt = readyAt
        lastShakeAt = 0L
        if (gen != playGen) return
        startPolling()
    }

    /**
     * Want these files and no others — the file list and every piece.
     * prioritizeFiles does not reliably clear piece priorities left from inspect().
     */
    private fun wantOnly(h: TorrentHandle, ti: TorrentInfo, filesWanted: IntArray) {
        val files = ti.files()
        val filePrio = Array(files.numFiles()) { Priority.IGNORE }
        for (i in filesWanted) if (i in filePrio.indices) filePrio[i] = Priority.DEFAULT
        runCatching { h.prioritizeFiles(filePrio) }
        val n = ti.numPieces()
        val piecePrio = Array(n) { Priority.IGNORE }
        for (i in filesWanted) {
            if (i < 0 || i >= files.numFiles()) continue
            val size = files.fileSize(i)
            if (size <= 0) continue
            val a = ti.mapFile(i, 0, 1).piece()
            val b = ti.mapFile(i, size - 1, 1).piece()
            for (p in a..b) if (p in 0 until n) piecePrio[p] = Priority.DEFAULT
        }
        runCatching { h.prioritizePieces(piecePrio) }
    }

    /** A magnet re-added for reuse has no file list until its metadata arrives. */
    private fun sameFiles(h: TorrentHandle, expected: Int): Boolean =
        runCatching { h.torrentFile()?.files()?.numFiles() }.getOrNull() == expected

    private fun awaitHandle(hash: Sha1Hash): TorrentHandle? {
        repeat((10_000L / AWAIT_STEP_MS).toInt()) {
            val h = session.find(hash)
            if (h != null && h.isValid) return h
            Thread.sleep(AWAIT_STEP_MS)
        }
        return null
    }

    /* ------------------------------------------------------------- polling */

    private fun startPolling() {
        if (poller != null) return
        val thread = HandlerThread("torrent-poll").apply { start() }
        val handler = Handler(thread.looper)
        pollThread = thread
        poller = handler
        val tick = object : Runnable {
            override fun run() {
                try {
                    pump()
                } catch (e: Exception) {
                    Log.w(TAG, "poll failed", e)
                }
                if (handle?.isValid != true) return
                handler.postDelayed(this, if (announcedReady) 500 else 200)
            }
        }
        handler.post(tick)
    }

    /** Ends the poll loop, waiting out a tick in flight — unless called from that tick. */
    private fun stopPolling() {
        val thread = pollThread
        poller?.removeCallbacksAndMessages(null)
        thread?.quitSafely()
        poller = null
        pollThread = null
        if (thread != null && Thread.currentThread() !== thread) runCatching { thread.join(REMOVE_WAIT_MS + 2_000L) }
    }

    private fun pump() {
        ticks++

        if (ticks % 20 == 0 && saveDir.usableSpace < FREE_SPACE_MIN) {
            // One last roll before giving up: a stream can almost always free itself.
            val h = handle
            val ti = info
            if (h != null && ti != null && h.isValid) {
                lastRollTick = -1000
                if (runCatching { rollCache(h, ti) }.getOrDefault(false)) return
                // Room made with the torrent left running answers false too: the space itself says whether it worked.
                if (saveDir.usableSpace >= FREE_SPACE_MIN) return
            }
            failStream("Out of storage space. The stream has been stopped and its files cleared.")
            return
        }

        val h = handle ?: return
        val ti = info ?: return
        if (!h.isValid) {
            failStream("The torrent engine lost this stream. Please try again.")
            return
        }

        if (ticks % 4 == 0 && rollCache(h, ti)) return

        // A whole piece is read as a piece; its blocks need no remembering.
        if (SERVE_BLOCKS && ticks % 20 == 0) runCatching { partial[h.swig().id()]?.entries?.removeIf { h.havePiece(it.key) } }

        // A seeded seek stands in for a reader that has not connected yet — not for the
        // ones already open, which are where the player is leaving from, nor for a reopened
        // player re-reading the header and the index on its way to the target.
        val clock = System.currentTimeMillis()
        expireDropped(clock)
        if (readers.containsKey(SEEK_READER)) {
            val arrived = readers.entries.any { it.key > seekAfter && it.value >= REOPEN_HEAD_BYTES && pieceAt(it.value) < tailPiece }
            if (arrived || clock - seekSetAt > SEEK_AIM_MS) readers.remove(SEEK_READER)
        }
        if (!readers.containsKey(SEEK_READER)) seedPiece = -1
        // Not while a real reader is on that piece: a resume inside the head never counts as arrived.
        val seed = seedPiece.takeIf { s -> s >= 0 && readers.none { it.key != SEEK_READER && pieceAt(it.value) == s } } ?: -1

        val pieceLen = ti.pieceLength().toLong().coerceAtLeast(1L)
        val prerollPieces = maxOf(1, Math.ceil(prepareBytes.toDouble() / pieceLen).toInt())
        if (!announcedReady && sniffedBytes < SNIFF_BYTES) runCatching { sniff(ti) }
        // Before the player attaches: exactly the pieces isReady counts — the head piece and
        // the prepare window from the resume point — each its own one-piece zone. Zones of
        // `reach + 1` pieces per target plus spare fetched 9 pieces (72MB) for 3 needed on
        // the phone; with 8MB pieces and ~50 peers that spread kept piece 0 unfinished for 70s.
        // An MP4's index up front is head too: the player reads all of it before anything else.
        val headPieces = if (headWant > 0) pieceAt(headWant - 1) - firstPiece + 1 else 1
        val preroll = prerollTargets(firstPiece, startPiece, prerollPieces, lastPiece, headPieces, index = indexPiece <= lastPiece)

        if (!announcedReady) {
            val size = ti.files().fileSize(fileIndex)
            // All of [HEAD_BYTES], though the player opens on less: with only that much first, fast peers filled up on
            // what comes later and slow ones held the next blocks, 4s to a picture in our tests where this took 2s.
            val first = listOf(0L until maxOf(HEAD_BYTES, headWant), indexFrom until size, startOffset until startOffset + prepareBytes).filterNot { it.isEmpty() }
            if (first != prerollFirst) {
                prerollFirst = first
                // Last asked goes first: the head, then the index, then the spot, as in prerollTargets.
                first.asReversed().forEach { fetchFirst(h, ti.files(), fileIndex, it) }
                // Before even those, being so small: the film was ready to open and waited 3-4s more for its .srt.
                subIndexes.filter { ti.files().fileSize(it) <= SUBS_FIRST_BYTES }.forEach { fetchFirst(h, ti.files(), it, 0L until ti.files().fileSize(it)) }
            }
        }

        // A reader parked in the tail is the player reading the container index, not
        // playback. Lingering closed readers only add zones, never lead. The newest
        // connection leads: after a seek it is where the picture is waiting, and ranked by
        // offset a forward seek came second to the spot the player had just left.
        lately.entries.removeIf { clock - it.value.second > READER_LINGER_MS }
        val live = readers.entries
            .sortedByDescending { if (it.key == SEEK_READER) Long.MAX_VALUE else it.key }
            .map { pieceAt(it.value) }
            .distinct()
        val open = live.filter { it < tailPiece }.ifEmpty { live }
        val closed = lately.values.map { pieceAt(it.first) }.filter { it < tailPiece && it !in open }.distinct().sorted()
        // Waiting on the player's piece, the spots it just left get nothing: after a seek they kept
        // a share of the swarm for the 10s they linger.
        val waiting = blockingPiece >= 0 && clock - blockedFrom > STARVE_MS
        // The player waiting on the index comes first: it can't seek, or show anything, without it.
        // Left at the tail's distant deadline, a resume sat 20s between opening and reaching its
        // spot, with 64 pieces of read-ahead taking the swarm.
        val index = live.filter { it >= tailPiece && !h.havePiece(it) }
        if (index.isNotEmpty() && index != lastIndexWait) log("index: player waiting on piece ${index.first()}")
        lastIndexWait = index
        // Reading the index with nothing else open, the player comes back to the spot it just left:
        // at a start that is the head, whose piece is only part-fetched when the player opens on its
        // first blocks (SERVE_BLOCKS). Dropped like any other spot once the index wait passed
        // STARVE_MS, that piece went to IGNORE half-done and the rest of it waited for the index —
        // one wait after the other, under "Starting playback". A seek aim or another open reader
        // is somewhere else to be, and the spots left then get nothing, as before.
        val returning = index.isNotEmpty() && live.none { it < tailPiece }
        val targets = (index + open + if (waiting && !returning) emptyList() else closed).distinct().ifEmpty { preroll }
        headPiece = targets.first()

        val status = h.status()

        // Its pieces stuck in the part file (see [magnetFlags]): resumed, the engine says it has them and goes on putting
        // the rest there, while the player reads the film's own file, holes and all. Looked for every tick, before the
        // player is sent to it.
        if (!announcedReady && status.errorCode().value == TOO_SHORT && status.swig().error_file == fileIndex) {
            log("error: file too short — starting it over")
            if (startOver(h, ti)) return
        }

        // A file error pauses the torrent for good; it would sit at 0kB/s until the stall timeout.
        if (ticks % 10 == 0) status.errorCode().takeIf { it.isError }?.let {
            log("error: ${it.message} — clearing and resuming")
            runCatching { h.swig().clear_error() }
            // Clearing it alone leaves the torrent as the error did: paused.
            runCatching { h.resume() }
        }

        val short = !pictureUp || playerShort

        // Stuck-piece watchdog. The piece the player waits on is nearly always whole but
        // for a block or two held by one slow peer. It used to pause and resume the torrent
        // to drop that request — which also dropped the swarm: on the TV, 71 peers at
        // 6.3MB/s became 18 at 0.95MB/s, and the second time the player ran dry. Now only
        // that piece is re-armed with a deadline already past, which is what makes
        // libtorrent hand its outstanding blocks to other, faster peers as well.
        // During pre-roll the first missing pre-roll piece: a head piece held by one slow
        // peer's last block stalls the start just as it stalls playback.
        val blocked = (if (announcedReady) targets.take(1) else targets)
            .firstOrNull { it in firstPiece..lastPiece && !h.havePiece(it) } ?: -1
        // Re-asks much sooner once every block is done or out with a peer: on the phone
        // piece 0 sat at 170 of 171 blocks for 20s of a 23s start while 60 peers ran at
        // 3MB/s. A piece still handing out blocks is just downloading.
        if (blocked != blockingPiece) {
            blockingPiece = blocked
            blockingSince = clock
            blockedFrom = clock
        } else if (
            blocked >= 0 && status.numPeers() > 0 &&
            clock - blockingSince > LAST_BLOCKS_MS && clock - lastKickAt > LAST_BLOCKS_MS &&
            ((announcedReady && clock - blockingSince > STUCK_PIECE_MS) || allRequested(h, blocked))
        ) {
            lastKickAt = clock
            log("stuck: piece $blocked for ${(clock - blockingSince) / 1000}s (${pieceState(h, blocked)}) — re-asking for it")
            // Its deadline moved, not reset and set again: libtorrent re-requests a stalled deadline
            // piece's blocks from its fastest peers once the piece has waited as long as a piece
            // usually takes (request_time_critical_pieces), counted from the entry's own clock. A
            // reset every 1.5s started that clock over each time, so it never got there.
            // Moved to before every other deadline, not to now: libtorrent hands out requests in
            // deadline order, and every other piece's deadline had already passed, so "now" put the
            // piece the player waits on last. Seen: piece 1480 with 167 blocks free and none asked
            // for, at 3.8MB/s; before the player opened, the head sent behind the index and the spot.
            runCatching { h.piecePriority(blocked, Priority.TOP_PRIORITY) }
            runCatching { h.setPieceDeadline(blocked, (readyAt - KICK_AHEAD_MS - ++kicks - clock).toInt()) }
            deadlined.add(blocked)
            blockingSince = clock
            if (short && clock - blockedFrom > STALLED_AFTER_MS && clock - lastDropAt > STALLED_AFTER_MS) {
                lastDropAt = clock
                runCatching { dropStalled(h, blocked, clock) }.onFailure { log("stalled peers: ${it.message}") }
            }
        }

        // Pre-roll watchdog: cached metadata skips inspect()'s own timeout, so a dead
        // swarm would otherwise spin "finding peers" all evening.
        if (!announcedReady) {
            if (status.totalWantedDone() > 0 || status.downloadRate() > 0) {
                lastDataAt = clock
            } else {
                if (clock - lastShakeAt >= SHAKE_INTERVAL_MS) {
                    lastShakeAt = clock
                    runCatching { h.forceReannounce() }
                    runCatching { h.forceDHTAnnounce() }
                }
                if (clock - lastDataAt >= STALL_NO_DATA_MS) {
                    failStream("No data arrived from any peer within ${STALL_NO_DATA_MS / 1000}s. The torrent may be dead, or the network is blocking BitTorrent.")
                    return
                }
            }
        }

        // The player waiting on a piece's last blocks: for a moment that piece is all there is to do. A last resort:
        // our libtorrent asks a second peer for late blocks by itself (hedge_late_blocks).
        // A peer only doubles up on a block another holds once it has nothing else to ask for, so
        // with read-ahead on offer nobody ever did: 2MB took 25s after a seek, while the same piece
        // as the only one wanted at the start took 1-2s. The read-ahead is back on the next tick.
        // Never for the seed's piece: nobody is reading it yet, and the focus shut out the header pieces
        // the player was blocked on.
        // Nor while the player has film in hand: each time, peers slow to answer had nothing to do for a while, and a
        // film of 2.9MB/s that had come at 11 went on at 2 after a skip.
        val focus = short && announcedReady && blocked >= 0 && blocked != seed && clock - blockedFrom > STALLED_AFTER_MS && hung(h, blocked, clock)
        val aim = if (focus) listOf(blocked) else targets

        // `reach` is what the swarm is told to rush; `width` is what it may fetch at all.
        // Pre-roll targets are already every piece it needs, so nothing past them is rushed.
        val reach = if (!announcedReady || focus) {
            0
        } else {
            val affordable = (status.downloadRate().toLong() * REACH_SECONDS / pieceLen).toInt()
            affordable.coerceIn(2, maxOf(2, windowPieces))
        }
        // A thin swarm spread over the whole readahead starves the piece the player waits
        // on: on the TV, 500kB/s over 17 8MB pieces gave piece 204 ~45kB/s for over a
        // minute, and pre-roll took 72s at 2MB/s for two pieces. Until it lands, fetch
        // only what is rushed; the readahead comes back with the next tick after.
        // Pre-roll is always that narrow, from the first tick: its first 5s used to go to
        // the whole readahead (32-128 pieces) while nothing could play.
        // Not once every block is out with a peer: narrowing to a few pieces can't speed those up, and
        // an 86GB remux fell from 14MB/s to 2MB/s each time a 16MB piece waited on its last blocks.
        // Nor any long read-ahead until the picture is up: opened to 17 pieces between the index and the first
        // seconds of film, the peers filled up on those, and the piece being read took 19s.
        if (!pictureUp || short && blocked >= 0 && clock - blockedFrom > STARVE_MS && !allRequested(h, blocked)) narrowUntil = clock + NARROW_HOLD_MS
        val starving = clock < narrowUntil
        val width = when {
            !announcedReady || focus -> 0
            starving -> steadyWidth(narrowWidth, maxOf(2, reach)).also { narrowWidth = it }
            else -> maxOf(2, (readaheadBytes / pieceLen).toInt())
        }
        val back = if (!announcedReady || starving || focus) 0 else maxOf(8, (REWIND_BYTES / pieceLen).toInt())

        // Download ahead → Whole file: the rest of the film at LOW — but not during pre-roll, nor
        // while the player waits on a piece. With it on from the first tick every peer had LOW
        // pieces queued, so none was idle to take over a slow peer's last blocks: a resume on the
        // phone pulled 12MB/s for 50s (~600MB) while pieces 0 and 1791 sat at 29 of 32 blocks for
        // 20s each, re-asked every 4s.
        val whole = wholeFile && announcedReady && !starving && !focus
        // Re-aim with hysteresis: a rewind inside the band already covered is not a new zone.
        val stale = zoneWidth != width ||
            zoneRushedTail != announcedReady ||
            zoneWhole != whole ||
            zoneSeed != seed ||
            zoneStarts.size != aim.size ||
            aim.any { t -> zoneStarts.none { t >= it - back && t <= it + width / 2 } }
        val clobbered = !stale && zoneIgnored >= 0 &&
            runCatching { h.piecePriority(zoneIgnored) != Priority.IGNORE }.getOrDefault(false)
        if (clobbered) log("zone: priorities were rewritten (piece $zoneIgnored wanted again) — re-applying")
        if (stale || clobbered) applyZone(h, aim, width, back, rushTail = announcedReady, whole = whole, seed = seed, seedWidth = prerollPieces - 1)

        val keep = mutableSetOf<Int>()
        aim.forEachIndexed { rank, target ->
            val end = minOf(target + if (target == seed) minOf(reach, prerollPieces - 1) else reach, lastPiece)
            for (p in target..end) {
                keep.add(p)
                if (h.havePiece(p) || !deadlined.add(p)) continue
                h.piecePriority(p, Priority.TOP_PRIORITY)
                // Absolute once set, so set once: the stagger keeps its order. Pre-roll
                // pieces are one window the player needs whole, so they sit 300ms apart.
                val due = if (announcedReady) rank * 3000 + (p - target) * 300 else rank * 300
                h.setPieceDeadline(p, if (!announcedReady || due == 0) due - WAITED_ON_MS else due)
            }
        }
        // The index, just behind the head, until the player opens. After that it asks for the part it needs and is a
        // target like any other. The whole tail used to have a deadline then: 16MB for an index of 37KB, taking
        // turns with the film while the player waited on it.
        val subsHere = announcedReady || subsHere(ti)
        if (!announcedReady) for (p in (indexPiece..lastPiece) + if (subsHere) emptySet() else subPieces) {
            keep.add(p)
            if (!h.havePiece(p) && deadlined.add(p)) h.setPieceDeadline(p, PREROLL_TAIL_MS)
        }
        deadlined.removeAll { piece -> (piece !in keep).also { if (it) runCatching { h.resetPieceDeadline(piece) } } }

        session.postSessionStats()
        // Often: every ~6s, an app closed mid-film lost the header that had landed in the last few seconds.
        if (ticks % START_CHECK_TICKS == 0) runCatching { checkpointStart(h, ti) }
        if (status.numPeers() > 0 && ++peerSaveTick % 30 == 0) {
            persistPeers()
            // How many are actually sending: a swarm of seeds can be nearly all choking us.
            val sending = runCatching { peer_info_vector().also { h.swig().get_peer_info(it) }.let { v -> (0 until v.size).count { v.get(it).getPayload_down_speed() > 1024 } } }.getOrDefault(-1)
            val mem = if (tightPeers > 0) memory() else null
            if (mem?.lowMemory == true && tightPeers > FEW_PEERS) {
                tightPeers = FEW_PEERS
                runCatching { session.applySettings(SettingsPack().connectionsLimit(FEW_PEERS)) }
                log("memory is low (${mem.availMem / 1024 / 1024}MB free): $FEW_PEERS peers from here on")
            }
            log(
                "rate ${status.downloadRate() / 1024}kB/s, ${status.numPeers()} peers (${status.numSeeds()} seeds, $sending sending), " +
                    "readers ${targets.joinToString("/")}, reach $reach, ${deadlined.size} deadlined" + (mem?.let { ", ${it.availMem / 1024 / 1024}MB free" } ?: ""),
            )
        }
        // The rest is about opening the player. Counted every tick through the whole film, the pieces
        // from its start were thousands of questions a second to libtorrent's network thread by the end.
        if (announcedReady) {
            if (ticks % 2 == 0) reportProgress(h, 100)
            return
        }

        // Serving blocks, the player can have the header before its piece is whole, and has work of
        // its own to be getting on with: it blocks on the socket for anything past what is here.
        val headNeed = maxOf(if (SERVE_BLOCKS) minOf(pieceLen, OPEN_BYTES) else pieceLen, headWant)
        val headHave = contiguousBytes(h, ti, firstPiece, ti.mapFile(fileIndex, 0, 1).start())
        val startHave = if (startPiece == firstPiece) headHave else contiguousBytes(h, ti, startPiece, ti.mapFile(fileIndex, startOffset, 1).start())
        // Resuming the closing minutes leaves fewer pieces than the prepare window asks for.
        val startAvailable = maxOf(1, lastPiece - startPiece + 1).toLong() * pieceLen
        val startNeed = minOf(if (startPiece == firstPiece) maxOf(waitBytes, headNeed) else prepareBytes, startAvailable)
        val buffered = minOf(startHave, headHave)
        val resuming = startPiece != firstPiece
        val isReady = readyToOpen(headHave, headNeed, startHave, startNeed, resuming)

        if (ticks % 2 == 0) reportProgress(h, ((buffered * 100 / maxOf(1L, startNeed)).coerceAtMost(100L)).toInt())

        // The release's own subtitle files are handed over as files, read once when the player opens: wait for
        // them, but only so long — a slow swarm shouldn't hold the film for its subtitles.
        if (isReady && subsWaitFrom == 0L) subsWaitFrom = clock
        if (isReady && (subsHere || clock - subsWaitFrom > SUBS_WAIT_MS)) {
            if (subPieces.isNotEmpty()) log("subtitles: ${if (subsHere) "in" else "not in yet — the player opens without them"}")
            announcedReady = true
            val path = File(saveDir, ti.files().filePath(fileIndex))
            val size = ti.files().fileSize(fileIndex)
            // HTTP, not file://: the player must block on missing data, not read zeros.
            val srv = LocalFileServer(
                file = path,
                fileSize = size,
                available = { offset ->
                    val piece = pieceAt(offset)
                    rollHave?.contains(piece) ?: (handle?.havePiece(piece) == true)
                },
                request = { id, offset ->
                    readers[id] = offset
                    aim(id, offset)
                    lastReaderAt = offset
                    if (resuming && resumeReadAt < 0 && offset >= ROLL_HEAD_KEEP && pieceAt(offset) < tailPiece) resumeReadAt = offset
                },
                release = { id -> aimed.remove(id); readers.remove(id)?.let { at -> lately[id] = at to System.currentTimeMillis() } },
                lan = lan,
                // Zero is "not here yet": the reader parks and asks again, where a throw would end its connection.
                readable = { offset, want -> runCatching { readableRun(offset, want) }.getOrDefault(0) },
            )
            srv.start()
            server = srv
            // The player reads the header and index before it seeks: the spot keeps coming meanwhile.
            if (resuming) {
                seekAfter = 0L
                seekSetAt = System.currentTimeMillis()
                seedPiece = startPiece
                readers[SEEK_READER] = startOffset
            }
            log("ready in ${(System.currentTimeMillis() - readyAt) / 1000}s at ${status.downloadRate() / 1024}kB/s -> ${srv.url}")
            ready.value = Ready(srv.url, ti.files().fileName(fileIndex), subtitleFiles, srv.lanUrl)
        }
    }

    /**
     * Free the disk by dropping what has been watched, bar the last of it ([rewindBytes]), what lies
     * ahead and the tail ([rollCuts]): see [letGo], which nothing being downloaded notices.
     *
     * Where that can't be done, as it was before our own libtorrent: remove the torrent, punch the
     * file out (libholes) and add it again holding every piece it still has, so playback carries on
     * while peers reconnect. Where a hole cannot be punched either it falls back to deleting the
     * file and starting over, one rebuffer per roll.
     *
     * @return true when the handle was replaced.
     */
    private fun rollCache(h: TorrentHandle, ti: TorrentInfo): Boolean {
        if (!announcedReady) return false
        if (ticks - lastRollTick < 60) return false
        val status = runCatching { h.status() }.getOrNull() ?: return false
        val onDisk = status.totalDone()
        // Under what Auto leaves free (three of them): there, filling the cap would be running out each time.
        val low = saveDir.usableSpace < FREE_SPACE_MIN * 2
        if (!low && (wholeFile || cacheCapBytes <= 0L || onDisk < cacheCapBytes)) return false

        val at = readers.values.minOrNull() ?: lastReaderAt.takeIf { it > 0 } ?: return false
        lastRollTick = ticks

        val pieceLen = ti.pieceLength().toLong()
        val far = readers.values.filter { pieceAt(it) < tailPiece }.maxOrNull() ?: at
        // From the picture, which is up to the player's whole buffer behind where it reads.
        val seen = playheadRatio.takeIf { it >= 0 }?.let { minOf(at, (ti.files().fileSize(fileIndex) * it).toLong()) } ?: at
        // No less than the pieces the zone wants behind the reader, or they would be fetched again.
        val behind = maxOf(if (low) REWIND_BYTES else rewindBytes(sourceRate, cacheCapBytes), 8 * pieceLen)
        val cuts = rollCuts(ti.files().fileOffset(fileIndex), ti.files().fileSize(fileIndex), seen - behind, maxOf(at, far) + readaheadBytes + (if (low) 0L else spareAhead), tailPiece, pieceLen)
        if (letGo(h, ti, cuts)) return false

        val own = ownCopy(ti)
        if (own == null) {
            log("roll: no standalone copy of the metadata — not rolling")
            return false
        }
        val freeBefore = saveDir.usableSpace
        log("roll: ${onDisk / 1024 / 1024}MB on disk, cap ${cacheCapBytes / 1024 / 1024}MB — restarting at byte $at")
        // The punch below may take pieces a kept start lists; the next checkpoint or stop writes it again.
        infoHashHex?.let { hex -> runCatching { starts.forget(hex) } }

        persistPeers()
        val peers = loadPeers(infoHashHex ?: ti.infoHash().toHex())
        runCatching { h.clearPieceDeadlines() }
        deadlined.clear()
        val had = (0 until own.numPieces()).filter { runCatching { h.havePiece(it) }.getOrDefault(false) }

        try {
            val hash = own.infoHash()
            // Before the removal: the server's threads look pieces up through `info`, which would die with it.
            info = own
            rollHave = had.toSet()
            // Pieces not yet whole do not survive the re-add: their blocks are fetched again.
            partial.clear()
            runCatching { session.remove(h) }
            forgetMeta()
            if (!awaitGone(hash)) {
                log("roll: torrent would not release after ${REMOVE_WAIT_MS}ms — left alone")
                return false
            }
            val files = own.files()
            val file = File(saveDir, files.filePath(fileIndex))
            // Off the list before the holes appear, or a reader gets zeros.
            rollHave = had.filterNot { p -> cuts.any { p in it.pieces } }.toSet()
            val err = if (cuts.isEmpty()) -1 else cuts.firstNotNullOfOrNull { c -> Holes.punch(file, c.from, c.to - c.from).takeIf { it != 0 } } ?: 0
            val kept = if (err == 0) had.filterNot { p -> cuts.any { p in it.pieces } } else emptyList()
            if (err != 0) {
                rollHave = emptySet()
                if (cuts.isNotEmpty()) log("roll: could not free in place (error $err) — starting the file over")
                runCatching {
                    File(saveDir, own.name()).deleteRecursively()
                    for (i in 0 until files.numFiles()) File(saveDir, files.filePath(i)).delete()
                }
            }
            val free = saveDir.usableSpace
            if (free < FREE_SPACE_MIN) {
                failStream("Out of storage space. The stream has been stopped.")
                return true
            }
            log("roll: freed ${(free - freeBefore) / 1024 / 1024}MB, kept ${kept.size} piece(s)")

            addAgain(own, peers, kept)
            if (readers.isEmpty()) {
                seekAfter = server?.connections() ?: 0L
                seekSetAt = System.currentTimeMillis()
                seedPiece = -1
                readers[SEEK_READER] = at
            }
            server?.reopen()
            return true
        } catch (e: Exception) {
            Log.w(TAG, "roll failed", e)
            failStream("The stream could not be restarted after freeing space.")
            return true
        } finally {
            rollHave = null
        }
    }

    /** A torrent's metadata may die with it: a copy that owns itself, to go on with after the torrent is removed. */
    private fun ownCopy(ti: TorrentInfo): TorrentInfo? =
        (runCatching { TorrentInfo.bdecode(asTorrentFile(ti)) }.getOrNull()
            ?: infoHashHex?.let { hex -> runCatching { TorrentInfo(File(metaDir, "$hex.torrent")) }.getOrNull() })?.takeIf { it.isValid }

    private fun awaitGone(hash: Sha1Hash): Boolean {
        var waited = 0
        while (session.find(hash) != null && waited < REMOVE_WAIT_MS) {
            Thread.sleep(50)
            waited += 50
        }
        return session.find(hash) == null
    }

    /** The playing torrent put back after its removal, holding the pieces [kept]. */
    private fun addAgain(own: TorrentInfo, peers: List<TcpEndpoint>, kept: List<Int>) {
        val priorities = Array(own.files().numFiles()) { Priority.IGNORE }
        wantedFiles.forEach { if (it in priorities.indices) priorities[it] = Priority.DEFAULT }
        // Again, for a block the outgoing torrent reported after the first clear.
        partial.clear()
        addKeeping(own, priorities, peers, kept)
        val next = awaitHandle(own.infoHash()) ?: throw IllegalStateException("torrent did not come back after re-adding")
        next.unsetFlags(TorrentFlags.SEQUENTIAL_DOWNLOAD)
        val existing = runCatching { next.trackers().map { it.url() } }.getOrDefault(emptyList())
        TRACKERS.filterNot { it in existing }.forEach { runCatching { next.addTracker(AnnounceEntry(it)) } }
        runCatching { next.forceReannounce() }
        runCatching { next.forceDHTAnnounce() }

        handle = next
        zoneStarts = emptyList()
        zoneIgnored = -1
        zoneWidth = -1
        zoneRushedTail = false
        zoneWhole = false
    }

    /**
     * Before the player opens: the torrent and what it wrote thrown away, and added afresh with the peers it knew.
     *
     * @return false when nothing was changed: no copy of the metadata to go on with.
     */
    private fun startOver(h: TorrentHandle, ti: TorrentInfo): Boolean {
        val own = ownCopy(ti) ?: return false
        persistPeers()
        val hex = infoHashHex ?: own.infoHash().toHex()
        val peers = loadPeers(hex)
        // A kept start lists pieces that go with the files.
        runCatching { starts.forget(hex) }
        deadlined.clear()
        info = own
        partial.clear()
        runCatching { session.remove(h, SessionHandle.DELETE_FILES) }
        forgetMeta()
        try {
            check(awaitGone(own.infoHash())) { "torrent would not release" }
            addAgain(own, peers, emptyList())
            // The header looked at and the blocks asked for first were the old one's.
            prerollFirst = emptyList()
            sniffedBytes = 0
        } catch (e: Exception) {
            Log.w(TAG, "start over failed", e)
            failStream("The stream could not be started. Please try again.")
        }
        return true
    }

    /**
     * The held pieces in [cuts], given up while the torrent runs on: it says so to the peers and forgets them, then
     * their space is freed. Pieces still coming in stay: they are few, and the torrent counts on their blocks.
     *
     * @return false when the torrent kept them, or the space could not be freed.
     */
    private fun letGo(h: TorrentHandle, ti: TorrentInfo, cuts: List<Cut>, index: Int = fileIndex): Boolean {
        fun have() = h.status(TorrentHandle.QUERY_PIECES).pieces().let { bits -> { p: Int -> p < bits.size() && bits.getBit(p) } }
        val held = have().let { has -> cuts.flatMap { it.pieces }.filter(has) }
        if (held.isEmpty()) return true
        val freeBefore = saveDir.usableSpace
        // The kept start may list some of them; the next checkpoint or stop writes it again.
        infoHashHex?.let { hex -> runCatching { starts.forget(hex) } }
        checkpointed = emptyList()
        // Or blocks remembered from when they came in would pass for blocks on disk.
        partial[h.swig().id()]?.let { blocks -> held.forEach(blocks::remove) }
        held.forEach { h.setPieceDeadline(it, FORGET_PIECE) }
        // Answered once all of those have been acted on.
        val gone = have().let { has -> held.filterNot(has) }.toSet()
        if (gone.isEmpty()) return false
        deadlined.removeAll(gone)
        Thread.sleep(LET_GO_MS)
        val file = File(saveDir, ti.files().filePath(index))
        val err = heldCuts(cuts, gone, ti.files().fileOffset(index), ti.pieceLength().toLong())
            .firstNotNullOfOrNull { c -> Holes.punch(file, c.from, c.to - c.from).takeIf { it != 0 } } ?: 0
        if (err != 0) {
            log("roll: could not free in place (error $err)")
            return false
        }
        log("roll: let go of ${gone.size} piece(s), ${(saveDir.usableSpace - freeBefore) / 1024 / 1024}MB freed, still connected to ${h.status().numPeers()} peers")
        return true
    }

    /**
     * The pack's other files, the episodes already played: a roll only frees the one playing, and an evening of
     * Next filled the disk. The pieces they share with the files now [wanted] stay.
     */
    private fun letGoOthers(h: TorrentHandle, ti: TorrentInfo, wanted: IntArray) {
        val files = ti.files()
        fun pieces(i: Int) = ti.mapFile(i, 0, 1).piece()..ti.mapFile(i, files.fileSize(i) - 1, 1).piece()
        val keep = wanted.filter { files.fileSize(it) > 0 }.map(::pieces)
        for (i in 0 until files.numFiles()) {
            val size = files.fileSize(i)
            if (i in wanted || size <= 0 || !File(saveDir, files.filePath(i)).exists()) continue
            val all = pieces(i)
            // Shared pieces are at its two ends only.
            val from = all.firstOrNull { p -> keep.none { p in it } } ?: continue
            val to = all.last { p -> keep.none { p in it } }
            if (!letGo(h, ti, listOf(Cut(0, size, from..to)), i)) return
        }
    }

    /**
     * SessionManager.download, plus the pieces already on disk ([have]): the torrent comes back
     * owning them without hashing the file again — a 50GB film would take minutes.
     */
    private fun addKeeping(ti: TorrentInfo, priorities: Array<Priority>, peers: List<TcpEndpoint>, have: List<Int>, unfinished: Map<Int, List<Int>> = emptyMap()) {
        val p = add_torrent_params()
        p.set_ti(ti.swig())
        p.setSave_path(saveDir.absolutePath)
        p.set_file_priorities(org.libtorrent4j.swig.byte_vector().apply { priorities.forEach { add(it.swig()) } })
        if (peers.isNotEmpty()) p.setPeers(org.libtorrent4j.swig.tcp_endpoint_vector().apply { peers.forEach { add(it.swig()) } })
        if (have.isNotEmpty()) p.set_have_pieces(org.libtorrent4j.swig.bitfield(ti.numPieces()).apply { have.forEach(::set_bit) })
        // Blocks of pieces not yet whole: not asked for again, and the piece hash-checked once it is whole.
        if (unfinished.isNotEmpty()) {
            val blocksPer = ((ti.pieceLength() + BLOCK_BYTES - 1) / BLOCK_BYTES).toInt()
            p.set_unfinished_pieces(org.libtorrent4j.swig.int_bitfield_map().apply {
                unfinished.forEach { (piece, done) -> put(piece, org.libtorrent4j.swig.bitfield(blocksPer).apply { done.filter { it < blocksPer }.forEach(::set_bit) }) }
            })
        }
        // Started at once: libtorrent's own defaults add it paused and auto-managed, left for the queue's next pass —
        // every 30s from the session's start. A replay with a kept start sat 22s with no peers, no tracker asked and
        // none of its 102 known peers dialled, while a release never played before (session.download) went straight off.
        p.setFlags(p.getFlags().and_(TorrentFlags.PAUSED.inv()).and_(TorrentFlags.AUTO_MANAGED.inv()).or_(TorrentFlags.SEQUENTIAL_DOWNLOAD))
        session.swig().async_add_torrent(p)
    }

    private fun failStream(message: String) {
        log("fail: $message")
        errors.tryEmit(message)
        runCatching { teardown() }
        runCatching { wipeStreamCache() }
    }

    /**
     * One zone per reader (DEFAULT), a band behind it and spare work past it (LOW),
     * the tail (DEFAULT), everything else in the file IGNORE.
     */
    private fun applyZone(h: TorrentHandle, targets: List<Int>, width: Int, back: Int, rushTail: Boolean, whole: Boolean, seed: Int = -1, seedWidth: Int = 0) {
        val prios = runCatching { h.piecePriorities() }.getOrNull() ?: return
        // A re-added magnet without its metadata drops every priority: try again next tick.
        if (prios.size <= lastPiece) return
        // The seed is a guess the player has not followed yet: its pre-roll pieces, nothing behind it. See seedPiece.
        val widths = targets.map { if (it == seed) minOf(width, seedWidth) else width }
        val zones = targets.mapIndexed { i, t -> t..minOf(t + widths[i], lastPiece) }
        val behind = targets.mapNotNull { if (it > firstPiece && it != seed) maxOf(firstPiece, it - back)..(it - 1) else null }
        // Spare work keeps the wanted set from ever completing — a "finished" torrent drops its seeds.
        // At least one piece, so pre-roll's one-piece zones keep it too.
        // Narrowed, half the zone: the full stretch is for when the player has film in hand.
        val pieceBytes = info?.pieceLength()?.toLong()?.coerceAtLeast(1L) ?: return
        val full = (readaheadBytes / pieceBytes).toInt()
        val spare = targets.mapIndexed { i, t -> (t + widths[i] + 1)..minOf(t + widths[i] + maxOf(1, if (widths[i] >= full) (spareAhead / pieceBytes).toInt() else widths[i] / 2), lastPiece) }
        val tail = tailFrom(rushTail)
        for (p in firstPiece..lastPiece) {
            if (p >= prios.size) break
            prios[p] = when {
                p in subPieces || p >= tail && !rushTail || zones.any { p in it } -> Priority.DEFAULT
                p >= tail -> Priority.LOW
                spare.any { p in it } || behind.any { p in it } -> Priority.LOW
                whole -> Priority.LOW
                else -> Priority.IGNORE
            }
        }
        // The next episode's head and index, behind everything else: see prefetch.
        for (p in prefetchPieces) if (p in prios.indices && p !in firstPiece..lastPiece) prios[p] = Priority.LOW
        runCatching { h.prioritizePieces(prios) }
        zoneIgnored = (firstPiece..lastPiece).firstOrNull { prios[it] == Priority.IGNORE } ?: -1
        // A rewrite can bring sequential back with it, and then in-order requests
        // fill every slot ahead of the deadlines.
        runCatching { h.unsetFlags(TorrentFlags.SEQUENTIAL_DOWNLOAD) }
        runCatching { h.clearPieceDeadlines() }
        deadlined.clear()
        zoneStarts = targets
        zoneWidth = width
        zoneRushedTail = rushTail
        zoneWhole = whole
        zoneSeed = seed
        log("zone: ${zones.joinToString(", ") { "${it.first}..${it.last}" }} (back $back, tail ${if (tail > lastPiece) "none" else "$tail..$lastPiece"})")
    }

    /**
     * The first piece of the tail wanted for its own sake: the index before the player opens, the
     * whole tail after — and none of it, ever, when the index is known to be up front.
     */
    private fun tailFrom(open: Boolean) = if (open && indexPiece <= lastPiece) tailPiece else indexPiece

    /**
     * Once the file's first blocks are on disk: is it an MP4, and where is its index ([mp4Index])?
     * Up front, as small web encodes have it, it is 2–4MB the player reads whole before anything else — past the
     * header the pre-roll fetched, so each piece of it was a wait of its own after the player opened
     * (Parasite, 512KB pieces: nine of them, 24s). Now it is all pre-roll, and the tail is left alone.
     * At the end, the pre-roll fetches from exactly where it starts: Obsession waited 15s on the
     * piece before the last. Anything else, a Matroska file, keeps the guess ([INDEX_BYTES]).
     */
    // ponytail: MP4 only. A Matroska SeekHead gives its cues' position the same way; parse it if the guess keeps missing.
    private fun sniff(ti: TorrentInfo) {
        val size = ti.files().fileSize(fileIndex)
        val can = readableRun(0L, minOf(SNIFF_BYTES.toLong(), size).toInt())
        if (can < 16 || can <= sniffedBytes) return
        val head = ByteArray(can)
        java.io.RandomAccessFile(File(saveDir, ti.files().filePath(fileIndex)), "r").use { it.readFully(head) }
        sniffedBytes = can
        val moov = mp4Index(head, size) ?: return
        sniffedBytes = SNIFF_BYTES
        if (moov.first == 0L) {
            headWant = minOf(moov.last + 1, MOOV_MAX)
            indexPiece = lastPiece + 1
            indexFrom = size
            log("index: up front, ${(moov.last + 1) / 1024}KB — fetched with the header")
        } else {
            indexPiece = maxOf(tailPiece, pieceAt(moov.first))
            indexFrom = moov.first
            log("index: at the end, from piece $indexPiece of $lastPiece")
        }
        // The pieces wanted have changed: the next applyZone puts that into the priorities.
        zoneWidth = -1
    }

    private fun contiguousFrom(h: TorrentHandle, ti: TorrentInfo, from: Int): Long {
        var have = 0L
        var p = from
        // All of them in one question: havePiece waits on the network thread once per piece.
        val got = h.status(TorrentHandle.QUERY_PIECES).pieces()
        while (p <= lastPiece && p < got.size() && got.getBit(p)) {
            have += ti.pieceLength()
            p++
        }
        return have
    }

    /**
     * [contiguousFrom], carried on into the piece it stops at: the blocks of that piece already on
     * disk. [into] is where the reader starts in piece [from], and only counts while that piece is
     * the one still arriving. What a reader there would get before it had to wait.
     */
    private fun contiguousBytes(h: TorrentHandle, ti: TorrentInfo, from: Int, into: Int): Long {
        val whole = contiguousFrom(h, ti, from)
        if (!SERVE_BLOCKS) return whole
        val next = from + (whole / ti.pieceLength().coerceAtLeast(1)).toInt()
        if (next > lastPiece) return whole
        val done = blocksOf(h, next) ?: return whole
        val size = ti.pieceSize(next)
        return whole + synchronized(done) { finishedRun(done, if (next == from) into else 0, size) }
    }

    /** A block of some torrent is on disk. On the alert thread, once per 16KB that arrives. */
    private fun noteBlock(a: BlockFinishedAlert) {
        val piece = a.pieceIndex()
        val block = a.blockIndex()
        if (piece < 0 || block < 0) return
        val id = runCatching { a.handle().swig().id() }.getOrNull() ?: return
        val done = partial.getOrPut(id) { ConcurrentHashMap() }.getOrPut(piece) { BitSet() }
        synchronized(done) { done.set(block) }
    }

    /** The release's subtitle files can be read whole. Not once their pieces are: one of 100KB waited for 4MB. */
    private fun subsHere(ti: TorrentInfo) = subIndexes.all { i ->
        val size = ti.files().fileSize(i).toInt()
        runCatching { readableRun(0L, size, i) >= size }.getOrDefault(true)
    }

    /** The blocks of [piece] on disk, or null: none of it has landed, or it is whole and forgotten. */
    private fun blocksOf(h: TorrentHandle, piece: Int): BitSet? = partial[h.swig().id()]?.get(piece)

    /**
     * How many bytes from [offset] of the file can be read in one run, [want] at most: whole
     * pieces, and with [SERVE_BLOCKS] the finished blocks of the piece still arriving. The file is
     * sparse, so a read past this is zeros. Called by the server's threads, once per read.
     */
    private fun readableRun(offset: Long, want: Int, file: Int = fileIndex): Int {
        val ti = info ?: return 0
        if (file < 0 || want <= 0) return 0
        // Mid-roll the torrent is out of the session: only the pieces the roll kept can be read.
        val roll = rollHave
        val h = handle
        val stop = offset + want
        var at = offset
        while (at < stop) {
            val spot = ti.mapFile(file, at, 1)
            val piece = spot.piece()
            val into = spot.start()
            val size = ti.pieceSize(piece)
            val left = size - into
            if (left <= 0) break
            if (roll?.contains(piece) ?: (h?.havePiece(piece) == true)) {
                at += left
                continue
            }
            if (!SERVE_BLOCKS || roll != null || h == null) break
            val done = blocksOf(h, piece) ?: break
            val run = synchronized(done) { finishedRun(done, into, size) }
            at += run
            if (run < left) break
        }
        return (minOf(at, stop) - offset).toInt()
    }

    private fun reportProgress(h: TorrentHandle, buffer: Int) {
        val status = h.status()
        progress.value = Progress(
            buffer = buffer,
            progress = (status.progress() * 100f).coerceIn(0f, 100f),
            speed = status.downloadRate(),
            seeds = status.numSeeds(),
            peers = status.numPeers(),
            dhtNodes = session.stats().dhtNodes().toInt(),
            state = status.state().name,
            // With its index up front the player opens on nearly all it needs: 5-20s to there and 0.3-1s after, in one
            // day's plays. With the index at the end about as long again. A resume still has its spot to fetch.
            opens = if (headWant > 0 && startPiece == firstPiece) 95 else 50,
        )
    }

    /** A partial piece's blocks, for the stall log. */
    private fun pieceState(h: TorrentHandle, piece: Int): String {
        val q = runCatching { h.downloadQueue }.getOrNull()?.firstOrNull { it.pieceIndex() == piece }
            ?: return "nothing requested yet"
        return "${q.finished()} done, ${q.writing()} writing, ${q.requested()} requested of ${q.blocksInPiece()} blocks"
    }

    /**
     * A piece down to its last blocks: disconnects the peers sitting on requests, which is the only
     * way this libtorrent has of getting a block back. An IP filter is how a peer is disconnected
     * here; it comes off again [DROP_MS] later, or when the stream ends.
     */
    private fun dropStalled(h: TorrentHandle, piece: Int, clock: Long) {
        if (!hung(h, piece, clock)) return
        val left = blocksLeft(h, piece)
        val found = peer_info_vector().also { h.swig().get_peer_info(it) }
        val peers = (0 until found.size).map { i ->
            val p = found.get(i)
            PeerLoad(PeerInfo(p).ip().removePrefix("tcp://").substringBeforeLast(':').trim('[', ']'), p.getDownload_queue_length(), p.getPayload_down_speed())
        }
        val connected = h.status().numPeers()
        val stalled = stalledPeers(peers, connected)
        if (stalled.isEmpty()) return
        log("stalled: dropping ${stalled.size} of $connected peers holding up piece $piece ($left blocks left)")
        stalled.forEach { dropped[it] = clock }
        applyDropped()
    }

    /** Every tick, not only at the next drop: a film playing steadily has none, and a small swarm needs those peers back. */
    private fun expireDropped(clock: Long) {
        if (dropped.values.removeIf { clock - it > DROP_MS }) runCatching { applyDropped() }
    }

    /**
     * The piece the player waits on is down to blocks only slow peers hold: its last few, or — however
     * many — every one still missing out with a peer for [STUCK_PIECE_MS]. A 4MB piece has 256 blocks:
     * piece 1774 of a 4K resume sat 12s at 21 left, all asked for, read-ahead open and nobody dropped,
     * because only 8 or fewer counted.
     */
    private fun hung(h: TorrentHandle, piece: Int, clock: Long): Boolean =
        blocksLeft(h, piece) <= LAST_BLOCKS || (clock - blockedFrom > STUCK_PIECE_MS && allRequested(h, piece))

    /** Blocks of a piece still to arrive; a piece not begun counts as all of them. */
    private fun blocksLeft(h: TorrentHandle, piece: Int): Int =
        runCatching { h.downloadQueue }.getOrNull()?.firstOrNull { it.pieceIndex() == piece }?.let { it.blocksInPiece() - it.finished() - it.writing() } ?: Int.MAX_VALUE

    private fun applyDropped() {
        val filter = ip_filter()
        dropped.keys.forEach { ip ->
            val ec = error_code()
            val at = address.from_string(ip, ec)
            if (ec.value() == 0) filter.add_rule(at, at, ip_filter.access_flags.blocked.swigValue().toLong())
        }
        session.swig().set_ip_filter(filter)
    }

    /** No block of the piece is left to hand out: what remains waits on peers already asked. */
    private fun allRequested(h: TorrentHandle, piece: Int): Boolean {
        val q = runCatching { h.downloadQueue }.getOrNull()?.firstOrNull { it.pieceIndex() == piece } ?: return false
        return q.finished() + q.writing() + q.requested() >= q.blocksInPiece()
    }

    /**
     * Where the player is reading, 0–1 of the file's bytes; -1 with no open reader.
     * Saved with the resume point: a variable-bitrate file is nowhere near as far
     * through its bytes as through its running time. A tail reader is the index.
     */
    fun readRatio(): Double = runCatching {
        val size = info?.files()?.fileSize(fileIndex)?.takeIf { it > 0 }
        val at = readers.values.filter { pieceAt(it) < tailPiece }.minOrNull()
        if (size == null || at == null) -1.0 else at.toDouble() / size
    }.getOrDefault(-1.0)

    /**
     * Bytes of the file on disk straight on from where the player reads: what would play with nothing
     * more from peers — the real buffer, where the player's own holds only its few seconds of read-ahead.
     * -1 with no torrent or no open reader (a link, a finished download).
     */
    fun bytesAhead(): Long = runCatching {
        val h = handle ?: return@runCatching -1L
        val ti = info ?: return@runCatching -1L
        val size = ti.files().fileSize(fileIndex).takeIf { it > 0 } ?: return@runCatching -1L
        val at = readers.values.filter { pieceAt(it) < tailPiece }.minOrNull() ?: return@runCatching -1L
        val start = ti.mapFile(fileIndex, at.coerceAtLeast(0), 1)
        // The reader's own piece counts from where it reads in it, then every whole piece after it.
        (contiguousFrom(h, ti, start.piece()) - start.start()).coerceIn(0L, size - at)
    }.getOrDefault(-1L)

    /** Piece holding the given byte offset within the selected file. */
    private fun pieceAt(offset: Long): Int {
        val ti = info ?: return firstPiece
        return ti.mapFile(fileIndex, offset.coerceAtLeast(0), 1).piece()
    }

    /* -------------------------------------------------------------- teardown */

    /**
     * @param keep info-hash of a torrent about to be played again — removing and
     *   re-adding it would throw away its peers and pieces.
     */
    private fun teardown(keep: String? = null) {
        persistPeers()
        persistSession()
        server?.stop()
        server = null
        stopPolling()

        val keeping = keep != null && keep == infoHashHex
        // Read the paths before the torrent leaves the session: afterwards it is a
        // use-after-free that takes the process down.
        val doomed: List<String> = if (!keeping && keep != null) {
            info?.let { old ->
                runCatching {
                    val files = old.files()
                    listOf(old.name()) + (0 until files.numFiles()).map { files.filePath(it) }
                }.getOrDefault(emptyList())
            } ?: emptyList()
        } else {
            emptyList()
        }
        handle?.let { h ->
            if (h.isValid) {
                h.clearPieceDeadlines()
                if (!keeping) {
                    session.remove(h)
                    forgetMeta()
                }
            }
        }
        dropWarm(keep)
        if (dropped.isNotEmpty()) {
            dropped.clear()
            runCatching { applyDropped() }
        }

        // play() may already have the next torrent writing into saveDir: with `keep`,
        // only the outgoing torrent's tree goes.
        if (!keeping) {
            if (keep == null) {
                wipeStreamCache()
            } else if (doomed.isNotEmpty()) {
                runCatching {
                    File(saveDir, doomed.first()).deleteRecursively()
                    doomed.drop(1).forEach { File(saveDir, it).delete() }
                }
            }
        }

        deadlined.clear()
        // A torrent kept for the next play, or warmed for it, still has its part-pieces, and the blocks in them.
        if (!keeping) {
            val warmed = runCatching { warm?.takeIf { it.isValid }?.swig()?.id() }.getOrNull()
            partial.keys.removeAll { it != warmed }
        }
        readers.clear()
        lately.clear()
        blockingPiece = -1
        zoneStarts = emptyList()
        zoneIgnored = -1
        zoneWidth = -1
        zoneRushedTail = false
        zoneWhole = false
        subtitleFiles = emptyList()
        subPieces = emptySet()
        subIndexes = emptyList()
        wantedFiles = intArrayOf()
        handle = null
        info = null
        infoHashHex = null
        fileIndex = -1
        announcedReady = false
        pictureUp = false
        readyAt = 0L
        lastDataAt = 0L
        lastShakeAt = 0L
        peerSaveTick = 0
        cacheCapBytes = 0L
        lastRollTick = -1000
        lastReaderAt = 0L
        resumeReadAt = -1L
        playheadRatio = -1.0
        checkpointed = emptyList()
        sourceRate = 0L
        readaheadBytes = READAHEAD_BYTES
    }

    /* ---------------------------------------------------------------- utils */

    /** Never throws: teardown calls it partway through. */
    private fun wipeStreamCache() {
        runCatching { File(context.cacheDir, "torrents").takeIf { it.exists() }?.deleteRecursively() }
        runCatching { context.getExternalFilesDir(null)?.let { File(it, "torrents") }?.takeIf { it.exists() }?.deleteRecursively() }
        val dir = runCatching { saveDir }.getOrNull() ?: return
        // All but the starts kept of films stopped earlier.
        val kept = keptNames()
        runCatching { dir.listFiles()?.forEach { if (it.name !in kept) it.deleteRecursively() } }
        runCatching { dir.mkdirs() }
    }

    /** Piece data left by sessions that never stopped cleanly; this torrent's tree stays, and every kept start. */
    private fun cleanOrphans(ti: TorrentInfo) {
        val dir = runCatching { saveDir }.getOrNull() ?: return
        val mine = safeName(ti.name())
        // libtorrent's part file sits beside the torrent's folder, not in it: a piece shared with a file not wanted
        // keeps that file's share there. Swept, a pack's next episode lost the end of its boundary piece while
        // libtorrent still claimed it — Media3 hit the hole reading the index and gave up ("Source error").
        val parts = partFileOf(ti.infoHash().toHex())
        val kept = keptNames()
        dir.listFiles()?.forEach { child ->
            if (child.name == ti.name() || safeName(child.name) == mine || child.name == parts || child.name in kept) return@forEach
            runCatching { child.deleteRecursively() }
        }
    }

    /**
     * Not by [keepStarts]: the launch's sweep runs in the constructor, before the app can switch it on, and
     * wiped every kept start, so a film was only quick again until the app closed. Only an engine keeping
     * starts writes the list, so with the setting off it is empty.
     */
    private fun keptNames(): Set<String> = runCatching { starts.names() }.getOrDefault(emptySet())

    /** What [stop] keeps of a film, worked out while its metadata is still alive. */
    private class StartPlan(
        val hash: Sha1Hash, val hex: String, val name: String, val file: File, val cuts: List<Cut>, val kit: StartKits.Kit, val at: Long,
        /** The pack's other files and what goes of each ([besideCuts]: null, all of it). */
        val beside: List<Pair<File, List<Pair<Long, Long>>?>> = emptyList(),
    )

    /** Where the picture is, in bytes of the file, as [Watch] last saved it; below zero, not known. */
    @Volatile var playheadRatio = -1.0

    /** Where the player is reading the film itself — not the header or the index at the end, which it also reads. */
    private fun playingNow(): Long? = (readers.values + lately.values.map { it.first })
        .filter { it >= ROLL_HEAD_KEEP && runCatching { pieceAt(it) < tailPiece }.getOrDefault(false) }
        .maxOrNull()

    /**
     * The start kept of the playing file around byte [at]: the cuts that free the rest, and the kit — the
     * header, the pieces about the spot and the end, whole ones and the blocks of those still arriving.
     */
    private fun startOf(h: TorrentHandle, ti: TorrentInfo, hex: String, at: Long): Pair<List<Cut>, StartKits.Kit> {
        val files = ti.files()
        val size = files.fileSize(fileIndex)
        val pieceLen = ti.pieceLength().toLong()
        val behind = (sourceRate * START_BEHIND_SECONDS).coerceIn(START_BEHIND_MIN, START_BEHIND_MAX)
        // Where this play's resume really landed, as the player's first read of the film: the spot [at] comes from a
        // byte estimate made while it played, a piece or two off on a variable-bitrate file. A replay of S01E39 read
        // piece 1951 while the kept start began at 1952 — 11-17s on one 16MB piece — and every stop kept the same miss.
        val landed = resumeReadAt.takeIf { it >= 0 && kotlin.math.abs(at - it) <= 2 * START_BEHIND_MAX }
        val from = minOf(at - behind, landed ?: Long.MAX_VALUE)
        val to = maxOf(at, landed ?: at) + START_AHEAD_BYTES
        val cuts = rollCuts(files.fileOffset(fileIndex), size, from, to, tailPiece, pieceLen)
        val within = (firstPiece..lastPiece).filterNot { p -> cuts.any { p in it.pieces } }
        val whole = within.filter { runCatching { h.havePiece(it) }.getOrDefault(false) }
        // The header and the resume spot are read block by block long before their 8MB pieces are whole:
        // stopped early, only whole ones were kept, and the next play waited on the header all over again.
        val blocks = within.filterNot { it in whole }.mapNotNull { p ->
            blocksOf(h, p)?.let { b -> synchronized(b) { b.stream().toArray().toList() } }?.takeIf { it.isNotEmpty() }?.let { p to it }
        }.toMap()
        val next = nextHead(h).filterNot { it in whole }
        val bytes = (whole.size + next.size) * pieceLen + blocks.values.sumOf { it.size } * BLOCK_BYTES
        return cuts to StartKits.Kit(hex, ti.name(), whole + next, bytes, System.currentTimeMillis(), blocks, files.filePath(fileIndex), files.fileOffset(fileIndex), size, pieceLen)
    }

    /**
     * The next episode's header and index that [prefetch] brought in whole, kept with the start: a stop threw them away,
     * and E49 of a pack, opened after a break, waited 40s on its first 16MB piece from a swarm still warming up.
     */
    private fun nextHead(h: TorrentHandle): List<Int> = prefetchPieces.filter { runCatching { h.havePiece(it) }.getOrDefault(false) }

    /** While it plays, the start as it stands: an app closed or killed mid-film still opens quickly next time. */
    private fun checkpointStart(h: TorrentHandle, ti: TorrentInfo) {
        if (!keepStarts || !announcedReady || fileIndex < 0) return
        val hex = infoHashHex ?: return
        val size = ti.files().fileSize(fileIndex)
        val at = playheadRatio.takeIf { it in 0.0..START_WATCHED }?.let { (size * it).toLong() } ?: playingNow() ?: return
        // Whole pieces only: a block counts as arrived before it is surely on disk, and a kill now would
        // leave the list promising blocks the player then read as zeros. A stop flushes first; this can't.
        val kit = startOf(h, ti, hex, at).second.let { it.copy(blocks = emptyMap(), bytes = it.pieces.size * ti.pieceLength().toLong()) }
        // Written only when it changes: this runs every couple of seconds.
        if (kit.pieces.isEmpty() || kit.pieces == checkpointed) return
        checkpointed = kit.pieces
        starts.put(kit)
    }

    /** The playing film's bytes per second of running time, or 0 not known: how much a kept start reaches back. */
    @Volatile private var sourceRate = 0L

    /** The pieces the last checkpoint wrote, so an unchanged start isn't written again. */
    @Volatile private var checkpointed: List<Int> = emptyList()

    /**
     * The start a stopped film keeps — the header, the index at the end, and the pieces around where it was
     * left — or null to wipe it as before: the setting is off, it never got going, or it was watched to the end.
     */
    private fun planStart(h: TorrentHandle, resumeFraction: Double?, playingAt: Long?): StartPlan? {
        if (!keepStarts || !announcedReady || fileIndex < 0) return null
        val ti = info ?: return null
        val hex = infoHashHex ?: return null
        val files = ti.files()
        val size = files.fileSize(fileIndex)
        val pieceLen = ti.pieceLength().toLong()
        // At the end it has been watched: nothing of it to come back to — only the next episode's head, if it came.
        val watched = resumeFraction != null && resumeFraction > START_WATCHED
        val (cuts, kit, at) = if (watched) {
            val next = nextHead(h)
            if (next.isEmpty()) {
                runCatching { starts.forget(hex) }
                return null
            }
            Triple(emptyList(), StartKits.Kit(hex, ti.name(), next, next.size * pieceLen, System.currentTimeMillis(), emptyMap(), files.filePath(fileIndex), files.fileOffset(fileIndex), size, pieceLen), 0L)
        } else {
            // The playhead in bytes, as the resume will aim; else where the player was reading, a little ahead of it.
            val at = resumeFraction?.let { (size * it).toLong() } ?: playingAt ?: return null
            startOf(h, ti, hex, at).let { (c, k) -> Triple(c, k, at) }
        }
        if (kit.pieces.isEmpty() && kit.blocks.isEmpty()) return null
        // A kept start spares the pack's whole folder, so the episodes reached with Next — whole, from the same
        // torrent — stayed beside it: 11GB of a season watched through on the phone. They go, bar the pieces kept
        // (a shared boundary piece, the next episode's head); this one's subtitles stay. Watched, this one goes too.
        val keep = kit.pieces.map { it * pieceLen to (it + 1L) * pieceLen } + if (watched) emptyList() else listOf(firstPiece * pieceLen to (lastPiece + 1L) * pieceLen)
        val beside = (0 until files.numFiles()).filter { (it !in wantedFiles || (watched && it == fileIndex)) && files.fileSize(it) > 0 }.map { i ->
            File(saveDir, files.filePath(i)) to besideCuts(files.fileOffset(i), files.fileSize(i), keep)
        }
        return StartPlan(h.infoHash(), hex, ti.name(), File(saveDir, files.filePath(fileIndex)), cuts, kit, at, beside)
    }

    /** After the removal: the rest of the file punched out, and the start remembered for the next play. */
    private fun keepStart(plan: StartPlan) {
        var waited = 0
        while (session.find(plan.hash) != null && waited < REMOVE_WAIT_MS) {
            Thread.sleep(50)
            waited += 50
        }
        // Holes punched under a torrent still writing would come back filled; and where they can't be
        // punched the whole file would stay. Either way, nothing is kept.
        val err = if (session.find(plan.hash) != null) -2 else plan.cuts.firstNotNullOfOrNull { c -> Holes.punch(plan.file, c.from, c.to - c.from).takeIf { it != 0 } } ?: 0
        if (err != 0) {
            log("start: not kept (error $err)")
            runCatching { starts.forget(plan.hex) }
            return
        }
        var freed = 0L
        plan.beside.forEach { (f, cuts) ->
            if (!f.exists()) return@forEach
            val len = f.length()
            if (cuts == null) { if (f.delete()) freed += len } else cuts.forEach { (from, to) -> if (to > from && Holes.punch(f, from, to - from) == 0) freed += to - from }
        }
        if (freed > 0) log("start: freed ${freed / 1024 / 1024}MB of the pack's other files")
        val kit = plan.kit
        starts.put(kit.copy(savedAt = System.currentTimeMillis()))
        log("start: kept ${kit.pieces.size} piece(s) and ${kit.blocks.size} part-done, ${kit.bytes / 1024 / 1024}MB, around byte ${plan.at} — ${kit.pieces.joinToString(",")}${if (kit.blocks.isEmpty()) "" else " + " + kit.blocks.entries.joinToString(",") { "${it.key}(${it.value.size})" }}")
    }

    private fun safeName(name: String) = name.replace(Regex("[\\\\/:*?\"<>|]+"), "_").trim().ifBlank { "download" }

    /** libtorrent takes magnet:/http: URLs or a bare path, not file:// */
    private fun normalize(uri: String) = if (uri.startsWith("file://")) Uri.parse(uri).path ?: uri else uri

    /** Also written here, timestamped, when set: some phones (vivo) keep app logs out of logcat. Restarts past 1 MB. */
    @Volatile
    var logFile: File? = null
    private val stamp = java.text.SimpleDateFormat("HH:mm:ss.SSS", java.util.Locale.US)

    /** For the rest of the app — TorBox, the player — into the same log: the one a vivo phone keeps. */
    fun note(message: String) = log(message)

    /** The picture is up: the whole wait, which "ready in" stops short of when a resume has further to go. */
    fun noteStarted() {
        pictureUp = true
        if (handle != null || externalOn) log("first picture ${(System.currentTimeMillis() - readyAt) / 1000}s after play${if (externalOn) " (external engine)" else ""}")
    }

    private fun log(message: String) {
        Log.i(TAG, message)
        val f = logFile ?: return
        synchronized(stamp) {
            runCatching {
                if (f.length() > 1_000_000) f.writeText("")
                f.appendText("${stamp.format(java.util.Date())} $message\n")
            }
        }
    }
}
