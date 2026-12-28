using System;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Core.Models;

/// <summary>Banda de radiodifusión terrestre soportada por la aplicación.</summary>
public enum RadioBand : byte
{
    /// <summary>Frecuencia modulada (VHF banda II, 87,5–108 MHz).</summary>
    FM = 1,

    /// <summary>Amplitud modulada en onda media (OM, 531–1602 kHz).</summary>
    AM = 2,
}

/// <summary>Máscara de bits de bandas, para filtrar sin asignaciones.</summary>
[Flags]
public enum BandMask : byte
{
    /// <summary>Ninguna banda terrestre (emisora solo por Internet).</summary>
    None = 0,

    /// <summary>Frecuencia modulada.</summary>
    FM = 1 << 0,

    /// <summary>Onda media.</summary>
    AM = 1 << 1,

    /// <summary>Todas las bandas.</summary>
    All = FM | AM,
}

/// <summary>
/// Definición inmutable de una banda: límites, paso de canalización y frecuencia por defecto
/// según el plan de frecuencias vigente en España (UIT Región 1).
/// </summary>
/// <remarks>
/// Estructura de solo lectura sin referencias: copiar o pasar por <c>in</c> no genera basura.
/// Toda la aritmética se delega en <see cref="FrequencyMath"/> (principio DRY).
/// </remarks>
public readonly struct FrequencyBand : IEquatable<FrequencyBand>
{
    /// <summary>Banda FM española: 87,5–108,0 MHz con paso de 100 kHz; arranque en 87,5 MHz.</summary>
    public static readonly FrequencyBand FM = new(
        RadioBand.FM,
        Frequency.FromKilohertz(87_500),
        Frequency.FromKilohertz(108_000),
        100_000,
        Frequency.FromKilohertz(87_500));

    /// <summary>Banda de onda media española: 531–1602 kHz con paso de 9 kHz (UIT Región 1).</summary>
    public static readonly FrequencyBand AM = new(
        RadioBand.AM,
        Frequency.FromKilohertz(531),
        Frequency.FromKilohertz(1_602),
        9_000,
        Frequency.FromKilohertz(531));

    /// <summary>Crea una definición de banda validando la coherencia de sus parámetros.</summary>
    /// <param name="band">Identificador de banda.</param>
    /// <param name="minimum">Límite inferior (inclusive).</param>
    /// <param name="maximum">Límite superior (inclusive), mayor que el inferior.</param>
    /// <param name="stepHz">Paso de canalización en Hz (mayor que cero).</param>
    /// <param name="defaultFrequency">Frecuencia inicial; debe estar dentro de los límites.</param>
    /// <exception cref="ArgumentException">Si los parámetros son incoherentes.</exception>
    public FrequencyBand(RadioBand band, Frequency minimum, Frequency maximum, long stepHz, Frequency defaultFrequency)
    {
        if (maximum <= minimum)
        {
            throw new ArgumentException("El límite superior de la banda debe ser mayor que el inferior.", nameof(maximum));
        }

        if (stepHz <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(stepHz), stepHz, "El paso de canalización debe ser positivo.");
        }

        if (defaultFrequency < minimum || defaultFrequency > maximum)
        {
            throw new ArgumentOutOfRangeException(nameof(defaultFrequency), "La frecuencia por defecto está fuera de la banda.");
        }

        Band = band;
        Minimum = minimum;
        Maximum = maximum;
        StepHz = stepHz;
        DefaultFrequency = defaultFrequency;
    }

    /// <summary>Identificador de la banda.</summary>
    public RadioBand Band { get; }

    /// <summary>Límite inferior inclusivo.</summary>
    public Frequency Minimum { get; }

    /// <summary>Límite superior inclusivo.</summary>
    public Frequency Maximum { get; }

    /// <summary>Paso de canalización en hercios.</summary>
    public long StepHz { get; }

    /// <summary>Frecuencia inicial recomendada al cambiar a esta banda.</summary>
    public Frequency DefaultFrequency { get; }

    /// <summary>Número total de canales de la rejilla (incluidos ambos extremos).</summary>
    public int ChannelCount => (int)((Maximum.Hertz - Minimum.Hertz) / StepHz) + 1;

    /// <summary>Obtiene la definición de banda para un identificador.</summary>
    /// <param name="band">Banda solicitada.</param>
    /// <returns>La definición estática correspondiente.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Si la banda no está soportada.</exception>
    public static FrequencyBand For(RadioBand band) => band switch
    {
        RadioBand.FM => FM,
        RadioBand.AM => AM,
        _ => throw new ArgumentOutOfRangeException(nameof(band), band, "Banda no soportada."),
    };

    /// <summary>Indica si la frecuencia está dentro de los límites de la banda (sin exigir rejilla).</summary>
    /// <param name="frequency">Frecuencia a comprobar.</param>
    /// <returns><c>true</c> si está en [Mínimo, Máximo].</returns>
    public bool Contains(Frequency frequency) => frequency >= Minimum && frequency <= Maximum;

    /// <summary>Indica si la frecuencia está en la banda y además cae exactamente en la rejilla de canales.</summary>
    /// <param name="frequency">Frecuencia a comprobar.</param>
    /// <returns><c>true</c> si es un canal válido.</returns>
    public bool IsOnRaster(Frequency frequency) =>
        Contains(frequency) && (frequency.Hertz - Minimum.Hertz) % StepHz == 0;

    /// <summary>Ajusta una frecuencia al canal válido más cercano de la banda (O(1)).</summary>
    /// <param name="frequency">Frecuencia arbitraria.</param>
    /// <returns>Canal válido más próximo, limitado a la banda.</returns>
    public Frequency Snap(Frequency frequency) =>
        new(FrequencyMath.SnapToRaster(frequency.Hertz, Minimum.Hertz, Maximum.Hertz, StepHz));

    /// <summary>
    /// Avanza o retrocede <paramref name="steps"/> canales con vuelta circular en los extremos
    /// (comportamiento clásico de un dial de sintonía).
    /// </summary>
    /// <param name="current">Frecuencia actual (se ajusta a la rejilla antes de avanzar).</param>
    /// <param name="steps">Canales a desplazar; negativo para retroceder.</param>
    /// <returns>Nueva frecuencia en la rejilla.</returns>
    public Frequency Step(Frequency current, int steps) =>
        new(FrequencyMath.StepWithWrap(current.Hertz, Minimum.Hertz, Maximum.Hertz, StepHz, steps));

    /// <summary>Posición normalizada [0, 1] de la frecuencia en el dial (útil para dibujar la aguja).</summary>
    /// <param name="frequency">Frecuencia a representar.</param>
    /// <returns>Valor entre 0 y 1, limitado.</returns>
    public float NormalizedPosition(Frequency frequency) =>
        (float)FrequencyMath.InverseLerpClamped(Minimum.Hertz, Maximum.Hertz, frequency.Hertz);

    /// <summary>Frecuencia correspondiente a una posición normalizada del dial, ajustada a la rejilla.</summary>
    /// <param name="position">Posición entre 0 y 1 (se limita).</param>
    /// <returns>Canal válido.</returns>
    public Frequency FromNormalizedPosition(float position)
    {
        double t = Math.Clamp(position, 0f, 1f);
        long hz = Minimum.Hertz + (long)Math.Round((Maximum.Hertz - Minimum.Hertz) * t);
        return Snap(new Frequency(hz));
    }

    /// <inheritdoc />
    public bool Equals(FrequencyBand other) =>
        Band == other.Band && Minimum == other.Minimum && Maximum == other.Maximum && StepHz == other.StepHz;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is FrequencyBand other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Band, Minimum, Maximum, StepHz);

    /// <summary>Igualdad por valor.</summary>
    public static bool operator ==(FrequencyBand left, FrequencyBand right) => left.Equals(right);

    /// <summary>Desigualdad por valor.</summary>
    public static bool operator !=(FrequencyBand left, FrequencyBand right) => !left.Equals(right);
}
