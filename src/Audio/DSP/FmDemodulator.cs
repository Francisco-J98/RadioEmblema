using System;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Audio.DSP;

/// <summary>
/// Demodulador FM de radiodifusión (WFM) con decodificación estéreo por PLL del piloto de 19 kHz,
/// desénfasis europeo de 50 µs y salida MPX hacia el decodificador RDS; o FM estrecha (NFM) en mono.
/// </summary>
/// <remarks>
/// <para><b>Cadena WFM:</b> IQ 1,14 MS/s → FIR canal /3 (±110 kHz) → discriminador de fase (380 kHz) →
/// FIR /2 → MPX 190 kHz → [PLL 19 kHz → L−R en 38 kHz] y [RDS 57 kHz] → FIR /4 (15 kHz) → 47,5 kHz →
/// desénfasis 50 µs → eliminación de continua.</para>
/// <para><b>Cadena NFM:</b> IQ → FIR /6 → FIR /4 (±8 kHz) → discriminador → audio mono.</para>
/// <para><b>Memoria:</b> todos los búferes intermedios se dimensionan en el constructor para
/// <see cref="DspConstants.MaxIqBlock"/>; <see cref="Process"/> es Zero-GC.</para>
/// <para><b>Coste:</b> ≈ 45 M MAC/s en WFM (FIR vectorizados con SIMD), asumible en un móvil arm64.</para>
/// </remarks>
public sealed class FmDemodulator : IDemodulator
{
    private const float PilotHz = 19_000f;

    private readonly ComplexFirDecimator _channel;
    private readonly ComplexFirDecimator? _nfmChannel2;
    private readonly FirDecimator? _mpxDecimator;
    private readonly FirDecimator? _sumDecimator;
    private readonly FirDecimator? _diffDecimator;
    private readonly float[] _iqChannel;
    private readonly float[] _iqChannel2;
    private readonly float[] _disc;
    private readonly float[] _mpx;
    private readonly float[] _diffMpx;
    private readonly float[] _sum;
    private readonly float[] _diff;
    private BiquadFilter _pilotFilter;
    private OnePoleLowPass _deemphL;
    private OnePoleLowPass _deemphR;
    private DcBlocker _dcL;
    private DcBlocker _dcR;
    private SignalMeter _meter;
    private float _prevRe;
    private float _prevIm;
    private double _pllPhase;
    private double _pllFreq;
    private float _pilotPower;
    private float _lockMetric;
    private float _stereoBlend;
    private bool _stereo;

    /// <summary>Crea el demodulador.</summary>
    /// <param name="mode"><see cref="DemodulationMode.Wfm"/> o <see cref="DemodulationMode.Nfm"/>.</param>
    /// <param name="rds">Decodificador RDS al que enviar la MPX (solo WFM); opcional.</param>
    public FmDemodulator(DemodulationMode mode, RdsDecoder? rds = null)
    {
        if (mode is not (DemodulationMode.Wfm or DemodulationMode.Nfm))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Modo FM no válido.");
        }

        Mode = mode;
        Rds = mode == DemodulationMode.Wfm ? rds : null;
        int maxIq = DspConstants.MaxIqBlock;
        if (mode == DemodulationMode.Wfm)
        {
            _channel = new ComplexFirDecimator(3, 31, 110_000f, DspConstants.IqSampleRate);
            _mpxDecimator = new FirDecimator(2, 31, 68_000f, DspConstants.DiscriminatorRate);
            _sumDecimator = new FirDecimator(4, 127, 15_500f, DspConstants.MpxRate);
            _diffDecimator = new FirDecimator(4, 127, 15_500f, DspConstants.MpxRate);
            _iqChannel = new float[((maxIq / 3) + 2) * 2];
            _iqChannel2 = Array.Empty<float>();
            _disc = new float[(maxIq / 3) + 2];
            _mpx = new float[(maxIq / 6) + 2];
            _diffMpx = new float[(maxIq / 6) + 2];
            _sum = new float[(maxIq / 24) + 2];
            _diff = new float[(maxIq / 24) + 2];
        }
        else
        {
            _channel = new ComplexFirDecimator(6, 31, 40_000f, DspConstants.IqSampleRate);
            _nfmChannel2 = new ComplexFirDecimator(4, 63, 8_000f, DspConstants.MpxRate);
            _iqChannel = new float[((maxIq / 6) + 2) * 2];
            _iqChannel2 = new float[((maxIq / 24) + 2) * 2];
            _disc = new float[(maxIq / 24) + 2];
            _mpx = Array.Empty<float>();
            _diffMpx = Array.Empty<float>();
            _sum = Array.Empty<float>();
            _diff = Array.Empty<float>();
        }

        Reset();
    }

    /// <inheritdoc />
    public DemodulationMode Mode { get; }

    /// <summary>Decodificador RDS conectado (solo WFM).</summary>
    public RdsDecoder? Rds { get; }

    /// <summary>Indica si se recibe en estéreo (piloto enganchado).</summary>
    public bool IsStereo => _stereo;

    /// <summary>Fuerza mono (mejora la recepción de señales débiles).</summary>
    public bool ForceMono { get; set; }

    /// <inheritdoc />
    public SignalMetrics Metrics => new(_meter.LevelDbfs, _meter.SnrDb, _stereo, Rds?.IsSynchronized ?? false);

    /// <inheritdoc />
    public void Reset()
    {
        _channel.Reset();
        _nfmChannel2?.Reset();
        _mpxDecimator?.Reset();
        _sumDecimator?.Reset();
        _diffDecimator?.Reset();
        _pilotFilter = BiquadFilter.BandPass(PilotHz, DspConstants.MpxRate, 25f);
        _deemphL = OnePoleLowPass.FromTimeConstant(DspMath.FmDeemphasisTauEurope, DspConstants.AudioSampleRate);
        _deemphR = OnePoleLowPass.FromTimeConstant(DspMath.FmDeemphasisTauEurope, DspConstants.AudioSampleRate);
        _dcL = DcBlocker.Create(0.999f);
        _dcR = DcBlocker.Create(0.999f);
        _meter.Reset();
        _prevRe = 1f;
        _prevIm = 0f;
        _pllPhase = 0;
        _pllFreq = 0;
        _pilotPower = 0;
        _lockMetric = 0;
        _stereoBlend = 0;
        _stereo = false;
        Rds?.Reset();
    }

    /// <inheritdoc />
    public int Process(ReadOnlySpan<float> iq, Span<float> stereoOut)
    {
        if (iq.Length > DspConstants.MaxIqBlock * 2)
        {
            iq = iq[..(DspConstants.MaxIqBlock * 2)];
        }

        float totalPower = SignalMeter.MeanPower(iq);
        int chFloats = _channel.Process(iq, _iqChannel);
        if (Mode == DemodulationMode.Nfm)
        {
            int ch2 = _nfmChannel2!.Process(_iqChannel.AsSpan(0, chFloats), _iqChannel2);
            _meter.Update(totalPower, DspConstants.IqSampleRate, SignalMeter.MeanPower(_iqChannel2.AsSpan(0, ch2)), 16_000f);
            int n = Discriminate(_iqChannel2.AsSpan(0, ch2), _disc, DspConstants.AudioSampleRate / (DspMath.TwoPi * DspConstants.NfmDeviationHz));
            int frames = Math.Min(n, stereoOut.Length / 2);
            for (int i = 0; i < frames; i++)
            {
                float s = _dcL.Process(_disc[i]) * 0.8f;
                stereoOut[2 * i] = s;
                stereoOut[(2 * i) + 1] = s;
            }

            return frames * 2;
        }

        _meter.Update(totalPower, DspConstants.IqSampleRate, SignalMeter.MeanPower(_iqChannel.AsSpan(0, chFloats)), 220_000f);
        int discCount = Discriminate(_iqChannel.AsSpan(0, chFloats), _disc, DspConstants.DiscriminatorRate / (DspMath.TwoPi * DspConstants.WfmDeviationHz));
        int mpxCount = _mpxDecimator!.Process(_disc.AsSpan(0, discCount), _mpx);
        Span<float> mpx = _mpx.AsSpan(0, mpxCount);

        Rds?.Process(mpx);
        RunPilotPll(mpx, _diffMpx);

        int sumCount = _sumDecimator!.Process(mpx, _sum);
        int diffCount = _diffDecimator!.Process(_diffMpx.AsSpan(0, mpxCount), _diff);
        int outFrames = Math.Min(Math.Min(sumCount, diffCount), stereoOut.Length / 2);

        float targetBlend = _stereo && !ForceMono ? 1f : 0f;
        for (int i = 0; i < outFrames; i++)
        {
            _stereoBlend += (targetBlend - _stereoBlend) * 0.001f;
            float s = _sum[i];
            float d = _diff[i] * _stereoBlend;
            float l = _dcL.Process(_deemphL.Process(s + d));
            float r = _dcR.Process(_deemphR.Process(s - d));
            stereoOut[2 * i] = l;
            stereoOut[(2 * i) + 1] = r;
        }

        return outFrames * 2;
    }

    /// <summary>Discriminador de fase: Δφ = arg(z[n]·conj(z[n−1])), escalado a desviación normalizada.</summary>
    private int Discriminate(ReadOnlySpan<float> iq, Span<float> output, float scale)
    {
        int count = Math.Min(iq.Length / 2, output.Length);
        float prevRe = _prevRe;
        float prevIm = _prevIm;
        for (int i = 0; i < count; i++)
        {
            float re = iq[2 * i];
            float im = iq[(2 * i) + 1];
            float dRe = (re * prevRe) + (im * prevIm);
            float dIm = (im * prevRe) - (re * prevIm);
            output[i] = DspMath.FastAtan2(dIm, dRe) * scale;
            prevRe = re;
            prevIm = im;
        }

        _prevRe = prevRe;
        _prevIm = prevIm;
        return count;
    }

    /// <summary>
    /// PLL de segundo orden sobre el piloto filtrado; genera MPX·2·sin(2θ) (L−R en banda base antes de filtrar)
    /// y actualiza la detección de estéreo con histéresis.
    /// </summary>
    private void RunPilotPll(ReadOnlySpan<float> mpx, Span<float> diffOut)
    {
        const double omega0 = 2.0 * Math.PI * PilotHz / DspConstants.MpxRate;
        const double kp = 0.02;
        const double ki = 0.0002;
        const double twoPi = 2.0 * Math.PI;
        double phase = _pllPhase;
        double freq = _pllFreq;
        float pilotPower = _pilotPower;
        float lockMetric = _lockMetric;
        for (int i = 0; i < mpx.Length; i++)
        {
            float x = mpx[i];
            float p = _pilotFilter.Process(x);
            pilotPower += ((p * p) - pilotPower) * 0.0005f;
            float norm = 1f / MathF.Sqrt(MathF.Max(pilotPower * 2f, 1e-8f));
            (float sin, float cos) = MathF.SinCos((float)phase);
            float error = p * norm * cos;
            lockMetric += ((p * norm * sin) - lockMetric) * 0.0005f;
            freq = Math.Clamp(freq + (ki * error), -0.002, 0.002);
            phase += omega0 + freq + (kp * error);
            if (phase > twoPi)
            {
                phase -= twoPi;
            }

            // sin(2θ) = 2·sinθ·cosθ.
            diffOut[i] = x * 2f * (2f * sin * cos);
        }

        _pllPhase = phase;
        _pllFreq = freq;
        _pilotPower = pilotPower;
        _lockMetric = lockMetric;

        // Piloto presente (≈ 8–10 % de la desviación ⇒ potencia ≈ 0,004) y lazo enganchado (métrica ≈ 0,5).
        bool pilotPresent = pilotPower > 0.0005f;
        if (!_stereo && pilotPresent && lockMetric > 0.35f)
        {
            _stereo = true;
        }
        else if (_stereo && (!pilotPresent || lockMetric < 0.2f))
        {
            _stereo = false;
        }
    }
}
