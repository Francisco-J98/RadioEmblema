using System;
using RadioEmblema.Core.Models;

namespace RadioEmblema.Audio.Streaming;

/// <summary>
/// Demultiplexor MPEG-2 TS mínimo para segmentos HLS de audio: localiza la primera pista de audio
/// (AAC ADTS, tipo 0x0F, o MPEG Audio, tipos 0x03/0x04) a través de PAT y PMT y entrega su flujo
/// elemental (sin cabeceras PES) a un <see cref="CompressedFrameSplitter"/>.
/// </summary>
/// <remarks>
/// Paquetes de 188 bytes; conserva un paquete parcial entre llamadas. Sin asignaciones salvo el búfer
/// de arrastre de 188 bytes creado en el constructor. Complejidad O(n).
/// </remarks>
public sealed class MpegTsDemuxer
{
    /// <summary>Tamaño de paquete TS.</summary>
    public const int PacketSize = 188;

    private readonly byte[] _carry = new byte[PacketSize];
    private int _carryLength;
    private int _pmtPid = -1;
    private int _audioPid = -1;
    private bool _pesHeaderPending;
    private int _pesHeaderSkip;

    /// <summary>Códec de la pista de audio detectada (<see cref="StreamCodec.Desconocido"/> hasta leer la PMT).</summary>
    public StreamCodec AudioCodec { get; private set; }

    /// <summary>Indica si los datos parecen MPEG-TS (byte de sincronía 0x47 cada 188 bytes).</summary>
    /// <param name="data">Inicio del segmento.</param>
    /// <returns><c>true</c> si es TS.</returns>
    public static bool LooksLikeTransportStream(ReadOnlySpan<byte> data) =>
        data.Length >= PacketSize * 2 ? data[0] == 0x47 && data[PacketSize] == 0x47 : data.Length > 0 && data[0] == 0x47;

    /// <summary>Procesa bytes TS y escribe el audio elemental en el separador indicado.</summary>
    /// <param name="data">Bytes del segmento.</param>
    /// <param name="sink">Separador de tramas; se crea cuando se conoce el códec mediante <paramref name="createSink"/>.</param>
    /// <param name="createSink">Fábrica del separador (se invoca una vez al detectar el códec).</param>
    /// <returns>Bytes de audio elemental entregados.</returns>
    public int Process(ReadOnlySpan<byte> data, ref CompressedFrameSplitter? sink, Func<StreamCodec, CompressedFrameSplitter> createSink)
    {
        ArgumentNullException.ThrowIfNull(createSink);
        int delivered = 0;
        if (_carryLength > 0)
        {
            // El arrastre empieza siempre por 0x47 (lo garantiza el final de este método).
            int take = Math.Min(PacketSize - _carryLength, data.Length);
            data[..take].CopyTo(_carry.AsSpan(_carryLength));
            _carryLength += take;
            data = data[take..];
            if (_carryLength < PacketSize)
            {
                return 0;
            }

            delivered += ProcessPacket(_carry, ref sink, createSink);
            _carryLength = 0;
        }

        while (true)
        {
            // Resincroniza también el resto final: si se guardara basura como principio de paquete, se perdería el
            // paquete bueno que viene detrás.
            int sync = data.IndexOf((byte)0x47);
            if (sync < 0)
            {
                return delivered;
            }

            data = data[sync..];
            if (data.Length < PacketSize)
            {
                data.CopyTo(_carry);
                _carryLength = data.Length;
                return delivered;
            }

            delivered += ProcessPacket(data[..PacketSize], ref sink, createSink);
            data = data[PacketSize..];
        }
    }

    /// <summary>Reinicia el estado (nuevo flujo).</summary>
    public void Reset()
    {
        _carryLength = 0;
        _pmtPid = -1;
        _audioPid = -1;
        _pesHeaderPending = false;
        _pesHeaderSkip = 0;
        AudioCodec = StreamCodec.Desconocido;
    }

    private int ProcessPacket(ReadOnlySpan<byte> p, ref CompressedFrameSplitter? sink, Func<StreamCodec, CompressedFrameSplitter> createSink)
    {
        bool payloadStart = (p[1] & 0x40) != 0;
        int pid = ((p[1] & 0x1F) << 8) | p[2];
        int adaptation = (p[3] >> 4) & 0x03;
        int offset = 4;
        if (adaptation is 2 or 3)
        {
            offset += 1 + p[4];
        }

        if (adaptation == 2 || offset >= PacketSize)
        {
            return 0;
        }

        ReadOnlySpan<byte> payload = p[offset..];
        if (pid == 0)
        {
            ParsePat(payload, payloadStart);
            return 0;
        }

        if (pid == _pmtPid)
        {
            ParsePmt(payload, payloadStart);
            return 0;
        }

        if (pid != _audioPid || AudioCodec == StreamCodec.Desconocido)
        {
            return 0;
        }

        if (payloadStart)
        {
            // Cabecera PES: 00 00 01 id, longitud(2), flags(2), header_data_length(1).
            if (payload.Length < 9 || payload[0] != 0 || payload[1] != 0 || payload[2] != 1)
            {
                return 0;
            }

            _pesHeaderSkip = 9 + payload[8];
            _pesHeaderPending = true;
        }

        if (_pesHeaderPending)
        {
            int skip = Math.Min(_pesHeaderSkip, payload.Length);
            payload = payload[skip..];
            _pesHeaderSkip -= skip;
            if (_pesHeaderSkip > 0)
            {
                return 0;
            }

            _pesHeaderPending = false;
        }

        sink ??= createSink(AudioCodec);
        return sink.Write(payload);
    }

    private void ParsePat(ReadOnlySpan<byte> payload, bool start)
    {
        // El primer byte (pointer_field) indica dónde empieza la sección y puede apuntar fuera del paquete.
        if (!start || payload.Length < 1 || payload[0] >= payload.Length)
        {
            return;
        }

        ReadOnlySpan<byte> section = payload[(1 + payload[0])..];
        if (section.Length < 12 || section[0] != 0x00)
        {
            return;
        }

        int sectionLength = ((section[1] & 0x0F) << 8) | section[2];
        int end = Math.Min(3 + sectionLength - 4, section.Length);
        for (int i = 8; i + 4 <= end; i += 4)
        {
            int program = (section[i] << 8) | section[i + 1];
            if (program != 0)
            {
                _pmtPid = ((section[i + 2] & 0x1F) << 8) | section[i + 3];
                return;
            }
        }
    }

    private void ParsePmt(ReadOnlySpan<byte> payload, bool start)
    {
        // El primer byte (pointer_field) indica dónde empieza la sección y puede apuntar fuera del paquete.
        if (!start || payload.Length < 1 || payload[0] >= payload.Length)
        {
            return;
        }

        ReadOnlySpan<byte> section = payload[(1 + payload[0])..];
        if (section.Length < 12 || section[0] != 0x02)
        {
            return;
        }

        int sectionLength = ((section[1] & 0x0F) << 8) | section[2];
        int end = Math.Min(3 + sectionLength - 4, section.Length);
        int programInfoLength = ((section[10] & 0x0F) << 8) | section[11];
        int i = 12 + programInfoLength;
        while (i + 5 <= end)
        {
            int streamType = section[i];
            int elementaryPid = ((section[i + 1] & 0x1F) << 8) | section[i + 2];
            int esInfoLength = ((section[i + 3] & 0x0F) << 8) | section[i + 4];
            StreamCodec codec = streamType switch
            {
                0x0F => StreamCodec.Aac,
                0x03 or 0x04 => StreamCodec.Mp3,
                _ => StreamCodec.Desconocido,
            };
            if (codec != StreamCodec.Desconocido)
            {
                _audioPid = elementaryPid;
                AudioCodec = codec;
                return;
            }

            i += 5 + esInfoLength;
        }
    }
}
