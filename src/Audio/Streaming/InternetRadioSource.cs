using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using RadioEmblema.Core.Events;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Audio.Streaming;

/// <summary>Fábrica de decodificadores (inyectable para pruebas; por defecto <see cref="PlatformAudioDecoders.Create"/>).</summary>
/// <param name="codec">Códec.</param>
/// <param name="sampleRate">Frecuencia declarada.</param>
/// <param name="channels">Canales declarados.</param>
/// <param name="csd0">Configuración 0 (Ogg).</param>
/// <param name="csd1">Configuración 1 (Vorbis).</param>
/// <param name="preSkip">Pre-skip de Opus.</param>
/// <returns>Decodificador listo.</returns>
public delegate IAudioDecoder AudioDecoderFactory(StreamCodec codec, int sampleRate, int channels, ReadOnlySpan<byte> csd0, ReadOnlySpan<byte> csd1, int preSkip);

/// <summary>
/// Fuente de radio por Internet: HTTP/HTTPS progresivo (MP3, AAC ADTS, Ogg Vorbis/Opus, con metadatos ICY),
/// listas .m3u/.pls y HLS (MPEG-TS o audio empaquetado, con AES-128), con reconexión automática.
/// </summary>
/// <remarks>
/// <para><b>Hilos:</b> un único trabajador asíncrono descarga, separa tramas y decodifica; el PCM estéreo se
/// deposita en un <see cref="RingBuffer{T}"/> SPSC que el hilo de audio vacía con <see cref="ReadSamples"/>
/// (Zero-GC, sin bloqueos).</para>
/// <para><b>Robustez:</b> si un servidor falla se prueba el siguiente flujo de la emisora; si fallan todos se
/// reintenta con espera exponencial (<see cref="BackoffPolicy"/>) indefinidamente hasta <see cref="StopAsync"/>.
/// Una lectura sin datos durante <see cref="ReadTimeout"/> se trata como corte.</para>
/// <para><b>Memoria:</b> el búfer PCM (≈ 11 s) y los búferes de trabajo se reservan una vez por instancia o por
/// conexión; el análisis de listas HLS asigna (cada pocos segundos, fuera del hilo de audio).</para>
/// </remarks>
public sealed class InternetRadioSource : IBufferedRadioSource, IPausableRadioSource, IStreamProvenance
{
    /// <summary>Segundos de audio que se acumulan antes de empezar a sonar.</summary>
    public const double PrebufferSeconds = 2.0;

    /// <summary>Tiempo máximo sin recibir datos antes de considerar la conexión caída.</summary>
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Ancho de banda máximo al elegir variante HLS.</summary>
    public const long MaxHlsBandwidth = 256_000;

    /// <summary>
    /// Plazo para que una dirección entregue su primer audio. Si se agota, se pasa a la siguiente dirección de la
    /// emisora en lugar de seguir esperando (servidores que aceptan la conexión y no envían nada útil).
    /// </summary>
    public static readonly TimeSpan FirstAudioTimeout = TimeSpan.FromSeconds(12);

    /// <summary>Máximo de emisoras de las que se recuerda la última dirección que funcionó.</summary>
    private const int MaxRememberedEndpoints = 256;

    private const int RingCapacity = 1 << 20;
    private const int PcmScratch = 16_384;
    private const int MaxRedirectDepth = 3;

    /// <summary>Bytes comprimidos seguidos sin obtener audio a partir de los cuales se reinicia la conexión.</summary>
    private const int DecoderStallBytes = 384 * 1024;

    /// <summary>
    /// Tramas válidas seguidas (≈ 6 s de audio) que un decodificador del sistema puede aceptar sin devolver sonido antes
    /// de darlo por mudo. Su latencia real es de unas pocas tramas, así que el margen es amplio.
    /// </summary>
    private const int SystemDecoderStallFrames = 256;

    /// <summary>Claves AES de HLS recordadas como máximo (las emisiones con rotación de claves no deben crecer sin fin).</summary>
    private const int MaxCachedKeys = 16;

    private readonly HttpClient _http;
    private readonly AudioDecoderFactory _decoderFactory;
    private readonly RingBuffer<float> _ring = new(RingCapacity);
    private readonly float[] _pcm = new float[PcmScratch];
    private readonly float[] _stereo = new float[PcmScratch * 2];
    private readonly Dictionary<Uri, byte[]> _keyCache = new();
    private readonly object _lifecycle = new();

    private CancellationTokenSource? _cts;
    private Task? _worker;

    /// <summary>Trabajador cancelado que no terminó a tiempo: ninguno nuevo empieza mientras siga vivo.</summary>
    private Task? _stuckWorker;
    private int _state;
    private int _sampleRate = 48_000;
    private volatile bool _starved;
    private int _ringGuard;
    private bool _disposed;

    // Estado del trabajador (solo lo toca su hilo).
    private CompressedFrameSplitter? _splitter;
    private OggPacketReader? _ogg;
    private IAudioDecoder? _decoder;
    private StreamCodec _decoderCodec;
    private int _decoderRate;
    private int _decoderChannels;
    private long _ptsUs;
    private long _bytesSinceReport;
    private readonly Stopwatch _reportClock = new();
    private int _underruns;
    private long _bytesSincePcm;

    /// <summary>Tramas entregadas al decodificador desde la última muestra de audio que devolvió.</summary>
    private int _framesSincePcm;

    /// <summary>Códecs (bit = valor de <see cref="StreamCodec"/>) para los que ya solo se usa el decodificador en C#.</summary>
    private int _managedCodecs;

    /// <summary>El último corte fue un decodificador del sistema mudo: se repite la misma dirección con el de C#.</summary>
    private bool _retryWithManagedDecoder;
    private bool _playedSinceConnect;
    private volatile bool _attemptGotAudio;
    private readonly Dictionary<string, Uri> _lastGoodEndpoint = new(StringComparer.Ordinal);
    private string? _lastTitle;
    private volatile bool _communityEndpoint;

    /// <summary>Crea la fuente.</summary>
    /// <param name="http">Cliente HTTP compartido (ver <see cref="RadioHttpClientFactory"/>).</param>
    /// <param name="decoderFactory">Fábrica de decodificadores; por defecto la del sistema (MediaCodec en Android, Media Foundation en Windows).</param>
    public InternetRadioSource(HttpClient http, AudioDecoderFactory? decoderFactory = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _decoderFactory = decoderFactory ?? PlatformAudioDecoders.Create;
    }

    /// <inheritdoc />
    public SourceKind Kind => SourceKind.Internet;

    /// <inheritdoc />
    public PlaybackState State => (PlaybackState)Volatile.Read(ref _state);

    /// <inheritdoc />
    public int SampleRate => Volatile.Read(ref _sampleRate);

    /// <inheritdoc />
    public int Channels => 2;

    /// <inheritdoc />
    public float BufferFillRatio => _ring.FillRatio;

    /// <inheritdoc />
    public float TargetFillRatio => 0.35f;

    /// <summary>Emisora en reproducción.</summary>
    public Station? CurrentStation { get; private set; }

    /// <inheritdoc />
    public bool IsCommunityEndpoint => _communityEndpoint;

    /// <inheritdoc />
    public bool CanTune(in TuneRequest request) => request.Station is { HasInternetStream: true };

    /// <inheritdoc />
    public async Task StartAsync(TuneRequest request, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (request.Station is not { HasInternetStream: true } station)
        {
            throw new RadioEmblemaException(ErrorCode.FormatoNoSoportado, "Esta emisora no tiene emisión por Internet.");
        }

        await StopAsync(cancellationToken).ConfigureAwait(false);

        // Si la orden se sustituyó mientras se detenía la emisora anterior, no se abre una conexión que nadie espera.
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lifecycle)
        {
            CurrentStation = station;
            _underruns = 0;
            StartWorkerLocked(station, previous: null);
            EventBus.Post(new StationChangedEvent(station, SourceKind.Internet));
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Siempre espera (como mucho 5 s) a que termine el trabajador, aunque <paramref name="cancellationToken"/> se
    /// cancele: el separador de tramas, el decodificador y el búfer son de un único trabajador y dos a la vez los
    /// corromperían (ocurría al pulsar «Siguiente» varias veces seguidas).
    /// </remarks>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Task? worker;
        lock (_lifecycle)
        {
            _cts?.Cancel();
            worker = _worker;
            _worker = null;
        }

        bool finished = await WaitForWorkerAsync(worker).ConfigureAwait(false);
        lock (_lifecycle)
        {
            if (!finished)
            {
                _stuckWorker = _stuckWorker is { IsCompleted: false } older ? Task.WhenAll(older, worker!) : worker;
            }

            if (_worker is null)
            {
                _cts?.Dispose();
                _cts = null;
            }
        }

        SetState(PlaybackState.Detenido);
    }

    /// <summary>
    /// Pausa: corta la conexión y deja de entregar audio. Una radio en directo no se puede retener: mantener la
    /// conexión abierta en pausa solo gastaba datos y batería (el trabajador despertaba 50 veces por segundo).
    /// </summary>
    /// <remarks>Funciona también mientras se conecta o se almacena, no solo durante la reproducción.</remarks>
    public void Pause()
    {
        lock (_lifecycle)
        {
            if (_worker is null || State is PlaybackState.Detenido or PlaybackState.Error or PlaybackState.Pausado)
            {
                return;
            }

            _cts?.Cancel();
            SetState(PlaybackState.Pausado);
        }
    }

    /// <summary>Reanuda tras <see cref="Pause"/> volviendo a conectar con el directo de la misma emisora.</summary>
    public void Resume()
    {
        lock (_lifecycle)
        {
            if (_disposed || State != PlaybackState.Pausado || CurrentStation is not { } station)
            {
                return;
            }

            Task? previous = _worker;
            _cts?.Dispose();
            StartWorkerLocked(station, previous);
        }
    }

    /// <inheritdoc />
    public int ReadSamples(Span<float> destination)
    {
        // Exclusión con el vaciado del búfer que hace el trabajador (FlushRing). Nunca bloquea al hilo de audio: si el
        // trabajador está vaciando (nanosegundos), este bloque sale en silencio.
        if (Interlocked.CompareExchange(ref _ringGuard, 1, 0) != 0)
        {
            return 0;
        }

        int n = _ring.Read(destination[..(destination.Length & ~1)]);
        Volatile.Write(ref _ringGuard, 0);
        if (n < destination.Length && State == PlaybackState.Reproduciendo)
        {
            _starved = true;
        }

        return n;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _disposed = true;
        _decoder?.Dispose();
        _decoder = null;
    }

    /// <summary>Arranca un trabajador nuevo. Debe llamarse con <see cref="_lifecycle"/> tomado.</summary>
    /// <param name="station">Emisora.</param>
    /// <param name="previous">Trabajador anterior ya cancelado (pausa), al que se espera antes de empezar.</param>
    private void StartWorkerLocked(Station station, Task? previous)
    {
        _cts = new CancellationTokenSource();
        CancellationToken token = _cts.Token;
        SetState(PlaybackState.Conectando);
        Task? stuck = _stuckWorker is { IsCompleted: false } pending ? pending : null;
        _stuckWorker = stuck;
        _worker = Task.Run(
            async () =>
            {
                // Los búferes y el decodificador son de un único trabajador: si el anterior sigue vivo, este no empieza.
                if (!await WaitForWorkerAsync(stuck).ConfigureAwait(false) || !await WaitForWorkerAsync(previous).ConfigureAwait(false))
                {
                    lock (_lifecycle)
                    {
                        if (previous is { IsCompleted: false })
                        {
                            _stuckWorker = stuck is { IsCompleted: false } ? Task.WhenAll(stuck, previous) : previous;
                        }
                    }

                    if (!token.IsCancellationRequested)
                    {
                        SetState(PlaybackState.Error, token);
                        EventBus.Post(new ErrorRaisedEvent(ErrorCode.Interno, "La emisora anterior no se ha cerrado todavía. Espera unos segundos y vuelve a intentarlo.", null));
                    }

                    return;
                }

                await RunAsync(station, token).ConfigureAwait(false);
            },
            CancellationToken.None);
    }

    /// <summary>Espera como mucho 5 s a que termine un trabajador cancelado.</summary>
    /// <param name="worker">Trabajador, o <c>null</c>.</param>
    /// <returns><c>true</c> si ha terminado (bien o con error); <c>false</c> si sigue en marcha.</returns>
    private static async Task<bool> WaitForWorkerAsync(Task? worker)
    {
        if (worker is null)
        {
            return true;
        }

        try
        {
            await worker.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Decodificador o red atascados: el trabajador terminará solo al observar la cancelación.
            if (!worker.IsCompleted)
            {
                AppLog.Warning("El trabajador de streaming tardó más de 5 s en detenerse.");
                return false;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("El trabajador de streaming terminó con un error inesperado.", ex);
        }

        return true;
    }

    /// <summary>
    /// Vacía el búfer de audio desde el trabajador (cambio de emisora, de frecuencia de muestreo o reconexión).
    /// </summary>
    /// <remarks>
    /// <see cref="RingBuffer{T}.Clear"/> es una operación del lado lector; el testigo <see cref="_ringGuard"/> garantiza
    /// que el hilo de audio no esté leyendo a la vez. La espera activa dura lo que una copia de bloque.
    /// </remarks>
    private void FlushRing()
    {
        var spin = default(SpinWait);
        while (Interlocked.CompareExchange(ref _ringGuard, 1, 0) != 0)
        {
            spin.SpinOnce();
        }

        _ring.Clear();
        _starved = false;
        Volatile.Write(ref _ringGuard, 0);
    }

    private async Task RunAsync(Station station, CancellationToken ct)
    {
        BackoffPolicy backoff = BackoffPolicy.Streaming;
        _reportClock.Restart();
        bool reportedError = false;
        if (ct.IsCancellationRequested)
        {
            return;
        }

        // Audio de la emisora anterior (o de antes de la pausa): fuera antes de contar el prealmacenamiento.
        FlushRing();
        _bytesSincePcm = 0;
        _playedSinceConnect = false;
        while (!ct.IsCancellationRequested)
        {
            Exception? lastError = null;
            bool onlyUnsupported = true;
            // Se empieza por la dirección que funcionó la última vez; las demás quedan de reserva en su orden.
            int count = station.Streams.Length;
            int first = PreferredEndpointIndex(station);
            for (int k = 0; k < count; k++)
            {
                StreamEndpoint endpoint = station.Streams[(first + k) % count];
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
                _attemptGotAudio = false;
                _communityEndpoint = endpoint.IsCommunity;
                Task watchdog = WatchFirstAudioAsync(attempt);
                try
                {
                    await PlayUriAsync(endpoint.Url, endpoint.Codec, 0, attempt.Token).ConfigureAwait(false);

                    // El servidor cerró sin error. Las esperas solo se reinician si llegó a sonar (más abajo): un
                    // servidor que acepta y cierra al instante no debe provocar reconexiones cada medio segundo.
                    onlyUnsupported = false;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    ResetPipeline();
                    return;
                }
                catch (OperationCanceledException) when (attempt.IsCancellationRequested && !_attemptGotAudio)
                {
                    lastError = new TimeoutException($"El servidor no envió audio en {FirstAudioTimeout.TotalSeconds:0} s.");
                    onlyUnsupported = false;
                    PreferManagedDecoderIfMute(minimumFrames: 32);
                    AppLog.Warning($"Sin audio de {endpoint.Url.Host} en {FirstAudioTimeout.TotalSeconds:0} s; se prueba la siguiente dirección.");
                }
                catch (RadioEmblemaException ex) when (ex.Code == ErrorCode.FormatoNoSoportado)
                {
                    lastError = ex;
                    AppLog.Warning($"Formato no soportado en {endpoint.Url.Host}: {ex.Message}");
                }
                catch (Exception ex) when (IsTransient(ex))
                {
                    lastError = ex;
                    onlyUnsupported = false;
                    AppLog.Warning($"Fallo con {endpoint.Url.Host}: {DescribeCause(ex)}", ex);
                }
                catch (Exception ex)
                {
                    // Fallo no previsto (p. ej. dentro de un decodificador): antes mataba al trabajador en silencio y
                    // la emisora se quedaba «conectando» para siempre. Se registra y se reintenta como un corte.
                    AppLog.Error("Error inesperado en la reproducción por Internet.", ex);
                    lastError = ex;
                    onlyUnsupported = false;
                }
                finally
                {
                    attempt.Cancel();
                    await watchdog.ConfigureAwait(false);
                    if (_attemptGotAudio)
                    {
                        RememberEndpoint(station, endpoint.Url);
                    }
                }

                ResetPipeline();
                if (_playedSinceConnect)
                {
                    // Llegó a sonar: el siguiente corte empieza de nuevo con esperas cortas y vuelve a avisar.
                    _playedSinceConnect = false;
                    backoff.Reset();
                    reportedError = false;
                }

                if (ct.IsCancellationRequested)
                {
                    return;
                }

                if (_retryWithManagedDecoder)
                {
                    // El decodificador del sistema aceptó los datos sin devolver audio: la misma dirección se
                    // reintenta enseguida con el decodificador en C#, sin pasar por las esperas de reconexión.
                    _retryWithManagedDecoder = false;
                    lastError = null;
                    k--;
                }
            }

            if (lastError is not null && onlyUnsupported)
            {
                SetState(PlaybackState.Error, ct);
                EventBus.Post(new ErrorRaisedEvent(ErrorCode.FormatoNoSoportado, lastError.Message, lastError));
                return;
            }

            if (lastError is not null && !reportedError)
            {
                reportedError = true;
                EventBus.Post(new ErrorRaisedEvent(ErrorCode.RedNoDisponible, $"Sin conexión con «{station.Name}». {DescribeCause(lastError)} Reintentando…", lastError));
            }

            SetState(PlaybackState.Reconectando, ct);
            try
            {
                await Task.Delay(backoff.NextDelay(), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Vigila que la dirección en curso entregue audio dentro de <see cref="FirstAudioTimeout"/>.</summary>
    /// <param name="attempt">Cancelación del intento; se cancela si vence el plazo sin audio.</param>
    private async Task WatchFirstAudioAsync(CancellationTokenSource attempt)
    {
        try
        {
            await Task.Delay(FirstAudioTimeout, attempt.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!_attemptGotAudio)
        {
            try
            {
                attempt.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // El intento terminó justo al vencer el plazo.
            }
        }
    }

    private int PreferredEndpointIndex(Station station)
    {
        if (_lastGoodEndpoint.TryGetValue(station.Id, out Uri? good))
        {
            for (int i = 0; i < station.Streams.Length; i++)
            {
                if (station.Streams[i].Url == good)
                {
                    return i;
                }
            }
        }

        return 0;
    }

    private void RememberEndpoint(Station station, Uri url)
    {
        if (_lastGoodEndpoint.Count >= MaxRememberedEndpoints && !_lastGoodEndpoint.ContainsKey(station.Id))
        {
            _lastGoodEndpoint.Clear();
        }

        _lastGoodEndpoint[station.Id] = url;
    }

    /// <summary>Resume en una frase el motivo de un fallo de conexión, para el aviso en pantalla.</summary>
    /// <param name="error">Último error del intento.</param>
    /// <returns>Frase en español terminada en punto.</returns>
    private static string DescribeCause(Exception error) => error switch
    {
        HttpRequestException { StatusCode: { } status } => $"El servidor respondió {(int)status}.",
        HttpRequestException => "No se pudo conectar con el servidor.",
        StreamConnectionException or TimeoutException or InvalidDataException or RadioEmblemaException => error.Message,
        OperationCanceledException => "El servidor no respondió a tiempo.",
        IOException => "La conexión se cortó.",
        _ => "Fallo inesperado.",
    };

    private static bool IsTransient(Exception ex) =>
        ex is HttpRequestException or IOException or TimeoutException or OperationCanceledException
            or StreamConnectionException or FormatException or InvalidDataException or CryptographicException
            or RadioEmblemaException;

    private async Task PlayUriAsync(Uri uri, StreamCodec hint, int depth, CancellationToken ct)
    {
        if (depth > MaxRedirectDepth)
        {
            throw new StreamConnectionException(uri, "Demasiadas listas de reproducción encadenadas.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("Icy-MetaData", "1");
        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connectCts.CancelAfter(ReadTimeout);
        using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, connectCts.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new StreamConnectionException(uri, $"El servidor respondió {(int)response.StatusCode}.");
        }

        Uri finalUri = response.RequestMessage?.RequestUri ?? uri;
        string contentType = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? string.Empty;
        string path = finalUri.AbsolutePath.ToLowerInvariant();

        if (hint == StreamCodec.Hls || contentType is "application/vnd.apple.mpegurl" or "application/x-mpegurl" || path.EndsWith(".m3u8", StringComparison.Ordinal))
        {
            string text = await HttpLimits.ReadStringAsync(response.Content, HttpLimits.MaxPlaylistBytes, connectCts.Token).ConfigureAwait(false);
            if (text.Contains("#EXT-X-TARGETDURATION", StringComparison.Ordinal) || text.Contains("#EXT-X-STREAM-INF", StringComparison.Ordinal))
            {
                await PlayHlsAsync(finalUri, text, ct).ConfigureAwait(false);
                return;
            }

            await PlayPlaylistFileAsync(text, finalUri, depth, ct).ConfigureAwait(false);
            return;
        }

        if (contentType is "audio/x-mpegurl" or "audio/mpegurl" or "audio/x-scpls" or "application/pls+xml"
            || path.EndsWith(".m3u", StringComparison.Ordinal) || path.EndsWith(".pls", StringComparison.Ordinal))
        {
            string text = await HttpLimits.ReadStringAsync(response.Content, HttpLimits.MaxPlaylistBytes, connectCts.Token).ConfigureAwait(false);
            await PlayPlaylistFileAsync(text, finalUri, depth, ct).ConfigureAwait(false);
            return;
        }

        StreamCodec codec = CodecFromContentType(contentType);
        if (codec == StreamCodec.Desconocido)
        {
            codec = hint;
        }

        int metaInt = 0;
        if (response.Headers.TryGetValues("icy-metaint", out IEnumerable<string>? values))
        {
            foreach (string v in values)
            {
                int.TryParse(v, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out metaInt);
            }
        }

        await using Stream body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await PumpProgressiveAsync(body, codec, metaInt, ct).ConfigureAwait(false);
    }

    private async Task PlayPlaylistFileAsync(string text, Uri baseUri, int depth, CancellationToken ct)
    {
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            int eq = line.StartsWith("File", StringComparison.OrdinalIgnoreCase) ? line.IndexOf('=') : -1;
            string candidate = eq >= 0 ? line[(eq + 1)..].Trim() : line;
            if (candidate.Length == 0 || candidate[0] == '#' || candidate[0] == '[')
            {
                continue;
            }

            if (Uri.TryCreate(baseUri, candidate, out Uri? target) && StreamUriPolicy.IsAllowed(baseUri, target))
            {
                await PlayUriAsync(target, StreamCodec.Desconocido, depth + 1, ct).ConfigureAwait(false);
                return;
            }
        }

        throw new StreamConnectionException(baseUri, "La lista de reproducción no contiene ninguna dirección válida o segura.");
    }

    private async Task PumpProgressiveAsync(Stream body, StreamCodec codec, int metaInt, CancellationToken ct)
    {
        var icy = new IcyMetadataFilter(metaInt);
        byte[] buffer = new byte[16 * 1024];
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bool sniffed = codec != StreamCodec.Desconocido;
        SetState(PlaybackState.Almacenando, ct);
        while (true)
        {
            readCts.CancelAfter(ReadTimeout);
            int n = await body.ReadAsync(buffer, readCts.Token).ConfigureAwait(false);
            if (!readCts.TryReset())
            {
                ct.ThrowIfCancellationRequested();
            }

            if (n == 0)
            {
                return; // El servidor cerró: el bucle externo reconecta.
            }

            _bytesSinceReport += n;
            _bytesSincePcm += n;
            int audio = icy.Filter(buffer.AsSpan(0, n));
            if (icy.TitleChanged)
            {
                icy.TitleChanged = false;
                PublishTitle(icy.Title);
            }

            if (!sniffed && audio > 0)
            {
                codec = SniffCodec(buffer.AsSpan(0, audio));
                sniffed = true;
                if (codec == StreamCodec.Desconocido)
                {
                    throw new RadioEmblemaException(ErrorCode.FormatoNoSoportado, "No se reconoce el formato de audio del flujo.");
                }
            }

            await FeedAsync(buffer.AsMemory(0, audio), codec, ct).ConfigureAwait(false);
            ThrowIfDecoderStalled();
            ReportProgress();
        }
    }

    private async Task PlayHlsAsync(Uri playlistUri, string firstText, CancellationToken ct)
    {
        HlsPlaylist playlist = HlsPlaylist.Parse(firstText, playlistUri);
        if (playlist.IsMaster)
        {
            Uri variant = playlist.SelectVariant(MaxHlsBandwidth);
            StreamUriPolicy.ThrowIfNotAllowed(playlistUri, variant);
            playlistUri = variant;
            playlist = await FetchPlaylistAsync(playlistUri, ct).ConfigureAwait(false);
        }

        var demuxer = new MpegTsDemuxer();
        FragmentedMp4Reader? fragments = null;
        Uri? loadedMap = null;
        long next = -1;
        long lastAdvance = Environment.TickCount64;
        SetState(PlaybackState.Almacenando, ct);
        while (true)
        {
            if (playlist.UsesUnsupportedEncryption)
            {
                throw new RadioEmblemaException(ErrorCode.FormatoNoSoportado, "Esta emisión HLS está cifrada (SAMPLE-AES) y no se puede reproducir.");
            }

            if (playlist.InitializationUri is { } map && map != loadedMap)
            {
                // MP4 fragmentado: la cabecera con el códec va en un recurso aparte (EXT-X-MAP).
                StreamUriPolicy.ThrowIfNotAllowed(playlistUri, map);
                using var mapCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                mapCts.CancelAfter(ReadTimeout);
                byte[] init = await HttpLimits.GetBytesAsync(_http, map, HttpLimits.MaxSegmentBytes, mapCts.Token).ConfigureAwait(false);
                fragments = FragmentedMp4Reader.Open(init);
                loadedMap = map;
            }

            List<HlsSegment> segments = playlist.Segments;
            if (segments.Count > 0)
            {
                // La numeración retrocede cuando el servidor se reinicia: se vuelve a empezar por el final de la lista.
                // Un retroceso menor que la propia lista es una copia antigua de la caché del servidor y se ignora.
                bool restarted = next - segments[^1].Sequence > segments.Count;
                if (next < 0 || next < segments[0].Sequence || restarted)
                {
                    next = segments[Math.Max(0, segments.Count - 3)].Sequence;
                }

                foreach (HlsSegment segment in segments)
                {
                    if (segment.Sequence < next)
                    {
                        continue;
                    }

                    StreamUriPolicy.ThrowIfNotAllowed(playlistUri, segment.Uri);
                    if (segment.KeyUri is { } keyUri)
                    {
                        StreamUriPolicy.ThrowIfNotAllowed(playlistUri, keyUri);
                    }

                    await WaitForRoomAsync(segment.Duration, ct).ConfigureAwait(false);
                    byte[] data = await DownloadSegmentAsync(segment, ct).ConfigureAwait(false);
                    _bytesSinceReport += data.Length;
                    _bytesSincePcm += data.Length;
                    if (fragments is not null)
                    {
                        await FeedFragmentAsync(data, fragments, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        await FeedSegmentAsync(data, demuxer, ct).ConfigureAwait(false);
                    }

                    ThrowIfDecoderStalled();
                    next = segment.Sequence + 1;
                    lastAdvance = Environment.TickCount64;
                    ReportProgress();
                }
            }

            if (playlist.IsEnded)
            {
                return;
            }

            // Una lista que responde pero no añade segmentos es una emisión caída: sin este plazo quedaría en silencio.
            double limit = Math.Max(ReadTimeout.TotalSeconds, 3 * Math.Min(playlist.TargetDuration, HlsPlaylist.MaxSegmentSeconds));
            if (Environment.TickCount64 - lastAdvance > limit * 1_000)
            {
                throw new TimeoutException("La emisora ha dejado de enviar audio nuevo.");
            }

            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(playlist.TargetDuration / 2, 1, 10)), ct).ConfigureAwait(false);
            playlist = await FetchPlaylistAsync(playlistUri, ct).ConfigureAwait(false);
        }
    }

    private async Task<HlsPlaylist> FetchPlaylistAsync(Uri uri, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(ReadTimeout);
        using HttpResponseMessage response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new StreamConnectionException(uri, $"El servidor respondió {(int)response.StatusCode} a la lista HLS.");
        }

        string text = await HttpLimits.ReadStringAsync(response.Content, HttpLimits.MaxPlaylistBytes, cts.Token).ConfigureAwait(false);
        return HlsPlaylist.Parse(text, response.RequestMessage?.RequestUri ?? uri);
    }

    private async Task<byte[]> DownloadSegmentAsync(HlsSegment segment, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(ReadTimeout + TimeSpan.FromSeconds(segment.Duration));
        byte[] data = await HttpLimits.GetBytesAsync(_http, segment.Uri, HttpLimits.MaxSegmentBytes, cts.Token).ConfigureAwait(false);
        if (segment.KeyUri is null)
        {
            return data;
        }

        if (!_keyCache.TryGetValue(segment.KeyUri, out byte[]? key))
        {
            key = await HttpLimits.GetBytesAsync(_http, segment.KeyUri, HttpLimits.MaxKeyBytes, cts.Token).ConfigureAwait(false);
            if (key.Length != 16)
            {
                throw new CryptographicException("La clave AES-128 de la emisión HLS no tiene 16 bytes.");
            }

            if (_keyCache.Count >= MaxCachedKeys)
            {
                _keyCache.Clear(); // Rotación de claves: las anteriores ya no se usan.
            }

            _keyCache[segment.KeyUri] = key;
        }

        using Aes aes = Aes.Create();
        aes.Key = key;
        return aes.DecryptCbc(data, segment.KeyIv ?? HlsPlaylist.IvFromSequence(segment.Sequence), PaddingMode.PKCS7);
    }

    /// <summary>Extrae el audio de un segmento MP4 fragmentado y lo decodifica. Usa un búfer del pool.</summary>
    private async Task FeedFragmentAsync(byte[] data, FragmentedMp4Reader fragments, CancellationToken ct)
    {
        int needed = fragments.MeasureOutput(data);
        if (needed <= 0)
        {
            return;
        }

        byte[] elementary = System.Buffers.ArrayPool<byte>.Shared.Rent(needed);
        try
        {
            int written = fragments.Extract(data, elementary);
            await FeedAsync(elementary.AsMemory(0, written), fragments.Codec, ct).ConfigureAwait(false);
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(elementary);
        }
    }

    private async Task FeedSegmentAsync(byte[] data, MpegTsDemuxer demuxer, CancellationToken ct)
    {
        if (MpegTsDemuxer.LooksLikeTransportStream(data))
        {
            const int chunk = MpegTsDemuxer.PacketSize * 32;
            for (int offset = 0; offset < data.Length; offset += chunk)
            {
                int length = Math.Min(chunk, data.Length - offset);
                CompressedFrameSplitter? splitter = _splitter;
                demuxer.Process(data.AsSpan(offset, length), ref splitter, static codec => new CompressedFrameSplitter(codec));
                if (splitter is not null && !ReferenceEquals(splitter, _splitter))
                {
                    _splitter = splitter;
                }

                if (_splitter is not null)
                {
                    await DrainFramesAsync(_splitter.Codec, ct).ConfigureAwait(false);
                }
            }

            return;
        }

        StreamCodec codec = _splitter?.Codec ?? SniffCodec(data);
        if (codec is not (StreamCodec.Mp3 or StreamCodec.Aac))
        {
            throw new RadioEmblemaException(ErrorCode.FormatoNoSoportado, "Segmento HLS con un formato de audio no soportado.");
        }

        await FeedAsync(data, codec, ct).ConfigureAwait(false);
    }

    /// <summary>Entrega bytes comprimidos al separador adecuado y decodifica todas las tramas completas.</summary>
    private async Task FeedAsync(ReadOnlyMemory<byte> data, StreamCodec codec, CancellationToken ct)
    {
        if (codec == StreamCodec.Ogg)
        {
            _ogg ??= new OggPacketReader();
            while (!data.IsEmpty)
            {
                int accepted = _ogg.Write(data.Span);
                data = data[accepted..];
                await DrainOggAsync(ct).ConfigureAwait(false);
                if (accepted == 0 && !data.IsEmpty)
                {
                    _ogg.Reset(); // Búfer atascado con datos inválidos.
                }
            }

            return;
        }

        if (_splitter is null || _splitter.Codec != codec)
        {
            _splitter = new CompressedFrameSplitter(codec);
        }

        while (!data.IsEmpty)
        {
            int accepted = _splitter.Write(data.Span);
            data = data[accepted..];
            await DrainFramesAsync(codec, ct).ConfigureAwait(false);
            if (accepted == 0 && !data.IsEmpty)
            {
                _splitter.Reset();
            }
        }
    }

    private async Task DrainFramesAsync(StreamCodec codec, CancellationToken ct)
    {
        CompressedFrameSplitter splitter = _splitter!;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (!TryDecodeNextFrame(splitter, codec))
            {
                break;
            }

            await DrainPcmAsync(ct).ConfigureAwait(false);
        }
    }

    private bool TryDecodeNextFrame(CompressedFrameSplitter splitter, StreamCodec codec)
    {
        if (!splitter.TryReadFrame(out ReadOnlySpan<byte> frame))
        {
            return false;
        }

        EnsureDecoder(codec, splitter.LastSampleRate, splitter.LastChannels, default, default, 0);
        Submit(frame);
        return true;
    }

    private async Task DrainOggAsync(CancellationToken ct)
    {
        OggPacketReader ogg = _ogg!;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (!TryDecodeNextOggPacket(ogg))
            {
                break;
            }

            await DrainPcmAsync(ct).ConfigureAwait(false);
        }
    }

    private bool TryDecodeNextOggPacket(OggPacketReader ogg)
    {
        if (!ogg.TryReadAudioPacket(out ReadOnlySpan<byte> packet))
        {
            return false;
        }

        if (ogg.StreamRestarted)
        {
            ogg.AcknowledgeRestart();
            _decoder?.Dispose();
            _decoder = null;
        }

        EnsureDecoder(StreamCodec.Ogg, ogg.SampleRate, ogg.Channels, ogg.IdentificationHeader, ogg.SetupHeader, ogg.PreSkip);
        Submit(packet);
        return true;
    }

    private void Submit(ReadOnlySpan<byte> frame)
    {
        IAudioDecoder decoder = _decoder!;
        int attempts = 0;
        while (!decoder.SubmitFrame(frame, _ptsUs))
        {
            // Decodificador lleno: vaciar su salida al búfer (puede perderse audio si el búfer PCM también está lleno).
            int n = decoder.DrainPcm(_pcm);
            WritePcm(n);
            if (++attempts > 50)
            {
                return; // Se descarta la trama antes que bloquear indefinidamente.
            }
        }

        _ptsUs += 20_000;
        _framesSincePcm++;
    }

    private async Task DrainPcmAsync(CancellationToken ct)
    {
        IAudioDecoder? decoder = _decoder;
        if (decoder is null)
        {
            return;
        }

        int n;
        while ((n = decoder.DrainPcm(_pcm)) > 0)
        {
            PcmFormat format = decoder.OutputFormat;
            if (format.IsValid && format.SampleRate != SampleRate)
            {
                Volatile.Write(ref _sampleRate, format.SampleRate);
                FlushRing();
            }

            int frames = format.Channels == 1 ? n : n / 2;
            while (_ring.AvailableToWrite < frames * 2)
            {
                // Contrapresión: el búfer está lleno (ráfaga inicial o descarga HLS rápida).
                UpdateBufferingState(ct);
                await Task.Delay(20, ct).ConfigureAwait(false);
            }

            WritePcm(n);
        }

        UpdateBufferingState(ct);
    }

    private void WritePcm(int samples)
    {
        if (samples <= 0)
        {
            return;
        }

        _bytesSincePcm = 0;
        _framesSincePcm = 0;
        _attemptGotAudio = true;
        PcmFormat format = _decoder?.OutputFormat ?? default;
        if (format.Channels == 1)
        {
            for (int i = 0; i < samples; i++)
            {
                _stereo[2 * i] = _pcm[i];
                _stereo[(2 * i) + 1] = _pcm[i];
            }

            _ring.Write(_stereo.AsSpan(0, samples * 2));
        }
        else
        {
            _ring.Write(_pcm.AsSpan(0, samples & ~1));
        }
    }

    private void UpdateBufferingState(CancellationToken ct)
    {
        PlaybackState state = State;
        int prebuffer = (int)(PrebufferSeconds * SampleRate * 2);
        if (_starved && state == PlaybackState.Reproduciendo)
        {
            _starved = false;
            _underruns++;
            SetState(PlaybackState.Almacenando, ct);
            return;
        }

        if (state is PlaybackState.Almacenando or PlaybackState.Conectando or PlaybackState.Reconectando
            && _ring.AvailableToRead >= Math.Min(prebuffer, RingCapacity / 2))
        {
            _starved = false;
            _playedSinceConnect = true;
            SetState(PlaybackState.Reproduciendo, ct);
        }
    }

    private void EnsureDecoder(StreamCodec codec, int sampleRate, int channels, ReadOnlySpan<byte> csd0, ReadOnlySpan<byte> csd1, int preSkip)
    {
        if (_decoder is not null && _decoderCodec == codec && _decoderRate == sampleRate && _decoderChannels == channels)
        {
            return;
        }

        _decoder?.Dispose();
        _decoder = (_managedCodecs & (1 << (int)codec)) != 0
            ? ManagedAudioDecoders.Create(codec, sampleRate, channels)
            : _decoderFactory(codec, sampleRate, channels, csd0, csd1, preSkip);
        _decoderCodec = codec;
        _decoderRate = sampleRate;
        _decoderChannels = channels;
    }

    private async Task WaitForRoomAsync(double segmentSeconds, CancellationToken ct)
    {
        int needed = (int)(Math.Max(1, segmentSeconds) * SampleRate * 2 * 1.2);
        while (_ring.AvailableToWrite < Math.Min(needed, RingCapacity / 2))
        {
            UpdateBufferingState(ct);
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
    }

    private void ReportProgress()
    {
        if (_reportClock.ElapsedMilliseconds < 250)
        {
            return;
        }

        double seconds = _reportClock.Elapsed.TotalSeconds;
        int kbps = (int)(_bytesSinceReport * 8 / 1000 / Math.Max(seconds, 0.001));
        _bytesSinceReport = 0;
        _reportClock.Restart();
        EventBus.Post(new BufferStatusEvent(_ring.FillRatio, _underruns, kbps));
    }

    private void PublishTitle(string? title)
    {
        if (!string.Equals(title, _lastTitle, StringComparison.Ordinal))
        {
            _lastTitle = title;
            EventBus.Post(new NowPlayingEvent(title, SourceKind.Internet));
        }
    }

    private void ResetPipeline()
    {
        _splitter?.Reset();
        _ogg?.Reset();
        _decoder?.Dispose();
        _decoder = null;
        _decoderRate = 0;
        _framesSincePcm = 0;
    }

    /// <summary>
    /// Cambio de estado pedido por un trabajador: se ignora si ese trabajador ya está cancelado (pausa, parada o
    /// cambio de emisora), para que no pise el estado que fijó la orden que lo canceló.
    /// </summary>
    private void SetState(PlaybackState next, CancellationToken workerToken)
    {
        lock (_lifecycle)
        {
            if (!workerToken.IsCancellationRequested)
            {
                SetState(next);
            }
        }
    }

    /// <summary>
    /// Detecta un decodificador atascado: llegan datos pero no sale audio (p. ej. MediaCodec en estado de error o un
    /// servidor que responde con una página web). Se trata como un corte para reconstruir la cadena.
    /// </summary>
    private void ThrowIfDecoderStalled()
    {
        bool systemDecoderMute = _framesSincePcm > SystemDecoderStallFrames && IsSystemDecoder;
        if (_bytesSincePcm > DecoderStallBytes || systemDecoderMute)
        {
            _bytesSincePcm = 0;
            PreferManagedDecoderIfMute(minimumFrames: 1);
            throw new InvalidDataException("Se reciben datos pero el decodificador no produce audio.");
        }
    }

    /// <summary>Indica si el decodificador en uso es el del sistema (MediaCodec, Media Foundation o uno inyectado).</summary>
    private bool IsSystemDecoder => _decoder is not null and not (ManagedMp3Decoder or ManagedAacDecoder);

    /// <summary>
    /// Si el decodificador del sistema ha recibido tramas válidas sin devolver audio, hace que este códec se
    /// decodifique en C# desde ahora y pide repetir la misma dirección.
    /// </summary>
    /// <param name="minimumFrames">Tramas entregadas sin audio a partir de las cuales se considera mudo.</param>
    /// <remarks>
    /// MediaCodec y Media Foundation aceptan algunas emisiones (p. ej. AAC de 48 kHz en HLS con MP4 fragmentado)
    /// sin producir sonido ni dar error. El decodificador en C# no depende del dispositivo. La decisión dura lo que
    /// la fuente, es decir, hasta cerrar la aplicación. Solo lo llama el trabajador.
    /// </remarks>
    private void PreferManagedDecoderIfMute(int minimumFrames)
    {
        if (!IsSystemDecoder || _framesSincePcm < minimumFrames || !ManagedAudioDecoders.Supports(_decoderCodec)
            || (_managedCodecs & (1 << (int)_decoderCodec)) != 0)
        {
            return;
        }

        _managedCodecs |= 1 << (int)_decoderCodec;
        _retryWithManagedDecoder = true;
        AppLog.Warning($"El decodificador del sistema no produce audio con {_decoderCodec} tras {_framesSincePcm} tramas; se cambia al decodificador en C#.");
    }

    private void SetState(PlaybackState next)
    {
        int previous = Interlocked.Exchange(ref _state, (int)next);
        if (previous != (int)next)
        {
            EventBus.Post(new PlaybackStateChangedEvent((PlaybackState)previous, next, SourceKind.Internet));
        }
    }

    /// <summary>Deduce el códec a partir del tipo MIME de la respuesta.</summary>
    /// <param name="contentType">Tipo MIME en minúsculas.</param>
    /// <returns>Códec, o <see cref="StreamCodec.Desconocido"/>.</returns>
    public static StreamCodec CodecFromContentType(string contentType) => contentType switch
    {
        "audio/mpeg" or "audio/mp3" or "audio/mpeg3" or "audio/x-mpeg" => StreamCodec.Mp3,
        "audio/aac" or "audio/aacp" or "audio/x-aac" or "audio/aac-adts" => StreamCodec.Aac,
        "audio/ogg" or "application/ogg" or "audio/x-ogg" or "audio/opus" or "audio/vorbis" => StreamCodec.Ogg,
        _ => StreamCodec.Desconocido,
    };

    /// <summary>Identifica el códec por los primeros bytes (Ogg, ADTS, MPEG Audio; salta ID3).</summary>
    /// <param name="data">Inicio del flujo.</param>
    /// <returns>Códec detectado.</returns>
    public static StreamCodec SniffCodec(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 4 && data[..4].SequenceEqual("OggS"u8))
        {
            return StreamCodec.Ogg;
        }

        for (int i = 0; i + 7 < data.Length; i++)
        {
            if (data[i] != 0xFF)
            {
                continue;
            }

            ReadOnlySpan<byte> h = data[i..];
            if (AdtsHeader.TryParse(h, out AdtsHeader a) && (i + a.FrameLength + 2 > data.Length || AdtsHeader.TryParse(data[(i + a.FrameLength)..], out _)))
            {
                return StreamCodec.Aac;
            }

            if (MpegAudioHeader.TryParse(h, out MpegAudioHeader m) && (i + m.FrameLength + 4 > data.Length || MpegAudioHeader.TryParse(data[(i + m.FrameLength)..], out _)))
            {
                return StreamCodec.Mp3;
            }
        }

        return StreamCodec.Desconocido;
    }
}
