using System;
using System.IO;
using RadioEmblema.Audio.Streaming;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using Xunit;

namespace RadioEmblema.Tests;

/// <summary>
/// Decodificadores en C# (MP3 con NLayer, AAC con SharpJaad) sobre archivos reales generados con ffmpeg:
/// un tono de 440 Hz en el canal izquierdo y de 880 Hz en el derecho, a amplitud 1/16 (el generador «sine» de ffmpeg
/// emite a 1/8 y se atenúa a la mitad), durante 3 s.
/// </summary>
public class DecodificadoresTests
{
    [Theory]
    [InlineData("mp3_44k_estereo.mp3", StreamCodec.Mp3, 44_100, 2)]
    [InlineData("mp3_22k_mono.mp3", StreamCodec.Mp3, 22_050, 1)]
    [InlineData("mp2_48k_estereo.mp2", StreamCodec.Mp3, 48_000, 2)]
    [InlineData("aac_44k_estereo.aac", StreamCodec.Aac, 44_100, 2)]
    [InlineData("aac_48k_mono.aac", StreamCodec.Aac, 48_000, 1)]
    public void DecodificadorGestionado_ReproduceElTono(string file, StreamCodec codec, int rate, int sourceChannels)
    {
        byte[] data = File.ReadAllBytes(TestSupport.PathOf("tests/RadioEmblema.Tests/Media/" + file));
        float[] pcm = Decode(data, codec, out PcmFormat format, chunk: 1777);

        Assert.Equal(rate, format.SampleRate);

        // SharpJaad entrega el AAC mono duplicado en dos canales (por si lleva estéreo paramétrico).
        int channels = format.Channels;
        Assert.True(channels == sourceChannels || (codec == StreamCodec.Aac && sourceChannels == 1 && channels == 2));
        int frames = pcm.Length / channels;
        Assert.InRange(frames, (int)(rate * 2.8), (int)(rate * 3.2));

        // Se analiza el segundo central, ya sin el transitorio inicial del códec.
        int start = rate;
        float left440 = Tone(pcm, channels, 0, start, rate, 440, rate);
        float left880 = Tone(pcm, channels, 0, start, rate, 880, rate);
        if (sourceChannels == 2)
        {
            float right880 = Tone(pcm, channels, 1, start, rate, 880, rate);
            float right440 = Tone(pcm, channels, 1, start, rate, 440, rate);
            Assert.InRange(left440, 0.052f, 0.07f);
            Assert.InRange(right880, 0.052f, 0.07f);
            Assert.True(left880 < 0.006f && right440 < 0.006f, "Los canales no deben mezclarse.");
        }
        else
        {
            // Mezcla a mono de ffmpeg: los dos tonos, atenuados, en el mismo canal.
            Assert.InRange(left440, 0.025f, 0.05f);
            Assert.InRange(left880, 0.025f, 0.05f);
        }

        foreach (float sample in pcm)
        {
            Assert.True(float.IsFinite(sample) && MathF.Abs(sample) <= 1.01f);
        }
    }

    [Fact]
    public void DecodificadorGestionado_ToleraBasuraYTramasTruncadas()
    {
        byte[] data = File.ReadAllBytes(TestSupport.PathOf("tests/RadioEmblema.Tests/Media/mp3_44k_estereo.mp3"));
        var random = new Random(7);
        for (int i = 2000; i < data.Length; i += 997)
        {
            data[i] = (byte)random.Next(256); // Corrupción dispersa dentro de las tramas.
        }

        float[] pcm = Decode(data, StreamCodec.Mp3, out _, chunk: 333);
        Assert.True(pcm.Length > 44_100 * 2 * 2, "Debe seguir produciendo audio pese a los errores.");

        byte[] aac = File.ReadAllBytes(TestSupport.PathOf("tests/RadioEmblema.Tests/Media/aac_44k_estereo.aac"));
        for (int i = 3000; i < aac.Length; i += 1499)
        {
            aac[i] ^= 0x5A;
        }

        pcm = Decode(aac, StreamCodec.Aac, out _, chunk: 4096);
        Assert.True(pcm.Length > 44_100 * 2, "El AAC dañado no debe detener la decodificación.");
    }

    [Fact]
    public void DecodificadorGestionado_SoloBasura_AcabaEnFormatoNoSoportado()
    {
        using IAudioDecoder decoder = ManagedAudioDecoders.Create(StreamCodec.Aac, 44_100, 2);
        byte[] frame = new byte[200];
        new Random(3).NextBytes(frame);
        frame[0] = 0xFF;
        frame[1] = 0xF1;
        frame[2] = 0x50; // AAC-LC, 44,1 kHz.
        frame[3] = 0x80; // Estéreo.
        float[] sink = new float[8192];
        var ex = Assert.Throws<RadioEmblemaException>(() =>
        {
            for (int i = 0; i < 500; i++)
            {
                decoder.SubmitFrame(frame, 0);
                while (decoder.DrainPcm(sink) > 0)
                {
                }
            }
        });
        Assert.Equal(ErrorCode.FormatoNoSoportado, ex.Code);
    }

    [Fact]
    public void Decodificador_HayAlternativaEnTodasLasPlataformas()
    {
        Assert.True(PlatformAudioDecoders.IsSupported);
        Assert.True(ManagedAudioDecoders.Supports(StreamCodec.Mp3));
        Assert.True(ManagedAudioDecoders.Supports(StreamCodec.Aac));
        Assert.False(ManagedAudioDecoders.Supports(StreamCodec.Ogg));
        if (!OperatingSystem.IsAndroid() && !OperatingSystem.IsWindows())
        {
            using IAudioDecoder mp3 = PlatformAudioDecoders.Create(StreamCodec.Mp3, 44_100, 2, default, default, 0);
            Assert.IsType<ManagedMp3Decoder>(mp3);
            var ex = Assert.Throws<RadioEmblemaException>(() => PlatformAudioDecoders.Create(StreamCodec.Ogg, 48_000, 2, default, default, 0));
            Assert.Equal(ErrorCode.FormatoNoSoportado, ex.Code);
        }
    }

    private static float[] Decode(byte[] data, StreamCodec codec, out PcmFormat format, int chunk)
    {
        var splitter = new CompressedFrameSplitter(codec);
        IAudioDecoder? decoder = null;
        var output = new System.Collections.Generic.List<float>(400_000);
        float[] scratch = new float[4096];
        format = default;
        try
        {
            for (int offset = 0; offset < data.Length;)
            {
                int accepted = splitter.Write(data.AsSpan(offset, Math.Min(chunk, data.Length - offset)));
                offset += accepted;
                while (splitter.TryReadFrame(out ReadOnlySpan<byte> frame))
                {
                    decoder ??= ManagedAudioDecoders.Create(codec, splitter.LastSampleRate, splitter.LastChannels);
                    while (!decoder.SubmitFrame(frame, 0))
                    {
                        Drain(decoder, scratch, output);
                    }

                    Drain(decoder, scratch, output);
                    format = decoder.OutputFormat;
                }
            }
        }
        finally
        {
            decoder?.Dispose();
        }

        return output.ToArray();
    }

    private static void Drain(IAudioDecoder decoder, float[] scratch, System.Collections.Generic.List<float> output)
    {
        int n;
        while ((n = decoder.DrainPcm(scratch)) > 0)
        {
            output.AddRange(new ArraySegment<float>(scratch, 0, n));
        }
    }

    /// <summary>Amplitud RMS de un tono (Goertzel por correlación) en un canal.</summary>
    private static float Tone(float[] pcm, int channels, int channel, int startFrame, int frames, double hz, int rate)
    {
        double re = 0;
        double im = 0;
        for (int i = 0; i < frames; i++)
        {
            double phase = 2 * Math.PI * hz * i / rate;
            float s = pcm[((startFrame + i) * channels) + channel];
            re += s * Math.Cos(phase);
            im += s * Math.Sin(phase);
        }

        double amplitude = 2 * Math.Sqrt((re * re) + (im * im)) / frames;
        return (float)amplitude;
    }
}
