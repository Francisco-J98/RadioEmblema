using System;
using NLayer;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using SharpJaad.AAC;

namespace RadioEmblema.Audio.Streaming;

/// <summary>
/// Decodificadores de audio escritos en C# (sin librerías nativas): MP3 con NLayer y AAC con SharpJaad.
/// </summary>
/// <remarks>
/// <para><b>Para qué sirven:</b> en Linux no hay un decodificador del sistema garantizado, así que son el camino
/// principal; en Windows y Android son la alternativa cuando Media Foundation o MediaCodec no pueden abrir el formato
/// (ediciones «N» de Windows sin Media Feature Pack, códecs deshabilitados, etc.).</para>
/// <para><b>Hilos:</b> como todo <see cref="IAudioDecoder"/>, se usan desde el único hilo trabajador del streaming.</para>
/// <para><b>Memoria:</b> los búferes de entrada y salida son fijos. Las librerías de terceros pueden asignar memoria
/// por trama; ocurre en el hilo trabajador de red, nunca en el hilo de audio.</para>
/// </remarks>
public static class ManagedAudioDecoders
{
    /// <summary>Indica si hay decodificador en C# para el códec.</summary>
    /// <param name="codec">Códec.</param>
    /// <returns><c>true</c> para MP3 y AAC (ADTS).</returns>
    public static bool Supports(StreamCodec codec) => codec is StreamCodec.Mp3 or StreamCodec.Aac;

    /// <summary>Crea el decodificador en C# del códec.</summary>
    /// <param name="codec">MP3 o AAC.</param>
    /// <param name="sampleRate">Frecuencia de muestreo anunciada por la cabecera.</param>
    /// <param name="channels">Canales anunciados.</param>
    /// <returns>Decodificador listo.</returns>
    /// <exception cref="RadioEmblemaException">Si el códec no es MP3 ni AAC.</exception>
    public static IAudioDecoder Create(StreamCodec codec, int sampleRate, int channels) => codec switch
    {
        StreamCodec.Mp3 => new ManagedMp3Decoder(sampleRate, channels),
        StreamCodec.Aac => new ManagedAacDecoder(sampleRate, channels),
        _ => throw new RadioEmblemaException(ErrorCode.FormatoNoSoportado, "Este formato de audio (Ogg Vorbis/Opus) no se puede reproducir en este sistema."),
    };
}

/// <summary>Decodificador MP3 (MPEG-1/2/2.5 capas II y III) sobre NLayer, trama a trama.</summary>
/// <remarks>
/// Recibe tramas completas (las entrega <see cref="CompressedFrameSplitter"/>) y produce PCM de coma flotante
/// entrelazado. La reserva de bits de la capa III la conserva NLayer entre tramas; tras un corte, las primeras tramas
/// pueden salir en silencio hasta que se rellena.
/// </remarks>
public sealed class ManagedMp3Decoder : IAudioDecoder
{
    /// <summary>Tramas seguidas con error a partir de las cuales el flujo se considera ilegible.</summary>
    private const int MaxConsecutiveErrors = 50;

    private readonly MpegFrameDecoder _decoder = new();
    private readonly FrameView _frame = new();
    private readonly float[] _pcm = new float[1152 * 2];
    private int _pcmCount;
    private int _pcmOffset;
    private int _errors;
    private bool _disposed;

    /// <summary>Crea el decodificador.</summary>
    /// <param name="sampleRate">Frecuencia inicial (se corrige con cada trama).</param>
    /// <param name="channels">Canales iniciales.</param>
    public ManagedMp3Decoder(int sampleRate, int channels)
    {
        OutputFormat = new PcmFormat(sampleRate, Math.Clamp(channels, 1, 2));
    }

    /// <inheritdoc />
    public PcmFormat OutputFormat { get; private set; }

    /// <inheritdoc />
    /// <exception cref="RadioEmblemaException">Si demasiadas tramas seguidas son ilegibles.</exception>
    public bool SubmitFrame(ReadOnlySpan<byte> accessUnit, long presentationTimeUs)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_pcmOffset < _pcmCount)
        {
            return false; // Aún queda audio de la trama anterior por recoger.
        }

        _pcmCount = 0;
        _pcmOffset = 0;
        if (!_frame.Load(accessUnit))
        {
            return true; // Trama inválida: se descarta.
        }

        try
        {
            _pcmCount = Math.Clamp(_decoder.DecodeFrame(_frame, _pcm.AsSpan()), 0, _pcm.Length);
            OutputFormat = new PcmFormat(_frame.SampleRate, _frame.ChannelMode == MpegChannelMode.Mono ? 1 : 2);
            _errors = 0;
        }
        catch (Exception ex) when (ex is System.IO.EndOfStreamException or System.IO.InvalidDataException or IndexOutOfRangeException or ArgumentException or InvalidOperationException or NullReferenceException)
        {
            // Trama corrupta: se reinicia el estado (reserva de bits) y se continúa con la siguiente.
            _decoder.Reset();
            if (++_errors > MaxConsecutiveErrors)
            {
                throw new RadioEmblemaException(ErrorCode.FormatoNoSoportado, "El flujo MP3 de la emisora no se puede decodificar.", ex);
            }
        }

        return true;
    }

    /// <inheritdoc />
    public int DrainPcm(Span<float> destination)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int count = Math.Min(_pcmCount - _pcmOffset, destination.Length);
        if (OutputFormat.Channels == 2)
        {
            count &= ~1;
        }

        if (count <= 0)
        {
            return 0;
        }

        _pcm.AsSpan(_pcmOffset, count).CopyTo(destination);
        _pcmOffset += count;
        return count;
    }

    /// <inheritdoc />
    public void Flush()
    {
        _pcmCount = 0;
        _pcmOffset = 0;
        _decoder.Reset();
    }

    /// <inheritdoc />
    public void Dispose() => _disposed = true;

    /// <summary>Vista de una trama MP3 en memoria con el lector de bits que pide NLayer.</summary>
    private sealed class FrameView : IMpegFrame
    {
        private static readonly int[] RatesV1 = { 44_100, 48_000, 32_000 };
        private static readonly int[] BitratesV1L2 = { 0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384 };
        private static readonly int[] BitratesV1L3 = { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 };
        private static readonly int[] BitratesV2 = { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 };

        private readonly byte[] _data = new byte[4096];
        private int _length;
        private int _readOffset;
        private int _bitsRead;
        private ulong _bitBucket;

        public int SampleRate { get; private set; }

        public int SampleRateIndex { get; private set; }

        public int FrameLength => _length;

        public int BitRate { get; private set; }

        public MpegVersion Version { get; private set; }

        public MpegLayer Layer { get; private set; }

        public MpegChannelMode ChannelMode { get; private set; }

        public int ChannelModeExtension { get; private set; }

        public int SampleCount => Layer == MpegLayer.LayerIII && Version != MpegVersion.Version1 ? 576 : 1152;

        public int BitRateIndex { get; private set; }

        public bool IsCopyrighted { get; private set; }

        public bool HasCrc { get; private set; }

        public bool IsCorrupted => false;

        /// <summary>Copia la trama y analiza su cabecera.</summary>
        /// <param name="frame">Trama completa, con los 4 bytes de cabecera.</param>
        /// <returns><c>false</c> si no es una trama de capa II o III válida.</returns>
        public bool Load(ReadOnlySpan<byte> frame)
        {
            if (frame.Length < 24 || frame.Length > _data.Length || frame[0] != 0xFF || (frame[1] & 0xE0) != 0xE0)
            {
                return false;
            }

            int version = (frame[1] >> 3) & 0x03;
            int layer = (frame[1] >> 1) & 0x03;
            int bitrateIndex = (frame[2] >> 4) & 0x0F;
            int rateIndex = (frame[2] >> 2) & 0x03;
            if (version == 1 || layer is 0 or 3 || bitrateIndex is 0 or 15 || rateIndex == 3)
            {
                return false;
            }

            Version = version == 3 ? MpegVersion.Version1 : version == 2 ? MpegVersion.Version2 : MpegVersion.Version25;
            Layer = layer == 1 ? MpegLayer.LayerIII : MpegLayer.LayerII;
            HasCrc = (frame[1] & 0x01) == 0;
            BitRateIndex = bitrateIndex;
            SampleRateIndex = rateIndex;
            SampleRate = RatesV1[rateIndex] >> (version == 3 ? 0 : version == 2 ? 1 : 2);
            BitRate = 1000 * (version == 3 ? (layer == 1 ? BitratesV1L3 : BitratesV1L2) : BitratesV2)[bitrateIndex];
            ChannelMode = (MpegChannelMode)((frame[3] >> 6) & 0x03);
            ChannelModeExtension = (frame[3] >> 4) & 0x03;
            IsCopyrighted = (frame[3] & 0x08) != 0;
            frame.CopyTo(_data);
            _length = frame.Length;
            Reset();
            return true;
        }

        public void Reset()
        {
            _readOffset = 4 + (HasCrc ? 2 : 0);
            _bitBucket = 0UL;
            _bitsRead = 0;
        }

        public int ReadBits(int bitCount)
        {
            if (bitCount is < 1 or > 32)
            {
                throw new ArgumentOutOfRangeException(nameof(bitCount));
            }

            while (_bitsRead < bitCount)
            {
                if (_readOffset >= _length)
                {
                    throw new System.IO.EndOfStreamException();
                }

                _bitBucket = (_bitBucket << 8) | _data[_readOffset++];
                _bitsRead += 8;
            }

            int value = (int)((_bitBucket >> (_bitsRead - bitCount)) & ((1UL << bitCount) - 1));
            _bitsRead -= bitCount;
            return value;
        }
    }
}

/// <summary>Decodificador AAC (LC y HE-AAC con SBR/PS) sobre SharpJaad para tramas ADTS.</summary>
/// <remarks>
/// Construye el <c>AudioSpecificConfig</c> a partir de la cabecera ADTS y entrega a la librería el bloque AAC sin
/// cabecera. La frecuencia y los canales de salida se toman de cada trama decodificada (con SBR, el doble de la
/// frecuencia anunciada). Si hay más de dos canales, se conservan los dos primeros.
/// </remarks>
public sealed class ManagedAacDecoder : IAudioDecoder
{
    private const int MaxConsecutiveErrors = 50;

    private readonly SampleBuffer _buffer = new();
    private readonly byte[] _frame = new byte[8192];
    private float[] _pcm = new float[2048 * 2];
    private Decoder? _decoder;
    private int _configKey = -1;
    private int _pcmCount;
    private int _pcmOffset;
    private int _errors;
    private bool _disposed;

    /// <summary>Crea el decodificador.</summary>
    /// <param name="sampleRate">Frecuencia inicial (se corrige con cada trama).</param>
    /// <param name="channels">Canales iniciales.</param>
    public ManagedAacDecoder(int sampleRate, int channels)
    {
        OutputFormat = new PcmFormat(sampleRate, Math.Clamp(channels, 1, 2));
        _buffer.SetBigEndian(false);
    }

    /// <inheritdoc />
    public PcmFormat OutputFormat { get; private set; }

    /// <inheritdoc />
    /// <exception cref="RadioEmblemaException">Si demasiadas tramas seguidas son ilegibles.</exception>
    public bool SubmitFrame(ReadOnlySpan<byte> accessUnit, long presentationTimeUs)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_pcmOffset < _pcmCount)
        {
            return false;
        }

        _pcmCount = 0;
        _pcmOffset = 0;
        if (accessUnit.Length < 9 || accessUnit[0] != 0xFF || (accessUnit[1] & 0xF6) != 0xF0)
        {
            return true;
        }

        int headerLength = (accessUnit[1] & 0x01) == 1 ? 7 : 9;
        int objectType = ((accessUnit[2] >> 6) & 0x03) + 1;
        int rateIndex = (accessUnit[2] >> 2) & 0x0F;
        int channelConfig = ((accessUnit[2] & 0x01) << 2) | ((accessUnit[3] >> 6) & 0x03);
        int payload = accessUnit.Length - headerLength;
        if (payload <= 0 || payload > _frame.Length || rateIndex > 12)
        {
            return true;
        }

        try
        {
            int key = (objectType << 8) | (rateIndex << 4) | channelConfig;
            if (_decoder is null || key != _configKey)
            {
                // AudioSpecificConfig de 2 bytes: tipo de objeto (5 bits), índice de frecuencia (4) y canales (4).
                byte[] config =
                {
                    (byte)((objectType << 3) | (rateIndex >> 1)),
                    (byte)(((rateIndex & 0x01) << 7) | (channelConfig << 3)),
                };
                _decoder = new Decoder(config);
                _configKey = key;
            }

            accessUnit[headerLength..].CopyTo(_frame);
            _decoder.DecodeFrame(_frame, 0, payload, _buffer);
            Collect();
            _errors = 0;
        }
        catch (Exception ex) when (ex is not (RadioEmblemaException or OutOfMemoryException))
        {
            // Trama corrupta o perfil no soportado: se reconstruye el decodificador y se continúa.
            _decoder = null;
            _pcmCount = 0;
            if (++_errors > MaxConsecutiveErrors)
            {
                throw new RadioEmblemaException(ErrorCode.FormatoNoSoportado, "El flujo AAC de la emisora no se puede decodificar.", ex);
            }
        }

        return true;
    }

    /// <inheritdoc />
    public int DrainPcm(Span<float> destination)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int count = Math.Min(_pcmCount - _pcmOffset, destination.Length);
        if (OutputFormat.Channels == 2)
        {
            count &= ~1;
        }

        if (count <= 0)
        {
            return 0;
        }

        _pcm.AsSpan(_pcmOffset, count).CopyTo(destination);
        _pcmOffset += count;
        return count;
    }

    /// <inheritdoc />
    public void Flush()
    {
        _pcmCount = 0;
        _pcmOffset = 0;
        _decoder = null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _disposed = true;
        _decoder = null;
    }

    /// <summary>Convierte el PCM de 16 bits de la librería a coma flotante, con dos canales como máximo.</summary>
    private void Collect()
    {
        byte[]? data = _buffer.Data;
        int channels = _buffer.Channels;
        int bytesPerSample = _buffer.BitsPerSample / 8;
        if (data is null || channels < 1 || bytesPerSample != 2 || _buffer.SampleRate < 8_000)
        {
            return;
        }

        int frames = data.Length / (channels * 2);
        int outChannels = Math.Min(channels, 2);
        if (_pcm.Length < frames * outChannels)
        {
            _pcm = new float[frames * outChannels];
        }

        ReadOnlySpan<byte> source = data;
        int written = 0;
        for (int f = 0; f < frames; f++)
        {
            int offset = f * channels * 2;
            for (int c = 0; c < outChannels; c++)
            {
                short sample = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(source.Slice(offset + (c * 2), 2));
                _pcm[written++] = sample * (1f / 32768f);
            }
        }

        _pcmCount = written;
        OutputFormat = new PcmFormat(_buffer.SampleRate, outChannels);
    }
}
