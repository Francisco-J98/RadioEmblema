using System;
using System.Globalization;

namespace RadioEmblema.Core.Utilities;

/// <summary>
/// Formato numérico y de fechas en español de España sin depender de los datos de cultura del sistema.
/// </summary>
/// <remarks>
/// El proyecto se compila con <c>InvariantGlobalization</c> (sin ICU: menos tamaño y el mismo comportamiento en
/// Android, Windows y Linux). En ese modo <c>CultureInfo.GetCultureInfo("es-ES")</c> lanza
/// <see cref="CultureNotFoundException"/>, así que la coma decimal y los nombres de los meses se definen aquí.
/// Los objetos se crean una vez; formatear con ellos no añade asignaciones más allá de la cadena resultante.
/// </remarks>
public static class SpanishFormat
{
    private static readonly string[] Months =
    [
        "enero", "febrero", "marzo", "abril", "mayo", "junio",
        "julio", "agosto", "septiembre", "octubre", "noviembre", "diciembre",
    ];

    /// <summary>Formato numérico español: coma decimal y punto de miles.</summary>
    public static readonly NumberFormatInfo Numbers = CreateNumbers();

    /// <summary>Fecha y hora larga, p. ej. «20 de diciembre de 2026, 01:32».</summary>
    /// <param name="value">Instante (se muestra tal cual; conviértalo antes a hora local si procede).</param>
    /// <returns>Texto en español.</returns>
    public static string LongDateTime(DateTimeOffset value) =>
        string.Create(CultureInfo.InvariantCulture, $"{value.Day} de {Months[value.Month - 1]} de {value.Year}, {value.Hour:00}:{value.Minute:00}");

    private static NumberFormatInfo CreateNumbers()
    {
        var info = (NumberFormatInfo)CultureInfo.InvariantCulture.NumberFormat.Clone();
        info.NumberDecimalSeparator = ",";
        info.NumberGroupSeparator = ".";
        info.PercentDecimalSeparator = ",";
        info.PercentGroupSeparator = ".";
        return NumberFormatInfo.ReadOnly(info);
    }
}
