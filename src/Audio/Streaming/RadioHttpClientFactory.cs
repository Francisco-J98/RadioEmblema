using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace RadioEmblema.Audio.Streaming;

/// <summary>
/// Crea el <see cref="HttpClient"/> compartido de la aplicación (uno por proceso, como recomienda .NET,
/// para reutilizar conexiones y no agotar sockets).
/// </summary>
public static class RadioHttpClientFactory
{
    /// <summary>Identificador de cliente enviado a los servidores (Radio-Browser lo pide explícitamente).</summary>
    public const string UserAgent = "RadioEmblema/1.0";

    /// <summary>Crea el cliente con tiempos de espera, redirecciones y renovación periódica de conexiones (cambios de DNS).</summary>
    /// <returns>Cliente listo para usar durante toda la vida de la aplicación.</returns>
    public static HttpClient Create()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 6,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(60),
            // Cabeceras acotadas (64 KiB) frente a servidores hostiles; las redirecciones HTTPS→HTTP están
            // prohibidas por .NET, de modo que una emisora segura nunca se degrada a texto plano.
            MaxResponseHeadersLength = 64,
        };

        var client = new HttpClient(handler, disposeHandler: true)
        {
            // Los flujos de radio no terminan: el tiempo total se controla por lectura, no por petición.
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("RadioEmblema", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        return client;
    }
}
