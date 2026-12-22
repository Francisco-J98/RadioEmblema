# Historial de versiones

| Versión | Código Android | Cambios |
|---------|----------------|---------|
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

Comprobado por el usuario: 1.0.3 y 1.0.4 en Galaxy A8, Tab A9+ y S25 Ultra.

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

- **Diseño adaptable:** en ventanas apaisadas (escritorio, tableta, móvil en horizontal) la interfaz pasa a dos columnas: a la izquierda «sonando ahora», volumen y botonera; a la derecha la lista o el dial. Antes se mostraba la interfaz de móvil estirada.
- **Control de volumen en la pantalla principal** (antes solo en Ajustes), con silencio rápido, arrastre y rueda del ratón.
- **Atajos de teclado** (ver el manual de usuario) y teclas multimedia.
- **Lista de emisoras:** resaltado al pasar el ratón, barra de desplazamiento arrastrable, rueda suave, varias columnas si hay sitio, indicador animado de la emisora que suena y emisoras sin dirección de Internet atenuadas.
- Indicador de actividad en el botón de reproducir mientras conecta o almacena.
- Los avisos flotan sobre el contenido con un fundido, en lugar de empujar la lista.
- Android: el botón «Atrás» cierra Ajustes o limpia el buscador; márgenes seguros también a izquierda y derecha (muescas en horizontal).
- Escritorio: la ventana inicial se ajusta a pantallas pequeñas; Ajustes se centra con un ancho máximo legible.

### Pruebas

- xUnit pasa de 33 a 49 pruebas: decodificadores gestionados con audio real y pruebas de extremo a extremo contra un servidor de radio local (MP3, AAC, HLS, pausa, cambio rápido, caída del servidor, datos basura).
- Tres de las pruebas nuevas fallan con el código de la 1.0.7 (pausa mientras conecta, servidor sin audio y cambios rápidos), lo que confirma los fallos corregidos.

### No comprobado en esta versión

- El APK y el `.exe` se han generado y la lógica común está probada, pero **no se han ejecutado en un Android ni en un Windows reales** desde el entorno de compilación (Linux).
- HE-AAC (AAC+) con el decodificador gestionado de Linux no se ha probado con emisiones reales. Ogg sigue sin sonar en Windows y Linux.
- La sincronización con Radio-Browser no ha cambiado y no pudo probarse (red restringida en el entorno de compilación).
