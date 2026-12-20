using System;

namespace RadioEmblema.Core.Interfaces;

/// <summary>
/// Productor de audio invocado por una salida de audio desde su hilo de tiempo real.
/// </summary>
public interface IAudioRenderer
{
    /// <summary>
    /// Rellena el búfer con audio intercalado en [-1, 1]. Se llama desde el hilo de audio del sistema:
    /// debe ser Zero-GC, no bloquear y no lanzar excepciones.
    /// </summary>
    /// <param name="destination">Búfer intercalado (tramas × canales).</param>
    /// <param name="channels">Canales del búfer.</param>
    /// <param name="sampleRate">Frecuencia de muestreo de la salida.</param>
    void Render(Span<float> destination, int channels, int sampleRate);
}

/// <summary>
/// Dispositivo de salida de audio. En Android se usa AAudio (independiente del bucle de Godot, de modo que
/// sigue sonando con la pantalla apagada); en escritorio y editor, un <c>AudioStreamGenerator</c> de Godot.
/// </summary>
public interface IAudioOutput : IDisposable
{
    /// <summary>Nombre descriptivo de la implementación (para diagnóstico).</summary>
    string OutputName { get; }

    /// <summary>Indica si está sonando.</summary>
    bool IsRunning { get; }

    /// <summary>Frecuencia de muestreo efectiva (la negocia el sistema al arrancar).</summary>
    int SampleRate { get; }

    /// <summary>Canales de salida (2).</summary>
    int Channels { get; }

    /// <summary>Abre el dispositivo y empieza a pedir audio al renderizador.</summary>
    /// <param name="renderer">Productor de audio.</param>
    /// <exception cref="Utilities.RadioEmblemaException">Si no se puede abrir el dispositivo.</exception>
    void Start(IAudioRenderer renderer);

    /// <summary>Detiene y cierra el dispositivo (idempotente).</summary>
    void Stop();
}

/// <summary>Formato PCM producido por un decodificador.</summary>
/// <param name="SampleRate">Frecuencia de muestreo en Hz.</param>
/// <param name="Channels">Canales intercalados.</param>
public readonly record struct PcmFormat(int SampleRate, int Channels)
{
    /// <summary>Indica si el formato es utilizable.</summary>
    public bool IsValid => SampleRate is >= 8_000 and <= 192_000 && Channels is >= 1 and <= 2;
}

/// <summary>
/// Decodificador de audio comprimido por unidades de acceso (una trama MP3, una trama ADTS AAC o un paquete Ogg).
/// </summary>
/// <remarks>Uso desde un único hilo (el de red/decodificación). Implementaciones Zero-GC en estado estable.</remarks>
public interface IAudioDecoder : IDisposable
{
    /// <summary>Formato de salida conocido tras decodificar la primera trama (<c>default</c> antes).</summary>
    PcmFormat OutputFormat { get; }

    /// <summary>Entrega una unidad de acceso completa al decodificador.</summary>
    /// <param name="accessUnit">Trama comprimida.</param>
    /// <param name="presentationTimeUs">Marca de tiempo en microsegundos (monótona).</param>
    /// <returns><c>true</c> si se aceptó; <c>false</c> si el decodificador está lleno (reintentar tras <see cref="DrainPcm"/>).</returns>
    bool SubmitFrame(ReadOnlySpan<byte> accessUnit, long presentationTimeUs);

    /// <summary>Extrae audio decodificado como float intercalado.</summary>
    /// <param name="destination">Destino.</param>
    /// <returns>Muestras escritas (múltiplo de canales).</returns>
    int DrainPcm(Span<float> destination);

    /// <summary>Descarta el estado interno (tras un corte o cambio de emisora).</summary>
    void Flush();
}
