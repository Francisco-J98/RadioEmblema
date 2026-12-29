# Historial de versiones

| Versión | Código Android | Cambios |
|---------|----------------|---------|
| 1.1.5 | 14 | **Fallos encontrados con fuzzing, pruebas diferenciales y sanitizadores.** Detalle en el apartado [Versión 1.1.5](#versión-115-28-de-diciembre-de-2026). |
| 1.1.4 | 13 | **Correcciones de seguridad** de la auditoría de la 1.1.3. Detalle en el apartado [Versión 1.1.4](#versión-114-28-de-diciembre-de-2026). En Android hay que desinstalar la versión anterior una última vez, porque cambia la clave de firma. |
| 1.1.3 | 12 | **Los cuatro puntos pendientes de la 1.1.2.** (1) *Móvil en horizontal:* la app gira con el sensor (`window/handheld/orientation=6`) y usa el diseño de dos columnas. (2) *Buscador por lugar:* el campo «emisora, cadena o ciudad» busca también por ciudad, provincia y comunidad autónoma (`Station.PlaceKey`); las coincidencias por nombre siguen saliendo primero. (3) *Frecuencias locales:* el dial pasa de 28 frecuencias (Madrid y Barcelona) a 378 en 18 ciudades, tomadas de [radiomap.eu](https://radiomap.eu/es/). Se corrigen de paso tres frecuencias de Madrid que habían cambiado (COPE 106,3; Radio MARCA 103,5; Melodía FM 106,8) y se retira la de M80, que ya no emite. (4) *Onda Madrid:* trae su dirección oficial en el catálogo (la de Radio-Browser apuntaba a Onda Madrid Deportes) y, si el decodificador del sistema recibe tramas sin devolver sonido, `InternetRadioSource` cambia al decodificador en C# y repite la misma dirección sin esperas. Catálogo 2026.12.23.1. |
| 1.1.2 | 11 | **Emisoras que no cargaban tras la 1.1.1.** (1) *Cambio rápido de servidor:* si una dirección no entrega audio en 12 s (`InternetRadioSource.FirstAudioTimeout`) se pasa a la siguiente de la emisora, y se recuerda la que funcionó para empezar por ella la próxima vez. Antes un servidor que aceptaba la conexión sin enviar nada útil podía retener la emisora cerca de un minuto. (2) *HLS con MP4 fragmentado* (`EXT-X-MAP`, CMAF): nuevo `FragmentedMp4Reader` para AAC y MP3; antes daba «formato fMP4 no soportado» (Onda Madrid). SAMPLE-AES sigue sin soporte. (3) *Catálogo 2026.12.22.2:* las seis emisoras de RNE usan primero el MP3 directo de `dispatcher.rndfnk.com` y dejan el HLS de RTVE de reserva; en el resto, las direcciones MP3/AAC directas van antes que las HLS y la dirección que ya funcionaba en la 1.1.0 vuelve a ser la primera. (4) La sincronización añade las direcciones de Radio-Browser como reserva de las emisoras integradas (máx. 6 por emisora) en lugar de descartarlas. (5) El aviso «Sin conexión…» indica el motivo (p. ej. «El servidor respondió 404.») y el registro anota cada dirección fallida. |
| 1.1.1 | 10 | **Emisoras de RNE:** RTVE retiró el servidor `rtvelivestream.akamaized.net`; Radio Nacional, Radio Clásica, Radio 3, Radio 5, Radio Exterior y Ràdio 4 daban «Sin conexión… Reintentando». Ahora usan `rtvelivestream.rtve.es`. Se añade además una dirección principal actualizada (la anterior queda de reserva) a COPE, Cadena 100, Rock FM, MegaStar FM, Onda Cero, Europa FM, Melodía FM, esRadio, Hit FM, Catalunya Ràdio, Catalunya Música, iCat, Radio Galega y Euskadi Irratia, contrastadas con la lista pública TDTChannels. **Caché de emisoras:** una caché guardada por una versión anterior ya no tapa las direcciones corregidas del catálogo integrado (`SpainStationsRepo.IsCacheOlderThan`); las emisoras añadidas por la sincronización se conservan. Catálogo 2026.12.22. Las direcciones nuevas no se han podido reproducir desde el entorno de compilación (red restringida). |
| 1.1.0 | 9 | Revisión completa de estabilidad, rendimiento e interfaz. Detalle en el apartado [Versión 1.1.0](#versión-110). |
| 1.0.7 | 8 | **Windows:** corregido el identificador de interfaz `IID_IMFTransform` en `MediaFoundationDecoder`. Estaba mal escrito y Windows rechazaba el decodificador MP3/AAC con `0x80004002` (E_NOINTERFACE). También se corrigen los indicadores de `MFTEnumEx`: ahora son `SYNCMFT \| LOCALMFT \| SORTANDFILTER` (antes era el indicador de solo hardware). Android no cambia. |
| 1.0.6 | 7 | Windows: creación directa del decodificador de Microsoft por CLSID, con la enumeración como alternativa, y nombres en español de los HRESULT en los mensajes y el registro. |
| 1.0.5 | 6 | Windows: apartamento COM multihilo propio (hilo dedicado si Godot ya inicializó COM en otro modo) y tres variantes del tipo de entrada. |
| 1.0.4 | 5 | Proyecto listo para Windows y Linux: preset de Linux y scripts `exportar.sh` y `exportar.ps1`. Se corrige un cierre al arrancar en escritorio (`CultureNotFoundException`) con `SpanishFormat`. |
| 1.0.3 | 4 | Android 13/14 (One UI 6.1, Galaxy A13 y Tab A8): la app se quedaba en la pantalla de inicio. El permiso de notificaciones ahora se pide 1,5 s después del primer fotograma. Se añaden el registro de arranque por pasos y la pantalla de fallo. |
| 1.0.2 | 3 | Pantalla de inicio con el icono de la app sobre `#111418` en lugar del logotipo de Godot. Renderizador *Compatibilidad* en todas las plataformas. |
| 1.0.1 | 2 | Compatibilidad con móviles de 32 bits (`armeabi-v7a`) además de 64 bits, con las librerías nativas comprimidas. |
| 1.0.0 | 1 | Primera versión completa: fases 1 a 5. |

Comprobado por el usuario:

- **1.0.3 y 1.0.4:** Galaxy A8, Tab A9+ y S25 Ultra.
- **1.1.2:** funciona; Rock FM y Radio Clásica suenan. Onda Madrid y alguna otra emisora reciben datos pero no dan audio (pendiente, sin causa confirmada).
- **1.1.3:** pendiente de probar en móvil y en Windows.
- **1.1.4:** pendiente de probar en móvil y en Windows.
- **1.1.5:** pendiente de probar en móvil y en Windows.

## Versión 1.1.5 (28 de diciembre de 2026)

### Reproducción

- **HLS en directo, servidor que se reinicia.** Si la numeración de segmentos volvía a empezar, la app se quedaba muda mientras decía «Reproduciendo». Ahora sigue desde la lista nueva.
- **HLS en directo, lista congelada.** Si el servidor deja de publicar audio nuevo durante 15 s (o tres veces la duración de segmento, si es mayor), la app reconecta.
- **MP3 y AAC.** El resultado ya no depende de cómo trocee la red los datos. Las etiquetas ID3 se saltan sea cual sea su tamaño, hasta 4 MiB, y no se confunde audio con una etiqueta.
- **MPEG-TS.** La basura al final de un bloque ya no hace perder el paquete siguiente.
- **Decodificador de Android.** Si el sistema devolvía un trozo de muestra al final de un búfer, `DrainPcm` entraba en un bucle infinito. Se comprueban también los límites del búfer. Encontrado contra un sistema simulado; no consta que haya ocurrido en un móvil.
- **MP4 fragmentado, configuración de audio.** Si el descriptor llevaba a la vez dirección y reloj, los campos se leían en otro orden y la emisora se rechazaba. Lo encontró una prueba añadida a raíz de la mutación.
- **MP4 fragmentado, desplazamientos.** Un desplazamiento falso podía desbordar una suma. La comprobación posterior ya impedía leer fuera, así que no tenía consecuencias visibles.

### Datos y red

- **RDS.** Tabla de caracteres completa: 92 salían en blanco, entre ellos Ü, Ï, ª, º y €.
- **Catálogo y Radio-Browser.** Un elemento nulo o una frecuencia desmesurada se descarta en vez de invalidar todo el archivo.
- **Listas HLS.** Se ignoran una duración infinita y una numeración declarada fuera de sitio.
- **Red de casa.** `PublicNetworkConnector` rechaza también los rangos reservados para documentación, 192.0.0.0/24 y Teredo.

### Pruebas

- 239 pruebas xUnit (antes 138) y las 234 comprobaciones funcionales.
- `tests/Laboratorio`: fuzzing guiado por cobertura de 18 objetivos, AddressSanitizer y UndefinedBehaviorSanitizer, y 19 comparaciones con programas ajenos. Véase [PRUEBAS.md](PRUEBAS.md).

## Versión 1.1.4 (28 de diciembre de 2026)

Corrige los 14 hallazgos de la auditoría de seguridad de la 1.1.3. El número es el del informe.

### Emisoras maliciosas

- **1 y 3. Procesador y memoria.** `FragmentedMp4Reader` lee como mucho 65 536 muestras por segmento y nunca copia más audio del que contiene. Antes, 72 bytes ocupaban el procesador 7 segundos y 7,6 MiB reservaban 1,9 GiB. La parada se comprueba en cada trama, y una emisora nueva no empieza si la anterior sigue viva.
- **4. Claves HLS.** El límite de 16 claves se aplica al añadir cada una.
- **9. Duración HLS.** La duración que declara el servidor se limita a 30 s, así que ya no anula la detección de cortes.
- Las tablas MPEG-TS y las tramas MP3 con datos imposibles se descartan sin reiniciar la conexión.

### Red y catálogo

- **6. Radio-Browser.** Las direcciones de ese catálogo quedan marcadas y la app lo indica en la lista y en la ficha de lo que suena.
- **7. HTTPS.** Una lista segura no puede llevar a audio, segmentos ni claves sin cifrar. Se prueba la siguiente dirección.
- **8. Red de casa.** La app solo conecta con direcciones públicas de Internet.
- **11. Cookies.** Desactivadas.

### Android

- **2 y 5. Firma.** El APK es de publicación, no depurable, y lleva una clave definitiva (SHA-256 del certificado `8C:A6:DF:35:C1:09:D9:4E:0A:36:94:E8:2C:E9:2D:2D:19:0A:77:FE:DE:93:F9:67:E9:F9:56:07:6A:20:46:FC`). Las próximas versiones se instalarán encima si se firman con ella.
- **10. Registro.** Se guarda en el espacio privado de la app. Ajustes y la pantalla de fallo tienen el botón «Copiar registro de fallos». Al arrancar se borran los registros que quedaran en el almacenamiento compartido.
- **12. Entrada de audio USB.** Solo se acepta la del sintonizador, y se comprueba en cada bloque que Android no la ha cambiado por otra.

### Compilación

- **13. Dependencias.** Huellas fijadas para Gradle (`distributionSha256Sum` y `verification-metadata.xml`) y NuGet (`nuget.huellas.lock.json`). La plantilla de Gradle que genera Godot al exportar queda fuera: la descarga y la gestiona Godot.
- **14. Huellas publicadas.** Los scripts de exportación crean `build/SHA256SUMS.txt`. El ejecutable de Windows sigue sin firma digital, porque exige comprar un certificado.

### Pruebas

- 138 pruebas xUnit (47 nuevas en `AuditoriaSeguridadTests`), 234 comprobaciones y 8 pruebas del plugin de Android (3 nuevas).

## Versión 1.1.3 (23 de diciembre de 2026)

### Onda Madrid: qué pasaba

- La emisión oficial es HLS con MP4 fragmentado y AAC-LC de 48 kHz, sin cifrar. Reproducida desde el entorno de compilación (Linux, decodificador en C#) suena sin problemas, tanto con la dirección oficial como con la de Radio-Browser. No era SAMPLE-AES ni un códec raro.
- El aviso «Se reciben datos pero el decodificador no produce audio» sale cuando el decodificador del sistema (MediaCodec en Android, Media Foundation en Windows) acepta las tramas y no devuelve muestras. Ese caso no tenía salida: la app reintentaba con el mismo decodificador.
- Ahora, tras unas 256 tramas válidas sin sonido (≈ 6 s) o al vencer el plazo de 12 s con tramas ya entregadas, la fuente marca ese códec para decodificarlo en C# hasta que se cierre la app, y repite la misma dirección al momento. El registro lo anota: «El decodificador del sistema no produce audio con Aac…».
- La dirección que daba Radio-Browser para «Onda Madrid» es en realidad la de Onda Madrid Deportes. El catálogo integrado trae ahora la oficial y la de Radio-Browser queda de reserva.
- **Sin confirmar:** el fallo no se ha podido reproducir en un Android ni en un Windows reales. La prueba automática simula un decodificador mudo y comprueba que la emisora acaba sonando.

### Frecuencias

- Fuente: tablas por ciudad de [radiomap.eu](https://radiomap.eu/es/), consultadas el 23 de diciembre de 2026. Solo se toman las emisoras locales de cada ciudad, no las que se reciben de lejos.
- 350 frecuencias de FM y 28 de onda media, repartidas en 18 provincias. Una frecuencia por emisora, banda y provincia.
- Las de onda media de RNE en Madrid (585) y Barcelona (738) y de la SER en Madrid (810) vienen del catálogo anterior. La fuente nueva no las lista, así que pueden estar apagadas.
- Las emisoras provinciales de la SER siguen sin frecuencia propia: la de su ciudad está en «Cadena SER».
- Faltan las otras 34 provincias, además de Ceuta y Melilla.

### Exportación

- `exportar.sh` y `exportar.ps1` compilan también la configuración *Debug* antes de exportar. En una copia recién descargada, sin ella, el editor no cargaba el complemento de Android y el APK salía sin el servicio de reproducción ni el puente USB, sin ningún aviso.
- Paquetes generados: APK de depuración (95 MB), ZIP de Windows (76 MB) y tar.gz de Linux (69 MB).

### Pruebas

- 91 pruebas xUnit (28 nuevas: búsqueda por lugar, marcas del dial, coherencia de las frecuencias, dirección de Onda Madrid y decodificador mudo) y 234 comprobaciones.
- 15 capturas nuevas, dos de ellas con la proporción de un móvil en horizontal.

## Documentación revisada (23 de diciembre de 2026)

Sin cambios de código ni de número de versión: los ejecutables de la 1.1.2 siguen siendo válidos.

- 13 capturas nuevas de la 1.1.2 (9 en vertical y 4 de escritorio). Las anteriores eran de la Fase 4.
- Todos los documentos se han contrastado con el código. Se corrigen, entre otros, los datos sobre HLS fMP4, sonido en Linux, tamaño mínimo de ventana, contenido del catálogo, alcance del buscador, desconexión del receptor USB y orientación en Android.

## Versión 1.1.0

### Fallos corregidos

| Fallo | Efecto que tenía | Solución |
|-------|------------------|----------|
| Pausar mientras la emisora aún conectaba no detenía la conexión | La radio empezaba a sonar sola segundos después de pausar | `InternetRadioSource.Pause()` cancela el hilo de red en cualquier estado activo; `Resume()` arranca uno nuevo encadenado al anterior |
| Al cambiar muy deprisa de emisora podían convivir dos hilos de red | Estado «Reproduciendo» de la emisora anterior, o audio mezclado durante un instante | `StopAsync` espera siempre al hilo anterior (máx. 5 s) y los cambios de estado de un hilo cancelado se ignoran |
| Carrera entre el vaciado del búfer y el hilo de audio | Chasquido o audio antiguo al cambiar de emisora (el `RingBuffer` SPSC se limpiaba desde un tercer hilo) | Vaciado protegido con un cerrojo sin bloqueo (`_ringGuard`) que el hilo de audio nunca espera |
| Servidor que responde pero envía datos que no son audio | La app se quedaba en «Almacenando…» para siempre, sin error ni reconexión | Vigilante: 384 KiB recibidos sin una sola muestra PCM fuerzan la reconexión (y el cambio de servidor) |
| El contador de reintentos se reiniciaba aunque la conexión no hubiese llegado a sonar | Reconexiones en bucle sin espera creciente contra servidores caídos | La espera solo vuelve a cero si la conexión llegó a reproducir |
| Excepción inesperada en el hilo de red | El hilo moría en silencio y la emisora quedaba muda | Se registra y se reintenta con la misma política de reconexión |
| Android: `AMediaCodec_getInputBuffer` podía devolver nulo | Cierre de la app (acceso a memoria nula) con algunos códecs de fabricante | Comprobación y descarte de la trama |
| Android: al cambiar de salida de audio (auriculares Bluetooth, altavoz) AAudio reabría una sola vez | Si la reapertura fallaba, silencio hasta reiniciar la app | Hasta 5 reintentos escalonados (50 ms a 3 s) |
| Escritorio: el audio se alimentaba desde `_Process` | Cortes al mover o minimizar la ventana, o con la interfaz ocupada | Hilo propio de alimentación en `GodotAudioOutput` |
| Excepción inesperada al ejecutar una orden del presentador | Tarea no observada: la interfaz se quedaba en «Conectando…» | `RadioController` la registra y muestra un aviso de error |
| Caché de claves HLS sin límite | Crecimiento de memoria en emisiones HLS cifradas con rotación de claves | Máximo de 16 claves |

### Rendimiento

- Los vúmetros ya no provocan el repintado de toda la interfaz: `RadioController.MeterVersion` avisa solo a los medidores. Antes, cada nivel de audio (unas 20 veces por segundo) reconstruía textos de toda la pantalla, también en la estética moderna, que ni siquiera muestra vúmetros.
- La lista de emisoras solo se redibuja cuando cambia algo visible, y el catálogo filtrado se reutiliza entre refrescos.
- El indicador «conectando» solo consume fotogramas mientras gira.

### Linux y decodificadores de respaldo

- **Linux ya reproduce radio por Internet** (MP3, MP2, AAC-LC y HLS) con decodificadores gestionados: NLayer 3.1.1 → `ManagedMp3Decoder` y SharpJaad.AAC → `ManagedAacDecoder` (`src/Audio/Streaming/ManagedAudioDecoders.cs`). Ambos son de licencia MIT.
- En Windows y Android se siguen usando los decodificadores del sistema; si no pueden crearse (Windows N sin *Media Feature Pack*, códec de fabricante ausente) se usa el gestionado en lugar de dar error.

### Interfaz

- **Diseño adaptable:** en ventanas apaisadas la interfaz pasa a dos columnas: a la izquierda «sonando ahora», volumen y botonera; a la derecha la lista o el dial. Antes se mostraba la interfaz de móvil estirada.
- **Control de volumen en la pantalla principal** (antes solo en Ajustes), con silencio rápido, arrastre y rueda del ratón.
- **Atajos de teclado** (ver el manual de usuario) y teclas multimedia.
- **Lista de emisoras:** resaltado al pasar el ratón, barra de desplazamiento arrastrable, rueda suave, varias columnas si hay sitio, indicador animado de la emisora que suena y emisoras sin dirección de Internet atenuadas.
- Indicador de actividad en el botón de reproducir mientras conecta o almacena.
- Los avisos flotan sobre el contenido con un fundido, en lugar de empujar la lista.
- Android: el botón «Atrás» cierra Ajustes o limpia el buscador; márgenes seguros también a izquierda y derecha (muescas en horizontal). *Nota: hasta la 1.1.2 la app estaba fijada en vertical en Android; desde la 1.1.3 gira con el sensor.*
- Escritorio: la ventana inicial se ajusta a pantallas pequeñas; Ajustes se centra con un ancho máximo legible.

### Pruebas

- xUnit pasa de 33 a 49 pruebas: decodificadores gestionados con audio real y pruebas de extremo a extremo contra un servidor de radio local (MP3, AAC, HLS, pausa, cambio rápido, caída del servidor, datos basura).
- Tres de las pruebas nuevas fallan con el código de la 1.0.7 (pausa mientras conecta, servidor sin audio y cambios rápidos), lo que confirma los fallos corregidos.

### No comprobado en la 1.1.0

- El APK y el `.exe` se han generado y la lógica común está probada, pero **no se han ejecutado en un Android ni en un Windows reales** desde el entorno de compilación (Linux).
- HE-AAC (AAC+) con el decodificador gestionado de Linux no se ha probado con emisiones reales. Ogg sigue sin sonar en Windows y Linux.
- La sincronización con Radio-Browser no ha cambiado y no pudo probarse (red restringida en el entorno de compilación).
