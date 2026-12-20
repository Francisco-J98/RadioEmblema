# Historial de versiones

| Versión | Código Android | Cambios |
|---------|----------------|---------|
| 1.0.7 | 8 | **Windows:** corregido el identificador de interfaz `IID_IMFTransform` en `MediaFoundationDecoder`. Estaba mal escrito y Windows rechazaba el decodificador MP3/AAC con `0x80004002` (E_NOINTERFACE). También se corrigen los indicadores de `MFTEnumEx`: ahora son `SYNCMFT \| LOCALMFT \| SORTANDFILTER` (antes era el indicador de solo hardware). Android no cambia. |
| 1.0.6 | 7 | Windows: creación directa del decodificador de Microsoft por CLSID, con la enumeración como alternativa, y nombres en español de los HRESULT en los mensajes y el registro. |
| 1.0.5 | 6 | Windows: apartamento COM multihilo propio (hilo dedicado si Godot ya inicializó COM en otro modo) y tres variantes del tipo de entrada. |
| 1.0.4 | 5 | Proyecto listo para Windows y Linux: preset de Linux y scripts `exportar.sh` y `exportar.ps1`. Se corrige un cierre al arrancar en escritorio (`CultureNotFoundException`) con `SpanishFormat`. |
| 1.0.3 | 4 | Android 13/14 (One UI 6.1, Galaxy A13 y Tab A8): la app se quedaba en la pantalla de inicio. El permiso de notificaciones ahora se pide 1,5 s después del primer fotograma. Se añaden el registro de arranque por pasos y la pantalla de fallo. |
| 1.0.2 | 3 | Pantalla de inicio con el icono de la app sobre `#111418` en lugar del logotipo de Godot. Renderizador *Compatibilidad* en todas las plataformas. |
| 1.0.1 | 2 | Compatibilidad con móviles de 32 bits (`armeabi-v7a`) además de 64 bits, con las librerías nativas comprimidas. |
| 1.0.0 | 1 | Primera versión completa: fases 1 a 5. |

Comprobado por el usuario: 1.0.3 y 1.0.4 en Galaxy A8, Tab A9+ y S25 Ultra.
