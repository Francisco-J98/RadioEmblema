using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using RadioEmblema.Audio.Engine;
using RadioEmblema.Core.Events;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using Xunit;

namespace RadioEmblema.Tests;

/// <summary>
/// Pruebas de estrés con varios hilos: búfer circular SPSC, bus de eventos con productores concurrentes y motor de
/// audio con cambios de fuente mientras el hilo de audio renderiza.
/// </summary>
[Trait("Categoria", "Estres")]
public sealed class ConcurrencyStressTests
{
    [Fact]
    public void RingBuffer_SPSC_DiezMillonesDeMuestras_SinPerdidaNiDesorden()
    {
        const int Total = 10_000_000;
        var ring = new RingBuffer<int>(1 << 12);
        Exception? failure = null;

        var producer = new Thread(() =>
        {
            Span<int> chunk = stackalloc int[257];
            int next = 0;
            while (next < Total)
            {
                int n = Math.Min(chunk.Length, Total - next);
                for (int i = 0; i < n; i++)
                {
                    chunk[i] = next + i;
                }

                int written = 0;
                while (written < n)
                {
                    written += ring.Write(chunk.Slice(written, n - written));
                }

                next += n;
            }
        });

        var consumer = new Thread(() =>
        {
            Span<int> chunk = stackalloc int[311];
            int expected = 0;
            while (expected < Total)
            {
                int read = ring.Read(chunk);
                for (int i = 0; i < read; i++)
                {
                    if (chunk[i] != expected)
                    {
                        failure = new InvalidOperationException($"Esperado {expected}, leído {chunk[i]}.");
                        return;
                    }

                    expected++;
                }
            }
        });

        producer.Start();
        consumer.Start();
        Assert.True(producer.Join(TimeSpan.FromMinutes(2)), "El productor no terminó.");
        Assert.True(consumer.Join(TimeSpan.FromMinutes(2)), "El consumidor no terminó.");
        Assert.Null(failure);
    }

    [Fact]
    public void EventBus_OchoProductores_TodoEntregadoOContabilizado()
    {
        const int Producers = 8;
        const int PerProducer = 50_000;
        long received = 0;
        using EventSubscription sub = EventBus.Subscribe<NowPlayingEvent>((in NowPlayingEvent e) => received++);
        long droppedBefore = EventBus.DroppedCount<NowPlayingEvent>();
        var evt = new NowPlayingEvent("Prueba", SourceKind.Internet);

        using var done = new CountdownEvent(Producers);
        for (int p = 0; p < Producers; p++)
        {
            new Thread(() =>
            {
                for (int i = 0; i < PerProducer; i++)
                {
                    EventBus.Post(evt);
                    if ((i & 255) == 0)
                    {
                        Thread.Yield();
                    }
                }

                done.Signal();
            }) { IsBackground = true }.Start();
        }

        var clock = Stopwatch.StartNew();
        while (!done.IsSet && clock.Elapsed < TimeSpan.FromMinutes(1))
        {
            EventBus.DispatchPending(int.MaxValue);
        }

        EventBus.DispatchPending(int.MaxValue);
        Assert.True(done.IsSet, "Los productores no terminaron a tiempo.");
        long dropped = EventBus.DroppedCount<NowPlayingEvent>() - droppedBefore;
        Assert.Equal((long)Producers * PerProducer, received + dropped);
        Assert.True(received > 0);
    }

    [Fact]
    public void AudioEngine_CambioDeFuenteMientrasRenderiza_SinExcepcionesNiBasura()
    {
        using var engine = new AudioEngine();
        int[] rates = [8_000, 22_050, 32_000, 44_100, 48_000, 96_000];
        var sources = new ToneSource[rates.Length * 2];
        for (int i = 0; i < sources.Length; i++)
        {
            sources[i] = new ToneSource(rates[i % rates.Length], 1 + (i & 1));
        }

        engine.SetSource(sources[0]);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        Exception? renderFailure = null;
        long renderAllocated = -1;
        long blocks = 0;
        bool nonFinite = false;

        var audioThread = new Thread(() =>
        {
            try
            {
                float[] block = new float[2 * 256];
                for (int i = 0; i < 100; i++)
                {
                    // Calentamiento: la primera publicación de niveles crea la cola de ese tipo de evento (una vez).
                    engine.Render(block, 2, 48_000);
                }

                long before = GC.GetAllocatedBytesForCurrentThread();
                while (!stop.IsCancellationRequested)
                {
                    engine.Render(block, 2, 48_000);
                    for (int i = 0; i < block.Length; i++)
                    {
                        if (!float.IsFinite(block[i]) || Math.Abs(block[i]) > 1.0001f)
                        {
                            nonFinite = true;
                        }
                    }

                    blocks++;
                }

                renderAllocated = GC.GetAllocatedBytesForCurrentThread() - before;
            }
            catch (Exception ex)
            {
                renderFailure = ex;
            }
        }) { Priority = ThreadPriority.AboveNormal };
        audioThread.Start();

        var random = new Random(1234);
        int switches = 0;
        while (!stop.IsCancellationRequested)
        {
            engine.SetSource(random.Next(10) == 0 ? null : sources[random.Next(sources.Length)]);
            engine.Volume = (float)random.NextDouble();
            engine.Muted = random.Next(8) == 0;
            engine.Duck = random.Next(4) == 0 ? 0.2f : 1f;
            switches++;
            Thread.Sleep(random.Next(0, 3));
        }

        Assert.True(audioThread.Join(TimeSpan.FromSeconds(10)));
        Assert.Null(renderFailure);
        Assert.False(nonFinite, "El motor produjo muestras no finitas o fuera de [-1, 1].");
        Assert.True(switches > 500, $"Solo {switches} cambios de fuente.");
        Assert.True(blocks > 10_000, $"Solo {blocks} bloques renderizados.");
        Assert.Equal(0, renderAllocated);
    }
}
