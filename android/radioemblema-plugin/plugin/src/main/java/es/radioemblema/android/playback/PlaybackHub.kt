package es.radioemblema.android.playback

import android.app.ForegroundServiceStartNotAllowedException
import android.content.Context
import android.content.Intent
import android.os.Build
import android.util.Log
import androidx.annotation.OptIn
import androidx.core.content.ContextCompat
import androidx.media3.common.util.UnstableApi
import es.radioemblema.android.bridge.MediaCommand
import es.radioemblema.android.bridge.PlaybackStatus
import es.radioemblema.android.bridge.SourceKindCode

/**
 * Instantánea de lo que está sonando, tal como la informa el motor C#.
 * @property status estado de reproducción.
 * @property source origen del audio.
 * @property title título principal (nombre de la emisora o frecuencia).
 * @property subtitle texto secundario (título ICY, RadioText RDS…).
 */
data class NowPlaying(
    val status: PlaybackStatus = PlaybackStatus.STOPPED,
    val source: SourceKindCode = SourceKindCode.INTERNET,
    val title: String = "",
    val subtitle: String = "",
)

/**
 * Punto de encuentro en el proceso entre el plugin (que habla con C#) y [RadioPlaybackService].
 *
 * - El plugin publica estado y metadatos con [update]/[updateMetadata]; el hub arranca el servicio en primer
 *   plano cuando la reproducción pasa a un estado activo y lo detiene al cerrar.
 * - El servicio (sesión multimedia, notificación, foco de audio, auriculares) devuelve las órdenes del usuario
 *   por [dispatch], que el plugin reenvía al motor.
 *
 * Todas las llamadas se hacen en el hilo principal de Android.
 */
@OptIn(UnstableApi::class)
object PlaybackHub {
    private const val TAG = "RadioEmblema"

    /** Observador del estado (el servicio en ejecución). */
    fun interface Observer {
        /** Nuevo estado o metadatos. */
        fun onNowPlaying(nowPlaying: NowPlaying)
    }

    /** Destino de las órdenes multimedia (el canal con C#). `null` si no hay motor conectado. */
    var commandSink: ((MediaCommand) -> Unit)? = null

    /** Último estado conocido. */
    var current: NowPlaying = NowPlaying()
        private set

    private var observer: Observer? = null
    private var serviceRequested = false

    /**
     * Actualiza el estado de reproducción y arranca el servicio si hace falta.
     * @param context cualquier contexto (se usa el de aplicación).
     */
    fun update(context: Context, status: PlaybackStatus, source: SourceKindCode) {
        current = current.copy(status = status, source = source)
        if (status.isActive && !serviceRequested) {
            startService(context.applicationContext)
        }
        observer?.onNowPlaying(current)
    }

    /** Actualiza título y subtítulo de la notificación y de la pantalla de bloqueo. */
    fun updateMetadata(title: String, subtitle: String) {
        current = current.copy(title = title, subtitle = subtitle)
        observer?.onNowPlaying(current)
    }

    /** Detiene el servicio y olvida el estado (al cerrar desde el motor o al destruir la actividad). */
    fun shutdown(context: Context) {
        current = NowPlaying()
        if (serviceRequested) {
            context.applicationContext.stopService(Intent(context.applicationContext, RadioPlaybackService::class.java))
        }
        serviceRequested = false
    }

    /** Reenvía una orden del usuario al motor C#. */
    fun dispatch(command: MediaCommand) {
        val sink = commandSink
        if (sink == null) {
            Log.w(TAG, "Orden $command sin motor conectado")
            return
        }
        sink(command)
    }

    internal fun attach(service: Observer) {
        observer = service
        service.onNowPlaying(current)
    }

    internal fun detach(service: Observer) {
        if (observer === service) observer = null
        serviceRequested = false
    }

    private fun startService(context: Context) {
        try {
            ContextCompat.startForegroundService(context, Intent(context, RadioPlaybackService::class.java))
            serviceRequested = true
        } catch (e: IllegalStateException) {
            // Android 12+: no se puede iniciar un servicio en primer plano desde segundo plano. Se reintentará en la
            // próxima transición a un estado activo (normalmente con la aplicación visible).
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S && e is ForegroundServiceStartNotAllowedException) {
                Log.w(TAG, "Servicio en primer plano no permitido ahora mismo", e)
            } else {
                throw e
            }
        }
    }
}
