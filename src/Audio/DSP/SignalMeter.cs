using System;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Audio.DSP;

/// <summary>
/// Estimación de nivel y SNR de un canal a partir de la potencia IQ total y la potencia tras el filtro de canal.
/// </summary>
/// <remarks>
/// SNR ≈ (P_canal − N_canal) / N_canal, con N_canal = densidad de potencia fuera del canal × ancho del canal.
/// Supone ruido plano y sin emisoras adyacentes fuertes; es una medida orientativa para el vúmetro y para el
/// escaneo automático, no una medida de laboratorio. Valores suavizados exponencialmente. Sin asignaciones.
/// </remarks>
public struct SignalMeter
{
    private float _levelDb;
    private float _snrDb;
    private bool _initialized;

    /// <summary>Nivel suavizado en dBFS.</summary>
    public readonly float LevelDbfs => _initialized ? _levelDb : DspMath.MinDbfs;

    /// <summary>SNR suavizada en dB.</summary>
    public readonly float SnrDb => _initialized ? _snrDb : 0f;

    /// <summary>Potencia media |z|² de un bloque IQ intercalado.</summary>
    /// <param name="iq">IQ intercalado.</param>
    /// <returns>Potencia media por muestra compleja.</returns>
    public static float MeanPower(ReadOnlySpan<float> iq)
    {
        if (iq.Length < 2)
        {
            return 0f;
        }

        float rms = DspMath.Rms(iq);
        return rms * rms * 2f;
    }

    /// <summary>Actualiza con un bloque.</summary>
    /// <param name="totalPower">Potencia del IQ completo.</param>
    /// <param name="totalBandwidthHz">Ancho de banda del IQ completo (= muestreo).</param>
    /// <param name="channelPower">Potencia tras el filtro de canal.</param>
    /// <param name="channelBandwidthHz">Ancho del canal.</param>
    public void Update(float totalPower, float totalBandwidthHz, float channelPower, float channelBandwidthHz)
    {
        float outsideDensity = MathF.Max(totalPower - channelPower, 1e-12f) / MathF.Max(totalBandwidthHz - channelBandwidthHz, 1f);
        float channelNoise = MathF.Max(outsideDensity * channelBandwidthHz, 1e-12f);
        float snr = DspMath.PowerToDb(MathF.Max(channelPower - channelNoise, 1e-12f) / channelNoise);
        float level = DspMath.PowerToDb(channelPower);
        if (!_initialized)
        {
            _levelDb = level;
            _snrDb = snr;
            _initialized = true;
            return;
        }

        _levelDb += (level - _levelDb) * 0.2f;
        _snrDb += (snr - _snrDb) * 0.2f;
    }

    /// <summary>Reinicia la medición.</summary>
    public void Reset() => _initialized = false;
}
