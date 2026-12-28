# Auditoría de seguridad de RadioEmblema 1.1.3

28 de diciembre de 2026

No hay ningún fallo crítico: no he encontrado forma de ejecutar código ajeno, robar datos ni extraer secretos. Sí hay dos problemas de gravedad alta. Una emisora maliciosa puede dejar la app consumiendo un núcleo del procesador aunque se pulse detener, y la clave que firma el APK ha cambiado entre versiones.

## Hallazgos

Estado a 28 de diciembre de 2026: la versión 1.1.4 corrige todos salvo la firma digital del ejecutable de Windows (14), que exige comprar un certificado. En el 6 se ha optado por marcar en pantalla las direcciones de Radio-Browser. Lo que sigue describe la 1.1.3. Son 2 de gravedad alta, 4 de gravedad media y 8 de gravedad baja. «Reproducido» significa que ejecuté el código de la 1.1.3 en Linux con datos preparados por mí y ocurrió.

| N.º | Gravedad | Hallazgo | Comprobación | Arreglo |
| --- | --- | --- | --- | --- |
| 1 | Alta | Un segmento HLS manipulado deja un núcleo al 100 %, incluso después de pulsar detener | Reproducido | Limitar las muestras por fragmento y comprobar la cancelación en el bucle |
| 2 | Alta | La clave que firma el APK ha cambiado: cuatro claves distintas de la 1.0.4 a la 1.1.3 | Leído en los APK | Crear una clave de publicación única y guardarla fuera del entorno de compilación |
| 3 | Media | Un segmento de 7,6 MiB hace reservar 1,9 GiB de memoria | Reproducido | Limitar la salida total a un múltiplo del tamaño del segmento |
| 4 | Media | La caché de claves HLS crece sin límite mientras suena una emisora | Reproducido | Aplicar el límite de 16 al añadir cada clave |
| 5 | Media | El APK que se reparte es de depuración | Leído en el APK | Repartir una compilación de publicación |
| 6 | Media | Radio-Browser, un catálogo que edita la comunidad, puede poner su dirección bajo el nombre de una emisora integrada | Reproducido | Marcar el origen en pantalla, o no completar emisoras integradas solo por el nombre |
| 7 | Baja | Una lista HTTPS puede llevar a audio HTTP sin cifrar | Reproducido | Rechazar el paso de HTTPS a HTTP también en listas, segmentos y claves |
| 8 | Baja | Una emisora puede hacer que la app pida direcciones de la red de casa, como el router | Reproducido | Bloquear destinos privados cuando el origen es público |
| 9 | Baja | Una duración HLS falsa anula el corte por falta de datos | Reproducido | Limitar la duración declarada a unos 30 s |
| 10 | Baja | En Android, el registro se guarda en el almacenamiento compartido | Leído en el código | Guardarlo en el espacio privado y añadir un botón para exportarlo |
| 11 | Baja | Las emisoras pueden dejar cookies durante la sesión | Leído en el código | Desactivar `UseCookies` |
| 12 | Baja | Con un sintonizador USB, la app podría grabar de otra entrada de audio | Leído en el código, sin probar en un móvil | Exigir que el dispositivo coincida y verificarlo tras abrirlo |
| 13 | Baja | La compilación no fija las huellas de todas sus descargas | Leído en el proyecto | Añadir la huella de Gradle, la verificación de dependencias y el bloqueo de NuGet |
| 14 | Baja | Los ejecutables de Windows y Linux no llevan firma ni huella publicada | Leído en los archivos | Publicar las huellas SHA-256 y, si se distribuye, firmar el de Windows |

## Detalle de los hallazgos altos y medios

Los fallos 1, 3 y 4 necesitan que el usuario reproduzca una emisora maliciosa o comprometida, o que alguien en su red altere una emisora sin cifrar. Afectan a la disponibilidad: no exponen datos.

### 1. Procesador bloqueado por un segmento HLS

El lector de MP4 fragmentado confía en el número de muestras que declara el archivo, hasta 4.294 millones. Si el tamaño declarado es cero, recorre todas sin avanzar y sin comprobar si se ha pedido parar.

- Un segmento de 72 bytes ocupó el procesador 7,3 segundos.
- Con uno de 1,5 MiB, la orden de parar esperó 5 segundos y se dio por terminada. En los 15 segundos siguientes se consumieron 15 segundos de procesador.
- En un móvil eso gasta batería hasta que se cierra la app. Además, al elegir otra emisora habría dos trabajadores a la vez, algo que el propio código avisa de que corrompe el audio.
- Código: `src/Audio/Streaming/FragmentedMp4Reader.cs`, método `WalkTraf`, línea 307.

### 2. Claves de firma distintas

Android solo instala una actualización si lleva la misma firma que la versión instalada. Quien tenga la 1.1.2 no puede actualizar a la 1.1.3: debe desinstalar y pierde favoritas y ajustes, porque la copia de seguridad está desactivada.

| Versión | Inicio de la huella SHA-256 del certificado |
| --- | --- |
| 1.0.4 | `19 3B CD 43` |
| 1.0.7 | `36 5A 48 FE` |
| 1.1.0, 1.1.1 y 1.1.2 | `8A 8C E7 B7` |
| 1.1.3 | `0E 37 67 64` |

También es un riesgo de suplantación: si cada versión obliga a desinstalar, un APK falso no se distingue de uno legítimo. Son claves de depuración, sin valor como prueba de autoría.

### 3. Memoria agotada por un segmento HLS

Un mismo bloque de datos puede declararse muchas veces y la app lo copia cada vez. Con 250 repeticiones, 7,6 MiB se convirtieron en 1.909 MiB y el proceso llegó a 1.957 MiB. Es previsible que un móvil cierre la app. Está en el mismo archivo que el hallazgo 1.

### 4. Caché de claves HLS sin límite

El límite de 16 claves solo se aplica al empezar a reproducir. Con una emisora que cambia de clave en cada segmento, la app guardaba 588 claves a los 40 segundos y crecía unos 1,7 MiB por segundo. Código: `src/Audio/Streaming/InternetRadioSource.cs`, líneas 344 y 766.

### 5. APK de depuración

El APK lleva `debuggable=true`. Quien tenga el móvil desbloqueado con la depuración USB autorizada puede leer los datos privados de la app y conectar un depurador. No contiene secretos, así que el daño es limitado, pero no debe ser el instalable público.

### 6. Emisoras integradas completadas desde Radio-Browser

De las 72 emisoras integradas, 35 no traen dirección de Internet. La sincronización les pone la primera de Radio-Browser que coincida en nombre. En la prueba, «À Punt Ràdio» quedó apuntando a un servidor inventado. A las que ya tienen dirección, como Cadena 100, se les añade como reserva y solo se usa si fallan las propias.

## Afirmaciones de SEGURIDAD.md que no se cumplen

Cuatro afirmaciones del documento del proyecto no coinciden con el código y una quinta se queda corta.

| Lo que dice | Lo que ocurre | Hallazgo |
| --- | --- | --- |
| «La caché de claves HLS se limita a 16» | Solo se limita al empezar a reproducir | 4 |
| «Sin degradación a texto plano» | Se cumple en las redirecciones, no en las listas | 7 |
| «15 s sin datos se considera corte» | En HLS, el plazo suma la duración que declara el servidor | 9 |
| El registro está en `user://registros` | En Android se usa antes el almacenamiento compartido | 10 |
| `FragmentedMp4Reader` comprueba el tamaño de cada caja | Es cierto, pero no limita el número de muestras ni la salida total | 1 y 3 |

## Lo que está bien

- **Secretos:** no hay contraseñas, claves ni testigos en el código ni en el ZIP del proyecto.
- **Canal entre C# y Android:** nombre aleatorio, testigo de 128 bits y comprobación de que el otro extremo es la propia app.
- **Componentes de Android:** el servicio no es accesible desde otras apps y los dos componentes exportados de AndroidX exigen permisos del sistema.
- **Direcciones integradas:** las 57 usan HTTPS.
- **Decodificadores en C#:** 1,1 millones de tramas alteradas no causaron bloqueos ni consumo excesivo de memoria.
- **Dependencias:** NuGet no tiene avisos para NLayer ni SharpJaad.AAC. La app incluye .NET 10.0.16, la [actualización de seguridad de diciembre](https://github.com/dotnet/core/pull/10736).
- **Gradle:** el `gradle-wrapper.jar` es idéntico al oficial de la versión 8.14.3.
- **Binarios:** los métodos de `RadioEmblema.dll` en Android, Windows y Linux corresponden al código fuente o los genera el compilador.
- **Pruebas del proyecto:** pasan las 91, pero ninguna cubre los hallazgos 1, 3 y 4.

## Lo que no se ha comprobado

- **Repositorio de GitHub:** no tengo acceso, así que no he revisado su historial. Un secreto borrado en una versión antigua no aparecería en esta auditoría.
- **Dispositivos reales:** no se ha probado en un móvil, en Windows ni con un receptor USB. Esas partes se han revisado leyendo el código.
- **Plugin de Android compilado:** he leído su código Kotlin, pero no lo he recompilado para compararlo con los archivos AAR incluidos.
- **Godot y los decodificadores del sistema:** quedan fuera, porque son código de terceros.

## Orden de corrección recomendado

1. Corregir los hallazgos 1, 3 y 4, con una prueba automática para cada uno. Son cambios pequeños en dos archivos.
2. Crear la clave de publicación definitiva y repartir desde entonces solo APK de publicación (2 y 5). Habrá que desinstalar una última vez.
3. Decidir qué hacer con las direcciones de Radio-Browser (6), porque afecta a cuántas emisoras suenan.
4. Corregir los de gravedad baja, del 7 al 14, y actualizar SEGURIDAD.md.
