package com.torrentviewer.mobile

import androidx.activity.compose.BackHandler
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.FastOutLinearInEasing
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.Orientation
import androidx.compose.foundation.gestures.draggable
import androidx.compose.foundation.gestures.rememberDraggableState
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import coil3.SingletonImageLoader
import coil3.request.ImageRequest
import com.composables.icons.lucide.R as L
import com.torrentviewer.core.Artwork
import com.torrentviewer.core.Facts
import com.torrentviewer.core.Ink
import com.torrentviewer.core.Note
import com.torrentviewer.core.PressMe
import com.torrentviewer.core.Spinner
import com.torrentviewer.core.Title
import com.torrentviewer.core.TitleMark
import com.torrentviewer.core.Tmdb
import com.torrentviewer.core.Type
import com.torrentviewer.core.heroScrims
import kotlin.math.abs
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull

/** Home's card for it, a row like the others: Edit Home moves it or puts it away. */
@Composable
fun PressMeCard(onPress: () -> Unit) {
    Row(
        Modifier.fillMaxWidth().padding(horizontal = EDGE).clip(RoundedCornerShape(16.dp)).background(Ink.surface).padding(16.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(Modifier.weight(1f).padding(end = 12.dp)) {
            Text("Can't decide?", style = Type.title.copy(fontWeight = FontWeight.Bold))
            Text("A random film, series or anime, by genre and rating.", Modifier.padding(top = 2.dp), style = Type.meta)
        }
        Button("Press me", onPress, icon = L.drawable.lucide_ic_dices, primary = true)
    }
}

/**
 * One title at random, its own picture filling the screen. Swiped left it is skipped, and right is the one before again:
 * it goes with the finger, and the next comes in from the other side. The four filters are one line of buttons, each dropping its list.
 */
@Composable
fun PressMeScreen(onOpen: (Title) -> Unit, onBack: () -> Unit) {
    BackHandler(onBack = onBack)
    val scope = rememberCoroutineScope()
    val width = LocalWindowInfo.current.containerSize.width.toFloat()
    // How far aside the title is, in pixels. Read only while drawing: a swipe recomposes nothing.
    val aside = remember { Animatable(0f) }
    val wide = isWide()
    val context = LocalContext.current
    var drawing by remember { mutableStateOf(false) }
    var turning by remember { mutableStateOf<Job?>(null) }
    /** The title's picture, in before it is: it comes on with it, not after. A slow one is not waited for. */
    suspend fun fetchArt(t: Title) {
        drawing = true
        try {
            withTimeoutOrNull(2_500) { Tmdb.poster(t)?.let { SingletonImageLoader.get(context).execute(ImageRequest.Builder(context).data(it).build()) } }
        } finally {
            drawing = false
        }
    }
    /** Off to one side, and the next in from the other: -1 is left, another one; 1 is right, the one before while there is one. */
    fun turn(way: Int) {
        // One on its way already: a filter picked meanwhile is minded by that one.
        if (PressMe.busy) return
        turning?.cancel()
        turning = scope.launch {
            if (PressMe.found != null) aside.animateTo(way * width, tween(200, easing = FastOutLinearInEasing))
            if (way < 0 || !PressMe.back()) PressMe.press()
            aside.snapTo(-way * width)
            if (!wide) PressMe.found?.let { fetchArt(it) }
            aside.animateTo(0f, spring(dampingRatio = 0.82f, stiffness = 320f))
        }
    }
    // Pressed on Home already: that press is answered. Back from the title, it is still the one found.
    LaunchedEffect(Unit) { if (PressMe.found == null) turn(-1) }
    /** Goes with the finger, tilting and fading as a card would; [ahead] of it by a little, the words part from the picture. */
    fun Modifier.swiped(ahead: Float = 1f) = graphicsLayer {
        val part = (aside.value / width).coerceIn(-1f, 1f)
        translationX = aside.value * ahead
        rotationZ = part * 5f
        alpha = 1f - abs(part)
        scaleX = 1f - 0.08f * abs(part)
        scaleY = scaleX
    }
    val t = PressMe.found
    val fling = with(LocalDensity.current) { 400.dp.toPx() }
    Box(
        Modifier.fillMaxSize().draggable(
            rememberDraggableState { by -> scope.launch { aside.snapTo(aside.value + by) } },
            Orientation.Horizontal,
            enabled = t != null,
            onDragStopped = { speed ->
                val way = if (aside.value < 0) -1 else 1
                // Flicked on, or let go a quarter of the way across; flicked back, it stays.
                if (speed * way > fling || (speed * way > -fling && abs(aside.value) > width * 0.25f)) turn(way)
                else scope.launch { aside.animateTo(0f, spring(dampingRatio = 0.7f, stiffness = 500f)) }
            },
        ),
    ) {
        if (t != null) key(t.imdb) {
            if (wide) HeroArt(t, Modifier.align(Alignment.TopEnd).swiped().fillMaxWidth(0.72f).fillMaxHeight().heroScrims())
            // Upright, the poster: near enough its own shape to be seen whole, and faded out behind the words.
            else {
                val poster by produceState(Tmdb.knownPoster(t.imdb)) { value = Tmdb.poster(t) ?: t.wide }
                if (poster != null) Artwork(poster, t.title, Modifier.swiped().fillMaxWidth().fillMaxHeight(0.75f).bottomScrim(0.55f), fill = false)
            }
        }
        Column(Modifier.fillMaxSize().padding(bottom = 16.dp + LocalTabBarInset.current)) {
            Heading("Can't decide?", Modifier.padding(start = EDGE + 48.dp, end = EDGE))
            Row(Modifier.horizontalScroll(rememberScrollState()).padding(horizontal = EDGE), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                PressMe.filters.forEach { f ->
                    // Several genres: looked for once the list goes, not at every tick.
                    var changed by remember { mutableStateOf(false) }
                    Dropdown(f.now, f.options, f.on, f.picked.takeIf { f.many }, onDone = { if (changed) turn(-1); changed = false }) {
                        f.pick(it)
                        if (f.many) changed = true else turn(-1)
                    }
                }
            }
            Box(Modifier.fillMaxWidth().weight(1f).padding(horizontal = EDGE, vertical = 16.dp).swiped(1.15f)) {
                val shown = t
                when {
                    shown == null -> Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                        if (!PressMe.busy) PressMe.note?.let { Note(it) }
                    }
                    wide -> Column(Modifier.fillMaxHeight().widthIn(max = 380.dp), verticalArrangement = Arrangement.Center) {
                        TitleMark(shown, Modifier.widthIn(max = 260.dp), maxHeight = 56.dp, style = Type.display)
                        Facts(shown.copy(genres = shown.genres.take(2)), Modifier.padding(top = 10.dp))
                        shown.plot?.let { Text(it, Modifier.padding(top = 6.dp), style = Type.meta.copy(color = Ink.muted), maxLines = 2, overflow = TextOverflow.Ellipsis) }
                    }
                    // As Home's billboard stacks it.
                    else -> Column(Modifier.fillMaxSize(), verticalArrangement = Arrangement.Bottom, horizontalAlignment = Alignment.CenterHorizontally) {
                        Box(Modifier.widthIn(max = 280.dp), contentAlignment = Alignment.Center) {
                            TitleMark(shown, maxHeight = 96.dp, style = Type.display.copy(textAlign = TextAlign.Center))
                        }
                        HeroFacts(shown, Modifier.padding(top = 14.dp))
                        shown.plot?.let { Text(it, Modifier.padding(top = 10.dp), style = Type.meta.copy(color = Ink.text.copy(alpha = 0.78f), textAlign = TextAlign.Center), maxLines = 3, overflow = TextOverflow.Ellipsis) }
                    }
                }
            }
            Row((if (wide) Modifier.widthIn(max = 380.dp) else Modifier).padding(horizontal = EDGE), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                Button(if (t == null) "Press me" else "Skip", { turn(-1) }, Modifier.weight(1f), icon = L.drawable.lucide_ic_dices, primary = true)
                if (t != null) Button("Details", { onOpen(t) }, Modifier.weight(1f))
            }
        }
        // Not with the title: that one has gone off to the side by now.
        if (PressMe.busy || drawing) Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) { Spinner(size = 36.dp) }
        BackButton(onBack)
    }
}
