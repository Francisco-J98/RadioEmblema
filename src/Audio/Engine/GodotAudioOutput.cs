#if GODOT
using System;
using System.Threading;
using Godot;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Audio.Engine;

/// <summary>
/// Salida de audio para escritorio y editor basada en <see cref="AudioStreamGenerator"/> de Godot.
/// Debe añadirse al árbol de escena; un hilo propio alimenta el generador.
/// </summary>
/// <remarks>
/// <para><b>Por qué un hilo:</b> antes se alimentaba desde <c>_Process</c>. En Windows el bucle principal se detiene
/// mientras se arrastra o redimensiona la ventana, y cualquier fotograma lento (importar el catálogo, abrir un
/// desplegable) dejaba el generador sin datos: el sonido se cortaba. El hilo alimentador solo usa
/// <see cref="AudioStreamGeneratorPlayback"/>, cuyo búfer interno ya se comparte con el hilo de mezcla de Godot.</para>
/// <para>En Android no se usa; allí se emplea <see cref="AAudioOutput"/>. Zero-GC en régimen: los búferes de trabajo
/// se reservan una vez y se empujan en bloques fijos.</para>
/// </remarks>
public partial class GodotAudioOutput : Node, IAudioOutput
{
    private const int ChunkFrames = 512;
    private const int MixRate = 48_000;
    private const int FeedIntervalMs = 5;

    private readonly float[] _floats = new float[ChunkFrames * 2];
    private readonly Vector2[] _frames = new Vector2[ChunkFrames];
    private AudioStreamPlayer? _player;
    private AudioStreamGeneratorPlayback? _playback;
    private IAudioRenderer? _renderer;
    private Thread? _feeder;
    private volatile bool _running;

    /// <inheritdoc />
    public string OutputName => "AudioStreamGenerator (Godot)";

    /// <inheritdoc />
    public bool IsRunning => _running;

    /// <inheritdoc />
    public int SampleRate => MixRate;

    /// <inheritdoc />
    public int Channels => 2;

    /// <inheritdoc />
    public void Start(IAudioRenderer renderer)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        if (!IsInsideTree())
        {
            throw new InvalidOperationException("GodotAudioOutput debe estar en el árbol de escena antes de iniciarse.");
        }

        Stop();
        _renderer = renderer;
        var generator = new AudioStreamGenerator { MixRate = MixRate, BufferLength = 0.25f };
        _player = new AudioStreamPlayer { Stream = generator, Bus = "Master" };
        AddChild(_player);
        _player.Play();
        _playback = (AudioStreamGeneratorPlayback)_player.GetStreamPlayback();
        _running = true;
        _feeder = new Thread(FeedLoop) { IsBackground = true, Name = "RadioEmblema salida de audio", Priority = ThreadPriority.AboveNormal };
        _feeder.Start();
    }

    /// <inheritdoc />
    public void Stop()
    {
        _running = false;
        Thread? feeder = _feeder;
        _feeder = null;
        if (feeder is not null && feeder != Thread.CurrentThread && !feeder.Join(TimeSpan.FromSeconds(2)))
        {
            AppLog.Warning("El hilo de salida de audio no terminó a tiempo.");
        }

        _playback = null;
        _renderer = null;
        if (_player is not null)
        {
            if (IsInstanceValid(_player))
            {
                _player.Stop();
                _player.QueueFree();
            }

            _player = null;
        }
    }

    /// <inheritdoc />
    public override void _ExitTree() => Stop();

    /// <summary>Empuja al generador tantos bloques completos como admita, cada pocos milisegundos.</summary>
    private void FeedLoop()
    {
        AudioStreamGeneratorPlayback? playback = _playback;
        IAudioRenderer? renderer = _renderer;
        if (playback is null || renderer is null)
        {
            return;
        }

        try
        {
            while (_running)
            {
                int available = playback.GetFramesAvailable();
                while (available >= ChunkFrames && _running)
                {
                    renderer.Render(_floats, 2, MixRate);
                    for (int i = 0; i < ChunkFrames; i++)
                    {
                        _frames[i] = new Vector2(_floats[2 * i], _floats[(2 * i) + 1]);
                    }

                    playback.PushBuffer(_frames);
                    available -= ChunkFrames;
                }

                Thread.Sleep(FeedIntervalMs);
            }
        }
        catch (ObjectDisposedException)
        {
            // El reproductor se liberó durante el cierre.
        }
        catch (Exception ex)
        {
            AppLog.Error("El hilo de salida de audio terminó por un error.", ex);
        }
    }
}
#endif
