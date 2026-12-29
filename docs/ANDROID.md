# Integración nativa Android

Este documento describe el plugin Android de RadioEmblema, el canal de control entre Kotlin y C#, los controladores USB (RTL-SDR y Si470x) y la reproducción en segundo plano.

## 1. Visión general

```text
┌────────────── Proceso de la app (mismo UID) ───────────────────────────────┐
│                                                                            │
│  Godot (C#)                               Plugin Android (Kotlin, AAR)     │
│  ─────────                                ───────────────────────────      │
│  AudioEngine ─► AAudio (salida)           RadioEmblemaPlugin (@UsedByGodot)│
│  SdrRadioSource ◄─ RtlSdrDriver ◄─┐       UsbController (UsbManager)       │
│  TunerRadioSource ◄─ Si470xDriver ◄┤ fd   RadioPlaybackService             │
│                                    │       (servicio en primer plano,      │
│  AndroidUsbBridge ◄═══ socket Unix ═══►    MediaSession Media3,            │
│   (ControlChannelServer)  abstracto        foco de audio, «noisy»)         │
│                                    │                                       │
│  UsbDevFsTransport ── ioctl usbdevfs ─► /dev/bus/usb/BBB/DDD               │
└────────────────────────────────────────────────────────────────────────────┘
```

**Por qué no basta con JNI.** Con la pantalla apagada, Android detiene el bucle principal de Godot (`_Process` deja de llamarse). Por eso, todo lo que tiene que seguir sonando funciona fuera de ese bucle:

- **Audio de salida:** AAudio, en su propio hilo de callback. Si el dispositivo de salida cambia, se reabre con hasta 5 intentos (de 50 ms a 3 s).
- **Decodificación por Internet:** MediaCodec por P/Invoke, en hilos propios. Si el códec del sistema no puede abrir MP3 o AAC, o acepta las tramas sin devolver sonido (1.1.3), se usa el decodificador en C#.
- **Lectura USB:** URB asíncronos de `usbdevfs` en un hilo propio, sobre el descriptor que entrega `UsbManager`.
- **Control desde la pantalla de bloqueo:** un socket Unix abstracto entre el servicio Kotlin y C#. Los comandos llegan al `EventBus` en el hilo del puente, sin esperar a `DispatchPending`.

Godot solo interviene para entregar al plugin el nombre del socket y el testigo de autenticación (`connectBridge`). Ninguna ruta crítica de audio pasa por JNI ni por el hilo de la interfaz.

## 2. Canal de control

### 2.1 Seguridad

| Medida | Detalle |
|--------|---------|
| Nombre impredecible | `radioemblema-` + 16 bytes aleatorios en hexadecimal, en el espacio de nombres abstracto (sin fichero en disco). |
| UID del par | `SO_PEERCRED`: solo se acepta un par con el mismo UID que la app (otro UID se rechaza aunque conozca el testigo). |
| Testigo | 128 bits aleatorios, comparados con `CryptographicOperations.FixedTimeEquals`. |
| Plazo | El `HELLO` debe llegar en menos de 2 s. Si no llega o es inválido, se cierra la conexión y se incrementa `RejectedConnections`. |
| Un solo cliente | Una conexión autenticada a la vez. Las tramas de más de 16 KiB o mal formadas cierran la conexión (`FormatException` controlada). |

### 2.2 Formato de trama

`u16 LE longitud(tipo+carga)` · `u8 tipo` · `carga`. Las cadenas son `u16 LE longitud` + UTF-8 (recortadas sin partir caracteres). Los enteros son little-endian.

| Dirección | Tipo | Código | Carga |
|-----------|------|--------|-------|
| Kotlin → C# | `HELLO` | 0x01 | u16 versión (1), 16 bytes de testigo |
| | `MEDIA_COMMAND` | 0x10 | u8 `MediaCommand` (0 Reproducir … 8 AuricularesDesconectados) |
| | `USB_DEVICES` | 0x20 | u16 n + n × registro de dispositivo |
| | `USB_ATTACHED` | 0x21 | registro de dispositivo |
| | `USB_DETACHED` | 0x22 | str nombre |
| | `USB_PERMISSION` | 0x23 | str nombre, u8 concedido |
| | `USB_OPENED` | 0x24 | i32 petición, str nombre, u8 estado, i32 fd, i32 id de entrada de audio, str mensaje, u8 interfaz de control |
| | `SERVICE_STATE` | 0x30 | u8 estado del servicio |
| C# → Kotlin | `HELLO_ACK` | 0x81 | u16 versión |
| | `PLAYBACK` | 0x90 | u8 `PlaybackState`, u8 `SourceKind` |
| | `METADATA` | 0x91 | str título, str subtítulo |
| | `STOP_SERVICE` | 0x92 | — |
| | `USB_LIST_REQUEST` | 0xA0 | — |
| | `USB_PERMISSION_REQUEST` | 0xA1 | str nombre |
| | `USB_OPEN_REQUEST` | 0xA2 | i32 petición, str nombre |
| | `USB_CLOSE` | 0xA3 | str nombre |

Registro de dispositivo: str nombre, u16 VID, u16 PID, str producto, u8 familia (0 desconocida, 1 RTL, 2 Si470x), u8 tiene permiso.

Los dos lados comparten tres vectores de prueba fijos (`HELLO`, `USB_OPENED` y `METADATA` con «Buenos días»). Los comprueban `BridgeProtocolTest.kt` y la verificación C#, de modo que cualquier divergencia rompe ambas suites.

### 2.3 Metadatos de la notificación

`AndroidUsbBridge` observa en el hilo que publica (`EventBus.SubscribeOnPostingThread`) estos eventos: `PlaybackStateChangedEvent`, `StationChangedEvent`, `FrequencyChangedEvent`, `NowPlayingEvent` y `RdsDataEvent`. Un hilo emisor agrupa los cambios (50 ms) y los envía.

- **Título:** el nombre de la emisora; si no hay, el PS de RDS; si no, la frecuencia («FM 98,0 MHz»); si no, «RadioEmblema».
- **Subtítulo:** por Internet, el título ICY; por USB, el RT de RDS o la frecuencia.

Al reconectar el cliente se reenvía el estado completo.

## 3. Plugin Android (`android/radioemblema-plugin/`)

Proyecto Gradle independiente con AGP 8.13.2, Kotlin 2.1.21, `compileSdk`/`targetSdk` 36 y `minSdk` 26.

| Archivo | Función |
|---------|---------|
| `RadioEmblemaPlugin.kt` | Singleton `RadioEmblema` de Godot: `connectBridge`, `disconnectBridge`, `isUsbHostAvailable`, `requestNotificationPermission`. Pide `RECORD_AUDIO` solo cuando se abre un sintonizador Si470x. |
| `bridge/BridgeProtocol.kt`, `BridgeClient.kt` | Protocolo y cliente con reconexión (0,25–5 s) y entrega en el hilo principal. |
| `usb/UsbController.kt` | Enumeración, permisos (`PendingIntent` explícito), apertura (reclama la interfaz 0 en RTL y la HID en Si470x), búsqueda de la entrada de audio USB (10 × 200 ms; `AudioInputMatcher` solo acepta la que es con seguridad del sintonizador) y desconexión: avisa primero y cierra el descriptor a los 3 s. |
| `usb/SupportedDevices.kt` | Tabla VID/PID, generada junto con la tabla C# y `res/xml/radioemblema_usb_filter.xml`. |
| `playback/RadioPlaybackService.kt` | Servicio en primer plano (`mediaPlayback`, más `microphone` para sintonizadores USB). MediaSession de Media3 y notificación MediaStyle (Anterior, Play/Pausa, Siguiente, Cerrar). Mantiene un `WakeLock` (4 h, se vuelve a adquirir al reanudar) y un `WifiLock` para Internet. Gestiona `ACTION_AUDIO_BECOMING_NOISY`, y `onTaskRemoved` cierra. |
| `playback/AudioFocusController.kt` | Foco de audio: pérdida transitoria → pausa; «duck» → bajar volumen; recuperación → restaurar o reanudar. |
| `playback/RadioSessionPlayer.kt` | Fachada `SimpleBasePlayer` que reenvía los botones de la sesión al canal de control. |

### Permisos

| Permiso | Uso |
|---------|-----|
| `INTERNET`, `ACCESS_NETWORK_STATE`, `ACCESS_WIFI_STATE` | Streaming |
| `WAKE_LOCK` | Mantener la CPU con la pantalla apagada |
| `FOREGROUND_SERVICE`, `FOREGROUND_SERVICE_MEDIA_PLAYBACK` | Servicio de reproducción |
| `FOREGROUND_SERVICE_MICROPHONE`, `RECORD_AUDIO` | Captura del audio de sintonizadores USB (Si470x) |
| `POST_NOTIFICATIONS` | Controles en la notificación (Android 13+) |
| `MODIFY_AUDIO_SETTINGS` | Ajustes de audio (lo añade el preset de exportación, no el plugin) |
| `android.hardware.usb.host` (no obligatorio) | USB OTG |

### Orientación y botón «Atrás»

- La app gira con el sensor (`window/handheld/orientation=6`, que en el APK queda como `screenOrientation=fullUser`: respeta el bloqueo de giro del sistema) desde la 1.1.3. En horizontal usa el diseño de dos columnas. Ver el diseño adaptable en [MANUAL_UI.md](MANUAL_UI.md).
- «Atrás» no cierra la app (`config/quit_on_go_back=false`): `MainScreen` cierra Ajustes o limpia el buscador.
- Al descartar la app de recientes se cierra la radio (`onTaskRemoved`).

### Integración con Godot

`addons/radioemblema/` es un plugin de editor. Su `EditorExportPlugin` hace lo siguiente al exportar a Android:

- añade `bin/RadioEmblema-{debug,release}.aar` y sus dependencias Maven (Media3 1.11.1, `media` 1.8.0, `core-ktx` 1.17.0);
- inyecta en la actividad el `intent-filter` `USB_DEVICE_ATTACHED` con el filtro de dispositivos, de modo que al enchufar un receptor se ofrece abrir RadioEmblema.

Activa el plugin en *Proyecto → Configuración del proyecto → Plugins* (ya viene activado en `project.godot`) y usa la plantilla de compilación Gradle (*Proyecto → Instalar plantilla de compilación Android*).

### Recompilar el AAR

```bash
cd android/radioemblema-plugin
./gradlew :plugin:testReleaseUnitTest :plugin:lintRelease :plugin:assembleRelease :plugin:assembleDebug
cp plugin/build/outputs/aar/RadioEmblema-release.aar ../../addons/radioemblema/bin/
cp plugin/build/outputs/aar/RadioEmblema-debug.aar   ../../addons/radioemblema/bin/
```

Gradle comprueba la huella de cada descarga (`gradle/verification-metadata.xml`). Al cambiar una dependencia, regenérala añadiendo `--write-verification-metadata sha256` a la orden anterior y revisa la diferencia.

Hace falta el JDK 17 o superior y el Android SDK (plataforma 36), indicado en `android/radioemblema-plugin/local.properties` (`sdk.dir=…`) o en `ANDROID_HOME`.

## 4. Controladores USB (C#)

Los controladores usan directamente el descriptor de `UsbManager` mediante `ioctl` de `usbdevfs` (`Hardware/Usb/`). No hace falta root ni libusb.

- **Transferencias de control:** `USBDEVFS_CONTROL`, con reintento ante `EINTR`. Los errores `ENODEV`/`ESHUTDOWN`/`EBADF` se traducen a `HardwareDisconnectedException`.
- **Transferencias masivas:** 12 URB de 32 KiB en memoria nativa alineada, enviados y recogidos con `poll` + `REAPURBNDELAY`. Es Zero-GC. Al parar se descartan y se recogen todos. Si algún URB no vuelve, la memoria se deja sin liberar a propósito para que el kernel nunca escriba en memoria libre.

### RTL-SDR (`RtlSdrDriver`, `Rtl2832`, `R82xxTuner`)

Es una adaptación de la secuencia de librtlsdr:

- inicialización del demodulador RTL2832U con FIR por defecto, FI de 3,57 MHz e inversión de espectro;
- sintonizadores R820T/R820T2/R860 (0x34) y R828D (0x74), con PLL fraccional (error < 30 Hz en toda la FM), filtros por bandas, ganancia automática o manual (LNA + mezclador) y espera.

| Banda | Modo |
|-------|------|
| FM 87,5–108 MHz | Sintonizador R82xx, 1,14 MS/s, `SdrRadioSource` (WFM estéreo + RDS) |
| OM/OC < 24 MHz | Muestreo directo de la rama Q (pines Q del RTL2832U). Necesita un dongle con muestreo directo (p. ej. RTL-SDR Blog V3). |

**Limitación de AM.** El R820T no baja de ~24 MHz. Para onda media hace falta un dongle con muestreo directo cableado (V3). El RTL-SDR Blog V4 usa un convertidor HF interno distinto y aquí funciona solo en FM. En dongles sin muestreo directo, la AM sigue disponible por Internet.

### Sintonizadores FM USB (`Si470xDriver`)

Cubre los Si4701/Si4702/Si4703, como las radios USB de Silicon Labs, ADS InstantFM y similares.

- **Registros:** se leen y escriben mediante informes HID *feature* (`GET_REPORT`/`SET_REPORT`).
- **Sintonía:** usa la espera de STC; la búsqueda la hace el propio chip.
- **RDS:** el chip entrega los grupos y los interpreta `RdsGroupDecoder`, el mismo intérprete que usa el SDR.
- **Señal:** RSSI e indicador estéreo.
- **Audio:** el chip lo entrega como tarjeta de sonido USB y se captura con AAudio (`AAudioCapture`, preset *unprocessed*), por lo que requiere `RECORD_AUDIO`.

### Desconexión en caliente

1. `UsbController` recibe `ACTION_USB_DEVICE_DETACHED` y envía `USB_DETACHED` antes de cerrar el descriptor.
2. `AndroidUsbBridge` llama a `NotifyDetached()` del controlador activo. Desde ese momento no se emite ninguna transferencia.
3. El hilo de lectura recibe `HardwareDisconnectedException`. La fuente pasa a `Error` y se publica `ErrorCode.DispositivoDesconectado` (y `HardwareConnectionEvent.Desconectado`).
4. A los 3 s Kotlin cierra el descriptor. `Dispose` ya no toca el dispositivo.

## 5. Pruebas

La verificación (`dotnet run -c Release` en el proyecto de verificación) dedica a esta parte 52 de sus 234 comprobaciones. Todas pasan en la 1.1.3.

- **EventBus:** observadores en el hilo que publica, sin duplicados y Zero-GC.
- **`usbdevfs`:** códigos `ioctl` y tamaño de `usbdevfs_urb` comparados con los de los encabezados del kernel.
- **Protocolo:** vectores compartidos con Kotlin, tramas truncadas y recorte UTF-8.
- **Puente de extremo a extremo** con un cliente que imita al plugin por socket real:
  - rechazo por testigo y por UID;
  - lista de dispositivos, permiso y apertura con descriptor;
  - comandos de la pantalla de bloqueo;
  - metadatos «Cadena SER / Hoy por hoy»;
  - desconexión en caliente.
- **RTL-SDR simulado** a nivel de registros:
  - FIR, remuestreador, FI y PLL (oscilador local de 101,57 MHz para 98,0 MHz);
  - muestreo directo para 999 kHz;
  - audio y RDS «RADIO 1» de extremo a extremo;
  - desconexión → `DispositivoDesconectado`.
- **Si470x simulado:** canal 105 para 98,0 MHz, RDS «RNE R5», estéreo, búsqueda por hardware, audio PCM a 48 kHz y rechazo de otros fabricantes.

En Kotlin: `BridgeProtocolTest` (5/5) y `lintRelease` sin errores. Queda un único aviso, que recomienda `core-ktx` 1.18+; esa versión exige `compileSdk` 37 y AGP 9, que Godot 4.8 aún no usa.

El plugin Kotlin no ha cambiado desde la 1.0.7.

La radio por Internet la ha probado el usuario en teléfonos reales (ver [CAMBIOS.md](CAMBIOS.md)). **No consta ninguna prueba con receptores USB físicos**: RTL-SDR y Si470x solo se han probado simulados. La lista de comprobación en dispositivo está en [GUIA_EXPORTACION.md](GUIA_EXPORTACION.md) §4.4.
