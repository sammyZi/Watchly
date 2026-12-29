package com.torrentviewer.core

import java.io.Closeable
import java.io.IOException
import java.math.BigInteger
import java.net.InetSocketAddress
import java.net.Socket
import java.security.MessageDigest
import java.security.SecureRandom
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

/**
 * Pairing with a TV found on the network: the TV shows four digits, and typing them on the phone gives the two a key.
 * The digits never cross the network, nor anything they could be worked out from. Each side raises a number made of the
 * digits to a secret power (SPEKE), and only the same digits end in the same key: so one listening learns nothing, and
 * one guessing gets a guess for each time it asks, which the TV counts.
 */
class RemoteAsk(private val host: String, private val port: Int, private val id: String) : Closeable {
    private val socket = Socket()

    /** Has the TV show its digits, to [name]. IOException when it can't be reached or won't. Closing this ends the wait. */
    fun open(name: String) {
        socket.tcpNoDelay = true
        socket.connect(InetSocketAddress(host, port), 3000)
        socket.soTimeout = 8000
        socket.say("$HELLO ${hex(name.take(40).toByteArray())}")
        if (socket.hear() != "code") throw IOException("The TV is busy")
    }

    /** The pairing key [code] gives; null when those aren't the digits, and others may be tried. IOException when it's over. */
    fun tryCode(code: String): String? {
        val secret = secret()
        val mine = base(code, id).modPow(secret, P)
        socket.say(mine.toString(16))
        val theirs = number(socket.hear())
        val shared = shared(theirs.modPow(secret, P), mine, theirs)
        socket.say(proof(shared, "phone"))
        return when (socket.hear()) {
            proof(shared, "tv") -> proof(shared, "key").take(32)
            "no" -> null
            else -> throw IOException("The TV gave up")
        }
    }

    override fun close() {
        runCatching { socket.close() }
    }

    companion object {
        private const val HELLO = "WATCHLYPAIR"
        /** How often the digits may be mistyped before they are taken down. */
        private const val TRIES = 3
        private const val PATIENCE_MS = 120_000

        /** What the phone calls itself, when [first], the line a caller opened with, asks to be paired; null when it doesn't. */
        fun name(first: String): String? = first.split(' ').takeIf { it.size == 2 && it[0] == HELLO && Regex("([0-9a-f]{2})*").matches(it[1]) }
            ?.let { String(hex(it[1])).filterNot(Char::isISOControl).trim().take(40).ifEmpty { "Phone" } }

        /** The TV's side, its [code] on the screen meanwhile. [onKey] has the key before the phone does; [onWrong], each miss. */
        fun answer(socket: Socket, id: String, code: String, onWrong: () -> Unit, onKey: (String) -> Unit) {
            socket.soTimeout = PATIENCE_MS
            socket.say("code")
            repeat(TRIES) { n ->
                val theirs = number(socket.hear())
                val secret = secret()
                val mine = base(code, id).modPow(secret, P)
                socket.say(mine.toString(16))
                val shared = shared(theirs.modPow(secret, P), theirs, mine)
                if (MessageDigest.isEqual(socket.hear().toByteArray(), proof(shared, "phone").toByteArray())) {
                    onKey(proof(shared, "key").take(32))
                    return socket.say(proof(shared, "tv"))
                }
                onWrong()
                socket.say(if (n < TRIES - 1) "no" else "over")
            }
        }

        /** RFC 3526's 2048-bit prime. */
        internal val P = BigInteger(
            "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74020BBEA63B139B22514A08798E3404DD" +
                "EF9519B3CD3A431B302B0A6DF25F14374FE1356D6D51C245E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7ED" +
                "EE386BFB5A899FA5AE9F24117C4B1FE649286651ECE45B3DC2007CB8A163BF0598DA48361C55D39A69163FA8FD24CF5F" +
                "83655D23DCA3AD961C62F356208552BB9ED529077096966D670C354E4ABC9804F1746C08CA18217C32905E462E36CE3B" +
                "E39E772C180E86039B2783A2EC07A28FB5C55DF06F4C52C9DE2BCBF6955817183995497CEA956AE515D2261898FA0510" +
                "15728E5A8AACAA68FFFFFFFFFFFFFFFF",
            16,
        )

        private fun secret() = BigInteger(256, SecureRandom())

        /** Squared, so all of them are in the one large group. */
        private fun base(code: String, id: String) = BigInteger(1, MessageDigest.getInstance("SHA-512").digest("watchly:$id:$code".toByteArray())).modPow(BigInteger.valueOf(2), P)

        /** The other side's number: not one of the few that give the same key whatever the digits are. */
        private fun number(text: String): BigInteger = (runCatching { BigInteger(text, 16) }.getOrNull() ?: throw IOException("Not a number"))
            .also { if (it <= BigInteger.ONE || it >= P - BigInteger.ONE) throw IOException("Not a number to use") }

        private fun shared(secret: BigInteger, phone: BigInteger, tv: BigInteger) =
            MessageDigest.getInstance("SHA-256").digest("${phone.toString(16)}:${tv.toString(16)}:${secret.toString(16)}".toByteArray())

        private fun proof(shared: ByteArray, whose: String) = hex(Mac.getInstance("HmacSHA256").apply { init(SecretKeySpec(shared, "HmacSHA256")) }.doFinal(whose.toByteArray()))

        private fun Socket.say(line: String) = getOutputStream().run {
            write("$line\n".toByteArray())
            flush()
        }

        private fun Socket.hear() = RemoteLink.readLine(getInputStream(), 600)
    }
}
