package com.torrentviewer.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class TitleFilterTest {
    private val old = Title("tt1", "movie", "Old", year = "1985", rating = "8.1", genres = listOf("Drama"))
    private val new = Title("tt2", "movie", "New", year = "2021", rating = "6.0", genres = listOf("Action"))
    private val show = Title("tt3", "tv", "Show", year = "2022–", genres = listOf("Drama"))
    private val all = listOf(old, new, show)

    @Test fun narrowsByEachOfThem() {
        assertEquals(all, TitleFilter().of(all, false))
        assertEquals(listOf(show), TitleFilter(kind = "tv").of(all, false))
        assertEquals(listOf(new, show), TitleFilter(decade = 2020).of(all, false))
        // Before 1990 is one bucket; no score is not a good one.
        assertEquals(listOf(old), TitleFilter(decade = 0).of(all, false))
        assertEquals(listOf(old), TitleFilter(atLeast = 7).of(all, false))
        assertEquals(listOf(old, show), TitleFilter(genre = "Drama").of(all, false))
        assertEquals(listOf(show, new, old), TitleFilter(sort = Sort.YEAR).of(all, false))
    }

    @Test fun aGenresOwnShelfIsAllOfIt() = assertEquals(all, TitleFilter(genre = "Drama").of(all, true))

    @Test fun whatGoesByRating() {
        assertFalse(TitleFilter().on)
        assertTrue(TitleFilter(sort = Sort.TITLE).on)
        assertFalse(TitleFilter(sort = Sort.TITLE).byRating)
        assertTrue(TitleFilter(atLeast = 7).byRating)
    }

    @Test fun anAccountsTitlesOnce() {
        fun library(vararg ids: String) = StremioLibrary(seen = ids.map { Seen(it, it, null, "movie", "") })
        val accounts = listOf("A" to library("tt1", "tt2"), "B" to library("tt2", "tt3"))
        val here = listOf(Item("magnet:x", "One", 1L, imdb = "tt1"))
        assertEquals(listOf("tt2" to "A", "tt3" to "B"), watchedOnAccounts(accounts, here, null).map { it.first.imdb to it.second })
        assertEquals(listOf("tt2" to "B", "tt3" to "B"), watchedOnAccounts(accounts, here, "B").map { it.first.imdb to it.second })
        assertEquals(emptyList<Any>(), watchedOnAccounts(accounts, here, THIS_DEVICE))
    }

    @Test fun specialsComeAfterTheSeasons() {
        fun ep(s: Int, e: Int) = Episode("$s:$e", s, e, "", null, null, null)
        assertEquals(listOf(1, 2, 0), Title("tt3", "tv", "Show", episodes = listOf(ep(0, 1), ep(1, 1), ep(2, 1), ep(1, 2))).seasons())
    }

    @Test fun anAnimesLine() {
        val now = 1_000_000_000_000L
        val airing = AniList.Info("", 86, "Bones", "RELEASING", null, 5, now + 3 * 86_400_000L + 60_000, 4, "CURRENT")
        assertEquals("86%  ·  Bones  ·  Episode 5 in 3d", airing.facts(now))
        assertEquals("On your list · 4 watched", airing.onList())
        assertEquals("12 episodes", airing.copy(score = null, studio = null, status = "FINISHED", episodes = 12, nextEpisode = null).facts(now))
    }
}
