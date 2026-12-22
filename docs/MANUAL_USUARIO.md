# Manual de usuario de RadioEmblema

RadioEmblema escucha las emisoras de toda España (Península, Illes Balears, Canarias, Ceuta y Melilla) por Internet y, en Android, también sin Internet con un receptor USB.

## 1. Instalación

| Sistema | Cómo instalar |
|---------|---------------|
| Android 8 o superior (32 y 64 bits) | Copia el APK al móvil, ábrelo y permite «Instalar aplicaciones desconocidas» para el gestor de archivos. Al abrir la app por primera vez acepta el permiso de notificaciones: hace falta para los controles en la pantalla de bloqueo. |
| Windows 10 y 11 (64 bits) | Descomprime el ZIP en una carpeta (no lo ejecutes desde dentro del ZIP) y abre `RadioEmblema.exe`. Si SmartScreen avisa, pulsa *Más información → Ejecutar de todas formas*. En las ediciones **N** de Windows instala el *Media Feature Pack*. |
| Linux x86_64 | Descomprime el `.tar.gz`, da permiso de ejecución (`chmod +x RadioEmblema.x86_64`) y ábrelo. Desde la 1.1.0 también suena la radio por Internet (MP3 y AAC). |

## 2. Primeros pasos

1. Abre la app: aparece la vista **Moderna** con la lista de emisoras.
2. Toca una emisora para escucharla. La tarjeta «Sonando ahora» muestra el nombre, la canción (si la emisora la envía) y el estado: *Conectando…*, *En directo*, *Reconectando…*.
3. Toca la **estrella** para guardarla en favoritas.

Si se corta Internet, la radio intenta reconectar sola y, si la emisora tiene varios servidores, prueba con otro.

## 3. Buscar emisoras

- **Buscador:** escribe parte del nombre, la cadena o la localidad. No importan las tildes ni las mayúsculas («cadena ser», «Cádiz», «cadiz»).
- **Filtros:** «Todas», «Favoritas» y el desplegable de comunidad autónoma.
- Las emisoras marcadas «Solo antena» no emiten por Internet; se escuchan con receptor USB.

## 4. Las dos estéticas

El botón de la cabecera (icono de dial o de lista) cambia entre:

- **Moderna:** tarjetas, buscador y lista.
- **Analógica Hi-Fi:** pantalla de frecuencia con indicadores ESTÉREO, RDS, INTERNET/USB y SILENCIO, vúmetros, dial con aguja y nueve presintonías (las nueve primeras favoritas).
  - Arrastra el dial y suelta: sintoniza al detenerse la aguja.
  - Toca una marca del dial para ir directamente a esa emisora.
  - En escritorio, la rueda del ratón hace sintonía fina.

La elección se guarda para la próxima vez.

## 5. Botonera

| Botón | Qué hace |
|-------|----------|
| Encender / Apagar | Enciende con la última emisora o frecuencia; apagar corta la conexión. |
| Silencio | Quita el sonido sin cortar la emisora. |
| FM / AM | Cambia de banda. |
| Internet / USB | Cambia el modo de recepción (USB solo en Android). |
| Sintonía − / + | Paso de 100 kHz en FM y 9 kHz en AM. |
| Escanear | Por USB busca la siguiente señal (pulsa otra vez para parar). Por Internet salta a la siguiente emisora del dial. |
| Guardar / Favorita | Guarda la emisora actual en favoritas o la quita. |

Siguiente y Anterior recorren tus favoritas en el orden en que las guardaste (si no tienes favoritas, recorren la lista visible).

## 6. Favoritas

- Se guardan al momento y no se pierden aunque Android cierre la app.
- Hasta 200 favoritas.
- Si una emisora desaparece del catálogo, la favorita no se borra: vuelve cuando la emisora reaparece.

## 7. Ajustes

Abre **Ajustes** desde la cabecera:

- **Estética:** Moderna o Analógica Hi-Fi.
- **Tema:** Claro, Oscuro, Noche OLED (negro puro, ahorra batería en pantallas OLED) o Personalizado.
- **Tema personalizado:** elige fondo, tarjetas, botones, texto y acento. La app comprueba que se pueda leer bien. Si el contraste no llega al mínimo, «Guardar y aplicar» queda desactivado; pulsa «Corregir contraste» y la app ajusta los colores lo mínimo posible.
- **Tu provincia:** decide qué emisoras locales aparecen en el dial.
- **Volumen.**
- **Catálogo de emisoras:** «Actualizar catálogo ahora» descarga la lista más reciente de Radio-Browser. Si no hay Internet, se usa el catálogo incluido en la app.

## 8. Android: segundo plano y pantalla de bloqueo

- Puedes apagar la pantalla o cambiar de app: la radio sigue sonando.
- La notificación y la pantalla de bloqueo tienen Reproducir/Pausa, Siguiente, Anterior y Cerrar.
- En una llamada la radio se pausa y luego vuelve. Si desconectas los auriculares, se pausa para no sonar por el altavoz.
- Si algunas marcas (Samsung, Xiaomi…) cortan la radio en segundo plano, quita la optimización de batería para RadioEmblema en *Ajustes del móvil → Aplicaciones → RadioEmblema → Batería → Sin restricciones*.

## 9. Android: radio sin Internet (receptor USB)

1. Conecta un receptor **RTL-SDR** (RTL2832U con R820T/R828D) o un sintonizador **Si470x** con un adaptador OTG.
2. Acepta el permiso USB que pide Android (marca «Usar siempre» para no repetirlo).
3. Pulsa **Internet / USB** para pasar a USB, elige la banda y sintoniza con el dial, los botones −/+ o **Escanear**.
4. En FM verás el nombre de la emisora (PS) y el radiotexto si la emisora envía RDS.

Si desconectas el receptor mientras suena, la app lo detecta, avisa y vuelve a Internet sin cerrarse. Con RTL-SDR usa una antena adecuada para FM (mejor fuera de casa o cerca de una ventana).

## 9 bis. Ventana ancha y teclado (escritorio, tabletas y teclados externos)

Si la ventana o la pantalla es apaisada, la app usa dos columnas: a la izquierda la emisora que suena, el volumen y la botonera; a la derecha la lista o el dial. Al estrechar la ventana vuelve al diseño de móvil.

| Tecla | Acción |
|-------|--------|
| Espacio | Reproducir o pausar |
| ← / → | Emisora anterior / siguiente |
| ↑ / ↓ | Subir / bajar el volumen |
| + / − | Sintonía fina |
| M | Silencio |
| B | Banda AM/FM |
| F | Guardar o quitar de favoritas |
| S | Escanear |
| V | Cambiar de estética |
| Ctrl+F o / | Buscar emisora |
| Inicio, Fin, Re Pág, Av Pág | Moverse por la lista |
| Ctrl+, | Ajustes |
| Esc | Cerrar Ajustes o limpiar el buscador |
| F11 | Pantalla completa (escritorio) |

También funcionan las teclas multimedia (reproducir, detener, anterior y siguiente). Mientras escribes en el buscador, las letras van al buscador.

## 10. Si algo falla

| Problema | Qué hacer |
|----------|-----------|
| «RadioEmblema no ha podido arrancar» | Pulsa *Reintentar*. Si sigue igual, *Restablecer ajustes y reintentar*: aparta tus preferencias sin borrarlas. |
| Una emisora no suena | Las emisoras atenuadas en la lista no tienen dirección de Internet («Solo antena»). Si no es el caso, prueba otra emisora. Algunas cambian de dirección: actualiza el catálogo en Ajustes. |
| Windows: «Media Foundation no pudo…» | Usa la versión 1.0.7 o posterior. En Windows N instala el *Media Feature Pack*. Desde la 1.1.0, si Media Foundation no está disponible se usa un decodificador incluido en la app. Las emisoras Ogg no suenan en Windows ni en Linux; la app prueba otro servidor de la emisora si lo hay. |
| Sin sonido en Windows | Comprueba el dispositivo de salida predeterminado y el mezclador de volumen. |
| Android se corta en segundo plano | Quita la optimización de batería (apartado 8). |
| No detecta el receptor USB | Comprueba el adaptador OTG y acepta el permiso. Algunos móviles necesitan activar OTG en sus ajustes. |

### Dónde está el registro

Si informas de un fallo, adjunta `registro.log`:

- **Android:** `Android/data/es.radioemblema.app/files/registros/registro.log` (cópialo conectando el móvil al ordenador por USB).
- **Windows:** `%APPDATA%\Godot\app_userdata\RadioEmblema\registros\registro.log`.
- **Linux:** `~/.local/share/godot/app_userdata/RadioEmblema/registros/registro.log`.

El registro no guarda contraseñas: elimina las credenciales de las direcciones de las emisoras.
