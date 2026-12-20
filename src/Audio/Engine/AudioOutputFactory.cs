using System;
using RadioEmblema.Core.Interfaces;

namespace RadioEmblema.Audio.Engine;

/// <summary>Elige la salida de audio adecuada para la plataforma.</summary>
public static class AudioOutputFactory
{
    /// <summary>
    /// Crea la salida: AAudio en Android (sigue sonando en segundo plano) o, en el resto de plataformas,
    /// la salida de Godot que se proporcione.
    /// </summary>
    /// <param name="desktopFallback">Salida a usar fuera de Android (p. ej. un nodo <c>GodotAudioOutput</c> ya añadido al árbol).</param>
    /// <returns>La salida elegida.</returns>
    /// <exception cref="PlatformNotSupportedException">Si no es Android y no se aporta alternativa.</exception>
    public static IAudioOutput Create(IAudioOutput? desktopFallback)
    {
        if (OperatingSystem.IsAndroid())
        {
            return new AAudioOutput();
        }

        return desktopFallback ?? throw new PlatformNotSupportedException("No hay salida de audio disponible para esta plataforma.");
    }
}
