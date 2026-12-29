using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using RadioEmblema.Core.Events;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Data;

/// <summary>
/// Repositorio de emisoras de toda España (Península, Baleares, Canarias, Ceuta y Melilla).
/// </summary>
/// <remarks>
/// <para><b>Concurrencia:</b> el catálogo vive en una instantánea inmutable (<see cref="CatalogSnapshot"/>) que
/// se sustituye atómicamente con <see cref="Volatile"/>. Los lectores nunca bloquean y ven siempre un
/// catálogo coherente, aunque una sincronización en segundo plano lo esté reemplazando.</para>
/// <para><b>Memoria:</b> <see cref="Filter"/> y <see cref="Search"/> escriben índices en un búfer del llamante
/// y no asignan. Construir una instantánea sí asigna (solo en carga o sincronización).</para>
/// <para><b>Orden:</b> las emisoras se ordenan alfabéticamente (clave normalizada) al construir la instantánea,
/// así que los resultados de filtrado ya salen ordenados sin coste adicional.</para>
/// </remarks>
public sealed class SpainStationsRepo : IStationRepository
{
    private CatalogSnapshot _snapshot;

    /// <summary>Crea el repositorio vacío. Cárguelo con <see cref="LoadEmbedded(ReadOnlySpan{byte})"/>.</summary>
    public SpainStationsRepo()
    {
        _snapshot = CatalogSnapshot.Create(ImmutableArray<Station>.Empty, CatalogOrigin.Embebido);
    }

    /// <summary>Versión de datos del último catálogo cargado.</summary>
    public string DataVersion { get; private set; } = "sin cargar";

    /// <summary>Advertencias de validación de la última carga.</summary>
    public ImmutableArray<string> LastWarnings { get; private set; } = ImmutableArray<string>.Empty;

    /// <inheritdoc />
    public int Count => Volatile.Read(ref _snapshot).Stations.Length;

    /// <inheritdoc />
    public CatalogOrigin Origin => Volatile.Read(ref _snapshot).Origin;

    /// <inheritdoc />
    public Station this[int index] => Volatile.Read(ref _snapshot).Stations[index];

    /// <summary>Vista de solo lectura de todas las emisoras de la instantánea activa (orden alfabético).</summary>
    public ReadOnlySpan<Station> All => Volatile.Read(ref _snapshot).Stations;

    /// <summary>
    /// Carga el catálogo embebido (JSON o JSON.gz). Sustituye cualquier catálogo previo y publica
    /// <see cref="CatalogUpdatedEvent"/>.
    /// </summary>
    /// <param name="data">Bytes del archivo.</param>
    /// <returns>Número de emisoras cargadas.</returns>
    /// <exception cref="StationCatalogException">Si el documento no es válido.</exception>
    public int LoadEmbedded(ReadOnlySpan<byte> data) => Load(StationCatalogParser.Parse(data), CatalogOrigin.Embebido);

    /// <summary>Carga el catálogo desde un flujo (embebido o caché).</summary>
    /// <param name="stream">Flujo.</param>
    /// <param name="origin">Origen que se registrará.</param>
    /// <returns>Número de emisoras cargadas.</returns>
    /// <exception cref="StationCatalogException">Si el documento no es válido.</exception>
    public int Load(Stream stream, CatalogOrigin origin) => Load(StationCatalogParser.Parse(stream), origin);

    /// <summary>
    /// Intenta cargar la caché validada; si falla, carga el respaldo embebido (que nunca debería fallar).
    /// </summary>
    /// <param name="cache">Bytes de la caché, o vacío si no existe.</param>
    /// <param name="embedded">Bytes del catálogo embebido.</param>
    /// <returns>Origen finalmente cargado.</returns>
    /// <exception cref="StationCatalogException">Solo si también el catálogo embebido es inválido.</exception>
    public CatalogOrigin LoadWithFallback(ReadOnlySpan<byte> cache, ReadOnlySpan<byte> embedded)
    {
        if (!cache.IsEmpty)
        {
            try
            {
                StationCatalogParseResult cached = StationCatalogParser.Parse(cache);
                if (!cached.Stations.IsEmpty)
                {
                    // Una caché creada a partir de un catálogo integrado más antiguo conserva direcciones que la
                    // actualización de la app ya ha corregido: manda el integrado y de la caché solo se aprovechan
                    // las emisoras añadidas por la sincronización.
                    StationCatalogParseResult? bundled = TryParseEmbedded(embedded);
                    if (bundled is not null && IsCacheOlderThan(cached.Version, bundled.Version))
                    {
                        Load(bundled, CatalogOrigin.Embebido);
                        Merge(cached.Stations, CatalogOrigin.Cache);
                        return CatalogOrigin.Cache;
                    }

                    Load(cached, CatalogOrigin.Cache);
                    return CatalogOrigin.Cache;
                }
            }
            catch (StationCatalogException ex)
            {
                EventBus.Post(new ErrorRaisedEvent(ErrorCode.CatalogoInvalido, "La caché de emisoras estaba dañada; se usa el catálogo integrado.", ex));
            }
        }

        LoadEmbedded(embedded);
        return CatalogOrigin.Embebido;
    }

    /// <summary>Analiza el catálogo integrado sin lanzar: si falta o es inválido, la caché válida sigue sirviendo.</summary>
    /// <param name="embedded">Bytes del catálogo integrado (puede estar vacío).</param>
    /// <returns>El resultado, o <c>null</c> si no se pudo analizar.</returns>
    private static StationCatalogParseResult? TryParseEmbedded(ReadOnlySpan<byte> embedded)
    {
        if (embedded.IsEmpty)
        {
            return null;
        }

        try
        {
            return StationCatalogParser.Parse(embedded);
        }
        catch (StationCatalogException)
        {
            return null;
        }
    }

    /// <summary>
    /// Indica si una caché procede de un catálogo integrado anterior al actual. La versión de la caché tiene la
    /// forma «AAAA.MM.DD+sync-AAAAMMDD»; solo se compara la parte anterior al «+», que es la del catálogo integrado
    /// del que partió.
    /// </summary>
    /// <param name="cacheVersion">Versión declarada por la caché.</param>
    /// <param name="embeddedVersion">Versión del catálogo integrado en la app.</param>
    /// <returns><c>true</c> si la caché es más antigua. Complejidad O(n) en la longitud de las cadenas; sin asignaciones.</returns>
    public static bool IsCacheOlderThan(string cacheVersion, string embeddedVersion)
    {
        ArgumentNullException.ThrowIfNull(cacheVersion);
        ArgumentNullException.ThrowIfNull(embeddedVersion);
        ReadOnlySpan<char> cacheBase = cacheVersion.AsSpan();
        int plus = cacheBase.IndexOf('+');
        if (plus >= 0)
        {
            cacheBase = cacheBase[..plus];
        }

        return cacheBase.Length > 0 && char.IsAsciiDigit(cacheBase[0])
            && embeddedVersion.Length > 0 && char.IsAsciiDigit(embeddedVersion[0])
            && cacheBase.CompareTo(embeddedVersion.AsSpan(), StringComparison.Ordinal) < 0;
    }

    /// <inheritdoc />
    public bool TryGetById(string id, out Station? station)
    {
        CatalogSnapshot snapshot = Volatile.Read(ref _snapshot);
        if (id is not null && snapshot.IndexById.TryGetValue(id, out int index))
        {
            station = snapshot.Stations[index];
            return true;
        }

        station = null;
        return false;
    }

    /// <summary>Obtiene la posición de una emisora en el catálogo vigente (O(1)).</summary>
    /// <param name="id">Identificador.</param>
    /// <param name="index">Posición, válida para el indizador mientras no cambie el catálogo.</param>
    /// <returns><c>true</c> si existe.</returns>
    public bool TryGetIndex(string id, out int index)
    {
        index = -1;
        return id is not null && Volatile.Read(ref _snapshot).IndexById.TryGetValue(id, out index);
    }

    /// <summary>
    /// Reúne las emisoras con frecuencia conocida en una banda y provincia, ordenadas por frecuencia: son las
    /// marcas del dial analógico y la lista que recorre el escaneo en modo Internet. Sin asignaciones.
    /// </summary>
    /// <param name="band">Banda.</param>
    /// <param name="province">Provincia del oyente.</param>
    /// <param name="results">Destino.</param>
    /// <returns>Número de marcas escritas (ordenadas de menor a mayor frecuencia).</returns>
    /// <remarks>Coste O(n·f + k²) con k marcas (k es pequeño: decenas por provincia).</remarks>
    public int CollectDialMarks(RadioBand band, Province province, Span<DialMark> results)
    {
        Station[] stations = Volatile.Read(ref _snapshot).Stations;
        int written = 0;
        for (int i = 0; i < stations.Length && written < results.Length; i++)
        {
            foreach (TerrestrialFrequency f in stations[i].Frequencies)
            {
                if (f.Band == band && f.Province == province && written < results.Length)
                {
                    results[written++] = new DialMark(f.Frequency, i);
                }
            }
        }

        // Inserción: k pequeño y estable (a igual frecuencia se respeta el orden del catálogo).
        for (int i = 1; i < written; i++)
        {
            DialMark key = results[i];
            int j = i - 1;
            while (j >= 0 && results[j].Frequency.Hertz > key.Frequency.Hertz)
            {
                results[j + 1] = results[j];
                j--;
            }

            results[j + 1] = key;
        }

        return written;
    }

    /// <inheritdoc />
    public int Filter(in StationQuery query, Span<int> results)
    {
        CatalogSnapshot snapshot = Volatile.Read(ref _snapshot);
        Station[] stations = snapshot.Stations;
        int written = 0;
        for (int i = 0; i < stations.Length && written < results.Length; i++)
        {
            if (Matches(stations[i], in query))
            {
                results[written++] = i;
            }
        }

        return written;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Coste O(5·n·m) en el peor caso (n emisoras, m longitud de clave): se hacen hasta cuatro pasadas, una por
    /// nivel de relevancia sobre nombre y cadena (exacta, prefijo, inicio de palabra, interna), y una quinta sobre
    /// <see cref="Station.PlaceKey"/> (ciudad, provincia o comunidad) con las emisoras que no coincidieron por
    /// nombre. Así los resultados salen ordenados por relevancia y alfabéticamente dentro de cada nivel sin asignar
    /// memoria ni ordenar.
    /// </remarks>
    public int Search(ReadOnlySpan<char> text, in StationQuery query, Span<int> results)
    {
        Span<char> buffer = stackalloc char[TextNormalizer.MaxQueryLength];
        ReadOnlySpan<char> truncated = text.Length > TextNormalizer.MaxQueryLength ? text[..TextNormalizer.MaxQueryLength] : text;
        ReadOnlySpan<char> needle = buffer[..TextNormalizer.Normalize(truncated, buffer)];
        if (needle.IsEmpty)
        {
            return Filter(in query, results);
        }

        Station[] stations = Volatile.Read(ref _snapshot).Stations;
        int written = 0;
        for (int level = 3; level >= 0 && written < results.Length; level--)
        {
            for (int i = 0; i < stations.Length && written < results.Length; i++)
            {
                Station s = stations[i];
                if (Matches(s, in query) && TextNormalizer.MatchScore(s.SearchKey, needle) == level)
                {
                    results[written++] = i;
                }
            }
        }

        // Pasada geográfica: emisoras que no coinciden por nombre ni cadena pero sí por ciudad, provincia o comunidad
        // (inicio de palabra como mínimo, para que «leon» no encuentre lugares que solo lo contienen dentro).
        for (int i = 0; i < stations.Length && written < results.Length; i++)
        {
            Station s = stations[i];
            if (Matches(s, in query) && s.PlaceKey.Length > 0
                && TextNormalizer.MatchScore(s.SearchKey, needle) < 0
                && TextNormalizer.MatchScore(s.PlaceKey, needle) >= 1)
            {
                results[written++] = i;
            }
        }

        return written;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Regla de fusión: una emisora remota cuyo nombre normalizado (con o sin cadena) coincide con una local no se duplica; si la
    /// local no tenía flujo por Internet, adopta los flujos de la remota conservando su clasificación y
    /// frecuencias (datos locales verificados). Devuelve emisoras añadidas + actualizadas. Toda dirección que entra por
    /// aquí queda marcada con <see cref="StreamEndpoint.IsCommunity"/>: la coincidencia es solo por nombre y cualquiera
    /// puede editar Radio-Browser, así que la interfaz indica su origen.
    /// </remarks>
    public int Merge(IEnumerable<Station> remote, CatalogOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(remote);
        CatalogSnapshot current = Volatile.Read(ref _snapshot);
        var stations = new List<Station>(current.Stations);
        var ids = new HashSet<string>(current.IndexById.Keys, StringComparer.Ordinal);
        var byName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < stations.Count; i++)
        {
            byName.TryAdd(stations[i].SearchKey, i);
            byName.TryAdd(TextNormalizer.NormalizeToString(stations[i].Name), i);
        }

        int changed = 0;
        foreach (Station s in remote)
        {
            if (s is null || ids.Contains(s.Id))
            {
                continue;
            }

            if (byName.TryGetValue(s.SearchKey, out int existingIndex)
                || byName.TryGetValue(TextNormalizer.NormalizeToString(s.Name), out existingIndex))
            {
                Station local = stations[existingIndex];
                if (!local.HasInternetStream && s.HasInternetStream)
                {
                    stations[existingIndex] = new Station(
                        local.Id, local.Name, local.Scope, local.Communities, local.Provinces,
                        local.Genres == StationGenre.Ninguno ? s.Genres : local.Genres,
                        MarkCommunity(s.Streams), local.Frequencies, local.Website ?? s.Website, local.Network);
                    changed++;
                }
                else if (local.HasInternetStream && s.HasInternetStream
                    && TryAppendReserveStreams(local.Streams, s.Streams, out ImmutableArray<StreamEndpoint> merged))
                {
                    // La emisora local conserva sus direcciones en cabeza; las remotas quedan de reserva por si
                    // el servidor integrado deja de responder (el reproductor pasa solo a la siguiente).
                    stations[existingIndex] = new Station(
                        local.Id, local.Name, local.Scope, local.Communities, local.Provinces, local.Genres,
                        merged, local.Frequencies, local.Website, local.Network);
                    changed++;
                }

                continue;
            }

            ids.Add(s.Id);
            byName.TryAdd(s.SearchKey, stations.Count);
            byName.TryAdd(TextNormalizer.NormalizeToString(s.Name), stations.Count);
            stations.Add(s.HasInternetStream && !s.HasOnlyCommunityStreams
                ? new Station(s.Id, s.Name, s.Scope, s.Communities, s.Provinces, s.Genres, MarkCommunity(s.Streams), s.Frequencies, s.Website, s.Network)
                : s);
            changed++;
        }

        if (changed > 0 || current.Origin != origin)
        {
            Publish(CatalogSnapshot.Create(stations.ToImmutableArray(), origin), 0);
        }

        return changed;
    }

    private static ImmutableArray<StreamEndpoint> MarkCommunity(ImmutableArray<StreamEndpoint> streams)
    {
        var builder = ImmutableArray.CreateBuilder<StreamEndpoint>(streams.Length);
        foreach (StreamEndpoint endpoint in streams)
        {
            builder.Add(endpoint with { IsCommunity = true });
        }

        return builder.MoveToImmutable();
    }

    /// <summary>Máximo de direcciones por emisora tras añadir las de reserva.</summary>
    public const int MaxStreamsPerStation = 6;

    /// <summary>
    /// Añade a las direcciones locales las remotas que no estén ya (comparando la URL), hasta
    /// <see cref="MaxStreamsPerStation"/>.
    /// </summary>
    /// <param name="local">Direcciones de la emisora integrada (se conservan primero y en su orden).</param>
    /// <param name="remote">Direcciones de la emisora remota equivalente.</param>
    /// <param name="merged">Resultado, si se añadió alguna.</param>
    /// <returns><c>true</c> si hay direcciones nuevas. Complejidad O(n·m) con n, m ≤ 6.</returns>
    private static bool TryAppendReserveStreams(ImmutableArray<StreamEndpoint> local, ImmutableArray<StreamEndpoint> remote, out ImmutableArray<StreamEndpoint> merged)
    {
        merged = local;
        ImmutableArray<StreamEndpoint>.Builder? builder = null;
        foreach (StreamEndpoint candidate in remote)
        {
            int count = builder?.Count ?? local.Length;
            if (count >= MaxStreamsPerStation)
            {
                break;
            }

            bool known = false;
            for (int i = 0; i < count && !known; i++)
            {
                StreamEndpoint existing = builder is null ? local[i] : builder[i];
                known = Uri.Compare(existing.Url, candidate.Url, UriComponents.HttpRequestUrl, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) == 0;
            }

            if (!known)
            {
                if (builder is null)
                {
                    builder = ImmutableArray.CreateBuilder<StreamEndpoint>(MaxStreamsPerStation);
                    builder.AddRange(local);
                }

                builder.Add(candidate with { IsCommunity = true });
            }
        }

        if (builder is null)
        {
            return false;
        }

        merged = builder.ToImmutable();
        return true;
    }

    /// <summary>Cuenta emisoras por comunidad (para la vista de exploración por regiones). Sin asignaciones.</summary>
    /// <param name="counts">Destino de longitud ≥ 19, indexado por <see cref="AutonomousCommunity"/>.</param>
    public void CountByCommunity(Span<int> counts)
    {
        Guard.MinLength(counts.Length, CommunitySet.CommunityCount, nameof(counts));
        counts[..CommunitySet.CommunityCount].Clear();
        foreach (Station s in Volatile.Read(ref _snapshot).Stations)
        {
            foreach (AutonomousCommunity c in s.Communities)
            {
                counts[(int)c]++;
            }
        }
    }

    /// <summary>
    /// Busca la emisora del catálogo que emite en una frecuencia y provincia (para etiquetar el dial en modo USB).
    /// </summary>
    /// <param name="band">Banda.</param>
    /// <param name="frequency">Frecuencia sintonizada.</param>
    /// <param name="province">Provincia del oyente.</param>
    /// <param name="toleranceHz">Tolerancia (p. ej. 50 kHz en FM).</param>
    /// <returns>La emisora o <c>null</c>.</returns>
    public Station? FindByFrequency(RadioBand band, Frequency frequency, Province province, long toleranceHz = 0)
    {
        foreach (Station s in Volatile.Read(ref _snapshot).Stations)
        {
            foreach (TerrestrialFrequency f in s.Frequencies)
            {
                if (f.Band == band && f.Province == province && Math.Abs(f.Frequency.Hertz - frequency.Hertz) <= toleranceHz)
                {
                    return s;
                }
            }
        }

        return null;
    }

    private int Load(StationCatalogParseResult result, CatalogOrigin origin)
    {
        if (result.Stations.IsEmpty)
        {
            throw new StationCatalogException("El catálogo no contiene ninguna emisora válida.");
        }

        DataVersion = result.Version;
        LastWarnings = result.Warnings;
        Publish(CatalogSnapshot.Create(result.Stations, origin), result.Warnings.Length);
        return result.Stations.Length;
    }

    private void Publish(CatalogSnapshot snapshot, int warnings)
    {
        Volatile.Write(ref _snapshot, snapshot);
        EventBus.Post(new CatalogUpdatedEvent(snapshot.Stations.Length, snapshot.Origin, warnings));
    }

    private static bool Matches(Station s, in StationQuery q)
    {
        if (q.Community is { } community && !s.Communities.Contains(community))
        {
            return false;
        }

        if (q.Province is { } province && !s.Provinces.Contains(province))
        {
            return false;
        }

        if (q.Bands != BandMask.None && (s.Bands & q.Bands) == 0)
        {
            return false;
        }

        if (q.Genres != StationGenre.Ninguno && (s.Genres & q.Genres) == 0)
        {
            return false;
        }

        if (q.Scope is { } scope && s.Scope != scope)
        {
            return false;
        }

        if (q.RequireInternetStream && !s.HasInternetStream)
        {
            return false;
        }

        return !q.RequireFrequency || s.HasTerrestrialFrequency;
    }

    /// <summary>Instantánea inmutable del catálogo con su índice por identificador.</summary>
    private sealed class CatalogSnapshot
    {
        private CatalogSnapshot(Station[] stations, Dictionary<string, int> indexById, CatalogOrigin origin)
        {
            Stations = stations;
            IndexById = indexById;
            Origin = origin;
        }

        public Station[] Stations { get; }

        public Dictionary<string, int> IndexById { get; }

        public CatalogOrigin Origin { get; }

        public static CatalogSnapshot Create(ImmutableArray<Station> source, CatalogOrigin origin)
        {
            Station[] stations = source.IsDefaultOrEmpty ? Array.Empty<Station>() : source.AsSpan().ToArray();
            Array.Sort(stations, static (a, b) =>
            {
                int byName = string.CompareOrdinal(a.SearchKey, b.SearchKey);
                return byName != 0 ? byName : string.CompareOrdinal(a.Id, b.Id);
            });

            var index = new Dictionary<string, int>(stations.Length, StringComparer.Ordinal);
            for (int i = 0; i < stations.Length; i++)
            {
                index.TryAdd(stations[i].Id, i);
            }

            return new CatalogSnapshot(stations, index, origin);
        }
    }
}

/// <summary>Marca del dial: una emisora en una frecuencia concreta.</summary>
/// <param name="Frequency">Frecuencia de emisión.</param>
/// <param name="StationIndex">Posición de la emisora en el catálogo.</param>
public readonly record struct DialMark(Frequency Frequency, int StationIndex);
