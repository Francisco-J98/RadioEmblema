package es.radioemblema.android.bridge

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test
import java.io.ByteArrayInputStream

/**
 * Vectores de referencia del protocolo del canal de control. Los mismos bytes se comprueban en C#
 * (`ControlProtocol`), lo que garantiza que ambos lados codifican igual.
 */
class BridgeProtocolTest {
    private fun hex(bytes: ByteArray): String = bytes.joinToString("") { "%02x".format(it) }

    private fun unhex(text: String): ByteArray = ByteArray(text.length / 2) { text.substring(it * 2, it * 2 + 2).toInt(16).toByte() }

    @Test
    fun saludoCoincideConElVectorDeReferencia() {
        val token = ByteArray(16) { it.toByte() }
        val frame = FrameWriter(BridgeProtocol.HELLO).u16(BridgeProtocol.VERSION).bytes(token).build()
        assertEquals(HELLO, hex(frame))
    }

    @Test
    fun aperturaUsbCoincideConElVectorDeReferencia() {
        val frame = FrameWriter(BridgeProtocol.USB_OPENED)
            .i32(7).str("/dev/bus/usb/001/002").u8(UsbOpenStatus.OK.code).i32(42).i32(-1).str("").u8(2)
            .build()
        assertEquals(USB_OPENED, hex(frame))
    }

    @Test
    fun metadatosConTildesSeLeenIgual() {
        val frame = FrameWriter(BridgeProtocol.METADATA).str("Cadena SER").str("Buenos días").build()
        assertEquals(METADATA, hex(frame))
        val reader = FrameReader.read(ByteArrayInputStream(unhex(METADATA)))!!
        assertEquals(BridgeProtocol.METADATA, reader.type)
        assertEquals("Cadena SER", reader.str())
        assertEquals("Buenos días", reader.str())
    }

    @Test
    fun flujoCerradoDevuelveNulo() {
        assertNull(FrameReader.read(ByteArrayInputStream(ByteArray(0))))
    }

    @Test(expected = java.io.IOException::class)
    fun longitudAbsurdaSeRechaza() {
        FrameReader.read(ByteArrayInputStream(byteArrayOf(0xFF.toByte(), 0x7F, 0x01)))
    }

    private companion object {
        const val HELLO = "1300010100000102030405060708090a0b0c0d0e0f"
        const val USB_OPENED = "2700240700000014002f6465762f6275732f7573622f3030312f303032002a000000ffffffff000002"
        const val METADATA = "1b00910a00436164656e61205345520c004275656e6f732064c3ad6173"
    }
}
