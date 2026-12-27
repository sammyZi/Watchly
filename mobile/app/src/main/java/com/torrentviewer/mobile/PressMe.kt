package com.torrentviewer.mobile

import androidx.activity.compose.BackHandler
import androidx.compose.animation.Crossfade
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.composables.icons.lucide.R as L
import com.torrentviewer.core.Artwork
import com.torrentviewer.core.Facts
import com.torrentviewer.core.Ink
import com.torrentviewer.core.Note
import com.torrentviewer.core.PressMe
import com.torrentviewer.core.Spinner
import com.torrentviewer.core.Title
import com.torrentviewer.core.TitleMark
import com.torrentviewer.core.Type
import com.torrentviewer.core.heroScrims
import kotlinx.coroutines.launch

/** Home's card for it, a row like the others: Edit Home moves it or puts it away. */
@Composable
fun PressMeCard(onPress: () -> Unit) {
    Row(
        Modifier.fillMaxWidth().padding(horizontal = EDGE).clip(RoundedCornerShape(16.dp)).background(Ink.surface).padding(16.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(Modifier.weight(1f).padding(end = 12.dp)) {
            Text("Can't decide?", style = Type.title.copy(fontWeight = FontWeight.Bold))
            Text("A random film, series or anime, by genre and rating.", Modifier.padding(top = 2.dp), style = Type.meta)
        }
        Button("Press me", onPress, icon = L.drawable.lucide_ic_dices, primary = true)
    }
}

/** One title at random, big, over its own picture. The four filters are one line of buttons, each dropping its list. */
@Composable
fun PressMeScreen(onOpen: (Title) -> Unit, onBack: () -> Unit) {
    BackHandler(onBack = onBack)
    val scope = rememberCoroutineScope()
    fun press() { scope.launch { PressMe.press() } }
    // Pressed on Home already: that press is answered. Back from the title, it is still the one found.
    LaunchedEffect(Unit) { if (PressMe.found == null) PressMe.press() }
    val wide = isWide()
    val t = PressMe.found
    Box(Modifier.fillMaxSize()) {
        Crossfade(t, Modifier.fillMaxSize(), tween(450), label = "picture") { shown ->
            Box(Modifier.fillMaxSize()) {
                if (shown == null) return@Box
                if (wide) Artwork(shown.wide, shown.title, Modifier.align(Alignment.TopEnd).fillMaxWidth(0.72f).fillMaxHeight().heroScrims(), fill = false)
                // Upright it is only the colour behind the poster.
                else Artwork(shown.wide, shown.title, Modifier.fillMaxWidth().aspectRatio(0.8f).alpha(0.4f).bottomScrim(0.2f), fill = false)
            }
        }
        Column(Modifier.fillMaxSize().padding(bottom = 16.dp + LocalTabBarInset.current)) {
            Heading("Can't decide?", Modifier.padding(start = EDGE + 48.dp, end = EDGE))
            Row(Modifier.horizontalScroll(rememberScrollState()).padding(horizontal = EDGE), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                PressMe.filters.forEach { f -> Dropdown(f.now, f.options) { f.pick(it); press() } }
            }
            Crossfade(t, Modifier.fillMaxWidth().weight(1f).padding(horizontal = EDGE, vertical = 16.dp), tween(300), label = "found") { shown ->
                when {
                    shown == null -> Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                        if (PressMe.busy) Spinner(size = 36.dp) else PressMe.note?.let { Note(it) }
                    }
                    wide -> Column(Modifier.fillMaxHeight().widthIn(max = 380.dp), verticalArrangement = Arrangement.Center) {
                        TitleMark(shown, Modifier.widthIn(max = 260.dp), maxHeight = 56.dp, style = Type.display)
                        Facts(shown.copy(genres = shown.genres.take(2)), Modifier.padding(top = 10.dp))
                        shown.plot?.let { Text(it, Modifier.padding(top = 6.dp), style = Type.meta.copy(color = Ink.muted), maxLines = 2, overflow = TextOverflow.Ellipsis) }
                    }
                    else -> Column(Modifier.fillMaxSize(), horizontalAlignment = Alignment.CenterHorizontally) {
                        // As tall as the phone leaves room for: the words and buttons under it keep their places.
                        Box(Modifier.weight(1f), contentAlignment = Alignment.Center) {
                            Tap({ onOpen(shown) }, Modifier.aspectRatio(2f / 3f, matchHeightConstraintsFirst = true), RoundedCornerShape(16.dp)) {
                                Artwork(shown.poster ?: shown.wide, shown.title, Modifier.fillMaxSize())
                            }
                        }
                        Text(shown.title, Modifier.padding(top = 14.dp), style = Type.title.copy(fontWeight = FontWeight.Bold), maxLines = 1, overflow = TextOverflow.Ellipsis)
                        HeroFacts(shown, Modifier.padding(top = 6.dp))
                        Text(shown.plot.orEmpty(), Modifier.padding(top = 8.dp), style = Type.meta.copy(color = Ink.muted, textAlign = TextAlign.Center), minLines = 2, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    }
                }
            }
            Row((if (wide) Modifier.widthIn(max = 380.dp) else Modifier).padding(horizontal = EDGE), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                Button(if (t == null) "Press me" else "Skip", ::press, Modifier.weight(1f), icon = L.drawable.lucide_ic_dices, primary = true)
                if (t != null) Button("Details", { onOpen(t) }, Modifier.weight(1f))
            }
        }
        BackButton(onBack)
    }
}
