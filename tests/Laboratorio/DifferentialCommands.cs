using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RadioEmblema.Audio.DSP;
using RadioEmblema.Audio.Streaming;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Laboratorio;

/// <summary>
/// Órdenes que ejecutan el código de la app sobre los datos que prepara <c>diferencial.py</c>. Una orden por línea, con
/// los campos separados por tabuladores; una respuesta JSON por línea. La comparación la hace el script de Python.
/// </summary>
public static class DifferentialCommands
{
    private static readonly JsonSerializerOptions Json = new() { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };

    public static int Run(TextReader input, TextWriter output)
    {
        while (input.ReadLine() is { } line)
        {
            string[] a = line.Split('\t');
            object result;
            try
            {
                result = Execute(a);
            }
            catch (Exception ex)
            {
                result = new { error = ex.GetType().Name + ": " + ex.Message };
            }

            output.WriteLine(JsonSerializer.Serialize(result, Json));
            output.Flush();
        }

        return 0;
    }

    private static object Execute(string[] a) => a[0] switch
    {
        "ts" => Ts(File.ReadAllBytes(a[1]), int.Parse(a[2])),
        "mp4" => Mp4(File.ReadAllBytes(a[1]), a[2..]),
        "tramas" => SplitFrames(File.ReadAllBytes(a[2]), Codec(a[1]), int.Parse(a[3])),
        "ogg" => Ogg(File.ReadAllBytes(a[1]), int.Parse(a[2])),
        "decodificar" => Decode(File.ReadAllBytes(a[2]), Codec(a[1]), a[3]),
        "hls" => Hls(File.ReadAllText(a[1]), new Uri(a[2])),
        "fir" => Taps(int.Parse(a[1]), F(a[2]), F(a[3]), Enum.Parse<WindowType>(a[4])),
        "diezmar" => Decimate(int.Parse(a[1]), int.Parse(a[2]), F(a[3]), F(a[4]), a[5], a[6], int.Parse(a[7])),
        "biquad" => Biquad(a[1], F(a[2]), F(a[3]), F(a[4]), a[5], a[6]),
        "deenfasis" => Deemphasis(F(a[1]), F(a[2]), a[3], a[4]),
        "remuestrear" => Resample(int.Parse(a[1]), int.Parse(a[2]), int.Parse(a[3]), a[4], a[5], int.Parse(a[6])),
        "demodular" => Demodulate(a[1], a[2], a[3]),
        "atan2" => Atan2(a[1], a[2]),
        "rds-tabla" => Enumerable.Range(0, 256).Select(i => (int)RdsGroupDecoder.RdsChar((byte)i)).ToArray(),
        "rds-bloque" => RdsDecoder.EncodeBlock(ushort.Parse(a[1]), int.Parse(a[2])),
        "ip" => PublicNetworkConnector.IsPublic(IPAddress.Parse(a[1])),
        "normalizar" => TextNormalizer.NormalizeToString(a[1]),
        "contraste" => ColorContrast.Ratio(RgbaColor.FromHex(a[1]), RgbaColor.FromHex(a[2])),
        "frecuencia" => new Frequency(long.Parse(a[1])).ToString(),
        "rejilla" => FrequencyMath.SnapToRaster(long.Parse(a[1]), long.Parse(a[2]), long.Parse(a[3]), long.Parse(a[4])),
        _ => throw new ArgumentException("Orden desconocida: " + a[0]),
    };

    private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    private static StreamCodec Codec(string s) => s == "mp3" ? StreamCodec.Mp3 : StreamCodec.Aac;

    private static string Hash(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(MD5.HashData(data));

    private static float[] ReadFloats(string path) => MemoryMarshal.Cast<byte, float>(File.ReadAllBytes(path)).ToArray();

    private static void WriteFloats(string path, ReadOnlySpan<float> data) => File.WriteAllBytes(path, MemoryMarshal.AsBytes(data).ToArray());

    private static object Ts(byte[] data, int chunk)
    {
        var demuxer = new MpegTsDemuxer();
        CompressedFrameSplitter? splitter = null;
        var frames = new List<string>();
        for (int at = 0; at < data.Length; at += chunk)
        {
            demuxer.Process(data.AsSpan(at, Math.Min(chunk, data.Length - at)), ref splitter, static c => new CompressedFrameSplitter(c));
            while (splitter is not null && splitter.TryReadFrame(out ReadOnlySpan<byte> frame))
            {
                frames.Add(Hash(frame));
            }
        }

        return new { codec = demuxer.AudioCodec.ToString(), tramas = frames, descartados = splitter?.DiscardedBytes ?? 0 };
    }

    private static object Mp4(byte[] init, string[] segments)
    {
        FragmentedMp4Reader reader = FragmentedMp4Reader.Open(init);
        using var all = new MemoryStream();
        foreach (string path in segments)
        {
            byte[] segment = File.ReadAllBytes(path);
            byte[] output = new byte[reader.MeasureOutput(segment)];
            all.Write(output, 0, reader.Extract(segment, output));
        }

        return new { codec = reader.Codec.ToString(), md5 = Hash(all.ToArray()), bytes = all.Length };
    }

    private static object SplitFrames(byte[] data, StreamCodec codec, int chunk)
    {
        var splitter = new CompressedFrameSplitter(codec);
        var frames = new List<string>();
        for (int at = 0; at < data.Length;)
        {
            at += splitter.Write(data.AsSpan(at, Math.Min(chunk, data.Length - at)));
            while (splitter.TryReadFrame(out ReadOnlySpan<byte> frame))
            {
                frames.Add(Hash(frame));
            }
        }

        return new { tramas = frames, muestreo = splitter.LastSampleRate, canales = splitter.LastChannels };
    }

    private static object Ogg(byte[] data, int chunk)
    {
        var reader = new OggPacketReader();
        var packets = new List<string>();
        for (int at = 0; at < data.Length;)
        {
            at += reader.Write(data.AsSpan(at, Math.Min(chunk, data.Length - at)));
            while (reader.TryReadAudioPacket(out ReadOnlySpan<byte> packet))
            {
                packets.Add(Hash(packet));
            }
        }

        return new { paquetes = packets, codec = reader.Codec.ToString(), muestreo = reader.SampleRate, canales = reader.Channels };
    }

    private static object Decode(byte[] data, StreamCodec codec, string outputPath)
    {
        var splitter = new CompressedFrameSplitter(codec);
        IAudioDecoder? decoder = null;
        var pcm = new List<float>();
        float[] scratch = new float[8192];
        for (int at = 0; at < data.Length;)
        {
            at += splitter.Write(data.AsSpan(at, Math.Min(4096, data.Length - at)));
            while (splitter.TryReadFrame(out ReadOnlySpan<byte> frame))
            {
                decoder ??= ManagedAudioDecoders.Create(codec, splitter.LastSampleRate, splitter.LastChannels);
                decoder.SubmitFrame(frame, 0);
                int n;
                while ((n = decoder.DrainPcm(scratch)) > 0)
                {
                    pcm.AddRange(scratch.AsSpan(0, n));
                }
            }
        }

        WriteFloats(outputPath, CollectionsMarshal.AsSpan(pcm));
        return new { muestreo = decoder?.OutputFormat.SampleRate, canales = decoder?.OutputFormat.Channels, muestras = pcm.Count };
    }

    private static object Hls(string text, Uri baseUri)
    {
        HlsPlaylist p = HlsPlaylist.Parse(text, baseUri);
        return new
        {
            maestra = p.IsMaster,
            variantes = p.Variants.Select(v => new { uri = v.Uri.AbsoluteUri, bw = v.Bandwidth, codecs = v.Codecs, audio = v.AudioGroup }),
            segmentos = p.Segments.Select(s => new { uri = s.Uri.AbsoluteUri, sec = s.Sequence, dur = s.Duration, clave = s.KeyUri?.AbsoluteUri, iv = s.KeyIv is null ? null : Convert.ToHexStringLower(s.KeyIv) }),
            objetivo = p.TargetDuration,
            fin = p.IsEnded,
            mapa = p.InitializationUri?.AbsoluteUri,
            audio = p.AudioRenditions.ToDictionary(x => x.Key, x => x.Value.AbsoluteUri),
        };
    }

    private static float[] Taps(int count, float cutoff, float rate, WindowType window)
    {
        float[] taps = new float[count];
        DspMath.DesignLowPass(taps, cutoff, rate, window);
        return taps;
    }

    private static object Decimate(int factor, int taps, float cutoff, float rate, string inPath, string outPath, int block)
    {
        float[] x = ReadFloats(inPath);
        var real = new FirDecimator(factor, taps, cutoff, rate);
        var complex = new ComplexFirDecimator(factor, taps, cutoff, rate);
        float[] interleaved = new float[x.Length * 2];
        for (int i = 0; i < x.Length; i++)
        {
            interleaved[2 * i] = x[i];
            interleaved[(2 * i) + 1] = -x[i];
        }

        var y = new List<float>();
        float maxDifference = 0;
        float[] output = new float[block + 1];
        float[] outputC = new float[(block + 1) * 2];
        for (int at = 0; at < x.Length; at += block)
        {
            int n = Math.Min(block, x.Length - at);
            int m = real.Process(x.AsSpan(at, n), output);
            int mc = complex.Process(interleaved.AsSpan(at * 2, n * 2), outputC);
            if (mc != 2 * m)
            {
                throw new InvalidOperationException("Los dos diezmadores dan longitudes distintas");
            }

            for (int i = 0; i < m; i++)
            {
                y.Add(output[i]);
                maxDifference = Math.Max(maxDifference, Math.Max(Math.Abs(outputC[2 * i] - output[i]), Math.Abs(outputC[(2 * i) + 1] + output[i])));
            }
        }

        WriteFloats(outPath, CollectionsMarshal.AsSpan(y));
        return new { muestras = y.Count, diferencia = maxDifference };
    }

    private static object Biquad(string type, float f, float rate, float q, string inPath, string outPath)
    {
        BiquadFilter filter = type switch
        {
            "bajo" => BiquadFilter.LowPass(f, rate, q),
            "alto" => BiquadFilter.HighPass(f, rate, q),
            _ => BiquadFilter.BandPass(f, rate, q),
        };
        float[] x = ReadFloats(inPath);
        filter.Process(x);
        WriteFloats(outPath, x);
        return x.Length;
    }

    private static object Deemphasis(float tau, float rate, string inPath, string outPath)
    {
        OnePoleLowPass filter = OnePoleLowPass.FromTimeConstant(tau, rate);
        float[] x = ReadFloats(inPath);
        filter.Process(x);
        WriteFloats(outPath, x);
        return x.Length;
    }

    private static object Resample(int channels, int inputRate, int outputRate, string inPath, string outPath, int block)
    {
        float[] x = ReadFloats(inPath);
        var resampler = new StreamingResampler(channels, inputRate, outputRate);
        var y = new List<float>();
        float[] output = new float[(int)(((long)block * outputRate / inputRate) + 8) * channels];
        for (int at = 0; at < x.Length; at += block * channels)
        {
            int n = Math.Min(block * channels, x.Length - at);
            int frames = resampler.Process(x.AsSpan(at, n), output);
            y.AddRange(output.AsSpan(0, frames * channels));
        }

        WriteFloats(outPath, CollectionsMarshal.AsSpan(y));
        return y.Count;
    }

    private static object Demodulate(string mode, string inPath, string outPath)
    {
        float[] iq = ReadFloats(inPath);
        var rds = new RdsDecoder();
        IDemodulator demodulator = mode switch
        {
            "am" => new AmDemodulator(),
            "nfm" => new FmDemodulator(DemodulationMode.Nfm),
            _ => new FmDemodulator(DemodulationMode.Wfm, rds),
        };
        var y = new List<float>();
        float[] output = new float[DspConstants.MaxIqBlock];
        const int block = 45_600;
        for (int at = 0; at < iq.Length; at += block)
        {
            int n = demodulator.Process(iq.AsSpan(at, Math.Min(block, iq.Length - at)), output);
            y.AddRange(output.AsSpan(0, n));
        }

        WriteFloats(outPath, CollectionsMarshal.AsSpan(y));
        return new { ps = rds.ProgramService, rt = rds.RadioText, pi = (int)rds.ProgramIdentification, grupos = rds.GroupsDecoded, estereo = demodulator.Metrics.IsStereo, nivel = demodulator.Metrics.LevelDbfs, snr = demodulator.Metrics.SnrDb };
    }

    private static object Atan2(string inPath, string outPath)
    {
        float[] x = ReadFloats(inPath);
        float[] y = new float[x.Length / 2];
        for (int i = 0; i < y.Length; i++)
        {
            y[i] = DspMath.FastAtan2(x[2 * i], x[(2 * i) + 1]);
        }

        WriteFloats(outPath, y);
        return y.Length;
    }
}
