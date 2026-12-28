package com.torrentviewer.core

import android.media.audiofx.AudioEffect
import android.media.audiofx.DynamicsProcessing
import android.os.Build
import androidx.annotation.RequiresApi

/** The middle of each band in Hz, an octave apart, as ten-band equalizers have them. */
val EQ_BANDS = listOf(31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000)

/** The most a band is raised or lowered, in dB. */
const val EQ_MOST = 12

/** A ready-made sound; [gains] in dB, one for each of [EQ_BANDS]. */
enum class EqPreset(val label: String, val about: String, val gains: List<Int>) {
    /** Up where speech is made out (1 to 4 kHz), down where it turns muddy. */
    VOICES("Clear voices", "Speech comes forward, rumble goes back.", listOf(-4, -3, -2, -2, 0, 3, 4, 3, 1, 0)),
    BASS("Bass boost", "Deeper and fuller. Best on headphones.", listOf(6, 6, 4, 1, 0, 0, 0, 0, 0, 0)),
    CINEMA("Cinema", "Deep bass and bright detail, for big films.", listOf(4, 3, 1, -1, -1, 0, 2, 2, 3, 2)),
    SOFT("Less harsh", "Takes the edge off sharp, piercing sound.", listOf(0, 0, 0, 0, 0, -1, -2, -4, -4, -3)),
    LATE("Late night", "Less bass through the walls, voices still clear.", listOf(-8, -7, -4, -1, 1, 2, 3, 2, 0, -2)),
    // Its ten written out, not EQ_BANDS.size: SOUNDS below needs these first, and each waiting on the other is a crash.
    OWN("Your own", "Set each band yourself.", listOf(0, 0, 0, 0, 0, 0, 0, 0, 0, 0)),
}

/** The sounds to pick from, Off first. */
val SOUNDS = listOf<EqPreset?>(null) + EqPreset.entries
val Settings.sound: EqPreset? get() = eqPreset.takeIf { equalizer }
fun Settings.withSound(sound: EqPreset?) = copy(equalizer = sound != null, eqPreset = sound ?: eqPreset)

/** What the player is to be tuned to; null with the equalizer off. */
val Settings.eqGains: List<Int>? get() = if (!equalizer) null else if (eqPreset == EqPreset.OWN) eqOwn else eqPreset.gains

/** Ten gains from what was saved, whatever that was. */
internal fun eqGainsFrom(saved: String): List<Int> =
    saved.split(",").mapNotNull { it.trim().toIntOrNull()?.coerceIn(-EQ_MOST, EQ_MOST) }.takeIf { it.size == EQ_BANDS.size } ?: EqPreset.OWN.gains

/** Where each band ends: halfway to the next by ear. The last runs to the end of hearing. */
internal val EQ_EDGES: List<Float> = EQ_BANDS.zipWithNext { a, b -> kotlin.math.sqrt(a.toFloat() * b) } + 20_000f

/**
 * How far everything is turned down first, so a raised band has room. Half the largest rise: the limiter holds the few
 * peaks that need the rest, and the full amount made Bass boost sound quieter, not deeper. A knob to turn by ear.
 */
internal fun eqRoom(gains: List<Int>): Float = -maxOf(0, gains.max()) / 2f

/** Whether this phone or TV has the effect at all: Android 9, and a maker that left it in. */
val equalizerWorks: Boolean by lazy {
    Build.VERSION.SDK_INT >= 28 && runCatching { AudioEffect.queryEffects().any { it.type == AudioEffect.EFFECT_TYPE_DYNAMICS_PROCESSING } }.getOrDefault(false)
}

/** Android's own sound processor on one player's sound: the ten bands, then a limiter so a raised one can't distort. */
@RequiresApi(28)
internal class Equalizer(session: Int, gains: List<Int>) {
    private val effect = DynamicsProcessing(
        0, session,
        DynamicsProcessing.Config.Builder(DynamicsProcessing.VARIANT_FAVOR_FREQUENCY_RESOLUTION, 2, true, EQ_BANDS.size, false, 0, false, 0, true)
            .setInputGainAllChannelsTo(eqRoom(gains))
            .setPreEqAllChannelsTo(DynamicsProcessing.Eq(true, true, EQ_BANDS.size).apply { gains.indices.forEach { setBand(it, band(it, gains)) } })
            .setLimiterAllChannelsTo(DynamicsProcessing.Limiter(true, true, 0, 1f, 60f, 10f, -1f, 0f))
            .build(),
    ).apply { enabled = true }

    private fun band(i: Int, gains: List<Int>) = DynamicsProcessing.EqBand(true, EQ_EDGES[i], gains[i].toFloat())

    fun tune(gains: List<Int>) {
        effect.setInputGainAllChannelsTo(eqRoom(gains))
        gains.indices.forEach { effect.setPreEqBandAllChannelsTo(it, band(it, gains)) }
    }

    fun release() = effect.release()
}
