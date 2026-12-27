package com.torrentviewer.core

private val IN_BRACKETS = Regex("""\[[^\]]*]|\([^)]*\)|（[^）]*）|【[^】]*】""")
/** "JOHN:" or "- MAN 2:" at the head of a line; "Note:" and "10:30" are words of the film. */
private val SPEAKER = Regex("""^(\s*-?\s*)\p{Lu}[\p{Lu}\d .'’#-]*\p{Lu}[\p{Lu}\d .'’#-]*:\s*""")
private val NOTHING = Regex("""^[\s\-–—♪♫#*.]*$""")

/** A subtitle without what is there for those who can't hear: "[door creaks]", "(sighs)", "JOHN:". Null when nothing else was in it. */
fun withoutSounds(text: String): String? =
    text.replace(IN_BRACKETS, "").lines()
        .map { it.replace(SPEAKER, "$1").replace(Regex(" {2,}"), " ").trim() }
        .filterNot { NOTHING.matches(it) }
        .joinToString("\n").ifEmpty { null }
