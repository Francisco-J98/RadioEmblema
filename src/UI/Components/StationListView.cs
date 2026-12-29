#if GODOT
using System;
using System.Collections.Generic;
using Godot;
using RadioEmblema.Core.Models;
using RadioEmblema.UI.Presentation;
using RadioEmblema.UI.ThemeEngine;

namespace RadioEmblema.UI.Components;

/// <summary>
/// Lista de emisoras virtualizada: solo se dibujan las celdas visibles, así que funciona igual con 70 que con miles
/// de emisoras tras sincronizar. Toque para escuchar y estrella para guardar o quitar de favoritas.
/// </summary>
/// <remarks>
/// <para><b>Móvil:</b> desplazamiento táctil con inercia.</para>
/// <para><b>Escritorio:</b> la lista se reparte en varias columnas cuando hay anchura, resalta la emisora bajo el
/// cursor, la rueda desplaza con suavidad, la barra lateral se puede arrastrar y las teclas Inicio, Fin, RePág y
/// AvPág la recorren.</para>
/// <para><b>Memoria:</b> el texto de cada fila (recortado con «…» al ancho disponible) se calcula una vez y se guarda
/// en caché; dibujar y desplazar no asigna memoria.</para>
/// </remarks>
public partial class StationListView : Control
{
    /// <summary>Alto de fila (px lógicos).</summary>
    public const float RowHeight = 108f;

    /// <summary>Ancho mínimo de una columna; por debajo de dos veces este ancho hay una sola columna.</summary>
    public const float MinColumnWidth = 600f;

    private const float StarArea = 92f;
    private const float ColumnGap = 12f;
    private const float ScrollBarZone = 22f;
    private const int TitleSize = 25;
    private const int SubtitleSize = 19;

    /// <summary>Plataforma táctil (móvil o tableta): sin resalte de cursor ni arrastre de la barra lateral.</summary>
    private static readonly bool TouchFirst = OS.HasFeature("mobile");

    private readonly Dictionary<Station, RowText> _text = new(256);
    private readonly StyleBoxFlat _rowBox = new() { AntiAliasing = true };
    private readonly StyleBoxFlat _barBox = new() { AntiAliasing = true };
    private int[] _items = new int[256];
    private int _count;
    private RadioController? _radio;
    private float _scroll;
    private float _scrollTarget;
    private float _velocity;
    private bool _pressed;
    private bool _dragging;
    private bool _draggingBar;
    private bool _wheelGlide;
    private float _barGrabOffset;
    private Vector2 _pressPosition;
    private float _lastY;
    private ulong _lastMotionUsec;
    private Province _textProvince;
    private float _textWidth;
    private int _hover = -1;
    private bool _hoverStar;

    /// <summary>Crea la lista vacía.</summary>
    public StationListView()
    {
        ClipContents = true;
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;
        SizeFlagsVertical = SizeFlags.ExpandFill;
    }

    /// <summary>Texto que se muestra cuando no hay emisoras.</summary>
    public string EmptyText { get; set; } = "No hay emisoras que coincidan con la búsqueda.";

    /// <summary>Número de emisoras en la lista.</summary>
    public int Count => _count;

    /// <summary>Columnas en uso según la anchura actual.</summary>
    public int Columns => Math.Max(1, (int)((Size.X + ColumnGap) / (MinColumnWidth + ColumnGap)));

    /// <summary>Enlaza la lista con el presentador.</summary>
    /// <param name="radio">Presentador.</param>
    /// <exception cref="ArgumentNullException">Si es nulo.</exception>
    public void Bind(RadioController radio) => _radio = radio ?? throw new ArgumentNullException(nameof(radio));

    /// <summary>Sustituye el contenido de la lista.</summary>
    /// <param name="stationIndices">Índices del catálogo, en el orden a mostrar.</param>
    /// <param name="resetScroll">Si vuelve al principio.</param>
    public void SetItems(ReadOnlySpan<int> stationIndices, bool resetScroll = true)
    {
        if (_items.Length < stationIndices.Length)
        {
            _items = new int[stationIndices.Length];
        }

        stationIndices.CopyTo(_items);
        _count = stationIndices.Length;
        _scroll = resetScroll ? 0f : Mathf.Clamp(_scroll, 0f, MaxScroll);
        _scrollTarget = _scroll;
        _velocity = 0f;
        _wheelGlide = false;
        _hover = -1;
        QueueRedraw();
    }

    /// <summary>Repinta la lista (cambio de emisora, favoritas o tema).</summary>
    public void Refresh() => QueueRedraw();

    /// <summary>Desplaza la lista lo justo para que la emisora quede a la vista.</summary>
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
                float top = (i / Columns) * RowHeight;
                if (top < _scroll || top + RowHeight > _scroll + Size.Y)
                {
                    _scroll = Mathf.Clamp(top - ((Size.Y - RowHeight) / 2f), 0f, MaxScroll);
                    _scrollTarget = _scroll;
                    _wheelGlide = false;
                    QueueRedraw();
                }

                return;
            }
        }
    }

    /// <summary>Desplaza la lista por páginas o a los extremos (teclado).</summary>
    /// <param name="key">Inicio, Fin, RePág o AvPág.</param>
    /// <returns><c>true</c> si la tecla se ha usado.</returns>
    public bool HandleNavigationKey(Key key)
    {
        float page = Mathf.Max(RowHeight, Size.Y - RowHeight);
        switch (key)
        {
            case Key.Home:
                GlideTo(0f);
                return true;
            case Key.End:
                GlideTo(MaxScroll);
                return true;
            case Key.Pageup:
                GlideTo(_scrollTarget - page);
                return true;
            case Key.Pagedown:
                GlideTo(_scrollTarget + page);
                return true;
            default:
                return false;
        }
    }

    /// <inheritdoc />
    public override void _Notification(int what)
    {
        switch (what)
        {
            case (int)NotificationResized:
            case (int)NotificationThemeChanged:
                _text.Clear();
                _scroll = Mathf.Clamp(_scroll, 0f, MaxScroll);
                _scrollTarget = _scroll;
                QueueRedraw();
                break;
            case (int)NotificationMouseExit:
                SetHover(-1, false);
                break;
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
                    _wheelGlide = false;
                    _pressPosition = button.Position;
                    _lastY = button.Position.Y;
                    _lastMotionUsec = Time.GetTicksUsec();
                    _draggingBar = TryGrabScrollBar(button.Position);
                    QueueRedraw();
                }
                else if (_pressed)
                {
                    _pressed = false;
                    if (_draggingBar)
                    {
                        _draggingBar = false;
                    }
                    else if (!_dragging)
                    {
                        Tap(button.Position);
                    }
                    else
                    {
                        SetProcess(true);
                    }

                    QueueRedraw();
                }

                AcceptEvent();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelDown, Pressed: true } wheel:
                GlideTo(_scrollTarget + (RowHeight * 1.5f * Mathf.Max(1f, wheel.Factor)));
                AcceptEvent();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelUp, Pressed: true } wheel:
                GlideTo(_scrollTarget - (RowHeight * 1.5f * Mathf.Max(1f, wheel.Factor)));
                AcceptEvent();
                break;
            case InputEventPanGesture pan:
                ScrollBy(pan.Delta.Y * 40f);
                AcceptEvent();
                break;
            case InputEventMouseMotion motion when _pressed:
                if (_draggingBar)
                {
                    DragScrollBar(motion.Position.Y);
                }
                else
                {
                    if (!_dragging && Mathf.Abs(motion.Position.Y - _pressPosition.Y) > 14f)
                    {
                        _dragging = true;
                        QueueRedraw();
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
                }

                AcceptEvent();
                break;
            case InputEventMouseMotion motion:
                UpdateHover(motion.Position);
                break;
        }
    }

    /// <inheritdoc />
    public override void _Process(double delta)
    {
        if (_wheelGlide)
        {
            // Aproximación exponencial al destino de la rueda o del teclado (independiente de los fotogramas).
            float next = Mathf.Lerp(_scroll, _scrollTarget, 1f - Mathf.Exp(-18f * (float)delta));
            if (Mathf.Abs(_scrollTarget - next) < 0.5f)
            {
                next = _scrollTarget;
                _wheelGlide = false;
            }

            if (!Mathf.IsEqualApprox(next, _scroll))
            {
                _scroll = next;
                QueueRedraw();
            }

            if (!_wheelGlide)
            {
                SetProcess(false);
            }

            return;
        }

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
        Color surface = UiTheme.ToGodot(t.Surface);
        Color surfaceHover = UiTheme.ToGodot(t.SurfaceAlt);
        Color surfacePressed = UiTheme.ToGodot(t.ButtonPressed);
        Color playingFill = UiTheme.ToGodot(t.AccentSoft);
        Color avatarFill = UiTheme.ToGodot(t.ButtonHover);
        Color onAccent = UiTheme.ToGodot(t.OnAccent);
        int columns = Columns;
        float cellWidth = CellWidth(columns);
        int firstRow = Math.Max(0, (int)(_scroll / RowHeight));
        int lastRow = Math.Min(RowCount(columns) - 1, (int)((_scroll + Size.Y) / RowHeight));
        Station? current = r.Station;
        bool internet = r.Mode == ReceptionMode.Internet;
        bool sounding = r.IsPowered && !r.IsPaused;
        int pressedIndex = _pressed && !_dragging && !_draggingBar ? IndexAt(_pressPosition, out _) : -1;
        _rowBox.SetCornerRadiusAll(18);
        for (int rowIndex = firstRow; rowIndex <= lastRow; rowIndex++)
        {
            float y = (rowIndex * RowHeight) - _scroll;
            for (int column = 0; column < columns; column++)
            {
                int i = (rowIndex * columns) + column;
                if (i >= _count)
                {
                    break;
                }

                Station station = r.Repository[_items[i]];
                var cell = new Rect2(column * (cellWidth + ColumnGap), y + 4, cellWidth, RowHeight - 8);
                bool playing = ReferenceEquals(station, current);
                bool unavailable = internet && !station.HasInternetStream;
                _rowBox.BgColor = playing ? playingFill : i == pressedIndex ? surfacePressed : i == _hover ? surfaceHover : surface;
                if (playing)
                {
                    _rowBox.BorderColor = accent;
                    _rowBox.SetBorderWidthAll(2);
                }
                else
                {
                    _rowBox.SetBorderWidthAll(0);
                }

                DrawStyleBox(_rowBox, cell);

                RowText rowText = TextFor(station, cellWidth);
                Vector2 avatar = new(cell.Position.X + 50, cell.GetCenter().Y);
                DrawCircle(avatar, 32f, playing ? accent : avatarFill, true, -1, true);
                if (playing && sounding)
                {
                    // Barras de «sonando» en lugar de las iniciales.
                    for (int b = -1; b <= 1; b++)
                    {
                        float h = b == 0 ? 30f : 18f;
                        DrawRect(new Rect2(avatar.X + (b * 12f) - 3.5f, avatar.Y + 15f - h, 7f, h), onAccent);
                    }
                }
                else
                {
                    DrawString(monoFont, new Vector2(avatar.X - 32, avatar.Y + 9), rowText.Initials, HorizontalAlignment.Center, 64, 24, playing ? onAccent : unavailable ? muted : text);
                }

                float textX = cell.Position.X + 98;
                DrawString(titleFont, new Vector2(textX, cell.Position.Y + 44), rowText.Title, HorizontalAlignment.Left, -1, TitleSize, unavailable ? muted : text);
                DrawString(subFont, new Vector2(textX, cell.Position.Y + 78), rowText.Subtitle, HorizontalAlignment.Left, -1, SubtitleSize, muted);

                bool isFavorite = r.Favorites.IsFavorite(station.Id);
                bool starHover = i == _hover && _hoverStar;
                VectorIcons.Star(this, new Vector2(cell.End.X - (StarArea / 2f), cell.GetCenter().Y), starHover ? 22f : 19f, isFavorite ? favorite : starHover ? text : muted, isFavorite, 2.5f);
            }
        }

        if (MaxScroll > 0f)
        {
            Rect2 thumb = ThumbRect();
            _barBox.BgColor = _draggingBar ? accent : UiTheme.ToGodot(t.Border);
            _barBox.SetCornerRadiusAll(3);
            DrawStyleBox(_barBox, thumb);
        }
    }

    private float MaxScroll => Mathf.Max(0f, (RowCount(Columns) * RowHeight) - Size.Y + 8f);

    private int RowCount(int columns) => (_count + columns - 1) / columns;

    private float CellWidth(int columns) => (Size.X - 12f - (ColumnGap * (columns - 1))) / columns;

    private Rect2 ThumbRect()
    {
        float total = RowCount(Columns) * RowHeight;
        float height = Mathf.Max(56f, Size.Y * (Size.Y / Mathf.Max(1f, total)));
        float y = (Size.Y - height) * (MaxScroll <= 0f ? 0f : _scroll / MaxScroll);
        return new Rect2(Size.X - 7f, y, 6f, height);
    }

    private bool TryGrabScrollBar(Vector2 position)
    {
        // El arrastre de la barra es cosa de ratón: en móviles esa franja es parte de la lista.
        if (MaxScroll <= 0f || position.X < Size.X - ScrollBarZone || TouchFirst)
        {
            return false;
        }

        Rect2 thumb = ThumbRect();
        if (position.Y < thumb.Position.Y || position.Y > thumb.End.Y)
        {
            _barGrabOffset = thumb.Size.Y / 2f; // Clic en la pista: el tirador salta bajo el cursor.
            DragScrollBar(position.Y);
        }
        else
        {
            _barGrabOffset = position.Y - thumb.Position.Y;
        }

        return true;
    }

    private void DragScrollBar(float y)
    {
        Rect2 thumb = ThumbRect();
        float track = Mathf.Max(1f, Size.Y - thumb.Size.Y);
        float next = Mathf.Clamp((y - _barGrabOffset) / track, 0f, 1f) * MaxScroll;
        _wheelGlide = false;
        _velocity = 0f;
        if (!Mathf.IsEqualApprox(next, _scroll))
        {
            _scroll = next;
            _scrollTarget = next;
            QueueRedraw();
        }
    }

    private void GlideTo(float target)
    {
        _scrollTarget = Mathf.Clamp(target, 0f, MaxScroll);
        _velocity = 0f;
        _wheelGlide = true;
        SetProcess(true);
    }

    private void ScrollBy(float dy)
    {
        float next = Mathf.Clamp(_scroll + dy, 0f, MaxScroll);
        if (!Mathf.IsEqualApprox(next, _scroll))
        {
            _scroll = next;
            _scrollTarget = next;
            QueueRedraw();
        }
    }

    /// <summary>Índice de la emisora bajo un punto, o −1.</summary>
    /// <param name="position">Punto en coordenadas locales.</param>
    /// <param name="onStar">Si el punto cae sobre la estrella de la celda.</param>
    private int IndexAt(Vector2 position, out bool onStar)
    {
        onStar = false;
        int columns = Columns;
        float cellWidth = CellWidth(columns);
        float pitch = cellWidth + ColumnGap;
        if (position.X < 0f || position.Y < 0f || position.Y > Size.Y)
        {
            return -1;
        }

        int column = (int)(position.X / pitch);
        float inCell = position.X - (column * pitch);
        if (column >= columns || inCell > cellWidth)
        {
            return -1;
        }

        int index = ((int)((position.Y + _scroll) / RowHeight) * columns) + column;
        if (index < 0 || index >= _count)
        {
            return -1;
        }

        onStar = inCell >= cellWidth - StarArea;
        return index;
    }

    private void UpdateHover(Vector2 position)
    {
        // En móviles no hay cursor: un resalte se quedaría «pegado» a la última fila tocada.
        if (TouchFirst)
        {
            return;
        }

        int index = IndexAt(position, out bool onStar);
        SetHover(index, onStar);
        MouseDefaultCursorShape = index >= 0 ? CursorShape.PointingHand : CursorShape.Arrow;
    }

    private void SetHover(int index, bool onStar)
    {
        if (index != _hover || onStar != _hoverStar)
        {
            _hover = index;
            _hoverStar = onStar;
            QueueRedraw();
        }
    }

    private void Tap(Vector2 position)
    {
        if (_radio is not { } r)
        {
            return;
        }

        int index = IndexAt(position, out bool onStar);
        if (index < 0)
        {
            return;
        }

        Station station = r.Repository[_items[index]];
        if (onStar)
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

    private RowText TextFor(Station station, float cellWidth)
    {
        if (!_text.TryGetValue(station, out RowText? row))
        {
            float available = cellWidth - 98 - StarArea - 8;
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
