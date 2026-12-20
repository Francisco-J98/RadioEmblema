using System;
using System.Threading;
using RadioEmblema.Core.Events;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Audio.Engine;

/// <summary>
/// Motor de audio: conecta la fuente activa (<see cref="IRadioSource"/>) con la salida (<see cref="IAudioOutput"/>),
/// remuestrea a la frecuencia del dispositivo, aplica volumen con rampas sin chasquidos, atenuación por foco
/// de audio, saturación suave y medición de niveles para el vúmetro.
/// </summary>
/// <remarks>
/// <para><b>Hilos:</b> <see cref="Render"/> se ejecuta en el hilo de tiempo real de la salida (AAudio o Godot)
/// y es Zero-GC. Los métodos de control (<see cref="SetSource"/>, <see cref="Volume"/>…) pueden llamarse desde
/// cualquier hilo: la fuente y su remuestreador se publican juntos en una «ranura» inmutable que el hilo de
/// audio lee una vez por bloque, sin bloqueos.</para>
/// <para><b>Deriva:</b> si la fuente implementa <see cref="IBufferedRadioSource"/>, el ritmo de remuestreo se
/// corrige ±0,2 % para mantener su búfer cerca del nivel objetivo (evita vaciados o desbordes en escuchas largas).</para>
/// </remarks>
public sealed class AudioEngine : IAudioRenderer, IDisposable
{
    /// <summary>Tramas máximas procesadas por iteración interna.</summary>
    private const int ChunkFrames = 2048;

    /// <summary>Margen de tramas de entrada para ratios de remuestreo de hasta 4:1.</summary>
    private const int MaxInputFrames = (ChunkFrames * 4) + 8;

    /// <summary>Periodo de publicación de niveles para el vúmetro (en tramas a 48 kHz ≈ 20 Hz).</summary>
    private const int LevelPeriodFrames = 2400;

    private readonly float[] _input = new float[MaxInputFrames * 2];
    private readonly float[] _resampled = new float[ChunkFrames * 2];
    private SourceSlot? _slot;
    private IAudioOutput? _output;
    private float _targetGain = 1f;
    private float _currentGain;
    private float _duck = 1f;
    private float _volume = 0.8f;
    private bool _muted;
    private float _peakL;
    private float _peakR;
    private int _levelFrames;
    private int _underruns;
    private double _drift = 1.0;
    private bool _disposed;

    /// <summary>Crea el motor con volumen 0,8.</summary>
    public AudioEngine()
    {
        UpdateTargetGain();
    }

    /// <summary>Fuente activa, o <c>null</c>.</summary>
    public IRadioSource? Source => Volatile.Read(ref _slot)?.Source;

    /// <summary>Salida en uso, o <c>null</c> si no se ha arrancado.</summary>
    public IAudioOutput? Output => _output;

    /// <summary>Vaciados del búfer (la fuente no entregó a tiempo) desde el último cambio de fuente.</summary>
    public int Underruns => Volatile.Read(ref _underruns);

    /// <summary>Volumen de usuario en [0, 1] (curva cuadrática percibida como lineal).</summary>
    public float Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(float.IsFinite(value) ? value : 0f, 0f, 1f);
            UpdateTargetGain();
        }
    }

    /// <summary>Silencio (botón Encendido/Silencio de la botonera).</summary>
    public bool Muted
    {
        get => _muted;
        set
        {
            _muted = value;
            UpdateTargetGain();
        }
    }

    /// <summary>Atenuación por pérdida transitoria del foco de audio (p. ej. 0,25 durante una notificación).</summary>
    public float Duck
    {
        get => _duck;
        set
        {
            _duck = Math.Clamp(float.IsFinite(value) ? value : 1f, 0f, 1f);
            UpdateTargetGain();
        }
    }

    /// <summary>Arranca la salida de audio con este motor como productor.</summary>
    /// <param name="output">Salida a usar (AAudio en Android, Godot en escritorio).</param>
    /// <exception cref="ObjectDisposedException">Si el motor está liberado.</exception>
    public void Start(IAudioOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);
        ObjectDisposedException.ThrowIf(_disposed, this);
        Stop();
        _output = output;
        output.Start(this);
    }

    /// <summary>Detiene la salida (la fuente no se detiene).</summary>
    public void Stop()
    {
        IAudioOutput? output = Interlocked.Exchange(ref _output, null);
        output?.Stop();
    }

    /// <summary>
    /// Cambia la fuente activa. Asigna un remuestreador nuevo (llamar fuera del hilo de audio).
    /// La fuente anterior no se detiene ni se libera: es responsabilidad del llamante.
    /// </summary>
    /// <param name="source">Nueva fuente, o <c>null</c> para silencio.</param>
    public void SetSource(IRadioSource? source)
    {
        SourceSlot? slot = null;
        if (source is not null)
        {
            int rate = Math.Clamp(source.SampleRate, 8_000, 192_000);
            int outRate = _output?.SampleRate ?? 48_000;
            slot = new SourceSlot(source, new StreamingResampler(Math.Clamp(source.Channels, 1, 2), rate, outRate));
        }

        _currentGain = 0f; // Entrada en fundido para evitar chasquidos.
        Volatile.Write(ref _underruns, 0);
        _drift = 1.0;
        Volatile.Write(ref _slot, slot);
    }

    /// <inheritdoc />
    public void Render(Span<float> destination, int channels, int sampleRate)
    {
        if (channels <= 0)
        {
            return;
        }

        int totalFrames = destination.Length / channels;
        int done = 0;
        SourceSlot? slot = Volatile.Read(ref _slot);
        while (done < totalFrames)
        {
            int frames = Math.Min(ChunkFrames, totalFrames - done);
            Span<float> dst = destination.Slice(done * channels, frames * channels);
            int produced = slot is null ? 0 : Pull(slot, frames, sampleRate);
            WriteOutput(dst, channels, produced, frames);
            done += frames;
        }
    }

    /// <summary>Libera la salida.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
        Volatile.Write(ref _slot, null);
    }

    private int Pull(SourceSlot slot, int frames, int sampleRate)
    {
        IRadioSource source = slot.Source;
        if (source.State != PlaybackState.Reproduciendo)
        {
            return 0;
        }

        StreamingResampler resampler = slot.Resampler;
        int srcRate = source.SampleRate;
        if (srcRate != resampler.InputRate || sampleRate != resampler.OutputRate)
        {
            if (srcRate < 1_000 || sampleRate < 1_000)
            {
                return 0;
            }

            resampler.SetRates(srcRate, sampleRate);
        }

        if (source is IBufferedRadioSource buffered)
        {
            // Lazo proporcional muy lento: ±0,2 % como máximo.
            double error = buffered.BufferFillRatio - buffered.TargetFillRatio;
            double wanted = 1.0 + Math.Clamp(error * 0.004, -0.002, 0.002);
            _drift += (wanted - _drift) * 0.01;
            resampler.SetDriftCorrection(_drift);
        }

        int srcCh = resampler.Channels;
        int needed = Math.Min(resampler.InputFramesFor(frames), MaxInputFrames);
        int got = needed == 0 ? 0 : source.ReadSamples(_input.AsSpan(0, needed * srcCh)) / srcCh;
        if (got < needed)
        {
            Interlocked.Increment(ref _underruns);
        }

        int produced = resampler.Process(_input.AsSpan(0, got * srcCh), _resampled.AsSpan(0, frames * srcCh));
        if (srcCh == 1)
        {
            // Mono → estéreo in situ, de atrás hacia delante.
            for (int i = produced - 1; i >= 0; i--)
            {
                float s = _resampled[i];
                _resampled[(2 * i) + 1] = s;
                _resampled[2 * i] = s;
            }
        }

        return produced;
    }

    private void WriteOutput(Span<float> dst, int channels, int produced, int frames)
    {
        float target = Volatile.Read(ref _targetGain);
        float gain = _currentGain;
        const float rampStep = 1f / 2048f; // ≈ 43 ms de rampa completa a 48 kHz.
        float peakL = _peakL;
        float peakR = _peakR;
        for (int f = 0; f < frames; f++)
        {
            gain += Math.Clamp(target - gain, -rampStep, rampStep);
            float l = 0f;
            float r = 0f;
            if (f < produced)
            {
                l = DspMath.SoftClip(_resampled[2 * f] * gain);
                r = DspMath.SoftClip(_resampled[(2 * f) + 1] * gain);
            }

            int o = f * channels;
            dst[o] = l;
            if (channels > 1)
            {
                dst[o + 1] = r;
                for (int c = 2; c < channels; c++)
                {
                    dst[o + c] = 0f;
                }
            }

            float al = MathF.Abs(l);
            float ar = MathF.Abs(r);
            if (al > peakL)
            {
                peakL = al;
            }

            if (ar > peakR)
            {
                peakR = ar;
            }
        }

        _currentGain = gain;
        _levelFrames += frames;
        if (_levelFrames >= LevelPeriodFrames)
        {
            EventBus.Post(new AudioLevelEvent(DspMath.AmplitudeToDbfs(peakL), DspMath.AmplitudeToDbfs(peakR)));
            _levelFrames = 0;
            peakL = 0f;
            peakR = 0f;
        }

        _peakL = peakL;
        _peakR = peakR;
    }

    private void UpdateTargetGain()
    {
        float gain = _muted ? 0f : _volume * _volume * _duck;
        Volatile.Write(ref _targetGain, gain);
    }

    /// <summary>Fuente y remuestreador publicados juntos de forma atómica.</summary>
    private sealed class SourceSlot
    {
        public SourceSlot(IRadioSource source, StreamingResampler resampler)
        {
            Source = source;
            Resampler = resampler;
        }

        public IRadioSource Source { get; }

        public StreamingResampler Resampler { get; }
    }
}
