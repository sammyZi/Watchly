package com.torrentviewer.mobile

import android.content.Context
import android.content.Intent
import androidx.activity.compose.BackHandler
import androidx.annotation.DrawableRes
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.animateContentSize
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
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
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.FileProvider
import androidx.core.graphics.drawable.toBitmap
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
 * What comes out and when, on a calendar: a month to a page, the days with something on them its posters and the rest
 * bare numbers, and the month's list below, the very next one large — or one day's, tapped. [known]: what Home has
 * already, shown until the whole year is in.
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
    val scope = rememberCoroutineScope()
    val turnTo: (Int) -> Unit = { scope.launch { pager.animateScrollToPage(it) } }

    val calendar: @Composable () -> Unit = {
        MonthBar(month, locale, pager.currentPage, turnTo)
        val firstDay = remember(locale) { Calendar.getInstance(locale).firstDayOfWeek }
        Row(Modifier.fillMaxWidth().padding(top = 12.dp, bottom = 8.dp), horizontalArrangement = Arrangement.spacedBy(GAP)) {
            Upcoming.page(first, firstDay).take(7).forEach {
                Text(Upcoming.written(it, "EEEEE", locale), Modifier.weight(1f), style = Type.meta.copy(color = Ink.faint, fontSize = 12.sp, fontWeight = FontWeight.SemiBold), textAlign = TextAlign.Center, maxLines = 1)
            }
        }
        // As tall as its month's weeks, four to six: the list below glides up or down to meet it.
        HorizontalPager(pager, Modifier.fillMaxWidth().animateContentSize(), pageSpacing = 16.dp, verticalAlignment = Alignment.Top) { at ->
            val shown = Upcoming.monthAfter(first, at)
            val weeks = remember(shown, firstDay) { Upcoming.page(shown, firstDay).chunked(7).filter { week -> week.any { it.startsWith(shown) } } }
            Column(verticalArrangement = Arrangement.spacedBy(GAP)) {
                weeks.forEach { week ->
                    Row(horizontalArrangement = Arrangement.spacedBy(GAP)) {
                        week.forEach { date ->
                            val cell = Modifier.weight(1f).aspectRatio(0.78f)
                            if (date.startsWith(shown)) Day(date, days[date].orEmpty(), today, date == picked, locale, cell) { picked = if (picked == date) null else date }
                            else Box(cell)
                        }
                    }
                }
            }
        }
    }
    val list: @Composable () -> Unit = {
        val shown = days.filterKeys { it == picked || (picked == null && it.startsWith(month) && it >= today) }
        // The very next one, large: on this month's page only, and not over a day that was asked for.
        val next = if (picked == null && month == first) shown.values.firstOrNull()?.first() else null
        when {
            shown.isNotEmpty() -> {
                next?.let { NextCard(it, locale) { onOpen(it.title) } }
                shown.forEach { (date, items) -> DayList(date, items.filter { it !== next }, today, locale, onOpen) }
            }
            all == null -> Box(Modifier.fillMaxWidth().padding(top = 40.dp), contentAlignment = Alignment.Center) { Spinner(size = 36.dp) }
            else -> Column(Modifier.fillMaxWidth().padding(top = 36.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                Lc(L.drawable.lucide_ic_calendar_heart, tint = Ink.faint, size = 32.dp)
                Text(
                    if (days.isEmpty()) "Watch a series or save a film, and its coming dates show here." else "Nothing more out this month.",
                    Modifier.padding(top = 12.dp, start = 32.dp, end = 32.dp), style = Type.meta, textAlign = TextAlign.Center,
                )
            }
        }
    }

    Column(Modifier.fillMaxSize()) {
        Row(Modifier.statusBarsPadding().fillMaxWidth().padding(horizontal = EDGE, vertical = 8.dp), horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
            RoundIcon(L.drawable.lucide_ic_arrow_left, onBack)
            Spacer(Modifier.weight(1f))
            if (pager.currentPage > 0) Chip("Today", false, { turnTo(0) })
            if (days.keys.any { it >= today }) Tap({ adding = true }, Modifier.named("Add to calendar"), CircleShape) {
                Row(Modifier.background(Ink.accent.copy(alpha = 0.18f)).height(36.dp).padding(start = 12.dp, end = 15.dp), horizontalArrangement = Arrangement.spacedBy(7.dp), verticalAlignment = Alignment.CenterVertically) {
                    Lc(L.drawable.lucide_ic_calendar_plus, tint = Ink.accent, size = 18.dp)
                    Text("Add", Modifier.clearAndSetSemantics {}, style = Type.label.copy(fontSize = 14.sp, fontWeight = FontWeight.SemiBold), maxLines = 1)
                }
            }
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

/** The month's name, the page's heading, its year quieter; and the ones either side of it. */
@Composable
private fun MonthBar(month: String, locale: Locale, at: Int, onGo: (Int) -> Unit) {
    val name = Upcoming.written("$month-01", "LLLL yyyy", locale).replaceFirstChar { it.titlecase(locale) }
    val year = Upcoming.written("$month-01", "yyyy", locale)
    val quiet = SpanStyle(color = Ink.faint, fontWeight = FontWeight.Medium)
    Row(Modifier.fillMaxWidth().padding(top = 4.dp), horizontalArrangement = Arrangement.spacedBy(6.dp), verticalAlignment = Alignment.CenterVertically) {
        Text(
            buildAnnotatedString {
                append(name)
                // Before the month in some languages, after it in others.
                name.indexOf(year).takeIf { it >= 0 }?.let { addStyle(quiet, it, it + year.length) }
            },
            Modifier.weight(1f), style = Type.display, maxLines = 1, overflow = TextOverflow.Ellipsis,
        )
        Turn(L.drawable.lucide_ic_chevron_left, "Previous month", at > 0) { onGo(at - 1) }
        Turn(L.drawable.lucide_ic_chevron_right, "Next month", at < MONTHS - 1) { onGo(at + 1) }
    }
}

/** The way here from Library: a calendar's leaf with today's number on it. */
@Composable
fun CalendarButton(onClick: () -> Unit) = Tap(onClick, Modifier.named("Calendar"), CircleShape) {
    Box(Modifier.padding(8.dp), contentAlignment = Alignment.TopCenter) {
        Lc(L.drawable.lucide_ic_calendar, tint = Ink.muted, size = 22.dp)
        // Below the leaf's line, and sized with the icon, not the phone's font size, to stay inside it.
        val size = with(LocalDensity.current) { 8.5.dp.toSp() }
        Text(
            Upcoming.today().takeLast(2).trimStart('0'), Modifier.padding(top = 9.dp).clearAndSetSemantics {},
            style = Type.meta.copy(fontSize = size, lineHeight = size * 1.15f, fontWeight = FontWeight.ExtraBold), maxLines = 1,
        )
    }
}

/** What an icon alone is called, for a screen reader. */
fun Modifier.named(name: String) = semantics { contentDescription = tr(name) }

@Composable
private fun Turn(@DrawableRes icon: Int, name: String, on: Boolean, onClick: () -> Unit) =
    Tap({ if (on) onClick() }, Modifier.named(name), CircleShape) {
        Box(Modifier.size(38.dp).background(Ink.text.copy(alpha = 0.08f)), contentAlignment = Alignment.Center) {
            Lc(icon, tint = if (on) Ink.text else Ink.faint.copy(alpha = 0.4f), size = 20.dp)
        }
    }

/** Between the days, both ways. */
private val GAP = 6.dp

/** A day: a bare number, or over the poster of the first of its [items], how many there are in the corner; today's in a disc. */
@Composable
private fun Day(date: String, items: List<Coming>, today: String, on: Boolean, locale: Locale, modifier: Modifier, onClick: () -> Unit) {
    val number = date.takeLast(2).trimStart('0')
    val first = items.firstOrNull()?.title ?: return Box(modifier, contentAlignment = Alignment.Center) {
        if (date == today) Today(number, 34.dp)
        else Text(number, style = Type.label.copy(color = if (date < today) Ink.faint else Ink.muted), maxLines = 1)
    }
    val shape = RoundedCornerShape(10.dp)
    val ring by animateColorAsState(if (on) Ink.text else Color.Transparent, label = "picked")
    Tap(
        onClick,
        // The ring stands off the poster, so it shows on one of any colour.
        modifier.border(2.dp, ring, shape).semantics {
            selected = on
            contentDescription = "${tr(Upcoming.label(date, locale = locale))}: ${items.map { it.title.title }.distinct().joinToString()}"
        },
        shape,
    ) {
        val inset by animateDpAsState(if (on) 4.dp else 0.dp, label = "inset")
        Box(Modifier.padding(inset).clip(RoundedCornerShape(10.dp - inset / 2)).alpha(if (date < today) 0.45f else 1f)) {
            Artwork(first.poster ?: first.wide, first.title, Modifier.fillMaxSize())
            Box(Modifier.fillMaxSize().background(Brush.verticalGradient(0.3f to Color.Transparent, 1f to Color.Black.copy(alpha = 0.85f))))
            Box(Modifier.align(Alignment.BottomCenter).padding(bottom = 3.dp)) {
                if (date == today) Today(number, 24.dp)
                else Text(number, style = Type.label.copy(color = Color.White, fontSize = 14.sp, lineHeight = 18.sp, fontWeight = FontWeight.Bold), maxLines = 1)
            }
            if (items.size > 1) Text(
                "${items.size}",
                Modifier.align(Alignment.TopEnd).padding(3.dp).background(Color.White, CircleShape).padding(horizontal = 5.dp),
                style = Type.meta.copy(color = Color.Black, fontSize = 10.sp, lineHeight = 15.sp, fontWeight = FontWeight.Bold), maxLines = 1,
            )
        }
    }
}

@Composable
private fun Today(number: String, size: Dp) = Box(Modifier.size(size).background(Ink.accent, CircleShape), contentAlignment = Alignment.Center) {
    Text(number, style = Type.label.copy(color = Ink.onAccent, fontSize = if (size < 30.dp) 13.sp else 15.sp, fontWeight = FontWeight.Bold), maxLines = 1)
}

/** What's out next, over its own wide picture. */
@Composable
private fun NextCard(c: Coming, locale: Locale, onClick: () -> Unit) {
    Tap(onClick, Modifier.padding(top = 20.dp).fillMaxWidth().height(156.dp), RoundedCornerShape(16.dp)) {
        Box {
            Artwork(c.title.wide, c.title.title, Modifier.fillMaxSize())
            Box(Modifier.fillMaxSize().background(Brush.verticalGradient(0.2f to Color.Transparent, 1f to Color.Black.copy(alpha = 0.9f))))
            Column(Modifier.align(Alignment.BottomStart).padding(14.dp)) {
                // Over the picture's dark fade: white on either page.
                Text(
                    "${tr("Up next")} · ${tr(Upcoming.label(c.date, locale = locale))}",
                    style = Type.meta.copy(color = Color.White.copy(alpha = 0.85f), fontWeight = FontWeight.SemiBold), maxLines = 1,
                )
                Text(c.title.title, Modifier.padding(top = 2.dp), style = Type.title.copy(color = Color.White, fontSize = 20.sp, fontWeight = FontWeight.Bold), maxLines = 1, overflow = TextOverflow.Ellipsis)
                Text(c.what, style = Type.meta.copy(color = Color.White.copy(alpha = 0.75f)), maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
        }
    }
}

/** A day of the list: its date large at the side, and what it brings, a card each. */
@Composable
private fun DayList(date: String, items: List<Coming>, today: String, locale: Locale, onOpen: (Title) -> Unit) {
    if (items.isEmpty()) return
    val tint = if (date == today) Ink.accent else null
    Row(Modifier.padding(top = 18.dp)) {
        Column(Modifier.width(54.dp).padding(top = 6.dp)) {
            Text(Upcoming.written(date, "EEE", locale), style = Type.meta.copy(color = tint ?: Ink.faint, fontWeight = FontWeight.SemiBold), maxLines = 1)
            Text(date.takeLast(2).trimStart('0'), style = Type.display.copy(color = tint ?: Ink.text, fontSize = 24.sp, lineHeight = 28.sp), maxLines = 1)
        }
        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            items.forEach { c ->
                Tap({ onOpen(c.title) }, Modifier.fillMaxWidth(), RoundedCornerShape(14.dp)) {
                    Row(Modifier.background(Ink.surface).padding(8.dp), verticalAlignment = Alignment.CenterVertically) {
                        Artwork(c.title.poster ?: c.title.wide, c.title.title, Modifier.size(width = 46.dp, height = 68.dp).clip(RoundedCornerShape(8.dp)))
                        Column(Modifier.weight(1f).padding(horizontal = 12.dp)) {
                            Text(c.title.title, style = Type.label.copy(fontWeight = FontWeight.SemiBold), maxLines = 1, overflow = TextOverflow.Ellipsis)
                            Text(c.what, Modifier.padding(top = 2.dp), style = Type.meta, maxLines = 2, overflow = TextOverflow.Ellipsis)
                        }
                    }
                }
            }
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
    // Google Calendar as it looks on this phone's home screen.
    val google = remember { runCatching { context.packageManager.getApplicationIcon(GOOGLE_CALENDAR).toBitmap(128, 128).asImageBitmap() }.getOrNull() }
    BottomSheet("Add to calendar", onDismiss) {
        Column(Modifier.verticalScroll(rememberScrollState()).padding(horizontal = EDGE).padding(top = 4.dp, bottom = 12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Place(L.drawable.lucide_ic_calendar_check, "Google Calendar", "Opens on this phone, ready to add.", google) {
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
            Text("These are the dates as they stand today. Add them again later to get new ones.", Modifier.padding(horizontal = 4.dp, vertical = 6.dp), style = Type.meta.copy(color = Ink.faint))
        }
    }
}

@Composable
private fun Place(@DrawableRes icon: Int, name: String, hint: String, picture: ImageBitmap? = null, onClick: () -> Unit) {
    Tap(onClick, Modifier.fillMaxWidth(), RoundedCornerShape(16.dp)) {
        Row(Modifier.background(Ink.text.copy(alpha = 0.06f)).padding(12.dp), verticalAlignment = Alignment.CenterVertically) {
            if (picture != null) Image(picture, null, Modifier.size(44.dp))
            else Box(Modifier.size(44.dp).background(Ink.accent.copy(alpha = 0.16f), CircleShape), contentAlignment = Alignment.Center) { Lc(icon, tint = Ink.accent, size = 20.dp) }
            Column(Modifier.weight(1f).padding(horizontal = 12.dp)) {
                Text(name, style = Type.label.copy(fontWeight = FontWeight.SemiBold))
                Text(hint, Modifier.padding(top = 2.dp), style = Type.meta)
            }
            Lc(L.drawable.lucide_ic_chevron_right, tint = Ink.faint, size = 18.dp)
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
