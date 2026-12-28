using System;
using System.Buffers.Binary;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RadioEmblema.Audio.Streaming;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using RadioEmblema.Data;
using Xunit;

namespace RadioEmblema.Tests;

/// <summary>
/// Una prueba por cada fallo de la auditoría de seguridad de la 1.1.3. Reproducen los datos hostiles que se usaron para encontrarlos.
/// </summary>
public sealed class AuditoriaSeguridadTests
{
    private static byte[] Media(string name) => File.ReadAllBytes(TestSupport.PathOf("tests/RadioEmblema.Tests/Media/" + name));

    [Fact]
    public void Mp4_MillonesDeMuestrasVacias_NoOcupanElProcesador()
    {
        FragmentedMp4Reader reader = FragmentedMp4Reader.Open(Media("fmp4_init.mp4"));
        byte[] evil = EmptySamplesSegment(TrackIdOf(reader), truns: 100_000);
        var clock = Stopwatch.StartNew();
        Assert.Equal(0, reader.MeasureOutput(evil));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"Tardó {clock.Elapsed.TotalSeconds:0.0} s.");
    }

    [Fact]
    public void Mp4_DatosRepetidos_NoMultiplicanLaMemoria()
    {
        FragmentedMp4Reader reader = FragmentedMp4Reader.Open(Media("fmp4_init.mp4"));
        const int size = 1000;
        const int samples = 1000;
        byte[][] truns = Enumerable.Range(0, 250).Select(_ => Box("trun", Words(1, samples, 0))).ToArray();
        byte[] traf = Box("traf", new[] { Box("tfhd", Words(0x10, TrackIdOf(reader), size)) }.Concat(truns).ToArray());
        byte[] segment = Box("moof", traf).Concat(Box("mdat", new byte[size * samples])).ToArray();

        int measured = reader.MeasureOutput(segment);
        Assert.InRange(measured, 1, segment.Length + (7 * FragmentedMp4Reader.MaxSamplesPerSegment));
        Assert.Equal(measured, reader.Extract(segment, new byte[measured]));
    }

    [Fact]
    public void Mp4_DesplazamientoAlLimite_NoLanza()
    {
        FragmentedMp4Reader reader = FragmentedMp4Reader.Open(Media("fmp4_init.mp4"));
        byte[] tfhd = Box("tfhd", Words(0x11, TrackIdOf(reader), 0x7FFF_FFFF, 0xFFFF_FFFF, 100));
        byte[] segment = Box("moof", Box("traf", tfhd, Box("trun", Words(1, 10, 0)))).Concat(Box("mdat", new byte[64])).ToArray();
        Assert.Equal(0, reader.MeasureOutput(segment));
    }

    [Fact]
    public async Task Hls_SegmentoHostil_SeDetieneAlInstante()
    {
        byte[] init = Media("fmp4_init.mp4");
        byte[] evil = EmptySamplesSegment(TrackIdOf(FragmentedMp4Reader.Open(init)), truns: 100_000);
        using HttpClient http = Client(uri => uri.AbsolutePath switch
        {
            "/l.m3u8" => Text("#EXTM3U\n#EXT-X-TARGETDURATION:6\n#EXT-X-MAP:URI=\"i.mp4\"\n#EXTINF:6,\ns.m4s\n"),
            "/i.mp4" => Bytes(init, "video/mp4"),
            _ => Bytes(evil, "video/mp4"),
        });
        await using var source = new InternetRadioSource(http);
        await source.StartAsync(TuneRequest.ForStation(StationAt("https://x.test/l.m3u8", StreamCodec.Hls)), CancellationToken.None);
        await Task.Delay(500);
        var clock = Stopwatch.StartNew();
        await source.StopAsync(CancellationToken.None);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"Tardó {clock.Elapsed.TotalSeconds:0.0} s.");
    }

    [Fact]
    public async Task Hls_RotacionDeClaves_LaCacheNoCrece()
    {
        byte[] key = new byte[16];
        int keysServed = 0;
        var playlist = new StringBuilder("#EXTM3U\n#EXT-X-TARGETDURATION:1\n");
        for (int i = 0; i < 60; i++)
        {
            playlist.Append($"#EXT-X-KEY:METHOD=AES-128,URI=\"/k{i}\"\n#EXTINF:0,\n/s{i}\n");
        }

        playlist.Append("#EXT-X-ENDLIST\n");
        string text = playlist.ToString();
        using HttpClient http = Client(uri =>
        {
            string path = uri.AbsolutePath;
            if (path == "/l.m3u8")
            {
                return Text(text);
            }

            if (path[1] == 'k')
            {
                Interlocked.Increment(ref keysServed);
                return Bytes(key, "application/octet-stream");
            }

            int n = int.Parse(path[2..], System.Globalization.CultureInfo.InvariantCulture);
            using Aes aes = Aes.Create();
            aes.Key = key;
            return Bytes(aes.EncryptCbc(Array.Empty<byte>(), HlsPlaylist.IvFromSequence(n)), "audio/aac");
        });

        // Se descargan los 60 segmentos uno a uno, como hace el trabajador, sin esperar a que suenen.
        await using var source = new InternetRadioSource(http);
        var cache = (IDictionary)typeof(InternetRadioSource).GetField("_keyCache", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(source)!;
        MethodInfo download = typeof(InternetRadioSource).GetMethod("DownloadSegmentAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        foreach (HlsSegment segment in HlsPlaylist.Parse(text, new Uri("https://x.test/l.m3u8")).Segments)
        {
            await (Task<byte[]>)download.Invoke(source, new object[] { segment, CancellationToken.None })!;
            Assert.InRange(cache.Count, 1, 16);
        }

        Assert.Equal(60, keysServed);
    }

    [Theory]
    [InlineData("4000000", 30)]
    [InlineData("Infinity", 30)]
    [InlineData("NaN", 0)]
    [InlineData("-5", 0)]
    [InlineData("6.006", 6.006)]
    public void Hls_DuracionDeclarada_QuedaLimitada(string declared, double expected)
    {
        HlsPlaylist playlist = HlsPlaylist.Parse($"#EXTM3U\n#EXTINF:{declared},\ns.ts\n", new Uri("https://x.test/l.m3u8"));
        Assert.Equal(expected, Assert.Single(playlist.Segments).Duration, 3);
    }

    [Theory]
    [InlineData("/lista.m3u", "#EXTM3U\nhttp://insegura.test/a.mp3\n")]
    [InlineData("/l.m3u8", "#EXTM3U\n#EXT-X-TARGETDURATION:6\n#EXTINF:6,\nhttp://insegura.test/a.aac\n")]
    [InlineData("/l.m3u8", "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=64000\nhttp://insegura.test/b.m3u8\n")]
    [InlineData("/l.m3u8", "#EXTM3U\n#EXT-X-TARGETDURATION:6\n#EXT-X-MAP:URI=\"http://insegura.test/i.mp4\"\n#EXTINF:6,\n/s\n")]
    [InlineData("/l.m3u8", "#EXTM3U\n#EXT-X-TARGETDURATION:6\n#EXT-X-KEY:METHOD=AES-128,URI=\"http://insegura.test/k\"\n#EXTINF:6,\n/s\n")]
    public async Task ListaHttps_NuncaPasaATextoPlano(string path, string body)
    {
        var requested = new List<Uri>();
        using HttpClient http = Client(uri =>
        {
            lock (requested)
            {
                requested.Add(uri);
            }

            return Text(body, path.EndsWith("m3u", StringComparison.Ordinal) ? "audio/x-mpegurl" : "application/vnd.apple.mpegurl");
        });
        await using var source = new InternetRadioSource(http);
        await source.StartAsync(TuneRequest.ForStation(StationAt("https://segura.test" + path)), CancellationToken.None);
        await Task.Delay(400);
        await source.StopAsync(CancellationToken.None);
        lock (requested)
        {
            Assert.NotEmpty(requested);
            Assert.All(requested, uri => Assert.Equal("https", uri.Scheme));
        }
    }

    [Fact]
    public async Task ListaHttps_SaltaLaDireccionInseguraYUsaLaSiguiente()
    {
        byte[] mp3 = Media("mp3_44k_estereo.mp3");
        int good = 0;
        using HttpClient http = Client(uri =>
        {
            if (uri.AbsolutePath == "/lista.m3u")
            {
                return Text("#EXTM3U\nhttp://insegura.test/a.mp3\nhttps://segura.test/b.mp3\n", "audio/x-mpegurl");
            }

            Assert.Equal("https", uri.Scheme);
            Interlocked.Increment(ref good);
            return Bytes(mp3, "audio/mpeg");
        });
        await using var source = new InternetRadioSource(http);
        await source.StartAsync(TuneRequest.ForStation(StationAt("https://segura.test/lista.m3u")), CancellationToken.None);
        await Task.Delay(400);
        Assert.True(Volatile.Read(ref good) > 0);
    }

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("172.32.0.1", true)]
    [InlineData("100.128.0.1", true)]
    [InlineData("2a00:1450:4003:80c::200e", true)]
    [InlineData("64:ff9b::808:808", true)]
    [InlineData("::ffff:8.8.8.8", true)]
    [InlineData("0.0.0.0", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("172.31.255.255", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("239.1.1.1", false)]
    [InlineData("::1", false)]
    [InlineData("::", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("::ffff:192.168.1.1", false)]
    [InlineData("64:ff9b::c0a8:101", false)]
    [InlineData("2002:c0a8:101::1", false)]
    public void DireccionPublica_SeDistingueDeLaRedLocal(string address, bool expected) =>
        Assert.Equal(expected, PublicNetworkConnector.IsPublic(IPAddress.Parse(address)));

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    [InlineData("[::1]")]
    public async Task ClienteDeLaApp_NoConectaConLaRedLocal(string host)
    {
        using var listener = new TcpListener(Socket.OSSupportsIPv6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
        if (Socket.OSSupportsIPv6)
        {
            listener.Server.DualMode = true;
        }

        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using HttpClient http = RadioHttpClientFactory.Create();
        HttpRequestException error = await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync($"http://{host}:{port}/reboot.cgi"));
        Assert.Contains("red local", error.ToString(), StringComparison.Ordinal);
        Assert.False(listener.Pending(), "No debe llegar ninguna conexión.");
    }

    [Fact]
    public void ClienteDeLaApp_NoGuardaCookies()
    {
        using HttpClient http = RadioHttpClientFactory.Create();
        var handler = (SocketsHttpHandler)typeof(HttpMessageInvoker).GetField("_handler", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(http)!;
        Assert.False(handler.UseCookies);
    }

    [Fact]
    public void DireccionesDeRadioBrowser_QuedanMarcadas_TambienEnLaCache()
    {
        var repo = new SpainStationsRepo();
        repo.LoadEmbedded(File.ReadAllBytes(TestSupport.PathOf("assets/data/spain_stations.json")));
        Assert.DoesNotContain(repo.All.ToArray(), s => s.Streams.Any(e => e.IsCommunity));
        Station without = repo.All.ToArray().First(s => !s.HasInternetStream);
        Station with = repo.All.ToArray().First(s => s.HasInternetStream);
        repo.Merge(StationSyncService.Convert(new[] { Remote(1, without.Name), Remote(2, with.Name), Remote(3, "Emisora nueva de prueba") }), CatalogOrigin.Remoto);

        byte[] cache = StationCatalogWriter.SerializeCompressed(repo.All.ToArray(), "2099.01.01");
        var restored = new SpainStationsRepo();
        restored.LoadWithFallback(cache, default);
        foreach (SpainStationsRepo r in new[] { repo, restored })
        {
            Assert.True(r.TryGetById(without.Id, out Station? adopted));
            Assert.True(adopted!.HasOnlyCommunityStreams);
            Assert.True(r.TryGetById(with.Id, out Station? reserve));
            Assert.False(reserve!.HasOnlyCommunityStreams);
            Assert.False(reserve.Streams[0].IsCommunity);
            Assert.True(reserve.Streams[^1].IsCommunity);
            Assert.True(r.TryGetById("rb-00000000-0000-0000-0000-000000000003", out Station? added));
            Assert.True(added!.HasOnlyCommunityStreams);
        }
    }

    [Theory]
    [InlineData(0x00)]
    [InlineData(0x02)]
    public void TransportStream_PunteroFueraDelPaquete_SeIgnora(byte tableId)
    {
        var demuxer = new MpegTsDemuxer();
        CompressedFrameSplitter? splitter = null;
        byte[] packets = new byte[MpegTsDemuxer.PacketSize * 2];
        // PAT válida que anuncia la PMT en el PID 0x100 y un segundo paquete con el puntero fuera de rango.
        byte[] pat = { 0x47, 0x40, 0x00, 0x10, 0x00, 0x00, 0xB0, 0x0D, 0x00, 0x01, 0xC1, 0x00, 0x00, 0x00, 0x01, 0xE1, 0x00, 0, 0, 0, 0 };
        pat.CopyTo(packets, 0);
        Span<byte> bad = packets.AsSpan(MpegTsDemuxer.PacketSize);
        bad.Fill(0xFF);
        bad[0] = 0x47;
        bad[1] = tableId == 0 ? (byte)0x40 : (byte)0x41;
        bad[2] = 0x00;
        bad[3] = 0x10;
        demuxer.Process(packets, ref splitter, static codec => new CompressedFrameSplitter(codec));
        Assert.Null(splitter);
    }

    [Fact]
    public async Task DecodificadorAtascado_NoDejaDosTrabajadoresALaVez()
    {
        byte[] mp3 = Media("mp3_44k_estereo.mp3");
        using var release = new ManualResetEventSlim();
        int inside = 0;
        int maxInside = 0;
        using HttpClient http = Client(_ => Bytes(mp3, "audio/mpeg"));
        var source = new InternetRadioSource(http, (_, _, _, _, _, _) => new BlockingDecoder(() =>
        {
            int now = Interlocked.Increment(ref inside);
            maxInside = Math.Max(maxInside, now);
            release.Wait(TimeSpan.FromSeconds(30));
            Interlocked.Decrement(ref inside);
        }));
        TuneRequest request = TuneRequest.ForStation(StationAt("https://x.test/a.mp3", StreamCodec.Mp3));
        await source.StartAsync(request, CancellationToken.None);
        await Task.Delay(300);
        await source.StartAsync(request, CancellationToken.None); // Espera 5 s al atascado y sigue.
        await Task.Delay(500);
        Assert.Equal(1, Volatile.Read(ref maxInside));
        release.Set();
        await source.DisposeAsync();
    }

    [Fact]
    public void Registro_SeExportaElFinalYSinCredenciales()
    {
        string directory = TestSupport.NewTempDir();
        Assert.True(AppLog.Initialize(directory));
        try
        {
            AppLog.Info("Fallo en https://usuario:clave@servidor.test/a");
            string text = AppLog.ReadTail(AppLog.MaxExportChars);
            Assert.Contains("servidor.test", text, StringComparison.Ordinal);
            Assert.DoesNotContain("clave", text, StringComparison.Ordinal);
            Assert.Equal(20, AppLog.ReadTail(20).Length);
        }
        finally
        {
            AppLog.Shutdown();
            Directory.Delete(directory, recursive: true);
        }
    }

    private static RadioBrowserStation Remote(int n, string name) => new()
    {
        StationUuid = "00000000-0000-0000-0000-00000000000" + n,
        Name = name,
        UrlResolved = "https://comunidad.example/" + n,
        CountryCode = "ES",
        LastCheckOk = 1,
    };

    private static byte[] EmptySamplesSegment(uint trackId, int truns)
    {
        byte[] trun = Box("trun", Words(0, uint.MaxValue));
        byte[] traf = Box("traf", new[] { Box("tfhd", Words(0, trackId)) }.Concat(Enumerable.Repeat(trun, truns)).ToArray());
        return Box("moof", traf).Concat(Box("mdat", new byte[16])).ToArray();
    }

    private static uint TrackIdOf(FragmentedMp4Reader reader) =>
        (uint)typeof(FragmentedMp4Reader).GetField("_trackId", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(reader)!;

    private static byte[] Box(string type, params byte[][] children)
    {
        byte[] box = new byte[8 + children.Sum(c => c.Length)];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(box, 4);
        int at = 8;
        foreach (byte[] child in children)
        {
            child.CopyTo(box, at);
            at += child.Length;
        }

        return box;
    }

    private static byte[] Words(params uint[] values)
    {
        byte[] bytes = new byte[values.Length * 4];
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(i * 4), values[i]);
        }

        return bytes;
    }

    private static Station StationAt(string url, StreamCodec codec = StreamCodec.Desconocido) => new(
        "prueba", "Prueba", CoverageScope.Local, CommunitySet.Empty, ProvinceSet.Empty, StationGenre.Ninguno,
        ImmutableArray.Create(new StreamEndpoint(new Uri(url), codec, 0)), ImmutableArray<TerrestrialFrequency>.Empty, null, null);

    private static HttpClient Client(Func<Uri, HttpResponseMessage> respond) => new(new FakeServer(respond)) { Timeout = Timeout.InfiniteTimeSpan };

    private static HttpResponseMessage Text(string body, string type = "application/vnd.apple.mpegurl") => Bytes(Encoding.UTF8.GetBytes(body), type);

    private static HttpResponseMessage Bytes(byte[] body, string type)
    {
        var content = new ByteArrayContent(body);
        content.Headers.TryAddWithoutValidation("Content-Type", type);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private sealed class FakeServer(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpResponseMessage response = respond(request.RequestUri!);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }

    private sealed class BlockingDecoder(Action onSubmit) : IAudioDecoder
    {
        public PcmFormat OutputFormat => new(44_100, 2);

        public bool SubmitFrame(ReadOnlySpan<byte> accessUnit, long presentationTimeUs)
        {
            onSubmit();
            return true;
        }

        public int DrainPcm(Span<float> destination) => 0;

        public void Flush()
        {
        }

        public void Dispose()
        {
        }
    }
}
