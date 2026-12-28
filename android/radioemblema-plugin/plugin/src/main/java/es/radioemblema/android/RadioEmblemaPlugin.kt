package es.radioemblema.android

import android.Manifest
import android.app.Activity
import android.content.pm.PackageManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.util.Log
import android.view.View
import androidx.core.content.ContextCompat
import es.radioemblema.android.bridge.BridgeClient
import es.radioemblema.android.bridge.BridgeProtocol
import es.radioemblema.android.bridge.FrameReader
import es.radioemblema.android.bridge.FrameWriter
import es.radioemblema.android.bridge.MediaCommand
import es.radioemblema.android.bridge.PlaybackStatus
import es.radioemblema.android.bridge.SourceKindCode
import es.radioemblema.android.bridge.UsbOpenStatus
import es.radioemblema.android.playback.PlaybackHub
import es.radioemblema.android.usb.UsbController
import es.radioemblema.android.usb.UsbDeviceDescriptor
import es.radioemblema.android.usb.UsbOpenResult
import org.godotengine.godot.Godot
import org.godotengine.godot.plugin.GodotPlugin
import org.godotengine.godot.plugin.UsedByGodot

/**
 * Plugin Android v2 «RadioEmblema» para Godot 4.8.
 *
 * Desde C# se obtiene con `Engine.GetSingleton("RadioEmblema")` y solo se usa para arrancar el canal de control
 * ([connectBridge]); todo lo demás (estado de reproducción, metadatos, órdenes de la pantalla de bloqueo, USB)
 * viaja por ese canal, que sigue funcionando con Godot en pausa. Ver [BridgeProtocol].
 *
 * Los métodos `@UsedByGodot` se ejecutan en el hilo de Godot; el trabajo se traslada al hilo principal.
 */
class RadioEmblemaPlugin(godot: Godot) : GodotPlugin(godot), BridgeClient.Listener, UsbController.Events {
    private val mainHandler = Handler(Looper.getMainLooper())
    private var usb: UsbController? = null
    private var bridge: BridgeClient? = null
    private var pendingTunerOpen: Pair<Int, String>? = null

    override fun getPluginName(): String = PLUGIN_NAME

    override fun onMainCreate(activity: Activity?): View? {
        val context = activity?.applicationContext ?: return null
        usb = UsbController(context, this).also { it.register() }
        return null
    }

    override fun onMainDestroy() {
        bridge?.stop()
        bridge = null
        PlaybackHub.commandSink = null
        activity?.let { PlaybackHub.shutdown(it) }
        usb?.unregister()
        usb = null
        super.onMainDestroy()
    }

    override fun onMainRequestPermissionsResult(requestCode: Int, permissions: Array<out String>?, grantResults: IntArray?) {
        super.onMainRequestPermissionsResult(requestCode, permissions, grantResults)
        if (requestCode != RECORD_AUDIO_REQUEST) return
        val pending = pendingTunerOpen ?: return
        pendingTunerOpen = null
        val granted = grantResults?.firstOrNull() == PackageManager.PERMISSION_GRANTED
        openDevice(pending.first, pending.second, granted, askIfMissing = false)
    }

    /**
     * Arranca (o reinicia) el canal de control con el motor C#.
     * @param socketName nombre del socket abstracto creado por C#.
     * @param tokenHex testigo de 128 bits en hexadecimal (32 caracteres).
     * @return `true` si los parámetros son válidos y el cliente se ha iniciado.
     */
    @UsedByGodot
    fun connectBridge(socketName: String, tokenHex: String): Boolean {
        val token = parseHex(tokenHex) ?: return false
        if (token.size != BridgeProtocol.TOKEN_BYTES || socketName.isBlank()) return false
        mainHandler.post {
            bridge?.stop()
            bridge = BridgeClient(socketName, token, this).also { it.start() }
        }
        return true
    }

    /** Cierra el canal de control (el motor se está apagando). */
    @UsedByGodot
    fun disconnectBridge() {
        mainHandler.post {
            bridge?.stop()
            bridge = null
            PlaybackHub.commandSink = null
        }
    }

    /** Indica si el teléfono admite USB OTG en modo anfitrión. */
    @UsedByGodot
    fun isUsbHostAvailable(): Boolean = usb?.isUsbHostAvailable == true

    /** Pide el permiso de notificaciones (Android 13+); sin él el servicio funciona pero sin controles visibles. */
    @UsedByGodot
    fun requestNotificationPermission() {
        val activity = activity ?: return
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU) return
        if (ContextCompat.checkSelfPermission(activity, Manifest.permission.POST_NOTIFICATIONS) == PackageManager.PERMISSION_GRANTED) return
        mainHandler.post { activity.requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), NOTIFICATION_REQUEST) }
    }

    // ---- BridgeClient.Listener (hilo principal) ----

    override fun onConnected(client: BridgeClient) {
        PlaybackHub.commandSink = { command -> sendMediaCommand(client, command) }
        val devices = usb?.listDevices() ?: emptyList()
        val frame = FrameWriter(BridgeProtocol.USB_DEVICES).u16(devices.size)
        for (d in devices) writeDevice(frame, d)
        client.send(frame.build())
    }

    override fun onDisconnected(client: BridgeClient) {
        if (bridge === client) PlaybackHub.commandSink = null
    }

    override fun onMessage(client: BridgeClient, message: FrameReader) {
        val context = activity?.applicationContext ?: return
        when (message.type) {
            BridgeProtocol.PLAYBACK -> {
                val status = PlaybackStatus.from(message.u8())
                val source = SourceKindCode.from(message.u8())
                PlaybackHub.update(context, status, source)
            }
            BridgeProtocol.METADATA -> PlaybackHub.updateMetadata(message.str(), message.str())
            BridgeProtocol.STOP_SERVICE -> PlaybackHub.shutdown(context)
            BridgeProtocol.USB_LIST_REQUEST -> onConnected(client)
            BridgeProtocol.USB_PERMISSION_REQUEST -> usb?.requestPermission(message.str())
            BridgeProtocol.USB_OPEN_REQUEST -> {
                val requestId = message.i32()
                val name = message.str()
                openDevice(requestId, name, hasRecordPermission(), askIfMissing = true)
            }
            BridgeProtocol.USB_CLOSE -> usb?.close(message.str())
            else -> Log.w(TAG, "Mensaje desconocido del motor: 0x${message.type.toString(16)}")
        }
    }

    // ---- UsbController.Events (hilo principal) ----

    override fun onAttached(device: UsbDeviceDescriptor) {
        val frame = FrameWriter(BridgeProtocol.USB_ATTACHED)
        writeDevice(frame, device)
        bridge?.send(frame.build())
    }

    override fun onDetached(name: String) {
        bridge?.send(FrameWriter(BridgeProtocol.USB_DETACHED).str(name).build())
    }

    override fun onPermission(name: String, granted: Boolean) {
        bridge?.send(FrameWriter(BridgeProtocol.USB_PERMISSION).str(name).u8(if (granted) 1 else 0).build())
    }

    // ---- Auxiliares ----

    private fun openDevice(requestId: Int, name: String, recordGranted: Boolean, askIfMissing: Boolean) {
        val controller = usb
        if (controller == null) {
            sendOpened(requestId, name, UsbOpenResult(UsbOpenStatus.OPEN_FAILED, -1, -1, "USB no disponible"))
            return
        }

        controller.open(name, recordGranted) { result ->
            val activity = activity
            if (result.status == UsbOpenStatus.RECORD_PERMISSION_DENIED && askIfMissing && activity != null) {
                pendingTunerOpen = requestId to name
                activity.requestPermissions(arrayOf(Manifest.permission.RECORD_AUDIO), RECORD_AUDIO_REQUEST)
            } else {
                sendOpened(requestId, name, result)
            }
        }
    }

    private fun sendOpened(requestId: Int, name: String, result: UsbOpenResult) {
        bridge?.send(
            FrameWriter(BridgeProtocol.USB_OPENED)
                .i32(requestId)
                .str(name)
                .u8(result.status.code)
                .i32(result.fileDescriptor)
                .i32(result.audioDeviceId)
                .str(result.message)
                .u8(result.controlInterface and 0xFF)
                .build(),
        )
    }

    private fun hasRecordPermission(): Boolean {
        val context = activity ?: return false
        return ContextCompat.checkSelfPermission(context, Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED
    }

    private fun sendMediaCommand(client: BridgeClient, command: MediaCommand) {
        client.send(FrameWriter(BridgeProtocol.MEDIA_COMMAND).u8(command.code).build())
    }

    private fun writeDevice(frame: FrameWriter, d: UsbDeviceDescriptor) {
        frame.str(d.name).u16(d.vendorId).u16(d.productId).str(d.productName).u8(d.family.code).u8(if (d.hasPermission) 1 else 0)
    }

    private fun parseHex(hex: String): ByteArray? {
        if (hex.length % 2 != 0) return null
        val out = ByteArray(hex.length / 2)
        for (i in out.indices) {
            val hi = Character.digit(hex[2 * i], 16)
            val lo = Character.digit(hex[2 * i + 1], 16)
            if (hi < 0 || lo < 0) return null
            out[i] = ((hi shl 4) or lo).toByte()
        }
        return out
    }

    private companion object {
        const val TAG = "RadioEmblema"
        const val PLUGIN_NAME = "RadioEmblema"
        const val RECORD_AUDIO_REQUEST = 0x5245
        const val NOTIFICATION_REQUEST = 0x5246
    }
}
