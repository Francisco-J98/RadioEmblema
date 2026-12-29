using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RadioEmblema.Audio.Engine;
using RadioEmblema.Core.Events;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using RadioEmblema.Data;
using RadioEmblema.Hardware;
using RadioEmblema.Hardware.Drivers;
using RadioEmblema.UI.Presentation;
using RadioEmblema.UI.ThemeEngine;

static class Fase4
{
    static int fails;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "OK   " : "FALLO ") + what); if (!ok) fails++; }
    static long Alloc(Action a) { a(); a(); long b = GC.GetAllocatedBytesForCurrentThread(); for (int i = 0; i < 100; i++) a(); return GC.GetAllocatedBytesForCurrentThread() - b; }
    static bool WaitFor(Func<bool> cond, int ms = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms) { EventBus.DispatchPending(); if (cond()) return true; Thread.Sleep(5); }
        EventBus.DispatchPending();
        return cond();
    }

    static string NewDir() { string d = Path.Combine(Path.GetTempPath(), "re-f4-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); return d; }

    static SpainStationsRepo Repo()
    {
        var repo = new SpainStationsRepo();
        repo.LoadEmbedded(File.ReadAllBytes(RepoPaths.Of("assets/data/spain_stations.json")));
        return repo;
    }

    public static async Task<int> RunAsync()
    {
        Console.WriteLine("\n=== FASE 4 ===");
        SettingsTests();
        FavoritesTests();
        ThemeTests();
        TextTests();
        await ControllerInternetTests();
        await ControllerUsbTests();
        EventBus.DispatchPending();
        return fails;
    }

    // ------------------------------------------------------------------ Preferencias
    static void SettingsTests()
    {
        string dir = NewDir();
        var m = new SettingsManager(dir);
        Check(m.Load() == UserSettings.Default && m.LoadedFrom == "valores de fábrica" && m.LastError is null, "Ajustes: primer arranque con valores de fábrica (oscuro, moderna, FM, Madrid)");

        var custom = new ThemeConfig(ThemeMode.Personalizado, RgbaColor.FromHex("#14213D"), RgbaColor.FromHex("#1F3159"), RgbaColor.FromHex("#2B4170"), RgbaColor.FromHex("#F1F1EE"), RgbaColor.FromHex("#FCA311"));
        var when = new DateTimeOffset(2026, 12, 1, 10, 30, 0, TimeSpan.Zero);
        m.Update(s => s with
        {
            ThemeMode = ThemeMode.NocheOled, ViewStyle = ViewStyle.Analogica, CustomPalette = custom,
            Favorites = ImmutableArray.Create("cope", "cadena-ser"), LastStationId = "cope", Band = RadioBand.AM,
            LastFmHz = 100_700_000, LastAmHz = 810_000, Mode = ReceptionMode.Usb, Volume = 0.55f, Province = Province.Barcelona, LastCatalogSyncUtc = when,
        });
        Check(m.IsDirty && m.Save() && !m.IsDirty && File.Exists(Path.Combine(dir, SettingsManager.FileName)) && !File.Exists(Path.Combine(dir, SettingsManager.FileName + ".tmp")),
            "Ajustes: guardado atómico (sin temporales sobrantes)");
        var m2 = new SettingsManager(dir); UserSettings back = m2.Load();
        Check(back.ThemeMode == ThemeMode.NocheOled && back.ViewStyle == ViewStyle.Analogica && back.CustomPalette == custom && back.Favorites.SequenceEqual(new[] { "cope", "cadena-ser" })
            && back.LastStationId == "cope" && back.Band == RadioBand.AM && back.LastFmHz == 100_700_000 && back.LastAmHz == 810_000 && back.Mode == ReceptionMode.Usb
            && back.Volume == 0.55f && back.Province == Province.Barcelona && back.LastCatalogSyncUtc == when && m2.LoadedFrom == "archivo",
            "Ajustes: ida y vuelta completa del JSON (tema, estética, paleta, favoritas en orden, banda, frecuencias, modo, volumen, provincia, sincronización)");
        string json = File.ReadAllText(Path.Combine(dir, SettingsManager.FileName));
        Check(json.Contains("\"tema\": \"noche-oled\"") && json.Contains("\"favoritas\"") && json.Contains("\"provincia\": \"08\""), "Ajustes: claves del archivo en español y provincia con código INE");

        m2.Update(s => s with { Volume = 0.3f }); m2.Save();
        File.WriteAllText(Path.Combine(dir, SettingsManager.FileName), "{ esto no es json");
        var m3 = new SettingsManager(dir); UserSettings recovered = m3.Load();
        Check(m3.LoadedFrom == "copia de seguridad" && recovered.Volume == 0.55f && m3.LastError is not null && m3.IsDirty,
            "Ajustes: archivo dañado → se recupera la copia de seguridad y se avisa");
        File.WriteAllText(Path.Combine(dir, SettingsManager.FileName + ".bak"), "[]");
        var m4 = new SettingsManager(dir);
        Check(m4.Load() == UserSettings.Default && m4.LoadedFrom == "valores de fábrica", "Ajustes: archivo y copia dañados → valores de fábrica sin excepción");
        File.WriteAllText(Path.Combine(dir, SettingsManager.FileName), "{\"esquema\": 99}");
        Check(new SettingsManager(dir).Load() == UserSettings.Default, "Ajustes: esquema futuro no compatible → se ignora");
        File.WriteAllBytes(Path.Combine(dir, SettingsManager.FileName), new byte[SettingsManager.MaxFileBytes + 1]);
        var big = new SettingsManager(dir); big.Load();
        Check(big.LastError?.Contains("demasiado grande") == true, "Ajustes: archivo sobredimensionado rechazado");

        var ugly = new ThemeConfig(ThemeMode.Personalizado, RgbaColor.White, RgbaColor.White, RgbaColor.White, new RgbaColor(250, 250, 250), RgbaColor.White);
        UserSettings dirty = UserSettings.Default with
        {
            Volume = float.NaN, Favorites = ImmutableArray.Create("cope", "COPE inválida", "cope", "los40"), LastStationId = "../../etc",
            LastFmHz = 200_000_000, LastAmHz = -5, CustomPalette = ugly, Province = (Province)0, ThemeMode = (ThemeMode)77,
        };
        UserSettings clean = SettingsManager.Sanitize(dirty);
        Check(clean.Volume == UserSettings.Default.Volume && clean.Favorites.SequenceEqual(new[] { "cope", "los40" }) && clean.LastStationId is null
            && clean.LastFmHz == UserSettings.Default.LastFmHz && clean.LastAmHz == UserSettings.Default.LastAmHz && clean.CustomPalette == UserSettings.Default.CustomPalette
            && clean.Province == Province.Madrid && clean.ThemeMode == UserSettings.Default.ThemeMode,
            "Ajustes: saneado de volumen, favoritas (inválidas y duplicadas), frecuencias, paleta ilegible, provincia y modo");
        Check(ReferenceEquals(SettingsManager.Sanitize(UserSettings.Default), UserSettings.Default), "Ajustes: unas preferencias válidas no se copian");
        Check(SettingsManager.Sanitize(UserSettings.Default with { Volume = 7f }).Volume == 1f && SettingsManager.Sanitize(UserSettings.Default with { LastFmHz = 98_040_000 }).LastFmHz == 98_000_000,
            "Ajustes: volumen acotado y frecuencia ajustada a la rejilla de 100 kHz");
        var many = ImmutableArray.CreateRange(Enumerable.Range(0, 260).Select(i => $"emisora-{i}"));
        Check(SettingsManager.Sanitize(UserSettings.Default with { Favorites = many }).Favorites.Length == UserSettings.MaxFavorites, $"Ajustes: máximo de {UserSettings.MaxFavorites} favoritas");
        Directory.Delete(dir, true);
    }

    // ------------------------------------------------------------------ Favoritas
    static void FavoritesTests()
    {
        string dir = NewDir();
        var settings = new SettingsManager(dir); settings.Load();
        var repo = Repo();
        var favs = new FavoritesStore(settings);
        var events = new List<FavoritesChangedEvent>();
        using var sub = EventBus.Subscribe<FavoritesChangedEvent>((in FavoritesChangedEvent e) => events.Add(e));
        repo.TryGetById("cadena-ser", out Station? ser); repo.TryGetById("cope", out Station? cope); repo.TryGetById("los40", out Station? los40);
        bool a = favs.Toggle(ser!); bool b = favs.Toggle(cope!); favs.Add("los40");
        EventBus.DispatchPending();
        Check(a && b && favs.IsFavorite("cadena-ser") && favs.Ids.SequenceEqual(new[] { "cadena-ser", "cope", "los40" }) && events.Count == 3 && events[2].Count == 3 && events[0].IsFavorite,
            "Favoritas: guardar emisoras (orden de guardado y FavoritesChangedEvent)");
        var reloaded = new SettingsManager(dir); reloaded.Load();
        Check(reloaded.Current.Favorites.SequenceEqual(new[] { "cadena-ser", "cope", "los40" }), "Favoritas: se guardan en disco al instante (sobreviven a un cierre de Android)");
        bool c = favs.Toggle(cope!);
        EventBus.DispatchPending();
        Check(!c && !favs.IsFavorite("cope") && events[^1] == new FavoritesChangedEvent("cope", false, 2), "Favoritas: pulsar otra vez la estrella la quita");
        Check(favs.Move("los40", 0) && favs.Ids.SequenceEqual(new[] { "los40", "cadena-ser" }), "Favoritas: reordenar presintonías");
        settings.Update(s => s with { Favorites = s.Favorites.Add("emisora-que-ya-no-existe") });
        Span<int> idx = stackalloc int[8];
        int n = favs.Resolve(repo, idx);
        Check(n == 2 && repo[idx[0]].Id == "los40" && favs.IsFavorite("emisora-que-ya-no-existe"), "Favoritas: las que ya no están en el catálogo se omiten sin borrarse");
        Check(Alloc(() => favs.IsFavorite("cadena-ser")) == 0, "Favoritas: consulta O(1) sin asignaciones (se usa al pintar cada fila)");
        bool rejected = false; try { favs.Add("No Válida"); } catch (ArgumentException) { rejected = true; }
        Check(rejected, "Favoritas: identificador no válido rechazado");
        settings.Update(s => s with { Favorites = ImmutableArray.CreateRange(Enumerable.Range(0, UserSettings.MaxFavorites).Select(i => $"f-{i}")) });
        bool full = false; try { favs.Add("cope"); } catch (InvalidOperationException) { full = true; }
        Check(full, "Favoritas: límite alcanzado → aviso en lugar de crecer sin fin");
        EventBus.DispatchPending();
        Directory.Delete(dir, true);
    }

    // ------------------------------------------------------------------ Temas
    static void ThemeTests()
    {
        string dir = NewDir();
        var settings = new SettingsManager(dir); settings.Load();
        var themes = new ThemeService(settings);
        var changes = new List<ThemeChangedEvent>();
        using var sub = EventBus.Subscribe<ThemeChangedEvent>((in ThemeChangedEvent e) => changes.Add(e));
        bool presets = true;
        foreach (ThemeMode mode in new[] { ThemeMode.Claro, ThemeMode.Oscuro, ThemeMode.NocheOled })
        {
            themes.ApplyMode(mode);
            presets &= themes.Current == ThemeConfig.PresetFor(mode) && themes.Current.Evaluate().IsAccessible;
        }

        EventBus.DispatchPending();
        Check(presets && changes.Count == 3 && changes[^1].Theme.Mode == ThemeMode.NocheOled, "Temas: Claro, Oscuro y Noche OLED se aplican en caliente (ThemeChangedEvent) y son accesibles");
        Check(ThemeConfig.NocheOled.Background == RgbaColor.Black && themes.Tokens.DialFace == RgbaColor.Black && themes.Tokens.LcdBackground == RgbaColor.Black,
            "Temas: Noche OLED con negro puro #000000 en fondo, dial y pantalla");
        themes.ApplyStyle(ViewStyle.Analogica);
        Check(new SettingsManager(dir).Load() is { ThemeMode: ThemeMode.NocheOled, ViewStyle: ViewStyle.Analogica }, "Temas: modo y estética persistidos");
        var unreadable = new ThemeConfig(ThemeMode.Oscuro, RgbaColor.White, RgbaColor.White, RgbaColor.White, new RgbaColor(240, 240, 240), new RgbaColor(250, 250, 0));
        bool refused = !themes.TryApplyCustom(unreadable, out ContrastReport bad) && !bad.IsAccessible && themes.Mode == ThemeMode.NocheOled;
        ThemeConfig fixedPalette = PaletteCorrector.AutoCorrect(unreadable with { Mode = ThemeMode.Personalizado });
        bool accepted = themes.TryApplyCustom(fixedPalette, out ContrastReport good) && good.IsAccessible && themes.Mode == ThemeMode.Personalizado && themes.Current == fixedPalette;
        Check(refused && accepted, $"Temas: paleta ilegible rechazada ({bad.TextOnBackground:0.0}:1); corregida → aceptada ({good.TextOnBackground:0.0}:1)");

        var rng = new Random(2026);
        int okCorrections = 0, okTokens = 0;
        const int N = 2000;
        for (int i = 0; i < N; i++)
        {
            RgbaColor R() => new((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256));
            var p = new ThemeConfig(ThemeMode.Personalizado, R(), R(), R(), R(), R());
            ThemeConfig q = PaletteCorrector.AutoCorrect(p);
            if (q.Evaluate().IsAccessible) okCorrections++;
            ThemeTokens t = ThemeTokens.From(q);
            if (ColorContrast.Ratio(t.TextMuted, t.Surface) >= 4.5 && ColorContrast.Ratio(t.LcdText, t.LcdBackground) >= 7 && ColorContrast.Ratio(t.Needle, t.DialFace) >= 3
                && ColorContrast.Ratio(t.DialScale, t.DialFace) >= 4.5 && ColorContrast.Ratio(t.Favorite, t.Surface) >= 3 && ColorContrast.Ratio(t.OnAccent, t.Accent) >= 2.5
                && ColorContrast.Ratio(t.OnDanger, t.Danger) >= 3)
            {
                okTokens++;
            }
        }

        Check(okCorrections == N, $"Temas: corrección automática → {okCorrections}/{N} paletas aleatorias quedan accesibles (WCAG AA)");
        Check(okTokens == N, $"Temas: colores derivados legibles (texto secundario, dial, pantalla, estrella) en {okTokens}/{N} paletas");
        Check(ReferenceEquals(PaletteCorrector.AutoCorrect(ThemeConfig.Claro), ThemeConfig.Claro), "Temas: una paleta ya accesible no se toca");
        EventBus.DispatchPending();
        Directory.Delete(dir, true);
    }

    static void TextTests()
    {
        Span<char> b = stackalloc char[8];
        int n1 = UiText.FrequencyDigits(RadioBand.FM, Frequency.FromKilohertz(105_400), b); string fm = new(b[..n1]);
        int n2 = UiText.FrequencyDigits(RadioBand.AM, Frequency.FromKilohertz(1_179), b); string am = new(b[..n2]);
        Check(fm == "105,4" && am == "1179" && Alloc(() => { Span<char> x = stackalloc char[8]; UiText.FrequencyDigits(RadioBand.FM, Frequency.FromKilohertz(98_000), x); }) == 0,
            "Textos: cifras del dial («105,4», «1179») sin asignaciones");
        var repo = Repo(); repo.TryGetById("cadena-ser", out Station? ser); repo.TryGetById("radio-maria-espana", out Station? om);
        Check(UiText.Subtitle(ser!, Province.Madrid) == "PRISA Radio · Nacional · 105,4 MHz" && UiText.Subtitle(om!, Province.Madrid).EndsWith("· Solo antena"),
            $"Textos: subtítulo de fila «{UiText.Subtitle(ser!, Province.Madrid)}»");
    }

    // ------------------------------------------------------------------ Presentador (Internet)
    sealed class FakeInternet : IPausableRadioSource
    {
        public readonly List<string> Started = new(); public int Pauses, Resumes, Stops;
        int _state;
        public SourceKind Kind => SourceKind.Internet;
        public PlaybackState State => (PlaybackState)Volatile.Read(ref _state);
        public int SampleRate => 48_000; public int Channels => 2;
        public bool CanTune(in TuneRequest r) => r.Station is { HasInternetStream: true };
        public async Task StartAsync(TuneRequest r, CancellationToken ct)
        {
            await Task.Delay(15, ct);
            lock (Started) Started.Add(r.Station!.Id);
            Set(PlaybackState.Reproduciendo);
            EventBus.Post(new NowPlayingEvent($"Programa de {r.Station!.Name}", SourceKind.Internet));
        }
        public Task StopAsync(CancellationToken ct) { Stops++; Set(PlaybackState.Detenido); return Task.CompletedTask; }
        public int ReadSamples(Span<float> d) { d.Clear(); return d.Length; }
        public void Pause() { Pauses++; Set(PlaybackState.Pausado); }
        public void Resume() { Resumes++; Set(PlaybackState.Reproduciendo); }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        void Set(PlaybackState s) { var prev = (PlaybackState)Interlocked.Exchange(ref _state, (int)s); EventBus.Post(new PlaybackStateChangedEvent(prev, s, SourceKind.Internet)); }
        public string? Last { get { lock (Started) return Started.Count > 0 ? Started[^1] : null; } }
    }

    sealed class NoUsb : IUsbReceiverProvider
    {
        public bool IsSupported => false;
        public string UnavailableReason => "El modo USB solo está disponible en la app de Android.";
        public Task<UsbReceiver> OpenFirstAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task CloseAsync(UsbReceiver r) => Task.CompletedTask;
    }

    static (RadioController R, FakeInternet Net, AudioEngine Engine, SettingsManager Settings, string Dir, Func<int> Closes) NewController(IUsbReceiverProvider? usb = null)
    {
        string dir = NewDir();
        var settings = new SettingsManager(dir); settings.Load();
        var repo = Repo(); var favs = new FavoritesStore(settings); var engine = new AudioEngine(); var net = new FakeInternet();
        int closes = 0;
        var r = new RadioController(repo, settings, favs, engine, () => net, usb ?? new NoUsb(), () => Interlocked.Increment(ref closes));
        return (r, net, engine, settings, dir, () => Volatile.Read(ref closes));
    }

    static async Task ControllerInternetTests()
    {
        var (r, net, engine, settings, dir, closes) = NewController();
        var repo = r.Repository;
        Station S(string id) { repo.TryGetById(id, out Station? s); return s!; }
        double now = 100;

        Check(r.DialMarks.Length == 21 && Enumerable.Range(1, r.DialMarks.Length - 1).All(i => r.DialMarks[i - 1].Frequency <= r.DialMarks[i].Frequency),
            $"Presentador: {r.DialMarks.Length} marcas FM de Madrid en el dial, ordenadas");
        r.PlayStation(S("cadena-ser"));
        Check(WaitFor(() => net.Last == "cadena-ser" && r.State == PlaybackState.Reproduciendo) && ReferenceEquals(engine.Source, net) && r.IsPowered
            && r.Frequency == Frequency.FromKilohertz(105_400) && settings.Current.LastStationId == "cadena-ser" && r.NowPlaying == "Programa de Cadena SER",
            "Presentador: tocar una emisora → suena, la aguja va a su frecuencia local (105,4) y se recuerda");
        Check(r.DisplayTitle == "Cadena SER" && r.DisplaySubtitle == "Programa de Cadena SER", "Presentador: título y subtítulo para las vistas");

        Check(r.ToggleFavorite() && r.IsCurrentFavorite && r.StatusText == "«Cadena SER» guardada en favoritas", "Presentador: botón de favorita guarda la emisora actual y lo confirma");
        r.ToggleFavorite(S("cope")); r.ToggleFavorite(S("rne-radio-nacional"));
        r.Next();
        Check(WaitFor(() => net.Last == "cope"), "Presentador: «Siguiente» recorre las favoritas en orden de guardado");
        r.Previous();
        Check(WaitFor(() => net.Last == "cadena-ser"), "Presentador: «Anterior» vuelve a la favorita previa");
        Check(!r.ToggleFavorite() && !r.IsCurrentFavorite && r.StatusText!.Contains("quitada"), "Presentador: pulsar otra vez quita la favorita");

        int before = net.Started.Count;
        for (int i = 0; i < 5; i++) r.Next();
        WaitFor(() => r.IsBusy == false && net.Started.Count > before, 3000);
        Thread.Sleep(100);
        Check(net.Started.Count - before <= 2 && WaitFor(() => net.Last == r.Station!.Id), $"Presentador: cinco «Siguiente» seguidos se agrupan ({net.Started.Count - before} conexiones, no 5)");

        r.TogglePlayPause();
        Check(WaitFor(() => net.Pauses == 1) && r.IsPaused && r.DisplaySubtitle != null, "Presentador: pausa mantiene la conexión (Internet)");
        r.TogglePlayPause();
        Check(WaitFor(() => net.Resumes == 1) && !r.IsPaused, "Presentador: reanudar vuelve al directo");

        // Órdenes del sistema desde otro hilo (pantalla apagada: sin DispatchPending).
        string current = r.Station!.Id;
        await Task.Run(() => EventBus.Publish(new MediaCommandEvent(MediaCommand.Siguiente)));
        Check(SpinUntil(() => net.Last != current), "Sistema: «Siguiente» desde la pantalla de bloqueo funciona sin el bucle de Godot");
        await Task.Run(() => EventBus.Publish(new MediaCommandEvent(MediaCommand.BajarVolumen)));
        bool ducked = engine.Duck == RadioController.DuckLevel;
        await Task.Run(() => EventBus.Publish(new MediaCommandEvent(MediaCommand.RestaurarVolumen)));
        Check(ducked && engine.Duck == 1f, "Sistema: foco de audio → baja el volumen y lo restaura");
        await Task.Run(() => EventBus.Publish(new MediaCommandEvent(MediaCommand.AuricularesDesconectados)));
        Check(SpinUntil(() => net.Pauses == 2) && r.IsPaused, "Sistema: auriculares desconectados → pausa");
        await Task.Run(() => EventBus.Publish(new MediaCommandEvent(MediaCommand.Reproducir)));
        Check(SpinUntil(() => net.Resumes == 2) && !r.IsPaused, "Sistema: «Reproducir» reanuda");

        // Dial y sintonía fina.
        r.Update(now);
        r.TuneTo(Frequency.FromKilohertz(106_300), immediate: false);
        r.Update(now + 0.3);
        bool waited = net.Last != "cope" || r.Station!.Id != "cope";
        r.Update(now + 0.7);
        Check(waited && WaitFor(() => net.Last == "cope" && r.Station?.Id == "cope"), "Dial: arrastrar a 106,3 → espera a que se detenga y sintoniza COPE");
        now += 1;
        r.FineTune(+1);
        Check(r.Frequency == Frequency.FromKilohertz(106_400), "Sintonía fina: +100 kHz en FM");
        r.Update(now); r.Update(now + 1);
        Check(WaitFor(() => !r.IsPowered && r.Station is null && r.StatusText!.StartsWith("Sin emisora conocida en 106,4 MHz")), "Dial: frecuencia sin emisora conocida → se apaga y lo indica");
        now += 2;
        r.Scan(+1);
        r.Update(now);
        Check(WaitFor(() => net.Last == "melodia-fm" && r.Frequency == Frequency.FromKilohertz(106_800)), "Escaneo (Internet): salta a la siguiente emisora del dial (106,8 Melodía FM)");
        now += 1;
        r.TuneTo(Frequency.FromKilohertz(96_900), immediate: true);
        r.Update(now);
        Check(WaitFor(() => r.StatusText?.Contains("no emite por Internet") == true) && net.Last == "melodia-fm", "Dial: emisora solo de antena (Radio María, 96,9) → aviso en vez de fallo");
        now += 1;
        r.TuneTo(Frequency.FromKilohertz(106_800), immediate: false);
        r.Scan(+1); r.Update(now);
        Check(WaitFor(() => net.Last == "rne-radio-nacional" && r.Frequency == Frequency.FromKilohertz(88_200)), "Escaneo (Internet): al final de la banda da la vuelta (88,2 RNE)");
        now += 1;
        r.ToggleBand();
        Check(r.Band == RadioBand.AM && r.Frequency == FrequencyBand.AM.DefaultFrequency && r.DialMarks.Length == 4, "Banda: AM con sus marcas (585 RNE, 810 SER, 954 Onda Cero, 999 COPE)");
        r.ToggleBand();
        Check(r.Band == RadioBand.FM && r.Frequency == Frequency.FromKilohertz(88_200), "Banda: volver a FM recupera la última frecuencia");

        r.SetMode(ReceptionMode.Usb);
        Check(r.Mode == ReceptionMode.Internet && r.StatusIsError && r.StatusText == "El modo USB solo está disponible en la app de Android.", "Modo: USB no disponible → aviso y se mantiene Internet");
        r.SetVolume(5f); r.ToggleMute();
        Check(r.Volume == 1f && engine.Volume == 1f && r.IsMuted && engine.Muted && settings.Current.Volume == 1f, "Volumen acotado y silencio");
        r.ToggleMute();
        r.SetProvince(Province.Barcelona);
        Check(r.DialMarks.Length > 0 && r.DialMarks.Length != 18 && settings.Current.Province == Province.Barcelona, $"Provincia: Barcelona cambia las marcas del dial ({r.DialMarks.Length})");
        r.SetProvince(Province.Madrid);

        r.Update(now + 10);
        int v = r.Version;
        Check(Alloc(() => r.Update(now + 10)) == 0 && r.Version == v, "Presentador: Update por fotograma sin cambios no asigna ni invalida las vistas");

        await Task.Run(() => EventBus.Publish(new MediaCommandEvent(MediaCommand.Cerrar)));
        Check(SpinUntil(() => !r.IsPowered && closes() == 1 && engine.Source is null), "Sistema: «Cerrar» de la notificación apaga y retira el servicio");
        await r.DisposeAsync();
        EventBus.DispatchPending();
        Directory.Delete(dir, true);
    }

    static bool SpinUntil(Func<bool> cond, int ms = 3000) => SpinWait.SpinUntil(cond, ms);

    // ------------------------------------------------------------------ Presentador (USB)
    sealed class FakeUsb : IUsbReceiverProvider
    {
        public int Opens, Closes; public Fase3.FakeSi? Si; public Si470xDriver? Driver;
        public bool IsSupported => true;
        public string UnavailableReason => string.Empty;
        public Task<UsbReceiver> OpenFirstAsync(CancellationToken ct)
        {
            Opens++;
            ushort pi = 0xE212; var groups = new List<ushort[]>(); string ps = "RNE R5  ";
            for (int seg = 0; seg < 4; seg++) groups.Add(new ushort[] { pi, (ushort)seg, 0, (ushort)((ps[seg * 2] << 8) | ps[seg * 2 + 1]) });
            Si = new Fase3.FakeSi(groups);
            var info = new HardwareDeviceInfo(0x10C4, 0x818A, "/dev/bus/usb/001/009", HardwareKind.Si470x, "FM Radio");
            Driver = new Si470xDriver(info, 2, 17, (fd, n) => Si, id => new Fase3.FakeCapture());
            Driver.Open(9);
            return Task.FromResult(new UsbReceiver(info, Driver, new TunerRadioSource(Driver)));
        }
        public async Task CloseAsync(UsbReceiver r) { Closes++; await r.Source.DisposeAsync(); r.Driver.Dispose(); }
    }

    static async Task ControllerUsbTests()
    {
        var usb = new FakeUsb();
        var (r, net, engine, settings, dir, _) = NewController(usb);
        Station S(string id) { r.Repository.TryGetById(id, out Station? s); return s!; }
        r.TuneTo(Frequency.FromKilohertz(98_000), immediate: false);
        r.SetMode(ReceptionMode.Usb);
        Check(WaitFor(() => r.State == PlaybackState.Reproduciendo) && usb.Opens == 1 && engine.Source is TunerRadioSource && r.Mode == ReceptionMode.Usb && settings.Current.Mode == ReceptionMode.Usb
            && (usb.Si!.R[3] & 0x3FF) == 105 && r.Station?.Id == "onda-cero" && r.UsbDeviceLabel == "FM Radio",
            "USB: pulsar «USB» abre el sintonizador, sintoniza 98,0 (Onda Cero en Madrid) y suena por la tarjeta USB");
        Check(WaitFor(() => r.ProgramService == "RNE R5"), "USB: el RDS del receptor llega a la pantalla (PS «RNE R5»)");
        r.FineTune(+1);
        Check((usb.Si!.R[3] & 0x3FF) == 106 && r.Frequency == Frequency.FromKilohertz(98_100) && r.ProgramService is null, "USB: sintonía fina mueve el sintonizador al momento y limpia el RDS anterior");
        r.Scan(+1);
        Check(WaitFor(() => !r.IsScanning && r.Frequency == Frequency.FromKilohertz(98_600)) && usb.Si.SeekUp, "USB: escaneo por hardware (búsqueda del chip) hasta la siguiente emisora");
        r.PlayStation(S("cope"));
        Check(WaitFor(() => (usb.Si.R[3] & 0x3FF) == 188 && r.Station?.Id == "cope") && usb.Opens == 1, "USB: tocar COPE en la lista sintoniza su frecuencia local (106,3) sin reabrir el receptor");
        r.PlayStation(S("canal-sur-radio"));
        Check(r.StatusIsError && r.StatusText!.Contains("no tiene frecuencia conocida") && r.Station?.Id == "cope", "USB: emisora sin frecuencia en la provincia → aviso");
        r.SetBand(RadioBand.AM);
        Check(r.Band == RadioBand.FM && r.StatusText!.Contains("no sintoniza AM"), "USB: el Si470x no admite AM → aviso y sigue en FM");
        r.TogglePlayPause();
        Check(WaitFor(() => r.IsPaused) && r.IsPowered, "USB: pausa detiene la captura y conserva el receptor");
        r.TogglePlayPause();
        Check(WaitFor(() => r.State == PlaybackState.Reproduciendo && !r.IsPaused), "USB: reanudar vuelve a capturar");

        EventBus.Post(new HardwareConnectionEvent(usb.Driver!.Device, HardwareConnectionState.Desconectado));
        Check(WaitFor(() => !r.IsPowered && usb.Closes == 1 && engine.Source is null) && r.StatusText!.StartsWith("Receptor USB desconectado"), "USB: desenchufar en caliente → se apaga, libera el receptor y avisa");
        r.PowerOn();
        Check(WaitFor(() => usb.Opens == 2 && r.State == PlaybackState.Reproduciendo), "USB: al volver a encender se reabre el receptor");

        r.PlayStation(S("cadena-ser"));
        r.SetMode(ReceptionMode.Internet);
        Check(WaitFor(() => net.Last == "cadena-ser" && usb.Closes == 2 && ReferenceEquals(engine.Source, net)), "Modo: de USB a Internet libera el receptor y sigue con la misma emisora por streaming");
        await r.DisposeAsync();
        EventBus.DispatchPending();
        Directory.Delete(dir, true);
    }
}
