using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace RadioEmblema.Core.Utilities;

/// <summary>
/// Abre las conexiones HTTP de la app solo hacia direcciones públicas de Internet.
/// </summary>
/// <remarks>
/// <para>Una emisora puede remitir a cualquier dirección con una redirección, una lista o su propio DNS. Sin este filtro
/// podía hacer que el móvil pidiera páginas del router o de otros aparatos de casa. El nombre se resuelve aquí y se
/// conecta con la misma dirección que se ha comprobado, así que un DNS que cambie de respuesta no lo esquiva.</para>
/// <para>Con un proxy configurado en el sistema se conecta con el proxy, que puede ser local, y es él quien resuelve el
/// destino.</para>
/// <para>Se ejecuta una vez por conexión nueva, en el hilo de red.</para>
/// </remarks>
public static class PublicNetworkConnector
{
    /// <summary>Devolución de llamada para <see cref="SocketsHttpHandler.ConnectCallback"/>.</summary>
    /// <param name="context">Destino de la conexión.</param>
    /// <param name="cancellationToken">Cancelación (incluye el tiempo máximo de conexión).</param>
    /// <returns>Flujo conectado; lo libera el cliente HTTP.</returns>
    /// <exception cref="HttpRequestException">Si el servidor solo tiene direcciones de red local.</exception>
    /// <exception cref="SocketException">Si no se puede resolver o conectar.</exception>
    public static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        DnsEndPoint endPoint = context.DnsEndPoint;
        IPAddress[] addresses = await Dns.GetHostAddressesAsync(endPoint.Host, cancellationToken).ConfigureAwait(false);
        if (!IsProxyConnection(context))
        {
            addresses = Array.FindAll(addresses, IsPublic);
            if (addresses.Length == 0)
            {
                throw new HttpRequestException("La dirección pertenece a una red local y se ha descartado.");
            }
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, endPoint.Port, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Indica si una dirección IP es de Internet y no de una red local, del propio equipo o reservada.</summary>
    /// <param name="address">Dirección IPv4 o IPv6.</param>
    /// <returns><c>true</c> si es pública. O(1), sin asignaciones en IPv4.</returns>
    /// <exception cref="ArgumentNullException">Si es nula.</exception>
    public static bool IsPublic(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        Span<byte> b = stackalloc byte[16];
        if (!address.TryWriteBytes(b, out int length))
        {
            return false;
        }

        if (length == 4)
        {
            return IsPublicV4(b[..4]);
        }

        // NAT64 (64:ff9b::/96), habitual en redes móviles: lleva la IPv4 real en los últimos 4 bytes.
        ReadOnlySpan<byte> nat64 = [0x00, 0x64, 0xFF, 0x9B, 0, 0, 0, 0, 0, 0, 0, 0];
        if (b[..12].SequenceEqual(nat64))
        {
            return IsPublicV4(b[12..]);
        }

        // 6to4 (2002::/16): lleva la IPv4 en los bytes 2 a 5.
        if (b[0] == 0x20 && b[1] == 0x02)
        {
            return IsPublicV4(b[2..6]);
        }

        // Teredo (2001::/32), que envuelve una IPv4 cualquiera, y documentación (2001:db8::/32).
        if (b[0] == 0x20 && b[1] == 0x01 && ((b[2] == 0 && b[3] == 0) || (b[2] == 0x0D && b[3] == 0xB8)))
        {
            return false;
        }

        // De IPv6 solo es Internet 2000::/3; quedan fuera ::1, ::, fc00::/7 (ULA), fe80::/10 y ff00::/8.
        return (b[0] & 0xE0) == 0x20;
    }

    private static bool IsPublicV4(ReadOnlySpan<byte> b) => b[0] switch
    {
        0 or 10 or 127 or >= 224 => false,
        100 => (b[1] & 0xC0) != 64, // 100.64.0.0/10: red interna del operador.
        169 => b[1] != 254,
        172 => (b[1] & 0xF0) != 16,
        192 => b[1] != 168 && (b[1] != 0 || b[2] is not (0 or 2)), // 192.0.0.0/24 (uso especial) y 192.0.2.0/24 (documentación).
        198 => b[1] != 51 || b[2] != 100, // Documentación. 198.18.0.0/15 se admite: la usan algunas VPN como dirección ficticia.
        203 => b[1] != 0 || b[2] != 113, // Documentación.
        _ => true,
    };

    private static bool IsProxyConnection(SocketsHttpConnectionContext context) =>
        context.InitialRequestMessage.Method == HttpMethod.Connect
        || !string.Equals(context.InitialRequestMessage.RequestUri?.IdnHost.Trim('[', ']'), context.DnsEndPoint.Host.Trim('[', ']'), StringComparison.OrdinalIgnoreCase);
}
