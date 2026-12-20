using System;
using System.Globalization;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Core.Models;

/// <summary>Modo visual de la aplicación.</summary>
public enum ThemeMode : byte
{
    /// <summary>Claro: luminoso, alto contraste, tonos cálidos.</summary>
    Claro = 0,

    /// <summary>Oscuro: grises profundos y superficies elevadas suaves.</summary>
    Oscuro = 1,

    /// <summary>Noche OLED: fondo negro puro #000000 y acento sutil monocromático.</summary>
    NocheOled = 2,

    /// <summary>Personalizado por el usuario con validación de contraste.</summary>
    Personalizado = 3,
}

/// <summary>Paradigma estético de la interfaz.</summary>
public enum ViewStyle : byte
{
    /// <summary>Tarjetas limpias, buscador y listas.</summary>
    Moderna = 0,

    /// <summary>Dial analógico, aguja, vúmetro y estética Hi-Fi.</summary>
    Analogica = 1,
}

/// <summary>
/// Color RGBA de 8 bits por canal (4 bytes, sin referencias). Independiente de Godot para que el núcleo
/// sea comprobable; la capa de UI lo convierte a <c>Godot.Color</c>.
/// </summary>
/// <param name="R">Rojo 0–255.</param>
/// <param name="G">Verde 0–255.</param>
/// <param name="B">Azul 0–255.</param>
/// <param name="A">Alfa 0–255 (255 = opaco).</param>
public readonly record struct RgbaColor(byte R, byte G, byte B, byte A = 255)
{
    /// <summary>Negro puro opaco.</summary>
    public static readonly RgbaColor Black = new(0, 0, 0);

    /// <summary>Blanco puro opaco.</summary>
    public static readonly RgbaColor White = new(255, 255, 255);

    /// <summary>
    /// Interpreta «#RGB», «#RRGGBB» o «#RRGGBBAA» (el «#» es opcional) sin asignar memoria.
    /// </summary>
    /// <param name="text">Texto hexadecimal.</param>
    /// <param name="color">Color resultante.</param>
    /// <returns><c>true</c> si el formato es válido.</returns>
    public static bool TryParseHex(ReadOnlySpan<char> text, out RgbaColor color)
    {
        color = default;
        text = text.Trim();
        if (!text.IsEmpty && text[0] == '#')
        {
            text = text[1..];
        }

        if (text.Length == 3)
        {
            if (!TryNibble(text[0], out byte r) || !TryNibble(text[1], out byte g) || !TryNibble(text[2], out byte b))
            {
                return false;
            }

            color = new RgbaColor((byte)(r * 17), (byte)(g * 17), (byte)(b * 17));
            return true;
        }

        if (text.Length is not (6 or 8))
        {
            return false;
        }

        if (!byte.TryParse(text[0..2], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte rr)
            || !byte.TryParse(text[2..4], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte gg)
            || !byte.TryParse(text[4..6], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte bb))
        {
            return false;
        }

        byte aa = 255;
        if (text.Length == 8 && !byte.TryParse(text[6..8], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out aa))
        {
            return false;
        }

        color = new RgbaColor(rr, gg, bb, aa);
        return true;
    }

    /// <summary>Interpreta un color hexadecimal o lanza excepción.</summary>
    /// <param name="text">Texto hexadecimal.</param>
    /// <returns>El color.</returns>
    /// <exception cref="FormatException">Si el formato no es válido.</exception>
    public static RgbaColor FromHex(string text) =>
        TryParseHex(text, out RgbaColor c) ? c : throw new FormatException($"Color hexadecimal no válido: «{text}».");

    /// <summary>Escribe «#RRGGBBAA» en el búfer sin asignar memoria.</summary>
    /// <param name="destination">Búfer de al menos 9 caracteres.</param>
    /// <param name="charsWritten">Caracteres escritos.</param>
    /// <returns><c>true</c> si cupo.</returns>
    public bool TryFormatHex(Span<char> destination, out int charsWritten)
    {
        charsWritten = 0;
        if (destination.Length < 9)
        {
            return false;
        }

        destination[0] = '#';
        WriteByte(destination[1..], R);
        WriteByte(destination[3..], G);
        WriteByte(destination[5..], B);
        WriteByte(destination[7..], A);
        charsWritten = 9;
        return true;
    }

    /// <summary>Devuelve «#RRGGBBAA» (asigna una cadena; usar solo al persistir).</summary>
    /// <returns>Representación hexadecimal.</returns>
    public string ToHex()
    {
        Span<char> buffer = stackalloc char[9];
        TryFormatHex(buffer, out _);
        return new string(buffer);
    }

    private static void WriteByte(Span<char> dst, byte value)
    {
        const string digits = "0123456789ABCDEF";
        dst[0] = digits[value >> 4];
        dst[1] = digits[value & 0xF];
    }

    private static bool TryNibble(char c, out byte value)
    {
        int v = c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'a' and <= 'f' => c - 'a' + 10,
            >= 'A' and <= 'F' => c - 'A' + 10,
            _ => -1,
        };
        value = (byte)Math.Max(v, 0);
        return v >= 0;
    }
}

/// <summary>
/// Paleta completa de un tema. Inmutable; los temas predefinidos son instancias estáticas compartidas.
/// </summary>
/// <param name="Mode">Modo al que pertenece la paleta.</param>
/// <param name="Background">Color de fondo principal.</param>
/// <param name="Surface">Color de tarjetas y superficies elevadas.</param>
/// <param name="Button">Color de botones.</param>
/// <param name="Text">Color del texto principal.</param>
/// <param name="Accent">Color de acento (aguja del dial, selección, indicadores).</param>
public sealed record ThemeConfig(
    ThemeMode Mode,
    RgbaColor Background,
    RgbaColor Surface,
    RgbaColor Button,
    RgbaColor Text,
    RgbaColor Accent)
{
    /// <summary>Contraste mínimo exigido entre texto y fondo/superficie (WCAG 2.1 AA, texto normal).</summary>
    public const double MinimumTextContrast = 4.5;

    /// <summary>Contraste mínimo exigido para el acento y los botones frente al fondo (WCAG 2.1, elementos no textuales).</summary>
    public const double MinimumUiContrast = 3.0;

    /// <summary>Tema claro predefinido: papel cálido y tinta casi negra.</summary>
    public static readonly ThemeConfig Claro = new(
        ThemeMode.Claro,
        Background: new RgbaColor(0xF7, 0xF4, 0xEE),
        Surface: new RgbaColor(0xFF, 0xFF, 0xFF),
        Button: new RgbaColor(0xE9, 0xE3, 0xD8),
        Text: new RgbaColor(0x1C, 0x1B, 0x19),
        Accent: new RgbaColor(0xB4, 0x4A, 0x12));

    /// <summary>Tema oscuro predefinido: grises profundos y superficies elevadas suaves.</summary>
    public static readonly ThemeConfig Oscuro = new(
        ThemeMode.Oscuro,
        Background: new RgbaColor(0x16, 0x18, 0x1C),
        Surface: new RgbaColor(0x22, 0x25, 0x2B),
        Button: new RgbaColor(0x2E, 0x32, 0x3A),
        Text: new RgbaColor(0xEC, 0xEA, 0xE5),
        Accent: new RgbaColor(0xE8, 0xB0, 0x4B));

    /// <summary>Tema Noche OLED: fondo negro absoluto #000000, monocromo con acento sutil.</summary>
    public static readonly ThemeConfig NocheOled = new(
        ThemeMode.NocheOled,
        Background: RgbaColor.Black,
        Surface: new RgbaColor(0x0A, 0x0A, 0x0A),
        Button: new RgbaColor(0x14, 0x14, 0x14),
        Text: new RgbaColor(0xC8, 0xC8, 0xC8),
        Accent: new RgbaColor(0x8F, 0xA3, 0xB8));

    /// <summary>Obtiene la paleta predefinida de un modo (para «Personalizado» devuelve la base oscura).</summary>
    /// <param name="mode">Modo.</param>
    /// <returns>La paleta predefinida.</returns>
    public static ThemeConfig PresetFor(ThemeMode mode) => mode switch
    {
        ThemeMode.Claro => Claro,
        ThemeMode.Oscuro => Oscuro,
        ThemeMode.NocheOled => NocheOled,
        ThemeMode.Personalizado => Oscuro with { Mode = ThemeMode.Personalizado },
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Modo de tema no válido."),
    };

    /// <summary>Evalúa la legibilidad de la paleta según WCAG 2.1.</summary>
    /// <returns>Informe con los contrastes calculados y si se cumplen los mínimos.</returns>
    public ContrastReport Evaluate() => new(
        ColorContrast.Ratio(Text, Background),
        ColorContrast.Ratio(Text, Surface),
        ColorContrast.Ratio(Text, Button),
        ColorContrast.Ratio(Accent, Background));
}

/// <summary>Resultado de la validación de contraste de un tema.</summary>
/// <param name="TextOnBackground">Contraste texto/fondo.</param>
/// <param name="TextOnSurface">Contraste texto/superficie.</param>
/// <param name="TextOnButton">Contraste texto/botón.</param>
/// <param name="AccentOnBackground">Contraste acento/fondo.</param>
public readonly record struct ContrastReport(
    double TextOnBackground,
    double TextOnSurface,
    double TextOnButton,
    double AccentOnBackground)
{
    /// <summary>Indica si todos los pares cumplen los mínimos de <see cref="ThemeConfig"/>.</summary>
    public bool IsAccessible =>
        TextOnBackground >= ThemeConfig.MinimumTextContrast
        && TextOnSurface >= ThemeConfig.MinimumTextContrast
        && TextOnButton >= ThemeConfig.MinimumTextContrast
        && AccentOnBackground >= ThemeConfig.MinimumUiContrast;
}
