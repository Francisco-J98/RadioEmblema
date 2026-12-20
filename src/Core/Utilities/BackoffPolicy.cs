using System;

namespace RadioEmblema.Core.Utilities;

/// <summary>
/// Política de reintento con espera exponencial y fluctuación aleatoria («jitter»), usada para la
/// reconexión de flujos de Internet y de receptores USB.
/// </summary>
/// <remarks>
/// Espera(n) = min(máximo, base·2ⁿ) · (1 ± jitter). La fluctuación evita que muchos clientes
/// reconecten a la vez contra el mismo servidor. Struct mutable sin asignaciones.
/// </remarks>
public struct BackoffPolicy
{
    private int _attempt;

    /// <summary>Crea la política.</summary>
    /// <param name="initialDelay">Primera espera.</param>
    /// <param name="maxDelay">Espera máxima.</param>
    /// <param name="jitter">Fluctuación relativa en [0, 0,5].</param>
    public BackoffPolicy(TimeSpan initialDelay, TimeSpan maxDelay, double jitter = 0.2)
    {
        if (initialDelay <= TimeSpan.Zero || maxDelay < initialDelay)
        {
            throw new ArgumentOutOfRangeException(nameof(initialDelay), "Las esperas de reintento no son coherentes.");
        }

        Guard.FiniteInRange(jitter, 0, 0.5, nameof(jitter));
        InitialDelay = initialDelay;
        MaxDelay = maxDelay;
        Jitter = jitter;
        _attempt = 0;
    }

    /// <summary>Política por defecto para streaming: 0,5 s a 30 s.</summary>
    public static BackoffPolicy Streaming => new(TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(30));

    /// <summary>Primera espera.</summary>
    public TimeSpan InitialDelay { get; }

    /// <summary>Espera máxima.</summary>
    public TimeSpan MaxDelay { get; }

    /// <summary>Fluctuación relativa.</summary>
    public double Jitter { get; }

    /// <summary>Intentos fallidos consecutivos.</summary>
    public readonly int Attempt => _attempt;

    /// <summary>Calcula la siguiente espera e incrementa el contador de intentos.</summary>
    /// <returns>Tiempo a esperar antes del próximo intento.</returns>
    public TimeSpan NextDelay()
    {
        double exponent = Math.Min(_attempt, 20);
        double ms = Math.Min(MaxDelay.TotalMilliseconds, InitialDelay.TotalMilliseconds * Math.Pow(2, exponent));
        double factor = 1.0 + (((Random.Shared.NextDouble() * 2.0) - 1.0) * Jitter);
        _attempt++;
        return TimeSpan.FromMilliseconds(Math.Max(1, ms * factor));
    }

    /// <summary>Reinicia el contador tras una conexión correcta.</summary>
    public void Reset() => _attempt = 0;
}
