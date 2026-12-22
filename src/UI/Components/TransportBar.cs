#if GODOT
using System;
using Godot;
using RadioEmblema.Core.Models;
using RadioEmblema.UI.Presentation;

namespace RadioEmblema.UI.Components;

/// <summary>
/// Controles de reproducción compartidos por las dos estéticas: Anterior, Reproducir/Pausa, Siguiente y el botón de
/// estrella que guarda la emisora actual en favoritas (o la quita).
/// </summary>
public partial class TransportBar : HBoxContainer
{
    private readonly IconButton _previous = new(IconKind.Anterior, string.Empty, "Emisora anterior");
    private readonly IconButton _play = new(IconKind.Reproducir, string.Empty, "Reproducir o pausar") { Round = true };
    private readonly IconButton _next = new(IconKind.Siguiente, string.Empty, "Emisora siguiente");
    private readonly IconButton _favorite = new(IconKind.Estrella, string.Empty, "Guardar en favoritas");
    private RadioController? _radio;

    /// <summary>Crea la barra.</summary>
    public TransportBar()
    {
        Alignment = AlignmentMode.Center;
        AddThemeConstantOverride("separation", 22);
        _previous.CustomMinimumSize = new Vector2(80, 80);
        _next.CustomMinimumSize = new Vector2(80, 80);
        _play.CustomMinimumSize = new Vector2(104, 104);
        _favorite.CustomMinimumSize = new Vector2(80, 80);
        _favorite.Name = "EstrellaFavorita";
        AddChild(_previous);
        AddChild(_play);
        AddChild(_next);
        AddChild(new Control { CustomMinimumSize = new Vector2(8, 0) });
        AddChild(_favorite);
        _previous.Pressed += () => _radio?.Previous();
        _play.Pressed += () => _radio?.TogglePlayPause();
        _next.Pressed += () => _radio?.Next();
        _favorite.Pressed += () => _radio?.ToggleFavorite();
    }

    /// <summary>Asocia la barra al presentador.</summary>
    /// <param name="radio">Presentador.</param>
    /// <exception cref="ArgumentNullException">Si es nulo.</exception>
    public void Bind(RadioController radio)
    {
        _radio = radio ?? throw new ArgumentNullException(nameof(radio));
        Refresh();
    }

    /// <summary>Actualiza iconos y estados.</summary>
    public void Refresh()
    {
        if (_radio is not { } r)
        {
            return;
        }

        bool playing = r.IsPowered && !r.IsPaused;
        _play.IconKind = playing ? IconKind.Pausa : IconKind.Reproducir;
        _play.TooltipText = playing ? "Pausar" : "Reproducir";
        _play.Busy = playing && r.State is PlaybackState.Conectando or PlaybackState.Almacenando or PlaybackState.Reconectando;
        bool favorite = r.IsCurrentFavorite;
        _favorite.IconKind = favorite ? IconKind.EstrellaLlena : IconKind.Estrella;
        _favorite.Active = favorite;
        _favorite.Disabled = r.Station is null;
        _favorite.TooltipText = favorite ? "Quitar de favoritas" : "Guardar en favoritas";
        _favorite.IconColor = favorite ? ThemeEngine.UiTheme.ToGodot(ThemeEngine.UiTheme.Tokens.Favorite) : null;
    }
}
#endif
