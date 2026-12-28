package es.radioemblema.android.usb

import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.hardware.usb.UsbConstants
import android.hardware.usb.UsbDevice
import android.hardware.usb.UsbDeviceConnection
import android.hardware.usb.UsbInterface
import android.hardware.usb.UsbManager
import android.media.AudioDeviceInfo
import android.media.AudioManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.util.Log
import androidx.core.content.ContextCompat
import androidx.core.content.IntentCompat
import es.radioemblema.android.bridge.UsbOpenStatus

/**
 * Descripción de un dispositivo USB para el motor C#.
 * @property name ruta de Android (`/dev/bus/usb/…`), clave única mientras está conectado.
 * @property vendorId VID.
 * @property productId PID.
 * @property productName nombre de producto informado por el dispositivo (puede estar vacío).
 * @property family familia reconocida.
 * @property hasPermission el usuario ya concedió acceso.
 */
data class UsbDeviceDescriptor(
    val name: String,
    val vendorId: Int,
    val productId: Int,
    val productName: String,
    val family: DeviceFamily,
    val hasPermission: Boolean,
)

/**
 * Resultado de abrir un receptor.
 * @property status resultado.
 * @property fileDescriptor descriptor de `UsbDeviceConnection` (válido mientras no se cierre); -1 si falla.
 * @property audioDeviceId id de `AudioDeviceInfo` de la entrada de audio USB (sintonizadores) o -1.
 * @property message detalle legible en caso de error.
 * @property controlInterface número de la interfaz reclamada para el control (RTL-SDR: 0; Si470x: la HID), o -1.
 */
data class UsbOpenResult(
    val status: UsbOpenStatus,
    val fileDescriptor: Int,
    val audioDeviceId: Int,
    val message: String,
    val controlInterface: Int = -1,
)

/**
 * Gestión de receptores USB OTG: enumeración, detección Plug & Play, permisos y apertura.
 *
 * El descriptor de archivo que devuelve [open] lo usa directamente el controlador C# mediante `ioctl` de
 * `usbdevfs` (mismo proceso). Esta clase conserva la `UsbDeviceConnection` viva hasta [close] o hasta la
 * desconexión física; nunca hay que cerrar el descriptor desde C#.
 *
 * Todas las llamadas públicas deben hacerse en el hilo principal.
 *
 * @param context contexto de aplicación.
 * @param events receptor de eventos (hilo principal).
 */
class UsbController(private val context: Context, private val events: Events) {
    /** Eventos USB para el puente. */
    interface Events {
        /** Se ha conectado un dispositivo compatible. */
        fun onAttached(device: UsbDeviceDescriptor)

        /** Se ha desconectado un dispositivo (ya se cerró su conexión). */
        fun onDetached(name: String)

        /** El usuario respondió al diálogo de permiso. */
        fun onPermission(name: String, granted: Boolean)
    }

    private class OpenDevice(val connection: UsbDeviceConnection, val interfaces: List<UsbInterface>)

    private val usbManager: UsbManager? = context.getSystemService(UsbManager::class.java)
    private val audioManager: AudioManager = context.getSystemService(AudioManager::class.java)
    private val mainHandler = Handler(Looper.getMainLooper())
    private val open = HashMap<String, OpenDevice>()
    private var registered = false

    private val receiver = object : BroadcastReceiver() {
        override fun onReceive(ctx: Context, intent: Intent) {
            val device = IntentCompat.getParcelableExtra(intent, UsbManager.EXTRA_DEVICE, UsbDevice::class.java) ?: return
            when (intent.action) {
                UsbManager.ACTION_USB_DEVICE_ATTACHED -> describe(device)?.let(events::onAttached)
                UsbManager.ACTION_USB_DEVICE_DETACHED -> {
                    // Primero se avisa al motor para que deje de usar el descriptor; se cierra después (cuando el
                    // motor lo pida o, como tarde, a los 3 s). Cerrar antes permitiría que el número de descriptor se
                    // reutilizase mientras el hilo de captura C# aún lo tiene.
                    val name = device.deviceName
                    events.onDetached(name)
                    // Android puede reutilizar el nombre al reconectar: solo se cierra la conexión que había ahora.
                    val detached = open[name]
                    mainHandler.postDelayed({ if (open[name] === detached) closeInternal(name) }, DETACH_CLOSE_DELAY_MS)
                }
                ACTION_PERMISSION -> {
                    val granted = intent.getBooleanExtra(UsbManager.EXTRA_PERMISSION_GRANTED, false)
                    events.onPermission(device.deviceName, granted)
                }
            }
        }
    }

    /** Indica si el teléfono admite USB anfitrión (OTG). */
    val isUsbHostAvailable: Boolean
        get() = usbManager != null && context.packageManager.hasSystemFeature("android.hardware.usb.host")

    /** Registra los receptores de conexión, desconexión y permiso (idempotente). */
    fun register() {
        if (registered) return
        val filter = IntentFilter().apply {
            addAction(UsbManager.ACTION_USB_DEVICE_ATTACHED)
            addAction(UsbManager.ACTION_USB_DEVICE_DETACHED)
            addAction(ACTION_PERMISSION)
        }
        ContextCompat.registerReceiver(context, receiver, filter, ContextCompat.RECEIVER_NOT_EXPORTED)
        registered = true
    }

    /** Cierra todo y anula el registro (idempotente). */
    fun unregister() {
        for (name in open.keys.toList()) closeInternal(name)
        if (registered) {
            try {
                context.unregisterReceiver(receiver)
            } catch (e: IllegalArgumentException) {
                Log.w(TAG, "Receptor USB ya anulado", e)
            }
            registered = false
        }
    }

    /** Lista los receptores compatibles conectados ahora mismo. */
    fun listDevices(): List<UsbDeviceDescriptor> =
        usbManager?.deviceList?.values?.mapNotNull(::describe) ?: emptyList()

    /** Describe un dispositivo si es compatible; `null` en caso contrario. */
    fun describe(device: UsbDevice): UsbDeviceDescriptor? {
        val model = SupportedDevices.find(device.vendorId, device.productId) ?: return null
        return UsbDeviceDescriptor(
            name = device.deviceName,
            vendorId = device.vendorId,
            productId = device.productId,
            productName = device.productName ?: model.label,
            family = model.family,
            hasPermission = usbManager?.hasPermission(device) == true,
        )
    }

    /**
     * Pide permiso al usuario. Si ya lo tiene, responde de inmediato por [Events.onPermission].
     * @param name ruta del dispositivo.
     */
    fun requestPermission(name: String) {
        val manager = usbManager
        val device = manager?.deviceList?.get(name)
        if (manager == null || device == null) {
            events.onPermission(name, false)
            return
        }

        if (manager.hasPermission(device)) {
            events.onPermission(name, true)
            return
        }

        // Android 14+: un PendingIntent mutable debe ser explícito (paquete propio).
        val intent = Intent(ACTION_PERMISSION).setPackage(context.packageName)
        val flags = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) PendingIntent.FLAG_MUTABLE else 0
        manager.requestPermission(device, PendingIntent.getBroadcast(context, 0, intent, flags))
    }

    /**
     * Abre un receptor y reclama sus interfaces de control. Para los sintonizadores (Si470x) busca además la
     * entrada de audio USB asociada; como Android la registra algo después de la conexión, se reintenta
     * durante ~2 s antes de rendirse.
     *
     * @param name ruta del dispositivo.
     * @param recordAudioGranted el permiso RECORD_AUDIO está concedido (necesario para los sintonizadores).
     * @param callback resultado (hilo principal).
     */
    fun open(name: String, recordAudioGranted: Boolean, callback: (UsbOpenResult) -> Unit) {
        val manager = usbManager
        val device = manager?.deviceList?.get(name)
        val model = device?.let { SupportedDevices.find(it.vendorId, it.productId) }
        if (manager == null || device == null || model == null) {
            callback(UsbOpenResult(UsbOpenStatus.NOT_FOUND, -1, -1, "Dispositivo no encontrado"))
            return
        }

        if (!manager.hasPermission(device)) {
            callback(UsbOpenResult(UsbOpenStatus.PERMISSION_DENIED, -1, -1, "Permiso USB denegado"))
            return
        }

        if (model.family == DeviceFamily.SI470X && !recordAudioGranted) {
            callback(UsbOpenResult(UsbOpenStatus.RECORD_PERMISSION_DENIED, -1, -1, "Falta el permiso de audio"))
            return
        }

        closeInternal(name)
        val connection = manager.openDevice(device)
        if (connection == null) {
            callback(UsbOpenResult(UsbOpenStatus.OPEN_FAILED, -1, -1, "Android no pudo abrir el dispositivo"))
            return
        }

        val claimed = ArrayList<UsbInterface>()
        val toClaim = when (model.family) {
            // RTL2832U: interfaz 0 (bulk 0x81). force=true desconecta el controlador DVB del núcleo si lo hubiera.
            DeviceFamily.RTL_SDR -> listOfNotNull(firstInterface(device) { true })
            // Si470x: solo la interfaz HID. Las de audio se dejan al controlador USB Audio de Android.
            DeviceFamily.SI470X -> listOfNotNull(firstInterface(device) { it.interfaceClass == UsbConstants.USB_CLASS_HID })
            DeviceFamily.UNKNOWN -> emptyList()
        }

        for (intf in toClaim) {
            if (connection.claimInterface(intf, true)) {
                claimed.add(intf)
            } else {
                for (c in claimed) connection.releaseInterface(c)
                connection.close()
                callback(UsbOpenResult(UsbOpenStatus.OPEN_FAILED, -1, -1, "No se pudo reclamar la interfaz ${intf.id}"))
                return
            }
        }

        if (toClaim.isEmpty()) {
            connection.close()
            callback(UsbOpenResult(UsbOpenStatus.OPEN_FAILED, -1, -1, "Interfaz de control no encontrada"))
            return
        }

        open[name] = OpenDevice(connection, claimed)
        val fd = connection.fileDescriptor
        val controlInterface = claimed[0].id
        if (model.family != DeviceFamily.SI470X) {
            callback(UsbOpenResult(UsbOpenStatus.OK, fd, -1, "", controlInterface))
            return
        }

        var attempts = 0
        val finder = object : Runnable {
            override fun run() {
                if (!open.containsKey(name)) {
                    callback(UsbOpenResult(UsbOpenStatus.NOT_FOUND, -1, -1, "Desconectado durante la apertura"))
                    return
                }

                val audioId = findUsbAudioInput(device)
                when {
                    audioId >= 0 -> callback(UsbOpenResult(UsbOpenStatus.OK, fd, audioId, "", controlInterface))
                    ++attempts < AUDIO_LOOKUP_ATTEMPTS -> mainHandler.postDelayed(this, AUDIO_LOOKUP_INTERVAL_MS)
                    else -> {
                        closeInternal(name)
                        callback(UsbOpenResult(UsbOpenStatus.NO_AUDIO_INPUT, -1, -1, "Sin entrada de audio USB"))
                    }
                }
            }
        }
        finder.run()
    }

    /** Libera las interfaces y cierra la conexión (idempotente). */
    fun close(name: String) = closeInternal(name)

    private fun closeInternal(name: String) {
        val device = open.remove(name) ?: return
        for (intf in device.interfaces) {
            try {
                device.connection.releaseInterface(intf)
            } catch (e: RuntimeException) {
                Log.w(TAG, "No se pudo liberar la interfaz ${intf.id}", e)
            }
        }
        device.connection.close()
    }

    private fun firstInterface(device: UsbDevice, predicate: (UsbInterface) -> Boolean): UsbInterface? {
        for (i in 0 until device.interfaceCount) {
            val intf = device.getInterface(i)
            if (predicate(intf)) return intf
        }
        return null
    }

    /**
     * Busca la entrada de audio USB del sintonizador. Solo la acepta si no hay duda de que es la suya: tiene el mismo
     * nombre de producto, o es la única entrada USB y no hay otro aparato USB con audio conectado. Así nunca se captura
     * el micrófono de unos auriculares o de una cámara USB.
     * @return id de `AudioDeviceInfo`, o -1.
     */
    private fun findUsbAudioInput(tuner: UsbDevice): Int {
        val inputs = audioManager.getDevices(AudioManager.GET_DEVICES_INPUTS).filter {
            it.type == AudioDeviceInfo.TYPE_USB_DEVICE || it.type == AudioDeviceInfo.TYPE_USB_HEADSET
        }
        val others = usbManager?.deviceList?.values?.any { it.deviceName != tuner.deviceName && hasAudioInterface(it) } == true
        val index = AudioInputMatcher.choose(tuner.productName, inputs.map { it.productName?.toString() }, others)
        return if (index >= 0) inputs[index].id else -1
    }

    private fun hasAudioInterface(device: UsbDevice): Boolean =
        firstInterface(device) { it.interfaceClass == UsbConstants.USB_CLASS_AUDIO } != null

    private companion object {
        const val TAG = "RadioEmblema"
        const val ACTION_PERMISSION = "es.radioemblema.android.USB_PERMISSION"
        const val AUDIO_LOOKUP_ATTEMPTS = 10
        const val AUDIO_LOOKUP_INTERVAL_MS = 200L
        const val DETACH_CLOSE_DELAY_MS = 3_000L
    }
}
