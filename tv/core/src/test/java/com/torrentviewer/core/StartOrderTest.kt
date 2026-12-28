package com.torrentviewer.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.util.jar.JarFile

/**
 * Whichever class the app happens to touch first must come up. Two whose starting values need each other work in one
 * order and are null in the other: SOUNDS and EqPreset closed the app on every launch, with every other test passing.
 */
class StartOrderTest {
    /** Loads the app's own classes afresh, so none has been started by an earlier test. */
    private class Fresh : ClassLoader(StartOrderTest::class.java.classLoader) {
        override fun loadClass(name: String, resolve: Boolean): Class<*> {
            if (!name.startsWith("com.torrentviewer.core.")) return super.loadClass(name, resolve)
            return findLoadedClass(name) ?: getResourceAsStream(name.replace('.', '/') + ".class")?.use { it.readBytes() }
                ?.let { defineClass(name, it, 0, it.size) } ?: throw ClassNotFoundException(name)
        }
    }

    @Test fun everyClassCanBeTheFirst() {
        val from = File(EqPreset::class.java.protectionDomain.codeSource.location.toURI())
        val files = if (from.isDirectory) from.walk().filter { it.isFile }.map { it.relativeTo(from).invariantSeparatorsPath }.toList()
            else JarFile(from).use { jar -> jar.entries().asSequence().map { it.name }.toList() }
        val names = files.filter { it.startsWith("com/torrentviewer/core/") && it.endsWith(".class") }.map { it.removeSuffix(".class").replace('/', '.') }
        assertTrue("classes found: ${names.size}", names.size > 100)
        // TorrentStream needs the engine's own library, which is built for phones and TVs, not for the PC running this.
        val broken = names.filterNot { it.startsWith("com.torrentviewer.core.TorrentStream") }.mapNotNull { name ->
            val e = runCatching { Class.forName(name, true, Fresh()) }.exceptionOrNull() ?: return@mapNotNull null
            "$name: ${generateSequence(e) { it.cause }.last().let { "$it at ${it.stackTrace.firstOrNull { s -> "torrentviewer" in s.className }}" }}"
        }
        assertEquals("", broken.joinToString("\n"))
    }

    @Test fun aPageStayedOnFetchesMoreAndOnlyThenOnMobileData() {
        val mb = 1024L * 1024
        assertEquals(8 * mb, warmHead(metered = false, stayed = false, spent = true))
        assertEquals(24 * mb, warmHead(metered = false, stayed = true, spent = false))
        assertEquals(0L, warmHead(metered = true, stayed = false, spent = true))
        assertEquals(8 * mb, warmHead(metered = true, stayed = true, spent = true))
        assertEquals(0L, warmHead(metered = true, stayed = true, spent = false))
    }
}
