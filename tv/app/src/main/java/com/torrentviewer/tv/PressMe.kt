package com.torrentviewer.tv

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import com.composables.icons.lucide.R as L
import com.torrentviewer.core.Ink
import com.torrentviewer.core.Note
import com.torrentviewer.core.PressMe
import com.torrentviewer.core.Spinner
import com.torrentviewer.core.Title
import kotlinx.coroutines.launch

/**
 * One title at random, its own picture filling the page. The four filters are one line of buttons, each with
 * its list. The remote starts on the button under the words, which never moves: OK again skips to another.
 */
@Composable
fun PressMeScreen(onOpen: (Title) -> Unit) {
    val scope = rememberCoroutineScope()
    val button = remember { FocusRequester() }
    val pills = remember { List(4) { FocusRequester() } }
    var choosing by remember { mutableStateOf<Int?>(null) }
    var chosen by remember { mutableStateOf<Int?>(null) }
    fun press() { scope.launch { PressMe.press() } }
    // Pressed on Home already: that press is answered. Back from the title, it is still the one found.
    LaunchedEffect(Unit) { if (PressMe.found == null) PressMe.press() }
    val t = PressMe.found
    val filters = PressMe.filters
    Box(Modifier.fillMaxSize()) {
        BillboardArt(t, Modifier.align(Alignment.TopEnd).fillMaxHeight().fillMaxWidth(0.78f))
        Row(
            Modifier.fillMaxWidth().background(Brush.verticalGradient(listOf(Ink.bg.copy(alpha = 0.85f), Color.Transparent)))
                .padding(start = ORDER_LEFT, top = Safe.y + 10.dp, bottom = 48.dp),
            horizontalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            filters.forEachIndexed { i, f ->
                Chip(f.now, f.on, { choosing = i; chosen = i }, requester = pills[i], trailing = L.drawable.lucide_ic_chevron_down)
            }
        }
        Column(Modifier.align(Alignment.BottomStart).padding(start = ORDER_LEFT, bottom = Safe.y + 34.dp)) {
            if (t == null) {
                if (PressMe.busy) Spinner(size = 36.dp) else PressMe.note?.let { Note(it) }
            }
            BillboardWords(t, Modifier, Alignment.BottomStart)
            Row(Modifier.padding(top = 26.dp), horizontalArrangement = Arrangement.spacedBy(14.dp)) {
                TvButton(if (t == null) "Press me" else "Skip", ::press, icon = L.drawable.lucide_ic_dices, primary = true, requester = button)
                if (t != null) TvButton("Details", { onOpen(t) })
            }
        }
        button.claim()
        // Its list closed: back on the button that opened it.
        if (choosing == null) chosen?.let { pills[it].claim(it) }
        choosing?.let { i ->
            val f = filters[i]
            var changed by remember { mutableStateOf(false) }
            Sheet(
                title = f.name,
                options = f.options.map { Option(it, it) },
                selected = f.now.takeIf { !f.many },
                ticked = f.picked,
                onPick = {
                    f.pick(it)
                    // Several genres: the list stays for the next one, and Back is done.
                    if (f.many) changed = true
                    else {
                        choosing = null
                        press()
                    }
                },
                onDismiss = {
                    choosing = null
                    if (changed) press()
                },
            )
        }
    }
}
