using System;
using System.Runtime.InteropServices;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Audio.Streaming;

/// <summary>
/// Decodificador de audio basado en <c>AMediaCodec</c> (NDK de Android, <c>libmediandk.so</c>).
/// Cubre MP3, AAC (ADTS), Vorbis y Opus con los decodificadores del sistema (muchos acelerados por hardware).
/// </summary>
/// <remarks>
/// <para>Se invoca por P/Invoke, sin JNI, desde el hilo de red: funciona con el bucle de Godot detenido.</para>
/// <para>Zero-GC en estado estable: los búferes de entrada/salida son memoria nativa del códec y se copian a
/// <see cref="Span{T}"/>. Si un búfer de salida no cabe en el destino, se conserva y se continúa en la
/// siguiente llamada a <see cref="DrainPcm"/>.</para>
/// <para>Liberación determinista con <see cref="Dispose"/> (detiene y destruye el códec nativo).</para>
/// </remarks>
public sealed unsafe class MediaCodecDecoder : IAudioDecoder
{
    private const string Lib = "libmediandk.so";
    private const int InfoTryAgainLater = -1;
    private const int InfoOutputFormatChanged = -2;
    private const int InfoOutputBuffersChanged = -3;
    private const int EncodingPcm16 = 2;
    private const int EncodingPcmFloat = 4;

    private nint _codec;
    private int _encoding = EncodingPcm16;
    private int _pendingIndex = -1;
    private nint _pendingData;
    private int _pendingSize;
    private int _pendingOffset;
    private bool _disposed;

    private MediaCodecDecoder(nint codec, PcmFormat initialFormat)
    {
        _codec = codec;
        OutputFormat = initialFormat;
    }

    /// <inheritdoc />
    public PcmFormat OutputFormat { get; private set; }

    /// <summary>
    /// Crea y arranca un decodificador del sistema.
    /// </summary>
    /// <param name="codec">Códec del flujo.</param>
    /// <param name="sampleRate">Frecuencia de muestreo declarada en la cabecera.</param>
    /// <param name="channels">Canales declarados.</param>
    /// <param name="csd0">Datos de configuración 0 (Vorbis: identificación; Opus: OpusHead); vacío si no aplica.</param>
    /// <param name="csd1">Datos de configuración 1 (Vorbis: setup); vacío si no aplica.</param>
    /// <param name="opusPreSkip">Pre-skip de Opus en muestras a 48 kHz.</param>
    /// <returns>El decodificador listo.</returns>
    /// <exception cref="RadioEmblemaException">Si el sistema no dispone del decodificador.</exception>
    public static MediaCodecDecoder Create(StreamCodec codec, int sampleRate, int channels, ReadOnlySpan<byte> csd0, ReadOnlySpan<byte> csd1, int opusPreSkip = 0)
    {
        if (!OperatingSystem.IsAndroid())
        {
            throw new RadioEmblemaException(ErrorCode.FormatoNoSoportado, "La decodificación de audio por Internet requiere Android (MediaCodec).");
        }

        return CreateCore(codec, sampleRate, channels, csd0, csd1, opusPreSkip);
    }

    /// <summary>
    /// Crea el decodificador sin comprobar la plataforma. Separado de <see cref="Create"/> para poder probarlo con
    /// AddressSanitizer contra un <c>libmediandk</c> simulado (véase <c>tests/Laboratorio/sanitizadores.sh</c>).
    /// </summary>
    internal static MediaCodecDecoder CreateCore(StreamCodec codec, int sampleRate, int channels, ReadOnlySpan<byte> csd0, ReadOnlySpan<byte> csd1, int opusPreSkip = 0)
    {
        ReadOnlySpan<byte> mime = codec switch
        {
            StreamCodec.Mp3 => "audio/mpeg\0"u8,
            StreamCodec.Aac => "audio/mp4a-latm\0"u8,
            StreamCodec.Ogg when csd1.Length > 0 => "audio/vorbis\0"u8,
            StreamCodec.Ogg => "audio/opus\0"u8,
            _ => throw new RadioEmblemaException(ErrorCode.FormatoNoSoportado, "Formato de audio no soportado."),
        };

        nint handle;
        fixed (byte* m = mime)
        {
            handle = AMediaCodec_createDecoderByType(m);
        }

        if (handle == 0)
        {
            throw new RadioEmblemaException(ErrorCode.FormatoNoSoportado, "El dispositivo no tiene decodificador para este formato de audio.");
        }

        nint format = AMediaFormat_new();
        try
        {
            fixed (byte* m = mime)
            fixed (byte* kMime = "mime\0"u8)
            fixed (byte* kRate = "sample-rate\0"u8)
            fixed (byte* kChannels = "channel-count\0"u8)
            fixed (byte* kAdts = "is-adts\0"u8)
            fixed (byte* kPcm = "pcm-encoding\0"u8)
            {
                AMediaFormat_setString(format, kMime, m);
                AMediaFormat_setInt32(format, kRate, sampleRate);
                AMediaFormat_setInt32(format, kChannels, channels);
                AMediaFormat_setInt32(format, kPcm, EncodingPcmFloat);
                if (codec == StreamCodec.Aac)
                {
                    AMediaFormat_setInt32(format, kAdts, 1);
                }
            }

            if (!csd0.IsEmpty)
            {
                SetBuffer(format, "csd-0\0"u8, csd0);
            }

            if (!csd1.IsEmpty)
            {
                SetBuffer(format, "csd-1\0"u8, csd1);
            }
            else if (codec == StreamCodec.Ogg)
            {
                // Opus: csd-1 = pre-skip en ns, csd-2 = pre-roll de búsqueda en ns (80 ms), ambos int64 LE.
                Span<byte> value = stackalloc byte[8];
                BitConverter.TryWriteBytes(value, (long)opusPreSkip * 1_000_000_000L / 48_000L);
                SetBuffer(format, "csd-1\0"u8, value);
                BitConverter.TryWriteBytes(value, 80_000_000L);
                SetBuffer(format, "csd-2\0"u8, value);
            }

            int status = AMediaCodec_configure(handle, format, 0, 0, 0);
            if (status != 0 || AMediaCodec_start(handle) != 0)
            {
                AMediaCodec_delete(handle);
                throw new RadioEmblemaException(ErrorCode.FormatoNoSoportado, $"No se pudo configurar el decodificador de audio (código {status}).");
            }
        }
        finally
        {
            AMediaFormat_delete(format);
        }

        return new MediaCodecDecoder(handle, new PcmFormat(codec == StreamCodec.Ogg && csd1.IsEmpty ? 48_000 : sampleRate, channels));
    }

    /// <inheritdoc />
    public bool SubmitFrame(ReadOnlySpan<byte> accessUnit, long presentationTimeUs)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        nint index = AMediaCodec_dequeueInputBuffer(_codec, 2_000);
        if (index < 0)
        {
            return false;
        }

        nuint capacity;
        byte* buffer = AMediaCodec_getInputBuffer(_codec, (nuint)index, &capacity);
        if (buffer == null)
        {
            // El códec entró en estado de error: devolver el búfer vacío y descartar la trama en vez de escribir
            // en un puntero nulo (cierre inmediato de la app). El vigilante de la fuente reconstruirá la cadena.
            AMediaCodec_queueInputBuffer(_codec, (nuint)index, 0, 0, 0, 0);
            return true;
        }

        int size = (int)Math.Min((nuint)accessUnit.Length, capacity);
        accessUnit[..size].CopyTo(new Span<byte>(buffer, size));
        AMediaCodec_queueInputBuffer(_codec, (nuint)index, 0, (nuint)size, (ulong)Math.Max(0, presentationTimeUs), 0);
        return true;
    }

    /// <inheritdoc />
    public int DrainPcm(Span<float> destination)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int written = 0;
        while (written < destination.Length)
        {
            if (_pendingIndex < 0 && !DequeueOutput())
            {
                break;
            }

            int bytesPerSample = _encoding == EncodingPcmFloat ? 4 : 2;
            int samplesLeft = (_pendingSize - _pendingOffset) / bytesPerSample;
            int count = Math.Min(samplesLeft, destination.Length - written);
            byte* src = (byte*)_pendingData + _pendingOffset;
            if (_encoding == EncodingPcmFloat)
            {
                new ReadOnlySpan<float>(src, count).CopyTo(destination.Slice(written, count));
            }
            else
            {
                DspMath.ConvertInt16ToFloat(new ReadOnlySpan<short>(src, count), destination.Slice(written, count));
            }

            written += count;
            _pendingOffset += count * bytesPerSample;
            if (_pendingOffset >= _pendingSize)
            {
                AMediaCodec_releaseOutputBuffer(_codec, (nuint)_pendingIndex, 0);
                _pendingIndex = -1;
            }
        }

        return written;
    }

    /// <inheritdoc />
    public void Flush()
    {
        if (_disposed)
        {
            return;
        }

        ReleasePending();
        AMediaCodec_flush(_codec);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ReleasePending();
        nint codec = _codec;
        _codec = 0;
        if (codec != 0)
        {
            AMediaCodec_stop(codec);
            AMediaCodec_delete(codec);
        }
    }

    private bool DequeueOutput()
    {
        while (true)
        {
            BufferInfo info;
            nint index = AMediaCodec_dequeueOutputBuffer(_codec, &info, 0);
            if (index == InfoTryAgainLater)
            {
                return false;
            }

            if (index == InfoOutputFormatChanged)
            {
                ReadOutputFormat();
                continue;
            }

            if (index == InfoOutputBuffersChanged)
            {
                continue;
            }

            if (index < 0)
            {
                return false;
            }

            nuint capacity;
            byte* data = AMediaCodec_getOutputBuffer(_codec, (nuint)index, &capacity);

            // Solo muestras enteras y dentro del búfer: con un trozo de muestra al final, DrainPcm no avanzaría nunca.
            long usable = Math.Min(info.Size, (long)capacity - info.Offset);
            usable -= usable % (_encoding == EncodingPcmFloat ? 4 : 2);
            if (data == null || info.Offset < 0 || usable <= 0)
            {
                AMediaCodec_releaseOutputBuffer(_codec, (nuint)index, 0);
                continue;
            }

            _pendingIndex = (int)index;
            _pendingData = (nint)(data + info.Offset);
            _pendingSize = (int)usable;
            _pendingOffset = 0;
            return true;
        }
    }

    private void ReadOutputFormat()
    {
        nint format = AMediaCodec_getOutputFormat(_codec);
        if (format == 0)
        {
            return;
        }

        try
        {
            int rate = OutputFormat.SampleRate;
            int channels = OutputFormat.Channels;
            int encoding = EncodingPcm16;
            fixed (byte* kRate = "sample-rate\0"u8)
            fixed (byte* kChannels = "channel-count\0"u8)
            fixed (byte* kPcm = "pcm-encoding\0"u8)
            {
                AMediaFormat_getInt32(format, kRate, &rate);
                AMediaFormat_getInt32(format, kChannels, &channels);
                AMediaFormat_getInt32(format, kPcm, &encoding);
            }

            _encoding = encoding == EncodingPcmFloat ? EncodingPcmFloat : EncodingPcm16;
            OutputFormat = new PcmFormat(rate, channels);
        }
        finally
        {
            AMediaFormat_delete(format);
        }
    }

    private void ReleasePending()
    {
        if (_pendingIndex >= 0 && _codec != 0)
        {
            AMediaCodec_releaseOutputBuffer(_codec, (nuint)_pendingIndex, 0);
        }

        _pendingIndex = -1;
    }

    private static void SetBuffer(nint format, ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
    {
        fixed (byte* k = key)
        fixed (byte* v = value)
        {
            AMediaFormat_setBuffer(format, k, v, (nuint)value.Length);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BufferInfo
    {
        public int Offset;
        public int Size;
        public long PresentationTimeUs;
        public uint Flags;
    }

    [DllImport(Lib)]
    private static extern nint AMediaCodec_createDecoderByType(byte* mime);

    [DllImport(Lib)]
    private static extern int AMediaCodec_configure(nint codec, nint format, nint surface, nint crypto, uint flags);

    [DllImport(Lib)]
    private static extern int AMediaCodec_start(nint codec);

    [DllImport(Lib)]
    private static extern int AMediaCodec_stop(nint codec);

    [DllImport(Lib)]
    private static extern int AMediaCodec_flush(nint codec);

    [DllImport(Lib)]
    private static extern int AMediaCodec_delete(nint codec);

    [DllImport(Lib)]
    private static extern nint AMediaCodec_dequeueInputBuffer(nint codec, long timeoutUs);

    [DllImport(Lib)]
    private static extern byte* AMediaCodec_getInputBuffer(nint codec, nuint index, nuint* outSize);

    [DllImport(Lib)]
    private static extern int AMediaCodec_queueInputBuffer(nint codec, nuint index, nint offset, nuint size, ulong time, uint flags);

    [DllImport(Lib)]
    private static extern nint AMediaCodec_dequeueOutputBuffer(nint codec, BufferInfo* info, long timeoutUs);

    [DllImport(Lib)]
    private static extern byte* AMediaCodec_getOutputBuffer(nint codec, nuint index, nuint* outSize);

    [DllImport(Lib)]
    private static extern int AMediaCodec_releaseOutputBuffer(nint codec, nuint index, byte render);

    [DllImport(Lib)]
    private static extern nint AMediaCodec_getOutputFormat(nint codec);

    [DllImport(Lib)]
    private static extern nint AMediaFormat_new();

    [DllImport(Lib)]
    private static extern int AMediaFormat_delete(nint format);

    [DllImport(Lib)]
    private static extern void AMediaFormat_setString(nint format, byte* name, byte* value);

    [DllImport(Lib)]
    private static extern void AMediaFormat_setInt32(nint format, byte* name, int value);

    [DllImport(Lib)]
    private static extern void AMediaFormat_setBuffer(nint format, byte* name, byte* data, nuint size);

    [DllImport(Lib)]
    private static extern byte AMediaFormat_getInt32(nint format, byte* name, int* value);
}
