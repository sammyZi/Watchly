package com.torrentviewer.core

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Test
import java.io.IOException
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.util.concurrent.CompletableFuture

class RemoteLinkTest {
    private val key = "00112233445566778899aabbccddeeff"

    /** A phone calling with [phoneKey], and what the TV that knows [key] makes of it. */
    private fun <T> meet(phoneKey: String, test: (phone: RemoteLink, tv: RemoteLink, wire: Socket) -> T): T =
        ServerSocket(0, 1, InetAddress.getByName("127.0.0.1")).use { server ->
            val tv = CompletableFuture.supplyAsync {
                val s = server.accept().apply { soTimeout = 3000 }
                RemoteLink.answer(s, RemoteLink.readLine(s.getInputStream(), 200)) { id -> key.takeIf { remoteKeyId(it) == id } } to s
            }
            RemoteLink.call(RemoteTv("0011223344556677", "TV", "127.0.0.1", server.localPort, phoneKey), 3000).use { phone ->
                val (link, wire) = tv.get()
                link!!.use { test(phone, it, wire) }
            }
        }

    @Test fun messagesGoBothWays() = meet(key) { phone, tv, _ ->
        phone.send(JSONObject().put("t", "text").put("v", "日本 \"x\"\nline"))
        phone.send(JSONObject().put("t", "key"))
        assertEquals("日本 \"x\"\nline", tv.read().getString("v"))
        assertEquals("key", tv.read().getString("t"))
        tv.send(JSONObject().put("name", "BRAVIA"))
        assertEquals("BRAVIA", phone.read().getString("name"))
    }

    @Test fun aPhoneTheTvDoesNotKnowIsTurnedAway() {
        assertThrows(NotPaired::class.java) { meet("ffeeddccbbaa99887766554433221100") { _, _, _ -> } }
    }

    @Test fun aLineNotSealedByThePhoneEndsIt() {
        ServerSocket(0, 1, InetAddress.getByName("127.0.0.1")).use { server ->
            val phone = Socket("127.0.0.1", server.localPort)
            // Knows which pairing to name, as anyone listening would, but not its key.
            phone.getOutputStream().write("WATCHLY1 ${remoteKeyId(key)} ${"0".repeat(32)}\n${"ab".repeat(40)}\n".toByteArray())
            val s = server.accept().apply { soTimeout = 3000 }
            val tv = RemoteLink.answer(s, RemoteLink.readLine(s.getInputStream(), 200)) { key }!!
            assertThrows(IOException::class.java) { tv.read() }
            phone.close()
            tv.close()
        }
    }

    /** The keys phone and TV end with for the codes [typed], the TV showing 4821; the TV's is null when it gave none. */
    private fun pair(vararg typed: String): Pair<List<String?>, String?> = ServerSocket(0, 1, InetAddress.getByName("127.0.0.1")).use { server ->
        val id = "0011223344556677"
        val tv = CompletableFuture.supplyAsync {
            var key: String? = null
            server.accept().use { s ->
                assertEquals("Sam's phone", RemoteAsk.name(RemoteLink.readLine(s.getInputStream(), 512)))
                runCatching { RemoteAsk.answer(s, id, "4821", onWrong = {}, onKey = { key = it }) }
            }
            key
        }
        RemoteAsk("127.0.0.1", server.localPort, id).use { phone ->
            phone.open("Sam's phone")
            typed.map { phone.tryCode(it) } to tv.get()
        }
    }

    @Test fun theDigitsOnTheTvGiveBothTheSameKey() {
        val (phone, tv) = pair("1111", "4821")
        assertNull(phone[0])
        assertEquals(32, tv!!.length)
        assertEquals(tv, phone[1])
        // Squares stay in the one large group only if this holds.
        assertEquals(true, RemoteAsk.P.isProbablePrime(40) && RemoteAsk.P.shiftRight(1).isProbablePrime(40))
    }

    @Test fun threeWrongCodesEndIt() {
        assertThrows(IOException::class.java) { pair("1111", "2222", "3333") }
    }

    @Test fun theTvsCodeIsReadByTheAppsOwnScanner() {
        val id = "0011223344556677"
        assertEquals(RemoteTv(id, "TV", "192.168.1.5", 6891, key), remoteScan("http://192.168.1.5:6891/r#$key$id"))
        assertNull(remoteScan("http://8.8.8.8:6891/r#$key$id"))
        assertNull(remoteScan("https://example.com"))
        assertNull(RemoteAsk.name("GET /r HTTP/1.1"))
    }

    @Test fun theTvsLinkIsReadBack() {
        val id = "0011223344556677"
        assertEquals(RemoteTv(id, "Sam's TV & co", "192.168.1.5", 6891, key), remoteTv(remoteLink(id, "Sam's TV & co", "192.168.1.5", 6891) + key))
        // Not on a home network, no key, or a port that is none.
        assertNull(remoteTv(remoteLink(id, "TV", "8.8.8.8", 6891) + key))
        assertNull(remoteTv(remoteLink(id, "TV", "192.168.1.5", 6891)))
        assertNull(remoteTv(remoteLink(id, "TV", "192.168.1.5", 99999) + key))
        assertNull(remoteTv("watchly://tv-remote"))
    }
}
