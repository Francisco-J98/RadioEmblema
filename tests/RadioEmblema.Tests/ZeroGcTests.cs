using System;
using RadioEmblema.Audio.DSP;
using RadioEmblema.Audio.Engine;
using RadioEmblema.Core.Events;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using Xunit;

namespace RadioEmblema.Tests;

/// <summary>
/// Comprueba el mandamiento Zero-GC: los caminos calientes (audio, DSP, búferes, eventos) no asignan memoria
/// administrada en estado estable.
/// </summary>
public sealed class ZeroGcTests
{
    [Fact]
    public void RingBuffer_EscrituraYLectura_NoAsignan()
    {
        var ring = new RingBuffer<float>(4096);
        float[] block = new float[512];
        float[] output = new float[512];
        long bytes = TestSupport.AllocatedBy(() =>
        {
            ring.Write(block);
            ring.Read(output);
        }, 10_000);
        Assert.Equal(0, bytes);
    }

    [Fact]
    public void StreamingResampler_44100a48000_NoAsigna()
    {
        var resampler = new StreamingResampler(2, 44_100, 48_000);
        float[] input = new float[2 * 441];
        float[] output = new float[2 * 1024];
        long bytes = TestSupport.AllocatedBy(() => resampler.Process(input, output), 5_000);
        Assert.Equal(0, bytes);
    }

    [Fact]
    public void AudioEngine_Render_NoAsigna()
    {
        using var engine = new AudioEngine();
        engine.SetSource(new ToneSource(44_100, 2));
        float[] block = new float[2 * 480];
        for (int i = 0; i < 2_000; i++)
        {
            engine.Render(block, 2, 48_000); // Calentamiento: JIT por niveles y colas estáticas del bus de eventos.
        }

        long bytes = TestSupport.AllocatedBy(() => engine.Render(block, 2, 48_000), 20_000);
        Assert.Equal(0, bytes);
        Assert.Contains(block, s => Math.Abs(s) > 0.01f);
    }

    [Fact]
    public void FmDemodulator_Wfm_NoAsigna()
    {
        var demod = new FmDemodulator(DemodulationMode.Wfm, new RdsDecoder());
        float[] iq = SyntheticIq(DspConstants.IqSampleRate / 50, 0.05);
        float[] stereo = new float[8192];
        long bytes = TestSupport.AllocatedBy(() => demod.Process(iq, stereo), 200);
        Assert.Equal(0, bytes);
    }

    [Fact]
    public void AmDemodulator_NoAsigna()
    {
        var demod = new AmDemodulator();
        float[] iq = SyntheticIq(DspConstants.IqSampleRate / 50, 0.0);
        float[] stereo = new float[8192];
        long bytes = TestSupport.AllocatedBy(() => demod.Process(iq, stereo), 200);
        Assert.Equal(0, bytes);
    }

    [Fact]
    public void EventBus_PostYDespacho_NoAsignan()
    {
        int received = 0;
        using EventSubscription sub = EventBus.Subscribe<SignalMetricsEvent>((in SignalMetricsEvent e) => received++);
        var evt = new SignalMetricsEvent(SignalMetrics.Silence);
        long bytes = TestSupport.AllocatedBy(() =>
        {
            EventBus.Post(evt);
            EventBus.DispatchPending();
        }, 10_000);
        Assert.Equal(0, bytes);
        Assert.True(received >= 10_000);
    }

    [Fact]
    public void FormatoDeFrecuencia_NoAsigna()
    {
        char[] scratch = new char[32];
        long bytes = TestSupport.AllocatedBy(() =>
        {
            Frequency.FromKilohertz(105_400).TryFormat(scratch, out _);
            Frequency.FromKilohertz(810).TryFormat(scratch, out _);
        }, 10_000);
        Assert.Equal(0, bytes);
    }

    /// <summary>IQ intercalado con una portadora ligeramente modulada en frecuencia.</summary>
    internal static float[] SyntheticIq(int samples, double deviation)
    {
        float[] iq = new float[samples * 2];
        double phase = 0;
        for (int n = 0; n < samples; n++)
        {
            phase += deviation * Math.Sin(2 * Math.PI * 1000 * n / DspConstants.IqSampleRate) + 0.01;
            iq[2 * n] = (float)(0.7 * Math.Cos(phase));
            iq[2 * n + 1] = (float)(0.7 * Math.Sin(phase));
        }

        return iq;
    }
}
