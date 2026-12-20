using System;

namespace RadioEmblema.Core.Utilities;

/// <summary>
/// Remuestreador continuo de audio intercalado por interpolación cúbica de Hermite (4 puntos).
/// Convierte, por ejemplo, 44,1 kHz (MP3) o 47,5 kHz (FM por SDR) a la frecuencia del dispositivo (48 kHz).
/// </summary>
/// <remarks>
/// <para>Funciona por bloques sin cortes: conserva internamente las 3 últimas tramas de entrada y la
/// posición fraccionaria. La entrada se consume siempre entera; para obtener exactamente N tramas de
/// salida, aliméntese con <see cref="InputFramesFor"/> tramas.</para>
/// <para>Memoria: un array de historia de 3·canales floats; <see cref="Process"/> no asigna.</para>
/// <para>Calidad: suficiente para radiodifusión (respuesta plana hasta ~0,4·fs con ratios cercanos a 1).</para>
/// </remarks>
public sealed class StreamingResampler
{
    private const int HistoryFrames = 3;
    private readonly float[] _history;
    private double _position = 1.0;

    /// <summary>Crea el remuestreador.</summary>
    /// <param name="channels">Canales intercalados (1 o 2).</param>
    /// <param name="inputRate">Frecuencia de entrada en Hz.</param>
    /// <param name="outputRate">Frecuencia de salida en Hz.</param>
    public StreamingResampler(int channels, int inputRate, int outputRate)
    {
        Guard.InRange(channels, 1, 8, nameof(channels));
        Channels = channels;
        _history = new float[HistoryFrames * channels];
        SetRates(inputRate, outputRate);
    }

    /// <summary>Canales intercalados.</summary>
    public int Channels { get; }

    /// <summary>Frecuencia de entrada actual.</summary>
    public int InputRate { get; private set; }

    /// <summary>Frecuencia de salida actual.</summary>
    public int OutputRate { get; private set; }

    /// <summary>Avance de la entrada por cada trama de salida (entrada/salida).</summary>
    public double Step { get; private set; }

    /// <summary>Cambia las frecuencias sin asignar memoria (p. ej. si el flujo pasa de 44,1 a 48 kHz).</summary>
    /// <param name="inputRate">Frecuencia de entrada.</param>
    /// <param name="outputRate">Frecuencia de salida.</param>
    public void SetRates(int inputRate, int outputRate)
    {
        Guard.InRange(inputRate, 1_000, 2_000_000, nameof(inputRate));
        Guard.InRange(outputRate, 1_000, 384_000, nameof(outputRate));
        InputRate = inputRate;
        OutputRate = outputRate;
        Step = inputRate / (double)outputRate;
    }

    /// <summary>
    /// Ajuste fino del ritmo (±0,5 %) para compensar la deriva entre reloj del emisor y del dispositivo
    /// y mantener el búfer en su nivel objetivo.
    /// </summary>
    /// <param name="correction">Factor multiplicativo en [0,995, 1,005].</param>
    public void SetDriftCorrection(double correction) =>
        Step = InputRate / (double)OutputRate * Math.Clamp(correction, 0.995, 1.005);

    /// <summary>Tramas de entrada necesarias para producir exactamente <paramref name="outputFrames"/> tramas.</summary>
    /// <param name="outputFrames">Tramas de salida deseadas.</param>
    /// <returns>Tramas de entrada a suministrar.</returns>
    public int InputFramesFor(int outputFrames) =>
        outputFrames <= 0 ? 0 : (int)Math.Floor(_position + ((outputFrames - 1) * Step));

    /// <summary>
    /// Remuestrea un bloque. Consume toda la entrada y produce tantas tramas como permitan la entrada y el destino.
    /// </summary>
    /// <param name="input">Tramas de entrada intercaladas.</param>
    /// <param name="output">Destino intercalado.</param>
    /// <returns>Tramas de salida producidas.</returns>
    public int Process(ReadOnlySpan<float> input, Span<float> output)
    {
        int ch = Channels;
        int inFrames = input.Length / ch;
        int totalFrames = HistoryFrames + inFrames;
        int maxOut = output.Length / ch;
        int produced = 0;
        double pos = _position;

        while (produced < maxOut)
        {
            int i = (int)pos;
            if (i + 2 >= totalFrames)
            {
                break;
            }

            float t = (float)(pos - i);
            for (int c = 0; c < ch; c++)
            {
                float xm1 = Sample(input, i - 1, c);
                float x0 = Sample(input, i, c);
                float x1 = Sample(input, i + 1, c);
                float x2 = Sample(input, i + 2, c);
                output[(produced * ch) + c] = Hermite(xm1, x0, x1, x2, t);
            }

            produced++;
            pos += Step;
        }

        // Conservar las 3 últimas tramas de la señal concatenada como historia.
        if (inFrames >= HistoryFrames)
        {
            input.Slice((inFrames - HistoryFrames) * ch, HistoryFrames * ch).CopyTo(_history);
        }
        else if (inFrames > 0)
        {
            int keep = HistoryFrames - inFrames;
            _history.AsSpan(inFrames * ch, keep * ch).CopyTo(_history);
            input[..(inFrames * ch)].CopyTo(_history.AsSpan(keep * ch));
        }

        _position = Math.Max(0, pos - inFrames);
        return produced;
    }

    /// <summary>Reinicia historia y fase (al cambiar de emisora).</summary>
    public void Reset()
    {
        Array.Clear(_history);
        _position = 1.0;
    }

    private float Sample(ReadOnlySpan<float> input, int frame, int channel) =>
        frame < HistoryFrames
            ? _history[(Math.Max(frame, 0) * Channels) + channel]
            : input[((frame - HistoryFrames) * Channels) + channel];

    private static float Hermite(float xm1, float x0, float x1, float x2, float t)
    {
        float c1 = 0.5f * (x1 - xm1);
        float c2 = xm1 - (2.5f * x0) + (2f * x1) - (0.5f * x2);
        float c3 = (0.5f * (x2 - xm1)) + (1.5f * (x0 - x1));
        return (((((c3 * t) + c2) * t) + c1) * t) + x0;
    }
}
