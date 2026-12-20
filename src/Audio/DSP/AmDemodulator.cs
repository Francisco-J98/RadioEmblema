using System;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Audio.DSP;

/// <summary>
/// Demodulador AM de envolvente para onda media (canalización de 9 kHz).
/// </summary>
/// <remarks>
/// <para><b>Cadena:</b> IQ 1,14 MS/s → FIR /6 (±40 kHz) → FIR /4 (±4,5 kHz) → |z| → control automático de ganancia
/// sobre la portadora (lento, ≈ 0,5 s) → eliminación de continua → paso bajo de 4,5 kHz → audio mono a 47,5 kHz.</para>
/// <para>El AGC normaliza por el nivel de portadora, de modo que el volumen no depende de la intensidad de la señal
/// y el índice de modulación se traduce directamente en amplitud de audio.</para>
/// <para>Zero-GC: búferes dimensionados en el constructor.</para>
/// </remarks>
public sealed class AmDemodulator : IDemodulator
{
    private readonly ComplexFirDecimator _stage1 = new(6, 31, 40_000f, DspConstants.IqSampleRate);
    private readonly ComplexFirDecimator _stage2 = new(4, 95, 4_500f, DspConstants.MpxRate);
    private readonly float[] _iq1 = new float[((DspConstants.MaxIqBlock / 6) + 2) * 2];
    private readonly float[] _iq2 = new float[((DspConstants.MaxIqBlock / 24) + 2) * 2];
    private DcBlocker _dc;
    private BiquadFilter _audioFilter;
    private SignalMeter _meter;
    private float _carrier;

    /// <summary>Crea el demodulador.</summary>
    public AmDemodulator()
    {
        Reset();
    }

    /// <inheritdoc />
    public DemodulationMode Mode => DemodulationMode.Am;

    /// <inheritdoc />
    public SignalMetrics Metrics => new(_meter.LevelDbfs, _meter.SnrDb, false, false);

    /// <inheritdoc />
    public void Reset()
    {
        _stage1.Reset();
        _stage2.Reset();
        _dc = DcBlocker.Create(0.998f);
        _audioFilter = BiquadFilter.LowPass(4_500f, DspConstants.AudioSampleRate);
        _meter.Reset();
        _carrier = 0f;
    }

    /// <inheritdoc />
    public int Process(ReadOnlySpan<float> iq, Span<float> stereoOut)
    {
        if (iq.Length > DspConstants.MaxIqBlock * 2)
        {
            iq = iq[..(DspConstants.MaxIqBlock * 2)];
        }

        float total = SignalMeter.MeanPower(iq);
        int n1 = _stage1.Process(iq, _iq1);
        int n2 = _stage2.Process(_iq1.AsSpan(0, n1), _iq2);
        _meter.Update(total, DspConstants.IqSampleRate, SignalMeter.MeanPower(_iq2.AsSpan(0, n2)), 9_000f);

        int frames = Math.Min(n2 / 2, stereoOut.Length / 2);
        float carrier = _carrier;
        const float agcRate = 1f / (DspConstants.AudioSampleRate * 0.5f);
        for (int i = 0; i < frames; i++)
        {
            float re = _iq2[2 * i];
            float im = _iq2[(2 * i) + 1];
            float envelope = MathF.Sqrt((re * re) + (im * im));
            carrier = carrier <= 0f ? envelope : carrier + ((envelope - carrier) * agcRate);
            float audio = (envelope / MathF.Max(carrier, 1e-6f)) - 1f;
            audio = _audioFilter.Process(_dc.Process(audio)) * 0.7f;
            stereoOut[2 * i] = audio;
            stereoOut[(2 * i) + 1] = audio;
        }

        _carrier = carrier;
        return frames * 2;
    }
}
