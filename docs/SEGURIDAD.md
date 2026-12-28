# Seguridad y manejo de fallos críticos

Corresponde a RadioEmblema 1.1.4: qué protege cada capa, qué riesgos quedan y por qué se aceptan.

## 1. Superficie de ataque

| Entrada | Origen | Confianza |
|---------|--------|-----------|
| Flujos de audio, listas `.m3u/.pls/.m3u8`, segmentos y claves HLS | Servidores de las emisoras (Internet) | **Ninguna** |
| Catálogo remoto | API pública Radio-Browser | **Ninguna** |
| Canal de control C# ↔ Kotlin | Socket Unix abstracto del propio dispositivo | Autenticado |
| Receptores USB | Hardware conectado por el usuario | Baja (puede ser defectuoso) |
| Preferencias (`preferencias.json`) | Almacenamiento privado de la app | Baja (puede estar dañado) |

## 2. Red

- **Solo `http` y `https`.** Toda URL de emisora (catálogo embebido, Radio-Browser, listas y redirecciones) pasa por `Guard`/`StationCatalogParser`/`StationSyncService`, que descartan cualquier otro esquema (`file:`, `content:`, `javascript:`, `ftp:`…).
- **Sin degradación a texto plano.** .NET no sigue redirecciones de HTTPS a HTTP, y `StreamUriPolicy` aplica la misma regla a las direcciones escritas en listas `.m3u`/`.pls` y HLS (variantes, cabeceras, segmentos y claves). Hay como máximo 6 redirecciones HTTP y 3 listas anidadas.
- **Solo Internet.** `PublicNetworkConnector` resuelve cada nombre y descarta las direcciones de red local, del propio equipo y reservadas. Una emisora no puede usar la app para llegar al router u otros aparatos. Si el sistema tiene un proxy configurado, el destino lo resuelve el proxy.
- **Sin cookies.** Ninguna emisora puede reconocer al oyente entre conexiones.
- **Origen de las direcciones.** Radio-Browser lo edita la comunidad y la coincidencia con las emisoras integradas es por nombre. Sus direcciones se marcan (`StreamEndpoint.IsCommunity`) y la interfaz lo indica. No se comprueba que la dirección sea la oficial.
- **Límites de tamaño** (`Core/Utilities/HttpLimits.cs`). Sin ellos, un servidor hostil podría enviar una «lista de reproducción» de varios GB y agotar la memoria:

  | Recurso | Máximo |
  |---------|--------|
  | Listas `.m3u`/`.pls`/`.m3u8` | 1 MiB |
  | Segmentos HLS | 16 MiB |
  | Claves AES-128 | 64 B (y deben medir exactamente 16) |
  | Catálogo de Radio-Browser | 64 MiB, leído en streaming con `LengthLimitedStream` |
  | Cabeceras HTTP | 64 KiB |

  Si se supera un límite se lanza `InvalidDataException` y la fuente pasa al siguiente servidor de la emisora.
- **Tiempos de espera.** Conexión 10 s, 12 s para recibir el primer audio de cada dirección, 15 s sin datos se considera corte (en HLS, 15 s más la duración del segmento, limitada a 30 s), 60 s para el catálogo y 5 s por resolución DNS inversa.
- **Servidores de Radio-Browser.** Solo se aceptan nombres que terminen en `.api.radio-browser.info`, siempre por HTTPS con validación de certificado del sistema.
- **Tráfico HTTP sin cifrar.** Muchas emisoras españolas solo emiten por `http://`. La política de red de Android (`cleartextTrafficPermitted`) solo afecta a las pilas Java/Kotlin, no a los sockets de .NET, así que esas emisoras funcionan. El riesgo es que alguien en la misma red pueda ver qué emisora se escucha o sustituir el audio. Se acepta porque la app no envía credenciales ni datos personales por esas conexiones. `Station.IsSecure` indica qué flujos van cifrados.
- **Privacidad.** No hay analítica, publicidad ni cuentas. Las únicas peticiones salientes son a los servidores de las emisoras y a Radio-Browser, con un *User-Agent* genérico (`RadioEmblema/1.0`).

## 3. Contenido hostil en el audio

- Los separadores de tramas (MP3, ADTS, Ogg, MPEG-TS) validan cabeceras y longitudes, y se resincronizan descartando bytes. Las pruebas incluyen datos aleatorios.
- `FragmentedMp4Reader` comprueba el tamaño de cada caja MP4 antes de leerla. Por segmento lee como mucho 65 536 muestras y no copia más audio del que contiene, de modo que ni el tiempo ni la memoria dependen de lo que declare el servidor. La prueba `Mp4Fragmentado_DatosCorruptos_NoLanzanExcepcionesInesperadas` le pasa segmentos dañados.
- Si se reciben 384 KiB sin obtener audio, la conexión se reinicia: un servidor no puede retener la app enviando datos inútiles.
- La caché de claves HLS se limita a 16, también durante la reproducción.
- Los metadatos ICY se limitan a 4080 bytes por bloque y se tratan como texto plano (nunca se interpretan como BBCode ni como HTML).
- **Decodificadores del sistema**: MediaCodec en Android y Media Foundation en Windows. Se ejecutan en el proceso de sistema o en bibliotecas mantenidas por el fabricante. En Windows, una trama que el decodificador rechaza se descarta sin detener la emisión.
- **Decodificadores en C#** (NLayer 3.1.1 y SharpJaad.AAC 0.2.1): son el camino principal en Linux y el respaldo en Windows y Android. Al ser código gestionado, una trama corrupta provoca una excepción controlada, no una escritura fuera de memoria. Tras demasiadas tramas seguidas ilegibles se informa de `FormatoNoSoportado`. Son dependencias de NuGet: conviene revisar sus actualizaciones.

## 4. Canal de control Android

Ver `docs/ANDROID.md` §2.1. En resumen:

- Socket Unix abstracto con nombre aleatorio.
- Testigo de 128 bits comparado en tiempo constante.
- `SO_PEERCRED`: solo se acepta el mismo UID.
- Un único cliente a la vez: una conexión nueva sustituye a la anterior.
- Tramas de 16 KiB como máximo y cadenas UTF-8 estrictas.

**Prueba de entrada hostil** (`FuzzTests.CanalDeControl_TramasAleatorias_SoloFormatException`):

- 200 000 tramas aleatorias o mutadas de todos los tipos.
- El manejador solo puede lanzar `FormatException`, que el canal ignora sin cortarse.
- Cualquier otra excepción tumbaría el hilo lector, y la prueba lo detectaría. No apareció ninguna.

## 5. Android: permisos y componentes

| Permiso | Motivo |
|---------|--------|
| `INTERNET`, `ACCESS_NETWORK_STATE`, `ACCESS_WIFI_STATE` | Radio por Internet y reconexión al cambiar de red |
| `WAKE_LOCK` | Mantener la CPU y el Wi-Fi activos con la pantalla apagada |
| `FOREGROUND_SERVICE`, `FOREGROUND_SERVICE_MEDIA_PLAYBACK` | Reproducción en segundo plano |
| `FOREGROUND_SERVICE_MICROPHONE`, `RECORD_AUDIO` | Captura del audio PCM que entregan los sintonizadores USB (clase *USB Audio*). Nunca se usa el micrófono del móvil: solo se acepta la entrada del sintonizador y cada bloque comprueba que Android no la ha cambiado |
| `POST_NOTIFICATIONS` | Controles en la notificación (Android 13+) |
| `MODIFY_AUDIO_SETTINGS` | Foco de audio y atenuación |
| `android.hardware.usb.host` (opcional) | USB OTG; la app se instala también en móviles sin OTG |

- El servicio de reproducción lleva `android:exported="false"`. De la app solo se exporta el lanzador (con el filtro `USB_DEVICE_ATTACHED`). Las bibliotecas AndroidX añaden dos componentes exportados que exigen permisos reservados al sistema: `BluetoothValidationActivity` (Media3) y `ProfileInstallReceiver`.
- **Copia de seguridad desactivada** (`user_data_backup/allow=false`): las preferencias no salen del dispositivo.
- Los descriptores de USB pertenecen a Android: Kotlin los abre y los cierra, y C# nunca los cierra. El puente solo pide cerrar el dispositivo después de liberar el controlador, así que no puede quedar un descriptor reutilizado. La desconexión en caliente provoca `DispositivoDesconectado` y nunca un cierre de la app.

## 6. Secretos y firma

- El repositorio no contiene claves, contraseñas ni testigos.
- `.gitignore` excluye `*.keystore`, `*.jks`, `*.apk`, `*.aab` y `export_credentials.cfg`.
- `export_presets.cfg` no guarda las contraseñas de la clave de publicación. Se pasan con `GODOT_ANDROID_KEYSTORE_RELEASE_*` (ver la guía de exportación §2.2).
- El APK se firma siempre con la misma clave de publicación (certificado SHA-256 `8C:A6:DF:35:…:20:46:FC`), que se guarda fuera del proyecto.
- Las descargas de la compilación llevan huella: Gradle (`distributionSha256Sum`, `verification-metadata.xml`) y NuGet (`nuget.huellas.lock.json`). La plantilla de Gradle de Godot queda fuera.
- Se recomienda *Play App Signing* para que la pérdida de la clave de subida no impida actualizar.

## 7. Almacenamiento

- Preferencias:
  - Escritura atómica: temporal, `fsync`, renombrado y copia `.bak`.
  - Tamaño máximo de 256 KiB; se rechaza sin leerlo si es mayor.
  - Todos los campos se sanean al cargar (enumeraciones, rangos, frecuencias, máximo de 200 favoritas).
  - Las pruebas de entrada hostil (`FuzzTests.Preferencias_*`) cargan 3000 archivos aleatorios, mutados o con valores extremos, sin excepciones y siempre con valores válidos.
- Caché del catálogo: se valida con el mismo analizador que el catálogo embebido. Si está dañada, se usa el embebido. Si procede de un catálogo más antiguo que el de la app, mandan las direcciones del embebido.
- El registro (`registros/registro.log`) elimina el usuario y la contraseña de cualquier URL (`AppLog.Sanitize`) y no contiene datos personales.

## 8. Fallos críticos

| Mecanismo | Comportamiento |
|-----------|----------------|
| `AppLog` (`Core/Utilities`) | Registro en `user://registros/registro.log`, privado en Android; se comparte con el botón «Copiar registro de fallos». Rota a `registro.1.log` y `registro.2.log` al superar 512 KiB, así que ocupa como mucho unos 1,5 MiB. Es seguro para varios hilos. Si el disco falla, sigue solo en memoria sin cerrar la app |
| `CrashGuard` (`Core/Utilities`) | Las excepciones de tareas sin observar se registran y **no** tumban el proceso. Las excepciones no controladas de cualquier hilo se registran y dejan `ultimo_fallo.txt`; en el siguiente arranque se avisa al usuario |
| Arranque seguro (`MainScreen`) | Si la inicialización falla, se liberan los servicios creados y aparece «RadioEmblema no ha podido arrancar», con el motivo, la ruta del registro y tres botones: *Reintentar*, *Restablecer ajustes y reintentar* (aparta las preferencias con la marca `.apartado-<fecha>` sin borrarlas) y *Copiar registro de fallos* |
| Bucle por fotograma | Una excepción en `_Process` se registra y avisa como mucho una vez por minuto, sin detener la radio |
| Manejadores de eventos | Las excepciones de un suscriptor del `EventBus` se registran y no impiden entregar el evento al resto |
| Streaming | Cada error de red se reintenta con espera exponencial indefinida, probando cada servidor de la emisora. Los formatos no soportados se notifican una sola vez |
| USB | Desconexión en caliente o fallo de transferencia: la fuente pasa a `Error`, se libera el descriptor y se avisa al usuario |
| Cierre | Se guardan las preferencias. El cierre de la radio se espera como máximo 3 s y, si se supera, se registra y se continúa |

## 9. Riesgos aceptados

1. Las emisoras que solo emiten por HTTP sin cifrar pueden ser observadas o sustituidas en redes hostiles (ver §2).
2. El APK no está ofuscado. No contiene secretos, así que ofuscarlo no aportaría seguridad real. La plantilla de Godot declara `profileable` para `adb`: con la depuración USB autorizada se puede medir su rendimiento, pero no leer sus datos.
3. En Windows, el ejecutable no está firmado. Se documenta cómo firmarlo para distribuirlo.
4. Un servidor puede enviar audio indefinidamente. Es lo esperado en una radio: el consumo está acotado por el búfer circular de unos 11 s y la descarga se frena si el búfer está lleno.
