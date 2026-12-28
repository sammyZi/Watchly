package com.torrentviewer.tv

import androidx.activity.compose.BackHandler
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.foundation.background
import androidx.compose.foundation.focusGroup
import androidx.compose.foundation.focusable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusProperties
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.composables.icons.lucide.R as L
import com.torrentviewer.core.EQ_BANDS
import com.torrentviewer.core.EQ_MOST
import com.torrentviewer.core.EqPreset
import com.torrentviewer.core.Ink
import com.torrentviewer.core.SOUNDS
import com.torrentviewer.core.Settings
import com.torrentviewer.core.Type
import com.torrentviewer.core.sound
import com.torrentviewer.core.withSound

/** The sounds down the left, their ten bars on the right, laid out as the audio and subtitles are. [behind]: what of the page under it is let through. */
@Composable
internal fun EqualizerPanel(settings: Settings, set: (Settings) -> Unit, onDismiss: () -> Unit, behind: Color = Color.Transparent) {
    BackHandler(onBack = onDismiss)
    val first = remember { FocusRequester() }
    val start = remember { SOUNDS.indexOf(settings.sound) }
    Box(
        Modifier.fillMaxSize().background(behind)
            .background(Brush.verticalGradient(0f to Color.Black.copy(alpha = 0.35f), 0.4f to Color.Black.copy(alpha = 0.85f), 1f to Color.Black.copy(alpha = 0.95f))),
    ) {
        Row(
            Modifier.align(Alignment.BottomStart).fillMaxWidth().fillMaxHeight(0.8f).padding(horizontal = Safe.x + 24.dp).padding(bottom = Safe.y)
                // While it is up the remote stays in it. Back closes it.
                .focusProperties { onExit = { cancelFocusChange() } }.focusGroup(),
        ) {
            TrackColumn("Equalizer", Modifier.width(280.dp)) {
                itemsIndexed(SOUNDS) { i, s -> TrackRow(s?.label ?: "Off", settings.sound == s, first.takeIf { i == start }) { set(settings.withSound(s)) } }
                if (settings.sound == EqPreset.OWN) item { TrackRow("Reset", false, null, icon = L.drawable.lucide_ic_rotate_ccw) { set(settings.copy(eqOwn = EqPreset.OWN.gains)) } }
            }
            Spacer(Modifier.width(40.dp))
            Column(Modifier.weight(1f)) {
                EqBars(settings, Modifier.weight(1f).fillMaxWidth(), set)
                Text(settings.sound?.about ?: "Off", Modifier.padding(top = 10.dp), style = Type.label.copy(color = Ink.muted), maxLines = 1)
            }
        }
    }
    first.claim()
}

/** Ten bars, low sounds to high. Left and right go from one to the next, up is louder and down quieter; moving one makes the sound your own, from where it was. */
@Composable
private fun EqBars(settings: Settings, modifier: Modifier, set: (Settings) -> Unit) {
    val gains = if (settings.eqPreset == EqPreset.OWN) settings.eqOwn else settings.eqPreset.gains
    val lit = if (settings.equalizer) Ink.accent else Color.White.copy(alpha = 0.3f)
    Row(modifier) {
        EQ_BANDS.forEachIndexed { i, hz ->
            var focused by remember { mutableStateOf(false) }
            val rise by animateFloatAsState(gains[i].toFloat() / EQ_MOST, label = "band")
            fun move(by: Int) {
                val to = (gains[i] + by).coerceIn(-EQ_MOST, EQ_MOST)
                if (to != gains[i]) set(settings.copy(equalizer = true, eqPreset = EqPreset.OWN, eqOwn = gains.toMutableList().apply { this[i] = to }))
            }
            Column(
                Modifier.weight(1f).clip(RoundedCornerShape(10.dp)).background(Color.White.copy(alpha = if (focused) 0.14f else 0f))
                    .semantics { contentDescription = if (hz < 1000) "$hz Hz" else "${hz / 1000} kHz" }
                    .onFocusChanged { focused = it.isFocused }
                    .onKeyEvent { e ->
                        val by = when (e.key) {
                            Key.DirectionUp -> 1
                            Key.DirectionDown -> -1
                            else -> return@onKeyEvent false
                        }
                        if (e.type == KeyEventType.KeyDown) move(by)
                        true
                    }
                    .focusable()
                    .padding(vertical = 8.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                Text(if (gains[i] == 0) "0" else "%+d".format(gains[i]), style = Type.label.copy(color = Color.White.copy(alpha = if (settings.equalizer || focused) 1f else 0.4f), fontWeight = FontWeight.SemiBold), maxLines = 1)
                Box(
                    Modifier.weight(1f).fillMaxWidth().drawBehind {
                        val x = size.width / 2
                        val middle = size.height / 2
                        val edge = 10.dp.toPx()
                        val y = middle - rise * (middle - edge)
                        val rail = Color.White.copy(alpha = 0.16f)
                        drawLine(rail, Offset(x, edge), Offset(x, size.height - edge), 5.dp.toPx(), StrokeCap.Round)
                        // The line everything is measured from: above it louder, below it quieter.
                        drawLine(rail, Offset(0f, middle), Offset(size.width, middle), 1.dp.toPx())
                        drawLine(lit, Offset(x, middle), Offset(x, y), 5.dp.toPx(), StrokeCap.Round)
                        drawCircle(if (focused) Color.White else lit, (if (focused) 10 else 7).dp.toPx(), Offset(x, y))
                    },
                )
                Text(if (hz < 1000) "$hz" else "${hz / 1000}k", style = Type.meta.copy(color = Color.White.copy(alpha = 0.6f)), maxLines = 1)
            }
        }
    }
}
