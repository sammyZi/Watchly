package com.torrentviewer.tv

import androidx.activity.compose.BackHandler
import androidx.annotation.DrawableRes
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.composables.icons.lucide.R as L
import com.torrentviewer.core.Ink
import com.torrentviewer.core.Kv
import com.torrentviewer.core.Lc
import com.torrentviewer.core.Type

private class Feature(@DrawableRes val icon: Int, val title: String, val text: String)

/** What each version brings, as the phone's WhatsNew.kt. A version with nothing here shows nothing: add its notes when it ships. */
private val NOTES = mapOf(
    "2.6.0" to listOf(
        Feature(L.drawable.lucide_ic_smartphone, "Your phone is a remote", "Steer this TV from Watchly 2.6.0 on your phone, typing included."),
        Feature(L.drawable.lucide_ic_server, "Your own media server", "Sign in to Jellyfin, Emby or Plex in Settings and play what's on it."),
        Feature(L.drawable.lucide_ic_search, "Search to look around in", "Popular titles, networks, studios and genres, and search by voice."),
        Feature(L.drawable.lucide_ic_sliders_horizontal, "Your kind of sources", "Leave out qualities or files too big for you, in Settings → Streaming."),
        Feature(L.drawable.lucide_ic_skip_forward, "The next episode matches", "It plays in the same quality and language as the one before."),
    ),
    "2.5.1" to listOf(
        Feature(L.drawable.lucide_ic_play, "Steadier playback", "Fewer freezes and sudden stops, live channels open, and each episode remembers where you left it."),
        Feature(L.drawable.lucide_ic_search, "Search stays put", "Back from a title returns to your search, on the same title."),
        Feature(L.drawable.lucide_ic_captions, "Subtitles", "Older subtitle files show every letter, and moving the timing no longer turns them off."),
        Feature(L.drawable.lucide_ic_link, "Accounts in step", "Changing addons keeps the others on your Stremio account, and changes made offline are sent later."),
        Feature(L.drawable.lucide_ic_lock, "Safer profiles", "Deleting a profile asks first, and a locked one needs its PIN to be changed."),
    ),
)

/** The version last shown here (or recorded on a fresh install, which has the tour instead). */
private const val SEEN = "tv:whats-new"

val hasWhatsNew get() = BuildConfig.VERSION_NAME in NOTES

/** This version's notes are to be shown: after an update, once. A fresh install ([existing] false) only records the version. */
fun whatsNewDue(existing: Boolean): Boolean {
    if (existing && hasWhatsNew) return Kv.global(SEEN) != BuildConfig.VERSION_NAME
    whatsNewSeen()
    return false
}

fun whatsNewSeen() = Kv.setGlobal(SEEN, BuildConfig.VERSION_NAME)

/** Settings' "What's new": the notes again. */
var whatsNewAgain by mutableStateOf(false)

@Composable
fun WhatsNew(onDone: () -> Unit) {
    BackHandler(onBack = onDone)
    val first = remember { FocusRequester() }
    Box(Modifier.fillMaxSize().background(Ink.bg), contentAlignment = Alignment.CenterStart) {
        Column(Modifier.padding(horizontal = Safe.x + 24.dp, vertical = Safe.y).widthIn(max = 760.dp), verticalArrangement = Arrangement.spacedBy(16.dp)) {
            Text("What's new", style = Type.display)
            Text("New in version ${BuildConfig.VERSION_NAME}", style = Type.body.copy(color = Ink.accent, fontWeight = FontWeight.SemiBold))
            NOTES[BuildConfig.VERSION_NAME].orEmpty().forEach { f ->
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Lc(f.icon, tint = Ink.accent, size = 26.dp)
                    Column(Modifier.padding(start = 18.dp)) {
                        Text(f.title, style = Type.title.copy(fontWeight = FontWeight.Bold))
                        Text(f.text, style = Type.body.copy(color = Ink.muted))
                    }
                }
            }
            TvButton("Continue", onDone, icon = L.drawable.lucide_ic_arrow_right, primary = true, requester = first)
            first.claim()
        }
    }
}
