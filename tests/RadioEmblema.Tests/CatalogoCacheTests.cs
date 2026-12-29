using System;
using System.IO;
using System.Linq;
using RadioEmblema.Data;
using Xunit;

namespace RadioEmblema.Tests;

/// <summary>
/// Comprueba que una actualización de la app con direcciones corregidas no queda tapada por la caché de emisoras
/// guardada por una versión anterior (fallo de la 1.1.0: las emisoras de RNE seguían con el servidor antiguo).
/// </summary>
public sealed class CatalogoCacheTests
{
    private static byte[] Embedded => File.ReadAllBytes(TestSupport.PathOf("assets/data/spain_stations.json"));

    [Theory]
    [InlineData("2026.12.19+sync-20261220", "2026.12.22", true)]
    [InlineData("2026.12.19", "2026.12.22", true)]
    [InlineData("2026.12.22+sync-20261223", "2026.12.22", false)]
    [InlineData("2027.01.05+sync-20270106", "2026.12.22", false)]
    [InlineData("desconocida", "2026.12.22", false)]
    [InlineData("", "2026.12.22", false)]
    public void VersionDeCache_SeComparaPorSuCatalogoDeOrigen(string cache, string embedded, bool older)
        => Assert.Equal(older, SpainStationsRepo.IsCacheOlderThan(cache, embedded));

    [Fact]
    public void CacheAntigua_NoTapaLasDireccionesCorregidas_YConservaLasEmisorasSincronizadas()
    {
        var current = new SpainStationsRepo();
        current.LoadEmbedded(Embedded);

        // Caché de una versión anterior: Radio Clásica con el servidor retirado y una emisora añadida por sincronización.
        string oldJson = File.ReadAllText(TestSupport.PathOf("assets/data/spain_stations.json"))
            .Replace("rtvelivestream.rtve.es", "rtvelivestream.akamaized.net", StringComparison.Ordinal);
        var old = new SpainStationsRepo();
        old.LoadEmbedded(System.Text.Encoding.UTF8.GetBytes(oldJson));
        var extra = old.All.ToArray().First(s => s.HasInternetStream);
        var added = new RadioEmblema.Core.Models.Station(
            "sync-emisora-de-prueba", "Emisora Sincronizada De Prueba", extra.Scope, extra.Communities, extra.Provinces,
            extra.Genres, extra.Streams, extra.Frequencies, extra.Website, extra.Network);
        byte[] cache = StationCatalogWriter.SerializeCompressed(old.All.ToArray().Append(added).ToArray(), "2026.12.19+sync-20261220");

        var repo = new SpainStationsRepo();
        repo.LoadWithFallback(cache, Embedded);

        Assert.True(repo.TryGetById("rne-radio-clasica", out var clasica));
        Assert.DoesNotContain(clasica!.Streams, e => e.Url.Host == "rtvelivestream.akamaized.net");
        Assert.Contains(clasica.Streams, e => e.Url.Host == "rtvelivestream.rtve.es");
        Assert.True(repo.TryGetById("sync-emisora-de-prueba", out _));
        Assert.Equal(current.Count + 1, repo.Count);
    }

    [Fact]
    public void CatalogoIntegrado_NoUsaElServidorRetiradoDeRtve()
    {
        var repo = new SpainStationsRepo();
        repo.LoadEmbedded(Embedded);
        Assert.DoesNotContain(repo.All.ToArray(), s => s.Streams.Any(e => e.Url.Host.Equals("rtvelivestream.akamaized.net", StringComparison.OrdinalIgnoreCase)));
        Assert.True(repo.TryGetById("rne-radio-clasica", out var clasica) && clasica!.HasInternetStream);
    }

    [Fact]
    public void Sincronizacion_AnadeDireccionesDeReservaSinDuplicarLaEmisora()
    {
        var repo = new SpainStationsRepo();
        repo.LoadEmbedded(Embedded);
        Assert.True(repo.TryGetById("cadena-ser", out var ser));
        int before = ser!.Streams.Length;
        int count = repo.Count;
        var extra = new RadioEmblema.Core.Models.StreamEndpoint(new Uri("https://reserva.example/ser.mp3"), RadioEmblema.Core.Models.StreamCodec.Mp3, 128);
        var remote = new RadioEmblema.Core.Models.Station(
            "rb-cadena-ser", ser.Name, ser.Scope, ser.Communities, ser.Provinces, ser.Genres,
            System.Collections.Immutable.ImmutableArray.Create(ser.Streams[0], extra), default, null, null);

        Assert.Equal(1, repo.Merge(new[] { remote }, RadioEmblema.Core.Interfaces.CatalogOrigin.Remoto));
        Assert.Equal(count, repo.Count);
        Assert.True(repo.TryGetById("cadena-ser", out var merged));
        Assert.Equal(before + 1, merged!.Streams.Length);
        Assert.Equal(ser.Streams[0].Url, merged.Streams[0].Url);
        Assert.Equal(extra.Url, merged.Streams[^1].Url);

        // Repetir la sincronización no añade nada.
        Assert.Equal(0, repo.Merge(new[] { remote }, RadioEmblema.Core.Interfaces.CatalogOrigin.Remoto));
    }

    [Fact]
    public void Mp4Fragmentado_DatosCorruptos_NoLanzanExcepcionesInesperadas()
    {
        byte[] init = File.ReadAllBytes(TestSupport.PathOf("tests/RadioEmblema.Tests/Media/fmp4_init.mp4"));
        byte[] segment = File.ReadAllBytes(TestSupport.PathOf("tests/RadioEmblema.Tests/Media/fmp4_seg0.m4s"));
        var reader = RadioEmblema.Audio.Streaming.FragmentedMp4Reader.Open(init);
        int size = reader.MeasureOutput(segment);
        Assert.True(size > segment.Length / 2);
        byte[] output = new byte[size];
        Assert.Equal(size, reader.Extract(segment, output));
        Assert.Equal(0xFF, output[0]);
        Assert.Equal(0xF1, output[1]);

        var random = new Random(1234);
        for (int i = 0; i < 400; i++)
        {
            byte[] broken = (byte[])segment.Clone();
            for (int k = 0; k < 8; k++)
            {
                broken[random.Next(Math.Min(broken.Length, 1200))] = (byte)random.Next(256);
            }

            int n = reader.MeasureOutput(broken.AsSpan(0, random.Next(broken.Length)));
            Assert.InRange(n, 0, broken.Length * 8);
            Assert.InRange(reader.Extract(broken, output), 0, output.Length);

            byte[] badInit = (byte[])init.Clone();
            badInit[random.Next(badInit.Length)] = (byte)random.Next(256);
            try
            {
                RadioEmblema.Audio.Streaming.FragmentedMp4Reader.Open(badInit.AsSpan(0, random.Next(badInit.Length + 1)));
            }
            catch (RadioEmblema.Core.Utilities.RadioEmblemaException)
            {
                // Rechazo controlado.
            }
        }
    }
}
