using System;
using System.Collections.Generic;
using RadioEmblema.Core.Models;

namespace RadioEmblema.Core.Interfaces;

/// <summary>
/// Criterios de filtrado de emisoras. Estructura de solo lectura que se pasa por <c>in</c>;
/// todos los campos son opcionales y se combinan con AND.
/// </summary>
public readonly struct StationQuery
{
    /// <summary>Consulta vacía (devuelve todo el catálogo).</summary>
    public static readonly StationQuery All = default;

    /// <summary>Crea una consulta.</summary>
    /// <param name="community">Comunidad autónoma, o <c>null</c> para todas.</param>
    /// <param name="province">Provincia, o <c>null</c> para todas.</param>
    /// <param name="bands">Bandas requeridas (cualquiera de ellas); <see cref="BandMask.None"/> no filtra.</param>
    /// <param name="genres">Géneros (cualquiera de ellos); <see cref="StationGenre.Ninguno"/> no filtra.</param>
    /// <param name="scope">Ámbito exacto, o <c>null</c> para todos.</param>
    /// <param name="requireInternetStream">Solo emisoras escuchables por Internet.</param>
    /// <param name="requireFrequency">Solo emisoras con frecuencia terrestre conocida.</param>
    public StationQuery(
        AutonomousCommunity? community = null,
        Province? province = null,
        BandMask bands = BandMask.None,
        StationGenre genres = StationGenre.Ninguno,
        CoverageScope? scope = null,
        bool requireInternetStream = false,
        bool requireFrequency = false)
    {
        Community = community;
        Province = province;
        Bands = bands;
        Genres = genres;
        Scope = scope;
        RequireInternetStream = requireInternetStream;
        RequireFrequency = requireFrequency;
    }

    /// <summary>Comunidad autónoma a filtrar.</summary>
    public AutonomousCommunity? Community { get; }

    /// <summary>Provincia a filtrar.</summary>
    public Province? Province { get; }

    /// <summary>Bandas aceptadas.</summary>
    public BandMask Bands { get; }

    /// <summary>Géneros aceptados.</summary>
    public StationGenre Genres { get; }

    /// <summary>Ámbito exigido.</summary>
    public CoverageScope? Scope { get; }

    /// <summary>Exigir flujo por Internet.</summary>
    public bool RequireInternetStream { get; }

    /// <summary>Exigir frecuencia terrestre.</summary>
    public bool RequireFrequency { get; }
}

/// <summary>Origen del catálogo cargado.</summary>
public enum CatalogOrigin : byte
{
    /// <summary>Base de datos embebida en el APK.</summary>
    Embebido = 0,

    /// <summary>Caché local validada de una sincronización previa.</summary>
    Cache = 1,

    /// <summary>Sincronización en vivo con la API abierta.</summary>
    Remoto = 2,
}

/// <summary>
/// Repositorio de emisoras. Las consultas escriben índices en un <see cref="Span{T}"/> aportado por
/// el llamante (p. ej. <c>stackalloc</c> o <c>ArrayPool</c>), de modo que filtrar no genera basura.
/// </summary>
/// <remarks>Implementaciones thread-safe: el catálogo se sustituye atómicamente como instantánea inmutable.</remarks>
public interface IStationRepository
{
    /// <summary>Número de emisoras del catálogo activo.</summary>
    int Count { get; }

    /// <summary>Origen del catálogo activo.</summary>
    CatalogOrigin Origin { get; }

    /// <summary>Emisora por índice dentro de la instantánea activa.</summary>
    /// <param name="index">Índice entre 0 y <see cref="Count"/> − 1.</param>
    /// <returns>La emisora.</returns>
    Station this[int index] { get; }

    /// <summary>Busca una emisora por identificador (O(1)).</summary>
    /// <param name="id">Identificador.</param>
    /// <param name="station">Emisora encontrada.</param>
    /// <returns><c>true</c> si existe.</returns>
    bool TryGetById(string id, out Station? station);

    /// <summary>Filtra el catálogo y escribe los índices coincidentes en <paramref name="results"/>.</summary>
    /// <param name="query">Criterios.</param>
    /// <param name="results">Destino de índices; si es pequeño se truncan los resultados.</param>
    /// <returns>Número de índices escritos.</returns>
    int Filter(in StationQuery query, Span<int> results);

    /// <summary>
    /// Búsqueda instantánea insensible a mayúsculas y tildes sobre nombre, cadena y lugar (ciudad, provincia o
    /// comunidad autónoma), combinada con un filtro. Las coincidencias por nombre van antes que las de lugar y, dentro
    /// de las primeras, las de prefijo de palabra antes que las internas.
    /// </summary>
    /// <param name="text">Texto escrito por el usuario.</param>
    /// <param name="query">Filtro adicional.</param>
    /// <param name="results">Destino de índices.</param>
    /// <returns>Número de índices escritos.</returns>
    int Search(ReadOnlySpan<char> text, in StationQuery query, Span<int> results);

    /// <summary>
    /// Fusiona emisoras procedentes de una fuente remota (sincronización). Las emisoras locales tienen
    /// prioridad; las remotas se añaden si no duplican el nombre normalizado de una existente.
    /// </summary>
    /// <param name="remote">Emisoras remotas ya validadas.</param>
    /// <param name="origin">Origen que se registrará.</param>
    /// <returns>Número de emisoras añadidas o actualizadas.</returns>
    int Merge(IEnumerable<Station> remote, CatalogOrigin origin);
}
