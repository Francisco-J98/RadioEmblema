using System;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Audio.Streaming;

/// <summary>
/// Selección del decodificador de audio comprimido según el sistema operativo en ejecución.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description><b>Android:</b> <see cref="MediaCodecDecoder"/> (MP3, AAC, Vorbis y Opus).</description></item>
/// <item><description><b>Windows:</b> <see cref="MediaFoundationDecoder"/> (MP3 y AAC).</description></item>
/// <item><description><b>Linux y resto:</b> <see cref="ManagedAudioDecoders"/> (MP3 y AAC en C#).</description></item>
/// </list>
/// En Android y Windows, si el decodificador del sistema no puede abrir un flujo MP3 o AAC, se usa el de C# como
/// alternativa. Los flujos Ogg sin decodificador se descartan y la fuente pasa al siguiente servidor de la emisora.
/// La fábrica es un método estático: crear un decodificador ocurre una vez por conexión, fuera del hilo de audio.
/// </remarks>
public static class PlatformAudioDecoders
{
    private static int _fallbackLogged;

    /// <summary>Nombre del decodificador principal de esta plataforma (para el registro y los diagnósticos).</summary>
    public static string BackendName =>
        OperatingSystem.IsAndroid() ? "MediaCodec (Android), con alternativa en C#"
        : OperatingSystem.IsWindows() ? "Media Foundation (Windows), con alternativa en C#"
        : "decodificadores en C# (NLayer y SharpJaad)";

    /// <summary>Indica si esta plataforma puede reproducir emisoras por Internet (todas: MP3 y AAC como mínimo).</summary>
    public static bool IsSupported => true;

    /// <summary>
    /// Crea el decodificador del códec: primero el del sistema (MediaCodec o Media Foundation) y, si no existe o no
    /// puede abrir el formato, el escrito en C# (<see cref="ManagedAudioDecoders"/>).
    /// </summary>
    /// <param name="codec">Códec del flujo.</param>
    /// <param name="sampleRate">Frecuencia de muestreo.</param>
    /// <param name="channels">Canales.</param>
    /// <param name="csd0">Datos de configuración 0 (Ogg), o vacío.</param>
    /// <param name="csd1">Datos de configuración 1 (Vorbis), o vacío.</param>
    /// <param name="preSkip">Muestras iniciales a descartar (Opus).</param>
    /// <returns>Decodificador listo.</returns>
    /// <exception cref="RadioEmblemaException">Si ningún decodificador admite el formato.</exception>
    public static IAudioDecoder Create(StreamCodec codec, int sampleRate, int channels, ReadOnlySpan<byte> csd0, ReadOnlySpan<byte> csd1, int preSkip)
    {
        bool android = OperatingSystem.IsAndroid();
        if (!android && !OperatingSystem.IsWindows())
        {
            return ManagedAudioDecoders.Create(codec, sampleRate, channels);
        }

        try
        {
            return android
                ? MediaCodecDecoder.Create(codec, sampleRate, channels, csd0, csd1, preSkip)
                : MediaFoundationDecoder.Create(codec, sampleRate, channels, csd0, csd1, preSkip);
        }
        catch (Exception ex) when (ManagedAudioDecoders.Supports(codec)
            && ex is RadioEmblemaException or DllNotFoundException or EntryPointNotFoundException or System.Runtime.InteropServices.COMException or InvalidCastException)
        {
            if (System.Threading.Interlocked.Exchange(ref _fallbackLogged, 1) == 0)
            {
                AppLog.Warning("El decodificador de audio del sistema no está disponible; se usa el decodificador en C#.", ex);
            }

            return ManagedAudioDecoders.Create(codec, sampleRate, channels);
        }
    }
}
