# RadioEmblema

Versión **1.1.5**. Manual para quien usa la app: [docs/MANUAL_USUARIO.md](docs/MANUAL_USUARIO.md). Historial: [docs/CAMBIOS.md](docs/CAMBIOS.md).

Radio AM/FM de toda España (Península, Illes Balears, Canarias, Ceuta y Melilla) para **Android, Windows y Linux**, hecha con **Godot 4.8 .NET (C#)**. Funciona por Internet (streaming) y, en Android, también sin Internet con receptores USB OTG (RTL-SDR y sintonizadores FM USB).

![RadioEmblema en escritorio](docs/capturas/10_escritorio_moderna_oscuro.png)

| Moderna · Oscuro | Analógica · Claro | Analógica · Noche OLED | Moderna · Personalizado |
|---|---|---|---|
| ![](docs/capturas/01_moderna_oscuro.png) | ![](docs/capturas/04_analogica_claro.png) | ![](docs/capturas/05_analogica_noche_oled_am.png) | ![](docs/capturas/09_moderna_personalizado.png) |

*Capturas de la 1.1.3 en Linux con un audio de prueba local. Hay más en [docs/capturas/](docs/capturas/).*

| Función | Android 8+ (32 y 64 bits) | Windows 10/11 | Linux x86_64 |
|---------|---------|---------------|-------|
| Radio por Internet (MP3, AAC, HLS con TS o fMP4) | Sí (MediaCodec; respaldo en C#) | Sí (Media Foundation; respaldo en C#) | Sí (decodificadores gestionados NLayer y SharpJaad) |
| Radio por Internet en Ogg Vorbis/Opus | Sí | No (se prueba otro servidor de la emisora) | No |
| Interfaz moderna y analógica, 4 temas, favoritas | Sí | Sí | Sí |
| Diseño de dos columnas en ventanas apaisadas | Sí, al girar el móvil o la tableta | Sí | Sí |
| Atajos de teclado | Con teclado externo | Sí | Sí |
| Receptores USB (RTL-SDR, Si470x) | Sí | No | No |
| Segundo plano y controles en pantalla de bloqueo | Sí | No aplica | No aplica |

## Estado

Las cinco fases están entregadas y la versión actual es la 1.1.5 (código Android 14).

Novedades de la 1.1.5, que sale de las pruebas diferenciales, el fuzzing, los sanitizadores y la mutación (detalle en [CAMBIOS.md](docs/CAMBIOS.md)):

- **HLS en directo:** la app se quedaba muda, y decía «Reproduciendo», si el servidor reiniciaba su numeración o dejaba de publicar audio. Ahora sigue o reconecta.
- **RDS:** tabla de caracteres completa (antes 92 salían en blanco, entre ellos Ü, Ï, ª, º y €).
- **Datos dañados:** varios fallos corregidos en los lectores de audio, listas y catálogos.
- **Qué está demostrado:** [DEMOSTRADO.md](docs/DEMOSTRADO.md) separa lo comprobado ejecutando de lo que falta por probar.

Novedades de la 1.1.4, que corrige los fallos de la auditoría de seguridad de la 1.1.3 (detalle en [CAMBIOS.md](docs/CAMBIOS.md)):

- **Emisoras maliciosas:** un archivo de audio manipulado ya no puede bloquear el procesador ni agotar la memoria.
- **Red:** una emisora segura nunca pasa a una dirección sin cifrar, ninguna puede hacer que la app pida direcciones de la red de casa y no se guardan cookies.
- **Radio-Browser:** las emisoras cuya dirección viene de ese catálogo público lo indican en pantalla.
- **Android:** el APK es de publicación, con una clave de firma definitiva. El registro queda en el espacio privado de la app y se copia desde Ajustes.

Novedades de la 1.1.3:

- **Android en horizontal:** la app gira con el móvil y pasa al diseño de dos columnas.
- **Buscador por lugar:** el campo de búsqueda encuentra emisoras por ciudad, provincia o comunidad autónoma, además de por nombre y cadena.
- **Frecuencias locales:** 378 frecuencias de 18 ciudades (antes 28, solo de Madrid y Barcelona).
- **Onda Madrid:** dirección oficial integrada, y cambio automático al decodificador en C# cuando el del sistema recibe datos sin dar sonido.

Limitaciones conocidas:

- **Onda Madrid en Android y Windows:** la corrección está comprobada en Linux con la emisión real. En el móvil y en Windows falta la confirmación del usuario, porque el fallo dependía del decodificador de cada sistema.
- **Catálogo integrado:** 72 emisoras, 37 con dirección de Internet. Las demás dependen de la sincronización con Radio-Browser.
- **Frecuencias locales:** 18 provincias tienen marcas en el dial (las de las ciudades de la tabla de [CATALOGO_EMISORAS.md](docs/CATALOGO_EMISORAS.md)). En las otras 34 el dial sigue sin marcas.
- **Ogg Vorbis/Opus** no suena en Windows ni en Linux.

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

Exportación en una orden, desde Windows o Linux: `scripts/exportar.ps1` o `scripts/exportar.sh` (destinos `apk`, `apk-pruebas`, `aab`, `windows`, `linux`, `todo`).

**Paso a paso para generar el APK, el AAB, el `.exe` y el ejecutable de Linux: [docs/GUIA_EXPORTACION.md](docs/GUIA_EXPORTACION.md).**

## Compilar

```bash
dotnet build RadioEmblema.sln -c ExportRelease
```

O abrir `project.godot` con Godot 4.8 .NET, pulsar *Compilar* y ejecutar (F5): la escena principal es `src/UI/Main.tscn`. La radio por Internet suena en Windows (Media Foundation) y en Linux/macOS (decodificadores gestionados). El modo USB necesita Android. Compila sin errores. La documentación XML es obligatoria en todo el código propio; `CS1591` queda como aviso porque los generadores de código de Godot emiten miembros sin documentar (todos los avisos están en código generado de los nodos de Godot: `GodotAudioOutput` y los plugins de editor).

## Pruebas

```bash
cd tests/RadioEmblema.Tests && dotnet test -c Release     # 239 pruebas xUnit: Zero-GC, estrés, corpus de fuzzing, referencias, streaming
cd tests/Verificacion && dotnet run -c Release          # 234 comprobaciones funcionales (fases 1–4)
```

Detalle en [docs/PRUEBAS.md](docs/PRUEBAS.md). Seguridad y fallos críticos: [docs/SEGURIDAD.md](docs/SEGURIDAD.md).

## Estructura

```text
RadioEmblema/
├── project.godot, export_presets.cfg (Android, Windows y Linux), RadioEmblema.csproj, RadioEmblema.sln
├── docs/                 Arquitectura, DSP, Android, interfaz (con capturas), catálogo,
│                         guía de exportación, seguridad, pruebas, manual de usuario y cambios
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
    ├── Audio/Streaming/  InternetRadioSource (HTTP/ICY/HLS), separadores MP3/AAC/Ogg/TS/fMP4,
    │                     decodificadores MediaCodec (Android), Media Foundation (Windows)
    │                     y en C# (Linux y respaldo),
    │                     sincronización con Radio-Browser
    ├── Audio/DSP/        Demoduladores FM (WFM/NFM estéreo) y AM, decodificador RDS, SdrRadioSource
    ├── Hardware/         AndroidUsbBridge (canal de control), Android/ (protocolo y plugin),
    │                     Usb/ (usbdevfs), Drivers/ (RTL2832U + R82xx, Si470x), UsbReceiverProvider
    ├── UI/Presentation/  RadioController (presentador sin Godot), textos de interfaz
    ├── UI/ThemeEngine/   ThemeService, colores derivados, corrección de contraste, Theme de Godot
    ├── UI/Views/         ModernView, AnalogDialView, Settings · UI/Main.tscn + MainScreen
    ├── UI/Components/    Botonera, dial, pantalla, vúmetro, volumen, lista, editor de colores, iconos
    └── Data/             SpainStationsRepo, catálogo, SettingsManager (preferencias), FavoritesStore
```

## Documentación

| Documento | Para quién | Contenido |
|-----------|------------|-----------|
| [MANUAL_USUARIO.md](docs/MANUAL_USUARIO.md) | Usuario | Instalación, uso, favoritas, ajustes, teclado, USB, solución de problemas y registro |
| [ARQUITECTURA.md](docs/ARQUITECTURA.md) | Desarrollo | Capas, componentes por fase, cambios de la 1.1.x, plataformas y decodificadores |
| [MANUAL_UI.md](docs/MANUAL_UI.md) | Desarrollo | Interfaz dual, diseño adaptable, botonera, favoritas y motor de temas (con capturas) |
| [MANUAL_DSP.md](docs/MANUAL_DSP.md) | Desarrollo | Demodulación FM/AM, RDS y medida de señal |
| [ANDROID.md](docs/ANDROID.md) | Desarrollo | Plugin Kotlin, canal de control, USB OTG y servicio en primer plano |
| [CATALOGO_EMISORAS.md](docs/CATALOGO_EMISORAS.md) | Desarrollo | Contenido, direcciones, sincronización, caché y esquema del catálogo |
| [GUIA_EXPORTACION.md](docs/GUIA_EXPORTACION.md) | Compilación | APK, AAB, Windows y Linux paso a paso, y solución de problemas |
| [SEGURIDAD.md](docs/SEGURIDAD.md) | Desarrollo | Superficie de ataque, límites de red, almacenamiento y fallos críticos |
| [PRUEBAS.md](docs/PRUEBAS.md) | Desarrollo | Pruebas xUnit, verificación funcional e interfaz |
| [DEMOSTRADO.md](docs/DEMOSTRADO.md) | Todos | Qué se ha demostrado ejecutando la app y sus pruebas, y qué no |
| [CAMBIOS.md](docs/CAMBIOS.md) | Todos | Historial de versiones 1.0.0 a 1.1.5 |

## Componentes de terceros

| Componente | Uso | Licencia |
|------------|-----|----------|
| [NLayer](https://github.com/naudio/NLayer) 3.1.1 | Decodificador MP3/MP2 gestionado (Linux y respaldo) | MIT |
| [SharpJaad.AAC](https://www.nuget.org/packages/SharpJaad.AAC) 0.2.1 | Decodificador AAC gestionado (Linux y respaldo) | MIT |

Se descargan de NuGet al compilar (`dotnet restore`).
