using System;
using System.Threading;
using System.Threading.Tasks;
using RadioEmblema.Core.Models;

namespace RadioEmblema.Core.Interfaces;

/// <summary>
/// Fuente de audio de radio (Internet o hardware USB). El motor de audio la consume en modo
/// «pull» desde su hilo de mezcla mediante <see cref="ReadSamples"/>, que nunca debe asignar memoria.
/// </summary>
/// <remarks>
/// Contrato de hilos:
/// <list type="bullet">
/// <item><description><see cref="StartAsync"/> y <see cref="StopAsync"/> se invocan desde el hilo principal.</description></item>
/// <item><description><see cref="ReadSamples"/> se invoca desde el hilo de audio; debe ser no bloqueante y Zero-GC.</description></item>
/// <item><description>Los cambios de estado se notifican por el <c>EventBus</c> (no hay eventos .NET para evitar cierres capturados).</description></item>
/// </list>
/// </remarks>
public interface IRadioSource : IAsyncDisposable
{
    /// <summary>Tipo de fuente.</summary>
    SourceKind Kind { get; }

    /// <summary>Estado actual de reproducción (lectura atómica).</summary>
    PlaybackState State { get; }

    /// <summary>Frecuencia de muestreo de salida en Hz (p. ej. 48000).</summary>
    int SampleRate { get; }

    /// <summary>Número de canales de salida (1 = mono, 2 = estéreo).</summary>
    int Channels { get; }

    /// <summary>Indica si la fuente puede atender la petición (p. ej. Internet requiere flujo; USB, frecuencia).</summary>
    /// <param name="request">Petición de sintonía.</param>
    /// <returns><c>true</c> si es compatible.</returns>
    bool CanTune(in TuneRequest request);

    /// <summary>Inicia (o cambia) la reproducción de forma asíncrona.</summary>
    /// <param name="request">Emisora o frecuencia a sintonizar.</param>
    /// <param name="cancellationToken">Cancelación cooperativa.</param>
    /// <returns>Tarea que finaliza cuando la fuente ha empezado a almacenar datos.</returns>
    /// <exception cref="Utilities.RadioEmblemaException">Si la fuente no puede iniciarse.</exception>
    Task StartAsync(TuneRequest request, CancellationToken cancellationToken);

    /// <summary>Detiene la reproducción y libera conexiones (idempotente).</summary>
    /// <param name="cancellationToken">Cancelación cooperativa.</param>
    /// <returns>Tarea de parada.</returns>
    Task StopAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Copia hasta <c>destination.Length</c> muestras PCM float intercaladas en [-1, 1].
    /// Zero-GC y no bloqueante: si no hay datos suficientes devuelve menos muestras.
    /// </summary>
    /// <param name="destination">Búfer de destino proporcionado por el motor.</param>
    /// <returns>Número de muestras escritas (múltiplo de <see cref="Channels"/>).</returns>
    int ReadSamples(Span<float> destination);
}

/// <summary>
/// Fuente con búfer interno cuyo nivel puede consultarse. El motor de audio lo usa para corregir la deriva
/// entre el reloj del emisor (o del receptor USB) y el del dispositivo, ajustando finamente el remuestreo.
/// </summary>
public interface IBufferedRadioSource : IRadioSource
{
    /// <summary>Nivel del búfer en [0, 1] (lectura sin bloqueo desde el hilo de audio).</summary>
    float BufferFillRatio { get; }

    /// <summary>Nivel objetivo del búfer en [0, 1] (p. ej. 0,5).</summary>
    float TargetFillRatio { get; }
}

/// <summary>
/// Fuente que admite pausa rápida sin cerrar la conexión (al reanudar se descarta lo acumulado para volver al directo).
/// </summary>
public interface IPausableRadioSource : IRadioSource
{
    /// <summary>Pausa la entrega de audio manteniendo la conexión.</summary>
    void Pause();

    /// <summary>Reanuda en directo.</summary>
    void Resume();
}

/// <summary>Fuente que sabe de qué catálogo sale la dirección que está usando.</summary>
public interface IStreamProvenance
{
    /// <summary>Indica si la dirección en uso procede de Radio-Browser y no del catálogo integrado (lectura atómica).</summary>
    bool IsCommunityEndpoint { get; }
}
