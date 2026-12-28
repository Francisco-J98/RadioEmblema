using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RadioEmblema.Audio.Engine;
using RadioEmblema.Core.Events;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Data;
using RadioEmblema.Hardware;
using RadioEmblema.UI.Presentation;
using Xunit;

namespace RadioEmblema.Tests;

/// <summary>
/// Estrés del presentador: miles de órdenes aleatorias del usuario intercaladas con órdenes multimedia que llegan
/// desde otro hilo (como hace el servicio de Android) y con el reloj del bucle principal.
/// </summary>
[Trait("Categoria", "Estres")]
public sealed class RadioControllerStressTests
{
    private sealed class FakeInternet : IPausableRadioSource
    {
        private int _state;
        public int Starts;

        public SourceKind Kind => SourceKind.Internet;

        public PlaybackState State => (PlaybackState)Volatile.Read(ref _state);

        public int SampleRate => 48_000;

        public int Channels => 2;

        public bool CanTune(in TuneRequest request) => request.Station is { HasInternetStream: true };

        public async Task StartAsync(TuneRequest request, CancellationToken cancellationToken)
        {
            await Task.Delay(Random.Shared.Next(0, 4), cancellationToken).ConfigureAwait(false);
            Interlocked.Increment(ref Starts);
            Set(PlaybackState.Reproduciendo);
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            Set(PlaybackState.Detenido);
            return Task.CompletedTask;
        }

        public int ReadSamples(Span<float> destination)
        {
            destination.Clear();
            return destination.Length;
        }

        public void Pause() => Set(PlaybackState.Pausado);

        public void Resume() => Set(PlaybackState.Reproduciendo);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private void Set(PlaybackState state)
        {
            var previous = (PlaybackState)Interlocked.Exchange(ref _state, (int)state);
            EventBus.Post(new PlaybackStateChangedEvent(previous, state, SourceKind.Internet));
        }
    }

    private sealed class NoUsb : IUsbReceiverProvider
    {
        public bool IsSupported => false;

        public string UnavailableReason => "El modo USB solo está disponible en la app de Android.";

        public Task<UsbReceiver> OpenFirstAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task CloseAsync(UsbReceiver receiver) => Task.CompletedTask;
    }

    [Fact]
    public async Task Presentador_DiezMilOrdenesAleatorias_EstadoCoherente()
    {
        string dir = TestSupport.NewTempDir();
        var settings = new SettingsManager(dir);
        settings.Load();
        var repo = new SpainStationsRepo();
        repo.LoadEmbedded(File.ReadAllBytes(TestSupport.PathOf("assets/data/spain_stations.json")));
        var favorites = new FavoritesStore(settings);
        using var engine = new AudioEngine();
        var internet = new FakeInternet();
        var controller = new RadioController(repo, settings, favorites, engine, () => internet, new NoUsb());
        var stations = new List<Station>();
        foreach (Station s in repo.All)
        {
            stations.Add(s);
        }

        // Órdenes multimedia desde otro hilo, como las del servicio en primer plano de Android.
        using var stop = new CancellationTokenSource();
        var media = Task.Run(async () =>
        {
            var random = new Random(99);
            while (!stop.IsCancellationRequested)
            {
                EventBus.Post(new MediaCommandEvent((MediaCommand)random.Next(0, 5)));
                await Task.Delay(random.Next(1, 5)).ConfigureAwait(false);
            }
        });

        var rng = new Random(7);
        double now = 0;
        for (int i = 0; i < 10_000; i++)
        {
            switch (rng.Next(16))
            {
                case 0: controller.PlayStation(stations[rng.Next(stations.Count)]); break;
                case 1: controller.TogglePower(); break;
                case 2: controller.TogglePlayPause(); break;
                case 3: controller.ToggleMute(); break;
                case 4: controller.SetVolume((float)(rng.NextDouble() * 1.4 - 0.2)); break;
                case 5: controller.ToggleBand(); break;
                case 6: controller.FineTune(rng.Next(-30, 31)); break;
                case 7: controller.TuneTo(controller.Band == RadioBand.FM ? Frequency.FromKilohertz(rng.Next(80_000, 115_000)) : Frequency.FromKilohertz(rng.Next(400, 2_000)), rng.Next(2) == 0); break;
                case 8: controller.Scan(rng.Next(2) == 0 ? 1 : -1); break;
                case 9: controller.Next(); break;
                case 10: controller.Previous(); break;
                case 11: controller.ToggleMode(); break;
                case 12: controller.SetProvince((Province)rng.Next(1, 53)); break;
                case 13: controller.ToggleFavorite(); break;
                case 14: controller.ToggleFavorite(stations[rng.Next(stations.Count)]); break;
                default: controller.Pause(); controller.Resume(); break;
            }

            now += rng.NextDouble() * 0.2;
            EventBus.DispatchPending();
            controller.Update(now);
            if ((i & 63) == 0)
            {
                await Task.Delay(1);
            }

            FrequencyBand band = controller.Band == RadioBand.FM ? FrequencyBand.FM : FrequencyBand.AM;
            Assert.True(band.Contains(controller.Frequency), $"Orden {i}: frecuencia {controller.Frequency} fuera de banda.");
            Assert.InRange(controller.Volume, 0f, 1f);
        }

        stop.Cancel();
        await media;
        EventBus.DispatchPending(int.MaxValue);
        Task dispose = controller.DisposeAsync().AsTask();
        Assert.Same(dispose, await Task.WhenAny(dispose, Task.Delay(TimeSpan.FromSeconds(10))));
        await dispose;
        Assert.True(settings.Save());
        UserSettings reloaded = new SettingsManager(dir).Load();
        Assert.InRange(reloaded.Volume, 0f, 1f);
        Assert.True(reloaded.Favorites.Length <= UserSettings.MaxFavorites);
    }
}
