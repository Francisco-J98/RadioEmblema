#if GODOT
using System;
using Godot;
using RadioEmblema.Core.Models;
using RadioEmblema.UI.Presentation;
using RadioEmblema.UI.ThemeEngine;

namespace RadioEmblema.UI.Components;

/// <summary>
/// Pantalla de frecuencia estilo receptor Hi-Fi: cifras grandes de ancho fijo, banda, unidad,
/// indicadores luminosos (ESTÉREO, RDS, INTERNET/USB, SILENCIO), nombre de emisora (PS) y radiotexto.
/// </summary>
/// <remarks>Las cadenas se preparan en <see cref="Refresh"/> (solo cuando cambia el estado); <c>_Draw</c> no asigna.</remarks>
public partial class FrequencyDisplay : Control
{
    private readonly char[] _digitBuffer = new char[8];
    private readonly StyleBoxFlat _box = new() { AntiAliasing = true };
    private string _digits = "98,0";
    private string _unit = "MHz";
    private string _band = "FM";
    private string _name = string.Empty;
    private string _rawName = string.Empty;
    private string _rawDetail = string.Empty;
    private string _detail = string.Empty;
    private string _state = string.Empty;
    private bool _stereo;
    private bool _rds;
    private bool _usb;
    private bool _muted;
    private bool _powered;

    /// <summary>Crea la pantalla.</summary>
    public FrequencyDisplay()
    {
        CustomMinimumSize = new Vector2(300, 250);
        MouseFilter = MouseFilterEnum.Ignore;
    }

    /// <summary>Toma los datos del presentador.</summary>
    /// <param name="r">Presentador.</param>
    /// <exception cref="ArgumentNullException">Si es nulo.</exception>
    public void Refresh(RadioController r)
    {
        ArgumentNullException.ThrowIfNull(r);
        int n = UiText.FrequencyDigits(r.Band, r.Frequency, _digitBuffer);
        if (!_digits.AsSpan().SequenceEqual(_digitBuffer.AsSpan(0, n)))
        {
            _digits = new string(_digitBuffer, 0, n);
        }

        _unit = UiText.Unit(r.Band);
        _band = r.Band == RadioBand.FM ? "FM" : "AM";
        _rawName = r.ProgramService ?? r.Station?.Name ?? (r.IsPowered ? "Sin emisora identificada" : "Radio apagada");
        _rawDetail = (r.Mode == ReceptionMode.Internet ? r.NowPlaying : r.RadioText) ?? (r.IsCommunityStream ? $"Dirección de {UiText.CommunitySource}" : r.Station?.Network ?? string.Empty);
        FitTexts();
        _state = r.IsScanning ? "BUSCANDO…" : UiText.Describe(r.IsPaused ? PlaybackState.Pausado : r.IsPowered ? r.State : PlaybackState.Detenido).ToUpperInvariant();
        _stereo = r.Mode == ReceptionMode.Usb ? r.Metrics.IsStereo : r.IsPowered && r.State == PlaybackState.Reproduciendo;
        _rds = r.Metrics.HasRds || r.ProgramService is not null;
        _usb = r.Mode == ReceptionMode.Usb;
        _muted = r.IsMuted;
        _powered = r.IsPowered;
        QueueRedraw();
    }

    /// <inheritdoc />
    public override void _Notification(int what)
    {
        if (what is (int)NotificationThemeChanged or (int)NotificationResized)
        {
            FitTexts();
            QueueRedraw();
        }
    }

    /// <inheritdoc />
    public override void _Draw()
    {
        ThemeTokens t = UiTheme.Tokens;
        Vector2 size = Size;
        _box.BgColor = UiTheme.ToGodot(t.LcdBackground);
        _box.BorderColor = UiTheme.ToGodot(t.Border);
        _box.SetBorderWidthAll(2);
        _box.SetCornerRadiusAll(GodotThemeFactory.CardRadius);
        DrawStyleBox(_box, new Rect2(Vector2.Zero, size));

        Color lit = UiTheme.ToGodot(t.LcdText);
        Color dim = UiTheme.ToGodot(t.LcdDim);
        Color shown = _powered ? lit : lit with { A = 0.45f };
        Font mono = UiTheme.Fonts.Mono;
        Font label = UiTheme.Fonts.SemiBold;
        Font regular = UiTheme.Fonts.Regular;

        // Fila de indicadores.
        float x = 22;
        x = Lamp(label, x, 38, _band, true, lit, dim);
        x = Lamp(label, x, 38, "ESTÉREO", _stereo, lit, dim);
        x = Lamp(label, x, 38, "RDS", _rds, lit, dim);
        x = Lamp(label, x, 38, _usb ? "USB" : "INTERNET", true, lit, dim);
        Lamp(label, x, 38, "SILENCIO", _muted, UiTheme.ToGodot(t.Danger), dim);
        DrawString(label, new Vector2(size.X - 300, 38), _state, HorizontalAlignment.Right, 278, 18, shown);

        // Cifras.
        const int digitSize = 104;
        float digitsRight = size.X - 128;
        DrawString(mono, new Vector2(digitsRight - 420, 150), _digits, HorizontalAlignment.Right, 420, digitSize, shown);
        DrawString(label, new Vector2(digitsRight + 14, 150), _unit, HorizontalAlignment.Left, 110, 30, shown);

        // Emisora y texto.
        DrawString(label, new Vector2(22, 196), _name, HorizontalAlignment.Left, size.X - 44, 28, shown);
        DrawString(regular, new Vector2(22, 232), _detail, HorizontalAlignment.Left, size.X - 44, 21, shown with { A = shown.A * 0.8f });
    }

    private void FitTexts()
    {
        float width = Size.X - 44;
        _name = TextFit.Ellipsize(UiTheme.Fonts.SemiBold, _rawName, 28, width);
        _detail = TextFit.Ellipsize(UiTheme.Fonts.Regular, _rawDetail, 21, width);
    }

    private float Lamp(Font font, float x, float baseline, string text, bool on, Color lit, Color dim)
    {
        const int fontSize = 16;
        float width = font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize).X;
        DrawString(font, new Vector2(x, baseline), text, HorizontalAlignment.Left, -1, fontSize, on ? lit : dim);
        return x + width + 18;
    }
}
#endif
