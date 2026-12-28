using System;
using System.Runtime.InteropServices;
using System.Threading;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Audio.Streaming;

/// <summary>
/// Decodificador de audio para Windows basado en los transformadores (MFT) de Media Foundation del sistema.
/// Cubre MP3 y AAC (ADTS, incluido HE-AAC implícito), que son los formatos de la inmensa mayoría de emisoras.
/// </summary>
/// <remarks>
/// <para><b>Interoperabilidad:</b> las interfaces COM (<c>IMFTransform</c>, <c>IMFAttributes</c>, <c>IMFSample</c>,
/// <c>IMFMediaBuffer</c>, <c>IMFActivate</c>) se invocan directamente a través de su tabla virtual con punteros a
/// función no administrados. No se usa el marshalling COM del runtime: no hay envoltorios RCW, ni finalizadores,
/// ni dependencia del apartamento del hilo (los decodificadores MP3/AAC de Windows son de subprocesamiento libre).</para>
/// <para><b>Memoria:</b> el búfer PCM intermedio y la muestra de salida se reservan una sola vez en
/// <see cref="Create"/>. Cada trama de entrada usa una muestra nativa (<c>MFCreateSample</c>) que se libera en
/// cuanto el transformador la consume: no se genera basura administrada en estado estable (Zero-GC).</para>
/// <para><b>Ogg Vorbis/Opus:</b> Windows no incluye esos decodificadores de serie; se lanza
/// <see cref="ErrorCode.FormatoNoSoportado"/> y <see cref="InternetRadioSource"/> prueba el siguiente flujo de la emisora.</para>
/// <para><b>Liberación:</b> <see cref="Dispose"/> libera todos los objetos COM y equilibra <c>MFStartup</c>/<c>MFShutdown</c>.
/// La instancia no es segura para varios hilos a la vez (la usa solo el trabajador de la fuente).</para>
/// </remarks>
public sealed unsafe class MediaFoundationDecoder : IAudioDecoder
{
    private const string MfPlat = "mfplat.dll";
    private const string Ole32 = "ole32.dll";

    private const uint MfVersion = 0x0002_0070;
    private const uint MfStartupLite = 1;
    private const uint MftEnumFlags = 0x01 | 0x10 | 0x40; // SYNCMFT | LOCALMFT | SORTANDFILTER

    private const uint MessageCommandFlush = 0x0000_0000;
    private const uint MessageNotifyBeginStreaming = 0x1000_0000;
    private const uint MessageNotifyEndStreaming = 0x1000_0001;
    private const uint MessageNotifyStartOfStream = 0x1000_0003;

    private const uint OutputProvidesSamples = 0x100;
    private const uint OutputCanProvideSamples = 0x200;

    private const int HrNotAccepting = unchecked((int)0xC00D36B5);
    private const int HrNeedMoreInput = unchecked((int)0xC00D6D72);
    private const int HrStreamChange = unchecked((int)0xC00D6D61);
    private const int HrNoMoreTypes = unchecked((int)0xC00D36B9);

    private const int MinOutputBytes = 64 * 1024;

    // IUnknown / IMFAttributes / IMFTransform / IMFSample / IMFMediaBuffer / IMFActivate: posiciones en la vtable.
    private const int SlotRelease = 2;
    private const int SlotAttrGetUInt32 = 7;
    private const int SlotAttrGetGuid = 10;
    private const int SlotAttrSetUInt32 = 21;
    private const int SlotAttrSetGuid = 24;
    private const int SlotAttrSetBlob = 26;
    private const int SlotTransformGetOutputStreamInfo = 7;
    private const int SlotTransformGetOutputAvailableType = 14;
    private const int SlotTransformSetInputType = 15;
    private const int SlotTransformSetOutputType = 16;
    private const int SlotTransformProcessMessage = 23;
    private const int SlotTransformProcessInput = 24;
    private const int SlotTransformProcessOutput = 25;
    private const int SlotSampleSetSampleTime = 36;
    private const int SlotSampleAddBuffer = 42;
    private const int SlotBufferLock = 3;
    private const int SlotBufferUnlock = 4;
    private const int SlotBufferSetCurrentLength = 6;
    private const int SlotActivateActivateObject = 33;

    private static readonly Guid CategoryAudioDecoder = new("9ea73fb4-ef7a-4559-8d5d-719d8f0426c7");
    private static readonly Guid MajorTypeAudio = new("73647561-0000-0010-8000-00aa00389b71");
    private static readonly Guid SubtypeMp3 = new("00000055-0000-0010-8000-00aa00389b71");
    private static readonly Guid SubtypeAac = new("00001610-0000-0010-8000-00aa00389b71");
    private static readonly Guid SubtypeFloat = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly Guid SubtypePcm = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid KeyMajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid KeySubtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid KeyChannels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    private static readonly Guid KeySampleRate = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    private static readonly Guid KeyBitsPerSample = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    private static readonly Guid KeyBlockAlignment = new("322de230-9eeb-43bd-ab7a-ff412251541d");
    private static readonly Guid KeyAvgBytesPerSecond = new("1aab75c8-cfef-451c-ab95-ac034b8e1731");
    private static readonly Guid KeyAacPayloadType = new("bfbabe79-7434-4d1c-94f0-72a3b9e17188");
    private static readonly Guid KeyUserData = new("b6bc765f-4c3b-40a4-bd51-2535b66fe09d");
    private static readonly Guid IidTransform = new("bf94c121-5b05-4e6f-8000-ba598961414d");
    private static readonly Guid ClsidMp3Decoder = new("bbeea841-0a63-4f52-a7ab-a9b3a84ed38a");
    private static readonly Guid ClsidAacDecoder = new("32d186a7-218f-4c75-8876-dd77273a8999");
    private const uint CoInitMultithreaded = 0;
    private const int RpcEChangedMode = unchecked((int)0x80010106);
    private const uint ClsctxInprocServer = 1;

    private static readonly int[] AacSampleRates =
        [96_000, 88_200, 64_000, 48_000, 44_100, 32_000, 24_000, 22_050, 16_000, 12_000, 11_025, 8_000, 7_350];

    private nint _transform;
    private nint _outSample;
    private nint _outBuffer;
    private readonly int _outCapacity;
    private readonly int _declaredChannels;
    private bool _outputIsFloat;
    private float[] _pending;
    private int _pendingCount;
    private int _pendingOffset;
    private bool _disposed;

    private MediaFoundationDecoder(nint transform, nint outSample, nint outBuffer, int outCapacity, int declaredChannels, PcmFormat format, bool outputIsFloat)
    {
        _transform = transform;
        _outSample = outSample;
        _outBuffer = outBuffer;
        _outCapacity = outCapacity;
        _declaredChannels = declaredChannels;
        _outputIsFloat = outputIsFloat;
        _pending = new float[outCapacity / sizeof(short)];
        OutputFormat = format;
    }

    /// <inheritdoc />
    public PcmFormat OutputFormat { get; private set; }

    /// <summary>
    /// Crea y prepara un decodificador del sistema (misma firma que <see cref="AudioDecoderFactory"/>).
    /// </summary>
    /// <param name="codec">Códec del flujo (solo <see cref="StreamCodec.Mp3"/> y <see cref="StreamCodec.Aac"/>).</param>
    /// <param name="sampleRate">Frecuencia de muestreo declarada en la cabecera de la primera trama.</param>
    /// <param name="channels">Canales declarados (1 o 2).</param>
    /// <param name="csd0">No se usa (Ogg no está soportado en Windows).</param>
    /// <param name="csd1">No se usa.</param>
    /// <param name="preSkip">No se usa.</param>
    /// <returns>El decodificador listo para recibir tramas.</returns>
    /// <exception cref="RadioEmblemaException">Con <see cref="ErrorCode.FormatoNoSoportado"/> si el sistema no es
    /// Windows, el formato no está disponible o Media Foundation rechaza la configuración.</exception>
    public static MediaFoundationDecoder Create(StreamCodec codec, int sampleRate, int channels, ReadOnlySpan<byte> csd0, ReadOnlySpan<byte> csd1, int preSkip = 0)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new RadioEmblemaException(ErrorCode.FormatoNoSoportado, "Media Foundation solo está disponible en Windows.");
        }

        if (codec is not (StreamCodec.Mp3 or StreamCodec.Aac))
        {
            throw new RadioEmblemaException(ErrorCode.FormatoNoSoportado, "Windows no incluye decodificador para este formato de audio (Ogg).");
        }

        if (sampleRate is < 8_000 or > 96_000 || channels is < 1 or > 2)
        {
            throw new RadioEmblemaException(ErrorCode.FormatoNoSoportado, $"Parámetros de audio no válidos ({sampleRate} Hz, {channels} canales).");
        }

        EnsureMultithreadedApartment();

        // COM explícito en este hilo durante la creación (Create es síncrono: se equilibra en el mismo hilo).
        // Si el hilo ya es de apartamento único (STA), los transformadores se crean en un hilo MTA propio: usarlos
        // desde otro apartamento exigiría un proxy que IMFTransform no tiene (E_NOINTERFACE).
        int com = CoInitializeEx(null, CoInitMultithreaded);
        if (com == RpcEChangedMode)
        {
            return CreateOnMtaThread(codec, sampleRate, channels);
        }

        try
        {
            return CreateCore(codec, sampleRate, channels);
        }
        finally
        {
            if (com >= 0)
            {
                CoUninitialize();
            }
        }
    }

    private static MediaFoundationDecoder CreateOnMtaThread(StreamCodec codec, int sampleRate, int channels)
    {
        MediaFoundationDecoder? result = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            int com = CoInitializeEx(null, CoInitMultithreaded);
            try
            {
                result = CreateCore(codec, sampleRate, channels);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                if (com >= 0)
                {
                    CoUninitialize();
                }
            }
        }) { IsBackground = true, Name = "RadioEmblema-MF" };
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }

        return result!;
    }

    private static MediaFoundationDecoder CreateCore(StreamCodec codec, int sampleRate, int channels)
    {
        Check(MFStartup(MfVersion, MfStartupLite), "iniciar Media Foundation");
        bool handedOver = false;
        nint transform = 0;
        nint inputType = 0;
        nint outSample = 0;
        nint outBuffer = 0;
        try
        {
            Guid subtype = codec == StreamCodec.Mp3 ? SubtypeMp3 : SubtypeAac;
            transform = ActivateDecoder(subtype);

            // Los decodificadores de cada versión de Windows aceptan descripciones de entrada distintas: se prueba
            // primero la completa (con datos de configuración) y, si la rechaza, la mínima.
            int hr = -1;
            for (int variant = 0; variant < InputVariants; variant++)
            {
                Release(ref inputType);
                inputType = CreateInputType(codec, subtype, sampleRate, channels, variant);
                hr = Transform_SetType(transform, SlotTransformSetInputType, inputType);
                if (hr >= 0)
                {
                    break;
                }
            }

            Check(hr, "configurar la entrada del decodificador");
            (PcmFormat format, bool isFloat) = NegotiateOutput(transform, channels);

            MftOutputStreamInfo info;
            Check(Call(transform, SlotTransformGetOutputStreamInfo, 0u, &info), "consultar la salida del decodificador");
            int capacity = Math.Max(MinOutputBytes, (int)Math.Min(info.Size, 4u * 1024 * 1024));
            if ((info.Flags & (OutputProvidesSamples | OutputCanProvideSamples)) == OutputProvidesSamples)
            {
                throw new RadioEmblemaException(ErrorCode.FormatoNoSoportado, "El decodificador de Windows usa un modo de salida no soportado.");
            }

            Check(MFCreateSample(&outSample), "crear la muestra de salida");
            Check(MFCreateMemoryBuffer((uint)capacity, &outBuffer), "reservar el búfer de salida");
            Check(Call(outSample, SlotSampleAddBuffer, outBuffer), "preparar la muestra de salida");

            Check(Call(transform, SlotTransformProcessMessage, MessageNotifyBeginStreaming, (nuint)0), "iniciar la decodificación");
            Check(Call(transform, SlotTransformProcessMessage, MessageNotifyStartOfStream, (nuint)0), "iniciar la decodificación");

            var decoder = new MediaFoundationDecoder(transform, outSample, outBuffer, capacity, channels, format, isFloat);
            handedOver = true;
            transform = 0;
            outSample = 0;
            outBuffer = 0;
            return decoder;
        }
        finally
        {
            Release(ref inputType);
            Release(ref outBuffer);
            Release(ref outSample);
            Release(ref transform);
            if (!handedOver)
            {
                MFShutdown();
            }
        }
    }

    /// <summary>Indica si el decodificador del sistema está disponible para el códec dado en este equipo.</summary>
    /// <param name="codec">Códec.</param>
    /// <returns><c>true</c> si Media Foundation enumera un transformador para él.</returns>
    public static bool IsAvailable(StreamCodec codec)
    {
        if (!OperatingSystem.IsWindows() || codec is not (StreamCodec.Mp3 or StreamCodec.Aac))
        {
            return false;
        }

        EnsureMultithreadedApartment();
        if (MFStartup(MfVersion, MfStartupLite) < 0)
        {
            return false;
        }

        try
        {
            nint transform = ActivateDecoder(codec == StreamCodec.Mp3 ? SubtypeMp3 : SubtypeAac);
            Release(ref transform);
            return true;
        }
        catch (RadioEmblemaException)
        {
            return false;
        }
        finally
        {
            MFShutdown();
        }
    }

    /// <inheritdoc />
    public bool SubmitFrame(ReadOnlySpan<byte> accessUnit, long presentationTimeUs)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (accessUnit.IsEmpty)
        {
            return true;
        }

        nint sample = 0;
        nint buffer = 0;
        try
        {
            Check(MFCreateSample(&sample), "crear una muestra de entrada");
            Check(MFCreateMemoryBuffer((uint)accessUnit.Length, &buffer), "reservar una muestra de entrada");
            byte* data;
            uint max;
            uint current;
            Check(Call(buffer, SlotBufferLock, &data, &max, &current), "escribir la muestra de entrada");
            accessUnit.CopyTo(new Span<byte>(data, accessUnit.Length));
            Call(buffer, SlotBufferUnlock);
            Check(Call(buffer, SlotBufferSetCurrentLength, (uint)accessUnit.Length), "escribir la muestra de entrada");
            Check(Call(sample, SlotSampleAddBuffer, buffer), "preparar la muestra de entrada");
            Check(Call(sample, SlotSampleSetSampleTime, Math.Max(0, presentationTimeUs) * 10), "fechar la muestra de entrada");

            // Una trama dañada (HRESULT de error distinto de «lleno») se descarta sin tumbar la emisión.
            int hr = Call(_transform, SlotTransformProcessInput, 0u, sample, 0u);
            return hr != HrNotAccepting;
        }
        finally
        {
            Release(ref buffer);
            Release(ref sample);
        }
    }

    /// <inheritdoc />
    public int DrainPcm(Span<float> destination)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int written = 0;
        while (written < destination.Length)
        {
            if (_pendingOffset >= _pendingCount && !PullOutput())
            {
                break;
            }

            int count = Math.Min(_pendingCount - _pendingOffset, destination.Length - written);
            _pending.AsSpan(_pendingOffset, count).CopyTo(destination.Slice(written, count));
            _pendingOffset += count;
            written += count;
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

        _pendingCount = 0;
        _pendingOffset = 0;
        Call(_transform, SlotTransformProcessMessage, MessageCommandFlush, (nuint)0);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_transform != 0)
        {
            Call(_transform, SlotTransformProcessMessage, MessageNotifyEndStreaming, (nuint)0);
        }

        Release(ref _outBuffer);
        Release(ref _outSample);
        Release(ref _transform);
        MFShutdown();
    }

    /// <summary>
    /// Construye el <c>AudioSpecificConfig</c> (ISO 14496-3) de AAC-LC para una frecuencia y canales dados.
    /// </summary>
    /// <param name="sampleRate">Frecuencia de muestreo (debe estar en la tabla estándar).</param>
    /// <param name="channels">Configuración de canales (1–7).</param>
    /// <param name="destination">Destino de al menos 2 bytes.</param>
    /// <returns>Bytes escritos (2).</returns>
    /// <exception cref="RadioEmblemaException">Si la frecuencia no es una de las estándar de AAC.</exception>
    public static int WriteAacAudioSpecificConfig(int sampleRate, int channels, Span<byte> destination)
    {
        int index = Array.IndexOf(AacSampleRates, sampleRate);
        if (index < 0)
        {
            throw new RadioEmblemaException(ErrorCode.FormatoNoSoportado, $"Frecuencia AAC no estándar: {sampleRate} Hz.");
        }

        const int AacLc = 2;
        int bits = (AacLc << 11) | (index << 7) | ((channels & 0x0F) << 3);
        destination[0] = (byte)(bits >> 8);
        destination[1] = (byte)bits;
        return 2;
    }

    private bool PullOutput()
    {
        while (true)
        {
            Check(Call(_outBuffer, SlotBufferSetCurrentLength, 0u), "preparar la salida");
            MftOutputDataBuffer output = default;
            output.Sample = _outSample;
            uint status;
            int hr = Call(_transform, SlotTransformProcessOutput, 0u, 1u, &output, &status);
            if (output.Events != 0)
            {
                Release(ref output.Events);
            }

            if (hr == HrNeedMoreInput)
            {
                return false;
            }

            if (hr == HrStreamChange)
            {
                (PcmFormat format, bool isFloat) = NegotiateOutput(_transform, _declaredChannels);
                OutputFormat = format;
                _outputIsFloat = isFloat;
                continue;
            }

            Check(hr, "decodificar el audio");
            if (CopyOutputToPending())
            {
                return true;
            }
        }
    }

    private bool CopyOutputToPending()
    {
        byte* data;
        uint max;
        uint length;
        Check(Call(_outBuffer, SlotBufferLock, &data, &max, &length), "leer el audio decodificado");
        try
        {
            int bytes = (int)Math.Min(length, (uint)_outCapacity);
            if (_outputIsFloat)
            {
                int count = bytes / sizeof(float);
                new ReadOnlySpan<float>(data, count).CopyTo(_pending);
                _pendingCount = count;
            }
            else
            {
                int count = bytes / sizeof(short);
                DspMath.ConvertInt16ToFloat(new ReadOnlySpan<short>(data, count), _pending.AsSpan(0, count));
                _pendingCount = count;
            }

            _pendingOffset = 0;
            return _pendingCount > 0;
        }
        finally
        {
            Call(_outBuffer, SlotBufferUnlock);
        }
    }

    private static nint ActivateDecoder(Guid subtype)
    {
        // 1) El decodificador de Microsoft incluido en Windows, por su CLSID (de subprocesamiento libre).
        Guid clsid = subtype == SubtypeMp3 ? ClsidMp3Decoder : ClsidAacDecoder;
        Guid iid = IidTransform;
        nint transform = 0;
        int direct = CoCreateInstance(&clsid, 0, ClsctxInprocServer, &iid, &transform);
        if (direct >= 0 && transform != 0)
        {
            return transform;
        }

        transform = 0;

        // 2) Cualquier otro decodificador registrado (por ejemplo, de un paquete de códecs).
        var input = new MftRegisterTypeInfo { MajorType = MajorTypeAudio, Subtype = subtype };
        nint* activates = null;
        uint count = 0;
        int enumerated = MFTEnumEx(CategoryAudioDecoder, MftEnumFlags, &input, null, &activates, &count);
        int hr = enumerated;
        if (enumerated >= 0 && activates != null)
        {
            try
            {
                for (uint i = 0; i < count && transform == 0; i++)
                {
                    hr = Call(activates[i], SlotActivateActivateObject, &iid, &transform);
                    if (hr < 0)
                    {
                        transform = 0;
                    }
                }
            }
            finally
            {
                for (uint i = 0; i < count; i++)
                {
                    nint activate = activates[i];
                    Release(ref activate);
                }

                CoTaskMemFree(activates);
            }
        }

        if (transform == 0)
        {
            AppLog.Warning($"Media Foundation: creación directa 0x{direct:X8} ({Describe(direct)}), enumeración 0x{enumerated:X8} con {count} candidatos, activación 0x{hr:X8} ({Describe(hr)}).");
            if (count == 0 && enumerated >= 0 && direct == unchecked((int)0x80040154))
            {
                throw new RadioEmblemaException(ErrorCode.FormatoNoSoportado, "Windows no tiene decodificador para este formato de audio.");
            }

            Check(direct < 0 ? direct : hr, "activar el decodificador del sistema");
        }

        return transform;
    }

    /// <summary>Descripción en español de los códigos HRESULT más habituales (para el registro y los avisos).</summary>
    /// <param name="hr">Código.</param>
    /// <returns>Texto breve.</returns>
    internal static string Describe(int hr) => unchecked((uint)hr) switch
    {
        0x800401F0 => "COM no iniciado",
        0x80040154 => "clase no registrada",
        0x80004002 => "interfaz no admitida",
        0x80070005 => "acceso denegado",
        0x80070057 => "parámetro no válido",
        0x8007000E => "memoria insuficiente",
        0x80004005 => "fallo no especificado",
        0xC00D36B4 => "tipo de audio no válido",
        0xC00D5212 => "no hay transformador para el formato",
        _ => "error del sistema",
    };

    private const int InputVariants = 3;
    private static int _mtaInitialized;

    /// <summary>
    /// Garantiza que el proceso tiene un apartamento COM multihilo (MTA). Las llamadas COM se hacen desde hilos del
    /// grupo de .NET, que pueden no haber iniciado COM; con el MTA activo, esos hilos lo usan de forma implícita.
    /// Se llama una vez por proceso (<c>CoIncrementMTAUsage</c>, Windows 8 o posterior) y no se libera.
    /// </summary>
    private static void EnsureMultithreadedApartment()
    {
        if (Interlocked.Exchange(ref _mtaInitialized, 1) == 1)
        {
            return;
        }

        nint cookie;
        int hr = CoIncrementMTAUsage(&cookie);
        if (hr < 0)
        {
            AppLog.Warning($"No se pudo activar el apartamento COM multihilo (0x{hr:X8}).");
        }
    }

    /// <summary>Crea la descripción de entrada. Variante 0: completa; 1: sin AudioSpecificConfig/MPEGLAYER3; 2: mínima.</summary>
    private static nint CreateInputType(StreamCodec codec, Guid subtype, int sampleRate, int channels, int variant)
    {
        nint type = 0;
        Check(MFCreateMediaType(&type), "crear el tipo de entrada");
        try
        {
            SetGuid(type, KeyMajorType, MajorTypeAudio);
            SetGuid(type, KeySubtype, subtype);
            SetUInt32(type, KeyChannels, (uint)channels);
            SetUInt32(type, KeySampleRate, (uint)sampleRate);
            if (codec == StreamCodec.Aac)
            {
                SetUInt32(type, KeyAacPayloadType, 1);
                if (variant < 2)
                {
                    ConfigureAacInput(type, sampleRate, channels, includeConfig: variant == 0);
                }
            }
            else if (variant == 0)
            {
                ConfigureMp3Input(type);
            }

            return type;
        }
        catch
        {
            Release(ref type);
            throw;
        }
    }

    private static void ConfigureAacInput(nint type, int sampleRate, int channels, bool includeConfig)
    {
        // HEAACWAVEINFO tras WAVEFORMATEX: wPayloadType, wAudioProfileLevelIndication, wStructType, wReserved1, dwReserved2.
        Span<byte> userData = stackalloc byte[14];
        userData.Clear();
        userData[0] = 1;      // ADTS
        userData[2] = 0xFE;   // perfil sin especificar
        int length = 12;
        if (includeConfig && Array.IndexOf(AacSampleRates, sampleRate) >= 0)
        {
            length += WriteAacAudioSpecificConfig(sampleRate, channels, userData[12..]);
        }

        SetUInt32(type, KeyBitsPerSample, 16);
        SetBlob(type, KeyUserData, userData[..length]);
    }

    private static void ConfigureMp3Input(nint type)
    {
        // MPEGLAYER3WAVEFORMAT tras WAVEFORMATEX: wID, fdwFlags, nBlockSize, nFramesPerBlock, nCodecDelay.
        Span<byte> userData = stackalloc byte[12];
        userData.Clear();
        userData[0] = 1;                 // MPEGLAYER3_ID_MPEG
        userData[6] = 1;                 // nBlockSize (orientativo, el decodificador se resincroniza)
        userData[8] = 1;                 // nFramesPerBlock
        userData[10] = 0x71;             // nCodecDelay = 1393 (0x0571)
        userData[11] = 0x05;
        SetUInt32(type, KeyBlockAlignment, 1);
        SetUInt32(type, KeyAvgBytesPerSecond, 16_000);
        SetBlob(type, KeyUserData, userData);
    }

    private static (PcmFormat Format, bool IsFloat) NegotiateOutput(nint transform, int declaredChannels)
    {
        nint chosen = 0;
        int chosenScore = -1;
        try
        {
            for (uint i = 0; i < 64; i++)
            {
                nint candidate = 0;
                int hr = Call(transform, SlotTransformGetOutputAvailableType, 0u, i, &candidate);
                if (hr == HrNoMoreTypes || hr < 0)
                {
                    break;
                }

                int score = ScoreOutputType(candidate, declaredChannels);
                if (score > chosenScore)
                {
                    Release(ref chosen);
                    chosen = candidate;
                    chosenScore = score;
                }
                else
                {
                    Release(ref candidate);
                }
            }

            if (chosen == 0 || chosenScore < 0)
            {
                throw new RadioEmblemaException(ErrorCode.FormatoNoSoportado, "El decodificador de Windows no ofrece salida PCM utilizable.");
            }

            Check(Transform_SetType(transform, SlotTransformSetOutputType, chosen), "configurar la salida del decodificador");
            Guid subtype = GetGuid(chosen, KeySubtype);
            int rate = (int)GetUInt32(chosen, KeySampleRate);
            int channels = (int)GetUInt32(chosen, KeyChannels);
            return (new PcmFormat(rate, channels), subtype == SubtypeFloat);
        }
        finally
        {
            Release(ref chosen);
        }
    }

    private static int ScoreOutputType(nint type, int declaredChannels)
    {
        Guid subtype = GetGuid(type, KeySubtype);
        uint bits = GetUInt32(type, KeyBitsPerSample);
        uint channels = GetUInt32(type, KeyChannels);
        uint rate = GetUInt32(type, KeySampleRate);
        if (channels is < 1 or > 2 || rate is < 8_000 or > 192_000)
        {
            return -1;
        }

        int score;
        if (subtype == SubtypeFloat && bits == 32)
        {
            score = 20;
        }
        else if (subtype == SubtypePcm && bits == 16)
        {
            score = 10;
        }
        else
        {
            return -1;
        }

        return channels == (uint)declaredChannels ? score + 5 : score;
    }

    private static void Check(int hr, string action)
    {
        if (hr < 0)
        {
            throw new RadioEmblemaException(ErrorCode.FormatoNoSoportado, $"Media Foundation no pudo {action}: {Describe(hr)} (0x{hr:X8}).");
        }
    }

    private static void Release(ref nint unknown)
    {
        nint value = Interlocked.Exchange(ref unknown, 0);
        if (value != 0)
        {
            ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(value, SlotRelease))(value);
        }
    }

    private static void* Slot(nint obj, int slot) => (*(void***)obj)[slot];

    private static void SetGuid(nint attributes, Guid key, Guid value) =>
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Slot(attributes, SlotAttrSetGuid))(attributes, &key, &value), "configurar el tipo de audio");

    private static void SetUInt32(nint attributes, Guid key, uint value) =>
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, uint, int>)Slot(attributes, SlotAttrSetUInt32))(attributes, &key, value), "configurar el tipo de audio");

    private static void SetBlob(nint attributes, Guid key, ReadOnlySpan<byte> value)
    {
        fixed (byte* p = value)
        {
            Check(((delegate* unmanaged[Stdcall]<nint, Guid*, byte*, uint, int>)Slot(attributes, SlotAttrSetBlob))(attributes, &key, p, (uint)value.Length), "configurar el tipo de audio");
        }
    }

    private static Guid GetGuid(nint attributes, Guid key)
    {
        Guid value;
        int hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Slot(attributes, SlotAttrGetGuid))(attributes, &key, &value);
        return hr < 0 ? Guid.Empty : value;
    }

    private static uint GetUInt32(nint attributes, Guid key)
    {
        uint value;
        int hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, uint*, int>)Slot(attributes, SlotAttrGetUInt32))(attributes, &key, &value);
        return hr < 0 ? 0u : value;
    }

    private static int Transform_SetType(nint transform, int slot, nint type) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, nint, uint, int>)Slot(transform, slot))(transform, 0u, type, 0u);

    private static int Call(nint obj, int slot) =>
        ((delegate* unmanaged[Stdcall]<nint, int>)Slot(obj, slot))(obj);

    private static int Call(nint obj, int slot, uint a) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, int>)Slot(obj, slot))(obj, a);

    private static int Call(nint obj, int slot, long a) =>
        ((delegate* unmanaged[Stdcall]<nint, long, int>)Slot(obj, slot))(obj, a);

    private static int Call(nint obj, int slot, nint a) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(obj, slot))(obj, a);

    private static int Call(nint obj, int slot, uint a, nuint b) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, nuint, int>)Slot(obj, slot))(obj, a, b);

    private static int Call(nint obj, int slot, uint a, MftOutputStreamInfo* b) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, MftOutputStreamInfo*, int>)Slot(obj, slot))(obj, a, b);

    private static int Call(nint obj, int slot, uint a, uint b, nint* c) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, int>)Slot(obj, slot))(obj, a, b, c);

    private static int Call(nint obj, int slot, uint a, nint b, uint c) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, nint, uint, int>)Slot(obj, slot))(obj, a, b, c);

    private static int Call(nint obj, int slot, uint a, uint b, MftOutputDataBuffer* c, uint* d) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, MftOutputDataBuffer*, uint*, int>)Slot(obj, slot))(obj, a, b, c, d);

    private static int Call(nint obj, int slot, byte** a, uint* b, uint* c) =>
        ((delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, int>)Slot(obj, slot))(obj, a, b, c);

    private static int Call(nint obj, int slot, Guid* a, nint* b) =>
        ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(obj, slot))(obj, a, b);

    [StructLayout(LayoutKind.Sequential)]
    private struct MftRegisterTypeInfo
    {
        public Guid MajorType;
        public Guid Subtype;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MftOutputStreamInfo
    {
        public uint Flags;
        public uint Size;
        public uint Alignment;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MftOutputDataBuffer
    {
        public uint StreamId;
        public nint Sample;
        public uint Status;
        public nint Events;
    }

    [DllImport(MfPlat, ExactSpelling = true)]
    private static extern int MFStartup(uint version, uint flags);

    [DllImport(MfPlat, ExactSpelling = true)]
    private static extern int MFShutdown();

    [DllImport(MfPlat, ExactSpelling = true)]
    private static extern int MFCreateMediaType(nint* mediaType);

    [DllImport(MfPlat, ExactSpelling = true)]
    private static extern int MFCreateSample(nint* sample);

    [DllImport(MfPlat, ExactSpelling = true)]
    private static extern int MFCreateMemoryBuffer(uint maxLength, nint* buffer);

    [DllImport(MfPlat, ExactSpelling = true)]
    private static extern int MFTEnumEx(Guid category, uint flags, MftRegisterTypeInfo* inputType, MftRegisterTypeInfo* outputType, nint** activates, uint* count);

    [DllImport(Ole32, ExactSpelling = true)]
    private static extern void CoTaskMemFree(void* pointer);

    [DllImport(Ole32, ExactSpelling = true)]
    private static extern int CoIncrementMTAUsage(nint* cookie);

    [DllImport(Ole32, ExactSpelling = true)]
    private static extern int CoInitializeEx(void* reserved, uint flags);

    [DllImport(Ole32, ExactSpelling = true)]
    private static extern void CoUninitialize();

    [DllImport(Ole32, ExactSpelling = true)]
    private static extern int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, nint* instance);
}
