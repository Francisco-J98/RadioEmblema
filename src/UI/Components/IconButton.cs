#if GODOT
using Godot;
using RadioEmblema.UI.ThemeEngine;

namespace RadioEmblema.UI.Components;

/// <summary>
/// Botón táctil con icono vectorial y rótulo, usado en la botonera y en las tarjetas. Tiene un estado «activo»
/// (encendido, silencio, escaneo…) que se pinta con el color de acento, y un modo redondo para los controles de
/// reproducción.
/// </summary>
/// <remarks>Dibujo propio en <c>_Draw</c> con los colores de <see cref="UiTheme.Tokens"/>; sin asignaciones al pintar.</remarks>
public partial class IconButton : Button
{
    private readonly StyleBoxFlat _fillBox = new() { AntiAliasing = true };
    private readonly StyleBoxFlat _outlineBox = new() { DrawCenter = false, AntiAliasing = true };
    private IconKind _icon;
    private string _caption = string.Empty;
    private bool _active;
    private bool _round;

    /// <summary>Crea el botón.</summary>
    public IconButton()
    {
        FocusMode = FocusModeEnum.None;
        Flat = true;
        CustomMinimumSize = new Vector2(96, 96);
        MouseFilter = MouseFilterEnum.Stop;
    }

    /// <summary>Crea el botón con icono y rótulo.</summary>
    /// <param name="icon">Icono.</param>
    /// <param name="caption">Rótulo (vacío para solo icono).</param>
    /// <param name="tooltip">Descripción accesible.</param>
    public IconButton(IconKind icon, string caption, string tooltip)
        : this()
    {
        _icon = icon;
        _caption = caption;
        TooltipText = tooltip;
    }

    /// <summary>Icono.</summary>
    public IconKind IconKind
    {
        get => _icon;
        set
        {
            if (_icon != value)
            {
                _icon = value;
                QueueRedraw();
            }
        }
    }

    /// <summary>Rótulo bajo el icono.</summary>
    public string Caption
    {
        get => _caption;
        set
        {
            if (!string.Equals(_caption, value, System.StringComparison.Ordinal))
            {
                _caption = value ?? string.Empty;
                QueueRedraw();
            }
        }
    }

    /// <summary>Estado activo (se pinta con acento).</summary>
    public bool Active
    {
        get => _active;
        set
        {
            if (_active != value)
            {
                _active = value;
                QueueRedraw();
            }
        }
    }

    /// <summary>Botón circular relleno de acento (reproducir/pausa).</summary>
    public bool Round
    {
        get => _round;
        set
        {
            _round = value;
            QueueRedraw();
        }
    }

    /// <summary>Color del icono cuando no está activo; <c>null</c> para el color de texto.</summary>
    public Color? IconColor { get; set; }

    /// <inheritdoc />
    public override void _Notification(int what)
    {
        if (what is (int)NotificationThemeChanged or (int)NotificationMouseEnter or (int)NotificationMouseExit or (int)NotificationResized)
        {
            QueueRedraw();
        }
    }

    /// <inheritdoc />
    public override void _Draw()
    {
        ThemeTokens t = UiTheme.Tokens;
        Vector2 size = Size;
        bool pressed = ButtonPressed || GetDrawMode() == DrawMode.Pressed;
        bool hover = GetDrawMode() is DrawMode.Hover or DrawMode.HoverPressed;
        Color fg;
        if (_round)
        {
            float radius = Mathf.Min(size.X, size.Y) * 0.5f;
            Color fill = UiTheme.ToGodot(t.Accent);
            if (pressed)
            {
                fill = fill.Darkened(0.15f);
            }

            DrawCircle(size / 2f, radius, fill, true, -1, true);
            fg = UiTheme.ToGodot(t.OnAccent);
        }
        else
        {
            Color fill = UiTheme.ToGodot(_active ? t.AccentSoft : pressed ? t.ButtonPressed : hover ? t.ButtonHover : t.Button);
            DrawRoundRect(new Rect2(Vector2.Zero, size), GodotThemeFactory.ControlRadius, fill);
            if (_active)
            {
                DrawRoundRectOutline(new Rect2(Vector2.One, size - (Vector2.One * 2)), GodotThemeFactory.ControlRadius, UiTheme.ToGodot(t.Accent), 2f);
            }

            fg = _active ? UiTheme.ToGodot(t.Accent) : IconColor ?? UiTheme.ToGodot(t.Text);
            if (Disabled)
            {
                fg = UiTheme.ToGodot(t.TextMuted) with { A = 0.6f };
            }
        }

        bool hasCaption = _caption.Length > 0 && !_round;
        float iconSize = hasCaption ? Mathf.Min(size.Y * 0.42f, size.X * 0.5f) : Mathf.Min(size.X, size.Y) * 0.46f;
        float iconTop = hasCaption ? (size.Y * 0.36f) - (iconSize / 2f) : (size.Y - iconSize) / 2f;
        VectorIcons.Draw(this, _icon, new Rect2(new Vector2((size.X - iconSize) / 2f, iconTop), new Vector2(iconSize, iconSize)), fg);
        if (hasCaption)
        {
            Font font = UiTheme.Fonts.SemiBold;
            const int fontSize = 19;
            float ascent = font.GetAscent(fontSize);
            DrawString(font, new Vector2(4, (size.Y * 0.78f) + (ascent * 0.35f)), _caption, HorizontalAlignment.Center, size.X - 8, fontSize, fg);
        }
    }

    private void DrawRoundRect(Rect2 rect, float radius, Color color)
    {
        _fillBox.BgColor = color;
        _fillBox.SetCornerRadiusAll((int)radius);
        DrawStyleBox(_fillBox, rect);
    }

    private void DrawRoundRectOutline(Rect2 rect, float radius, Color color, float width)
    {
        _outlineBox.BorderColor = color;
        _outlineBox.SetCornerRadiusAll((int)radius);
        _outlineBox.SetBorderWidthAll((int)width);
        DrawStyleBox(_outlineBox, rect);
    }
}
#endif
