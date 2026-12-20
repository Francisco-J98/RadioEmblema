using System;
using System.Runtime.InteropServices;

namespace RadioEmblema.Hardware;

/// <summary>
/// Llamadas mínimas a la libc de Linux/Android (Bionic) usadas por la capa de hardware: <c>ioctl</c> sobre
/// <c>usbdevfs</c>, <c>poll</c> y <c>getuid</c>.
/// </summary>
/// <remarks>
/// Todas las firmas usan tipos de tamaño de plataforma (<see cref="nint"/>/<see cref="nuint"/>) para ser válidas en
/// ARM64 y ARMv7. Los errores se leen con <see cref="Marshal.GetLastPInvokeError"/> (<c>SetLastError = true</c>).
/// </remarks>
internal static unsafe partial class LinuxNative
{
    private const string LibC = "libc";

    /// <summary>Operación interrumpida por una señal.</summary>
    public const int EINTR = 4;

    /// <summary>Error de E/S.</summary>
    public const int EIO = 5;

    /// <summary>Descriptor no válido.</summary>
    public const int EBADF = 9;

    /// <summary>Sin datos por ahora (no bloqueante).</summary>
    public const int EAGAIN = 11;

    /// <summary>El dispositivo ya no existe (desconexión en caliente).</summary>
    public const int ENODEV = 19;

    /// <summary>Argumento no válido.</summary>
    public const int EINVAL = 22;

    /// <summary>Tubería rota / endpoint detenido.</summary>
    public const int EPIPE = 32;

    /// <summary>Tiempo agotado.</summary>
    public const int ETIMEDOUT = 110;

    /// <summary>Sin dispositivo (variante de USB).</summary>
    public const int ESHUTDOWN = 108;

    /// <summary>Hay datos para escribir/leer (poll).</summary>
    public const short POLLOUT = 0x0004;

    /// <summary>Error en el descriptor (poll).</summary>
    public const short POLLERR = 0x0008;

    /// <summary>Colgado: el dispositivo desapareció (poll).</summary>
    public const short POLLHUP = 0x0010;

    /// <summary>Descriptor no válido (poll).</summary>
    public const short POLLNVAL = 0x0020;

    /// <summary>Estructura <c>pollfd</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd
    {
        /// <summary>Descriptor.</summary>
        public int Fd;

        /// <summary>Eventos pedidos.</summary>
        public short Events;

        /// <summary>Eventos ocurridos.</summary>
        public short Revents;
    }

    /// <summary><c>int ioctl(int fd, unsigned long request, void *arg)</c>.</summary>
    /// <param name="fd">Descriptor.</param>
    /// <param name="request">Código de petición.</param>
    /// <param name="arg">Argumento.</param>
    /// <returns>Resultado (≥ 0) o -1 con <c>errno</c>.</returns>
    [LibraryImport(LibC, EntryPoint = "ioctl", SetLastError = true)]
    public static partial int Ioctl(int fd, nuint request, void* arg);

    /// <summary><c>int poll(struct pollfd *fds, nfds_t nfds, int timeout)</c>.</summary>
    /// <param name="fds">Descriptores.</param>
    /// <param name="count">Número de descriptores.</param>
    /// <param name="timeoutMs">Espera máxima en milisegundos.</param>
    /// <returns>Descriptores con eventos, 0 si se agotó el tiempo o -1 con <c>errno</c>.</returns>
    [LibraryImport(LibC, EntryPoint = "poll", SetLastError = true)]
    public static partial int Poll(PollFd* fds, nuint count, int timeoutMs);

    /// <summary><c>uid_t getuid(void)</c>.</summary>
    /// <returns>UID real del proceso.</returns>
    [LibraryImport(LibC, EntryPoint = "getuid")]
    public static partial uint GetUid();

    /// <summary>Último <c>errno</c> de una llamada con <c>SetLastError</c>.</summary>
    public static int LastError => Marshal.GetLastPInvokeError();

    /// <summary>Indica si un <c>errno</c> significa que el dispositivo USB se ha desconectado.</summary>
    /// <param name="errno">Código de error.</param>
    /// <returns><c>true</c> para ENODEV, ESHUTDOWN o EBADF.</returns>
    public static bool IsDisconnect(int errno) => errno is ENODEV or ESHUTDOWN or EBADF;
}
