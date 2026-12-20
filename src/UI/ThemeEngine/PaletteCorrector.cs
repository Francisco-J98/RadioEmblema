using System;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.UI.ThemeEngine;

/// <summary>
/// Corrige automáticamente una paleta personalizada para que cumpla los mínimos de contraste WCAG 2.1
/// (texto 4,5:1 sobre fondo, tarjetas y botones; acento 3:1 sobre fondo) alterando lo menos posible la
/// elección del usuario. O(1), sin asignaciones salvo el registro resultante.
/// </summary>
public static class PaletteCorrector
{
    /// <summary>Corrige la paleta.</summary>
    /// <param name="palette">Paleta propuesta.</param>
    /// <returns>Paleta accesible (la misma instancia si ya lo era).</returns>
    /// <remarks>
    /// Estrategia: 1) se ajusta el texto (aclarándolo u oscureciéndolo) contra la superficie con menos contraste;
    /// 2) si aún falla alguna superficie, se acercan fondo, tarjetas y botones al color de fondo opuesto al texto;
    /// 3) el acento se ajusta contra el fondo. El resultado siempre es accesible.
    /// </remarks>
    public static ThemeConfig AutoCorrect(ThemeConfig palette)
    {
        ArgumentNullException.ThrowIfNull(palette);
        if (palette.Evaluate().IsAccessible)
        {
            return palette;
        }

        RgbaColor bg = palette.Background;
        RgbaColor surface = palette.Surface;
        RgbaColor button = palette.Button;
        RgbaColor text = palette.Text;
        for (int pass = 0; pass < 3; pass++)
        {
            text = ColorContrast.EnsureContrast(text, Worst(text, bg, surface, button));
        }

        if (!AllMeet(text, bg, surface, button))
        {
            // El texto no puede contrastar con todas: el texto pasa a blanco o negro y las superficies se acercan al extremo opuesto.
            bool lightText = ColorContrast.RelativeLuminance(text) >= 0.5;
            text = lightText ? RgbaColor.White : RgbaColor.Black;
            RgbaColor target = lightText ? RgbaColor.Black : RgbaColor.White;
            bg = Approach(bg, target, text);
            surface = Approach(surface, target, text);
            button = Approach(button, target, text);
        }

        RgbaColor accent = ColorContrast.EnsureContrast(palette.Accent, bg, ThemeConfig.MinimumUiContrast);
        return palette with { Background = bg, Surface = surface, Button = button, Text = text, Accent = accent };
    }

    private static RgbaColor Worst(RgbaColor text, RgbaColor a, RgbaColor b, RgbaColor c)
    {
        double ra = ColorContrast.Ratio(text, a);
        double rb = ColorContrast.Ratio(text, b);
        double rc = ColorContrast.Ratio(text, c);
        return ra <= rb && ra <= rc ? a : rb <= rc ? b : c;
    }

    private static bool AllMeet(RgbaColor text, RgbaColor a, RgbaColor b, RgbaColor c) =>
        ColorContrast.Meets(text, a) && ColorContrast.Meets(text, b) && ColorContrast.Meets(text, c);

    private static RgbaColor Approach(RgbaColor surface, RgbaColor target, RgbaColor text)
    {
        for (int i = 0; i <= 20 && !ColorContrast.Meets(text, surface); i++)
        {
            surface = ColorContrast.Mix(surface, target, 0.1f);
        }

        return ColorContrast.Meets(text, surface) ? surface : target;
    }
}
