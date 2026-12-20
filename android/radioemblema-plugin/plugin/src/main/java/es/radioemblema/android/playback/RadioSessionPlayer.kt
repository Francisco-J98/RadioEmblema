package es.radioemblema.android.playback

import android.os.Looper
import androidx.media3.common.MediaItem
import androidx.media3.common.MediaMetadata
import androidx.media3.common.Player
import androidx.media3.common.SimpleBasePlayer
import androidx.media3.common.util.UnstableApi
import com.google.common.util.concurrent.Futures
import com.google.common.util.concurrent.ListenableFuture
import es.radioemblema.android.bridge.MediaCommand
import es.radioemblema.android.bridge.PlaybackStatus

/**
 * Reproductor «fachada» para la [androidx.media3.session.MediaSession]: no reproduce audio (lo hace el motor C#
 * con AAudio), solo refleja su estado ante el sistema y traduce las órdenes de la pantalla de bloqueo, la
 * notificación, los auriculares Bluetooth o Android Auto a [MediaCommand].
 *
 * La emisora se presenta como un único elemento en directo, sin posición ni búsqueda. «Siguiente/Anterior»
 * cambian de emisora en el motor.
 *
 * @param commands destino de las órdenes del usuario.
 */
@UnstableApi
class RadioSessionPlayer(private val commands: (MediaCommand) -> Unit) : SimpleBasePlayer(Looper.getMainLooper()) {
    private var nowPlaying = NowPlaying()

    /** Actualiza el estado mostrado; debe llamarse en el hilo principal. */
    fun show(value: NowPlaying) {
        nowPlaying = value
        invalidateState()
    }

    override fun getState(): State {
        val commandsAvailable = Player.Commands.Builder()
            .addAll(
                COMMAND_PLAY_PAUSE,
                COMMAND_STOP,
                COMMAND_SEEK_TO_NEXT,
                COMMAND_SEEK_TO_NEXT_MEDIA_ITEM,
                COMMAND_SEEK_TO_PREVIOUS,
                COMMAND_SEEK_TO_PREVIOUS_MEDIA_ITEM,
                COMMAND_GET_CURRENT_MEDIA_ITEM,
                COMMAND_GET_METADATA,
                COMMAND_GET_TIMELINE,
            )
            .build()

        val status = nowPlaying.status
        val builder = State.Builder().setAvailableCommands(commandsAvailable)
        if (status == PlaybackStatus.STOPPED) {
            return builder.setPlaybackState(STATE_IDLE).setPlayWhenReady(false, PLAY_WHEN_READY_CHANGE_REASON_USER_REQUEST).build()
        }

        val metadata = MediaMetadata.Builder()
            .setTitle(nowPlaying.title)
            .setArtist(nowPlaying.subtitle)
            .setStation(nowPlaying.title)
            .setIsPlayable(true)
            .build()
        val item = MediaItemData.Builder(UID)
            .setMediaItem(MediaItem.Builder().setMediaId(UID).setMediaMetadata(metadata).build())
            .setIsDynamic(true)
            .setIsSeekable(false)
            .setLiveConfiguration(MediaItem.LiveConfiguration.UNSET)
            .build()

        val playbackState = when (status) {
            PlaybackStatus.PLAYING, PlaybackStatus.PAUSED -> STATE_READY
            PlaybackStatus.CONNECTING, PlaybackStatus.BUFFERING, PlaybackStatus.RECONNECTING -> STATE_BUFFERING
            else -> STATE_IDLE
        }
        return builder
            .setPlaylist(listOf(item))
            .setCurrentMediaItemIndex(0)
            .setPlaybackState(playbackState)
            .setPlayWhenReady(status.isActive, PLAY_WHEN_READY_CHANGE_REASON_REMOTE)
            .build()
    }

    override fun handleSetPlayWhenReady(playWhenReady: Boolean): ListenableFuture<*> {
        commands(if (playWhenReady) MediaCommand.PLAY else MediaCommand.PAUSE)
        return Futures.immediateVoidFuture()
    }

    override fun handleStop(): ListenableFuture<*> {
        commands(MediaCommand.CLOSE)
        return Futures.immediateVoidFuture()
    }

    override fun handleSeek(mediaItemIndex: Int, positionMs: Long, seekCommand: Int): ListenableFuture<*> {
        when (seekCommand) {
            COMMAND_SEEK_TO_NEXT, COMMAND_SEEK_TO_NEXT_MEDIA_ITEM -> commands(MediaCommand.NEXT)
            COMMAND_SEEK_TO_PREVIOUS, COMMAND_SEEK_TO_PREVIOUS_MEDIA_ITEM -> commands(MediaCommand.PREVIOUS)
            else -> Unit // Búsquedas dentro de la emisora: no aplican a la radio en directo.
        }
        return Futures.immediateVoidFuture()
    }

    private companion object {
        const val UID = "radioemblema-directo"
    }
}
