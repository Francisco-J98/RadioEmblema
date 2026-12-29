using System;
using System.Collections.Immutable;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using RadioEmblema.Hardware.Usb;

namespace RadioEmblema.Hardware.Drivers;

/// <summary>Modelo de receptor USB reconocido.</summary>
/// <param name="VendorId">VID.</param>
/// <param name="ProductId">PID.</param>
/// <param name="Kind">Familia de controlador.</param>
/// <param name="Label">Nombre comercial.</param>
public readonly record struct KnownUsbDevice(int VendorId, int ProductId, HardwareKind Kind, string Label);

/// <summary>
/// Identificación de receptores por VID/PID y creación del controlador adecuado (patrón fábrica, extensible).
/// </summary>
/// <remarks>
/// La tabla coincide con <c>android/radioemblema-plugin/plugin/src/main/res/xml/radioemblema_usb_filter.xml</c> y con
/// <c>SupportedDevices.kt</c>. Para añadir una familia nueva (p. ej. RDA5807 con un protocolo propio) basta con
/// implementar <see cref="IRadioHardwareDriver"/>, añadir sus VID/PID y un caso en <see cref="Create"/>.
/// </remarks>
public static class HardwareDriverFactory
{
    /// <summary>Todos los receptores conocidos.</summary>
    public static readonly ImmutableArray<KnownUsbDevice> KnownDevices = ImmutableArray.Create<KnownUsbDevice>(
        new(0x0BDA, 0x2832, HardwareKind.RtlSdr, "RTL2832U genérico"),
        new(0x0BDA, 0x2838, HardwareKind.RtlSdr, "RTL2832U OEM (RTL-SDR Blog, Nooelec)"),
        new(0x0413, 0x6680, HardwareKind.RtlSdr, "DigitalNow Quad DVB-T"),
        new(0x0413, 0x6F0F, HardwareKind.RtlSdr, "Leadtek WinFast DTV Dongle mini D"),
        new(0x0458, 0x707F, HardwareKind.RtlSdr, "Genius TVGo DVB-T03"),
        new(0x0CCD, 0x00A9, HardwareKind.RtlSdr, "Terratec Cinergy T Stick Black (rev. 1)"),
        new(0x0CCD, 0x00B3, HardwareKind.RtlSdr, "Terratec NOXON DAB/DAB+ (rev. 1)"),
        new(0x0CCD, 0x00D3, HardwareKind.RtlSdr, "Terratec Cinergy T Stick RC (rev. 3)"),
        new(0x0CCD, 0x00D7, HardwareKind.RtlSdr, "Terratec T Stick PLUS"),
        new(0x0CCD, 0x00E0, HardwareKind.RtlSdr, "Terratec NOXON DAB/DAB+ (rev. 2)"),
        new(0x1554, 0x5020, HardwareKind.RtlSdr, "PixelView PV-DT235U(RN)"),
        new(0x15F4, 0x0131, HardwareKind.RtlSdr, "Astrometa DVB-T/DVB-T2"),
        new(0x15F4, 0x0133, HardwareKind.RtlSdr, "HanfTek DAB+FM+DVB-T"),
        new(0x185B, 0x0620, HardwareKind.RtlSdr, "Compro Videomate U620F"),
        new(0x185B, 0x0650, HardwareKind.RtlSdr, "Compro Videomate U650F"),
        new(0x1B80, 0xD393, HardwareKind.RtlSdr, "GIGABYTE GT-U7300"),
        new(0x1B80, 0xD394, HardwareKind.RtlSdr, "DIKOM USB-DVBT HD"),
        new(0x1B80, 0xD395, HardwareKind.RtlSdr, "Peak 102569AGPK"),
        new(0x1B80, 0xD39D, HardwareKind.RtlSdr, "SVEON STV20 DVB-T USB & FM"),
        new(0x1D19, 0x1101, HardwareKind.RtlSdr, "Dexatek DK DVB-T (Logilink VG0002A)"),
        new(0x1D19, 0x1102, HardwareKind.RtlSdr, "Dexatek DK DVB-T (MSI DigiVox mini II)"),
        new(0x1D19, 0x1103, HardwareKind.RtlSdr, "Dexatek DK 5217 DVB-T"),
        new(0x1D19, 0x1104, HardwareKind.RtlSdr, "MSI DigiVox Micro HD"),
        new(0x1F4D, 0xB803, HardwareKind.RtlSdr, "GTek T803"),
        new(0x1F4D, 0xC803, HardwareKind.RtlSdr, "Lifeview LV5TDeluxe"),
        new(0x1F4D, 0xD286, HardwareKind.RtlSdr, "MyGica TD312"),
        new(0x1F4D, 0xD803, HardwareKind.RtlSdr, "PROlectrix DV107669"),
        new(0x10C4, 0x818A, HardwareKind.Si470x, "Silicon Labs USB FM Radio (Si470x)"),
        new(0x06E1, 0xA155, HardwareKind.Si470x, "ADS InstantFM Music (Si470x)")
    );

    private static readonly FrozenLookup Lookup = new(KnownDevices);

    /// <summary>Identifica la familia de un dispositivo. O(1), sin asignaciones.</summary>
    /// <param name="vendorId">VID.</param>
    /// <param name="productId">PID.</param>
    /// <returns>Familia, o <see cref="HardwareKind.Desconocido"/>.</returns>
    public static HardwareKind Identify(int vendorId, int productId) => Lookup.Find(vendorId, productId);

    /// <summary>Nombre comercial conocido de un dispositivo.</summary>
    /// <param name="vendorId">VID.</param>
    /// <param name="productId">PID.</param>
    /// <returns>Nombre o <c>null</c>.</returns>
    public static string? LabelOf(int vendorId, int productId)
    {
        foreach (KnownUsbDevice d in KnownDevices)
        {
            if (d.VendorId == vendorId && d.ProductId == productId)
            {
                return d.Label;
            }
        }

        return null;
    }

    /// <summary>Crea (sin abrir) el controlador para un receptor abierto por Android.</summary>
    /// <param name="device">Dispositivo.</param>
    /// <param name="open">Resultado de <see cref="AndroidUsbBridge.OpenAsync"/>.</param>
    /// <returns>Controlador listo para <see cref="IRadioHardwareDriver.Open"/> con <see cref="UsbOpenResult.FileDescriptor"/>.</returns>
    /// <exception cref="HardwareException">Si la familia no está soportada.</exception>
    public static IRadioHardwareDriver Create(HardwareDeviceInfo device, in UsbOpenResult open) => device.Kind switch
    {
        HardwareKind.RtlSdr => new RtlSdrDriver(device),
        HardwareKind.Si470x => new Si470xDriver(device, open.ControlInterface < 0 ? Si470xDriver.DefaultHidInterface : open.ControlInterface, open.AudioDeviceId),
        _ => throw new HardwareException(ErrorCode.HardwareNoSoportado, $"El receptor {device.ProductName ?? device.DeviceName} no está soportado."),
    };

    /// <summary>Búsqueda por clave VID:PID en una tabla ordenada (búsqueda binaria, sin asignaciones).</summary>
    private sealed class FrozenLookup
    {
        private readonly int[] _keys;
        private readonly HardwareKind[] _kinds;

        public FrozenLookup(ImmutableArray<KnownUsbDevice> devices)
        {
            _keys = new int[devices.Length];
            _kinds = new HardwareKind[devices.Length];
            for (int i = 0; i < devices.Length; i++)
            {
                _keys[i] = Key(devices[i].VendorId, devices[i].ProductId);
                _kinds[i] = devices[i].Kind;
            }

            Array.Sort(_keys, _kinds);
        }

        public HardwareKind Find(int vendorId, int productId)
        {
            int index = Array.BinarySearch(_keys, Key(vendorId, productId));
            return index >= 0 ? _kinds[index] : HardwareKind.Desconocido;
        }

        private static int Key(int vendorId, int productId) => ((vendorId & 0xFFFF) << 16) | (productId & 0xFFFF);
    }
}
