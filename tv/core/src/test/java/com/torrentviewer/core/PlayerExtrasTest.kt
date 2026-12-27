package com.torrentviewer.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class PlayerExtrasTest {
    @Test fun creditsAreSkippedOnlyWhereSomethingFollows() {
        val toEnd = parseTheIntroDb("""{"credits":[{"start_ms":2400000,"end_ms":null}]}""", Span.CREDITS)!!
        assertEquals(Intro(2400.0, Double.POSITIVE_INFINITY, Span.CREDITS), toEnd)
        // No start is no credits: they can't begin the film.
        assertNull(parseTheIntroDb("""{"credits":[{"start_ms":null,"end_ms":5000}]}""", Span.CREDITS))
        val before = parseIntroDb("""{"outro":{"start_sec":2400,"end_sec":2500}}""", Span.CREDITS)!!
        assertEquals(toEnd, skipAt(listOf(toEnd), 2410.0, 2600.0, next = true))
        assertNull(skipAt(listOf(toEnd), 2410.0, 2600.0, next = false))
        // A scene after them: worth skipping to in a film too.
        assertFalse(before.toTheEnd(2600.0))
        assertEquals(before, skipAt(listOf(before), 2410.0, 2600.0, next = false))
        // Not over the last line before them, and never in the first half: that is a wrong time.
        assertNull(skipAt(listOf(before), 2399.0, 2600.0, next = true))
        assertNull(skipAt(listOf(before), 2410.0, 6000.0, next = true))
        val intro = Intro(60.0, 90.0)
        assertEquals(intro, skipAt(listOf(intro, before), 58.5, 2600.0, next = false))
    }

    private fun el(id: Long, vararg inside: ByteArray): ByteArray {
        val body = inside.fold(ByteArray(0)) { a, b -> a + b }
        val name = (7 downTo 0).map { (id shr (it * 8)).toByte() }.dropWhile { it == 0.toByte() }.toByteArray()
        // Sizes in two bytes: 0x4000 marks them.
        return name + byteArrayOf((0x40 or (body.size shr 8)).toByte(), body.size.toByte()) + body
    }

    private fun num(n: Long) = (7 downTo 0).map { (n shr (it * 8)).toByte() }.toByteArray()

    private fun chapter(seconds: Long, name: String?) =
        el(0xB6, el(0x91, num(seconds * 1_000_000_000)), if (name == null) ByteArray(0) else el(0x80, el(0x85, name.toByteArray())))

    @Test fun chaptersFromTheHeadOfAMatroskaFile() {
        val chapters = el(0x1043A770, el(0x45B9, chapter(0, "Opening"), chapter(95, null), chapter(1300, "Épilogue")))
        // A segment that doesn't say its size, as a stream's does, with other things before and film after.
        val head = el(0x1A45DFA3, num(1)) + byteArrayOf(0x18, 0x53, 0x80.toByte(), 0x67, 0x01, -1, -1, -1, -1, -1, -1, -1) +
            el(0x1549A966, num(5)) + chapters + el(0x1F43B675, num(9))
        assertEquals(listOf(Chapter(0.0, "Opening"), Chapter(95.0, "Chapter 2"), Chapter(1300.0, "Épilogue")), matroskaChapters(head))
        assertEquals("Chapter 2", chapterAt(matroskaChapters(head), 200.0)!!.name)
        // Cut short, no chapters, one alone, and not a Matroska file at all.
        assertTrue(matroskaChapters(head.copyOf(head.size - 60)).isEmpty())
        assertTrue(matroskaChapters(el(0x18538067, el(0x1549A966, num(5)))).isEmpty())
        assertTrue(matroskaChapters(el(0x18538067, el(0x1043A770, el(0x45B9, chapter(0, "All"))))).isEmpty())
        assertTrue(matroskaChapters("not a film".toByteArray()).isEmpty())
        assertTrue(matroskaChapters(ByteArray(64)).isEmpty())
    }

    @Test fun soundsAreLeftOut() {
        assertEquals("Come in.", withoutSounds("[door creaks]\nJOHN: Come in."))
        assertEquals("- Who is it?\n- Me.", withoutSounds("- MAN 2: Who is it?\n- (sighs) Me."))
        assertNull(withoutSounds("[tense music\ncontinues]"))
        assertNull(withoutSounds("♪ ♪"))
        // Words of the film: a time, a word and a colon, a song's lines.
        assertEquals("It's 10:30.\nNote: run.", withoutSounds("It's 10:30.\nNote: run."))
        assertEquals("♪ Hello darkness ♪", withoutSounds("♪ Hello darkness ♪"))
    }

    @Test fun contentGuideByVotes() {
        val json = """{"parentsGuide":[
            {"category":"SEXUAL_CONTENT","severityBreakdowns":[{"severityLevel":"none","voteCount":90},{"severityLevel":"mild","voteCount":20}]},
            {"category":"PROFANITY","severityBreakdowns":[{"severityLevel":"mild","voteCount":30},{"severityLevel":"moderate","voteCount":9}]},
            {"category":"VIOLENCE","severityBreakdowns":[{"severityLevel":"moderate","voteCount":3},{"severityLevel":"severe","voteCount":80}]},
            {"category":"ALCOHOL_DRUGS","severityBreakdowns":[{"severityLevel":"severe","voteCount":2}]},
            {"category":"NEW_ONE","severityBreakdowns":[{"severityLevel":"severe","voteCount":200}]}]}"""
        assertEquals(listOf(ContentWarning("Violence", 3), ContentWarning("Strong language", 1)), parseContentGuide(json))
        assertEquals("Severe", parseContentGuide(json)[0].word)
        assertTrue(parseContentGuide("{}").isEmpty())
    }
}
