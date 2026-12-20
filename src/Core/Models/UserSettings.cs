using System;
using System.Collections.Immutable;

namespace RadioEmblema.Core.Models;

/// <summary>Modo de recepción elegido con la botonera (Internet o receptor USB).</summary>
public enum ReceptionMode : byte
{
    /// <summary>Streaming por Internet.</summary>
    Internet = 0,

    /// <summary>Receptor USB OTG (RTL-SDR o sintonizador FM), sin Internet.</summary>
    Usb = 1,
}

/// <summary>
/// Preferencias del usuario. Inmutable: cada cambio crea una copia con <c>with</c>, de modo que el hilo de la
/// interfaz y el de guardado nunca ven un objeto a medio modificar. No se usa en rutas críticas de audio.
/// </summary>
/// <param name="ThemeMode">Modo visual activo.</param>
/// <param name="ViewStyle">Estética activa (Moderna o Analógica).</param>
/// <param name="CustomPalette">Paleta personalizada guardada (siempre validada).</param>
/// <param name="Favorites">Identificadores de las emisoras favoritas, en el orden en que se guardaron.</param>
/// <param name="LastStationId">Última emisora escuchada, o <c>null</c>.</param>
/// <param name="Band">Última banda seleccionada.</param>
/// <param name="LastFmHz">Última frecuencia FM sintonizada (Hz).</param>
/// <param name="LastAmHz">Última frecuencia AM sintonizada (Hz).</param>
/// <param name="Mode">Último modo de recepción.</param>
/// <param name="Volume">Volumen 0–1.</param>
/// <param name="Province">Provincia del oyente (para traducir emisoras a frecuencias y marcar el dial).</param>
/// <param name="LastCatalogSyncUtc">Última sincronización correcta del catálogo con Radio-Browser.</param>
public sealed record UserSettings(
    ThemeMode ThemeMode,
    ViewStyle ViewStyle,
    ThemeConfig CustomPalette,
    ImmutableArray<string> Favorites,
    string? LastStationId,
    RadioBand Band,
    long LastFmHz,
    long LastAmHz,
    ReceptionMode Mode,
    float Volume,
    Province Province,
    DateTimeOffset? LastCatalogSyncUtc)
{
    /// <summary>Número máximo de favoritas (protege el archivo y la botonera de presintonías).</summary>
    public const int MaxFavorites = 200;

    /// <summary>Preferencias de fábrica: tema oscuro, vista moderna, FM, Internet, Madrid.</summary>
    public static readonly UserSettings Default = new(
        ThemeMode.Oscuro,
        ViewStyle.Moderna,
        ThemeConfig.PresetFor(ThemeMode.Personalizado),
        ImmutableArray<string>.Empty,
        LastStationId: null,
        RadioBand.FM,
        FrequencyBand.FM.DefaultFrequency.Hertz,
        FrequencyBand.AM.DefaultFrequency.Hertz,
        ReceptionMode.Internet,
        Volume: 0.8f,
        Province.Madrid,
        LastCatalogSyncUtc: null);

    /// <summary>Última frecuencia de la banda indicada.</summary>
    /// <param name="band">Banda.</param>
    /// <returns>Frecuencia guardada (ajustada a la rejilla de la banda).</returns>
    public Frequency LastFrequency(RadioBand band)
    {
        FrequencyBand definition = FrequencyBand.For(band);
        long hz = band == RadioBand.FM ? LastFmHz : LastAmHz;
        return hz <= 0 ? definition.DefaultFrequency : definition.Snap(new Frequency(hz));
    }

    /// <summary>Devuelve una copia con la última frecuencia de la banda actualizada.</summary>
    /// <param name="band">Banda.</param>
    /// <param name="frequency">Frecuencia.</param>
    /// <returns>Preferencias actualizadas.</returns>
    public UserSettings WithFrequency(RadioBand band, Frequency frequency) =>
        band == RadioBand.FM ? this with { Band = band, LastFmHz = frequency.Hertz } : this with { Band = band, LastAmHz = frequency.Hertz };
}
