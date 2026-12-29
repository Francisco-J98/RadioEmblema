using System;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Audio.Streaming;

/// <summary>Cabecera de trama MPEG Audio (Layer II/III) analizada.</summary>
/// <param name="SampleRate">Frecuencia de muestreo.</param>
/// <param name="Channels">Canales (1 o 2).</param>
/// <param name="FrameLength">Longitud total de la trama en bytes.</param>
/// <param name="SamplesPerFrame">Muestras por canal y trama.</param>
/// <param name="BitrateKbps">Tasa de bits.</param>
public readonly record struct MpegAudioHeader(int SampleRate, int Channels, int FrameLength, int SamplesPerFrame, int BitrateKbps)
{
    private static readonly int[] BitratesV1L3 = { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0 };
    private static readonly int[] BitratesV1L2 = { 0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384, 0 };
    private static readonly int[] BitratesV2 = { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 0 };
    private static readonly int[] SampleRatesV1 = { 44_100, 48_000, 32_000, 0 };

    /// <summary>Analiza 4 bytes de cabecera MPEG-1/2/2.5 Layer II o III. Sin asignaciones.</summary>
    /// <param name="h">Al menos 4 bytes.</param>
    /// <param name="header">Cabecera analizada.</param>
    /// <returns><c>true</c> si es una cabecera válida.</returns>
    public static bool TryParse(ReadOnlySpan<byte> h, out MpegAudioHeader header)
    {
        header = default;
        if (h.Length < 4 || h[0] != 0xFF || (h[1] & 0xE0) != 0xE0)
        {
            return false;
        }

        int version = (h[1] >> 3) & 0x03; // 0 = 2.5, 2 = 2, 3 = 1, 1 = reservado.
        int layer = (h[1] >> 1) & 0x03;   // 1 = III, 2 = II, 3 = I.
        int bitrateIndex = (h[2] >> 4) & 0x0F;
        int rateIndex = (h[2] >> 2) & 0x03;
        int padding = (h[2] >> 1) & 0x01;
        int channelMode = (h[3] >> 6) & 0x03;
        if (version == 1 || layer is 0 or 3 || bitrateIndex is 0 or 15 || rateIndex == 3)
        {
            return false;
        }

        bool mpeg1 = version == 3;
        int bitrate = mpeg1
            ? (layer == 1 ? BitratesV1L3 : BitratesV1L2)[bitrateIndex]
            : BitratesV2[bitrateIndex];
        int sampleRate = SampleRatesV1[rateIndex] >> (version == 3 ? 0 : version == 2 ? 1 : 2);
        int samples = layer == 1 && !mpeg1 ? 576 : 1152;
        int coefficient = layer == 1 && !mpeg1 ? 72 : 144;
        int length = (coefficient * bitrate * 1000 / sampleRate) + padding;
        if (length < 24)
        {
            return false;
        }

        header = new MpegAudioHeader(sampleRate, channelMode == 3 ? 1 : 2, length, samples, bitrate);
        return true;
    }
}

/// <summary>Cabecera ADTS de una trama AAC analizada.</summary>
/// <param name="SampleRate">Frecuencia de muestreo.</param>
/// <param name="Channels">Canales.</param>
/// <param name="FrameLength">Longitud total de la trama (cabecera incluida).</param>
/// <param name="Profile">Perfil AAC (1 = LC).</param>
public readonly record struct AdtsHeader(int SampleRate, int Channels, int FrameLength, int Profile)
{
    private static readonly int[] SampleRates =
    {
        96_000, 88_200, 64_000, 48_000, 44_100, 32_000, 24_000, 22_050, 16_000, 12_000, 11_025, 8_000, 7_350, 0, 0, 0,
    };

    /// <summary>Analiza al menos 7 bytes de cabecera ADTS. Sin asignaciones.</summary>
    /// <param name="h">Bytes de cabecera.</param>
    /// <param name="header">Cabecera analizada.</param>
    /// <returns><c>true</c> si es válida.</returns>
    public static bool TryParse(ReadOnlySpan<byte> h, out AdtsHeader header)
    {
        header = default;
        if (h.Length < 7 || h[0] != 0xFF || (h[1] & 0xF6) != 0xF0)
        {
            return false;
        }

        int profile = ((h[2] >> 6) & 0x03) + 1;
        int rateIndex = (h[2] >> 2) & 0x0F;
        int channels = ((h[2] & 0x01) << 2) | ((h[3] >> 6) & 0x03);
        int length = ((h[3] & 0x03) << 11) | (h[4] << 3) | ((h[5] >> 5) & 0x07);
        int headerLength = (h[1] & 0x01) == 1 ? 7 : 9;
        if (SampleRates[rateIndex] == 0 || length < headerLength || channels == 0)
        {
            return false;
        }

        header = new AdtsHeader(SampleRates[rateIndex], channels == 1 ? 1 : 2, length, profile);
        return true;
    }
}

/// <summary>
/// Separa un flujo de bytes comprimido (MP3 o AAC ADTS) en tramas completas, resincronizando tras errores
/// y saltando etiquetas ID3v2 (frecuentes al inicio de flujos y en segmentos HLS de audio empaquetado).
/// </summary>
/// <remarks>
/// <para>Búfer interno fijo de 64 KiB reservado una vez; <see cref="Write"/> y <see cref="TryReadFrame"/> no asignan.</para>
/// <para>Para evitar falsos positivos en la sincronización, una trama solo se acepta si la siguiente también
/// empieza con una cabecera válida (o si es la última disponible tras confirmar al menos una trama).</para>
/// </remarks>
public sealed class CompressedFrameSplitter
{
    private const int Capacity = 64 * 1024;

    /// <summary>Etiqueta ID3v2 más grande que se salta entera (las carátulas incrustadas rara vez pasan de 1 MiB).</summary>
    private const int MaxTagSize = 4 * 1024 * 1024;

    private readonly byte[] _buffer = new byte[Capacity];
    private int _start;
    private int _end;
    private bool _locked;
    private int _tagRemaining;
    private readonly int _headerSize;

    /// <summary>Crea el separador.</summary>
    /// <param name="codec">Mp3 o Aac.</param>
    /// <exception cref="ArgumentException">Para códecs que no se transportan en tramas con cabecera.</exception>
    public CompressedFrameSplitter(StreamCodec codec)
    {
        if (codec is not (StreamCodec.Mp3 or StreamCodec.Aac))
        {
            throw new ArgumentException("El separador de tramas solo admite MP3 y AAC ADTS.", nameof(codec));
        }

        Codec = codec;
        _headerSize = codec == StreamCodec.Mp3 ? 4 : 7;
    }

    /// <summary>Códec separado.</summary>
    public StreamCodec Codec { get; }

    /// <summary>Bytes descartados por resincronización (diagnóstico).</summary>
    public long DiscardedBytes { get; private set; }

    /// <summary>Frecuencia de la última trama leída.</summary>
    public int LastSampleRate { get; private set; }

    /// <summary>Canales de la última trama leída.</summary>
    public int LastChannels { get; private set; }

    /// <summary>Copia bytes al búfer interno. Devuelve los aceptados (menos si está lleno: lea tramas antes).</summary>
    /// <param name="data">Bytes recibidos.</param>
    /// <returns>Bytes aceptados.</returns>
    public int Write(ReadOnlySpan<byte> data)
    {
        if (_start > 0 && _end + data.Length > Capacity)
        {
            Buffer.BlockCopy(_buffer, _start, _buffer, 0, _end - _start);
            _end -= _start;
            _start = 0;
        }

        int count = Math.Min(data.Length, Capacity - _end);
        data[..count].CopyTo(_buffer.AsSpan(_end));
        _end += count;
        return count;
    }

    /// <summary>
    /// Extrae la siguiente trama completa. La vista devuelta es válida hasta la próxima llamada a <see cref="Write"/>.
    /// </summary>
    /// <param name="frame">Trama completa (cabecera incluida).</param>
    /// <returns><c>true</c> si había una trama completa.</returns>
    public bool TryReadFrame(out ReadOnlySpan<byte> frame)
    {
        frame = default;
        while (true)
        {
            if (_tagRemaining > 0)
            {
                // Etiqueta ID3v2: se salta según llega, aunque sea mayor que el búfer.
                int skip = Math.Min(_tagRemaining, _end - _start);
                _start += skip;
                _tagRemaining -= skip;
            }

            if (_end - _start < 10)
            {
                return false;
            }

            ReadOnlySpan<byte> data = _buffer.AsSpan(_start, _end - _start);
            if (TryTagSize(data, out int tagSize))
            {
                _tagRemaining = tagSize;
                continue;
            }

            if (!TryHeader(data, out int length, out int rate, out int channels))
            {
                Discard(1);
                _locked = false; // Hay basura entre tramas: la próxima cabecera necesita confirmación.
                continue;
            }

            if (data.Length < length)
            {
                return false;
            }

            if (data.Length >= length + _headerSize)
            {
                ReadOnlySpan<byte> next = data[length..];
                bool nextValid = TryHeader(next, out _, out _, out _) || next.StartsWith("ID3"u8);
                if (!nextValid && !_locked)
                {
                    Discard(1); // Cabecera falsa en mitad de basura: avanzar un byte y resincronizar.
                    continue;
                }

                // Si ya estábamos sincronizados, la trama actual quedó confirmada por la anterior; la basura que
                // la sigue se descartará en la próxima llamada y se exigirá de nuevo confirmación.
                _locked = nextValid;
            }
            else if (!_locked)
            {
                return false; // Esperar más datos para confirmar.
            }

            LastSampleRate = rate;
            LastChannels = channels;
            frame = _buffer.AsSpan(_start, length);
            _start += length;
            return true;
        }
    }

    /// <summary>Descarta todo el contenido (tras un corte de red o cambio de emisora).</summary>
    public void Reset()
    {
        _start = 0;
        _end = 0;
        _locked = false;
        _tagRemaining = 0;
    }

    /// <summary>Reconoce una cabecera ID3v2 (10 bytes) y calcula el tamaño total de la etiqueta.</summary>
    /// <remarks>El tamaño son cuatro bytes de 7 bits: si alguno tiene el bit alto, «ID3» es casualidad y no una etiqueta.</remarks>
    private static bool TryTagSize(ReadOnlySpan<byte> data, out int size)
    {
        size = 0;
        if (!data.StartsWith("ID3"u8) || ((data[6] | data[7] | data[8] | data[9]) & 0x80) != 0)
        {
            return false;
        }

        size = 10 + (data[6] << 21) + (data[7] << 14) + (data[8] << 7) + data[9] + ((data[5] & 0x10) != 0 ? 10 : 0);
        return size <= MaxTagSize;
    }

    private void Discard(int count)
    {
        _start += count;
        DiscardedBytes += count;
    }

    private bool TryHeader(ReadOnlySpan<byte> data, out int length, out int rate, out int channels)
    {
        if (Codec == StreamCodec.Mp3)
        {
            bool ok = MpegAudioHeader.TryParse(data, out MpegAudioHeader h);
            (length, rate, channels) = (h.FrameLength, h.SampleRate, h.Channels);
            return ok;
        }

        bool okAac = AdtsHeader.TryParse(data, out AdtsHeader a);
        (length, rate, channels) = (a.FrameLength, a.SampleRate, a.Channels);
        return okAac;
    }
}
