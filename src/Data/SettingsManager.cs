using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Data;

/// <summary>Documento JSON de preferencias (<c>user://ajustes/preferencias.json</c>). Solo para (de)serializar.</summary>
public sealed class SettingsDocument
{
    /// <summary>Versión del esquema (1).</summary>
    [JsonPropertyName("esquema")]
    public int Schema { get; set; } = SettingsManager.SchemaVersion;

    /// <summary>Modo de tema: claro, oscuro, noche-oled o personalizado.</summary>
    [JsonPropertyName("tema")]
    public string? Theme { get; set; }

    /// <summary>Estética: moderna o analogica.</summary>
    [JsonPropertyName("estetica")]
    public string? Style { get; set; }

    /// <summary>Paleta personalizada.</summary>
    [JsonPropertyName("paleta")]
    public PaletteDto? Palette { get; set; }

    /// <summary>Identificadores de favoritas en orden.</summary>
    [JsonPropertyName("favoritas")]
    public List<string>? Favorites { get; set; }

    /// <summary>Última emisora.</summary>
    [JsonPropertyName("ultima_emisora")]
    public string? LastStation { get; set; }

    /// <summary>Banda: FM o AM.</summary>
    [JsonPropertyName("banda")]
    public string? Band { get; set; }

    /// <summary>Última frecuencia FM en kHz.</summary>
    [JsonPropertyName("fm_khz")]
    public long FmKhz { get; set; }

    /// <summary>Última frecuencia AM en kHz.</summary>
    [JsonPropertyName("am_khz")]
    public long AmKhz { get; set; }

    /// <summary>Modo de recepción: internet o usb.</summary>
    [JsonPropertyName("modo")]
    public string? Mode { get; set; }

    /// <summary>Volumen 0–1.</summary>
    [JsonPropertyName("volumen")]
    public float Volume { get; set; } = 0.8f;

    /// <summary>Código INE de la provincia del oyente («01»–«52»).</summary>
    [JsonPropertyName("provincia")]
    public string? Province { get; set; }

    /// <summary>Última sincronización del catálogo (ISO 8601).</summary>
    [JsonPropertyName("ultima_sincronizacion")]
    public DateTimeOffset? LastSync { get; set; }
}

/// <summary>Paleta en el JSON, con colores «#RRGGBBAA».</summary>
public sealed class PaletteDto
{
    /// <summary>Fondo principal.</summary>
    [JsonPropertyName("fondo")]
    public string? Background { get; set; }

    /// <summary>Tarjetas y superficies.</summary>
    [JsonPropertyName("superficie")]
    public string? Surface { get; set; }

    /// <summary>Botones.</summary>
    [JsonPropertyName("botones")]
    public string? Button { get; set; }

    /// <summary>Texto.</summary>
    [JsonPropertyName("texto")]
    public string? Text { get; set; }

    /// <summary>Acento.</summary>
    [JsonPropertyName("acento")]
    public string? Accent { get; set; }
}

/// <summary>Contexto de serialización generado en compilación (compatible con recorte y AOT, sin reflexión).</summary>
[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SettingsDocument))]
public sealed partial class SettingsJsonContext : JsonSerializerContext
{
}

/// <summary>
/// Persistencia segura de las preferencias del usuario (temas, favoritas, última emisora, volumen…).
/// </summary>
/// <remarks>
/// <para><b>Robustez:</b> escritura atómica (archivo temporal + <c>fsync</c> + renombrado). La versión anterior se
/// conserva como copia de seguridad (<c>.bak</c>). Al cargar, si el archivo principal está dañado se usa la copia, y si
/// también lo está, los valores de fábrica. Ningún error de E/S llega a la interfaz como excepción no controlada:
/// se informa en <see cref="LastError"/>.</para>
/// <para><b>Validación:</b> todo lo leído se sanea (volumen acotado, identificadores válidos y sin duplicados,
/// paleta personalizada con contraste suficiente, frecuencias dentro de banda).</para>
/// <para><b>Hilos:</b> <see cref="Current"/> se lee sin bloqueo (referencia inmutable); <see cref="Update"/> y
/// <see cref="Save"/> son seguros entre hilos.</para>
/// </remarks>
public sealed class SettingsManager
{
    /// <summary>Versión actual del esquema del archivo.</summary>
    public const int SchemaVersion = 1;

    /// <summary>Nombre del archivo de preferencias.</summary>
    public const string FileName = "preferencias.json";

    /// <summary>Tamaño máximo aceptado del archivo (protege frente a archivos corruptos o manipulados).</summary>
    public const int MaxFileBytes = 256 * 1024;

    private readonly object _gate = new();
    private readonly string _path;
    private readonly string _backupPath;
    private readonly string _tempPath;
    private UserSettings _current = UserSettings.Default;
    private int _dirty;

    /// <summary>Crea el gestor sobre un directorio (en Godot, el resultado de globalizar <c>user://ajustes</c>).</summary>
    /// <param name="directory">Directorio donde guardar el archivo (se crea si no existe).</param>
    /// <exception cref="ArgumentException">Si la ruta está vacía.</exception>
    public SettingsManager(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory = directory;
        _path = Path.Combine(directory, FileName);
        _backupPath = _path + ".bak";
        _tempPath = _path + ".tmp";
    }

    /// <summary>Directorio de trabajo.</summary>
    public string Directory { get; }

    /// <summary>
    /// Aparta las preferencias actuales (y su copia) renombrándolas con la marca <c>.apartado-AAAAMMDDhhmmss</c>, para
    /// que el siguiente arranque use los valores por defecto sin perder los datos del usuario (recuperables a mano).
    /// </summary>
    /// <param name="directory">Directorio de preferencias.</param>
    /// <returns>Número de archivos apartados.</returns>
    /// <remarks>Se usa desde la pantalla de fallo crítico («Restablecer ajustes»). No lanza por errores de disco.</remarks>
    public static int QuarantineFiles(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
        int moved = 0;
        string main = Path.Combine(directory, FileName);
        foreach (string path in new[] { main, main + ".bak", main + ".tmp" })
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Move(path, $"{path}.apartado-{stamp}", overwrite: true);
                    moved++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warning($"No se pudo apartar {Path.GetFileName(path)}.", ex);
            }
        }

        AppLog.Info($"Preferencias restablecidas: {moved} archivos apartados.");
        return moved;
    }

    /// <summary>Preferencias vigentes (lectura sin bloqueo).</summary>
    public UserSettings Current => Volatile.Read(ref _current);

    /// <summary>Indica si hay cambios sin guardar.</summary>
    public bool IsDirty => Volatile.Read(ref _dirty) != 0;

    /// <summary>Último problema de carga o guardado (mensaje en español), o <c>null</c>.</summary>
    public string? LastError { get; private set; }

    /// <summary>Origen de lo cargado: «archivo», «copia de seguridad» o «valores de fábrica».</summary>
    public string LoadedFrom { get; private set; } = "valores de fábrica";

    /// <summary>Carga las preferencias (archivo → copia de seguridad → valores de fábrica). Nunca lanza.</summary>
    /// <returns>Las preferencias cargadas y saneadas.</returns>
    public UserSettings Load()
    {
        lock (_gate)
        {
            LastError = null;
            if (TryRead(_path, out UserSettings? main, out string? error))
            {
                LoadedFrom = "archivo";
                Volatile.Write(ref _current, main!);
            }
            else if (TryRead(_backupPath, out UserSettings? backup, out string? backupError))
            {
                LoadedFrom = "copia de seguridad";
                LastError = error;
                Volatile.Write(ref _current, backup!);
                Volatile.Write(ref _dirty, 1);
            }
            else
            {
                LoadedFrom = "valores de fábrica";
                LastError = error ?? backupError;
                Volatile.Write(ref _current, UserSettings.Default);
            }

            return _current;
        }
    }

    /// <summary>Aplica un cambio y marca las preferencias como pendientes de guardar.</summary>
    /// <param name="change">Función pura que recibe las preferencias actuales y devuelve las nuevas.</param>
    /// <returns>Las preferencias resultantes (ya saneadas).</returns>
    /// <exception cref="ArgumentNullException">Si <paramref name="change"/> es nulo.</exception>
    public UserSettings Update(Func<UserSettings, UserSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_gate)
        {
            UserSettings next = Sanitize(change(_current));
            if (!ReferenceEquals(next, _current) && next != _current)
            {
                Volatile.Write(ref _current, next);
                Volatile.Write(ref _dirty, 1);
            }

            return next;
        }
    }

    /// <summary>Guarda si hay cambios pendientes.</summary>
    /// <returns><c>true</c> si no había nada que guardar o se guardó bien.</returns>
    public bool SaveIfDirty() => !IsDirty || Save();

    /// <summary>Guarda de forma atómica. Nunca lanza: los errores quedan en <see cref="LastError"/>.</summary>
    /// <returns><c>true</c> si se guardó.</returns>
    public bool Save()
    {
        lock (_gate)
        {
            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                byte[] json = JsonSerializer.SerializeToUtf8Bytes(ToDocument(_current), SettingsJsonContext.Default.SettingsDocument);
                using (var stream = new FileStream(_tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    stream.Write(json);
                    stream.Flush(flushToDisk: true);
                }

                if (File.Exists(_path))
                {
                    File.Copy(_path, _backupPath, overwrite: true);
                }

                File.Move(_tempPath, _path, overwrite: true);
                Volatile.Write(ref _dirty, 0);
                LastError = null;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                LastError = $"No se pudieron guardar los ajustes: {ex.Message}";
                return false;
            }
        }
    }

    /// <summary>Convierte el JSON a preferencias saneadas.</summary>
    /// <param name="utf8">Contenido del archivo.</param>
    /// <returns>Preferencias.</returns>
    /// <exception cref="JsonException">Si el JSON no es válido.</exception>
    /// <exception cref="FormatException">Si el esquema no es compatible.</exception>
    public static UserSettings Parse(ReadOnlySpan<byte> utf8)
    {
        SettingsDocument doc = JsonSerializer.Deserialize(utf8, SettingsJsonContext.Default.SettingsDocument)
            ?? throw new FormatException("El archivo de ajustes está vacío.");
        if (doc.Schema is < 1 or > SchemaVersion)
        {
            throw new FormatException($"Versión de ajustes no compatible: {doc.Schema}.");
        }

        UserSettings d = UserSettings.Default;
        ThemeConfig palette = ParsePalette(doc.Palette) ?? d.CustomPalette;
        Province province = d.Province;
        if (doc.Province is { } code && GeoSpainValidator.TryParseProvinceCode(code, out Province parsed))
        {
            province = parsed;
        }

        var settings = new UserSettings(
            ParseTheme(doc.Theme) ?? d.ThemeMode,
            doc.Style == "analogica" ? ViewStyle.Analogica : ViewStyle.Moderna,
            palette,
            doc.Favorites is null ? ImmutableArray<string>.Empty : ImmutableArray.CreateRange(doc.Favorites),
            doc.LastStation,
            doc.Band == "AM" ? RadioBand.AM : RadioBand.FM,
            doc.FmKhz * Frequency.HzPerKhz,
            doc.AmKhz * Frequency.HzPerKhz,
            doc.Mode == "usb" ? ReceptionMode.Usb : ReceptionMode.Internet,
            doc.Volume,
            province,
            doc.LastSync);
        return Sanitize(settings);
    }

    /// <summary>
    /// Sanea unas preferencias: acota el volumen, elimina favoritas inválidas o duplicadas (máximo
    /// <see cref="UserSettings.MaxFavorites"/>), ajusta frecuencias a su banda y rechaza paletas ilegibles.
    /// </summary>
    /// <param name="s">Preferencias de entrada.</param>
    /// <returns>Las mismas si ya eran válidas, o una copia corregida.</returns>
    public static UserSettings Sanitize(UserSettings s)
    {
        ArgumentNullException.ThrowIfNull(s);
        float volume = float.IsFinite(s.Volume) ? Math.Clamp(s.Volume, 0f, 1f) : UserSettings.Default.Volume;
        ImmutableArray<string> favorites = SanitizeFavorites(s.Favorites);
        string? last = s.LastStationId is { } id && Station.IsValidId(id) ? id : null;
        long fm = FrequencyBand.FM.Contains(new Frequency(Math.Max(0, s.LastFmHz))) ? FrequencyBand.FM.Snap(new Frequency(s.LastFmHz)).Hertz : UserSettings.Default.LastFmHz;
        long am = FrequencyBand.AM.Contains(new Frequency(Math.Max(0, s.LastAmHz))) ? FrequencyBand.AM.Snap(new Frequency(s.LastAmHz)).Hertz : UserSettings.Default.LastAmHz;
        ThemeConfig palette = s.CustomPalette.Mode == ThemeMode.Personalizado && s.CustomPalette.Evaluate().IsAccessible
            ? s.CustomPalette
            : UserSettings.Default.CustomPalette;
        Province province = GeoSpainValidator.IsValidProvinceCode((int)s.Province) ? s.Province : UserSettings.Default.Province;
        ThemeMode mode = Enum.IsDefined(s.ThemeMode) ? s.ThemeMode : UserSettings.Default.ThemeMode;
        ViewStyle style = Enum.IsDefined(s.ViewStyle) ? s.ViewStyle : ViewStyle.Moderna;
        RadioBand band = Enum.IsDefined(s.Band) ? s.Band : RadioBand.FM;
        ReceptionMode reception = Enum.IsDefined(s.Mode) ? s.Mode : ReceptionMode.Internet;

        if (volume == s.Volume && favorites == s.Favorites && last == s.LastStationId && fm == s.LastFmHz && am == s.LastAmHz
            && ReferenceEquals(palette, s.CustomPalette) && province == s.Province && mode == s.ThemeMode && style == s.ViewStyle
            && band == s.Band && reception == s.Mode)
        {
            return s;
        }

        return s with
        {
            Volume = volume,
            Favorites = favorites,
            LastStationId = last,
            LastFmHz = fm,
            LastAmHz = am,
            CustomPalette = palette,
            Province = province,
            ThemeMode = mode,
            ViewStyle = style,
            Band = band,
            Mode = reception,
        };
    }

    /// <summary>Convierte las preferencias al documento JSON.</summary>
    /// <param name="s">Preferencias.</param>
    /// <returns>Documento.</returns>
    public static SettingsDocument ToDocument(UserSettings s)
    {
        ArgumentNullException.ThrowIfNull(s);
        return new SettingsDocument
        {
            Schema = SchemaVersion,
            Theme = s.ThemeMode switch
            {
                ThemeMode.Claro => "claro",
                ThemeMode.NocheOled => "noche-oled",
                ThemeMode.Personalizado => "personalizado",
                _ => "oscuro",
            },
            Style = s.ViewStyle == ViewStyle.Analogica ? "analogica" : "moderna",
            Palette = new PaletteDto
            {
                Background = s.CustomPalette.Background.ToHex(),
                Surface = s.CustomPalette.Surface.ToHex(),
                Button = s.CustomPalette.Button.ToHex(),
                Text = s.CustomPalette.Text.ToHex(),
                Accent = s.CustomPalette.Accent.ToHex(),
            },
            Favorites = new List<string>(s.Favorites),
            LastStation = s.LastStationId,
            Band = s.Band == RadioBand.AM ? "AM" : "FM",
            FmKhz = s.LastFmHz / Frequency.HzPerKhz,
            AmKhz = s.LastAmHz / Frequency.HzPerKhz,
            Mode = s.Mode == ReceptionMode.Usb ? "usb" : "internet",
            Volume = s.Volume,
            Province = ((int)s.Province).ToString("00", System.Globalization.CultureInfo.InvariantCulture),
            LastSync = s.LastCatalogSyncUtc,
        };
    }

    private static ImmutableArray<string> SanitizeFavorites(ImmutableArray<string> source)
    {
        if (source.IsDefault)
        {
            return ImmutableArray<string>.Empty;
        }

        bool clean = source.Length <= UserSettings.MaxFavorites;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in source)
        {
            if (id is null || !Station.IsValidId(id) || !seen.Add(id))
            {
                clean = false;
                break;
            }
        }

        if (clean)
        {
            return source;
        }

        seen.Clear();
        ImmutableArray<string>.Builder builder = ImmutableArray.CreateBuilder<string>(Math.Min(source.Length, UserSettings.MaxFavorites));
        foreach (string id in source)
        {
            if (builder.Count < UserSettings.MaxFavorites && id is not null && Station.IsValidId(id) && seen.Add(id))
            {
                builder.Add(id);
            }
        }

        return builder.ToImmutable();
    }

    private static ThemeMode? ParseTheme(string? text) => text switch
    {
        "claro" => ThemeMode.Claro,
        "oscuro" => ThemeMode.Oscuro,
        "noche-oled" => ThemeMode.NocheOled,
        "personalizado" => ThemeMode.Personalizado,
        _ => null,
    };

    private static ThemeConfig? ParsePalette(PaletteDto? dto)
    {
        if (dto is null
            || !RgbaColor.TryParseHex(dto.Background, out RgbaColor bg)
            || !RgbaColor.TryParseHex(dto.Surface, out RgbaColor surface)
            || !RgbaColor.TryParseHex(dto.Button, out RgbaColor button)
            || !RgbaColor.TryParseHex(dto.Text, out RgbaColor text)
            || !RgbaColor.TryParseHex(dto.Accent, out RgbaColor accent))
        {
            return null;
        }

        return new ThemeConfig(ThemeMode.Personalizado, bg, surface, button, text, accent);
    }

    private static bool TryRead(string path, out UserSettings? settings, out string? error)
    {
        settings = null;
        error = null;
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            var info = new FileInfo(path);
            if (info.Length > MaxFileBytes)
            {
                error = "El archivo de ajustes es demasiado grande y se ha ignorado.";
                return false;
            }

            settings = Parse(File.ReadAllBytes(path));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            error = $"Ajustes dañados ({Path.GetFileName(path)}): {ex.Message}";
            return false;
        }
    }
}
