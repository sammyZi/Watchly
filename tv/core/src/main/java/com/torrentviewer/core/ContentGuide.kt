package com.torrentviewer.core

import org.json.JSONObject

/** What a film holds that some would rather know of first: "Violence", and how much of it (1 mild, 2 moderate, 3 severe). */
data class ContentWarning(val what: String, val level: Int) {
    val word get() = listOf("Mild", "Moderate", "Severe")[level - 1]
}

/** Viewers' votes on what is in a film or series, from the Free IMDx API (tiffara.com): no key, only the title's IMDb id is sent. */
object ContentGuide {
    private val cache = java.util.concurrent.ConcurrentHashMap<String, List<ContentWarning>>()

    /** The worst first; empty when nothing is known, or it can't be reached. */
    suspend fun of(imdb: String): List<ContentWarning> {
        if (!imdb.startsWith("tt")) return emptyList()
        cache[imdb]?.let { return it }
        return runCatching { parseContentGuide(Kv.kept("guide:$imdb", 7 * 24 * 3600_000L) { Net.get("https://api.tiffara.com/titles/$imdb/parentsGuide", timeoutMs = 8000, quiet = true) }).also { cache[imdb] = it } }
            .getOrDefault(emptyList())
    }
}

private val WARNINGS = mapOf(
    "VIOLENCE" to "Violence",
    "SEXUAL_CONTENT" to "Sex and nudity",
    "PROFANITY" to "Strong language",
    "ALCOHOL_DRUGS" to "Alcohol and drugs",
    "FRIGHTENING_INTENSE_SCENES" to "Frightening scenes",
)
private val LEVELS = listOf("none", "mild", "moderate", "severe")

/** Fewer votes than this say little. */
private const val VOTES = 5

/** Each kind at the level most voted for; "none" and the barely voted are left out. */
fun parseContentGuide(json: String): List<ContentWarning> =
    JSONObject(json).optJSONArray("parentsGuide")?.objects().orEmpty().mapNotNull { kind ->
        val what = WARNINGS[kind.optString("category")] ?: return@mapNotNull null
        val votes = kind.optJSONArray("severityBreakdowns")?.objects().orEmpty()
        val top = votes.maxByOrNull { it.optInt("voteCount") }?.takeIf { votes.sumOf { v -> v.optInt("voteCount") } >= VOTES } ?: return@mapNotNull null
        LEVELS.indexOf(top.optString("severityLevel")).takeIf { it > 0 }?.let { ContentWarning(what, it) }
    }.sortedByDescending { it.level }
