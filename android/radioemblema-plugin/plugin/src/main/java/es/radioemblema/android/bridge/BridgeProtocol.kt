package es.radioemblema.android.bridge

import java.io.ByteArrayOutputStream
import java.io.EOFException
import java.io.InputStream
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.nio.charset.StandardCharsets

/**
 * Protocolo binario del canal de control entre el plugin Kotlin y el motor C# de RadioEmblema.
 *
 * Por qué un socket y no señales de Godot: con la pantalla apagada Godot detiene su bucle principal y las señales
 * del plugin no se entregan hasta volver a primer plano. El motor de audio C# sigue vivo en sus propios hilos,
 * así que los controles de la pantalla de bloqueo, el foco de audio y los eventos USB viajan por un socket local
 * de espacio abstracto (nombre aleatorio + testigo de 128 bits + comprobación del UID del par en el lado C#).
 *
 * Trama: `u16 longitud` (tipo + carga, little-endian) · `u8 tipo` · carga. Cadenas: `u16 bytes` + UTF-8.
 * Debe coincidir exactamente con `src/Hardware/Android/ControlProtocol.cs`.
 */
object BridgeProtocol {
    /** Versión del protocolo; ambas partes deben coincidir. */
    const val VERSION: Int = 1

    /** Longitud máxima de una trama (tipo + carga). */
    const val MAX_FRAME: Int = 16 * 1024

    /** Longitud del testigo de autenticación. */
    const val TOKEN_BYTES: Int = 16

    // Kotlin → C#
    const val HELLO: Int = 0x01
    const val MEDIA_COMMAND: Int = 0x10
    const val USB_DEVICES: Int = 0x20
    const val USB_ATTACHED: Int = 0x21
    const val USB_DETACHED: Int = 0x22
    const val USB_PERMISSION: Int = 0x23
    const val USB_OPENED: Int = 0x24
    const val SERVICE_STATE: Int = 0x30

    // C# → Kotlin
    const val HELLO_ACK: Int = 0x81
    const val PLAYBACK: Int = 0x90
    const val METADATA: Int = 0x91
    const val STOP_SERVICE: Int = 0x92
    const val USB_LIST_REQUEST: Int = 0xA0
    const val USB_PERMISSION_REQUEST: Int = 0xA1
    const val USB_OPEN_REQUEST: Int = 0xA2
    const val USB_CLOSE: Int = 0xA3
}

/** Órdenes multimedia; los valores coinciden con el enum `MediaCommand` de C#. */
enum class MediaCommand(val code: Int) {
    PLAY(0), PAUSE(1), TOGGLE(2), NEXT(3), PREVIOUS(4), CLOSE(5), DUCK(6), UNDUCK(7), HEADPHONES_UNPLUGGED(8)
}

/** Estado de reproducción; los valores coinciden con el enum `PlaybackState` de C#. */
enum class PlaybackStatus(val code: Int) {
    STOPPED(0), CONNECTING(1), BUFFERING(2), PLAYING(3), PAUSED(4), RECONNECTING(5), ERROR(6);

    /** El usuario espera oír audio en este estado (el servicio debe estar en primer plano). */
    val isActive: Boolean get() = this == CONNECTING || this == BUFFERING || this == PLAYING || this == RECONNECTING

    companion object {
        /** Convierte un código recibido; desconocido → [STOPPED]. */
        fun from(code: Int): PlaybackStatus = entries.firstOrNull { it.code == code } ?: STOPPED
    }
}

/** Origen del audio; coincide con el enum `SourceKind` de C#. */
enum class SourceKindCode(val code: Int) {
    INTERNET(0), USB_SDR(1), USB_TUNER(2);

    companion object {
        /** Convierte un código recibido; desconocido → [INTERNET]. */
        fun from(code: Int): SourceKindCode = entries.firstOrNull { it.code == code } ?: INTERNET
    }
}

/** Resultado de una petición de apertura USB; coincide con `UsbOpenStatus` de C#. */
enum class UsbOpenStatus(val code: Int) {
    OK(0), PERMISSION_DENIED(1), OPEN_FAILED(2), NO_AUDIO_INPUT(3), NOT_FOUND(4), RECORD_PERMISSION_DENIED(5)
}

/**
 * Constructor de tramas. No es seguro para varios hilos: cada trama se construye y se envía en el mismo hilo.
 * @param type tipo de mensaje (constantes de [BridgeProtocol]).
 */
class FrameWriter(type: Int) {
    private val body = ByteArrayOutputStream(64)

    init {
        body.write(type and 0xFF)
    }

    /** Añade un byte sin signo. */
    fun u8(value: Int): FrameWriter = apply { body.write(value and 0xFF) }

    /** Añade un entero de 16 bits sin signo (little-endian). */
    fun u16(value: Int): FrameWriter = apply {
        body.write(value and 0xFF)
        body.write((value ushr 8) and 0xFF)
    }

    /** Añade un entero de 32 bits con signo (little-endian). */
    fun i32(value: Int): FrameWriter = apply {
        for (shift in 0 until 32 step 8) body.write((value ushr shift) and 0xFF)
    }

    /** Añade bytes en bruto. */
    fun bytes(value: ByteArray): FrameWriter = apply { body.write(value) }

    /** Añade una cadena UTF-8 (recortada a 4 KiB para respetar el tamaño de trama). */
    fun str(value: String?): FrameWriter = apply {
        var data = (value ?: "").toByteArray(StandardCharsets.UTF_8)
        if (data.size > 4096) data = data.copyOf(4096)
        u16(data.size)
        body.write(data)
    }

    /**
     * Devuelve la trama completa con la cabecera de longitud.
     * @throws IllegalStateException si supera [BridgeProtocol.MAX_FRAME].
     */
    fun build(): ByteArray {
        val payload = body.toByteArray()
        check(payload.size <= BridgeProtocol.MAX_FRAME) { "Trama demasiado grande: ${payload.size} bytes" }
        val frame = ByteArray(payload.size + 2)
        frame[0] = (payload.size and 0xFF).toByte()
        frame[1] = ((payload.size ushr 8) and 0xFF).toByte()
        System.arraycopy(payload, 0, frame, 2, payload.size)
        return frame
    }
}

/**
 * Lector de la carga de una trama recibida, con comprobación de límites.
 * @param type tipo de mensaje.
 * @param payload carga (sin el byte de tipo).
 */
class FrameReader(val type: Int, payload: ByteArray) {
    private val buffer: ByteBuffer = ByteBuffer.wrap(payload).order(ByteOrder.LITTLE_ENDIAN)

    /** Lee un byte sin signo. */
    fun u8(): Int = buffer.get().toInt() and 0xFF

    /** Lee un entero de 16 bits sin signo. */
    fun u16(): Int = buffer.short.toInt() and 0xFFFF

    /** Lee un entero de 32 bits con signo. */
    fun i32(): Int = buffer.int

    /** Lee una cadena UTF-8. */
    fun str(): String {
        val length = u16()
        if (length > buffer.remaining()) throw java.nio.BufferUnderflowException()
        val data = ByteArray(length)
        buffer.get(data)
        return String(data, StandardCharsets.UTF_8)
    }

    companion object {
        /**
         * Lee una trama completa de un flujo bloqueante.
         * @return la trama, o `null` si el otro extremo cerró la conexión limpiamente.
         * @throws java.io.IOException si la trama es inválida o la conexión se corta a mitad.
         */
        fun read(input: InputStream): FrameReader? {
            val lo = input.read()
            if (lo < 0) return null
            val hi = input.read()
            if (hi < 0) throw EOFException("Conexión cortada en la cabecera")
            val length = lo or (hi shl 8)
            if (length < 1 || length > BridgeProtocol.MAX_FRAME) throw java.io.IOException("Longitud de trama no válida: $length")
            val data = ByteArray(length)
            var offset = 0
            while (offset < length) {
                val n = input.read(data, offset, length - offset)
                if (n < 0) throw EOFException("Conexión cortada en la carga")
                offset += n
            }
            return FrameReader(data[0].toInt() and 0xFF, data.copyOfRange(1, length))
        }
    }
}
