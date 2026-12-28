using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Data;

/// <summary>
/// Serializa el catálogo al mismo esquema JSON del archivo embebido, comprimido con GZip, para la caché
/// local de sincronización (<c>user://cache/spain_stations.json.gz</c>). Es la operación inversa de
/// <see cref="StationCatalogParser"/>, de modo que la caché se valida al leerla igual que el catálogo base.
/// </summary>
public static class StationCatalogWriter
{
    /// <summary>Serializa y comprime un conjunto de emisoras.</summary>
    /// <param name="stations">Emisoras.</param>
    /// <param name="version">Versión de datos a registrar.</param>
    /// <returns>Bytes GZip del documento.</returns>
    public static byte[] SerializeCompressed(IEnumerable<Station> stations, string version)
    {
        ArgumentNullException.ThrowIfNull(stations);
        var document = new StationCatalogDocument
        {
            Schema = StationCatalogParser.SupportedSchema,
            Version = version,
            Description = "Caché de sincronización de RadioEmblema (catálogo integrado + Radio-Browser).",
            Stations = new List<StationDto>(),
        };

        foreach (Station s in stations)
        {
            document.Stations.Add(ToDto(s));
        }

        using var output = new MemoryStream();
        using (var gz = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            JsonSerializer.Serialize(gz, document, StationCatalogJsonContext.Default.StationCatalogDocument);
        }

        return output.ToArray();
    }

    private static StationDto ToDto(Station s)
    {
        var dto = new StationDto
        {
            Id = s.Id,
            Name = s.Name,
            Network = s.Network,
            Scope = s.Scope switch
            {
                CoverageScope.Nacional => "nacional",
                CoverageScope.Autonomico => "autonomico",
                CoverageScope.Provincial => "provincial",
                _ => "local",
            },
            Communities = new List<string>(),
            Provinces = new List<string>(),
            Genres = new List<string>(),
            Website = s.Website?.AbsoluteUri,
            Streams = new List<StreamDto>(),
            Frequencies = new List<FrequencyDto>(),
        };

        if (s.Scope == CoverageScope.Autonomico)
        {
            foreach (AutonomousCommunity c in s.Communities)
            {
                dto.Communities.Add(GeoSpainValidator.GetIsoCode(c));
            }
        }
        else if (s.Scope != CoverageScope.Nacional)
        {
            foreach (Province p in s.Provinces)
            {
                dto.Provinces.Add(((int)p).ToString("00", CultureInfo.InvariantCulture));
            }
        }

        foreach (StationGenre g in Enum.GetValues<StationGenre>())
        {
            if (g != StationGenre.Ninguno && (s.Genres & g) == g && StationCatalogParser.TryGetGenreKey(g, out string? key))
            {
                dto.Genres.Add(key!);
            }
        }

        foreach (StreamEndpoint e in s.Streams)
        {
            dto.Streams.Add(new StreamDto
            {
                Url = e.Url.AbsoluteUri,
                Codec = e.Codec switch
                {
                    StreamCodec.Mp3 => "mp3",
                    StreamCodec.Aac => "aac",
                    StreamCodec.Ogg => "ogg",
                    StreamCodec.Hls => "hls",
                    _ => null,
                },
                Kbps = e.BitrateKbps,
                Community = e.IsCommunity,
            });
        }

        foreach (TerrestrialFrequency f in s.Frequencies)
        {
            dto.Frequencies.Add(new FrequencyDto
            {
                Band = f.Band == RadioBand.FM ? "FM" : "AM",
                Khz = f.Frequency.Hertz / Frequency.HzPerKhz,
                Province = ((int)f.Province).ToString("00", CultureInfo.InvariantCulture),
                Locality = f.Locality,
            });
        }

        return dto;
    }
}
