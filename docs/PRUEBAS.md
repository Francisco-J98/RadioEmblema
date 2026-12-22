# Pruebas de RadioEmblema

Hay dos baterías de pruebas, y las dos compilan las fuentes de `src/` sin el símbolo `GODOT`, así que validan toda la lógica que no depende del motor. La interfaz de Godot se prueba aparte, ejecutando la app (ver «Pruebas de interfaz»).

| Carpeta | Tipo | Qué cubre | Ejecución |
|---------|------|-----------|-----------|
| `tests/RadioEmblema.Tests/` | xUnit (63 pruebas) | Zero-GC, concurrencia y estrés, fuzzing, registro y fallos críticos, límites HTTP, decodificador por plataforma | `dotnet test -c Release` |
| `tests/Verificacion/` | Consola (232 comprobaciones) | Verificación funcional de las fases 1 a 4: frecuencias, geografía, catálogo, DSP FM/AM/RDS sobre señales sintéticas, streaming, protocolo USB, controladores RTL-SDR/Si470x simulados, presentador y temas | `dotnet run -c Release` |

Las dos necesitan el .NET SDK 10 y se ejecutan desde su carpeta. `tests/` lleva un `.gdignore`, así que Godot no la importa, y el `.csproj` principal la excluye de la compilación del juego.

## 1. Pruebas xUnit

```bash
cd tests/RadioEmblema.Tests
dotnet test -c Release                                  # todas (≈ 15 s)
dotnet test -c Release --filter "Categoria!=Estres"     # solo las rápidas (24 pruebas, ≈ 2 s)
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

### Streaming de extremo a extremo: `StreamingIntegracionTests` (`Categoria=Estres`)

Un servidor HTTP local hace de emisora y `InternetRadioSource` se conecta a él de verdad:

- MP3, AAC y HLS (lista + segmentos MPEG-TS, y lista + segmentos MP4 fragmentados) suenan con el tono esperado.
- Primera dirección inservible (404, servidor mudo o datos basura): suena por la de reserva y la siguiente vez empieza por la que funcionó.
- Pausa y reanudación; pausa mientras aún conecta (no debe sonar después).
- Cambios rápidos de emisora: suena la última y no queda ningún hilo anterior vivo.
- Caída del servidor a mitad de emisión: reconexión automática.
- Servidor que envía datos que no son audio: reconexión, no espera infinita.

Las pruebas de pausa al conectar, servidor sin audio y cambios rápidos fallan con el código de la 1.0.7.

## 2. Verificación funcional

```bash
cd tests/Verificacion
dotnet run -c Release      # termina con «TODAS LAS COMPROBACIONES SUPERADAS» (≈ 10 s tras compilar)
```

Las 232 comprobaciones se reparten así:

- Fase 1: 61.
- Fase 2: 51, incluidos un servidor HTTP local que corta la conexión (reconexión automática) y el análisis de listas HLS con AES-128.
- Fase 3: 52, con un servidor Kotlin simulado y receptores USB simulados.
- Fase 4: 68.

## 3. Pruebas de interfaz

La interfaz se verificó ejecutando la app real en Godot 4.8 (Linux con Xvfb, OpenGL 3):

- **Pulsaciones reales:** estrella de favoritas, filas de la lista, botón de favorita de la botonera, cambio de estética y temas, tema personalizado y aviso de USB en escritorio.
- **Capturas:** las de `docs/capturas/`.
- **Pantalla de fallo de arranque:** se forzó con una excepción simulada en la inicialización. Se registró en `registro.log` con la marca `ultimo_fallo.txt` y se mostró la pantalla «RadioEmblema no ha podido arrancar» con *Reintentar* y *Restablecer ajustes y reintentar*.

Para repetirlas, abre el proyecto en el editor y ejecuta (F5). En el móvil, sigue la lista de comprobación de `docs/GUIA_EXPORTACION.md` §4.4.

## 4. Resultados al cerrar la Fase 5

| Batería | Resultado |
|---------|-----------|
| xUnit | **63/63 superadas** (≈ 40 s) |
| Verificación funcional | **232/232 superadas** |
| Compilación del juego (`dotnet build`, Debug y ExportRelease) | 0 errores; los únicos avisos son `CS1591` en código generado por Godot |
| Exportación | APK de depuración, AAB firmado y `.exe` de Windows generados sin errores (ver la guía de exportación) |

**Limitación conocida:** el decodificador Media Foundation de Windows no se ha ejecutado en un Windows real; el entorno de compilación es Linux y Wine no funcionaba en él. Su lógica independiente del sistema sí está probada:

- Construcción del `AudioSpecificConfig`.
- Selección de plataforma.
- Rechazo de Ogg.

La reproducción real debe comprobarse en Windows antes de distribuir.
