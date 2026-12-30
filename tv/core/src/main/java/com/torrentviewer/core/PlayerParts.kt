package com.torrentviewer.core

import android.media.AudioDeviceInfo
import android.media.AudioManager
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.IntrinsicSize
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import kotlinx.coroutines.delay

// What the phone's player and the TV's both show or go by.

/** A seek's colour by which way it goes: green on, red back. */
fun seekTint(by: Double) = if (by < 0) Color(0xFFFF4D4D) else Color(0xFF22C55E)

/** Its stretch of the bar. Apart from each other, and from the played part's red, to colour-blind eyes too. */
private val Span.tint
    get() = when (this) {
        Span.RECAP -> Color(0xFF22B8CF)
        Span.INTRO -> Color(0xFFFFC93C)
        Span.CREDITS -> Color(0xFFA970FF)
    }

/** The recap, intro and credits on the player's bar, [thick] from [top]: over the played part too, so each stays where it is once passed. */
fun DrawScope.drawSkips(skips: List<Intro>, duration: Double, top: Float, thick: Float) {
    if (duration > 0) skips.forEach { s ->
        // Credits in the first half are a mistake in the data, as in skipAt.
        if (s.start >= duration || (s.span == Span.CREDITS && s.start < duration / 2)) return@forEach
        val from = (size.width * s.start / duration).toFloat()
        val to = (size.width * minOf(s.end, duration) / duration).toFloat()
        // A few seconds of a long film is still a dot, not a hair.
        drawRoundRect(s.span.tint, Offset(minOf(from, size.width - thick), top), Size(maxOf(to - from, thick), thick), CornerRadius(thick / 2))
    }
}

/** Episodes in a row with nobody touching the player, the one ending included, before it asks whether anyone is there. */
const val STILL_AFTER = 3

/** The sound's step against the picture, and how far it goes either way. */
const val AUDIO_STEP = 50L
const val AUDIO_MOST = 5_000L

/** Where the sound comes out, null for the device's own speaker: a delay set for one pair of headphones is not the speaker's. */
fun soundOut(audio: AudioManager): String? {
    val apart = setOf(
        AudioDeviceInfo.TYPE_BLUETOOTH_A2DP, AudioDeviceInfo.TYPE_WIRED_HEADSET, AudioDeviceInfo.TYPE_WIRED_HEADPHONES,
        AudioDeviceInfo.TYPE_USB_HEADSET, AudioDeviceInfo.TYPE_USB_DEVICE, AudioDeviceInfo.TYPE_HDMI, AudioDeviceInfo.TYPE_HDMI_ARC,
        AudioDeviceInfo.TYPE_HEARING_AID, 26 /* TYPE_BLE_HEADSET */, 27 /* TYPE_BLE_SPEAKER */, 29, /* TYPE_HDMI_EARC */
    )
    return audio.getDevices(AudioManager.GET_DEVICES_OUTPUTS).firstOrNull { it.type in apart }?.productName?.toString()
}

/** How long what a film holds stays up as it starts, once all of it is there. */
private const val WARNINGS_MS = 5_000L

/** How many lines' turns one line takes to settle, so each is still coming in as the next ones start. */
private const val LINE_TURNS = 4f

/**
 * What the film holds: the bar glides down, and just behind it each line fades in as it slides down to its place, the
 * next one starting before it has settled; they leave the same way backwards. Gone at once when something else needs
 * the corner ([clear] false), and back after unless it had all been shown. [scale]: larger for across the room.
 */
@Composable
fun Warnings(certificate: String?, list: List<ContentWarning>, clear: Boolean, onDone: () -> Unit, modifier: Modifier = Modifier, scale: Float = 1f) {
    // Counted in lines' turns: a line starts at its own number.
    val shown = remember { Animatable(0f) }
    val all = list.size + (if (certificate != null) 1 else 0) + LINE_TURNS
    var read by remember { mutableStateOf(false) }
    LaunchedEffect(clear) {
        if (clear && !read) {
            shown.animateTo(all, tween((all * 170).toInt(), easing = LinearEasing))
            read = true
            delay(WARNINGS_MS)
            shown.animateTo(0f, tween((all * 100).toInt(), easing = LinearEasing))
        } else shown.animateTo(0f, tween(150))
        if (read) onDone()
    }
    /** How far along a part is that starts at [from] and takes [turns]. */
    fun part(from: Float, turns: Float) = FastOutSlowInEasing.transform(((shown.value - from) / turns).coerceIn(0f, 1f))
    fun line(i: Int) = Modifier.graphicsLayer {
        val p = part(i + 0.5f, LINE_TURNS - 0.5f)
        alpha = p
        translationY = (p - 1f) * 12.dp.toPx() * scale
    }
    val small = Type.meta.copy(fontSize = 11.sp * scale, lineHeight = 17.sp * scale, color = Color.White.copy(alpha = 0.6f))
    val strong = SpanStyle(color = Color.White.copy(alpha = 0.9f), fontWeight = FontWeight.SemiBold)
    Row(modifier.height(IntrinsicSize.Min)) {
        Box(
            Modifier.width(2.dp * scale).fillMaxHeight().graphicsLayer {
                scaleY = part(0f, all - 1f)
                alpha = part(0f, 2f)
                transformOrigin = TransformOrigin(0.5f, 0f)
            }.background(Ink.accent, CircleShape),
        )
        Column(Modifier.padding(start = 10.dp * scale)) {
            certificate?.let { Text(it, line(0), style = small.copy(fontSize = 12.sp * scale, color = Color.White, fontWeight = FontWeight.Bold)) }
            list.forEachIndexed { i, w ->
                Text(
                    buildAnnotatedString {
                        withStyle(strong) { append(tr(w.what)) }
                        append("  ·  " + tr(w.word))
                    },
                    line(if (certificate != null) i + 1 else i), style = small,
                )
            }
        }
    }
}
