using System;
using RadioEmblema.Audio.DSP;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using RadioEmblema.Hardware.Usb;

namespace RadioEmblema.Hardware.Drivers;

/// <summary>
/// Controlador de receptores RTL-SDR (RTL2832U + R820T/R820T2/R828D) en C# puro sobre <c>usbdevfs</c>, sin
/// <c>librtlsdr</c> ni <c>libusb</c> nativas.
/// </summary>
/// <remarks>
/// <para><b>Muestras:</b> IQ de 8 bits sin signo a <see cref="DspConstants.IqSampleRate"/> (1,14 MS/s), justo lo que
/// espera <see cref="SdrRadioSource"/>; endpoint bulk 0x81 con 12 transferencias de 32 KiB en vuelo (~170 ms).</para>
/// <para><b>Bandas:</b> FM (y cualquier frecuencia de 24 MHz a 1,7 GHz) con el sintonizador; AM (onda media) por
/// muestreo directo de la rama Q, que solo funciona en receptores con esa entrada cableada (p. ej. RTL-SDR Blog V3).
/// En el resto la AM no recibe señal, sin dañar nada.</para>
/// <para><b>Hilos:</b> las operaciones de control se serializan con un candado; <see cref="Read"/> se usa desde un único
/// hilo de captura. <see cref="NotifyDetached"/> es seguro desde cualquier hilo.</para>
/// <para><b>Desconexión:</b> cualquier error de «dispositivo inexistente» marca el transporte y lanza
/// <see cref="HardwareDisconnectedException"/>; a partir de ahí no se vuelve a tocar el descriptor.</para>
/// </remarks>
public sealed class RtlSdrDriver : IRadioHardwareDriver
{
    /// <summary>Frontera entre muestreo directo y sintonizador.</summary>
    public const long DirectSamplingLimitHz = 24_000_000;

    private const byte BulkEndpoint = 0x81;
    private const int TransferSize = 32 * 1024;
    private const int TransferCount = 12;
    private const int ReadTimeoutMs = 500;

    private readonly Func<int, string, IUsbTransport> _transportFactory;
    private readonly object _gate = new();
    private IUsbTransport? _transport;
    private Rtl2832? _rtl;
    private R82xxTuner? _tuner;
    private IUsbBulkReader? _reader;
    private bool _directSampling;
    private int? _gainTenths;
    private Frequency _frequency;
    private volatile bool _open;
    private bool _disposed;

    /// <summary>Crea el controlador (sin abrir).</summary>
    /// <param name="device">Dispositivo.</param>
    /// <param name="transportFactory">Fábrica de transporte; por defecto <see cref="UsbDevFsTransport"/> (pruebas: simulador).</param>
    public RtlSdrDriver(HardwareDeviceInfo device, Func<int, string, IUsbTransport>? transportFactory = null)
    {
        Device = device;
        _transportFactory = transportFactory ?? (static (fd, name) => new UsbDevFsTransport(fd, name));
        Capabilities = new TunerCapabilities(
            BandMask.FM | BandMask.AM,
            Frequency.FromKilohertz(500),
            Frequency.FromMegahertz(1_766),
            HardwareStreamFormat.IqUInt8,
            DspConstants.IqSampleRate,
            SupportsHardwareRds: false);
    }

    /// <inheritdoc />
    public HardwareDeviceInfo Device { get; }

    /// <inheritdoc />
    public TunerCapabilities Capabilities { get; }

    /// <inheritdoc />
    public bool IsOpen => _open;

    /// <inheritdoc />
    public bool IsStreaming => _reader?.IsRunning == true;

    /// <inheritdoc />
    public Frequency CurrentFrequency => _frequency;

    /// <summary>Sintonizador detectado (diagnóstico).</summary>
    public string TunerName => _tuner is null ? "ninguno" : _tuner.Chip == R82xxChip.R828D ? "R828D" : "R820T";

    /// <summary>Último oscilador local programado en el sintonizador (diagnóstico y pruebas).</summary>
    internal double TunerLocalOscillatorHz => _tuner?.LastLocalOscillatorHz ?? 0;

    /// <summary>Indica si está activo el muestreo directo (onda media).</summary>
    public bool IsDirectSampling => _directSampling;

    /// <summary>Frecuencia de muestreo real programada en el RTL2832U.</summary>
    public uint ActualSampleRate { get; private set; }

    /// <inheritdoc />
    /// <exception cref="HardwareException">Si el chip no responde o el sintonizador no es compatible.</exception>
    public void Open(int fileDescriptor)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_open)
            {
                return;
            }

            IUsbTransport transport = _transportFactory(fileDescriptor, Device.DeviceName);
            try
            {
                var rtl = new Rtl2832(transport);
                rtl.Probe();
                rtl.InitBaseband();
                rtl.SetI2cRepeater(true);
                R82xxChip? chip = DetectTuner(rtl);
                if (chip is null)
                {
                    // Algunos receptores necesitan reiniciar el sintonizador por GPIO 5 antes de responder.
                    rtl.SetGpioOutput(5);
                    rtl.SetGpioBit(5, true);
                    rtl.SetGpioBit(5, false);
                    chip = DetectTuner(rtl);
                }

                if (chip is null)
                {
                    rtl.SetI2cRepeater(false);
                    throw new HardwareException(ErrorCode.HardwareNoSoportado, "Sintonizador no compatible: se necesita un RTL-SDR con R820T, R820T2 o R828D.");
                }

                bool blogV4 = Device.ProductName?.Contains("Blog V4", StringComparison.OrdinalIgnoreCase) == true;
                uint tunerXtal = chip == R82xxChip.R828D && !blogV4 ? 16_000_000u : Rtl2832.XtalHz;
                var tuner = new R82xxTuner(rtl, chip.Value, tunerXtal);
                rtl.ConfigureForLowIfTuner(R82xxTuner.IfHz);
                tuner.Initialize();
                tuner.SetGain(null);
                rtl.SetI2cRepeater(false);
                ActualSampleRate = rtl.SetSampleRate((uint)DspConstants.IqSampleRate);
                rtl.SetDigitalAgc(false);

                _transport = transport;
                _rtl = rtl;
                _tuner = tuner;
                _directSampling = false;
                _open = true;
            }
            catch
            {
                transport.Dispose();
                throw;
            }
        }
    }

    /// <inheritdoc />
    public void SetFrequency(Frequency frequency)
    {
        if (!Capabilities.Covers(frequency))
        {
            throw new ArgumentOutOfRangeException(nameof(frequency), "El receptor no cubre esta frecuencia.");
        }

        lock (_gate)
        {
            (Rtl2832 rtl, R82xxTuner tuner) = RequireOpen();
            if (frequency.Hertz < DirectSamplingLimitHz)
            {
                if (!_directSampling)
                {
                    rtl.SetI2cRepeater(true);
                    tuner.Standby();
                    rtl.SetI2cRepeater(false);
                    rtl.EnableDirectSamplingQ();
                    _directSampling = true;
                }

                rtl.SetIfFrequency(frequency.Hertz);
            }
            else
            {
                rtl.SetI2cRepeater(true);
                try
                {
                    if (_directSampling)
                    {
                        rtl.DisableDirectSampling(R82xxTuner.IfHz);
                        tuner.Initialize();
                        tuner.SetGain(_gainTenths);
                        _directSampling = false;
                    }

                    tuner.SetFrequency(frequency.Hertz);
                }
                finally
                {
                    rtl.SetI2cRepeater(false);
                }
            }

            _frequency = frequency;
        }
    }

    /// <inheritdoc />
    public void SetGain(float? gainDb)
    {
        int? tenths = gainDb is float db ? Math.Clamp((int)MathF.Round(db * 10f), 0, 500) : null;
        lock (_gate)
        {
            (Rtl2832 rtl, R82xxTuner tuner) = RequireOpen();
            _gainTenths = tenths;
            if (_directSampling)
            {
                return; // Sin sintonizador en muestreo directo: se aplicará al volver.
            }

            rtl.SetI2cRepeater(true);
            try
            {
                tuner.SetGain(tenths);
            }
            finally
            {
                rtl.SetI2cRepeater(false);
            }
        }
    }

    /// <inheritdoc />
    public void StartStreaming()
    {
        lock (_gate)
        {
            (Rtl2832 rtl, _) = RequireOpen();
            if (_reader is { IsRunning: true })
            {
                return;
            }

            rtl.ResetBuffer();
            _reader ??= _transport!.CreateBulkReader(BulkEndpoint, TransferSize, TransferCount);
            _reader.Start();
        }
    }

    /// <inheritdoc />
    public void StopStreaming()
    {
        IUsbBulkReader? reader;
        lock (_gate)
        {
            reader = _reader;
            _reader = null;
        }

        if (reader is not null)
        {
            reader.Stop();
            reader.Dispose();
        }
    }

    /// <inheritdoc />
    /// <exception cref="HardwareDisconnectedException">Si el receptor se ha desconectado.</exception>
    public int Read(Span<byte> destination)
    {
        IUsbBulkReader? reader = _reader;
        if (reader is null || !_open)
        {
            return 0;
        }

        try
        {
            return reader.Read(destination, ReadTimeoutMs);
        }
        catch (HardwareDisconnectedException)
        {
            _open = false;
            throw;
        }
    }

    /// <inheritdoc />
    public void NotifyDetached()
    {
        _open = false;
        _transport?.MarkDetached();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        StopStreaming();
        lock (_gate)
        {
            _disposed = true;
            if (_transport is { IsDetached: false } && _rtl is not null)
            {
                try
                {
                    _rtl.SetI2cRepeater(true);
                    _tuner?.Standby();
                    _rtl.SetI2cRepeater(false);
                    _rtl.PowerOff();
                }
                catch (HardwareException)
                {
                    // Se está cerrando: si el receptor ya no responde no hay nada más que hacer.
                }
            }

            _open = false;
            _transport?.Dispose();
            _transport = null;
        }
    }

    private static R82xxChip? DetectTuner(Rtl2832 rtl)
    {
        if (TryReadId(rtl, R82xxTuner.R820TAddress) == R82xxTuner.CheckValue)
        {
            return R82xxChip.R820T;
        }

        if (TryReadId(rtl, R82xxTuner.R828DAddress) == R82xxTuner.CheckValue)
        {
            return R82xxChip.R828D;
        }

        return null;
    }

    private static int TryReadId(Rtl2832 rtl, byte address)
    {
        try
        {
            return rtl.I2cReadRegister(address, R82xxTuner.CheckRegister);
        }
        catch (HardwareDisconnectedException)
        {
            throw;
        }
        catch (HardwareException)
        {
            return -1; // Sin respuesta en esa dirección: no es este sintonizador.
        }
    }

    private (Rtl2832 Rtl, R82xxTuner Tuner) RequireOpen()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_open || _rtl is null || _tuner is null)
        {
            throw new HardwareDisconnectedException(Device.DeviceName);
        }

        return (_rtl, _tuner);
    }
}
