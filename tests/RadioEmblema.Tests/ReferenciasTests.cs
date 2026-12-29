using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using RadioEmblema.Audio.DSP;
using RadioEmblema.Audio.Streaming;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using Xunit;

namespace RadioEmblema.Tests;

/// <summary>
/// Pruebas diferenciales con resultados ya calculados por ffmpeg, scipy y Python (<c>Media/referencias.json</c>, que
/// genera <c>tests/Laboratorio/referencias.py</c>). La comparación en vivo, con miles de casos, es <c>diferencial.py</c>.
/// </summary>
public sealed class ReferenciasTests
{
    private const string MediaFolder = "tests/RadioEmblema.Tests/Media/";
    private static readonly JsonElement Reference = JsonDocument.Parse(File.ReadAllBytes(TestSupport.PathOf(MediaFolder + "referencias.json"))).RootElement;

    private static byte[] Media(string name) => File.ReadAllBytes(TestSupport.PathOf(MediaFolder + name));

    private static string Md5(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(MD5.HashData(data));

    private static string[] Strings(JsonElement e) => e.EnumerateArray().Select(x => x.GetString()!).ToArray();

    private static float[] Floats(JsonElement e) => e.EnumerateArray().Select(x => x.GetSingle()).ToArray();

    private static void Close(ReadOnlySpan<float> expected, ReadOnlySpan<float> actual, float tolerance)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.True(MathF.Abs(expected[i] - actual[i]) <= tolerance, $"[{i}] se esperaba {expected[i]}, sale {actual[i]}");
        }
    }

    /// <summary>Las tramas coinciden; la última puede faltar porque espera a la cabecera siguiente.</summary>
    private static void SameFrames(string[] expected, List<string> actual)
    {
        Assert.InRange(actual.Count, expected.Length - 1, expected.Length);
        Assert.Equal(expected.Take(actual.Count), actual);
    }

    [Theory]
    [InlineData("hls_seg0.ts", StreamCodec.Aac, 188)]
    [InlineData("hls_seg0.ts", StreamCodec.Aac, 1000)]
    [InlineData("ref_mp3.ts", StreamCodec.Mp3, 188 * 32)]
    [InlineData("ref_mp3.ts", StreamCodec.Mp3, 7)]
    [InlineData("ref_mp2.ts", StreamCodec.Mp3, 187)]
    public void MpegTs_MismasTramasQueFfmpeg(string file, StreamCodec codec, int chunk)
    {
        byte[] data = Media(file);
        var demuxer = new MpegTsDemuxer();
        CompressedFrameSplitter? splitter = null;
        var frames = new List<string>();
        for (int at = 0; at < data.Length; at += chunk)
        {
            demuxer.Process(data.AsSpan(at, Math.Min(chunk, data.Length - at)), ref splitter, static c => new CompressedFrameSplitter(c));
            while (splitter is not null && splitter.TryReadFrame(out ReadOnlySpan<byte> frame))
            {
                frames.Add(Md5(frame));
            }
        }

        Assert.Equal(codec, demuxer.AudioCodec);
        SameFrames(Strings(Reference.GetProperty("ts").GetProperty(file)), frames);
    }

    [Fact]
    public void Mp4Fragmentado_MismasTramasQueFfmpeg()
    {
        FragmentedMp4Reader reader = FragmentedMp4Reader.Open(Media("fmp4_init.mp4"));
        var frames = new List<string>();
        for (int s = 0; s < 4; s++)
        {
            byte[] segment = Media($"fmp4_seg{s}.m4s");
            byte[] output = new byte[reader.MeasureOutput(segment)];
            Assert.Equal(output.Length, reader.Extract(segment, output));
            for (int at = 0; at < output.Length;)
            {
                Assert.True(AdtsHeader.TryParse(output.AsSpan(at), out AdtsHeader h));
                frames.Add(Md5(output.AsSpan(at, h.FrameLength)));
                at += h.FrameLength;
            }
        }

        Assert.Equal(Strings(Reference.GetProperty("mp4")), frames);
    }

    [Theory]
    [InlineData("mp3_44k_estereo.mp3", StreamCodec.Mp3, 44_100, 2)]
    [InlineData("mp3_22k_mono.mp3", StreamCodec.Mp3, 22_050, 1)]
    [InlineData("mp2_48k_estereo.mp2", StreamCodec.Mp3, 48_000, 2)]
    [InlineData("aac_44k_estereo.aac", StreamCodec.Aac, 44_100, 2)]
    public void Separador_MismasTramasQueFfprobe(string file, StreamCodec codec, int rate, int channels)
    {
        string[] expected = Strings(Reference.GetProperty("tramas").GetProperty(file));
        byte[] data = Media(file);
        foreach (int chunk in new[] { 1, 97, 1400, 100_000 })
        {
            var splitter = new CompressedFrameSplitter(codec);
            var frames = new List<string>();
            for (int at = 0; at < data.Length;)
            {
                at += splitter.Write(data.AsSpan(at, Math.Min(chunk, data.Length - at)));
                while (splitter.TryReadFrame(out ReadOnlySpan<byte> frame))
                {
                    frames.Add(Md5(frame));
                }
            }

            if (data.AsSpan(0, 400).IndexOf("Xing"u8) >= 0 || data.AsSpan(0, 400).IndexOf("Info"u8) >= 0)
            {
                frames.RemoveAt(0); // Trama informativa de LAME: ffprobe la consume como metadatos y la app la trata como silencio.
            }

            SameFrames(expected, frames);
            Assert.Equal(rate, splitter.LastSampleRate);
            Assert.Equal(channels, splitter.LastChannels);
            Assert.Equal(0, splitter.DiscardedBytes);
        }
    }

    [Theory]
    [InlineData("ref_opus.ogg", OggCodecKind.Opus)]
    [InlineData("ref_vorbis.ogg", OggCodecKind.Vorbis)]
    public void Ogg_MismosPaquetesQueFfprobe(string file, OggCodecKind codec)
    {
        byte[] data = Media(file);
        foreach (int chunk in new[] { 13, 1400, 100_000 })
        {
            var reader = new OggPacketReader();
            var packets = new List<string>();
            for (int at = 0; at < data.Length; at += chunk)
            {
                ReadOnlySpan<byte> part = data.AsSpan(at, Math.Min(chunk, data.Length - at));
                Assert.Equal(part.Length, reader.Write(part));
                while (reader.TryReadAudioPacket(out ReadOnlySpan<byte> packet))
                {
                    packets.Add(Md5(packet));
                }
            }

            Assert.Equal(Strings(Reference.GetProperty("ogg").GetProperty(file)), packets);
            Assert.Equal(codec, reader.Codec);
            Assert.Equal(48_000, reader.SampleRate);
            Assert.Equal(2, reader.Channels);
            Assert.True(reader.HeadersComplete);
            Assert.False(reader.StreamRestarted);
            Assert.Equal(codec == OggCodecKind.Opus ? 312 : 0, reader.PreSkip);
            Assert.Equal(codec == OggCodecKind.Opus ? 19 : 30, reader.IdentificationHeader.Length);
            Assert.Equal(codec == OggCodecKind.Vorbis, reader.SetupHeader.Length > 0);
        }
    }

    [Fact]
    public void Ventanas_IgualesALasDeScipy()
    {
        foreach (WindowType type in Enum.GetValues<WindowType>())
        {
            float[] window = new float[17];
            DspMath.FillWindow(window, type);
            Close(Floats(Reference.GetProperty("ventanas").GetProperty(type.ToString())), window, 1e-6f);
        }
    }

    [Fact]
    public void FiltrosFir_IgualesALosDeScipy()
    {
        foreach (JsonElement c in Reference.GetProperty("fir").EnumerateArray())
        {
            float[] taps = new float[c.GetProperty("n").GetInt32()];
            DspMath.DesignLowPass(taps, c.GetProperty("corte").GetSingle(), c.GetProperty("fs").GetSingle(), Enum.Parse<WindowType>(c.GetProperty("ventana").GetString()!));
            Close(Floats(c.GetProperty("h")), taps, 1e-6f);
        }
    }

    [Fact]
    public void Diezmadores_IgualesALosDeScipy()
    {
        float[] x = Floats(Reference.GetProperty("x"));
        foreach (JsonElement c in Reference.GetProperty("diezmar").EnumerateArray())
        {
            float[] expected = Floats(c.GetProperty("y"));
            int factor = c.GetProperty("factor").GetInt32();
            int taps = c.GetProperty("n").GetInt32();
            float cutoff = c.GetProperty("corte").GetSingle();
            var real = new FirDecimator(factor, taps, cutoff, 48_000);
            var complex = new ComplexFirDecimator(factor, taps, cutoff, 48_000);
            Assert.Equal(factor, real.Factor);
            Assert.Equal(factor, complex.Factor);
            for (int pass = 0; pass < 2; pass++)
            {
                var y = new List<float>();
                var re = new List<float>();
                var im = new List<float>();
                float[] buffer = new float[64];
                for (int at = 0; at < x.Length; at += 29)
                {
                    float[] part = x.AsSpan(at, Math.Min(29, x.Length - at)).ToArray();
                    y.AddRange(buffer.AsSpan(0, real.Process(part, buffer)));
                    int n = complex.Process(part.SelectMany(v => new[] { v, -2 * v }).ToArray(), buffer);
                    for (int i = 0; i < n; i += 2)
                    {
                        re.Add(buffer[i]);
                        im.Add(buffer[i + 1] / -2);
                    }
                }

                Close(expected, y.ToArray(), 3e-6f);
                Close(expected, re.ToArray(), 3e-6f);
                Close(expected, im.ToArray(), 3e-6f);
                real.Reset(); // La segunda pasada tiene que salir igual: el estado vuelve a cero.
                complex.Reset();
            }
        }
    }

    [Fact]
    public void FiltrosRecursivos_IgualesALosDeScipy()
    {
        float[] x = Floats(Reference.GetProperty("x"));
        foreach (JsonElement c in Reference.GetProperty("biquad").EnumerateArray())
        {
            float f = c.GetProperty("f").GetSingle();
            float fs = c.GetProperty("fs").GetSingle();
            float q = c.GetProperty("q").GetSingle();
            BiquadFilter filter = c.GetProperty("tipo").GetString() switch
            {
                "bajo" => BiquadFilter.LowPass(f, fs, q),
                "alto" => BiquadFilter.HighPass(f, fs, q),
                _ => BiquadFilter.BandPass(f, fs, q),
            };
            for (int pass = 0; pass < 2; pass++)
            {
                float[] y = (float[])x.Clone();
                filter.Process(y);
                Close(Floats(c.GetProperty("y")), y, 2e-5f);
                filter.Reset();
            }
        }

        OnePoleLowPass pole = OnePoleLowPass.FromTimeConstant(50e-6f, 47_500);
        DcBlocker dc = DcBlocker.Create();
        for (int pass = 0; pass < 2; pass++)
        {
            float[] a = (float[])x.Clone();
            float[] b = (float[])x.Clone();
            pole.Process(a);
            dc.Process(b);
            Close(Floats(Reference.GetProperty("unpolo")), a, 2e-6f);
            Close(Floats(Reference.GetProperty("continua")), b, 1e-5f);
            pole.Reset();
            dc.Reset();
        }
    }

    [Fact]
    public void Remuestreo_IgualALaDefinicionDeHermite()
    {
        float[] x = Floats(Reference.GetProperty("x"));
        foreach (JsonElement c in Reference.GetProperty("remuestreo").EnumerateArray())
        {
            float[] expected = Floats(c.GetProperty("y"));
            var resampler = new StreamingResampler(2, c.GetProperty("de").GetInt32(), c.GetProperty("a").GetInt32());
            for (int pass = 0; pass < 2; pass++)
            {
                var left = new List<float>();
                var right = new List<float>();
                float[] buffer = new float[400];
                int[] blocks = [1, 2, 3, 50, 7]; // Bloques menores y mayores que la historia de tres tramas.
                for (int at = 0, k = 0; at < x.Length; k++)
                {
                    int n = Math.Min(blocks[k % blocks.Length], x.Length - at);
                    float[] part = x.AsSpan(at, n).ToArray().SelectMany(v => new[] { v, -v }).ToArray();
                    int frames = resampler.Process(part, buffer);
                    for (int i = 0; i < frames; i++)
                    {
                        left.Add(buffer[2 * i]);
                        right.Add(-buffer[(2 * i) + 1]);
                    }

                    at += n;
                }

                Close(expected, left.ToArray(), 2e-5f);
                Close(expected, right.ToArray(), 2e-5f);
                resampler.Reset();
            }
        }
    }

    [Fact]
    public void BloquesRds_IgualesALaDivisionDePolinomios()
    {
        foreach (JsonElement c in Reference.GetProperty("rds_bloques").EnumerateArray())
        {
            Assert.Equal(c[2].GetUInt32(), RdsDecoder.EncodeBlock((ushort)c[0].GetInt32(), c[1].GetInt32()));
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => RdsDecoder.EncodeBlock(0, 5));
    }

    [Fact]
    public void DireccionesPublicas_IgualQuePython()
    {
        foreach (JsonElement c in Reference.GetProperty("ip").EnumerateArray())
        {
            Assert.True(c[1].GetBoolean() == PublicNetworkConnector.IsPublic(IPAddress.Parse(c[0].GetString()!)), c[0].GetString());
        }
    }

    [Fact]
    public void Texto_IgualQueUnicodedata()
    {
        foreach (JsonElement c in Reference.GetProperty("texto").EnumerateArray())
        {
            string source = c[0].GetString()!;
            string expected = c[1].GetString()!;
            Assert.Equal(expected, TextNormalizer.NormalizeToString(source));
            Assert.Equal(TextNormalizer.NormalizeToString(string.Concat(Enumerable.Repeat(source + " ", 12))), TextNormalizer.NormalizeToString(string.Join(' ', Enumerable.Repeat(expected, 12))));
        }
    }

    [Fact]
    public void Contraste_IgualQueLaNormaWcag()
    {
        foreach (JsonElement c in Reference.GetProperty("contraste").EnumerateArray())
        {
            Assert.Equal(c[2].GetDouble(), ColorContrast.Ratio(RgbaColor.FromHex(c[0].GetString()!), RgbaColor.FromHex(c[1].GetString()!)), 9);
        }
    }

    [Fact]
    public void CaracteresRds_TablaCompletaDeLaNorma()
    {
        const string expected = " !\"#¤%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]―_‖abcdefghijklmnopqrstuvwxyz{|}¯ " +
            "áàéèíìóòúùÑÇŞß¡Ĳâäêëîïôöûüñçşǧıĳªα©‰Ǧěňőπ€£$←↑→↓º¹²³±İńűµ¿÷°¼½¾§ÁÀÉÈÍÌÓÒÚÙŘČŠŽÐĿÂÄÊËÎÏÔÖÛÜřčšžđŀÃÅÆŒŷÝÕØÞŊŔĆŚŹŦðãåæœŵýõøþŋŕćśźŧ ";
        Assert.Equal(expected, string.Concat(Enumerable.Range(0x20, 0xE0).Select(i => RdsDecoder.RdsChar((byte)i))));
        Assert.All(Enumerable.Range(0, 0x20), i => Assert.Equal(' ', RdsGroupDecoder.RdsChar((byte)i)));
    }
}
