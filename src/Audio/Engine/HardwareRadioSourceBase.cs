using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using RadioEmblema.Core.Events;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Audio.Engine;

/// <summary>
/// Base común de las fuentes de radio por receptor USB (SDR y sintonizadores con audio propio): ciclo de vida, hilo
/// de captura, anillo de audio, sintonía, resolución de la frecuencia de una emisora según la provincia, estados y
/// gestión de la desconexión en caliente.
/// </summary>
/// <remarks>
/// <para><b>Hilos:</b> un hilo dedicado (prioridad alta) lee del controlador y llama a <see cref="ProcessBlock"/>, que
/// escribe audio estéreo intercalado en el anillo; el hilo de audio lo lee con <see cref="ReadSamples"/>. Nada depende
/// del bucle de Godot, así que sigue sonando con la pantalla apagada.</para>
/// <para><b>Desconexión:</b> una <see cref="HardwareException"/> del controlador, o 100 lecturas vacías seguidas con el
/// controlador cerrado, pasa la fuente a <see cref="PlaybackState.Error"/> y publica el error.</para>
/// <para><b>Memoria:</b> el búfer de captura y el anillo se reservan en el constructor; el bucle es Zero-GC.</para>
/// </remarks>
public abstract class HardwareRadioSourceBase : IBufferedRadioSource
{
    private readonly RingBuffer<float> _ring;
    private readonly byte[] _raw;
    private readonly object _gate = new();
    private readonly SourceKind _kind;
    private Thread? _thread;
    private volatile bool _running;
    private volatile bool _resetRequested;
    private int _state;
    private Frequency _frequency;
    private RadioBand _band = RadioBand.FM;
    private SignalMetrics _metrics = SignalMetrics.Silence;
    private bool _disposed;

    /// <summary>Inicializa la base.</summary>
    /// <param name="driver">Controlador ya abierto.</param>
    /// <param name="kind">Tipo de origen.</param>
    /// <param name="ringCapacity">Capacidad del anillo de audio en muestras.</param>
    /// <param name="readBytes">Bytes por lectura del controlador.</param>
    protected HardwareRadioSourceBase(IRadioHardwareDriver driver, SourceKind kind, int ringCapacity, int readBytes)
    {
        Driver = driver ?? throw new ArgumentNullException(nameof(driver));
        _kind = kind;
        _ring = new RingBuffer<float>(ringCapacity);
        _raw = new byte[readBytes];
    }

    /// <summary>Controlador del receptor.</summary>
    protected IRadioHardwareDriver Driver { get; }

    /// <inheritdoc />
    public SourceKind Kind => _kind;

    /// <inheritdoc />
    public PlaybackState State => (PlaybackState)Volatile.Read(ref _state);

    /// <inheritdoc />
    public abstract int SampleRate { get; }

    /// <inheritdoc />
    public int Channels => 2;

    /// <inheritdoc />
    public float BufferFillRatio => _ring.FillRatio;

    /// <inheritdoc />
    public virtual float TargetFillRatio => 0.25f;

    /// <summary>Frecuencia sintonizada.</summary>
    public Frequency Frequency => _frequency;

    /// <summary>Banda actual.</summary>
    public RadioBand Band => _band;

    /// <summary>Últimas métricas de señal (actualizadas ~10 veces por segundo).</summary>
    public SignalMetrics Metrics => _metrics;

    /// <summary>Provincia del oyente, para resolver la frecuencia de una emisora del catálogo.</summary>
    public Province? ListenerProvince { get; set; }

    /// <summary>Muestras estéreo acumuladas antes de pasar a <see cref="PlaybackState.Reproduciendo"/>.</summary>
    protected virtual int PrebufferSamples => SampleRate; // 0,5 s estéreo.

    /// <inheritdoc />
    public bool CanTune(in TuneRequest request)
    {
        if (request.IsManual)
        {
            return (Driver.Capabilities.SupportedBands & (request.Band == RadioBand.FM ? BandMask.FM : BandMask.AM)) != 0;
        }

        return TryResolve(request, out _, out _);
    }

    /// <inheritdoc />
    public Task StartAsync(TuneRequest request, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!TryResolve(request, out RadioBand band, out Frequency frequency))
        {
            throw new RadioEmblemaException(ErrorCode.FrecuenciaInvalida, "No se conoce la frecuencia de esta emisora en tu provincia.");
        }

        if (!Driver.IsOpen)
        {
            throw new HardwareDisconnectedException(Driver.Device.DeviceName);
        }

        lock (_gate)
        {
            SetState(PlaybackState.Conectando);
            Tune(band, frequency);
            if (_thread is null)
            {
                Driver.StartStreaming();
                _running = true;
                _thread = new Thread(CaptureLoop) { IsBackground = true, Name = $"RadioEmblema {_kind}", Priority = ThreadPriority.AboveNormal };
                _thread.Start();
            }

            SetState(PlaybackState.Almacenando);
        }

        EventBus.Post(new StationChangedEvent(request.Station, _kind));
        return Task.CompletedTask;
    }

    /// <summary>Cambia de frecuencia sin detener la captura (sintonía fina o dial).</summary>
    /// <param name="band">Banda.</param>
    /// <param name="frequency">Frecuencia (se ajusta a la rejilla de la banda).</param>
    /// <exception cref="ArgumentOutOfRangeException">Si el receptor no cubre la frecuencia.</exception>
    public void Tune(RadioBand band, Frequency frequency)
    {
        FrequencyBand definition = FrequencyBand.For(band);
        Frequency snapped = definition.Snap(frequency);
        if (!Driver.Capabilities.Covers(snapped) || (Driver.Capabilities.SupportedBands & (band == RadioBand.FM ? BandMask.FM : BandMask.AM)) == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frequency), "El receptor no cubre esta frecuencia.");
        }

        Driver.SetFrequency(snapped);
        _band = band;
        _frequency = snapped;
        OnTuned(band, snapped);
        _resetRequested = true;
        EventBus.Post(new FrequencyChangedEvent(band, snapped));
    }

    /// <summary>
    /// Escaneo automático: avanza canal a canal hasta encontrar una señal con SNR ≥ <paramref name="snrThresholdDb"/>.
    /// Las fuentes con búsqueda por hardware lo sustituyen.
    /// </summary>
    /// <param name="direction">+1 hacia arriba, −1 hacia abajo.</param>
    /// <param name="snrThresholdDb">Umbral de parada.</param>
    /// <param name="cancellationToken">Cancelación (botón de escaneo de nuevo).</param>
    /// <returns>Frecuencia encontrada, o la de partida si se dio la vuelta completa.</returns>
    public virtual async Task<Frequency> ScanAsync(int direction, float snrThresholdDb, CancellationToken cancellationToken)
    {
        FrequencyBand band = FrequencyBand.For(_band);
        Frequency start = _frequency;
        Frequency current = start;
        int step = direction >= 0 ? 1 : -1;
        for (int i = 0; i < band.ChannelCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            current = band.Step(current, step);
            Tune(_band, current);
            await Task.Delay(_band == RadioBand.FM ? 150 : 250, cancellationToken).ConfigureAwait(false);
            if (_metrics.SnrDb >= snrThresholdDb)
            {
                return current;
            }
        }

        Tune(_band, start);
        return start;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        Thread? thread;
        lock (_gate)
        {
            _running = false;
            thread = _thread;
            _thread = null;
        }

        if (thread is not null)
        {
            thread.Join(TimeSpan.FromSeconds(2));
            try
            {
                Driver.StopStreaming();
            }
            catch (HardwareException)
            {
                // Desconectado: nada que detener.
            }
        }

        _ring.Clear();
        SetState(PlaybackState.Detenido);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public int ReadSamples(Span<float> destination) => _ring.Read(destination[..(destination.Length & ~1)]);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _disposed = true;
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Registra una frecuencia ya sintonizada por el propio hardware (búsqueda del chip) sin volver a programarla.
    /// </summary>
    /// <param name="band">Banda.</param>
    /// <param name="frequency">Frecuencia en la que quedó el receptor.</param>
    protected void RecordHardwareTuning(RadioBand band, Frequency frequency)
    {
        _band = band;
        _frequency = frequency;
        OnTuned(band, frequency);
        _resetRequested = true;
        EventBus.Post(new FrequencyChangedEvent(band, frequency));
    }

    /// <summary>Se llama tras programar una frecuencia (elegir demodulador, limpiar RDS…).</summary>
    /// <param name="band">Banda.</param>
    /// <param name="frequency">Frecuencia.</param>
    protected abstract void OnTuned(RadioBand band, Frequency frequency);

    /// <summary>Se llama en el hilo de captura tras un cambio de frecuencia, antes del siguiente bloque.</summary>
    protected abstract void ResetProcessing();

    /// <summary>Convierte un bloque crudo del controlador en audio estéreo intercalado. Zero-GC.</summary>
    /// <param name="raw">Datos del controlador.</param>
    /// <param name="output">Anillo de salida.</param>
    protected abstract void ProcessBlock(ReadOnlySpan<byte> raw, RingBuffer<float> output);

    /// <summary>Métricas actuales de la señal (se consultan cada 100 ms en el hilo de captura).</summary>
    /// <returns>Métricas.</returns>
    protected abstract SignalMetrics ReadMetrics();

    private bool TryResolve(in TuneRequest request, out RadioBand band, out Frequency frequency)
    {
        if (request.IsManual)
        {
            band = request.Band;
            frequency = request.Frequency;
            return true;
        }

        Station station = request.Station!;
        if (ListenerProvince is { } province)
        {
            if ((Driver.Capabilities.SupportedBands & BandMask.FM) != 0 && station.TryGetFrequency(province, RadioBand.FM, out frequency))
            {
                band = RadioBand.FM;
                return true;
            }

            if ((Driver.Capabilities.SupportedBands & BandMask.AM) != 0 && station.TryGetFrequency(province, RadioBand.AM, out frequency))
            {
                band = RadioBand.AM;
                return true;
            }
        }

        band = default;
        frequency = Frequency.Zero;
        return false;
    }

    private void CaptureLoop()
    {
        var metricsClock = Stopwatch.StartNew();
        int emptyReads = 0;
        while (_running)
        {
            int n;
            try
            {
                n = Driver.Read(_raw);
            }
            catch (HardwareException ex)
            {
                Fail(ex);
                return;
            }

            if (n <= 0)
            {
                if (!Driver.IsOpen || ++emptyReads > 100)
                {
                    Fail(new HardwareDisconnectedException(Driver.Device.DeviceName));
                    return;
                }

                Thread.Sleep(5);
                continue;
            }

            emptyReads = 0;
            if (_resetRequested)
            {
                _resetRequested = false;
                ResetProcessing();
            }

            ProcessBlock(_raw.AsSpan(0, n), _ring);
            if (State == PlaybackState.Almacenando && _ring.AvailableToRead >= PrebufferSamples)
            {
                SetState(PlaybackState.Reproduciendo);
            }

            if (metricsClock.ElapsedMilliseconds >= 100)
            {
                metricsClock.Restart();
                _metrics = ReadMetrics();
                EventBus.Post(new SignalMetricsEvent(_metrics));
            }
        }
    }

    private void Fail(HardwareException ex)
    {
        _running = false;
        SetState(PlaybackState.Error);
        EventBus.Post(new ErrorRaisedEvent(ex.Code, ex.Message, ex));
    }

    private void SetState(PlaybackState next)
    {
        int previous = Interlocked.Exchange(ref _state, (int)next);
        if (previous != (int)next)
        {
            EventBus.Post(new PlaybackStateChangedEvent((PlaybackState)previous, next, _kind));
        }
    }
}
