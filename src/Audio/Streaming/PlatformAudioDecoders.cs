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
/// <item><description><b>Windows:</b> <see cref="MediaFoundationDecoder"/> (MP3 y AAC; los flujos Ogg se descartan
/// y la fuente pasa al siguiente servidor de la emisora).</description></item>
/// <item><description><b>Otros:</b> no hay decodificador; se lanza <see cref="ErrorCode.FormatoNoSoportado"/>.</description></item>
/// </list>
/// La comprobación del sistema es una llamada sin asignaciones y la fábrica es un método estático: crear un
/// decodificador no genera basura más allá del propio objeto (uno por conexión, fuera del hilo de audio).
/// </remarks>
public static class PlatformAudioDecoders
{
    /// <summary>Nombre legible del decodificador disponible en esta plataforma (para diagnósticos).</summary>
    public static string BackendName =>
        OperatingSystem.IsAndroid() ? "MediaCodec (Android)"
        : OperatingSystem.IsWindows() ? "Media Foundation (Windows)"
        : "ninguno";

    /// <summary>Indica si esta plataforma puede reproducir radio por Internet.</summary>
    public static bool IsSupported => OperatingSystem.IsAndroid() || OperatingSystem.IsWindows();

    /// <summary>Fábrica compatible con <see cref="AudioDecoderFactory"/> que delega en el decodificador del sistema.</summary>
    /// <param name="codec">Códec del flujo.</param>
    /// <param name="sampleRate">Frecuencia declarada.</param>
    /// <param name="channels">Canales declarados.</param>
    /// <param name="csd0">Configuración 0 (Ogg).</param>
    /// <param name="csd1">Configuración 1 (Vorbis).</param>
    /// <param name="preSkip">Pre-skip de Opus.</param>
    /// <returns>Decodificador listo.</returns>
    /// <exception cref="RadioEmblemaException">Si la plataforma o el formato no están soportados.</exception>
    public static IAudioDecoder Create(StreamCodec codec, int sampleRate, int channels, ReadOnlySpan<byte> csd0, ReadOnlySpan<byte> csd1, int preSkip)
    {
        if (OperatingSystem.IsAndroid())
        {
            return MediaCodecDecoder.Create(codec, sampleRate, channels, csd0, csd1, preSkip);
        }

        if (OperatingSystem.IsWindows())
        {
            return MediaFoundationDecoder.Create(codec, sampleRate, channels, csd0, csd1, preSkip);
        }

        throw new RadioEmblemaException(ErrorCode.FormatoNoSoportado, "La radio por Internet solo está disponible en Android y Windows.");
    }
}
