package es.radioemblema.android.playback

import android.Manifest
import android.annotation.SuppressLint
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.media.AudioManager
import android.net.wifi.WifiManager
import android.os.Build
import android.os.Bundle
import android.os.IBinder
import android.os.PowerManager
import android.util.Log
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import androidx.media3.common.util.UnstableApi
import androidx.media3.session.CommandButton
import androidx.media3.session.MediaSession
import androidx.media3.session.MediaStyleNotificationHelper
import androidx.media3.session.SessionCommand
import androidx.media3.session.SessionResult
import com.google.common.collect.ImmutableList
import com.google.common.util.concurrent.Futures
import com.google.common.util.concurrent.ListenableFuture
import es.radioemblema.android.R
import es.radioemblema.android.bridge.MediaCommand
import es.radioemblema.android.bridge.PlaybackStatus
import es.radioemblema.android.bridge.SourceKindCode

/**
 * Servicio en primer plano que mantiene viva la radio con la pantalla apagada o desde otra aplicación.
 *
 * - **MediaSession (Media3)** con [RadioSessionPlayer]: controles en la pantalla de bloqueo, la notificación, los
 *   auriculares/coche por Bluetooth y el panel multimedia del sistema (Reproducir/Pausa, Siguiente/Anterior y
 *   Cerrar como botón personalizado).
 * - **Notificación propia** con estilo multimedia: se construye aquí (y no con `MediaSessionService`) para poder
 *   declarar el tipo de servicio `microphone` además de `mediaPlayback` cuando suena un sintonizador USB, cuyo
 *   audio llega como entrada de audio USB y Android silencia en segundo plano sin ese tipo.
 * - **Foco de audio** ([AudioFocusController]) y **auriculares desconectados** (`ACTION_AUDIO_BECOMING_NOISY`).
 * - **Bloqueos**: `PARTIAL_WAKE_LOCK` mientras suena y `WifiLock` si el origen es Internet.
 *
 * El ciclo de vida lo gobierna [PlaybackHub]: arranca al pasar a un estado activo y se detiene con
 * Cerrar, al parar el motor o al destruirse la actividad de Godot.
 */
@UnstableApi
class RadioPlaybackService : Service(), PlaybackHub.Observer {
    private lateinit var session: MediaSession
    private lateinit var player: RadioSessionPlayer
    private lateinit var focus: AudioFocusController
    private lateinit var notificationManager: NotificationManager
    private var wakeLock: PowerManager.WakeLock? = null
    private var wifiLock: WifiManager.WifiLock? = null
    private var noisyRegistered = false
    private var inForeground = false
    private var foregroundTypes = 0
    private var shown = NowPlaying()

    private val noisyReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) {
            if (intent.action == AudioManager.ACTION_AUDIO_BECOMING_NOISY) {
                focus.clearPendingResume()
                PlaybackHub.dispatch(MediaCommand.HEADPHONES_UNPLUGGED)
            }
        }
    }

    private val sessionCallback = object : MediaSession.Callback {
        override fun onConnect(session: MediaSession, controller: MediaSession.ControllerInfo): MediaSession.ConnectionResult =
            MediaSession.ConnectionResult.AcceptedResultBuilder(session, controller)
                .setAvailableSessionCommands(
                    MediaSession.ConnectionResult.DEFAULT_SESSION_COMMANDS.buildUpon().add(CLOSE_COMMAND).build(),
                )
                .build()

        override fun onCustomCommand(
            session: MediaSession,
            controller: MediaSession.ControllerInfo,
            customCommand: SessionCommand,
            args: Bundle,
        ): ListenableFuture<SessionResult> {
            if (customCommand.customAction == CLOSE_COMMAND.customAction) {
                userCommand(MediaCommand.CLOSE)
            }
            return Futures.immediateFuture(SessionResult(SessionResult.RESULT_SUCCESS))
        }
    }

    override fun onCreate() {
        super.onCreate()
        notificationManager = getSystemService(NotificationManager::class.java)
        createChannel()
        player = RadioSessionPlayer(::userCommand)
        val closeButton = CommandButton.Builder(CommandButton.ICON_UNDEFINED)
            .setCustomIconResId(R.drawable.radioemblema_ic_close)
            .setDisplayName(getString(R.string.radioemblema_action_close))
            .setSessionCommand(CLOSE_COMMAND)
            .setSlots(CommandButton.SLOT_OVERFLOW)
            .build()
        val builder = MediaSession.Builder(this, player)
            .setId("radioemblema")
            .setCallback(sessionCallback)
            .setMediaButtonPreferences(ImmutableList.of(closeButton))
        launchIntent()?.let(builder::setSessionActivity)
        session = builder.build()
        focus = AudioFocusController(getSystemService(AudioManager::class.java), PlaybackHub::dispatch)
        // startForeground debe llamarse cuanto antes tras startForegroundService (límite de 5 s).
        goForeground(buildNotification(PlaybackHub.current))
        PlaybackHub.attach(this)
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ACTION_TOGGLE -> userCommand(MediaCommand.TOGGLE)
            ACTION_NEXT -> userCommand(MediaCommand.NEXT)
            ACTION_PREVIOUS -> userCommand(MediaCommand.PREVIOUS)
            ACTION_CLOSE -> userCommand(MediaCommand.CLOSE)
            else -> if (!inForeground) goForeground(buildNotification(shown))
        }
        // Si el sistema mata el proceso, no se recrea el servicio solo: el motor C# ya no existiría.
        return START_NOT_STICKY
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onTaskRemoved(rootIntent: Intent?) {
        // Al descartar la aplicación de recientes se cierra la radio: la actividad de Godot (y con ella el motor
        // C#) va a destruirse, y un servicio sin motor dejaría una notificación inútil.
        userCommand(MediaCommand.CLOSE)
        super.onTaskRemoved(rootIntent)
    }

    override fun onDestroy() {
        PlaybackHub.detach(this)
        focus.abandon()
        unregisterNoisy()
        releaseLocks()
        session.release()
        player.release()
        ServiceCompat.stopForeground(this, ServiceCompat.STOP_FOREGROUND_REMOVE)
        inForeground = false
        super.onDestroy()
    }

    override fun onNowPlaying(nowPlaying: NowPlaying) {
        shown = nowPlaying
        player.show(nowPlaying)
        val status = nowPlaying.status
        when {
            status.isActive -> {
                if (!focus.request()) {
                    // Foco denegado (p. ej. durante una llamada): no sonar por encima.
                    PlaybackHub.dispatch(MediaCommand.PAUSE)
                }
                registerNoisy()
                acquireLocks(nowPlaying.source == SourceKindCode.INTERNET)
            }
            status == PlaybackStatus.PAUSED -> {
                if (!focus.isPausedBySystem) focus.abandon()
                unregisterNoisy()
                releaseLocks()
            }
            else -> {
                focus.abandon()
                unregisterNoisy()
                releaseLocks()
            }
        }

        if (status == PlaybackStatus.STOPPED) {
            stopSelf()
            return
        }

        val notification = buildNotification(nowPlaying)
        if (status == PlaybackStatus.ERROR) {
            // Sin audio: la notificación pasa a ser descartable y el sistema puede liberar el servicio.
            ServiceCompat.stopForeground(this, ServiceCompat.STOP_FOREGROUND_DETACH)
            inForeground = false
            notificationManager.notify(NOTIFICATION_ID, notification)
        } else {
            goForeground(notification)
        }
    }

    private fun userCommand(command: MediaCommand) {
        if (command != MediaCommand.PLAY) focus.clearPendingResume()
        PlaybackHub.dispatch(command)
        if (command == MediaCommand.CLOSE) {
            // Respuesta inmediata aunque el motor no conteste (p. ej. si ya no existe).
            PlaybackHub.update(this, PlaybackStatus.STOPPED, shown.source)
        }
    }

    // ServiceCompat.startForeground ignora los tipos en Android < 10, así que usar las constantes es seguro.
    @SuppressLint("InlinedApi")
    private fun goForeground(notification: Notification) {
        var types = ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PLAYBACK
        val tuner = shown.source == SourceKindCode.USB_TUNER
        if (tuner && Build.VERSION.SDK_INT >= Build.VERSION_CODES.R &&
            ContextCompat.checkSelfPermission(this, Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED
        ) {
            types = types or ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE
        }

        if (inForeground && types == foregroundTypes) {
            notificationManager.notify(NOTIFICATION_ID, notification)
            return
        }

        try {
            ServiceCompat.startForeground(this, NOTIFICATION_ID, notification, types)
            inForeground = true
            foregroundTypes = types
        } catch (e: RuntimeException) {
            // Android 14+: el tipo «microphone» solo puede iniciarse con la app visible. Se degrada a reproducción.
            Log.w(TAG, "No se pudo pasar a primer plano con tipos $types", e)
            if (types != ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PLAYBACK) {
                ServiceCompat.startForeground(this, NOTIFICATION_ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PLAYBACK)
                inForeground = true
                foregroundTypes = ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PLAYBACK
            }
        }
    }

    private fun buildNotification(nowPlaying: NowPlaying): Notification {
        val playing = nowPlaying.status.isActive
        val title = nowPlaying.title.ifBlank { getString(R.string.radioemblema_default_title) }
        val text = when (nowPlaying.status) {
            PlaybackStatus.CONNECTING -> getString(R.string.radioemblema_state_connecting)
            PlaybackStatus.BUFFERING -> getString(R.string.radioemblema_state_buffering)
            PlaybackStatus.RECONNECTING -> getString(R.string.radioemblema_state_reconnecting)
            PlaybackStatus.PAUSED -> getString(R.string.radioemblema_state_paused)
            PlaybackStatus.ERROR -> getString(R.string.radioemblema_state_error)
            else -> nowPlaying.subtitle.ifBlank { sourceLabel(nowPlaying.source) }
        }

        return NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.radioemblema_ic_notification)
            .setContentTitle(title)
            .setContentText(text)
            .setSubText(sourceLabel(nowPlaying.source))
            .setContentIntent(launchIntent())
            .setDeleteIntent(serviceIntent(ACTION_CLOSE, 4))
            .setVisibility(NotificationCompat.VISIBILITY_PUBLIC)
            .setCategory(NotificationCompat.CATEGORY_TRANSPORT)
            .setOnlyAlertOnce(true)
            .setShowWhen(false)
            .setOngoing(playing)
            .addAction(R.drawable.radioemblema_ic_previous, getString(R.string.radioemblema_action_previous), serviceIntent(ACTION_PREVIOUS, 1))
            .addAction(
                if (playing) R.drawable.radioemblema_ic_pause else R.drawable.radioemblema_ic_play,
                getString(if (playing) R.string.radioemblema_action_pause else R.string.radioemblema_action_play),
                serviceIntent(ACTION_TOGGLE, 2),
            )
            .addAction(R.drawable.radioemblema_ic_next, getString(R.string.radioemblema_action_next), serviceIntent(ACTION_NEXT, 3))
            .addAction(R.drawable.radioemblema_ic_close, getString(R.string.radioemblema_action_close), serviceIntent(ACTION_CLOSE, 4))
            .setStyle(MediaStyleNotificationHelper.MediaStyle(session).setShowActionsInCompactView(0, 1, 2))
            .build()
    }

    private fun sourceLabel(source: SourceKindCode): String = getString(
        when (source) {
            SourceKindCode.INTERNET -> R.string.radioemblema_source_internet
            SourceKindCode.USB_SDR -> R.string.radioemblema_source_sdr
            SourceKindCode.USB_TUNER -> R.string.radioemblema_source_tuner
        },
    )

    private fun serviceIntent(action: String, requestCode: Int): PendingIntent =
        PendingIntent.getService(
            this,
            requestCode,
            Intent(this, RadioPlaybackService::class.java).setAction(action),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )

    private fun launchIntent(): PendingIntent? {
        val launch = packageManager.getLaunchIntentForPackage(packageName) ?: return null
        launch.flags = Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_NEW_TASK
        return PendingIntent.getActivity(this, 0, launch, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
    }

    private fun createChannel() {
        val channel = NotificationChannel(CHANNEL_ID, getString(R.string.radioemblema_channel_name), NotificationManager.IMPORTANCE_LOW).apply {
            description = getString(R.string.radioemblema_channel_description)
            setShowBadge(false)
            lockscreenVisibility = Notification.VISIBILITY_PUBLIC
        }
        notificationManager.createNotificationChannel(channel)
    }

    private fun registerNoisy() {
        if (noisyRegistered) return
        ContextCompat.registerReceiver(
            this,
            noisyReceiver,
            IntentFilter(AudioManager.ACTION_AUDIO_BECOMING_NOISY),
            ContextCompat.RECEIVER_NOT_EXPORTED,
        )
        noisyRegistered = true
    }

    private fun unregisterNoisy() {
        if (!noisyRegistered) return
        unregisterReceiver(noisyReceiver)
        noisyRegistered = false
    }

    private fun acquireLocks(internet: Boolean) {
        if (wakeLock == null) {
            wakeLock = getSystemService(PowerManager::class.java)
                .newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "RadioEmblema:reproduccion")
                .apply { setReferenceCounted(false) }
        }

        // Con tiempo límite por si el proceso queda en un estado inesperado; cada cambio de estado activo lo renueva.
        wakeLock?.acquire(WAKE_LOCK_TIMEOUT_MS)

        if (internet && wifiLock == null) {
            val mode = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                WifiManager.WIFI_MODE_FULL_LOW_LATENCY
            } else {
                @Suppress("DEPRECATION")
                WifiManager.WIFI_MODE_FULL_HIGH_PERF
            }
            wifiLock = applicationContext.getSystemService(WifiManager::class.java)
                ?.createWifiLock(mode, "RadioEmblema:streaming")
                ?.apply {
                    setReferenceCounted(false)
                    acquire()
                }
        } else if (!internet) {
            wifiLock?.release()
            wifiLock = null
        }
    }

    private fun releaseLocks() {
        wakeLock?.let { if (it.isHeld) it.release() }
        wakeLock = null
        wifiLock?.let { if (it.isHeld) it.release() }
        wifiLock = null
    }

    private companion object {
        const val TAG = "RadioEmblema"
        const val CHANNEL_ID = "radioemblema_reproduccion"
        const val NOTIFICATION_ID = 0x5245
        const val WAKE_LOCK_TIMEOUT_MS = 4L * 60 * 60 * 1000
        const val ACTION_TOGGLE = "es.radioemblema.android.ALTERNAR"
        const val ACTION_NEXT = "es.radioemblema.android.SIGUIENTE"
        const val ACTION_PREVIOUS = "es.radioemblema.android.ANTERIOR"
        const val ACTION_CLOSE = "es.radioemblema.android.CERRAR"
        val CLOSE_COMMAND = SessionCommand("es.radioemblema.android.CERRAR", Bundle.EMPTY)
    }
}
