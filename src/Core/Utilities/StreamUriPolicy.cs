using System;

namespace RadioEmblema.Core.Utilities;

/// <summary>
/// Regla única para las direcciones que una emisora entrega dentro de sus listas (.m3u, .pls y HLS): variantes,
/// cabeceras, segmentos y claves.
/// </summary>
/// <remarks>
/// .NET ya impide que una redirección pase de HTTPS a HTTP, pero no interviene en las direcciones escritas en una lista.
/// Sin esta regla, una emisora segura podía acabar en texto plano. O(1) y sin asignaciones.
/// </remarks>
public static class StreamUriPolicy
{
    /// <summary>Indica si se puede seguir una dirección.</summary>
    /// <param name="origin">Dirección absoluta de la lista que la contiene.</param>
    /// <param name="target">Dirección absoluta encontrada en la lista.</param>
    /// <returns><c>true</c> si es HTTPS, o HTTP dentro de una lista que ya era HTTP.</returns>
    /// <exception cref="ArgumentNullException">Si falta alguna.</exception>
    public static bool IsAllowed(Uri origin, Uri target)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(target);
        return target.Scheme == Uri.UriSchemeHttps
            || (target.Scheme == Uri.UriSchemeHttp && origin.Scheme != Uri.UriSchemeHttps);
    }

    /// <summary>Comprueba una dirección y lanza si no se puede seguir.</summary>
    /// <param name="origin">Dirección absoluta de la lista que la contiene.</param>
    /// <param name="target">Dirección absoluta encontrada en la lista.</param>
    /// <exception cref="StreamConnectionException">Si pasa de HTTPS a HTTP o usa otro esquema.</exception>
    public static void ThrowIfNotAllowed(Uri origin, Uri target)
    {
        if (!IsAllowed(origin, target))
        {
            throw new StreamConnectionException(target, "La emisora segura remite a una dirección sin cifrar y se ha descartado.");
        }
    }
}
