# Guía paso a paso: compilar para Android (APK/AAB), Windows y Linux

Esta guía lleva desde un equipo vacío (Windows o Linux) hasta un APK instalable, un AAB listo para Google Play, un `RadioEmblema.exe` para Windows y un ejecutable para Linux. Lo que se ha comprobado de verdad y lo que no está en «Resultado verificado», al final.

## 0. Qué se obtiene

| Destino | Archivo | Funciones |
|---------|---------|-----------|
| Android (pruebas) | `build/android/RadioEmblema-debug.apk` | Todo: Internet, USB OTG (RTL-SDR, Si470x), segundo plano, pantalla de bloqueo |
| Android (Google Play) | `build/android/RadioEmblema.aab` | Igual, firmado con tu clave de publicación |
| Windows 10/11 x64 | `build/windows/RadioEmblema.exe` + `RadioEmblema.pck` + `data_RadioEmblema_windows_x86_64/` | Radio por Internet (MP3, AAC y HLS), interfaz completa, 4 temas, 2 estéticas y favoritas. El modo USB es exclusivo de Android |
| Linux x86_64 | `build/linux/RadioEmblema.x86_64` + `RadioEmblema.pck` + `data_RadioEmblema_linuxbsd_x86_64/` | Radio por Internet (MP3, AAC y HLS, con decodificadores en C# incluidos en la app), interfaz completa, temas y favoritas |

### Atajo: scripts de exportación

Una vez instalado lo del paso 1, basta con una orden desde la raíz del proyecto:

```bash
# Linux / macOS
GODOT=/ruta/Godot_v4.8-stable_mono_linux.x86_64 ./scripts/exportar.sh apk windows linux
```

```powershell
# Windows (PowerShell)
$env:GODOT = "C:\Godot\Godot_v4.8-stable_mono_win64_console.exe"
.\scripts\exportar.ps1 apk windows linux
```

Destinos: `apk` y `aab` (de publicación; necesitan las variables de la clave, §2.2), `apk-pruebas` (depuración, no se debe repartir), `windows`, `linux` o `todo` (APK, Windows y Linux; el AAB se pide aparte). Desde cualquiera de los dos sistemas se puede exportar a los tres destinos. Si PowerShell bloquea el script, ejecútalo con `powershell -ExecutionPolicy Bypass -File .\scripts\exportar.ps1 windows`.

## 1. Herramientas

| Herramienta | Versión | Notas |
|-------------|---------|-------|
| Godot | **4.8 .NET** («Godot_v4.8-stable_mono») | La edición estándar (sin .NET) no sirve |
| .NET SDK | **10.x** | `dotnet --version` debe mostrar 10.0.x |
| JDK | **17 o 21** | Recomendado Eclipse Temurin 21 u OpenJDK 21 |
| Android SDK | plataforma **android-36**, **build-tools 36.1.0**, platform-tools, cmdline-tools | No hace falta el NDK |
| Plantillas de exportación | **4.8.stable.mono** | Las de la edición .NET (`..._mono_export_templates.tpz`) |

### 1.1 Godot y .NET

1. Descarga Godot 4.8 .NET desde <https://godotengine.org/download> y descomprímelo.
2. Instala el .NET SDK 10 desde <https://dotnet.microsoft.com/download>.
3. Abre Godot → **Editor → Administrar plantillas de exportación → Descargar e instalar**. Si no hay red en ese equipo, usa **Instalar desde archivo** con `Godot_v4.8-stable_mono_export_templates.tpz`.

### 1.2 Android SDK (solo para Android)

Con Android Studio: *SDK Manager* → marca *Android 16 (API 36)*, *Android SDK Build-Tools 36.1.0*, *Platform-Tools* y *Command-line Tools*.

Sin Android Studio (línea de órdenes):

```bash
# Linux/macOS (en Windows, sdkmanager.bat)
sdkmanager --sdk_root="$HOME/android-sdk" "platform-tools" "platforms;android-36" "build-tools;36.1.0" "cmdline-tools;latest"
sdkmanager --sdk_root="$HOME/android-sdk" --licenses
```

> Si falta `build-tools;36.1.0`, Godot se detiene con *«Unable to find Android SDK package 'build-tools/36.1.0'»*.

### 1.3 Ajustes del editor

**Editor → Configuración del editor → Exportar → Android**:

| Ajuste | Valor |
|--------|-------|
| Java SDK Path | Carpeta del JDK (p. ej. `C:\Program Files\Eclipse Adoptium\jdk-21` o `/usr/lib/jvm/java-21-openjdk-amd64`) |
| Android SDK Path | Carpeta del SDK (p. ej. `%LOCALAPPDATA%\Android\Sdk` o `~/android-sdk`) |
| Debug Keystore | Ver paso 2.1 (Godot crea uno si lo dejas vacío) |

## 2. Claves de firma

**Nunca subas un almacén de claves (`.keystore`/`.jks`) ni sus contraseñas al repositorio.** El `.gitignore` ya excluye `*.keystore` y `*.jks`.

### 2.1 Clave de depuración (APK de pruebas)

```bash
keytool -genkeypair -v -keystore debug.keystore -storepass android -alias androiddebugkey \
        -keypass android -keyalg RSA -keysize 2048 -validity 10000 -dname "CN=Android Debug,O=Android,C=US"
```

Indica su ruta en *Debug Keystore* (usuario `androiddebugkey`, contraseña `android`).

### 2.2 Clave de publicación (APK para repartir y AAB para Google Play)

Desde la 1.1.4 todas las versiones se firman con la misma clave. **Usa siempre ese archivo:** con otra clave, Android obliga a desinstalar y se pierden favoritas y ajustes. La huella SHA-256 de su certificado empieza por `8C:A6:DF:35`. La orden siguiente solo sirve para empezar de cero con una clave nueva:

```bash
keytool -genkeypair -v -keystore radioemblema-publicacion.keystore -alias radioemblema \
        -keyalg RSA -keysize 4096 -validity 10000
```

`keytool` pide la contraseña y los datos del certificado. Guarda el archivo y la contraseña en un gestor seguro y haz copia: si se pierde, no podrás actualizar la app (salvo que uses *Play App Signing*, recomendado).

Para no escribir la contraseña en `export_presets.cfg`, pásala por variables de entorno (Godot las lee al exportar):

```bash
export GODOT_ANDROID_KEYSTORE_RELEASE_PATH=/ruta/segura/radioemblema-publicacion.keystore
export GODOT_ANDROID_KEYSTORE_RELEASE_USER=radioemblema
export GODOT_ANDROID_KEYSTORE_RELEASE_PASSWORD='tu-contraseña'
```

En Windows (PowerShell): `$env:GODOT_ANDROID_KEYSTORE_RELEASE_PATH="C:\claves\radioemblema-publicacion.keystore"`, etc.

## 3. Preparar el proyecto

1. Abre `project.godot` con Godot 4.8 .NET. La primera vez importa los recursos (unos segundos).
2. Pulsa **Compilar** (martillo, arriba a la derecha) o ejecuta `dotnet build RadioEmblema.csproj`. La primera vez descarga de NuGet los decodificadores NLayer y SharpJaad.AAC, así que hace falta conexión. Debe terminar con *0 errores* (los avisos `CS1591` vienen del código que genera Godot).
3. Comprueba que existe **`RadioEmblema.sln`** en la raíz. Godot lo necesita para compilar C# al exportar: sin él, la exportación «termina» pero el APK no lleva el código C# y la app se cierra al abrirse.
4. Solo Android: **Proyecto → Instalar plantilla de compilación de Android**. Crea `android/build/` (no se versiona). El plugin nativo vive aparte, en `android/radioemblema-plugin/`, y ya está compilado en `addons/radioemblema/bin/`.
5. Comprueba que el plugin está activo en **Proyecto → Configuración del proyecto → Plugins** (*RadioEmblema*).

## 4. Exportar para Android

### 4.1 Desde el editor

1. **Proyecto → Exportar…** → preset **Android**.
2. Revisa (ya vienen configurados):
   - *Gradle Build → Use Gradle Build*: activado (obligatorio por el plugin AAR).
   - *Architectures*: `arm64-v8a` y `armeabi-v7a` (móviles de 32 bits de gama baja); *Compress Native Libraries* activado.
   - *Min SDK* 26 · *Target SDK* 36.
   - *Package → Unique Name*: `es.radioemblema.app`.
   - *Version → Code/Name*: súbelos en cada publicación (Play rechaza un *version code* repetido). La 1.1.5 usa el código 14. Cambia también `config/version` en `project.godot`: es la que se ve en Ajustes y en el registro.
   - *Permissions*: Internet, estado de red, bloqueo de activación y ajustes de audio. Los de USB, servicio en primer plano, notificaciones y micrófono (captura del audio de los sintonizadores USB) los añade el manifiesto del plugin.
3. **APK para repartir**: define las variables de la clave (§2.2) y usa `scripts/exportar.sh apk`, o exporta con *Exportar con depuración* desmarcado.
   **APK de pruebas**: *Gradle Build → Export Format* = `Export APK` → **Exportar proyecto…** con *Exportar con depuración* marcado → guarda como `build/android/RadioEmblema-debug.apk`.
4. **AAB para Play**: *Export Format* = `Export AAB` → **Exportar proyecto…** con *Exportar con depuración* desmarcado → `build/android/RadioEmblema.aab`.

La primera exportación descarga Gradle y dependencias (5–10 min); las siguientes tardan 1–2 min.

### 4.2 Desde la línea de órdenes (integración continua)

```bash
cd RadioEmblema
godot --headless --editor --quit                       # importa recursos la primera vez
godot --headless --install-android-build-template --export-debug "Android" build/android/RadioEmblema-debug.apk
# AAB de publicación (con las variables GODOT_ANDROID_KEYSTORE_RELEASE_* definidas y Export Format = AAB):
godot --headless --export-release "Android" build/android/RadioEmblema.aab
```

`--install-android-build-template` solo tiene efecto junto a una exportación.

### 4.3 Comprobar el paquete

```bash
unzip -l build/android/RadioEmblema-debug.apk | grep RadioEmblema.dll    # debe aparecer: el código C# va dentro
$ANDROID_HOME/build-tools/36.1.0/aapt2 dump badging build/android/RadioEmblema-debug.apk | grep -E "package|permission"
$ANDROID_HOME/build-tools/36.1.0/apksigner verify --print-certs build/android/RadioEmblema-debug.apk
jarsigner -verify build/android/RadioEmblema.aab                       # «jar verified.»
```

### 4.4 Instalar y probar en un móvil

1. En el móvil: *Ajustes → Información del teléfono →* pulsa 7 veces *Número de compilación* → *Opciones de desarrollador → Depuración USB*.
2. `adb install -r build/android/RadioEmblema-debug.apk` (o el botón *Ejecutar en dispositivo* del editor).
3. Registros en vivo: `adb logcat -s godot RadioEmblema`.
4. Lista de comprobación en dispositivo:
   - [ ] Arranca, pide permiso de notificaciones y muestra el catálogo.
   - [ ] Reproduce una emisora MP3 (p. ej. Cadena SER) y una AAC/HLS.
   - [ ] Pausar mientras conecta: no empieza a sonar sola. Cambiar rápido de emisora: suena solo la última.
   - [ ] Apagar pantalla 5 min: el audio sigue; los controles aparecen en la pantalla de bloqueo.
   - [ ] Siguiente/anterior/pausa desde la notificación y desde auriculares Bluetooth.
   - [ ] Llamada entrante: baja o pausa; al colgar, se recupera.
   - [ ] Desconectar auriculares con cable: pausa (`AUDIO_BECOMING_NOISY`).
   - [ ] Modo avión 30 s y volver: reconecta solo.
   - [ ] USB OTG: conectar un RTL-SDR o un Si470x, aceptar el permiso, sintonizar FM, ver RDS; desconectarlo en caliente: aviso sin cierre.
   - [ ] Cambiar estética, los 4 temas y el tema personalizado; reiniciar: se conservan.
   - [ ] Favoritas: añadir con la estrella, reiniciar, siguen ahí.

### 4.5 Publicar en Google Play

1. Crea la app en Play Console con el paquete `es.radioemblema.app`.
2. Activa *Play App Signing* y sube `RadioEmblema.aab` a una pista de pruebas internas.
3. Declara en *Contenido de la app*: servicio en primer plano de tipo *mediaPlayback* (reproducción de radio) y *microphone* (captura del audio del sintonizador USB, no del micrófono del móvil); política de privacidad (la app no recoge datos personales: ver `docs/SEGURIDAD.md`).

## 5. Exportar para Windows

1. Instala las plantillas 4.8 .NET (paso 1.1). No hace falta nada más: el decodificador MP3/AAC es Media Foundation, incluido en Windows 10 y 11, y la app lleva otro en C# de respaldo.
2. **Proyecto → Exportar… → Windows** → **Exportar proyecto…** → `build/windows/RadioEmblema.exe` (sin depuración para la versión final).
   - Línea de órdenes: `godot --headless --export-release "Windows" build/windows/RadioEmblema.exe`.
3. Reparte la carpeta `build/windows/` completa (el `.exe`, `RadioEmblema.pck` y `data_RadioEmblema_windows_x86_64/`, que contiene el runtime de .NET). Comprimida ocupa unos 75 MB.
4. Requisitos del equipo: Windows 10 (1809) u 11 de 64 bits. En las ediciones **N/KN**, que no traen Media Foundation, es opcional instalar el *Media Feature Pack* (Configuración → Aplicaciones → Características opcionales); sin él, la app usa sus propios decodificadores en C#.
5. El ejecutable no está firmado: SmartScreen mostrará *«Windows protegió su PC»* → *Más información → Ejecutar de todas formas*. Para distribución pública, firma con un certificado de firma de código (`signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 RadioEmblema.exe`) y activa *Codesign* en el preset.
6. Diferencias con Android:
   - Modo USB: muestra «El modo USB solo está disponible en la app de Android».
   - Emisoras solo en Ogg Vorbis/Opus: Windows no trae esos decodificadores; la app prueba el siguiente servidor de la emisora y, si todos son Ogg, lo indica.
   - Sin controles en pantalla de bloqueo; se cierra con la X de la ventana (guarda las preferencias).
   - La ventana se puede redimensionar (mínimo 380 × 560). Si es apaisada, la interfaz pasa a dos columnas.
   - Preferencias y registros: `%APPDATA%\Godot\app_userdata\RadioEmblema\`.

## 6. Exportar para Linux

1. **Proyecto → Exportar… → Linux** → `build/linux/RadioEmblema.x86_64` (o `./scripts/exportar.sh linux`).
2. Reparte la carpeta `build/linux/` completa y da permiso de ejecución: `chmod +x RadioEmblema.x86_64`.
3. Funciona la interfaz completa (temas, estéticas, favoritas, ajustes y catálogo). La radio por Internet suena en MP3, AAC y HLS con los decodificadores en C#; las emisoras solo en Ogg no. El modo USB solo está en Android.
4. Preferencias y registros: `~/.local/share/godot/app_userdata/RadioEmblema/`.

## 7. Solución de problemas

| Síntoma | Causa y solución |
|---------|------------------|
| *«no solution file was found at …/RadioEmblema.sln»* | Falta el `.sln`. Restáuralo o créalo: `dotnet new sln -n RadioEmblema --format sln && dotnet sln RadioEmblema.sln add RadioEmblema.csproj` |
| *CS0102 «already contains a definition»* al exportar | Hay copias de `src/` dentro de `android/build/`. El `.csproj` ya las excluye (`DefaultItemExcludes`); si lo modificaste, vuelve a añadir `android/**;tests/**;build/**` |
| *«Unable to find Android SDK package 'build-tools/36.1.0'»* | Instala ese paquete con `sdkmanager` (paso 1.2) |
| *«Android build template not installed»* | Proyecto → Instalar plantilla de compilación de Android (o `--install-android-build-template` en la exportación) |
| La app de Android se cierra al abrir | Casi siempre, C# no compiló en la exportación. Revisa el panel *MSBuild* y que el APK contiene `RadioEmblema.dll` (paso 4.3) |
| *«Target platform requires 'S3TC/BPTC' texture compression»* al exportar a Windows | Activa *Rendering → Textures → VRAM Compression → Import S3TC BPTC* (ya activado en `project.godot`) |
| Gradle: *«SDK location not found»* | Ajusta *Android SDK Path* en la configuración del editor |
| El APK se genera pero no trae `RadioPlaybackService` (sin segundo plano ni USB) | El complemento `addons/radioemblema` no se cargó porque faltaba la compilación *Debug* de C#. `exportar.sh` y `exportar.ps1` la hacen desde la 1.1.3; a mano: `dotnet build RadioEmblema.sln -c Debug` antes de exportar. Compruébalo con `aapt2 dump xmltree --file AndroidManifest.xml <apk>` |
| Gradle: *«Could not find …jar»* de una dependencia que sí existe | El portal de complementos de Gradle responde a veces 404. Vuelve a lanzar la exportación; si persiste, borra `~/.gradle/caches/modules-2/metadata-*` (guarda los fallos durante 24 h) o pon Maven Central delante con un guion en `~/.gradle/init.d/` |
| Windows: *«Media Foundation no pudo activar el decodificador del sistema (0x80004002)»* | Corregido en 1.0.7 (el identificador `IID_IMFTransform` estaba mal escrito). Vuelve a exportar desde el proyecto 1.0.7 o posterior |
| Sin sonido en Windows | Comprueba el dispositivo de salida predeterminado; revisa `registro.log`: indica qué dirección falló y si se usó el decodificador de respaldo |
| La app se queda en la pantalla de inicio en Android 13/14 | Corregido en 1.0.3: el permiso de notificaciones se pedía durante el arranque. Si vuelve a pasar, ejecuta `adb logcat -s godot`: indica el último paso del arranque |
| La app de Android no gira al poner el móvil en horizontal | Desde la 1.1.3 gira con el sensor (*Display → Window → Handheld → Orientation* = *Sensor*). Comprueba que el giro automático del sistema está activado |
| Un cambio en `spain_stations.json` no aparece en un equipo que ya tenía la app | Sube el campo `version` del JSON (ver [CATALOGO_EMISORAS.md](CATALOGO_EMISORAS.md)) |
| Pantalla negra o cuelgue en GPU Mali de gama baja | El proyecto usa el renderizador *Compatibilidad* (OpenGL ES 3 / OpenGL 3.3), que funciona en más equipos que Vulkan. No lo cambies a *Mobile* o *Forward+* sin probar en esos móviles |
| `MSB4126: The specified solution configuration "ExportRelease\|Any CPU" is invalid` | El `.sln` debe tener las configuraciones Debug, ExportDebug y ExportRelease (el incluido ya las tiene) |
| La app muestra «RadioEmblema no ha podido arrancar» | Pulsa *Reintentar*; si persiste, *Restablecer ajustes y reintentar* (aparta las preferencias sin borrarlas). Pulsa *Copiar registro de fallos* y pégalo al informar del fallo |

## 8. Resultado verificado

### Versión 1.1.5 (actual)

Exportada en Linux con Godot 4.8 .NET.

- **Linux:** el ejecutable exportado se ha usado de verdad (véase [DEMOSTRADO.md](DEMOSTRADO.md)).
- **Windows:** paquete generado, sin ejecutar.
- **Android:** APK de publicación (79 MB) con `versionName` 1.1.5, `versionCode` 14, sin `debuggable`, firma v2 con el mismo certificado que la 1.1.4, y los mismos permisos y archivos. `RadioEmblema.dll` es la nueva en `arm64-v8a` y `armeabi-v7a`. Generado y revisado por dentro, sin instalar en un móvil.

### Versión 1.1.4

Exportada en Linux con Godot 4.8 .NET y Android SDK 36.

- **APK de publicación** (79 MB): `versionName` 1.1.4, `versionCode` 13, sin `debuggable`, firma v2 con la clave definitiva, `RadioEmblema.dll` para `arm64-v8a` y `armeabi-v7a`, y las clases del plugin completas.
- **Pruebas:** 138/138 xUnit, 234/234 comprobaciones y 8/8 del plugin.
- **Linux:** el ejecutable exportado arranca, sincroniza y reproduce Onda Madrid Deportes. Onda Madrid suena con el mismo código fuera de la app.
- **Windows y Android:** paquetes generados y revisados por dentro, sin ejecutar.

### Versión 1.1.3

Exportada en Linux con Godot 4.8 .NET y Android SDK 36.

| Paquete | Tamaño | Contenido comprobado |
|---------|-------:|----------------------|
| APK de depuración | 95 MB | `versionName` 1.1.3, `versionCode` 12, `screenOrientation` 13 (*fullUser*: gira con el sensor si el usuario no ha bloqueado el giro), `RadioEmblema.dll`, NLayer y SharpJaad para `arm64-v8a` y `armeabi-v7a`, servicio `RadioPlaybackService`, filtro USB, firma de depuración válida |
| ZIP de Windows | 76 MB | `RadioEmblema.exe`, `.pck`, `data_…` con NLayer y SharpJaad, `LEEME.txt` |
| tar.gz de Linux | 69 MB | `RadioEmblema.x86_64`, `.pck`, `data_…` con NLayer y SharpJaad, `LEEME.txt` |

- **Pruebas:** 91/91 xUnit y 234/234 comprobaciones.
- **Linux:** proyecto ejecutado en los dos diseños y con la proporción de un móvil en horizontal, con una emisora local sonando. El ejecutable exportado arranca hasta el primer fotograma.
- **Windows y Android:** paquetes generados y revisados por dentro, sin ejecutar: el entorno de compilación es Linux.
- **Emisoras reales:** Onda Madrid reproducida 30 s desde Linux con la dirección oficial. Falta la confirmación del usuario en Android y en Windows.
- **AAB:** no se ha vuelto a generar desde la 1.0.4 (43 MB, firmado con un almacén de pruebas).
- **`exportar.ps1`:** no se ha podido ejecutar en el entorno de compilación, que es Linux. `exportar.sh` sí.

### Versiones anteriores

- **1.1.2:** 63/63 xUnit y 232/232 comprobaciones. El usuario confirmó Rock FM y Radio Clásica; Onda Madrid recibía datos sin dar audio.
- **1.1.1:** 57/57 xUnit y 232/232 comprobaciones.
- **1.1.0:** 49/49 y 232/232. Linux ejecutado con el diseño estrecho y el ancho.
- **1.0.7:** corrige el error `0x80004002` que apareció en un Windows 11 Home real. 33/33 xUnit.
- **1.0.4:** probada por el usuario en Galaxy A8, Tab A9+ y S25 Ultra.

El detalle de cada versión está en [CAMBIOS.md](CAMBIOS.md).
