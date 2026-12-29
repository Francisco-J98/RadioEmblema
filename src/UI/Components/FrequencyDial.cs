#if GODOT
using System;
using System.Collections.Generic;
using Godot;
using RadioEmblema.Core.Models;
using RadioEmblema.Data;
using RadioEmblema.UI.Presentation;
using RadioEmblema.UI.ThemeEngine;

namespace RadioEmblema.UI.Components;

/// <summary>
/// Dial analógico de frecuencias interactivo: escala FM (87,5–108 MHz) o AM (531–1602 kHz), marcas de las emisoras
/// conocidas en la provincia y aguja física con movimiento amortiguado (muelle críticamente amortiguado).
/// Arrastrar mueve la aguja y sintoniza al soltar o al detenerse; tocar una marca sintoniza esa emisora;
/// la rueda del ratón hace sintonía fina.
/// </summary>
/// <remarks>
/// La física de la aguja se integra en <c>_Process</c> sin asignaciones; el proceso se desactiva cuando la aguja reposa.
/// Las etiquetas de las marcas se recalculan solo al cambiar banda, provincia, catálogo o tamaño.
/// </remarks>
public partial class FrequencyDial : Control
{
    private const float Margin = 40f;
    private const float Stiffness = 15f;
    private readonly List<(float X, int Row, string Text, Frequency Frequency)> _labels = new(64);
    private RadioController? _radio;
    private float _needle = -1f;
    private float _velocity;
    private float _target;
    private bool _dragging;
    private float _pressX;
    private bool _moved;
    private RadioBand _labelsBand;
    private float _labelsWidth;
    private int _marksSignature;

    /// <summary>Crea el dial.</summary>
    public FrequencyDial()
    {
        CustomMinimumSize = new Vector2(300, 236);
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;
        TooltipText = "Arrastra la aguja para sintonizar";
    }

    /// <summary>Asocia el dial al presentador.</summary>
    /// <param name="radio">Presentador.</param>
    /// <exception cref="ArgumentNullException">Si es nulo.</exception>
    public void Bind(RadioController radio)
    {
        _radio = radio ?? throw new ArgumentNullException(nameof(radio));
        Refresh();
    }

    /// <summary>Sincroniza la aguja y las marcas con el presentador.</summary>
    public void Refresh()
    {
        if (_radio is not { } r)
        {
            return;
        }

        if (!_dragging)
        {
            _target = FrequencyBand.For(r.Band).NormalizedPosition(r.Frequency);
            if (_needle < 0f || r.Band != _labelsBand)
            {
                _needle = _target;
                _velocity = 0f;
            }
        }

        int signature = HashCode.Combine(r.Band, r.DialMarks.Length, r.Province, r.Repository.Count);
        if (signature != _marksSignature || !Mathf.IsEqualApprox(_labelsWidth, Size.X))
        {
            _marksSignature = signature;
            RebuildLabels(r);
        }

        SetProcess(true);
        QueueRedraw();
    }

    /// <inheritdoc />
    public override void _Notification(int what)
    {
        if (what == (int)NotificationResized)
        {
            Refresh();
        }
        else if (what == (int)NotificationThemeChanged)
        {
            QueueRedraw();
        }
    }

    /// <inheritdoc />
    public override void _Process(double delta)
    {
        float d = Mathf.Min((float)delta, 0.05f);
        float accel = (Stiffness * Stiffness * (_target - _needle)) - (2f * Stiffness * _velocity);
        _velocity += accel * d;
        _needle += _velocity * d;
        QueueRedraw();
        if (!_dragging && Mathf.Abs(_target - _needle) < 0.0005f && Mathf.Abs(_velocity) < 0.001f)
        {
            _needle = _target;
            _velocity = 0f;
            SetProcess(false);
        }
    }

    /// <inheritdoc />
    public override void _GuiInput(InputEvent @event)
    {
        if (_radio is not { } r)
        {
            return;
        }

        switch (@event)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } button:
                if (button.Pressed)
                {
                    _dragging = true;
                    _moved = false;
                    _pressX = button.Position.X;
                }
                else if (_dragging)
                {
                    _dragging = false;
                    if (!_moved && TryHitLabel(button.Position, out Frequency hit))
                    {
                        r.TuneTo(hit, immediate: true);
                    }
                    else
                    {
                        r.TuneTo(FrequencyAt(button.Position.X, r.Band), immediate: !_moved);
                    }

                    Refresh();
                }

                AcceptEvent();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelUp, Pressed: true }:
                r.FineTune(+1);
                AcceptEvent();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelDown, Pressed: true }:
                r.FineTune(-1);
                AcceptEvent();
                break;
            case InputEventMouseMotion motion when _dragging:
                if (Mathf.Abs(motion.Position.X - _pressX) > 10f)
                {
                    _moved = true;
                }

                if (_moved)
                {
                    Frequency f = FrequencyAt(motion.Position.X, r.Band);
                    _target = FrequencyBand.For(r.Band).NormalizedPosition(f);
                    r.TuneTo(f, immediate: false);
                    SetProcess(true);
                }

                AcceptEvent();
                break;
        }
    }

    /// <inheritdoc />
    public override void _Draw()
    {
        if (_radio is not { } r)
        {
            return;
        }

        ThemeTokens t = UiTheme.Tokens;
        Vector2 size = Size;
        Color face = UiTheme.ToGodot(t.DialFace);
        Color scale = UiTheme.ToGodot(t.DialScale);
        Color minor = UiTheme.ToGodot(t.DialMinor);
        Color accent = UiTheme.ToGodot(t.Needle);
        DrawPanel(new Rect2(Vector2.Zero, size), face, UiTheme.ToGodot(t.Border));

        Font mono = UiTheme.Fonts.Mono;
        Font label = UiTheme.Fonts.SemiBold;
        float scaleY = size.Y * 0.46f;
        float width = size.X - (2 * Margin);
        FrequencyBand band = FrequencyBand.For(r.Band);

        DrawString(label, new Vector2(size.X - 118, size.Y - 18), r.Band == RadioBand.FM ? "FM · MHz" : "AM · kHz", HorizontalAlignment.Right, 100, 18, minor);
        DrawLine(new Vector2(Margin, scaleY), new Vector2(size.X - Margin, scaleY), scale, 2f, true);

        // Marcas de la escala.
        long start = band.Minimum.Hertz;
        long end = band.Maximum.Hertz;
        long minorStep = r.Band == RadioBand.FM ? 500_000 : 50_000;
        long majorStep = r.Band == RadioBand.FM ? 2_000_000 : 200_000;
        long first = ((start + minorStep - 1) / minorStep) * minorStep;
        for (long hz = first; hz <= end; hz += minorStep)
        {
            float x = Margin + (width * band.NormalizedPosition(new Frequency(hz)));
            bool major = hz % majorStep == 0;
            DrawLine(new Vector2(x, scaleY - (major ? 26 : 12)), new Vector2(x, scaleY), major ? scale : minor, major ? 3f : 2f, true);
            if (major)
            {
                long shown = r.Band == RadioBand.FM ? hz / 1_000_000 : hz / 1_000;
                DrawString(mono, new Vector2(x - 40, scaleY - 36), TickLabel(shown), HorizontalAlignment.Center, 80, 22, scale);
            }
        }

        // Emisoras conocidas.
        Font small = UiTheme.Fonts.Regular;
        Color markColor = UiTheme.ToGodot(t.Accent);
        Color text = UiTheme.ToGodot(t.TextMuted);
        foreach ((float X, int Row, string Text, Frequency _) in _labels)
        {
            float x = Margin + (width * X);
            DrawCircle(new Vector2(x, scaleY + 10), 4.5f, markColor, true, -1, true);
            if (Row >= 0)
            {
                float y = scaleY + 40 + (Row * 26);
                float lx = Mathf.Clamp(x, 80f, size.X - 80f);
                DrawString(small, new Vector2(lx - 70, y), Text, HorizontalAlignment.Center, 140, 17, text);
            }
        }

        // Aguja con halo.
        float nx = Margin + (width * Mathf.Clamp(_needle, 0f, 1f));
        DrawLine(new Vector2(nx, 14), new Vector2(nx, size.Y - 14), accent with { A = 0.18f }, 14f, true);
        DrawLine(new Vector2(nx, 14), new Vector2(nx, size.Y - 14), accent, 4f, true);
        DrawCircle(new Vector2(nx, 14), 7f, accent, true, -1, true);
    }

    private void DrawPanel(Rect2 rect, Color fill, Color border)
    {
        var box = _panel ??= new StyleBoxFlat { AntiAliasing = true };
        box.BgColor = fill;
        box.BorderColor = border;
        box.SetBorderWidthAll(2);
        box.SetCornerRadiusAll(GodotThemeFactory.CardRadius);
        DrawStyleBox(box, rect);
    }

    private StyleBoxFlat? _panel;

    private static string TickLabel(long value)
    {
        if (!TickCache.TryGetValue(value, out string? text))
        {
            text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            TickCache[value] = text;
        }

        return text;
    }

    private static readonly Dictionary<long, string> TickCache = new();

    private Frequency FrequencyAt(float x, RadioBand band)
    {
        float width = Mathf.Max(1f, Size.X - (2 * Margin));
        return FrequencyBand.For(band).FromNormalizedPosition(Mathf.Clamp((x - Margin) / width, 0f, 1f));
    }

    private bool TryHitLabel(Vector2 position, out Frequency frequency)
    {
        float width = Size.X - (2 * Margin);
        float best = 26f;
        frequency = default;
        foreach ((float X, int _, string _, Frequency f) in _labels)
        {
            float distance = Mathf.Abs(Margin + (width * X) - position.X);
            if (distance < best)
            {
                best = distance;
                frequency = f;
            }
        }

        return !frequency.IsZero;
    }

    private void RebuildLabels(RadioController r)
    {
        _labels.Clear();
        _labelsBand = r.Band;
        _labelsWidth = Size.X;
        FrequencyBand band = FrequencyBand.For(r.Band);
        Font font = UiTheme.Fonts.Regular;
        float width = Mathf.Max(1f, Size.X - (2 * Margin));
        Span<float> rowRight = stackalloc float[3] { float.MinValue, float.MinValue, float.MinValue };
        foreach (DialMark mark in r.DialMarks)
        {
            Station station = r.Repository[mark.StationIndex];
            string text = station.Name.Length > 14 ? station.Name[..13] + "…" : station.Name;
            float pos = band.NormalizedPosition(mark.Frequency);
            float half = (font.GetStringSize(text, HorizontalAlignment.Left, -1, 17).X / 2f) + 6f;
            float x = Mathf.Clamp(Margin + (width * pos), 80f, Size.X - 80f);
            int row = -1;
            for (int i = 0; i < rowRight.Length; i++)
            {
                if (x - half > rowRight[i])
                {
                    row = i;
                    rowRight[i] = x + half;
                    break;
                }
            }

            _labels.Add((pos, row, text, mark.Frequency));
        }

    }
}
#endif
