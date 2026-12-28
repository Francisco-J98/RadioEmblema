#if GODOT
using System;
using System.Globalization;
using Godot;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using RadioEmblema.UI.ThemeEngine;

namespace RadioEmblema.UI.Components;

/// <summary>
/// Editor del tema personalizado: cinco selectores RGBA (fondo, tarjetas, botones, texto y acento), vista previa en
/// vivo, informe de contraste WCAG 2.1 y corrección automática. Solo permite guardar paletas legibles.
/// </summary>
public partial class ColorPaletteEditor : VBoxContainer
{
    private readonly ColorPickerButton _background = Picker();
    private readonly ColorPickerButton _surface = Picker();
    private readonly ColorPickerButton _button = Picker();
    private readonly ColorPickerButton _text = Picker();
    private readonly ColorPickerButton _accent = Picker();
    private readonly PalettePreview _preview = new();
    private readonly Label[] _checks = new Label[4];
    private readonly Button _save = new() { Text = "Guardar y aplicar", ThemeTypeVariation = "AccentButton" };
    private readonly Label _verdict = new() { ThemeTypeVariation = "MutedLabel", AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private Func<ThemeConfig, bool>? _apply;
    private bool _loading;

    /// <summary>Crea el editor.</summary>
    public ColorPaletteEditor()
    {
        AddThemeConstantOverride("separation", 14);
        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 16);
        grid.AddThemeConstantOverride("v_separation", 12);
        AddRow(grid, "Fondo principal", _background);
        AddRow(grid, "Tarjetas y superficies", _surface);
        AddRow(grid, "Botones", _button);
        AddRow(grid, "Texto", _text);
        AddRow(grid, "Acento", _accent);
        AddChild(grid);
        AddChild(_preview);

        var report = new VBoxContainer();
        report.AddThemeConstantOverride("separation", 4);
        for (int i = 0; i < _checks.Length; i++)
        {
            _checks[i] = new Label();
            _checks[i].AddThemeFontSizeOverride("font_size", 20);
            report.AddChild(_checks[i]);
        }

        AddChild(report);
        AddChild(_verdict);

        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", 12);
        var fix = new Button { Text = "Corregir contraste", SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 72) };
        var reset = new Button { Text = "Restablecer", CustomMinimumSize = new Vector2(0, 72) };
        _save.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _save.CustomMinimumSize = new Vector2(0, 72);
        actions.AddChild(reset);
        actions.AddChild(fix);
        AddChild(actions);
        AddChild(_save);

        fix.Pressed += () => Load(PaletteCorrector.AutoCorrect(Current));
        reset.Pressed += () => Load(ThemeConfig.PresetFor(ThemeMode.Personalizado));
        _save.Pressed += () =>
        {
            if (_apply?.Invoke(Current) == false)
            {
                _verdict.Text = "La paleta no es legible: pulsa «Corregir contraste».";
            }
        };
        foreach (ColorPickerButton p in new[] { _background, _surface, _button, _text, _accent })
        {
            p.ColorChanged += _ => OnChanged();
        }
    }

    /// <summary>Paleta que se está editando.</summary>
    public ThemeConfig Current => new(
        ThemeMode.Personalizado,
        UiTheme.FromGodot(_background.Color) with { A = 255 },
        UiTheme.FromGodot(_surface.Color) with { A = 255 },
        UiTheme.FromGodot(_button.Color) with { A = 255 },
        UiTheme.FromGodot(_text.Color) with { A = 255 },
        UiTheme.FromGodot(_accent.Color) with { A = 255 });

    /// <summary>Configura la acción de guardado.</summary>
    /// <param name="apply">Recibe la paleta y devuelve si se aceptó.</param>
    public void OnApply(Func<ThemeConfig, bool> apply) => _apply = apply;

    /// <summary>Carga una paleta en los selectores.</summary>
    /// <param name="palette">Paleta.</param>
    public void Load(ThemeConfig palette)
    {
        ArgumentNullException.ThrowIfNull(palette);
        _loading = true;
        _background.Color = UiTheme.ToGodot(palette.Background);
        _surface.Color = UiTheme.ToGodot(palette.Surface);
        _button.Color = UiTheme.ToGodot(palette.Button);
        _text.Color = UiTheme.ToGodot(palette.Text);
        _accent.Color = UiTheme.ToGodot(palette.Accent);
        _loading = false;
        OnChanged();
    }

    /// <inheritdoc />
    public override void _Notification(int what)
    {
        if (what == (int)NotificationThemeChanged)
        {
            UpdateReport();
        }
    }

    private void OnChanged()
    {
        if (_loading)
        {
            return;
        }

        _preview.Palette = Current;
        UpdateReport();
    }

    private void UpdateReport()
    {
        if (_checks[0] is null)
        {
            return;
        }

        ThemeConfig palette = Current;
        ContrastReport report = palette.Evaluate();
        SetCheck(0, "Texto sobre fondo", report.TextOnBackground, ThemeConfig.MinimumTextContrast);
        SetCheck(1, "Texto sobre tarjetas", report.TextOnSurface, ThemeConfig.MinimumTextContrast);
        SetCheck(2, "Texto sobre botones", report.TextOnButton, ThemeConfig.MinimumTextContrast);
        SetCheck(3, "Acento sobre fondo", report.AccentOnBackground, ThemeConfig.MinimumUiContrast);
        _save.Disabled = !report.IsAccessible;
        _verdict.Text = report.IsAccessible
            ? "Paleta legible (WCAG 2.1 AA). Puedes guardarla."
            : "Algún par no alcanza el contraste mínimo. «Corregir contraste» lo ajusta respetando tus colores.";
    }

    private void SetCheck(int index, string label, double ratio, double minimum)
    {
        bool ok = ratio >= minimum;
        ThemeTokens t = UiTheme.Tokens;
        _checks[index].Text = string.Create(SpanishFormat.Numbers, $"{(ok ? "Correcto" : "Insuficiente")} · {label}: {ratio:0.0}:1 (mínimo {minimum:0.0}:1)");
        _checks[index].AddThemeColorOverride("font_color", UiTheme.ToGodot(ok ? t.Positive : t.Danger));
    }

    private static void AddRow(GridContainer grid, string text, ColorPickerButton picker)
    {
        grid.AddChild(new Label { Text = text, SizeFlagsHorizontal = SizeFlags.ExpandFill, VerticalAlignment = VerticalAlignment.Center });
        grid.AddChild(picker);
    }

    private static ColorPickerButton Picker() => new()
    {
        EditAlpha = false,
        CustomMinimumSize = new Vector2(180, 64),
        TooltipText = "Elegir color",
    };

    /// <summary>Vista previa en miniatura de la paleta.</summary>
    private sealed partial class PalettePreview : Control
    {
        private ThemeConfig _palette = ThemeConfig.PresetFor(ThemeMode.Personalizado);

        public PalettePreview() => CustomMinimumSize = new Vector2(0, 150);

        public ThemeConfig Palette
        {
            get => _palette;
            set
            {
                _palette = value;
                QueueRedraw();
            }
        }

        public override void _Draw()
        {
            Font font = UiTheme.Fonts.SemiBold;
            var box = new StyleBoxFlat { BgColor = UiTheme.ToGodot(_palette.Background), AntiAliasing = true };
            box.SetCornerRadiusAll(18);
            DrawStyleBox(box, new Rect2(Vector2.Zero, Size));
            var card = new StyleBoxFlat { BgColor = UiTheme.ToGodot(_palette.Surface), AntiAliasing = true };
            card.SetCornerRadiusAll(14);
            DrawStyleBox(card, new Rect2(16, 16, Size.X - 32, 62));
            DrawCircle(new Vector2(48, 47), 14, UiTheme.ToGodot(_palette.Accent), true, -1, true);
            DrawString(font, new Vector2(74, 56), "Cadena de ejemplo · 98,0 MHz", HorizontalAlignment.Left, Size.X - 100, 22, UiTheme.ToGodot(_palette.Text));
            var button = new StyleBoxFlat { BgColor = UiTheme.ToGodot(_palette.Button), AntiAliasing = true };
            button.SetCornerRadiusAll(12);
            DrawStyleBox(button, new Rect2(16, 92, 170, 44));
            DrawString(font, new Vector2(16, 121), "Botón", HorizontalAlignment.Center, 170, 20, UiTheme.ToGodot(_palette.Text));
            DrawString(font, new Vector2(206, 121), "Texto sobre el fondo", HorizontalAlignment.Left, Size.X - 220, 20, UiTheme.ToGodot(_palette.Text));
        }
    }
}
#endif
