# RadioEmblema

Versión **1.1.2**. Manual para quien usa la app: [docs/MANUAL_USUARIO.md](docs/MANUAL_USUARIO.md). Historial: [docs/CAMBIOS.md](docs/CAMBIOS.md).

Radio AM/FM de toda España (Península, Illes Balears, Canarias, Ceuta y Melilla) para **Android, Windows y Linux**, hecha con **Godot 4.8 .NET (C#)**. Funciona por Internet (streaming) y, en Android, también sin Internet con receptores USB OTG (RTL-SDR y sintonizadores FM USB).

| Función | Android 8+ (32 y 64 bits) | Windows 10/11 | Linux x86_64 |
|---------|---------|---------------|-------|
| Radio por Internet (MP3, AAC, HLS) | Sí (MediaCodec) | Sí (Media Foundation) | Sí (decodificadores gestionados NLayer y SharpJaad) |
| Radio por Internet en Ogg Vorbis/Opus | Sí | No (se prueba otro servidor de la emisora) | No |
| Interfaz moderna y analógica, 4 temas, favoritas | Sí | Sí | Sí |
| Diseño de dos columnas en horizontal y atajos de teclado | Sí (tableta, horizontal, teclado externo) | Sí | Sí |
| Receptores USB (RTL-SDR, Si470x) | Sí | No | No |
| Segundo plano y controles en pantalla de bloqueo | Sí | No aplica | No aplica |

## Estado

| Fase | Contenido | Estado |
|------|-----------|--------|
| 1 | Arquitectura Core, utilidades Zero-GC, EventBus y catálogo de emisoras | **Entregada** |
| 2 | Motor de audio, streaming con reconexión, DSP AM/FM/RDS | **Entregada** |
| 3 | Plugin Android: USB OTG y servicio en primer plano | **Entregada** |
| 4 | Interfaz dual (moderna y analógica), motor de 4 temas y favoritas | **Entregada** |
| 5 | Ensamblaje final, Windows, pruebas de estrés y memoria, seguridad, fallos críticos y guía APK/AAB | **Entregada** |

## Requisitos

- Godot **4.8 .NET** (edición «Mono/.NET»).
- **.NET SDK 10** (GodotSharp 4.8.0 solo admite `net10.0`).
- Para Android: Android SDK (plataforma 36, build-tools 36.1.0), JDK 17 o superior y plantilla de compilación Gradle de Godot. El plugin ya compilado está en `addons/radioemblema/bin/`; para recompilarlo, ver [docs/ANDROID.md](docs/ANDROID.md).
- Para Windows y Linux: solo las plantillas de exportación 4.8 .NET.

Exportación en una orden, desde Windows o Linux: `scripts/exportar.ps1` o `scripts/exportar.sh` (destinos `apk`, `aab`, `windows`, `linux`, `todo`).

**Paso a paso para generar el APK, el AAB, el `.exe` y el ejecutable de Linux: [docs/GUIA_EXPORTACION.md](docs/GUIA_EXPORTACION.md).**

## Compilar

```bash
dotnet build RadioEmblema.sln -c ExportRelease
```

O abrir `project.godot` con Godot 4.8 .NET, pulsar *Compilar* y ejecutar (F5): la escena principal es `src/UI/Main.tscn`. La radio por Internet suena en Windows (Media Foundation) y en Linux/macOS (decodificadores gestionados). El modo USB necesita Android. Compila sin errores. La documentación XML es obligatoria en todo el código propio; `CS1591` queda como aviso porque los generadores de código de Godot emiten miembros sin documentar (todos los avisos están en código generado de los nodos de Godot: `GodotAudioOutput` y los plugins de editor).

## Pruebas

```bash
cd tests/RadioEmblema.Tests && dotnet test -c Release     # 63 pruebas xUnit: Zero-GC, estrés, fuzzing, robustez
cd tests/Verificacion && dotnet run -c Release          # 232 comprobaciones funcionales (fases 1–4)
```

Detalle en [docs/PRUEBAS.md](docs/PRUEBAS.md). Seguridad y fallos críticos: [docs/SEGURIDAD.md](docs/SEGURIDAD.md).

## Estructura

```text
RadioEmblema/
├── project.godot, export_presets.cfg (Android, Windows y Linux), RadioEmblema.csproj, RadioEmblema.sln
├── docs/                 Arquitectura, DSP, Android, interfaz (con capturas), catálogo,
│                         guía de exportación, seguridad y pruebas
├── tests/                RadioEmblema.Tests (xUnit) y Verificacion (consola)
├── scripts/              exportar.sh (Linux/macOS) y exportar.ps1 (Windows)
├── android/radioemblema-plugin/  Plugin nativo Kotlin (USB OTG, servicio en primer plano, MediaSession)
├── android/build/        Plantilla Gradle de Godot (se genera al exportar; no se versiona)
├── addons/radioemblema/  Plugin de editor/exportación de Godot y AAR compilados
├── assets/data/          spain_stations.json (catálogo embebido)
├── assets/fonts/         Inter, Source Serif 4 y JetBrains Mono (OFL)
├── assets/themes/        Temas base .tres (Claro, Oscuro, Noche OLED, Personalizado)
├── assets/icons/         Icono (SVG, ICO de Windows) e iconos de lanzador de Android
└── src/
    ├── Core/Interfaces/  IRadioSource, IRadioHardwareDriver, IThemeService, IStationRepository
    ├── Core/Models/      Frequency, FrequencyBand, Station, regiones, ThemeConfig, estados
    ├── Core/Utilities/   RingBuffer<T>, DspMath, filtros, FrequencyMath, GeoSpainValidator,
    │                     TextNormalizer, ColorContrast, PooledArray<T>, Guard, excepciones,
    │                     AppLog (registro rotativo), CrashGuard (fallos críticos), HttpLimits,
    │                     SpanishFormat (formato español sin ICU)
    ├── Core/Events/      EventBus sin asignaciones y eventos de la radio
    ├── Audio/Engine/     AudioEngine (mezcla, volumen, remuestreo), salidas AAudio y Godot
    ├── Audio/Streaming/  InternetRadioSource (HTTP/ICY/HLS), separadores MP3/AAC/Ogg/TS,
    │                     decodificadores MediaCodec (Android) y Media Foundation (Windows),
    │                     sincronización con Radio-Browser
    ├── Audio/DSP/        Demoduladores FM (WFM/NFM estéreo) y AM, decodificador RDS, SdrRadioSource
    ├── Hardware/         AndroidUsbBridge (canal de control), Android/ (protocolo y plugin),
    │                     Usb/ (usbdevfs), Drivers/ (RTL2832U + R82xx, Si470x), UsbReceiverProvider
    ├── UI/Presentation/  RadioController (presentador sin Godot), textos de interfaz
    ├── UI/ThemeEngine/   ThemeService, colores derivados, corrección de contraste, Theme de Godot
    ├── UI/Views/         ModernView, AnalogDialView, Settings · UI/Main.tscn + MainScreen
    ├── UI/Components/    Botonera, dial, pantalla, vúmetro, lista, editor de colores, iconos
    └── Data/             SpainStationsRepo, catálogo, SettingsManager (preferencias), FavoritesStore
```

## Documentación

| Documento | Para quién | Contenido |
|-----------|------------|-----------|
| [MANUAL_USUARIO.md](docs/MANUAL_USUARIO.md) | Usuario | Instalación, uso, favoritas, ajustes, USB, solución de problemas y registro |
| [ARQUITECTURA.md](docs/ARQUITECTURA.md) | Desarrollo | Capas, componentes por fase, plataformas y decodificador de Windows |
| [MANUAL_UI.md](docs/MANUAL_UI.md) | Desarrollo | Interfaz dual, botonera, favoritas y motor de temas (con capturas) |
| [MANUAL_DSP.md](docs/MANUAL_DSP.md) | Desarrollo | Demodulación FM/AM, RDS y medida de señal |
| [ANDROID.md](docs/ANDROID.md) | Desarrollo | Plugin Kotlin, canal de control, USB OTG y servicio en primer plano |
| [CATALOGO_EMISORAS.md](docs/CATALOGO_EMISORAS.md) | Desarrollo | Esquema y contenido del catálogo de emisoras |
| [GUIA_EXPORTACION.md](docs/GUIA_EXPORTACION.md) | Compilación | APK, AAB, Windows y Linux paso a paso, y solución de problemas |
| [SEGURIDAD.md](docs/SEGURIDAD.md) | Desarrollo | Superficie de ataque, límites de red, almacenamiento y fallos críticos |
| [PRUEBAS.md](docs/PRUEBAS.md) | Desarrollo | Pruebas xUnit, verificación funcional e interfaz |
| [CAMBIOS.md](docs/CAMBIOS.md) | Todos | Historial de versiones 1.0.0 a 1.1.2 |

## Componentes de terceros

| Componente | Uso | Licencia |
|------------|-----|----------|
| [NLayer](https://github.com/naudio/NLayer) 3.1.1 | Decodificador MP3/MP2 gestionado (Linux y respaldo) | MIT |
| [SharpJaad.AAC](https://www.nuget.org/packages/SharpJaad.AAC) 0.2.1 | Decodificador AAC gestionado (Linux y respaldo) | MIT |

Se descargan de NuGet al compilar (`dotnet restore`).
