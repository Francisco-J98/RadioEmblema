# Qué se ha demostrado que hace RadioEmblema en ejecución real

Versión 1.1.5, 28 de diciembre de 2026. Aquí solo consta lo que se ha visto funcionar al ejecutarlo, con su prueba. Lo que no se ha podido ejecutar está en el último apartado.

Hay tres niveles, y no valen lo mismo:

1. **App real:** el ejecutable exportado, usado con ratón y teclado, con el sonido grabado.
2. **Código real, entorno simulado:** el código de la app contra un servidor local, una señal sintética o un sistema de mentira.
3. **Sin demostrar.**

## 1. App real

El sonido, la pausa, el silencio y el cambio de emisora se han comprobado con el paquete que se entrega. Las demás filas, con una compilación anterior del mismo día, que solo se diferencia en la lectura de la configuración de audio de algunos MP4.

Ejecutable de Linux 1.1.5 exportado con `scripts/exportar.sh`, en una pantalla virtual de 1500 × 1000 y con una tarjeta de sonido virtual cuya salida se grabó.

| Qué hace | Prueba |
|----------|--------|
| Arranca y muestra el catálogo sincronizado con Radio-Browser | 1746 emisoras en pantalla |
| Busca por nombre | «onda madrid» da 2 resultados |
| Reproduce Onda Madrid Deportes (dirección de Radio-Browser) | 5 s grabados tras cambiar desde otra emisora, todos con sonido, entre -22 y -18 dBFS |
| Reproduce Onda Madrid (dirección oficial) | 60 s seguidos grabados, sin un solo segundo en silencio, entre -36 y -32 dBFS |
| Pausa y silencio callan del todo | Silencio digital exacto en las dos grabaciones |
| Reanuda tras la pausa | Vuelve a haber sonido |
| Indica qué direcciones vienen de Radio-Browser | Rótulo en la lista y en la ficha ([captura](capturas/16_demostrado_reproduccion.png)) |
| Guarda favoritas y las muestra como presintonías | Estrella marcada y «1 Onda Madrid» en la vista analógica |
| Cambia entre estética moderna y analógica | Dial en 101,3 MHz y vúmetros en movimiento ([captura](capturas/18_demostrado_analogica_claro.png)) |
| Aplica los temas Claro, Oscuro y Noche OLED | En Noche OLED el fondo es negro puro, `#000000` ([captura](capturas/19_demostrado_analogica_oled.png)) |
| Cambia a AM | 531 kHz y aviso «Sin emisora conocida» ([captura](capturas/17_demostrado_am.png)) |
| Recuerda el estado tras matar el proceso | Vuelven tema, estética, emisora y favorita; en otra prueba, la banda AM |
| Explica que el USB es solo de Android | Aviso «El modo USB solo está disponible en la app de Android.» |
| Con una emisora inaccesible, lo dice y reintenta | «Reconectando…» en Kiss FM Canarias, bloqueada por la red de pruebas ([captura](capturas/20_demostrado_reconexion.png)) |

**Visto y sin corregir:** en una pantalla de 1000 píxeles de alto sin gestor de ventanas, la ventana se abre con la parte superior cortada hasta que se cambia de tamaño. No se ha comprobado si ocurre en un escritorio normal.

## 2. Código real, entorno simulado

### Reproducción por Internet

Un servidor HTTP local hace de emisora y se comprueba el tono que sale.

- Suenan MP3, AAC y HLS con segmentos MPEG-TS y MP4 fragmentado.
- Si la primera dirección falla, suena la de reserva. Si el servidor se cae, reconecta.
- HLS en directo sigue sonando cuando el servidor reinicia su numeración, y reconecta cuando deja de publicar audio. Las dos pruebas fallaban antes de la corrección.
- Al cambiar de emisora muy deprisa suena la última. Con el equipo saturado puede haber un hueco de cerca de un segundo; también lo tenía la 1.1.4.

### Comparación con programas ajenos

19 comparaciones y 6068 casos por ronda, en dos rondas con semillas distintas, y otra con el código final: 0 diferencias.

| Parte | Comparada con | Resultado |
|-------|---------------|-----------|
| Decodificadores | ffmpeg, muestra a muestra | Peor relación señal/error: MP3 113 dB, MP2 77 dB, AAC 78 dB |
| MPEG-TS, MP4, Ogg y separación de tramas | ffmpeg y ffprobe | Mismos datos |
| Listas HLS | Paquete `m3u8` de Python | 300 de 300 iguales |
| Filtros y diezmadores | scipy | Error máximo 1,0 × 10⁻⁴ |
| Remuestreador | Seno exacto | Peor señal/error: 41 dB |
| FM estéreo | Modulador propio | 31 dB de separación entre canales |
| RDS | Codificador propio y la tabla de redsea | 203 mensajes y 224 caracteres iguales |
| Direcciones de red local | `ipaddress` de Python | 1828 de 1828 iguales |

**Desviación conocida:** el desénfasis de FM atenúa hasta 1,0 dB de más entre 5 y 7 kHz respecto a la norma. Se ha aceptado, con una tolerancia de 1,1 dB.

### Datos hostiles

- Fuzzing guiado por cobertura en 15 lectores de datos. La primera ronda encontró fallos en 5. Tras corregirlos, una ronda de 100 s por objetivo terminó sin ninguno.
- Los mismos 15 con la aritmética entera comprobada: un desbordamiento en el lector MP4, corregido. La última ronda, con el código final, acabó sin fallos.
- **AddressSanitizer y UndefinedBehaviorSanitizer** en el código con memoria nativa: lector USB, `AMediaCodec` y AAudio. Encontraron un bucle infinito en el decodificador de Android, corregido. Con el código final, sin fallos.
- Los accesos del propio C# a esa memoria no los ve ASan. Se vigilaron con páginas de memoria prohibida, también sin fallos.
- Los 8 errores cometidos a propósito para probar los detectores se detectaron.

### Pruebas automáticas

- 239 de 239 pruebas xUnit y 234 de 234 comprobaciones funcionales, superadas con el código final.
- Las 10 pruebas de regresión del fuzzing fallan con el código de la 1.1.4 y pasan con el de la 1.1.5.
- **Mutación.** Se cambió el código a propósito, de uno en uno, para ver si alguna prueba fallaba. Las pruebas de la 1.1.4 detectaban 709 de 2510 cambios (28 %). Con las nuevas se estima un 84 % (± 3).
  - Es una estimación: de los 1801 que se escapaban se repitió una muestra al azar de 360, y se detectaron 278 de los 356 que se pudieron medir.
  - Con las 25 pruebas añadidas después se detectan 308 de esos 356. Ese dato es optimista, porque se escribieron mirando esa misma muestra.
  - Solo abarca lectores de datos, DSP y utilidades, sin las pruebas de estrés ni la verificación funcional.

## 3. Sin demostrar

- **Android en un móvil real**, incluidos segundo plano, pantalla de bloqueo, llamadas y auriculares. El APK de la 1.1.5 está generado, firmado y revisado por dentro, pero no se ha instalado en ninguno.
- **Windows.** El paquete se ha generado, pero no se ha abierto. Su decodificador, Media Foundation, tampoco se ha probado.
- **Receptores USB físicos.** RTL-SDR y Si470x solo se han probado simulados.
- **El resto de emisoras.** La red de pruebas solo dejaba llegar a las de Onda Madrid.
- **Radio FM, AM y RDS captada del aire.** Solo se han usado señales sintéticas.
- **HE-AAC (AAC+)** con el decodificador en C#.
- **Tema personalizado.** No se ha vuelto a probar en la 1.1.5.
- **Escucha prolongada.** La grabación más larga es de 60 s.

## Cómo repetirlo

Las órdenes están en [PRUEBAS.md](PRUEBAS.md).
