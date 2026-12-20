using System;
using System.Threading;
using System.Threading.Tasks;
using RadioEmblema.Audio.DSP;
using RadioEmblema.Audio.Engine;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using RadioEmblema.Hardware.Android;
using RadioEmblema.Hardware.Drivers;

namespace RadioEmblema.Hardware;

/// <summary>Receptor USB abierto y listo para reproducir: controlador + fuente de audio.</summary>
/// <param name="Device">Dispositivo.</param>
/// <param name="Driver">Controlador abierto.</param>
/// <param name="Source">Fuente de audio (SDR o sintonizador).</param>
public sealed record UsbReceiver(HardwareDeviceInfo Device, IRadioHardwareDriver Driver, HardwareRadioSourceBase Source);

/// <summary>Abre y cierra receptores USB para el modo «sin Internet».</summary>
public interface IUsbReceiverProvider
{
    /// <summary>Indica si este dispositivo puede usar receptores USB (Android con USB OTG y plugin activo).</summary>
    bool IsSupported { get; }

    /// <summary>Motivo, en español, por el que no hay USB disponible.</summary>
    string UnavailableReason { get; }

    /// <summary>Busca el primer receptor compatible, pide permiso si hace falta y lo abre.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Receptor listo.</returns>
    /// <exception cref="HardwareException">Si no hay receptor, se deniega el permiso o falla la apertura.</exception>
    Task<UsbReceiver> OpenFirstAsync(CancellationToken cancellationToken);

    /// <summary>Detiene la fuente, libera el controlador y devuelve el dispositivo a Android. Nunca lanza.</summary>
    /// <param name="receiver">Receptor abierto.</param>
    /// <returns>Tarea de cierre.</returns>
    Task CloseAsync(UsbReceiver receiver);
}

/// <summary>
/// Implementación sobre <see cref="AndroidUsbBridge"/>: enumeración, permiso, apertura con descriptor, creación del
/// controlador (<see cref="HardwareDriverFactory"/>) y de la fuente adecuada (<see cref="SdrRadioSource"/> para RTL-SDR,
/// <see cref="TunerRadioSource"/> para sintonizadores con audio USB).
/// </summary>
public sealed class UsbReceiverProvider : IUsbReceiverProvider
{
    /// <summary>Tiempo máximo de espera a que Android envíe la lista de dispositivos.</summary>
    public static readonly TimeSpan DeviceListTimeout = TimeSpan.FromSeconds(3);

    private readonly AndroidUsbBridge? _bridge;
    private readonly IAndroidPlugin? _plugin;
    private readonly Func<HardwareDeviceInfo, UsbOpenResult, IRadioHardwareDriver> _driverFactory;

    /// <summary>Crea el proveedor.</summary>
    /// <param name="bridge">Puente con Android, o <c>null</c> fuera de Android.</param>
    /// <param name="plugin">Plugin de Android (para comprobar USB host), o <c>null</c>.</param>
    /// <param name="driverFactory">Fábrica de controladores (pruebas); por defecto <see cref="HardwareDriverFactory.Create"/>.</param>
    public UsbReceiverProvider(AndroidUsbBridge? bridge, IAndroidPlugin? plugin, Func<HardwareDeviceInfo, UsbOpenResult, IRadioHardwareDriver>? driverFactory = null)
    {
        _bridge = bridge;
        _plugin = plugin;
        _driverFactory = driverFactory ?? ((d, o) => HardwareDriverFactory.Create(d, in o));
    }

    /// <inheritdoc />
    public bool IsSupported => _bridge is not null && _plugin is { IsAvailable: true } p && p.IsUsbHostAvailable();

    /// <inheritdoc />
    public string UnavailableReason => _bridge is null || _plugin is not { IsAvailable: true }
        ? "El modo USB solo está disponible en la app de Android."
        : "Este teléfono no admite USB OTG (modo anfitrión).";

    /// <inheritdoc />
    public async Task<UsbReceiver> OpenFirstAsync(CancellationToken cancellationToken)
    {
        if (!IsSupported)
        {
            throw new HardwareException(ErrorCode.HardwareNoSoportado, UnavailableReason);
        }

        AndroidUsbBridge bridge = _bridge!;
        UsbDeviceEntry entry = await FindDeviceAsync(bridge, cancellationToken).ConfigureAwait(false);
        HardwareDeviceInfo device = entry.Device;
        if (!entry.HasPermission && !await bridge.RequestPermissionAsync(device.DeviceName, cancellationToken).ConfigureAwait(false))
        {
            throw new HardwareException(ErrorCode.PermisoUsbDenegado, "Sin permiso para usar el receptor USB. Vuelve a pulsar «USB» y acepta el aviso de Android.");
        }

        UsbOpenResult open = await bridge.OpenAsync(device.DeviceName, cancellationToken).ConfigureAwait(false);
        if (!open.Succeeded)
        {
            throw new HardwareException(
                open.Status == UsbOpenStatus.PermisoAudioDenegado ? ErrorCode.PermisoAudioDenegado : ErrorCode.FalloUsb,
                DescribeFailure(open));
        }

        IRadioHardwareDriver? driver = null;
        try
        {
            driver = _driverFactory(device, open);
            driver.Open(open.FileDescriptor);
            bridge.TrackDriver(driver);
            HardwareRadioSourceBase source = device.Kind == HardwareKind.RtlSdr ? new SdrRadioSource(driver) : new TunerRadioSource(driver);
            return new UsbReceiver(device, driver, source);
        }
        catch
        {
            driver?.Dispose();
            bridge.Close(device.DeviceName);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task CloseAsync(UsbReceiver receiver)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        try
        {
            await receiver.Source.DisposeAsync().ConfigureAwait(false);
        }
        catch (RadioEmblemaException)
        {
            // El receptor pudo desconectarse mientras se detenía: no hay nada más que liberar en la fuente.
        }

        try
        {
            receiver.Driver.Dispose();
        }
        catch (RadioEmblemaException)
        {
            // Ídem: Dispose no debe impedir devolver el dispositivo a Android.
        }

        _bridge?.Close(receiver.Device.DeviceName);
    }

    /// <summary>Mensaje en español para un fallo de apertura.</summary>
    /// <param name="open">Resultado devuelto por Android.</param>
    /// <returns>Mensaje.</returns>
    public static string DescribeFailure(in UsbOpenResult open) => open.Status switch
    {
        UsbOpenStatus.PermisoDenegado => "Android ha denegado el acceso al receptor USB.",
        UsbOpenStatus.NoEncontrado => "El receptor USB ya no está conectado.",
        UsbOpenStatus.SinEntradaAudio => "El sintonizador está conectado, pero Android no muestra su entrada de audio USB.",
        UsbOpenStatus.PermisoAudioDenegado => "Hace falta el permiso de micrófono para escuchar el audio del sintonizador USB.",
        _ => string.IsNullOrWhiteSpace(open.Message) ? "No se pudo abrir el receptor USB." : $"No se pudo abrir el receptor USB: {open.Message}",
    };

    private static async Task<UsbDeviceEntry> FindDeviceAsync(AndroidUsbBridge bridge, CancellationToken cancellationToken)
    {
        if (TryPick(bridge, out UsbDeviceEntry entry))
        {
            return entry;
        }

        bridge.RefreshDevices();
        DateTime deadline = DateTime.UtcNow + DeviceListTimeout;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            if (TryPick(bridge, out entry))
            {
                return entry;
            }
        }

        throw new HardwareException(ErrorCode.ReceptorNoEncontrado, "No hay ningún receptor USB compatible conectado (RTL-SDR o sintonizador FM Si470x).");
    }

    private static bool TryPick(AndroidUsbBridge bridge, out UsbDeviceEntry entry)
    {
        foreach (UsbDeviceEntry candidate in bridge.Devices)
        {
            if (candidate.Device.Kind is HardwareKind.RtlSdr or HardwareKind.Si470x)
            {
                entry = candidate;
                return true;
            }
        }

        entry = default;
        return false;
    }
}
