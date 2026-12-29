using System;
using System.Text;

namespace RadioEmblema.Audio.Streaming;

/// <summary>
/// Filtro del protocolo ICY (SHOUTcast/Icecast): separa los bloques de metadatos intercalados cada
/// <c>icy-metaint</c> bytes y extrae el título («StreamTitle='…';»).
/// </summary>
/// <remarks>
/// Zero-GC salvo cuando el título cambia (se crea una cadena nueva, unas pocas veces por hora).
/// El texto se interpreta como UTF-8 y, si no es válido, como Latin-1 (habitual en emisoras antiguas).
/// </remarks>
public sealed class IcyMetadataFilter
{
    private readonly int _metaInterval;
    private readonly byte[] _meta = new byte[16 * 255];
    private int _audioRemaining;
    private int _metaLength = -1;
    private int _metaFilled;
    private int _lastHash;

    /// <summary>Crea el filtro.</summary>
    /// <param name="metaInterval">Valor de la cabecera <c>icy-metaint</c>; 0 si el servidor no envía metadatos.</param>
    public IcyMetadataFilter(int metaInterval)
    {
        _metaInterval = Math.Max(0, metaInterval);
        _audioRemaining = _metaInterval;
    }

    /// <summary>Último título recibido (o <c>null</c>).</summary>
    public string? Title { get; private set; }

    /// <summary>Se activa cuando cambia el título; el consumidor lo pone a <c>false</c> tras notificarlo.</summary>
    public bool TitleChanged { get; set; }

    /// <summary>
    /// Filtra un bloque: compacta in situ el audio al principio de <paramref name="data"/> y devuelve su longitud.
    /// </summary>
    /// <param name="data">Bytes recibidos (se modifican).</param>
    /// <returns>Bytes de audio útiles al inicio del búfer.</returns>
    public int Filter(Span<byte> data)
    {
        if (_metaInterval == 0)
        {
            return data.Length;
        }

        int read = 0;
        int write = 0;
        while (read < data.Length)
        {
            if (_metaLength < 0 && _audioRemaining > 0)
            {
                int n = Math.Min(_audioRemaining, data.Length - read);
                if (write != read)
                {
                    data.Slice(read, n).CopyTo(data[write..]);
                }

                read += n;
                write += n;
                _audioRemaining -= n;
                continue;
            }

            if (_metaLength < 0)
            {
                _metaLength = data[read++] * 16;
                _metaFilled = 0;
                if (_metaLength == 0)
                {
                    _metaLength = -1;
                    _audioRemaining = _metaInterval;
                }

                continue;
            }

            int m = Math.Min(_metaLength - _metaFilled, data.Length - read);
            data.Slice(read, m).CopyTo(_meta.AsSpan(_metaFilled));
            _metaFilled += m;
            read += m;
            if (_metaFilled == _metaLength)
            {
                ParseMetadata(_meta.AsSpan(0, _metaLength));
                _metaLength = -1;
                _audioRemaining = _metaInterval;
            }
        }

        return write;
    }

    private void ParseMetadata(ReadOnlySpan<byte> meta)
    {
        ReadOnlySpan<byte> key = "StreamTitle='"u8;
        int start = meta.IndexOf(key);
        if (start < 0)
        {
            return;
        }

        ReadOnlySpan<byte> rest = meta[(start + key.Length)..];
        int end = rest.IndexOf("';"u8);
        if (end < 0)
        {
            end = rest.IndexOf((byte)0);
            end = end < 0 ? rest.Length : end;
        }

        ReadOnlySpan<byte> value = rest[..end].Trim((byte)' ');
        int hash = HashCodeOf(value);
        if (hash == _lastHash && Title is not null)
        {
            return;
        }

        _lastHash = hash;
        string? text = value.IsEmpty ? null : Decode(value);
        if (!string.Equals(text, Title, StringComparison.Ordinal))
        {
            Title = text;
            TitleChanged = true;
        }
    }

    private static string Decode(ReadOnlySpan<byte> value)
    {
        try
        {
            return new UTF8Encoding(false, true).GetString(value);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(value);
        }
    }

    private static int HashCodeOf(ReadOnlySpan<byte> value)
    {
        var hc = new HashCode();
        hc.AddBytes(value);
        return hc.ToHashCode();
    }
}
