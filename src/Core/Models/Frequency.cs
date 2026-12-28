using System;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Core.Models;

/// <summary>
/// Frecuencia de radio expresada en hercios enteros. Tipo de valor inmutable de 8 bytes,
/// apto para rutas críticas (DSP, sintonía) porque nunca genera asignaciones en el montón.
/// </summary>
/// <remarks>
/// Se almacena como <see cref="long"/> en Hz para evitar errores de redondeo de coma flotante
/// al comparar frecuencias del cuadrante (p. ej. 105,4 MHz frente a 105,39999 MHz).
/// Todas las operaciones son O(1).
/// </remarks>
public readonly struct Frequency : IEquatable<Frequency>, IComparable<Frequency>
{
    /// <summary>Hercios por kilohercio.</summary>
    public const long HzPerKhz = 1_000L;

    /// <summary>Hercios por megahercio.</summary>
    public const long HzPerMhz = 1_000_000L;

    /// <summary>Frecuencia nula (0 Hz), usada como valor «sin sintonizar».</summary>
    public static readonly Frequency Zero = default;

    /// <summary>Crea una frecuencia a partir de hercios.</summary>
    /// <param name="hertz">Valor en hercios. Debe ser mayor o igual que cero.</param>
    /// <exception cref="ArgumentOutOfRangeException">Si <paramref name="hertz"/> es negativo.</exception>
    public Frequency(long hertz)
    {
        if (hertz < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(hertz), hertz, "La frecuencia no puede ser negativa.");
        }

        Hertz = hertz;
    }

    /// <summary>Valor exacto en hercios.</summary>
    public long Hertz { get; }

    /// <summary>Valor en kilohercios (puede tener decimales).</summary>
    public double Kilohertz => Hertz / (double)HzPerKhz;

    /// <summary>Valor en megahercios (puede tener decimales).</summary>
    public double Megahertz => Hertz / (double)HzPerMhz;

    /// <summary>Indica si la frecuencia es 0 Hz (sin sintonizar).</summary>
    public bool IsZero => Hertz == 0;

    /// <summary>Crea una frecuencia a partir de kilohercios enteros (típico de la banda AM/OM).</summary>
    /// <param name="kilohertz">Kilohercios, no negativos.</param>
    /// <returns>La frecuencia equivalente.</returns>
    public static Frequency FromKilohertz(long kilohertz) => new(checked(kilohertz * HzPerKhz));

    /// <summary>
    /// Crea una frecuencia a partir de megahercios con decimales (típico de FM), redondeando al hercio.
    /// </summary>
    /// <param name="megahertz">Megahercios, finitos y no negativos.</param>
    /// <returns>La frecuencia equivalente redondeada al hercio más próximo.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Si el valor no es finito o es negativo.</exception>
    public static Frequency FromMegahertz(double megahertz)
    {
        if (!double.IsFinite(megahertz) || megahertz < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(megahertz), megahertz, "Frecuencia en MHz no válida.");
        }

        return new Frequency((long)Math.Round(megahertz * HzPerMhz, MidpointRounding.AwayFromZero));
    }

    /// <summary>Desplaza la frecuencia un número (positivo o negativo) de hercios, saturando en 0.</summary>
    /// <param name="deltaHz">Desplazamiento en hercios.</param>
    /// <returns>Nueva frecuencia, nunca negativa.</returns>
    public Frequency Offset(long deltaHz)
    {
        long value = Hertz + deltaHz;
        return new Frequency(value < 0 ? 0 : value);
    }

    /// <summary>
    /// Escribe la frecuencia en formato español legible («105,4 MHz» o «810 kHz») sin asignar memoria.
    /// </summary>
    /// <param name="destination">Búfer de destino (se recomiendan al menos 16 caracteres).</param>
    /// <param name="charsWritten">Caracteres escritos.</param>
    /// <returns><c>true</c> si cupo en el búfer.</returns>
    public bool TryFormat(Span<char> destination, out int charsWritten) =>
        FrequencyMath.TryFormatSpanish(this, destination, out charsWritten);

    /// <inheritdoc />
    /// <remarks>Asigna una cadena; no usar en rutas críticas (usar <see cref="TryFormat"/>).</remarks>
    public override string ToString()
    {
        Span<char> buffer = stackalloc char[32];
        return TryFormat(buffer, out int written) ? new string(buffer[..written]) : $"{Hertz} Hz";
    }

    /// <inheritdoc />
    public bool Equals(Frequency other) => Hertz == other.Hertz;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Frequency other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => Hertz.GetHashCode();

    /// <inheritdoc />
    public int CompareTo(Frequency other) => Hertz.CompareTo(other.Hertz);

    /// <summary>Igualdad por valor.</summary>
    public static bool operator ==(Frequency left, Frequency right) => left.Hertz == right.Hertz;

    /// <summary>Desigualdad por valor.</summary>
    public static bool operator !=(Frequency left, Frequency right) => left.Hertz != right.Hertz;

    /// <summary>Comparación estricta menor que.</summary>
    public static bool operator <(Frequency left, Frequency right) => left.Hertz < right.Hertz;

    /// <summary>Comparación estricta mayor que.</summary>
    public static bool operator >(Frequency left, Frequency right) => left.Hertz > right.Hertz;

    /// <summary>Comparación menor o igual.</summary>
    public static bool operator <=(Frequency left, Frequency right) => left.Hertz <= right.Hertz;

    /// <summary>Comparación mayor o igual.</summary>
    public static bool operator >=(Frequency left, Frequency right) => left.Hertz >= right.Hertz;
}
