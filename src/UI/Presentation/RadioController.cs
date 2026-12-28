using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using RadioEmblema.Audio.Engine;
using RadioEmblema.Core.Events;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using RadioEmblema.Data;
using RadioEmblema.Hardware;

namespace RadioEmblema.UI.Presentation;

/// <summary>
/// Presentador central de la radio: traduce las acciones de la interfaz (botonera, listas, dial) y de los controles
/// del sistema (pantalla de bloqueo, auriculares, llamadas) en operaciones sobre las fuentes de audio, y expone un
/// estado observable que las dos vistas (Moderna y Analógica) pintan por igual.
/// </summary>
/// <remarks>
/// <para><b>Independiente de Godot</b> para poder probarse: las vistas consultan <see cref="Version"/> en cada
/// fotograma (lectura atómica, sin asignaciones) y solo se refrescan cuando cambia.</para>
/// <para><b>Hilos:</b> todos los métodos públicos son seguros entre hilos. Las órdenes multimedia llegan desde el hilo
/// del puente de Android incluso con la pantalla apagada (cuando el bucle de Godot está detenido), por eso no dependen
/// de <see cref="Update"/>. Las operaciones de red/USB se serializan en una cola: una orden nueva cancela la que estaba
/// pendiente (pulsar «Siguiente» cinco veces sintoniza solo la última).</para>
/// <para><b>Memoria:</b> los búferes de navegación y de marcas del dial se reservan una vez; las cadenas de estado
/// solo se crean cuando cambia algo visible.</para>
/// </remarks>
public sealed class RadioController : IAsyncDisposable
{
    /// <summary>Espera tras mover el dial o la sintonía fina antes de conectar (evita conectar en cada paso).</summary>
    public const double TuneDebounceSeconds = 0.6;

    /// <summary>Umbral de SNR para detener el escaneo automático por USB.</summary>
    public const float ScanSnrThresholdDb = 12f;

    /// <summary>Volumen relativo durante una atenuación por foco de audio (notificaciones, navegador GPS).</summary>
    public const float DuckLevel = 0.2f;

    /// <summary>Duración por defecto de los avisos.</summary>
    public const double StatusSeconds = 4.0;

    private readonly SpainStationsRepo _repo;
    private readonly SettingsManager _settings;
    private readonly FavoritesStore _favorites;
    private readonly AudioEngine _engine;
    private readonly Func<IRadioSource> _internetFactory;
    private readonly IUsbReceiverProvider _usb;
    private readonly Action? _onCloseRequested;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _ops = new(1, 1);
    private readonly SubscriptionBag _subscriptions = new();
    private DialMark[] _marks = new DialMark[256];
    private int[] _browse = new int[1024];
    private int[] _navigation = new int[1024];
    private int _markCount;
    private int _browseCount;
    private IRadioSource? _internet;
    private UsbReceiver? _receiver;
    private CancellationTokenSource _opCts = new();
    private CancellationTokenSource? _scanCts;
    private int _version;
    private int _meterVersion;
    private int _busy;
    private double _now;
    private double _pendingTuneAt = -1;
    private double _statusUntil;
    private bool _disposed;

    /// <summary>Crea el presentador y restaura la última sesión (sin empezar a sonar).</summary>
    /// <param name="repository">Catálogo de emisoras.</param>
    /// <param name="settings">Preferencias (ya cargadas).</param>
    /// <param name="favorites">Favoritas.</param>
    /// <param name="engine">Motor de audio.</param>
    /// <param name="internetSourceFactory">Crea la fuente de Internet (una sola instancia reutilizada).</param>
    /// <param name="usb">Proveedor de receptores USB.</param>
    /// <param name="onCloseRequested">Se invoca con la orden «Cerrar» de la notificación (p. ej. para retirar el servicio).</param>
    /// <exception cref="ArgumentNullException">Si falta alguna dependencia obligatoria.</exception>
    public RadioController(
        SpainStationsRepo repository,
        SettingsManager settings,
        FavoritesStore favorites,
        AudioEngine engine,
        Func<IRadioSource> internetSourceFactory,
        IUsbReceiverProvider usb,
        Action? onCloseRequested = null)
    {
        _repo = repository ?? throw new ArgumentNullException(nameof(repository));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _favorites = favorites ?? throw new ArgumentNullException(nameof(favorites));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _internetFactory = internetSourceFactory ?? throw new ArgumentNullException(nameof(internetSourceFactory));
        _usb = usb ?? throw new ArgumentNullException(nameof(usb));
        _onCloseRequested = onCloseRequested;

        UserSettings s = settings.Current;
        Band = s.Band;
        Frequency = s.LastFrequency(s.Band);
        Province = s.Province;
        Volume = s.Volume;
        _engine.Volume = s.Volume;
        if (s.LastStationId is { } id && repository.TryGetById(id, out Station? last))
        {
            Station = last;
        }

        RebuildDialMarks();
        _subscriptions.Add(EventBus.Subscribe<PlaybackStateChangedEvent>(OnPlaybackState));
        _subscriptions.Add(EventBus.Subscribe<NowPlayingEvent>(OnNowPlaying));
        _subscriptions.Add(EventBus.Subscribe<RdsDataEvent>(OnRds));
        _subscriptions.Add(EventBus.Subscribe<SignalMetricsEvent>(OnSignal));
        _subscriptions.Add(EventBus.Subscribe<AudioLevelEvent>(OnAudioLevel));
        _subscriptions.Add(EventBus.Subscribe<ErrorRaisedEvent>(OnError));
        _subscriptions.Add(EventBus.Subscribe<FrequencyChangedEvent>(OnFrequency));
        _subscriptions.Add(EventBus.Subscribe<HardwareConnectionEvent>(OnHardware));
        _subscriptions.Add(EventBus.Subscribe<FavoritesChangedEvent>(OnFavorites));
        _subscriptions.Add(EventBus.Subscribe<CatalogUpdatedEvent>(OnCatalog));
        _subscriptions.Add(EventBus.Subscribe<MediaCommandEvent>(OnMediaCommand));
    }

    /// <summary>Contador de cambios visibles: las vistas se refrescan solo cuando varía (lectura atómica).</summary>
    public int Version => Volatile.Read(ref _version);

    /// <summary>
    /// Contador de cambios de los medidores (nivel de audio y señal). Va aparte de <see cref="Version"/> porque cambia
    /// unas 20 veces por segundo: solo deben repintarse los vúmetros, no toda la interfaz.
    /// </summary>
    public int MeterVersion => Volatile.Read(ref _meterVersion);

    /// <summary>Indica si la radio está encendida (sonando o intentando sonar).</summary>
    public bool IsPowered { get; private set; }

    /// <summary>Indica si está en pausa (encendida pero sin entregar audio).</summary>
    public bool IsPaused { get; private set; }

    /// <summary>Modo de recepción activo.</summary>
    public ReceptionMode Mode { get; private set; } = ReceptionMode.Internet;

    /// <summary>Banda activa (dial, sintonía fina y escaneo).</summary>
    public RadioBand Band { get; private set; }

    /// <summary>Frecuencia del dial.</summary>
    public Frequency Frequency { get; private set; }

    /// <summary>Provincia del oyente.</summary>
    public Province Province { get; private set; }

    /// <summary>Emisora actual (la elegida o la que emite en la frecuencia del dial), o <c>null</c>.</summary>
    public Station? Station { get; private set; }

    /// <summary>Estado de reproducción informado por la fuente activa.</summary>
    public PlaybackState State { get; private set; } = PlaybackState.Detenido;

    /// <summary>Silencio activado.</summary>
    public bool IsMuted { get; private set; }

    /// <summary>Volumen 0–1.</summary>
    public float Volume { get; private set; }

    /// <summary>Indica si hay un escaneo en curso.</summary>
    public bool IsScanning { get; private set; }

    /// <summary>Indica si hay una conexión o apertura en curso.</summary>
    public bool IsBusy => Volatile.Read(ref _busy) > 0;

    /// <summary>Métricas de señal del receptor USB (en Internet, sin señal de radio).</summary>
    public SignalMetrics Metrics { get; private set; } = SignalMetrics.Silence;

    /// <summary>Nivel de audio de salida, canal izquierdo (dBFS).</summary>
    public float LevelLeftDbfs { get; private set; } = -120f;

    /// <summary>Nivel de audio de salida, canal derecho (dBFS).</summary>
    public float LevelRightDbfs { get; private set; } = -120f;

    /// <summary>Nombre de la emisora por RDS (PS), o <c>null</c>.</summary>
    public string? ProgramService { get; private set; }

    /// <summary>Radiotexto RDS (RT), o <c>null</c>.</summary>
    public string? RadioText { get; private set; }

    /// <summary>Título que suena (ICY), o <c>null</c>.</summary>
    public string? NowPlaying { get; private set; }

    /// <summary>Aviso visible (error o información), o <c>null</c>.</summary>
    public string? StatusText { get; private set; }

    /// <summary>Indica si el aviso es un error.</summary>
    public bool StatusIsError { get; private set; }

    /// <summary>Indica si lo que suena por Internet viene de una dirección de Radio-Browser y no del catálogo integrado.</summary>
    public bool IsCommunityStream => Mode == ReceptionMode.Internet && IsPowered && _internet is IStreamProvenance { IsCommunityEndpoint: true };

    /// <summary>Receptor USB en uso, o <c>null</c>.</summary>
    public string? UsbDeviceLabel => _receiver is { } r ? r.Device.ProductName ?? r.Device.DeviceName : null;

    /// <summary>Marcas del dial (emisoras con frecuencia conocida en la provincia y banda actuales).</summary>
    public ReadOnlySpan<DialMark> DialMarks => _marks.AsSpan(0, _markCount);

    /// <summary>Catálogo de emisoras.</summary>
    public SpainStationsRepo Repository => _repo;

    /// <summary>Favoritas.</summary>
    public FavoritesStore Favorites => _favorites;

    /// <summary>Indica si la emisora actual está guardada en favoritas.</summary>
    public bool IsCurrentFavorite => Station is { } s && _favorites.IsFavorite(s.Id);

    /// <summary>Título principal para mostrar (emisora, PS de RDS o frecuencia).</summary>
    public string DisplayTitle => Station?.Name ?? ProgramService ?? (IsPowered ? UiText.Frequency(Frequency) : UiText.AppName);

    /// <summary>Línea secundaria (título ICY, radiotexto o estado).</summary>
    public string DisplaySubtitle =>
        (Mode == ReceptionMode.Internet ? NowPlaying : RadioText)
        ?? (IsPowered ? UiText.Describe(IsPaused ? PlaybackState.Pausado : State) : "Pulsa una emisora o el botón de encendido");

    /// <summary>
    /// Fija la lista que se recorre con «Siguiente»/«Anterior» cuando no hay favoritas (normalmente, la lista visible).
    /// </summary>
    /// <param name="stationIndices">Índices del catálogo, en el orden mostrado.</param>
    public void SetBrowseList(ReadOnlySpan<int> stationIndices)
    {
        lock (_gate)
        {
            if (_browse.Length < stationIndices.Length)
            {
                _browse = new int[stationIndices.Length];
            }

            stationIndices.CopyTo(_browse);
            _browseCount = stationIndices.Length;
        }
    }

    /// <summary>Reproduce una emisora (Internet) o sintoniza su frecuencia local (USB).</summary>
    /// <param name="station">Emisora.</param>
    /// <exception cref="ArgumentNullException">Si es nula.</exception>
    public void PlayStation(Station station)
    {
        ArgumentNullException.ThrowIfNull(station);
        lock (_gate)
        {
            _pendingTuneAt = -1;
            CancelScanLocked();
            if (Mode == ReceptionMode.Usb)
            {
                if (!TryLocalFrequency(station, out RadioBand band, out Frequency frequency))
                {
                    ShowStatusLocked($"«{station.Name}» no tiene frecuencia conocida en {GeoSpainValidator.GetDisplayName(Province)}. Cambia a Internet para escucharla.", true);
                    return;
                }

                Station = station;
                SetDialLocked(band, frequency);
                RememberStationLocked(station);
                PowerOnUsbLocked();
                return;
            }

            if (!station.HasInternetStream)
            {
                ShowStatusLocked($"«{station.Name}» no emite por Internet. Conecta un receptor USB y pulsa «USB».", true);
                return;
            }

            Station = station;
            ClearMetadataLocked();
            if (TryLocalFrequency(station, out RadioBand b, out Frequency f) && b == Band)
            {
                SetDialLocked(b, f);
            }

            RememberStationLocked(station);
            IsPowered = true;
            IsPaused = false;
            State = PlaybackState.Conectando;
            Touch();
        }

        Run(ct => StartInternetAsync(station, ct));
    }

    /// <summary>Enciende (reanuda la última emisora o frecuencia) o apaga la radio.</summary>
    public void TogglePower()
    {
        bool on;
        lock (_gate)
        {
            on = !IsPowered;
        }

        if (on)
        {
            PowerOn();
        }
        else
        {
            PowerOff();
        }
    }

    /// <summary>Enciende la radio con la última emisora (Internet) o frecuencia (USB).</summary>
    public void PowerOn()
    {
        Station? station;
        lock (_gate)
        {
            if (Mode == ReceptionMode.Usb)
            {
                PowerOnUsbLocked();
                return;
            }

            station = Station ?? FirstPlayableLocked();
            if (station is null)
            {
                ShowStatusLocked("Elige una emisora de la lista para empezar.", false);
                return;
            }
        }

        PlayStation(station);
    }

    /// <summary>Apaga la radio: detiene la fuente y libera la conexión o el receptor USB.</summary>
    public void PowerOff()
    {
        lock (_gate)
        {
            _pendingTuneAt = -1;
            CancelScanLocked();
            IsPowered = false;
            IsPaused = false;
            Touch();
        }

        Run(StopAllAsync);
    }

    /// <summary>Pausa o reanuda; si está apagada, enciende.</summary>
    public void TogglePlayPause()
    {
        bool pause;
        lock (_gate)
        {
            if (!IsPowered)
            {
                pause = false;
            }
            else
            {
                pause = !IsPaused;
            }
        }

        if (pause)
        {
            Pause();
        }
        else
        {
            Resume();
        }
    }

    /// <summary>Pausa (Internet mantiene la conexión; USB detiene la captura y conserva el receptor).</summary>
    public void Pause()
    {
        lock (_gate)
        {
            if (!IsPowered || IsPaused)
            {
                return;
            }

            CancelScanLocked();
            IsPaused = true;
            Touch();
        }

        Run(async ct =>
        {
            IRadioSource? source = ActiveSource();
            if (source is IPausableRadioSource pausable)
            {
                pausable.Pause();
            }
            else if (source is not null)
            {
                await source.StopAsync(ct).ConfigureAwait(false);
            }
        });
    }

    /// <summary>Reanuda tras una pausa, o enciende si estaba apagada.</summary>
    public void Resume()
    {
        lock (_gate)
        {
            if (IsPowered && !IsPaused)
            {
                return;
            }

            if (IsPowered)
            {
                IsPaused = false;
                Touch();
                Run(ResumeActiveAsync);
                return;
            }
        }

        PowerOn();
    }

    private async Task ResumeActiveAsync(CancellationToken ct)
    {
        IRadioSource? source = ActiveSource();
        if (source is IPausableRadioSource pausable && source.State == PlaybackState.Pausado)
        {
            pausable.Resume();
        }
        else if (source is not null)
        {
            await source.StartAsync(CurrentRequest(), ct).ConfigureAwait(false);
        }
    }

    /// <summary>Activa o desactiva el silencio.</summary>
    public void ToggleMute()
    {
        lock (_gate)
        {
            IsMuted = !IsMuted;
            _engine.Muted = IsMuted;
            Touch();
        }
    }

    /// <summary>Cambia el volumen (se guarda en preferencias).</summary>
    /// <param name="volume">Volumen 0–1 (se acota).</param>
    public void SetVolume(float volume)
    {
        float v = float.IsFinite(volume) ? Math.Clamp(volume, 0f, 1f) : Volume;
        lock (_gate)
        {
            if (v == Volume)
            {
                return;
            }

            Volume = v;
            _engine.Volume = v;
            _settings.Update(s => s with { Volume = v });
            Touch();
        }
    }

    /// <summary>Alterna entre FM y AM.</summary>
    public void ToggleBand() => SetBand(Band == RadioBand.FM ? RadioBand.AM : RadioBand.FM);

    /// <summary>Cambia de banda y vuelve a la última frecuencia usada en ella.</summary>
    /// <param name="band">Banda.</param>
    public void SetBand(RadioBand band)
    {
        lock (_gate)
        {
            if (band == Band)
            {
                return;
            }

            if (Mode == ReceptionMode.Usb && _receiver is { } r && (r.Driver.Capabilities.SupportedBands & (band == RadioBand.FM ? BandMask.FM : BandMask.AM)) == 0)
            {
                ShowStatusLocked(band == RadioBand.AM
                    ? "Este receptor no sintoniza AM (hace falta un RTL-SDR con muestreo directo, como el V3)."
                    : "Este receptor no sintoniza FM.", true);
                return;
            }

            CancelScanLocked();
            Band = band;
            RebuildDialMarks();
            TuneLocked(_settings.Current.LastFrequency(band), immediate: false);
        }
    }

    /// <summary>Mueve el dial a una frecuencia (arrastre de la aguja, toque en una marca).</summary>
    /// <param name="frequency">Frecuencia (se ajusta a la rejilla de la banda).</param>
    /// <param name="immediate"><c>true</c> para conectar ya (toque en una marca); <c>false</c> espera a que el dial se detenga.</param>
    public void TuneTo(Frequency frequency, bool immediate)
    {
        lock (_gate)
        {
            CancelScanLocked();
            TuneLocked(frequency, immediate);
        }
    }

    /// <summary>Sintonía fina: avanza o retrocede pasos de la rejilla (100 kHz en FM, 9 kHz en AM).</summary>
    /// <param name="steps">Pasos (negativos hacia abajo).</param>
    public void FineTune(int steps)
    {
        lock (_gate)
        {
            CancelScanLocked();
            TuneLocked(FrequencyBand.For(Band).Step(Frequency, steps), immediate: false);
        }
    }

    /// <summary>
    /// Escaneo automático hasta la siguiente emisora: por USB busca señal real (SNR); por Internet salta a la siguiente
    /// emisora con frecuencia conocida en la provincia. Pulsar de nuevo durante un escaneo USB lo detiene.
    /// </summary>
    /// <param name="direction">+1 hacia arriba, −1 hacia abajo.</param>
    public void Scan(int direction)
    {
        int step = direction >= 0 ? 1 : -1;
        HardwareRadioSourceBase? source;
        CancellationToken token;
        lock (_gate)
        {
            if (IsScanning)
            {
                CancelScanLocked();
                Touch();
                return;
            }

            if (Mode == ReceptionMode.Internet)
            {
                ScanDialMarksLocked(step);
                return;
            }

            source = _receiver?.Source;
            if (source is null || !IsPowered)
            {
                ShowStatusLocked("Enciende el receptor USB para escanear.", false);
                return;
            }

            _pendingTuneAt = -1;
            _scanCts = new CancellationTokenSource();
            token = _scanCts.Token;
            IsScanning = true;
            ShowStatusLocked("Buscando emisoras…", false, 60);
        }

        _ = ScanUsbAsync(source, step, token);
    }

    /// <summary>Siguiente emisora (favoritas, o lista visible si no hay); por USB sin emisoras conocidas, escanea.</summary>
    public void Next() => Navigate(+1);

    /// <summary>Emisora anterior.</summary>
    public void Previous() => Navigate(-1);

    /// <summary>Cambia entre Internet y USB.</summary>
    public void ToggleMode() => SetMode(Mode == ReceptionMode.Internet ? ReceptionMode.Usb : ReceptionMode.Internet);

    /// <summary>Cambia el modo de recepción. Al pasar a USB se busca y abre el receptor.</summary>
    /// <param name="mode">Modo.</param>
    public void SetMode(ReceptionMode mode)
    {
        lock (_gate)
        {
            if (mode == Mode)
            {
                return;
            }

            if (mode == ReceptionMode.Usb && !_usb.IsSupported)
            {
                ShowStatusLocked(_usb.UnavailableReason, true);
                return;
            }

            CancelScanLocked();
            _pendingTuneAt = -1;
            Mode = mode;
            ClearMetadataLocked();
            _settings.Update(s => s with { Mode = mode });
            Touch();
            if (mode == ReceptionMode.Usb)
            {
                PowerOnUsbLocked();
                return;
            }
        }

        // USB → Internet: se libera el receptor y, si la emisora actual emite por Internet, continúa sonando.
        Run(async ct =>
        {
            await CloseReceiverAsync().ConfigureAwait(false);
            Station? station;
            bool resume;
            lock (_gate)
            {
                station = Station;
                resume = IsPowered && station is { HasInternetStream: true };
                if (!resume)
                {
                    IsPowered = false;
                    State = PlaybackState.Detenido;
                }

                Touch();
            }

            if (resume)
            {
                await StartInternetAsync(station!, ct).ConfigureAwait(false);
            }
        });
    }

    /// <summary>Cambia la provincia del oyente (frecuencias locales y marcas del dial).</summary>
    /// <param name="province">Provincia.</param>
    /// <exception cref="ArgumentOutOfRangeException">Si no es válida.</exception>
    public void SetProvince(Province province)
    {
        if (!GeoSpainValidator.IsValidProvinceCode((int)province))
        {
            throw new ArgumentOutOfRangeException(nameof(province), province, "Provincia no válida.");
        }

        lock (_gate)
        {
            Province = province;
            _settings.Update(s => s with { Province = province });
            if (_receiver is { } r)
            {
                r.Source.ListenerProvince = province;
            }

            RebuildDialMarks();
            Touch();
        }
    }

    /// <summary>Guarda la emisora actual en favoritas o la quita.</summary>
    /// <returns><c>true</c> si tras la llamada es favorita.</returns>
    public bool ToggleFavorite()
    {
        Station? station = Station;
        if (station is null)
        {
            lock (_gate)
            {
                ShowStatusLocked("Sintoniza una emisora para guardarla en favoritas.", false);
            }

            return false;
        }

        return ToggleFavorite(station);
    }

    /// <summary>Guarda una emisora en favoritas o la quita, con aviso al usuario.</summary>
    /// <param name="station">Emisora.</param>
    /// <returns><c>true</c> si tras la llamada es favorita.</returns>
    /// <exception cref="ArgumentNullException">Si es nula.</exception>
    public bool ToggleFavorite(Station station)
    {
        ArgumentNullException.ThrowIfNull(station);
        lock (_gate)
        {
            try
            {
                bool now = _favorites.Toggle(station);
                ShowStatusLocked(now ? $"«{station.Name}» guardada en favoritas" : $"«{station.Name}» quitada de favoritas", false);
                return now;
            }
            catch (InvalidOperationException ex)
            {
                ShowStatusLocked(ex.Message, true);
                return false;
            }
        }
    }

    /// <summary>
    /// Avance del reloj de la interfaz (una vez por fotograma desde Godot): ejecuta la sintonía diferida del dial y
    /// retira los avisos caducados. No asigna memoria.
    /// </summary>
    /// <param name="nowSeconds">Tiempo monótono en segundos.</param>
    public void Update(double nowSeconds)
    {
        Station? toPlay = null;
        lock (_gate)
        {
            _now = nowSeconds;
            if (_pendingTuneAt >= 0 && nowSeconds >= _pendingTuneAt)
            {
                _pendingTuneAt = -1;
                toPlay = CommitDialLocked();
            }

            if (StatusText is not null && nowSeconds >= _statusUntil)
            {
                StatusText = null;
                Touch();
            }
        }

        if (toPlay is not null)
        {
            PlayStation(toPlay);
        }
    }

    /// <summary>Muestra un aviso temporal.</summary>
    /// <param name="text">Texto en español.</param>
    /// <param name="isError">Si es un error.</param>
    public void ShowStatus(string text, bool isError)
    {
        lock (_gate)
        {
            ShowStatusLocked(text, isError);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CancelScanLocked();
            _opCts.Cancel();
        }

        _subscriptions.Dispose();
        await _ops.WaitAsync().ConfigureAwait(false);
        try
        {
            _engine.SetSource(null);
            await CloseReceiverAsync().ConfigureAwait(false);
            if (_internet is { } internet)
            {
                await internet.DisposeAsync().ConfigureAwait(false);
                _internet = null;
            }
        }
        finally
        {
            _ops.Release();
        }
    }

    private void Navigate(int direction)
    {
        Station? target = null;
        bool scan = false;
        lock (_gate)
        {
            int count = BuildNavigationLocked();
            if (count == 0)
            {
                if (Mode == ReceptionMode.Usb)
                {
                    scan = true;
                }
                else
                {
                    ShowStatusLocked("No hay emisoras en la lista.", false);
                    return;
                }
            }
            else
            {
                int current = -1;
                if (Station is { } s && _repo.TryGetIndex(s.Id, out int index))
                {
                    current = Array.IndexOf(_navigation, index, 0, count);
                }

                int next = current < 0 ? (direction > 0 ? 0 : count - 1) : (((current + direction) % count) + count) % count;
                target = _repo[_navigation[next]];
            }
        }

        if (scan)
        {
            Scan(direction);
        }
        else if (target is not null)
        {
            PlayStation(target);
        }
    }

    private int BuildNavigationLocked()
    {
        int capacity = Math.Max(_favorites.Count, Math.Max(_browseCount, _repo.Count));
        if (_navigation.Length < capacity)
        {
            _navigation = new int[capacity];
        }

        int count = FilterPlayable(_favorites.Resolve(_repo, _navigation));
        if (count > 0)
        {
            return count;
        }

        if (_browseCount > 0)
        {
            _browse.AsSpan(0, _browseCount).CopyTo(_navigation);
            count = FilterPlayable(_browseCount);
            if (count > 0)
            {
                return count;
            }
        }

        for (int i = 0; i < _repo.Count; i++)
        {
            _navigation[i] = i;
        }

        return FilterPlayable(_repo.Count);
    }

    private int FilterPlayable(int count)
    {
        int written = 0;
        for (int i = 0; i < count; i++)
        {
            Station s = _repo[_navigation[i]];
            bool playable = Mode == ReceptionMode.Internet ? s.HasInternetStream : TryLocalFrequency(s, out _, out _);
            if (playable)
            {
                _navigation[written++] = _navigation[i];
            }
        }

        return written;
    }

    private Station? FirstPlayableLocked()
    {
        int count = BuildNavigationLocked();
        return count > 0 ? _repo[_navigation[0]] : null;
    }

    private void TuneLocked(Frequency frequency, bool immediate)
    {
        SetDialLocked(Band, frequency);
        if (Mode == ReceptionMode.Usb && _receiver is { } receiver && IsPowered)
        {
            try
            {
                receiver.Source.Tune(Band, Frequency);
                Station = _repo.FindByFrequency(Band, Frequency, Province);
                ClearMetadataLocked();
            }
            catch (ArgumentOutOfRangeException)
            {
                ShowStatusLocked("El receptor no cubre esta frecuencia.", true);
            }

            Touch();
            return;
        }

        _pendingTuneAt = immediate ? _now : _now + TuneDebounceSeconds;
        Touch();
    }

    private Station? CommitDialLocked()
    {
        if (Mode != ReceptionMode.Internet)
        {
            return null;
        }

        Station? found = _repo.FindByFrequency(Band, Frequency, Province);
        if (found is null)
        {
            if (Station is not null && (!TryLocalFrequency(Station, out RadioBand b, out Frequency f) || b != Band || f != Frequency))
            {
                Station = null;
                ClearMetadataLocked();
                if (IsPowered)
                {
                    IsPowered = false;
                    Run(StopAllAsync);
                }

                ShowStatusLocked($"Sin emisora conocida en {UiText.Frequency(Frequency)} en {GeoSpainValidator.GetDisplayName(Province)}.", false);
            }

            Touch();
            return null;
        }

        if (ReferenceEquals(found, Station) && IsPowered)
        {
            return null;
        }

        return found;
    }

    private void ScanDialMarksLocked(int step)
    {
        if (_markCount == 0)
        {
            ShowStatusLocked($"No hay emisoras de {(Band == RadioBand.FM ? "FM" : "AM")} con frecuencia conocida en {GeoSpainValidator.GetDisplayName(Province)}.", false);
            return;
        }

        // En Internet solo cuentan las emisoras que emiten por streaming (las «solo antena» se saltan).
        int index = -1;
        for (int k = 1; k <= _markCount && index < 0; k++)
        {
            int i = step > 0 ? FirstAbove() : FirstBelow();
            i = (((i + ((k - 1) * step)) % _markCount) + _markCount) % _markCount;
            if (Mode != ReceptionMode.Internet || _repo[_marks[i].StationIndex].HasInternetStream)
            {
                index = i;
            }
        }

        if (index < 0)
        {
            ShowStatusLocked("Ninguna emisora del dial emite por Internet.", false);
            return;
        }

        DialMark mark = _marks[index];
        SetDialLocked(Band, mark.Frequency);
        _pendingTuneAt = _now;
        Touch();
    }

    private int FirstAbove()
    {
        for (int i = 0; i < _markCount; i++)
        {
            if (_marks[i].Frequency > Frequency)
            {
                return i;
            }
        }

        return 0;
    }

    private int FirstBelow()
    {
        for (int i = _markCount - 1; i >= 0; i--)
        {
            if (_marks[i].Frequency < Frequency)
            {
                return i;
            }
        }

        return _markCount - 1;
    }

    private void SetDialLocked(RadioBand band, Frequency frequency)
    {
        FrequencyBand definition = FrequencyBand.For(band);
        Frequency snapped = definition.Snap(frequency);
        if (band != Band)
        {
            Band = band;
            RebuildDialMarks();
        }

        Frequency = snapped;
        _settings.Update(s => s.WithFrequency(band, snapped));
        Touch();
    }

    private void PowerOnUsbLocked()
    {
        IsPowered = true;
        IsPaused = false;
        State = PlaybackState.Conectando;
        ShowStatusLocked("Buscando receptor USB…", false, 30);
        Run(StartUsbAsync);
    }

    private async Task StartUsbAsync(CancellationToken ct)
    {
        if (_internet is { } internet)
        {
            _engine.SetSource(null);
            await internet.StopAsync(ct).ConfigureAwait(false);
        }

        UsbReceiver? receiver = _receiver;
        if (receiver is null || !receiver.Driver.IsOpen)
        {
            if (receiver is not null)
            {
                await CloseReceiverAsync().ConfigureAwait(false);
            }

            try
            {
                receiver = await _usb.OpenFirstAsync(ct).ConfigureAwait(false);
            }
            catch (RadioEmblemaException)
            {
                lock (_gate)
                {
                    Mode = ReceptionMode.Internet;
                    IsPowered = false;
                    State = PlaybackState.Detenido;
                    _settings.Update(s => s with { Mode = ReceptionMode.Internet });
                    Touch();
                }

                throw;
            }

            receiver.Source.ListenerProvince = Province;
            lock (_gate)
            {
                _receiver = receiver;
                if ((receiver.Driver.Capabilities.SupportedBands & (Band == RadioBand.FM ? BandMask.FM : BandMask.AM)) == 0)
                {
                    Band = RadioBand.FM;
                    Frequency = _settings.Current.LastFrequency(RadioBand.FM);
                    RebuildDialMarks();
                }

                ShowStatusLocked($"Receptor conectado: {UsbDeviceLabel}", false);
            }
        }

        TuneRequest request;
        lock (_gate)
        {
            Station = _repo.FindByFrequency(Band, Frequency, Province) ?? Station;
            if (Station is { } s && (!TryLocalFrequency(s, out RadioBand b, out Frequency f) || b != Band || f != Frequency))
            {
                Station = null;
            }

            request = TuneRequest.ForFrequency(Band, Frequency);
        }

        _engine.SetSource(receiver.Source);
        await receiver.Source.StartAsync(request, ct).ConfigureAwait(false);
    }

    private async Task StartInternetAsync(Station station, CancellationToken ct)
    {
        if (_receiver is not null)
        {
            await CloseReceiverAsync().ConfigureAwait(false);
        }

        IRadioSource source = _internet ??= _internetFactory();
        _engine.SetSource(source);
        await source.StartAsync(TuneRequest.ForStation(station), ct).ConfigureAwait(false);
    }

    private async Task StopAllAsync(CancellationToken ct)
    {
        _engine.SetSource(null);
        if (_internet is { } internet)
        {
            await internet.StopAsync(ct).ConfigureAwait(false);
        }

        await CloseReceiverAsync().ConfigureAwait(false);
        lock (_gate)
        {
            State = PlaybackState.Detenido;
            Metrics = SignalMetrics.Silence;
            LevelLeftDbfs = LevelRightDbfs = -120f;
            Interlocked.Increment(ref _meterVersion);
            Touch();
        }
    }

    private async Task CloseReceiverAsync()
    {
        UsbReceiver? receiver;
        lock (_gate)
        {
            receiver = _receiver;
            _receiver = null;
        }

        if (receiver is not null)
        {
            if (ReferenceEquals(_engine.Source, receiver.Source))
            {
                _engine.SetSource(null);
            }

            await _usb.CloseAsync(receiver).ConfigureAwait(false);
        }
    }

    private async Task ScanUsbAsync(HardwareRadioSourceBase source, int step, CancellationToken token)
    {
        try
        {
            Frequency found = await source.ScanAsync(step, ScanSnrThresholdDb, token).ConfigureAwait(false);
            lock (_gate)
            {
                SetDialLocked(Band, found);
                Station = _repo.FindByFrequency(Band, found, Province);
                ShowStatusLocked($"Emisora encontrada en {UiText.Frequency(found)}", false);
            }
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                StatusText = null;
            }
        }
        catch (RadioEmblemaException ex)
        {
            ShowStatus(ex.Message, true);
        }
        finally
        {
            lock (_gate)
            {
                IsScanning = false;
                Touch();
            }
        }
    }

    private void Run(Func<CancellationToken, Task> operation)
    {
        CancellationToken token;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _opCts.Cancel();
            _opCts = new CancellationTokenSource();
            token = _opCts.Token;
        }

        _ = RunCoreAsync(operation, token);
    }

    private async Task RunCoreAsync(Func<CancellationToken, Task> operation, CancellationToken token)
    {
        try
        {
            await _ops.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        Interlocked.Increment(ref _busy);
        Touch();
        try
        {
            await operation(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Sustituida por una orden más reciente.
        }
        catch (RadioEmblemaException ex)
        {
            Fail(ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TimeoutException or InvalidOperationException or PlatformNotSupportedException)
        {
            Fail($"No se pudo completar la operación: {ex.Message}");
        }
        catch (Exception ex)
        {
            // Cualquier otro fallo dejaba la tarea sin observar y la radio en «Conectando…» para siempre.
            AppLog.Error("Error inesperado en una operación de la radio.", ex);
            Fail(UiText.UnexpectedError);
        }
        finally
        {
            Interlocked.Decrement(ref _busy);
            _ops.Release();
            Touch();
        }
    }

    private void Fail(string message)
    {
        lock (_gate)
        {
            State = PlaybackState.Error;
            ShowStatusLocked(message, true, 6);
        }
    }

    private IRadioSource? ActiveSource() => Mode == ReceptionMode.Usb ? _receiver?.Source : _internet;

    private TuneRequest CurrentRequest()
    {
        lock (_gate)
        {
            return Mode == ReceptionMode.Internet && Station is { } s ? TuneRequest.ForStation(s) : TuneRequest.ForFrequency(Band, Frequency);
        }
    }

    private bool TryLocalFrequency(Station station, out RadioBand band, out Frequency frequency)
    {
        band = Band;
        if (station.TryGetFrequency(Province, Band, out frequency))
        {
            return true;
        }

        band = Band == RadioBand.FM ? RadioBand.AM : RadioBand.FM;
        if (station.TryGetFrequency(Province, band, out frequency))
        {
            return Mode != ReceptionMode.Usb || _receiver is null
                || (_receiver.Driver.Capabilities.SupportedBands & (band == RadioBand.FM ? BandMask.FM : BandMask.AM)) != 0;
        }

        return false;
    }

    private void RememberStationLocked(Station station) => _settings.Update(s => s with { LastStationId = station.Id });

    private void ClearMetadataLocked()
    {
        ProgramService = null;
        RadioText = null;
        NowPlaying = null;
    }

    private void CancelScanLocked()
    {
        if (_scanCts is { } cts)
        {
            cts.Cancel();
            _scanCts = null;
        }
    }

    private void RebuildDialMarks()
    {
        _markCount = _repo.CollectDialMarks(Band, Province, _marks);
        if (_markCount == _marks.Length)
        {
            _marks = new DialMark[_marks.Length * 2];
            _markCount = _repo.CollectDialMarks(Band, Province, _marks);
        }
    }

    private void ShowStatusLocked(string text, bool isError, double seconds = StatusSeconds)
    {
        StatusText = text;
        StatusIsError = isError;
        _statusUntil = _now + seconds;
        Touch();
    }

    private void Touch() => Interlocked.Increment(ref _version);

    private bool IsActiveKind(SourceKind kind) => Mode == ReceptionMode.Internet ? kind == SourceKind.Internet : kind != SourceKind.Internet;

    private void OnPlaybackState(in PlaybackStateChangedEvent e)
    {
        lock (_gate)
        {
            if (!IsActiveKind(e.Source) || !IsPowered)
            {
                return;
            }

            State = e.Current;
            Touch();
        }
    }

    private void OnNowPlaying(in NowPlayingEvent e)
    {
        lock (_gate)
        {
            if (IsActiveKind(e.Source))
            {
                NowPlaying = e.Title;
                Touch();
            }
        }
    }

    private void OnRds(in RdsDataEvent e)
    {
        lock (_gate)
        {
            if (Mode == ReceptionMode.Usb)
            {
                ProgramService = string.IsNullOrWhiteSpace(e.ProgramService) ? null : e.ProgramService.Trim();
                RadioText = string.IsNullOrWhiteSpace(e.RadioText) ? null : e.RadioText.Trim();
                Touch();
            }
        }
    }

    private void OnSignal(in SignalMetricsEvent e)
    {
        lock (_gate)
        {
            if (Mode == ReceptionMode.Usb)
            {
                // Los indicadores ESTÉREO y RDS forman parte de la pantalla; el nivel y la SNR, solo de los medidores.
                bool flagsChanged = e.Metrics.IsStereo != Metrics.IsStereo || e.Metrics.HasRds != Metrics.HasRds;
                Metrics = e.Metrics;
                Interlocked.Increment(ref _meterVersion);
                if (flagsChanged)
                {
                    Touch();
                }
            }
        }
    }

    private void OnAudioLevel(in AudioLevelEvent e)
    {
        lock (_gate)
        {
            if (MathF.Abs(e.LeftDbfs - LevelLeftDbfs) < 0.05f && MathF.Abs(e.RightDbfs - LevelRightDbfs) < 0.05f)
            {
                return; // En silencio el motor publica el mismo nivel 20 veces por segundo.
            }

            LevelLeftDbfs = e.LeftDbfs;
            LevelRightDbfs = e.RightDbfs;
            Interlocked.Increment(ref _meterVersion);
        }
    }

    private void OnError(in ErrorRaisedEvent e)
    {
        lock (_gate)
        {
            ShowStatusLocked(e.Message, true, 6);
        }
    }

    private void OnFrequency(in FrequencyChangedEvent e)
    {
        lock (_gate)
        {
            if (Mode != ReceptionMode.Usb || (e.Band == Band && e.Frequency == Frequency))
            {
                return;
            }

            SetDialLocked(e.Band, e.Frequency);
            Station = _repo.FindByFrequency(e.Band, e.Frequency, Province);
        }
    }

    private void OnHardware(in HardwareConnectionEvent e)
    {
        if (e.State != HardwareConnectionState.Desconectado)
        {
            return;
        }

        lock (_gate)
        {
            if (_receiver is null || !string.Equals(_receiver.Device.DeviceName, e.Device.DeviceName, StringComparison.Ordinal))
            {
                return;
            }

            IsPowered = false;
            State = PlaybackState.Detenido;
            CancelScanLocked();
            ShowStatusLocked("Receptor USB desconectado. Vuelve a conectarlo y pulsa el botón de encendido.", true, 8);
        }

        Run(_ => CloseReceiverAsync());
    }

    private void OnFavorites(in FavoritesChangedEvent e) => Touch();

    private void OnCatalog(in CatalogUpdatedEvent e)
    {
        lock (_gate)
        {
            RebuildDialMarks();
            if (Station is { } s && _repo.TryGetById(s.Id, out Station? fresh))
            {
                Station = fresh;
            }

            Touch();
        }
    }

    private void OnMediaCommand(in MediaCommandEvent e)
    {
        switch (e.Command)
        {
            case MediaCommand.Reproducir:
                Resume();
                break;
            case MediaCommand.Pausar:
                Pause();
                break;
            case MediaCommand.Alternar:
                TogglePlayPause();
                break;
            case MediaCommand.Siguiente:
                Next();
                break;
            case MediaCommand.Anterior:
                Previous();
                break;
            case MediaCommand.Cerrar:
                PowerOff();
                _onCloseRequested?.Invoke();
                break;
            case MediaCommand.BajarVolumen:
                _engine.Duck = DuckLevel;
                break;
            case MediaCommand.RestaurarVolumen:
                _engine.Duck = 1f;
                break;
            case MediaCommand.AuricularesDesconectados:
                Pause();
                break;
        }
    }
}
