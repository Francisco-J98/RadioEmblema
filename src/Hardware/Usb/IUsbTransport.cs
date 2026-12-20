using System;

namespace RadioEmblema.Hardware.Usb;

/// <summary>
/// Acceso de bajo nivel a un dispositivo USB abierto. Lo implementa <see cref="UsbDevFsTransport"/> sobre el descriptor
/// de Android; las pruebas usan simuladores del hardware.
/// </summary>
/// <remarks>
/// Ante una desconexión física todas las operaciones lanzan <see cref="Core.Utilities.HardwareDisconnectedException"/>;
/// los demás fallos lanzan <see cref="Core.Utilities.HardwareException"/> con <see cref="Core.Models.ErrorCode.FalloUsb"/>.
/// </remarks>
public interface IUsbTransport : IDisposable
{
    /// <summary>Ruta del dispositivo (para mensajes y eventos).</summary>
    string DeviceName { get; }

    /// <summary>Indica si se ha marcado como desconectado.</summary>
    bool IsDetached { get; }

    /// <summary>Transferencia de control síncrona por el endpoint 0.</summary>
    /// <param name="requestType">bmRequestType (bit 7 = entrada).</param>
    /// <param name="request">bRequest.</param>
    /// <param name="value">wValue.</param>
    /// <param name="index">wIndex.</param>
    /// <param name="data">Datos a enviar o búfer de recepción (su longitud es wLength).</param>
    /// <param name="timeoutMs">Tiempo máximo.</param>
    /// <returns>Bytes transferidos.</returns>
    int ControlTransfer(byte requestType, byte request, ushort value, ushort index, Span<byte> data, int timeoutMs);

    /// <summary>Crea un lector continuo de un endpoint bulk de entrada con varias transferencias en vuelo.</summary>
    /// <param name="endpoint">Dirección del endpoint (p. ej. 0x81).</param>
    /// <param name="transferSize">Bytes por transferencia (múltiplo de 512).</param>
    /// <param name="transferCount">Transferencias simultáneas.</param>
    /// <returns>Lector (sin arrancar).</returns>
    IUsbBulkReader CreateBulkReader(byte endpoint, int transferSize, int transferCount);

    /// <summary>Marca el dispositivo como desconectado: a partir de aquí no se toca el descriptor.</summary>
    void MarkDetached();
}

/// <summary>Lector continuo de un endpoint bulk de entrada.</summary>
public interface IUsbBulkReader : IDisposable
{
    /// <summary>Indica si hay transferencias en vuelo.</summary>
    bool IsRunning { get; }

    /// <summary>Envía todas las transferencias al núcleo.</summary>
    void Start();

    /// <summary>Cancela las transferencias y espera a que el núcleo las devuelva (idempotente).</summary>
    void Stop();

    /// <summary>
    /// Copia los siguientes datos recibidos. Bloquea como mucho <paramref name="timeoutMs"/>. Zero-GC.
    /// </summary>
    /// <param name="destination">Destino.</param>
    /// <param name="timeoutMs">Espera máxima.</param>
    /// <returns>Bytes copiados (0 si se agotó el tiempo).</returns>
    int Read(Span<byte> destination, int timeoutMs);
}
