using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace RadioEmblema.Hardware.Usb;

/// <summary>
/// Definiciones de la interfaz <c>usbdevfs</c> del núcleo Linux (<c>linux/usbdevice_fs.h</c>) que usan los
/// controladores sobre el descriptor de <c>UsbDeviceConnection</c> de Android.
/// </summary>
/// <remarks>
/// Los códigos <c>ioctl</c> dependen del tamaño de las estructuras (punteros de 4 u 8 bytes), así que se calculan en
/// tiempo de ejecución con la misma fórmula que las macros <c>_IOR/_IOW/_IOWR</c> del núcleo:
/// <c>dir &lt;&lt; 30 | tamaño &lt;&lt; 16 | 'U' &lt;&lt; 8 | número</c>. En ARM64 coinciden con los valores conocidos
/// (p. ej. <c>USBDEVFS_SUBMITURB = 0x8038550A</c>), lo que comprueban las pruebas.
/// </remarks>
internal static unsafe class UsbDevFs
{
    private const uint DirNone = 0;
    private const uint DirWrite = 1;
    private const uint DirRead = 2;
    private const uint Magic = 'U';

    /// <summary>URB de transferencia bulk.</summary>
    public const byte UrbTypeBulk = 3;

    /// <summary>URB de transferencia por interrupción.</summary>
    public const byte UrbTypeInterrupt = 1;

    /// <summary><c>USBDEVFS_CONTROL</c> (_IOWR 0).</summary>
    public static readonly nuint Control = Encode(DirRead | DirWrite, 0, (uint)sizeof(CtrlTransfer));

    /// <summary><c>USBDEVFS_BULK</c> (_IOWR 2).</summary>
    public static readonly nuint Bulk = Encode(DirRead | DirWrite, 2, (uint)sizeof(BulkTransfer));

    /// <summary><c>USBDEVFS_SUBMITURB</c> (_IOR 10).</summary>
    public static readonly nuint SubmitUrb = Encode(DirRead, 10, (uint)sizeof(Urb));

    /// <summary><c>USBDEVFS_DISCARDURB</c> (_IO 11).</summary>
    public static readonly nuint DiscardUrb = Encode(DirNone, 11, 0);

    /// <summary><c>USBDEVFS_REAPURB</c> (_IOW 12, void*).</summary>
    public static readonly nuint ReapUrb = Encode(DirWrite, 12, (uint)sizeof(nint));

    /// <summary><c>USBDEVFS_REAPURBNDELAY</c> (_IOW 13, void*).</summary>
    public static readonly nuint ReapUrbNoDelay = Encode(DirWrite, 13, (uint)sizeof(nint));

    /// <summary><c>USBDEVFS_CLAIMINTERFACE</c> (_IOR 15, unsigned int).</summary>
    public static readonly nuint ClaimInterface = Encode(DirRead, 15, sizeof(uint));

    /// <summary><c>USBDEVFS_RELEASEINTERFACE</c> (_IOR 16, unsigned int).</summary>
    public static readonly nuint ReleaseInterface = Encode(DirRead, 16, sizeof(uint));

    /// <summary><c>USBDEVFS_CLEAR_HALT</c> (_IOR 21, unsigned int).</summary>
    public static readonly nuint ClearHalt = Encode(DirRead, 21, sizeof(uint));

    /// <summary>Calcula un código <c>ioctl</c> como las macros del núcleo.</summary>
    /// <param name="direction">Dirección (bits 30–31).</param>
    /// <param name="number">Número de operación.</param>
    /// <param name="size">Tamaño del argumento.</param>
    /// <returns>Código.</returns>
    public static nuint Encode(uint direction, uint number, uint size) =>
        (nuint)((direction << 30) | (size << 16) | (Magic << 8) | number);

    /// <summary><c>struct usbdevfs_ctrltransfer</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct CtrlTransfer
    {
        /// <summary>bmRequestType.</summary>
        public byte RequestType;

        /// <summary>bRequest.</summary>
        public byte Request;

        /// <summary>wValue.</summary>
        public ushort Value;

        /// <summary>wIndex.</summary>
        public ushort Index;

        /// <summary>wLength.</summary>
        public ushort Length;

        /// <summary>Tiempo máximo en milisegundos.</summary>
        public uint Timeout;

        /// <summary>Datos.</summary>
        public void* Data;
    }

    /// <summary><c>struct usbdevfs_bulktransfer</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BulkTransfer
    {
        /// <summary>Endpoint.</summary>
        public uint Endpoint;

        /// <summary>Longitud.</summary>
        public uint Length;

        /// <summary>Tiempo máximo en milisegundos.</summary>
        public uint Timeout;

        /// <summary>Datos.</summary>
        public void* Data;
    }

    /// <summary><c>struct usbdevfs_urb</c> (sin descriptores isócronos).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Urb
    {
        /// <summary>Tipo de URB.</summary>
        public byte Type;

        /// <summary>Endpoint.</summary>
        public byte Endpoint;

        /// <summary>Estado (0 o -errno) tras completarse.</summary>
        public int Status;

        /// <summary>Indicadores.</summary>
        public uint Flags;

        /// <summary>Búfer de datos (memoria nativa fija).</summary>
        public void* Buffer;

        /// <summary>Longitud del búfer.</summary>
        public int BufferLength;

        /// <summary>Bytes transferidos.</summary>
        public int ActualLength;

        /// <summary>Trama inicial (isócronos).</summary>
        public int StartFrame;

        /// <summary>Número de paquetes isócronos / id de flujo.</summary>
        public int NumberOfPackets;

        /// <summary>Paquetes con error.</summary>
        public int ErrorCount;

        /// <summary>Señal al completar (0 = ninguna).</summary>
        public uint SignalNumber;

        /// <summary>Dato del usuario (índice del URB).</summary>
        public nint UserContext;
    }

    /// <summary>Tamaño de <see cref="Urb"/> en esta plataforma (56 bytes en 64 bits, 44 en 32 bits).</summary>
    public static int UrbSize => Unsafe.SizeOf<Urb>();
}
