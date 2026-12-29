using System;
using System.Collections.Immutable;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Core.Models;

/// <summary>Formato del flujo de audio por Internet.</summary>
public enum StreamCodec : byte
{
    /// <summary>Desconocido: se detectará por cabeceras HTTP (Content-Type).</summary>
    Desconocido = 0,

    /// <summary>MPEG-1/2 Layer III.</summary>
    Mp3 = 1,

    /// <summary>AAC / HE-AAC (ADTS).</summary>
    Aac = 2,

    /// <summary>Ogg Vorbis u Ogg Opus.</summary>
    Ogg = 3,

    /// <summary>HTTP Live Streaming (lista .m3u8 con segmentos AAC/TS).</summary>
    Hls = 4,
}

/// <summary>Punto de acceso a un flujo de audio por Internet.</summary>
/// <param name="Url">URL absoluta HTTP/HTTPS del flujo.</param>
/// <param name="Codec">Formato declarado.</param>
/// <param name="BitrateKbps">Tasa de bits declarada en kbit/s (0 si se desconoce).</param>
/// <param name="IsCommunity">
/// La dirección procede de Radio-Browser, un catálogo que edita la comunidad, y no del catálogo integrado en la app.
/// </param>
public sealed record StreamEndpoint(Uri Url, StreamCodec Codec, int BitrateKbps, bool IsCommunity = false)
{
    /// <summary>Indica si la URL usa transporte cifrado (HTTPS).</summary>
    public bool IsSecure => Url.Scheme == Uri.UriSchemeHttps;
}

/// <summary>Frecuencia terrestre de una emisora en una zona concreta.</summary>
/// <param name="Band">Banda (FM u OM).</param>
/// <param name="Frequency">Frecuencia exacta.</param>
/// <param name="Province">Provincia del emisor.</param>
/// <param name="Locality">Localidad o zona de cobertura, si se conoce.</param>
public readonly record struct TerrestrialFrequency(RadioBand Band, Frequency Frequency, Province Province, string? Locality);

/// <summary>
/// Emisora de radio inmutable. Se crea una sola vez al cargar el catálogo; todas sus colecciones
/// son <see cref="ImmutableArray{T}"/> (estructuras que envuelven un array, sin coste al iterar).
/// </summary>
/// <remarks>
/// Los campos de filtrado (<see cref="Communities"/>, <see cref="Provinces"/>, <see cref="Genres"/>,
/// <see cref="Bands"/>) son máscaras de bits para que el repositorio pueda filtrar miles de emisoras
/// sin asignar memoria. <see cref="SearchKey"/> se precalcula normalizada (minúsculas, sin tildes).
/// </remarks>
public sealed class Station : IEquatable<Station>
{
    /// <summary>Crea una emisora validando sus invariantes.</summary>
    /// <param name="id">Identificador estable en minúsculas (p. ej. «cadena-ser»).</param>
    /// <param name="name">Nombre comercial visible.</param>
    /// <param name="scope">Ámbito de cobertura.</param>
    /// <param name="communities">Comunidades cubiertas (todas si es nacional).</param>
    /// <param name="provinces">Provincias cubiertas (todas si es nacional).</param>
    /// <param name="genres">Géneros.</param>
    /// <param name="streams">Flujos por Internet, en orden de preferencia.</param>
    /// <param name="frequencies">Frecuencias terrestres conocidas.</param>
    /// <param name="website">Web oficial, opcional.</param>
    /// <param name="network">Cadena o grupo al que pertenece (p. ej. «PRISA Radio»), opcional.</param>
    /// <exception cref="ArgumentException">Si el identificador o el nombre no son válidos.</exception>
    public Station(
        string id,
        string name,
        CoverageScope scope,
        CommunitySet communities,
        ProvinceSet provinces,
        StationGenre genres,
        ImmutableArray<StreamEndpoint> streams,
        ImmutableArray<TerrestrialFrequency> frequencies,
        Uri? website,
        string? network)
    {
        Guard.NotNullOrWhiteSpace(id, nameof(id));
        Guard.NotNullOrWhiteSpace(name, nameof(name));
        if (!IsValidId(id))
        {
            throw new ArgumentException($"Identificador de emisora no válido: «{id}». Use minúsculas, dígitos y guiones.", nameof(id));
        }

        Id = id;
        Name = name.Trim();
        Scope = scope;
        Communities = communities;
        Provinces = provinces;
        Genres = genres;
        Streams = streams.IsDefault ? ImmutableArray<StreamEndpoint>.Empty : streams;
        Frequencies = frequencies.IsDefault ? ImmutableArray<TerrestrialFrequency>.Empty : frequencies;
        Website = website;
        Network = string.IsNullOrWhiteSpace(network) ? null : network.Trim();
        SearchKey = TextNormalizer.NormalizeToString(Network is null ? Name : string.Concat(Name, " ", Network));
        PlaceKey = BuildPlaceKey(scope, communities, provinces, Frequencies);

        BandMask bands = BandMask.None;
        foreach (TerrestrialFrequency f in Frequencies)
        {
            bands |= f.Band == RadioBand.FM ? BandMask.FM : BandMask.AM;
        }

        Bands = bands;
    }

    /// <summary>Identificador estable (clave primaria del catálogo y de favoritos).</summary>
    public string Id { get; }

    /// <summary>Nombre comercial.</summary>
    public string Name { get; }

    /// <summary>Cadena o grupo empresarial, si se conoce.</summary>
    public string? Network { get; }

    /// <summary>Ámbito de cobertura.</summary>
    public CoverageScope Scope { get; }

    /// <summary>Comunidades autónomas cubiertas.</summary>
    public CommunitySet Communities { get; }

    /// <summary>Provincias cubiertas.</summary>
    public ProvinceSet Provinces { get; }

    /// <summary>Géneros de programación.</summary>
    public StationGenre Genres { get; }

    /// <summary>Bandas terrestres en las que emite (derivadas de <see cref="Frequencies"/>).</summary>
    public BandMask Bands { get; }

    /// <summary>Flujos por Internet, ordenados por preferencia.</summary>
    public ImmutableArray<StreamEndpoint> Streams { get; }

    /// <summary>Frecuencias terrestres conocidas.</summary>
    public ImmutableArray<TerrestrialFrequency> Frequencies { get; }

    /// <summary>Web oficial.</summary>
    public Uri? Website { get; }

    /// <summary>Clave de búsqueda normalizada (minúsculas, sin diacríticos, espacios simples).</summary>
    public string SearchKey { get; }

    /// <summary>
    /// Clave de búsqueda geográfica normalizada: localidades de las frecuencias conocidas y, en las emisoras
    /// autonómicas, provinciales y locales, los nombres de sus comunidades y provincias.
    /// </summary>
    /// <remarks>
    /// Va aparte de <see cref="SearchKey"/> porque esa clave identifica a la emisora al fusionar catálogos; aquí solo
    /// hay lugares. Las emisoras nacionales no incluyen las 52 provincias (aparecerían en cualquier búsqueda de
    /// lugar): solo las localidades donde se les conoce frecuencia. Se calcula una vez, al crear la emisora.
    /// </remarks>
    public string PlaceKey { get; }

    /// <summary>Indica si la emisora puede escucharse por Internet.</summary>
    public bool HasInternetStream => !Streams.IsEmpty;

    /// <summary>Indica si todas sus direcciones de Internet proceden de Radio-Browser (ver <see cref="StreamEndpoint.IsCommunity"/>).</summary>
    public bool HasOnlyCommunityStreams
    {
        get
        {
            foreach (StreamEndpoint endpoint in Streams)
            {
                if (!endpoint.IsCommunity)
                {
                    return false;
                }
            }

            return HasInternetStream;
        }
    }

    /// <summary>Indica si se conoce al menos una frecuencia terrestre (sintonizable por USB).</summary>
    public bool HasTerrestrialFrequency => !Frequencies.IsEmpty;

    /// <summary>
    /// Busca la frecuencia de la emisora en una provincia y banda concretas sin asignar memoria.
    /// </summary>
    /// <param name="province">Provincia del oyente.</param>
    /// <param name="band">Banda deseada.</param>
    /// <param name="frequency">Frecuencia encontrada.</param>
    /// <returns><c>true</c> si existe una frecuencia registrada para esa provincia y banda.</returns>
    public bool TryGetFrequency(Province province, RadioBand band, out Frequency frequency)
    {
        foreach (TerrestrialFrequency f in Frequencies)
        {
            if (f.Province == province && f.Band == band)
            {
                frequency = f.Frequency;
                return true;
            }
        }

        frequency = Frequency.Zero;
        return false;
    }

    /// <summary>
    /// Compone <see cref="PlaceKey"/>: nombres de lugar separados por espacios, normalizados y sin repetir.
    /// </summary>
    /// <param name="scope">Ámbito de la emisora.</param>
    /// <param name="communities">Comunidades cubiertas.</param>
    /// <param name="provinces">Provincias cubiertas.</param>
    /// <param name="frequencies">Frecuencias terrestres (aportan localidad y provincia del emisor).</param>
    /// <returns>Clave normalizada; cadena vacía si no hay ningún lugar que indexar.</returns>
    /// <remarks>Asigna memoria, pero solo se ejecuta una vez por emisora al cargar o fusionar el catálogo.</remarks>
    private static string BuildPlaceKey(CoverageScope scope, CommunitySet communities, ProvinceSet provinces, ImmutableArray<TerrestrialFrequency> frequencies)
    {
        var builder = new System.Text.StringBuilder(96);
        if (scope != CoverageScope.Nacional)
        {
            ProvinceSet covered = provinces.Union(GeoSpainValidator.GetProvinces(communities));
            foreach (AutonomousCommunity community in communities.Union(GeoSpainValidator.GetCommunities(provinces)))
            {
                AppendPlace(builder, GeoSpainValidator.GetDisplayName(community));
            }

            foreach (Province province in covered)
            {
                AppendPlace(builder, GeoSpainValidator.GetDisplayName(province));
            }
        }

        foreach (TerrestrialFrequency f in frequencies)
        {
            if (!string.IsNullOrWhiteSpace(f.Locality))
            {
                AppendPlace(builder, f.Locality);
            }

            if (f.Province != default)
            {
                AppendPlace(builder, GeoSpainValidator.GetDisplayName(f.Province));
            }
        }

        return builder.ToString();
    }

    /// <summary>Añade un nombre de lugar normalizado a la clave si todavía no figura como palabra completa.</summary>
    /// <param name="builder">Clave en construcción.</param>
    /// <param name="place">Nombre visible del lugar (p. ej. «Alicante/Alacant»).</param>
    private static void AppendPlace(System.Text.StringBuilder builder, string place)
    {
        string normalized = TextNormalizer.NormalizeToString(place);
        if (normalized.Length == 0)
        {
            return;
        }

        string current = builder.ToString();
        int at = current.IndexOf(normalized, StringComparison.Ordinal);
        while (at >= 0)
        {
            bool startsWord = at == 0 || current[at - 1] == ' ';
            int end = at + normalized.Length;
            bool endsWord = end == current.Length || current[end] == ' ';
            if (startsWord && endsWord)
            {
                return;
            }

            at = current.IndexOf(normalized, at + 1, StringComparison.Ordinal);
        }

        if (builder.Length > 0)
        {
            builder.Append(' ');
        }

        builder.Append(normalized);
    }

    /// <summary>Comprueba el formato de un identificador: [a-z0-9-], 2–64 caracteres, sin guion inicial/final.</summary>
    /// <param name="id">Identificador.</param>
    /// <returns><c>true</c> si es válido.</returns>
    public static bool IsValidId(ReadOnlySpan<char> id)
    {
        if (id.Length is < 2 or > 64 || id[0] == '-' || id[^1] == '-')
        {
            return false;
        }

        foreach (char c in id)
        {
            if (!(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc />
    public bool Equals(Station? other) => other is not null && string.Equals(Id, other.Id, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as Station);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Id);

    /// <inheritdoc />
    public override string ToString() => $"{Name} [{Id}]";
}
