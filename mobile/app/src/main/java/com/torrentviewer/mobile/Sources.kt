package com.torrentviewer.mobile

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.composables.icons.lucide.R as L
import com.torrentviewer.core.Ink
import com.torrentviewer.core.MediaServers
import com.torrentviewer.core.Plugins
import com.torrentviewer.core.ServiceLogo
import com.torrentviewer.core.Type
import com.torrentviewer.core.Watch
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch

/* Settings → Media servers and Plugins: beside Addons, the other places streams come from. */

@Composable
private fun Hint(text: String) = Text(text, Modifier.padding(bottom = 18.dp), style = Type.meta.copy(color = Ink.faint))

/** What went wrong, in words made for the viewer; anything else's own message may name a link with a key in it. */
private fun said(e: Throwable, otherwise: String) = (e as? IllegalArgumentException)?.message ?: otherwise

@Composable
internal fun MediaServersPage(watch: Watch) {
    val servers by MediaServers.list.collectAsState()
    var address by rememberSaveable { mutableStateOf("") }
    var user by rememberSaveable { mutableStateOf("") }
    var password by remember { mutableStateOf("") }
    var busy by remember { mutableStateOf(false) }
    var plex by remember { mutableStateOf<Job?>(null) }
    val scope = rememberCoroutineScope()
    val browser = LocalUriHandler.current

    fun signIn() {
        if (busy) return
        busy = true
        scope.launch {
            try {
                val s = MediaServers.signIn(address, user, password)
                address = ""; user = ""; password = ""
                watch.notes.tryEmit("Added ${s.name}")
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                watch.notes.tryEmit(said(e, "Couldn't sign in to that server"))
            } finally {
                busy = false
            }
        }
    }

    fun signInToPlex() {
        plex = scope.launch {
            try {
                val pin = MediaServers.startPlex()
                browser.openUri(pin.page)
                watch.notes.tryEmit("Added ${MediaServers.awaitPlex(pin).joinToString(", ") { it.name }}")
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                watch.notes.tryEmit(said(e, "Couldn't sign in to Plex"))
            } finally {
                plex = null
            }
        }
    }

    Column {
        Hint("Films and series on your own server play straight from it, among a title's other sources, and its libraries are rows on Home. Your sign-in stays encrypted on this device.")
        servers.forEach { s ->
            Card {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    ServiceLogo(s.kind.domain, s.kind.label, 42.dp)
                    Column(Modifier.weight(1f).padding(horizontal = 12.dp)) {
                        Text(s.name, style = Type.body.copy(fontWeight = FontWeight.SemiBold, color = if (s.on) Ink.text else Ink.faint), maxLines = 1, overflow = TextOverflow.Ellipsis)
                        Text(listOf(s.kind.label, s.user).filter { it.isNotEmpty() }.joinToString(" · "), style = Type.meta.copy(color = Ink.muted), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    }
                    Chip(if (s.on) "On" else "Off", s.on, onClick = { MediaServers.toggle(s.id) })
                }
                Button("Remove server", { MediaServers.remove(s.id) }, Modifier.padding(top = 14.dp).fillMaxWidth(), compact = true)
            }
        }
        Group("Jellyfin or Emby") {
            Column(Modifier.padding(bottom = 18.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Field(address, { address = it.trim() }, "Server address", Modifier.fillMaxWidth(), leading = L.drawable.lucide_ic_server, action = ImeAction.Next)
                Field(user, { user = it }, "Username", Modifier.fillMaxWidth(), leading = L.drawable.lucide_ic_user, action = ImeAction.Next)
                Field(password, { password = it }, "Password", Modifier.fillMaxWidth(), secret = true, onSubmit = ::signIn, leading = L.drawable.lucide_ic_lock, action = ImeAction.Done)
                Button(if (busy) "Signing in…" else "Add server", ::signIn, Modifier.fillMaxWidth(), icon = L.drawable.lucide_ic_plus, primary = true)
            }
        }
        Group("Plex") {
            Column(Modifier.padding(bottom = 18.dp)) {
                Text("You sign in on Plex's own page, and come back here.", Modifier.padding(bottom = 10.dp), style = Type.meta.copy(color = Ink.faint))
                val waiting = plex != null
                Button(if (waiting) "Cancel" else "Sign in with Plex", { if (waiting) plex?.cancel() else signInToPlex() }, Modifier.fillMaxWidth(), primary = !waiting)
                if (waiting) Text("Waiting for your approval…", Modifier.padding(top = 10.dp), style = Type.meta.copy(color = Ink.faint))
            }
        }
    }
}

@Composable
internal fun PluginsPage(watch: Watch) {
    val repos by Plugins.list.collectAsState()
    val off by Plugins.off.collectAsState()
    var link by rememberSaveable { mutableStateOf("") }
    var busy by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()

    fun work(otherwise: String, job: suspend () -> String) {
        if (busy) return
        busy = true
        scope.launch {
            try {
                watch.notes.tryEmit(job())
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                watch.notes.tryEmit(said(e, otherwise))
            } finally {
                busy = false
            }
        }
    }
    fun add() = work("Couldn't add that repository") { Plugins.add(link).also { link = "" }.let { "Added ${it.name}" } }

    Column {
        Hint("Plugins made for Nuvio find streams too, beside your addons. Watchly comes with none. They are other people's code: add only repositories you trust.")
        Group("Add a repository") {
            Column(Modifier.padding(bottom = 18.dp)) {
                Field(link, { link = it.trim() }, "https://…/manifest.json", Modifier.fillMaxWidth(), onSubmit = ::add, leading = L.drawable.lucide_ic_link)
                Button(if (busy) "One moment…" else "Add repository", ::add, Modifier.padding(top = 10.dp).fillMaxWidth(), icon = L.drawable.lucide_ic_plus, primary = true)
            }
        }
        repos.forEach { r ->
            Card {
                Text(r.name, style = Type.title.copy(fontWeight = FontWeight.Bold), maxLines = 1, overflow = TextOverflow.Ellipsis)
                Text(listOf(r.version.takeIf { it.isNotEmpty() }?.let { "v$it" }, r.host).filterNotNull().joinToString(" · "), Modifier.padding(top = 2.dp), style = Type.meta.copy(color = Ink.faint), maxLines = 1, overflow = TextOverflow.Ellipsis)
                r.plugins.forEach { p ->
                    val on = p.id !in off
                    Row(Modifier.padding(top = 14.dp), verticalAlignment = Alignment.CenterVertically) {
                        Column(Modifier.weight(1f).padding(end = 12.dp)) {
                            Text(p.name, style = Type.body.copy(fontWeight = FontWeight.SemiBold, color = if (on) Ink.text else Ink.faint), maxLines = 1, overflow = TextOverflow.Ellipsis)
                            if (p.about.isNotEmpty()) Text(p.about, style = Type.meta.copy(color = Ink.faint), maxLines = 2, overflow = TextOverflow.Ellipsis)
                        }
                        Chip(if (on) "On" else "Off", on, onClick = { Plugins.toggle(p.id) })
                    }
                }
                Row(Modifier.padding(top = 16.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    Button("Update", { work("Couldn't update that repository") { "Updated ${Plugins.add(r.url).name}" } }, Modifier.weight(1f), compact = true)
                    Button("Remove", { Plugins.remove(r.url) }, Modifier.weight(1f), compact = true)
                }
            }
        }
    }
}
