using System;
using System.IO;
using System.Linq;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Data;
using Xunit;

namespace RadioEmblema.Tests;

/// <summary>
/// Buscador por lugar y frecuencias locales de la 1.1.3: el campo «emisora, cadena o ciudad» busca también por ciudad,
/// provincia y comunidad, y el dial tiene marcas en las capitales cubiertas, no solo en Madrid y Barcelona.
/// </summary>
public sealed class BusquedaGeograficaTests
{
    private static SpainStationsRepo Load()
    {
        var repo = new SpainStationsRepo();
        repo.LoadEmbedded(File.ReadAllBytes(TestSupport.PathOf("assets/data/spain_stations.json")));
        return repo;
    }

    private static string[] Search(SpainStationsRepo repo, string text)
    {
        var results = new int[256];
        int n = repo.Search(text, StationQuery.All, results);
        return results.Take(n).Select(i => repo[i].Id).ToArray();
    }

    [Theory]
    [InlineData("sevilla", "canal-sur-radio")] // Provincia de una autonómica.
    [InlineData("SEVILLA", "radio-sevilla-ser")] // Por nombre, sin distinguir mayúsculas.
    [InlineData("andalucía", "canal-fiesta-radio")] // Comunidad autónoma, con tilde.
    [InlineData("zaragoza", "aragon-radio")]
    [InlineData("bilbao", "radio-euskadi")] // Localidad de una frecuencia.
    [InlineData("coruña", "radio-galega")]
    [InlineData("vigo", "cope")] // Nacional con frecuencia conocida en la ciudad.
    [InlineData("ceuta", "radio-ceuta-ser")]
    [InlineData("melilla", "radio-melilla-ser")]
    [InlineData("tenerife", "canarias-radio")]
    public void BuscarPorLugar_EncuentraLasEmisorasDeEseLugar(string text, string expectedId)
        => Assert.Contains(expectedId, Search(Load(), text));

    [Fact]
    public void LasCoincidenciasPorNombre_VanAntesQueLasDeLugar()
    {
        string[] ids = Search(Load(), "madrid");
        int byName = Array.IndexOf(ids, "onda-madrid");
        int byPlace = Array.IndexOf(ids, "rock-fm"); // Solo coincide por su frecuencia en Madrid.
        Assert.True(byName >= 0 && byPlace > byName, "«Onda Madrid» debe salir antes que las emisoras que solo emiten en Madrid.");
        Assert.Equal(ids.Length, ids.Distinct().Count());
    }

    [Fact]
    public void UnLugar_NoDevuelveEmisorasDeOtraComunidad()
    {
        string[] ids = Search(Load(), "sevilla");
        Assert.DoesNotContain("catalunya-radio", ids);
        Assert.DoesNotContain("onda-madrid", ids);
        Assert.DoesNotContain("radio-euskadi", ids);
    }

    [Fact]
    public void LaClaveDeLugar_NoCambiaLaClaveQueIdentificaALaEmisora()
    {
        SpainStationsRepo repo = Load();
        Assert.True(repo.TryGetById("canal-sur-radio", out Station? station));
        Assert.Equal("canal sur radio rtva", station!.SearchKey);
        Assert.Contains("sevilla", station.PlaceKey, StringComparison.Ordinal);
        Assert.Contains("andalucia", station.PlaceKey, StringComparison.Ordinal);
    }

    [Fact]
    public void BuscarPorLugar_NoAsignaMemoria()
    {
        SpainStationsRepo repo = Load();
        var results = new int[256];
        repo.Search("valencia", StationQuery.All, results);
        long bytes = TestSupport.AllocatedBy(() => repo.Search("valencia", StationQuery.All, results), 200);
        Assert.Equal(0, bytes);
    }

    [Theory]
    [InlineData(Province.Sevilla)]
    [InlineData(Province.Valencia)]
    [InlineData(Province.Zaragoza)]
    [InlineData(Province.Bizkaia)]
    [InlineData(Province.ACoruna)]
    [InlineData(Province.LasPalmas)]
    [InlineData(Province.SantaCruzDeTenerife)]
    [InlineData(Province.IllesBalears)]
    [InlineData(Province.Madrid)]
    [InlineData(Province.Barcelona)]
    public void ElDial_TieneMarcasDeFmEnLasCapitalesCubiertas(Province province)
    {
        var marks = new DialMark[256];
        int n = Load().CollectDialMarks(RadioBand.FM, province, marks);
        Assert.True(n >= 10, $"Se esperaban al menos 10 marcas de FM y hay {n}.");
        for (int i = 1; i < n; i++)
        {
            Assert.True(marks[i].Frequency.Hertz >= marks[i - 1].Frequency.Hertz);
        }
    }

    [Fact]
    public void LasFrecuencias_EstanDentroDeSuBanda_YSinRepetirEnLaMismaProvincia()
    {
        foreach (Station s in Load().All.ToArray())
        {
            foreach (TerrestrialFrequency f in s.Frequencies)
            {
                long khz = f.Frequency.Hertz / 1000;
                Assert.True(f.Band == RadioBand.FM ? khz is >= 87_500 and <= 108_000 : khz is >= 522 and <= 1_611, $"{s.Id}: {khz} kHz fuera de banda.");
            }

            Assert.Equal(s.Frequencies.Length, s.Frequencies.Select(f => (f.Band, f.Frequency.Hertz, f.Province)).Distinct().Count());
        }
    }

    [Fact]
    public void OndaMadrid_TraeSuDireccionOficialEnElCatalogoIntegrado()
    {
        Assert.True(Load().TryGetById("onda-madrid", out Station? station));
        Assert.True(station!.HasInternetStream);
        Assert.Equal("live.telemadrid.cross-media.es", station.Streams[0].Url.Host);
        Assert.Equal(StreamCodec.Hls, station.Streams[0].Codec);
    }
}
