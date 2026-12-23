package com.torrentviewer.core

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class DailyCountTest {
    private fun flags(last: String?, today: String) = JSONObject(DailyCount.body("tv", "2.6.0", last, today)!!).let { it.getBoolean("month") to it.getBoolean("first") }

    @Test fun oncePerDayAndEachMonthOnce() {
        assertNull(DailyCount.body("tv", "2.6.0", "2026-12-24", "2026-12-24"))
        assertEquals(false to false, flags("2026-12-24", "2026-12-25"))
        assertEquals(true to false, flags("2026-12-31", "2027-01-01"))
        assertEquals(true to false, flags("2025-12-24", "2026-12-24"))
        assertEquals("a new device", true to true, flags(null, "2026-12-24"))
        assertEquals("here before there was a count", true to false, flags("", "2026-12-24"))
    }

    /** What the privacy policy says is sent, and no more. */
    @Test fun nothingElseIsSent() {
        assertEquals(setOf("app", "v", "month", "first"), JSONObject(DailyCount.body("phone", "2.6.0", null, "2026-12-24")!!).keys().asSequence().toSet())
    }
}
