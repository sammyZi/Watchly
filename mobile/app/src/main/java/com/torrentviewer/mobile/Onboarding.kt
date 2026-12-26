package com.torrentviewer.mobile

import androidx.activity.compose.BackHandler
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.animation.core.spring
import androidx.compose.animation.animateContentSize
import com.torrentviewer.core.Lc
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.requiredWidth
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.rememberPagerState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.runtime.produceState
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.torrentviewer.core.Artwork
import com.torrentviewer.core.Ink
import com.torrentviewer.core.Meta
import com.torrentviewer.core.Title
import com.torrentviewer.core.Type
import kotlinx.coroutines.launch
import com.composables.icons.lucide.R as L

/** Settings asks for the tour again; the shell shows it until it is done. */
var tourAgain by androidx.compose.runtime.mutableStateOf(false)

/** A legal page's sections: a heading over its text. */
@Composable
fun LegalText(sections: List<Pair<String, String>>) {
    Text(com.torrentviewer.core.Legal.UPDATED, Modifier.padding(bottom = 14.dp), style = Type.meta.copy(color = Ink.faint))
    sections.forEach { (heading, text) ->
        Text(heading, style = Type.label.copy(fontSize = 15.sp, fontWeight = FontWeight.SemiBold))
        // TMDB's terms ask for its logo, as it is, beside the words.
        if (heading == "Credits") androidx.compose.foundation.Image(
            androidx.compose.ui.res.painterResource(com.torrentviewer.core.R.drawable.tmdb), "TMDB", Modifier.padding(top = 8.dp, bottom = 4.dp).width(130.dp),
        )
        Text(text, Modifier.padding(top = 4.dp, bottom = 16.dp), style = Type.body.copy(color = Ink.muted, fontSize = 14.sp, lineHeight = 20.sp))
    }
}

/** What the viewer confirms before using the app; [changed]: they accepted an older version. Back leaves the app. */
@Composable
fun Agreement(changed: Boolean, onAgree: () -> Unit) {
    var reading by remember { mutableStateOf<Pair<String, List<Pair<String, String>>>?>(null) }
    val legal = com.torrentviewer.core.Legal
    Column(Modifier.fillMaxSize().background(Ink.bg).statusBarsPadding().navigationBarsPadding().padding(horizontal = EDGE + 8.dp, vertical = 24.dp)) {
        val open = reading
        if (open != null) {
            BackHandler { reading = null }
            Row(verticalAlignment = Alignment.CenterVertically) {
                RoundIcon(L.drawable.lucide_ic_arrow_left, { reading = null })
                Text(open.first, Modifier.padding(start = 12.dp), style = Type.title.copy(fontWeight = FontWeight.Bold))
            }
            Column(Modifier.padding(top = 16.dp).weight(1f).verticalScroll(rememberScrollState())) { LegalText(open.second) }
        } else {
            Column(Modifier.weight(1f).verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.Center) {
                Text(if (changed) "Our terms have changed" else "Before you start", style = Type.hero.copy(fontSize = 34.sp, lineHeight = 38.sp))
                Text(legal.SUMMARY, Modifier.padding(top = 12.dp), style = Type.body.copy(color = Ink.muted, fontSize = 16.sp, lineHeight = 23.sp))
                Text(legal.ACCEPT, Modifier.padding(top = 12.dp), style = Type.body.copy(color = Ink.muted, fontSize = 16.sp, lineHeight = 23.sp))
            }
            Button("Privacy policy", { reading = "Privacy policy" to legal.PRIVACY }, Modifier.fillMaxWidth(), icon = L.drawable.lucide_ic_shield)
            Button("Terms and conditions", { reading = "Terms and conditions" to legal.TERMS }, Modifier.padding(top = 10.dp).fillMaxWidth(), icon = L.drawable.lucide_ic_file_text)
            Button("Legal notice", { reading = "Legal notice" to legal.NOTICE }, Modifier.padding(top = 10.dp).fillMaxWidth(), icon = L.drawable.lucide_ic_scale)
            Button("I accept", onAgree, Modifier.padding(top = 18.dp).fillMaxWidth(), icon = L.drawable.lucide_ic_check, primary = true)
        }
    }
}

/** The onboarding's pages, in order. */
private const val WELCOME = 0
private const val GENRES_STEP = 1
private const val SIGN_IN = 2
/** Not a step of its own: Nuvio's form, in place of the sign-in page's two accounts. */
private const val NUVIO = 3

/**
 * The first launch: one welcome over a drifting wall of what is trending, then the genres the home
 * screen leads with, then signing in to Stremio or Nuvio — which brings the library, Continue Watching
 * and addons — or skipping it. Stremio signs in on its own page; Nuvio by email and password, sent only
 * to Nuvio. Without a network the pages stand on their gradient alone.
 */
@OptIn(ExperimentalLayoutApi::class)
@Composable
fun Onboarding(onDone: () -> Unit) {
    val films by produceState(emptyList<Title>()) { value = Meta.catalog("movie") }
    val series by produceState(emptyList<Title>()) { value = Meta.catalog("tv") }
    val posters = (films.take(14) + series.take(14)).filter { it.poster != null }
    var step by remember { mutableStateOf(WELCOME) }
    /** The same list as Settings → Genres on the home screen; taken again shows what was picked. */
    var picked by remember { mutableStateOf(com.torrentviewer.core.SettingsStore.value.value.genres.toSet()) }
    var code by remember { mutableStateOf<com.torrentviewer.core.DeviceCode?>(null) }
    var note by remember { mutableStateOf<String?>(null) }
    var job by remember { mutableStateOf<kotlinx.coroutines.Job?>(null) }
    val scope = rememberCoroutineScope()
    val browser = androidx.compose.ui.platform.LocalUriHandler.current
    /** Nuvio's form in place of the two accounts. */
    var nuvio by remember { mutableStateOf(false) }
    BackHandler(step > WELCOME) {
        job?.cancel()
        step--
    }
    // After the step's, so it is asked first: back from Nuvio's form is the two accounts again.
    BackHandler(nuvio) { nuvio = false }

    fun keepGenres() {
        val s = com.torrentviewer.core.SettingsStore.value.value
        com.torrentviewer.core.SettingsStore.save(s.copy(genres = com.torrentviewer.core.GENRES.filter { it in picked }))
        step = SIGN_IN
    }

    fun connect() {
        // Chose Guest before the tour: a profile first, which keeps the sign-in.
        if (NeedProfile.first()) return
        note = null
        job?.cancel()
        job = scope.launch {
            try {
                val c = com.torrentviewer.core.Stremio.start()
                code = c
                runCatching { browser.openUri(c.uriComplete) }
                // Signed in: the account's addons and library are on their way; the app opens.
                if (com.torrentviewer.core.Stremio.await(c)) onDone() else note = "That code ran out — try again."
            } catch (e: Exception) {
                if (e !is kotlinx.coroutines.CancellationException) note = e.message ?: "Couldn't reach Stremio."
            } finally {
                code = null
            }
        }
    }

    // The tour is dark whatever the phone's theme, top to bottom.
    StatusIconsOverArt(true, navigationToo = true)
    Box(Modifier.fillMaxSize().background(Color(0xFF0A0A0A))) {
        if (step == SIGN_IN) Backdrop(films.firstOrNull { it.backdrop != null } ?: films.firstOrNull()) else PosterWall(posters)
        // The genres fill half the screen: the wall goes well back behind them, or the words drown in posters.
        if (step == GENRES_STEP) Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.72f)))
        // Dark at the foot for the words, and a little at the head for Skip.
        Box(
            Modifier.fillMaxSize().background(
                Brush.verticalGradient(0f to Color.Black.copy(alpha = 0.55f), 0.18f to Color.Transparent, 0.45f to Color.Transparent, 0.78f to Color.Black.copy(alpha = 0.88f), 1f to Color.Black),
            ),
        )

        Row(Modifier.fillMaxWidth().statusBarsPadding().padding(horizontal = EDGE, vertical = 12.dp), verticalAlignment = Alignment.CenterVertically) {
            Text("WATCHLY", Modifier.weight(1f), style = Type.title.copy(color = Ink.accent, fontWeight = FontWeight.Black, letterSpacing = 2.sp))
            // Skip past the genres keeps the home screen as it was; past sign-in, into the app.
            if (step > WELCOME) Tap({ if (step == GENRES_STEP) step = SIGN_IN else { job?.cancel(); onDone() } }, shape = RoundedCornerShape(8.dp)) {
                Text("Skip", Modifier.padding(horizontal = 12.dp, vertical = 8.dp), style = Type.label.copy(color = Color.White.copy(alpha = 0.85f)))
            }
        }

        Column(Modifier.align(Alignment.BottomCenter).fillMaxWidth().navigationBarsPadding().imePadding().padding(horizontal = EDGE + 8.dp, vertical = 24.dp).widthIn(max = 520.dp)) {
            AnimatedContent(
                if (nuvio && step == SIGN_IN) NUVIO else step,
                transitionSpec = { (fadeIn(tween(260)) + slideInVertically(tween(260)) { it / 6 }) togetherWith fadeOut(tween(160)) },
                label = "step",
            ) { page ->
                Column {
                    if (page == WELCOME) {
                        Text("Your media player", style = Type.hero.copy(color = Color.White, fontSize = 34.sp, lineHeight = 38.sp))
                        Text(
                            "Browse trending films, series and anime, and play them from the addons and servers you choose. Watchly comes with none.",
                            Modifier.padding(top = 10.dp), style = Type.body.copy(color = Color.White.copy(alpha = 0.78f), fontSize = 16.sp, lineHeight = 23.sp),
                        )
                        Button("Get started", { step = GENRES_STEP }, Modifier.padding(top = 26.dp).fillMaxWidth(), icon = L.drawable.lucide_ic_arrow_right, primary = true)
                    } else if (page == GENRES_STEP) {
                        Text("What do you like?", style = Type.hero.copy(color = Color.White, fontSize = 34.sp, lineHeight = 38.sp))
                        Text(
                            "Pick a few — your home screen leads with them. Change them any time in Settings.",
                            Modifier.padding(top = 10.dp, bottom = 16.dp), style = Type.body.copy(color = Color.White.copy(alpha = 0.78f), fontSize = 16.sp, lineHeight = 23.sp),
                        )
                        FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                            com.torrentviewer.core.GENRES.forEach { g ->
                                val on = g in picked
                                // The tour's own pills: white on the dark page, whatever the phone's theme. Picked, the colour
                                // cross-fades and a tick grows in, the pill widening smoothly round it, as Settings' chips do.
                                val bg by androidx.compose.animation.animateColorAsState(if (on) Ink.accent else Color(0xFF2A2A2E), tween(350), label = "genre")
                                Tap({ picked = if (on) picked - g else picked + g }, shape = CircleShape) {
                                    Row(
                                        // Solid, not see-through: a poster behind a pill made its word unreadable.
                                        Modifier.background(bg).animateContentSize(spring(dampingRatio = 0.8f, stiffness = 500f)).padding(horizontal = 14.dp, vertical = 8.dp),
                                        verticalAlignment = Alignment.CenterVertically,
                                    ) {
                                        androidx.compose.animation.AnimatedVisibility(
                                            on,
                                            enter = androidx.compose.animation.scaleIn() + androidx.compose.animation.fadeIn() + androidx.compose.animation.expandHorizontally(),
                                            exit = androidx.compose.animation.scaleOut() + androidx.compose.animation.fadeOut() + androidx.compose.animation.shrinkHorizontally(),
                                        ) {
                                            Row(verticalAlignment = Alignment.CenterVertically) {
                                                Lc(L.drawable.lucide_ic_check, tint = Color.White, size = 15.dp)
                                                Spacer(Modifier.width(6.dp))
                                            }
                                        }
                                        Text(g, style = Type.label.copy(color = Color.White, fontSize = 14.sp, fontWeight = if (on) FontWeight.SemiBold else FontWeight.Medium))
                                    }
                                }
                            }
                        }
                        Button(
                            if (picked.isEmpty()) "Continue" else "Continue with ${picked.size}",
                            ::keepGenres, Modifier.padding(top = 22.dp).fillMaxWidth(), icon = L.drawable.lucide_ic_arrow_right, primary = true,
                        )
                    } else if (page == NUVIO) {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            com.torrentviewer.core.ServiceLogo("nuvio.tv", "Nuvio", 44.dp)
                            Text("Sign in to Nuvio", Modifier.padding(start = 14.dp), style = Type.hero.copy(color = Color.White, fontSize = 30.sp, lineHeight = 34.sp))
                        }
                        Text(
                            "Your Nuvio library, Continue Watching and addons. Your password goes only to Nuvio.",
                            Modifier.padding(top = 10.dp, bottom = 18.dp), style = Type.body.copy(color = Color.White.copy(alpha = 0.78f), fontSize = 16.sp, lineHeight = 23.sp),
                        )
                        NuvioForm(com.torrentviewer.core.Nuvio.profileId, tint = Color.White, onSignedIn = onDone)
                        Button("Back", { nuvio = false }, Modifier.padding(top = 10.dp).fillMaxWidth(), icon = L.drawable.lucide_ic_arrow_left, tint = Color.White)
                    } else {
                        Text("Sign in", style = Type.hero.copy(color = Color.White, fontSize = 34.sp, lineHeight = 38.sp))
                        Text(
                            "Bring your library, Continue Watching and addons from Stremio or Nuvio. They stay in step both ways.",
                            Modifier.padding(top = 10.dp, bottom = 20.dp), style = Type.body.copy(color = Color.White.copy(alpha = 0.78f), fontSize = 16.sp, lineHeight = 23.sp),
                        )
                        Provider("stremio.com", "Stremio", if (code != null) "Open Stremio again" else "Continue with Stremio", "Signs in on Stremio's own page") {
                            code?.let { c -> runCatching { browser.openUri(c.uriComplete) } } ?: connect()
                        }
                        code?.let { c ->
                            Text(
                                "Sign in and approve on the page that opened — this notices by itself. Code ${c.userCode}",
                                Modifier.padding(top = 10.dp), style = Type.meta.copy(color = Color.White.copy(alpha = 0.7f)),
                            )
                        }
                        note?.let { Text(it, Modifier.padding(top = 10.dp), style = Type.meta.copy(color = Color.White.copy(alpha = 0.7f))) }
                        Provider("nuvio.tv", "Nuvio", "Continue with Nuvio", "Email and password", Modifier.padding(top = 10.dp)) {
                            job?.cancel()
                            nuvio = true
                        }
                        Button("Skip for now", { job?.cancel(); onDone() }, Modifier.padding(top = 18.dp).fillMaxWidth(), tint = Color.White)
                    }
                }
            }
        }
    }
}

/** One account to sign in with, on the tour: its logo, what pressing does, and how it signs in. */
@Composable
private fun Provider(domain: String, name: String, label: String, how: String, modifier: Modifier = Modifier, onClick: () -> Unit) {
    Tap(onClick, modifier.fillMaxWidth(), shape = RoundedCornerShape(14.dp)) {
        // Solid, not see-through: the backdrop behind made the words hard to read.
        Row(Modifier.fillMaxWidth().background(Color(0xFF1C1C1F)).padding(horizontal = 14.dp, vertical = 12.dp), verticalAlignment = Alignment.CenterVertically) {
            com.torrentviewer.core.ServiceLogo(domain, name, 36.dp)
            Column(Modifier.weight(1f).padding(horizontal = 14.dp)) {
                Text(label, style = Type.label.copy(color = Color.White, fontSize = 16.sp, fontWeight = FontWeight.SemiBold))
                Text(how, style = Type.meta.copy(color = Color.White.copy(alpha = 0.6f)))
            }
            Lc(L.drawable.lucide_ic_chevron_right, tint = Color.White.copy(alpha = 0.6f), size = 20.dp)
        }
    }
}

/** Who's watching's backdrop: the tour's wall of what is on, under a wash of the page's own colour so the names read in either theme. */
@Composable
fun ProfilesPosterWall() {
    val films by produceState(Meta.peekCatalog("movie", null).orEmpty()) { value = Meta.catalog("movie") }
    val series by produceState(Meta.peekCatalog("tv", null).orEmpty()) { value = Meta.catalog("tv") }
    val posters = (films.take(14) + series.take(14)).filter { it.poster != null }
    Box(Modifier.fillMaxSize().background(Ink.bg)) {
        PosterWall(posters)
        Box(Modifier.fillMaxSize().background(Ink.bg.copy(alpha = 0.7f)))
    }
}

/** Three rows of posters drifting opposite ways, tilted, as a wall of what is on. */
@Composable
private fun PosterWall(posters: List<Title>) {
    if (posters.isEmpty()) return Box(Modifier.fillMaxSize().background(Brush.verticalGradient(listOf(Color(0xFF2A0A0C), Color(0xFF0A0A0A)))))
    val drift = rememberInfiniteTransition(label = "wall")
    val t by drift.animateFloat(0f, 1f, infiniteRepeatable(tween(60_000, easing = LinearEasing), RepeatMode.Restart), label = "drift")
    val rows = posters.chunked((posters.size + 2) / 3).take(3)
    Column(
        Modifier.fillMaxSize().graphicsLayer { rotationZ = -8f; scaleX = 1.35f; scaleY = 1.35f },
        verticalArrangement = Arrangement.spacedBy(12.dp, Alignment.CenterVertically),
    ) {
        rows.forEachIndexed { r, row ->
            val card = 112.dp
            val step = card + 10.dp
            // Twice over, so the second copy is in place as the first slides out: a seamless loop.
            val span = step * row.size
            val shift = if (r % 2 == 0) -span * t else -span * (1 - t)
            Row(
                Modifier.requiredWidth(span * 2).graphicsLayer { translationX = shift.toPx() + span.toPx() / 2 },
                horizontalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                (row + row).forEach { title ->
                    Artwork(title.poster, title.title, Modifier.width(card).aspectRatio(2f / 3f).clip(RoundedCornerShape(10.dp)))
                }
            }
        }
    }
}

/** A backdrop drifting slowly closer — the Ken Burns of a trailer's first seconds. */
@Composable
private fun Backdrop(title: Title?) {
    if (title == null) return Box(Modifier.fillMaxSize().background(Brush.verticalGradient(listOf(Color(0xFF151515), Color(0xFF0A0A0A)))))
    val zoom = rememberInfiniteTransition(label = "zoom")
    val s by zoom.animateFloat(1.04f, 1.16f, infiniteRepeatable(tween(18_000, easing = LinearEasing), RepeatMode.Reverse), label = "scale")
    Box(Modifier.fillMaxSize()) {
        Artwork(title.wide, title.title, Modifier.fillMaxSize().graphicsLayer { scaleX = s; scaleY = s }, fill = false)
        Text(
            title.title,
            Modifier.align(Alignment.TopStart).statusBarsPadding().padding(start = EDGE, top = 56.dp),
            style = Type.meta.copy(color = Color.White.copy(alpha = 0.6f)),
        )
    }
}
