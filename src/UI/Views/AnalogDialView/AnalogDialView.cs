#if GODOT
using System;
using System.Collections.Immutable;
using Godot;
using RadioEmblema.Core.Models;
using RadioEmblema.UI.Components;
using RadioEmblema.UI.Presentation;

namespace RadioEmblema.UI.Views.AnalogDialView;

/// <summary>
/// Estética Técnica / Analógica Hi-Fi: pantalla de frecuencia con indicadores ESTÉREO/RDS, vúmetros de intensidad
/// de señal (dBFS) y SNR (o niveles de audio por Internet), dial interactivo con aguja amortiguada y presintonías con
/// las emisoras favoritas.
/// </summary>
public partial class AnalogDialView : VBoxContainer
{
    /// <summary>Número máximo de presintonías visibles.</summary>
    public const int MaxPresets = 9;

    private readonly FrequencyDisplay _display = new();
    private readonly LevelMeter _meterA = new() { Label = "Señal", Minimum = -90f, Maximum = 0f, SizeFlagsHorizontal = SizeFlags.ExpandFill };
    private readonly LevelMeter _meterB = new() { Label = "SNR", Minimum = 0f, Maximum = 40f, SizeFlagsHorizontal = SizeFlags.ExpandFill };
    private readonly FrequencyDial _dial = new();
    private readonly TransportBar _transport = new();
    private readonly VolumeBar _volume = new();
    private readonly VBoxContainer _primary = new() { Name = "PantallaAnalogica" };
    private readonly GridContainer _presets = new() { Columns = 3 };
    private readonly Label _presetsHint = new() { ThemeTypeVariation = "MutedLabel", AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly Button[] _presetButtons = new Button[MaxPresets];
    private readonly Station?[] _presetStations = new Station?[MaxPresets];
    private RadioController? _radio;
    private ImmutableArray<string> _lastFavorites;
    private Station? _lastPresetHighlight;
    private bool? _metersUsb;

    /// <summary>Crea la vista.</summary>
    public AnalogDialView()
    {
        AddThemeConstantOverride("separation", 16);
        _primary.AddThemeConstantOverride("separation", 16);
        _primary.AddChild(_display);
        var meters = new HBoxContainer();
        meters.AddThemeConstantOverride("separation", 20);
        meters.AddChild(_meterA);
        meters.AddChild(_meterB);
        var metersPanel = new PanelContainer();
        metersPanel.AddChild(meters);
        _primary.AddChild(metersPanel);
        _primary.AddChild(_volume);
        AddChild(_primary);
        AddChild(_dial);
        AddChild(_transport);

        var title = new Label { Text = "Presintonías", ThemeTypeVariation = "HeadingLabel" };
        AddChild(title);
        _presets.AddThemeConstantOverride("h_separation", 10);
        _presets.AddThemeConstantOverride("v_separation", 10);
        for (int i = 0; i < MaxPresets; i++)
        {
            int slot = i;
            var button = new Button
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 76),
                ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                ToggleMode = true,
                FocusMode = FocusModeEnum.None,
            };
            button.AddThemeFontSizeOverride("font_size", 20);
            button.Pressed += () => OnPreset(slot);
            _presetButtons[i] = button;
            _presets.AddChild(button);
        }

        AddChild(_presets);
        AddChild(_presetsHint);
    }

    /// <summary>
    /// Pantalla, vúmetros y volumen. En el diseño ancho la pantalla principal los recoloca en la columna izquierda;
    /// en el estrecho son el primer hijo de esta vista.
    /// </summary>
    public Control Primary => _primary;

    /// <summary>Asocia la vista al presentador.</summary>
    /// <param name="radio">Presentador.</param>
    /// <exception cref="ArgumentNullException">Si es nulo.</exception>
    public void Bind(RadioController radio)
    {
        _radio = radio ?? throw new ArgumentNullException(nameof(radio));
        _dial.Bind(radio);
        _transport.Bind(radio);
        _volume.Bind(radio);
        Refresh();
    }

    /// <summary>Actualiza pantalla, vúmetros, dial y presintonías.</summary>
    public void Refresh()
    {
        if (_radio is not { } r)
        {
            return;
        }

        _display.Refresh(r);
        RefreshMeters();
        _dial.Refresh();
        _transport.Refresh();
        _volume.Refresh();
        RefreshPresets(r);
    }

    /// <summary>
    /// Actualiza solo los vúmetros. Se llama unas 20 veces por segundo mientras suena, por eso no toca nada más: ni
    /// textos, ni dial, ni presintonías.
    /// </summary>
    public void RefreshMeters()
    {
        if (_radio is not { } r)
        {
            return;
        }

        if (r.Mode == ReceptionMode.Usb)
        {
            if (_metersUsb != true)
            {
                _metersUsb = true;
                _meterA.Label = "Señal (dBFS)";
                _meterA.Minimum = -90f;
                _meterB.Label = "SNR (dB)";
                _meterB.Minimum = 0f;
                _meterB.Maximum = 40f;
            }

            _meterA.SetValue(r.IsPowered ? r.Metrics.LevelDbfs : -120f);
            _meterB.SetValue(r.IsPowered ? r.Metrics.SnrDb : 0f);
        }
        else
        {
            if (_metersUsb != false)
            {
                _metersUsb = false;
                _meterA.Label = "Audio izq. (dBFS)";
                _meterA.Minimum = -48f;
                _meterB.Label = "Audio der. (dBFS)";
                _meterB.Minimum = -48f;
                _meterB.Maximum = 0f;
            }

            _meterA.SetValue(r.LevelLeftDbfs);
            _meterB.SetValue(r.LevelRightDbfs);
        }
    }

    private void RefreshPresets(RadioController r)
    {
        ImmutableArray<string> favorites = r.Favorites.Ids;
        if (favorites != _lastFavorites)
        {
            _lastFavorites = favorites;
            int shown = 0;
            foreach (string id in favorites)
            {
                if (shown >= MaxPresets)
                {
                    break;
                }

                if (r.Repository.TryGetById(id, out Station? station) && station is not null)
                {
                    _presetStations[shown] = station;
                    _presetButtons[shown].Text = $"{shown + 1}  {station.Name}";
                    _presetButtons[shown].TooltipText = station.Name;
                    _presetButtons[shown].Visible = true;
                    shown++;
                }
            }

            for (int i = shown; i < MaxPresets; i++)
            {
                _presetStations[i] = null;
                _presetButtons[i].Visible = false;
            }

            _presetsHint.Text = shown == 0
                ? "Guarda emisoras con la estrella para tenerlas aquí a un toque."
                : favorites.Length > MaxPresets ? $"Se muestran las {MaxPresets} primeras favoritas." : string.Empty;
            _presetsHint.Visible = _presetsHint.Text.Length > 0;
            _lastPresetHighlight = null;
        }

        if (!ReferenceEquals(_lastPresetHighlight, r.Station) || _lastPresetHighlight is null)
        {
            _lastPresetHighlight = r.Station;
            for (int i = 0; i < MaxPresets; i++)
            {
                _presetButtons[i].SetPressedNoSignal(_presetStations[i] is { } s && ReferenceEquals(s, r.Station));
            }
        }
    }

    private void OnPreset(int slot)
    {
        if (_radio is { } r && _presetStations[slot] is { } station)
        {
            r.PlayStation(station);
        }
    }
}
#endif
