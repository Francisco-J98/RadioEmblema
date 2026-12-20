# Catálogo de emisoras (`assets/data/spain_stations.json`)

## Contenido actual (versión 2026.12.19)

72 emisoras. Todas las comunidades y ciudades autónomas y las 52 provincias tienen emisoras asignadas.

- **24 nacionales**: RNE (Radio Nacional, Clásica, Radio 3, Radio 5, Exterior), Cadena SER, LOS40, LOS40 Classic, LOS40 Urban, Cadena Dial, Radiolé, M80, COPE, Cadena 100, Rock FM, MegaStar, Onda Cero, Europa FM, Melodía FM, esRadio, KISS FM, Hit FM, Radio MARCA y Radio María.
- **26 autonómicas**: radiotelevisiones públicas (Canal Sur, Aragón Radio, RPA, IB3, Canarias Radio, CMM, 3Cat, Canal Extremadura, CRTVG, Onda Madrid, ORM, EITB, À Punt) y privadas regionales (RAC1, RAC105, Flaix FM, Ràdio Flaixbac), además de RNE Ràdio 4.
- **22 provinciales**: emisoras históricas de la Cadena SER en cada territorio, incluidas Ceuta y Melilla, y Radio Vitoria (EITB).

## Qué está verificado y qué no

- **Estructura y geografía**: validadas automáticamente al cargar (códigos INE e ISO, ámbitos, rejilla de frecuencias).
- **URLs de flujo**: son las URLs públicas conocidas de cada emisora, pero **no se han podido comprobar desde el entorno de desarrollo** porque la red estaba restringida. Las emisoras cambian sus URLs con frecuencia. Por eso el diseño trata este archivo como respaldo, y la sincronización con Radio-Browser de la Fase 2 refresca las URLs y añade las emisoras locales.
- **Frecuencias**: solo se han incluido las de Madrid y Barcelona de las que hay certeza razonable (28 frecuencias). No se han inventado frecuencias para el resto. En modo USB, el escaneo de la banda (Fase 2/3) detecta las emisoras reales, y `SpainStationsRepo.FindByFrequency` las etiqueta cuando coinciden con el catálogo.
- Las emisoras sin flujo (`streams: []`) quedan en el catálogo con su clasificación y se completan en la sincronización.

## Esquema (versión 1)

```json
{
  "esquema": 1,
  "version": "AAAA.MM.DD",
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
