using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace RadioEmblema.Core.Utilities;

/// <summary>
/// Validaciones defensivas centralizadas (DRY) con mensajes en español.
/// Los métodos de lanzamiento están separados para que la ruta feliz sea inlineable por el JIT.
/// </summary>
public static class Guard
{
    /// <summary>Exige que la cadena no sea nula, vacía ni solo espacios.</summary>
    /// <param name="value">Valor a comprobar.</param>
    /// <param name="paramName">Nombre del parámetro.</param>
    /// <exception cref="ArgumentException">Si no cumple.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void NotNullOrWhiteSpace([NotNull] string? value, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            ThrowEmpty(paramName);
        }
    }

    /// <summary>Exige que un valor esté en [min, max].</summary>
    /// <param name="value">Valor.</param>
    /// <param name="min">Mínimo inclusivo.</param>
    /// <param name="max">Máximo inclusivo.</param>
    /// <param name="paramName">Nombre del parámetro.</param>
    /// <exception cref="ArgumentOutOfRangeException">Si está fuera de rango.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void InRange(int value, int min, int max, string paramName)
    {
        if (value < min || value > max)
        {
            ThrowRange(paramName, value, min, max);
        }
    }

    /// <summary>Exige que un número real sea finito y esté en [min, max].</summary>
    /// <param name="value">Valor.</param>
    /// <param name="min">Mínimo inclusivo.</param>
    /// <param name="max">Máximo inclusivo.</param>
    /// <param name="paramName">Nombre del parámetro.</param>
    /// <exception cref="ArgumentOutOfRangeException">Si no es finito o está fuera de rango.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void FiniteInRange(double value, double min, double max, string paramName)
    {
        if (!double.IsFinite(value) || value < min || value > max)
        {
            ThrowRange(paramName, value, min, max);
        }
    }

    /// <summary>Exige que un entero sea estrictamente positivo.</summary>
    /// <param name="value">Valor.</param>
    /// <param name="paramName">Nombre del parámetro.</param>
    /// <exception cref="ArgumentOutOfRangeException">Si es cero o negativo.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Positive(int value, string paramName)
    {
        if (value <= 0)
        {
            ThrowNotPositive(paramName, value);
        }
    }

    /// <summary>Exige que dos spans tengan al menos la longitud indicada.</summary>
    /// <param name="actual">Longitud disponible.</param>
    /// <param name="required">Longitud necesaria.</param>
    /// <param name="paramName">Nombre del parámetro.</param>
    /// <exception cref="ArgumentException">Si el búfer es demasiado pequeño.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void MinLength(int actual, int required, string paramName)
    {
        if (actual < required)
        {
            ThrowTooSmall(paramName, actual, required);
        }
    }

    /// <summary>Exige que un URI sea absoluto y HTTP/HTTPS.</summary>
    /// <param name="uri">URI.</param>
    /// <param name="paramName">Nombre del parámetro.</param>
    /// <exception cref="ArgumentException">Si no es un URI web absoluto.</exception>
    public static void HttpUri([NotNull] Uri? uri, string paramName)
    {
        if (uri is null || !uri.IsAbsoluteUri || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("Se esperaba una URL absoluta http:// o https://.", paramName);
        }
    }

    [DoesNotReturn]
    private static void ThrowEmpty(string paramName) =>
        throw new ArgumentException("El valor no puede estar vacío.", paramName);

    [DoesNotReturn]
    private static void ThrowRange(string paramName, object value, object min, object max) =>
        throw new ArgumentOutOfRangeException(paramName, value, $"El valor debe estar entre {min} y {max}.");

    [DoesNotReturn]
    private static void ThrowNotPositive(string paramName, int value) =>
        throw new ArgumentOutOfRangeException(paramName, value, "El valor debe ser mayor que cero.");

    [DoesNotReturn]
    private static void ThrowTooSmall(string paramName, int actual, int required) =>
        throw new ArgumentException($"Búfer insuficiente: {actual} elementos disponibles, {required} necesarios.", paramName);
}
