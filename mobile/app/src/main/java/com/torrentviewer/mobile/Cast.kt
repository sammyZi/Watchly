package com.torrentviewer.mobile

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.view.ContextThemeWrapper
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
import com.torrentviewer.core.playIntent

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
