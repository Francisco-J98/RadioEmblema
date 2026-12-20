using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace RadioEmblema.Tests;

/// <summary>Utilidades compartidas por las pruebas.</summary>
internal static class TestSupport
{
    private static readonly Lazy<string> RootPath = new(() =>
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir, "project.godot")))
            {
                return dir;
            }

            dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar));
        }

        throw new DirectoryNotFoundException("No se encontró project.godot por encima de " + AppContext.BaseDirectory);
    });

    /// <summary>Raíz del proyecto Godot.</summary>
    public static string Root => RootPath.Value;

    /// <summary>Ruta absoluta de un archivo del proyecto.</summary>
    public static string PathOf(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Crea un directorio temporal único.</summary>
    public static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "radioemblema-pruebas", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>
    /// Bytes asignados en el hilo actual por <paramref name="action"/>, tras una ejecución previa de calentamiento
    /// (compilación JIT, inicialización estática).
    /// </summary>
    public static long AllocatedBy(Action action, int iterations = 1)
    {
        action();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < iterations; i++)
        {
            action();
        }

        return GC.GetAllocatedBytesForCurrentThread() - before;
    }
}

/// <summary>Fuente sintética: tono senoidal estéreo a una frecuencia de muestreo dada. Zero-GC.</summary>
internal sealed class ToneSource : IRadioSource
{
    private readonly double _step;
    private double _phase;
    private int _state = (int)PlaybackState.Reproduciendo;

    public ToneSource(int sampleRate, int channels, double frequencyHz = 440)
    {
        SampleRate = sampleRate;
        Channels = channels;
        _step = 2 * Math.PI * frequencyHz / sampleRate;
    }

    public SourceKind Kind => SourceKind.Internet;

    public PlaybackState State => (PlaybackState)Volatile.Read(ref _state);

    public int SampleRate { get; }

    public int Channels { get; }

    public long SamplesRead;

    public bool CanTune(in TuneRequest request) => true;

    public Task StartAsync(TuneRequest request, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Volatile.Write(ref _state, (int)PlaybackState.Detenido);
        return Task.CompletedTask;
    }

    public int ReadSamples(Span<float> destination)
    {
        int frames = destination.Length / Channels;
        for (int f = 0; f < frames; f++)
        {
            float v = (float)(0.5 * Math.Sin(_phase));
            _phase += _step;
            if (_phase > 2 * Math.PI)
            {
                _phase -= 2 * Math.PI;
            }

            for (int c = 0; c < Channels; c++)
            {
                destination[f * Channels + c] = v;
            }
        }

        Interlocked.Add(ref SamplesRead, frames * Channels);
        return frames * Channels;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
