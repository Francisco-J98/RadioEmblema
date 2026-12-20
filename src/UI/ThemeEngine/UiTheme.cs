#if GODOT
using System;
using Godot;
using RadioEmblema.Core.Models;

namespace RadioEmblema.UI.ThemeEngine;

/// <summary>
/// Acceso global de solo lectura, desde el hilo principal, a los colores y tipografías del tema activo para los
/// componentes que se dibujan a mano (<c>_Draw</c>). Lo actualiza <see cref="GodotThemeFactory"/> en cada cambio de tema;
/// los componentes reaccionan a <c>NotificationThemeChanged</c> y se repintan.
/// </summary>
public static class UiTheme
{
    /// <summary>Colores derivados del tema activo.</summary>
    public static ThemeTokens Tokens { get; internal set; } = ThemeTokens.From(ThemeConfig.Oscuro);

    /// <summary>Tipografías de la aplicación.</summary>
    public static UiFonts Fonts { get; } = new();

    /// <summary>Convierte un color del núcleo a Godot.</summary>
    /// <param name="c">Color RGBA de 8 bits.</param>
    /// <returns>Color de Godot.</returns>
    public static Color ToGodot(RgbaColor c) => Color.Color8(c.R, c.G, c.B, c.A);

    /// <summary>Convierte un color de Godot al núcleo (redondeo por canal).</summary>
    /// <param name="c">Color de Godot.</param>
    /// <returns>Color RGBA.</returns>
    public static RgbaColor FromGodot(Color c) => new(
        (byte)Math.Clamp(Mathf.RoundToInt(c.R * 255f), 0, 255),
        (byte)Math.Clamp(Mathf.RoundToInt(c.G * 255f), 0, 255),
        (byte)Math.Clamp(Mathf.RoundToInt(c.B * 255f), 0, 255),
        (byte)Math.Clamp(Mathf.RoundToInt(c.A * 255f), 0, 255));
}

/// <summary>Tipografías (OFL) de <c>res://assets/fonts</c>, cargadas una sola vez.</summary>
public sealed class UiFonts
{
    private Font? _regular;
    private Font? _semiBold;
    private Font? _bold;
    private Font? _serif;
    private Font? _mono;

    /// <summary>Texto general (Inter Regular).</summary>
    public Font Regular => _regular ??= Load("Inter-Regular.ttf");

    /// <summary>Énfasis (Inter SemiBold).</summary>
    public Font SemiBold => _semiBold ??= Load("Inter-SemiBold.ttf");

    /// <summary>Titulares cortos (Inter Bold).</summary>
    public Font Bold => _bold ??= Load("Inter-Bold.ttf");

    /// <summary>Títulos editoriales (Source Serif 4 SemiBold).</summary>
    public Font Serif => _serif ??= Load("SourceSerif4-SemiBold.ttf");

    /// <summary>Pantalla de frecuencia (JetBrains Mono Medium, cifras tabulares).</summary>
    public Font Mono => _mono ??= Load("JetBrainsMono-Medium.ttf");

    private static Font Load(string file)
    {
        string path = "res://assets/fonts/" + file;
        return ResourceLoader.Exists(path) && GD.Load<FontFile>(path) is { } font ? font : ThemeDB.FallbackFont;
    }
}
#endif
