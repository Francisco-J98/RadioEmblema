#if GODOT
using System;
using System.Collections.Generic;
using Godot;
using RadioEmblema.Core.Models;
using RadioEmblema.UI.Presentation;
using RadioEmblema.UI.ThemeEngine;

namespace RadioEmblema.UI.Components;

/// <summary>
/// Lista de emisoras virtualizada: solo se dibujan las filas visibles, así que funciona igual con 70 que con miles
/// de emisoras tras sincronizar. Desplazamiento táctil con inercia, toque para escuchar y estrella para guardar o
/// quitar de favoritas.
/// </summary>
/// <remarks>
/// <para><b>Memoria:</b> el texto de cada fila (recortado con «…» al ancho disponible) se calcula una vez y se guarda
/// en caché; dibujar y desplazar no asigna memoria.</para>
/// </remarks>
public partial class StationListView : Control
{
    /// <summary>Alto de fila (px lógicos).</summary>
    public const float RowHeight = 108f;

    private const float StarArea = 92f;
    private const int TitleSize = 25;
    private const int SubtitleSize = 19;
    private readonly Dictionary<Station, RowText> _text = new(256);
    private readonly StyleBoxFlat _rowBox = new() { AntiAliasing = true };
    private int[] _items = new int[256];
    private int _count;
    private RadioController? _radio;
    private float _scroll;
    private float _velocity;
    private bool _pressed;
    private bool _dragging;
    private Vector2 _pressPosition;
    private float _lastY;
    private ulong _lastMotionUsec;
    private Province _textProvince;
    private float _textWidth;

    /// <summary>Crea la lista.</summary>
    public StationListView()
    {
        ClipContents = true;
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;
        SizeFlagsVertical = SizeFlags.ExpandFill;
    }

    /// <summary>Texto que se muestra cuando no hay filas.</summary>
    public string EmptyText { get; set; } = "No hay emisoras que coincidan con la búsqueda.";

    /// <summary>Número de filas.</summary>
    public int Count => _count;

    /// <summary>Asocia la lista al presentador.</summary>
    /// <param name="radio">Presentador.</param>
    /// <exception cref="ArgumentNullException">Si es nulo.</exception>
    public void Bind(RadioController radio) => _radio = radio ?? throw new ArgumentNullException(nameof(radio));

    /// <summary>Sustituye las filas (índices del catálogo).</summary>
    /// <param name="stationIndices">Índices en el orden a mostrar.</param>
    /// <param name="resetScroll"><c>true</c> para volver al principio; <c>false</c> conserva la posición.</param>
    public void SetItems(ReadOnlySpan<int> stationIndices, bool resetScroll = true)
    {
        if (_items.Length < stationIndices.Length)
        {
            _items = new int[stationIndices.Length];
        }

        stationIndices.CopyTo(_items);
        _count = stationIndices.Length;
        _scroll = resetScroll ? 0f : Mathf.Clamp(_scroll, 0f, MaxScroll);
        _velocity = 0f;
        QueueRedraw();
    }

    /// <summary>Repinta (emisora actual y favoritas pueden haber cambiado).</summary>
    public void Refresh() => QueueRedraw();

    /// <summary>Desplaza la lista para que se vea la emisora indicada.</summary>
    /// <param name="station">Emisora.</param>
    public void EnsureVisible(Station station)
    {
        if (_radio is null)
        {
            return;
        }

        for (int i = 0; i < _count; i++)
        {
            if (ReferenceEquals(_radio.Repository[_items[i]], station))
            {
                float top = i * RowHeight;
                if (top < _scroll || top + RowHeight > _scroll + Size.Y)
                {
                    _scroll = Mathf.Clamp(top - ((Size.Y - RowHeight) / 2f), 0f, MaxScroll);
                    QueueRedraw();
                }

                return;
            }
        }
    }

    /// <inheritdoc />
    public override void _Notification(int what)
    {
        if (what is (int)NotificationResized or (int)NotificationThemeChanged)
        {
            _text.Clear();
            _scroll = Mathf.Clamp(_scroll, 0f, MaxScroll);
            QueueRedraw();
        }
    }

    /// <inheritdoc />
    public override void _GuiInput(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } button:
                if (button.Pressed)
                {
                    _pressed = true;
                    _dragging = false;
                    _velocity = 0f;
                    _pressPosition = button.Position;
                    _lastY = button.Position.Y;
                    _lastMotionUsec = Time.GetTicksUsec();
                }
                else if (_pressed)
                {
                    _pressed = false;
                    if (!_dragging)
                    {
                        Tap(button.Position);
                    }
                    else
                    {
                        SetProcess(true);
                    }
                }

                AcceptEvent();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelDown, Pressed: true }:
                ScrollBy(RowHeight * 1.2f);
                AcceptEvent();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelUp, Pressed: true }:
                ScrollBy(-RowHeight * 1.2f);
                AcceptEvent();
                break;
            case InputEventMouseMotion motion when _pressed:
                if (!_dragging && Mathf.Abs(motion.Position.Y - _pressPosition.Y) > 14f)
                {
                    _dragging = true;
                }

                if (_dragging)
                {
                    float dy = motion.Position.Y - _lastY;
                    ulong now = Time.GetTicksUsec();
                    float dt = Mathf.Max(0.001f, (now - _lastMotionUsec) / 1_000_000f);
                    _velocity = Mathf.Lerp(_velocity, -dy / dt, 0.4f);
                    _lastY = motion.Position.Y;
                    _lastMotionUsec = now;
                    ScrollBy(-dy);
                }

                AcceptEvent();
                break;
        }
    }

    /// <inheritdoc />
    public override void _Process(double delta)
    {
        if (_pressed || Mathf.Abs(_velocity) < 20f)
        {
            _velocity = 0f;
            SetProcess(false);
            return;
        }

        ScrollBy(_velocity * (float)delta);
        _velocity *= Mathf.Pow(0.04f, (float)delta);
        if (_scroll <= 0f || _scroll >= MaxScroll)
        {
            _velocity = 0f;
        }
    }

    /// <inheritdoc />
    public override void _Draw()
    {
        ThemeTokens t = UiTheme.Tokens;
        if (_radio is not { } r)
        {
            return;
        }

        if (_count == 0)
        {
            DrawString(UiTheme.Fonts.Regular, new Vector2(24, 60), EmptyText, HorizontalAlignment.Center, Size.X - 48, 22, UiTheme.ToGodot(t.TextMuted));
            return;
        }

        EnsureTextCache(r.Province);
        Font titleFont = UiTheme.Fonts.SemiBold;
        Font subFont = UiTheme.Fonts.Regular;
        Font monoFont = UiTheme.Fonts.Bold;
        Color text = UiTheme.ToGodot(t.Text);
        Color muted = UiTheme.ToGodot(t.TextMuted);
        Color accent = UiTheme.ToGodot(t.Accent);
        Color favorite = UiTheme.ToGodot(t.Favorite);
        Color border = UiTheme.ToGodot(t.Border);
        int first = Math.Max(0, (int)(_scroll / RowHeight));
        int last = Math.Min(_count - 1, (int)((_scroll + Size.Y) / RowHeight));
        Station? current = r.Station;
        for (int i = first; i <= last; i++)
        {
            Station station = r.Repository[_items[i]];
            float y = (i * RowHeight) - _scroll;
            var row = new Rect2(0, y + 4, Size.X, RowHeight - 8);
            bool playing = ReferenceEquals(station, current);
            _rowBox.BgColor = UiTheme.ToGodot(playing ? t.AccentSoft : t.Surface);
            _rowBox.SetCornerRadiusAll(18);
            DrawStyleBox(_rowBox, row);

            RowText rowText = TextFor(station);
            Vector2 avatar = new(row.Position.X + 50, row.GetCenter().Y);
            DrawCircle(avatar, 32f, playing ? accent : UiTheme.ToGodot(t.ButtonHover), true, -1, true);
            DrawString(monoFont, new Vector2(avatar.X - 32, avatar.Y + 9), rowText.Initials, HorizontalAlignment.Center, 64, 24, playing ? UiTheme.ToGodot(t.OnAccent) : text);

            float textX = row.Position.X + 98;
            DrawString(titleFont, new Vector2(textX, row.Position.Y + 44), rowText.Title, HorizontalAlignment.Left, -1, TitleSize, text);
            DrawString(subFont, new Vector2(textX, row.Position.Y + 78), rowText.Subtitle, HorizontalAlignment.Left, -1, SubtitleSize, muted);

            bool isFavorite = r.Favorites.IsFavorite(station.Id);
            VectorIcons.Star(this, new Vector2(Size.X - (StarArea / 2f), row.GetCenter().Y), 19f, isFavorite ? favorite : muted, isFavorite, 2.5f);
        }

        if (MaxScroll > 0f)
        {
            float trackHeight = Size.Y;
            float thumb = Mathf.Max(48f, trackHeight * (Size.Y / (_count * RowHeight)));
            float thumbY = (trackHeight - thumb) * (_scroll / MaxScroll);
            DrawRect(new Rect2(Size.X - 5, thumbY, 4, thumb), border);
        }
    }

    private float MaxScroll => Mathf.Max(0f, (_count * RowHeight) - Size.Y + 8f);

    private void ScrollBy(float dy)
    {
        float next = Mathf.Clamp(_scroll + dy, 0f, MaxScroll);
        if (!Mathf.IsEqualApprox(next, _scroll))
        {
            _scroll = next;
            QueueRedraw();
        }
    }

    private void Tap(Vector2 position)
    {
        if (_radio is not { } r)
        {
            return;
        }

        int index = (int)((position.Y + _scroll) / RowHeight);
        if (index < 0 || index >= _count)
        {
            return;
        }

        Station station = r.Repository[_items[index]];
        if (position.X >= Size.X - StarArea)
        {
            r.ToggleFavorite(station);
        }
        else
        {
            r.PlayStation(station);
        }

        QueueRedraw();
    }

    private void EnsureTextCache(Province province)
    {
        if (province != _textProvince || !Mathf.IsEqualApprox(_textWidth, Size.X))
        {
            _text.Clear();
            _textProvince = province;
            _textWidth = Size.X;
        }
    }

    private RowText TextFor(Station station)
    {
        if (!_text.TryGetValue(station, out RowText? row))
        {
            float available = Size.X - 98 - StarArea - 8;
            string title = TextFit.Ellipsize(UiTheme.Fonts.SemiBold, station.Name, TitleSize, available);
            string subtitle = TextFit.Ellipsize(UiTheme.Fonts.Regular, UiText.Subtitle(station, _textProvince), SubtitleSize, available);
            row = new RowText(title, subtitle, Initials(station.Name));
            _text[station] = row;
        }

        return row;
    }

    private static string Initials(string name)
    {
        Span<char> buffer = stackalloc char[2];
        int n = 0;
        bool start = true;
        foreach (char c in name)
        {
            if (char.IsLetterOrDigit(c))
            {
                if (start && n < 2)
                {
                    buffer[n++] = char.ToUpperInvariant(c);
                }

                start = false;
            }
            else
            {
                start = true;
            }
        }

        return n == 0 ? "?" : new string(buffer[..n]);
    }

    private sealed record RowText(string Title, string Subtitle, string Initials);
}
#endif
