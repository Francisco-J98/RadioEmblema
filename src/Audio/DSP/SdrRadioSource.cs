using System;
using RadioEmblema.Audio.Engine;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Audio.DSP;

/// <summary>
/// Fuente de radio por receptor SDR USB (sin Internet): captura IQ del <see cref="IRadioHardwareDriver"/>,
/// demodula (WFM estéreo + RDS en FM, AM en onda media) y entrega audio estéreo a 47,5 kHz.
/// </summary>
/// <remarks>
/// <para>El ciclo de vida, el hilo de captura, la sintonía y la gestión de desconexión están en
/// <see cref="HardwareRadioSourceBase"/>; esta clase solo aporta la demodulación.</para>
/// <para><b>Memoria:</b> búferes IQ y de audio reservados en el constructor; el procesado es Zero-GC.</para>
/// </remarks>
public sealed class SdrRadioSource : HardwareRadioSourceBase
{
    private const int ReadBytes = 32 * 1024;
    private const int RingCapacity = 1 << 17;

    private readonly float[] _iq = new float[ReadBytes];
    private readonly float[] _audio = new float[ReadBytes];
    private readonly FmDemodulator _wfm;
    private readonly AmDemodulator _am = new();
    private volatile IDemodulator? _demodulator;

    /// <summary>Crea la fuente sobre un controlador ya abierto.</summary>
    /// <param name="driver">Controlador SDR (formato IQ u8).</param>
    /// <exception cref="ArgumentException">Si el controlador no entrega IQ.</exception>
    public SdrRadioSource(IRadioHardwareDriver driver)
        : base(driver, SourceKind.UsbSdr, RingCapacity, ReadBytes)
    {
        if (driver.Capabilities.Format != HardwareStreamFormat.IqUInt8)
        {
            throw new ArgumentException("SdrRadioSource requiere un receptor que entregue muestras IQ.", nameof(driver));
        }

        Rds = new RdsDecoder();
        _wfm = new FmDemodulator(DemodulationMode.Wfm, Rds);
    }

    /// <inheritdoc />
    public override int SampleRate => DspConstants.AudioSampleRate;

    /// <summary>Decodificador RDS.</summary>
    public RdsDecoder Rds { get; }

    /// <summary>Fuerza FM mono.</summary>
    public bool ForceMono
    {
        get => _wfm.ForceMono;
        set => _wfm.ForceMono = value;
    }

    /// <inheritdoc />
    protected override void OnTuned(RadioBand band, Frequency frequency) =>
        _demodulator = band == RadioBand.FM ? _wfm : _am;

    /// <inheritdoc />
    protected override void ResetProcessing() => _demodulator?.Reset();

    /// <inheritdoc />
    protected override void ProcessBlock(ReadOnlySpan<byte> raw, RingBuffer<float> output)
    {
        IDemodulator? demod = _demodulator;
        if (demod is null)
        {
            return;
        }

        int n = raw.Length & ~1;
        DspMath.ConvertIqUInt8ToFloat(raw[..n], _iq);
        int produced = demod.Process(_iq.AsSpan(0, n), _audio);
        output.Write(_audio.AsSpan(0, produced));
    }

    /// <inheritdoc />
    protected override SignalMetrics ReadMetrics() => _demodulator?.Metrics ?? SignalMetrics.Silence;
}
