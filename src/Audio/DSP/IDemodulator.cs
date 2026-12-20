using System;
using RadioEmblema.Core.Models;

namespace RadioEmblema.Audio.DSP;

/// <summary>Modo de demodulación.</summary>
public enum DemodulationMode : byte
{
    /// <summary>FM de banda ancha (radiodifusión 87,5–108 MHz), estéreo y RDS.</summary>
    Wfm = 0,

    /// <summary>FM de banda estrecha (±5 kHz), mono.</summary>
    Nfm = 1,

    /// <summary>AM de envolvente (onda media), mono.</summary>
    Am = 2,
}

/// <summary>
/// Demodulador IQ → audio estéreo. Todas las implementaciones trabajan a
/// <see cref="DspConstants.IqSampleRate"/> de entrada y <see cref="DspConstants.AudioSampleRate"/> de salida,
/// reservan sus búferes en el constructor y procesan sin asignaciones.
/// </summary>
public interface IDemodulator
{
    /// <summary>Modo.</summary>
    DemodulationMode Mode { get; }

    /// <summary>Métricas de la señal del último bloque.</summary>
    SignalMetrics Metrics { get; }

    /// <summary>Demodula un bloque de IQ intercalado.</summary>
    /// <param name="iq">Muestras IQ float intercaladas (máx. <see cref="DspConstants.MaxIqBlock"/> complejas).</param>
    /// <param name="stereoOut">Destino estéreo intercalado a 47,5 kHz.</param>
    /// <returns>Muestras escritas (2 por trama).</returns>
    int Process(ReadOnlySpan<float> iq, Span<float> stereoOut);

    /// <summary>Reinicia filtros y lazos (tras cambiar de frecuencia).</summary>
    void Reset();
}

/// <summary>Constantes de la cadena DSP del receptor SDR (elegidas para que todos los diezmados sean enteros).</summary>
public static class DspConstants
{
    /// <summary>Muestreo IQ del RTL-SDR: 1,14 MS/s (dentro del rango estable 0,9–3,2 MS/s).</summary>
    public const int IqSampleRate = 1_140_000;

    /// <summary>Muestreo del discriminador FM (IQ / 3): ±190 kHz, holgado para el canal de 200 kHz.</summary>
    public const int DiscriminatorRate = 380_000;

    /// <summary>Muestreo de la señal MPX (IQ / 6): cubre el RDS en 57 kHz.</summary>
    public const int MpxRate = 190_000;

    /// <summary>Muestreo de audio (MPX / 4). El motor lo remuestrea a la frecuencia del dispositivo.</summary>
    public const int AudioSampleRate = 47_500;

    /// <summary>Muestreo de la banda base RDS (MPX / 10): 16 muestras por bit de 1187,5 bit/s.</summary>
    public const int RdsRate = 19_000;

    /// <summary>Bloque IQ máximo por llamada (muestras complejas).</summary>
    public const int MaxIqBlock = 65_536;

    /// <summary>Desviación de pico de la FM de radiodifusión (Hz).</summary>
    public const float WfmDeviationHz = 75_000f;

    /// <summary>Desviación de pico de la FM estrecha (Hz).</summary>
    public const float NfmDeviationHz = 5_000f;
}
