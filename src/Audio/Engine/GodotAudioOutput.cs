#if GODOT
using System;
using Godot;
using RadioEmblema.Core.Interfaces;

namespace RadioEmblema.Audio.Engine;

/// <summary>
/// Salida de audio para escritorio y editor basada en <see cref="AudioStreamGenerator"/> de Godot.
/// Debe añadirse al árbol de escena; se alimenta en <see cref="_Process"/> desde el hilo principal.
/// </summary>
/// <remarks>
/// En Android no se usa porque Godot detiene <c>_Process</c> en segundo plano; allí se emplea
/// <see cref="AAudioOutput"/>. Zero-GC: los búferes de trabajo se reservan una vez y se empujan en bloques fijos.
/// </remarks>
public partial class GodotAudioOutput : Node, IAudioOutput
{
    private const int ChunkFrames = 512;
    private const int MixRate = 48_000;

    private readonly float[] _floats = new float[ChunkFrames * 2];
    private readonly Vector2[] _frames = new Vector2[ChunkFrames];
    private AudioStreamPlayer? _player;
    private AudioStreamGeneratorPlayback? _playback;
    private IAudioRenderer? _renderer;

    /// <inheritdoc />
    public string OutputName => "AudioStreamGenerator (Godot)";

    /// <inheritdoc />
    public bool IsRunning => _playback is not null;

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
        var generator = new AudioStreamGenerator { MixRate = MixRate, BufferLength = 0.3f };
        _player = new AudioStreamPlayer { Stream = generator, Bus = "Master" };
        AddChild(_player);
        _player.Play();
        _playback = (AudioStreamGeneratorPlayback)_player.GetStreamPlayback();
    }

    /// <inheritdoc />
    public void Stop()
    {
        _playback = null;
        _renderer = null;
        if (_player is not null)
        {
            _player.Stop();
            _player.QueueFree();
            _player = null;
        }
    }

    /// <summary>Empuja tantos bloques completos como admita el generador.</summary>
    /// <param name="delta">Tiempo del fotograma (no usado).</param>
    public override void _Process(double delta)
    {
        if (_playback is null || _renderer is null)
        {
            return;
        }

        int available = _playback.GetFramesAvailable();
        while (available >= ChunkFrames)
        {
            _renderer.Render(_floats, 2, MixRate);
            for (int i = 0; i < ChunkFrames; i++)
            {
                _frames[i] = new Vector2(_floats[2 * i], _floats[(2 * i) + 1]);
            }

            _playback.PushBuffer(_frames);
            available -= ChunkFrames;
        }
    }

    /// <inheritdoc />
    public override void _ExitTree() => Stop();
}
#endif
