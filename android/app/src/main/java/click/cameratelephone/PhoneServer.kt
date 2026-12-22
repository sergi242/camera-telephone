package click.cameratelephone

import android.util.Log
import org.json.JSONException
import org.json.JSONObject
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.IOException
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.security.MessageDigest
import java.security.SecureRandom
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec
import kotlin.concurrent.thread

/** Côté téléphone du protocole décrit dans PROTOCOLE.md. Les rappels arrivent sur des fils réseau. */
class PhoneServer(
    private val id: String,
    private val name: String,
    private val code: () -> String,
    private val state: () -> JSONObject,
    private val onControl: (JSONObject) -> Unit,
    private val onPeer: (String?) -> Unit,
    private val onError: (String) -> Unit,
) {
    private class Frame(val turns: Int, val jpeg: ByteArray)

    private inner class Client(val socket: Socket) {
        val output = DataOutputStream(socket.getOutputStream().buffered(64 * 1024))
        val monitor = Object()
        var pending: Frame? = null
        var closed = false

        fun offer(frame: Frame) = synchronized(monitor) {
            pending = frame // l'image précédente non partie est abandonnée
            monitor.notifyAll()
        }

        fun send(type: Int, body: ByteArray, turns: Int? = null) = synchronized(output) {
            output.writeInt(1 + body.size + if (turns != null) 1 else 0)
            output.writeByte(type)
            if (turns != null) output.writeByte(turns)
            output.write(body)
            output.flush()
        }

        fun send(type: Int, json: JSONObject) = send(type, json.toString().toByteArray())

        fun close() {
            synchronized(monitor) { closed = true; monitor.notifyAll() }
            try { socket.close() } catch (_: IOException) { }
        }

        fun writeFrames() {
            try {
                while (true) {
                    val frame = synchronized(monitor) {
                        while (pending == null && !closed) monitor.wait()
                        if (closed) return
                        pending!!.also { pending = null }
                    }
                    send(FRAME, frame.jpeg, frame.turns)
                }
            } catch (_: IOException) {
                close()
            }
        }
    }

    private val lock = Any()
    private var listener: ServerSocket? = null
    private var active: Client? = null
    private var failures = 0
    private var lockedUntil = 0L

    val connected: Boolean get() = synchronized(lock) { active != null }

    fun start() {
        synchronized(lock) {
            if (listener != null) return
            val socket = ServerSocket()
            listener = socket
            thread(name = "ecoute", isDaemon = true) { listen(socket) }
        }
    }

    fun stop() {
        val client = synchronized(lock) {
            listener?.let { try { it.close() } catch (_: IOException) { } }
            listener = null
            active
        }
        client?.close()
    }

    fun disconnect() { synchronized(lock) { active }?.close() }

    fun sendFrame(turns: Int, jpeg: ByteArray) {
        synchronized(lock) { active }?.offer(Frame(turns, jpeg))
    }

    /** À appeler hors du fil principal. */
    fun sendState() {
        val client = synchronized(lock) { active } ?: return
        try { client.send(STATE, state()) } catch (_: IOException) { client.close() }
    }

    private fun listen(server: ServerSocket) {
        try {
            server.reuseAddress = true
            server.bind(InetSocketAddress(PORT))
            while (true) {
                val socket = server.accept()
                thread(name = "client", isDaemon = true) { serve(socket) }
            }
        } catch (e: IOException) {
            val unexpected = synchronized(lock) {
                (listener === server).also { if (it) listener = null }
            }
            if (unexpected) onError("Port $PORT indisponible : ${e.message}")
        }
    }

    private fun serve(socket: Socket) {
        var client: Client? = null
        try {
            socket.tcpNoDelay = true
            socket.soTimeout = SILENCE_MS
            socket.sendBufferSize = 256 * 1024 // peu de tampon : moins de retard
            val current = Client(socket).also { client = it }
            val nonce = ByteArray(16).also { SecureRandom().nextBytes(it) }.hex()
            current.send(HELLO, JSONObject()
                .put("v", 1).put("id", id).put("name", name).put("os", "android").put("nonce", nonce))

            // Laisse le temps de taper le code sur le PC.
            socket.soTimeout = PAIRING_MS
            val input = DataInputStream(socket.getInputStream().buffered())
            val (type, body) = read(input)
            if (type != AUTH) return
            val auth = JSONObject(String(body))
            val refusal = check(nonce, auth.optString("mac"))
            current.send(RESULT, JSONObject().put("ok", refusal == null).put("error", refusal ?: ""))
            if (refusal != null) return
            socket.soTimeout = SILENCE_MS

            synchronized(lock) {
                if (listener == null) return
                active.also { active = current }
            }?.close()
            onPeer(auth.optString("name", "PC").take(40))
            current.send(STATE, state())
            thread(name = "images", isDaemon = true) { current.writeFrames() }
            while (true) {
                val (kind, content) = read(input)
                when (kind) {
                    CONTROL -> onControl(JSONObject(String(content)))
                    PING -> current.send(PING, ByteArray(0))
                }
            }
        } catch (e: IOException) {
            Log.i("PhoneServer", "Liaison fermée : ${e.message}")
        } catch (e: JSONException) {
            Log.w("PhoneServer", "Message illisible", e)
        } finally {
            client?.close() ?: socket.close()
            val wasActive = synchronized(lock) {
                (client != null && active === client).also { if (it) active = null }
            }
            if (wasActive) onPeer(null)
        }
    }

    private fun check(nonce: String, given: String): String? {
        val mac = Mac.getInstance("HmacSHA256")
        mac.init(SecretKeySpec(code().toByteArray(), "HmacSHA256"))
        val expected = mac.doFinal(nonce.toByteArray()).hex()
        synchronized(lock) {
            val now = System.currentTimeMillis()
            if (now < lockedUntil) return "locked"
            if (MessageDigest.isEqual(expected.toByteArray(), given.toByteArray())) {
                failures = 0
                return null
            }
            if (++failures >= 5) {
                failures = 0
                lockedUntil = now + 30_000
            }
            return "code"
        }
    }

    private fun read(input: DataInputStream): Pair<Int, ByteArray> {
        val length = input.readInt()
        if (length !in 1..4096) throw IOException("longueur $length refusée")
        val type = input.readUnsignedByte()
        return type to ByteArray(length - 1).also { input.readFully(it) }
    }

    private fun ByteArray.hex() = joinToString("") { "%02x".format(it) }

    companion object {
        const val PORT = 4848
        private const val SILENCE_MS = 8_000
        private const val PAIRING_MS = 120_000
        private const val HELLO = 1
        private const val AUTH = 2
        private const val RESULT = 3
        private const val FRAME = 4
        private const val CONTROL = 5
        private const val STATE = 6
        private const val PING = 7
    }
}
