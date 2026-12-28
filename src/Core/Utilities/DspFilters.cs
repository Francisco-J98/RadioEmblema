using System;
using System.Runtime.CompilerServices;

namespace RadioEmblema.Core.Utilities;

/// <summary>
/// Número complejo de simple precisión (8 bytes) para procesado IQ. Inmutable y sin referencias.
/// </summary>
/// <param name="Re">Parte real (I).</param>
/// <param name="Im">Parte imaginaria (Q).</param>
public readonly record struct ComplexF(float Re, float Im)
{
    /// <summary>Módulo al cuadrado (potencia instantánea), sin raíz cuadrada.</summary>
    public float MagnitudeSquared => (Re * Re) + (Im * Im);

    /// <summary>Módulo (envolvente, usado en demodulación AM).</summary>
    public float Magnitude => MathF.Sqrt(MagnitudeSquared);

    /// <summary>Fase en radianes.</summary>
    public float Phase => MathF.Atan2(Im, Re);

    /// <summary>Conjugado.</summary>
    public ComplexF Conjugate => new(Re, -Im);

    /// <summary>Producto complejo.</summary>
    /// <param name="a">Primer factor.</param>
    /// <param name="b">Segundo factor.</param>
    /// <returns>a·b.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ComplexF operator *(ComplexF a, ComplexF b) =>
        new((a.Re * b.Re) - (a.Im * b.Im), (a.Re * b.Im) + (a.Im * b.Re));

    /// <summary>Suma compleja.</summary>
    /// <param name="a">Primer sumando.</param>
    /// <param name="b">Segundo sumando.</param>
    /// <returns>a+b.</returns>
    public static ComplexF operator +(ComplexF a, ComplexF b) => new(a.Re + b.Re, a.Im + b.Im);

    /// <summary>Escalado por real.</summary>
    /// <param name="a">Complejo.</param>
    /// <param name="k">Escalar.</param>
    /// <returns>k·a.</returns>
    public static ComplexF operator *(ComplexF a, float k) => new(a.Re * k, a.Im * k);

    /// <summary>Crea el fasor unitario e^(jθ).</summary>
    /// <param name="theta">Ángulo en radianes.</param>
    /// <returns>Fasor.</returns>
    public static ComplexF FromPolar(float theta)
    {
        (float sin, float cos) = MathF.SinCos(theta);
        return new ComplexF(cos, sin);
    }
}

/// <summary>
/// Filtro IIR bicuadrático (forma directa transpuesta II) con diseños RBJ (Audio EQ Cookbook).
/// Struct mutable: se usa como campo y se procesa por referencia; no asigna memoria.
/// </summary>
/// <remarks>Coste: 5 multiplicaciones y 4 sumas por muestra. Estado de 2 muestras.</remarks>
public struct BiquadFilter
{
    private float _b0;
    private float _b1;
    private float _b2;
    private float _a1;
    private float _a2;
    private float _z1;
    private float _z2;

    /// <summary>Diseña un paso bajo de 2.º orden.</summary>
    /// <param name="cutoffHz">Corte en Hz.</param>
    /// <param name="sampleRateHz">Muestreo en Hz.</param>
    /// <param name="q">Factor Q (0,7071 = Butterworth).</param>
    /// <returns>Filtro configurado y con estado a cero.</returns>
    public static BiquadFilter LowPass(float cutoffHz, float sampleRateHz, float q = 0.70710678f)
    {
        (float cosW, float alpha) = Prepare(cutoffHz, sampleRateHz, q);
        float b1 = 1f - cosW;
        return Normalize(b1 / 2f, b1, b1 / 2f, 1f + alpha, -2f * cosW, 1f - alpha);
    }

    /// <summary>Diseña un paso alto de 2.º orden.</summary>
    /// <param name="cutoffHz">Corte en Hz.</param>
    /// <param name="sampleRateHz">Muestreo en Hz.</param>
    /// <param name="q">Factor Q.</param>
    /// <returns>Filtro configurado.</returns>
    public static BiquadFilter HighPass(float cutoffHz, float sampleRateHz, float q = 0.70710678f)
    {
        (float cosW, float alpha) = Prepare(cutoffHz, sampleRateHz, q);
        float b1 = 1f + cosW;
        return Normalize(b1 / 2f, -b1, b1 / 2f, 1f + alpha, -2f * cosW, 1f - alpha);
    }

    /// <summary>Diseña un paso banda de ganancia de pico 0 dB (p. ej. extraer el piloto de 19 kHz o la subportadora RDS de 57 kHz).</summary>
    /// <param name="centerHz">Frecuencia central.</param>
    /// <param name="sampleRateHz">Muestreo.</param>
    /// <param name="q">Factor Q (selectividad).</param>
    /// <returns>Filtro configurado.</returns>
    public static BiquadFilter BandPass(float centerHz, float sampleRateHz, float q)
    {
        (float cosW, float alpha) = Prepare(centerHz, sampleRateHz, q);
        return Normalize(alpha, 0f, -alpha, 1f + alpha, -2f * cosW, 1f - alpha);
    }

    /// <summary>Procesa una muestra.</summary>
    /// <param name="x">Entrada.</param>
    /// <returns>Salida.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Process(float x)
    {
        float y = (_b0 * x) + _z1;
        _z1 = (_b1 * x) - (_a1 * y) + _z2;
        _z2 = (_b2 * x) - (_a2 * y);
        return y;
    }

    /// <summary>Procesa un bloque in situ.</summary>
    /// <param name="samples">Muestras.</param>
    public void Process(Span<float> samples)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = Process(samples[i]);
        }
    }

    /// <summary>Pone el estado interno a cero (p. ej. al cambiar de frecuencia).</summary>
    public void Reset()
    {
        _z1 = 0f;
        _z2 = 0f;
    }

    private static (float CosW, float Alpha) Prepare(float freqHz, float sampleRateHz, float q)
    {
        Guard.FiniteInRange(sampleRateHz, 1, float.MaxValue, nameof(sampleRateHz));
        Guard.FiniteInRange(freqHz, float.Epsilon, sampleRateHz / 2f, nameof(freqHz));
        Guard.FiniteInRange(q, 0.01, 1000, nameof(q));
        float w0 = DspMath.TwoPi * freqHz / sampleRateHz;
        (float sin, float cos) = MathF.SinCos(w0);
        return (cos, sin / (2f * q));
    }

    private static BiquadFilter Normalize(float b0, float b1, float b2, float a0, float a1, float a2)
    {
        float inv = 1f / a0;
        return new BiquadFilter
        {
            _b0 = b0 * inv,
            _b1 = b1 * inv,
            _b2 = b2 * inv,
            _a1 = a1 * inv,
            _a2 = a2 * inv,
        };
    }
}

/// <summary>Filtro de un polo (paso bajo exponencial), usado para el desénfasis FM de 50 µs y suavizados.</summary>
public struct OnePoleLowPass
{
    private float _alpha;
    private float _state;

    /// <summary>Crea el filtro a partir de una constante de tiempo.</summary>
    /// <param name="tauSeconds">Constante de tiempo (50e-6 para desénfasis FM en España).</param>
    /// <param name="sampleRateHz">Muestreo.</param>
    /// <returns>Filtro configurado.</returns>
    public static OnePoleLowPass FromTimeConstant(float tauSeconds, float sampleRateHz) =>
        new() { _alpha = DspMath.OnePoleAlpha(tauSeconds, sampleRateHz) };

    /// <summary>Procesa una muestra.</summary>
    /// <param name="x">Entrada.</param>
    /// <returns>Salida filtrada.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Process(float x)
    {
        _state += _alpha * (x - _state);
        return _state;
    }

    /// <summary>Procesa un bloque in situ.</summary>
    /// <param name="samples">Muestras.</param>
    public void Process(Span<float> samples)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = Process(samples[i]);
        }
    }

    /// <summary>Reinicia el estado.</summary>
    public void Reset() => _state = 0f;
}

/// <summary>Eliminador de componente continua (paso alto de 1.er orden: y = x − x₋₁ + R·y₋₁).</summary>
public struct DcBlocker
{
    private float _r;
    private float _prevX;
    private float _prevY;

    /// <summary>Crea el filtro.</summary>
    /// <param name="r">Polo (0,995–0,9995 habitual; más cerca de 1 = corte más bajo).</param>
    /// <returns>Filtro configurado.</returns>
    public static DcBlocker Create(float r = 0.995f)
    {
        Guard.FiniteInRange(r, 0.5, 0.99999, nameof(r));
        return new DcBlocker { _r = r };
    }

    /// <summary>Procesa una muestra.</summary>
    /// <param name="x">Entrada.</param>
    /// <returns>Salida sin continua.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Process(float x)
    {
        float y = x - _prevX + (_r * _prevY);
        _prevX = x;
        _prevY = y;
        return y;
    }

    /// <summary>Procesa un bloque in situ.</summary>
    /// <param name="samples">Muestras.</param>
    public void Process(Span<float> samples)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = Process(samples[i]);
        }
    }

    /// <summary>Reinicia el estado.</summary>
    public void Reset()
    {
        _prevX = 0f;
        _prevY = 0f;
    }
}
