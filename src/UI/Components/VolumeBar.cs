#if GODOT
using System;
using Godot;
using RadioEmblema.UI.Presentation;
using RadioEmblema.UI.ThemeEngine;

namespace RadioEmblema.UI.Components;

/// <summary>
/// Control de volumen siempre a la vista: botón de silencio y deslizador. Antes el volumen solo se podía cambiar
/// desde Ajustes.
/// </summary>
/// <remarks>
/// El deslizador se dibuja a mano con los colores del tema (pista, relleno y tirador) y responde al arrastre, al
/// toque en cualquier punto de la pista y a la rueda del ratón. No asigna memoria al refrescarse ni al dibujarse.
/// </remarks>
public partial class VolumeBar : HBoxContainer
{
    private readonly IconButton _mute = new(IconKind.Altavoz, string.Empty, "Silenciar o recuperar el sonido") { CustomMinimumSize = new Vector2(64, 64), Name = "BotonSilencioRapido" };
    private readonly Slider _slider = new() { Name = "DeslizadorVolumen" };
    private RadioController? _radio;

    /// <summary>Crea el control (sin enlazar).</summary>
    public VolumeBar()
    {
        AddThemeConstantOverride("separation", 14);
        AddChild(_mute);
        AddChild(_slider);
        _mute.Pressed += () => _radio?.ToggleMute();
        _slider.Changed += value => _radio?.SetVolume(value);
    }

    /// <summary>Enlaza el control con el presentador.</summary>
    /// <param name="radio">Presentador.</param>
    /// <exception cref="ArgumentNullException">Si es nulo.</exception>
    public void Bind(RadioController radio)
    {
        _radio = radio ?? throw new ArgumentNullException(nameof(radio));
        Refresh();
    }

    /// <summary>Refleja el volumen y el silencio actuales.</summary>
    public void Refresh()
    {
        if (_radio is not { } r)
        {
            return;
        }

        _mute.IconKind = r.IsMuted || r.Volume <= 0f ? IconKind.Silencio : IconKind.Altavoz;
        _mute.Active = r.IsMuted;
        _slider.SetValue(r.Volume, r.IsMuted);
    }

    /// <summary>Deslizador horizontal dibujado a mano.</summary>
    private sealed partial class Slider : Control
    {
        private const float Knob = 15f;
        private const float Track = 8f;
        private readonly StyleBoxFlat _box = new() { AntiAliasing = true };
        private float _value;
        private bool _dimmed;
        private bool _dragging;

        public Slider()
        {
            CustomMinimumSize = new Vector2(160, 64);
            SizeFlagsHorizontal = SizeFlags.ExpandFill;
            MouseFilter = MouseFilterEnum.Stop;
            FocusMode = FocusModeEnum.None;
            TooltipText = "Volumen";
            MouseDefaultCursorShape = CursorShape.PointingHand;
        }

        /// <summary>El usuario ha movido el deslizador (valor 0–1).</summary>
        public event Action<float>? Changed;

        public void SetValue(float value, bool dimmed)
        {
            if (_dragging)
            {
                value = _value; // Mientras se arrastra manda el dedo, no el eco del presentador.
            }

            if (!Mathf.IsEqualApprox(value, _value) || dimmed != _dimmed)
            {
                _value = Mathf.Clamp(value, 0f, 1f);
                _dimmed = dimmed;
                QueueRedraw();
            }
        }

        public override void _Notification(int what)
        {
            if (what is (int)NotificationThemeChanged or (int)NotificationResized)
            {
                QueueRedraw();
            }
        }

        public override void _GuiInput(InputEvent @event)
        {
            switch (@event)
            {
                case InputEventMouseButton { ButtonIndex: MouseButton.Left } button:
                    _dragging = button.Pressed;
                    if (button.Pressed)
                    {
                        Apply(button.Position.X);
                    }

                    AcceptEvent();
                    break;
                case InputEventMouseButton { ButtonIndex: MouseButton.WheelUp, Pressed: true }:
                    Step(+0.05f);
                    AcceptEvent();
                    break;
                case InputEventMouseButton { ButtonIndex: MouseButton.WheelDown, Pressed: true }:
                    Step(-0.05f);
                    AcceptEvent();
                    break;
                case InputEventMouseMotion motion when _dragging:
                    Apply(motion.Position.X);
                    AcceptEvent();
                    break;
            }
        }

        public override void _Draw()
        {
            ThemeTokens t = UiTheme.Tokens;
            float left = Knob;
            float width = Mathf.Max(1f, Size.X - (2 * Knob));
            float y = Size.Y / 2f;
            float x = left + (width * _value);
            Color accent = UiTheme.ToGodot(t.Accent);
            if (_dimmed)
            {
                accent = UiTheme.ToGodot(t.TextMuted);
            }

            _box.SetCornerRadiusAll((int)(Track / 2f));
            _box.BgColor = UiTheme.ToGodot(t.Border);
            DrawStyleBox(_box, new Rect2(left, y - (Track / 2f), width, Track));
            if (x - left > 1f)
            {
                _box.BgColor = accent;
                DrawStyleBox(_box, new Rect2(left, y - (Track / 2f), x - left, Track));
            }

            DrawCircle(new Vector2(x, y), _dragging ? Knob : Knob - 2f, accent, true, -1, true);
            DrawCircle(new Vector2(x, y), 5f, UiTheme.ToGodot(t.Surface), true, -1, true);
        }

        private void Step(float delta)
        {
            float next = Mathf.Clamp(Mathf.Round((_value + delta) * 20f) / 20f, 0f, 1f);
            if (!Mathf.IsEqualApprox(next, _value))
            {
                _value = next;
                QueueRedraw();
                Changed?.Invoke(next);
            }
        }

        private void Apply(float x)
        {
            float width = Mathf.Max(1f, Size.X - (2 * Knob));
            float next = Mathf.Clamp((x - Knob) / width, 0f, 1f);
            next = Mathf.Round(next * 100f) / 100f;
            QueueRedraw();
            if (!Mathf.IsEqualApprox(next, _value))
            {
                _value = next;
                Changed?.Invoke(next);
            }
        }
    }
}
#endif
