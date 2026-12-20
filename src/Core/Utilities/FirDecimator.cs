using System;

namespace RadioEmblema.Core.Utilities;

/// <summary>
/// Filtro FIR paso bajo con diezmado entero para señales reales (MPX, audio).
/// Solo calcula las muestras de salida que se conservan, así que el coste es O(N·taps/factor).
/// </summary>
/// <remarks>
/// La línea de retardo se guarda duplicada (longitud 2·taps) para que la ventana de convolución sea
/// siempre contigua y pueda multiplicarse con <see cref="DspMath.Dot"/> (SIMD), sin módulos ni copias.
/// Memoria: dos arrays creados en el constructor; <see cref="Process"/> no asigna.
/// No es seguro para varios hilos: cada cadena DSP tiene su propia instancia.
/// </remarks>
public sealed class FirDecimator
{
    private readonly float[] _taps;
    private readonly float[] _delay;
    private readonly int _factor;
    private int _pos;
    private int _phase;

    /// <summary>Crea el decimador diseñando un paso bajo con ventana de Blackman.</summary>
    /// <param name="factor">Factor de diezmado (≥ 1).</param>
    /// <param name="tapCount">Número de coeficientes (impar recomendado).</param>
    /// <param name="cutoffHz">Frecuencia de corte.</param>
    /// <param name="inputRateHz">Frecuencia de muestreo de entrada.</param>
    public FirDecimator(int factor, int tapCount, float cutoffHz, float inputRateHz)
    {
        Guard.InRange(factor, 1, 1024, nameof(factor));
        Guard.InRange(tapCount, 1, 4096, nameof(tapCount));
        _factor = factor;
        _taps = new float[tapCount];
        DspMath.DesignLowPass(_taps, cutoffHz, inputRateHz);
        _delay = new float[tapCount * 2];
    }

    /// <summary>Factor de diezmado.</summary>
    public int Factor => _factor;

    /// <summary>Procesa un bloque y devuelve el número de muestras escritas (≈ entrada / factor).</summary>
    /// <param name="input">Muestras de entrada.</param>
    /// <param name="output">Destino; debe admitir al menos <c>input.Length / Factor + 1</c> muestras.</param>
    /// <returns>Muestras escritas.</returns>
    public int Process(ReadOnlySpan<float> input, Span<float> output)
    {
        int n = _taps.Length;
        int written = 0;
        for (int i = 0; i < input.Length; i++)
        {
            _pos = _pos + 1 == n ? 0 : _pos + 1;
            float x = input[i];
            _delay[_pos] = x;
            _delay[_pos + n] = x;
            if (++_phase >= _factor)
            {
                _phase = 0;
                if (written >= output.Length)
                {
                    break;
                }

                output[written++] = DspMath.Dot(_taps, _delay.AsSpan(_pos + 1, n));
            }
        }

        return written;
    }

    /// <summary>Pone a cero la línea de retardo (al cambiar de frecuencia).</summary>
    public void Reset()
    {
        Array.Clear(_delay);
        _phase = 0;
        _pos = 0;
    }
}

/// <summary>
/// Filtro FIR paso bajo con diezmado para señales complejas IQ intercaladas (I0, Q0, I1, Q1…).
/// Misma técnica que <see cref="FirDecimator"/>, con dos líneas de retardo (I y Q) y los mismos coeficientes.
/// </summary>
public sealed class ComplexFirDecimator
{
    private readonly float[] _taps;
    private readonly float[] _delayI;
    private readonly float[] _delayQ;
    private readonly int _factor;
    private int _pos;
    private int _phase;

    /// <summary>Crea el decimador complejo.</summary>
    /// <param name="factor">Factor de diezmado.</param>
    /// <param name="tapCount">Número de coeficientes.</param>
    /// <param name="cutoffHz">Corte (mitad del ancho de canal).</param>
    /// <param name="inputRateHz">Muestreo complejo de entrada.</param>
    public ComplexFirDecimator(int factor, int tapCount, float cutoffHz, float inputRateHz)
    {
        Guard.InRange(factor, 1, 1024, nameof(factor));
        Guard.InRange(tapCount, 1, 4096, nameof(tapCount));
        _factor = factor;
        _taps = new float[tapCount];
        DspMath.DesignLowPass(_taps, cutoffHz, inputRateHz);
        _delayI = new float[tapCount * 2];
        _delayQ = new float[tapCount * 2];
    }

    /// <summary>Factor de diezmado.</summary>
    public int Factor => _factor;

    /// <summary>Procesa IQ intercalado. Devuelve los floats escritos (pares I/Q).</summary>
    /// <param name="iq">Entrada intercalada (longitud par).</param>
    /// <param name="output">Salida intercalada.</param>
    /// <returns>Número de floats escritos (2 por muestra compleja).</returns>
    public int Process(ReadOnlySpan<float> iq, Span<float> output)
    {
        int n = _taps.Length;
        int written = 0;
        for (int i = 0; i + 1 < iq.Length; i += 2)
        {
            _pos = _pos + 1 == n ? 0 : _pos + 1;
            float re = iq[i];
            float im = iq[i + 1];
            _delayI[_pos] = re;
            _delayI[_pos + n] = re;
            _delayQ[_pos] = im;
            _delayQ[_pos + n] = im;
            if (++_phase >= _factor)
            {
                _phase = 0;
                if (written + 1 >= output.Length)
                {
                    break;
                }

                output[written++] = DspMath.Dot(_taps, _delayI.AsSpan(_pos + 1, n));
                output[written++] = DspMath.Dot(_taps, _delayQ.AsSpan(_pos + 1, n));
            }
        }

        return written;
    }

    /// <summary>Pone a cero las líneas de retardo.</summary>
    public void Reset()
    {
        Array.Clear(_delayI);
        Array.Clear(_delayQ);
        _phase = 0;
        _pos = 0;
    }
}
