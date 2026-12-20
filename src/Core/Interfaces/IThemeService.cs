using RadioEmblema.Core.Models;

namespace RadioEmblema.Core.Interfaces;

/// <summary>
/// Servicio de temas visuales. Mantiene el modo activo (Claro, Oscuro, Noche OLED, Personalizado)
/// y el paradigma estético (Moderna / Analógica), intercambiables en caliente.
/// </summary>
/// <remarks>Los cambios se notifican mediante <c>ThemeChangedEvent</c> en el <c>EventBus</c>.</remarks>
public interface IThemeService
{
    /// <summary>Paleta activa.</summary>
    ThemeConfig Current { get; }

    /// <summary>Paradigma estético activo.</summary>
    ViewStyle Style { get; }

    /// <summary>Última paleta personalizada guardada por el usuario.</summary>
    ThemeConfig CustomPalette { get; }

    /// <summary>Activa un modo. Para <see cref="ThemeMode.Personalizado"/> se usa <see cref="CustomPalette"/>.</summary>
    /// <param name="mode">Modo a activar.</param>
    void ApplyMode(ThemeMode mode);

    /// <summary>Cambia el paradigma estético.</summary>
    /// <param name="style">Estética deseada.</param>
    void ApplyStyle(ViewStyle style);

    /// <summary>
    /// Intenta guardar y activar una paleta personalizada. Se rechaza si no supera la validación de contraste.
    /// </summary>
    /// <param name="palette">Paleta propuesta por el usuario.</param>
    /// <param name="report">Informe de contraste calculado.</param>
    /// <returns><c>true</c> si se aceptó y aplicó.</returns>
    bool TryApplyCustom(ThemeConfig palette, out ContrastReport report);
}
