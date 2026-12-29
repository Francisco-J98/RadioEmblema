#if GODOT
using Godot;
using RadioEmblema.UI.ThemeEngine;

namespace RadioEmblema.UI.Components;

/// <summary>
/// Vúmetro de segmentos (estilo Hi-Fi) con balística de aguja: subida rápida, caída lenta y retención de pico.
/// Sirve para la intensidad de señal (dBFS), la relación señal/ruido (dB) o el nivel de audio.
/// </summary>
/// <remarks>Sin asignaciones por fotograma: solo se repinta mientras la animación no se ha asentado.</remarks>
public partial class LevelMeter : Control
{
    private const int Segments = 24;
    private float _target;
    private float _shown;
    private float _peak;
    private double _peakAge;
    private string _label = string.Empty;

    /// <summary>Crea el vúmetro.</summary>
    public LevelMeter()
    {
        CustomMinimumSize = new Vector2(120, 58);
        MouseFilter = MouseFilterEnum.Ignore;
    }

    /// <summary>Rótulo (p. ej. «Señal», «SNR», «Izq.»).</summary>
    public string Label
    {
        get => _label;
        set
        {
            if (!string.Equals(_label, value, System.StringComparison.Ordinal))
            {
                _label = value ?? string.Empty;
                QueueRedraw();
            }
        }
    }

    /// <summary>Valor mínimo de la escala.</summary>
    public float Minimum { get; set; } = -60f;

    /// <summary>Valor máximo de la escala.</summary>
    public float Maximum { get; set; }

    /// <summary>Unidad mostrada junto al valor.</summary>
    public string Unit { get; set; } = "dB";

    /// <summary>Fija el valor objetivo (se anima hacia él).</summary>
    /// <param name="value">Valor en la unidad de la escala.</param>
    public void SetValue(float value)
    {
        float normalized = Mathf.Clamp((value - Minimum) / (Maximum - Minimum), 0f, 1f);
        if (!float.IsFinite(normalized))
        {
            normalized = 0f;
        }

        if (!Mathf.IsEqualApprox(normalized, _target))
        {
            _target = normalized;
            SetProcess(true);
        }
    }

    /// <inheritdoc />
    public override void _Ready() => SetProcess(true);

    /// <inheritdoc />
    public override void _Process(double delta)
    {
        float d = (float)delta;
        float rate = _target > _shown ? 18f : 3.5f;
        _shown += (_target - _shown) * Mathf.Min(1f, rate * d);
        if (_shown > _peak)
        {
            _peak = _shown;
            _peakAge = 0;
        }
        else
        {
            _peakAge += delta;
            if (_peakAge > 1.2)
            {
                _peak = Mathf.Max(_shown, _peak - (0.6f * d));
            }
        }

        QueueRedraw();
        if (Mathf.Abs(_target - _shown) < 0.002f && Mathf.Abs(_peak - _shown) < 0.002f)
        {
            _shown = _target;
            _peak = _target;
            SetProcess(false);
        }
    }

    /// <inheritdoc />
    public override void _Notification(int what)
    {
        if (what == (int)NotificationThemeChanged)
        {
            QueueRedraw();
        }
    }

    /// <inheritdoc />
    public override void _Draw()
    {
        ThemeTokens t = UiTheme.Tokens;
        Font font = UiTheme.Fonts.SemiBold;
        const int labelSize = 17;
        float labelHeight = font.GetHeight(labelSize);
        DrawString(font, new Vector2(0, font.GetAscent(labelSize)), Label, HorizontalAlignment.Left, Size.X, labelSize, UiTheme.ToGodot(t.TextMuted));

        float top = labelHeight + 6f;
        float height = Mathf.Max(8f, Size.Y - top);
        float gap = 3f;
        float segWidth = (Size.X - (gap * (Segments - 1))) / Segments;
        int lit = Mathf.RoundToInt(_shown * Segments);
        int peakSeg = Mathf.Clamp(Mathf.RoundToInt(_peak * Segments) - 1, -1, Segments - 1);
        for (int i = 0; i < Segments; i++)
        {
            float frac = (i + 1f) / Segments;
            Color on = UiTheme.ToGodot(frac > 0.85f ? t.MeterHigh : frac > 0.6f ? t.MeterMid : t.MeterLow);
            Color color = i < lit || i == peakSeg ? on : UiTheme.ToGodot(t.MeterOff);
            DrawRect(new Rect2(i * (segWidth + gap), top, segWidth, height), color);
        }
    }
}
#endif
