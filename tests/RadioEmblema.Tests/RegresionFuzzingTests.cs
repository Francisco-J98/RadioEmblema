using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using RadioEmblema.Audio.Streaming;
using RadioEmblema.Core.Models;
using RadioEmblema.Data;
using Xunit;

namespace RadioEmblema.Tests;

/// <summary>Un caso mínimo y legible por cada fallo que encontraron el fuzzing y las pruebas diferenciales en la 1.1.4.</summary>
public sealed class RegresionFuzzingTests
{
    private static byte[] Media(string name) => File.ReadAllBytes(TestSupport.PathOf("tests/RadioEmblema.Tests/Media/" + name));

    private static List<byte[]> Split(StreamCodec codec, byte[] data, int chunk, out CompressedFrameSplitter splitter)
    {
        splitter = new CompressedFrameSplitter(codec);
        var frames = new List<byte[]>();
        for (int at = 0; at < data.Length;)
        {
            at += splitter.Write(data.AsSpan(at, Math.Min(chunk, data.Length - at)));
            while (splitter.TryReadFrame(out ReadOnlySpan<byte> frame))
            {
                frames.Add(frame.ToArray());
            }
        }

        return frames;
    }

    /// <summary>Tramas AAC de relleno: cabecera ADTS correcta y carga a cero.</summary>
    private static byte[] Adts(int length, int count)
    {
        byte[] data = new byte[length * count];
        for (int i = 0; i < count; i++)
        {
            Span<byte> h = data.AsSpan(i * length);
            h[0] = 0xFF;
            h[1] = 0xF1;
            h[2] = 0x50;
            h[3] = (byte)(0x80 | (length >> 11));
            h[4] = (byte)(length >> 3);
            h[5] = (byte)((length & 7) << 5);
        }

        return data;
    }

    [Theory]
    [InlineData("[null]")]
    [InlineData("[{\"id\":\"ab\",\"nombre\":\"x\",\"ambito\":\"local\",\"streams\":[null]}]")]
    [InlineData("[{\"id\":\"ab\",\"nombre\":\"x\",\"ambito\":\"local\",\"frecuencias\":[null]}]")]
    [InlineData("[{\"id\":\"ab\",\"nombre\":\"x\",\"ambito\":\"local\",\"frecuencias\":[{\"banda\":\"FM\",\"khz\":9223372036854775807,\"provincia\":\"28\"}]}]")]
    public void Catalogo_EntradasNulasOImposibles_SeIgnoranConAviso(string stations)
    {
        string good = "{\"id\":\"buena\",\"nombre\":\"Buena\",\"ambito\":\"nacional\"}";
        string json = "{\"esquema\":1,\"emisoras\":" + stations[..^1] + "," + good + "]}";
        StationCatalogParseResult result = StationCatalogParser.Parse(Encoding.UTF8.GetBytes(json));
        Assert.Contains(result.Stations, s => s.Id == "buena");
        Assert.Single(result.Warnings);
    }

    [Fact]
    public void RadioBrowser_EntradaNula_NoImpideLeerLasDemas()
    {
        var good = new RadioBrowserStation { StationUuid = "a1b2", Name = "Radio", Url = "https://a.example/x.mp3", CountryCode = "ES", LastCheckOk = 1 };
        Assert.Single(StationSyncService.Convert([null!, good]));
    }

    [Fact]
    public void Separador_CaratulaMayorQueElBufer_SeSaltaEntera()
    {
        // Una carátula JPEG contiene bytes que parecen cabeceras de audio: aquí, tramas MP3 falsas de 32 kHz.
        byte[] fake = new byte[200_000];
        for (int i = 0; i + 4 <= fake.Length; i += 576)
        {
            fake[i] = 0xFF;
            fake[i + 1] = 0xFB;
            fake[i + 2] = 0x98;
        }

        int size = fake.Length;
        byte[] tag = [(byte)'I', (byte)'D', (byte)'3', 3, 0, 0, (byte)(size >> 21), (byte)((size >> 14) & 0x7F), (byte)((size >> 7) & 0x7F), (byte)(size & 0x7F)];
        byte[] audio = Media("mp3_44k_estereo.mp3").AsSpan(45).ToArray();
        List<byte[]> plain = Split(StreamCodec.Mp3, audio, 4096, out _);
        List<byte[]> tagged = Split(StreamCodec.Mp3, [.. tag, .. fake, .. audio], 4096, out CompressedFrameSplitter splitter);
        Assert.Equal(44_100, splitter.LastSampleRate);
        Assert.Equal(plain.Count, tagged.Count);
        Assert.Equal(plain[0], tagged[0]);
    }

    [Fact]
    public void Separador_Id3Casual_NoTiraElAudioQueLoSigue()
    {
        byte[] audio = Adts(100, 20);
        byte[] data = [(byte)'I', (byte)'D', (byte)'3', 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, .. audio];
        Assert.Equal(20, Split(StreamCodec.Aac, data, data.Length, out _).Count);
        byte[] huge = [(byte)'I', (byte)'D', (byte)'3', 3, 0, 0, 0x7F, 0x7F, 0x7F, 0x7F, .. audio];
        Assert.Equal(20, Split(StreamCodec.Aac, huge, huge.Length, out _).Count);
    }

    [Fact]
    public void Separador_ElResultadoNoDependeDelTroceado()
    {
        // Con 4 a 6 bytes de la segunda trama ADTS a la vista, la primera se descartaba.
        byte[] data = [.. Adts(100, 6), 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, .. Adts(77, 6)];
        List<byte[]> expected = Split(StreamCodec.Aac, data, data.Length, out _);
        Assert.Equal(12, expected.Count);
        for (int chunk = 1; chunk < 240; chunk++)
        {
            Assert.Equal(expected, Split(StreamCodec.Aac, data, chunk, out _));
        }
    }

    [Fact]
    public void MpegTs_BasuraAlFinalDeUnBloque_NoCuestaElPaqueteSiguiente()
    {
        byte[] clean = Media("hls_seg0.ts");
        var expected = Demux([clean]);
        var actual = Demux([[.. clean.AsSpan(0, 188 * 20), .. new byte[60]], clean[(188 * 20)..]]);
        Assert.True(expected.Count > 100);
        Assert.Equal(expected, actual);
    }

    private static List<byte[]> Demux(byte[][] blocks)
    {
        var demuxer = new MpegTsDemuxer();
        CompressedFrameSplitter? splitter = null;
        var frames = new List<byte[]>();
        foreach (byte[] part in blocks.SelectMany(b => b.Chunk(6_016)))
        {
            demuxer.Process(part, ref splitter, static c => new CompressedFrameSplitter(c));
            while (splitter is not null && splitter.TryReadFrame(out ReadOnlySpan<byte> frame))
            {
                frames.Add(frame.ToArray());
            }
        }

        return frames;
    }

    [Fact]
    public void Hls_SecuenciaRepetidaODuracionInfinita_SeIgnoran()
    {
        HlsPlaylist list = HlsPlaylist.Parse("#EXTM3U\n#EXT-X-TARGETDURATION:1e999\n#EXT-X-MEDIA-SEQUENCE:7\n#EXTINF:4,\na.ts\n#EXT-X-MEDIA-SEQUENCE:3\n#EXTINF:4,\nb.ts\n", new Uri("https://e.example/l.m3u8"));
        Assert.Equal([7L, 8L], list.Segments.Select(s => s.Sequence));
        Assert.Equal(6, list.TargetDuration);
        list = HlsPlaylist.Parse("#EXTM3U\n#EXT-X-MEDIA-SEQUENCE:9223372036854775807\na.ts\nb.ts\n", new Uri("https://e.example/l.m3u8"));
        Assert.True(list.Segments[1].Sequence > list.Segments[0].Sequence);
    }
}
