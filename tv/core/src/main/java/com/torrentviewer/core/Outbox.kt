package com.torrentviewer.core

import android.util.Log
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import org.json.JSONArray
import org.json.JSONObject

/**
 * What an account hasn't been told yet, per profile and on disk under [key]: a title taken off My List or
 * unticked with no network was never sent, and the next pull put it back. Sent in order by [send].
 */
internal class Outbox(private val key: String, private val send: suspend (JSONObject, String) -> Unit) {
    private val turn = Mutex()
    /** The guest's: nothing of a guest is kept. */
    private var guests = emptyList<String>()
    private var refusals = 0

    @Synchronized private fun rows(owner: String): List<String> =
        if (owner == GUEST.id) guests
        else runCatching { JSONArray(Kv.getFor(owner, key) ?: "[]").let { a -> List(a.length()) { a.getString(it) } } }.getOrDefault(emptyList())

    @Synchronized private fun change(owner: String, next: (List<String>) -> List<String>) {
        val rows = next(rows(owner))
        if (owner == GUEST.id) guests = rows else Kv.setFor(owner, key, JSONArray(rows).toString())
    }

    fun add(owner: String, row: JSONObject) = change(owner) { it + row.toString() }

    fun clear(owner: String) = change(owner) { emptyList() }

    /** Throws when the service can't be reached or is busy: the rest waits for the next time. */
    suspend fun flush(owner: String) = turn.withLock {
        while (true) {
            val row = rows(owner).firstOrNull() ?: break
            try {
                send(JSONObject(row), owner)
            } catch (e: HttpException) {
                // A change it can't take must not hold back the others for good: refused, or five times an error of its own.
                val refused = e.code in 400..499 && e.code !in setOf(401, 408, 429)
                if (!refused && (e.code < 500 || ++refusals < 5)) throw e
                Log.w(key, "dropped a change it refused: ${e.code}")
            }
            refusals = 0
            // Cleared meanwhile, by a sign-out: nothing to drop.
            change(owner) { it.drop(1) }
        }
    }
}
