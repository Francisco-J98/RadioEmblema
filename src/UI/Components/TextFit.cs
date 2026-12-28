#if GODOT
using System;
using Godot;

namespace RadioEmblema.UI.Components;

/// <summary>Ajuste de textos al ancho disponible para los componentes que se dibujan a mano.</summary>
public static class TextFit
{
    /// <summary>Recorta un texto con «…» para que quepa en el ancho indicado (búsqueda binaria, O(log n) medidas).</summary>
    /// <param name="font">Fuente.</param>
    /// <param name="text">Texto.</param>
    /// <param name="size">Tamaño de letra.</param>
    /// <param name="width">Ancho máximo.</param>
    /// <returns>El mismo texto si cabe; si no, una copia recortada (asigna: cachear el resultado).</returns>
    public static string Ellipsize(Font font, string text, int size, float width)
    {
        ArgumentNullException.ThrowIfNull(font);
        if (string.IsNullOrEmpty(text) || width <= 0f || font.GetStringSize(text, HorizontalAlignment.Left, -1, size).X <= width)
        {
            return text ?? string.Empty;
        }

        int lo = 0;
        int hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (font.GetStringSize(string.Concat(text.AsSpan(0, mid), "…"), HorizontalAlignment.Left, -1, size).X <= width)
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return string.Concat(text.AsSpan(0, lo).TrimEnd(), "…");
    }
}
#endif
