#if GODOT
using System;
using System.Globalization;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using RadioEmblema.Audio.Engine;
using RadioEmblema.Audio.Streaming;
using RadioEmblema.Core.Events;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using RadioEmblema.Data;
using RadioEmblema.Hardware;
using RadioEmblema.Hardware.Android;
using RadioEmblema.UI.Components;
using RadioEmblema.UI.Presentation;
using RadioEmblema.UI.ThemeEngine;
using RadioEmblema.UI.Views.AnalogDialView;
using RadioEmblema.UI.Views.ModernView;
using RadioEmblema.UI.Views.Settings;

namespace RadioEmblema.UI;

/// <summary>
/// Pantalla principal (escena <c>res://src/UI/Main.tscn</c>): crea los servicios (preferencias, catálogo, motor de
/// audio, puente Android, presentador y temas), monta la interfaz (cabecera, vista Moderna o Analógica, aviso y
/// botonera) y la mantiene sincronizada.
/// </summary>
/// <remarks>
/// <para><b>Bucle:</b> en cada fotograma despacha el <see cref="EventBus"/>, avanza el reloj del presentador y solo
/// refresca las vistas cuando cambia <see cref="RadioController.Version"/>; no asigna memoria si nada cambia.</para>
/// <para><b>Ciclo de vida Android:</b> guarda las preferencias al pasar a segundo plano; el audio sigue sonando
/// (AAudio + servicio en primer plano) aunque Godot detenga este bucle.</para>
/// </remarks>
public partial class MainScreen : Control
{
    private const double SaveIntervalSeconds = 5.0;
    private const double FrameErrorReportSeconds = 60.0;
    private const double NotificationPermissionDelaySeconds = 1.5;
    private const string AndroidPackage = "es.radioemblema.app";
    private const int MinWindowWidth = 360;
    private const int MinWindowHeight = 640;

    private readonly SubscriptionBag _subscriptions = new();
    private SettingsManager _settings = null!;
    private SpainStationsRepo _repository = null!;
    private FavoritesStore _favorites = null!;
    private ThemeService _themes = null!;
    private AudioEngine _engine = null!;
    private RadioController _radio = null!;
    private System.Net.Http.HttpClient _http = null!;
    private AndroidUsbBridge? _bridge;
    private GodotAndroidPlugin? _plugin;
    private MarginContainer _safeArea = null!;
    private ModernView _modern = null!;
    private AnalogDialView _analog = null!;
    private ScrollContainer _analogScroll = null!;
    private ControlDeck _deck = null!;
    private SettingsView _settingsView = null!;
    private IconButton _viewToggle = null!;
    private PanelContainer _toast = null!;
    private Label _toastLabel = null!;
    private Label _modeChip = null!;
    private int _seenVersion = -1;
    private double _lastSave;
    private bool _syncing;
    private CancellationTokenSource _lifetime = new();
    private bool _started;
    private bool _firstFrameLogged;
    private double _firstFrameTime;
    private bool _notificationPermissionPending;
    private double _lastFrameErrorReport = double.NegativeInfinity;

    /// <summary>Presentador (para pruebas de interfaz).</summary>
    public RadioController Radio => _radio;

    /// <summary>Servicio de temas (para pruebas de interfaz).</summary>
    public ThemeService Themes => _themes;

    /// <inheritdoc />
    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        string logDirectory = ResolveLogDirectory();
        CrashGuard.Install(logDirectory);
        AppLog.Info($"Registro en {logDirectory}.");
        AppLog.Info($"Inicio de RadioEmblema {ProjectSettings.GetSetting("application/config/version")} en {OS.GetName()}; audio por Internet: {PlatformAudioDecoders.BackendName}.");
        EventBus.HandlerFaulted = ex => AppLog.Error("Error en un manejador de eventos.", ex);
        string? previousCrash = CrashGuard.ConsumePreviousCrash();

        try
        {
            Initialize();
            _started = true;
        }
        catch (Exception ex)
        {
            // Arranque seguro: cualquier fallo inesperado deja una pantalla de error con opciones en lugar de un cierre.
            CrashGuard.ReportCritical("el arranque", ex);
            ReleaseServices();
            ShowFatalScreen(ex);
            return;
        }

        if (previousCrash is not null)
        {
            _radio.ShowStatus($"{previousCrash} Hay más detalles en el registro.", true);
        }
    }

    /// <summary>
    /// Elige el directorio del registro. En Android usa la carpeta de la app en el almacenamiento compartido
    /// (<c>Android/data/es.radioemblema.app/files/registros</c>), que se puede copiar al ordenador por USB sin
    /// herramientas de desarrollo; si no se puede escribir allí, usa <c>user://registros</c>.
    /// </summary>
    /// <returns>Directorio en uso (el registro ya queda iniciado en él).</returns>
    private static string ResolveLogDirectory()
    {
        if (OperatingSystem.IsAndroid())
        {
            string shared = $"/storage/emulated/0/Android/data/{AndroidPackage}/files/registros";
            if (AppLog.Initialize(shared))
            {
                return shared;
            }
        }

        string internalDirectory = ProjectSettings.GlobalizePath("user://registros");
        AppLog.Initialize(internalDirectory);
        return internalDirectory;
    }

    /// <summary>Anota un paso del arranque en el registro y en la consola (logcat en Android).</summary>
    /// <param name="step">Paso en español.</param>
    private static void Paso(string step)
    {
        AppLog.Info($"Arranque: {step}.");
        AppLog.Flush();
        GD.Print($"[RadioEmblema] Arranque: {step}");
    }

    private void Initialize()
    {
        if (!OperatingSystem.IsAndroid())
        {
            DisplayServer.WindowSetMinSize(new Vector2I(MinWindowWidth, MinWindowHeight));
        }

        Paso("preferencias");
        _settings = new SettingsManager(ProjectSettings.GlobalizePath("user://ajustes"));
        _settings.Load();
        if (_settings.LastError is { } settingsError)
        {
            AppLog.Warning($"Preferencias: {settingsError}");
        }

        Paso("catálogo");
        _repository = new SpainStationsRepo();
        GodotStationDataSource.LoadInto(_repository);
        _favorites = new FavoritesStore(_settings);
        _themes = new ThemeService(_settings);
        Paso("red");
        _http = RadioHttpClientFactory.Create();
        Paso("motor de audio");
        _engine = new AudioEngine();
        StartAudioOutput();
        Paso("salida de audio iniciada");

        if (OperatingSystem.IsAndroid())
        {
            Paso("plugin de Android");
            _plugin = new GodotAndroidPlugin();
            if (_plugin.IsAvailable)
            {
                _bridge = new AndroidUsbBridge(_plugin);
                if (!_bridge.Start())
                {
                    AppLog.Warning("No se pudo iniciar el canal con el plugin de Android.");
                    GD.PushWarning("No se pudo iniciar el canal con el plugin de Android.");
                }

                // El permiso de notificaciones (Android 13+) se pide tras los primeros fotogramas, no durante el
                // arranque: pedirlo con la pantalla de inicio aún visible puede dejar la app detenida en ella.
                _notificationPermissionPending = true;
            }
            else
            {
                AppLog.Warning("El plugin de Android no está disponible: sin USB ni servicio en segundo plano.");
            }
        }

        Paso("presentador");
        _radio = new RadioController(
            _repository,
            _settings,
            _favorites,
            _engine,
            () => new InternetRadioSource(_http),
            new UsbReceiverProvider(_bridge, _plugin),
            () => _bridge?.StopService());

        Paso("interfaz");
        BuildInterface();
        ApplyTheme();
        _subscriptions.Add(EventBus.Subscribe<ThemeChangedEvent>(OnThemeChanged));
        _subscriptions.Add(EventBus.Subscribe<CatalogUpdatedEvent>(OnCatalogUpdated));
        _subscriptions.Add(EventBus.Subscribe<ErrorRaisedEvent>(OnErrorRaised));
        GetTree().Root.SizeChanged += UpdateSafeArea;
        UpdateSafeArea();

        if (_settings.LastError is { } error)
        {
            _radio.ShowStatus(error, true);
        }

        DateTimeOffset? lastSync = _settings.Current.LastCatalogSyncUtc;
        if (lastSync is null || DateTimeOffset.UtcNow - lastSync.Value > StationSyncService.RecommendedInterval)
        {
            _ = SyncCatalogAsync(silent: true);
        }
    }

    /// <inheritdoc />
    public override void _Process(double delta)
    {
        if (!_started)
        {
            return;
        }

        double now = Time.GetTicksMsec() / 1000.0;
        if (!_firstFrameLogged)
        {
            _firstFrameLogged = true;
            _firstFrameTime = now;
            Paso("primer fotograma");
        }

        if (_notificationPermissionPending && now - _firstFrameTime > NotificationPermissionDelaySeconds)
        {
            _notificationPermissionPending = false;
            Paso("permiso de notificaciones");
            _plugin?.RequestNotificationPermission();
        }

        try
        {
            EventBus.DispatchPending();
            _radio.Update(now);
            int version = _radio.Version;
            if (version != _seenVersion)
            {
                _seenVersion = version;
                RefreshViews();
            }

            if (now - _lastSave > SaveIntervalSeconds)
            {
                _lastSave = now;
                _settings.SaveIfDirty();
            }
        }
        catch (Exception ex)
        {
            // Un fallo en un fotograma no debe cerrar la app: se registra (acotado) y se avisa una vez por minuto.
            if (now - _lastFrameErrorReport > FrameErrorReportSeconds)
            {
                _lastFrameErrorReport = now;
                AppLog.Error("Error inesperado al actualizar la interfaz.", ex);
                _radio?.ShowStatus(UiText.UnexpectedError, true);
            }
        }
    }

    /// <inheritdoc />
    public override void _Notification(int what)
    {
        switch ((long)what)
        {
            case NotificationWMCloseRequest:
            case NotificationApplicationPaused:
            case NotificationApplicationFocusOut:
                _settings?.SaveIfDirty();
                break;
            case NotificationWMGoBackRequest:
                if (_started && _settingsView is { Visible: true })
                {
                    _settingsView.Close();
                }

                break;
        }
    }

    /// <inheritdoc />
    public override void _ExitTree()
    {
        ReleaseServices();
        AppLog.Info("Cierre de RadioEmblema.");
        AppLog.Shutdown();
    }

    /// <summary>Libera servicios en orden inverso a su creación. Tolera una inicialización a medias.</summary>
    private void ReleaseServices()
    {
        _started = false;
        _lifetime.Cancel();
        _subscriptions.Dispose();
        try
        {
            _settings?.SaveIfDirty();
            if (_radio is not null)
            {
                // Al salir no hay más fotogramas: se espera (acotado) a que se cierren conexiones y receptor.
                if (!_radio.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3)))
                {
                    AppLog.Warning("El cierre de la radio superó los 3 s; se continúa.");
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Error al cerrar la radio.", ex);
        }
        finally
        {
            _radio = null!;
            _engine?.Dispose();
            _bridge?.Dispose();
            _http?.Dispose();
            _engine = null!;
            _bridge = null;
            _http = null!;
        }
    }

    /// <summary>Sustituye la interfaz por una pantalla de error con opción de reintentar o restablecer ajustes.</summary>
    /// <param name="exception">Causa del fallo.</param>
    private void ShowFatalScreen(Exception exception)
    {
        foreach (Node child in GetChildren())
        {
            child.QueueFree();
        }

        var background = new ColorRect { Color = new Color(0.07f, 0.08f, 0.09f), MouseFilter = MouseFilterEnum.Ignore };
        background.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(background);

        var center = new CenterContainer();
        center.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(center);

        var column = new VBoxContainer { CustomMinimumSize = new Vector2(560, 0), Name = "PantallaFallo" };
        column.AddThemeConstantOverride("separation", 24);
        center.AddChild(column);

        var title = new Label { Text = UiText.FatalTitle, HorizontalAlignment = HorizontalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        title.AddThemeFontSizeOverride("font_size", 40);
        title.AddThemeColorOverride("font_color", new Color(0.96f, 0.95f, 0.92f));
        var detail = new Label
        {
            Text = UiText.FatalDetail(AppLog.Sanitize(exception.Message), AppLog.CurrentPath),
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        detail.AddThemeFontSizeOverride("font_size", 26);
        detail.AddThemeColorOverride("font_color", new Color(0.75f, 0.76f, 0.78f));

        var retry = new Button { Text = UiText.FatalRetry, CustomMinimumSize = new Vector2(0, 96), Name = "BotonReintentar" };
        retry.Pressed += () => GetTree().ReloadCurrentScene();
        var reset = new Button { Text = UiText.FatalReset, CustomMinimumSize = new Vector2(0, 96), Name = "BotonRestablecer" };
        reset.Pressed += () =>
        {
            SettingsManager.QuarantineFiles(ProjectSettings.GlobalizePath("user://ajustes"));
            GetTree().ReloadCurrentScene();
        };

        retry.AddThemeFontSizeOverride("font_size", 30);
        reset.AddThemeFontSizeOverride("font_size", 30);
        column.AddChild(title);
        column.AddChild(detail);
        column.AddChild(retry);
        column.AddChild(reset);
    }

    private void OnErrorRaised(in ErrorRaisedEvent e)
    {
        if (e.Exception is null)
        {
            AppLog.Warning($"{e.Code}: {e.Message}");
        }
        else
        {
            AppLog.Warning($"{e.Code}: {e.Message}", e.Exception);
        }
    }

    private void StartAudioOutput()
    {
        try
        {
            IAudioOutput? fallback = null;
            if (!OperatingSystem.IsAndroid())
            {
                var godotOutput = new GodotAudioOutput { Name = "SalidaAudio" };
                AddChild(godotOutput);
                fallback = godotOutput;
            }

            _engine.Start(AudioOutputFactory.Create(fallback));
        }
        catch (RadioEmblemaException ex)
        {
            CallDeferred(MethodName.ReportStartupError, ex.Message);
        }
        catch (PlatformNotSupportedException ex)
        {
            CallDeferred(MethodName.ReportStartupError, ex.Message);
        }
    }

    private void ReportStartupError(string message)
    {
        AppLog.Error($"Sin salida de audio: {message}");
        _radio?.ShowStatus($"Sin salida de audio: {message}", true);
    }

    private void BuildInterface()
    {
        var background = new Panel { ThemeTypeVariation = "Panel", MouseFilter = MouseFilterEnum.Ignore };
        background.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(background);

        _safeArea = new MarginContainer();
        _safeArea.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(_safeArea);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 14);
        _safeArea.AddChild(column);

        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 8);
        var title = new Label { Text = UiText.AppName, ThemeTypeVariation = "TitleLabel", SizeFlagsHorizontal = SizeFlags.ExpandFill, VerticalAlignment = VerticalAlignment.Center };
        _modeChip = new Label { ThemeTypeVariation = "AccentLabel", VerticalAlignment = VerticalAlignment.Center };
        _viewToggle = new IconButton(IconKind.Dial, string.Empty, "Cambiar de estética") { CustomMinimumSize = new Vector2(80, 80), Name = "BotonEstetica" };
        var settingsButton = new IconButton(IconKind.Ajustes, string.Empty, "Ajustes y temas") { CustomMinimumSize = new Vector2(80, 80), Name = "BotonAjustes" };
        _viewToggle.Pressed += () => _themes.ApplyStyle(_themes.Style == ViewStyle.Moderna ? ViewStyle.Analogica : ViewStyle.Moderna);
        settingsButton.Pressed += () => _settingsView.Open();
        header.AddChild(title);
        header.AddChild(_modeChip);
        header.AddChild(_viewToggle);
        header.AddChild(settingsButton);
        column.AddChild(header);

        var host = new Control { SizeFlagsVertical = SizeFlags.ExpandFill };
        column.AddChild(host);
        _modern = new ModernView { Name = "VistaModerna" };
        _modern.SetAnchorsPreset(LayoutPreset.FullRect);
        host.AddChild(_modern);
        _analogScroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, Name = "VistaAnalogica" };
        _analogScroll.SetAnchorsPreset(LayoutPreset.FullRect);
        _analog = new AnalogDialView { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _analogScroll.AddChild(_analog);
        host.AddChild(_analogScroll);

        _toast = new PanelContainer { ThemeTypeVariation = "ToastPanel", Visible = false, MouseFilter = MouseFilterEnum.Ignore };
        _toastLabel = new Label { ThemeTypeVariation = "ToastLabel", AutowrapMode = TextServer.AutowrapMode.WordSmart, HorizontalAlignment = HorizontalAlignment.Center };
        _toast.AddChild(_toastLabel);
        column.AddChild(_toast);

        _deck = new ControlDeck { Name = "Botonera" };
        column.AddChild(_deck);

        _settingsView = new SettingsView { Visible = false, Name = "Ajustes" };
        _settingsView.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(_settingsView);

        _modern.Bind(_radio);
        _analog.Bind(_radio);
        _deck.Bind(_radio);
        _settingsView.Bind(_themes, _radio, DescribeCatalog);
        _settingsView.SyncRequested += () => _ = SyncCatalogAsync(silent: false);
    }

    private void RefreshViews()
    {
        if (_themes.Style == ViewStyle.Moderna)
        {
            _modern.Refresh();
        }
        else
        {
            _analog.Refresh();
        }

        _deck.Refresh();
        _modeChip.Text = _radio.Mode == ReceptionMode.Usb ? "USB" : string.Empty;
        string? status = _radio.StatusText;
        _toast.Visible = status is not null;
        if (status is not null)
        {
            _toastLabel.Text = status;
            _toast.ThemeTypeVariation = _radio.StatusIsError ? "ToastErrorPanel" : "ToastPanel";
            _toastLabel.AddThemeColorOverride("font_color", UiTheme.ToGodot(_radio.StatusIsError ? UiTheme.Tokens.OnDanger : UiTheme.Tokens.Background));
        }
    }

    private void ApplyTheme()
    {
        Theme = GodotThemeFactory.Build(_themes.Current);
        RenderingServer.SetDefaultClearColor(UiTheme.ToGodot(_themes.Current.Background));
        bool analog = _themes.Style == ViewStyle.Analogica;
        _modern.Visible = !analog;
        _analogScroll.Visible = analog;
        _viewToggle.IconKind = analog ? IconKind.Lista : IconKind.Dial;
        _viewToggle.TooltipText = analog ? "Ver la estética Moderna" : "Ver la estética Analógica Hi-Fi";
        if (_settingsView.Visible)
        {
            _settingsView.Refresh();
        }

        _seenVersion = -1;
    }

    private void OnThemeChanged(in ThemeChangedEvent e) => ApplyTheme();

    private void OnCatalogUpdated(in CatalogUpdatedEvent e)
    {
        _seenVersion = -1;
        if (_settingsView.Visible)
        {
            _settingsView.Refresh();
        }
    }

    private string DescribeCatalog()
    {
        string origin = _repository.Origin switch
        {
            CatalogOrigin.Embebido => "catálogo integrado",
            CatalogOrigin.Cache => "catálogo actualizado (caché)",
            _ => "catálogo sincronizado",
        };
        string last = _settings.Current.LastCatalogSyncUtc is { } when
            ? SpanishFormat.LongDateTime(when.ToLocalTime())
            : "nunca";
        return $"{_repository.Count} emisoras · {origin} · última sincronización: {last}.";
    }

    private async Task SyncCatalogAsync(bool silent)
    {
        if (_syncing)
        {
            return;
        }

        _syncing = true;
        _settingsView.SetSyncBusy(true);
        try
        {
            var service = new StationSyncService(_http, _repository, GodotStationDataSource.SaveCacheAsync);
            SyncResult result = await service.SynchronizeAsync(_lifetime.Token, reportErrors: false);
            _settings.Update(s => s with { LastCatalogSyncUtc = DateTimeOffset.UtcNow });
            _settings.Save();
            if (!silent)
            {
                _radio.ShowStatus($"Catálogo actualizado: {result.Changed} cambios ({_repository.Count} emisoras).", false);
            }
        }
        catch (OperationCanceledException)
        {
            // Cierre de la app.
        }
        catch (Exception ex) when (ex is RadioEmblemaException or HttpRequestException or TimeoutException or System.Text.Json.JsonException)
        {
            if (!silent)
            {
                _radio.ShowStatus("No se pudo actualizar el catálogo. Se mantiene el actual.", true);
            }
        }
        finally
        {
            _syncing = false;
            if (IsInsideTree())
            {
                _settingsView.SetSyncBusy(false);
                _settingsView.Refresh();
            }
        }
    }

    private void UpdateSafeArea()
    {
        Vector2 viewport = GetViewportRect().Size;
        Rect2I safe = DisplayServer.GetDisplaySafeArea();
        Vector2I window = DisplayServer.WindowGetSize();
        float scaleY = window.Y > 0 ? viewport.Y / window.Y : 1f;
        int top = 18;
        int bottom = 18;
        if (OperatingSystem.IsAndroid() && safe.Size.X > 0 && safe.Size.Y > 0)
        {
            top = Math.Max(top, (int)(safe.Position.Y * scaleY) + 6);
            bottom = Math.Max(bottom, (int)((window.Y - safe.End.Y) * scaleY) + 6);
        }

        _safeArea.AddThemeConstantOverride("margin_left", 20);
        _safeArea.AddThemeConstantOverride("margin_right", 20);
        _safeArea.AddThemeConstantOverride("margin_top", top);
        _safeArea.AddThemeConstantOverride("margin_bottom", bottom);
    }
}
#endif
