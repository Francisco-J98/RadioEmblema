using System;
using System.Runtime.InteropServices;

namespace RadioEmblema.Audio.Engine;

/// <summary>
/// Declaraciones P/Invoke de AAudio (NDK de Android, <c>libaaudio.so</c>, API 26+).
/// </summary>
/// <remarks>
/// AAudio se usa directamente desde C# porque su hilo de retrollamada es nativo e independiente del bucle
/// principal de Godot, que Android detiene al apagar la pantalla. Así el audio sigue sonando en segundo plano
/// (junto con el servicio en primer plano de la Fase 3). Las funciones de API 28 (uso y tipo de contenido)
/// se invocan protegidas porque pueden no existir en Android 8.
/// </remarks>
internal static unsafe class AAudioNative
{
    /// <summary>Biblioteca del sistema.</summary>
    public const string Library = "libaaudio.so";

    /// <summary>Correcto.</summary>
    public const int Ok = 0;

    /// <summary>Error: dispositivo desconectado (cambio de ruta de audio).</summary>
    public const int ErrorDisconnected = -899;

    /// <summary>Dirección de salida.</summary>
    public const int DirectionOutput = 0;

    /// <summary>Dirección de entrada (captura).</summary>
    public const int DirectionInput = 1;

    /// <summary>Formato PCM de 16 bits.</summary>
    public const int FormatPcmI16 = 1;

    /// <summary>Formato PCM float.</summary>
    public const int FormatPcmFloat = 2;

    /// <summary>Modo compartido.</summary>
    public const int SharingModeShared = 1;

    /// <summary>Modo de rendimiento: ahorro de energía (búferes grandes, ideal para radio en segundo plano).</summary>
    public const int PerformanceModePowerSaving = 11;

    /// <summary>Uso: multimedia.</summary>
    public const int UsageMedia = 1;

    /// <summary>Tipo de contenido: música.</summary>
    public const int ContentTypeMusic = 2;

    /// <summary>Retrollamada: continuar.</summary>
    public const int CallbackResultContinue = 0;

    /// <summary>Retrollamada: detener el flujo.</summary>
    public const int CallbackResultStop = 1;

    [DllImport(Library)]
    public static extern int AAudio_createStreamBuilder(out nint builder);

    [DllImport(Library)]
    public static extern void AAudioStreamBuilder_setDirection(nint builder, int direction);

    [DllImport(Library)]
    public static extern void AAudioStreamBuilder_setDeviceId(nint builder, int deviceId);

    [DllImport(Library)]
    public static extern void AAudioStreamBuilder_setSampleRate(nint builder, int sampleRate);

    [DllImport(Library)]
    public static extern void AAudioStreamBuilder_setChannelCount(nint builder, int channelCount);

    [DllImport(Library)]
    public static extern void AAudioStreamBuilder_setFormat(nint builder, int format);

    [DllImport(Library)]
    public static extern void AAudioStreamBuilder_setSharingMode(nint builder, int sharingMode);

    [DllImport(Library)]
    public static extern void AAudioStreamBuilder_setPerformanceMode(nint builder, int mode);

    [DllImport(Library)]
    public static extern void AAudioStreamBuilder_setUsage(nint builder, int usage);

    [DllImport(Library)]
    public static extern void AAudioStreamBuilder_setContentType(nint builder, int contentType);

    [DllImport(Library)]
    public static extern void AAudioStreamBuilder_setDataCallback(
        nint builder,
        delegate* unmanaged[Cdecl]<nint, nint, nint, int, int> callback,
        nint userData);

    [DllImport(Library)]
    public static extern void AAudioStreamBuilder_setErrorCallback(
        nint builder,
        delegate* unmanaged[Cdecl]<nint, nint, int, void> callback,
        nint userData);

    /// <summary>Preajuste de captura sin procesado (sin AGC ni supresión de ruido), API 28+.</summary>
    public const int InputPresetUnprocessed = 9;

    /// <summary>Preajuste de captura de la entrada (API 28+).</summary>
    /// <param name="builder">Constructor.</param>
    /// <param name="preset">Preajuste.</param>
    [DllImport(Library)]
    public static extern void AAudioStreamBuilder_setInputPreset(nint builder, int preset);

    /// <summary>Abre el flujo configurado.</summary>
    /// <param name="builder">Constructor.</param>
    /// <param name="stream">Flujo abierto.</param>
    /// <returns>Código AAudio.</returns>
    [DllImport(Library)]
    public static extern int AAudioStreamBuilder_openStream(nint builder, out nint stream);

    [DllImport(Library)]
    public static extern int AAudioStreamBuilder_delete(nint builder);

    [DllImport(Library)]
    public static extern int AAudioStream_requestStart(nint stream);

    [DllImport(Library)]
    public static extern int AAudioStream_requestStop(nint stream);

    [DllImport(Library)]
    public static extern int AAudioStream_close(nint stream);

    [DllImport(Library)]
    public static extern int AAudioStream_getSampleRate(nint stream);

    [DllImport(Library)]
    public static extern int AAudioStream_getChannelCount(nint stream);

    /// <summary>Dispositivo que usa de verdad el flujo (puede no ser el pedido).</summary>
    /// <param name="stream">Flujo.</param>
    /// <returns>Id de <c>AudioDeviceInfo</c>, o 0 si el sistema aún no lo ha asignado.</returns>
    [DllImport(Library)]
    public static extern int AAudioStream_getDeviceId(nint stream);

    [DllImport(Library)]
    public static extern int AAudioStream_getFramesPerBurst(nint stream);

    [DllImport(Library)]
    public static extern int AAudioStream_setBufferSizeInFrames(nint stream, int numFrames);

    [DllImport(Library)]
    public static extern nint AAudio_convertResultToText(int result);

    /// <summary>Texto descriptivo de un código de resultado de AAudio.</summary>
    /// <param name="result">Código.</param>
    /// <returns>Texto (en inglés, del sistema) o el número.</returns>
    public static string ResultText(int result)
    {
        try
        {
            return Marshal.PtrToStringUTF8(AAudio_convertResultToText(result)) ?? result.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (EntryPointNotFoundException)
        {
            return result.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Aplica uso y tipo de contenido si el sistema los soporta (API 28+).</summary>
    /// <param name="builder">Constructor de flujo.</param>
    public static void TrySetMediaAttributes(nint builder)
    {
        try
        {
            AAudioStreamBuilder_setUsage(builder, UsageMedia);
            AAudioStreamBuilder_setContentType(builder, ContentTypeMusic);
        }
        catch (EntryPointNotFoundException)
        {
            // Android 8.x: se usan los valores por defecto (multimedia).
        }
    }
}
