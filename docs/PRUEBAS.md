# Pruebas de RadioEmblema

Hay dos baterías de pruebas y un laboratorio, y los tres compilan las fuentes de `src/` sin el símbolo `GODOT`, así que validan toda la lógica que no depende del motor. La interfaz de Godot se prueba aparte, ejecutando la app (ver «Pruebas de interfaz»).

| Carpeta | Tipo | Qué cubre | Ejecución |
|---------|------|-----------|-----------|
| `tests/RadioEmblema.Tests/` | xUnit (239 pruebas) | Zero-GC, concurrencia y estrés, fuzzing, registro y fallos críticos, límites HTTP, decodificadores, catálogo y caché, búsqueda por lugar y frecuencias, streaming de extremo a extremo, fallos de la auditoría de seguridad, corpus del fuzzing, referencias de ffmpeg y señales de radio sintéticas | `dotnet test -c Release` |
| `tests/Verificacion/` | Consola (234 comprobaciones) | Verificación funcional de las fases 1 a 4: frecuencias, geografía, catálogo, DSP FM/AM/RDS sobre señales sintéticas, streaming, protocolo USB, controladores RTL-SDR/Si470x simulados, presentador y temas | `dotnet run -c Release` |
| `tests/Laboratorio/` | Herramientas | Fuzzing guiado por cobertura, sanitizadores y pruebas diferenciales | `fuzzing.sh`, `sanitizadores.sh`, `diferencial.py` |
| `tests/Nucleo/` | Biblioteca | Las fuentes de `src/` compiladas aparte, para poder instrumentarlas y mutarlas | La usan las demás |

Todas necesitan el .NET SDK 10 y se ejecutan desde su carpeta. `tests/` lleva un `.gdignore`, así que Godot no la importa, y el `.csproj` principal la excluye de la compilación del juego.

## 1. Pruebas xUnit

```bash
cd tests/RadioEmblema.Tests
dotnet test -c Release                                  # todas (≈ 2 min)
dotnet test -c Release --filter "Categoria!=Estres"     # solo las rápidas
dotnet test -c Release --filter "Categoria=Estres"      # estrés y streaming
```

### Memoria (Zero-GC): `ZeroGcTests`

Miden `GC.GetAllocatedBytesForCurrentThread()` tras calentar el código, para que la compilación JIT y la inicialización estática no cuenten. **Deben asignar 0 bytes**:

| Camino caliente | Iteraciones |
|-----------------|-------------|
| `RingBuffer<float>` escritura + lectura | 10 000 |
| `StreamingResampler` 44,1 → 48 kHz | 5 000 |
| `AudioEngine.Render` (remuestreo, volumen, saturación, vúmetro) | 20 000 |
| `FmDemodulator` WFM con RDS | 200 bloques de 20 ms |
| `AmDemodulator` | 200 bloques de 20 ms |
| `EventBus.Post` + `DispatchPending` | 10 000 |
| `Frequency.TryFormat` | 20 000 |

### Concurrencia y estrés: `ConcurrencyStressTests`, `RadioControllerStressTests` (`Categoria=Estres`)

- **Búfer circular SPSC:** 10 millones de enteros entre dos hilos, con bloques de tamaños primos. Se comprueba que no se pierde ni se desordena ninguno.
- **EventBus:** 8 productores publican 400 000 eventos mientras el hilo principal despacha. Se comprueba que entregados + descartados = publicados (la cola es acotada y descarta los más antiguos).
- **Motor de audio:** prueba de resistencia de 8 s.
  - Hilo de audio: renderiza sin parar (más de 10 000 bloques).
  - Otro hilo: cambia de fuente más de 500 veces entre 12 fuentes de 8 a 96 kHz, mono y estéreo, o sin fuente, y varía volumen, silencio y atenuación.
  - Se exige que no haya excepciones, que todas las muestras sean finitas y estén en [-1, 1], y **0 bytes asignados en el hilo de audio**.
- **Presentador:** 10 000 órdenes aleatorias del usuario (las 16 acciones de la botonera y la lista), con órdenes multimedia que llegan desde otro hilo, como las del servicio de Android. Tras cada orden, la frecuencia debe estar dentro de la banda y el volumen en [0, 1]. Al final, el cierre debe terminar en menos de 10 s y las preferencias deben guardarse y recargarse válidas.

### Entrada hostil: `FuzzTests`

- **Canal de control:** 200 000 tramas aleatorias o mutadas. Solo se admite `FormatException`.
- **Preferencias:** 3000 archivos aleatorios, mutados o con JSON hostil. Se exige que no haya excepciones y que los valores resultantes sean válidos. También un JSON con valores extremos y un archivo de 64 MiB, que se rechaza sin leerlo entero.

### Robustez: `RobustezTests`

- Rotación del registro: el uso de disco queda acotado y hay escritura concurrente desde 8 hilos sin perder líneas.
- Saneado de credenciales en las URL.
- Marca de fallo crítico, que se entrega una sola vez.
- Las tareas no observadas no tumban el proceso.
- Apartar las preferencias funciona.
- Límites HTTP, con `Content-Length` declarado y sin declarar.
- `AudioSpecificConfig` de AAC para Media Foundation, y el rechazo de frecuencias no estándar.
- Selección del decodificador según la plataforma (Media Foundation fuera de Windows lanza `FormatoNoSoportado`; Linux usa los gestionados).
- Formato español (coma decimal y fechas) sin datos de cultura del sistema, y comprobación de que ningún archivo pide una cultura concreta: con `InvariantGlobalization` eso tumbaba el arranque de las versiones exportadas (corregido en 1.0.4).

### Decodificadores gestionados: `DecodificadoresTests`

- MP3 (44,1 kHz estéreo y 22,05 kHz mono), MP2 y AAC-LC reales (tonos de 440 Hz y 880 Hz en `tests/RadioEmblema.Tests/Media/`): se comprueban frecuencia de muestreo, canales, duración y amplitud.
- Entrada corrupta: se descarta sin excepción y, si persiste, se lanza `FormatoNoSoportado`.

### Catálogo y caché: `CatalogoCacheTests`

- La versión de la caché se compara por el catálogo del que procede.
- Una caché antigua no tapa las direcciones corregidas y conserva las emisoras sincronizadas.
- El catálogo integrado no usa el servidor retirado de RTVE.
- La sincronización añade direcciones de reserva sin duplicar la emisora.
- MP4 fragmentado con datos corruptos: sin excepciones inesperadas.

### Búsqueda por lugar y frecuencias: `BusquedaGeograficaTests`

Añadidas en la 1.1.3 sobre el catálogo integrado:

- Buscar una ciudad, provincia o comunidad encuentra las emisoras de ese lugar («sevilla» → Canal Sur Radio; «vigo» → COPE, por su frecuencia allí), sin traer las de otra comunidad.
- Las coincidencias por nombre salen antes que las de lugar, y no hay resultados repetidos.
- `Station.PlaceKey` no altera `Station.SearchKey`, que es la clave con la que se fusionan los catálogos.
- La búsqueda por lugar no asigna memoria.
- El dial tiene al menos 10 marcas de FM, ordenadas, en diez de las provincias cubiertas.
- Todas las frecuencias están dentro de su banda y no se repiten dentro de una emisora y provincia.
- Onda Madrid trae su dirección oficial.

### Streaming de extremo a extremo: `StreamingIntegracionTests` (`Categoria=Estres`)

Un servidor HTTP local hace de emisora y `InternetRadioSource` se conecta a él de verdad:

- MP3, AAC y HLS (lista + segmentos MPEG-TS, y lista + segmentos MP4 fragmentados) suenan con el tono esperado.
- Primera dirección inservible (404, servidor mudo o datos basura): suena por la de reserva y la siguiente vez empieza por la que funcionó.
- Pausa y reanudación; pausa mientras aún conecta (no debe sonar después).
- Cambios rápidos de emisora: suena la última y no queda ningún hilo anterior vivo.
- Caída del servidor a mitad de emisión: reconexión automática.
- Servidor que envía datos que no son audio: reconexión, no espera infinita.

Las pruebas de pausa al conectar, servidor sin audio y cambios rápidos fallan con el código de la 1.0.7.
- **Decodificador del sistema mudo (1.1.3):** con un decodificador que acepta las tramas y nunca devuelve audio, la emisora (MP3 y AAC) acaba sonando con el decodificador en C#, sin aviso de error y sin crear un segundo decodificador del sistema.

### Auditoría de seguridad: `AuditoriaSeguridadTests`

47 pruebas con los datos hostiles que sirvieron para encontrar los fallos de la 1.1.3: segmentos MP4 con millones de muestras o datos repetidos, rotación de claves HLS, duraciones falsas, listas HTTPS que llevan a HTTP, direcciones de la red local, cookies, origen de las direcciones de Radio-Browser, tablas MPEG-TS dañadas y un decodificador que no responde al parar.

El plugin de Android tiene sus propias pruebas (`./gradlew :plugin:testReleaseUnitTest`): 5 del protocolo y 3 de la elección de la entrada de audio USB.

### Añadidas en la 1.1.5

- `CorpusTests`: repite las entradas que encontró el fuzzer (`tests/Laboratorio/corpus/*.zip`) con las mismas propiedades.
- `RegresionFuzzingTests`: 10 pruebas de los fallos corregidos. Todas fallan con el código de la 1.1.4.
- `ReferenciasTests`: archivos creados con ffmpeg y los resultados que da ffmpeg.
- `RadioSinteticaTests`: FM, AM y RDS desde la señal de radio hasta el texto y el sonido.
- `EstructuraFormatosTests`: casos límite de Ogg, MPEG-TS, MP4 y ADTS construidos byte a byte, donde la mutación mostró que faltaban pruebas.
- `ModelosTests`: frecuencias, contraste, direcciones, texto y búferes contra un modelo sencillo.
- `StreamingIntegracionTests.HlsEnDirecto_*`: servidor que reinicia la numeración y lista que deja de avanzar.

## 2. Verificación funcional

```bash
cd tests/Verificacion
dotnet run -c Release      # termina con «TODAS LAS COMPROBACIONES SUPERADAS» (≈ 10 s tras compilar)
```

Las 234 comprobaciones se reparten así:

- Fase 1: 63, incluidas la búsqueda por ciudad y las marcas del dial de Sevilla (1.1.3).
- Fase 2: 51, incluidos un servidor HTTP local que corta la conexión (reconexión automática) y el análisis de listas HLS con AES-128.
- Fase 3: 52, con un servidor Kotlin simulado y receptores USB simulados.
- Fase 4: 68.

## 3. Pruebas de interfaz

La interfaz se verificó ejecutando la app real en Godot 4.8 (Linux con Xvfb, OpenGL 3):

- **Versión 1.1.3:** recorrido automático por las dos estéticas, los 4 temas, el buscador por ciudad, las favoritas, la banda AM y Ajustes, en vertical (720 × 1600), en escritorio (1500 × 1000) y con la proporción de un móvil en horizontal (1600 × 740, provincia Sevilla), con una emisora local sonando. Sin errores de ejecución. De ahí salen las 15 imágenes de `docs/capturas/`.
- **Versión 1.1.4:** el ejecutable de Linux exportado se abrió, sincronizó el catálogo, reprodujo Onda Madrid Deportes (dirección de Radio-Browser, marcada como tal) y mostró el panel de Ajustes. Las capturas de `docs/capturas/` siguen siendo de la 1.1.3.
- **Pulsaciones reales (Fase 4):** estrella de favoritas, filas de la lista, botón de favorita de la botonera, cambio de estética y temas, tema personalizado y aviso de USB en escritorio.
- **Pantalla de fallo de arranque (Fase 5):** se forzó con una excepción simulada en la inicialización. Se registró en `registro.log` con la marca `ultimo_fallo.txt` y se mostró la pantalla «RadioEmblema no ha podido arrancar» con *Reintentar* y *Restablecer ajustes y reintentar*.

Para repetirlas, abre el proyecto en el editor y ejecuta (F5). En el móvil, sigue la lista de comprobación de `docs/GUIA_EXPORTACION.md` §4.4.

## 4. Laboratorio

### Fuzzing guiado por cobertura

```bash
dotnet tool install -g SharpFuzz.CommandLine
tests/Laboratorio/fuzzing.sh 60              # 60 s por objetivo, los 15
tests/Laboratorio/fuzzing.sh 300 hls ts      # solo esos dos
```

SharpFuzz instrumenta `src/`, NLayer y SharpJaad, y libFuzzer busca entradas que lleguen a ramas nuevas. Cada objetivo comprueba propiedades, no solo que no haya excepciones: por ejemplo, que el resultado no dependa de cómo se trocean los datos.

### Sanitizadores

```bash
tests/Laboratorio/sanitizadores.sh 20        # ≈ 2 min con 4 núcleos
```

AddressSanitizer y UndefinedBehaviorSanitizer solo vigilan código compilado por clang, no C#. El C# normal ya comprueba los límites de sus vectores, así que se aplican donde la app usa memoria nativa. El script hace cuatro cosas:

1. **Sistema simulado con ASan y UBSan.** `nativo/falso_nativo.c` hace de `usbdevfs`, `AMediaCodec` y AAudio. Comprueba la memoria que le da C# y decide sus respuestas con los datos del fuzzer.
2. **Páginas de guarda.** Los accesos que hace el propio C# no los ve ASan. `nativo/guarda.c` pone una página prohibida al final de cada bloque y lo bloquea al liberarlo.
3. **Aritmética comprobada.** Los otros 15 objetivos se compilan con `CheckForOverflowUnderflow`, el equivalente de UBSan para los enteros de C#.
4. **Controles positivos.** Comete 8 errores a propósito y se detiene si alguno no se detecta.

El simulador imita la documentación de Android, no sustituye a un móvil. `MediaFoundationDecoder` (Windows) queda fuera.

### Pruebas diferenciales

```bash
dotnet build tests/Laboratorio -c Release
python3 tests/Laboratorio/diferencial.py [semilla] [filtro]
```

Pasa los mismos datos por la app y por ffmpeg, scipy, `m3u8`, redsea y otras referencias. Necesita ffmpeg y Python con numpy, scipy y m3u8.

### Mutación

```bash
dotnet tool install -g dotnet-stryker
cd tests/RadioEmblema.Tests && dotnet stryker      # más de una hora con 4 núcleos
```

Stryker.NET cambia el código de uno en uno y comprueba que alguna prueba falle. `stryker-config.json` lo limita a los lectores de datos, el DSP y las utilidades.

## 5. Resultados de la versión 1.1.5

Del 28 de diciembre de 2026. Lo demostrado con la app en marcha está en [DEMOSTRADO.md](DEMOSTRADO.md).

| Batería | Resultado |
|---------|-----------|
| xUnit | **239/239 superadas** |
| Verificación funcional | **234/234 superadas** |
| Diferenciales | **0 diferencias** en 6068 casos |
| Fuzzing | **0 fallos** en la última ronda de los 15 objetivos |
| Sanitizadores | **0 fallos** en 21 pasadas; 8 de 8 controles detectados |
| Mutación | **28 %** de cambios detectados con las pruebas de la 1.1.4; **84 % (± 3)** estimado con las nuevas. Cómo se midió: [DEMOSTRADO.md](DEMOSTRADO.md) |
| Plugin de Android (JUnit) | No se ha repetido: su código no cambia desde la 1.1.4 |

### Qué no cubren las pruebas

- **Emisoras reales.** El streaming se prueba contra un servidor local. De las reales solo se ha reproducido Onda Madrid desde el entorno de compilación (30 s, Linux, con la dirección oficial y con la de Radio-Browser). El usuario confirmó Rock FM y Radio Clásica en la 1.1.2.
- **Giro en Android.** Solo se ha comprobado la proporción de un móvil en horizontal en Linux y el valor `screenOrientation` del APK, no el giro en un dispositivo.
- **Decodificador de Windows.** `MediaFoundationDecoder` no se ejecuta en las pruebas, porque el entorno es Linux. Sí están probadas la construcción del `AudioSpecificConfig`, la selección de plataforma y el rechazo de Ogg.
- **MediaCodec y AAudio.** Solo existen en Android. Se prueban contra un sistema simulado. El cambio al decodificador en C# cuando MediaCodec o Media Foundation no dan sonido se prueba con un decodificador mudo simulado.
- **Receptores USB físicos.** RTL-SDR y Si470x se prueban simulados.
- **HE-AAC (AAC+)** con el decodificador en C# de Linux y emisiones reales.
- **Descarga real de Radio-Browser.** La conversión y la fusión sí están probadas.
