package com.torrentviewer.core

import android.content.Context
import android.media.MediaCodecInfo.CodecProfileLevel
import android.net.Uri
import android.os.SystemClock
import android.util.Log
import android.view.Gravity
import android.view.SurfaceView
import androidx.annotation.OptIn
import androidx.media3.common.AudioAttributes
import androidx.media3.common.C
import androidx.media3.common.Format
import androidx.media3.common.MediaItem
import androidx.media3.common.MimeTypes
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.common.TrackGroup
import androidx.media3.common.TrackSelectionOverride
import androidx.media3.common.VideoSize
import androidx.media3.common.text.Cue
import androidx.media3.common.text.CueGroup
import androidx.media3.common.util.UnstableApi
import androidx.media3.datasource.DefaultDataSource
import androidx.media3.datasource.DefaultHttpDataSource
import androidx.media3.datasource.DataSource
import androidx.media3.datasource.DataSpec
import androidx.media3.exoplayer.DefaultLoadControl
import androidx.media3.exoplayer.audio.AudioSink
import androidx.media3.exoplayer.audio.ForwardingAudioSink
import androidx.media3.exoplayer.DefaultRenderersFactory
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.LoadControl
import androidx.media3.exoplayer.SeekParameters
import androidx.media3.exoplayer.analytics.AnalyticsListener
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory
import androidx.media3.exoplayer.upstream.DefaultAllocator
import androidx.media3.exoplayer.mediacodec.MediaCodecUtil
import androidx.media3.extractor.DefaultExtractorsFactory
import androidx.media3.extractor.Extractor
import androidx.media3.extractor.ExtractorOutput
import androidx.media3.extractor.ExtractorsFactory
import androidx.media3.extractor.ForwardingExtractor
import androidx.media3.extractor.ForwardingExtractorOutput
import androidx.media3.extractor.ForwardingExtractorsFactory
import androidx.media3.extractor.ForwardingTrackOutput
import androidx.media3.ui.AspectRatioFrameLayout
import androidx.media3.ui.SubtitleView
import org.videolan.libvlc.MediaPlayer.ScaleType
import java.io.File
import java.util.Locale
import androidx.media3.common.Tracks as MediaTracks

private const val TAG = "ExoView"

/** "" is the player's own; a font file gone or broken is too. */
private fun typefaceOf(font: String): android.graphics.Typeface? = when (font) {
    "" -> null
    "serif" -> android.graphics.Typeface.SERIF
    else -> runCatching { android.graphics.Typeface.createFromFile(font) }.getOrNull()
}

/** Subtitles' gap under them with the picture filling the screen, as a fraction of its height; Media3's own is 0.08. */
private const val FILLED_SUBTITLE_PADDING = 0.03f

/** ponytail: fixed 64 MB (~6 s of 4K) — the default 128 MB is a lot of heap on a weak TV; tune if 4K rebuffers. */
private const val BUFFER_BYTES = 64 * 1024 * 1024

/** Less film in hand than this and it is about to stop. [BUFFER_BYTES] is ~6s of a 4K remux. Calibration knob. */
private const val SHORT_SECONDS = 3.0

/** Media3's own rules, but for when to play: [startBufferMs], on how fast the film is coming in. */
@OptIn(UnstableApi::class)
private class SteadyStart : DefaultLoadControl(
    DefaultAllocator(true, C.DEFAULT_BUFFER_SEGMENT_SIZE),
    15_000, 15_000, 30_000, 30_000,
    START_BUFFER_MS.toInt(), START_BUFFER_MS.toInt(), START_BUFFER_MS.toInt(), START_BUFFER_MS.toInt(),
    BUFFER_BYTES, false, false, 0, false,
) {
    private var waitingSince = 0L
    private var askedAt = 0L
    private var had = 0L
    /** How much of what it takes to play is here, 0 to 1: the loading ring. */
    @Volatile var filled = 0f
        private set

    override fun shouldStartPlayback(parameters: LoadControl.Parameters): Boolean {
        val now = SystemClock.elapsedRealtime()
        val have = (parameters.bufferedDurationUs / 1000 / parameters.playbackSpeed).toLong()
        // Asked every 10ms while waiting and not at all while playing, so a gap, or less in hand than before, is a new wait.
        if (now - askedAt > 1_000 || have < had) waitingSince = now
        askedAt = now
        had = have
        val need = startBufferMs(have, now - waitingSince)
        filled = (have.toFloat() / need).coerceIn(0f, 1f)
        // Media3's own answer first: with its memory full it loads no more, and waiting on would never end.
        return super.shouldStartPlayback(parameters) &&
            (have >= need || getAllocator(parameters.playerId).totalBytesAllocated >= BUFFER_BYTES)
    }
}

/** A UHD disc's Dolby Vision: an ordinary HDR10 HEVC picture, with an extra layer a decoder without Dolby Vision skips. */
internal fun isDiscDolbyVision(codecs: String?) = codecs != null && (codecs.startsWith("dvhe.07") || codecs.startsWith("dvh1.07"))

/**
 * Media3 plays Dolby Vision profiles 4 and 8 as the HEVC they hold where there is no decoder for them, but not 7: a remux
 * of a UHD disc went to VLC, too heavy at 70Mb/s for a weak TV (dropped frames, gaps in the sound). Here 7 is named HEVC too.
 */
@OptIn(UnstableApi::class)
private class DiscDolbyVisionAsHevc(inner: ExtractorsFactory) : ForwardingExtractorsFactory(inner) {
    private val decoded by lazy {
        runCatching {
            MediaCodecUtil.getDecoderInfos(MimeTypes.VIDEO_DOLBY_VISION, false, false)
                .any { d -> d.profileLevels.any { it.profile == CodecProfileLevel.DolbyVisionProfileDvheDtb } }
        }.getOrDefault(false)
    }

    override fun createExtractors(): Array<Extractor> = super.createExtractors().map(::renaming).toTypedArray()

    override fun createExtractors(uri: Uri, responseHeaders: Map<String, List<String>>): Array<Extractor> =
        super.createExtractors(uri, responseHeaders).map(::renaming).toTypedArray()

    private fun renaming(extractor: Extractor): Extractor = object : ForwardingExtractor(extractor) {
        override fun init(output: ExtractorOutput) = super.init(object : ForwardingExtractorOutput(output) {
            override fun track(id: Int, type: Int) = super.track(id, type).let { track ->
                if (type != C.TRACK_TYPE_VIDEO) track else object : ForwardingTrackOutput(track) {
                    override fun format(format: Format) = super.format(
                        if (!isDiscDolbyVision(format.codecs) || decoded) format
                        else format.buildUpon().setSampleMimeType(MimeTypes.VIDEO_H265).setCodecs(null).build(),
                    )
                }
            }
        })
    }
}

/** Plays the sound [delayUs] later than the picture, which Media3 can't: the picture keeps to the sound's clock, so that clock is moved. */
@OptIn(UnstableApi::class)
private class ShiftedSink(inner: AudioSink) : ForwardingAudioSink(inner) {
    @Volatile var delayUs = 0L

    override fun getCurrentPositionUs(sourceEnded: Boolean): Long =
        super.getCurrentPositionUs(sourceEnded).let { if (it == AudioSink.CURRENT_POSITION_NOT_SET) it else it + delayUs }
}

/** The film's first bytes as the player reads them, kept for its chapters (see [matroskaChapters]): asking for them again would set the torrent back to its start. */
private class Head {
    /** The film's own address: subtitle files come through the same source. */
    @Volatile var of: String? = null
        set(value) {
            if (value != field) bytes.reset()
            field = value
        }
    val bytes = java.io.ByteArrayOutputStream()
}

/** ponytail: chapters behind more than this much of fonts and covers aren't found; read on past them if films turn up without theirs. */
private const val HEAD_BYTES = 2 * 1024 * 1024

@OptIn(UnstableApi::class)
private class KeepsHead(private val inner: DataSource, private val head: Head) : DataSource by inner {
    private var at = -1L

    override fun open(spec: DataSpec): Long {
        at = if (spec.uri.toString() == head.of) spec.position else -1L
        return inner.open(spec)
    }

    override fun read(buffer: ByteArray, offset: Int, length: Int): Int = inner.read(buffer, offset, length).also { n ->
        if (n > 0 && at >= 0) synchronized(head) {
            if (at == head.bytes.size().toLong() && at < HEAD_BYTES) head.bytes.write(buffer, offset, n)
            at += n
        }
    }

    // Java's default method: "by" passes it over.
    override fun getResponseHeaders(): Map<String, List<String>> = inner.responseHeaders
}

/** Sidecar subtitle types by extension; anything else waits for VLC. */
internal fun subtitleMime(path: String): String? = when (path.substringAfterLast('.', "").lowercase()) {
    "srt" -> MimeTypes.APPLICATION_SUBRIP
    "ass", "ssa" -> MimeTypes.TEXT_SSA
    "vtt" -> MimeTypes.TEXT_VTT
    else -> null
}

/**
 * [f], or a copy of it in UTF-8 when it is in an older encoding (Windows-1251, -1256…): Media3 reads every
 * subtitle as UTF-8, and its accents and whole alphabets came out as �. Which one goes by its language.
 */
internal fun inUtf8(f: File, dir: File): File = runCatching {
    val bytes = f.readBytes()
    // UTF-16 says so in its first two bytes, and Media3 reads those.
    if (isUtf8(bytes) || (bytes.size > 1 && setOf(bytes[0], bytes[1]) == setOf(0xFF.toByte(), 0xFE.toByte()))) return f
    val text = String(bytes, charset(oldCharset(f.nameWithoutExtension)))
    File(dir, "utf8-${f.path.hashCode().toUInt().toString(16)}.${f.extension}").apply { writeText(text) }
}.getOrDefault(f)

/**
 * The encoding subtitles in a language were written in before UTF-8, the language being the one [name] says.
 * ponytail: a file that names none is read as Western European; guess by its letters if those turn up wrong.
 */
internal fun oldCharset(name: String): String {
    val words = name.replace('_', ' ').replace('.', ' ')
    // "RU Film 2020", as saveSubtitle names them, or the language's own words anywhere.
    val lang = LANGS.find { words.startsWith(it.code + " ") || words == it.code } ?: LANGS.find { it.match.containsMatchIn(words) }
    return when (lang?.code) {
        "RU" -> "windows-1251"
        "AR", "FA" -> "windows-1256"
        "EL" -> "windows-1253"
        "TR" -> "windows-1254"
        "HE" -> "windows-1255"
        "VI" -> "windows-1258"
        "PL", "HR", "SR", "BS", "RO" -> "windows-1250"
        "TH" -> "windows-874"
        "JA" -> "Shift_JIS"
        "KO" -> "EUC-KR"
        "ZH" -> "GB18030"
        else -> "windows-1252"
    }
}

internal fun isUtf8(bytes: ByteArray) = runCatching { Charsets.UTF_8.newDecoder().decode(java.nio.ByteBuffer.wrap(bytes)) }.isSuccess

/**
 * A video surface backed by Media3. The picture goes straight from the hardware decoder to
 * a SurfaceView; subtitles are a plain view above it, so a new line never touches the video
 * pipeline — what keeps 4K smooth on a weak TV. Anything it cannot play goes to
 * [onUnsupported], and the player screen falls back to [VlcView].
 */
@OptIn(UnstableApi::class)
class ExoView(context: Context) : Video(context) {
    private val frame = AspectRatioFrameLayout(context)
    private val surface = SurfaceView(context)
    private val subtitleView = SubtitleView(context)
    private var player: ExoPlayer? = null
    private var load: SteadyStart? = null
    private var sink: ShiftedSink? = null
    private var audioDelayMs = 0L
    private val head = Head()
    private var dryAt = 0L

    private var source: String? = null
    private var startMs = 0L

    private var subDelayMs = 0L
    /** Lines logged since the tracks last changed: see onCues. */
    private var cuesSeen = 0

    /**
     * Media3 has no subtitle offset, but the cues pass through here: later is holding each
     * one back. Earlier would need cues before they are due, which only libVLC can do.
     */
    override fun setSubtitleDelay(ms: Long): Boolean {
        if (ms < 0) return false
        subDelayMs = ms
        return true
    }

    /** Media3 draws the cues itself, so a change shows on the next line. Sizes match libVLC's: 1/n of the height. */
    override var subtitleStyle: SubtitleStyle? = null
        set(value) {
            field = value
            if (value == null) {
                subtitleView.setUserDefaultStyle()
                subtitleView.setUserDefaultTextSize()
                return
            }
            subtitleView.setStyle(
                androidx.media3.ui.CaptionStyleCompat(
                    if (value.yellow) android.graphics.Color.YELLOW else android.graphics.Color.WHITE,
                    if (value.box) 0xA0000000.toInt() else android.graphics.Color.TRANSPARENT,
                    android.graphics.Color.TRANSPARENT,
                    when {
                        value.box || value.edge == "none" -> androidx.media3.ui.CaptionStyleCompat.EDGE_TYPE_NONE
                        value.edge == "shadow" -> androidx.media3.ui.CaptionStyleCompat.EDGE_TYPE_DROP_SHADOW
                        else -> androidx.media3.ui.CaptionStyleCompat.EDGE_TYPE_OUTLINE
                    },
                    android.graphics.Color.BLACK,
                    typefaceOf(value.font),
                ),
            )
            subtitleView.setFractionalTextSize(1f / (SUB_SIZES[value.size] ?: 16))
            // A picture line already up takes the new size now, not with the next line.
            subtitleView.setCues(sized(shownCues))
            applyScale()
        }

    override var hideSounds = false
        set(value) {
            field = value
            subtitleView.setCues(sized(shownCues))
        }

    /** A line without its sounds; one that was nothing else is gone. A picture has no words to look in. */
    private fun quiet(cue: Cue): Cue? {
        val text = cue.text?.toString() ?: return cue
        val left = withoutSounds(text) ?: return null
        // The same words: the cue as it was, italics and all.
        return if (left == text.trim()) cue else cue.buildUpon().setText(left).build()
    }

    override fun setAudioDelay(ms: Long) {
        audioDelayMs = ms
        sink?.delayUs = ms * 1000
    }

    override fun chapters(): List<Chapter> = matroskaChapters(synchronized(head) { head.bytes.toByteArray() })

    /** The lines as Media3 last gave them, so a size step re-scales what is on screen. */
    private var shownCues: List<Cue> = emptyList()

    /**
     * Text sizes come from setFractionalTextSize, but a disc's subtitles (PGS, VobSub, DVB) are pictures,
     * which it never touches: on a BluRay's own track the size steps changed nothing. Those are scaled
     * here by the same steps, normal being the disc's size.
     */
    private fun sized(all: List<Cue>): List<Cue> {
        val cues = if (hideSounds) all.mapNotNull(::quiet) else all
        val k = subtitleStyle?.pictureScale() ?: return cues
        if ((k == 1f && subtitleStyle?.raise == 0) || cues.none { it.bitmap != null }) return cues
        return cues.map { if (it.bitmap == null) it else scaledPicture(it, k) }
    }

    @OptIn(UnstableApi::class)
    private fun scaledPicture(cue: Cue, k: Float): Cue {
        val w = cue.size
        val h = cue.bitmapHeight
        // Sized to the frame by Media3 itself (no box given), or placed by line number: left as it is.
        if (w == Cue.DIMEN_UNSET || h == Cue.DIMEN_UNSET || cue.line == Cue.DIMEN_UNSET || cue.lineType != Cue.LINE_TYPE_FRACTION || w <= 0f || h <= 0f) return cue
        fun start(at: Float, anchor: Int, length: Float) = when (anchor) {
            Cue.ANCHOR_TYPE_MIDDLE -> at - length / 2
            Cue.ANCHOR_TYPE_END -> at - length
            else -> at
        }
        val x = if (cue.position == Cue.DIMEN_UNSET) (1f - w) / 2 else start(cue.position, cue.positionAnchor, w)
        val (nx, y, nw, nh) = scaledBox(x, start(cue.line, cue.lineAnchor, h), w, h, k).toList()
        // Up with the rest; a line at the top of the picture stays where it is.
        val ny = if (y > 0.5f) y - (subtitleStyle?.raise ?: 0) / 100f else y
        return cue.buildUpon()
            .setPosition(nx).setPositionAnchor(Cue.ANCHOR_TYPE_START)
            .setLine(ny, Cue.LINE_TYPE_FRACTION).setLineAnchor(Cue.ANCHOR_TYPE_START)
            .setSize(nw).setBitmapHeight(nh)
            .build()
    }
    private var paused = false
    private var rate = 1f
    private var scale = ScaleType.SURFACE_BEST_FIT
    private var videoSize = VideoSize.UNKNOWN
    /** Indexes into the playable subtitle / audio tracks; text is off until one is picked. */
    private var wantedText: Int? = null
    private var wantedAudio: Int? = null
    private var defaultAudio = -1
    private var announced = false
    /** Announced before its length was known. */
    private var lengthless = false
    private var buffering = false
    private var gaveUp = false
    private var ioRetries = 0
    private var subtitleFiles: List<String> = emptyList()
    /** Sidecar files in the current media item: Media3 takes new ones only with a new item. */
    private var attached: List<String> = emptyList()
    private var subRetries = 0
    private val attachSubs = Runnable { attachPendingSubs() }
    private var videoDecoder: String? = null
    private var audioDecoder: String? = null
    private var bandwidthKbps = 0.0

    /** Media3 has no time events: the screen's clock is read four times a second. */
    private val tick = object : Runnable {
        override fun run() {
            player?.let { onTime(it.currentPosition) }
            postDelayed(this, 250)
        }
    }

    init {
        frame.addView(surface, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))
        addView(frame, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT, Gravity.CENTER))
        subtitleView.setUserDefaultStyle()
        subtitleView.setUserDefaultTextSize()
        // A subtitle file's own text size wins over ours by default — most .srt / .ass cues carry
        // one — so the player's size steps changed nothing. Ours always; its colours and italics stay.
        subtitleView.setApplyEmbeddedFontSizes(false)
        addView(subtitleView, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))
        keepScreenOn = true
    }

    override fun open(url: String, startAt: Long, cacheMs: Int, subtitles: List<String>) {
        source = url
        startMs = startAt
        subtitleFiles = subtitles
        subRetries = 0
        prepare()
    }

    /** Reopen at [ms] — abandons a read parked on a missing piece, and takes new sidecar files. */
    override fun reload(ms: Long) {
        if (source == null) return
        startMs = ms
        prepare()
    }

    override val time: Long get() = player?.currentPosition ?: 0L

    override val startFill: Float get() = load?.filled ?: 0f

    override val aheadSeconds: Double get() = (player?.totalBufferedDuration ?: 0L) / 1000.0
    override val short: Boolean get() = aheadSeconds < SHORT_SECONDS

    override fun seekTo(ms: Long) {
        player?.seekTo(ms)
    }

    override fun setPaused(value: Boolean) {
        paused = value
        keepScreenOn = !value
        player?.playWhenReady = !value
        onPlaying(!value)
    }

    override val isPaused: Boolean get() = paused

    override fun setRate(value: Float) {
        rate = value
        player?.setPlaybackSpeed(value)
    }

    override fun setSubtitleTrack(id: Int?) {
        wantedText = id
        val p = player ?: return
        if (id == null) {
            p.trackSelectionParameters = p.trackSelectionParameters.buildUpon()
                .setTrackTypeDisabled(C.TRACK_TYPE_TEXT, true).clearOverridesOfType(C.TRACK_TYPE_TEXT).build()
        } else {
            applyTracks(p.currentTracks)
        }
    }

    override fun setAudioTrack(id: Int) {
        wantedAudio = id
        player?.let { applyTracks(it.currentTracks) }
    }

    override fun setScale(type: ScaleType) {
        scale = type
        applyScale()
    }

    /** A file to turn on once the reload lists it; see [addSubtitleFiles]. */
    private var selectOnAttach: String? = null

    override fun addSubtitleFiles(paths: List<String>, select: Boolean) {
        subtitleFiles = (subtitleFiles + paths).distinct()
        if (select) selectOnAttach = paths.lastOrNull()
        subRetries = 0
        attachPendingSubs()
    }

    override fun stats(): Stats? {
        val p = player ?: return null
        val v = p.videoFormat
        val a = p.audioFormat
        val vc = p.videoDecoderCounters?.also { it.ensureUpdated() }
        val ac = p.audioDecoderCounters?.also { it.ensureUpdated() }
        return Stats(
            videoCodec = v?.sampleMimeType?.let(::codecName),
            width = v?.width?.coerceAtLeast(0) ?: 0,
            height = v?.height?.coerceAtLeast(0) ?: 0,
            fps = v?.frameRate?.takeIf { it > 0 }?.toDouble() ?: 0.0,
            audioCodec = a?.sampleMimeType?.let(::codecName),
            channels = a?.channelCount?.coerceAtLeast(0) ?: 0,
            sampleRate = a?.sampleRate?.coerceAtLeast(0) ?: 0,
            language = a?.language,
            inputKbps = bandwidthKbps,
            contentKbps = (v?.bitrate?.takeIf { it > 0 } ?: 0) / 1000.0,
            displayed = vc?.renderedOutputBufferCount ?: 0,
            lostFrames = (vc?.droppedBufferCount ?: 0) + (vc?.skippedOutputBufferCount ?: 0),
            lostBuffers = ac?.droppedBufferCount ?: 0,
            cacheMs = p.totalBufferedDuration.toInt(),
            engine = listOfNotNull("Media3", videoDecoder, audioDecoder).joinToString("  ·  "),
        )
    }

    private fun codecName(mime: String): String = when (mime) {
        MimeTypes.VIDEO_H264 -> "H.264"
        MimeTypes.VIDEO_H265 -> "HEVC"
        MimeTypes.VIDEO_AV1 -> "AV1"
        MimeTypes.VIDEO_VP9 -> "VP9"
        MimeTypes.VIDEO_MP4V, MimeTypes.VIDEO_DIVX -> "MPEG-4"
        MimeTypes.VIDEO_MPEG2 -> "MPEG-2"
        MimeTypes.AUDIO_AAC -> "AAC"
        MimeTypes.AUDIO_AC3 -> "Dolby Digital"
        MimeTypes.AUDIO_E_AC3 -> "Dolby Digital+"
        MimeTypes.AUDIO_E_AC3_JOC -> "Dolby Atmos"
        MimeTypes.AUDIO_TRUEHD -> "Dolby TrueHD"
        MimeTypes.AUDIO_DTS, MimeTypes.AUDIO_DTS_EXPRESS -> "DTS"
        MimeTypes.AUDIO_DTS_HD -> "DTS-HD"
        MimeTypes.AUDIO_OPUS -> "Opus"
        MimeTypes.AUDIO_VORBIS -> "Vorbis"
        MimeTypes.AUDIO_FLAC -> "FLAC"
        MimeTypes.AUDIO_MPEG -> "MP3"
        else -> mime.substringAfter('/').uppercase()
    }

    private val http = DefaultHttpDataSource.Factory()
        .setConnectTimeoutMs(15_000)
        // A read waits on a torrent piece that has not arrived; the default 8 s ended the film.
        .setReadTimeoutMs(120_000)

    private fun build(): ExoPlayer {
        val extractors = DiscDolbyVisionAsHevc(DefaultExtractorsFactory().setConstantBitrateSeekingEnabled(true))
        // The TV's own decoders first; FFmpeg for the audio it has none for (DTS, TrueHD, …).
        val renderers = object : DefaultRenderersFactory(context) {
            override fun buildAudioSink(context: Context, enableFloatOutput: Boolean, enableAudioOutputPlaybackParams: Boolean) =
                super.buildAudioSink(context, enableFloatOutput, enableAudioOutputPlaybackParams)?.let { s -> ShiftedSink(s).also { it.delayUs = audioDelayMs * 1000; sink = it } }
        }
            .setExtensionRendererMode(DefaultRenderersFactory.EXTENSION_RENDERER_MODE_ON)
            .setEnableDecoderFallback(true)
        return ExoPlayer.Builder(context, renderers)
            .setMediaSourceFactory(DefaultMediaSourceFactory(DataSource.Factory { KeepsHead(DefaultDataSource.Factory(context, http).createDataSource(), head) }, extractors))
            .setLoadControl(SteadyStart().also { load = it })
            // Lands on a keyframe: a precise seek over a torrent waits on data we may not have.
            .setSeekParameters(SeekParameters.CLOSEST_SYNC)
            .setAudioAttributes(AudioAttributes.Builder().setUsage(C.USAGE_MEDIA).setContentType(C.AUDIO_CONTENT_TYPE_MOVIE).build(), true)
            .build()
            .also { p ->
                p.trackSelectionParameters = p.trackSelectionParameters.buildUpon().setTrackTypeDisabled(C.TRACK_TYPE_TEXT, true).build()
                p.setVideoSurfaceView(surface)
                p.audioSessionId = audioSession
                p.addListener(listener)
                p.addAnalyticsListener(analytics)
            }
    }

    private fun prepare() {
        val uri = source?.takeIf { it.isNotBlank() } ?: return
        try {
            head.of = uri
            val p = player ?: build().also { player = it }
            // Read by every request the next item makes, so a link's headers go with it — and none with the next file.
            http.setDefaultRequestProperties(headers)
            val files = subtitleFiles.filter { subtitleMime(it) != null && File(it).let { f -> f.exists() && f.length() > 0L } }
            attached = files
            val item = MediaItem.Builder().setUri(uri).setSubtitleConfigurations(
                files.map { path ->
                    val f = File(path)
                    MediaItem.SubtitleConfiguration.Builder(Uri.fromFile(inUtf8(f, context.cacheDir)))
                        .setMimeType(subtitleMime(path))
                        .setLabel(labelOf(path))
                        .build()
                },
            ).build()
            announced = false
            gaveUp = false
            p.setMediaItem(item, startMs)
            p.setPlaybackSpeed(rate)
            p.playWhenReady = !paused
            p.prepare()
            removeCallbacks(tick)
            post(tick)
            attachPendingSubs()
        } catch (e: Throwable) {
            Log.e(TAG, "could not start playback", e)
            giveUp(e.message ?: "Playback could not start")
        }
    }

    /** Sidecar files from the torrent often land after the video starts; take them as they do. */
    private fun labelOf(path: String) = File(path).nameWithoutExtension.replace('_', ' ')

    private fun attachPendingSubs() {
        removeCallbacks(attachSubs)
        val p = player ?: return
        val pending = subtitleFiles.filter { it !in attached && subtitleMime(it) != null }
        if (pending.isEmpty()) return
        if (pending.any { File(it).let { f -> f.exists() && f.length() > 0L } }) {
            reload(p.currentPosition)
            return
        }
        if (subRetries++ < 20) postDelayed(attachSubs, 1500)
    }

    private fun playable(t: MediaTracks, type: Int): List<Pair<TrackGroup, Int>> =
        t.groups.filter { it.type == type }.flatMap { g -> (0 until g.length).filter { g.isTrackSupported(it, true) }.map { g.mediaTrackGroup to it } }

    private fun selected(t: MediaTracks, type: Int): Int {
        val tracks = playable(t, type)
        return tracks.indexOfFirst { (group, i) -> t.groups.any { it.mediaTrackGroup == group && it.isTrackSelected(i) } }
    }

    /** Ids are indexes, so a pick outlives a reload — the new item's groups are new objects. */
    private fun applyTracks(t: MediaTracks) {
        val p = player ?: return
        val b = p.trackSelectionParameters.buildUpon()
        var changed = false
        wantedText?.let { want ->
            val pick = playable(t, C.TRACK_TYPE_TEXT).getOrNull(want)
            if (pick != null && selected(t, C.TRACK_TYPE_TEXT) != want) {
                b.setTrackTypeDisabled(C.TRACK_TYPE_TEXT, false).setOverrideForType(TrackSelectionOverride(pick.first, pick.second))
                changed = true
            }
        }
        wantedAudio?.let { want ->
            val pick = playable(t, C.TRACK_TYPE_AUDIO).getOrNull(want)
            if (pick != null && selected(t, C.TRACK_TYPE_AUDIO) != want) {
                b.setOverrideForType(TrackSelectionOverride(pick.first, pick.second))
                changed = true
            }
        }
        if (changed) p.trackSelectionParameters = b.build()
    }

    private fun sendTracks(t: MediaTracks) {
        fun name(f: Format, fallback: String) = f.label?.takeIf { it.isNotBlank() }
            ?: f.language?.takeIf { it != C.LANGUAGE_UNDETERMINED }?.let { Locale.forLanguageTag(it).displayLanguage.ifBlank { it } }
            ?: fallback
        val text = playable(t, C.TRACK_TYPE_TEXT).mapIndexed { n, (g, i) -> Track(n, name(g.getFormat(i), "Subtitle ${n + 1}")) }
        val audio = playable(t, C.TRACK_TYPE_AUDIO).mapIndexed { n, (g, i) ->
            val f = g.getFormat(i)
            val extra = listOfNotNull(f.sampleMimeType?.let(::codecName), f.channelCount.takeIf { it > 0 }?.let { "$it ch" }).joinToString(" ")
            Track(n, listOf(name(f, "Track ${n + 1}"), extra).filter { it.isNotEmpty() }.joinToString(" · "))
        }
        val audioOn = selected(t, C.TRACK_TYPE_AUDIO)
        if (defaultAudio < 0 && wantedAudio == null) defaultAudio = audioOn
        onTracks(Tracks(text, audio, audioOn, defaultAudio.takeIf { it >= 0 } ?: audioOn, selected(t, C.TRACK_TYPE_TEXT)))
    }

    private fun applyScale() {
        val w = videoSize.width
        val h = videoSize.height
        frame.resizeMode = when (scale) {
            ScaleType.SURFACE_FIT_SCREEN -> AspectRatioFrameLayout.RESIZE_MODE_ZOOM
            ScaleType.SURFACE_FILL -> AspectRatioFrameLayout.RESIZE_MODE_FILL
            else -> AspectRatioFrameLayout.RESIZE_MODE_FIT
        }
        // The layer is the whole screen, whatever the picture does: with the picture filling it,
        // the words go down by the edge, off as much of the film as they can.
        val fills = scale == ScaleType.SURFACE_FIT_SCREEN || scale == ScaleType.SURFACE_FILL
        subtitleView.setBottomPaddingFraction((if (fills) FILLED_SUBTITLE_PADDING else SubtitleView.DEFAULT_BOTTOM_PADDING_FRACTION) + (subtitleStyle?.raise ?: 0) / 100f)
        frame.setAspectRatio(
            when (scale) {
                ScaleType.SURFACE_16_9 -> 16f / 9f
                ScaleType.SURFACE_4_3 -> 4f / 3f
                else -> if (h > 0) w * videoSize.pixelWidthHeightRatio / h else 0f
            },
        )
        val original = scale == ScaleType.SURFACE_ORIGINAL && w > 0 && h > 0
        frame.layoutParams = LayoutParams(if (original) w else LayoutParams.MATCH_PARENT, if (original) h else LayoutParams.MATCH_PARENT, Gravity.CENTER)
    }

    private fun report(value: Boolean) {
        if (value == buffering) return
        buffering = value
        // Once the picture has been up: without this the log of a film that kept stopping looked like any other.
        val now = SystemClock.elapsedRealtime()
        if (announced) onNote(if (value) "ran dry at ${time / 1000}s" else "goes on at ${time / 1000}s after ${(now - dryAt) / 1000}s, with ${aheadSeconds.toInt()}s in hand")
        if (value) dryAt = now
        onBuffering(value)
    }

    /** Stopped before handing over, so its sound does not play on under VLC's. */
    private fun giveUp(message: String) {
        if (gaveUp) return
        gaveUp = true
        runCatching { player?.stop() }
        onUnsupported(message)
    }

    private val listener = object : Player.Listener {
        override fun onPlaybackStateChanged(state: Int) {
            val p = player ?: return
            when (state) {
                Player.STATE_BUFFERING -> report(true)
                Player.STATE_READY -> {
                    report(false)
                    ioRetries = 0
                    // A live channel or a raw stream has no length: waited for, it never left the loading screen.
                    val length = p.duration.takeIf { it != C.TIME_UNSET } ?: 0L
                    if (!announced || (lengthless && length > 0)) {
                        announced = true
                        lengthless = length <= 0
                        onLoaded(length)
                    }
                }
                Player.STATE_ENDED -> onEnded()
                else -> Unit
            }
        }

        override fun onPlayWhenReadyChanged(playWhenReady: Boolean, reason: Int) {
            // Audio focus lost or headphones out: Media3 paused itself.
            paused = !playWhenReady
            keepScreenOn = playWhenReady
            onPlaying(playWhenReady)
        }

        override fun onTracksChanged(tracks: MediaTracks) {
            if (tracks.isEmpty) return
            // No error for a stream it cannot decode: it would play on without picture or sound.
            for (type in listOf(C.TRACK_TYPE_VIDEO, C.TRACK_TYPE_AUDIO)) {
                if (tracks.containsType(type) && !tracks.isTypeSupported(type, true)) {
                    // Named, so the log says which formats this device can't take: "hevc dvhe.05.06", "av01…".
                    val f = tracks.groups.firstOrNull { it.type == type }?.takeIf { it.length > 0 }?.getTrackFormat(0)
                    val what = listOfNotNull(f?.sampleMimeType?.substringAfter('/'), f?.codecs).distinct().joinToString(" ").ifEmpty { "unknown" }
                    giveUp((if (type == C.TRACK_TYPE_VIDEO) "No decoder for this video" else "No decoder for this audio") + " ($what)")
                    return
                }
            }
            // The file just added, found by the label it was given: chosen as the reload starts,
            // so its selection is part of that one track setup rather than a switch after it.
            selectOnAttach?.takeIf { it in attached }?.let { path ->
                val at = playable(tracks, C.TRACK_TYPE_TEXT).indexOfFirst { (g, i) -> g.getFormat(i).label == labelOf(path) }
                if (at >= 0) {
                    wantedText = at
                    selectOnAttach = null
                }
            }
            applyTracks(tracks)
            sendTracks(tracks)
            val text = playable(tracks, C.TRACK_TYPE_TEXT)
            onNote("subtitles: ${text.size} track(s) [${text.joinToString { (g, i) -> g.getFormat(i).label ?: g.getFormat(i).language ?: "?" }}], on: ${selected(tracks, C.TRACK_TYPE_TEXT)}, wanted: $wantedText, sidecars ${attached.size}/${subtitleFiles.size}, delay ${subDelayMs}ms")
            cuesSeen = 0
        }

        override fun onCues(cueGroup: CueGroup) {
            val cues = cueGroup.cues
            // The first few lines after a change, in the log: whether any text reaches the screen at all.
            if (cues.isNotEmpty() && cuesSeen++ < 3) onNote("subtitles: line at ${(player?.currentPosition ?: 0L) / 1000}s shown ${if (subDelayMs > 0) "${subDelayMs}ms late" else "now"}: \"${cues.joinToString(" / ") { it.text?.toString().orEmpty() }.take(40)}\"")
            val show = {
                shownCues = cues
                subtitleView.setCues(sized(cues))
            }
            if (subDelayMs > 0) subtitleView.postDelayed(show, subDelayMs) else show()
        }

        override fun onVideoSizeChanged(size: VideoSize) {
            videoSize = size
            applyScale()
        }

        override fun onPlayerError(error: PlaybackException) {
            Log.w(TAG, "playback error ${error.errorCodeName}", error)
            val p = player
            // 2xxx is input/output: the stream dropped, not a file it cannot play. Reopen there.
            if (error.errorCode / 1000 == 2 && ioRetries++ < 3 && p != null) {
                reload(p.currentPosition)
                return
            }
            giveUp(error.message ?: "This file could not be played")
        }
    }

    private val analytics = object : AnalyticsListener {
        override fun onVideoDecoderInitialized(eventTime: AnalyticsListener.EventTime, decoderName: String, initializedTimestampMs: Long, initializationDurationMs: Long) {
            videoDecoder = decoderName
        }

        override fun onAudioDecoderInitialized(eventTime: AnalyticsListener.EventTime, decoderName: String, initializedTimestampMs: Long, initializationDurationMs: Long) {
            audioDecoder = decoderName
        }

        override fun onBandwidthEstimate(eventTime: AnalyticsListener.EventTime, totalLoadTimeMs: Int, totalBytesLoaded: Long, bitrateEstimate: Long) {
            bandwidthKbps = bitrateEstimate / 1000.0
        }
    }

    fun release() {
        removeCallbacks(tick)
        removeCallbacks(attachSubs)
        player?.let { p ->
            p.removeListener(listener)
            runCatching { p.release() }
        }
        player = null
        announced = false
        buffering = false
    }

    override fun onDetachedFromWindow() {
        dropNightMode()
        release()
        super.onDetachedFromWindow()
    }
}
