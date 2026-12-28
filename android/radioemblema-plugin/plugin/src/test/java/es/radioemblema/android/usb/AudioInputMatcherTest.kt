package es.radioemblema.android.usb

import org.junit.Assert.assertEquals
import org.junit.Test

/** La entrada de audio elegida debe ser siempre la del sintonizador, nunca el micrófono de otro aparato USB. */
class AudioInputMatcherTest {
    @Test
    fun eligeLaDelMismoNombre() {
        assertEquals(1, AudioInputMatcher.choose("FM Radio", listOf("USB-Audio - Webcam", "USB-Audio - FM Radio"), true))
    }

    @Test
    fun aceptaLaUnicaEntradaSiNoHayOtroAparatoConAudio() {
        assertEquals(0, AudioInputMatcher.choose("FM Radio", listOf("USB-Audio"), false))
        assertEquals(0, AudioInputMatcher.choose(null, listOf(null), false))
    }

    @Test
    fun rechazaUnaEntradaAjena() {
        assertEquals(-1, AudioInputMatcher.choose("FM Radio", listOf("USB-Audio - Auriculares"), true))
        assertEquals(-1, AudioInputMatcher.choose(null, listOf("Uno", "Dos"), false))
        assertEquals(-1, AudioInputMatcher.choose("FM Radio", emptyList(), false))
    }
}
