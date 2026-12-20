using System;
using System.Threading;
using System.Threading.Tasks;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Audio.Engine;

/// <summary>
/// Fuente de radio para sintonizadores USB que demodulan por sí mismos (Si470x y futuros RDA5807): el controlador
/// entrega PCM estéreo de 16 bits y, si implementa <see cref="IHardwareTunerFeatures"/>, métricas y búsqueda por hardware.
/// </summary>
/// <remarks>
/// La frecuencia de muestreo es la de la entrada de audio del receptor (normalmente 48 kHz); el <see cref="AudioEngine"/>
/// remuestrea a la de la salida. Ciclo de vida, hilo de captura y desconexión: <see cref="HardwareRadioSourceBase"/>.
/// <b>Memoria:</b> conversión a coma flotante en un búfer fijo; Zero-GC.
/// </remarks>
public sealed class TunerRadioSource : HardwareRadioSourceBase
{
    private const int ReadBytes = 8 * 1024;
    private const int RingCapacity = 1 << 17;

    private readonly float[] _converted = new float[ReadBytes / sizeof(short)];
    private readonly IHardwareTunerFeatures? _features;

    /// <summary>Crea la fuente sobre un controlador ya abierto.</summary>
    /// <param name="driver">Controlador con formato <see cref="HardwareStreamFormat.PcmInt16Estereo"/>.</param>
    /// <exception cref="ArgumentException">Si el controlador entrega otro formato.</exception>
    public TunerRadioSource(IRadioHardwareDriver driver)
        : base(driver, SourceKind.UsbSintonizador, RingCapacity, ReadBytes)
    {
        if (driver.Capabilities.Format != HardwareStreamFormat.PcmInt16Estereo)
        {
            throw new ArgumentException("TunerRadioSource requiere un receptor que entregue PCM estéreo de 16 bits.", nameof(driver));
        }

        _features = driver as IHardwareTunerFeatures;
    }

    /// <inheritdoc />
    public override int SampleRate => Driver.Capabilities.SampleRate;

    /// <inheritdoc />
    /// <remarks>Si el chip tiene búsqueda propia se usa (más rápida y fiable); si no, el escaneo por pasos de la base.</remarks>
    public override async Task<Frequency> ScanAsync(int direction, float snrThresholdDb, CancellationToken cancellationToken)
    {
        if (_features is null)
        {
            return await base.ScanAsync(direction, snrThresholdDb, cancellationToken).ConfigureAwait(false);
        }

        IHardwareTunerFeatures features = _features;
        Frequency found = await Task.Run(() => features.Seek(direction, cancellationToken), cancellationToken).ConfigureAwait(false);
        RecordHardwareTuning(RadioBand.FM, found);
        return found;
    }

    /// <inheritdoc />
    protected override void OnTuned(RadioBand band, Frequency frequency)
    {
    }

    /// <inheritdoc />
    protected override void ResetProcessing()
    {
    }

    /// <inheritdoc />
    protected override void ProcessBlock(ReadOnlySpan<byte> raw, RingBuffer<float> output)
    {
        ReadOnlySpan<short> pcm = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(raw);
        int n = Math.Min(pcm.Length & ~1, _converted.Length);
        DspMath.ConvertInt16ToFloat(pcm[..n], _converted);
        output.Write(_converted.AsSpan(0, n));
    }

    /// <inheritdoc />
    protected override SignalMetrics ReadMetrics() => _features?.Metrics ?? SignalMetrics.Silence;
}
