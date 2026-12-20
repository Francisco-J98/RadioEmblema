using System;
using RadioEmblema.Core.Events;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Data;

namespace RadioEmblema.UI.ThemeEngine;

/// <summary>
/// Motor de los 4 temas (Claro, Oscuro, Noche OLED y Personalizado) y de las 2 estéticas (Moderna y Analógica).
/// Persiste la elección en <see cref="SettingsManager"/> y la notifica con <see cref="ThemeChangedEvent"/> para que
/// las vistas se repinten en caliente, sin reiniciar.
/// </summary>
/// <remarks>Independiente de Godot. Se usa desde el hilo principal; los colores derivados se calculan una vez por cambio.</remarks>
public sealed class ThemeService : IThemeService
{
    private readonly SettingsManager _settings;
    private ThemeConfig _current;
    private ThemeTokens _tokens;

    /// <summary>Crea el servicio con las preferencias ya cargadas.</summary>
    /// <param name="settings">Gestor de preferencias.</param>
    /// <exception cref="ArgumentNullException">Si es nulo.</exception>
    public ThemeService(SettingsManager settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _current = Resolve(settings.Current);
        _tokens = ThemeTokens.From(_current);
    }

    /// <inheritdoc />
    public ThemeConfig Current => _current;

    /// <summary>Colores derivados del tema activo.</summary>
    public ThemeTokens Tokens => _tokens;

    /// <inheritdoc />
    public ViewStyle Style => _settings.Current.ViewStyle;

    /// <inheritdoc />
    public ThemeConfig CustomPalette => _settings.Current.CustomPalette;

    /// <summary>Modo activo.</summary>
    public ThemeMode Mode => _settings.Current.ThemeMode;

    /// <inheritdoc />
    /// <exception cref="ArgumentOutOfRangeException">Si el modo no existe.</exception>
    public void ApplyMode(ThemeMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Modo de tema no válido.");
        }

        Commit(_settings.Update(s => s with { ThemeMode = mode }));
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentOutOfRangeException">Si la estética no existe.</exception>
    public void ApplyStyle(ViewStyle style)
    {
        if (!Enum.IsDefined(style))
        {
            throw new ArgumentOutOfRangeException(nameof(style), style, "Estética no válida.");
        }

        Commit(_settings.Update(s => s with { ViewStyle = style }));
    }

    /// <inheritdoc />
    public bool TryApplyCustom(ThemeConfig palette, out ContrastReport report)
    {
        ArgumentNullException.ThrowIfNull(palette);
        ThemeConfig custom = palette with { Mode = ThemeMode.Personalizado };
        report = custom.Evaluate();
        if (!report.IsAccessible)
        {
            return false;
        }

        Commit(_settings.Update(s => s with { CustomPalette = custom, ThemeMode = ThemeMode.Personalizado }));
        return true;
    }

    /// <summary>Paleta que corresponde a unas preferencias.</summary>
    /// <param name="settings">Preferencias.</param>
    /// <returns>Paleta predefinida o la personalizada.</returns>
    public static ThemeConfig Resolve(UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.ThemeMode == ThemeMode.Personalizado ? settings.CustomPalette : ThemeConfig.PresetFor(settings.ThemeMode);
    }

    private void Commit(UserSettings settings)
    {
        ThemeConfig next = Resolve(settings);
        if (next != _current)
        {
            _current = next;
            _tokens = ThemeTokens.From(next);
        }

        _settings.Save();
        EventBus.Post(new ThemeChangedEvent(_current, settings.ViewStyle));
    }
}
