using System;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.UI.Presentation;

/// <summary>Textos de interfaz en español de España compartidos por todas las vistas (un único sitio, sin duplicados).</summary>
public static class UiText
{
    /// <summary>Nombre de la aplicación.</summary>
    public const string AppName = "RadioEmblema";

    /// <summary>Aviso breve ante un error inesperado durante el uso.</summary>
    public const string UnexpectedError = "Se produjo un error inesperado. La radio sigue funcionando y se ha guardado un registro.";

    /// <summary>Origen de las direcciones que no vienen en la app: Radio-Browser, un catálogo que edita la comunidad.</summary>
    public const string CommunitySource = "Radio-Browser";

    /// <summary>Explicación de la marca <see cref="CommunitySource"/> en Ajustes.</summary>
    public const string CommunityHint = "Las emisoras marcadas «Radio-Browser» usan una dirección de ese catálogo público, que edita la comunidad. RadioEmblema no la ha comprobado.";

    /// <summary>Botón que copia el registro al portapapeles.</summary>
    public const string CopyLog = "Copiar registro de fallos";

    /// <summary>Confirmación tras copiar el registro.</summary>
    public const string LogCopied = "Registro copiado. Pégalo en un mensaje o en una nota.";

    /// <summary>Título de la pantalla de fallo crítico al arrancar.</summary>
    public const string FatalTitle = "RadioEmblema no ha podido arrancar";

    /// <summary>Botón para volver a intentar el arranque.</summary>
    public const string FatalRetry = "Reintentar";

    /// <summary>Botón para apartar las preferencias y arrancar con valores por defecto.</summary>
    public const string FatalReset = "Restablecer ajustes y reintentar";

    /// <summary>Detalle de la pantalla de fallo crítico.</summary>
    /// <param name="reason">Motivo ya saneado.</param>
    /// <param name="logPath">Ruta del registro, si está disponible.</param>
    /// <returns>Texto para mostrar.</returns>
    public static string FatalDetail(string reason, string? logPath) =>
        logPath is null
            ? $"Motivo: {reason}"
            : $"Motivo: {reason}\n\nRegistro: {logPath}";

    /// <summary>Texto del estado de reproducción.</summary>
    /// <param name="state">Estado.</param>
    /// <returns>Texto breve.</returns>
    public static string Describe(PlaybackState state) => state switch
    {
        PlaybackState.Conectando => "Conectando…",
        PlaybackState.Almacenando => "Cargando…",
        PlaybackState.Reproduciendo => "En directo",
        PlaybackState.Pausado => "En pausa",
        PlaybackState.Reconectando => "Reconectando…",
        PlaybackState.Error => "Sin señal",
        _ => "Apagada",
    };

    /// <summary>Nombre de un tema.</summary>
    /// <param name="mode">Modo.</param>
    /// <returns>Nombre visible.</returns>
    public static string Describe(ThemeMode mode) => mode switch
    {
        ThemeMode.Claro => "Claro",
        ThemeMode.Oscuro => "Oscuro",
        ThemeMode.NocheOled => "Noche OLED",
        _ => "Personalizado",
    };

    /// <summary>Nombre de una estética.</summary>
    /// <param name="style">Estética.</param>
    /// <returns>Nombre visible.</returns>
    public static string Describe(ViewStyle style) => style == ViewStyle.Analogica ? "Analógica Hi-Fi" : "Moderna";

    /// <summary>Nombre del modo de recepción.</summary>
    /// <param name="mode">Modo.</param>
    /// <returns>Nombre visible.</returns>
    public static string Describe(ReceptionMode mode) => mode == ReceptionMode.Usb ? "USB" : "Internet";

    /// <summary>Frecuencia con unidad («98,0 MHz», «585 kHz»).</summary>
    /// <param name="frequency">Frecuencia.</param>
    /// <returns>Texto (asigna; usar solo al cambiar).</returns>
    public static string Frequency(Frequency frequency) => frequency.IsZero ? "—" : frequency.ToString();

    /// <summary>
    /// Escribe solo las cifras de una frecuencia para la pantalla del dial («98,0», «1179») sin asignar memoria.
    /// </summary>
    /// <param name="band">Banda.</param>
    /// <param name="frequency">Frecuencia.</param>
    /// <param name="destination">Búfer (≥ 8 caracteres).</param>
    /// <returns>Caracteres escritos.</returns>
    public static int FrequencyDigits(RadioBand band, Frequency frequency, Span<char> destination)
    {
        if (band == RadioBand.AM)
        {
            long khz = frequency.Hertz / Core.Models.Frequency.HzPerKhz;
            return khz.TryFormat(destination, out int w, provider: System.Globalization.CultureInfo.InvariantCulture) ? w : 0;
        }

        long tenths = (frequency.Hertz + 50_000) / 100_000;
        if (!(tenths / 10).TryFormat(destination, out int written, provider: System.Globalization.CultureInfo.InvariantCulture) || destination.Length < written + 2)
        {
            return 0;
        }

        destination[written] = ',';
        destination[written + 1] = (char)('0' + (tenths % 10));
        return written + 2;
    }

    /// <summary>Unidad de la banda.</summary>
    /// <param name="band">Banda.</param>
    /// <returns>«MHz» o «kHz».</returns>
    public static string Unit(RadioBand band) => band == RadioBand.AM ? "kHz" : "MHz";

    /// <summary>Descripción breve de una emisora para la lista («Cadena SER · Nacional · 105,4 MHz»).</summary>
    /// <param name="station">Emisora.</param>
    /// <param name="province">Provincia del oyente (para mostrar su frecuencia local).</param>
    /// <returns>Texto (asigna: se cachea por emisora en la vista).</returns>
    public static string Subtitle(Station station, Province province)
    {
        ArgumentNullException.ThrowIfNull(station);
        string scope = station.Scope switch
        {
            CoverageScope.Nacional => "Nacional",
            CoverageScope.Autonomico => station.Communities.Count == 1 ? GeoSpainValidator.GetDisplayName(FirstOf(station.Communities)) : "Autonómica",
            _ => station.Provinces.Count == 1 ? GeoSpainValidator.GetDisplayName(FirstOf(station.Provinces)) : "Local",
        };
        string? freq = station.TryGetFrequency(province, RadioBand.FM, out Frequency fm) ? fm.ToString()
            : station.TryGetFrequency(province, RadioBand.AM, out Frequency am) ? am.ToString() : null;
        string head = station.Network is { Length: > 0 } network && !string.Equals(network, station.Name, StringComparison.Ordinal) ? $"{network} · {scope}" : scope;
        string online = !station.HasInternetStream ? " · Solo antena" : station.HasOnlyCommunityStreams ? $" · {CommunitySource}" : string.Empty;
        return freq is null ? head + online : $"{head} · {freq}{online}";
    }

    private static AutonomousCommunity FirstOf(CommunitySet set)
    {
        foreach (AutonomousCommunity c in set)
        {
            return c;
        }

        return default;
    }

    private static Province FirstOf(ProvinceSet set)
    {
        foreach (Province p in set)
        {
            return p;
        }

        return default;
    }
}
