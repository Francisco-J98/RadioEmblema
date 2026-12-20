#if GODOT
using Godot;
using RadioEmblema.Core.Models;

namespace RadioEmblema.UI.ThemeEngine;

/// <summary>
/// Construye el recurso <see cref="Theme"/> de Godot a partir de una paleta: botones, tarjetas, campos de texto,
/// desplegables, deslizadores, barras de desplazamiento y tipografías. Asignado a la raíz de la interfaz, se propaga
/// a todos los controles: cambiar de tema es instantáneo y no requiere recargar escenas.
/// </summary>
/// <remarks>Se ejecuta solo al cambiar de tema (no por fotograma).</remarks>
public static class GodotThemeFactory
{
    /// <summary>Radio de esquina de tarjetas.</summary>
    public const int CardRadius = 22;

    /// <summary>Radio de esquina de botones y campos.</summary>
    public const int ControlRadius = 16;

    /// <summary>Tamaño de letra base (px de la ventana lógica de 720 de ancho).</summary>
    public const int BaseFontSize = 24;

    /// <summary>Crea el tema y actualiza <see cref="UiTheme.Tokens"/>.</summary>
    /// <param name="palette">Paleta activa.</param>
    /// <returns>Tema de Godot.</returns>
    public static Theme Build(ThemeConfig palette)
    {
        ThemeTokens t = ThemeTokens.From(palette);
        UiTheme.Tokens = t;
        UiFonts fonts = UiTheme.Fonts;
        var theme = new Theme
        {
            DefaultFont = fonts.Regular,
            DefaultFontSize = BaseFontSize,
        };

        Color text = UiTheme.ToGodot(t.Text);
        Color muted = UiTheme.ToGodot(t.TextMuted);
        Color accent = UiTheme.ToGodot(t.Accent);

        // Etiquetas.
        theme.SetColor("font_color", "Label", text);

        // Botones.
        theme.SetStylebox("normal", "Button", Box(t.Button, ControlRadius, 18, 14));
        theme.SetStylebox("hover", "Button", Box(t.ButtonHover, ControlRadius, 18, 14));
        theme.SetStylebox("pressed", "Button", Box(t.ButtonPressed, ControlRadius, 18, 14));
        theme.SetStylebox("hover_pressed", "Button", Box(t.ButtonPressed, ControlRadius, 18, 14));
        theme.SetStylebox("disabled", "Button", Box(t.Button with { A = 120 }, ControlRadius, 18, 14));
        theme.SetStylebox("focus", "Button", Outline(t.Accent, ControlRadius));
        theme.SetColor("font_color", "Button", text);
        theme.SetColor("font_hover_color", "Button", text);
        theme.SetColor("font_pressed_color", "Button", UiTheme.ToGodot(t.TextOnButtonPressed));
        theme.SetColor("font_hover_pressed_color", "Button", UiTheme.ToGodot(t.TextOnButtonPressed));
        theme.SetColor("font_focus_color", "Button", text);
        theme.SetColor("font_disabled_color", "Button", muted);
        theme.SetFont("font", "Button", fonts.SemiBold);
        theme.SetFontSize("font_size", "Button", 22);

        // Variante de botón con acento (acciones principales).
        theme.SetTypeVariation("AccentButton", "Button");
        theme.SetStylebox("normal", "AccentButton", Box(t.Accent, ControlRadius, 18, 14));
        theme.SetStylebox("hover", "AccentButton", Box(Core.Utilities.ColorContrast.Mix(t.Accent, t.Text, 0.1f), ControlRadius, 18, 14));
        theme.SetStylebox("pressed", "AccentButton", Box(Core.Utilities.ColorContrast.Mix(t.Accent, t.Background, 0.2f), ControlRadius, 18, 14));
        theme.SetColor("font_color", "AccentButton", UiTheme.ToGodot(t.OnAccent));
        theme.SetColor("font_hover_color", "AccentButton", UiTheme.ToGodot(t.OnAccent));
        theme.SetColor("font_pressed_color", "AccentButton", UiTheme.ToGodot(t.OnAccent));
        theme.SetColor("font_focus_color", "AccentButton", UiTheme.ToGodot(t.OnAccent));

        // Variante «chip» (filtros).
        theme.SetTypeVariation("ChipButton", "Button");
        theme.SetStylebox("normal", "ChipButton", Box(t.Surface, 999, 20, 10, t.Border));
        theme.SetStylebox("hover", "ChipButton", Box(t.SurfaceAlt, 999, 20, 10, t.Border));
        theme.SetStylebox("pressed", "ChipButton", Box(t.AccentSoft, 999, 20, 10, t.Accent));
        theme.SetStylebox("hover_pressed", "ChipButton", Box(t.AccentSoft, 999, 20, 10, t.Accent));
        theme.SetFontSize("font_size", "ChipButton", 21);

        // Tarjetas.
        theme.SetStylebox("panel", "PanelContainer", Box(t.Surface, CardRadius, 24, 20));
        theme.SetTypeVariation("FlatPanel", "PanelContainer");
        theme.SetStylebox("panel", "FlatPanel", new StyleBoxEmpty());
        theme.SetTypeVariation("DeckPanel", "PanelContainer");
        theme.SetStylebox("panel", "DeckPanel", Box(t.Surface, CardRadius, 12, 12, t.Border));
        theme.SetTypeVariation("ToastPanel", "PanelContainer");
        theme.SetStylebox("panel", "ToastPanel", Box(t.Text with { A = 235 }, 18, 22, 14));
        theme.SetTypeVariation("ToastErrorPanel", "PanelContainer");
        theme.SetStylebox("panel", "ToastErrorPanel", Box(t.Danger, 18, 22, 14));
        theme.SetStylebox("panel", "Panel", Box(t.Background, 0, 0, 0));

        // Campos de texto.
        theme.SetStylebox("normal", "LineEdit", Box(t.SurfaceAlt, ControlRadius, 22, 16, t.Border));
        theme.SetStylebox("focus", "LineEdit", Outline(t.Accent, ControlRadius));
        theme.SetStylebox("read_only", "LineEdit", Box(t.Surface, ControlRadius, 22, 16));
        theme.SetColor("font_color", "LineEdit", text);
        theme.SetColor("font_placeholder_color", "LineEdit", muted);
        theme.SetColor("caret_color", "LineEdit", accent);
        theme.SetColor("selection_color", "LineEdit", UiTheme.ToGodot(t.AccentSoft));
        theme.SetColor("clear_button_color", "LineEdit", muted);
        theme.SetColor("clear_button_color_pressed", "LineEdit", accent);

        // Desplegables y menús.
        theme.SetStylebox("normal", "OptionButton", Box(t.Button, ControlRadius, 18, 14));
        theme.SetStylebox("hover", "OptionButton", Box(t.ButtonHover, ControlRadius, 18, 14));
        theme.SetStylebox("pressed", "OptionButton", Box(t.ButtonPressed, ControlRadius, 18, 14));
        theme.SetStylebox("focus", "OptionButton", Outline(t.Accent, ControlRadius));
        theme.SetColor("font_color", "OptionButton", text);
        theme.SetColor("font_hover_color", "OptionButton", text);
        theme.SetColor("font_pressed_color", "OptionButton", text);
        theme.SetStylebox("panel", "PopupMenu", Box(t.Surface, ControlRadius, 10, 10, t.Border));
        theme.SetStylebox("hover", "PopupMenu", Box(t.AccentSoft, 10, 10, 8));
        theme.SetColor("font_color", "PopupMenu", text);
        theme.SetColor("font_hover_color", "PopupMenu", text);
        theme.SetFontSize("font_size", "PopupMenu", 24);
        theme.SetConstant("v_separation", "PopupMenu", 18);

        // Casillas y deslizadores.
        theme.SetColor("font_color", "CheckButton", text);
        theme.SetColor("font_pressed_color", "CheckButton", text);
        theme.SetStylebox("slider", "HSlider", Box(t.Border, 6, 0, 4));
        theme.SetStylebox("grabber_area", "HSlider", Box(t.Accent, 6, 0, 4));
        theme.SetStylebox("grabber_area_highlight", "HSlider", Box(t.Accent, 6, 0, 4));

        // Barras de desplazamiento discretas.
        var grabber = Box(t.Border, 6, 0, 0);
        theme.SetStylebox("scroll", "VScrollBar", new StyleBoxEmpty());
        theme.SetStylebox("grabber", "VScrollBar", grabber);
        theme.SetStylebox("grabber_highlight", "VScrollBar", grabber);
        theme.SetStylebox("grabber_pressed", "VScrollBar", Box(t.Accent, 6, 0, 0));

        // Diálogos del selector de color.
        theme.SetStylebox("panel", "PopupPanel", Box(t.Surface, ControlRadius, 16, 16, t.Border));

        // Variantes tipográficas.
        theme.SetTypeVariation("TitleLabel", "Label");
        theme.SetFont("font", "TitleLabel", fonts.Serif);
        theme.SetFontSize("font_size", "TitleLabel", 34);
        theme.SetTypeVariation("HeadingLabel", "Label");
        theme.SetFont("font", "HeadingLabel", fonts.SemiBold);
        theme.SetFontSize("font_size", "HeadingLabel", 26);
        theme.SetTypeVariation("MutedLabel", "Label");
        theme.SetColor("font_color", "MutedLabel", muted);
        theme.SetFontSize("font_size", "MutedLabel", 21);
        theme.SetTypeVariation("AccentLabel", "Label");
        theme.SetColor("font_color", "AccentLabel", accent);
        theme.SetFont("font", "AccentLabel", fonts.SemiBold);
        theme.SetFontSize("font_size", "AccentLabel", 20);
        theme.SetTypeVariation("ToastLabel", "Label");
        theme.SetColor("font_color", "ToastLabel", UiTheme.ToGodot(t.Background));
        theme.SetFontSize("font_size", "ToastLabel", 22);
        return theme;
    }

    /// <summary>Caja redondeada rellena.</summary>
    /// <param name="fill">Relleno.</param>
    /// <param name="radius">Radio.</param>
    /// <param name="padX">Margen horizontal interior.</param>
    /// <param name="padY">Margen vertical interior.</param>
    /// <param name="border">Borde opcional (1,5 px).</param>
    /// <returns>Estilo.</returns>
    public static StyleBoxFlat Box(RgbaColor fill, int radius, int padX, int padY, RgbaColor? border = null)
    {
        var box = new StyleBoxFlat
        {
            BgColor = UiTheme.ToGodot(fill),
            ContentMarginLeft = padX,
            ContentMarginRight = padX,
            ContentMarginTop = padY,
            ContentMarginBottom = padY,
            AntiAliasing = true,
        };
        box.SetCornerRadiusAll(radius);
        if (border is { } b)
        {
            box.BorderColor = UiTheme.ToGodot(b);
            box.SetBorderWidthAll(2);
        }

        return box;
    }

    private static StyleBoxFlat Outline(RgbaColor color, int radius)
    {
        var box = new StyleBoxFlat { DrawCenter = false, BorderColor = UiTheme.ToGodot(color), AntiAliasing = true };
        box.SetBorderWidthAll(3);
        box.SetCornerRadiusAll(radius);
        box.SetExpandMarginAll(2);
        return box;
    }
}
#endif
