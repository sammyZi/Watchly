package com.torrentviewer.core

import kotlinx.coroutines.launch
import org.json.JSONObject
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.TimeZone

/**
 * How many devices use Watchly, and from which countries: once a day the app says its name and version
 * to the project's own server (party/count.js), which adds one to a total. No id goes with it, and
 * nothing about what is watched. Off in Settings → Privacy policy.
 */
object DailyCount {
    /** The day last counted, as 2026-12-24. Blank: used before there was a count, so not a new device. */
    private const val LAST = "count-last"
    private const val OFF = "count-off"

    private var sending = false

    var on: Boolean
        get() = Kv.global(OFF) == null
        set(value) = Kv.setGlobal(OFF, if (value) null else "1")

    /** This device had Watchly before it first counted: called when changed terms are accepted. */
    fun notNew() {
        if (Kv.global(LAST) == null) Kv.setGlobal(LAST, "")
    }

    /** Each time the app comes to the front, after the terms: a TV can stay on one run for weeks. */
    fun send(app: String, version: String, debug: Boolean) {
        if (debug || !on || !Party.available || sending) return
        val today = SimpleDateFormat("yyyy-MM-dd", Locale.US).apply { timeZone = TimeZone.getTimeZone("UTC") }.format(Date())
        val body = body(app, version, Kv.global(LAST), today) ?: return
        sending = true
        AppScope.launch {
            // Not counted (offline, server down): the next time the app is opened tries again.
            runCatching { Net.postJson("${Party.server.trimEnd('/')}/ping", body, quiet = true) }.onSuccess { Kv.setGlobal(LAST, today) }
            sending = false
        }
    }

    /** Null when [today] is already counted. */
    internal fun body(app: String, version: String, last: String?, today: String): String? {
        if (last == today) return null
        return JSONObject().put("app", app).put("v", version)
            .put("month", last?.take(7) != today.take(7)).put("first", last == null).toString()
    }
}
