package es.radioemblema.android.bridge

import android.net.LocalSocket
import android.net.LocalSocketAddress
import android.os.Handler
import android.os.Looper
import android.util.Log
import java.io.IOException
import java.io.OutputStream
import java.util.concurrent.atomic.AtomicBoolean

/**
 * Cliente del canal de control con el motor C#. Conecta a un socket Unix de espacio abstracto creado por C#,
 * se autentica con el testigo recibido por JNI y entrega cada mensaje en el hilo principal de Android.
 *
 * - Reconexión automática con espera exponencial (0,25 s → 5 s) mientras el canal esté activo.
 * - Los envíos se serializan con un candado; si no hay conexión el mensaje se descarta (el estado se reenvía al
 *   reconectar mediante [Listener.onConnected]).
 * - El hilo lector es un hilo de fondo propio: sigue funcionando con la pantalla apagada aunque Godot esté pausado.
 *
 * @param socketName nombre del socket abstracto (sin el byte nulo inicial).
 * @param token testigo de [BridgeProtocol.TOKEN_BYTES] bytes.
 * @param listener receptor de mensajes (se llama en el hilo principal).
 */
class BridgeClient(
    private val socketName: String,
    private val token: ByteArray,
    private val listener: Listener,
) {
    /** Receptor de eventos del canal. Todas las llamadas llegan en el hilo principal. */
    interface Listener {
        /** Conexión autenticada (también tras cada reconexión). */
        fun onConnected(client: BridgeClient)

        /** Mensaje recibido de C#. */
        fun onMessage(client: BridgeClient, message: FrameReader)

        /** Conexión perdida; se reintentará automáticamente. */
        fun onDisconnected(client: BridgeClient)
    }

    private val mainHandler = Handler(Looper.getMainLooper())
    private val running = AtomicBoolean(false)
    private val sendLock = Any()
    @Volatile private var socket: LocalSocket? = null
    @Volatile private var output: OutputStream? = null
    private var thread: Thread? = null

    init {
        require(token.size == BridgeProtocol.TOKEN_BYTES) { "El testigo debe tener ${BridgeProtocol.TOKEN_BYTES} bytes" }
        require(socketName.isNotBlank() && socketName.length <= 100) { "Nombre de socket no válido" }
    }

    /** Indica si hay una conexión autenticada. */
    val isConnected: Boolean get() = output != null

    /** Arranca el hilo de conexión (idempotente). */
    fun start() {
        if (!running.compareAndSet(false, true)) return
        thread = Thread(::runLoop, "RadioEmblema-Bridge").apply {
            isDaemon = true
            start()
        }
    }

    /** Cierra la conexión y detiene los reintentos (idempotente). */
    fun stop() {
        if (!running.compareAndSet(true, false)) return
        closeSocket()
        thread?.interrupt()
        thread = null
    }

    /**
     * Envía una trama. Es seguro desde cualquier hilo.
     * @return `true` si se escribió; `false` si no había conexión o falló la escritura.
     */
    fun send(frame: ByteArray): Boolean {
        synchronized(sendLock) {
            val out = output ?: return false
            return try {
                out.write(frame)
                out.flush()
                true
            } catch (e: IOException) {
                Log.w(TAG, "Fallo al enviar al motor: ${e.message}")
                closeSocket()
                false
            }
        }
    }

    private fun runLoop() {
        var delayMs = INITIAL_DELAY_MS
        while (running.get()) {
            try {
                val s = LocalSocket()
                s.connect(LocalSocketAddress(socketName, LocalSocketAddress.Namespace.ABSTRACT))
                socket = s
                val out = s.outputStream
                out.write(FrameWriter(BridgeProtocol.HELLO).u16(BridgeProtocol.VERSION).bytes(token).build())
                out.flush()
                val input = s.inputStream
                val ack = FrameReader.read(input) ?: throw IOException("El motor cerró la conexión en el saludo")
                if (ack.type != BridgeProtocol.HELLO_ACK || ack.u16() != BridgeProtocol.VERSION) {
                    throw IOException("Saludo rechazado por el motor")
                }

                synchronized(sendLock) { output = out }
                delayMs = INITIAL_DELAY_MS
                mainHandler.post { listener.onConnected(this) }
                while (running.get()) {
                    val message = FrameReader.read(input) ?: break
                    mainHandler.post {
                        try {
                            listener.onMessage(this, message)
                        } catch (e: RuntimeException) {
                            Log.e(TAG, "Error al procesar el mensaje 0x${message.type.toString(16)}", e)
                        }
                    }
                }
            } catch (e: IOException) {
                if (running.get()) Log.i(TAG, "Canal de control no disponible: ${e.message}")
            } finally {
                val wasConnected = output != null
                closeSocket()
                if (wasConnected) mainHandler.post { listener.onDisconnected(this) }
            }

            if (!running.get()) break
            try {
                Thread.sleep(delayMs)
            } catch (_: InterruptedException) {
                break
            }
            delayMs = (delayMs * 2).coerceAtMost(MAX_DELAY_MS)
        }
    }

    private fun closeSocket() {
        synchronized(sendLock) { output = null }
        val s = socket
        socket = null
        try {
            s?.shutdownInput()
        } catch (_: IOException) {
        }
        try {
            s?.close()
        } catch (_: IOException) {
        }
    }

    private companion object {
        const val TAG = "RadioEmblema"
        const val INITIAL_DELAY_MS = 250L
        const val MAX_DELAY_MS = 5_000L
    }
}
