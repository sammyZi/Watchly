package com.torrentviewer.mobile

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.view.ContextThemeWrapper
import androidx.core.content.FileProvider
import androidx.mediarouter.app.MediaRouteButton
import com.google.android.gms.cast.CastMediaControlIntent
import com.google.android.gms.cast.MediaInfo
import com.google.android.gms.cast.MediaLoadRequestData
import com.google.android.gms.cast.MediaMetadata
import com.google.android.gms.cast.framework.CastButtonFactory
import com.google.android.gms.cast.framework.CastContext
import com.google.android.gms.cast.framework.CastOptions
import com.google.android.gms.cast.framework.OptionsProvider
import com.google.android.gms.cast.framework.SessionProvider
import com.google.android.gms.common.images.WebImage
import java.io.File

/** The default media receiver: plays a URL, no receiver app of our own. */
class CastOptionsProvider : OptionsProvider {
    override fun getCastOptions(context: Context): CastOptions =
        CastOptions.Builder().setReceiverApplicationId(CastMediaControlIntent.DEFAULT_MEDIA_RECEIVER_APPLICATION_ID).build()

    override fun getAdditionalSessionProviders(context: Context): List<SessionProvider>? = null
}

/** Null without Play services — no Cast on this phone, and nothing to show for it. */
fun castContext(context: Context): CastContext? = runCatching {
    @Suppress("DEPRECATION")
    CastContext.getSharedInstance(context)
}.getOrNull()

/**
 * The Cast button. MediaRouter's device chooser is an AppCompat dialog, and this app's
 * theme is plain Material — so the button gets an AppCompat context of its own.
 */
fun castButton(context: Context): MediaRouteButton =
    MediaRouteButton(ContextThemeWrapper(context, androidx.appcompat.R.style.Theme_AppCompat_NoActionBar)).also {
        runCatching { CastButtonFactory.setUpMediaRouteButton(context.applicationContext, it) }
    }

private fun mimeOf(name: String) = when (name.substringAfterLast('.', "").lowercase()) {
    "mkv" -> "video/x-matroska"
    "webm" -> "video/webm"
    "avi" -> "video/x-msvideo"
    else -> "video/mp4"
}

fun castRequest(url: String, name: String, title: String, art: String?, atSeconds: Double): MediaLoadRequestData {
    val meta = MediaMetadata(MediaMetadata.MEDIA_TYPE_MOVIE).apply {
        putString(MediaMetadata.KEY_TITLE, title)
        art?.let { addImage(WebImage(Uri.parse(it))) }
    }
    val info = MediaInfo.Builder(url).setStreamType(MediaInfo.STREAM_TYPE_BUFFERED).setContentType(mimeOf(name)).setMetadata(meta).build()
    return MediaLoadRequestData.Builder().setMediaInfo(info).setCurrentTime((atSeconds * 1000).toLong()).setAutoplay(true).build()
}

/** Every app on the phone that plays videos, by package and name; Watchly itself left out. */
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
 * What is playing, for another app — VLC, MX Player, anything that opens video. A stream
 * is an http address any app on the phone can fetch; a downloaded file goes as content://
 * with a read grant, as Android refuses file:// across apps: null when it can't be. Position in VLC's convention.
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

/** Asks which app is to play it, and hands it over. */
fun openExternally(context: Context, url: String, name: String, atSeconds: Double): Boolean {
    val view = playIntent(context, url, name, atSeconds) ?: return false
    val local = view.data?.scheme == "content"
    val chooser = Intent.createChooser(view, "Play with").apply {
        addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        if (local) addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        // Not back into Watchly, which takes video links too.
        putExtra(Intent.EXTRA_EXCLUDE_COMPONENTS, arrayOf(android.content.ComponentName(context, WatchlyActivity::class.java)))
    }
    return runCatching { context.startActivity(chooser) }.isSuccess
}
