using System;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.UI.ThemeEngine;

/// <summary>
/// Colores derivados de una paleta (<see cref="ThemeConfig"/>): estados de botones, texto secundario, bordes,
/// indicadores y colores del dial. Se calculan una vez por cambio de tema (nunca por fotograma) y garantizan
/// los mínimos de contraste WCAG 2.1 incluso con paletas personalizadas.
/// </summary>
/// <remarks>Independiente de Godot para poder probarse; la capa visual lo convierte con <c>GodotThemeFactory</c>.</remarks>
public sealed record ThemeTokens
{
    private ThemeTokens(ThemeConfig palette)
    {
        Palette = palette;
        bool dark = ColorContrast.RelativeLuminance(palette.Background) < 0.2;
        Background = palette.Background;
        Surface = palette.Surface;
        SurfaceAlt = ColorContrast.Mix(palette.Surface, palette.Text, 0.05f);
        Button = palette.Button;
        ButtonHover = ColorContrast.Mix(palette.Button, palette.Text, 0.08f);
        ButtonPressed = ColorContrast.Mix(palette.Button, palette.Accent, 0.30f);
        Text = palette.Text;
        TextMuted = ColorContrast.EnsureContrast(ColorContrast.Mix(palette.Text, palette.Surface, 0.38f), palette.Surface);
        TextOnButtonPressed = ColorContrast.EnsureContrast(palette.Text, ButtonPressed);
        Border = ColorContrast.Mix(palette.Surface, palette.Text, 0.16f);
        Accent = palette.Accent;
        OnAccent = ColorContrast.Ratio(RgbaColor.White, palette.Accent) >= ColorContrast.Ratio(RgbaColor.Black, palette.Accent)
            ? RgbaColor.White
            : RgbaColor.Black;
        AccentSoft = ColorContrast.Mix(palette.Surface, palette.Accent, 0.20f);
        Positive = ColorContrast.EnsureContrast(new RgbaColor(0x3F, 0xA3, 0x5B), palette.Surface, ThemeConfig.MinimumUiContrast);
        Danger = ColorContrast.EnsureContrast(new RgbaColor(0xD0, 0x45, 0x3A), palette.Surface, ThemeConfig.MinimumUiContrast);
        OnDanger = ColorContrast.Ratio(RgbaColor.White, Danger) >= ColorContrast.Ratio(RgbaColor.Black, Danger) ? RgbaColor.White : RgbaColor.Black;
        Warning = ColorContrast.EnsureContrast(new RgbaColor(0xD9, 0x9A, 0x1E), palette.Surface, ThemeConfig.MinimumUiContrast);
        Favorite = ColorContrast.EnsureContrast(new RgbaColor(0xF2, 0xB2, 0x2E), palette.Surface, ThemeConfig.MinimumUiContrast);
        DialFace = palette.Mode == ThemeMode.NocheOled ? RgbaColor.Black : ColorContrast.Mix(palette.Surface, palette.Background, dark ? 0.5f : 0.25f);
        DialScale = ColorContrast.EnsureContrast(ColorContrast.Mix(palette.Text, DialFace, 0.15f), DialFace);
        DialMinor = ColorContrast.Mix(DialScale, DialFace, 0.55f);
        Needle = ColorContrast.EnsureContrast(palette.Accent, DialFace, ThemeConfig.MinimumUiContrast);
        LcdBackground = palette.Mode == ThemeMode.NocheOled ? RgbaColor.Black : ColorContrast.Mix(palette.Background, RgbaColor.Black, dark ? 0.35f : 0.82f);
        LcdText = ColorContrast.EnsureContrast(ColorContrast.Mix(palette.Accent, RgbaColor.White, 0.25f), LcdBackground, 7.0);
        LcdDim = ColorContrast.Mix(LcdBackground, LcdText, 0.26f);
        MeterLow = Positive;
        MeterMid = Warning;
        MeterHigh = Danger;
        MeterOff = ColorContrast.Mix(palette.Surface, palette.Text, 0.10f);
        IsDark = dark;
    }

    /// <summary>Paleta de origen.</summary>
    public ThemeConfig Palette { get; }

    /// <summary>Indica si el tema es oscuro (fondo con luminancia &lt; 0,2).</summary>
    public bool IsDark { get; }

    /// <summary>Fondo principal.</summary>
    public RgbaColor Background { get; }

    /// <summary>Tarjetas.</summary>
    public RgbaColor Surface { get; }

    /// <summary>Superficie alternativa (filas pares, campos de texto).</summary>
    public RgbaColor SurfaceAlt { get; }

    /// <summary>Botón en reposo.</summary>
    public RgbaColor Button { get; }

    /// <summary>Botón bajo el puntero.</summary>
    public RgbaColor ButtonHover { get; }

    /// <summary>Botón pulsado o activo.</summary>
    public RgbaColor ButtonPressed { get; }

    /// <summary>Texto principal.</summary>
    public RgbaColor Text { get; }

    /// <summary>Texto secundario (contraste ≥ 4,5 sobre superficie).</summary>
    public RgbaColor TextMuted { get; }

    /// <summary>Texto legible sobre un botón activo.</summary>
    public RgbaColor TextOnButtonPressed { get; }

    /// <summary>Bordes y separadores.</summary>
    public RgbaColor Border { get; }

    /// <summary>Acento.</summary>
    public RgbaColor Accent { get; }

    /// <summary>Texto sobre el acento (blanco o negro, el de mayor contraste).</summary>
    public RgbaColor OnAccent { get; }

    /// <summary>Acento suave para fondos de selección.</summary>
    public RgbaColor AccentSoft { get; }

    /// <summary>Indicador positivo (estéreo, RDS, señal buena).</summary>
    public RgbaColor Positive { get; }

    /// <summary>Indicador de error.</summary>
    public RgbaColor Danger { get; }

    /// <summary>Texto sobre el color de error (blanco o negro, el de mayor contraste).</summary>
    public RgbaColor OnDanger { get; }

    /// <summary>Indicador de aviso.</summary>
    public RgbaColor Warning { get; }

    /// <summary>Estrella de favorita.</summary>
    public RgbaColor Favorite { get; }

    /// <summary>Fondo del dial.</summary>
    public RgbaColor DialFace { get; }

    /// <summary>Marcas principales y números del dial.</summary>
    public RgbaColor DialScale { get; }

    /// <summary>Marcas secundarias del dial.</summary>
    public RgbaColor DialMinor { get; }

    /// <summary>Aguja del dial.</summary>
    public RgbaColor Needle { get; }

    /// <summary>Fondo de la pantalla de frecuencia.</summary>
    public RgbaColor LcdBackground { get; }

    /// <summary>Dígitos de la pantalla de frecuencia (contraste ≥ 7).</summary>
    public RgbaColor LcdText { get; }

    /// <summary>Segmentos apagados de la pantalla.</summary>
    public RgbaColor LcdDim { get; }

    /// <summary>Vúmetro, zona baja.</summary>
    public RgbaColor MeterLow { get; }

    /// <summary>Vúmetro, zona media.</summary>
    public RgbaColor MeterMid { get; }

    /// <summary>Vúmetro, zona alta.</summary>
    public RgbaColor MeterHigh { get; }

    /// <summary>Vúmetro, segmento apagado.</summary>
    public RgbaColor MeterOff { get; }

    /// <summary>Calcula los colores derivados de una paleta.</summary>
    /// <param name="palette">Paleta.</param>
    /// <returns>Colores derivados.</returns>
    /// <exception cref="ArgumentNullException">Si es nula.</exception>
    public static ThemeTokens From(ThemeConfig palette) => new(palette ?? throw new ArgumentNullException(nameof(palette)));
}
