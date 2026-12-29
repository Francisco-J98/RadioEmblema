using System;

namespace RadioEmblema.Core.Utilities;

/// <summary>
/// Normalización de texto para búsquedas insensibles a mayúsculas y diacríticos en las lenguas de España
/// (castellano, catalán/valenciano, gallego, euskera, aranés). Ej.: «Ràdio Galega» → «radio galega».
/// </summary>
/// <remarks>
/// Funciona con una tabla propia (sin <c>string.Normalize</c>) para no depender de ICU, que no está
/// disponible con <c>InvariantGlobalization</c> en Android, y para no asignar memoria.
/// </remarks>
public static class TextNormalizer
{
    /// <summary>Longitud máxima de consulta procesada; el resto se ignora (protección ante entradas abusivas).</summary>
    public const int MaxQueryLength = 128;

    /// <summary>
    /// Normaliza <paramref name="source"/> en <paramref name="destination"/>: minúsculas, sin tildes,
    /// «ñ»→«n», «ç»→«c», «l·l»→«ll», signos→espacio, espacios colapsados y recortados.
    /// </summary>
    /// <param name="source">Texto original.</param>
    /// <param name="destination">Destino (longitud ≥ origen es suficiente).</param>
    /// <returns>Caracteres escritos.</returns>
    public static int Normalize(ReadOnlySpan<char> source, Span<char> destination)
    {
        int written = 0;
        bool pendingSpace = false;
        foreach (char raw in source)
        {
            if (written >= destination.Length)
            {
                break;
            }

            char c = Fold(raw);
            if (c == '\0')
            {
                continue; // Carácter eliminado (p. ej. punto volado del catalán).
            }

            if (c == ' ')
            {
                pendingSpace = written > 0;
                continue;
            }

            if (pendingSpace)
            {
                if (written + 1 >= destination.Length)
                {
                    break;
                }

                destination[written++] = ' ';
                pendingSpace = false;
            }

            destination[written++] = c;
        }

        return written;
    }

    /// <summary>Normaliza y devuelve una nueva cadena (asigna; usar solo al indexar).</summary>
    /// <param name="source">Texto original.</param>
    /// <returns>Texto normalizado.</returns>
    public static string NormalizeToString(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Length <= 256)
        {
            Span<char> buffer = stackalloc char[source.Length];
            int n = Normalize(source, buffer);
            return new string(buffer[..n]);
        }

        char[] array = new char[source.Length];
        int written = Normalize(source, array);
        return new string(array, 0, written);
    }

    /// <summary>
    /// Puntúa la coincidencia de una consulta ya normalizada en un texto normalizado:
    /// 3 = coincidencia exacta, 2 = prefijo del texto, 1 = prefijo de una palabra, 0 = subcadena interna, −1 = no coincide.
    /// </summary>
    /// <param name="normalizedText">Texto normalizado (p. ej. <c>Station.SearchKey</c>).</param>
    /// <param name="normalizedQuery">Consulta normalizada y no vacía.</param>
    /// <returns>Puntuación.</returns>
    public static int MatchScore(ReadOnlySpan<char> normalizedText, ReadOnlySpan<char> normalizedQuery)
    {
        if (normalizedQuery.IsEmpty)
        {
            return 0;
        }

        int index = normalizedText.IndexOf(normalizedQuery, StringComparison.Ordinal);
        if (index < 0)
        {
            return -1;
        }

        if (index == 0)
        {
            return normalizedText.Length == normalizedQuery.Length ? 3 : 2;
        }

        // ¿Hay alguna aparición al inicio de palabra?
        while (index >= 0)
        {
            if (normalizedText[index - 1] == ' ')
            {
                return 1;
            }

            int next = normalizedText[(index + 1)..].IndexOf(normalizedQuery, StringComparison.Ordinal);
            index = next < 0 ? -1 : index + 1 + next;
        }

        return 0;
    }

    /// <summary>Pliega un carácter a su forma base en minúsculas; devuelve ' ' para separadores y '\0' para descartar.</summary>
    /// <param name="c">Carácter.</param>
    /// <returns>Carácter plegado.</returns>
    public static char Fold(char c)
    {
        if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
        {
            return c;
        }

        if (c is >= 'A' and <= 'Z')
        {
            return (char)(c + 32);
        }

        return c switch
        {
            'á' or 'à' or 'ä' or 'â' or 'ã' or 'Á' or 'À' or 'Ä' or 'Â' or 'Ã' or 'ª' => 'a',
            'é' or 'è' or 'ë' or 'ê' or 'É' or 'È' or 'Ë' or 'Ê' => 'e',
            'í' or 'ì' or 'ï' or 'î' or 'Í' or 'Ì' or 'Ï' or 'Î' => 'i',
            'ó' or 'ò' or 'ö' or 'ô' or 'õ' or 'Ó' or 'Ò' or 'Ö' or 'Ô' or 'Õ' or 'º' => 'o',
            'ú' or 'ù' or 'ü' or 'û' or 'Ú' or 'Ù' or 'Ü' or 'Û' => 'u',
            'ñ' or 'Ñ' => 'n',
            'ç' or 'Ç' => 'c',
            '·' or '\'' or '’' => '\0',
            _ => ' ',
        };
    }
}
