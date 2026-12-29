using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using RadioEmblema.Audio.Engine;
using RadioEmblema.Audio.Streaming;
using RadioEmblema.Core.Events;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using Xunit;

namespace RadioEmblema.Tests;

/// <summary>
/// Cadena completa de la radio por Internet con decodificadores reales: un servidor HTTP local emite los archivos de
/// prueba como una emisora en directo y se comprueba el audio que sale del <see cref="AudioEngine"/>.
/// </summary>
[Trait("Categoria", "Estres")]
public sealed class StreamingIntegracionTests : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _serverCts = new();
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly int _port;
    private int _connections;
    private int _dropAfterBytes;

    public StreamingIntegracionTests()
    {
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            _port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
        }

        _listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
        _listener.Start();
        _ = Task.Run(ServeAsync);
    }

    public void Dispose()
    {
        _serverCts.Cancel();
        _listener.Close();
        _http.Dispose();
    }

    [Theory]
    [InlineData("directo.mp3", 44_100)]
    [InlineData("directo.aac", 44_100)]
    [InlineData("hls_vod.m3u8", 48_000)]
    [InlineData("fmp4_vod.m3u8", 48_000)]
    public async Task Emisora_SuenaConElTonoEsperado(string path, int rate)
    {
        await using var rig = new Rig(_http);
        await rig.Source.StartAsync(TuneRequest.ForStation(Station(path)), CancellationToken.None);
        Assert.True(await rig.WaitForAsync(PlaybackState.Reproduciendo, 15), "La emisora debe llegar a sonar.");
        Assert.Equal(rate, rig.Source.SampleRate);

        float[] audio = rig.Capture(seconds: 1.5);
        Assert.InRange(Tone(audio, 0, 440), 0.03f, 0.05f); // 1/16 × ganancia del motor (0,8² = 0,64).
        Assert.InRange(Tone(audio, 1, 880), 0.03f, 0.05f);
        Assert.True(Tone(audio, 0, 880) < 0.006f);
    }

    [Fact]
    public async Task Pausa_CortaLaConexionYReanudarVuelveAlDirecto()
    {
        await using var rig = new Rig(_http);
        await rig.Source.StartAsync(TuneRequest.ForStation(Station("directo.mp3")), CancellationToken.None);
        Assert.True(await rig.WaitForAsync(PlaybackState.Reproduciendo, 15));
        int before = Volatile.Read(ref _connections);

        rig.Source.Pause();
        Assert.Equal(PlaybackState.Pausado, rig.Source.State);
        await Task.Delay(600);
        Assert.Equal(PlaybackState.Pausado, rig.Source.State); // El trabajador cancelado no pisa el estado.
        Assert.True(Rms(rig.Capture(0.3)) < 1e-4f, "En pausa no debe salir audio.");

        rig.Source.Resume();
        Assert.True(await rig.WaitForAsync(PlaybackState.Reproduciendo, 15));
        Assert.True(Volatile.Read(ref _connections) > before, "Reanudar debe abrir una conexión nueva.");
        Assert.InRange(Tone(rig.Capture(1.0), 0, 440), 0.03f, 0.05f);
    }

    [Fact]
    public async Task PausaMientrasConecta_NoEmpiezaASonar()
    {
        await using var rig = new Rig(_http);
        await rig.Source.StartAsync(TuneRequest.ForStation(Station("directo.mp3")), CancellationToken.None);
        rig.Source.Pause(); // Aún está conectando o almacenando.
        await Task.Delay(3500);
        Assert.Equal(PlaybackState.Pausado, rig.Source.State);
        Assert.True(Rms(rig.Capture(0.3)) < 1e-4f);
    }

    [Fact]
    public async Task CambiosRapidosDeEmisora_TerminanSonandoLaUltima()
    {
        await using var rig = new Rig(_http);
        string[] paths = { "directo.mp3", "directo.aac", "hls_vod.m3u8" };
        CancellationTokenSource? previous = null;
        Task? last = null;
        var gate = new SemaphoreSlim(1, 1);
        for (int i = 0; i < 24; i++)
        {
            previous?.Cancel();
            var cts = new CancellationTokenSource();
            previous = cts;
            Station station = Station(paths[i % paths.Length]);
            last = Task.Run(async () =>
            {
                // Igual que el presentador: las órdenes se serializan y la nueva cancela a la anterior.
                try
                {
                    await gate.WaitAsync(cts.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                try
                {
                    await rig.Source.StartAsync(TuneRequest.ForStation(station), cts.Token);
                }
                catch (OperationCanceledException)
                {
                }
                finally
                {
                    gate.Release();
                }
            });
            await Task.Delay(i % 5 == 0 ? 120 : 15);
        }

        await last!;
        Assert.True(await rig.WaitForAsync(PlaybackState.Reproduciendo, 20), "Tras la ráfaga debe sonar la última emisora.");
        Assert.Equal(48_000, rig.Source.SampleRate); // La última de la ráfaga (i = 23) es la HLS a 48 kHz.
        float[] audio = rig.Capture(2.0); // Con el equipo cargado, el primer segundo tras la ráfaga puede traer un hueco.
        Assert.InRange(Tone(audio, 0, 440), 0.03f, 0.05f);
        Assert.True(Tone(audio, 0, 880) < 0.006f, "No debe mezclarse audio de otra emisora ni llegar tramas corruptas.");
        Assert.Empty(rig.Errors);
    }

    [Fact]
    public async Task CorteDelServidor_ReconectaSolo()
    {
        Volatile.Write(ref _dropAfterBytes, 120_000); // ≈ 7,5 s de MP3 a 128 kbps y el servidor corta.
        await using var rig = new Rig(_http);
        await rig.Source.StartAsync(TuneRequest.ForStation(Station("directo.mp3")), CancellationToken.None);
        Assert.True(await rig.WaitForAsync(PlaybackState.Reproduciendo, 15));
        int first = Volatile.Read(ref _connections);
        DateTime limit = DateTime.UtcNow.AddSeconds(30);
        while (Volatile.Read(ref _connections) < first + 2 && DateTime.UtcNow < limit)
        {
            rig.Capture(0.2);
        }

        Assert.True(Volatile.Read(ref _connections) >= first + 2, "Debe reconectar tras cada corte.");
        Volatile.Write(ref _dropAfterBytes, 0);
        Assert.True(await rig.WaitForAsync(PlaybackState.Reproduciendo, 20));
        Assert.InRange(Tone(rig.Capture(1.0), 0, 440), 0.03f, 0.05f);
    }

    [Fact]
    public async Task ServidorQueNoEnviaAudio_SeReiniciaSinQuedarseColgado()
    {
        await using var rig = new Rig(_http);
        await rig.Source.StartAsync(TuneRequest.ForStation(Station("basura.mp3")), CancellationToken.None);
        DateTime limit = DateTime.UtcNow.AddSeconds(20);
        while (Volatile.Read(ref _connections) < 2 && DateTime.UtcNow < limit)
        {
            await Task.Delay(100);
        }

        Assert.True(Volatile.Read(ref _connections) >= 2, "Un flujo que no produce audio debe tratarse como un corte.");
        Assert.NotEqual(PlaybackState.Reproduciendo, rig.Source.State);
    }

    [Fact]
    public async Task HlsEnDirecto_ElServidorReiniciaLaSecuencia_SigueSonando()
    {
        // Al reiniciarse, el codificador de la emisora vuelve a numerar los segmentos desde cero.
        await using var rig = new Rig(_http);
        await rig.Source.StartAsync(TuneRequest.ForStation(Station("vivo_reinicio.m3u8")), CancellationToken.None);
        Assert.True(await rig.WaitForAsync(PlaybackState.Reproduciendo, 15));
        await Task.Delay(TimeSpan.FromSeconds(26)); // El reinicio es a los 8 s; quedan como mucho unos 12 s en el búfer.
        Assert.True(await rig.WaitForAsync(PlaybackState.Reproduciendo, 10), "Debe seguir tras el reinicio.");
        Assert.InRange(Tone(rig.Capture(2.0), 0, 440), 0.03f, 0.05f);
    }

    [Fact]
    public async Task HlsEnDirecto_LaListaSeCongela_PasaALaDireccionDeReserva()
    {
        await using var rig = new Rig(_http);
        await rig.Source.StartAsync(TuneRequest.ForStation(Station("vivo_congelado.m3u8", "directo.mp3")), CancellationToken.None);
        Assert.True(await rig.WaitForAsync(PlaybackState.Reproduciendo, 15));
        await Task.Delay(TimeSpan.FromSeconds(36));
        Assert.True(await rig.WaitForAsync(PlaybackState.Reproduciendo, 15), "Una lista que ya no avanza debe tratarse como un corte.");
        Assert.InRange(Tone(rig.Capture(2.0), 0, 440), 0.03f, 0.05f);
    }

    [Theory]
    [InlineData("directo.mp3")]
    [InlineData("directo.aac")]
    public async Task DecodificadorDelSistemaMudo_CambiaAlDeCSharpYSuena(string path)
    {
        // Simula un MediaCodec o Media Foundation que acepta las tramas y nunca devuelve audio (Onda Madrid en la 1.1.2).
        int silentDecoders = 0;
        await using var rig = new Rig(_http, (codec, rate, channels, _, _, _) =>
        {
            Interlocked.Increment(ref silentDecoders);
            return new SilentDecoder(rate, channels);
        });
        await rig.Source.StartAsync(TuneRequest.ForStation(Station(path)), CancellationToken.None);
        Assert.True(await rig.WaitForAsync(PlaybackState.Reproduciendo, 40), "Debe sonar con el decodificador en C#.");
        Assert.InRange(Tone(rig.Capture(1.0), 0, 440), 0.03f, 0.05f);
        Assert.Equal(1, Volatile.Read(ref silentDecoders));
        lock (rig.Errors)
        {
            Assert.Empty(rig.Errors); // El cambio de decodificador no debe mostrarse como un fallo de conexión.
        }
    }

    [Theory]
    [InlineData("no_existe.mp3")] // 404 inmediato.
    [InlineData("mudo.mp3")] // Acepta la conexión y no envía nada.
    [InlineData("basura.mp3")] // Envía datos que no son audio.
    public async Task PrimeraDireccionInservible_PasaALaDeReservaYLaRecuerda(string broken)
    {
        await using var rig = new Rig(_http);
        Station station = Station(broken, "directo.mp3");
        await rig.Source.StartAsync(TuneRequest.ForStation(station), CancellationToken.None);
        Assert.True(await rig.WaitForAsync(PlaybackState.Reproduciendo, 25), "Debe sonar por la dirección de reserva.");
        Assert.InRange(Tone(rig.Capture(1.0), 0, 440), 0.03f, 0.05f);

        // Al volver a sintonizarla se empieza por la dirección que funcionó: suena sin esperar otra vez al plazo.
        await rig.Source.StopAsync(CancellationToken.None);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await rig.Source.StartAsync(TuneRequest.ForStation(station), CancellationToken.None);
        Assert.True(await rig.WaitForAsync(PlaybackState.Reproduciendo, 10));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(8), $"Tardó {clock.Elapsed.TotalSeconds:0.0} s en volver a sonar.");
    }

    private Station Station(params string[] paths)
    {
        var endpoints = ImmutableArray.CreateBuilder<StreamEndpoint>();
        foreach (string p in paths)
        {
            endpoints.Add(new StreamEndpoint(new Uri($"http://127.0.0.1:{_port}/{p}"), p.EndsWith(".m3u8", StringComparison.Ordinal) ? StreamCodec.Hls : StreamCodec.Desconocido, 128));
        }

        return new Station(
            "prueba-" + string.Join('-', paths).Replace('.', '-').Replace('_', '-'),
            "Prueba " + paths[0],
            CoverageScope.Nacional,
            CommunitySet.All,
            ProvinceSet.All,
            StationGenre.Generalista,
            endpoints.ToImmutable(),
            default,
            null,
            null);
    }

    private async Task ServeAsync()
    {
        while (!_serverCts.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception)
            {
                return;
            }

            _ = Task.Run(() => HandleAsync(context));
        }
    }

    private readonly System.Diagnostics.Stopwatch _live = new();

    /// <summary>Lista HLS en directo de tres segmentos de 4 s, que a los 8 s se renumera o deja de avanzar.</summary>
    private async Task ServeLivePlaylistAsync(HttpListenerContext context, string name)
    {
        _live.Start();
        int step = (int)(_live.Elapsed.TotalSeconds / 4);
        int first = name == "vivo_congelado.m3u8" ? 5_000 + Math.Min(step, 2) : step < 2 ? 5_000 + step : step - 2;
        var text = new System.Text.StringBuilder($"#EXTM3U\n#EXT-X-TARGETDURATION:4\n#EXT-X-MEDIA-SEQUENCE:{first}\n");
        for (int i = first; i < first + 3; i++)
        {
            text.Append($"#EXTINF:4,\nhls_seg{i % 2}.ts?n={i}\n");
        }

        context.Response.ContentType = "application/vnd.apple.mpegurl";
        await context.Response.OutputStream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(text.ToString()));
        context.Response.Close();
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        try
        {
            string name = context.Request.Url!.AbsolutePath.TrimStart('/');
            string media = TestSupport.PathOf("tests/RadioEmblema.Tests/Media/");
            if (name is "directo.mp3" or "directo.aac")
            {
                Interlocked.Increment(ref _connections);
                bool mp3 = name.EndsWith(".mp3", StringComparison.Ordinal);
                byte[] loop = File.ReadAllBytes(media + (mp3 ? "mp3_44k_estereo.mp3" : "aac_44k_estereo.aac"));
                context.Response.ContentType = mp3 ? "audio/mpeg" : "audio/aacp";
                context.Response.SendChunked = true;
                int bytesPerSecond = loop.Length / 3;
                long sent = 0;
                int drop = Volatile.Read(ref _dropAfterBytes);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (!_serverCts.IsCancellationRequested)
                {
                    // Como Icecast: ráfaga inicial de unos 4 s y después a tiempo real.
                    for (int offset = 0; offset < loop.Length; offset += 4096)
                    {
                        int n = Math.Min(4096, loop.Length - offset);
                        await context.Response.OutputStream.WriteAsync(loop.AsMemory(offset, n));
                        sent += n;
                        if (drop > 0 && sent >= drop)
                        {
                            context.Response.Abort();
                            return;
                        }

                        double ahead = (sent / (double)bytesPerSecond) - clock.Elapsed.TotalSeconds;
                        if (ahead > 4)
                        {
                            await Task.Delay(TimeSpan.FromSeconds(ahead - 4));
                        }
                    }
                }

                return;
            }

            if (name == "mudo.mp3")
            {
                context.Response.ContentType = "audio/mpeg";
                context.Response.SendChunked = true;
                await context.Response.OutputStream.FlushAsync();
                await Task.Delay(TimeSpan.FromSeconds(60), _serverCts.Token);
                return;
            }

            if (name == "basura.mp3")
            {
                Interlocked.Increment(ref _connections);
                context.Response.ContentType = "audio/mpeg";
                context.Response.SendChunked = true;
                byte[] zeros = new byte[16 * 1024];
                while (!_serverCts.IsCancellationRequested)
                {
                    await context.Response.OutputStream.WriteAsync(zeros);
                    await Task.Delay(10);
                }

                return;
            }

            if (name.StartsWith("vivo_", StringComparison.Ordinal))
            {
                await ServeLivePlaylistAsync(context, name);
                return;
            }

            string file = media + name;
            if (!File.Exists(file) || name.Contains("..", StringComparison.Ordinal))
            {
                context.Response.StatusCode = 404;
                context.Response.Close();
                return;
            }

            if (name.EndsWith(".m3u8", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _connections);
                context.Response.ContentType = "application/vnd.apple.mpegurl";
            }
            else
            {
                context.Response.ContentType = "video/mp2t";
            }

            await context.Response.OutputStream.WriteAsync(File.ReadAllBytes(file));
            context.Response.Close();
        }
        catch (Exception)
        {
            try
            {
                context.Response.Abort();
            }
            catch (Exception)
            {
                // Conexión ya cerrada por el cliente.
            }
        }
    }

    /// <summary>
    /// Amplitud de un tono en un canal: el máximo sobre ventanas de 0,25 s y sobre ±0,2 % de frecuencia, porque el
    /// motor corrige la deriva del búfer variando el ritmo de reproducción hasta ese margen.
    /// </summary>
    private static float Tone(float[] stereo, int channel, double hz)
    {
        const int window = 12_000;
        int frames = stereo.Length / 2;
        float best = 0f;
        for (int start = 0; start + window <= frames; start += window)
        {
            for (int step = -2; step <= 2; step++)
            {
                double f = hz * (1 + (step * 0.001));
                double re = 0;
                double im = 0;
                for (int i = 0; i < window; i++)
                {
                    double phase = 2 * Math.PI * f * i / 48_000;
                    float s = stereo[((start + i) * 2) + channel];
                    re += s * Math.Cos(phase);
                    im += s * Math.Sin(phase);
                }

                best = MathF.Max(best, (float)(2 * Math.Sqrt((re * re) + (im * im)) / window));
            }
        }

        return best;
    }

    private static float Rms(float[] samples)
    {
        double sum = 0;
        foreach (float s in samples)
        {
            sum += s * s;
        }

        return (float)Math.Sqrt(sum / Math.Max(1, samples.Length));
    }

    /// <summary>Decodificador que acepta todas las tramas y no produce ninguna muestra.</summary>
    private sealed class SilentDecoder(int sampleRate, int channels) : IAudioDecoder
    {
        public PcmFormat OutputFormat { get; } = new(sampleRate, channels);

        public bool SubmitFrame(ReadOnlySpan<byte> accessUnit, long presentationTimeUs) => true;

        public int DrainPcm(Span<float> destination) => 0;

        public void Flush()
        {
        }

        public void Dispose()
        {
        }
    }

    /// <summary>Fuente + motor + «tarjeta de sonido» simulada que consume a tiempo real (48 kHz estéreo).</summary>
    private sealed class Rig : IAsyncDisposable
    {
        private readonly AudioEngine _engine = new();
        private readonly EventSubscription _errors;
        private readonly Thread _pump;
        private readonly object _gate = new();
        private readonly List<float> _captured = new();
        private volatile bool _running = true;
        private bool _capturing;

        public Rig(HttpClient http, AudioDecoderFactory? decoders = null)
        {
            Source = new InternetRadioSource(http, decoders);
            _engine.SetSource(Source);
            _errors = EventBus.Subscribe<ErrorRaisedEvent>((in ErrorRaisedEvent e) =>
            {
                lock (Errors)
                {
                    Errors.Add(e.Message);
                }
            });
            _pump = new Thread(Pump) { IsBackground = true };
            _pump.Start();
        }

        public InternetRadioSource Source { get; }

        public List<string> Errors { get; } = new();

        public async Task<bool> WaitForAsync(PlaybackState state, int seconds)
        {
            DateTime limit = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < limit)
            {
                if (Source.State == state)
                {
                    return true;
                }

                await Task.Delay(20);
            }

            return false;
        }

        public float[] Capture(double seconds)
        {
            lock (_gate)
            {
                _captured.Clear();
                _capturing = true;
            }

            Thread.Sleep(TimeSpan.FromSeconds(seconds));
            lock (_gate)
            {
                _capturing = false;
                return _captured.ToArray();
            }
        }

        public async ValueTask DisposeAsync()
        {
            _running = false;
            _pump.Join();
            _errors.Dispose();
            _engine.Dispose();
            await Source.DisposeAsync();
            EventBus.DispatchPending();
        }

        private void Pump()
        {
            float[] block = new float[480 * 2];
            var clock = System.Diagnostics.Stopwatch.StartNew();
            long rendered = 0;
            while (_running)
            {
                long due = (long)(clock.Elapsed.TotalSeconds * 48_000);
                while (rendered < due)
                {
                    _engine.Render(block, 2, 48_000);
                    rendered += 480;
                    lock (_gate)
                    {
                        if (_capturing)
                        {
                            _captured.AddRange(block);
                        }
                    }
                }

                EventBus.DispatchPending();
                Thread.Sleep(5);
            }
        }
    }
}
