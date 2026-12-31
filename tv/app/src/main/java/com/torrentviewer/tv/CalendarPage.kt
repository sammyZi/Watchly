@file:OptIn(androidx.compose.foundation.ExperimentalFoundationApi::class)

package com.torrentviewer.tv

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.gestures.LocalBringIntoViewSpec
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRestorer
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.composables.icons.lucide.R as L
import com.torrentviewer.core.*
import java.util.Calendar
import java.util.Locale
import kotlinx.coroutines.delay

/** The months that can be turned to, this one first. */
private const val MONTHS = 12

/** Between the days, both ways. */
private val GAP = 6.dp

private val Coming.key get() = "$date/${title.imdb}/${episode?.id}"

/**
 * What comes out and when, as the phone's calendar: the month on the left, the days with something on them its posters,
 * and beside it what the month still brings, or one day's, picked. [known]: what Home has already, shown until the
 * whole year is in.
 */
@Composable
fun CalendarScreen(known: List<Coming>, onOpen: (Title) -> Unit) {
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
    var at by rememberSaveable { mutableIntStateOf(0) }
    var picked by rememberSaveable { mutableStateOf<String?>(null) }
    val month = Upcoming.monthAfter(first, at)
    val rows = remember(days, picked, month) { days.filterKeys { it == picked || (picked == null && it.startsWith(month) && it >= today) }.values.flatten() }

    /** The row that opened a title, to come back to. */
    var last by rememberSaveable { mutableStateOf<String?>(null) }
    val aim = remember { last }
    val target = remember { FocusRequester() }
    val next = remember { FocusRequester() }
    /** The remote has its place: the list, once there is one, or wherever the viewer has gone since. */
    var landed by remember { mutableStateOf(false) }
    val lead = aim?.takeIf { key -> rows.any { it.key == key } } ?: rows.firstOrNull()?.key
    val list = rememberLazyListState(rows.indexOfFirst { it.key == aim }.coerceAtLeast(0))
    LaunchedEffect(rows.isEmpty()) {
        if (landed) return@LaunchedEffect
        repeat(10) {
            if ((if (rows.isEmpty()) next else target).take()) {
                landed = rows.isNotEmpty()
                return@LaunchedEffect
            }
            delay(32)
        }
    }
    fun turnTo(to: Int) {
        landed = true
        if (to !in 0 until MONTHS) return
        at = to
        picked = null
    }

    Row(Modifier.fillMaxSize().padding(start = ORDER_LEFT, end = Safe.x, top = Safe.y)) {
        Column(Modifier.width(400.dp)) {
            Text(
                Upcoming.written("$month-01", "LLLL yyyy", locale).replaceFirstChar { it.titlecase(locale) },
                style = Type.display, maxLines = 1, overflow = TextOverflow.Ellipsis,
            )
            Row(Modifier.padding(top = 10.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                TvButton("Previous month", { turnTo(at - 1) }, icon = L.drawable.lucide_ic_chevron_left, small = true, faint = at == 0)
                TvButton("Next month", { turnTo(at + 1) }, icon = L.drawable.lucide_ic_chevron_right, small = true, faint = at == MONTHS - 1, requester = next)
                // It goes as it is pressed: the remote moves off it first.
                if (at > 0) TvButton("Today", { next.take(); turnTo(0) })
            }
            val firstDay = remember(locale) { Calendar.getInstance(locale).firstDayOfWeek }
            Row(Modifier.fillMaxWidth().padding(top = 10.dp, bottom = 6.dp), horizontalArrangement = Arrangement.spacedBy(GAP)) {
                Upcoming.page(first, firstDay).take(7).forEach {
                    Text(Upcoming.written(it, "EEEEE", locale), Modifier.weight(1f), style = Type.meta.copy(color = Ink.faint, fontSize = 12.sp, fontWeight = FontWeight.SemiBold), textAlign = TextAlign.Center, maxLines = 1)
                }
            }
            val weeks = remember(month, firstDay) { Upcoming.page(month, firstDay).chunked(7).filter { week -> week.any { it.startsWith(month) } } }
            Column(verticalArrangement = Arrangement.spacedBy(GAP)) {
                weeks.forEach { week ->
                    Row(horizontalArrangement = Arrangement.spacedBy(GAP)) {
                        week.forEach { date ->
                            val cell = Modifier.weight(1f).height(50.dp)
                            if (date.startsWith(month)) Day(date, days[date].orEmpty(), today, date == picked, cell) { landed = true; picked = if (picked == date) null else date }
                            else Box(cell)
                        }
                    }
                }
            }
        }
        Box(Modifier.padding(start = 36.dp).weight(1f).fillMaxHeight()) {
            when {
                rows.isNotEmpty() -> CompositionLocalProvider(LocalBringIntoViewSpec provides rememberMinimalScroll(60.dp)) {
                    LazyColumn(Modifier.fillMaxSize().focusRestorer(), list, contentPadding = PaddingValues(top = 6.dp, bottom = 60.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                        items(rows, key = { it.key }) { c ->
                            Entry(c, today, locale, dated = days[c.date]?.first() === c, target.takeIf { c.key == lead }) { last = c.key; onOpen(c.title) }
                        }
                    }
                }
                all == null -> Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) { Spinner(size = 40.dp) }
                else -> Column(Modifier.fillMaxSize().padding(bottom = 60.dp), Arrangement.Center, Alignment.CenterHorizontally) {
                    Lc(L.drawable.lucide_ic_calendar_heart, tint = Ink.faint, size = 36.dp)
                    Text(
                        if (days.isEmpty()) "Watch a series or save a film, and its coming dates show here." else "Nothing more out this month.",
                        Modifier.padding(top = 14.dp, start = 24.dp, end = 24.dp), style = Type.meta, textAlign = TextAlign.Center,
                    )
                }
            }
        }
    }
}

/** A day: a bare number, or over the poster of the first of its [items], how many there are in the corner; today's in a disc. */
@Composable
private fun Day(date: String, items: List<Coming>, today: String, on: Boolean, modifier: Modifier, onClick: () -> Unit) {
    val number = date.takeLast(2).trimStart('0')
    val first = items.firstOrNull()?.title ?: return Box(modifier, contentAlignment = Alignment.Center) {
        if (date == today) Today(number)
        else Text(number, style = Type.label.copy(color = if (date < today) Ink.faint else Ink.muted), maxLines = 1)
    }
    val shape = RoundedCornerShape(8.dp)
    Focusable(onClick, modifier, shape, 1.1f) {
        Box(Modifier.fillMaxSize().alpha(if (date < today) 0.45f else 1f)) {
            Artwork(first.poster ?: first.wide, first.title, Modifier.fillMaxSize())
            Box(Modifier.fillMaxSize().background(Brush.verticalGradient(0f to Color.Black.copy(alpha = 0.2f), 1f to Color.Black.copy(alpha = 0.8f))))
        }
        Box(Modifier.align(Alignment.Center)) {
            if (date == today) Today(number)
            else Text(number, style = Type.label.copy(color = Color.White, fontWeight = FontWeight.Bold), maxLines = 1)
        }
        if (items.size > 1) Text(
            "${items.size}",
            Modifier.align(Alignment.TopEnd).padding(3.dp).background(Color.White, CircleShape).padding(horizontal = 5.dp),
            style = Type.meta.copy(color = Color.Black, fontSize = 10.sp, lineHeight = 14.sp, fontWeight = FontWeight.Bold), maxLines = 1,
        )
        if (on) Box(Modifier.fillMaxSize().border(2.dp, Ink.accent, shape))
    }
}

@Composable
private fun Today(number: String) = Box(Modifier.size(30.dp).background(Ink.accent, CircleShape), contentAlignment = Alignment.Center) {
    Text(number, style = Type.label.copy(color = Ink.onAccent, fontWeight = FontWeight.Bold), maxLines = 1)
}

/** One thing coming out, its date large at the side on the first of its day ([dated]). */
@Composable
private fun Entry(c: Coming, today: String, locale: Locale, dated: Boolean, requester: FocusRequester?, onClick: () -> Unit) {
    val tint = if (c.date == today) Ink.accent else null
    Row {
        Column(Modifier.width(58.dp).padding(top = 8.dp)) {
            if (dated) {
                Text(Upcoming.written(c.date, "EEE", locale), style = Type.meta.copy(color = tint ?: Ink.faint, fontWeight = FontWeight.SemiBold), maxLines = 1)
                Text(c.date.takeLast(2).trimStart('0'), style = Type.display.copy(color = tint ?: Ink.text, fontSize = 24.sp, lineHeight = 28.sp), maxLines = 1)
            }
        }
        Focusable(onClick, Modifier.weight(1f), RoundedCornerShape(12.dp), 1.03f, requester = requester) {
            Row(Modifier.fillMaxWidth().background(Ink.surface).padding(8.dp), verticalAlignment = Alignment.CenterVertically) {
                Artwork(c.title.poster ?: c.title.wide, c.title.title, Modifier.size(width = 46.dp, height = 68.dp).clip(RoundedCornerShape(6.dp)))
                Column(Modifier.weight(1f).padding(horizontal = 14.dp)) {
                    Text(c.title.title, style = Type.label.copy(fontWeight = FontWeight.SemiBold), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Text(c.what, Modifier.padding(top = 2.dp), style = Type.meta, maxLines = 2, overflow = TextOverflow.Ellipsis)
                }
            }
        }
    }
}
