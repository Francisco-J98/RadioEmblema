#if GODOT
using System;
using Godot;

namespace RadioEmblema.UI.Components;

/// <summary>Iconos disponibles (dibujados con vectores: nítidos a cualquier densidad y sin archivos de imagen).</summary>
public enum IconKind : byte
{
    /// <summary>Sin icono.</summary>
    Ninguno = 0,

    /// <summary>Encendido.</summary>
    Encendido,

    /// <summary>Altavoz.</summary>
    Altavoz,

    /// <summary>Altavoz silenciado.</summary>
    Silencio,

    /// <summary>Reproducir.</summary>
    Reproducir,

    /// <summary>Pausa.</summary>
    Pausa,

    /// <summary>Anterior.</summary>
    Anterior,

    /// <summary>Siguiente.</summary>
    Siguiente,

    /// <summary>Menos (sintonía fina).</summary>
    Menos,

    /// <summary>Más (sintonía fina).</summary>
    Mas,

    /// <summary>Escaneo (lupa sobre onda).</summary>
    Escanear,

    /// <summary>Estrella vacía.</summary>
    Estrella,

    /// <summary>Estrella rellena.</summary>
    EstrellaLlena,

    /// <summary>Onda de radio (banda).</summary>
    Onda,

    /// <summary>Globo (Internet).</summary>
    Internet,

    /// <summary>Conector USB.</summary>
    Usb,

    /// <summary>Engranaje (ajustes).</summary>
    Ajustes,

    /// <summary>Dial analógico.</summary>
    Dial,

    /// <summary>Lista (vista moderna).</summary>
    Lista,

    /// <summary>Cerrar.</summary>
    Cerrar,

    /// <summary>Búsqueda.</summary>
    Buscar,
}

/// <summary>Dibujo de iconos con primitivas de <see cref="CanvasItem"/>. Sin asignaciones salvo los polígonos estáticos.</summary>
public static class VectorIcons
{
    private static readonly Vector2[] StarUnit = BuildStar();
    private static readonly Vector2[] StarScratch = new Vector2[10];
    private static readonly Vector2[] Tri = new Vector2[3];
    private static readonly Vector2[] Hex = new Vector2[6];

    /// <summary>Dibuja un icono centrado en un rectángulo.</summary>
    /// <param name="ci">Lienzo.</param>
    /// <param name="kind">Icono.</param>
    /// <param name="rect">Área (se usa el cuadrado inscrito).</param>
    /// <param name="color">Color.</param>
    public static void Draw(CanvasItem ci, IconKind kind, Rect2 rect, Color color)
    {
        float s = Mathf.Min(rect.Size.X, rect.Size.Y);
        Vector2 c = rect.GetCenter();
        float w = Mathf.Max(2f, s * 0.085f);
        float r = s * 0.5f;
        switch (kind)
        {
            case IconKind.Encendido:
                ci.DrawArc(c, r * 0.72f, Mathf.DegToRad(-60), Mathf.DegToRad(240), 40, color, w, true);
                ci.DrawLine(c + new Vector2(0, -r * 0.95f), c + new Vector2(0, -r * 0.15f), color, w, true);
                break;
            case IconKind.Altavoz:
            case IconKind.Silencio:
                Speaker(ci, c, r, color, w);
                if (kind == IconKind.Altavoz)
                {
                    ci.DrawArc(c + new Vector2(r * 0.1f, 0), r * 0.45f, -0.9f, 0.9f, 16, color, w, true);
                    ci.DrawArc(c + new Vector2(r * 0.1f, 0), r * 0.8f, -0.9f, 0.9f, 20, color, w, true);
                }
                else
                {
                    Vector2 o = c + new Vector2(r * 0.55f, 0);
                    float d = r * 0.3f;
                    ci.DrawLine(o + new Vector2(-d, -d), o + new Vector2(d, d), color, w, true);
                    ci.DrawLine(o + new Vector2(-d, d), o + new Vector2(d, -d), color, w, true);
                }

                break;
            case IconKind.Reproducir:
                Fill(ci, color, c + new Vector2(-r * 0.45f, -r * 0.7f), c + new Vector2(r * 0.7f, 0), c + new Vector2(-r * 0.45f, r * 0.7f));
                break;
            case IconKind.Pausa:
                ci.DrawRect(new Rect2(c + new Vector2(-r * 0.55f, -r * 0.65f), new Vector2(r * 0.38f, r * 1.3f)), color);
                ci.DrawRect(new Rect2(c + new Vector2(r * 0.17f, -r * 0.65f), new Vector2(r * 0.38f, r * 1.3f)), color);
                break;
            case IconKind.Anterior:
            case IconKind.Siguiente:
                float dir = kind == IconKind.Siguiente ? 1f : -1f;
                Fill(ci, color, c + new Vector2(-r * 0.55f * dir, -r * 0.6f), c + new Vector2(r * 0.4f * dir, 0), c + new Vector2(-r * 0.55f * dir, r * 0.6f));
                ci.DrawRect(new Rect2(c + new Vector2(dir > 0 ? r * 0.42f : -r * 0.62f, -r * 0.6f), new Vector2(r * 0.2f, r * 1.2f)), color);
                break;
            case IconKind.Menos:
                ci.DrawLine(c + new Vector2(-r * 0.6f, 0), c + new Vector2(r * 0.6f, 0), color, w * 1.2f, true);
                break;
            case IconKind.Mas:
                ci.DrawLine(c + new Vector2(-r * 0.6f, 0), c + new Vector2(r * 0.6f, 0), color, w * 1.2f, true);
                ci.DrawLine(c + new Vector2(0, -r * 0.6f), c + new Vector2(0, r * 0.6f), color, w * 1.2f, true);
                break;
            case IconKind.Escanear:
                Wave(ci, c + new Vector2(-r * 0.15f, r * 0.15f), r * 0.75f, color, w);
                ci.DrawArc(c + new Vector2(r * 0.25f, -r * 0.25f), r * 0.38f, 0, Mathf.Tau, 28, color, w, true);
                ci.DrawLine(c + new Vector2(r * 0.52f, r * 0.02f), c + new Vector2(r * 0.85f, r * 0.35f), color, w * 1.2f, true);
                break;
            case IconKind.Estrella:
            case IconKind.EstrellaLlena:
                Star(ci, c, r * 0.92f, color, kind == IconKind.EstrellaLlena, w);
                break;
            case IconKind.Onda:
                Wave(ci, c, r * 0.9f, color, w);
                break;
            case IconKind.Internet:
                ci.DrawArc(c, r * 0.8f, 0, Mathf.Tau, 36, color, w, true);
                ci.DrawLine(c + new Vector2(-r * 0.8f, 0), c + new Vector2(r * 0.8f, 0), color, w * 0.8f, true);
                DrawEllipseArc(ci, c, r * 0.36f, r * 0.8f, color, w * 0.8f);
                ci.DrawLine(c + new Vector2(-r * 0.68f, -r * 0.4f), c + new Vector2(r * 0.68f, -r * 0.4f), color, w * 0.6f, true);
                ci.DrawLine(c + new Vector2(-r * 0.68f, r * 0.4f), c + new Vector2(r * 0.68f, r * 0.4f), color, w * 0.6f, true);
                break;
            case IconKind.Usb:
                ci.DrawLine(c + new Vector2(0, r * 0.75f), c + new Vector2(0, -r * 0.6f), color, w, true);
                Fill(ci, color, c + new Vector2(0, -r * 0.95f), c + new Vector2(r * 0.22f, -r * 0.58f), c + new Vector2(-r * 0.22f, -r * 0.58f));
                Line3(ci, color, w, c + new Vector2(0, r * 0.3f), c + new Vector2(-r * 0.45f, 0), c + new Vector2(-r * 0.45f, -r * 0.25f));
                Line3(ci, color, w, c + new Vector2(0, r * 0.1f), c + new Vector2(r * 0.45f, -r * 0.15f), c + new Vector2(r * 0.45f, -r * 0.35f));
                ci.DrawCircle(c + new Vector2(-r * 0.45f, -r * 0.33f), r * 0.13f, color);
                ci.DrawRect(new Rect2(c + new Vector2(r * 0.33f, -r * 0.55f), new Vector2(r * 0.24f, r * 0.22f)), color);
                ci.DrawCircle(c + new Vector2(0, r * 0.78f), r * 0.17f, color);
                break;
            case IconKind.Ajustes:
                for (int i = 0; i < 8; i++)
                {
                    float a = i * Mathf.Tau / 8f;
                    Vector2 d = new(Mathf.Cos(a), Mathf.Sin(a));
                    ci.DrawLine(c + (d * r * 0.55f), c + (d * r * 0.88f), color, w * 1.6f, true);
                }

                ci.DrawArc(c, r * 0.58f, 0, Mathf.Tau, 32, color, w * 1.3f, true);
                ci.DrawArc(c, r * 0.22f, 0, Mathf.Tau, 20, color, w, true);
                break;
            case IconKind.Dial:
                ci.DrawArc(c + new Vector2(0, r * 0.35f), r * 0.85f, Mathf.Pi * 1.1f, Mathf.Pi * 1.9f, 30, color, w, true);
                for (int i = 0; i <= 4; i++)
                {
                    float a = Mathf.Pi * (1.15f + (i * 0.175f));
                    Vector2 d = new(Mathf.Cos(a), Mathf.Sin(a));
                    ci.DrawLine(c + new Vector2(0, r * 0.35f) + (d * r * 0.62f), c + new Vector2(0, r * 0.35f) + (d * r * 0.85f), color, w * 0.8f, true);
                }

                ci.DrawLine(c + new Vector2(0, r * 0.35f), c + new Vector2(r * 0.35f, -r * 0.35f), color, w, true);
                ci.DrawCircle(c + new Vector2(0, r * 0.35f), r * 0.12f, color);
                break;
            case IconKind.Lista:
                for (int i = -1; i <= 1; i++)
                {
                    float y = i * r * 0.5f;
                    ci.DrawCircle(c + new Vector2(-r * 0.62f, y), r * 0.1f, color);
                    ci.DrawLine(c + new Vector2(-r * 0.35f, y), c + new Vector2(r * 0.75f, y), color, w, true);
                }

                break;
            case IconKind.Cerrar:
                ci.DrawLine(c + new Vector2(-r * 0.55f, -r * 0.55f), c + new Vector2(r * 0.55f, r * 0.55f), color, w * 1.1f, true);
                ci.DrawLine(c + new Vector2(-r * 0.55f, r * 0.55f), c + new Vector2(r * 0.55f, -r * 0.55f), color, w * 1.1f, true);
                break;
            case IconKind.Buscar:
                ci.DrawArc(c + new Vector2(-r * 0.12f, -r * 0.12f), r * 0.5f, 0, Mathf.Tau, 28, color, w, true);
                ci.DrawLine(c + new Vector2(r * 0.25f, r * 0.25f), c + new Vector2(r * 0.7f, r * 0.7f), color, w * 1.2f, true);
                break;
        }
    }

    /// <summary>Dibuja una estrella de cinco puntas.</summary>
    /// <param name="ci">Lienzo.</param>
    /// <param name="center">Centro.</param>
    /// <param name="radius">Radio exterior.</param>
    /// <param name="color">Color.</param>
    /// <param name="filled">Rellena o solo contorno.</param>
    /// <param name="width">Grosor del contorno.</param>
    public static void Star(CanvasItem ci, Vector2 center, float radius, Color color, bool filled, float width)
    {
        for (int i = 0; i < StarUnit.Length; i++)
        {
            StarScratch[i] = center + (StarUnit[i] * radius);
        }

        if (filled)
        {
            ci.DrawColoredPolygon(StarScratch, color);
        }

        for (int i = 0; i < StarScratch.Length; i++)
        {
            ci.DrawLine(StarScratch[i], StarScratch[(i + 1) % StarScratch.Length], color, width, true);
        }
    }

    private static Vector2[] BuildStar()
    {
        var points = new Vector2[10];
        for (int i = 0; i < 10; i++)
        {
            float a = (-Mathf.Pi / 2f) + (i * Mathf.Pi / 5f);
            float radius = (i % 2 == 0) ? 1f : 0.45f;
            points[i] = new Vector2(Mathf.Cos(a), Mathf.Sin(a) + 0.08f) * radius;
        }

        return points;
    }

    private static void Speaker(CanvasItem ci, Vector2 c, float r, Color color, float w)
    {
        Fill(ci, color, c + new Vector2(-r * 0.85f, -r * 0.28f), c + new Vector2(-r * 0.5f, -r * 0.28f), c + new Vector2(-r * 0.05f, -r * 0.7f), c + new Vector2(-r * 0.05f, r * 0.7f), c + new Vector2(-r * 0.5f, r * 0.28f), c + new Vector2(-r * 0.85f, r * 0.28f));
    }

    private static void Wave(CanvasItem ci, Vector2 c, float r, Color color, float w)
    {
        Span<Vector2> points = stackalloc Vector2[25];
        for (int i = 0; i < points.Length; i++)
        {
            float x = -1f + (i * 2f / (points.Length - 1));
            points[i] = c + new Vector2(x * r, -Mathf.Sin(x * Mathf.Pi * 2f) * r * 0.4f);
        }

        for (int i = 0; i < points.Length - 1; i++)
        {
            ci.DrawLine(points[i], points[i + 1], color, w, true);
        }
    }

    private static void DrawEllipseArc(CanvasItem ci, Vector2 c, float rx, float ry, Color color, float w)
    {
        Vector2 prev = c + new Vector2(0, -ry);
        for (int i = 1; i <= 32; i++)
        {
            float a = (-Mathf.Pi / 2f) + (i * Mathf.Tau / 32f);
            Vector2 p = c + new Vector2(Mathf.Cos(a) * rx, Mathf.Sin(a) * ry);
            ci.DrawLine(prev, p, color, w, true);
            prev = p;
        }
    }

    private static void Fill(CanvasItem ci, Color color, Vector2 a, Vector2 b, Vector2 c)
    {
        Tri[0] = a;
        Tri[1] = b;
        Tri[2] = c;
        ci.DrawColoredPolygon(Tri, color);
    }

    private static void Fill(CanvasItem ci, Color color, Vector2 a, Vector2 b, Vector2 c, Vector2 d, Vector2 e, Vector2 f)
    {
        Hex[0] = a;
        Hex[1] = b;
        Hex[2] = c;
        Hex[3] = d;
        Hex[4] = e;
        Hex[5] = f;
        ci.DrawColoredPolygon(Hex, color);
    }

    private static void Line3(CanvasItem ci, Color color, float width, Vector2 a, Vector2 b, Vector2 c)
    {
        ci.DrawLine(a, b, color, width, true);
        ci.DrawLine(b, c, color, width, true);
    }
}
#endif
