using System;
using System.Collections.Generic;
using System.Globalization;

namespace RadioEmblema.Audio.Streaming;

/// <summary>Variante de una lista maestra HLS.</summary>
/// <param name="Uri">URI absoluta de la lista de medios.</param>
/// <param name="Bandwidth">Ancho de banda declarado (bit/s).</param>
/// <param name="Codecs">Atributo CODECS, si existe.</param>
/// <param name="AudioGroup">Grupo de audio asociado (atributo AUDIO), si existe.</param>
public sealed record HlsVariant(Uri Uri, long Bandwidth, string? Codecs, string? AudioGroup);

/// <summary>Segmento de una lista de medios HLS.</summary>
/// <param name="Uri">URI absoluta del segmento.</param>
/// <param name="Sequence">Número de secuencia (EXT-X-MEDIA-SEQUENCE + posición).</param>
/// <param name="Duration">Duración declarada en segundos, limitada a <see cref="HlsPlaylist.MaxSegmentSeconds"/>.</param>
/// <param name="KeyUri">URI de la clave AES-128, si el segmento está cifrado.</param>
/// <param name="KeyIv">IV explícito de 16 bytes, o <c>null</c> para derivarlo de la secuencia.</param>
public sealed record HlsSegment(Uri Uri, long Sequence, double Duration, Uri? KeyUri, byte[]? KeyIv);

/// <summary>
/// Lista HLS analizada (RFC 8216): maestra (variantes) o de medios (segmentos).
/// </summary>
/// <remarks>
/// El análisis asigna cadenas y listas; se ejecuta en el hilo de red cada pocos segundos, fuera de las
/// rutas críticas de audio. Se señala explícitamente lo no soportado (cifrado SAMPLE-AES); los segmentos fMP4
/// (EXT-X-MAP) se leen con <see cref="FragmentedMp4Reader"/>.
/// </remarks>
public sealed class HlsPlaylist
{
    /// <summary>
    /// Duración máxima que se acepta para un segmento, en segundos. El valor lo declara el servidor y alarga el plazo de
    /// descarga: sin límite, una duración falsa impediría detectar que la emisora ha dejado de enviar datos.
    /// </summary>
    public const double MaxSegmentSeconds = 30;

    private HlsPlaylist()
    {
    }

    /// <summary>Indica si es una lista maestra.</summary>
    public bool IsMaster => Variants.Count > 0;

    /// <summary>Variantes (solo en listas maestras).</summary>
    public List<HlsVariant> Variants { get; } = new();

    /// <summary>Renditions de audio por grupo (EXT-X-MEDIA TYPE=AUDIO con URI).</summary>
    public Dictionary<string, Uri> AudioRenditions { get; } = new(StringComparer.Ordinal);

    /// <summary>Segmentos (solo en listas de medios).</summary>
    public List<HlsSegment> Segments { get; } = new();

    /// <summary>Duración objetivo de segmento en segundos.</summary>
    public double TargetDuration { get; private set; } = 6;

    /// <summary>Indica si la lista está cerrada (EXT-X-ENDLIST): no es directo.</summary>
    public bool IsEnded { get; private set; }

    /// <summary>Indica si usa segmentos MP4 fragmentados (lista con <c>EXT-X-MAP</c>).</summary>
    public bool UsesFragmentedMp4 { get; private set; }

    /// <summary>
    /// Segmento de inicialización de los segmentos fMP4 (atributo URI de <c>EXT-X-MAP</c>), o <c>null</c> si la
    /// lista usa MPEG-TS o audio empaquetado.
    /// </summary>
    public Uri? InitializationUri { get; private set; }

    /// <summary>Indica si usa cifrado distinto de AES-128 (no soportado).</summary>
    public bool UsesUnsupportedEncryption { get; private set; }

    /// <summary>Analiza el texto de una lista.</summary>
    /// <param name="text">Contenido.</param>
    /// <param name="baseUri">URI de la lista, para resolver rutas relativas.</param>
    /// <returns>La lista analizada.</returns>
    /// <exception cref="FormatException">Si no empieza por #EXTM3U.</exception>
    public static HlsPlaylist Parse(string text, Uri baseUri)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(baseUri);
        var playlist = new HlsPlaylist();
        string[] lines = text.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n');
        if (lines.Length == 0 || !lines[0].TrimStart('\uFEFF').StartsWith("#EXTM3U", StringComparison.Ordinal))
        {
            throw new FormatException("La lista HLS no empieza por #EXTM3U.");
        }

        long sequence = 0;
        double pendingDuration = -1;
        long pendingBandwidth = -1;
        string? pendingCodecs = null;
        string? pendingAudio = null;
        Uri? keyUri = null;
        byte[]? keyIv = null;
        int segmentIndex = 0;

        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith("#EXT-X-MEDIA-SEQUENCE:", StringComparison.Ordinal))
            {
                // RFC 8216 §4.3.3.2: va antes del primer segmento. Repetida después, haría retroceder la secuencia.
                if (segmentIndex == 0)
                {
                    long.TryParse(line.AsSpan(22), NumberStyles.Integer, CultureInfo.InvariantCulture, out sequence);
                    sequence = Math.Clamp(sequence, 0, long.MaxValue / 2);
                }
            }
            else if (line.StartsWith("#EXT-X-TARGETDURATION:", StringComparison.Ordinal))
            {
                if (double.TryParse(line.AsSpan(22), NumberStyles.Float, CultureInfo.InvariantCulture, out double td) && td > 0 && double.IsFinite(td))
                {
                    playlist.TargetDuration = td;
                }
            }
            else if (line.StartsWith("#EXTINF:", StringComparison.Ordinal))
            {
                ReadOnlySpan<char> value = line.AsSpan(8);
                int comma = value.IndexOf(',');
                double.TryParse(comma >= 0 ? value[..comma] : value, NumberStyles.Float, CultureInfo.InvariantCulture, out pendingDuration);
            }
            else if (line.StartsWith("#EXT-X-STREAM-INF:", StringComparison.Ordinal))
            {
                string attrs = line[18..];
                long.TryParse(GetAttribute(attrs, "BANDWIDTH"), NumberStyles.Integer, CultureInfo.InvariantCulture, out pendingBandwidth);
                pendingCodecs = GetAttribute(attrs, "CODECS");
                pendingAudio = GetAttribute(attrs, "AUDIO");
                if (pendingBandwidth < 0)
                {
                    pendingBandwidth = 0;
                }
            }
            else if (line.StartsWith("#EXT-X-MEDIA:", StringComparison.Ordinal))
            {
                string attrs = line[13..];
                if (GetAttribute(attrs, "TYPE") == "AUDIO" && GetAttribute(attrs, "GROUP-ID") is { } group
                    && GetAttribute(attrs, "URI") is { } uri && Uri.TryCreate(baseUri, uri, out Uri? resolved))
                {
                    playlist.AudioRenditions.TryAdd(group, resolved);
                }
            }
            else if (line.StartsWith("#EXT-X-KEY:", StringComparison.Ordinal))
            {
                string attrs = line[11..];
                string method = GetAttribute(attrs, "METHOD") ?? "NONE";
                if (method == "NONE")
                {
                    keyUri = null;
                    keyIv = null;
                }
                else if (method == "AES-128" && GetAttribute(attrs, "URI") is { } k && Uri.TryCreate(baseUri, k, out Uri? kUri))
                {
                    keyUri = kUri;
                    keyIv = ParseIv(GetAttribute(attrs, "IV"));
                }
                else
                {
                    playlist.UsesUnsupportedEncryption = true;
                }
            }
            else if (line.StartsWith("#EXT-X-MAP:", StringComparison.Ordinal))
            {
                playlist.UsesFragmentedMp4 = true;
                if (GetAttribute(line["#EXT-X-MAP:".Length..], "URI") is { Length: > 0 } mapUri
                    && Uri.TryCreate(baseUri, mapUri, out Uri? map))
                {
                    playlist.InitializationUri = map;
                }
            }
            else if (line.StartsWith("#EXT-X-ENDLIST", StringComparison.Ordinal))
            {
                playlist.IsEnded = true;
            }
            else if (line[0] != '#')
            {
                if (!Uri.TryCreate(baseUri, line, out Uri? uri))
                {
                    continue;
                }

                if (pendingBandwidth >= 0)
                {
                    playlist.Variants.Add(new HlsVariant(uri, pendingBandwidth, pendingCodecs, pendingAudio));
                    pendingBandwidth = -1;
                    pendingCodecs = null;
                    pendingAudio = null;
                }
                else
                {
                    playlist.Segments.Add(new HlsSegment(uri, sequence + segmentIndex, ClampDuration(pendingDuration), keyUri, keyIv));
                    segmentIndex++;
                    pendingDuration = -1;
                }
            }
        }

        return playlist;
    }

    /// <summary>
    /// Elige la variante más adecuada: la de mayor ancho de banda que no supere <paramref name="maxBandwidth"/>
    /// (o la menor si todas lo superan). Si la variante remite a un grupo de audio con URI propia, devuelve esa.
    /// </summary>
    /// <param name="maxBandwidth">Límite (p. ej. 192 000 bit/s en datos móviles).</param>
    /// <returns>URI de la lista de medios elegida.</returns>
    /// <exception cref="InvalidOperationException">Si no es una lista maestra.</exception>
    public Uri SelectVariant(long maxBandwidth)
    {
        if (!IsMaster)
        {
            throw new InvalidOperationException("La lista no es maestra.");
        }

        HlsVariant? best = null;
        HlsVariant? smallest = null;
        foreach (HlsVariant v in Variants)
        {
            if (smallest is null || v.Bandwidth < smallest.Bandwidth)
            {
                smallest = v;
            }

            if (v.Bandwidth <= maxBandwidth && (best is null || v.Bandwidth > best.Bandwidth))
            {
                best = v;
            }
        }

        HlsVariant chosen = best ?? smallest!;
        return chosen.AudioGroup is { } group && AudioRenditions.TryGetValue(group, out Uri? audio) ? audio : chosen.Uri;
    }

    /// <summary>Lee un atributo «NOMBRE=valor» o «NOMBRE="valor"» de una lista de atributos HLS.</summary>
    /// <param name="attributes">Lista de atributos.</param>
    /// <param name="name">Nombre.</param>
    /// <returns>Valor sin comillas, o <c>null</c>.</returns>
    public static string? GetAttribute(string attributes, string name)
    {
        int i = 0;
        while (i < attributes.Length)
        {
            int eq = attributes.IndexOf('=', i);
            if (eq < 0)
            {
                return null;
            }

            string key = attributes[i..eq].Trim();
            int valueStart = eq + 1;
            int valueEnd;
            string value;
            if (valueStart < attributes.Length && attributes[valueStart] == '"')
            {
                int close = attributes.IndexOf('"', valueStart + 1);
                valueEnd = close < 0 ? attributes.Length : close;
                value = attributes[(valueStart + 1)..valueEnd];
                valueEnd = close < 0 ? attributes.Length : close + 1;
            }
            else
            {
                int comma = attributes.IndexOf(',', valueStart);
                valueEnd = comma < 0 ? attributes.Length : comma;
                value = attributes[valueStart..valueEnd];
            }

            if (string.Equals(key, name, StringComparison.Ordinal))
            {
                return value;
            }

            int nextComma = attributes.IndexOf(',', valueEnd);
            if (nextComma < 0)
            {
                return null;
            }

            i = nextComma + 1;
        }

        return null;
    }

    /// <summary>IV de 16 bytes derivado del número de secuencia (RFC 8216 §5.2).</summary>
    /// <param name="sequence">Número de secuencia.</param>
    /// <returns>IV.</returns>
    public static byte[] IvFromSequence(long sequence)
    {
        var iv = new byte[16];
        for (int i = 0; i < 8; i++)
        {
            iv[15 - i] = (byte)(sequence >> (8 * i));
        }

        return iv;
    }

    private static double ClampDuration(double seconds) => double.IsNaN(seconds) ? 0 : Math.Clamp(seconds, 0, MaxSegmentSeconds);

    private static byte[]? ParseIv(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        ReadOnlySpan<char> hex = text.AsSpan();
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            hex = hex[2..];
        }

        if (hex.Length != 32)
        {
            return null;
        }

        try
        {
            return Convert.FromHexString(hex);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
