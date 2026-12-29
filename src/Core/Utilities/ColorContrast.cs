using System;
using RadioEmblema.Core.Models;

namespace RadioEmblema.Core.Utilities;

/// <summary>
/// Cálculo de contraste WCAG 2.1 entre colores, usado para validar los temas personalizados
/// y para proponer automáticamente un color de texto legible. Sin asignaciones, O(1).
/// </summary>
public static class ColorContrast
{
    /// <summary>Luminancia relativa WCAG de un color (0 = negro, 1 = blanco). El alfa se ignora.</summary>
    /// <param name="color">Color.</param>
    /// <returns>Luminancia relativa.</returns>
    public static double RelativeLuminance(RgbaColor color) =>
        (0.2126 * Linearize(color.R)) + (0.7152 * Linearize(color.G)) + (0.0722 * Linearize(color.B));

    /// <summary>Razón de contraste entre dos colores, de 1:1 a 21:1.</summary>
    /// <param name="foreground">Color de primer plano.</param>
    /// <param name="background">Color de fondo.</param>
    /// <returns>Razón de contraste (≥ 1).</returns>
    public static double Ratio(RgbaColor foreground, RgbaColor background)
    {
        double l1 = RelativeLuminance(foreground);
        double l2 = RelativeLuminance(background);
        double lighter = Math.Max(l1, l2);
        double darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    /// <summary>Indica si el par cumple un contraste mínimo.</summary>
    /// <param name="foreground">Primer plano.</param>
    /// <param name="background">Fondo.</param>
    /// <param name="minimum">Mínimo exigido (4,5 para texto AA).</param>
    /// <returns><c>true</c> si lo cumple.</returns>
    public static bool Meets(RgbaColor foreground, RgbaColor background, double minimum = ThemeConfig.MinimumTextContrast) =>
        Ratio(foreground, background) >= minimum;

    /// <summary>
    /// Ajusta el primer plano aclarándolo u oscureciéndolo (conservando el tono) hasta alcanzar el contraste mínimo.
    /// Si no es posible, devuelve blanco o negro, el que más contraste tenga.
    /// </summary>
    /// <param name="foreground">Color propuesto por el usuario.</param>
    /// <param name="background">Fondo sobre el que se dibuja.</param>
    /// <param name="minimum">Contraste mínimo.</param>
    /// <returns>Color corregido.</returns>
    public static RgbaColor EnsureContrast(RgbaColor foreground, RgbaColor background, double minimum = ThemeConfig.MinimumTextContrast)
    {
        if (Meets(foreground, background, minimum))
        {
            return foreground;
        }

        bool darkBackground = RelativeLuminance(background) < 0.5;
        RgbaColor target = darkBackground ? RgbaColor.White : RgbaColor.Black;

        // Búsqueda binaria de la mezcla mínima hacia blanco/negro que cumpla el contraste (16 iteraciones).
        float lo = 0f;
        float hi = 1f;
        for (int i = 0; i < 16; i++)
        {
            float mid = (lo + hi) / 2f;
            if (Meets(Mix(foreground, target, mid), background, minimum))
            {
                hi = mid;
            }
            else
            {
                lo = mid;
            }
        }

        RgbaColor candidate = Mix(foreground, target, hi);
        if (Meets(candidate, background, minimum))
        {
            return candidate;
        }

        return Ratio(RgbaColor.White, background) >= Ratio(RgbaColor.Black, background)
            ? RgbaColor.White with { A = foreground.A }
            : RgbaColor.Black with { A = foreground.A };
    }

    /// <summary>Interpolación lineal por canal entre dos colores (alfa del primero).</summary>
    /// <param name="a">Color origen.</param>
    /// <param name="b">Color destino.</param>
    /// <param name="t">Mezcla 0–1.</param>
    /// <returns>Color mezclado.</returns>
    public static RgbaColor Mix(RgbaColor a, RgbaColor b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new RgbaColor(Lerp(a.R, b.R, t), Lerp(a.G, b.G, t), Lerp(a.B, b.B, t), a.A);
    }

    private static byte Lerp(byte a, byte b, float t) => (byte)MathF.Round(a + ((b - a) * t));

    private static double Linearize(byte channel)
    {
        double c = channel / 255d;
        return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }
}
