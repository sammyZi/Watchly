package com.torrentviewer.tv

import com.torrentviewer.core.*
import coil3.request.*
import coil3.*
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.runtime.mutableStateOf
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch

/** The engine and the session outlive the activity — a TV recreates it on HDMI and mode changes. */
object Services {
    lateinit var engine: TorrentStream
        private set
    lateinit var watch: Watch
        private set

    fun init(context: Context) {
        if (::engine.isInitialized) return
        Kv.init(context)
        SettingsStore.load()
        Profiles.load()
        com.torrentviewer.core.Simkl.clientId = BuildConfig.SIMKL_CLIENT_ID
        com.torrentviewer.core.Mdblist.clientId = BuildConfig.MDBLIST_CLIENT_ID
        // No client id: the TV is signed in to AniList from the phone, which has AniList's page.
        com.torrentviewer.core.AniList.dir = context.filesDir
        com.torrentviewer.core.Tmdb.key = BuildConfig.TMDB_KEY
        com.torrentviewer.core.Party.server = BuildConfig.PARTY_URL
        com.torrentviewer.core.ArtFadeMs = 0
        // Pictures are decoded two at a time, not four: a television has four slow cores, and a row
        // coming on screen took all of them just as the page needed one to move and one to draw.
        // Fetched with the app's own client, which gets round a network that blocks where they come from.
        coil3.SingletonImageLoader.setSafe {
            coil3.ImageLoader.Builder(it).bitmapFactoryMaxParallelism(2)
                .components { add(coil3.network.okhttp.OkHttpNetworkFetcherFactory(callFactory = { com.torrentviewer.core.Net.client })) }
                .build()
        }
        engine = TorrentStream(context.applicationContext)
        // A film stopped part-way keeps its header, index and resume spot, so Continue Watching opens it at once
        // (16-20s from the swarm on this TV before), as on the phone.
        engine.keepStarts = true
        // Less than the phone's 1GB: a television's own storage is small, and shared with every other app on it.
        engine.keepStartsCap = 400L * 1024 * 1024
        com.torrentviewer.core.Party.log = { engine.note("party: $it") }
        watch = Watch(engine)
        // A leader's Reopen puts its film back on, unless something is playing already.
        com.torrentviewer.core.Party.reopen = { m -> if (watch.phase == com.torrentviewer.core.Phase.IDLE) watch.openParty(m) }
    }
}

class MainActivity : ComponentActivity() {
    /** A magnet or .torrent handed to us by another app. */
    private val incoming = mutableStateOf<Uri?>(null)

    // The language picked in Settings, words and layout direction both; the TV's own when none is.
    override fun attachBaseContext(newBase: android.content.Context) {
        com.torrentviewer.core.I18n.ensure(newBase)
        super.attachBaseContext(com.torrentviewer.core.I18n.wrap(newBase))
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        Services.init(applicationContext)
        // Only a link just opened: the activity remade, or the app picked from the recent apps, hands over its
        // first one again, and that film started once more.
        incoming.value = intent?.takeIf { savedInstanceState == null && it.flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY == 0 }?.data
        setContent {
            androidx.compose.foundation.layout.Box {
                App(Services.watch, incoming)
                com.torrentviewer.core.Splash(skip = incoming.value != null)
                RemoteCode()
            }
        }
        // Compose paints an opaque page over all of it; the window's own fill was wasted work.
        window.setBackgroundDrawable(null)
        preferHighRefreshRate()
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        incoming.value = intent.data
    }

    // A phone is its remote only while this is on screen: its presses go to this app's own windows.
    override fun onStart() {
        super.onStart()
        RemoteHost.start(this)
    }

    override fun onStop() {
        RemoteHost.stop()
        super.onStop()
    }

    override fun onResume() {
        super.onResume()
        preferHighRefreshRate()
        com.torrentviewer.core.refreshWatched()
    }

    override fun onDestroy() {
        if (isFinishing) {
            // Out of the film too: the process can live on, and the app opened again was on a player with nothing behind it.
            Services.watch.exit()
            AppScope.launch(Dispatchers.IO) { Services.engine.shutdown() }
        }
        super.onDestroy()
    }
}
