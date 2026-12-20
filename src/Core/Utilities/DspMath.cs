using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace RadioEmblema.Core.Utilities;

/// <summary>Tipos de ventana para diseño de filtros FIR y análisis espectral.</summary>
public enum WindowType : byte
{
    /// <summary>Rectangular (sin ventana).</summary>
    Rectangular = 0,

    /// <summary>Hann.</summary>
    Hann = 1,

    /// <summary>Hamming.</summary>
    Hamming = 2,

    /// <summary>Blackman (atenuación de lóbulos ~58 dB).</summary>
    Blackman = 3,

    /// <summary>Blackman-Harris de 4 términos (~92 dB).</summary>
    BlackmanHarris = 4,
}

/// <summary>
/// Matemática DSP reutilizable para la demodulación AM/FM y el procesado de audio.
/// Todas las rutinas operan sobre <see cref="Span{T}"/> sin asignar memoria y, donde procede,
/// usan SIMD con <see cref="Vector{T}"/>.
/// </summary>
public static class DspMath
{
    /// <summary>2π en simple precisión.</summary>
    public const float TwoPi = MathF.PI * 2f;

    /// <summary>Nivel mínimo representable en dBFS (silencio digital).</summary>
    public const float MinDbfs = -120f;

    /// <summary>Constante de tiempo de desénfasis FM en Europa (50 µs).</summary>
    public const float FmDeemphasisTauEurope = 50e-6f;

    /// <summary>Convierte una amplitud lineal (0–1) a dBFS, saturando en <see cref="MinDbfs"/>.</summary>
    /// <param name="amplitude">Amplitud lineal.</param>
    /// <returns>Nivel en dBFS.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float AmplitudeToDbfs(float amplitude) =>
        amplitude <= 1e-6f ? MinDbfs : MathF.Max(MinDbfs, 20f * MathF.Log10(amplitude));

    /// <summary>Convierte dB a amplitud lineal.</summary>
    /// <param name="db">Decibelios.</param>
    /// <returns>Factor lineal.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float DbToAmplitude(float db) => MathF.Pow(10f, db / 20f);

    /// <summary>Convierte una potencia lineal a dB.</summary>
    /// <param name="power">Potencia lineal.</param>
    /// <returns>dB, saturado en <see cref="MinDbfs"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float PowerToDb(float power) =>
        power <= 1e-12f ? MinDbfs : MathF.Max(MinDbfs, 10f * MathF.Log10(power));

    /// <summary>
    /// Arcotangente de dos argumentos rápida (error máx. &lt; 3e-4 rad, medido) para el discriminador FM.
    /// Reduce al primer octante y aplica un polinomio minimax de grado 7; sin ramas costosas ni llamadas a la libm.
    /// </summary>
    /// <param name="y">Componente imaginaria.</param>
    /// <param name="x">Componente real.</param>
    /// <returns>Ángulo en [−π, π]; 0 si ambos son cero.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float FastAtan2(float y, float x)
    {
        float ax = MathF.Abs(x);
        float ay = MathF.Abs(y);
        float max = MathF.Max(ax, ay);
        if (max == 0f)
        {
            return 0f;
        }

        float a = MathF.Min(ax, ay) / max;
        float s = a * a;
        float r = ((((-0.0464964749f * s) + 0.15931422f) * s) - 0.327622764f) * s * a + a;
        if (ay > ax)
        {
            r = (MathF.PI / 2f) - r;
        }

        if (x < 0f)
        {
            r = MathF.PI - r;
        }

        return y < 0f ? -r : r;
    }

    /// <summary>sinc normalizado: sin(πx)/(πx).</summary>
    /// <param name="x">Argumento.</param>
    /// <returns>Valor de sinc.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Sinc(float x)
    {
        if (MathF.Abs(x) < 1e-7f)
        {
            return 1f;
        }

        float px = MathF.PI * x;
        return MathF.Sin(px) / px;
    }

    /// <summary>Saturación suave (tanh racional) para evitar recortes duros en la salida.</summary>
    /// <param name="x">Muestra.</param>
    /// <returns>Muestra limitada a (−1, 1).</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float SoftClip(float x)
    {
        if (x <= -3f)
        {
            return -1f;
        }

        if (x >= 3f)
        {
            return 1f;
        }

        float x2 = x * x;
        return x * (27f + x2) / (27f + (9f * x2));
    }

    /// <summary>Rellena <paramref name="destination"/> con los coeficientes de la ventana indicada (simétrica).</summary>
    /// <param name="destination">Destino, longitud N ≥ 1.</param>
    /// <param name="type">Tipo de ventana.</param>
    public static void FillWindow(Span<float> destination, WindowType type)
    {
        int n = destination.Length;
        if (n == 0)
        {
            return;
        }

        if (n == 1)
        {
            destination[0] = 1f;
            return;
        }

        float denom = n - 1;
        for (int i = 0; i < n; i++)
        {
            float t = TwoPi * i / denom;
            destination[i] = type switch
            {
                WindowType.Rectangular => 1f,
                WindowType.Hann => 0.5f - (0.5f * MathF.Cos(t)),
                WindowType.Hamming => 0.54f - (0.46f * MathF.Cos(t)),
                WindowType.Blackman => 0.42f - (0.5f * MathF.Cos(t)) + (0.08f * MathF.Cos(2f * t)),
                WindowType.BlackmanHarris => 0.35875f - (0.48829f * MathF.Cos(t)) + (0.14128f * MathF.Cos(2f * t)) - (0.01168f * MathF.Cos(3f * t)),
                _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Ventana no soportada."),
            };
        }
    }

    /// <summary>
    /// Diseña un FIR paso bajo de fase lineal por el método de ventana (sinc enventanado),
    /// normalizado a ganancia unitaria en continua. Coste O(N); sin asignaciones.
    /// </summary>
    /// <param name="taps">Destino de coeficientes (N impar recomendado).</param>
    /// <param name="cutoffHz">Frecuencia de corte.</param>
    /// <param name="sampleRateHz">Frecuencia de muestreo.</param>
    /// <param name="window">Ventana.</param>
    /// <exception cref="ArgumentOutOfRangeException">Si el corte no está en (0, fs/2).</exception>
    public static void DesignLowPass(Span<float> taps, float cutoffHz, float sampleRateHz, WindowType window = WindowType.Blackman)
    {
        Guard.Positive(taps.Length, nameof(taps));
        Guard.FiniteInRange(sampleRateHz, 1, float.MaxValue, nameof(sampleRateHz));
        Guard.FiniteInRange(cutoffHz, float.Epsilon, sampleRateHz / 2f, nameof(cutoffHz));

        FillWindow(taps, window);
        float fc = cutoffHz / sampleRateHz;
        float middle = (taps.Length - 1) / 2f;
        float sum = 0f;
        for (int i = 0; i < taps.Length; i++)
        {
            float h = 2f * fc * Sinc(2f * fc * (i - middle)) * taps[i];
            taps[i] = h;
            sum += h;
        }

        if (MathF.Abs(sum) > 1e-12f)
        {
            Scale(taps, 1f / sum);
        }
    }

    /// <summary>Multiplica in situ todas las muestras por un factor (SIMD).</summary>
    /// <param name="samples">Muestras.</param>
    /// <param name="factor">Factor.</param>
    public static void Scale(Span<float> samples, float factor)
    {
        int i = 0;
        if (Vector.IsHardwareAccelerated && samples.Length >= Vector<float>.Count)
        {
            var vf = new Vector<float>(factor);
            Span<Vector<float>> vectors = System.Runtime.InteropServices.MemoryMarshal.Cast<float, Vector<float>>(samples);
            for (int v = 0; v < vectors.Length; v++)
            {
                vectors[v] *= vf;
            }

            i = vectors.Length * Vector<float>.Count;
        }

        for (; i < samples.Length; i++)
        {
            samples[i] *= factor;
        }
    }

    /// <summary>Valor eficaz (RMS) de un bloque. O(n), SIMD.</summary>
    /// <param name="samples">Muestras.</param>
    /// <returns>RMS lineal; 0 si el bloque está vacío.</returns>
    public static float Rms(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty)
        {
            return 0f;
        }

        float sum = 0f;
        int i = 0;
        if (Vector.IsHardwareAccelerated && samples.Length >= Vector<float>.Count)
        {
            Vector<float> acc = Vector<float>.Zero;
            ReadOnlySpan<Vector<float>> vectors = System.Runtime.InteropServices.MemoryMarshal.Cast<float, Vector<float>>(samples);
            for (int v = 0; v < vectors.Length; v++)
            {
                acc += vectors[v] * vectors[v];
            }

            sum = Vector.Dot(acc, Vector<float>.One);
            i = vectors.Length * Vector<float>.Count;
        }

        for (; i < samples.Length; i++)
        {
            sum += samples[i] * samples[i];
        }

        return MathF.Sqrt(sum / samples.Length);
    }

    /// <summary>Producto escalar de dos vectores de igual longitud (SIMD). Núcleo de los filtros FIR.</summary>
    /// <param name="a">Primer vector.</param>
    /// <param name="b">Segundo vector (longitud ≥ la de <paramref name="a"/>).</param>
    /// <returns>Σ a[i]·b[i].</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        int n = a.Length;
        float sum = 0f;
        int i = 0;
        if (Vector.IsHardwareAccelerated && n >= Vector<float>.Count)
        {
            Vector<float> acc = Vector<float>.Zero;
            ReadOnlySpan<Vector<float>> va = System.Runtime.InteropServices.MemoryMarshal.Cast<float, Vector<float>>(a);
            ReadOnlySpan<Vector<float>> vb = System.Runtime.InteropServices.MemoryMarshal.Cast<float, Vector<float>>(b[..n]);
            for (int v = 0; v < va.Length; v++)
            {
                acc += va[v] * vb[v];
            }

            sum = Vector.Dot(acc, Vector<float>.One);
            i = va.Length * Vector<float>.Count;
        }

        for (; i < n; i++)
        {
            sum += a[i] * b[i];
        }

        return sum;
    }

    /// <summary>Pico absoluto de un bloque. O(n).</summary>
    /// <param name="samples">Muestras.</param>
    /// <returns>Máximo |x|.</returns>
    public static float Peak(ReadOnlySpan<float> samples)
    {
        float peak = 0f;
        foreach (float s in samples)
        {
            float a = MathF.Abs(s);
            if (a > peak)
            {
                peak = a;
            }
        }

        return peak;
    }

    /// <summary>
    /// Convierte muestras IQ de 8 bits sin signo (formato RTL-SDR, centro 127,5) a float intercalado en [−1, 1].
    /// </summary>
    /// <param name="source">Bytes IQ intercalados (I0, Q0, I1, Q1…).</param>
    /// <param name="destination">Destino float de igual longitud.</param>
    /// <exception cref="ArgumentException">Si el destino es más corto.</exception>
    public static void ConvertIqUInt8ToFloat(ReadOnlySpan<byte> source, Span<float> destination)
    {
        Guard.MinLength(destination.Length, source.Length, nameof(destination));
        const float scale = 1f / 127.5f;
        for (int i = 0; i < source.Length; i++)
        {
            destination[i] = (source[i] - 127.5f) * scale;
        }
    }

    /// <summary>Convierte PCM de 16 bits con signo a float en [−1, 1).</summary>
    /// <param name="source">Muestras de 16 bits.</param>
    /// <param name="destination">Destino de igual longitud.</param>
    public static void ConvertInt16ToFloat(ReadOnlySpan<short> source, Span<float> destination)
    {
        Guard.MinLength(destination.Length, source.Length, nameof(destination));
        const float scale = 1f / 32768f;
        for (int i = 0; i < source.Length; i++)
        {
            destination[i] = source[i] * scale;
        }
    }

    /// <summary>Convierte float [−1, 1] a PCM de 16 bits con signo (con saturación).</summary>
    /// <param name="source">Muestras float.</param>
    /// <param name="destination">Destino de igual longitud.</param>
    public static void ConvertFloatToInt16(ReadOnlySpan<float> source, Span<short> destination)
    {
        Guard.MinLength(destination.Length, source.Length, nameof(destination));
        for (int i = 0; i < source.Length; i++)
        {
            float s = Math.Clamp(source[i], -1f, 1f);
            destination[i] = (short)MathF.Round(s * 32767f);
        }
    }

    /// <summary>
    /// Coeficiente α de un filtro paso bajo de un polo (y += α·(x − y)) para una constante de tiempo.
    /// Para el desénfasis FM europeo use <see cref="FmDeemphasisTauEurope"/>.
    /// </summary>
    /// <param name="tauSeconds">Constante de tiempo en segundos.</param>
    /// <param name="sampleRateHz">Frecuencia de muestreo.</param>
    /// <returns>α en (0, 1].</returns>
    public static float OnePoleAlpha(float tauSeconds, float sampleRateHz)
    {
        Guard.FiniteInRange(tauSeconds, float.Epsilon, 10, nameof(tauSeconds));
        Guard.FiniteInRange(sampleRateHz, 1, float.MaxValue, nameof(sampleRateHz));
        float dt = 1f / sampleRateHz;
        return dt / (tauSeconds + dt);
    }

    /// <summary>
    /// Suavizado exponencial de balística de vúmetro (ataque rápido, caída lenta).
    /// </summary>
    /// <param name="current">Valor mostrado actual.</param>
    /// <param name="target">Nuevo valor medido.</param>
    /// <param name="attack">Coeficiente de subida (0–1).</param>
    /// <param name="release">Coeficiente de bajada (0–1).</param>
    /// <returns>Nuevo valor mostrado.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Ballistics(float current, float target, float attack, float release) =>
        current + ((target - current) * (target > current ? attack : release));

    /// <summary>Mayor potencia de dos ≥ <paramref name="value"/>.</summary>
    /// <param name="value">Valor positivo.</param>
    /// <returns>Potencia de dos.</returns>
    public static int NextPowerOfTwo(int value)
    {
        Guard.InRange(value, 1, 1 << 30, nameof(value));
        return (int)BitOperations.RoundUpToPowerOf2((uint)value);
    }
}
