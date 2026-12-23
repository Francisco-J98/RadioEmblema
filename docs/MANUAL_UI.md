# Interfaz, temas y favoritas

Este documento cubre cómo está hecha la interfaz de RadioEmblema: las dos estéticas, los 4 temas, el diseño adaptable, la botonera, las favoritas y el presentador que conecta todo con el motor de audio.

Las capturas son de la versión 1.1.3 ejecutada en Godot 4.8 sobre Linux: 720 × 1600 en vertical, 1500 × 1000 en escritorio y 1600 × 740 como móvil en horizontal. Para mostrar la app sonando, las emisoras se apuntaron a un servidor local que emite un audio de prueba; por eso el título dice «Audio de prueba local».

### Diseño estrecho

| Moderna · Oscuro | Moderna · Buscador | Moderna · Claro · Favoritas |
|---|---|---|
| ![](capturas/01_moderna_oscuro.png) | ![](capturas/02_moderna_busqueda.png) | ![](capturas/03_moderna_claro_favoritas.png) |

| Analógica · Claro | Analógica · Noche OLED (AM) | Analógica · Oscuro |
|---|---|---|
| ![](capturas/04_analogica_claro.png) | ![](capturas/05_analogica_noche_oled_am.png) | ![](capturas/06_analogica_oscuro.png) |

| Moderna · Personalizado | Ajustes · Personalizado | Editor de colores |
|---|---|---|
| ![](capturas/09_moderna_personalizado.png) | ![](capturas/07_ajustes_personalizado.png) | ![](capturas/08_ajustes_editor_colores.png) |

### Diseño ancho

| Moderna · Oscuro | Moderna · Claro |
|---|---|
| ![](capturas/10_escritorio_moderna_oscuro.png) | ![](capturas/11_escritorio_moderna_claro.png) |

| Analógica · Oscuro | Ajustes |
|---|---|
| ![](capturas/12_escritorio_analogica_oscuro.png) | ![](capturas/13_escritorio_ajustes.png) |

Móvil en horizontal (1600 × 740), con Sevilla como provincia:

| Moderna | Analógica, dial de Sevilla |
|---|---|
| ![](capturas/14_movil_horizontal_moderna.png) | ![](capturas/15_movil_horizontal_analogica_sevilla.png) |

## 1. Arquitectura

```text
Main.tscn ─ MainScreen (Godot)
   │  crea servicios y monta la interfaz; en cada fotograma:
   │  EventBus.DispatchPending() → RadioController.Update() → refresca vistas si cambió Version
   │  y solo los vúmetros si cambió MeterVersion
   │
   ├─ RadioController (UI/Presentation, sin Godot) ◄── MediaCommandEvent (pantalla de bloqueo, auriculares,
   │     estado observable + órdenes               │    llamadas) desde el hilo del puente de Android
   │     ├─ InternetRadioSource / UsbReceiverProvider (RTL-SDR, Si470x)
   │     ├─ AudioEngine (volumen, silencio, atenuación)
   │     ├─ SpainStationsRepo (búsqueda, marcas del dial)
   │     └─ FavoritesStore ─ SettingsManager (JSON atómico en user://ajustes)
   │
   ├─ ThemeService (UI/ThemeEngine, sin Godot) ─ ThemeTokens / PaletteCorrector
   │     └─ GodotThemeFactory → recurso Theme asignado a la raíz (cambio en caliente)
   │
   ├─ Cabecera: título, cambio de estética, ajustes
   ├─ ModernView  │  AnalogDialView      (una visible; ambas pintan el mismo presentador)
   ├─ Aviso flotante (errores e información, sobre el contenido)
   ├─ ControlDeck (botonera dedicada, siempre visible)
   └─ SettingsView (capa superpuesta)
```

- **Presentador independiente de Godot.** `RadioController`, `ThemeService`, `ThemeTokens`, `PaletteCorrector`, `SettingsManager` y `FavoritesStore` no dependen de Godot. Se prueban en .NET puro (sección 7).
- **Vistas tontas.** Las vistas solo leen el estado del presentador y le envían órdenes. Para saber si deben repintar consultan `RadioController.Version`, un entero atómico. Si no cambia, el fotograma no hace nada ni asigna memoria. Los niveles de audio y señal, que cambian unas 20 veces por segundo, van aparte en `MeterVersion` y solo repintan los vúmetros.
- **Hilos.** Todas las órdenes del presentador son seguras entre hilos. Las del sistema (Anterior/Siguiente, Play/Pausa, Cerrar, atenuar, auriculares) llegan en el hilo del puente y funcionan con la pantalla apagada, cuando Godot tiene detenido su bucle. Las operaciones de red o USB se serializan en una cola. Una orden nueva cancela la pendiente: cinco «Siguiente» seguidos abren una sola conexión.

## 2. Estéticas

### Moderna (`UI/Views/ModernView`)

- **Tarjeta «Sonando ahora».** Muestra el estado y el origen (`EN DIRECTO · INTERNET`), el nombre de la emisora con tipografía editorial, el título ICY o el radiotexto, los controles Anterior / Reproducir-Pausa / Siguiente y el volumen (`VolumeBar`). El botón de reproducir muestra un arco giratorio mientras conecta. La **estrella** guarda la emisora en favoritas o la quita.
- **Buscador instantáneo.** No distingue tildes ni mayúsculas. Busca en el nombre y la cadena (`Station.SearchKey`) y, desde la 1.1.3, también por lugar (`Station.PlaceKey`): localidades de las frecuencias y, en las emisoras no nacionales, sus provincias y comunidades. Ordena por relevancia: coincidencia exacta, prefijo, inicio de palabra e interna sobre el nombre, y al final las emisoras que solo coinciden por lugar.
- **Filtros.** Chips «Todas» / «Favoritas» y desplegable por comunidad autónoma.
- **Lista virtualizada (`StationListView`).**
  - Solo dibuja las filas visibles, así que va igual de fluida con 70 emisoras que con miles tras sincronizar.
  - Desplazamiento táctil con inercia; en escritorio, rueda suave, barra arrastrable y resaltado al pasar el ratón.
  - Varias columnas cuando cada una puede medir al menos 600 px lógicos.
  - La emisora que suena lleva un indicador animado; las que no emiten por Internet aparecen atenuadas.
  - Tocar la fila escucha la emisora; tocar la estrella la guarda o la quita.
  - El subtítulo muestra cadena, ámbito y frecuencia local, o «Solo antena» si no emite por Internet.

### Analógica Hi-Fi (`UI/Views/AnalogDialView`)

- **Pantalla de frecuencia (`FrequencyDisplay`).**
  - Cifras de ancho fijo y unidad.
  - Indicadores ESTÉREO, RDS, INTERNET/USB y SILENCIO.
  - Estado («EN DIRECTO», «BUSCANDO…»).
  - PS (o nombre de la emisora) y radiotexto o título ICY.
- **Vúmetros (`LevelMeter`).**
  - Por USB: intensidad de señal en dBFS y SNR en dB.
  - Por Internet: nivel de audio izquierdo y derecho.
  - Balística de aguja: subida rápida, caída lenta y retención de pico.
- **Dial (`FrequencyDial`).**
  - Escala FM de 87,5–108 MHz (marcas cada 0,5 MHz, números cada 2) o AM de 531–1602 kHz.
  - Muestra las emisoras con frecuencia conocida en tu provincia.
  - La aguja se mueve con un muelle críticamente amortiguado (ω = 15 rad/s): llega suave y sin rebote.
  - Uso: arrastrar mueve la aguja y sintoniza al detenerse (0,6 s); tocar una marca sintoniza al momento; la rueda del ratón hace sintonía fina.
- **Presintonías.** Las 9 primeras favoritas, a un toque.

El botón de la cabecera (icono de dial o de lista) cambia de estética al momento. La elección se guarda.

### Diseño adaptable (desde la 1.1.0)

`MainScreen.UpdateLayout` elige el diseño cada vez que cambia el tamaño de la ventana:

| Diseño | Condición | Referencia lógica | Estructura |
|--------|-----------|-------------------|------------|
| Estrecho | ancho/alto < 1,3 | 720 × 1600 (el alto baja hasta 1200 en ventanas casi cuadradas) | Una columna: cabecera, vista y botonera |
| Ancho | ancho/alto ≥ 1,3 | 1500 × 1000 | Columna izquierda de 700 px (cabecera, «sonando ahora» o pantalla analógica, volumen, botonera) y, a la derecha, lista o dial |

**En Android** la orientación sigue al sensor desde la 1.1.3 (`window/handheld/orientation=6` en `project.godot`, `screenOrientation=fullUser` en el APK, así que respeta el bloqueo de giro del sistema). Al girar el móvil cambia la proporción de la ventana y `MainScreen.UpdateLayout` pasa de un diseño al otro. Hasta la 1.1.2 la app estaba fijada en vertical.

La ventana de escritorio mide 450 × 1000 al abrir, se reduce si no cabe en la pantalla y no baja de 380 × 560.

No hay nodos duplicados: `ModernView.Primary`, `AnalogDialView.Primary` y la botonera se cambian de contenedor (`MoveTo`). El estado de la interfaz se sigue leyendo de `RadioController.Version`; los vúmetros usan `MeterVersion` para repintarse sin refrescar el resto.

Componentes de este diseño: `VolumeBar` (silencio + deslizador dibujado a mano), `IconButton.Busy` (arco giratorio) y `StationListView` con columnas, resaltado, barra arrastrable y navegación por teclado (`HandleNavigationKey`). Los atajos están en `MainScreen._UnhandledKeyInput`, así que no interfieren con el buscador.

## 3. Botonera dedicada (`UI/Components/ControlDeck`)

Son 8 botones de al menos 104 px lógicos de alto, visibles en las dos estéticas:

| Botón | Acción |
|-------|--------|
| Encender / Apagar | Enciende con la última emisora (Internet) o frecuencia (USB). Apagar libera la conexión o el receptor. |
| Silencio | Silencia sin detener la recepción. |
| FM / AM | Cambia de banda y vuelve a la última frecuencia de esa banda. |
| Internet / USB | Cambia el modo. En USB busca el receptor, pide permiso y lo abre. Si no hay USB, avisa y sigue en Internet. El modo no se restaura al abrir la app: siempre arranca en Internet. |
| Sintonía − / + | Paso de 100 kHz en FM o de 9 kHz en AM. |
| Escanear | **USB:** busca señal real (SNR ≥ 12 dB, o la búsqueda del propio chip en el Si470x); pulsar otra vez lo detiene. **Internet:** salta a la siguiente emisora del dial que emite por Internet. |
| **Guardar / Favorita** | **Guarda la emisora actual en favoritas** (la estrella se rellena) o la quita. |

## 4. Favoritas

Hay tres botones de favorita: en la botonera, en la tarjeta o pantalla (barra de reproducción) y en cada fila de la lista. Todos usan la misma lógica, `RadioController.ToggleFavorite` → `FavoritesStore`:

- **Guardado inmediato en disco.** Una favorita recién guardada no se pierde aunque Android cierre la app en segundo plano.
- **Orden de guardado.** Es el orden de las presintonías y el que recorren Siguiente/Anterior, también desde la pantalla de bloqueo. Si no hay favoritas, se recorre la lista visible.
- **En la lista.** El filtro «Favoritas» las muestra por orden alfabético, no por orden de guardado.
- **Límites y catálogo.** Se pueden guardar hasta 200 favoritas. Las que desaparecen del catálogo tras una sincronización no se borran y vuelven si la emisora reaparece.
- **Rendimiento.** `IsFavorite` es O(1) y no asigna memoria (conjunto congelado), porque se consulta al pintar cada fila.

## 5. Temas

| Tema | Paleta | Notas |
|------|--------|-------|
| Claro | Papel cálido `#F7F4EE`, tinta `#1C1B19`, acento teja `#B44A12` | Alto contraste |
| Oscuro | Grises profundos `#16181C` / `#22252B`, acento ámbar `#E8B04B` | Superficies elevadas suaves |
| Noche OLED | Fondo, dial y pantalla **#000000**; texto `#C8C8C8`; acento acero `#8FA3B8` | Sin filtros rojos; monocromo elegante |
| Personalizado | Elegido por el usuario | Solo se guarda si es legible |

- **Colores derivados (`ThemeTokens`).** A partir de los 5 colores de la paleta se calculan los estados de botón, el texto secundario, los bordes, la estrella, el dial, la pantalla y el vúmetro, con mínimos garantizados:

  | Par | Contraste mínimo |
  |-----|------------------|
  | Texto secundario sobre tarjeta | 4,5:1 |
  | Escala del dial | 4,5:1 |
  | Cifras de la pantalla | 7:1 |
  | Aguja | 3:1 |
  | Estrella | 3:1 |

- **Editor del tema personalizado (`ColorPaletteEditor`).**
  - Cinco selectores de color (fondo, tarjetas, botones, texto, acento) con vista previa en vivo.
  - Informe WCAG 2.1 con cada par: texto sobre fondo, tarjetas y botones (mínimo 4,5:1) y acento sobre fondo (3:1).
  - «Guardar y aplicar» solo se activa si la paleta es legible.
  - «Corregir contraste» (`PaletteCorrector`) ajusta lo mínimo para cumplir respetando la elección. Primero aclara u oscurece el texto; si no basta, acerca las superficies al extremo opuesto.
- **Cambio en caliente.** `GodotThemeFactory` crea un `Theme` de Godot (botones, tarjetas, campos, desplegables, deslizadores, tipografías) y lo asigna a la raíz. Los componentes dibujados a mano se repintan con `NotificationThemeChanged`. No se recarga ninguna escena.
- **Temas base.** En `assets/themes/*.tres` están los mismos temas exportados como recursos, para usarlos en el editor de Godot.

## 6. Preferencias (`Data/SettingsManager`)

Se guardan en `user://ajustes/preferencias.json`, con claves en español: tema, estética, paleta, favoritas, última emisora, banda, últimas frecuencias FM y AM, modo, volumen, provincia (código INE) y fecha de la última sincronización.

- **Escritura atómica.** Se escribe en un archivo temporal, se hace `fsync` y se renombra. La versión anterior queda en `preferencias.json.bak`.
- **Carga tolerante.** El orden es archivo, copia de seguridad, valores de fábrica, sin excepciones hacia la interfaz. El problema se muestra en el aviso.
- **Saneado de todo lo leído.**
  - volumen acotado;
  - favoritas válidas y sin duplicados;
  - frecuencias en banda y en rejilla;
  - paleta personalizada legible;
  - provincia válida.
- **Cuándo se guarda.**
  - favoritas y temas: al momento;
  - el resto: cada 5 s si hay cambios, y siempre al pasar a segundo plano o cerrar.

La provincia (Ajustes → «Tu provincia») determina las frecuencias locales de la lista y las marcas del dial. Por defecto es Madrid. El catálogo integrado tiene frecuencias de 18 ciudades (ver [CATALOGO_EMISORAS.md](CATALOGO_EMISORAS.md)); en las demás provincias el dial aparece sin marcas.

## 7. Pruebas

### Lógica (.NET, sin Godot)

La Fase 4 aporta 68 de las 234 comprobaciones de `tests/Verificacion`. Todas pasan en la 1.1.3.

- **Preferencias:**
  - ida y vuelta del JSON y escritura atómica;
  - recuperación desde la copia de seguridad;
  - archivo y copia dañados, esquema futuro y archivo sobredimensionado;
  - saneado de todos los campos.
- **Favoritas:**
  - guardar, quitar y reordenar;
  - persistencia inmediata y eventos;
  - favoritas fuera del catálogo y límite de 200;
  - consulta sin asignaciones.
- **Temas:**
  - los 3 predefinidos son accesibles;
  - Noche OLED es negro puro;
  - la paleta ilegible se rechaza;
  - 2000/2000 paletas aleatorias quedan accesibles tras la corrección, y todos sus colores derivados cumplen los mínimos.
- **Presentador, Internet:**
  - reproducir y que la aguja vaya a su frecuencia;
  - botón de favorita;
  - Siguiente y Anterior por favoritas, agrupación de pulsaciones;
  - pausa y reanudación;
  - órdenes del sistema desde otro hilo sin el bucle de Godot (Siguiente, atenuar, auriculares, Cerrar);
  - dial con espera, sintonía fina, frecuencia sin emisora, emisora solo de antena;
  - escaneo con vuelta de banda y cambio de banda y provincia;
  - `Update` por fotograma sin asignaciones.
- **Presentador, USB** (sintonizador Si470x simulado a nivel de registros):
  - apertura y sintonía;
  - RDS en pantalla;
  - sintonía fina y escaneo por hardware;
  - emisora de la lista a su frecuencia local;
  - AM no soportada;
  - pausa;
  - desconexión en caliente y reapertura;
  - vuelta a Internet con la misma emisora.

### Ejecución real en Godot 4.8 .NET

La app 1.1.3 se ejecutó en Linux (Xvfb + OpenGL) con un guion que no se incluye en el proyecto. Recorre las dos estéticas, los 4 temas, el buscador por ciudad, las favoritas, la banda AM y Ajustes, en el diseño estrecho, en el ancho y con la proporción de un móvil en horizontal, con una emisora sonando de principio a fin. De ahí salen las capturas de este documento. No hubo errores de ejecución.

Para rehacer las capturas basta con ejecutar la app con el tamaño deseado, por ejemplo `godot --path . --resolution 1500x1000`, y capturar la ventana.

### Regenerar los temas base

Para regenerar `assets/themes/*.tres` tras cambiar `GodotThemeFactory`, ejecuta desde un script de Godot:

```csharp
ResourceSaver.Save(GodotThemeFactory.Build(ThemeConfig.Claro), "res://assets/themes/tema_claro.tres");
```

Repite la llamada para los demás temas.
