package com.torrentviewer.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class EqualizerTest {
    @Test fun everyReadyMadeSoundFitsTheBands() = EqPreset.entries.forEach { p ->
        assertEquals("${p.label} bands", EQ_BANDS.size, p.gains.size)
        assertTrue("${p.label} within reach", p.gains.all { it in -EQ_MOST..EQ_MOST })
    }

    @Test fun eachBandEndsBetweenItsMiddleAndTheNext() {
        assertEquals(EQ_BANDS.size, EQ_EDGES.size)
        EQ_BANDS.forEachIndexed { i, hz ->
            assertTrue("$hz Hz", EQ_EDGES[i] > hz)
            EQ_BANDS.getOrNull(i + 1)?.let { assertTrue("$hz Hz", EQ_EDGES[i] < it) }
        }
    }

    @Test fun onlyARiseNeedsRoom() {
        assertEquals(-3f, eqRoom(EqPreset.BASS.gains), 0f)
        assertEquals(0f, eqRoom(EqPreset.SOFT.gains), 0f)
        assertEquals(0f, eqRoom(EqPreset.OWN.gains), 0f)
    }

    @Test fun whatWasSavedIsReadOrLeftFlat() {
        assertEquals(listOf(1, -2, 0, 0, 0, 0, 0, 0, 0, 12), eqGainsFrom("1,-2,0,0,0,0,0,0,0,99"))
        assertEquals(EqPreset.OWN.gains, eqGainsFrom(""))
        assertEquals(EqPreset.OWN.gains, eqGainsFrom("1,2,3"))
    }

    @Test fun offIsLeftAlone() {
        val own = List(EQ_BANDS.size) { 5 }
        assertNull(Settings(eqPreset = EqPreset.BASS).eqGains)
        assertEquals(EqPreset.BASS.gains, Settings(equalizer = true, eqPreset = EqPreset.BASS, eqOwn = own).eqGains)
        assertEquals(own, Settings(equalizer = true, eqPreset = EqPreset.OWN, eqOwn = own).eqGains)
    }
}
