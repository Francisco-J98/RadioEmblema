# Catálogo de emisoras (`assets/data/spain_stations.json`)

## Contenido actual (versión 2026.12.23.1)

72 emisoras. Todas las comunidades y ciudades autónomas y las 52 provincias tienen emisoras asignadas.

- **24 nacionales**: RNE (Radio Nacional, Clásica, Radio 3, Radio 5, Exterior), Cadena SER, LOS40, LOS40 Classic, LOS40 Urban, Cadena Dial, Radiolé, M80, COPE, Cadena 100, Rock FM, MegaStar, Onda Cero, Europa FM, Melodía FM, esRadio, KISS FM, Hit FM, Radio MARCA y Radio María.
- **26 autonómicas**: radiotelevisiones públicas (Canal Sur, Aragón Radio, RPA, IB3, Canarias Radio, CMM, 3Cat, Canal Extremadura, CRTVG, Onda Madrid, ORM, EITB, À Punt) y privadas regionales (RAC1, RAC105, Flaix FM, Ràdio Flaixbac), además de RNE Ràdio 4.
- **22 provinciales**: emisoras históricas de la Cadena SER en cada territorio, incluidas Ceuta y Melilla, y Radio Vitoria (EITB).

### Direcciones de Internet

| Dato | Cantidad |
|------|---------:|
| Emisoras con dirección de Internet | 37 |
| Emisoras sin dirección («Solo antena» hasta sincronizar) | 35 |
| Direcciones en total | 57 |
| Emisoras con al menos una dirección de reserva | 20 |
| Primera dirección en MP3 / HLS / AAC | 27 / 7 / 3 |

Las 35 sin dirección son 21 de las 22 provinciales (todas menos Radio Vitoria), 13 autonómicas (entre ellas Canal Sur Radio, Aragón Radio, IB3 Ràdio, Canarias Radio y À Punt Ràdio) y Radio María.

### Orden de las direcciones

El reproductor prueba las direcciones en el orden del archivo y recuerda la que funcionó mientras la app está abierta. Criterio al editar el catálogo:

1. Primero la dirección que se sabe que funciona.
2. Las MP3 o AAC directas, antes que las HLS.
3. Las demás, como reserva.

Las seis emisoras de RNE usan primero el MP3 directo de `dispatcher.rndfnk.com` y dejan de reserva el HLS de `rtvelivestream.rtve.es`. El servidor antiguo de RTVE (`rtvelivestream.akamaized.net`) está retirado, y una prueba impide que vuelva al catálogo.

## Qué está verificado y qué no

- **Estructura y geografía**: validadas automáticamente al cargar (códigos INE e ISO, ámbitos, rejilla de frecuencias).
- **Direcciones**: el entorno de desarrollo no llega a los servidores de las emisoras. Las que cambiaron en la 1.1.1 se contrastaron con la lista pública [TDTChannels](https://github.com/LaQuay/TDTChannels/blob/master/RADIO.md). El usuario ha confirmado que en la 1.1.2 suenan Rock FM y Radio Clásica; el resto no se ha comprobado una a una. La de Onda Madrid se reprodujo durante 30 s desde el entorno de compilación al preparar la 1.1.3.
- **Onda Madrid**: desde la 1.1.3 trae la dirección oficial (HLS con MP4 fragmentado, AAC de 48 kHz), tomada de TDTChannels. La que ofrece Radio-Browser con ese nombre es la de Onda Madrid Deportes y queda de reserva.
- **Frecuencias**: hay 378 (350 de FM y 28 de onda media) en 18 provincias. Ver el apartado siguiente. En modo USB, el escaneo detecta las emisoras reales y `SpainStationsRepo.FindByFrequency` las etiqueta cuando coinciden con el catálogo.

### Frecuencias locales

Proceden de las tablas por ciudad de [radiomap.eu](https://radiomap.eu/es/), consultadas el 23 de diciembre de 2026. Criterios:

- Solo las emisoras locales de cada ciudad. Se descartan las que la fuente marca como recepción lejana y las segundas programaciones («COPE Más», «SER+»).
- Una frecuencia por emisora, banda y provincia (la más baja de la tabla), porque el presentador traduce cada emisora a una sola frecuencia local.
- La localidad es la ciudad de la tabla, no el emplazamiento del emisor.
- Las emisoras provinciales de la SER no llevan frecuencia propia: la de su ciudad está en «Cadena SER».

| Ciudad | Provincia (INE) | FM | Onda media |
|--------|-----------------|---:|-----------:|
| A Coruña | 15 | 13 | 0 |
| Alicante | 03 | 18 | 2 |
| Barcelona | 08 | 26 | 4 |
| Bilbao | 48 | 21 | 1 |
| Córdoba | 14 | 16 | 2 |
| Las Palmas de Gran Canaria | 35 | 17 | 1 |
| Madrid | 28 | 21 | 4 |
| Murcia | 30 | 18 | 1 |
| Málaga | 29 | 19 | 0 |
| Oviedo | 33 | 17 | 1 |
| Palma | 07 | 23 | 2 |
| San Sebastián | 20 | 20 | 1 |
| Santa Cruz de Tenerife | 38 | 19 | 2 |
| Sevilla | 41 | 22 | 2 |
| Valencia | 46 | 20 | 1 |
| Valladolid | 47 | 19 | 1 |
| Vigo | 36 | 20 | 2 |
| Zaragoza | 50 | 21 | 1 |

Pendiente y dudoso:

- Las otras 34 provincias, Ceuta y Melilla no tienen frecuencias. No se han inventado.
- Tres frecuencias de onda media vienen del catálogo anterior y la fuente nueva no las lista: RNE en Madrid (585) y Barcelona (738) y la SER en Madrid (810). Pueden estar apagadas.
- No se ha medido ninguna con un receptor. Son datos de una fuente de aficionados, mantenida y con fecha, no de un registro oficial. El Ministerio publica las de RNE, pero sin indicar el programa de cada frecuencia.
- M80 Radio se queda sin frecuencia: la fuente ya no la lista en Madrid.
- La búsqueda por lugar usa estas localidades: al buscar «vigo» salen las nacionales con frecuencia conocida allí.

## Sincronización con Radio-Browser

`StationSyncService` descarga las emisoras con `countrycode=ES`. Se ejecuta al pulsar «Actualizar catálogo ahora» y, en segundo plano, al abrir la app si nunca se ha sincronizado o han pasado más de 7 días. La fusión (`SpainStationsRepo.Merge`) aplica estas reglas:

| Caso | Resultado |
|------|-----------|
| La emisora remota coincide en nombre con una integrada **sin** dirección | La integrada adopta las direcciones remotas |
| Coincide con una integrada **con** dirección | Las remotas se añaden detrás, como reserva (máximo 6 por emisora) |
| No coincide con ninguna | Se añade como emisora nueva con id `rb-…` |

La emisora integrada conserva siempre su nombre, clasificación y frecuencias.

### Caché

El resultado se guarda en `user://cache/spain_stations.json.gz` con la versión `<versión integrada>+sync-AAAAMMDD`. Si al arrancar la caché procede de un catálogo más antiguo que el integrado (`IsCacheOlderThan`), manda el integrado y de la caché se aprovechan las emisoras y direcciones añadidas. Por eso hay que **subir `version` cada vez que se edite el JSON**: si no, los usuarios con caché no verán el cambio.

## Esquema (versión 1)

```json
{
  "esquema": 1,
  "version": "AAAA.MM.DD",                // admite un sufijo si hay varias en un día: 2026.12.23.1
  "emisoras": [
    {
      "id": "cadena-ser",                     // [a-z0-9-], único, 2–64 caracteres
      "nombre": "Cadena SER",
      "cadena": "PRISA Radio",                // opcional
      "ambito": "nacional",                   // nacional | autonomico | provincial | local
      "comunidades": ["CT"],                  // ISO 3166-2:ES, obligatorio si es autonómica
      "provincias": ["08"],                   // INE, obligatorio si es provincial o local
      "generos": ["generalista", "deportes"],
      "web": "https://cadenaser.com/",
      "streams": [ { "url": "https://…", "codec": "mp3|aac|ogg|hls", "kbps": 64 } ],
      "frecuencias": [ { "banda": "FM|AM", "khz": 105400, "provincia": "28", "localidad": "Madrid" } ]
    }
  ]
}
```

- Las frecuencias van **siempre en kHz** (FM 105,4 MHz = `105400`; OM 810 kHz = `810`) para evitar decimales.
- En FM se aceptan canalizaciones de 50 kHz. En OM se exige la rejilla de 9 kHz desde 531 kHz.
- Géneros válidos: `generalista`, `informativa`, `deportes`, `exitos`, `musica-espanol`, `clasicos`, `rock`, `dance`, `urbana`, `flamenco`, `clasica`, `cultural`, `melodica`, `religiosa`, `lengua-cooficial`, `servicio-publico`, `alternativa` y `jazz`.
- Una emisora `local` puede no tener provincias («sin ubicar», típico de Radio-Browser): aparece en la búsqueda y en los listados generales, pero no en los filtros geográficos. Una `provincial` siempre necesita provincia.
- Una emisora inválida se descarta con una advertencia en español (`SpainStationsRepo.LastWarnings`) y el resto se carga con normalidad.
- El cargador acepta también el archivo comprimido con GZip (`.json.gz`), que es el formato de la caché de sincronización en `user://cache/`.
