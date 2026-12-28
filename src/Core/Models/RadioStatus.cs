using System;

namespace RadioEmblema.Core.Models;

/// <summary>Origen de la señal que se está reproduciendo.</summary>
public enum SourceKind : byte
{
    /// <summary>Flujo por Internet (HTTP/HTTPS/HLS).</summary>
    Internet = 0,

    /// <summary>Receptor SDR por USB (RTL2832U).</summary>
    UsbSdr = 1,

    /// <summary>Sintonizador FM/AM USB dedicado (Si470x, RDA5807, audio USB).</summary>
    UsbSintonizador = 2,
}

/// <summary>Estado de reproducción de una fuente.</summary>
public enum PlaybackState : byte
{
    /// <summary>Sin reproducir.</summary>
    Detenido = 0,

    /// <summary>Abriendo conexión o dispositivo.</summary>
    Conectando = 1,

    /// <summary>Llenando el búfer antes de sonar.</summary>
    Almacenando = 2,

    /// <summary>Sonando.</summary>
    Reproduciendo = 3,

    /// <summary>En pausa por el usuario o por el foco de audio.</summary>
    Pausado = 4,

    /// <summary>Reintentando tras un corte (red o USB).</summary>
    Reconectando = 5,

    /// <summary>Error irrecuperable; ver <see cref="ErrorCode"/>.</summary>
    Error = 6,
}

/// <summary>Familias de receptor USB soportadas por la capa de controladores.</summary>
public enum HardwareKind : byte
{
    /// <summary>No identificado.</summary>
    Desconocido = 0,

    /// <summary>RTL2832U con sintonizador R820T/R828D (SDR, muestras IQ).</summary>
    RtlSdr = 1,

    /// <summary>Silicon Labs Si470x (HID, sintonizador FM con RDS).</summary>
    Si470x = 2,

    /// <summary>RDA Microelectronics RDA5807 (sintonizador FM).</summary>
    Rda5807 = 3,

    /// <summary>Clase de audio USB genérica con control propietario.</summary>
    AudioUsbGenerico = 4,
}

/// <summary>Formato de los datos que entrega un controlador de hardware.</summary>
public enum HardwareStreamFormat : byte
{
    /// <summary>Muestras IQ intercaladas de 8 bits sin signo (RTL-SDR).</summary>
    IqUInt8 = 0,

    /// <summary>PCM estéreo intercalado de 16 bits con signo (sintonizadores con demodulación propia).</summary>
    PcmInt16Estereo = 1,
}

/// <summary>Estado de conexión de un dispositivo USB.</summary>
public enum HardwareConnectionState : byte
{
    /// <summary>Dispositivo conectado y detectado, pendiente de permiso.</summary>
    Detectado = 0,

    /// <summary>Permiso USB concedido por el usuario.</summary>
    PermisoConcedido = 1,

    /// <summary>Permiso USB denegado.</summary>
    PermisoDenegado = 2,

    /// <summary>Abierto y operativo.</summary>
    Abierto = 3,

    /// <summary>Desconectado físicamente (hot-unplug).</summary>
    Desconectado = 4,
}

/// <summary>Códigos de error tipados para mensajes al usuario y telemetría local.</summary>
public enum ErrorCode : ushort
{
    /// <summary>Sin error.</summary>
    Ninguno = 0,

    /// <summary>Catálogo de emisoras corrupto o ilegible.</summary>
    CatalogoInvalido = 100,

    /// <summary>Frecuencia fuera de banda o de rejilla.</summary>
    FrecuenciaInvalida = 200,

    /// <summary>Sin conexión a Internet o servidor inaccesible.</summary>
    RedNoDisponible = 300,

    /// <summary>Flujo con formato no soportado.</summary>
    FormatoNoSoportado = 301,

    /// <summary>El dispositivo USB se ha desconectado.</summary>
    DispositivoDesconectado = 400,

    /// <summary>El usuario ha denegado el permiso USB.</summary>
    PermisoUsbDenegado = 401,

    /// <summary>Hardware no soportado.</summary>
    HardwareNoSoportado = 402,

    /// <summary>Error de comunicación con el receptor USB (transferencia fallida o sin respuesta).</summary>
    FalloUsb = 403,

    /// <summary>Sin permiso para capturar el audio del sintonizador USB.</summary>
    PermisoAudioDenegado = 404,

    /// <summary>No hay ningún receptor USB compatible conectado.</summary>
    ReceptorNoEncontrado = 405,

    /// <summary>Desbordamiento o vaciado del búfer de audio.</summary>
    BuferAudio = 500,

    /// <summary>Error interno no clasificado.</summary>
    Interno = 999,
}

/// <summary>Métricas de calidad de señal (valor inmutable de 16 bytes, se publica a 10–30 Hz sin basura).</summary>
/// <param name="LevelDbfs">Nivel de señal en dBFS (≤ 0).</param>
/// <param name="SnrDb">Relación señal/ruido estimada en dB.</param>
/// <param name="IsStereo">Piloto estéreo de 19 kHz detectado.</param>
/// <param name="HasRds">Datos RDS sincronizados.</param>
public readonly record struct SignalMetrics(float LevelDbfs, float SnrDb, bool IsStereo, bool HasRds)
{
    /// <summary>Métricas de silencio (sin señal).</summary>
    public static readonly SignalMetrics Silence = new(-120f, 0f, false, false);
}

/// <summary>Identificación de un dispositivo USB detectado.</summary>
/// <param name="VendorId">VID USB.</param>
/// <param name="ProductId">PID USB.</param>
/// <param name="DeviceName">Nombre de dispositivo de Android (ruta /dev/bus/usb/...).</param>
/// <param name="Kind">Familia de hardware.</param>
/// <param name="ProductName">Nombre comercial legible, si el dispositivo lo informa.</param>
public readonly record struct HardwareDeviceInfo(int VendorId, int ProductId, string DeviceName, HardwareKind Kind, string? ProductName);

/// <summary>Capacidades declaradas por un controlador de hardware.</summary>
/// <param name="SupportedBands">Bandas sintonizables.</param>
/// <param name="MinimumFrequency">Frecuencia mínima del sintonizador.</param>
/// <param name="MaximumFrequency">Frecuencia máxima del sintonizador.</param>
/// <param name="Format">Formato de los datos entregados.</param>
/// <param name="SampleRate">Frecuencia de muestreo de salida en Hz.</param>
/// <param name="SupportsHardwareRds">El chip decodifica RDS por sí mismo.</param>
public readonly record struct TunerCapabilities(
    BandMask SupportedBands,
    Frequency MinimumFrequency,
    Frequency MaximumFrequency,
    HardwareStreamFormat Format,
    int SampleRate,
    bool SupportsHardwareRds)
{
    /// <summary>Indica si el sintonizador cubre una frecuencia.</summary>
    /// <param name="frequency">Frecuencia.</param>
    /// <returns><c>true</c> si está en su rango.</returns>
    public bool Covers(Frequency frequency) => frequency >= MinimumFrequency && frequency <= MaximumFrequency;
}

/// <summary>
/// Petición de sintonía: o bien una emisora del catálogo (modo Internet o USB con su frecuencia local),
/// o bien una frecuencia manual en una banda (modo USB).
/// </summary>
public readonly struct TuneRequest
{
    private TuneRequest(Station? station, RadioBand band, Frequency frequency)
    {
        Station = station;
        Band = band;
        Frequency = frequency;
    }

    /// <summary>Emisora solicitada, o <c>null</c> si es sintonía manual.</summary>
    public Station? Station { get; }

    /// <summary>Banda solicitada (relevante para sintonía manual).</summary>
    public RadioBand Band { get; }

    /// <summary>Frecuencia solicitada (cero si es por emisora sin frecuencia).</summary>
    public Frequency Frequency { get; }

    /// <summary>Indica si la petición es por frecuencia manual.</summary>
    public bool IsManual => Station is null;

    /// <summary>Crea una petición por emisora.</summary>
    /// <param name="station">Emisora del catálogo.</param>
    /// <returns>La petición.</returns>
    public static TuneRequest ForStation(Station station)
    {
        ArgumentNullException.ThrowIfNull(station);
        return new TuneRequest(station, default, Frequency.Zero);
    }

    /// <summary>Crea una petición por frecuencia manual, validada y ajustada a la rejilla de la banda.</summary>
    /// <param name="band">Banda.</param>
    /// <param name="frequency">Frecuencia deseada.</param>
    /// <returns>La petición.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Si la frecuencia está fuera de la banda.</exception>
    public static TuneRequest ForFrequency(RadioBand band, Frequency frequency)
    {
        FrequencyBand definition = FrequencyBand.For(band);
        if (!definition.Contains(frequency))
        {
            throw new ArgumentOutOfRangeException(nameof(frequency), frequency.Hertz, $"La frecuencia {frequency} está fuera de la banda {band}.");
        }

        return new TuneRequest(null, band, definition.Snap(frequency));
    }
}
