using System;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Audio.Streaming;

/// <summary>Tipo de contenido de un flujo lógico Ogg.</summary>
public enum OggCodecKind : byte
{
    /// <summary>Aún no identificado.</summary>
    Desconocido = 0,

    /// <summary>Vorbis.</summary>
    Vorbis = 1,

    /// <summary>Opus.</summary>
    Opus = 2,
}

/// <summary>
/// Lector de páginas Ogg (RFC 3533) que reensambla paquetes Vorbis u Opus desde un flujo HTTP continuo.
/// Detecta las cabeceras de configuración necesarias para MediaCodec (csd-0/csd-1) y el inicio de un nuevo
/// flujo encadenado (los servidores Icecast lo hacen al cambiar de canción).
/// </summary>
/// <remarks>
/// Búferes fijos (páginas de hasta 64 KiB, paquetes de hasta 256 KiB, cabeceras de hasta 64 KiB) reservados
/// una vez; lectura sin asignaciones. Las páginas con CRC incorrecto se descartan.
/// </remarks>
public sealed class OggPacketReader
{
    private const int InputCapacity = 128 * 1024;
    private const int PacketCapacity = 256 * 1024;
    private const int HeaderCapacity = 64 * 1024;
    private static readonly uint[] CrcTable = BuildCrcTable();

    private readonly byte[] _input = new byte[InputCapacity];
    private readonly byte[] _packet = new byte[PacketCapacity];
    private readonly byte[] _idHeader = new byte[HeaderCapacity];
    private readonly byte[] _setupHeader = new byte[HeaderCapacity];
    private int _start;
    private int _end;
    private int _packetLength;
    private bool _packetOverflow;
    private int _pageSegments;
    private int _segmentIndex;
    private int _segmentDataOffset;
    private bool _pageLoaded;
    private bool _pendingPartial;
    private uint _lastPageSequence;
    private int _headerPacketsSeen;

    /// <summary>Códec del flujo lógico actual.</summary>
    public OggCodecKind Codec { get; private set; }

    /// <summary>Cabecera de identificación (Vorbis) o «OpusHead» (Opus): csd-0 de MediaCodec.</summary>
    public ReadOnlySpan<byte> IdentificationHeader => _idHeader.AsSpan(0, IdentificationLength);

    /// <summary>Cabecera de configuración Vorbis: csd-1 de MediaCodec (vacía en Opus).</summary>
    public ReadOnlySpan<byte> SetupHeader => _setupHeader.AsSpan(0, SetupLength);

    /// <summary>Indica si ya se dispone de todas las cabeceras necesarias para configurar el decodificador.</summary>
    public bool HeadersComplete => Codec switch
    {
        OggCodecKind.Vorbis => IdentificationLength > 0 && SetupLength > 0,
        OggCodecKind.Opus => IdentificationLength > 0 && _headerPacketsSeen >= 2,
        _ => false,
    };

    /// <summary>Se activa cuando empieza un flujo lógico nuevo (hay que reconfigurar el decodificador).</summary>
    public bool StreamRestarted { get; private set; }

    /// <summary>Frecuencia de muestreo declarada en la cabecera de identificación (Opus siempre decodifica a 48 kHz).</summary>
    public int SampleRate { get; private set; }

    /// <summary>Canales declarados.</summary>
    public int Channels { get; private set; }

    /// <summary>Muestras a descartar al inicio (Opus «pre-skip»).</summary>
    public int PreSkip { get; private set; }

    private int IdentificationLength { get; set; }

    private int SetupLength { get; set; }

    /// <summary>Copia bytes recibidos al búfer de entrada.</summary>
    /// <param name="data">Bytes.</param>
    /// <returns>Bytes aceptados.</returns>
    public int Write(ReadOnlySpan<byte> data)
    {
        if (_start > 0 && _end + data.Length > InputCapacity && !_pageLoaded)
        {
            Buffer.BlockCopy(_input, _start, _input, 0, _end - _start);
            _end -= _start;
            _start = 0;
        }

        int count = Math.Min(data.Length, InputCapacity - _end);
        data[..count].CopyTo(_input.AsSpan(_end));
        _end += count;
        return count;
    }

    /// <summary>
    /// Obtiene el siguiente paquete de audio (las cabeceras se consumen internamente).
    /// La vista es válida hasta la siguiente llamada.
    /// </summary>
    /// <param name="packet">Paquete de audio.</param>
    /// <returns><c>true</c> si hay un paquete de audio completo.</returns>
    public bool TryReadAudioPacket(out ReadOnlySpan<byte> packet)
    {
        packet = default;
        while (TryReadPacket(out int length))
        {
            ReadOnlySpan<byte> p = _packet.AsSpan(0, length);
            if (ConsumeHeader(p))
            {
                continue;
            }

            if (!HeadersComplete)
            {
                continue; // Audio antes de cabeceras: imposible decodificar, se descarta.
            }

            packet = p;
            return true;
        }

        return false;
    }

    /// <summary>Marca como atendido el reinicio de flujo.</summary>
    public void AcknowledgeRestart() => StreamRestarted = false;

    /// <summary>Vacía todo el estado.</summary>
    public void Reset()
    {
        _start = _end = _packetLength = 0;
        _pageLoaded = false;
        _packetOverflow = false;
        _pendingPartial = false;
        _lastPageSequence = 0;
        ResetLogicalStream();
        StreamRestarted = false;
    }

    private void ResetLogicalStream()
    {
        Codec = OggCodecKind.Desconocido;
        IdentificationLength = 0;
        SetupLength = 0;
        _headerPacketsSeen = 0;
        SampleRate = 0;
        Channels = 0;
        PreSkip = 0;
    }

    private bool ConsumeHeader(ReadOnlySpan<byte> p)
    {
        if (p.Length >= 7 && p[0] == 0x01 && p[1..7].SequenceEqual("vorbis"u8))
        {
            Codec = OggCodecKind.Vorbis;
            StoreHeader(p, _idHeader, out int idLen);
            IdentificationLength = idLen;
            if (p.Length >= 16)
            {
                Channels = p[11];
                SampleRate = BitConverterLe(p.Slice(12, 4));
            }

            _headerPacketsSeen = 1;
            return true;
        }

        if (p.Length >= 7 && p[0] is 0x03 or 0x05 && p[1..7].SequenceEqual("vorbis"u8))
        {
            if (p[0] == 0x05)
            {
                StoreHeader(p, _setupHeader, out int setupLen);
                SetupLength = setupLen;
            }

            _headerPacketsSeen++;
            return true;
        }

        if (p.Length >= 19 && p[..8].SequenceEqual("OpusHead"u8))
        {
            Codec = OggCodecKind.Opus;
            StoreHeader(p, _idHeader, out int idLen);
            IdentificationLength = idLen;
            Channels = p[9];
            PreSkip = p[10] | (p[11] << 8);
            SampleRate = 48_000;
            _headerPacketsSeen = 1;
            return true;
        }

        if (p.Length >= 8 && p[..8].SequenceEqual("OpusTags"u8))
        {
            _headerPacketsSeen++;
            return true;
        }

        return false;
    }

    private static void StoreHeader(ReadOnlySpan<byte> source, byte[] destination, out int length)
    {
        length = Math.Min(source.Length, destination.Length);
        source[..length].CopyTo(destination);
    }

    private static int BitConverterLe(ReadOnlySpan<byte> b) => b[0] | (b[1] << 8) | (b[2] << 16) | (b[3] << 24);

    /// <summary>Reensambla el siguiente paquete completo en <see cref="_packet"/>.</summary>
    private bool TryReadPacket(out int length)
    {
        length = 0;
        while (true)
        {
            if (!_pageLoaded && !TryLoadPage())
            {
                return false;
            }

            int headerLength = 27 + _pageSegments;
            while (_segmentIndex < _pageSegments)
            {
                int lacing = _input[_start + 27 + _segmentIndex];
                int dataPos = _start + headerLength + _segmentDataOffset;
                if (!_packetOverflow && _packetLength + lacing <= PacketCapacity)
                {
                    Buffer.BlockCopy(_input, dataPos, _packet, _packetLength, lacing);
                    _packetLength += lacing;
                }
                else
                {
                    _packetOverflow = true;
                }

                _segmentDataOffset += lacing;
                _segmentIndex++;
                if (lacing < 255)
                {
                    bool overflow = _packetOverflow;
                    length = _packetLength;
                    _packetLength = 0;
                    _packetOverflow = false;
                    if (!overflow)
                    {
                        return true;
                    }
                }
            }

            // Página agotada: avanzar. Si el último segmento valía 255, el paquete continúa en la siguiente.
            _pendingPartial = _pageSegments > 0 && _input[_start + 27 + _pageSegments - 1] == 255;
            _start += headerLength + _segmentDataOffset;
            _pageLoaded = false;
        }
    }

    private bool TryLoadPage()
    {
        while (_end - _start >= 27)
        {
            ReadOnlySpan<byte> data = _input.AsSpan(_start, _end - _start);
            if (!data[..4].SequenceEqual("OggS"u8) || data[4] != 0)
            {
                int next = data[1..].IndexOf("OggS"u8);
                _start += next < 0 ? data.Length - 3 : next + 1;
                continue;
            }

            int segments = data[26];
            if (data.Length < 27 + segments)
            {
                return false;
            }

            int bodyLength = 0;
            for (int i = 0; i < segments; i++)
            {
                bodyLength += data[27 + i];
            }

            int pageLength = 27 + segments + bodyLength;
            if (data.Length < pageLength)
            {
                return false;
            }

            uint storedCrc = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[22..]);
            if (ComputeCrc(data[..pageLength]) != storedCrc)
            {
                _start += 4; // Página dañada: buscar la siguiente.
                continue;
            }

            byte flags = data[5];
            uint sequence = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[18..]);
            bool continued = (flags & 0x01) != 0;
            bool contiguous = sequence == unchecked(_lastPageSequence + 1);
            _lastPageSequence = sequence;
            if ((flags & 0x02) != 0)
            {
                // Inicio de flujo lógico (BOS): nuevas cabeceras.
                StreamRestarted = Codec != OggCodecKind.Desconocido;
                ResetLogicalStream();
                _packetLength = 0;
                _packetOverflow = false;
            }
            else if (continued && (!_pendingPartial || !contiguous))
            {
                // Continuación huérfana (se perdió la página previa o el inicio del paquete): el primer paquete
                // de esta página está incompleto y se descarta marcándolo como desbordado.
                _packetLength = 0;
                _packetOverflow = true;
            }
            else if (!continued && _pendingPartial)
            {
                _packetLength = 0; // Se perdió la continuación: descartar paquete parcial.
                _packetOverflow = false;
            }

            _pageSegments = segments;
            _segmentIndex = 0;
            _segmentDataOffset = 0;
            _pageLoaded = true;
            return true;
        }

        return false;
    }

    private static uint ComputeCrc(ReadOnlySpan<byte> page)
    {
        uint crc = 0;
        for (int i = 0; i < page.Length; i++)
        {
            byte b = i is >= 22 and < 26 ? (byte)0 : page[i];
            crc = (crc << 8) ^ CrcTable[((crc >> 24) & 0xFF) ^ b];
        }

        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint r = i << 24;
            for (int j = 0; j < 8; j++)
            {
                r = (r & 0x80000000) != 0 ? (r << 1) ^ 0x04C11DB7 : r << 1;
            }

            table[i] = r;
        }

        return table;
    }
}
