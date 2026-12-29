using System;
using System.Collections.Generic;
using System.Linq;
using RadioEmblema.Audio.DSP;
using RadioEmblema.Core.Utilities;
using Xunit;

namespace RadioEmblema.Tests;

/// <summary>
/// Demodulación de señales de radio sintéticas (IQ a 1,14 MS/s) generadas aquí con la fórmula de cada modulación, y
/// comprobación de lo que sale: tono, separación estéreo, desénfasis, RDS, nivel y relación señal/ruido.
/// </summary>
public sealed class RadioSinteticaTests
{
    private const int Fs = DspConstants.IqSampleRate;
    private const int Audio = DspConstants.AudioSampleRate;

    private static float[] Fm(Func<double, double> mpx, double deviation, double seconds, double level = 0.1, double offsetHz = 0)
    {
        int n = (int)(Fs * seconds);
        float[] iq = new float[n * 2];
        double phase = 0;
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)Fs;
            phase += 2 * Math.PI * ((deviation * mpx(t)) + offsetHz) / Fs;
            iq[2 * i] = (float)(level * Math.Cos(phase));
            iq[(2 * i) + 1] = (float)(level * Math.Sin(phase));
        }

        return iq;
    }

    private static double Stereo(double t, double left, double right, double rds = 0)
    {
        double p = 2 * Math.PI * 19_000 * t;
        return (0.45 * (left + right)) + (0.1 * Math.Sin(p)) + (0.45 * (left - right) * Math.Sin(2 * p)) + (rds * Math.Sin(3 * p));
    }

    private static double Tone(double t, double f, double a = 0.5) => a * Math.Sin(2 * Math.PI * f * t);

    /// <summary>Demodula por bloques irregulares y devuelve los dos canales.</summary>
    private static (float[] Left, float[] Right) Run(IDemodulator demodulator, float[] iq)
    {
        var output = new List<float>();
        float[] buffer = new float[16_384];
        int[] blocks = [22_800, 4_560, 9_998, 45_600];
        for (int at = 0, k = 0; at < iq.Length; k++)
        {
            int n = Math.Min(blocks[k % blocks.Length] * 2, iq.Length - at);
            output.AddRange(buffer.AsSpan(0, demodulator.Process(iq.AsSpan(at, n), buffer)));
            at += n;
        }

        return (output.Where((_, i) => i % 2 == 0).ToArray(), output.Where((_, i) => i % 2 == 1).ToArray());
    }

    /// <summary>Amplitud de un tono en la segunda mitad de la señal (ventana de Hann).</summary>
    private static double Level(float[] x, double f)
    {
        int start = x.Length / 2;
        int n = x.Length - start;
        double re = 0;
        double im = 0;
        for (int i = 0; i < n; i++)
        {
            double w = 1 - Math.Cos(2 * Math.PI * i / n);
            re += w * x[start + i] * Math.Cos(2 * Math.PI * f * i / Audio);
            im += w * x[start + i] * Math.Sin(2 * Math.PI * f * i / Audio);
        }

        return 2 * Math.Sqrt((re * re) + (im * im)) / n;
    }

    [Fact]
    public void FmEstereo_SeparaLosCanalesYCumpleElNivel()
    {
        var fm = new FmDemodulator(DemodulationMode.Wfm);
        (float[] left, float[] right) = Run(fm, Fm(t => Stereo(t, Tone(t, 1_000), Tone(t, 2_500)), 75_000, 1.5));
        Assert.InRange(left.Length, (Audio * 1.5) - 3, (Audio * 1.5) + 3);
        Assert.True(fm.IsStereo);
        Assert.True(fm.Metrics.IsStereo);
        Assert.False(fm.Metrics.HasRds);

        // 0,45 · 0,5 · 2 = 0,45 en el canal del tono, menos el desénfasis de cada frecuencia.
        Assert.InRange(Level(left, 1_000), 0.41, 0.45);
        Assert.InRange(Level(right, 2_500), 0.31, 0.38);
        Assert.True(Level(right, 1_000) < 0.02, $"Diafonía {Level(right, 1_000)}");
        Assert.True(Level(left, 2_500) < 0.02, $"Diafonía {Level(left, 2_500)}");
        Assert.InRange(fm.Metrics.LevelDbfs, -20.5f, -19.5f);
        Assert.True(fm.Metrics.SnrDb > 15, $"SNR {fm.Metrics.SnrDb}");

        fm.Reset();
        Assert.False(fm.IsStereo);
        Assert.Equal(DspMath.MinDbfs, fm.Metrics.LevelDbfs);
        Assert.Equal(0f, fm.Metrics.SnrDb);
        (float[] again, _) = Run(fm, Fm(t => Stereo(t, Tone(t, 1_000), Tone(t, 2_500)), 75_000, 1.5));
        Assert.Equal(left, again); // Tras Reset no queda nada de la emisora anterior.

        // Al quedarse sin señal, el indicador de estéreo se apaga.
        Run(fm, Fm(t => 0, 75_000, 0.5));
        Assert.False(fm.IsStereo);
    }

    [Fact]
    public void FmMono_YMonoForzado_DanLosDosCanalesIguales()
    {
        var fm = new FmDemodulator(DemodulationMode.Wfm);
        (float[] left, float[] right) = Run(fm, Fm(t => 0.9 * Tone(t, 1_000), 75_000, 0.8, offsetHz: 5_000));
        Assert.False(fm.IsStereo);
        Assert.Equal(left, right);
        Assert.InRange(Level(left, 1_000), 0.41, 0.45);
        Assert.True(Math.Abs(left.Skip(left.Length / 2).Average()) < 0.001, "Queda componente continua.");

        fm = new FmDemodulator(DemodulationMode.Wfm) { ForceMono = true };
        (left, right) = Run(fm, Fm(t => Stereo(t, Tone(t, 1_000), 0), 75_000, 0.8));
        Assert.True(fm.IsStereo);
        Assert.Equal(left, right);
    }

    [Fact]
    public void Nfm_RecuperaElTono()
    {
        var fm = new FmDemodulator(DemodulationMode.Nfm, new RdsDecoder());
        Assert.Null(fm.Rds);
        (float[] left, float[] right) = Run(fm, Fm(t => Tone(t, 1_000, 0.6), 5_000, 0.8, level: 0.01));
        Assert.Equal(left, right);
        Assert.InRange(Level(left, 1_000), 0.46, 0.49);
        Assert.True(Level(left, 2_000) < 0.005);
        Assert.InRange(fm.Metrics.LevelDbfs, -40.5f, -39.5f);
        Assert.Throws<ArgumentOutOfRangeException>(() => new FmDemodulator(DemodulationMode.Am));
    }

    [Theory]
    [InlineData(0.3, 0.1)]
    [InlineData(0.8, 0.001)]
    public void Am_ElVolumenDependeDelIndiceYNoDelNivel(double index, double level)
    {
        var am = new AmDemodulator();
        int n = Fs * 3;
        float[] iq = new float[n * 2];
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)Fs;
            double a = level * (1 + Tone(t, 1_000, index));
            iq[2 * i] = (float)(a * Math.Cos(2 * Math.PI * 200 * t));
            iq[(2 * i) + 1] = (float)(a * Math.Sin(2 * Math.PI * 200 * t));
        }

        (float[] left, float[] right) = Run(am, iq);
        Assert.Equal(DemodulationMode.Am, am.Mode);
        Assert.Equal(left, right);
        Assert.InRange(Level(left, 1_000) / index, 0.68, 0.71);
        Assert.True(Level(left, 2_000) < 0.01 * index);
        Assert.InRange(am.Metrics.LevelDbfs, (20 * Math.Log10(level)) - 0.5, (20 * Math.Log10(level)) + 2);
        Assert.False(am.Metrics.IsStereo);
        am.Reset();
        (float[] again, _) = Run(am, iq);
        Assert.Equal(left, again);
    }

    /// <summary>Bits de una secuencia de grupos RDS, ya con la codificación diferencial.</summary>
    private static bool[] RdsBits(IEnumerable<ushort[]> groups, int cycles)
    {
        var bits = new List<bool>();
        bool last = false;
        foreach (ushort[] g in Enumerable.Repeat(groups.ToArray(), cycles).SelectMany(x => x))
        {
            for (int b = 0; b < 4; b++)
            {
                uint block = RdsDecoder.EncodeBlock(g[b], b == 2 && (g[1] & 0x0800) != 0 ? 4 : b);
                for (int i = 25; i >= 0; i--)
                {
                    last ^= ((block >> i) & 1) != 0;
                    bits.Add(last);
                }
            }
        }

        return bits.ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rds_NombreYTextoDesdeLaSenalDeRadio(bool versionB)
    {
        const string ps = "RNE  R5 ";
        const string rt = "Informativos: España\r   ";
        byte[] Code(string s) => s.Select(c => c == 'ñ' ? (byte)0x9A : (byte)c).ToArray();
        ushort Pair(byte[] s, int i) => (ushort)((s[i] << 8) | s[i + 1]);
        ushort version = versionB ? (ushort)0x0800 : (ushort)0;
        var groups = new List<ushort[]>();
        for (ushort s = 0; s < 4; s++)
        {
            groups.Add([0xE215, (ushort)(version | s), 0xE0E0, Pair(Code(ps), 2 * s)]);
        }

        int chars = versionB ? 2 : 4;
        for (int s = 0; s < rt.Length / chars; s++)
        {
            groups.Add(versionB
                ? [0xE215, (ushort)(0x2800 | s), 0xE215, Pair(Code(rt), 2 * s)]
                : [0xE215, (ushort)(0x2000 | s), Pair(Code(rt), 4 * s), Pair(Code(rt), (4 * s) + 2)]);
        }

        bool[] bits = RdsBits(groups, 8);
        double Subcarrier(double t)
        {
            double position = t * 57_000 / 48;
            int i = (int)position;
            return i < bits.Length ? (bits[i] ? 1 : -1) * Math.Sin(2 * Math.PI * (position - i)) : 0;
        }

        var rds = new RdsDecoder();
        var fm = new FmDemodulator(DemodulationMode.Wfm, rds);
        float[] iq = Fm(t => Stereo(t, Tone(t, 700, 0.3), Tone(t, 1_100, 0.3), 0.05 * Subcarrier(t)), 75_000, versionB ? 4 : 3);
        Run(fm, iq);
        Assert.True(rds.IsSynchronized);
        Assert.True(fm.Metrics.HasRds);
        Assert.Equal(0xE215, rds.ProgramIdentification);
        Assert.Equal("RNE  R5", rds.ProgramService);
        Assert.Equal("Informativos: España", rds.RadioText);
        Assert.True(rds.GroupsDecoded > (versionB ? 40 : 28), $"Solo {rds.GroupsDecoded} grupos"); // Unos 11,4 por segundo.

        // Sin señal RDS se pierde la sincronía en lugar de inventar datos.
        long decoded = rds.GroupsDecoded;
        Run(fm, Fm(t => Stereo(t, Tone(t, 700, 0.3), 0), 75_000, 2.5));
        Assert.False(rds.IsSynchronized);
        Assert.InRange(rds.GroupsDecoded, decoded, decoded + 1);
        fm.Reset();
        Assert.Null(rds.ProgramService);
        Assert.Null(rds.RadioText);
        Assert.Equal(0, rds.ProgramIdentification);
        Assert.Equal(0, rds.GroupsDecoded);
    }

    [Fact]
    public void GruposRds_CambiosDeTexto()
    {
        var d = new RdsGroupDecoder();
        void Ps(string s)
        {
            for (int i = 0; i < 4; i++)
            {
                d.DecodeGroup(1, (ushort)i, 0, (ushort)((s[2 * i] << 8) | s[(2 * i) + 1]));
            }
        }

        void Rt(string s, int flag)
        {
            for (int i = 0; i < s.Length / 4; i++)
            {
                d.DecodeGroup(1, (ushort)(0x2000 | (flag << 4) | i), (ushort)((s[4 * i] << 8) | s[(4 * i) + 1]), (ushort)((s[(4 * i) + 2] << 8) | s[(4 * i) + 3]));
            }
        }

        d.DecodeGroup(1, 0, 0, 0x4142);
        Assert.Null(d.ProgramService); // Con un solo segmento no se enseña un nombre a medias.
        d.Reset();
        Ps("UNO     ");
        Assert.Equal("UNO", d.ProgramService);
        Ps("DOS     ");
        Assert.Equal("DOS", d.ProgramService);
        Rt("Texto largo del todo\r   ", 0);
        Assert.Equal("Texto largo del todo", d.RadioText);
        Rt("Corto\r  ", 1); // El indicador A/B borra el anterior.
        Assert.Equal("Corto", d.RadioText);
        string full = string.Concat(Enumerable.Range(0, 64).Select(i => (char)('a' + (i % 26))));
        Rt(full[..60], 0);
        Assert.Equal("Corto", d.RadioText);
        Rt(full, 0);
        Assert.Equal(full, d.RadioText);
        Assert.Equal(4 + 4 + 6 + 2 + 15 + 16, d.GroupsDecoded);
        d.DecodeGroup(7, 0x4000, 1, 2); // Hora: se cuenta y no cambia los textos.
        Assert.Equal(7, d.ProgramIdentification);
        Assert.Equal(full, d.RadioText);
    }

    [Fact]
    public void Vumetro_NivelYRelacionSenalRuido()
    {
        var meter = default(SignalMeter);
        Assert.Equal(DspMath.MinDbfs, meter.LevelDbfs);

        // Ruido de densidad 1e-6 por Hz fuera; en 100 kHz de canal hay 0,1 de ruido y 1 de señal: 10 dB.
        meter.Update(1.1f + 0.9f, 1_000_000, 1.1f, 100_000);
        Assert.Equal(10f, meter.SnrDb, 0.05f);
        Assert.Equal(0.414f, meter.LevelDbfs, 0.01f);
        meter.Update(1.1f + 0.9f, 1_000_000, 1.1f * 0.01f, 100_000);
        Assert.Equal(0.414f - 4f, meter.LevelDbfs, 0.01f); // Suavizado: un 20 % del salto de 20 dB.
        meter.Reset();
        Assert.Equal(0f, meter.SnrDb);
        Assert.Equal(0.5f, SignalMeter.MeanPower([0.5f, 0.5f, -0.5f, 0.5f]), 1e-6f);
        Assert.Equal(0f, SignalMeter.MeanPower([1f]));
    }
}
