#if GODOT
using System;
using System.Collections.Immutable;
using Godot;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using RadioEmblema.UI.Components;
using RadioEmblema.UI.Presentation;

namespace RadioEmblema.UI.Views.ModernView;

/// <summary>
/// Estética Moderna minimalista: tarjeta «Sonando ahora» con controles y botón de favorita, buscador instantáneo
/// (sin tildes ni mayúsculas, por nombre, cadena o localidad), filtros Todas/Favoritas y por comunidad autónoma,
/// y lista fluida de emisoras.
/// </summary>
public partial class ModernView : VBoxContainer
{
    private const int AllCommunitiesId = 0;

    private readonly Label _state = new() { ThemeTypeVariation = "AccentLabel" };
    private readonly Label _title = new() { ThemeTypeVariation = "TitleLabel", TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, ClipText = true };
    private readonly Label _subtitle = new() { ThemeTypeVariation = "MutedLabel", TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, ClipText = true };
    private readonly TransportBar _transport = new();
    private readonly VolumeBar _volume = new();
    private readonly PanelContainer _card = new() { Name = "TarjetaSonando" };
    private readonly LineEdit _search = new() { PlaceholderText = "Buscar emisora, cadena o ciudad…", ClearButtonEnabled = true, CustomMinimumSize = new Vector2(0, 76) };
    private readonly Button _all = new() { Text = "Todas", ToggleMode = true, ButtonPressed = true, ThemeTypeVariation = "ChipButton" };
    private readonly Button _favorites = new() { Text = "Favoritas", ToggleMode = true, ThemeTypeVariation = "ChipButton" };
    private readonly OptionButton _community = new() { CustomMinimumSize = new Vector2(0, 60), SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipText = true };
    private readonly Label _count = new() { ThemeTypeVariation = "MutedLabel" };
    private readonly StationListView _list = new();
    private int[] _results = Array.Empty<int>();
    private RadioController? _radio;
    private ImmutableArray<string> _lastFavorites;
    private int _lastCatalogCount = -1;
    private Station? _lastStation;

    /// <summary>Crea la vista.</summary>
    public ModernView()
    {
        AddThemeConstantOverride("separation", 16);
        PanelContainer card = _card;
        var cardBox = new VBoxContainer();
        cardBox.AddThemeConstantOverride("separation", 6);
        cardBox.AddChild(_state);
        cardBox.AddChild(_title);
        cardBox.AddChild(_subtitle);
        cardBox.AddChild(new Control { CustomMinimumSize = new Vector2(0, 8) });
        cardBox.AddChild(_transport);
        cardBox.AddChild(_volume);
        card.AddChild(cardBox);
        AddChild(card);

        AddChild(_search);
        var filters = new HBoxContainer();
        filters.AddThemeConstantOverride("separation", 10);
        var group = new ButtonGroup();
        _all.ButtonGroup = group;
        _favorites.ButtonGroup = group;
        _all.CustomMinimumSize = new Vector2(0, 60);
        _favorites.CustomMinimumSize = new Vector2(0, 60);
        filters.AddChild(_all);
        filters.AddChild(_favorites);
        filters.AddChild(_community);
        AddChild(filters);
        AddChild(_count);
        AddChild(_list);

        // Los identificadores se desplazan en 1: en Godot, el id -1 significa «usar el índice».
        _community.AddItem("Toda España", AllCommunitiesId);
        foreach (AutonomousCommunity c in Enum.GetValues<AutonomousCommunity>())
        {
            _community.AddItem(GeoSpainValidator.GetDisplayName(c), (int)c + 1);
        }

        _search.TextChanged += _ => Rebuild(resetScroll: true);
        _search.TextSubmitted += _ => _search.ReleaseFocus(); // «Intro» cierra el teclado en pantalla.
        _all.Toggled += on => { if (on) { Rebuild(resetScroll: true); } };
        _favorites.Toggled += on => { if (on) { Rebuild(resetScroll: true); } };
        _community.ItemSelected += _ => Rebuild(resetScroll: true);
    }

    /// <summary>Asocia la vista al presentador.</summary>
    /// <param name="radio">Presentador.</param>
    /// <exception cref="ArgumentNullException">Si es nulo.</exception>
    public void Bind(RadioController radio)
    {
        _radio = radio ?? throw new ArgumentNullException(nameof(radio));
        _transport.Bind(radio);
        _volume.Bind(radio);
        _list.Bind(radio);
        Rebuild(resetScroll: true);
        Refresh();
    }

    /// <summary>
    /// Tarjeta «sonando ahora» (estado, título, controles y volumen). En el diseño ancho la pantalla principal la
    /// recoloca en la columna izquierda; en el estrecho es el primer hijo de esta vista.
    /// </summary>
    public Control Primary => _card;

    /// <summary>Indica si el buscador tiene el foco del teclado.</summary>
    public bool SearchHasFocus => _search.HasFocus();

    /// <summary>Pone el cursor en el buscador (atajo Ctrl+F o «/»).</summary>
    public void FocusSearch()
    {
        _search.GrabFocus();
        _search.SelectAll();
    }

    /// <summary>Vacía el buscador y le quita el foco.</summary>
    /// <returns><c>true</c> si había algo que deshacer (texto o foco).</returns>
    public bool DismissSearch()
    {
        bool had = _search.Text.Length > 0 || _search.HasFocus();
        if (_search.Text.Length > 0)
        {
            _search.Clear();
            Rebuild(resetScroll: true);
        }

        _search.ReleaseFocus();
        return had;
    }

    /// <summary>Reenvía a la lista las teclas de desplazamiento (Inicio, Fin, RePág, AvPág).</summary>
    /// <param name="key">Tecla.</param>
    /// <returns><c>true</c> si se ha usado.</returns>
    public bool HandleNavigationKey(Key key) => _list.HandleNavigationKey(key);

    /// <summary>Reconstruye la lista tras un cambio de catálogo (los índices anteriores dejan de valer).</summary>
    public void InvalidateCatalog() => Rebuild(resetScroll: false);

    /// <summary>Muestra solo las favoritas (atajo desde otras vistas).</summary>
    public void ShowFavorites() => _favorites.ButtonPressed = true;

    /// <summary>Actualiza la tarjeta y la lista (solo cuando cambia el estado del presentador).</summary>
    public void Refresh()
    {
        if (_radio is not { } r)
        {
            return;
        }

        string source = r.Mode == ReceptionMode.Usb ? $"USB · {r.UsbDeviceLabel ?? "receptor"}" : r.IsCommunityStream ? $"Internet · {UiText.CommunitySource}" : "Internet";
        string state = r.IsScanning ? "Buscando…" : UiText.Describe(r.IsPaused ? PlaybackState.Pausado : r.IsPowered ? r.State : PlaybackState.Detenido);
        _state.Text = $"{state.ToUpperInvariant()} · {source.ToUpperInvariant()}";
        _title.Text = r.DisplayTitle;
        _subtitle.Text = r.DisplaySubtitle;
        _transport.Refresh();
        _volume.Refresh();

        ImmutableArray<string> favorites = r.Favorites.Ids;
        if (r.Repository.Count != _lastCatalogCount || (_favorites.ButtonPressed && favorites != _lastFavorites))
        {
            Rebuild(resetScroll: false);
        }

        _lastFavorites = favorites;
        if (!ReferenceEquals(r.Station, _lastStation))
        {
            _lastStation = r.Station;
            if (r.Station is { } s)
            {
                _list.EnsureVisible(s);
            }
        }

        _list.Refresh();
    }

    private void Rebuild(bool resetScroll)
    {
        if (_radio is not { } r)
        {
            return;
        }

        _lastCatalogCount = r.Repository.Count;
        if (_results.Length < r.Repository.Count)
        {
            _results = new int[r.Repository.Count];
        }

        int selected = _community.GetSelectedId();
        var query = new StationQuery(community: selected > AllCommunitiesId ? (AutonomousCommunity)(selected - 1) : null);
        int count = r.Repository.Search(_search.Text, query, _results);
        if (_favorites.ButtonPressed)
        {
            int kept = 0;
            for (int i = 0; i < count; i++)
            {
                if (r.Favorites.IsFavorite(r.Repository[_results[i]].Id))
                {
                    _results[kept++] = _results[i];
                }
            }

            count = kept;
            _list.EmptyText = r.Favorites.Count == 0
                ? "Aún no tienes favoritas. Pulsa la estrella de una emisora para guardarla."
                : "Ninguna favorita coincide con el filtro.";
        }
        else
        {
            _list.EmptyText = "No hay emisoras que coincidan con la búsqueda.";
        }

        ReadOnlySpan<int> items = _results.AsSpan(0, count);
        _list.SetItems(items, resetScroll);
        r.SetBrowseList(items);
        _count.Text = count == 1 ? "1 emisora" : $"{count} emisoras";
    }
}
#endif
