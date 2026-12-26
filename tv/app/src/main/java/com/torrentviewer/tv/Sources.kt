package com.torrentviewer.tv

import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.composables.icons.lucide.R as L
import com.torrentviewer.core.Ink
import com.torrentviewer.core.MediaServers
import com.torrentviewer.core.PlexPin
import com.torrentviewer.core.Plugins
import com.torrentviewer.core.ServiceLogo
import com.torrentviewer.core.Type
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch

/* Settings → Media servers and Plugins: beside Addons, the other places streams come from. */

/** What went wrong, in words made for the viewer; anything else's own message may name a link with a key in it. */
private fun said(e: Throwable, otherwise: String) = (e as? IllegalArgumentException)?.message ?: otherwise

@Composable
private fun Note(text: String?) {
    text?.let { Text(it, Modifier.padding(top = 10.dp).widthIn(max = 760.dp), style = Type.meta.copy(color = Ink.muted)) }
}

@Composable
internal fun MediaServersPage() {
    val servers by MediaServers.list.collectAsState()
    var address by remember { mutableStateOf("") }
    var user by remember { mutableStateOf("") }
    var password by remember { mutableStateOf("") }
    var busy by remember { mutableStateOf(false) }
    var note by remember { mutableStateOf<String?>(null) }
    var pin by remember { mutableStateOf<PlexPin?>(null) }
    var plexNote by remember { mutableStateOf<String?>(null) }
    var plex by remember { mutableStateOf<Job?>(null) }
    val scope = rememberCoroutineScope()
    // Back while the QR is up closes it right here, rather than leaving the page.
    androidx.activity.compose.BackHandler(plex != null) { plex?.cancel() }

    fun signIn() {
        if (busy) return
        busy = true
        note = null
        scope.launch {
            try {
                val s = MediaServers.signIn(address, user, password)
                address = ""; user = ""; password = ""
                note = "Added ${s.name}"
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                note = said(e, "Couldn't sign in to that server")
            } finally {
                busy = false
            }
        }
    }

    fun signInToPlex() {
        plexNote = null
        plex = scope.launch {
            try {
                val p = MediaServers.startPlex()
                pin = p
                plexNote = "Added ${MediaServers.awaitPlex(p).joinToString(", ") { it.name }}"
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                plexNote = said(e, "Couldn't sign in to Plex")
            } finally {
                pin = null
                plex = null
            }
        }
    }

    Section(
        "Media servers",
        "Films and series on your own server play straight from it, among a title's other sources, and its libraries are rows on Home. Your sign-in stays encrypted on this device.",
    ) {
        Column {
            servers.forEach { s ->
                Row(Modifier.padding(bottom = 10.dp), verticalAlignment = Alignment.CenterVertically) {
                    ServiceLogo(s.kind.domain, s.kind.label, 40.dp)
                    Column(Modifier.weight(1f).padding(horizontal = 14.dp)) {
                        Text(s.name, style = Type.label.copy(fontWeight = FontWeight.SemiBold, color = if (s.on) Ink.text else Ink.faint), maxLines = 1, overflow = TextOverflow.Ellipsis)
                        Text(listOf(s.kind.label, s.user).filter { it.isNotEmpty() }.joinToString("   ·   "), style = Type.meta.copy(color = Ink.faint), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    }
                    TvButton(if (s.on) "On" else "Off", { MediaServers.toggle(s.id) }, icon = if (s.on) L.drawable.lucide_ic_circle_check else L.drawable.lucide_ic_circle)
                    Spacer(Modifier.width(10.dp))
                    TvButton("Remove", { MediaServers.remove(s.id) }, icon = L.drawable.lucide_ic_trash_2)
                }
            }
        }
    }
    Section("Jellyfin or Emby", "", logo = "jellyfin.org") {
        Column {
            Row(Modifier.widthIn(max = 860.dp)) {
                Field(address, { address = it.trim() }, "Server address", Modifier.weight(1.3f), leading = L.drawable.lucide_ic_server, imeAction = ImeAction.Next, keyboardOnFocus = false)
                Spacer(Modifier.width(12.dp))
                Field(user, { user = it }, "Username", Modifier.weight(1f), leading = L.drawable.lucide_ic_user, imeAction = ImeAction.Next, keyboardOnFocus = false)
                Spacer(Modifier.width(12.dp))
                Field(password, { password = it }, "Password", Modifier.weight(1f), secret = true, leading = L.drawable.lucide_ic_lock, onSubmit = ::signIn, keyboardOnFocus = false)
            }
            TvButton(if (busy) "Signing in…" else "Add server", ::signIn, Modifier.padding(top = 14.dp), icon = L.drawable.lucide_ic_plus)
            // No typing with the remote: the three of them typed on the phone, which hands them to the TV.
            PhoneKey("Media server sign-in", label = "Sign in with your phone", onServer = { a, u, p ->
                try {
                    val s = MediaServers.signIn(a, u, p)
                    note = "Added ${s.name}"
                    "Added ${s.name} on the TV. You can close this page."
                } catch (e: CancellationException) {
                    throw e
                } catch (e: Exception) {
                    // Only these are the viewer's to read; and the page stays up for another try.
                    throw IllegalArgumentException(said(e, "Couldn't sign in to that server"))
                }
            })
            Note(note)
        }
    }
    Section("Plex", "You sign in on Plex's own page, and come back here.", logo = "plex.tv") {
        Column {
            // One button that changes its label: a focused button taken away left focus nowhere.
            TvButton(if (plex != null) "Cancel" else "Sign in with Plex", { if (plex != null) plex?.cancel() else signInToPlex() }, icon = if (plex != null) L.drawable.lucide_ic_x else L.drawable.lucide_ic_smartphone)
            pin?.let { p ->
                Row(Modifier.padding(top = 16.dp), verticalAlignment = Alignment.CenterVertically) {
                    Qr(p.page, 208.dp)
                    Column(Modifier.padding(start = 24.dp).widthIn(max = 520.dp)) {
                        Text("Scan with your phone's camera and sign in on Plex's own page.", style = Type.meta.copy(color = Ink.muted))
                        Text("Waiting for your approval…", Modifier.padding(top = 8.dp), style = Type.meta.copy(color = Ink.faint))
                    }
                }
            }
            Note(plexNote)
        }
    }
}

@Composable
internal fun PluginsPage() {
    val repos by Plugins.list.collectAsState()
    val off by Plugins.off.collectAsState()
    var link by remember { mutableStateOf("") }
    var busy by remember { mutableStateOf(false) }
    var note by remember { mutableStateOf<String?>(null) }
    val scope = rememberCoroutineScope()

    suspend fun add(raw: String): String = try {
        "Added ${Plugins.add(raw).name}"
    } catch (e: CancellationException) {
        throw e
    } catch (e: Exception) {
        said(e, "Couldn't add that repository")
    }

    fun work(job: suspend () -> String) {
        if (busy) return
        busy = true
        note = "One moment…"
        scope.launch { try { note = job() } finally { busy = false } }
    }

    Section(
        "Add a repository",
        "Plugins made for Nuvio find streams too, beside your addons. Watchly comes with none. They are other people's code: add only repositories you trust.",
    ) {
        Column {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Field(link, { link = it.trim() }, "https://…/manifest.json", Modifier.width(420.dp), keyboardOnFocus = false)
                Spacer(Modifier.width(14.dp))
                TvButton(if (busy) "One moment…" else "Add repository", {
                    work { add(link).also { if (it.startsWith("Added")) link = "" } }
                }, icon = L.drawable.lucide_ic_plus)
            }
            PhoneKey("repository link", several = true) { text -> add(text).also { note = it } }
            Note(note)
        }
    }
    repos.forEach { r ->
        Section(r.name, listOf(r.version.takeIf { it.isNotEmpty() }?.let { "v$it" }, r.host).filterNotNull().joinToString("   ·   ")) {
            Column {
                r.plugins.forEach { p ->
                    val on = p.id !in off
                    Row(Modifier.padding(bottom = 10.dp), verticalAlignment = Alignment.CenterVertically) {
                        Column(Modifier.weight(1f).padding(end = 14.dp)) {
                            Text(p.name, style = Type.label.copy(fontWeight = FontWeight.SemiBold, color = if (on) Ink.text else Ink.faint), maxLines = 1, overflow = TextOverflow.Ellipsis)
                            if (p.about.isNotEmpty()) Text(p.about, style = Type.meta.copy(color = Ink.faint), maxLines = 1, overflow = TextOverflow.Ellipsis)
                        }
                        TvButton(if (on) "On" else "Off", { Plugins.toggle(p.id) }, icon = if (on) L.drawable.lucide_ic_circle_check else L.drawable.lucide_ic_circle)
                    }
                }
                Row {
                    TvButton("Update", {
                        work {
                            try {
                                "Updated ${Plugins.add(r.url).name}"
                            } catch (e: CancellationException) {
                                throw e
                            } catch (e: Exception) {
                                said(e, "Couldn't update that repository")
                            }
                        }
                    }, icon = L.drawable.lucide_ic_refresh_cw)
                    Spacer(Modifier.width(10.dp))
                    TvButton("Remove", { Plugins.remove(r.url) }, icon = L.drawable.lucide_ic_trash_2)
                }
            }
        }
    }
}
