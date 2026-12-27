package com.torrentviewer.mobile

import androidx.activity.compose.BackHandler
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.gestures.detectVerticalDragGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.input.pointer.PointerInputScope
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.semantics.ProgressBarRangeInfo
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.progressBarRangeInfo
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.setProgress
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.composables.icons.lucide.R as L
import com.torrentviewer.core.EQ_BANDS
import com.torrentviewer.core.EQ_MOST
import com.torrentviewer.core.EqPreset
import com.torrentviewer.core.Ink
import com.torrentviewer.core.Settings
import com.torrentviewer.core.Type
import com.torrentviewer.core.equalizerWorks
import kotlin.math.roundToInt

/** The sounds to pick from, Off first. */
private val SOUNDS = listOf<EqPreset?>(null) + EqPreset.entries
private val Settings.sound: EqPreset? get() = eqPreset.takeIf { equalizer }
private fun Settings.with(sound: EqPreset?) = copy(equalizer = sound != null, eqPreset = sound ?: eqPreset)

/** Settings, Experimental: the equalizer, off until asked for. */
@Composable
internal fun ExperimentalPage(settings: Settings, set: (Settings) -> Unit) {
    Column(Modifier.padding(bottom = 22.dp).fillMaxWidth().clip(RoundedCornerShape(14.dp)).background(Ink.surface).padding(16.dp)) {
        if (!equalizerWorks) {
            Text("This phone can't run the equalizer.", style = Type.meta)
            return@Column
        }
        Text("Equalizer", style = Type.title.copy(fontWeight = FontWeight.Bold))
        Text(
            "Changes how films sound on this phone and its headphones, but not on a TV you cast to. Switch between sounds while a film plays, beside its audio tracks.",
            Modifier.padding(top = 4.dp, bottom = 14.dp), style = Type.meta.copy(color = Ink.faint),
        )
        FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            SOUNDS.forEach { s -> Chip(s?.label ?: "Off", settings.sound == s, onClick = { set(settings.with(s)) }) }
        }
        EqBars(settings, Modifier.padding(top = 18.dp).fillMaxWidth().height(220.dp), Ink.text, set)
        EqFoot(settings, Ink.faint, set)
    }
}

/** Over a film: the sounds on one side, their bars on the other, laid out as the audio and subtitles are. */
@Composable
internal fun EqualizerPanel(settings: Settings, set: (Settings) -> Unit, onDismiss: () -> Unit) {
    BackHandler(onBack = onDismiss)
    Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.9f)).pointerInput(Unit) { awaitEachGesture { awaitFirstDown().consume() } }) {
        Row(Modifier.fillMaxSize().windowInsetsPadding(WindowInsets.safeDrawing).padding(start = 32.dp, end = 64.dp, top = 24.dp, bottom = 12.dp), horizontalArrangement = Arrangement.spacedBy(32.dp)) {
            Column(Modifier.weight(1f)) {
                Text("Equalizer", Modifier.padding(start = 14.dp, bottom = 10.dp), style = Type.display.copy(fontSize = 20.sp))
                Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                    SOUNDS.forEach { s -> TrackRow(s?.label ?: "Off", settings.sound == s) { set(settings.with(s)) } }
                }
            }
            Column(Modifier.weight(1.7f)) {
                EqBars(settings, Modifier.weight(1f).fillMaxWidth(), Color.White, set)
                EqFoot(settings, Color.White.copy(alpha = 0.6f), set)
            }
        }
        RoundIcon(L.drawable.lucide_ic_x, onDismiss, Modifier.align(Alignment.TopEnd).windowInsetsPadding(WindowInsets.safeDrawing).padding(12.dp))
    }
}

/** What the sound picked does, and a way back to flat for one's own. Its height is kept, so the bars don't jump. */
@Composable
private fun EqFoot(settings: Settings, ink: Color, set: (Settings) -> Unit) {
    Row(Modifier.padding(top = 8.dp).fillMaxWidth().height(40.dp), verticalAlignment = Alignment.CenterVertically) {
        Text(settings.sound?.about.orEmpty(), Modifier.weight(1f), style = Type.meta.copy(color = ink), maxLines = 2)
        if (settings.sound == EqPreset.OWN && settings.eqOwn.any { it != 0 }) Chip("Reset", false, onClick = { set(settings.copy(eqOwn = EqPreset.OWN.gains)) }, compact = true)
    }
}

/** Room above and below a bar's reach, for its knob. */
private val KNOB: Dp = 8.dp

/** Ten bars, low sounds to high, up louder and down quieter. Moving one makes the sound shown your own, from where it was. */
@Composable
private fun EqBars(settings: Settings, modifier: Modifier, ink: Color, set: (Settings) -> Unit) {
    val gains = if (settings.eqPreset == EqPreset.OWN) settings.eqOwn else settings.eqPreset.gains
    val now by rememberUpdatedState(gains)
    val change by rememberUpdatedState { next: List<Int> -> set(settings.copy(equalizer = true, eqPreset = EqPreset.OWN, eqOwn = next)) }
    fun move(i: Int, to: Int) {
        val v = to.coerceIn(-EQ_MOST, EQ_MOST)
        if (v != now[i]) change(now.toMutableList().apply { this[i] = v })
    }
    val lit = if (settings.equalizer) Ink.accent else ink.copy(alpha = 0.3f)
    Row(modifier) {
        EQ_BANDS.forEachIndexed { i, hz ->
            val rise by animateFloatAsState(gains[i].toFloat() / EQ_MOST, label = "band")
            Column(Modifier.weight(1f), horizontalAlignment = Alignment.CenterHorizontally) {
                Text(if (gains[i] == 0) "0" else "%+d".format(gains[i]), style = Type.meta.copy(fontSize = 11.sp, color = if (settings.equalizer) ink else ink.copy(alpha = 0.4f)), maxLines = 1)
                Box(
                    Modifier.weight(1f).fillMaxWidth()
                        .semantics {
                            contentDescription = if (hz < 1000) "$hz Hz" else "${hz / 1000} kHz"
                            progressBarRangeInfo = ProgressBarRangeInfo(gains[i].toFloat(), -EQ_MOST.toFloat()..EQ_MOST.toFloat(), EQ_MOST * 2 - 1)
                            setProgress { move(i, it.roundToInt()); true }
                        }
                        .pointerInput(i) { detectTapGestures { move(i, gainAt(it.y)) } }
                        .pointerInput(i) {
                            detectVerticalDragGestures { touch, _ ->
                                touch.consume()
                                move(i, gainAt(touch.position.y))
                            }
                        }
                        .drawBehind {
                            val x = size.width / 2
                            val middle = size.height / 2
                            val y = middle - rise * (middle - KNOB.toPx())
                            drawLine(ink.copy(alpha = 0.14f), Offset(x, KNOB.toPx()), Offset(x, size.height - KNOB.toPx()), 4.dp.toPx(), StrokeCap.Round)
                            // The line everything is measured from: above it louder, below it quieter.
                            drawLine(ink.copy(alpha = 0.14f), Offset(0f, middle), Offset(size.width, middle), 1.dp.toPx())
                            drawLine(lit, Offset(x, middle), Offset(x, y), 4.dp.toPx(), StrokeCap.Round)
                            drawCircle(lit, 7.dp.toPx(), Offset(x, y))
                        },
                )
                Text(if (hz < 1000) "$hz" else "${hz / 1000}k", style = Type.meta.copy(fontSize = 11.sp, color = ink.copy(alpha = 0.6f)), maxLines = 1)
            }
        }
    }
}

/** The gain a finger [y] down a bar means. */
private fun PointerInputScope.gainAt(y: Float): Int {
    val middle = size.height / 2f
    return ((middle - y) / (middle - KNOB.toPx()) * EQ_MOST).roundToInt()
}
