using System;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;

namespace RadioEmblema.Core.Events;

/// <summary>La emisora activa ha cambiado.</summary>
/// <param name="Station">Nueva emisora, o <c>null</c> si se sintonizó una frecuencia manual sin emisora asociada.</param>
/// <param name="Source">Fuente con la que se reproduce.</param>
public readonly record struct StationChangedEvent(Station? Station, SourceKind Source) : IRadioEvent;

/// <summary>Cambio de estado de reproducción.</summary>
/// <param name="Previous">Estado anterior.</param>
/// <param name="Current">Estado nuevo.</param>
/// <param name="Source">Fuente afectada.</param>
public readonly record struct PlaybackStateChangedEvent(PlaybackState Previous, PlaybackState Current, SourceKind Source) : IRadioEvent;

/// <summary>Cambio de frecuencia sintonizada (modo USB o dial).</summary>
/// <param name="Band">Banda.</param>
/// <param name="Frequency">Frecuencia.</param>
public readonly record struct FrequencyChangedEvent(RadioBand Band, Frequency Frequency) : IRadioEvent;

/// <summary>Nuevas métricas de señal (se publica a 10–30 Hz desde el hilo DSP mediante <c>EventBus.Post</c>).</summary>
/// <param name="Metrics">Métricas.</param>
public readonly record struct SignalMetricsEvent(SignalMetrics Metrics) : IRadioEvent;

/// <summary>Nivel de audio de salida para el vúmetro.</summary>
/// <param name="LeftDbfs">Canal izquierdo en dBFS.</param>
/// <param name="RightDbfs">Canal derecho en dBFS.</param>
public readonly record struct AudioLevelEvent(float LeftDbfs, float RightDbfs) : IRadioEvent;

/// <summary>Datos RDS decodificados. Las cadenas se reutilizan desde una caché del decodificador.</summary>
/// <param name="ProgramService">Nombre PS (8 caracteres), si está completo.</param>
/// <param name="RadioText">RadioText (hasta 64 caracteres), si está completo.</param>
/// <param name="ProgramIdentification">Código PI de 16 bits.</param>
public readonly record struct RdsDataEvent(string? ProgramService, string? RadioText, ushort ProgramIdentification) : IRadioEvent;

/// <summary>Cambio en el estado de conexión de un receptor USB.</summary>
/// <param name="Device">Dispositivo.</param>
/// <param name="State">Nuevo estado.</param>
public readonly record struct HardwareConnectionEvent(HardwareDeviceInfo Device, HardwareConnectionState State) : IRadioEvent;

/// <summary>El tema o la estética han cambiado.</summary>
/// <param name="Theme">Paleta activa.</param>
/// <param name="Style">Estética activa.</param>
public readonly record struct ThemeChangedEvent(ThemeConfig Theme, ViewStyle Style) : IRadioEvent;

/// <summary>El catálogo de emisoras se ha cargado o actualizado.</summary>
/// <param name="StationCount">Número de emisoras.</param>
/// <param name="Origin">Origen de los datos.</param>
/// <param name="Warnings">Entradas descartadas por validación.</param>
public readonly record struct CatalogUpdatedEvent(int StationCount, CatalogOrigin Origin, int Warnings) : IRadioEvent;

/// <summary>Error que debe mostrarse al usuario.</summary>
/// <param name="Code">Código tipado.</param>
/// <param name="Message">Mensaje en español.</param>
/// <param name="Exception">Excepción original, si existe (solo para registro).</param>
public readonly record struct ErrorRaisedEvent(ErrorCode Code, string Message, Exception? Exception) : IRadioEvent;

/// <summary>Título de lo que suena (metadatos ICY «StreamTitle» o RDS RadioText).</summary>
/// <param name="Title">Título, o <c>null</c> si se ha borrado.</param>
/// <param name="Source">Fuente que lo ha informado.</param>
public readonly record struct NowPlayingEvent(string? Title, SourceKind Source) : IRadioEvent;

/// <summary>Estado del búfer de reproducción (se publica a ~4 Hz).</summary>
/// <param name="FillRatio">Llenado del búfer en [0, 1].</param>
/// <param name="Underruns">Vaciados acumulados desde que empezó la emisora.</param>
/// <param name="BitrateKbps">Tasa de bits recibida medida (0 en USB).</param>
public readonly record struct BufferStatusEvent(float FillRatio, int Underruns, int BitrateKbps) : IRadioEvent;

/// <summary>Órdenes multimedia externas (pantalla de bloqueo, notificación, auriculares, foco de audio).</summary>
public enum MediaCommand : byte
{
    /// <summary>Reproducir.</summary>
    Reproducir = 0,

    /// <summary>Pausar.</summary>
    Pausar = 1,

    /// <summary>Alternar reproducir/pausar.</summary>
    Alternar = 2,

    /// <summary>Emisora siguiente.</summary>
    Siguiente = 3,

    /// <summary>Emisora anterior.</summary>
    Anterior = 4,

    /// <summary>Detener y cerrar el servicio.</summary>
    Cerrar = 5,

    /// <summary>Pérdida transitoria de foco con permiso para bajar el volumen.</summary>
    BajarVolumen = 6,

    /// <summary>Recuperación del foco: restaurar volumen.</summary>
    RestaurarVolumen = 7,

    /// <summary>Auriculares desconectados (<c>ACTION_AUDIO_BECOMING_NOISY</c>).</summary>
    AuricularesDesconectados = 8,
}

/// <summary>
/// Orden multimedia recibida del sistema. Se publica de forma síncrona desde el hilo del puente de Android
/// (no desde el hilo principal de Godot, que está detenido con la pantalla apagada): los manejadores deben
/// ser seguros entre hilos.
/// </summary>
/// <param name="Command">Orden.</param>
public readonly record struct MediaCommandEvent(MediaCommand Command) : IRadioEvent;

/// <summary>Una emisora se ha guardado en favoritas o se ha quitado de ellas.</summary>
/// <param name="StationId">Identificador de la emisora.</param>
/// <param name="IsFavorite"><c>true</c> si ahora es favorita.</param>
/// <param name="Count">Número total de favoritas tras el cambio.</param>
public readonly record struct FavoritesChangedEvent(string StationId, bool IsFavorite, int Count) : IRadioEvent;
