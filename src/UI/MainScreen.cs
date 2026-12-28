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
    private const int MinWindowWidth = 380;
    private const int MinWindowHeight = 560;

    /// <summary>Relación de aspecto (ancho/alto) a partir de la cual se usa el diseño ancho de dos columnas.</summary>
    private const float WideAspect = 1.3f;

    /// <summary>Tamaño lógico de referencia del diseño ancho (escritorio, tableta o móvil en horizontal).</summary>
    private static readonly Vector2I WideBaseSize = new(1500, 1000);

    /// <summary>Ancho de la columna izquierda del diseño ancho (px lógicos).</summary>
    private const float SideColumnWidth = 700f;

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
    private BoxContainer _body = null!;
    private VBoxContainer _side = null!;
    private VBoxContainer _primarySlot = null!;
    private Control _sideSpacer = null!;
    private MarginContainer _toastLayer = null!;
    private Tween? _toastTween;
    private string? _shownStatus;
    private bool _shownStatusIsError;
    private bool _wide;
    private bool _layoutReady;
    private bool _updatingLayout;
    private int _seenMeterVersion = -1;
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
    /// Inicia el registro en el almacenamiento privado de la app (<c>user://registros</c>). En Android ninguna otra app
    /// puede leerlo; para compartirlo está el botón «Copiar registro de fallos» de Ajustes y de la pantalla de fallo.
    /// </summary>
    /// <returns>Directorio en uso (el registro ya queda iniciado en él).</returns>
    private static string ResolveLogDirectory()
    {
        string directory = ProjectSettings.GlobalizePath("user://registros");
        AppLog.Initialize(directory);
        if (OperatingSystem.IsAndroid())
        {
            DeleteSharedLogs();
        }

        return directory;
    }

    /// <summary>Borra los registros que las versiones 1.1.3 y anteriores dejaban en el almacenamiento compartido.</summary>
    private static void DeleteSharedLogs()
    {
        string shared = $"/storage/emulated/0/Android/data/{AndroidPackage}/files/registros";
        try
        {
            foreach (string name in new[] { AppLog.FileName, "registro.1.log", "registro.2.log", CrashGuard.MarkerFileName })
            {
                System.IO.File.Delete(System.IO.Path.Combine(shared, name));
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            // No existe o no es accesible: no hay nada que borrar.
        }
    }

    /// <summary>Copia el final del registro al portapapeles.</summary>
    private static void CopyLog() => DisplayServer.ClipboardSet(AppLog.ReadTail(AppLog.MaxExportChars));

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
            FitDesktopWindow();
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
        GetTree().Root.SizeChanged += UpdateLayout;
        UpdateLayout();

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

            // Los vúmetros cambian unas 20 veces por segundo: se repintan ellos solos, sin tocar el resto.
            int meterVersion = _radio.MeterVersion;
            if (meterVersion != _seenMeterVersion)
            {
                _seenMeterVersion = meterVersion;
                if (_themes.Style == ViewStyle.Analogica)
                {
                    _analog.RefreshMeters();
                }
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
                // Botón «Atrás» de Android: cierra Ajustes o, si no, limpia el buscador y oculta el teclado.
                if (_started && _settingsView is { Visible: true })
                {
                    _settingsView.Close();
                }
                else if (_started && _themes.Style == ViewStyle.Moderna)
                {
                    _modern.DismissSearch();
                }

                break;
        }
    }

    /// <summary>
    /// Atajos de teclado (escritorio y teclados o mandos multimedia en Android). Solo llegan aquí las teclas que
    /// ningún control ha usado, así que no interfieren al escribir en el buscador.
    /// </summary>
    /// <param name="event">Evento de teclado.</param>
    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (!_started || @event is not InputEventKey { Pressed: true } key)
        {
            return;
        }

        bool handled = true;
        bool first = !key.Echo;
        bool command = key.CtrlPressed || key.MetaPressed;
        if (_settingsView.Visible)
        {
            if (key.Keycode != Key.Escape)
            {
                return;
            }

            _settingsView.Close();
            GetViewport().SetInputAsHandled();
            return;
        }

        switch (key.Keycode)
        {
            case Key.Space when first:
            case Key.Mediaplay when first:
                _radio.TogglePlayPause();
                break;
            case Key.Mediastop when first:
                _radio.PowerOff();
                break;
            case Key.Right when first:
            case Key.Medianext when first:
                _radio.Next();
                break;
            case Key.Left when first:
            case Key.Mediaprevious when first:
                _radio.Previous();
                break;
            case Key.Up:
                _radio.SetVolume(MathF.Round((_radio.Volume + 0.05f) * 20f) / 20f);
                break;
            case Key.Down:
                _radio.SetVolume(MathF.Round((_radio.Volume - 0.05f) * 20f) / 20f);
                break;
            case Key.Plus or Key.KpAdd:
                _radio.FineTune(+1);
                break;
            case Key.Minus or Key.KpSubtract:
                _radio.FineTune(-1);
                break;
            case Key.F when command && first:
            case Key.Slash when first:
                if (_themes.Style != ViewStyle.Moderna)
                {
                    _themes.ApplyStyle(ViewStyle.Moderna);
                }

                _modern.FocusSearch();
                break;
            case Key.M when first && !command:
                _radio.ToggleMute();
                break;
            case Key.B when first && !command:
                _radio.ToggleBand();
                break;
            case Key.F when first:
                _radio.ToggleFavorite();
                break;
            case Key.S when first && !command:
                _radio.Scan(+1);
                break;
            case Key.V when first && !command:
                _themes.ApplyStyle(_themes.Style == ViewStyle.Moderna ? ViewStyle.Analogica : ViewStyle.Moderna);
                break;
            case Key.Comma when command && first:
                _settingsView.Open();
                break;
            case Key.Escape when first:
                handled = _themes.Style == ViewStyle.Moderna && _modern.DismissSearch();
                break;
            case Key.F11 when first && !OperatingSystem.IsAndroid():
                DisplayServer.WindowSetMode(DisplayServer.WindowGetMode() == DisplayServer.WindowMode.Fullscreen
                    ? DisplayServer.WindowMode.Windowed
                    : DisplayServer.WindowMode.Fullscreen);
                break;
            case Key.Home or Key.End or Key.Pageup or Key.Pagedown:
                handled = _themes.Style == ViewStyle.Moderna && _modern.HandleNavigationKey(key.Keycode);
                break;
            default:
                handled = false;
                break;
        }

        if (handled)
        {
            GetViewport().SetInputAsHandled();
        }
    }

    /// <summary>
    /// Ajusta la ventana de escritorio a la pantalla: tamaño mínimo utilizable y, si la ventana por defecto no cabe
    /// (portátiles de 768 px de alto), la reduce y la centra en lugar de dejarla cortada.
    /// </summary>
    private static void FitDesktopWindow()
    {
        DisplayServer.WindowSetMinSize(new Vector2I(MinWindowWidth, MinWindowHeight));
        if (DisplayServer.WindowGetMode() != DisplayServer.WindowMode.Windowed || Engine.IsEmbeddedInEditor())
        {
            return;
        }

        Rect2I usable = DisplayServer.ScreenGetUsableRect(DisplayServer.WindowGetCurrentScreen());
        Vector2I size = DisplayServer.WindowGetSize();
        if (usable.Size.X < MinWindowWidth || usable.Size.Y < MinWindowHeight)
        {
            return;
        }

        var fitted = new Vector2I(
            Math.Clamp(size.X, MinWindowWidth, usable.Size.X * 92 / 100),
            Math.Clamp(size.Y, MinWindowHeight, usable.Size.Y * 88 / 100));
        if (fitted != size)
        {
            DisplayServer.WindowSetSize(fitted);
            DisplayServer.WindowSetPosition(usable.Position + ((usable.Size - fitted) / 2));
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

        var copy = new Button { Text = UiText.CopyLog, CustomMinimumSize = new Vector2(0, 96), Name = "BotonCopiarRegistro" };
        copy.Pressed += () =>
        {
            CopyLog();
            copy.Text = "Registro copiado";
        };

        copy.AddThemeFontSizeOverride("font_size", 30);
        retry.AddThemeFontSizeOverride("font_size", 30);
        reset.AddThemeFontSizeOverride("font_size", 30);
        column.AddChild(title);
        column.AddChild(detail);
        column.AddChild(retry);
        column.AddChild(reset);
        column.AddChild(copy);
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

        // Cuerpo: en vertical (móvil) apila cabecera, vista y botonera; en horizontal (diseño ancho) deja a la
        // izquierda la columna con cabecera, «sonando ahora» y botonera, y a la derecha la lista o el dial.
        _body = new BoxContainer { Vertical = true };
        _body.AddThemeConstantOverride("separation", 14);
        _safeArea.AddChild(_body);

        _side = new VBoxContainer { Name = "ColumnaLateral" };
        _side.AddThemeConstantOverride("separation", 14);
        _body.AddChild(_side);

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
        _side.AddChild(header);

        _primarySlot = new VBoxContainer { Visible = false, Name = "HuecoPrincipal" };
        _primarySlot.AddThemeConstantOverride("separation", 16);
        _side.AddChild(_primarySlot);
        _sideSpacer = new Control { SizeFlagsVertical = SizeFlags.ExpandFill, Visible = false, MouseFilter = MouseFilterEnum.Ignore };
        _side.AddChild(_sideSpacer);

        var host = new Control { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _body.AddChild(host);
        _modern = new ModernView { Name = "VistaModerna" };
        _modern.SetAnchorsPreset(LayoutPreset.FullRect);
        host.AddChild(_modern);
        _analogScroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, Name = "VistaAnalogica" };
        _analogScroll.SetAnchorsPreset(LayoutPreset.FullRect);
        _analog = new AnalogDialView { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _analogScroll.AddChild(_analog);
        host.AddChild(_analogScroll);

        _deck = new ControlDeck { Name = "Botonera" };
        _body.AddChild(_deck);

        // Los avisos flotan sobre el contenido: antes ocupaban sitio en la columna y la lista «saltaba» al aparecer.
        _toastLayer = new MarginContainer { MouseFilter = MouseFilterEnum.Ignore, Name = "Avisos" };
        _toastLayer.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(_toastLayer);
        _toast = new PanelContainer
        {
            ThemeTypeVariation = "ToastPanel",
            Visible = false,
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ShrinkCenter,
            SizeFlagsVertical = SizeFlags.ShrinkEnd,
        };
        _toastLabel = new Label
        {
            ThemeTypeVariation = "ToastLabel",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            HorizontalAlignment = HorizontalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _toast.AddChild(_toastLabel);
        _toastLayer.AddChild(_toast);

        _settingsView = new SettingsView { Visible = false, Name = "Ajustes" };
        _settingsView.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(_settingsView);

        _modern.Bind(_radio);
        _analog.Bind(_radio);
        _deck.Bind(_radio);
        _settingsView.Bind(_themes, _radio, DescribeCatalog);
        _settingsView.SyncRequested += () => _ = SyncCatalogAsync(silent: false);
        _settingsView.LogCopyRequested += () =>
        {
            CopyLog();
            _radio.ShowStatus(UiText.LogCopied, false);
        };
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
        string chip = _radio.Mode == ReceptionMode.Usb ? "USB" : string.Empty;
        if (!ReferenceEquals(_modeChip.Text, chip) && _modeChip.Text != chip)
        {
            _modeChip.Text = chip;
        }

        ShowToast(_radio.StatusText, _radio.StatusIsError);
    }

    /// <summary>Muestra, cambia u oculta el aviso flotante con un fundido corto.</summary>
    /// <param name="status">Texto, o <c>null</c> para ocultarlo.</param>
    /// <param name="isError">Si es un error (fondo de peligro).</param>
    private void ShowToast(string? status, bool isError)
    {
        if (string.Equals(status, _shownStatus, StringComparison.Ordinal) && isError == _shownStatusIsError)
        {
            return;
        }

        bool wasVisible = _shownStatus is not null;
        _shownStatus = status;
        _shownStatusIsError = isError;
        _toastTween?.Kill();
        if (status is null)
        {
            _toastTween = CreateTween();
            _toastTween.TweenProperty(_toast, "modulate:a", 0f, 0.18);
            _toastTween.TweenCallback(Callable.From(() => _toast.Visible = false));
            return;
        }

        _toastLabel.Text = status;
        _toast.ThemeTypeVariation = isError ? "ToastErrorPanel" : "ToastPanel";
        _toastLabel.AddThemeColorOverride("font_color", UiTheme.ToGodot(isError ? UiTheme.Tokens.OnDanger : UiTheme.Tokens.Background));
        PlaceToast();
        _toast.Visible = true;
        if (!wasVisible)
        {
            _toast.Modulate = new Color(1f, 1f, 1f, 0f);
        }

        _toastTween = CreateTween();
        _toastTween.TweenProperty(_toast, "modulate:a", 1f, 0.15);
    }

    /// <summary>Coloca el aviso abajo y centrado: sobre la botonera en móvil, sobre la zona de contenido en ancho.</summary>
    private void PlaceToast()
    {
        Vector2 viewport = GetViewportRect().Size;
        float width = Mathf.Min(640f, viewport.X - 96f);
        _toastLabel.CustomMinimumSize = new Vector2(Mathf.Max(200f, width), 0);
        int bottom = _safeArea.GetThemeConstant("margin_bottom") + 22;
        if (!_wide)
        {
            bottom += (int)_deck.Size.Y + 14;
        }

        _toastLayer.AddThemeConstantOverride("margin_bottom", bottom);
        _toastLayer.AddThemeConstantOverride("margin_left", _wide ? (int)SideColumnWidth + 48 : 24);
        _toastLayer.AddThemeConstantOverride("margin_right", 24);
    }

    /// <summary>
    /// Elige el diseño según la forma de la ventana o de la pantalla y ajusta la escala lógica.
    /// </summary>
    /// <remarks>
    /// <para><b>Estrecho</b> (móvil en vertical): una columna sobre 720 px lógicos de ancho.</para>
    /// <para><b>Ancho</b> (escritorio, tableta o móvil en horizontal): dos columnas sobre 1500 × 1000 px lógicos. Sin
    /// este cambio de referencia, una ventana apaisada mostraba la interfaz de móvil a media escala y estirada.</para>
    /// </remarks>
    private void UpdateLayout()
    {
        if (_updatingLayout)
        {
            return;
        }

        _updatingLayout = true;
        try
        {
            Vector2I window = DisplayServer.WindowGetSize();
            if (window.X > 0 && window.Y > 0)
            {
                float aspect = window.X / (float)window.Y;
                bool wide = aspect >= WideAspect;

                // En ventanas casi cuadradas la referencia de alto baja de 1600 a 1200 para no encoger tanto la letra.
                Vector2I baseSize = wide
                    ? WideBaseSize
                    : new Vector2I(720, (int)Mathf.Lerp(1600f, 1200f, Mathf.Clamp((aspect - 0.6f) / 0.3f, 0f, 1f)));
                Window root = GetTree().Root;
                if (root.ContentScaleSize != baseSize)
                {
                    root.ContentScaleSize = baseSize;
                }

                if (wide != _wide || !_layoutReady)
                {
                    ApplyLayout(wide);
                }
            }

            UpdateSafeArea();
            if (_shownStatus is not null)
            {
                PlaceToast();
            }
        }
        finally
        {
            _updatingLayout = false;
        }
    }

    private void ApplyLayout(bool wide)
    {
        _wide = wide;
        _layoutReady = true;
        _body.Vertical = !wide;
        _body.AddThemeConstantOverride("separation", wide ? 28 : 14);
        MoveTo(_modern.Primary, wide ? _primarySlot : _modern, 0);
        MoveTo(_analog.Primary, wide ? _primarySlot : _analog, 0);
        MoveTo(_deck, wide ? _side : _body, -1);
        _primarySlot.Visible = wide;
        _sideSpacer.Visible = wide;
        _side.CustomMinimumSize = wide ? new Vector2(SideColumnWidth, 0) : Vector2.Zero;
        _side.SizeFlagsHorizontal = wide ? SizeFlags.ShrinkBegin : SizeFlags.Fill;
        UpdatePrimaryVisibility();
        _seenVersion = -1;
    }

    /// <summary>En el diseño ancho las dos «pantallas» comparten hueco: solo se ve la de la estética activa.</summary>
    private void UpdatePrimaryVisibility()
    {
        bool analog = _themes.Style == ViewStyle.Analogica;
        _modern.Primary.Visible = !_wide || !analog;
        _analog.Primary.Visible = !_wide || analog;
    }

    private static void MoveTo(Node node, Node parent, int index)
    {
        Node? current = node.GetParent();
        if (!ReferenceEquals(current, parent))
        {
            current?.RemoveChild(node);
            parent.AddChild(node);
        }

        parent.MoveChild(node, index);
    }

    private void ApplyTheme()
    {
        Theme = GodotThemeFactory.Build(_themes.Current);
        RenderingServer.SetDefaultClearColor(UiTheme.ToGodot(_themes.Current.Background));
        bool analog = _themes.Style == ViewStyle.Analogica;
        _modern.Visible = !analog;
        _analogScroll.Visible = analog;
        UpdatePrimaryVisibility();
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
        _modern.InvalidateCatalog();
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
            if (IsInstanceValid(this) && IsInsideTree() && _started)
            {
                _settingsView.SetSyncBusy(false);
                _settingsView.Refresh();
            }
        }
    }

    /// <summary>Márgenes de la zona segura (barra de estado, muesca, barra de gestos) en los cuatro lados.</summary>
    private void UpdateSafeArea()
    {
        Vector2 viewport = GetViewportRect().Size;
        Rect2I safe = DisplayServer.GetDisplaySafeArea();
        Vector2I window = DisplayServer.WindowGetSize();
        float scaleX = window.X > 0 ? viewport.X / window.X : 1f;
        float scaleY = window.Y > 0 ? viewport.Y / window.Y : 1f;
        int left = _wide ? 28 : 20;
        int right = left;
        int top = 18;
        int bottom = 18;
        if (OperatingSystem.IsAndroid() && safe.Size.X > 0 && safe.Size.Y > 0)
        {
            top = Math.Max(top, (int)(safe.Position.Y * scaleY) + 6);
            bottom = Math.Max(bottom, (int)((window.Y - safe.End.Y) * scaleY) + 6);
            left = Math.Max(left, (int)(safe.Position.X * scaleX) + 6);
            right = Math.Max(right, (int)((window.X - safe.End.X) * scaleX) + 6);
        }

        _safeArea.AddThemeConstantOverride("margin_left", left);
        _safeArea.AddThemeConstantOverride("margin_right", right);
        _safeArea.AddThemeConstantOverride("margin_top", top);
        _safeArea.AddThemeConstantOverride("margin_bottom", bottom);
        _settingsView.SetSafeMargins(left, top, right, bottom);
    }
}
#endif
