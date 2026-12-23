package com.torrentviewer.core

import okhttp3.Dns
import org.junit.Assert.assertEquals
import org.junit.Test
import java.net.InetAddress

class RoutesTest {
    private val v6 = InetAddress.getByName("2001:db8::1")
    private val v4 = InetAddress.getByName("192.0.2.1")
    private var clock = 0L

    private fun routes(vararg all: InetAddress) = Routes(object : Dns { override fun lookup(hostname: String) = all.toList() }) { clock }

    @Test fun ipv6IsLeftOutForAWhileOnceItFails() {
        val r = routes(v6, v4)
        assertEquals(listOf(v6, v4), r.lookup("a"))
        r.failed(v6)
        assertEquals(listOf(v4), r.lookup("a"))
        clock += Routes.IPV4_ONLY_NS + 1
        assertEquals(listOf(v6, v4), r.lookup("a"))
    }

    @Test fun ipv6ComesBackWhenIpv4FailsToo() {
        val r = routes(v6, v4)
        r.failed(v6)
        r.failed(v4)
        assertEquals(listOf(v6, v4), r.lookup("a"))
    }

    @Test fun aHostWithIpv6AloneKeepsIt() {
        val r = routes(v6)
        r.failed(v6)
        assertEquals(listOf(v6), r.lookup("a"))
    }
}
