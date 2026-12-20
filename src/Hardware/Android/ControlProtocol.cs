using System;
using System.Buffers.Binary;
using System.Text;

namespace RadioEmblema.Hardware.Android;

/// <summary>
/// Constantes del protocolo binario del canal de control entre el motor C# y el plugin Kotlin.
/// </summary>
/// <remarks>
/// <para>Trama: <c>u16 longitud</c> (tipo + carga, little-endian) · <c>u8 tipo</c> · carga. Cadenas: <c>u16 bytes</c>
/// + UTF-8. Enteros en little-endian.</para>
/// <para>Debe coincidir con <c>android/radioemblema-plugin/plugin/.../bridge/BridgeProtocol.kt</c>; los vectores de referencia de las
/// pruebas son los mismos en ambos lados.</para>
/// </remarks>
public static class ControlProtocol
{
    /// <summary>Versión del protocolo.</summary>
    public const ushort Version = 1;

    /// <summary>Longitud máxima de tipo + carga.</summary>
    public const int MaxFrame = 16 * 1024;

    /// <summary>Longitud del testigo de autenticación (128 bits).</summary>
    public const int TokenBytes = 16;

    /// <summary>Longitud máxima de una cadena en una trama.</summary>
    public const int MaxStringBytes = 4096;
}

/// <summary>Tipos de mensaje del canal de control.</summary>
public enum ControlMessageType : byte
{
    /// <summary>Kotlin → C#: saludo con versión y testigo.</summary>
    Hello = 0x01,

    /// <summary>Kotlin → C#: orden multimedia (<see cref="Core.Events.MediaCommand"/>).</summary>
    MediaCommand = 0x10,

    /// <summary>Kotlin → C#: lista completa de receptores conectados.</summary>
    UsbDevices = 0x20,

    /// <summary>Kotlin → C#: receptor conectado.</summary>
    UsbAttached = 0x21,

    /// <summary>Kotlin → C#: receptor desconectado.</summary>
    UsbDetached = 0x22,

    /// <summary>Kotlin → C#: respuesta del usuario al permiso USB.</summary>
    UsbPermission = 0x23,

    /// <summary>Kotlin → C#: resultado de una apertura.</summary>
    UsbOpened = 0x24,

    /// <summary>Kotlin → C#: estado del servicio en primer plano (reservado).</summary>
    ServiceState = 0x30,

    /// <summary>C# → Kotlin: saludo aceptado.</summary>
    HelloAck = 0x81,

    /// <summary>C# → Kotlin: estado de reproducción y origen.</summary>
    Playback = 0x90,

    /// <summary>C# → Kotlin: título y subtítulo de la notificación.</summary>
    Metadata = 0x91,

    /// <summary>C# → Kotlin: detener el servicio en primer plano.</summary>
    StopService = 0x92,

    /// <summary>C# → Kotlin: pedir la lista de receptores.</summary>
    UsbListRequest = 0xA0,

    /// <summary>C# → Kotlin: pedir permiso USB.</summary>
    UsbPermissionRequest = 0xA1,

    /// <summary>C# → Kotlin: abrir un receptor.</summary>
    UsbOpenRequest = 0xA2,

    /// <summary>C# → Kotlin: cerrar un receptor.</summary>
    UsbClose = 0xA3,
}

/// <summary>Resultado de abrir un receptor USB en Android.</summary>
public enum UsbOpenStatus : byte
{
    /// <summary>Abierto; el descriptor es válido.</summary>
    Correcto = 0,

    /// <summary>El usuario no concedió el permiso USB.</summary>
    PermisoDenegado = 1,

    /// <summary>Android no pudo abrir el dispositivo o reclamar la interfaz.</summary>
    FalloApertura = 2,

    /// <summary>El sintonizador no ofrece entrada de audio USB.</summary>
    SinEntradaAudio = 3,

    /// <summary>El dispositivo ya no está conectado.</summary>
    NoEncontrado = 4,

    /// <summary>El usuario no concedió el permiso de grabación de audio.</summary>
    PermisoAudioDenegado = 5,
}

/// <summary>
/// Constructor de tramas sobre un búfer del llamante (normalmente <c>stackalloc</c>). Zero-GC.
/// </summary>
/// <remarks>Si la trama no cabe, <see cref="Overflowed"/> pasa a <c>true</c> y <see cref="Complete"/> devuelve 0.</remarks>
public ref struct ControlFrameWriter
{
    private readonly Span<byte> _buffer;
    private int _position;
    private bool _overflow;

    /// <summary>Empieza una trama del tipo indicado.</summary>
    /// <param name="buffer">Búfer de destino (cabecera incluida).</param>
    /// <param name="type">Tipo de mensaje.</param>
    public ControlFrameWriter(Span<byte> buffer, ControlMessageType type)
    {
        _buffer = buffer;
        _position = 2;
        _overflow = buffer.Length < 3;
        if (!_overflow)
        {
            buffer[2] = (byte)type;
            _position = 3;
        }
    }

    /// <summary>Indica si se ha superado la capacidad del búfer.</summary>
    public readonly bool Overflowed => _overflow;

    /// <summary>Añade un byte.</summary>
    /// <param name="value">Valor.</param>
    public void U8(byte value)
    {
        if (Reserve(1, out Span<byte> dst))
        {
            dst[0] = value;
        }
    }

    /// <summary>Añade un entero de 16 bits sin signo.</summary>
    /// <param name="value">Valor.</param>
    public void U16(ushort value)
    {
        if (Reserve(2, out Span<byte> dst))
        {
            BinaryPrimitives.WriteUInt16LittleEndian(dst, value);
        }
    }

    /// <summary>Añade un entero de 32 bits con signo.</summary>
    /// <param name="value">Valor.</param>
    public void I32(int value)
    {
        if (Reserve(4, out Span<byte> dst))
        {
            BinaryPrimitives.WriteInt32LittleEndian(dst, value);
        }
    }

    /// <summary>Añade bytes en bruto.</summary>
    /// <param name="value">Datos.</param>
    public void Bytes(ReadOnlySpan<byte> value)
    {
        if (Reserve(value.Length, out Span<byte> dst))
        {
            value.CopyTo(dst);
        }
    }

    /// <summary>
    /// Añade una cadena UTF-8 sin asignar memoria. Si supera <see cref="ControlProtocol.MaxStringBytes"/> o el espacio
    /// libre, se recorta en un límite de carácter (nunca parte un par sustituto).
    /// </summary>
    /// <param name="value">Texto (vacío permitido).</param>
    public void Str(ReadOnlySpan<char> value)
    {
        if (!Reserve(2, out Span<byte> lengthSlot))
        {
            return;
        }

        Span<byte> free = _buffer[_position..];
        int limit = Math.Min(free.Length, ControlProtocol.MaxStringBytes);
        int chars = value.Length;
        while (chars > 0 && Encoding.UTF8.GetByteCount(value[..chars]) > limit)
        {
            chars--;
            if (chars > 0 && char.IsHighSurrogate(value[chars - 1]))
            {
                chars--; // No partir un par sustituto.
            }
        }

        int written = chars == 0 ? 0 : Encoding.UTF8.GetBytes(value[..chars], free);
        BinaryPrimitives.WriteUInt16LittleEndian(lengthSlot, (ushort)written);
        _position += written;
    }

    /// <summary>Escribe la cabecera de longitud y devuelve los bytes totales de la trama (0 si desbordó).</summary>
    /// <returns>Longitud total, cabecera incluida.</returns>
    public int Complete()
    {
        int payload = _position - 2;
        if (_overflow || payload > ControlProtocol.MaxFrame)
        {
            return 0;
        }

        BinaryPrimitives.WriteUInt16LittleEndian(_buffer, (ushort)payload);
        return _position;
    }

    private bool Reserve(int count, out Span<byte> destination)
    {
        if (_overflow || _position + count > _buffer.Length)
        {
            _overflow = true;
            destination = default;
            return false;
        }

        destination = _buffer.Slice(_position, count);
        _position += count;
        return true;
    }
}

/// <summary>
/// Lector de la carga de una trama recibida con comprobación de límites. Las cadenas se materializan con
/// <see cref="Str"/> (asignan: el canal de control no es una ruta crítica) o se leen sin copia con <see cref="StrUtf8"/>.
/// </summary>
public ref struct ControlFrameReader
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly ReadOnlySpan<byte> _payload;
    private int _position;

    /// <summary>Crea el lector.</summary>
    /// <param name="type">Tipo de mensaje.</param>
    /// <param name="payload">Carga, sin el byte de tipo.</param>
    public ControlFrameReader(ControlMessageType type, ReadOnlySpan<byte> payload)
    {
        Type = type;
        _payload = payload;
        _position = 0;
    }

    /// <summary>Tipo de mensaje.</summary>
    public ControlMessageType Type { get; }

    /// <summary>Bytes aún sin leer.</summary>
    public readonly int Remaining => _payload.Length - _position;

    /// <summary>Lee un byte.</summary>
    /// <returns>Valor.</returns>
    /// <exception cref="FormatException">Si la trama es más corta de lo esperado.</exception>
    public byte U8() => Take(1)[0];

    /// <summary>Lee un entero de 16 bits sin signo.</summary>
    /// <returns>Valor.</returns>
    /// <exception cref="FormatException">Si la trama es más corta de lo esperado.</exception>
    public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));

    /// <summary>Lee un entero de 32 bits con signo.</summary>
    /// <returns>Valor.</returns>
    /// <exception cref="FormatException">Si la trama es más corta de lo esperado.</exception>
    public int I32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));

    /// <summary>Lee bytes en bruto sin copiarlos.</summary>
    /// <param name="count">Cantidad.</param>
    /// <returns>Vista de los bytes.</returns>
    /// <exception cref="FormatException">Si la trama es más corta de lo esperado.</exception>
    public ReadOnlySpan<byte> Bytes(int count) => Take(count);

    /// <summary>Lee una cadena como vista UTF-8 sin copiarla.</summary>
    /// <returns>Bytes UTF-8.</returns>
    /// <exception cref="FormatException">Si la trama es más corta de lo esperado.</exception>
    public ReadOnlySpan<byte> StrUtf8() => Take(U16());

    /// <summary>Lee una cadena (asigna).</summary>
    /// <returns>Texto.</returns>
    /// <exception cref="FormatException">Si la trama es más corta de lo esperado o el UTF-8 no es válido.</exception>
    public string Str()
    {
        ReadOnlySpan<byte> bytes = StrUtf8();
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new FormatException("Cadena UTF-8 no válida en el canal de control.", ex);
        }
    }

    private ReadOnlySpan<byte> Take(int count)
    {
        if (count < 0 || _position + count > _payload.Length)
        {
            throw new FormatException($"Trama {Type} truncada: faltan {count - Remaining} bytes.");
        }

        ReadOnlySpan<byte> slice = _payload.Slice(_position, count);
        _position += count;
        return slice;
    }
}
