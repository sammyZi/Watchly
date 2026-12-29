package com.torrentviewer.core

import org.json.JSONObject
import java.io.Closeable
import java.io.IOException
import java.io.InputStream
import java.net.InetSocketAddress
import java.net.Socket
import java.net.URI
import java.net.URLDecoder
import java.net.URLEncoder
import java.security.MessageDigest
import java.security.SecureRandom
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

/** What a TV is found by once its address has changed: its [RemoteTv.id] is in the name it gives there. */
const val REMOTE_SERVICE = "_watchly-tv._tcp"
fun remoteServiceName(id: String) = "Watchly-$id"

/** Tried first, so a phone finds a TV where it left it; any other when this is taken. */
const val REMOTE_PORT = 6891

/** A TV this phone is a remote for, or is asked to be. [key] is the two's own, read off the TV's screen. */
data class RemoteTv(val id: String, val name: String, val host: String, val port: Int, val key: String)

private val LAN = Regex("""^(?:10\.\d{1,3}|192\.168|172\.(?:1[6-9]|2\d|3[01]))\.\d{1,3}\.\d{1,3}$""")

/** `watchly://tv-remote?…` as the TV's page makes it, but for the key: the page's script puts that at the end. */
fun remoteLink(id: String, name: String, host: String, port: Int) =
    "watchly://tv-remote?at=$host:$port&id=$id&name=${URLEncoder.encode(name, "UTF-8")}&key="

/** The TV such a link names; null for one that isn't whole, or isn't on a home network. Any web page can send one. */
fun remoteTv(link: String): RemoteTv? {
    val parts = runCatching { URI(link).rawQuery }.getOrNull()?.split('&') ?: return null
    fun part(name: String) = parts.firstOrNull { it.startsWith("$name=") }?.substringAfter('=')?.let { runCatching { URLDecoder.decode(it, "UTF-8") }.getOrNull() }
    val at = part("at") ?: return null
    val host = at.substringBefore(':').takeIf(LAN::matches) ?: return null
    val port = at.substringAfter(':').toIntOrNull()?.takeIf { it in 1..65535 } ?: return null
    val key = part("key")?.takeIf { Regex("[0-9a-f]{32}").matches(it) } ?: return null
    val id = part("id")?.takeIf { Regex("[0-9a-f]{16}").matches(it) } ?: return null
    return RemoteTv(id, part("name").orEmpty().trim().take(60).ifEmpty { "TV" }, host, port, key)
}

/** The TV whose code the app's own scanner read: its page's address, with the key and the id after the #. Its name comes later. */
fun remoteScan(text: String): RemoteTv? {
    val (host, port, key, id) = Regex("""http://([\d.]+):(\d{1,5})/r#([0-9a-f]{32})([0-9a-f]{16})""").matchEntire(text.trim())?.destructured ?: return null
    return remoteTv(remoteLink(id, "", host, port.toIntOrNull() ?: 0) + key)
}

/** [bytes] random bytes, in hex: a pairing key (16), a TV's id (8). */
fun remoteSecret(bytes: Int) = hex(ByteArray(bytes).also(SecureRandom()::nextBytes))

/** Which pairing a phone means, told to the TV in the clear: nothing of the key can be had from it. */
fun remoteKeyId(key: String) = hex(MessageDigest.getInstance("SHA-256").digest("id:$key".toByteArray())).take(16)

/** The TV answered, and has no pairing by this phone's key: it was removed there. */
class NotPaired : IOException("Not paired")

/**
 * The line between the phone and the TV it is a remote for: JSON both ways over the home network, each message a line
 * sealed with a key made for this connection alone, out of the pairing key and a number from each side. So a key press
 * or a password typed on the phone can't be read, made up, or played back later. Messages are counted for the last:
 * one repeated, dropped or out of order ends the connection.
 */
class RemoteLink private constructor(private val socket: Socket, private val sending: ByteArray, private val reading: ByteArray) : Closeable {
    private var sent = 0L
    private var got = 0L

    @Synchronized
    fun send(message: JSONObject) {
        val line = seal(sending, "${sent++}:$message") + "\n"
        socket.getOutputStream().run {
            write(line.toByteArray())
            flush()
        }
    }

    /** The next message; waits for it. IOException once the line is gone, silent for too long, or not to be trusted. */
    fun read(): JSONObject {
        val text = unseal(reading, readLine(socket.getInputStream(), MOST)) ?: throw IOException("Not from the other side")
        if (text.substringBefore(':').toLongOrNull() != got++) throw IOException("Out of order")
        return runCatching { JSONObject(text.substringAfter(':')) }.getOrElse { throw IOException("Not a message") }
    }

    override fun close() {
        runCatching { socket.close() }
    }

    companion object {
        private const val HELLO = "WATCHLY1"
        private const val MOST = 64 * 1024

        /** The phone's side: on the line with [tv], or an IOException. [quiet]: how long the TV may say nothing. */
        fun call(tv: RemoteTv, quiet: Int): RemoteLink {
            val socket = Socket()
            try {
                socket.tcpNoDelay = true
                socket.connect(InetSocketAddress(tv.host, tv.port), 3000)
                socket.soTimeout = quiet
                val mine = remoteSecret(16)
                socket.getOutputStream().run {
                    write("$HELLO ${remoteKeyId(tv.key)} $mine\n".toByteArray())
                    flush()
                }
                val theirs = readLine(socket.getInputStream(), 64)
                if (theirs == "no") throw NotPaired()
                if (theirs.length != 32) throw IOException("Not a Watchly TV")
                return RemoteLink(socket, session(tv.key, mine, theirs, "phone"), session(tv.key, mine, theirs, "tv"))
            } catch (e: Exception) {
                runCatching { socket.close() }
                throw e as? IOException ?: IOException(e)
            }
        }

        /**
         * The TV's side: [first] is the line a caller opened with, [keyFor] the pairing key by its [remoteKeyId].
         * Null when it is no phone of ours. Nothing is proved until a message has been [read].
         */
        fun answer(socket: Socket, first: String, keyFor: (String) -> String?): RemoteLink? {
            val parts = first.split(' ')
            if (parts.size != 3 || parts[0] != HELLO || parts[2].length != 32) return null
            val out = socket.getOutputStream()
            val key = keyFor(parts[1])
            if (key == null) {
                out.write("no\n".toByteArray())
                out.flush()
                return null
            }
            val mine = remoteSecret(16)
            out.write("$mine\n".toByteArray())
            out.flush()
            return RemoteLink(socket, session(key, parts[2], mine, "tv"), session(key, parts[2], mine, "phone"))
        }

        private fun session(key: String, phone: String, tv: String, from: String): ByteArray =
            Mac.getInstance("HmacSHA256").apply { init(SecretKeySpec(hex(key), "HmacSHA256")) }.doFinal("$phone:$tv:$from".toByteArray())

        /** One line, without its end; IOException past [most] characters or when the other side has gone. */
        fun readLine(input: InputStream, most: Int): String {
            val line = StringBuilder()
            while (true) {
                val b = input.read()
                if (b < 0) throw IOException("Closed")
                if (b == '\n'.code) return line.toString().trimEnd('\r')
                if (line.length >= most) throw IOException("Too long")
                line.append(b.toChar())
            }
        }
    }
}
