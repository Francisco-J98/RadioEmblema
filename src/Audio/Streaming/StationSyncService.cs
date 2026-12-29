using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using RadioEmblema.Core.Events;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using RadioEmblema.Data;

namespace RadioEmblema.Audio.Streaming;

/// <summary>Emisora tal y como la devuelve la API de Radio-Browser.</summary>
public sealed class RadioBrowserStation
{
    /// <summary>Identificador único.</summary>
    [JsonPropertyName("stationuuid")]
    public string? StationUuid { get; set; }

    /// <summary>Nombre.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>URL del flujo tras resolver listas.</summary>
    [JsonPropertyName("url_resolved")]
    public string? UrlResolved { get; set; }

    /// <summary>URL declarada.</summary>
    [JsonPropertyName("url")]
    public string? Url { get; set; }

    /// <summary>Web.</summary>
    [JsonPropertyName("homepage")]
    public string? Homepage { get; set; }

    /// <summary>Etiquetas separadas por comas.</summary>
    [JsonPropertyName("tags")]
    public string? Tags { get; set; }

    /// <summary>Código de país ISO.</summary>
    [JsonPropertyName("countrycode")]
    public string? CountryCode { get; set; }

    /// <summary>Región/provincia en texto libre.</summary>
    [JsonPropertyName("state")]
    public string? State { get; set; }

    /// <summary>Códec («MP3», «AAC», «AAC+», «OGG»…).</summary>
    [JsonPropertyName("codec")]
    public string? Codec { get; set; }

    /// <summary>Tasa de bits declarada.</summary>
    [JsonPropertyName("bitrate")]
    public int Bitrate { get; set; }

    /// <summary>1 si es HLS.</summary>
    [JsonPropertyName("hls")]
    public int Hls { get; set; }

    /// <summary>1 si la última comprobación del servidor fue correcta.</summary>
    [JsonPropertyName("lastcheckok")]
    public int LastCheckOk { get; set; }

    /// <summary>Latitud.</summary>
    [JsonPropertyName("geo_lat")]
    public double? GeoLat { get; set; }

    /// <summary>Longitud.</summary>
    [JsonPropertyName("geo_long")]
    public double? GeoLong { get; set; }
}

/// <summary>Contexto de serialización generado para la API de Radio-Browser (sin reflexión).</summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(List<RadioBrowserStation>))]
public sealed partial class RadioBrowserJsonContext : JsonSerializerContext
{
}

/// <summary>Resultado de una sincronización.</summary>
/// <param name="Received">Emisoras recibidas de la API.</param>
/// <param name="Accepted">Emisoras válidas tras filtrar.</param>
/// <param name="Changed">Emisoras añadidas o actualizadas en el repositorio.</param>
/// <param name="Server">Servidor usado.</param>
public readonly record struct SyncResult(int Received, int Accepted, int Changed, string Server);

/// <summary>
/// Sincroniza el catálogo con la API abierta de Radio-Browser (<c>countrycode=ES</c>): descubre servidores por DNS,
/// descarga, valida y clasifica las emisoras por comunidad y provincia con <see cref="GeoSpainValidator"/>,
/// las fusiona en <see cref="SpainStationsRepo"/> y guarda la caché comprimida.
/// </summary>
/// <remarks>
/// Asíncrono y en segundo plano; asigna memoria (análisis JSON), nunca en rutas de audio. Si todos los servidores
/// fallan, el catálogo actual (embebido o caché) sigue intacto: respaldo infalible.
/// </remarks>
public sealed class StationSyncService
{
    /// <summary>Servidores conocidos, usados si falla el descubrimiento por DNS.</summary>
    public static readonly IReadOnlyList<string> FallbackServers = new[]
    {
        "de1.api.radio-browser.info", "de2.api.radio-browser.info", "fi1.api.radio-browser.info", "nl1.api.radio-browser.info",
    };

    /// <summary>Intervalo recomendado entre sincronizaciones.</summary>
    public static readonly TimeSpan RecommendedInterval = TimeSpan.FromDays(7);

    private readonly HttpClient _http;
    private readonly SpainStationsRepo _repository;
    private readonly Func<byte[], CancellationToken, Task>? _saveCache;

    /// <summary>Crea el servicio.</summary>
    /// <param name="http">Cliente HTTP compartido.</param>
    /// <param name="repository">Repositorio de destino.</param>
    /// <param name="saveCache">Guardado de la caché comprimida (p. ej. en <c>user://</c>); opcional.</param>
    public StationSyncService(HttpClient http, SpainStationsRepo repository, Func<byte[], CancellationToken, Task>? saveCache = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _saveCache = saveCache;
    }

    /// <summary>Ejecuta una sincronización completa.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <param name="reportErrors">
    /// <c>true</c> para publicar también un <see cref="ErrorRaisedEvent"/> si falla (sincronización pedida por el usuario);
    /// <c>false</c> en las sincronizaciones automáticas en segundo plano, que no deben alarmar sin conexión.
    /// </param>
    /// <returns>Resumen del resultado.</returns>
    /// <exception cref="StreamConnectionException">Si ningún servidor respondió.</exception>
    public async Task<SyncResult> SynchronizeAsync(CancellationToken cancellationToken, bool reportErrors = true)
    {
        IReadOnlyList<string> servers = await DiscoverServersAsync(cancellationToken).ConfigureAwait(false);
        Exception? last = null;
        foreach (string server in servers)
        {
            var uri = new Uri($"https://{server}/json/stations/bycountrycodeexact/ES?hidebroken=true&limit=20000");
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(60));
                await using var body = new LengthLimitedStream(await _http.GetStreamAsync(uri, cts.Token).ConfigureAwait(false), HttpLimits.MaxCatalogBytes);
                List<RadioBrowserStation>? list = await JsonSerializer.DeserializeAsync(body, RadioBrowserJsonContext.Default.ListRadioBrowserStation, cts.Token).ConfigureAwait(false);
                if (list is null)
                {
                    continue;
                }

                ImmutableArray<Station> stations = Convert(list);
                int changed = _repository.Merge(stations, CatalogOrigin.Remoto);
                if (_saveCache is not null)
                {
                    byte[] cache = StationCatalogWriter.SerializeCompressed(_repository.All.ToArray(), $"{_repository.DataVersion}+sync-{DateTime.UtcNow:yyyyMMdd}");
                    await _saveCache(cache, cancellationToken).ConfigureAwait(false);
                }

                return new SyncResult(list.Count, stations.Length, changed, server);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or System.IO.IOException)
            {
                last = ex;
            }
        }

        var error = new StreamConnectionException(new Uri("https://api.radio-browser.info"), "No se pudo sincronizar el catálogo de emisoras.", last);
        if (reportErrors)
        {
            EventBus.Post(new ErrorRaisedEvent(ErrorCode.RedNoDisponible, error.Message, error));
        }

        throw error;
    }

    /// <summary>
    /// Convierte y valida emisoras de Radio-Browser: descarta las caídas, las no españolas y las URL no web;
    /// clasifica por provincia/comunidad a partir del campo «state».
    /// </summary>
    /// <param name="source">Emisoras de la API.</param>
    /// <returns>Emisoras válidas.</returns>
    public static ImmutableArray<Station> Convert(IEnumerable<RadioBrowserStation> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var result = ImmutableArray.CreateBuilder<Station>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (RadioBrowserStation rb in source)
        {
            if (rb is null || rb.LastCheckOk != 1 || !string.Equals(rb.CountryCode, "ES", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(rb.Name) || string.IsNullOrWhiteSpace(rb.StationUuid))
            {
                continue;
            }

            string url = string.IsNullOrWhiteSpace(rb.UrlResolved) ? rb.Url ?? string.Empty : rb.UrlResolved;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? streamUri) || (streamUri.Scheme != Uri.UriSchemeHttp && streamUri.Scheme != Uri.UriSchemeHttps))
            {
                continue;
            }

            string id = "rb-" + rb.StationUuid.Trim().ToLowerInvariant();
            if (!Station.IsValidId(id) || !seen.Add(id))
            {
                continue;
            }

            CoverageScope scope = CoverageScope.Local;
            ProvinceSet provinces = ProvinceSet.Empty;
            CommunitySet communities = CommunitySet.Empty;
            if (!string.IsNullOrWhiteSpace(rb.State))
            {
                if (GeoSpainValidator.TryResolveProvince(rb.State, out Province province))
                {
                    provinces = ProvinceSet.Of(province);
                    communities = CommunitySet.Of(GeoSpainValidator.GetCommunity(province));
                }
                else if (GeoSpainValidator.TryResolveCommunity(rb.State, out AutonomousCommunity community))
                {
                    scope = CoverageScope.Autonomico;
                    communities = CommunitySet.Of(community);
                    provinces = GeoSpainValidator.GetProvinces(community);
                }
            }

            StreamCodec codec = rb.Hls == 1 ? StreamCodec.Hls : (rb.Codec ?? string.Empty).Trim().ToUpperInvariant() switch
            {
                "MP3" => StreamCodec.Mp3,
                "AAC" or "AAC+" or "HE-AAC" => StreamCodec.Aac,
                "OGG" or "OPUS" or "VORBIS" => StreamCodec.Ogg,
                _ => StreamCodec.Desconocido,
            };

            Uri? website = Uri.TryCreate(rb.Homepage, UriKind.Absolute, out Uri? w) && (w.Scheme == Uri.UriSchemeHttps || w.Scheme == Uri.UriSchemeHttp) ? w : null;
            try
            {
                result.Add(new Station(
                    id,
                    rb.Name.Trim(),
                    scope,
                    communities,
                    provinces,
                    GenresFromTags(rb.Tags),
                    ImmutableArray.Create(new StreamEndpoint(streamUri, codec, Math.Clamp(rb.Bitrate, 0, 1_536), IsCommunity: true)),
                    ImmutableArray<TerrestrialFrequency>.Empty,
                    website,
                    null));
            }
            catch (ArgumentException)
            {
                // Entrada inválida: se ignora.
            }
        }

        return result.ToImmutable();
    }

    /// <summary>Deduce géneros a partir de las etiquetas libres de Radio-Browser.</summary>
    /// <param name="tags">Etiquetas separadas por comas.</param>
    /// <returns>Máscara de géneros.</returns>
    public static StationGenre GenresFromTags(string? tags)
    {
        if (string.IsNullOrWhiteSpace(tags))
        {
            return StationGenre.Ninguno;
        }

        string t = TextNormalizer.NormalizeToString(tags);
        StationGenre g = StationGenre.Ninguno;
        if (Has(t, "news", "noticias", "informativ", "actualidad"))
        {
            g |= StationGenre.Informativa;
        }

        if (Has(t, "sport", "deporte", "futbol"))
        {
            g |= StationGenre.Deportes;
        }

        if (Has(t, "talk", "generalista", "magazine"))
        {
            g |= StationGenre.Generalista;
        }

        if (Has(t, "rock", "metal"))
        {
            g |= StationGenre.Rock;
        }

        if (Has(t, "pop", "hits", "exitos", "top 40", "chart"))
        {
            g |= StationGenre.Exitos;
        }

        if (Has(t, "classical", "clasica", "opera"))
        {
            g |= StationGenre.Clasica;
        }

        if (Has(t, "dance", "electronic", "electronica", "house", "techno"))
        {
            g |= StationGenre.Dance;
        }

        if (Has(t, "flamenco", "copla", "rumba", "sevillanas"))
        {
            g |= StationGenre.Flamenco;
        }

        if (Has(t, "80s", "90s", "70s", "oldies", "clasicos", "retro"))
        {
            g |= StationGenre.Clasicos;
        }

        if (Has(t, "latin", "reggaeton", "urban", "hip hop", "rap"))
        {
            g |= StationGenre.Urbana;
        }

        if (Has(t, "catholic", "christian", "religio", "catolica", "cristiana"))
        {
            g |= StationGenre.Religiosa;
        }

        if (Has(t, "jazz", "blues", "soul", "world"))
        {
            g |= StationGenre.Jazz;
        }

        if (Has(t, "catala", "galego", "euskara", "euskera", "valencia", "aranes"))
        {
            g |= StationGenre.LenguaCooficial;
        }

        if (Has(t, "public radio", "publica"))
        {
            g |= StationGenre.ServicioPublico;
        }

        if (Has(t, "indie", "alternative", "alternativa"))
        {
            g |= StationGenre.Alternativa;
        }

        if (Has(t, "spanish music", "musica espanola", "espanol"))
        {
            g |= StationGenre.MusicaEnEspanol;
        }

        return g;
    }

    private static bool Has(string text, params string[] keys)
    {
        foreach (string k in keys)
        {
            if (text.Contains(k, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<IReadOnlyList<string>> DiscoverServersAsync(CancellationToken ct)
    {
        var servers = new List<string>();
        try
        {
            IPAddress[] addresses = await Dns.GetHostAddressesAsync("all.api.radio-browser.info", ct).ConfigureAwait(false);
            foreach (IPAddress address in addresses)
            {
                try
                {
                    IPHostEntry entry = await Dns.GetHostEntryAsync(address).WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                    if (entry.HostName.EndsWith(".api.radio-browser.info", StringComparison.OrdinalIgnoreCase) && !servers.Contains(entry.HostName))
                    {
                        servers.Add(entry.HostName);
                    }
                }
                catch (Exception ex) when (ex is SocketException or TimeoutException)
                {
                    // Sin DNS inverso para esta dirección.
                }
            }
        }
        catch (SocketException)
        {
            // Sin DNS: se usan los servidores conocidos.
        }

        Random.Shared.Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(servers));
        foreach (string fallback in FallbackServers)
        {
            if (!servers.Contains(fallback))
            {
                servers.Add(fallback);
            }
        }

        return servers;
    }
}
