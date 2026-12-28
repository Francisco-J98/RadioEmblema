using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace RadioEmblema.Data;

/// <summary>
/// Documento raíz del catálogo JSON (<c>assets/data/spain_stations.json</c>). Objeto de transferencia
/// mutable usado solo durante la deserialización; se convierte a modelos inmutables en
/// <see cref="StationCatalogParser"/>.
/// </summary>
public sealed class StationCatalogDocument
{
    /// <summary>Versión del esquema (actualmente 1).</summary>
    [JsonPropertyName("esquema")]
    public int Schema { get; set; }

    /// <summary>Versión de los datos (AAAA.MM.DD).</summary>
    [JsonPropertyName("version")]
    public string? Version { get; set; }

    /// <summary>Descripción libre.</summary>
    [JsonPropertyName("descripcion")]
    public string? Description { get; set; }

    /// <summary>Emisoras.</summary>
    [JsonPropertyName("emisoras")]
    public List<StationDto>? Stations { get; set; }
}

/// <summary>Emisora tal y como aparece en el JSON.</summary>
public sealed class StationDto
{
    /// <summary>Identificador único ([a-z0-9-]).</summary>
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    /// <summary>Nombre comercial.</summary>
    [JsonPropertyName("nombre")]
    public string? Name { get; set; }

    /// <summary>Cadena o grupo.</summary>
    [JsonPropertyName("cadena")]
    public string? Network { get; set; }

    /// <summary>Ámbito: «nacional», «autonomico», «provincial» o «local».</summary>
    [JsonPropertyName("ambito")]
    public string? Scope { get; set; }

    /// <summary>Códigos ISO de comunidades («CT», «AN»…).</summary>
    [JsonPropertyName("comunidades")]
    public List<string>? Communities { get; set; }

    /// <summary>Códigos INE de provincias («08», «28»…).</summary>
    [JsonPropertyName("provincias")]
    public List<string>? Provinces { get; set; }

    /// <summary>Géneros (claves en minúsculas, ver <see cref="StationCatalogParser"/>).</summary>
    [JsonPropertyName("generos")]
    public List<string>? Genres { get; set; }

    /// <summary>Web oficial.</summary>
    [JsonPropertyName("web")]
    public string? Website { get; set; }

    /// <summary>Flujos por Internet.</summary>
    [JsonPropertyName("streams")]
    public List<StreamDto>? Streams { get; set; }

    /// <summary>Frecuencias terrestres.</summary>
    [JsonPropertyName("frecuencias")]
    public List<FrequencyDto>? Frequencies { get; set; }
}

/// <summary>Flujo por Internet en el JSON.</summary>
public sealed class StreamDto
{
    /// <summary>URL absoluta.</summary>
    [JsonPropertyName("url")]
    public string? Url { get; set; }

    /// <summary>Formato: «mp3», «aac», «ogg», «hls».</summary>
    [JsonPropertyName("codec")]
    public string? Codec { get; set; }

    /// <summary>Tasa de bits en kbit/s.</summary>
    [JsonPropertyName("kbps")]
    public int Kbps { get; set; }

    /// <summary>La dirección procede de Radio-Browser (solo aparece en la caché de sincronización).</summary>
    [JsonPropertyName("comunidad")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Community { get; set; }
}

/// <summary>Frecuencia terrestre en el JSON (siempre en kHz para evitar decimales).</summary>
public sealed class FrequencyDto
{
    /// <summary>Banda: «FM» o «AM».</summary>
    [JsonPropertyName("banda")]
    public string? Band { get; set; }

    /// <summary>Frecuencia en kHz (FM 105,4 MHz → 105400; OM 810 kHz → 810).</summary>
    [JsonPropertyName("khz")]
    public long Khz { get; set; }

    /// <summary>Código INE de la provincia del emisor.</summary>
    [JsonPropertyName("provincia")]
    public string? Province { get; set; }

    /// <summary>Localidad o zona.</summary>
    [JsonPropertyName("localidad")]
    public string? Locality { get; set; }
}

/// <summary>
/// Contexto de serialización generado en compilación (System.Text.Json source generator):
/// sin reflexión en tiempo de ejecución, compatible con recorte (trimming) y AOT en Android.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(StationCatalogDocument))]
public sealed partial class StationCatalogJsonContext : JsonSerializerContext
{
}
