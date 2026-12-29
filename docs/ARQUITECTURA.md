# Arquitectura de RadioEmblema

Corresponde a la versión **1.1.5**. El documento sigue el orden de las cinco fases del desarrollo; los cambios posteriores están integrados en su apartado y resumidos en [Evolución 1.1.x](#evolución-11x).

## Principios

1. **Zero-GC en rutas críticas.** Todo lo que se ejecuta por bloque de audio, por bloque IQ o por fotograma trabaja sobre `Span<T>`, structs de solo lectura y búferes preasignados. Las asignaciones solo ocurren en la carga, en la sincronización y al suscribirse a eventos.
2. **Núcleo independiente del motor.** `src/Core` y `src/Data` son C# puro: se pueden probar con `dotnet` sin Godot. Lo único que toca Godot en esas dos carpetas es `GodotStationDataSource` (protegido con `#if GODOT`).
3. **Inmutabilidad y sustitución atómica.** Los modelos (`Station`, `ThemeConfig`, `FrequencyBand`…) son inmutables. El catálogo se publica como instantánea y se reemplaza con `Volatile.Write`, así que los lectores nunca bloquean.
4. **Errores tipados.** `RadioEmblemaException` lleva un `ErrorCode`. Los datos externos inválidos se descartan con advertencia y nunca tumban la aplicación.

## Capas

```text
UI ────────► RadioController (presentador) ──► IThemeService, IStationRepository, EventBus
Audio ─────► IRadioSource ──► RingBuffer<float> ──► AudioEngine ──► AAudio (Android) / AudioStreamGenerator (escritorio)
Hardware ──► IRadioHardwareDriver ──► RingBuffer<byte> (IQ/PCM) ──► DSP ──► IRadioSource
Core: Modelos · Utilidades · EventBus      Data: SpainStationsRepo + catálogo JSON
```

## Componentes de la Fase 1

### Modelos (`Core/Models`)
- **`Frequency`**: hercios en `long`, sin errores de coma flotante. `TryFormat` escribe «105,4 MHz» / «810 kHz» sin asignar.
- **`FrequencyBand`**: FM 87,5–108 MHz con paso de 100 kHz y OM 531–1602 kHz con paso de 9 kHz (UIT Región 1). Incluye ajuste a rejilla, paso con vuelta y conversión a la posición del dial.
- **`Province` / `AutonomousCommunity`**: códigos INE (01–52) y las 19 comunidades y ciudades autónomas. `ProvinceSet` (64 bits) y `CommunitySet` (32 bits) permiten filtrar con una sola operación AND.
- **`Station`**: emisora inmutable con ámbito, cobertura, géneros (`[Flags]`), flujos, frecuencias por provincia y clave de búsqueda normalizada precalculada.
- **`ThemeConfig` / `RgbaColor`**: paletas Claro, Oscuro y Noche OLED (`#000000`), todas con contraste WCAG AA comprobado, más la paleta personalizada.
- **Estados**: `PlaybackState`, `SourceKind`, `HardwareKind`, `SignalMetrics`, `TunerCapabilities`, `TuneRequest` y `ErrorCode`.

### Interfaces (`Core/Interfaces`)
- **`IRadioSource`**: fuente en modo *pull*. `ReadSamples(Span<float>)` se llama desde el hilo de audio y no debe bloquear ni asignar.
- **`IRadioHardwareDriver`**: ciclo `Open(fd) → SetFrequency → StartStreaming → Read → StopStreaming → Dispose`, con `NotifyDetached()` para la desconexión en caliente.
- **`IThemeService`** e **`IStationRepository`** (consultas con `StationQuery` que escriben índices en un `Span<int>`).

### Utilidades (`Core/Utilities`)
| Tipo | Uso | Memoria |
|------|-----|---------|
| `RingBuffer<T>` | SPSC sin bloqueos, potencia de dos, contadores con relleno contra *false sharing* | 1 array en el constructor |
| `DspMath` | dBFS, `FastAtan2`, ventanas, diseño FIR, RMS/pico con SIMD, conversión IQ u8 y PCM s16 | 0 |
| `BiquadFilter`, `OnePoleLowPass`, `DcBlocker`, `ComplexF` | Filtros RBJ, desénfasis de 50 µs, eliminación de continua, aritmética IQ | 0 (structs) |
| `FrequencyMath` | Rejilla, paso con vuelta, formato español | 0 |
| `GeoSpainValidator` | Provincia↔comunidad, nombres oficiales, alias (castellano, lenguas cooficiales, inglés), coordenadas | 0 en consultas |
| `TextNormalizer` | Búsqueda sin tildes ni mayúsculas, incluida la «l·l» catalana, sin ICU | 0 |
| `ColorContrast` | Contraste WCAG y corrección automática del color de texto | 0 |
| `PooledArray<T>` | Alquiler RAII de `ArrayPool<T>` (`ref struct`) | 0 tras calentar el pool |

### EventBus (`Core/Events`)
- Un canal estático genérico por tipo de evento: sin diccionarios ni *boxing*.
- `Publish(in T)`: síncrono y sin asignaciones (instantánea *copy-on-write* de los suscriptores).
- `Post(in T)` desde hilos de audio, red o USB, y `DispatchPending()` desde `_Process`: cola circular preasignada de 64 eventos por tipo que descarta los más antiguos si se llena y lleva la cuenta.
- Una excepción en un manejador no afecta a los demás y se notifica por `HandlerFaulted`.

### Datos (`Data`)
- **`StationCatalogParser`**: JSON o JSON.gz con `System.Text.Json` generado en compilación (sin reflexión, apto para recorte y AOT). Limita el tamaño (32 MiB) contra bombas de descompresión y valida ids, códigos INE/ISO, URLs, bandas y rejilla.
- **`SpainStationsRepo`**: orden alfabético precalculado, `Filter` y `Search` sin asignaciones (la búsqueda devuelve primero coincidencia exacta, luego prefijo, inicio de palabra e interna), `LoadWithFallback` (caché → embebido), `Merge` para la sincronización remota (sin duplicados; las direcciones remotas completan a las integradas, hasta 6 por emisora), `IsCacheOlderThan` para que una caché antigua no tape direcciones corregidas y `FindByFrequency` para etiquetar el dial en modo USB.

## Verificación realizada (Fase 1)

- `dotnet build` con `Godot.NET.Sdk/4.8.0` y `net10.0`: sin errores ni avisos, con `CS1591` como error.
- 61 comprobaciones automáticas, todas superadas. Cubren formato y rejilla de frecuencias, tablas geográficas (52 provincias en 19 comunidades), alias, normalización, contraste de los 3 temas, `RingBuffer` con 2 millones de elementos entre dos hilos, respuesta de los filtros, error de `FastAtan2` y carga, filtrado, búsqueda, GZip, respaldo y fusión del catálogo.
- Cero bytes asignados, medido con `GC.GetAllocatedBytesForCurrentThread`, en: `RingBuffer`, DSP, `PooledArray`, `EventBus.Publish/Post/DispatchPending` y `Filter/Search` del repositorio.

Las pruebas xUnit y de estrés están descritas en [PRUEBAS.md](PRUEBAS.md).

## Componentes de la Fase 2

### Por qué AAudio y MediaCodec en lugar de solo Godot
En Android, Godot detiene su bucle principal (y con él `AudioStreamGenerator`) al apagar la pantalla o pasar a segundo plano. Como la reproducción en segundo plano es imprescindible, en Android el audio sale por **AAudio** (`libaaudio.so`, P/Invoke con callbacks `UnmanagedCallersOnly`, modo de bajo consumo `POWER_SAVING`) y se decodifica con **NDK MediaCodec** (`libmediandk.so`: MP3, AAC, Vorbis y Opus por hardware o por el códec del sistema). Ninguno de los dos depende del hilo principal de Godot. En escritorio y en el editor se usa `GodotAudioOutput` (`AudioStreamGenerator`), alimentado por un hilo propio para que mover o minimizar la ventana no corte el sonido. `AudioOutputFactory` elige la salida.

### Motor de audio (`Audio/Engine`)
- **`AudioEngine`** implementa `IAudioRenderer`. Lo llama el hilo de audio de la salida. Intercambia la fuente de forma atómica (`SourceSlot`: fuente + remuestreador), aplica volumen con curva cuadrática, silencio y atenuación (*ducking*) con rampa sin clics, saturación suave, mezcla mono → estéreo y publica `AudioLevelEvent` cada ~50 ms con `EventBus.Post` (sin asignar).
- **Corrección de deriva**: si la fuente implementa `IBufferedRadioSource`, el motor ajusta el paso del remuestreador ±0,5 % para mantener el búfer en su nivel objetivo (35 %). Evita cortes por diferencias de reloj entre emisora y DAC sin saltos audibles.
- **`AAudioOutput`**: flujo estéreo `float`, reapertura automática ante `AAUDIO_ERROR_DISCONNECTED` (auriculares Bluetooth, USB de audio), con hasta 5 intentos (50 ms, 250 ms, 750 ms, 1,5 s y 3 s).

### Streaming por Internet (`Audio/Streaming`)
- **`InternetRadioSource`**: resuelve listas `.m3u`/`.pls`, sigue redirecciones, pide metadatos ICY y detecta el códec por `Content-Type` y por contenido. Prealmacena 2 s antes de sonar y vuelve a *Almacenando* si el búfer se vacía. Ante cualquier fallo de red reintenta con espera exponencial con variación aleatoria (0,5 s → 30 s) y recorre los flujos alternativos de la emisora. Solo pasa a *Error* si ningún flujo tiene un formato admitido. Tres vigilantes evitan esperas sin fin:
  - 12 s sin el primer audio (`FirstAudioTimeout`): pasa a la siguiente dirección. La que funciona se recuerda en memoria (hasta 256 emisoras) y se prueba primero la próxima vez;
  - 15 s sin recibir datos (`ReadTimeout`): se trata como corte;
  - 384 KiB recibidos sin una sola muestra de audio: se reinicia la conexión.
- **Pausa:** corta la conexión. Reanudar vuelve a conectar con el directo.
- **HLS**: lista maestra → variante según ancho de banda → segmentos MPEG-TS, AAC/MP3 en bruto o MP4 fragmentado (`EXT-X-MAP`), AES-128 (clave y IV por secuencia, 16 claves en caché como máximo), arranque 3 segmentos antes del final y recarga según `TARGETDURATION`. SAMPLE-AES y los códecs distintos de AAC y MP3 dentro de fMP4 se rechazan de forma explícita.
- **Separadores**: `CompressedFrameSplitter` (MP3 y AAC ADTS, salta ID3 y basura y exige confirmar cada trama con la cabecera siguiente cuando pierde la sincronía), `OggPacketReader` (CRC, reensamblado entre páginas, descarta continuaciones huérfanas, captura cabeceras Vorbis/Opus para `csd-0`/`csd-1`), `MpegTsDemuxer` (PAT/PMT/PES), `FragmentedMp4Reader` (cajas `moov`/`moof`/`mdat`, entrega AAC en ADTS o MP3) e `IcyMetadataFilter` (retira los metadatos del flujo y publica el título).
- Todo el camino de datos usa búferes fijos o de `ArrayPool`. El anillo de PCM tiene 2^20 muestras (~11 s estéreo a 48 kHz). Excepción: las bibliotecas de los decodificadores en C# pueden asignar memoria por trama; ocurre en el hilo de red, nunca en el de audio.
- **`StationSyncService`**: descarga el catálogo de Radio-Browser (`countrycode=ES`), descubre servidores por DNS con respaldo fijo, convierte estado → provincia o comunidad, géneros por etiquetas, fusiona con el catálogo embebido sin duplicar y guarda una caché comprimida validada (`StationCatalogWriter`).

### DSP (`Audio/DSP`)
Ver [MANUAL_DSP.md](MANUAL_DSP.md). `SdrRadioSource` une un `IRadioHardwareDriver` con formato IQ y el demodulador: hilo de captura, sintonía, búsqueda automática por SNR y paso a *Error* con `DispositivoDesconectado` si se desconecta el USB en caliente.

## Verificación realizada (Fase 2)

- `dotnet build`: 0 errores.
- 112 comprobaciones automáticas en total (61 de la Fase 1 + 51 nuevas), todas superadas:
  - remuestreador, decimadores FIR y política de espera;
  - separadores MP3, ADTS, Ogg (incluidas páginas dañadas y continuaciones huérfanas), MPEG-TS, HLS e ICY;
  - `AudioEngine` 44,1 → 48 kHz con pureza de tono 1,000;
  - **FM de extremo a extremo con IQ sintético**: piloto enganchado, separación estéreo L 39 dB / R 29 dB, RDS con PS «RADIO 1», RadioText «Buenos días» (tilde de la tabla RDS) y PI E211;
  - AM: tono de 1 kHz recuperado 56 dB por encima de los armónicos;
  - conversión y fusión de Radio-Browser y caché de ida y vuelta;
  - `InternetRadioSource` contra un servidor HTTP local: MP3 con ICY y corte forzado (reconexión automática), HLS maestra → TS/AAC → audio, servidor caído (reintento exponencial) y parada durante la espera.
- Zero-GC medido en `Render` del motor, remuestreador, decimadores, demoduladores FM/NFM/AM y RDS.
- Rendimiento: 4 s de IQ FM estéreo + RDS a 1,14 MS/s se procesan en ~180 ms (unas 22 veces más rápido que el tiempo real) en un núcleo del servidor de pruebas.
- AAudio y MediaCodec solo se pueden probar en un dispositivo Android. En las pruebas se sustituyen por un decodificador simulado con la misma interfaz `IAudioDecoder`.

## Componentes de la Fase 3

| Componente | Capa | Función |
|------------|------|---------|
| `AndroidUsbBridge` | Hardware | Canal de control autenticado con el plugin Kotlin. Gestiona la lista de receptores USB, los permisos y la apertura con descriptor, y envía metadatos a la notificación. Los comandos multimedia se publican como `MediaCommandEvent` sin depender del bucle de Godot. |
| `ControlChannelServer`, `ControlProtocol` | Hardware/Android | Socket Unix abstracto (UID del par + testigo de 128 bits) y tramas binarias Zero-GC. |
| `UsbDevFsTransport` | Hardware/Usb | Transferencias de control y URB masivos asíncronos por `ioctl` sobre el descriptor de `UsbManager`. |
| `RtlSdrDriver` (+ `Rtl2832`, `R82xxTuner`) | Hardware/Drivers | RTL2832U con R820T/R828D: FM por sintonizador y OM por muestreo directo. |
| `Si470xDriver` + `AAudioCapture` | Hardware/Drivers, Audio/Engine | Sintonizadores FM USB HID con RDS por hardware y captura del audio USB. |
| `HardwareRadioSourceBase` | Audio/Engine | Ciclo de vida común de las fuentes USB (`SdrRadioSource`, `TunerRadioSource`). |
| `EventBus.SubscribeOnPostingThread` | Core/Events | Observadores síncronos en el hilo que publica, para el puente en segundo plano. |
| Plugin `android/` + `addons/radioemblema/` | Android | Servicio en primer plano con MediaSession, foco de audio, «noisy», USB OTG y exportación desde Godot. |

Detalle completo, protocolo y resultados de las pruebas: [ANDROID.md](ANDROID.md).

## Componentes de la Fase 4

| Componente | Capa | Función |
|------------|------|---------|
| `UserSettings`, `SettingsManager` | Core/Models, Data | Preferencias inmutables y su persistencia JSON atómica con copia de seguridad y saneado. |
| `FavoritesStore` | Data | Favoritas ordenadas: guardado inmediato, consulta O(1) sin asignaciones y `FavoritesChangedEvent`. |
| `RadioController` | UI/Presentation | Presentador sin Godot. Recibe las órdenes de la botonera, las listas, el dial y la pantalla de bloqueo, y expone un estado observable por versión. Serializa y agrupa las operaciones de red y USB. |
| `UsbReceiverProvider` | Hardware | Abre el primer receptor compatible (permiso, descriptor, controlador y fuente) y lo libera. |
| `ThemeService`, `ThemeTokens`, `PaletteCorrector` | UI/ThemeEngine | 4 temas y 2 estéticas en caliente, colores derivados con contraste garantizado y corrección automática de paletas. |
| `GodotThemeFactory`, `UiTheme` | UI/ThemeEngine (Godot) | Construcción del `Theme` de Godot y acceso a colores y tipografías para el dibujo propio. |
| `ModernView`, `AnalogDialView`, `SettingsView` | UI/Views | Estética Moderna, estética Analógica Hi-Fi y panel de ajustes. |
| `ControlDeck`, `TransportBar`, `FrequencyDial`, `FrequencyDisplay`, `LevelMeter`, `StationListView`, `ColorPaletteEditor`, `VectorIcons` | UI/Components | Botonera, controles de reproducción con favorita, dial con aguja amortiguada, pantalla, vúmetro, volumen (`VolumeBar`), lista virtualizada, editor de colores e iconos vectoriales. |
| `MainScreen` + `Main.tscn` | UI | Escena principal: crea los servicios, monta la interfaz y la refresca solo cuando cambia el estado. |

Detalle, capturas y resultados de las pruebas: [MANUAL_UI.md](MANUAL_UI.md).

## Componentes de la Fase 5

| Componente | Capa | Función |
|------------|------|---------|
| `MediaFoundationDecoder` | Audio/Streaming | Decodificador MP3/AAC para Windows con los MFT del sistema. Llama a COM directamente por la tabla virtual (sin RCW ni finalizadores) y es Zero-GC en estado estable. |
| `PlatformAudioDecoders` | Audio/Streaming | Fábrica por defecto de `InternetRadioSource`: MediaCodec en Android, Media Foundation en Windows y decodificadores en C# en Linux y el resto. Si el del sistema no puede abrir MP3 o AAC, usa los de C#. |
| `ManagedMp3Decoder`, `ManagedAacDecoder` | Audio/Streaming | Decodificadores en C# con NLayer (MP3 y MP2) y SharpJaad (AAC). Añadidos en la 1.1.0. |
| `AppLog` | Core/Utilities | Registro rotativo en disco (≈ 1,5 MiB como máximo), seguro para varios hilos y con las credenciales de las URL eliminadas. |
| `CrashGuard` | Core/Utilities | Captura de excepciones no controladas y de tareas sin observar, con marca `ultimo_fallo.txt` para avisar en el siguiente arranque. |
| `HttpLimits`, `LengthLimitedStream` | Core/Utilities | Tamaño máximo de listas, segmentos, claves y catálogo remoto. |
| `SpanishFormat` | Core/Utilities | Coma decimal y fechas en español sin ICU (el proyecto usa `InvariantGlobalization`). |
| `SettingsManager.QuarantineFiles` | Data | «Restablecer ajustes»: aparta las preferencias sin borrarlas. |
| `MainScreen` (arranque seguro) | UI | Inicialización protegida con pantalla de fallo (*Reintentar* / *Restablecer ajustes y reintentar*), errores por fotograma acotados y ventana mínima de 380 × 560 en escritorio. |
| `export_presets.cfg` | Proyecto | Presets *Android* (APK/AAB con Gradle, 32 y 64 bits, iconos de lanzador adaptativos), *Windows* y *Linux* (x86_64). Renderizador *Compatibilidad* para máxima compatibilidad con GPU de gama baja. |
| `scripts/exportar.sh`, `scripts/exportar.ps1` | Proyecto | Exportación en una orden desde Linux o Windows. |
| `RadioEmblema.sln` | Proyecto | Necesario para que Godot compile C# al exportar. |
| `tests/` | Pruebas | `RadioEmblema.Tests` (239 pruebas xUnit), `Verificacion` (234 comprobaciones), `Laboratorio` (fuzzing, sanitizadores y pruebas diferenciales) y `Nucleo` (las fuentes de `src/` como biblioteca, para instrumentarlas y mutarlas). |

## Evolución 1.1.x

| Versión | Cambio de arquitectura |
|---------|------------------------|
| 1.1.0 | Un solo trabajador de red a la vez (`StopAsync` espera al anterior) y vaciado protegido del anillo de audio; hilo propio en `GodotAudioOutput`; decodificadores en C#; `RadioController.MeterVersion` separa los vúmetros del resto; diseño de dos columnas (`MainScreen.UpdateLayout`), `VolumeBar` y atajos de teclado. |
| 1.1.1 | `SpainStationsRepo.IsCacheOlderThan`: el catálogo integrado más reciente manda sobre la caché. |
| 1.1.2 | `FirstAudioTimeout` y memoria de la dirección que funcionó; `FragmentedMp4Reader`; las direcciones de Radio-Browser se añaden como reserva; el motivo del fallo aparece en el aviso y en el registro. |
| 1.1.3 | `Station.PlaceKey` (clave de lugar aparte de `SearchKey`, que sigue identificando a la emisora al fusionar catálogos) y quinta pasada de `SpainStationsRepo.Search`; `InternetRadioSource` cambia al decodificador en C# cuando el del sistema acepta tramas sin devolver audio (`SystemDecoderStallFrames`) y repite la misma dirección sin esperas; orientación por sensor en Android. |
| 1.1.4 | Seguridad: presupuesto de muestras y bytes por segmento en `FragmentedMp4Reader`; `StreamUriPolicy` (listas HTTPS sin pasar a HTTP); `PublicNetworkConnector` (solo direcciones públicas); `StreamEndpoint.IsCommunity` e `IStreamProvenance` (origen Radio-Browser); un trabajador nuevo no empieza si el anterior sigue vivo. |
| 1.1.5 | `InternetRadioSource` detecta en HLS un servidor que reinicia su numeración y una lista que deja de avanzar; `CompressedFrameSplitter` y `MpegTsDemuxer` dan el mismo resultado sea cual sea el troceado de la red; `MediaCodecDecoder.CreateCore` separado para probarlo con un sistema simulado. |

Detalle en [CAMBIOS.md](CAMBIOS.md) y, para la interfaz, en [MANUAL_UI.md](MANUAL_UI.md).

## Plataformas

La lógica es la misma en todas las plataformas; solo cambian tres puntos de extensión:

| Punto | Android | Windows | Linux / macOS |
|-------|---------|---------|-------------------------------|
| Decodificador (`AudioDecoderFactory`) | `MediaCodecDecoder`; respaldo gestionado | `MediaFoundationDecoder`; respaldo gestionado | `ManagedMp3Decoder` (NLayer) y `ManagedAacDecoder` (SharpJaad) |
| Salida de audio (`AudioOutputFactory`) | `AAudioOutput` (funciona con la pantalla apagada; reapertura con reintentos) | `GodotAudioOutput` (hilo propio de alimentación) | `GodotAudioOutput` |
| Receptores USB (`IUsbReceiverProvider`) | `UsbReceiverProvider` con `AndroidUsbBridge` | No disponible (mensaje en la interfaz) | No disponible |

## Decodificador de Windows (`MediaFoundationDecoder`)

1. **COM.** Se garantiza un apartamento multihilo con `CoIncrementMTAUsage`. Si `CoInitializeEx` responde `RPC_E_CHANGED_MODE` (Godot ya inicializó COM como STA en ese hilo), el decodificador se crea en un hilo dedicado «RadioEmblema-MF».
2. **Activación.** Primero `CoCreateInstance` con el CLSID del decodificador de Microsoft (MP3 `bbeea841-0a63-4f52-a7ab-a9b3a84ed38a`, AAC `32d186a7-218f-4c75-8876-dd77273a8999`) pidiendo `IID_IMFTransform` = `bf94c121-5b05-4e6f-8000-ba598961414d`. Si falla, `MFTEnumEx` en la categoría de decodificadores de audio con `SYNCMFT | LOCALMFT | SORTANDFILTER` y `IMFActivate::ActivateObject` sobre cada candidato. Si todo falla, el registro anota los tres HRESULT.
3. **Tipos.** Entrada en tres variantes (datos completos, sin datos de usuario, mínima). Salida en float de 32 bits o, si no se ofrece, PCM de 16 bits. Ante `MF_E_TRANSFORM_STREAM_CHANGE` se renegocia.
4. **Llamadas COM.** Se hacen por la tabla virtual con punteros a función no administrados: sin RCW, sin finalizadores y sin asignaciones por trama. Los índices de la tabla, los GUID y los HRESULT están comprobados con las cabeceras públicas de Media Foundation (`mftransform.h`, `mfobjects.h`, `mfidl.h`).

Ogg Vorbis/Opus no se decodifica en Windows ni en Linux: `InternetRadioSource` prueba otro servidor de la emisora. Historial de los cambios en [CAMBIOS.md](CAMBIOS.md).

Detalle: [GUIA_EXPORTACION.md](GUIA_EXPORTACION.md), [SEGURIDAD.md](SEGURIDAD.md) y [PRUEBAS.md](PRUEBAS.md).
