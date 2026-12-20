using System;
using System.Globalization;
using RadioEmblema.Core.Models;

namespace RadioEmblema.Core.Utilities;

/// <summary>
/// Aritmética de frecuencias reutilizable (rejilla, saltos, interpolación y formato en español).
/// Todos los métodos son puros, O(1) y sin asignaciones.
/// </summary>
public static class FrequencyMath
{
    /// <summary>Frecuencia frontera: por debajo se formatea en kHz, por encima en MHz.</summary>
    private const long KhzDisplayLimitHz = 30_000_000L;

    /// <summary>Ajusta un valor al punto más cercano de la rejilla [min, max] con paso <paramref name="step"/>.</summary>
    /// <param name="value">Valor arbitrario en Hz.</param>
    /// <param name="min">Inicio de la rejilla.</param>
    /// <param name="max">Fin de la rejilla.</param>
    /// <param name="step">Paso (&gt; 0).</param>
    /// <returns>Valor ajustado y limitado.</returns>
    public static long SnapToRaster(long value, long min, long max, long step)
    {
        if (step <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(step), step, "El paso debe ser positivo.");
        }

        long clamped = Math.Clamp(value, min, max);
        long offset = clamped - min;
        long index = (offset + (step / 2)) / step;
        long lastIndex = (max - min) / step;
        return min + (Math.Min(index, lastIndex) * step);
    }

    /// <summary>
    /// Avanza <paramref name="steps"/> pasos en la rejilla con vuelta circular (como un dial que da la vuelta).
    /// </summary>
    /// <param name="value">Valor actual.</param>
    /// <param name="min">Inicio de la rejilla.</param>
    /// <param name="max">Fin de la rejilla.</param>
    /// <param name="step">Paso.</param>
    /// <param name="steps">Pasos a avanzar (negativos para retroceder).</param>
    /// <returns>Nuevo valor de rejilla.</returns>
    public static long StepWithWrap(long value, long min, long max, long step, int steps)
    {
        long snapped = SnapToRaster(value, min, max, step);
        long channels = ((max - min) / step) + 1;
        long index = (snapped - min) / step;
        long next = ((index + steps) % channels + channels) % channels;
        return min + (next * step);
    }

    /// <summary>Posición normalizada de <paramref name="value"/> en [a, b], limitada a [0, 1].</summary>
    /// <param name="a">Inicio.</param>
    /// <param name="b">Fin (distinto de <paramref name="a"/>).</param>
    /// <param name="value">Valor.</param>
    /// <returns>Posición entre 0 y 1.</returns>
    public static double InverseLerpClamped(long a, long b, long value) =>
        a == b ? 0d : Math.Clamp((value - a) / (double)(b - a), 0d, 1d);

    /// <summary>
    /// Formatea con convenciones españolas: «105,4 MHz» (FM, un decimal) o «810 kHz» (OM), sin asignar.
    /// </summary>
    /// <param name="frequency">Frecuencia.</param>
    /// <param name="destination">Búfer de destino.</param>
    /// <param name="charsWritten">Caracteres escritos.</param>
    /// <returns><c>true</c> si cupo.</returns>
    public static bool TryFormatSpanish(Frequency frequency, Span<char> destination, out int charsWritten)
    {
        charsWritten = 0;
        bool ok;
        int written;
        ReadOnlySpan<char> unit;
        if (frequency.Hertz < KhzDisplayLimitHz)
        {
            ok = (frequency.Hertz / Frequency.HzPerKhz).TryFormat(destination, out written, default, CultureInfo.InvariantCulture);
            unit = " kHz";
        }
        else
        {
            // Dos decimales solo si hacen falta (canalizaciones de 50 kHz).
            long tensOfKhz = (frequency.Hertz + 5_000) / 10_000;
            bool needsTwoDecimals = tensOfKhz % 10 != 0;
            double mhz = needsTwoDecimals ? tensOfKhz / 100d : Math.Round(tensOfKhz / 100d, 1);
            ok = mhz.TryFormat(destination, out written, needsTwoDecimals ? "0.00" : "0.0", CultureInfo.InvariantCulture);
            if (ok)
            {
                int dot = destination[..written].IndexOf('.');
                if (dot >= 0)
                {
                    destination[dot] = ',';
                }
            }

            unit = " MHz";
        }

        if (!ok || written + unit.Length > destination.Length)
        {
            return false;
        }

        unit.CopyTo(destination[written..]);
        charsWritten = written + unit.Length;
        return true;
    }
}
