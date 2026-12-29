using System;
using System.Runtime.InteropServices;
using System.Threading;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Hardware.Usb;

/// <summary>
/// <see cref="IUsbTransport"/> sobre el descriptor de archivo de <c>UsbDeviceConnection</c> (Android) mediante
/// <c>ioctl</c> de <c>usbdevfs</c>.
/// </summary>
/// <remarks>
/// <para>El descriptor pertenece a Android (Kotlin lo cierra al liberar el dispositivo): esta clase <b>nunca lo cierra</b>.
/// Por eso no se usa un <see cref="SafeHandle"/> propietario; la vida del descriptor la garantiza el puente, que solo
/// pide cerrar el dispositivo después de liberar el controlador.</para>
/// <para>Las transferencias de control son síncronas y seguras desde varios hilos (el núcleo las serializa).</para>
/// </remarks>
public sealed unsafe class UsbDevFsTransport : IUsbTransport
{
    private readonly int _fd;
    private volatile bool _detached;
    private bool _disposed;

    /// <summary>Crea el transporte.</summary>
    /// <param name="fileDescriptor">Descriptor de <c>UsbDeviceConnection.getFileDescriptor()</c>.</param>
    /// <param name="deviceName">Ruta del dispositivo.</param>
    /// <exception cref="ArgumentOutOfRangeException">Si el descriptor es negativo.</exception>
    public UsbDevFsTransport(int fileDescriptor, string deviceName)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(fileDescriptor);
        _fd = fileDescriptor;
        DeviceName = deviceName ?? throw new ArgumentNullException(nameof(deviceName));
    }

    /// <inheritdoc />
    public string DeviceName { get; }

    /// <inheritdoc />
    public bool IsDetached => _detached;

    /// <summary>Descriptor nativo (para <c>poll</c> en el lector bulk).</summary>
    internal int FileDescriptor => _fd;

    /// <inheritdoc />
    public int ControlTransfer(byte requestType, byte request, ushort value, ushort index, Span<byte> data, int timeoutMs)
    {
        ThrowIfUnusable();
        if (data.Length > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(data), "Una transferencia de control admite como máximo 65 535 bytes.");
        }

        fixed (byte* p = data)
        {
            var transfer = new UsbDevFs.CtrlTransfer
            {
                RequestType = requestType,
                Request = request,
                Value = value,
                Index = index,
                Length = (ushort)data.Length,
                Timeout = (uint)Math.Max(1, timeoutMs),
                Data = p,
            };

            int result;
            int errno;
            do
            {
                result = LinuxNative.Ioctl(_fd, UsbDevFs.Control, &transfer);
                errno = result < 0 ? LinuxNative.LastError : 0;
            }
            while (result < 0 && errno == LinuxNative.EINTR);

            if (result < 0)
            {
                throw Translate(errno, "transferencia de control");
            }

            return result;
        }
    }

    /// <inheritdoc />
    public IUsbBulkReader CreateBulkReader(byte endpoint, int transferSize, int transferCount)
    {
        ThrowIfUnusable();
        return new UsbBulkReader(this, endpoint, transferSize, transferCount);
    }

    /// <inheritdoc />
    public void MarkDetached() => _detached = true;

    /// <inheritdoc />
    public void Dispose() => _disposed = true;

    /// <summary>Convierte un <c>errno</c> en la excepción tipada adecuada.</summary>
    /// <param name="errno">Código de error.</param>
    /// <param name="operation">Operación (para el mensaje).</param>
    /// <returns>Excepción a lanzar.</returns>
    internal HardwareException Translate(int errno, string operation)
    {
        if (LinuxNative.IsDisconnect(errno))
        {
            _detached = true;
            return new HardwareDisconnectedException(DeviceName);
        }

        return new HardwareException(ErrorCode.FalloUsb, $"Fallo USB en {operation} (errno {errno}).");
    }

    internal void ThrowIfUnusable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_detached)
        {
            throw new HardwareDisconnectedException(DeviceName);
        }
    }
}

/// <summary>
/// Lector bulk con URB asíncronos de <c>usbdevfs</c>: mantiene <c>N</c> transferencias en vuelo para que no se pierdan
/// muestras (el RTL-SDR entrega ~2,3 MB/s a 1,14 MS/s).
/// </summary>
/// <remarks>
/// <para><b>Memoria:</b> los URB y sus búferes viven en un único bloque de memoria nativa alineada (el núcleo escribe en
/// ellos al recogerlos), liberado de forma determinista en <see cref="Dispose"/>. <see cref="Read"/> no asigna.</para>
/// <para><b>Hilos:</b> <see cref="Read"/> desde un único hilo de captura; <see cref="Stop"/>/<see cref="Dispose"/> desde
/// cualquier hilo una vez que la captura ha terminado.</para>
/// <para><b>Desconexión:</b> <c>poll</c> devuelve <c>POLLHUP/POLLERR</c> o el núcleo responde <c>ENODEV</c>: se lanza
/// <see cref="HardwareDisconnectedException"/> y ya no se recogen URB (el núcleo deja de tocar la memoria).</para>
/// </remarks>
internal sealed unsafe class UsbBulkReader : IUsbBulkReader
{
    private readonly UsbDevFsTransport _transport;
    private readonly byte _endpoint;
    private readonly int _transferSize;
    private readonly int _count;
    private readonly int _urbStride;
    private readonly bool[] _inFlight;
    private byte* _memory;
    private int _current = -1;
    private int _offset;
    private int _available;
    private bool _running;

    public UsbBulkReader(UsbDevFsTransport transport, byte endpoint, int transferSize, int transferCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(transferSize, 512);
        ArgumentOutOfRangeException.ThrowIfNotEqual(transferSize % 512, 0);
        ArgumentOutOfRangeException.ThrowIfLessThan(transferCount, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(transferCount, 64);
        _transport = transport;
        _endpoint = endpoint;
        _transferSize = transferSize;
        _count = transferCount;
        _urbStride = (UsbDevFs.UrbSize + 63) & ~63;
        _inFlight = new bool[transferCount];
        nuint total = (nuint)((_urbStride + transferSize) * transferCount);
        _memory = (byte*)NativeMemory.AlignedAlloc(total, 64);
        NativeMemory.Clear(_memory, total);
    }

    public bool IsRunning => _running;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_memory is null, this);
        if (_running)
        {
            return;
        }

        _current = -1;
        _available = 0;
        for (int i = 0; i < _count; i++)
        {
            Submit(i);
        }

        _running = true;
    }

    public int Read(Span<byte> destination, int timeoutMs)
    {
        if (!_running || destination.IsEmpty)
        {
            return 0;
        }

        int copied = 0;
        while (copied < destination.Length)
        {
            if (_current >= 0 && _available > 0)
            {
                int n = Math.Min(_available, destination.Length - copied);
                new ReadOnlySpan<byte>(Buffer(_current) + _offset, n).CopyTo(destination[copied..]);
                copied += n;
                _offset += n;
                _available -= n;
                if (_available == 0)
                {
                    Submit(_current);
                    _current = -1;
                }

                continue;
            }

            // Sin datos pendientes: recoger el siguiente URB completado (esperando solo si aún no hay nada copiado).
            if (!TryReap(copied == 0 ? timeoutMs : 0, out int index))
            {
                break;
            }

            UsbDevFs.Urb* urb = Urb(index);
            _inFlight[index] = false;
            int status = urb->Status;
            if (status != 0)
            {
                int errno = -status;
                if (LinuxNative.IsDisconnect(errno) || errno == 71 /* EPROTO */ || errno == LinuxNative.EIO)
                {
                    _running = false;
                    _transport.MarkDetached();
                    throw new HardwareDisconnectedException(_transport.DeviceName);
                }

                Submit(index); // Error transitorio (p. ej. desbordamiento): reintentar.
                continue;
            }

            _current = index;
            _offset = 0;
            _available = urb->ActualLength;
            if (_available == 0)
            {
                Submit(index);
                _current = -1;
            }
        }

        return copied;
    }

    public void Stop()
    {
        if (!_running && !AnyInFlight())
        {
            return;
        }

        _running = false;
        if (_transport.IsDetached)
        {
            Array.Clear(_inFlight); // El núcleo ya los canceló; no se toca el descriptor.
            return;
        }

        for (int i = 0; i < _count; i++)
        {
            if (_inFlight[i])
            {
                LinuxNative.Ioctl(_transport.FileDescriptor, UsbDevFs.DiscardUrb, Urb(i));
            }
        }

        // Recoger los cancelados para que el núcleo no conserve referencias a nuestra memoria.
        long deadline = Environment.TickCount64 + 1000;
        while (AnyInFlight() && Environment.TickCount64 < deadline)
        {
            try
            {
                if (TryReap(100, out int index))
                {
                    _inFlight[index] = false;
                }
            }
            catch (HardwareDisconnectedException)
            {
                Array.Clear(_inFlight);
                break;
            }
        }

        _current = -1;
        _available = 0;
    }

    public void Dispose()
    {
        if (_memory is null)
        {
            return;
        }

        Stop();
        if (AnyInFlight() && !_transport.IsDetached)
        {
            // El núcleo no devolvió algún URB: liberar la memoria sería inseguro. Se pierde a propósito (caso extremo).
            _memory = null;
            return;
        }

        NativeMemory.AlignedFree(_memory);
        _memory = null;
    }

    private UsbDevFs.Urb* Urb(int index) => (UsbDevFs.Urb*)(_memory + (index * _urbStride));

    private byte* Buffer(int index) => _memory + (_count * _urbStride) + (index * _transferSize);

    private bool AnyInFlight() => Array.IndexOf(_inFlight, true) >= 0;

    private void Submit(int index)
    {
        UsbDevFs.Urb* urb = Urb(index);
        *urb = default;
        urb->Type = UsbDevFs.UrbTypeBulk;
        urb->Endpoint = _endpoint;
        urb->Buffer = Buffer(index);
        urb->BufferLength = _transferSize;
        urb->UserContext = index;
        int result;
        int errno;
        do
        {
            result = LinuxNative.Ioctl(_transport.FileDescriptor, UsbDevFs.SubmitUrb, urb);
            errno = result < 0 ? LinuxNative.LastError : 0;
        }
        while (result < 0 && errno == LinuxNative.EINTR);

        if (result < 0)
        {
            throw _transport.Translate(errno, "envío de URB");
        }

        _inFlight[index] = true;
    }

    private bool TryReap(int timeoutMs, out int index)
    {
        index = -1;
        int fd = _transport.FileDescriptor;
        var pfd = new LinuxNative.PollFd { Fd = fd, Events = LinuxNative.POLLOUT };
        int ready = LinuxNative.Poll(&pfd, 1, timeoutMs);
        if (ready < 0)
        {
            int errno = LinuxNative.LastError;
            if (errno == LinuxNative.EINTR)
            {
                return false;
            }

            throw _transport.Translate(errno, "espera de datos");
        }

        if (ready == 0)
        {
            return false;
        }

        if ((pfd.Revents & (LinuxNative.POLLHUP | LinuxNative.POLLERR | LinuxNative.POLLNVAL)) != 0 && (pfd.Revents & LinuxNative.POLLOUT) == 0)
        {
            _running = false;
            _transport.MarkDetached();
            throw new HardwareDisconnectedException(_transport.DeviceName);
        }

        UsbDevFs.Urb* reaped = null;
        int result = LinuxNative.Ioctl(fd, UsbDevFs.ReapUrbNoDelay, &reaped);
        if (result < 0)
        {
            int errno = LinuxNative.LastError;
            if (errno is LinuxNative.EAGAIN or LinuxNative.EINTR)
            {
                return false;
            }

            throw _transport.Translate(errno, "recogida de URB");
        }

        index = (int)reaped->UserContext;
        if ((uint)index >= (uint)_count || reaped != Urb(index))
        {
            throw new HardwareException(ErrorCode.FalloUsb, "El núcleo devolvió un URB desconocido.");
        }

        return true;
    }
}
