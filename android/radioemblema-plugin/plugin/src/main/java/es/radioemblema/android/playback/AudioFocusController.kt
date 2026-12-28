package es.radioemblema.android.playback

import android.media.AudioManager
import androidx.media.AudioAttributesCompat
import androidx.media.AudioFocusRequestCompat
import androidx.media.AudioManagerCompat
import es.radioemblema.android.bridge.MediaCommand

/**
 * Gestión del foco de audio (llamadas entrantes, navegación, otras aplicaciones de audio).
 *
 * | Evento del sistema              | Orden al motor                                                   |
 * |---------------------------------|------------------------------------------------------------------|
 * | Pérdida permanente              | [MediaCommand.PAUSE] (no se reanuda sola)                         |
 * | Pérdida temporal (llamada)      | [MediaCommand.PAUSE] y se reanuda al recuperar el foco            |
 * | Pérdida con atenuación posible  | [MediaCommand.DUCK]; al recuperar, [MediaCommand.UNDUCK]          |
 *
 * Se declara `willPauseWhenDucked` para que el sistema no atenúe por su cuenta (la atenuación la aplica el motor
 * con rampa, sin clics). Debe usarse desde el hilo principal.
 *
 * @param audioManager servicio de audio.
 * @param commands destino de las órdenes.
 */
class AudioFocusController(
    private val audioManager: AudioManager,
    private val commands: (MediaCommand) -> Unit,
) {
    private var hasFocus = false
    private var resumeOnGain = false
    private var ducked = false

    /** `true` si la última pérdida temporal la pausó el sistema (para no reanudar una pausa del usuario). */
    val isPausedBySystem: Boolean get() = resumeOnGain

    private val listener = AudioManager.OnAudioFocusChangeListener { change ->
        when (change) {
            AudioManager.AUDIOFOCUS_GAIN -> {
                hasFocus = true
                if (ducked) {
                    ducked = false
                    commands(MediaCommand.UNDUCK)
                }
                if (resumeOnGain) {
                    resumeOnGain = false
                    commands(MediaCommand.PLAY)
                }
            }
            AudioManager.AUDIOFOCUS_LOSS -> {
                hasFocus = false
                resumeOnGain = false
                commands(MediaCommand.PAUSE)
            }
            AudioManager.AUDIOFOCUS_LOSS_TRANSIENT -> {
                resumeOnGain = true
                commands(MediaCommand.PAUSE)
            }
            AudioManager.AUDIOFOCUS_LOSS_TRANSIENT_CAN_DUCK -> {
                ducked = true
                commands(MediaCommand.DUCK)
            }
        }
    }

    private val request: AudioFocusRequestCompat =
        AudioFocusRequestCompat.Builder(AudioManagerCompat.AUDIOFOCUS_GAIN)
            .setAudioAttributes(
                AudioAttributesCompat.Builder()
                    .setUsage(AudioAttributesCompat.USAGE_MEDIA)
                    .setContentType(AudioAttributesCompat.CONTENT_TYPE_MUSIC)
                    .build(),
            )
            .setWillPauseWhenDucked(true)
            .setOnAudioFocusChangeListener(listener)
            .build()

    /**
     * Solicita el foco si no se tiene.
     * @return `true` si se tiene el foco tras la llamada.
     */
    fun request(): Boolean {
        if (hasFocus) return true
        hasFocus = AudioManagerCompat.requestAudioFocus(audioManager, request) == AudioManager.AUDIOFOCUS_REQUEST_GRANTED
        return hasFocus
    }

    /** Olvida una reanudación pendiente (el usuario ha pausado o cambiado de emisora a mano). */
    fun clearPendingResume() {
        resumeOnGain = false
    }

    /** Abandona el foco (al detener o cerrar). */
    fun abandon() {
        resumeOnGain = false
        ducked = false
        if (!hasFocus) return
        AudioManagerCompat.abandonAudioFocusRequest(audioManager, request)
        hasFocus = false
    }
}
