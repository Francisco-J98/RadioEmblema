using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Data;

/// <summary>Resultado de analizar un catálogo: emisoras válidas y advertencias de las descartadas.</summary>
/// <param name="Stations">Emisoras válidas, en el orden del documento.</param>
/// <param name="Warnings">Mensajes en español de cada entrada descartada o corregida.</param>
/// <param name="Version">Versión declarada de los datos.</param>
public sealed record StationCatalogParseResult(ImmutableArray<Station> Stations, ImmutableArray<string> Warnings, string Version);

/// <summary>
/// Convierte el JSON del catálogo en modelos <see cref="Station"/> inmutables con validación estricta.
/// Una entrada inválida se descarta con advertencia; nunca tumba la carga completa (respaldo infalible).
/// </summary>
/// <remarks>
/// Admite JSON plano o comprimido con GZip (detectado por los bytes mágicos 1F 8B). Coste O(n) en el
/// tamaño del documento. Asigna memoria (solo en carga, fuera de rutas críticas).
/// </remarks>
public static class StationCatalogParser
{
    /// <summary>Versión de esquema soportada.</summary>
    public const int SupportedSchema = 1;

    /// <summary>Tamaño máximo aceptado del catálogo descomprimido (protección ante datos maliciosos).</summary>
    public const int MaxDocumentBytes = 32 * 1024 * 1024;

    /// <summary>Frecuencia máxima que se interpreta (1 GHz): por encima, el dato está dañado y su conversión a Hz podría desbordar.</summary>
    private const long MaxKhz = 1_000_000;

    private static readonly Dictionary<string, StationGenre> GenreKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["generalista"] = StationGenre.Generalista,
        ["informativa"] = StationGenre.Informativa,
        ["deportes"] = StationGenre.Deportes,
        ["exitos"] = StationGenre.Exitos,
        ["musica-espanol"] = StationGenre.MusicaEnEspanol,
        ["clasicos"] = StationGenre.Clasicos,
        ["rock"] = StationGenre.Rock,
        ["dance"] = StationGenre.Dance,
        ["urbana"] = StationGenre.Urbana,
        ["flamenco"] = StationGenre.Flamenco,
        ["clasica"] = StationGenre.Clasica,
        ["cultural"] = StationGenre.Cultural,
        ["melodica"] = StationGenre.Melodica,
        ["religiosa"] = StationGenre.Religiosa,
        ["lengua-cooficial"] = StationGenre.LenguaCooficial,
        ["servicio-publico"] = StationGenre.ServicioPublico,
        ["alternativa"] = StationGenre.Alternativa,
        ["jazz"] = StationGenre.Jazz,
    };

    /// <summary>Analiza un catálogo desde bytes (JSON UTF-8 o GZip).</summary>
    /// <param name="data">Contenido del archivo.</param>
    /// <returns>Resultado con emisoras y advertencias.</returns>
    /// <exception cref="StationCatalogException">Si el documento no es JSON válido o el esquema no es compatible.</exception>
    public static StationCatalogParseResult Parse(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            throw new StationCatalogException("El catálogo de emisoras está vacío.");
        }

        if (data.Length >= 2 && data[0] == 0x1F && data[1] == 0x8B)
        {
            return ParseUtf8(Decompress(data));
        }

        if (data.Length > MaxDocumentBytes)
        {
            throw new StationCatalogException("El catálogo de emisoras supera el tamaño máximo permitido.");
        }

        return ParseUtf8(data);
    }

    /// <summary>Analiza un catálogo desde un flujo (se lee por completo).</summary>
    /// <param name="stream">Flujo legible.</param>
    /// <returns>Resultado.</returns>
    /// <exception cref="StationCatalogException">Si no se puede leer o validar.</exception>
    public static StationCatalogParseResult Parse(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var buffer = new MemoryStream();
        try
        {
            CopyBounded(stream, buffer);
        }
        catch (IOException ex)
        {
            throw new StationCatalogException("No se pudo leer el catálogo de emisoras.", ex);
        }

        return Parse(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
    }

    /// <summary>Obtiene la clave JSON de un género individual.</summary>
    /// <param name="genre">Una sola bandera.</param>
    /// <param name="key">Clave («rock», «servicio-publico»…).</param>
    /// <returns><c>true</c> si existe.</returns>
    public static bool TryGetGenreKey(StationGenre genre, out string? key)
    {
        foreach (KeyValuePair<string, StationGenre> pair in GenreKeys)
        {
            if (pair.Value == genre)
            {
                key = pair.Key;
                return true;
            }
        }

        key = null;
        return false;
    }

    /// <summary>Convierte una clave de género del JSON a su bandera.</summary>
    /// <param name="key">Clave («rock», «servicio-publico»…).</param>
    /// <param name="genre">Bandera resultante.</param>
    /// <returns><c>true</c> si la clave existe.</returns>
    public static bool TryParseGenre(string key, out StationGenre genre) => GenreKeys.TryGetValue(key, out genre);

    private static StationCatalogParseResult ParseUtf8(ReadOnlySpan<byte> utf8)
    {
        StationCatalogDocument? document;
        try
        {
            document = JsonSerializer.Deserialize(utf8, StationCatalogJsonContext.Default.StationCatalogDocument);
        }
        catch (JsonException ex)
        {
            throw new StationCatalogException($"El catálogo de emisoras no es un JSON válido (línea {ex.LineNumber + 1}).", ex);
        }

        if (document is null)
        {
            throw new StationCatalogException("El catálogo de emisoras está vacío.");
        }

        if (document.Schema != SupportedSchema)
        {
            throw new StationCatalogException($"Versión de esquema del catálogo no compatible: {document.Schema} (se esperaba {SupportedSchema}).");
        }

        List<StationDto> dtos = document.Stations ?? new List<StationDto>();
        var stations = ImmutableArray.CreateBuilder<Station>(dtos.Count);
        var warnings = ImmutableArray.CreateBuilder<string>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < dtos.Count; i++)
        {
            if (dtos[i] is not { } dto)
            {
                warnings.Add($"Emisora «#{i}» descartada: entrada nula.");
                continue;
            }

            string label = dto.Id ?? $"#{i}";
            try
            {
                Station station = ToStation(dto, warnings);
                if (!seenIds.Add(station.Id))
                {
                    warnings.Add($"Emisora «{label}» descartada: identificador duplicado.");
                    continue;
                }

                stations.Add(station);
            }
            catch (ArgumentException ex)
            {
                warnings.Add($"Emisora «{label}» descartada: {StripParameterSuffix(ex.Message)}");
            }
            catch (FormatException ex)
            {
                warnings.Add($"Emisora «{label}» descartada: {ex.Message}");
            }
        }

        return new StationCatalogParseResult(stations.ToImmutable(), warnings.ToImmutable(), document.Version ?? "desconocida");
    }

    /// <summary>Convierte y valida una emisora. Lanza <see cref="ArgumentException"/> si es irrecuperable.</summary>
    private static Station ToStation(StationDto dto, ImmutableArray<string>.Builder warnings)
    {
        string id = dto.Id?.Trim() ?? string.Empty;
        string name = dto.Name?.Trim() ?? string.Empty;
        CoverageScope scope = ParseScope(dto.Scope);

        CommunitySet communities = CommunitySet.Empty;
        foreach (string code in dto.Communities ?? new List<string>())
        {
            if (!GeoSpainValidator.TryParseCommunityCode(code, out AutonomousCommunity c))
            {
                throw new ArgumentException($"código de comunidad «{code}» no válido.");
            }

            communities = communities.With(c);
        }

        ProvinceSet provinces = ProvinceSet.Empty;
        foreach (string code in dto.Provinces ?? new List<string>())
        {
            if (!GeoSpainValidator.TryParseProvinceCode(code, out Province p))
            {
                throw new ArgumentException($"código de provincia «{code}» no válido.");
            }

            provinces = provinces.With(p);
        }

        // Normalización de la cobertura según el ámbito.
        switch (scope)
        {
            case CoverageScope.Nacional:
                communities = CommunitySet.All;
                provinces = ProvinceSet.All;
                break;
            case CoverageScope.Autonomico:
                if (communities.IsEmpty)
                {
                    throw new ArgumentException("una emisora autonómica debe indicar al menos una comunidad.");
                }

                provinces = provinces.Union(GeoSpainValidator.GetProvinces(communities));
                break;
            default:
                // Una emisora local puede quedar «sin ubicar» (p. ej. procedente de Radio-Browser sin provincia):
                // aparece en búsquedas y listados generales, pero no en los filtros geográficos.
                if (provinces.IsEmpty && scope == CoverageScope.Provincial)
                {
                    throw new ArgumentException("una emisora provincial debe indicar al menos una provincia.");
                }

                communities = communities.Union(GeoSpainValidator.GetCommunities(provinces));
                break;
        }

        StationGenre genres = StationGenre.Ninguno;
        foreach (string key in dto.Genres ?? new List<string>())
        {
            if (TryParseGenre(key, out StationGenre g))
            {
                genres |= g;
            }
            else
            {
                warnings.Add($"Emisora «{id}»: género desconocido «{key}» ignorado.");
            }
        }

        var streams = ImmutableArray.CreateBuilder<StreamEndpoint>();
        foreach (StreamDto s in dto.Streams ?? new List<StreamDto>())
        {
            if (!Uri.TryCreate(s?.Url, UriKind.Absolute, out Uri? uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                warnings.Add($"Emisora «{id}»: URL de flujo no válida «{s?.Url}» ignorada.");
                continue;
            }

            streams.Add(new StreamEndpoint(uri, ParseCodec(s!.Codec, uri), Math.Clamp(s.Kbps, 0, 1_536), s.Community));
        }

        var frequencies = ImmutableArray.CreateBuilder<TerrestrialFrequency>();
        foreach (FrequencyDto f in dto.Frequencies ?? new List<FrequencyDto>())
        {
            if (f is null
                || !TryParseBand(f.Band, out RadioBand band)
                || f.Khz is <= 0 or > MaxKhz
                || !GeoSpainValidator.TryParseProvinceCode(f.Province, out Province province))
            {
                warnings.Add($"Emisora «{id}»: frecuencia con datos incompletos ignorada.");
                continue;
            }

            Frequency frequency = Frequency.FromKilohertz(f.Khz);
            if (!GeoSpainValidator.IsValidBroadcastFrequency(band, frequency))
            {
                warnings.Add($"Emisora «{id}»: frecuencia {frequency} fuera de la banda {band} o de su rejilla, ignorada.");
                continue;
            }

            frequencies.Add(new TerrestrialFrequency(band, frequency, province, string.IsNullOrWhiteSpace(f.Locality) ? null : f.Locality.Trim()));
        }

        Uri? website = null;
        if (!string.IsNullOrWhiteSpace(dto.Website))
        {
            if (Uri.TryCreate(dto.Website, UriKind.Absolute, out Uri? w) && (w.Scheme == Uri.UriSchemeHttps || w.Scheme == Uri.UriSchemeHttp))
            {
                website = w;
            }
            else
            {
                warnings.Add($"Emisora «{id}»: web no válida ignorada.");
            }
        }

        return new Station(id, name, scope, communities, provinces, genres, streams.ToImmutable(), frequencies.ToImmutable(), website, dto.Network);
    }

    /// <summary>Quita el sufijo «(Parameter '…')» que .NET añade en inglés a los mensajes de <see cref="ArgumentException"/>.</summary>
    private static string StripParameterSuffix(string message)
    {
        int index = message.IndexOf(" (Parameter '", StringComparison.Ordinal);
        return index > 0 ? message[..index] : message;
    }

    private static CoverageScope ParseScope(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "nacional" => CoverageScope.Nacional,
        "autonomico" or "autonómico" => CoverageScope.Autonomico,
        "provincial" => CoverageScope.Provincial,
        "local" => CoverageScope.Local,
        _ => throw new ArgumentException($"ámbito «{value}» no válido."),
    };

    /// <summary>Interpreta el códec declarado; si falta, lo infiere de la extensión de la URL.</summary>
    private static StreamCodec ParseCodec(string? codec, Uri uri)
    {
        switch (codec?.Trim().ToLowerInvariant())
        {
            case "mp3": return StreamCodec.Mp3;
            case "aac" or "aac+" or "he-aac": return StreamCodec.Aac;
            case "ogg" or "opus" or "vorbis": return StreamCodec.Ogg;
            case "hls" or "m3u8": return StreamCodec.Hls;
        }

        string path = uri.AbsolutePath;
        if (path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
        {
            return StreamCodec.Hls;
        }

        if (path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))
        {
            return StreamCodec.Mp3;
        }

        if (path.EndsWith(".aac", StringComparison.OrdinalIgnoreCase))
        {
            return StreamCodec.Aac;
        }

        return path.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".opus", StringComparison.OrdinalIgnoreCase)
            ? StreamCodec.Ogg
            : StreamCodec.Desconocido;
    }

    private static bool TryParseBand(string? text, out RadioBand band)
    {
        switch (text?.Trim().ToUpperInvariant())
        {
            case "FM":
                band = RadioBand.FM;
                return true;
            case "AM" or "OM" or "MW":
                band = RadioBand.AM;
                return true;
            default:
                band = default;
                return false;
        }
    }

    private static byte[] Decompress(ReadOnlySpan<byte> gzip)
    {
        try
        {
            using var input = new MemoryStream(gzip.ToArray(), writable: false);
            using var gz = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            CopyBounded(gz, output);
            return output.ToArray();
        }
        catch (InvalidDataException ex)
        {
            throw new StationCatalogException("El catálogo comprimido está dañado.", ex);
        }
    }

    /// <summary>Copia con límite de tamaño para evitar «bombas» de descompresión.</summary>
    private static void CopyBounded(Stream source, Stream destination)
    {
        byte[] chunk = System.Buffers.ArrayPool<byte>.Shared.Rent(81_920);
        try
        {
            long total = 0;
            int read;
            while ((read = source.Read(chunk, 0, chunk.Length)) > 0)
            {
                total += read;
                if (total > MaxDocumentBytes)
                {
                    throw new StationCatalogException("El catálogo de emisoras supera el tamaño máximo permitido.");
                }

                destination.Write(chunk, 0, read);
            }
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(chunk);
        }
    }
}
