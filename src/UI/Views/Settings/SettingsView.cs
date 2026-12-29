#if GODOT
using System;
using Godot;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using RadioEmblema.UI.Components;
using RadioEmblema.UI.Presentation;
using RadioEmblema.UI.ThemeEngine;

namespace RadioEmblema.UI.Views.Settings;

/// <summary>
/// Panel de ajustes: los 4 temas (Claro, Oscuro, Noche OLED y Personalizado), la estética (Moderna o Analógica Hi-Fi),
/// el editor del tema personalizado, la provincia para las frecuencias locales, el volumen y el catálogo.
/// Todos los cambios se aplican en caliente y se guardan al momento.
/// </summary>
public partial class SettingsView : PanelContainer
{
    private readonly ThemeCard[] _themeCards = new ThemeCard[4];
    private readonly Button _modern = new() { Text = UiText.Describe(ViewStyle.Moderna), ToggleMode = true, ThemeTypeVariation = "ChipButton", SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 72) };
    private readonly Button _analog = new() { Text = UiText.Describe(ViewStyle.Analogica), ToggleMode = true, ThemeTypeVariation = "ChipButton", SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 72) };
    private readonly ColorPaletteEditor _editor = new();
    private readonly OptionButton _province = new() { CustomMinimumSize = new Vector2(0, 72), SizeFlagsHorizontal = SizeFlags.ExpandFill };
    private readonly HSlider _volume = new() { MinValue = 0, MaxValue = 100, Step = 1, CustomMinimumSize = new Vector2(0, 56), SizeFlagsHorizontal = SizeFlags.ExpandFill };
    private readonly Label _catalog = new() { ThemeTypeVariation = "MutedLabel", AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly Button _sync = new() { Text = "Actualizar catálogo ahora", CustomMinimumSize = new Vector2(0, 72) };
    private ThemeService? _themes;
    private RadioController? _radio;
    private Func<string>? _catalogInfo;
    private readonly MarginContainer _margin = new() { SizeFlagsHorizontal = SizeFlags.ExpandFill };
    private bool _updating;
    private int _safeLeft = 24;
    private int _safeTop = 12;
    private int _safeRight = 24;
    private int _safeBottom = 48;

    /// <summary>Crea el panel.</summary>
    public SettingsView()
    {
        ThemeTypeVariation = "Panel";
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        AddChild(scroll);
        MarginContainer margin = _margin;
        scroll.AddChild(margin);
        ApplyMargins();
        var box = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        box.AddThemeConstantOverride("separation", 18);
        margin.AddChild(box);

        var header = new HBoxContainer();
        header.AddChild(new Label { Text = "Ajustes", ThemeTypeVariation = "TitleLabel", SizeFlagsHorizontal = SizeFlags.ExpandFill });
        var close = new IconButton(IconKind.Cerrar, string.Empty, "Cerrar ajustes") { CustomMinimumSize = new Vector2(80, 80) };
        close.Pressed += Close;
        header.AddChild(close);
        box.AddChild(header);

        box.AddChild(Section("Tema"));
        var themes = new GridContainer { Columns = 2 };
        themes.AddThemeConstantOverride("h_separation", 14);
        themes.AddThemeConstantOverride("v_separation", 14);
        var group = new ButtonGroup();
        for (int i = 0; i < _themeCards.Length; i++)
        {
            var mode = (ThemeMode)i;
            var card = new ThemeCard(mode) { ButtonGroup = group };
            card.Pressed += () => OnTheme(mode);
            _themeCards[i] = card;
            themes.AddChild(card);
        }

        box.AddChild(themes);

        box.AddChild(Section("Estética"));
        var styles = new HBoxContainer();
        styles.AddThemeConstantOverride("separation", 12);
        var styleGroup = new ButtonGroup();
        _modern.ButtonGroup = styleGroup;
        _analog.ButtonGroup = styleGroup;
        styles.AddChild(_modern);
        styles.AddChild(_analog);
        box.AddChild(styles);
        _modern.Pressed += () => _themes?.ApplyStyle(ViewStyle.Moderna);
        _analog.Pressed += () => _themes?.ApplyStyle(ViewStyle.Analogica);

        box.AddChild(Section("Tema personalizado"));
        box.AddChild(new Label { Text = "Elige tus colores. Solo se guardan combinaciones legibles (contraste WCAG 2.1 AA).", ThemeTypeVariation = "MutedLabel", AutowrapMode = TextServer.AutowrapMode.WordSmart });
        box.AddChild(_editor);
        _editor.OnApply(palette => _themes?.TryApplyCustom(palette, out _) ?? false);

        box.AddChild(Section("Tu provincia"));
        box.AddChild(new Label { Text = "Se usa para mostrar las frecuencias locales en la lista y en el dial.", ThemeTypeVariation = "MutedLabel", AutowrapMode = TextServer.AutowrapMode.WordSmart });
        for (int code = 1; code <= GeoSpainValidator.ProvinceCount; code++)
        {
            _province.AddItem(GeoSpainValidator.GetDisplayName((Province)code), code);
        }

        _province.ItemSelected += index =>
        {
            if (!_updating && _radio is { } r)
            {
                r.SetProvince((Province)_province.GetItemId((int)index));
            }
        };
        box.AddChild(_province);

        box.AddChild(Section("Volumen"));
        _volume.ValueChanged += value =>
        {
            if (!_updating)
            {
                _radio?.SetVolume((float)(value / 100.0));
            }
        };
        box.AddChild(_volume);

        box.AddChild(Section("Catálogo de emisoras"));
        box.AddChild(_catalog);
        box.AddChild(_sync);
        box.AddChild(new Label { Text = UiText.CommunityHint, ThemeTypeVariation = "MutedLabel", AutowrapMode = TextServer.AutowrapMode.WordSmart });

        box.AddChild(Section("Ayuda"));
        box.AddChild(new Label { Text = "Si algo falla, copia el registro y pégalo al informar del problema. Contiene los servidores de las emisoras que han fallado.", ThemeTypeVariation = "MutedLabel", AutowrapMode = TextServer.AutowrapMode.WordSmart });
        var copyLog = new Button { Text = UiText.CopyLog, CustomMinimumSize = new Vector2(0, 72) };
        copyLog.Pressed += () => LogCopyRequested?.Invoke();
        box.AddChild(copyLog);
        box.AddChild(new Label { Text = $"{UiText.AppName} · versión {ProjectSettings.GetSetting("application/config/version").AsString()}", ThemeTypeVariation = "MutedLabel" });
    }

    /// <summary>Ancho máximo del contenido (px lógicos): en pantallas anchas queda centrado en lugar de estirado.</summary>
    public const float MaxContentWidth = 860f;

    /// <summary>Fija los márgenes de la zona segura (muesca, barra de estado y de gestos).</summary>
    /// <param name="left">Izquierda.</param>
    /// <param name="top">Arriba.</param>
    /// <param name="right">Derecha.</param>
    /// <param name="bottom">Abajo.</param>
    public void SetSafeMargins(int left, int top, int right, int bottom)
    {
        _safeLeft = Math.Max(24, left);
        _safeTop = Math.Max(12, top);
        _safeRight = Math.Max(24, right);
        _safeBottom = Math.Max(48, bottom + 24);
        ApplyMargins();
    }

    /// <inheritdoc />
    public override void _Notification(int what)
    {
        if (what == (int)NotificationResized)
        {
            ApplyMargins();
        }
    }

    private void ApplyMargins()
    {
        int extra = Math.Max(0, (int)((Size.X - MaxContentWidth) / 2f));
        _margin.AddThemeConstantOverride("margin_left", Math.Max(_safeLeft, extra));
        _margin.AddThemeConstantOverride("margin_right", Math.Max(_safeRight, extra));
        _margin.AddThemeConstantOverride("margin_top", _safeTop);
        _margin.AddThemeConstantOverride("margin_bottom", _safeBottom);
    }

    /// <summary>Se invoca al pulsar «Actualizar catálogo ahora».</summary>
    public event Action? SyncRequested;

    /// <summary>Se invoca al pulsar «Copiar registro de fallos».</summary>
    public event Action? LogCopyRequested;

    /// <summary>Se invoca al cerrar el panel.</summary>
    public event Action? Closed;

    /// <summary>Asocia el panel a los servicios.</summary>
    /// <param name="themes">Servicio de temas.</param>
    /// <param name="radio">Presentador.</param>
    /// <param name="catalogInfo">Texto de estado del catálogo.</param>
    /// <exception cref="ArgumentNullException">Si falta alguno.</exception>
    public void Bind(ThemeService themes, RadioController radio, Func<string> catalogInfo)
    {
        _themes = themes ?? throw new ArgumentNullException(nameof(themes));
        _radio = radio ?? throw new ArgumentNullException(nameof(radio));
        _catalogInfo = catalogInfo ?? throw new ArgumentNullException(nameof(catalogInfo));
        _sync.Pressed += () => SyncRequested?.Invoke();
        _editor.Load(themes.CustomPalette);
        Refresh();
    }

    /// <summary>Sincroniza los controles con el estado actual.</summary>
    public void Refresh()
    {
        if (_themes is not { } t || _radio is not { } r)
        {
            return;
        }

        _updating = true;
        _themeCards[(int)t.Mode].SetPressedNoSignal(true);
        for (int i = 0; i < _themeCards.Length; i++)
        {
            _themeCards[i].SetPressedNoSignal(i == (int)t.Mode);
            _themeCards[i].Palette = i == (int)ThemeMode.Personalizado ? t.CustomPalette : ThemeConfig.PresetFor((ThemeMode)i);
        }

        _modern.SetPressedNoSignal(t.Style == ViewStyle.Moderna);
        _analog.SetPressedNoSignal(t.Style == ViewStyle.Analogica);
        _province.Select(_province.GetItemIndex((int)r.Province));
        _volume.SetValueNoSignal(Mathf.Round(r.Volume * 100f));
        _catalog.Text = _catalogInfo?.Invoke() ?? string.Empty;
        _updating = false;
    }

    /// <summary>Muestra el panel.</summary>
    public void Open()
    {
        if (_themes is { } t)
        {
            _editor.Load(t.CustomPalette);
        }

        Refresh();
        Visible = true;
    }

    /// <summary>Oculta el panel.</summary>
    public void Close()
    {
        Visible = false;
        Closed?.Invoke();
    }

    /// <summary>Pone el botón de sincronizar en modo ocupado.</summary>
    /// <param name="busy">Si hay una sincronización en curso.</param>
    public void SetSyncBusy(bool busy)
    {
        _sync.Disabled = busy;
        _sync.Text = busy ? "Actualizando…" : "Actualizar catálogo ahora";
    }

    private void OnTheme(ThemeMode mode)
    {
        if (_updating || _themes is not { } t)
        {
            return;
        }

        t.ApplyMode(mode);
    }

    private static Label Section(string text) => new() { Text = text, ThemeTypeVariation = "HeadingLabel" };

    /// <summary>Tarjeta de selección de tema con muestra de su paleta.</summary>
    private sealed partial class ThemeCard : Button
    {
        private readonly ThemeMode _mode;
        private readonly StyleBoxFlat _box = new() { AntiAliasing = true };
        private ThemeConfig _palette;

        public ThemeCard(ThemeMode mode)
        {
            _mode = mode;
            _palette = ThemeConfig.PresetFor(mode);
            ToggleMode = true;
            Flat = true;
            FocusMode = FocusModeEnum.None;
            SizeFlagsHorizontal = SizeFlags.ExpandFill;
            CustomMinimumSize = new Vector2(0, 150);
            TooltipText = $"Tema {UiText.Describe(mode)}";
        }

        public ThemeConfig Palette
        {
            get => _palette;
            set
            {
                _palette = value;
                QueueRedraw();
            }
        }

        public override void _Notification(int what)
        {
            if (what is (int)NotificationThemeChanged or (int)NotificationResized)
            {
                QueueRedraw();
            }
        }

        public override void _Toggled(bool toggledOn) => QueueRedraw();

        public override void _Draw()
        {
            ThemeTokens t = UiTheme.Tokens;
            Vector2 size = Size;
            _box.BgColor = UiTheme.ToGodot(_palette.Background);
            _box.BorderColor = UiTheme.ToGodot(ButtonPressed ? t.Accent : t.Border);
            _box.SetBorderWidthAll(ButtonPressed ? 4 : 2);
            _box.SetCornerRadiusAll(GodotThemeFactory.CardRadius);
            DrawStyleBox(_box, new Rect2(Vector2.Zero, size));
            DrawRect(new Rect2(18, 18, size.X - 36, 44), UiTheme.ToGodot(_palette.Surface));
            DrawCircle(new Vector2(40, 40), 11, UiTheme.ToGodot(_palette.Accent), true, -1, true);
            DrawRect(new Rect2(62, 34, (size.X - 36) * 0.5f, 12), UiTheme.ToGodot(_palette.Text) with { A = 0.8f });
            DrawRect(new Rect2(18, 72, 70, 26), UiTheme.ToGodot(_palette.Button));
            DrawString(UiTheme.Fonts.SemiBold, new Vector2(18, size.Y - 20), UiText.Describe(_mode), HorizontalAlignment.Left, size.X - 36, 22, UiTheme.ToGodot(_palette.Text));
        }
    }
}
#endif
