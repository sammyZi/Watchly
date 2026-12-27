package com.torrentviewer.core

import android.content.Context
import android.content.Intent
import android.net.Uri
import androidx.core.content.FileProvider
import java.io.File

// Playing in another app on the same device: VLC, MX Player, anything that opens video.

/** Every app here that plays videos, by package and name; Watchly itself left out. */
fun videoApps(context: Context): List<Pair<String, String>> =
    context.packageManager.queryIntentActivities(Intent(Intent.ACTION_VIEW).setDataAndType(Uri.parse("http://127.0.0.1/film.mkv"), "video/*"), 0)
        .filter { it.activityInfo.packageName != context.packageName }
        .map { it.activityInfo.packageName to it.loadLabel(context.packageManager).toString() }
        .distinctBy { it.first }.sortedBy { it.second.lowercase() }

/** The name of the app [pkg]; the package itself once it's gone. */
fun appName(context: Context, pkg: String): String =
    runCatching { context.packageManager.run { getApplicationLabel(getApplicationInfo(pkg, 0)).toString() } }.getOrDefault(pkg)

/** Where another player got to and the film's length, in ms, from what it answers with: VLC's names, else MX Player's, which others copy. */
fun playedElsewhere(data: Intent?): Pair<Long, Long>? {
    val extras = data?.extras ?: return null
    @Suppress("DEPRECATION")
    fun number(vararg names: String) = names.firstNotNullOfOrNull { (extras.get(it) as? Number)?.toLong()?.takeIf { n -> n > 0 } }
    val of = number("extra_duration", "duration") ?: 0L
    // MX Player gives no spot for a film seen to its end, only that it was.
    val at = number("extra_position", "position") ?: of.takeIf { it > 0 && extras.getString("end_by") == "playback_completion" } ?: return null
    return at to of
}

/**
 * What is playing, for another app. A stream is an http address any app on the device can fetch; a downloaded file
 * goes as content:// with a read grant, as Android refuses file:// across apps: null when it can't be. Position in
 * VLC's convention.
 */
fun playIntent(context: Context, url: String, name: String, atSeconds: Double): Intent? {
    val local = url.startsWith("file://") || url.startsWith("/")
    val data = if (local) {
        val file = File(Uri.parse(url).path ?: url.removePrefix("file://"))
        runCatching { FileProvider.getUriForFile(context, "${context.packageName}.files", file) }.getOrNull() ?: return null
    } else {
        Uri.parse(url)
    }
    return Intent(Intent.ACTION_VIEW).apply {
        // Any video, not the file's exact type: as video/x-matroska only players naming that type were offered,
        // and most name a few or none. A wildcard matches every player that takes any kind of video.
        setDataAndType(data, "video/*")
        putExtra("title", name)
        // MX Player says where it stopped only when asked to.
        putExtra("return_result", true)
        if (atSeconds > 0) {
            putExtra("position", (atSeconds * 1000).toLong())
            putExtra("from_start", false)
        }
        if (local) {
            addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
            // The chooser is a second intent; the grant travels with the clip.
            clipData = android.content.ClipData.newRawUri(name, data)
        }
    }
}
