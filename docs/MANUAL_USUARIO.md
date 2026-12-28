# Manual de usuario de RadioEmblema

Versión **1.1.4**. RadioEmblema escucha las emisoras de toda España (Península, Illes Balears, Canarias, Ceuta y Melilla) por Internet y, en Android, también sin Internet con un receptor USB.

| Moderna | Analógica Hi-Fi | Ajustes |
|---|---|---|
| ![Vista Moderna, tema Oscuro](capturas/01_moderna_oscuro.png) | ![Vista Analógica, tema Claro](capturas/04_analogica_claro.png) | ![Ajustes con el tema Personalizado](capturas/07_ajustes_personalizado.png) |

*En las capturas suena un audio de prueba, no la emisión real de la emisora.*

**Contenido:** [1. Instalación](#1-instalación) · [2. Primeros pasos](#2-primeros-pasos) · [3. Buscar emisoras](#3-buscar-emisoras) · [4. Las dos estéticas](#4-las-dos-estéticas) · [5. Botonera y volumen](#5-botonera-y-volumen) · [6. Favoritas](#6-favoritas) · [7. Ajustes](#7-ajustes) · [8. Ventana ancha y teclado](#8-ventana-ancha-y-teclado) · [9. Android: segundo plano](#9-android-segundo-plano-y-pantalla-de-bloqueo) · [10. Android: receptor USB](#10-android-radio-sin-internet-receptor-usb) · [11. Si algo falla](#11-si-algo-falla)

## 1. Instalación

| Sistema | Cómo instalar |
|---------|---------------|
| Android 8 o superior (32 y 64 bits) | Copia el APK al móvil, ábrelo y permite «Instalar aplicaciones desconocidas» para el gestor de archivos. **Al pasar a la 1.1.4 hay que desinstalar antes la versión que tengas, y se pierden favoritas y ajustes:** cambia la clave de firma. Las versiones siguientes se instalarán encima y los conservarán. Al abrir la app por primera vez acepta el permiso de notificaciones: hace falta para los controles en la pantalla de bloqueo. |
| Windows 10 y 11 (64 bits) | Descomprime el ZIP entero en una carpeta (no lo ejecutes desde dentro del ZIP) y abre `RadioEmblema.exe`. Si SmartScreen avisa, pulsa *Más información → Ejecutar de todas formas*: el programa no está firmado digitalmente. |
| Linux x86_64 | Descomprime el `.tar.gz`, da permiso de ejecución (`chmod +x RadioEmblema.x86_64`) y ábrelo. |

En Windows y Linux no separes el ejecutable de `RadioEmblema.pck` ni de la carpeta `data_…`: los necesita para arrancar.

## 2. Primeros pasos

1. Abre la app. La primera vez aparece la vista **Moderna** con la lista de emisoras.
2. Toca una emisora para escucharla. La tarjeta de arriba muestra el nombre, la canción (si la emisora la envía) y el estado.
3. Toca la **estrella** para guardarla en favoritas.

| Estado | Qué significa |
|--------|---------------|
| Conectando… | Está abriendo la conexión con la emisora. |
| Cargando… | Recibe datos y acumula unos segundos de audio antes de sonar. |
| En directo | Está sonando. |
| En pausa | Has pausado. Al reanudar vuelve al directo, no al punto donde lo dejaste. |
| Reconectando… | Se ha cortado y lo intenta de nuevo sola. |
| Sin señal | No se puede reproducir. El aviso explica el motivo. |

Si se corta Internet, la radio reconecta sola. Si la emisora tiene varias direcciones y una no da audio en 12 segundos, pasa a la siguiente y, hasta que cierres la app, recuerda la que funcionó.

Al volver a abrir la app recuerda la última emisora, pero no empieza a sonar hasta que pulses reproducir o **Encender**. Siempre arranca en modo Internet.

## 3. Buscar emisoras

![Buscador de emisoras](capturas/02_moderna_busqueda.png)

- **Buscador:** escribe parte del nombre, de la cadena o de un lugar. No importan las tildes ni las mayúsculas («musica» encuentra «Catalunya Música»). Si escribes una ciudad, una provincia o una comunidad («sevilla», «bizkaia», «canarias»), salen primero las emisoras que la llevan en el nombre y después las de ese territorio y las nacionales con frecuencia conocida allí. En la captura, la búsqueda «sevilla».
- **Filtros:** «Todas», «Favoritas» y el desplegable de comunidad autónoma («Toda España» por defecto).
- **«Solo antena»:** las emisoras atenuadas con esta marca no tienen dirección de Internet en tu catálogo. Muchas la consiguen al actualizar el catálogo (apartado 7). Mientras tanto, solo se pueden escuchar con receptor USB.

El catálogo incluido trae 72 emisoras, 36 de ellas con dirección de Internet. El resto y las emisoras locales llegan al actualizar el catálogo.

## 4. Las dos estéticas

El botón de la cabecera (icono de dial o de lista) cambia entre:

- **Moderna:** tarjeta de reproducción, buscador y lista.
- **Analógica Hi-Fi:** pantalla de frecuencia con indicadores ESTÉREO, RDS, INTERNET/USB y SILENCIO, vúmetros, volumen, dial con aguja y nueve presintonías (las nueve primeras favoritas).
  - Arrastra el dial y suelta: sintoniza al detenerse la aguja.
  - Toca una marca del dial para ir directamente a esa emisora.
  - En escritorio, la rueda del ratón hace sintonía fina.

La elección se guarda para la próxima vez.

**El dial depende de tu provincia** (Ajustes → «Tu provincia»). La app conoce las frecuencias de 18 ciudades: Madrid, Barcelona, Valencia, Sevilla, Zaragoza, Málaga, Murcia, Palma, Las Palmas de Gran Canaria, Bilbao, Alicante, Córdoba, Valladolid, Vigo, A Coruña, Oviedo, San Sebastián y Santa Cruz de Tenerife. Si eliges su provincia, el dial muestra sus emisoras. En las demás provincias el dial aparece sin marcas: por Internet usa la lista o las presintonías, y por USB sintoniza a mano o con **Escanear**. Por Internet, si dejas la aguja en una frecuencia sin emisora conocida, la app avisa y deja de sonar.

## 5. Botonera y volumen

| Botón | Qué hace |
|-------|----------|
| Encender / Apagar | Enciende con la última emisora o frecuencia; apagar corta la conexión. |
| Silencio | Quita el sonido sin cortar la emisora. |
| FM / AM | Cambia de banda. |
| Internet / USB | Cambia el modo de recepción (USB solo en Android). |
| Sintonía − / + | Paso de 100 kHz en FM y 9 kHz en AM. |
| Escanear | Por USB busca la siguiente señal (pulsa otra vez para parar). Por Internet salta a la siguiente emisora del dial. |
| Guardar / Favorita | Guarda la emisora actual en favoritas o la quita. |

El **volumen** está en la pantalla principal, en las dos estéticas: arrastra el deslizador, toca un punto de la barra o usa la rueda del ratón. El altavoz de su izquierda silencia y recupera el sonido.

**Siguiente** y **Anterior** recorren tus favoritas en el orden en que las guardaste. Si no tienes favoritas, recorren la lista visible.

## 6. Favoritas

![Lista de favoritas](capturas/03_moderna_claro_favoritas.png)

- Se guardan al momento y no se pierden aunque Android cierre la app.
- Hasta 200 favoritas.
- El filtro «Favoritas» las muestra por orden alfabético. Las presintonías y Siguiente/Anterior usan el orden en que las guardaste.
- Si una emisora desaparece del catálogo, la favorita no se borra: vuelve cuando la emisora reaparece.

## 7. Ajustes

Abre **Ajustes** desde el engranaje de la cabecera. Los cambios se aplican al momento.

- **Tema:** Claro, Oscuro, Noche OLED (negro puro, ahorra batería en pantallas OLED) o Personalizado.
- **Estética:** Moderna o Analógica Hi-Fi.
- **Tema personalizado:** elige fondo, tarjetas, botones, texto y acento. La app comprueba que se pueda leer bien. Si el contraste no llega al mínimo, «Guardar y aplicar» queda desactivado; pulsa «Corregir contraste» y la app ajusta los colores lo mínimo posible. «Restablecer» recupera los colores de partida.
- **Tu provincia:** decide qué frecuencias locales aparecen en la lista y en el dial.
- **Volumen:** el mismo que el de la pantalla principal.
- **Catálogo de emisoras:** «Actualizar catálogo ahora» descarga la lista más reciente de Radio-Browser, un directorio público de emisoras. La app también lo hace sola al abrirse si nunca se ha actualizado o han pasado más de 7 días. Si no hay Internet, sigue con el catálogo que tenía.

- **Marca «Radio-Browser»:** la llevan las emisoras cuya dirección viene de ese directorio público, que cualquiera puede editar. RadioEmblema no la ha comprobado.
- **Ayuda:** «Copiar registro de fallos» copia el registro para enviarlo si algo falla.

Al final del panel aparece la versión instalada.

![Editor de colores, provincia, volumen y catálogo](capturas/08_ajustes_editor_colores.png)

## 8. Ventana ancha y teclado

![Diseño de dos columnas](capturas/10_escritorio_moderna_oscuro.png)

Si la ventana es apaisada, la app usa dos columnas: a la izquierda la emisora que suena, el volumen y la botonera; a la derecha la lista o el dial. Al estrechar la ventana vuelve al diseño de móvil.

En Android la app gira con el móvil o la tableta: en horizontal usa las dos columnas y en vertical vuelve a una. Si no gira, comprueba que el giro automático del sistema está activado.

![Móvil en horizontal, estética Analógica con el dial de Sevilla](capturas/15_movil_horizontal_analogica_sevilla.png)

Con teclado (escritorio, o teclado externo en Android):

| Tecla | Acción |
|-------|--------|
| Espacio | Reproducir o pausar |
| ← / → | Emisora anterior / siguiente |
| ↑ / ↓ | Subir / bajar el volumen (de 5 en 5) |
| + / − | Sintonía fina |
| M | Silencio |
| B | Banda AM/FM |
| F | Guardar o quitar de favoritas |
| S | Escanear |
| V | Cambiar de estética |
| Ctrl+F o / | Buscar emisora (pasa a la estética Moderna) |
| Inicio, Fin, Re Pág, Av Pág | Moverse por la lista |
| Ctrl+, | Ajustes |
| Esc | Cerrar Ajustes o limpiar el buscador |
| F11 | Pantalla completa (escritorio) |

También funcionan las teclas multimedia (reproducir, detener, anterior y siguiente). Mientras escribes en el buscador, las letras van al buscador.

## 9. Android: segundo plano y pantalla de bloqueo

- Puedes apagar la pantalla o cambiar de app: la radio sigue sonando.
- La notificación y la pantalla de bloqueo tienen Anterior, Reproducir/Pausa, Siguiente y Cerrar.
- En una llamada la radio se pausa y luego vuelve. Si desconectas los auriculares, se pausa para no sonar por el altavoz.
- El botón «Atrás» cierra Ajustes o limpia el buscador; no cierra la app.
- Si cierras la app desde la lista de recientes, la radio se detiene.
- Si algunas marcas (Samsung, Xiaomi…) cortan la radio en segundo plano, quita la optimización de batería para RadioEmblema en *Ajustes del móvil → Aplicaciones → RadioEmblema → Batería → Sin restricciones*.

## 10. Android: radio sin Internet (receptor USB)

1. Conecta un receptor **RTL-SDR** (RTL2832U con R820T/R828D) o un sintonizador **Si470x** con un adaptador OTG.
2. Pulsa **Internet / USB** para pasar a USB y acepta el permiso que pide Android (marca «Usar siempre» si aparece, para no repetirlo). Con un Si470x, Android pide además permiso de micrófono: es para recibir el audio del sintonizador, la app no usa el micrófono del móvil.
3. Elige la banda y sintoniza con el dial, los botones −/+ o **Escanear**.
4. En FM verás el nombre de la emisora (PS) y el radiotexto si la emisora envía RDS.

Si desconectas el receptor mientras suena, la app lo detecta, avisa y deja de sonar sin cerrarse. Vuelve a conectarlo y pulsa **Encender**, o pasa a Internet. Con RTL-SDR usa una antena adecuada para FM, mejor cerca de una ventana.

**AM por USB:** solo con un RTL-SDR que tenga muestreo directo, como el RTL-SDR Blog V3. Los Si470x y el RTL-SDR Blog V4 funcionan aquí solo en FM.

## 11. Si algo falla

| Problema | Qué hacer |
|----------|-----------|
| «RadioEmblema no ha podido arrancar» | Pulsa *Reintentar*. Si sigue igual, *Restablecer ajustes y reintentar*: aparta tus preferencias sin borrarlas. |
| «Sin conexión con…» | El aviso dice el motivo, por ejemplo «El servidor respondió 404». La app sigue intentándolo. Si no se arregla, actualiza el catálogo en Ajustes: algunas emisoras cambian de dirección. |
| La emisora sale atenuada, «Solo antena» | No tiene dirección de Internet en tu catálogo. Actualízalo en Ajustes. |
| Recibe datos pero no suena (visto en **Onda Madrid** con la 1.1.2) | Corregido en la 1.1.3: si el decodificador del sistema no da sonido, la app cambia sola al suyo en unos segundos. Si sigue pasando, envía el registro (más abajo). |
| La emisora solo emite en Ogg | Suena en Android, pero no en Windows ni en Linux. La app prueba otra dirección de la emisora si la hay. |
| Windows no deja abrir el programa y no ofrece «Ejecutar de todas formas» | Suele ser el *Control inteligente de aplicaciones* de Windows 11, que bloquea programas sin firmar. Alternativa: abre el proyecto en Godot 4.8 .NET y ejecútalo desde ahí. |
| Windows: «Media Foundation no pudo…» | Usa la versión 1.1.3 o posterior. Si Windows no tiene decodificador (ediciones N sin *Media Feature Pack*), la app usa el suyo propio. |
| Sin sonido en Windows | Comprueba el dispositivo de salida predeterminado y el mezclador de volumen. |
| Android se corta en segundo plano | Quita la optimización de batería (apartado 9). |
| No detecta el receptor USB | Comprueba el adaptador OTG y acepta el permiso. Algunos móviles necesitan activar OTG en sus ajustes. |

### Dónde está el registro

Si informas de un fallo, adjunta el registro. Desde la 1.1.2 anota cada dirección que falla y por qué.

- **Todos los sistemas:** Ajustes → «Copiar registro de fallos» lo copia al portapapeles para pegarlo en un mensaje. El mismo botón está en la pantalla de fallo de arranque.
- **Android:** desde la 1.1.4 solo se puede obtener con ese botón, porque el archivo está en el espacio privado de la app.
- **Windows:** `%APPDATA%\Godot\app_userdata\RadioEmblema\registros\registro.log`.
- **Linux:** `~/.local/share/godot/app_userdata/RadioEmblema/registros/registro.log`.

El registro no guarda contraseñas: elimina las credenciales de las direcciones de las emisoras.
