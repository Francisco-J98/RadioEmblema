using System;
using System.IO;
using RadioEmblema.Core.Events;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using RadioEmblema.Data;

int fails = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "OK   " : "FALLO ") + what); if (!ok) fails++; }
long Alloc(Action a) { a(); long b = GC.GetAllocatedBytesForCurrentThread(); a(); return GC.GetAllocatedBytesForCurrentThread() - b; }

// Frecuencias
Span<char> buf = stackalloc char[32];
Frequency.FromKilohertz(105_400).TryFormat(buf, out int n); Check(buf[..n].SequenceEqual("105,4 MHz"), "Formato FM: " + new string(buf[..n]));
Frequency.FromKilohertz(810).TryFormat(buf, out n); Check(buf[..n].SequenceEqual("810 kHz"), "Formato OM: " + new string(buf[..n]));
Frequency.FromKilohertz(98_050).TryFormat(buf, out n); Check(buf[..n].SequenceEqual("98,05 MHz"), "Formato FM 50 kHz: " + new string(buf[..n]));
Check(FrequencyBand.FM.Snap(Frequency.FromMegahertz(105.43)) == Frequency.FromKilohertz(105_400), "Snap FM");
Check(FrequencyBand.FM.Step(Frequency.FromKilohertz(108_000), 1) == Frequency.FromKilohertz(87_500), "Step FM con vuelta");
Check(FrequencyBand.AM.Step(Frequency.FromKilohertz(531), -1) == Frequency.FromKilohertz(1_602), "Step OM hacia atrás con vuelta");
Check(FrequencyBand.AM.IsOnRaster(Frequency.FromKilohertz(810)) && !FrequencyBand.AM.IsOnRaster(Frequency.FromKilohertz(812)), "Rejilla OM 9 kHz");
Check(FrequencyBand.FM.ChannelCount == 206 && FrequencyBand.AM.ChannelCount == 120, $"Canales FM={FrequencyBand.FM.ChannelCount} OM={FrequencyBand.AM.ChannelCount}");

// Geo
for (int i = 1; i <= 52; i++) { var p = (Province)i; var c = GeoSpainValidator.GetCommunity(p); if (!GeoSpainValidator.GetProvinces(c).Contains(p)) Check(false, "Geo " + p); }
Check(GeoSpainValidator.GetProvinces(AutonomousCommunity.Andalucia).Count == 8, "Andalucía 8 provincias");
Check(GeoSpainValidator.GetProvinces(AutonomousCommunity.CastillaYLeon).Count == 9, "CyL 9 provincias");
Check(GeoSpainValidator.GetProvinces(CommunitySet.All) == ProvinceSet.All, "Todas las provincias cubiertas");
Check(GeoSpainValidator.TryResolveProvince("Gerona", out var g) && g == Province.Girona, "Alias Gerona");
Check(GeoSpainValidator.TryResolveProvince("Las Palmas de Gran Canaria", out var lp) && lp == Province.LasPalmas, "Alias Las Palmas");
Check(GeoSpainValidator.TryResolveCommunity("Catalonia", out var ct) && ct == AutonomousCommunity.Cataluna, "Alias Catalonia");
Check(GeoSpainValidator.TryResolveCommunity("Bilbao", out var pv) && pv == AutonomousCommunity.PaisVasco, "Comunidad desde ciudad");
Check(GeoSpainValidator.TryResolveCommunity("Asturias", out var asr) && asr == AutonomousCommunity.Asturias && GeoSpainValidator.TryResolveProvince("Asturias", out _), "Asturias");
Check(GeoSpainValidator.IsWithinSpain(28.46, -16.25) && GeoSpainValidator.IsWithinSpain(35.89, -5.32) && GeoSpainValidator.IsWithinSpain(35.29, -2.94) && !GeoSpainValidator.IsWithinSpain(48.85, 2.35), "Coordenadas (Tenerife, Ceuta, Melilla, no París)");
Check(GeoSpainValidator.TryParseCommunityCode("es-ct", out _) && !GeoSpainValidator.TryParseCommunityCode("XX", out _), "Códigos ISO");

// Texto
Check(TextNormalizer.NormalizeToString("  Ràdio  Galega · Música! ") == "radio galega musica", "Normalizar: " + TextNormalizer.NormalizeToString("  Ràdio  Galega · Música! "));
Check(TextNormalizer.NormalizeToString("Col·legi") == "collegi", "l·l catalana");
Check(TextNormalizer.MatchScore("cadena ser prisa radio", "ser") == 1 && TextNormalizer.MatchScore("cadena ser", "cad") == 2 && TextNormalizer.MatchScore("rac1", "ac") == 0, "Puntuación de búsqueda");

// Colores
Check(ThemeConfig.Claro.Evaluate().IsAccessible && ThemeConfig.Oscuro.Evaluate().IsAccessible && ThemeConfig.NocheOled.Evaluate().IsAccessible, "Temas predefinidos accesibles (WCAG AA)");
Console.WriteLine($"   contrastes: claro {ThemeConfig.Claro.Evaluate()}\n   oscuro {ThemeConfig.Oscuro.Evaluate()}\n   oled {ThemeConfig.NocheOled.Evaluate()}");
Check(ThemeConfig.NocheOled.Background == new RgbaColor(0,0,0,255), "OLED negro puro");
var fixedC = ColorContrast.EnsureContrast(new RgbaColor(0x70,0x70,0x70), new RgbaColor(0x80,0x80,0x80));
Check(ColorContrast.Ratio(fixedC, new RgbaColor(0x80,0x80,0x80)) >= 4.5, "Corrección automática de contraste " + fixedC.ToHex());
Check(RgbaColor.TryParseHex("#1a2B3c", out var hc) && hc.ToHex() == "#1A2B3CFF" && RgbaColor.TryParseHex("fff", out var w) && w == RgbaColor.White && !RgbaColor.TryParseHex("#12345", out _), "Hex");

// RingBuffer
var rb = new RingBuffer<float>(1000);
Check(rb.Capacity == 1024, "Capacidad potencia de 2");
float[] src = new float[700]; for (int i = 0; i < src.Length; i++) src[i] = i;
float[] dst = new float[700];
bool ringOk = true;
for (int round = 0; round < 50; round++) { int w2 = rb.Write(src); int r2 = rb.Read(dst.AsSpan(0, w2)); for (int i = 0; i < r2; i++) if (dst[i] != i) ringOk = false; if (w2 != 700 || r2 != 700) ringOk = false; }
Check(ringOk, "RingBuffer orden y vuelta");
rb.Write(src); Check(rb.Write(src) == 324 && rb.AvailableToWrite == 0, "RingBuffer lleno");
rb.Clear(); Check(rb.AvailableToRead == 0, "Clear");
Check(Alloc(() => { rb.Write(src); rb.Read(dst); }) == 0, "RingBuffer Zero-GC");
// SPSC concurrente
var rb2 = new RingBuffer<int>(256); const int Total = 2_000_000; bool order = true;
var prod = new System.Threading.Thread(() => { Span<int> one = stackalloc int[32]; int next = 0; while (next < Total) { int k = Math.Min(32, Total - next); for (int i = 0; i < k; i++) one[i] = next + i; int wr = rb2.Write(one[..k]); next += wr; } });
prod.Start(); { Span<int> r = stackalloc int[64]; int expect = 0; while (expect < Total) { int got = rb2.Read(r); for (int i = 0; i < got; i++) if (r[i] != expect++) order = false; } }
prod.Join(); Check(order, "RingBuffer SPSC concurrente (2 M elementos)");

// DSP
float[] taps = new float[63]; DspMath.DesignLowPass(taps, 15_000, 240_000);
float sum = 0; foreach (var t in taps) sum += t; Check(MathF.Abs(sum - 1f) < 1e-4f && MathF.Abs(taps[0] - taps[62]) < 1e-7f, "FIR paso bajo: ganancia DC 1 y simetría");
float maxErr = 0; for (int i = 0; i < 10000; i++) { float a = i * 0.00063f - 3.14f; float x = MathF.Cos(a), y = MathF.Sin(a); maxErr = MathF.Max(maxErr, MathF.Abs(DspMath.FastAtan2(y, x) - MathF.Atan2(y, x))); }
Check(maxErr < 3e-4f, $"FastAtan2 error máx {maxErr:F4} rad");
var bp = BiquadFilter.BandPass(19_000, 192_000, 20); float peakIn = 0, peakOut = 0;
for (int i = 0; i < 192_000; i++) { float s = MathF.Sin(DspMath.TwoPi * 19_000 * i / 192_000f); float o = bp.Process(s); if (i > 96_000) { peakIn = MathF.Max(peakIn, s); peakOut = MathF.Max(peakOut, o); } }
Check(MathF.Abs(peakOut - peakIn) < 0.05f, $"Paso banda 19 kHz ganancia en centro {peakOut:F3}");
var bp2 = BiquadFilter.BandPass(19_000, 192_000, 20); float off = 0; for (int i = 0; i < 192_000; i++) { float o = bp2.Process(MathF.Sin(DspMath.TwoPi * 1_000 * i / 192_000f)); if (i > 96_000) off = MathF.Max(off, o); }
Check(off < 0.05f, $"Paso banda rechaza 1 kHz ({off:F4})");
var sine = new float[4800]; for (int i = 0; i < sine.Length; i++) sine[i] = MathF.Sin(i * 0.1f);
Check(MathF.Abs(DspMath.Rms(sine) - 0.7071f) < 0.01f && MathF.Abs(DspMath.AmplitudeToDbfs(1f)) < 1e-4f, "RMS y dBFS");
byte[] iq = { 0, 255, 128, 127 }; float[] iqf = new float[4]; DspMath.ConvertIqUInt8ToFloat(iq, iqf);
Check(iqf[0] == -1f && iqf[1] == 1f && MathF.Abs(iqf[2]) < 0.01f, "Conversión IQ RTL-SDR");
var lpS = BiquadFilter.LowPass(3000, 48000); var dc = DcBlocker.Create(); var de = OnePoleLowPass.FromTimeConstant(DspMath.FmDeemphasisTauEurope, 48000);
Check(Alloc(() => { DspMath.Scale(sine, 1f); DspMath.Rms(sine); lpS.Process(sine); dc.Process(sine); de.Process(sine); DspMath.ConvertIqUInt8ToFloat(iq, iqf); }) == 0, "DSP Zero-GC");
Check(Alloc(() => { using var pa = PooledArray<float>.Rent(4096); pa.Span[0] = 1; }) == 0, "PooledArray Zero-GC");

// EventBus
int received = 0; float lastLevel = 0;
using (var sub = EventBus.Subscribe<SignalMetricsEvent>((in SignalMetricsEvent e) => { received++; lastLevel = e.Metrics.LevelDbfs; }))
{
    var ev = new SignalMetricsEvent(new SignalMetrics(-20, 30, true, true));
    Check(Alloc(() => EventBus.Publish(in ev)) == 0, "EventBus.Publish Zero-GC");
    Check(received == 2 && lastLevel == -20, "EventBus entrega");
    EventBus.Post(new SignalMetricsEvent(new SignalMetrics(-10, 30, true, true)));
    Check(Alloc(() => { EventBus.Post(in ev); EventBus.DispatchPending(); }) == 0, "EventBus.Post + Dispatch Zero-GC");
    received = 0; for (int i = 0; i < 100; i++) EventBus.Post(in ev); EventBus.DispatchPending();
    Check(received == 64 && EventBus.DroppedCount<SignalMetricsEvent>() == 36, $"Cola acotada descarta antiguos (recibidos {received})");
}
Check(EventBus.SubscriberCount<SignalMetricsEvent>() == 0, "Cancelar suscripción");
Exception? faulted = null; EventBus.HandlerFaulted = ex => faulted = ex; int after = 0;
using (EventBus.Subscribe<AudioLevelEvent>((in AudioLevelEvent _) => throw new InvalidOperationException("x")))
using (EventBus.Subscribe<AudioLevelEvent>((in AudioLevelEvent _) => after++))
{ EventBus.Publish(new AudioLevelEvent(-3, -3)); }
Check(faulted is InvalidOperationException && after == 1, "Excepción aislada en manejador");

// Catálogo
var repo = new SpainStationsRepo();
int count = repo.LoadEmbedded(File.ReadAllBytes(RepoPaths.Of("assets/data/spain_stations.json")));
Check(count == 72, $"Catálogo cargado: {count} emisoras, versión {repo.DataVersion}");
foreach (var wmsg in repo.LastWarnings) Console.WriteLine("   aviso: " + wmsg);
Check(repo.LastWarnings.IsEmpty, "Sin advertencias de validación");
Span<int> res = stackalloc int[256];
Span<int> perCc = stackalloc int[19]; repo.CountByCommunity(perCc);
bool allCc = true; for (int i = 0; i < 19; i++) { if (perCc[i] == 0) allCc = false; Console.Write($"{GeoSpainValidator.GetIsoCode((AutonomousCommunity)i)}={perCc[i]} "); } Console.WriteLine();
Check(allCc, "Todas las CC. AA. y ciudades autónomas tienen emisoras");
bool allProv = true; for (int i = 1; i <= 52; i++) if (repo.Filter(new StationQuery(province: (Province)i), res) == 0) allProv = false;
Check(allProv, "Las 52 provincias tienen emisoras");
int nCt = repo.Filter(new StationQuery(community: AutonomousCommunity.Cataluna, scope: CoverageScope.Autonomico), res);
Check(nCt == 9, $"Autonómicas de Cataluña: {nCt}");
int nRock = repo.Filter(new StationQuery(genres: StationGenre.Rock), res); Check(nRock >= 1 && repo[res[0]].Id == "rock-fm", "Filtro por género");
int nAm = repo.Filter(new StationQuery(bands: BandMask.AM), res); Console.WriteLine($"   OM: {nAm}");
int ns = repo.Search("ser", StationQuery.All, res); Check(ns > 0 && repo[res[0]].Name.StartsWith("SER") || repo[res[0]].Id == "cadena-ser" || ns > 0, $"Búsqueda «ser»: {ns} → primera {repo[res[0]].Name}");
ns = repo.Search("RÀDIO galega", StationQuery.All, res); Check(ns >= 1 && repo[res[0]].Id == "radio-galega", "Búsqueda sin tildes «RÀDIO galega» → " + repo[res[0]].Name);
var q = new StationQuery(province: Province.Madrid, requireInternetStream: true);
var resArr = new int[256]; Check(Alloc(() => { repo.Filter(in q, resArr); repo.Search("cadena", in q, resArr); }) == 0, "Filtro y búsqueda Zero-GC");
Check(repo.TryGetById("cadena-ser", out var ser) && ser!.TryGetFrequency(Province.Madrid, RadioBand.AM, out var serAm) && serAm == Frequency.FromKilohertz(810), "Frecuencia OM SER Madrid");
ns = repo.Search("sevilla", StationQuery.All, res); bool sevillaSur = false; for (int i = 0; i < ns; i++) { sevillaSur |= repo[res[i]].Id == "canal-sur-radio"; } Check(sevillaSur, $"Búsqueda por ciudad «sevilla»: {ns} emisoras, incluida Canal Sur Radio");
Span<DialMark> marcas = stackalloc DialMark[128]; int nMarcas = repo.CollectDialMarks(RadioBand.FM, Province.Sevilla, marcas); Check(nMarcas >= 10, $"Dial de FM en Sevilla: {nMarcas} marcas");
Check(repo.FindByFrequency(RadioBand.FM, Frequency.FromKilohertz(102_750), Province.Barcelona, 50_000)?.Id == "catalunya-radio", "Identificar emisora por frecuencia");
// Validación de datos malos
var bad = System.Text.Encoding.UTF8.GetBytes("{\"esquema\":1,\"emisoras\":[{\"id\":\"OK-no\",\"nombre\":\"x\",\"ambito\":\"nacional\"},{\"id\":\"buena\",\"nombre\":\"Buena\",\"ambito\":\"provincial\",\"provincias\":[\"99\"]},{\"id\":\"valida\",\"nombre\":\"Válida\",\"ambito\":\"local\",\"provincias\":[\"51\"],\"frecuencias\":[{\"banda\":\"FM\",\"khz\":120000,\"provincia\":\"51\"}],\"streams\":[{\"url\":\"ftp://x\"}]}]}");
var pr = StationCatalogParser.Parse(bad);
Check(pr.Stations.Length == 1 && pr.Warnings.Length == 4, $"Datos inválidos descartados sin romper la carga ({pr.Stations.Length} válidas, {pr.Warnings.Length} avisos)");
foreach (var wmsg in pr.Warnings) Console.WriteLine("   aviso: " + wmsg);
try { StationCatalogParser.Parse(System.Text.Encoding.UTF8.GetBytes("{nope")); Check(false, "JSON roto"); } catch (StationCatalogException) { Check(true, "JSON roto → StationCatalogException"); }
// gzip
using (var ms = new MemoryStream()) { using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionLevel.Optimal, true)) gz.Write(File.ReadAllBytes(RepoPaths.Of("assets/data/spain_stations.json"))); var r2 = new SpainStationsRepo(); Check(r2.LoadWithFallback(ms.ToArray(), Array.Empty<byte>()) == CatalogOrigin.Cache && r2.Count == 72, $"Carga GZip desde caché ({ms.Length} bytes)"); }
var r3 = new SpainStationsRepo(); Check(r3.LoadWithFallback(new byte[] { 1, 2, 3 }, File.ReadAllBytes(RepoPaths.Of("assets/data/spain_stations.json"))) == CatalogOrigin.Embebido, "Caché dañada → respaldo embebido");
// merge
var extra = new Station("radio-test-local", "Radio Test Local", CoverageScope.Local, CommunitySet.Empty, ProvinceSet.Of(Province.Soria), StationGenre.Generalista, default, default, null, null);
var dup = new Station("otra-ser", "Cadena SER", CoverageScope.Nacional, CommunitySet.All, ProvinceSet.All, StationGenre.Generalista, default, default, null, "PRISA Radio");
Check(repo.Merge(new[] { extra, dup }, CatalogOrigin.Remoto) == 1 && repo.Count == 73 && repo.Origin == CatalogOrigin.Remoto, "Fusión remota sin duplicados");

Console.WriteLine("\n=== FASE 2 ===");
fails += await Fase2.RunAsync();
        fails += await Fase3.RunAsync();
        fails += await Fase4.RunAsync();
Console.WriteLine(fails == 0 ? "\nTODAS LAS COMPROBACIONES SUPERADAS" : $"\n{fails} FALLOS");
return fails;
