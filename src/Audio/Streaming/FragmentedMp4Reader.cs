using System;
using System.Buffers.Binary;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Audio.Streaming;

/// <summary>
/// Lector mínimo de MP4 fragmentado (ISO BMFF / CMAF) para emisiones HLS con <c>EXT-X-MAP</c>.
/// </summary>
/// <remarks>
/// <para><b>Qué hace:</b> del segmento de inicialización (<c>moov</c>) obtiene la pista de audio, su códec y, para
/// AAC, el <c>AudioSpecificConfig</c>. De cada segmento de medios (<c>moof</c> + <c>mdat</c>) extrae las muestras
/// de esa pista y las entrega como un flujo elemental que el resto de la cadena ya entiende: AAC con cabecera ADTS
/// de 7 bytes por trama, o tramas MPEG Audio tal cual.</para>
/// <para><b>Qué no hace:</b> pistas cifradas (<c>enca</c>, SAMPLE-AES/CENC), ni códecs distintos de AAC y MP3
/// (AC-3, Opus, FLAC…): se rechazan con <see cref="ErrorCode.FormatoNoSoportado"/>.</para>
/// <para><b>Memoria:</b> la instancia no guarda referencias a los segmentos. <see cref="Extract"/> y
/// <see cref="MeasureOutput"/> trabajan sobre <see cref="ReadOnlySpan{T}"/> y no asignan.</para>
/// <para><b>Robustez:</b> todos los tamaños y desplazamientos se validan contra el segmento; una caja truncada o
/// incoherente termina el recorrido sin excepción (los datos proceden de la red).</para>
/// <para><b>Coste acotado:</b> por segmento se recorren como mucho <see cref="MaxSamplesPerSegment"/> muestras y se
/// copian tantos bytes de audio como mida el segmento. Un segmento legítimo nunca lo supera, porque cada byte pertenece
/// a una sola muestra; sin ese límite, unos pocos bytes hostiles podían ocupar la CPU o reservar gigabytes.</para>
/// </remarks>
public sealed class FragmentedMp4Reader
{
    /// <summary>
    /// Muestras que se leen como máximo de un segmento (≈ 23 min de AAC a 48 kHz; un segmento normal dura unos segundos).
    /// </summary>
    public const int MaxSamplesPerSegment = 65_536;

    private const int AdtsHeaderSize = 7;

    private static readonly int[] SampleRates =
    {
        96_000, 88_200, 64_000, 48_000, 44_100, 32_000, 24_000, 22_050, 16_000, 12_000, 11_025, 8_000, 7_350,
    };

    private readonly uint _trackId;
    private readonly int _adtsProfile;
    private readonly int _sampleRateIndex;
    private readonly int _channelConfig;

    private FragmentedMp4Reader(uint trackId, StreamCodec codec, int adtsProfile, int sampleRateIndex, int channelConfig)
    {
        _trackId = trackId;
        Codec = codec;
        _adtsProfile = adtsProfile;
        _sampleRateIndex = sampleRateIndex;
        _channelConfig = channelConfig;
    }

    /// <summary>Códec del flujo elemental que produce <see cref="Extract"/> (AAC en ADTS o MP3).</summary>
    public StreamCodec Codec { get; }

    /// <summary>Interpreta un segmento de inicialización.</summary>
    /// <param name="init">Bytes del recurso indicado por <c>EXT-X-MAP</c>.</param>
    /// <returns>Lector preparado para los segmentos de medios de esa pista.</returns>
    /// <exception cref="RadioEmblemaException">
    /// <see cref="ErrorCode.FormatoNoSoportado"/> si no hay pista de audio AAC o MP3 sin cifrar.
    /// </exception>
    public static FragmentedMp4Reader Open(ReadOnlySpan<byte> init)
    {
        if (!TryFindBox(init, "moov", out ReadOnlySpan<byte> moov))
        {
            throw Unsupported("El segmento de inicialización de la emisión HLS no es un MP4 válido.");
        }

        ReadOnlySpan<byte> rest = moov;
        while (TryReadBox(rest, out uint type, out ReadOnlySpan<byte> body, out int total))
        {
            rest = rest[total..];
            if (type != FourCc("trak") || !TryFindBox(body, "mdia", out ReadOnlySpan<byte> mdia))
            {
                continue;
            }

            // hdlr: versión/indicadores (4), predefinido (4), tipo de manejador (4).
            if (!TryFindBox(mdia, "hdlr", out ReadOnlySpan<byte> hdlr) || hdlr.Length < 12
                || BinaryPrimitives.ReadUInt32BigEndian(hdlr[8..]) != FourCc("soun"))
            {
                continue;
            }

            uint trackId = ReadTrackId(body);
            if (!TryFindBox(mdia, "minf", out ReadOnlySpan<byte> minf) || !TryFindBox(minf, "stbl", out ReadOnlySpan<byte> stbl)
                || !TryFindBox(stbl, "stsd", out ReadOnlySpan<byte> stsd) || stsd.Length < 16)
            {
                continue;
            }

            // stsd: versión/indicadores (4), número de entradas (4) y la primera entrada (caja).
            if (!TryReadBox(stsd[8..], out uint entryType, out ReadOnlySpan<byte> entry, out _))
            {
                continue;
            }

            if (entryType == FourCc("enca"))
            {
                throw Unsupported("Esta emisión HLS está cifrada (SAMPLE-AES) y no se puede reproducir.");
            }

            if (entryType == FourCc(".mp3"))
            {
                return new FragmentedMp4Reader(trackId, StreamCodec.Mp3, 0, 0, 0);
            }

            if (entryType != FourCc("mp4a"))
            {
                throw Unsupported("Esta emisión HLS usa un códec de audio no soportado (solo AAC y MP3).");
            }

            return FromMp4a(trackId, entry);
        }

        throw Unsupported("La emisión HLS no contiene ninguna pista de audio.");
    }

    /// <summary>
    /// Calcula cuántos bytes escribirá <see cref="Extract"/> para un segmento (muestras más cabeceras ADTS).
    /// </summary>
    /// <param name="segment">Segmento de medios completo.</param>
    /// <returns>Bytes necesarios en el destino; 0 si no hay muestras de la pista. Complejidad O(n).</returns>
    public int MeasureOutput(ReadOnlySpan<byte> segment) => Walk(segment, Span<byte>.Empty, measureOnly: true);

    /// <summary>Extrae las muestras de audio de un segmento de medios como flujo elemental.</summary>
    /// <param name="segment">Segmento de medios completo (uno o varios pares <c>moof</c>/<c>mdat</c>).</param>
    /// <param name="destination">Destino con al menos <see cref="MeasureOutput"/> bytes.</param>
    /// <returns>Bytes escritos. Sin asignaciones de memoria.</returns>
    public int Extract(ReadOnlySpan<byte> segment, Span<byte> destination) => Walk(segment, destination, measureOnly: false);

    private static FragmentedMp4Reader FromMp4a(uint trackId, ReadOnlySpan<byte> entry)
    {
        // La caja esds puede ir tras 28 bytes (entrada v0) o más (QuickTime v1/v2): se localiza por su firma.
        int at = entry.IndexOf("esds"u8);
        if (at < 4)
        {
            throw Unsupported("La pista AAC de la emisión HLS no declara su configuración (esds).");
        }

        ReadOnlySpan<byte> esds = entry[(at + 4)..];
        if (esds.Length < 4)
        {
            throw Unsupported("La configuración AAC de la emisión HLS está truncada.");
        }

        esds = esds[4..]; // Versión e indicadores.
        if (!TryReadDescriptor(ref esds, 0x03, out ReadOnlySpan<byte> es) || es.Length < 3)
        {
            throw Unsupported("La configuración AAC de la emisión HLS no es válida.");
        }

        int flags = es[2];
        // Campos opcionales, en el orden de ISO/IEC 14496-1: dependencia (2), URL (1 + longitud) y reloj OCR (2).
        int skip = 3 + ((flags & 0x80) != 0 ? 2 : 0);
        if ((flags & 0x40) != 0 && es.Length > skip)
        {
            skip += 1 + es[skip];
        }

        skip += (flags & 0x20) != 0 ? 2 : 0;
        if (es.Length <= skip)
        {
            throw Unsupported("La configuración AAC de la emisión HLS no es válida.");
        }

        es = es[skip..];
        if (!TryReadDescriptor(ref es, 0x04, out ReadOnlySpan<byte> config) || config.Length < 13)
        {
            throw Unsupported("La configuración AAC de la emisión HLS no es válida.");
        }

        int objectType = config[0];
        if (objectType is 0x69 or 0x6B)
        {
            return new FragmentedMp4Reader(trackId, StreamCodec.Mp3, 0, 0, 0);
        }

        if (objectType is not (0x40 or 0x66 or 0x67 or 0x68))
        {
            throw Unsupported("Esta emisión HLS usa un códec de audio no soportado (solo AAC y MP3).");
        }

        ReadOnlySpan<byte> inner = config[13..];
        if (!TryReadDescriptor(ref inner, 0x05, out ReadOnlySpan<byte> asc) || asc.Length < 2)
        {
            throw Unsupported("La pista AAC de la emisión HLS no incluye AudioSpecificConfig.");
        }

        // AudioSpecificConfig: tipo de objeto (5 bits), índice de frecuencia (4), configuración de canales (4).
        // Con SBR/PS explícitos (tipos 5 y 29) esos campos describen el AAC-LC base, que es lo que va en ADTS.
        var bits = new BitCursor(asc);
        int aot = bits.Read(5);
        if (aot == 31)
        {
            aot = 32 + bits.Read(6);
        }

        int rateIndex = bits.Read(4);
        if (rateIndex == 15)
        {
            int rate = bits.Read(24);
            rateIndex = Array.IndexOf(SampleRates, rate);
        }

        int channels = bits.Read(4);
        if (aot is 5 or 29)
        {
            aot = 2;
        }

        if (aot is < 1 or > 4 || rateIndex is < 0 or > 12 || channels is < 1 or > 7 || bits.Overrun)
        {
            throw Unsupported("La configuración AAC de la emisión HLS no se puede representar (perfil, frecuencia o canales).");
        }

        return new FragmentedMp4Reader(trackId, StreamCodec.Aac, aot - 1, rateIndex, channels);
    }

    private int Walk(ReadOnlySpan<byte> segment, Span<byte> destination, bool measureOnly)
    {
        int written = 0;
        int position = 0;
        var budget = new SampleBudget(MaxSamplesPerSegment, segment.Length);
        while (position < segment.Length && TryReadBox(segment[position..], out uint type, out ReadOnlySpan<byte> body, out int total))
        {
            if (type == FourCc("moof"))
            {
                int moofStart = position;
                int moofEnd = position + total;

                // Sin desplazamiento explícito, los datos empiezan en la carga del mdat que sigue al moof.
                int implicitData = moofEnd + 8;
                ReadOnlySpan<byte> rest = body;
                while (TryReadBox(rest, out uint childType, out ReadOnlySpan<byte> traf, out int childTotal))
                {
                    rest = rest[childTotal..];
                    if (childType == FourCc("traf"))
                    {
                        written += WalkTraf(segment, traf, moofStart, ref implicitData, ref budget, destination, written, measureOnly);
                    }
                }
            }

            position += total;
        }

        return written;
    }

    private int WalkTraf(ReadOnlySpan<byte> segment, ReadOnlySpan<byte> traf, int moofStart, ref int implicitData, ref SampleBudget budget, Span<byte> destination, int written, bool measureOnly)
    {
        if (!TryFindBox(traf, "tfhd", out ReadOnlySpan<byte> tfhd) || tfhd.Length < 8)
        {
            return 0;
        }

        uint tfFlags = BinaryPrimitives.ReadUInt32BigEndian(tfhd) & 0x00FF_FFFF;
        uint trackId = BinaryPrimitives.ReadUInt32BigEndian(tfhd[4..]);
        int at = 8;
        long baseOffset = moofStart;
        if ((tfFlags & 0x000001) != 0)
        {
            if (tfhd.Length < at + 8)
            {
                return 0;
            }

            ulong declared = BinaryPrimitives.ReadUInt64BigEndian(tfhd[at..]);
            if (declared > (ulong)segment.Length)
            {
                return 0; // Los datos estarían fuera del segmento (y la suma posterior podría desbordarse).
            }

            baseOffset = (long)declared;
            at += 8;
        }

        at += (tfFlags & 0x000002) != 0 ? 4 : 0;
        at += (tfFlags & 0x000008) != 0 ? 4 : 0;
        uint defaultSize = 0;
        if ((tfFlags & 0x000010) != 0)
        {
            if (tfhd.Length < at + 4)
            {
                return 0;
            }

            defaultSize = BinaryPrimitives.ReadUInt32BigEndian(tfhd[at..]);
        }

        bool wanted = trackId == _trackId || _trackId == 0;
        int produced = 0;
        ReadOnlySpan<byte> rest = traf;
        while (TryReadBox(rest, out uint type, out ReadOnlySpan<byte> trun, out int total))
        {
            rest = rest[total..];
            if (type != FourCc("trun") || trun.Length < 8)
            {
                continue;
            }

            uint flags = BinaryPrimitives.ReadUInt32BigEndian(trun) & 0x00FF_FFFF;
            uint count = BinaryPrimitives.ReadUInt32BigEndian(trun[4..]);
            int p = 8;
            long data = implicitData;
            if ((flags & 0x000001) != 0)
            {
                if (trun.Length < p + 4)
                {
                    return produced;
                }

                data = baseOffset + BinaryPrimitives.ReadInt32BigEndian(trun[p..]);
                p += 4;
            }

            p += (flags & 0x000004) != 0 ? 4 : 0;
            int perSample = ((flags & 0x000100) != 0 ? 4 : 0) + ((flags & 0x000200) != 0 ? 4 : 0)
                + ((flags & 0x000400) != 0 ? 4 : 0) + ((flags & 0x000800) != 0 ? 4 : 0);
            int sizeAt = (flags & 0x000100) != 0 ? 4 : 0;
            bool hasSize = (flags & 0x000200) != 0;
            for (uint i = 0; i < count; i++)
            {
                if (!budget.TryTakeSample())
                {
                    return produced; // Más muestras de las que caben en un segmento real.
                }

                uint size = defaultSize;
                if (hasSize)
                {
                    if (trun.Length < p + sizeAt + 4)
                    {
                        return produced;
                    }

                    size = BinaryPrimitives.ReadUInt32BigEndian(trun[(p + sizeAt)..]);
                }

                p += perSample;
                if (data < 0 || data > segment.Length || size > segment.Length - data)
                {
                    return produced; // Segmento truncado.
                }

                if (!budget.TryTakeBytes((int)size))
                {
                    return produced; // Los mismos datos se declaran más de una vez.
                }

                if (wanted && size > 0)
                {
                    produced += Emit(segment.Slice((int)data, (int)size), destination, written + produced, measureOnly);
                }

                data += size;
            }

            implicitData = (int)Math.Clamp(data, -1, int.MaxValue); // Negativo: se descarta al usarlo.
        }

        return produced;
    }

    private int Emit(ReadOnlySpan<byte> sample, Span<byte> destination, int at, bool measureOnly)
    {
        int header = Codec == StreamCodec.Aac ? AdtsHeaderSize : 0;
        int length = sample.Length + header;
        if (header > 0 && length > 0x1FFF)
        {
            return 0; // No cabe en el campo de 13 bits de ADTS: trama imposible en AAC.
        }

        if (measureOnly)
        {
            return length;
        }

        if (destination.Length < at + length)
        {
            return 0;
        }

        Span<byte> target = destination.Slice(at, length);
        if (header > 0)
        {
            target[0] = 0xFF;
            target[1] = 0xF1; // MPEG-4, capa 0, sin CRC.
            target[2] = (byte)((_adtsProfile << 6) | (_sampleRateIndex << 2) | (_channelConfig >> 2));
            target[3] = (byte)(((_channelConfig & 3) << 6) | (length >> 11));
            target[4] = (byte)((length >> 3) & 0xFF);
            target[5] = (byte)(((length & 7) << 5) | 0x1F);
            target[6] = 0xFC;
        }

        sample.CopyTo(target[header..]);
        return length;
    }

    private static uint ReadTrackId(ReadOnlySpan<byte> trak)
    {
        // tkhd: versión (1) + indicadores (3); v0: creación (4), modificación (4), id (4). v1: 8 + 8 + id (4).
        if (!TryFindBox(trak, "tkhd", out ReadOnlySpan<byte> tkhd) || tkhd.Length < 4)
        {
            return 0;
        }

        int at = tkhd[0] == 1 ? 20 : 12;
        return tkhd.Length >= at + 4 ? BinaryPrimitives.ReadUInt32BigEndian(tkhd[at..]) : 0;
    }

    private static bool TryReadDescriptor(ref ReadOnlySpan<byte> data, byte tag, out ReadOnlySpan<byte> payload)
    {
        payload = default;
        while (data.Length >= 2)
        {
            byte found = data[0];
            int at = 1;
            int length = 0;
            for (int i = 0; i < 4 && at < data.Length; i++)
            {
                byte b = data[at++];
                length = (length << 7) | (b & 0x7F);
                if ((b & 0x80) == 0)
                {
                    break;
                }
            }

            if (length > data.Length - at)
            {
                length = data.Length - at; // Algunos empaquetadores declaran de más.
            }

            if (found == tag)
            {
                payload = data.Slice(at, length);
                data = data[(at + length)..];
                return true;
            }

            data = data[(at + length)..];
        }

        return false;
    }

    private static bool TryFindBox(ReadOnlySpan<byte> data, string name, out ReadOnlySpan<byte> body)
    {
        uint wanted = FourCc(name);
        while (TryReadBox(data, out uint type, out body, out int total))
        {
            if (type == wanted)
            {
                return true;
            }

            data = data[total..];
        }

        body = default;
        return false;
    }

    private static bool TryReadBox(ReadOnlySpan<byte> data, out uint type, out ReadOnlySpan<byte> body, out int total)
    {
        type = 0;
        body = default;
        total = 0;
        if (data.Length < 8)
        {
            return false;
        }

        ulong size = BinaryPrimitives.ReadUInt32BigEndian(data);
        type = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        int header = 8;
        if (size == 1)
        {
            if (data.Length < 16)
            {
                return false;
            }

            size = BinaryPrimitives.ReadUInt64BigEndian(data[8..]);
            header = 16;
        }
        else if (size == 0)
        {
            size = (ulong)data.Length;
        }

        if (size < (ulong)header || size > (ulong)data.Length)
        {
            return false;
        }

        total = (int)size;
        body = data[header..total];
        return true;
    }

    private static uint FourCc(string name) =>
        ((uint)name[0] << 24) | ((uint)name[1] << 16) | ((uint)name[2] << 8) | name[3];

    private static RadioEmblemaException Unsupported(string message) => new(ErrorCode.FormatoNoSoportado, message);

    /// <summary>Trabajo que se permite todavía en un segmento (muestras y bytes de audio).</summary>
    /// <param name="samples">Muestras disponibles.</param>
    /// <param name="bytes">Bytes de audio disponibles.</param>
    private struct SampleBudget(int samples, int bytes)
    {
        private int _samples = samples;
        private int _bytes = bytes;

        /// <summary>Descuenta una muestra.</summary>
        /// <returns><c>false</c> si ya no quedan.</returns>
        public bool TryTakeSample() => _samples-- > 0;

        /// <summary>Descuenta bytes de audio.</summary>
        /// <param name="count">Bytes (≥ 0).</param>
        /// <returns><c>false</c> si superan los disponibles.</returns>
        public bool TryTakeBytes(int count) => (_bytes -= count) >= 0;
    }

    /// <summary>Cursor de bits sobre un tramo de bytes (lectura MSB primero), sin asignaciones.</summary>
    private ref struct BitCursor
    {
        private readonly ReadOnlySpan<byte> _data;
        private int _bit;

        public BitCursor(ReadOnlySpan<byte> data)
        {
            _data = data;
            _bit = 0;
            Overrun = false;
        }

        /// <summary>Indica si se intentó leer más allá del final.</summary>
        public bool Overrun { get; private set; }

        /// <summary>Lee <paramref name="count"/> bits (≤ 24) como entero sin signo.</summary>
        public int Read(int count)
        {
            int value = 0;
            for (int i = 0; i < count; i++)
            {
                int index = _bit >> 3;
                if (index >= _data.Length)
                {
                    Overrun = true;
                    return 0;
                }

                value = (value << 1) | ((_data[index] >> (7 - (_bit & 7))) & 1);
                _bit++;
            }

            return value;
        }
    }
}
