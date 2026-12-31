package com.torrentviewer.core

import org.junit.Assert.assertEquals
import org.junit.Test

class PinTest {
    /** Guest, a new profile and changing the kids one were ways out of a kids profile with no PIN asked. */
    @Test fun aGrownUpsPinGuardsTheWayOutOfAKidsProfile() {
        val kid = Profile("k", "Kid", "#fff", kids = true)
        val mum = Profile("m", "Mum", "#fff", pin = "1234")
        assertEquals(mum, Profiles.guard(listOf(kid, Profile("d", "Dad", "#fff"), mum)))
        assertEquals(null, Profiles.guard(listOf(mum)))
        assertEquals(null, Profiles.guard(listOf(kid.copy(pin = "1111"), mum.copy(pin = null))))
    }

    @Test fun wrongPinsWaitLongerEachTime() {
        assertEquals(listOf(0L, 0L, 0L, 0L, 30L, 60L, 120L, 240L, 480L, 900L, 900L), (1..11).map { pinWait(it) / 1000 })
        assertEquals(900_000L, pinWait(1000))
    }

    @Test fun theWaitRunsOutAndNeverGrows() {
        assertEquals(20_000L, pinWaitLeft(5, until = 100_000, now = 80_000))
        assertEquals(0L, pinWaitLeft(5, until = 100_000, now = 100_001))
        assertEquals(0L, pinWaitLeft(0, until = 100_000, now = 80_000))
        // The phone's clock set back a day: the wait starts over, and is no longer for it.
        assertEquals(30_000L, pinWaitLeft(5, until = 86_400_000, now = 0))
    }
}
