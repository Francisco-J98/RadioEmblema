using System;
using System.Threading;
using RadioEmblema.Core.Models;

namespace RadioEmblema.Core.Interfaces;

/// <summary>
/// Abstracción de un receptor de radio USB (RTL-SDR, Si470x, RDA5807…). La implementación concreta
/// recibe un descriptor de archivo de <c>UsbDeviceConnection</c> obtenido por el puente JNI de Android.
/// </summary>
/// <remarks>
/// Ciclo de vida: <c>Open → SetFrequency/SetGain → StartStreaming → Read… → StopStreaming → Dispose</c>.
/// <see cref="Read"/> se llama desde un hilo de captura dedicado y debe ser Zero-GC.
/// Ante una desconexión física (hot-unplug) todas las operaciones deben fallar con
/// <see cref="Utilities.HardwareDisconnectedException"/> o devolver 0, nunca bloquear indefinidamente.
/// <see cref="IDisposable.Dispose"/> debe liberar de forma determinista los recursos nativos.
/// </remarks>
public interface IRadioHardwareDriver : IDisposable
{
    /// <summary>Información del dispositivo controlado.</summary>
    HardwareDeviceInfo Device { get; }

    /// <summary>Capacidades del sintonizador (disponibles tras <see cref="Open"/>).</summary>
    TunerCapabilities Capabilities { get; }

    /// <summary>Indica si el dispositivo está abierto y operativo.</summary>
    bool IsOpen { get; }

    /// <summary>Indica si se está capturando.</summary>
    bool IsStreaming { get; }

    /// <summary>Frecuencia sintonizada actualmente.</summary>
    Frequency CurrentFrequency { get; }

    /// <summary>Abre el dispositivo a partir del descriptor de archivo nativo de Android.</summary>
    /// <param name="fileDescriptor">Descriptor devuelto por <c>UsbDeviceConnection.getFileDescriptor()</c>.</param>
    /// <exception cref="Utilities.HardwareException">Si el dispositivo no responde o no es compatible.</exception>
    void Open(int fileDescriptor);

    /// <summary>Sintoniza una frecuencia.</summary>
    /// <param name="frequency">Frecuencia dentro de <see cref="TunerCapabilities"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">Si el sintonizador no la cubre.</exception>
    void SetFrequency(Frequency frequency);

    /// <summary>Ajusta la ganancia del sintonizador.</summary>
    /// <param name="gainDb">Ganancia en dB, o <c>null</c> para control automático (AGC).</param>
    void SetGain(float? gainDb);

    /// <summary>Comienza la captura de muestras.</summary>
    void StartStreaming();

    /// <summary>Detiene la captura (idempotente).</summary>
    void StopStreaming();

    /// <summary>
    /// Lee datos crudos en el formato de <see cref="TunerCapabilities.Format"/>.
    /// </summary>
    /// <param name="destination">Búfer de destino (alquilado de un <c>ArrayPool</c> por el llamante).</param>
    /// <returns>Bytes leídos; 0 si no hay datos o el dispositivo se ha desconectado.</returns>
    int Read(Span<byte> destination);

    /// <summary>
    /// Notifica al controlador que Android ha informado de la desconexión física del dispositivo,
    /// para que aborte transferencias pendientes sin tocar el descriptor ya inválido.
    /// </summary>
    void NotifyDetached();
}

/// <summary>
/// Funciones opcionales de los sintonizadores que demodulan por sí mismos (Si470x…): métricas de señal y búsqueda de
/// emisoras por hardware. Las fuentes las usan si el controlador las implementa.
/// </summary>
public interface IHardwareTunerFeatures
{
    /// <summary>Últimas métricas informadas por el chip (actualizadas por el propio controlador).</summary>
    SignalMetrics Metrics { get; }

    /// <summary>Busca la siguiente emisora con la función de búsqueda del chip. Bloquea hasta terminar (≤ 5 s).</summary>
    /// <param name="direction">+1 hacia arriba, −1 hacia abajo.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Frecuencia encontrada, o la actual si no hay ninguna.</returns>
    Frequency Seek(int direction, CancellationToken cancellationToken);
}
