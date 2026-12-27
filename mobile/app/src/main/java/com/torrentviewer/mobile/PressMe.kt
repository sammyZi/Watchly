package com.torrentviewer.mobile

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.composables.icons.lucide.R as L
import com.torrentviewer.core.Artwork
import com.torrentviewer.core.ImdbBadge
import com.torrentviewer.core.Ink
import com.torrentviewer.core.Note
import com.torrentviewer.core.PressMe
import com.torrentviewer.core.Spinner
import com.torrentviewer.core.Title
import com.torrentviewer.core.Type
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

/** One title at random, of the kind, genre, rating and years picked. */
@OptIn(ExperimentalLayoutApi::class)
@Composable
fun PressMeScreen(onOpen: (Title) -> Unit, onBack: () -> Unit) {
    BackHandler(onBack = onBack)
    val scope = rememberCoroutineScope()
    // Pressed on Home already: that press is answered. Back from the title, it is still the one found.
    LaunchedEffect(Unit) { if (PressMe.found == null) PressMe.press() }
    Box(Modifier.fillMaxSize()) {
        Column(
            Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(start = EDGE, end = EDGE, bottom = 24.dp + LocalTabBarInset.current),
            verticalArrangement = Arrangement.spacedBy(16.dp),
        ) {
            Heading("Can't decide?", Modifier.padding(start = 48.dp))
            FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Dropdown(PressMe.KINDS.first { it.first == PressMe.kind }.second, PressMe.KINDS.map { it.second }, { to -> PressMe.ask(PressMe.KINDS.first { it.second == to }.first) })
                Dropdown(PressMe.genre ?: "Any genre", listOf("Any genre") + PressMe.genresOf(PressMe.kind), { to -> PressMe.genre = to.takeIf { it != "Any genre" } })
                Dropdown(PressMe.RATINGS.first { it.first == PressMe.atLeast }.second, PressMe.RATINGS.map { it.second }, { to -> PressMe.atLeast = PressMe.RATINGS.first { it.second == to }.first })
                Dropdown(PressMe.YEARS.first { it.first == PressMe.decade }.second, PressMe.YEARS.map { it.second }, { to -> PressMe.decade = PressMe.YEARS.first { it.second == to }.first })
            }
            Button("Press me", { scope.launch { PressMe.press() } }, Modifier.fillMaxWidth(), icon = L.drawable.lucide_ic_dices, primary = true)
            val t = PressMe.found
            if (t != null) {
                Tap({ onOpen(t) }, Modifier.fillMaxWidth(), RoundedCornerShape(12.dp)) {
                    Row(Modifier.fillMaxWidth().background(Ink.surface).padding(12.dp)) {
                        Artwork(t.poster ?: t.wide, t.title, Modifier.width(120.dp).aspectRatio(2f / 3f).clip(RoundedCornerShape(8.dp)))
                        Column(Modifier.weight(1f).padding(start = 14.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                            Text(t.title, style = Type.title.copy(fontWeight = FontWeight.Bold), maxLines = 3, overflow = TextOverflow.Ellipsis)
                            t.rating?.takeIf { it.isNotBlank() }?.let { ImdbBadge(it) }
                            Text((listOfNotNull(t.year) + t.genres.take(3)).joinToString("  ·  "), style = Type.meta)
                            t.plot?.let { Text(it, style = Type.meta.copy(color = Ink.muted), maxLines = 6, overflow = TextOverflow.Ellipsis) }
                        }
                    }
                }
                Button("Details", { onOpen(t) }, Modifier.fillMaxWidth())
            } else if (PressMe.busy) Box(Modifier.fillMaxWidth().padding(top = 32.dp), contentAlignment = Alignment.Center) { Spinner(size = 36.dp) }
            else PressMe.note?.let { Note(it) }
        }
        BackButton(onBack)
    }
}
