#if GODOT
using System;
using Godot;
using RadioEmblema.Core.Models;
using RadioEmblema.UI.Presentation;

namespace RadioEmblema.UI.Components;

/// <summary>
/// Botonera dedicada, siempre visible en ambas estéticas: Encendido, Silencio, Banda AM/FM, Modo Internet/USB,
/// sintonía fina −/+, Escaneo y Favorita (guarda la emisora actual). Botones grandes (≥ 96 px lógicos) para uso táctil.
/// </summary>
public partial class ControlDeck : PanelContainer
{
    private readonly IconButton _power = new(IconKind.Encendido, "Encender", "Encender o apagar la radio");
    private readonly IconButton _mute = new(IconKind.Altavoz, "Silencio", "Silenciar o recuperar el sonido");
    private readonly IconButton _band = new(IconKind.Onda, "FM", "Cambiar de banda (FM / AM)");
    private readonly IconButton _mode = new(IconKind.Internet, "Internet", "Cambiar entre Internet y receptor USB");
    private readonly IconButton _down = new(IconKind.Menos, "Sintonía", "Sintonía fina hacia abajo");
    private readonly IconButton _up = new(IconKind.Mas, "Sintonía", "Sintonía fina hacia arriba");
    private readonly IconButton _scan = new(IconKind.Escanear, "Escanear", "Buscar la siguiente emisora");
    private readonly IconButton _favorite = new(IconKind.Estrella, "Guardar", "Guardar la emisora en favoritas");
    private RadioController? _radio;

    /// <summary>Crea la botonera.</summary>
    public ControlDeck()
    {
        ThemeTypeVariation = "DeckPanel";
        var grid = new GridContainer { Columns = 4 };
        grid.AddThemeConstantOverride("h_separation", 10);
        grid.AddThemeConstantOverride("v_separation", 10);
        AddChild(grid);
        foreach (IconButton b in new[] { _power, _mute, _band, _mode, _down, _up, _scan, _favorite })
        {
            b.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            b.CustomMinimumSize = new Vector2(0, 104);
            grid.AddChild(b);
        }

        _favorite.Name = "BotonFavorita";
        _power.Pressed += () => _radio?.TogglePower();
        _mute.Pressed += () => _radio?.ToggleMute();
        _band.Pressed += () => _radio?.ToggleBand();
        _mode.Pressed += () => _radio?.ToggleMode();
        _down.Pressed += () => _radio?.FineTune(-1);
        _up.Pressed += () => _radio?.FineTune(+1);
        _scan.Pressed += () => _radio?.Scan(+1);
        _favorite.Pressed += () => _radio?.ToggleFavorite();
    }

    /// <summary>Asocia la botonera al presentador.</summary>
    /// <param name="radio">Presentador.</param>
    /// <exception cref="ArgumentNullException">Si es nulo.</exception>
    public void Bind(RadioController radio)
    {
        _radio = radio ?? throw new ArgumentNullException(nameof(radio));
        Refresh();
    }

    /// <summary>Actualiza rótulos y estados (se llama solo cuando cambia <see cref="RadioController.Version"/>).</summary>
    public void Refresh()
    {
        if (_radio is not { } r)
        {
            return;
        }

        _power.Active = r.IsPowered;
        _power.Caption = r.IsPowered ? "Apagar" : "Encender";
        _mute.Active = r.IsMuted;
        _mute.IconKind = r.IsMuted ? IconKind.Silencio : IconKind.Altavoz;
        _band.Caption = r.Band == RadioBand.FM ? "FM" : "AM";
        _mode.IconKind = r.Mode == ReceptionMode.Usb ? IconKind.Usb : IconKind.Internet;
        _mode.Caption = UiText.Describe(r.Mode);
        _mode.Active = r.Mode == ReceptionMode.Usb;
        _scan.Active = r.IsScanning;
        _scan.Caption = r.IsScanning ? "Detener" : "Escanear";
        bool favorite = r.IsCurrentFavorite;
        _favorite.Active = favorite;
        _favorite.IconKind = favorite ? IconKind.EstrellaLlena : IconKind.Estrella;
        _favorite.Caption = favorite ? "Favorita" : "Guardar";
        _favorite.TooltipText = favorite ? "Quitar la emisora de favoritas" : "Guardar la emisora en favoritas";
    }
}
#endif
