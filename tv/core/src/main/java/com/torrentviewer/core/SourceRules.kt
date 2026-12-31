package com.torrentviewer.core

// Which sources are offered, and which of them the next episode plays: asked once, in the search itself,
// so every list, Play button and "next episode" on the phone and the TV goes by the same.

/** What Settings can switch off, best first. [CAMERA_COPY] is one filmed in a cinema, however sharp it says it is; [OTHER_GRADE] says nothing we know. */
const val CAMERA_COPY = "CAM"
const val OTHER_GRADE = "Other"
val GRADES = listOf("4K", "1080p", "720p", OTHER_GRADE, CAMERA_COPY)

/** The biggest file offered, GB; 0 is any size. */
val SIZE_CAPS = listOf(0, 2, 5, 10, 20, 40)
fun sizeCapLabel(gb: Int) = if (gb == 0) "Any size" else "$gb GB"

private val YEAR_IN = Regex("""(?<!\d)(?:19|20)\d\d(?!\d)""")
private val CAMERA_WORD = Regex("""(?<![\p{L}\p{N}])(?:h[dq]-?cam(?:-?rip)?|cam-?rip|hd-?t[sc]|telesync|telecine)(?![\p{L}\p{N}])""", RegexOption.IGNORE_CASE)
private val BARE_CAM = Regex("""(?<![\p{L}\p{N}])cam(?![\p{L}\p{N}])""", RegexOption.IGNORE_CASE)

/** "Cam" is a film too: the bare word counts only after the year. */
private fun isCamera(name: String) = CAMERA_WORD.containsMatchIn(name) ||
    YEAR_IN.find(name)?.let { BARE_CAM.containsMatchIn(name.substring(it.range.last + 1)) } == true

fun gradeOf(h: Hit): String = when {
    h.quality == CAMERA_COPY || isCamera(h.name) || isCamera(h.release) -> CAMERA_COPY
    h.quality in GRADES -> h.quality!!
    else -> OTHER_GRADE
}

/** The viewer's own files, on their media server, always show. A size nobody gave, or a whole pack's, says nothing of the file. */
fun allowed(h: Hit, hidden: List<String>, maxGb: Int): Boolean =
    h.own || (gradeOf(h) !in hidden && (maxGb <= 0 || !h.perFileSize || h.size <= maxGb * 1024L * 1024 * 1024))

/** The last search found sources, and the filters hid every one: "No sources" would send the viewer looking for a fault. */
@Volatile var filtersHidAll = false
    internal set

internal fun byFilters(hits: List<Hit>): List<Hit> {
    val s = SettingsStore.value.value
    return if (s.hiddenGrades.isEmpty() && s.maxSourceGb == 0) hits else hits.filter { allowed(it, s.hiddenGrades, s.maxSourceGb) }
}

/** Nothing for [what] ("S01E02", a film's name), and why. */
fun noSourcesFor(what: String) =
    if (filtersHidAll) "Every source for $what is hidden by your source filters. Change them in Settings → Streaming."
    else "No sources found for $what."

/** Fewer seeds than this may not keep up: a likeness is no reason to play one. */
private const val ALIVE = 5

private fun spokenIn(name: String) = LANGS.filter { it.match.containsMatchIn(name) }.mapTo(HashSet()) { it.code }

/**
 * [hits] with the one most like what the series was last played from ([last]) put first: that torrent itself, the
 * addon's own next in line (`bingeGroup`), else the same quality, language and addon. Otherwise episode 2 opened in
 * 4K, or in another language, after a first in 1080p. The rest keep their order, and so does all of it with nothing alike.
 */
fun likeLast(hits: List<Hit>, last: Item?): List<Hit> {
    if (last == null || hits.size < 2) return hits
    val id = magnetHash(last.uri) ?: last.uri
    val was = last.quality ?: quality(last.title)
    val spoken = spokenIn(last.title)
    fun likeness(h: Hit) = when {
        h.id == id -> 100
        last.group != null && h.group == last.group -> 50
        else -> (if (was != null && h.quality == was) 4 else 0) + (if (spokenIn(h.name) == spoken) 2 else 0) +
            (if (h.direct && last.addon != null && h.addonUrl == last.addon) 1 else 0)
    }
    val best = hits.filter { !it.external && (it.direct || it.seeders >= ALIVE) }.maxByOrNull(::likeness) ?: return hits
    return if (best === hits.first()) hits else listOf(best) + hits.filter { it !== best }
}

/**
 * [titles] without the films seen through and the series begun, with "Hide watched titles" on: for the pages one
 * browses. Home's own rows always leave them out; Search and the Library never do.
 */
fun unwatched(titles: List<Title>): List<Title> {
    if (!SettingsStore.value.value.hideWatched) return titles
    val seen = watchedIds(History.items.value, syncedNow() + Simkl.library.value + Mdblist.library.value + AniList.library.value)
    return titles.filter { it.imdb !in seen }
}

/** Films seen through, and series with an episode ticked or watched, here or on an account. */
fun watchedIds(history: List<Item>, everywhere: StremioLibrary): Set<String> =
    watchedFilms(history, everywhere) + everywhere.episodes.filterValues { it.isNotEmpty() }.keys
