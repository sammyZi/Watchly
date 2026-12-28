package com.torrentviewer.mobile

import android.content.Context
import android.content.Intent
import androidx.activity.compose.BackHandler
import androidx.annotation.DrawableRes
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.defaultMinSize
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.rememberPagerState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.FileProvider
import com.composables.icons.lucide.R as L
import com.torrentviewer.core.Artwork
import com.torrentviewer.core.Coming
import com.torrentviewer.core.History
import com.torrentviewer.core.Ink
import com.torrentviewer.core.Item
import com.torrentviewer.core.Lc
import com.torrentviewer.core.Net
import com.torrentviewer.core.Saved
import com.torrentviewer.core.SavedStore
import com.torrentviewer.core.Spinner
import com.torrentviewer.core.Title
import com.torrentviewer.core.Type
import com.torrentviewer.core.Upcoming
import com.torrentviewer.core.Watch
import com.torrentviewer.core.tr
import java.io.File
import java.util.Calendar
import java.util.Locale
import kotlinx.coroutines.launch

/** The months that can be turned to, this one first. */
private const val MONTHS = 12

/** The titles whose dates are looked up: series watched, latest first, or saved; and saved films. */
fun withDates(history: List<Item>, saved: List<Saved>): Pair<List<String>, List<String>> {
    val shows = history.filter { it.kind == "tv" }.sortedByDescending { it.at }.mapNotNull { it.imdb } + saved.filter { it.kind == "tv" }.map { it.imdb }
    val films = saved.filter { it.kind == "movie" }.map { it.imdb }
    return shows.filter { it.startsWith("tt") } to films.filter { it.startsWith("tt") }
}

/**
 * What comes out and when, on a calendar: a month to a page, each day under the poster of what it brings, and the
 * month's list below — or one day's, tapped. [known]: what Home has already, shown until the whole year is in.
 */
@Composable
fun CalendarScreen(known: List<Coming>, watch: Watch, onOpen: (Title) -> Unit, onBack: () -> Unit) {
    BackHandler(onBack = onBack)
    val history by History.items.collectAsState()
    val saved by SavedStore.items.collectAsState()
    val online by Net.online.collectAsState()
    val locale = LocalConfiguration.current.locales[0]
    val today = remember { Upcoming.today() }
    val first = today.take(7)
    var all by remember { mutableStateOf(known.takeIf { it.isNotEmpty() }) }
    LaunchedEffect(history.size, saved.size, online) {
        val (shows, films) = withDates(history, saved)
        // From the 1st: what came out earlier this month is on its days too.
        all = runCatching { Upcoming.load(shows, films, "$first-01", "${Upcoming.monthAfter(first, MONTHS - 1)}-31") }.getOrDefault(all.orEmpty())
    }
    val days = remember(all) { all.orEmpty().groupBy { it.date } }
    var picked by rememberSaveable { mutableStateOf<String?>(null) }
    var adding by remember { mutableStateOf(false) }
    val pager = rememberPagerState { MONTHS }
    val month = Upcoming.monthAfter(first, pager.currentPage)
    LaunchedEffect(month) { if (picked?.startsWith(month) == false) picked = null }

    val calendar: @Composable () -> Unit = {
        MonthBar(month, locale, pager.currentPage, pager::animateScrollToPage)
        val firstDay = remember(locale) { Calendar.getInstance(locale).firstDayOfWeek }
        Row(Modifier.fillMaxWidth().padding(top = 6.dp, bottom = 6.dp), horizontalArrangement = Arrangement.spacedBy(5.dp)) {
            Upcoming.page(first, firstDay).take(7).forEach {
                Text(Upcoming.written(it, "EEEEE", locale), Modifier.weight(1f), style = Type.meta.copy(color = Ink.faint, fontWeight = FontWeight.SemiBold), textAlign = TextAlign.Center, maxLines = 1)
            }
        }
        HorizontalPager(pager, Modifier.fillMaxWidth(), pageSpacing = 16.dp, verticalAlignment = Alignment.Top) { at ->
            val shown = Upcoming.monthAfter(first, at)
            Column(verticalArrangement = Arrangement.spacedBy(5.dp)) {
                remember(shown, firstDay) { Upcoming.page(shown, firstDay) }.chunked(7).forEach { week ->
                    Row(horizontalArrangement = Arrangement.spacedBy(5.dp)) {
                        week.forEach { date ->
                            Day(date, date.startsWith(shown), days[date].orEmpty(), today, date == picked, locale, Modifier.weight(1f)) { picked = if (picked == date) null else date }
                        }
                    }
                }
            }
        }
    }
    val list: @Composable () -> Unit = {
        val shown = days.filterKeys { it == picked || (picked == null && it.startsWith(month) && it >= today) }
        when {
            shown.isNotEmpty() -> shown.forEach { (date, items) ->
                Text(Upcoming.label(date, locale = locale), Modifier.padding(top = 18.dp, bottom = 4.dp), style = Type.overline)
                items.forEach { ComingRow(it) { onOpen(it.title) } }
            }
            all == null -> Box(Modifier.fillMaxWidth().padding(top = 32.dp), contentAlignment = Alignment.Center) { Spinner(size = 36.dp) }
            else -> Text(
                if (days.isEmpty()) "Watch a series or save a film, and its coming dates show here." else "Nothing more out this month.",
                Modifier.fillMaxWidth().padding(top = 28.dp), style = Type.meta.copy(color = Ink.faint), textAlign = TextAlign.Center,
            )
        }
    }

    Column(Modifier.fillMaxSize()) {
        Row(Modifier.statusBarsPadding().padding(horizontal = EDGE).padding(top = 8.dp, bottom = 10.dp), verticalAlignment = Alignment.CenterVertically) {
            RoundIcon(L.drawable.lucide_ic_arrow_left, onBack)
            Text("Calendar", Modifier.weight(1f).padding(horizontal = 12.dp), style = Type.title.copy(fontWeight = FontWeight.Bold), maxLines = 1, overflow = TextOverflow.Ellipsis)
            if (days.keys.any { it >= today }) Button("Add to calendar", { adding = true }, icon = L.drawable.lucide_ic_calendar_plus, primary = true, compact = true)
        }
        val foot = 24.dp + LocalTabBarInset.current
        if (isWide()) Row(Modifier.padding(horizontal = EDGE), horizontalArrangement = Arrangement.spacedBy(24.dp)) {
            Column(Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(bottom = foot)) { calendar() }
            Column(Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(bottom = foot)) { list() }
        }
        else Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = EDGE).padding(bottom = foot)) {
            calendar()
            list()
        }
    }
    if (adding) AddSheet(all.orEmpty().filter { it.date >= today }, watch) { adding = false }
}

/** The month's name, and the ones either side of it. */
@Composable
private fun MonthBar(month: String, locale: Locale, at: Int, onGo: suspend (Int) -> Unit) {
    val scope = rememberCoroutineScope()
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        Text(
            Upcoming.written("$month-01", "LLLL yyyy", locale).replaceFirstChar { it.titlecase(locale) }, Modifier.weight(1f),
            style = Type.title.copy(fontSize = 19.sp, fontWeight = FontWeight.Bold), maxLines = 1, overflow = TextOverflow.Ellipsis,
        )
        if (at > 0) Chip("Today", false, { scope.launch { onGo(0) } }, compact = true)
        Turn(L.drawable.lucide_ic_chevron_left, "Previous month", at > 0) { scope.launch { onGo(at - 1) } }
        Turn(L.drawable.lucide_ic_chevron_right, "Next month", at < MONTHS - 1) { scope.launch { onGo(at + 1) } }
    }
}

/** What an icon alone is called, for a screen reader. */
fun Modifier.named(name: String) = semantics { contentDescription = tr(name) }

@Composable
private fun Turn(@DrawableRes icon: Int, name: String, on: Boolean, onClick: () -> Unit) =
    Tap({ if (on) onClick() }, Modifier.named(name), CircleShape) {
        Lc(icon, Modifier.padding(9.dp), tint = if (on) Ink.text else Ink.faint.copy(alpha = 0.4f), size = 22.dp)
    }

/** A day: its number, over the poster of the first of its [items] with how many more there are. One of another month is only its number. */
@Composable
private fun Day(date: String, inMonth: Boolean, items: List<Coming>, today: String, on: Boolean, locale: Locale, modifier: Modifier, onClick: () -> Unit) {
    val shape = RoundedCornerShape(8.dp)
    val number = date.takeLast(2).trimStart('0')
    if (!inMonth) return Box(modifier.aspectRatio(0.8f).padding(5.dp).clearAndSetSemantics {}) { Text(number, style = Type.meta.copy(color = Ink.faint.copy(alpha = 0.35f), fontSize = 12.sp)) }
    val face: @Composable () -> Unit = {
        Box(Modifier.fillMaxSize().alpha(if (date < today) 0.5f else 1f).background(Ink.surface2.copy(alpha = 0.5f))) {
            items.firstOrNull()?.title?.let {
                Artwork(it.poster ?: it.wide, it.title, Modifier.fillMaxSize())
                Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.25f)))
            }
            val over = items.isNotEmpty()
            Box(
                Modifier.padding(3.dp).defaultMinSize(20.dp, 20.dp).clip(CircleShape)
                    .background(if (date == today) Ink.accent else if (over) Color.Black.copy(alpha = 0.55f) else Color.Transparent),
                contentAlignment = Alignment.Center,
            ) {
                Text(number, style = Type.meta.copy(color = if (date == today) Ink.onAccent else if (over) Color.White else Ink.muted, fontSize = 11.sp, lineHeight = 13.sp, fontWeight = FontWeight.Bold), maxLines = 1)
            }
            if (items.size > 1) Text(
                "+${items.size - 1}",
                Modifier.align(Alignment.BottomEnd).padding(3.dp).background(Color.Black.copy(alpha = 0.7f), RoundedCornerShape(5.dp)).padding(horizontal = 4.dp, vertical = 1.dp),
                style = Type.meta.copy(color = Color.White, fontSize = 10.sp, lineHeight = 13.sp, fontWeight = FontWeight.Bold), maxLines = 1,
            )
        }
    }
    if (items.isEmpty()) Box(modifier.aspectRatio(0.8f).clip(shape)) { face() }
    else Tap(
        onClick,
        modifier.aspectRatio(0.8f).then(if (on) Modifier.border(2.dp, Ink.accent, shape) else Modifier)
            .semantics { contentDescription = "${tr(Upcoming.label(date, locale = locale))}: ${items.map { it.title.title }.distinct().joinToString()}" },
        shape,
    ) { face() }
}

@Composable
private fun ComingRow(c: Coming, onClick: () -> Unit) {
    Tap(onClick, Modifier.fillMaxWidth(), RoundedCornerShape(10.dp)) {
        Row(Modifier.padding(vertical = 6.dp), verticalAlignment = Alignment.CenterVertically) {
            Artwork(c.title.poster ?: c.title.wide, c.title.title, Modifier.size(width = 44.dp, height = 64.dp).clip(RoundedCornerShape(6.dp)))
            Column(Modifier.weight(1f).padding(horizontal = 12.dp)) {
                Text(c.title.title, style = Type.label.copy(fontSize = 15.sp, fontWeight = FontWeight.SemiBold), maxLines = 1, overflow = TextOverflow.Ellipsis)
                Text(c.what, Modifier.padding(top = 2.dp), style = Type.meta, maxLines = 2, overflow = TextOverflow.Ellipsis)
            }
            Lc(L.drawable.lucide_ic_chevron_right, tint = Ink.faint, size = 18.dp)
        }
    }
}

/* ------------------------------------------------------------- to other calendars */

private const val GOOGLE_CALENDAR = "com.google.android.calendar"

/** Where the dates go. Apple's calendar isn't on Android: the file goes to the viewer's own iPhone or Mac, which opens it there. */
@Composable
private fun AddSheet(items: List<Coming>, watch: Watch, onDismiss: () -> Unit) {
    val context = LocalContext.current
    fun go(start: () -> Unit) {
        onDismiss()
        runCatching(start).onFailure { watch.notes.tryEmit("No app here can open a calendar file") }
    }
    BottomSheet("Add to calendar", onDismiss) {
        Column(Modifier.verticalScroll(rememberScrollState()).padding(bottom = 12.dp)) {
            Place(L.drawable.lucide_ic_calendar_check, "Google Calendar", "Opens on this phone, ready to add.") {
                go {
                    val open = opening(context, items)
                    // Not installed, or one that takes no files: whichever app does.
                    runCatching { context.startActivity(Intent(open).setPackage(GOOGLE_CALENDAR)) }.onFailure { context.startActivity(Intent.createChooser(open, null)) }
                }
            }
            Place(L.drawable.lucide_ic_send, "Apple Calendar", "Send the file to your iPhone, iPad or Mac, by mail for example, and open it there.") {
                go { context.startActivity(Intent.createChooser(sending(context, items), null)) }
            }
            Place(L.drawable.lucide_ic_calendar_plus, "Another calendar", "Pick any calendar app on this phone.") {
                go { context.startActivity(Intent.createChooser(opening(context, items), null)) }
            }
            Text("These are the dates as they stand today. Add them again later to get new ones.", Modifier.padding(horizontal = 20.dp, vertical = 10.dp), style = Type.meta.copy(color = Ink.faint))
        }
    }
}

@Composable
private fun Place(@DrawableRes icon: Int, name: String, hint: String, onClick: () -> Unit) {
    Tap(onClick, Modifier.fillMaxWidth(), RoundedCornerShape(0.dp)) {
        Row(Modifier.padding(horizontal = 20.dp, vertical = 12.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.size(42.dp).clip(CircleShape).background(Ink.surface2), contentAlignment = Alignment.Center) { Lc(icon, size = 20.dp) }
            Column(Modifier.weight(1f).padding(start = 14.dp)) {
                Text(name, style = Type.label.copy(fontWeight = FontWeight.SemiBold))
                Text(hint, Modifier.padding(top = 2.dp), style = Type.meta.copy(color = Ink.muted))
            }
        }
    }
}

/** The .ics of [items], where other apps can be let read it. */
private fun fileOf(context: Context, items: List<Coming>): android.net.Uri {
    val file = File(File(context.filesDir, "calendar").apply { mkdirs() }, "watchly-upcoming.ics")
    file.writeText(Upcoming.ics(items))
    return FileProvider.getUriForFile(context, "${context.packageName}.files", file)
}

private fun opening(context: Context, items: List<Coming>) =
    Intent(Intent.ACTION_VIEW).setDataAndType(fileOf(context, items), "text/calendar").addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)

private fun sending(context: Context, items: List<Coming>) =
    Intent(Intent.ACTION_SEND).setType("text/calendar").putExtra(Intent.EXTRA_STREAM, fileOf(context, items)).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
