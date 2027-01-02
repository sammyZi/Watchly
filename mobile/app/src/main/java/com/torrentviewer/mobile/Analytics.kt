package com.torrentviewer.mobile

import android.content.Context
import com.google.firebase.analytics.FirebaseAnalytics
import com.torrentviewer.core.Kv

/**
 * Google Analytics: when the app is used, on what phone and in which country, as the SDK counts it by itself.
 * No event of our own is sent, so nothing about what is watched. The manifest keeps it off until [apply] is
 * called, after the terms, and leaves the advertising ID out. Off in Settings → Privacy policy.
 */
object Analytics {
    private const val OFF = "analytics-off"

    val on: Boolean get() = Kv.global(OFF) == null

    fun set(context: Context, value: Boolean) {
        Kv.setGlobal(OFF, if (value) null else "1")
        apply(context)
        // Turned off: the ID it had goes too.
        if (!value && !BuildConfig.DEBUG) FirebaseAnalytics.getInstance(context).resetAnalyticsData()
    }

    fun apply(context: Context) {
        if (!BuildConfig.DEBUG) FirebaseAnalytics.getInstance(context).setAnalyticsCollectionEnabled(on)
    }
}
