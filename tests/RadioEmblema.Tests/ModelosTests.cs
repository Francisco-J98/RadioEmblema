using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using RadioEmblema.Audio.Streaming;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using RadioEmblema.Data;
using Xunit;

namespace RadioEmblema.Tests;

/// <summary>Pruebas diferenciales contra modelos ingenuos (una cola, un bucle, la fórmula en doble precisión).</summary>
public sealed class ModelosTests
{
    [Fact]
    public void RingBuffer_SeComportaComoUnaCola()
    {
        var random = new Random(5);
        foreach (int capacity in new[] { 2, 5, 64 })
        {
            var ring = new RingBuffer<int>(capacity);
            Assert.Equal((int)BitOperations.RoundUpToPowerOf2((uint)capacity), ring.Capacity);
            var model = new Queue<int>();
            int next = 0;
            for (int i = 0; i < 20_000; i++)
            {
                int n = random.Next(0, ring.Capacity + 4);
                int[] data = Enumerable.Range(next, n).ToArray();
                int[] destination = new int[n];
                switch (random.Next(6))
                {
                    case 0:
                    case 1:
                        int written = ring.Write(data);
                        Assert.Equal(Math.Min(n, ring.Capacity - model.Count), written);
                        data.Take(written).ToList().ForEach(model.Enqueue);
                        next += written;
                        break;
                    case 2:
                        int expectedLoss = Math.Max(0, Math.Min(n, ring.Capacity) - (ring.Capacity - model.Count));
                        Assert.Equal(expectedLoss, ring.WriteOverwrite(data));
                        data.ToList().ForEach(model.Enqueue);
                        while (model.Count > ring.Capacity)
                        {
                            model.Dequeue();
                        }

                        next += n;
                        break;
                    case 3:
                        int peeked = ring.Peek(destination);
                        Assert.Equal(model.Take(n), destination.Take(peeked));
                        int read = ring.Read(destination);
                        Assert.Equal(peeked, read);
                        for (int k = 0; k < read; k++)
                        {
                            Assert.Equal(model.Dequeue(), destination[k]);
                        }

                        break;
                    case 4:
                        int skipped = ring.Skip(n - 1);
                        Assert.Equal(Math.Clamp(n - 1, 0, model.Count), skipped);
                        for (int k = 0; k < skipped; k++)
                        {
                            model.Dequeue();
                        }

                        break;
                    default:
                        if (random.Next(20) == 0)
                        {
                            ring.Clear();
                            model.Clear();
                        }

                        break;
                }

                Assert.Equal(model.Count, ring.AvailableToRead);
                Assert.Equal(ring.Capacity - model.Count, ring.AvailableToWrite);
                Assert.Equal(model.Count / (float)ring.Capacity, ring.FillRatio);
            }
        }
    }

    [Fact]
    public void RejillaDeFrecuencias_IgualQueLaBusquedaExhaustiva()
    {
        foreach ((long min, long max, long step) in new[] { (0L, 100L, 7L), (531L, 1602L, 9L), (10L, 10L, 3L), (-20L, 33L, 5L), (0L, 64L, 4L) })
        {
            long[] raster = Enumerable.Range(0, (int)((max - min) / step) + 1).Select(i => min + (i * step)).ToArray();
            for (long v = min - 15; v <= max + 15; v++)
            {
                long snapped = FrequencyMath.SnapToRaster(v, min, max, step);
                long clamped = Math.Clamp(v, min, max);
                Assert.Contains(snapped, raster);
                Assert.Equal(raster.Min(r => Math.Abs(r - clamped)), Math.Abs(snapped - clamped));
                foreach (int steps in new[] { -3, -1, 0, 1, 2, raster.Length })
                {
                    int index = Array.IndexOf(raster, snapped) + steps;
                    long expected = raster[((index % raster.Length) + raster.Length) % raster.Length];
                    Assert.Equal(expected, FrequencyMath.StepWithWrap(v, min, max, step, steps));
                }
            }
        }

        // A media distancia se redondea hacia arriba.
        Assert.Equal(4, FrequencyMath.SnapToRaster(2, 0, 64, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => FrequencyMath.SnapToRaster(1, 0, 5, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => FrequencyMath.SnapToRaster(1, 0, 5, -1));
        Assert.Equal(0.25, FrequencyMath.InverseLerpClamped(10, 50, 20));
        Assert.Equal(0, FrequencyMath.InverseLerpClamped(10, 50, 5));
        Assert.Equal(1, FrequencyMath.InverseLerpClamped(10, 50, 99));
        Assert.Equal(0, FrequencyMath.InverseLerpClamped(10, 10, 99));
    }

    [Theory]
    [InlineData(0, "0 kHz")]
    [InlineData(999_000, "999 kHz")]
    [InlineData(29_999_999, "29999 kHz")]
    [InlineData(30_000_000, "30,0 MHz")]
    [InlineData(98_100_000, "98,1 MHz")]
    [InlineData(98_150_000, "98,15 MHz")]
    [InlineData(98_104_999, "98,1 MHz")]
    [InlineData(98_105_000, "98,11 MHz")]
    public void FormatoDeFrecuencia_YBufferJusto(long hertz, string expected)
    {
        var frequency = new Frequency(hertz);
        Assert.Equal(expected, frequency.ToString());
        char[] exact = new char[expected.Length];
        Assert.True(frequency.TryFormat(exact, out int written));
        Assert.Equal(expected.Length, written);
        Assert.False(frequency.TryFormat(new char[expected.Length - 1], out written));
        Assert.Equal(0, written);
        Assert.False(frequency.TryFormat([], out _));
    }

    [Fact]
    public void Normalizar_ConDestinoCorto_NoSeSaleNiAcabaEnEspacio()
    {
        const string source = "  Ràdio  4 · Música'l È";
        string full = TextNormalizer.NormalizeToString(source);
        Assert.Equal("radio 4 musical e", full);
        for (int length = 0; length <= full.Length + 2; length++)
        {
            char[] buffer = new char[length];
            int n = TextNormalizer.Normalize(source, buffer);
            string expected = full[..Math.Min(length, full.Length)].TrimEnd();
            Assert.Equal(expected, new string(buffer, 0, n));
        }
    }

    [Fact]
    public void Contraste_CorreccionMinimaYSuficiente()
    {
        var random = new Random(9);
        for (int i = 0; i < 400; i++)
        {
            RgbaColor Random() => new((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
            RgbaColor text = Random();
            RgbaColor background = Random();
            RgbaColor fixedText = ColorContrast.EnsureContrast(text, background, 4.5);
            Assert.True(ColorContrast.Ratio(fixedText, background) >= 4.5);
            Assert.Equal(text.A, fixedText.A);
            Assert.Equal(ColorContrast.Meets(text, background, 4.5), fixedText == text);
            Assert.True(ColorContrast.Ratio(fixedText, background) < 5.2 || fixedText == text
                || fixedText is { R: 255, G: 255, B: 255 } or { R: 0, G: 0, B: 0 }, $"{text} sobre {background}: se corrige de más ({ColorContrast.Ratio(fixedText, background):0.0})");
        }

        // Ratio exacto en el límite: se admite. Negro sobre blanco da 21.
        Assert.Equal(21, ColorContrast.Ratio(RgbaColor.Black, RgbaColor.White), 9);
        Assert.True(ColorContrast.Meets(RgbaColor.Black, RgbaColor.White, ColorContrast.Ratio(RgbaColor.Black, RgbaColor.White)));
        Assert.Equal(new RgbaColor(64, 128, 255, 9), ColorContrast.Mix(new RgbaColor(0, 0, 255, 9), new RgbaColor(255, 255, 255, 1), 0.25f) with { G = 128, B = 255 });
        Assert.Equal(new RgbaColor(100, 50, 0, 9), ColorContrast.Mix(new RgbaColor(100, 50, 0, 9), RgbaColor.White, -3));
    }

    [Fact]
    public void MatematicaDsp_IgualQueLaFormulaEnDoblePrecision()
    {
        var random = new Random(11);
        foreach (int length in new[] { 0, 1, 7, 8, 9, 16, 31, 100 })
        {
            float[] a = Enumerable.Range(0, length).Select(_ => (random.NextSingle() * 2) - 1).ToArray();
            float[] b = Enumerable.Range(0, length + 3).Select(_ => (random.NextSingle() * 2) - 1).ToArray();
            double dot = 0;
            double squares = 0;
            for (int i = 0; i < length; i++)
            {
                dot += (double)a[i] * b[i];
                squares += (double)a[i] * a[i];
            }

            Assert.Equal(dot, DspMath.Dot(a, b), 1e-5);
            Assert.Equal(length == 0 ? 0 : Math.Sqrt(squares / length), DspMath.Rms(a), 1e-6);
            Assert.Equal(length == 0 ? 0 : a.Max(MathF.Abs), DspMath.Peak(a));
            float[] scaled = (float[])a.Clone();
            DspMath.Scale(scaled, -2.5f);
            Assert.Equal(a.Select(v => v * -2.5f), scaled);
        }

        for (double angle = -3.14; angle <= 3.14; angle += 0.01)
        {
            double r = 0.001 + (random.NextDouble() * 5);
            Assert.Equal(angle, DspMath.FastAtan2((float)(r * Math.Sin(angle)), (float)(r * Math.Cos(angle))), 3e-4);
        }

        Assert.Equal(0f, DspMath.FastAtan2(0, 0));
        for (float x = -4; x <= 4; x += 0.05f)
        {
            double expected = Math.Abs(x) >= 3 ? Math.Sign(x) : x * (27 + (x * x)) / (27 + (9 * x * x));
            Assert.Equal(expected, DspMath.SoftClip(x), 1e-6);
            Assert.Equal(Math.Abs(x) < 1e-6 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x), DspMath.Sinc(x), 1e-6);
        }

        Assert.Equal(-20f, DspMath.AmplitudeToDbfs(0.1f), 1e-4f);
        Assert.Equal(-10f, DspMath.PowerToDb(0.1f), 1e-4f);
        Assert.Equal(DspMath.MinDbfs, DspMath.AmplitudeToDbfs(0));
        Assert.Equal(DspMath.MinDbfs, DspMath.PowerToDb(-1));
        Assert.Equal(0.1f, DspMath.DbToAmplitude(-20), 1e-6f);
        Assert.Equal(1f / 3.375f, DspMath.OnePoleAlpha(50e-6f, 47_500), 1e-5f);
        Assert.Equal(3f, DspMath.Ballistics(1, 5, 0.5f, 0.1f));
        Assert.Equal(4.6f, DspMath.Ballistics(5, 1, 0.5f, 0.1f), 1e-6f);
        Assert.Equal(1024, DspMath.NextPowerOfTwo(1000));
        Assert.Equal(1024, DspMath.NextPowerOfTwo(1024));

        float[] f = new float[3];
        DspMath.ConvertIqUInt8ToFloat([0, 255, 191], f);
        Assert.Equal((-1f, 1f), (f[0], f[1]));
        Assert.Equal(63.5f / 127.5f, f[2], 1e-6f);
        DspMath.ConvertInt16ToFloat([short.MinValue, 16384, -1], f);
        Assert.Equal([-1f, 0.5f, -1f / 32768], f);
        short[] s = new short[4];
        DspMath.ConvertFloatToInt16([-3f, 3f, 0.5f, -0.25f], s);
        Assert.Equal(new short[] { -32767, 32767, 16384, -8192 }, s);
        Assert.Throws<ArgumentException>(() => DspMath.ConvertIqUInt8ToFloat([1, 2], new float[1]));
    }

    [Fact]
    public void ReintentoCreciente_DentroDelMargen()
    {
        var policy = new BackoffPolicy(TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(2), 0.1);
        for (int round = 0; round < 3; round++)
        {
            for (int i = 0; i < 40; i++)
            {
                double ideal = Math.Min(2_000, 100 * Math.Pow(2, i));
                Assert.Equal(i, policy.Attempt);
                Assert.InRange(policy.NextDelay().TotalMilliseconds, ideal * 0.899, ideal * 1.101);
            }

            policy.Reset();
        }

        var exact = new BackoffPolicy(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100), 0);
        Assert.Equal(100, exact.NextDelay().TotalMilliseconds);
        double[] sample = Enumerable.Range(0, 200).Select(_ => new BackoffPolicy(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), 0.5).NextDelay().TotalSeconds).ToArray();
        Assert.True(sample.Min() < 0.8 && sample.Max() > 1.2, "La variación aleatoria reparte los reintentos a ambos lados.");
        Assert.Throws<ArgumentOutOfRangeException>(() => new BackoffPolicy(TimeSpan.Zero, TimeSpan.FromSeconds(1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BackoffPolicy(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void Hls_VariantesClavesYAtributos()
    {
        var uri = new Uri("https://e.example/a/l.m3u8");
        HlsPlaylist master = HlsPlaylist.Parse("\uFEFF#EXTM3U\r\n#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"g\",NAME=\"a,b=c\",URI=\"audio.m3u8\"\n#EXT-X-MEDIA:TYPE=VIDEO,GROUP-ID=\"v\",URI=\"video.m3u8\"\n"
            + "#EXT-X-STREAM-INF:BANDWIDTH=300000\nalta.m3u8\n#EXT-X-STREAM-INF:CODECS=\"mp4a.40.2,x\",BANDWIDTH=128000\nmedia.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=64000,AUDIO=\"g\"\nbaja.m3u8\n#EXT-X-STREAM-INF:AUDIO=\"no\"\nnada.m3u8\n", uri);
        Assert.True(master.IsMaster);
        Assert.Equal([300_000L, 128_000L, 64_000L, 0L], master.Variants.Select(v => v.Bandwidth));
        Assert.Equal("mp4a.40.2,x", master.Variants[1].Codecs);
        Assert.Equal("g", Assert.Single(master.AudioRenditions).Key);
        Assert.EndsWith("/a/media.m3u8", master.SelectVariant(192_000).AbsoluteUri);
        Assert.EndsWith("/a/media.m3u8", master.SelectVariant(128_000).AbsoluteUri);
        Assert.EndsWith("/a/audio.m3u8", master.SelectVariant(127_999).AbsoluteUri); // La variante de 64 kbit/s remite a su grupo de audio.
        Assert.EndsWith("/a/alta.m3u8", master.SelectVariant(300_000).AbsoluteUri);
        HlsPlaylist big = HlsPlaylist.Parse("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=900\na\n#EXT-X-STREAM-INF:BANDWIDTH=500\nb\n#EXT-X-STREAM-INF:BANDWIDTH=700\nc\n", uri);
        Assert.EndsWith("/a/b", big.SelectVariant(100).AbsoluteUri);

        HlsPlaylist media = HlsPlaylist.Parse("#EXTM3U\n#EXT-X-TARGETDURATION:4\n#EXT-X-KEY:METHOD=AES-128,URI=\"k\",IV=0X000102030405060708090A0B0C0D0E0F\n#EXTINF:3.5\na\n#EXTINF:nan,\nb\n#EXTINF:-2,\nc\n#EXTINF:99,\n#EXT-X-KEY:METHOD=NONE\nd\ne\n#EXT-X-KEY:METHOD=AES-128,URI=\"k2\",IV=0x12\nf\n#EXT-X-ENDLIST", uri);
        Assert.False(media.IsMaster);
        Assert.Throws<InvalidOperationException>(() => media.SelectVariant(1));
        Assert.Equal([3.5, 0, 0, 30, 0, 0], media.Segments.Select(s => s.Duration));
        Assert.Equal([0L, 1, 2, 3, 4, 5], media.Segments.Select(s => s.Sequence));
        Assert.Equal(Enumerable.Range(0, 16).Select(i => (byte)i), media.Segments[0].KeyIv);
        Assert.Null(media.Segments[3].KeyUri);
        Assert.Null(media.Segments[3].KeyIv);
        Assert.Null(media.Segments[5].KeyIv); // IV mal escrito: se deriva de la secuencia.
        Assert.True(media.IsEnded);
        Assert.False(media.UsesFragmentedMp4);
        Assert.False(media.UsesUnsupportedEncryption);
        HlsPlaylist sample = HlsPlaylist.Parse("#EXTM3U\n#EXT-X-MAP:BYTERANGE=\"1@2\",URI=\"i.mp4\"\n#EXT-X-KEY:METHOD=SAMPLE-AES,URI=\"k\"\na", uri);
        Assert.True(sample.UsesUnsupportedEncryption);
        Assert.True(sample.UsesFragmentedMp4);
        Assert.EndsWith("/a/i.mp4", sample.InitializationUri!.AbsoluteUri);
        Assert.False(sample.IsEnded);
        Assert.Throws<FormatException>(() => HlsPlaylist.Parse("<html>", uri));
        Assert.Equal([0, 0, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8], HlsPlaylist.IvFromSequence(0x0102030405060708));
        Assert.Equal("1", HlsPlaylist.GetAttribute("A=\"x,B=9\",B=1", "B"));
        Assert.Equal("abc", HlsPlaylist.GetAttribute(" A=\"abc", "A"));
        Assert.Null(HlsPlaylist.GetAttribute("A=1,B", "B"));
        Assert.Null(HlsPlaylist.GetAttribute(string.Empty, "B"));
    }

    [Fact]
    public void CabecerasDeTrama_TablasCompletas()
    {
        // Tablas de ISO 11172-3 / 13818-3 copiadas aparte de las del código.
        int[] l3v1 = [32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
        int[] l2v1 = [32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384];
        int[] v2 = [8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
        for (int h1 = 0; h1 < 256; h1++)
        {
            for (int h2 = 0; h2 < 256; h2++)
            {
                byte h3 = (byte)(h2 * 7);
                int version = (h1 >> 3) & 3;
                int layer = (h1 >> 1) & 3;
                int br = h2 >> 4;
                int sr = (h2 >> 2) & 3;
                bool valid = h1 >= 0xE0 && version != 1 && layer is 1 or 2 && br is > 0 and < 15 && sr < 3 && h1 >= 0xE0 && version != 1;
                bool parsed = MpegAudioHeader.TryParse([0xFF, (byte)h1, (byte)h2, h3], out MpegAudioHeader m);
                if (!valid)
                {
                    Assert.False(parsed);
                    continue;
                }

                int kbps = (version == 3 ? (layer == 1 ? l3v1 : l2v1) : v2)[br - 1];
                int rate = new[] { 44_100, 48_000, 32_000 }[sr] / (version == 3 ? 1 : version == 2 ? 2 : 4);
                int samples = layer == 1 && version != 3 ? 576 : 1152;
                int length = (samples / 8 * kbps * 1000 / rate) + ((h2 >> 1) & 1);
                Assert.Equal(length >= 24, parsed);
                if (parsed)
                {
                    Assert.Equal(new MpegAudioHeader(rate, h3 >> 6 == 3 ? 1 : 2, length, samples, kbps), m);
                }
            }
        }

        Assert.False(MpegAudioHeader.TryParse([0xFF, 0xFB, 0x90], out _));
        Assert.False(MpegAudioHeader.TryParse([0xFE, 0xFB, 0x90, 0], out _));
        int[] rates = [96_000, 88_200, 64_000, 48_000, 44_100, 32_000, 24_000, 22_050, 16_000, 12_000, 11_025, 8_000, 7_350, 0, 0, 0];
        for (int h1 = 0xE0; h1 < 256; h1++)
        {
            for (int h2 = 0; h2 < 256; h2++)
            {
                for (int channels = 0; channels < 4; channels++)
                {
                    int length = (h2 * 31) & 0x1FFF;
                    byte[] h = [0xFF, (byte)h1, (byte)h2, (byte)((channels << 6) | 0x3C | (length >> 11)), (byte)(length >> 3), (byte)(((length & 7) << 5) | 0x1F), 0xFC];
                    int config = ((h2 & 1) << 2) | channels;
                    bool valid = (h1 & 0xF6) == 0xF0 && rates[(h2 >> 2) & 15] != 0 && config != 0 && length >= ((h1 & 1) == 1 ? 7 : 9);
                    Assert.Equal(valid, AdtsHeader.TryParse(h, out AdtsHeader a));
                    if (valid)
                    {
                        Assert.Equal(new AdtsHeader(rates[(h2 >> 2) & 15], config == 1 ? 1 : 2, length, (h2 >> 6) + 1), a);
                    }
                }
            }
        }

        Assert.False(AdtsHeader.TryParse([0xFF, 0xF1, 0x50, 0x80, 0x0C, 0x80], out _));
    }

    [Fact]
    public void DireccionesSinCifrar_SoloDesdeOrigenSinCifrar()
    {
        Uri http = new("http://a.example/");
        Uri https = new("https://a.example/");
        Uri file = new("file:///etc/passwd");
        Assert.True(StreamUriPolicy.IsAllowed(http, http));
        Assert.True(StreamUriPolicy.IsAllowed(http, https));
        Assert.True(StreamUriPolicy.IsAllowed(https, https));
        Assert.False(StreamUriPolicy.IsAllowed(https, http));
        Assert.False(StreamUriPolicy.IsAllowed(http, file));
        Assert.False(StreamUriPolicy.IsAllowed(https, file));
    }

    [Fact]
    public void Catalogo_CamposAvisosYOrdenDeCobertura()
    {
        const string json = """
        {"esquema":1,"version":"v","emisoras":[
         {"id":"nac","nombre":" Nacional ","cadena":" C ","ambito":" NACIONAL ","generos":["rock","jazz","inventado"],"web":"https://w.example/","streams":[
           {"url":"https://a.example/x.M3U8"},{"url":"http://a.example/x.mp3"},{"url":"https://a.example/x.aac"},{"url":"https://a.example/x.opus"},{"url":"https://a.example/x.ogg"},{"url":"https://a.example/x"},
           {"url":"https://a.example/x.mp3","codec":"HE-AAC","kbps":9999},{"url":"https://a.example/x","codec":"mp3","kbps":-4,"comunidad":true},{"url":"https://a.example/x","codec":"opus"},{"url":"https://a.example/x","codec":"m3u8"},{"url":"ftp://a.example/x"},{"url":"nada"}],
          "frecuencias":[{"banda":"fm","khz":98100,"provincia":"28","localidad":" Madrid "},{"banda":"MW","khz":999,"provincia":"28","localidad":" "},{"banda":"OM","khz":1000,"provincia":"28"},{"banda":"FM","khz":70000,"provincia":"28"},{"banda":"TV","khz":98100,"provincia":"28"},{"banda":"FM","khz":0,"provincia":"28"},{"banda":"FM","khz":98100,"provincia":"77"}]},
         {"id":"aut","nombre":"Autonómica","ambito":"autonómico","comunidades":["ES-AN"],"web":"ftp://x"},
         {"id":"prov","nombre":"Provincial","ambito":"provincial","provincias":["41"]},
         {"id":"loc","nombre":"Local","ambito":"local"},
         {"id":"loc","nombre":"Repetida","ambito":"local"},
         {"id":"mal1","nombre":"X","ambito":"autonomico"},{"id":"mal2","nombre":"X","ambito":"provincial"},{"id":"mal3","nombre":"X","ambito":"galáctico"},
         {"id":"mal4","nombre":"X","ambito":"local","provincias":["99"]},{"id":"mal5","nombre":"X","ambito":"local","comunidades":["ES-XX"]},{"id":"Mal 6","nombre":"X","ambito":"local"},{"id":"mal7","ambito":"local"}]}
        """;
        StationCatalogParseResult r = StationCatalogParser.Parse(Encoding.UTF8.GetBytes(json));
        Assert.Equal(["nac", "aut", "prov", "loc"], r.Stations.Select(s => s.Id));
        Assert.Equal("v", r.Version);
        Station nac = r.Stations[0];
        Assert.Equal(("Nacional", "C"), (nac.Name, nac.Network));
        Assert.Equal(StationGenre.Rock | StationGenre.Jazz, nac.Genres);
        Assert.Equal(ProvinceSet.All, nac.Provinces);
        Assert.Equal(CommunitySet.All, nac.Communities);
        Assert.Equal([StreamCodec.Hls, StreamCodec.Mp3, StreamCodec.Aac, StreamCodec.Ogg, StreamCodec.Ogg, StreamCodec.Desconocido, StreamCodec.Aac, StreamCodec.Mp3, StreamCodec.Ogg, StreamCodec.Hls], nac.Streams.Select(s => s.Codec));
        Assert.Equal((1_536, 0), (nac.Streams[6].BitrateKbps, nac.Streams[7].BitrateKbps));
        Assert.Equal([7], nac.Streams.Select((s, i) => (s, i)).Where(x => x.s.IsCommunity).Select(x => x.i));
        Assert.Equal([98_100_000L, 999_000L], nac.Frequencies.Select(f => f.Frequency.Hertz));
        Assert.Equal([RadioBand.FM, RadioBand.AM], nac.Frequencies.Select(f => f.Band));
        Assert.Equal(["Madrid", null], nac.Frequencies.Select(f => f.Locality));
        Assert.Equal(new Uri("https://w.example/"), nac.Website);
        Assert.Null(r.Stations[1].Website);
        Assert.Equal(8, r.Stations[1].Provinces.Count);
        Assert.Equal(1, r.Stations[2].Provinces.Count);
        Assert.Equal(1, r.Stations[2].Communities.Count);
        Assert.True(r.Stations[3].Provinces.IsEmpty);

        // 1 género, 2 direcciones, 5 frecuencias, 1 web, 1 repetida y 7 emisoras no válidas.
        Assert.Equal(17, r.Warnings.Length);
        foreach (string bad in new[] { "", "null", "{", "{\"esquema\":2}", "{\"esquema\":0}", "[]" })
        {
            Assert.Throws<StationCatalogException>(() => StationCatalogParser.Parse(Encoding.UTF8.GetBytes(bad)));
        }

        Assert.Throws<StationCatalogException>(() => StationCatalogParser.Parse([0x1F, 0x8B, 8, 0, 1, 2, 3]));
        byte[] zip = StationCatalogWriter.SerializeCompressed(r.Stations, "otra");
        Assert.Equal((byte)0x1F, zip[0]);
        StationCatalogParseResult back = StationCatalogParser.Parse(new System.IO.MemoryStream(zip));
        Assert.Equal("otra", back.Version);
        Assert.Empty(back.Warnings);
        Assert.Equal(r.Stations.Select(s => s.Name), back.Stations.Select(s => s.Name));
        Assert.Equal(nac.Streams.Where(s => s.Codec != StreamCodec.Desconocido), back.Stations[0].Streams.Where(s => s.Codec != StreamCodec.Desconocido));
        Assert.Equal(nac.Frequencies.ToArray(), back.Stations[0].Frequencies.ToArray());
        Assert.All(new[] { 1, 2, 3 }, i => Assert.Equal(r.Stations[i].Provinces, back.Stations[i].Provinces));
    }
}
