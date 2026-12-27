package com.torrentviewer.mobile

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import com.torrentviewer.core.EQ_BANDS
import com.torrentviewer.core.EQ_MOST
import com.torrentviewer.core.EqPreset
import com.torrentviewer.core.Ink
import com.torrentviewer.core.Settings
import com.torrentviewer.core.Type
import com.torrentviewer.core.equalizerWorks
import kotlin.math.roundToInt

/** Settings, Experimental: the equalizer, off until asked for. The player has the same sounds to pick from as a film plays. */
@Composable
internal fun ExperimentalPage(settings: Settings, set: (Settings) -> Unit) {
    Column(Modifier.padding(bottom = 22.dp).fillMaxWidth().clip(RoundedCornerShape(14.dp)).background(Ink.surface)) {
        if (!equalizerWorks) {
            Text("This phone can't run the equalizer.", Modifier.padding(16.dp), style = Type.meta)
            return@Column
        }
        SwitchRow(
            "Equalizer",
            "Changes how films sound on this phone and its headphones, but not on a TV you cast to. Switch between sounds while a film plays, beside its audio tracks.",
            settings.equalizer,
        ) { set(settings.copy(equalizer = it)) }
        if (!settings.equalizer) return@Column
        EqPreset.entries.forEach { p ->
            Row(Modifier.fillMaxWidth().clickable { set(settings.copy(eqPreset = p)) }.padding(horizontal = 16.dp, vertical = 10.dp), verticalAlignment = Alignment.CenterVertically) {
                Radio(settings.eqPreset == p)
                Column(Modifier.padding(start = 14.dp)) {
                    Text(p.label, style = Type.body.copy(fontWeight = FontWeight.SemiBold))
                    Text(p.about, Modifier.padding(top = 2.dp), style = Type.meta.copy(color = Ink.faint))
                }
            }
        }
        if (settings.eqPreset == EqPreset.OWN) EqBands(settings.eqOwn, Modifier.padding(horizontal = 16.dp).padding(bottom = 12.dp)) { set(settings.copy(eqOwn = it)) }
    }
}

/** The ten bands to set by hand, low to high, and a way back to flat. */
@Composable
internal fun EqBands(gains: List<Int>, modifier: Modifier = Modifier, ink: Color = Ink.text, onChange: (List<Int>) -> Unit) {
    Column(modifier) {
        EQ_BANDS.forEachIndexed { i, hz ->
            val name = if (hz < 1000) "$hz Hz" else "${hz / 1000} kHz"
            Row(Modifier.height(40.dp), verticalAlignment = Alignment.CenterVertically) {
                Text(name, Modifier.width(54.dp), style = Type.meta.copy(color = ink))
                Slider(
                    gains[i].toFloat(),
                    { v -> v.roundToInt().let { if (it != gains[i]) onChange(gains.toMutableList().apply { this[i] = it }) } },
                    Modifier.weight(1f).semantics { contentDescription = name },
                    valueRange = -EQ_MOST.toFloat()..EQ_MOST.toFloat(),
                    colors = SliderDefaults.colors(thumbColor = Ink.accent, activeTrackColor = Ink.accent, inactiveTrackColor = ink.copy(alpha = 0.16f)),
                )
                Text(if (gains[i] == 0) "0 dB" else "%+d dB".format(gains[i]), Modifier.width(56.dp), style = Type.meta.copy(color = ink, textAlign = TextAlign.End), maxLines = 1)
            }
        }
        if (gains.any { it != 0 }) Chip("Reset", false, onClick = { onChange(EqPreset.OWN.gains) }, modifier = Modifier.padding(top = 6.dp))
    }
}
