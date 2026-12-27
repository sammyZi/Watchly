@file:OptIn(androidx.compose.foundation.ExperimentalFoundationApi::class)

package com.torrentviewer.tv

import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.LocalBringIntoViewSpec
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRestorer
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.composables.icons.lucide.R as L
import com.torrentviewer.core.ImdbBadge
import com.torrentviewer.core.Ink
import com.torrentviewer.core.Note
import com.torrentviewer.core.PressMe
import com.torrentviewer.core.Spinner
import com.torrentviewer.core.Title
import com.torrentviewer.core.Type
import kotlinx.coroutines.launch

/** One title at random, of the kind, genre, rating and years picked. The remote starts on the button, and OK again is another. */
@Composable
fun PressMeScreen(onOpen: (Title) -> Unit) {
    val scope = rememberCoroutineScope()
    val button = remember { FocusRequester() }
    // Pressed on Home already: that press is answered. Back from the title, it is still the one found.
    LaunchedEffect(Unit) { if (PressMe.found == null) PressMe.press() }
    CompositionLocalProvider(LocalBringIntoViewSpec provides rememberMinimalScroll(40.dp)) {
        Column(
            Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(start = ORDER_LEFT, top = Safe.y + 12.dp, bottom = 40.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            Text("Can't decide?", style = Type.display)
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                PressMe.KINDS.forEach { (kind, label) -> Chip(label, PressMe.kind == kind, onClick = { PressMe.ask(kind) }) }
                Box(Modifier.width(8.dp))
                PressMe.RATINGS.forEach { (min, label) -> Chip(label, PressMe.atLeast == min, onClick = { PressMe.atLeast = min }) }
            }
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                PressMe.YEARS.forEach { (decade, label) -> Chip(label, PressMe.decade == decade, onClick = { PressMe.decade = decade }) }
            }
            LazyRow(Modifier.focusRestorer(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                item(key = "any") { Chip("Any genre", PressMe.genre == null, onClick = { PressMe.genre = null }) }
                items(PressMe.genresOf(PressMe.kind), key = { it }) { g -> Chip(g, PressMe.genre == g, onClick = { PressMe.genre = g }) }
            }
            Row(Modifier.padding(top = 12.dp, end = Safe.x), horizontalArrangement = Arrangement.spacedBy(24.dp)) {
                val t = PressMe.found
                // The poster's room is kept while there is none: the button would jump from under the remote.
                if (t != null) PosterCard(t, { onOpen(t) })
                else Box(Modifier.width(130.dp).height(195.dp).background(Ink.surface, RoundedCornerShape(8.dp)), contentAlignment = Alignment.Center) {
                    if (PressMe.busy) Spinner(size = 32.dp)
                }
                Column(Modifier.widthIn(max = 560.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    TvButton("Press me", { scope.launch { PressMe.press() } }, icon = L.drawable.lucide_ic_dices, primary = true, requester = button)
                    if (t != null) {
                        Text(t.title, Modifier.padding(top = 6.dp), style = Type.title, maxLines = 2, overflow = TextOverflow.Ellipsis)
                        Row(horizontalArrangement = Arrangement.spacedBy(10.dp), verticalAlignment = Alignment.CenterVertically) {
                            t.rating?.takeIf { it.isNotBlank() }?.let { ImdbBadge(it) }
                            Text((listOfNotNull(t.year) + t.genres.take(3)).joinToString("  ·  "), style = Type.meta)
                        }
                        t.plot?.let { Text(it, style = Type.meta.copy(color = Ink.muted), maxLines = 4, overflow = TextOverflow.Ellipsis) }
                    } else if (!PressMe.busy) PressMe.note?.let { Note(it) }
                }
            }
        }
    }
    button.claim()
}
