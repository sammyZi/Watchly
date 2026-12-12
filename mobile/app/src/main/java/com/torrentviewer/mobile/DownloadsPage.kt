package com.torrentviewer.mobile

import androidx.compose.foundation.layout.statusBarsPadding
import dev.chrisbanes.haze.hazeSource
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.torrentviewer.core.Artwork
import com.torrentviewer.core.Episode
import com.torrentviewer.core.Hit
import com.torrentviewer.core.Ink
import com.torrentviewer.core.Lc
import com.torrentviewer.core.Note
import com.torrentviewer.core.ProgressLine
import com.torrentviewer.core.Title
import com.torrentviewer.core.Type
import com.torrentviewer.core.Watch
import com.torrentviewer.core.ago
import com.torrentviewer.core.bytes
import com.torrentviewer.core.absoluteNumber
import com.torrentviewer.core.episodeTag
import com.torrentviewer.core.episodeProgress
import com.torrentviewer.core.isWatched
import com.torrentviewer.core.Item
import com.torrentviewer.core.StremioLibrary
import com.torrentviewer.core.watchedFilms
import com.torrentviewer.core.left
import com.torrentviewer.core.pickTag
import com.torrentviewer.core.parseEpisode
import com.torrentviewer.core.speed
import com.composables.icons.lucide.R as L

/** A release to keep, labelled the way History labels a stream of it. */
fun downloadJob(hit: Hit, from: Title?, episode: Episode? = null) = DownloadJob(
    uri = hit.uri,
    title = hit.name,
    titleName = if (episode != null && from != null) "${from.title} · ${episodeTag(episode.season, episode.episode)}" else from?.title,
    poster = from?.poster,
    imdb = from?.imdb,
    kind = from?.kind,
    tags = listOfNotNull(episode?.let { pickTag(it.season, it.episode, from?.let { t -> absoluteNumber(t.episodes, it.season, it.episode) }) }),
)

/** What is downloading, and what is kept on this phone to watch without a connection. */
@Composable
fun DownloadsScreen(watch: Watch, onBack: () -> Unit) {
    val live by Downloads.live.collectAsState()
    val finished by Downloads.finished.collectAsState()
    val history by com.torrentviewer.core.History.items.collectAsState()
    val stremio by com.torrentviewer.core.WatchedEverywhere.collectAsState(com.torrentviewer.core.Stremio.library.value)
    val seen = remember(finished, history, stremio) { finished.associate { it.path to seenOf(it, history, stremio) } }
    var cancelling by remember { mutableStateOf<LiveDownload?>(null) }
    /** One file, or a show's every episode at once. */
    var deleting by remember { mutableStateOf<List<Finished>?>(null) }

    val list = rememberLazyListState()
    val haze = dev.chrisbanes.haze.rememberHazeState()
    Box(Modifier.fillMaxSize()) {
    LazyColumn(state = list, modifier = Modifier.fillMaxSize().hazeSource(haze), contentPadding = PaddingValues(start = EDGE, end = EDGE, bottom = 24.dp + LocalTabBarInset.current)) {
        item {
            Heading("Downloads") {
                Tap(onBack, shape = CircleShape) { Lc(L.drawable.lucide_ic_x, Modifier.padding(8.dp), tint = Ink.muted, size = 22.dp) }
            }
        }
        if (live.isEmpty() && finished.isEmpty()) item {
            Note("Nothing downloaded yet. Download from a title's page, and it plays here without a connection.")
        }
        if (live.isNotEmpty()) item {
            val total = live.sumOf { it.total }
            Label(if (total > 0) "Downloading  ·  ${bytes(live.sumOf { it.done })} of ${bytes(total)}" else "Downloading")
        }
        items(live, key = { "live-" + it.job.uri }) { row ->
            ActiveRow(
                row,
                onPause = { Downloads.pause(row.job.uri) },
                onResume = { Downloads.resume(row.job.uri) },
                onCancel = { cancelling = row },
                onWanted = { index, on -> Downloads.setWanted(row.job.uri, index, on) },
                onOrder = { Downloads.setOrder(row.job.uri, it) },
            )
        }
        if (finished.isNotEmpty()) item { Label("On this phone  ·  ${bytes(finished.sumOf { it.size })}") }
        // A show's episodes fold under one card; the most recently finished show first.
        val shows = finished.groupBy { it.imdb ?: it.label.substringBefore(" · ") }.values.sortedByDescending { g -> g.maxOf { it.at } }
        items(shows, key = { "done-" + it.first().path }) { group ->
            val play: (Finished) -> Unit = { f ->
                val from = f.imdb?.let { Title(it, f.kind ?: "movie", f.label.substringBefore(" · "), poster = f.poster) }
                watch.playFile(f.path, f.label, from, f.poster)
            }
            if (group.size == 1) FinishedRow(group[0], group[0].label, poster = true, seen[group[0].path], { play(group[0]) }, { deleting = group })
            else ShowGroup(group.sortedBy { it.label }, seen, play, onDeleteAll = { deleting = group }) { deleting = listOf(it) }
        }
    }
    // The heading scrolled away: its name and close on frost, as Details' bar.
    val scrolled = list.scrolled()
    FrostTop(haze, scrolled) {
        androidx.compose.animation.AnimatedVisibility(scrolled, enter = androidx.compose.animation.fadeIn(), exit = androidx.compose.animation.fadeOut()) {
            Row(Modifier.fillMaxWidth().statusBarsPadding().padding(start = EDGE, end = 8.dp, top = 6.dp, bottom = 6.dp), verticalAlignment = Alignment.CenterVertically) {
                Text("Downloads", Modifier.weight(1f), style = Type.title.copy(fontWeight = FontWeight.Bold))
                Tap(onBack, shape = CircleShape) { Lc(L.drawable.lucide_ic_x, Modifier.padding(8.dp), tint = Ink.muted, size = 22.dp) }
            }
        }
    }
    }

    cancelling?.let { row ->
        Sheet(
            title = "Stop downloading ${row.job.label}?",
            options = listOf(Option(true, "Stop and delete what has arrived", "Files already saved stay on this phone"), Option(false, "Keep downloading")),
            selected = null,
            onPick = {
                if (it) Downloads.cancel(row.job.uri)
                cancelling = null
            },
            onDismiss = { cancelling = null },
        )
    }
    deleting?.let { files ->
        val one = files.singleOrNull()
        Sheet(
            title = if (one != null) "Delete ${one.label}?" else "Delete all ${files.size} episodes of ${files.first().label.substringBefore(" · ")}?",
            options = listOf(Option(true, "Delete from this phone", bytes(files.sumOf { it.size })), Option(false, if (one != null) "Keep it" else "Keep them")),
            selected = null,
            onPick = {
                if (it) files.forEach(Downloads::delete)
                deleting = null
            },
            onDismiss = { deleting = null },
        )
    }
}

/** How far a download was watched, 0–1, and the seconds left when it was played here. */
private data class Seen(val progress: Double, val left: Double?) {
    val watched get() = isWatched(progress)
    val resuming get() = !watched && progress > 0.02
}

/**
 * The file's own spot (a download plays under its path, as file 0), or the title's anywhere:
 * the film watched, or the episode, on another release, device or Stremio.
 */
private fun seenOf(f: Finished, history: List<Item>, stremio: StremioLibrary): Seen {
    val here = history.find { it.uri == f.file.path }
    val at = here?.positions?.get(0)
    val of = here?.durations?.get(0)?.takeIf { it > 0 }
    val local = if (at != null && of != null) (at / of).coerceIn(0.0, 1.0) else 0.0
    val elsewhere = f.imdb?.let { id ->
        val ep = parseEpisode(f.name) ?: parseEpisode(f.label)
        if (ep == null || f.kind == "movie") (if (id in watchedFilms(history, stremio)) 1.0 else 0.0)
        else episodeProgress(history, id, stremio)[ep] ?: 0.0
    } ?: 0.0
    return Seen(maxOf(local, elsewhere), if (at != null && of != null) of - at else null)
}

@Composable
private fun FinishedRow(f: Finished, name: String, poster: Boolean, seen: Seen?, onPlay: () -> Unit, onDelete: () -> Unit) {
    Tap(onPlay, Modifier.fillMaxWidth().padding(bottom = 10.dp), RoundedCornerShape(8.dp), onLongClick = onDelete) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            if (poster) Artwork(f.poster, f.label, Modifier.width(48.dp).aspectRatio(2f / 3f).clip(RoundedCornerShape(4.dp)))
            Column(Modifier.weight(1f).padding(horizontal = 12.dp)) {
                Text(name, style = Type.label.copy(fontWeight = FontWeight.SemiBold), maxLines = 2, overflow = TextOverflow.Ellipsis)
                Text("${bytes(f.size)}  ·  ${ago(f.at)}", Modifier.padding(top = 2.dp), style = Type.meta.copy(fontSize = 12.sp))
                when {
                    seen?.watched == true -> Row(Modifier.padding(top = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                        Lc(L.drawable.lucide_ic_circle_check, tint = Ink.good, size = 14.dp)
                        Text("Watched", Modifier.padding(start = 4.dp), style = Type.meta.copy(fontSize = 12.sp, color = Ink.good))
                    }
                    seen?.resuming == true -> {
                        Text(
                            "Resume" + (seen.left?.takeIf { it > 0 }?.let { "  ·  ${left(it)}" } ?: ""),
                            Modifier.padding(top = 4.dp),
                            style = Type.meta.copy(fontSize = 12.sp, color = Ink.accent, fontWeight = FontWeight.SemiBold),
                        )
                        ProgressLine(seen.progress.toFloat(), Modifier.padding(top = 4.dp).widthIn(max = 160.dp), height = 3.dp)
                    }
                }
            }
            Lc(if (seen?.resuming == true) L.drawable.lucide_ic_rotate_ccw else L.drawable.lucide_ic_play, tint = Ink.text, size = 20.dp)
            Tap(onDelete, shape = CircleShape) { Lc(L.drawable.lucide_ic_trash_2, Modifier.padding(10.dp), tint = Ink.muted, size = 20.dp) }
        }
    }
}

/** A show's downloaded episodes under one card, folded until tapped. */
@Composable
private fun ShowGroup(episodes: List<Finished>, seen: Map<String, Seen>, onPlay: (Finished) -> Unit, onDeleteAll: () -> Unit, onDelete: (Finished) -> Unit) {
    val first = episodes.first()
    val watched = episodes.count { seen[it.path]?.watched == true }
    var open by rememberSaveable(first.imdb ?: first.label) { mutableStateOf(false) }
    Column(Modifier.fillMaxWidth().padding(bottom = 10.dp)) {
        Tap({ open = !open }, Modifier.fillMaxWidth(), RoundedCornerShape(8.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Artwork(first.poster, first.label, Modifier.width(48.dp).aspectRatio(2f / 3f).clip(RoundedCornerShape(4.dp)))
                Column(Modifier.weight(1f).padding(horizontal = 12.dp)) {
                    Text(first.label.substringBefore(" · "), style = Type.label.copy(fontWeight = FontWeight.SemiBold), maxLines = 2, overflow = TextOverflow.Ellipsis)
                    Text(
                        listOfNotNull("${episodes.size} episodes", "$watched watched".takeIf { watched > 0 }, bytes(episodes.sumOf { it.size })).joinToString("  ·  "),
                        Modifier.padding(top = 2.dp),
                        style = Type.meta.copy(fontSize = 12.sp),
                    )
                }
                Tap(onDeleteAll, shape = CircleShape) { Lc(L.drawable.lucide_ic_trash_2, Modifier.padding(10.dp), tint = Ink.muted, size = 20.dp) }
                Lc(if (open) L.drawable.lucide_ic_chevron_up else L.drawable.lucide_ic_chevron_down, Modifier.padding(10.dp), tint = Ink.muted, size = 20.dp)
            }
        }
        if (open) Column(Modifier.padding(top = 8.dp)) {
            episodes.forEach { f -> FinishedRow(f, f.label.substringAfter(" · "), poster = false, seen[f.path], { onPlay(f) }, { onDelete(f) }) }
        }
    }
}

@Composable
private fun Label(text: String) {
    Text(text, Modifier.padding(top = 6.dp, bottom = 10.dp), style = Type.overline.copy(fontSize = 12.sp))
}

/**
 * One download as a card. A pack folds its episodes away under a count; opened, they are
 * listed in episode order, each with its own progress and a circle to skip it or put it back.
 */
@Composable
private fun ActiveRow(row: LiveDownload, onPause: () -> Unit, onResume: () -> Unit, onCancel: () -> Unit, onWanted: (Int, Boolean) -> Unit, onOrder: (Boolean) -> Unit) {
    val pct = (row.ratio * 100).toInt()
    val pack = row.files.size > 1
    val wanted = row.files.filter { it.wanted }
    val savedCount = wanted.count { it.saved }
    var open by rememberSaveable(row.job.uri) { mutableStateOf(false) }
    /** Seasons unfolded in a multi-season pack; the one downloading now starts open. */
    var openSeasons by remember(row.job.uri) {
        mutableStateOf(setOf(row.files.firstOrNull { it.wanted && !it.saved }?.let { parseEpisode(it.name)?.season }))
    }
    Column(Modifier.fillMaxWidth().widthIn(max = 720.dp).padding(bottom = 12.dp).clip(RoundedCornerShape(12.dp)).background(Ink.surface).padding(12.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Artwork(row.job.poster, row.job.label, Modifier.width(52.dp).aspectRatio(2f / 3f).clip(RoundedCornerShape(6.dp)))
            Column(Modifier.weight(1f).padding(horizontal = 12.dp)) {
                Text(row.job.label, style = Type.label.copy(fontWeight = FontWeight.SemiBold), maxLines = 2, overflow = TextOverflow.Ellipsis)
                Text(
                    when (row.state) {
                        DlState.RESOLVING -> "Finding peers…"
                        DlState.DOWNLOADING -> listOfNotNull("$pct%", speed(row.speed), "${row.peers} peers").joinToString("  ·  ")
                        DlState.PAUSED -> "Paused  ·  $pct%"
                        DlState.WIFI -> "Waiting for Wi-Fi  ·  $pct%"
                        DlState.FAILED -> row.error ?: "Failed"
                    },
                    Modifier.padding(top = 2.dp),
                    style = Type.meta.copy(fontSize = 12.sp, color = if (row.state == DlState.FAILED) Ink.danger else Ink.muted),
                    maxLines = 2,
                )
                // The sizes on a line of their own: after the episode count they ran off the end, cut to "· 0".
                if (row.total > 0) Text(
                    listOfNotNull(
                        "${bytes(row.done)} of ${bytes(row.total)}",
                        // At the rate it is going now: it moves with the swarm, and is only said while there is a rate.
                        if (row.state == DlState.DOWNLOADING && row.speed > 0) left((row.total - row.done).toDouble() / row.speed) else null,
                    ).joinToString("  ·  "),
                    style = Type.meta.copy(fontSize = 12.sp, color = Ink.faint),
                    maxLines = 1,
                )
            }
            when (row.state) {
                DlState.PAUSED, DlState.FAILED -> Tap(onResume, shape = CircleShape) { Lc(L.drawable.lucide_ic_play, Modifier.padding(10.dp), tint = Ink.text, size = 20.dp) }
                DlState.WIFI -> Unit
                else -> Tap(onPause, shape = CircleShape) { Lc(L.drawable.lucide_ic_pause, Modifier.padding(10.dp), tint = Ink.text, size = 20.dp) }
            }
            Tap(onCancel, shape = CircleShape) { Lc(L.drawable.lucide_ic_x, Modifier.padding(10.dp), tint = Ink.muted, size = 20.dp) }
        }
        Spacer(Modifier.height(10.dp))
        ProgressLine(row.ratio, height = 3.dp)
        // Waiting is a choice the viewer can overrule for this one download.
        if (row.state == DlState.WIFI) Chip("Use mobile data", false, onClick = onResume, Modifier.padding(top = 10.dp))
        // This download's own order, over the default above.
        val inOrder = Downloads.inOrder(row.job)
        Row(Modifier.padding(top = 10.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Chip("Fastest", !inOrder, onClick = { onOrder(false) })
            Chip("In order", inOrder, onClick = { onOrder(true) })
        }

        if (pack) {
            Tap({ open = !open }, Modifier.fillMaxWidth().padding(top = 6.dp), RoundedCornerShape(6.dp)) {
                Row(Modifier.padding(vertical = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text("Episodes  ·  ${wanted.size} of ${row.files.size} chosen", Modifier.weight(1f), style = Type.meta.copy(color = Ink.text, fontWeight = FontWeight.SemiBold))
                    Text(
                        "$savedCount of ${wanted.size} saved",
                        Modifier.padding(end = 6.dp),
                        style = Type.meta.copy(fontSize = 12.sp, color = if (wanted.isNotEmpty() && savedCount == wanted.size) Ink.good else Ink.faint),
                    )
                    Lc(if (open) L.drawable.lucide_ic_chevron_up else L.drawable.lucide_ic_chevron_down, tint = Ink.muted, size = 18.dp)
                }
            }
            if (open) {
                Row(Modifier.padding(bottom = 6.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    Chip("All", wanted.size == row.files.size, onClick = { row.files.filter { !it.wanted }.forEach { onWanted(it.index, true) } })
                    // Skips everything not on the phone yet; what is saved stays.
                    Chip("None", wanted.none { !it.saved }, onClick = { row.files.filter { it.wanted && !it.saved }.forEach { onWanted(it.index, false) } })
                }
                val next = wanted.firstOrNull { !it.saved }?.index
                // Seasons as their own groups: a complete-series pack is a hundred lines otherwise.
                val seasons = row.files.groupBy { parseEpisode(it.name)?.season }
                if (seasons.size <= 1) {
                    row.files.forEach { f -> EpisodeLine(f, isNext = f.index == next && row.state == DlState.DOWNLOADING) { onWanted(f.index, !f.wanted) } }
                } else {
                    seasons.forEach { (season, files) ->
                        SeasonGroup(
                            season,
                            files,
                            expanded = season in openSeasons,
                            onExpand = { openSeasons = if (season in openSeasons) openSeasons - season else openSeasons + season },
                            onWanted = onWanted,
                        ) { f -> EpisodeLine(f, isNext = f.index == next && row.state == DlState.DOWNLOADING) { onWanted(f.index, !f.wanted) } }
                    }
                }
            }
        }
    }
}

/**
 * One season of a pack: a circle that keeps or skips the whole season, its name, how many
 * of its chosen episodes are saved, and a fold to show or hide them.
 */
@Composable
private fun SeasonGroup(
    season: Int?,
    files: List<DlFile>,
    expanded: Boolean,
    onExpand: () -> Unit,
    onWanted: (Int, Boolean) -> Unit,
    episode: @Composable (DlFile) -> Unit,
) {
    val chosen = files.filter { it.wanted }
    val all = chosen.size == files.size
    val saved = chosen.count { it.saved }
    Column(Modifier.padding(top = 4.dp)) {
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            // All on → skip what is not saved yet; anything off → take the whole season.
            Tap({ files.filter { if (all) !it.saved else !it.wanted }.forEach { onWanted(it.index, !all) } }, shape = CircleShape) {
                Lc(
                    if (chosen.isEmpty()) L.drawable.lucide_ic_circle else if (all) L.drawable.lucide_ic_circle_check else L.drawable.lucide_ic_circle_dashed,
                    Modifier.padding(6.dp),
                    tint = if (chosen.isEmpty()) Ink.faint else Ink.accent,
                    size = 20.dp,
                )
            }
            Tap(onExpand, Modifier.weight(1f), RoundedCornerShape(6.dp)) {
                Row(Modifier.padding(vertical = 8.dp, horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text(season?.let { if (it == 0) "Specials" else "Season $it" } ?: "Other files", Modifier.weight(1f), style = Type.label.copy(fontWeight = FontWeight.SemiBold))
                    Text(
                        if (chosen.isEmpty()) "Skipped" else "$saved of ${chosen.size} saved  ·  ${bytes(chosen.sumOf { it.size })}",
                        Modifier.padding(end = 6.dp),
                        style = Type.meta.copy(fontSize = 12.sp, color = if (chosen.isNotEmpty() && saved == chosen.size) Ink.good else Ink.faint),
                    )
                    Lc(if (expanded) L.drawable.lucide_ic_chevron_up else L.drawable.lucide_ic_chevron_down, tint = Ink.muted, size = 18.dp)
                }
            }
        }
        if (expanded) Column(Modifier.padding(start = 12.dp)) { files.forEach { episode(it) } }
    }
}

/** An episode in a pack: a circle to keep or skip it, its tag and size, a thin bar, and where it stands. */
@Composable
private fun EpisodeLine(f: DlFile, isNext: Boolean, onToggle: () -> Unit) {
    val ep = parseEpisode(f.name)?.let { "S${it.season}:E${it.episode}" } ?: f.name
    val pct = if (f.size > 0) (f.done * 100 / f.size).toInt() else 0
    Row(Modifier.fillMaxWidth().padding(vertical = 4.dp), verticalAlignment = Alignment.CenterVertically) {
        // A saved episode is on the phone already; there is nothing to skip.
        Tap({ if (!f.saved) onToggle() }, shape = CircleShape) {
            Lc(
                when {
                    f.saved -> L.drawable.lucide_ic_circle_check
                    f.wanted -> L.drawable.lucide_ic_circle_check
                    else -> L.drawable.lucide_ic_circle
                },
                Modifier.padding(6.dp),
                tint = when {
                    f.saved -> Ink.good
                    f.wanted -> Ink.accent
                    else -> Ink.faint
                },
                size = 20.dp,
            )
        }
        Column(Modifier.width(72.dp).padding(start = 4.dp)) {
            Text(ep, style = Type.meta.copy(color = if (f.wanted) Ink.text else Ink.faint, fontWeight = FontWeight.SemiBold), maxLines = 1)
            if (f.size > 0) Text(bytes(f.size), style = Type.meta.copy(fontSize = 11.sp, color = Ink.faint), maxLines = 1)
        }
        Box(Modifier.weight(1f).padding(horizontal = 8.dp)) {
            if (f.wanted && !f.saved) ProgressLine(pct / 100f, height = 3.dp)
        }
        Text(
            when {
                f.saved -> "Saved"
                !f.wanted -> "Skipped"
                isNext -> "$pct%  ·  next"
                else -> "$pct%"
            },
            Modifier.width(76.dp),
            style = Type.meta.copy(fontSize = 12.sp, color = if (f.saved) Ink.good else Ink.faint, textAlign = TextAlign.End),
            maxLines = 1,
        )
    }
}
