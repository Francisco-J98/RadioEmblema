using System;
using System.Buffers;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RadioEmblema.Core.Utilities;

/// <summary>
/// Lectura de respuestas HTTP con tamaño máximo: protege frente a servidores hostiles o averiados que envían cuerpos
/// gigantes (listas de reproducción, segmentos HLS, claves o el catálogo remoto) y agotarían la memoria.
/// </summary>
/// <remarks>
/// Si el servidor declara un <c>Content-Length</c> mayor que el límite, se rechaza sin leer nada; si no lo declara, se
/// corta la lectura al superarlo. En ambos casos se lanza <see cref="InvalidDataException"/>, que la fuente de Internet
/// trata como fallo de flujo (pasa al siguiente servidor). Estas lecturas ocurren al conectar o cada pocos segundos
/// (HLS), nunca en el hilo de audio; los búferes intermedios salen de <see cref="ArrayPool{T}"/>.
/// </remarks>
public static class HttpLimits
{
    /// <summary>Tamaño máximo de una lista .m3u/.pls/.m3u8 (1 MiB).</summary>
    public const int MaxPlaylistBytes = 1024 * 1024;

    /// <summary>Tamaño máximo de un segmento HLS (16 MiB ≈ varios minutos de audio a 320 kbit/s).</summary>
    public const int MaxSegmentBytes = 16 * 1024 * 1024;

    /// <summary>Tamaño máximo de una clave AES-128 de HLS.</summary>
    public const int MaxKeyBytes = 64;

    /// <summary>Tamaño máximo de la respuesta del catálogo remoto (Radio-Browser, 64 MiB).</summary>
    public const long MaxCatalogBytes = 64L * 1024 * 1024;

    /// <summary>Lee el cuerpo como texto (UTF-8 salvo que la cabecera indique otra codificación) con límite.</summary>
    /// <param name="content">Contenido de la respuesta.</param>
    /// <param name="maxBytes">Máximo de bytes.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Texto.</returns>
    /// <exception cref="InvalidDataException">Si el cuerpo supera el límite.</exception>
    public static async Task<string> ReadStringAsync(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        byte[] bytes = await ReadBytesAsync(content, maxBytes, cancellationToken).ConfigureAwait(false);
        Encoding encoding = Encoding.UTF8;
        string? charset = content.Headers.ContentType?.CharSet?.Trim('"', ' ');
        if (!string.IsNullOrEmpty(charset))
        {
            try
            {
                encoding = Encoding.GetEncoding(charset);
            }
            catch (ArgumentException)
            {
                // Codificación desconocida: se mantiene UTF-8.
            }
        }

        return encoding.GetString(bytes);
    }

    /// <summary>Descarga un recurso completo con límite de tamaño.</summary>
    /// <param name="client">Cliente HTTP.</param>
    /// <param name="uri">Dirección.</param>
    /// <param name="maxBytes">Máximo de bytes.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Bytes descargados.</returns>
    /// <exception cref="HttpRequestException">Si el servidor responde con error.</exception>
    /// <exception cref="InvalidDataException">Si el cuerpo supera el límite.</exception>
    public static async Task<byte[]> GetBytesAsync(HttpClient client, Uri uri, int maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        using HttpResponseMessage response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await ReadBytesAsync(response.Content, maxBytes, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Lee el cuerpo completo con límite de tamaño.</summary>
    /// <param name="content">Contenido.</param>
    /// <param name="maxBytes">Máximo de bytes (mayor que cero).</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Bytes leídos.</returns>
    /// <exception cref="InvalidDataException">Si el cuerpo supera el límite.</exception>
    public static async Task<byte[]> ReadBytesAsync(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        if (content.Headers.ContentLength is long declared && declared > maxBytes)
        {
            throw new InvalidDataException($"Respuesta demasiado grande ({declared} bytes; máximo {maxBytes}).");
        }

        await using Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream(content.Headers.ContentLength is long known ? (int)known : 16 * 1024);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (output.Length + read > maxBytes)
                {
                    throw new InvalidDataException($"Respuesta demasiado grande (más de {maxBytes} bytes).");
                }

                output.Write(buffer, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return output.ToArray();
    }
}

/// <summary>
/// Flujo de solo lectura que lanza <see cref="InvalidDataException"/> cuando se han leído más de N bytes.
/// Útil para deserializar JSON en streaming sin aceptar cuerpos ilimitados.
/// </summary>
public sealed class LengthLimitedStream : Stream
{
    private readonly Stream _inner;
    private readonly long _limit;
    private long _read;

    /// <summary>Envuelve un flujo.</summary>
    /// <param name="inner">Flujo original (se libera con este).</param>
    /// <param name="limit">Máximo de bytes que se permiten leer.</param>
    public LengthLimitedStream(Stream inner, long limit)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        _limit = limit;
    }

    /// <inheritdoc />
    public override bool CanRead => true;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Position
    {
        get => _read;
        set => throw new NotSupportedException();
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => Count(_inner.Read(buffer, offset, count));

    /// <inheritdoc />
    public override int Read(Span<byte> buffer) => Count(_inner.Read(buffer));

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        Count(await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <inheritdoc />
    public override void Flush()
    {
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inner.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        await _inner.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }

    private int Count(int read)
    {
        _read += read;
        if (_read > _limit)
        {
            throw new InvalidDataException($"Respuesta demasiado grande (más de {_limit} bytes).");
        }

        return read;
    }
}
