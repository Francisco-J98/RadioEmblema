using System;
using System.Runtime.InteropServices;
using System.Threading;
using RadioEmblema.Audio.DSP;
using RadioEmblema.Audio.Engine;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using RadioEmblema.Hardware.Usb;

namespace RadioEmblema.Hardware.Drivers;

/// <summary>
/// Controlador de radios FM USB con Silicon Labs Si4701/Si4702/Si4703 (diseño de referencia «USB FM Radio» y ADS
/// InstantFM): control por informes HID de tipo «feature», RDS decodificado por el chip y audio por la tarjeta de
/// sonido USB del propio receptor.
/// </summary>
/// <remarks>
/// <para><b>Protocolo:</b> 16 registros de 16 bits (big-endian). Informe <c>reg + 1</c> (3 bytes) para un registro e
/// informe 17 (33 bytes) para todos, con <c>GET_REPORT/SET_REPORT</c> (<c>bmRequestType 0xA1/0x21</c>,
/// <c>wValue = 0x0300 | id</c>, <c>wIndex</c> = interfaz HID), igual que el controlador <c>radio-si470x</c> de Linux.</para>
/// <para><b>Configuración europea:</b> banda 87,5–108 MHz, separación de 100 kHz, desénfasis de 50 µs.</para>
/// <para><b>Hilos:</b> un hilo propio consulta los registros cada 25 ms para RDS y métricas; las transferencias se
/// serializan con un candado. <see cref="Read"/> se usa desde un único hilo de captura y espera como mucho 20 ms.</para>
/// <para><b>Memoria:</b> informes y búferes fijos; consultar y leer no asigna (salvo el texto RDS cuando cambia).</para>
/// </remarks>
public sealed class Si470xDriver : IRadioHardwareDriver, IHardwareTunerFeatures
{
    /// <summary>Interfaz HID del diseño de referencia.</summary>
    public const int DefaultHidInterface = 2;

    private const int RegisterCount = 16;
    private const int DeviceId = 0x0;
    private const int PowerCfg = 0x2;
    private const int Channel = 0x3;
    private const int SysConfig1 = 0x4;
    private const int SysConfig2 = 0x5;
    private const int SysConfig3 = 0x6;
    private const int StatusRssi = 0xA;
    private const int ReadChan = 0xB;
    private const int RdsA = 0xC;

    private const ushort PowerCfgDmute = 0x4000;
    private const ushort PowerCfgSeekUp = 0x0200;
    private const ushort PowerCfgSeek = 0x0100;
    private const ushort PowerCfgDisable = 0x0040;
    private const ushort PowerCfgEnable = 0x0001;
    private const ushort ChannelTune = 0x8000;
    private const ushort SysConfig1Rds = 0x1000;
    private const ushort SysConfig1De = 0x0800;
    private const ushort StatusRdsReady = 0x8000;
    private const ushort StatusStc = 0x4000;
    private const ushort StatusSeekFail = 0x2000;
    private const ushort StatusStereo = 0x0100;
    private const ushort StatusRdsSync = 0x0800;

    private const byte EntireReport = 17;
    private const int EntireReportSize = (RegisterCount * 2) + 1;
    private const int SiliconLabsManufacturer = 0x242;
    private const long BandBottomHz = 87_500_000;
    private const long SpacingHz = 100_000;
    private const int ControlTimeoutMs = 500;

    private readonly Func<int, string, IUsbTransport> _transportFactory;
    private readonly Func<int, IPcmCapture> _captureFactory;
    private readonly int _hidInterface;
    private readonly int _audioDeviceId;
    private readonly ushort[] _registers = new ushort[RegisterCount];
    private readonly byte[] _report = new byte[EntireReportSize];
    private readonly short[] _mono = new short[8192];
    private readonly ushort[] _lastGroup = new ushort[4];
    private readonly object _gate = new();
    private readonly RdsGroupDecoder _rds = new();
    private IUsbTransport? _transport;
    private IPcmCapture? _capture;
    private Thread? _poller;
    private volatile bool _polling;
    private volatile bool _open;
    private volatile bool _streaming;
    private long _lastGroupTicks;
    private SignalMetrics _metrics = SignalMetrics.Silence;
    private Frequency _frequency;
    private bool _disposed;

    /// <summary>Crea el controlador (sin abrir).</summary>
    /// <param name="device">Dispositivo.</param>
    /// <param name="hidInterface">Número de la interfaz HID reclamada por Android.</param>
    /// <param name="audioDeviceId">Id de la entrada de audio USB del receptor.</param>
    /// <param name="transportFactory">Fábrica de transporte (pruebas).</param>
    /// <param name="captureFactory">Fábrica de captura de audio (pruebas); por defecto <see cref="AAudioCapture"/>.</param>
    public Si470xDriver(
        HardwareDeviceInfo device,
        int hidInterface,
        int audioDeviceId,
        Func<int, string, IUsbTransport>? transportFactory = null,
        Func<int, IPcmCapture>? captureFactory = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(hidInterface);
        Device = device;
        _hidInterface = hidInterface;
        _audioDeviceId = audioDeviceId;
        _transportFactory = transportFactory ?? (static (fd, name) => new UsbDevFsTransport(fd, name));
        _captureFactory = captureFactory ?? (static id => new AAudioCapture(id));
        Capabilities = CreateCapabilities(48_000);
    }

    /// <inheritdoc />
    public HardwareDeviceInfo Device { get; }

    /// <inheritdoc />
    public TunerCapabilities Capabilities { get; private set; }

    /// <inheritdoc />
    public bool IsOpen => _open;

    /// <inheritdoc />
    public bool IsStreaming => _streaming;

    /// <inheritdoc />
    public Frequency CurrentFrequency => _frequency;

    /// <inheritdoc />
    /// <remarks>
    /// El Si470x informa RSSI en dBµV (0–75). Se publica <c>LevelDbfs = RSSI − 75</c> y, como el chip no mide la SNR,
    /// <c>SnrDb ≈ RSSI − 10</c> (suelo de ruido típico); basta para el vúmetro y el umbral de escaneo.
    /// </remarks>
    public SignalMetrics Metrics => _metrics;

    /// <summary>Decodificador de grupos RDS alimentado por el chip.</summary>
    public RdsGroupDecoder Rds => _rds;

    /// <summary>Último valor bruto de RSSI en dBµV.</summary>
    public int RssiDbuV { get; private set; }

    /// <inheritdoc />
    /// <exception cref="HardwareException">Si no es un Si470x o la entrada de audio no se puede abrir.</exception>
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
            _transport = transport;
            try
            {
                ReadAllRegisters();
                if ((_registers[DeviceId] & 0x0FFF) != SiliconLabsManufacturer)
                {
                    throw new HardwareException(ErrorCode.HardwareNoSoportado, "El receptor no responde como un Si470x.");
                }

                _registers[PowerCfg] = PowerCfgDmute | PowerCfgEnable;
                WriteRegister(PowerCfg);
                Thread.Sleep(110); // Arranque del oscilador (hoja de datos: 110 ms).

                _registers[SysConfig1] = (ushort)((_registers[SysConfig1] & 0x00FF) | SysConfig1Rds | SysConfig1De);
                WriteRegister(SysConfig1);
                _registers[SysConfig2] = (0x19 << 8) | (0 << 6) | (1 << 4) | 0x0F; // Umbral 25, banda 87,5–108, 100 kHz, volumen máx.
                WriteRegister(SysConfig2);
                _registers[SysConfig3] = 0x0048; // SKSNR 4, SKCNT 8 (valores recomendados por Silicon Labs).
                WriteRegister(SysConfig3);

                // Se abre la entrada una vez para conocer su frecuencia real (la usa el remuestreador del motor).
                IPcmCapture capture = _captureFactory(_audioDeviceId);
                _capture = capture;
                capture.Start();
                Capabilities = CreateCapabilities(capture.SampleRate);
                capture.Stop();
                _open = true;
                _polling = true;
                _poller = new Thread(PollLoop) { IsBackground = true, Name = "RadioEmblema Si470x" };
                _poller.Start();
            }
            catch
            {
                _capture?.Dispose();
                _capture = null;
                transport.Dispose();
                _transport = null;
                throw;
            }
        }
    }

    /// <inheritdoc />
    public void SetFrequency(Frequency frequency)
    {
        if (!Capabilities.Covers(frequency))
        {
            throw new ArgumentOutOfRangeException(nameof(frequency), "El sintonizador solo cubre la FM de 87,5 a 108 MHz.");
        }

        int channel = (int)((frequency.Hertz - BandBottomHz + (SpacingHz / 2)) / SpacingHz);
        lock (_gate)
        {
            RequireOpen();
            _registers[Channel] = (ushort)(ChannelTune | (channel & 0x03FF));
            WriteRegister(Channel);
            WaitForStc(3000, CancellationToken.None);
            _registers[Channel] &= unchecked((ushort)~ChannelTune);
            WriteRegister(Channel);
            WaitForStcCleared();
            _frequency = new Frequency(BandBottomHz + (channel * SpacingHz));
            ResetRds();
        }
    }

    /// <inheritdoc />
    public Frequency Seek(int direction, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            RequireOpen();
            _registers[PowerCfg] = (ushort)((_registers[PowerCfg] & ~PowerCfgSeekUp) | PowerCfgSeek | (direction >= 0 ? PowerCfgSeekUp : 0));
            WriteRegister(PowerCfg);
            bool found;
            try
            {
                found = WaitForStc(5000, cancellationToken) && (_registers[StatusRssi] & StatusSeekFail) == 0;
            }
            finally
            {
                _registers[PowerCfg] &= unchecked((ushort)~(PowerCfgSeek | PowerCfgSeekUp));
                WriteRegister(PowerCfg);
                WaitForStcCleared();
            }

            ReadRegister(ReadChan);
            if (found)
            {
                _frequency = new Frequency(BandBottomHz + ((_registers[ReadChan] & 0x03FF) * SpacingHz));
                ResetRds();
            }

            return _frequency;
        }
    }

    /// <inheritdoc />
    /// <remarks>El Si470x no tiene control de ganancia de RF: la llamada se acepta y no hace nada.</remarks>
    public void SetGain(float? gainDb)
    {
    }

    /// <inheritdoc />
    public void StartStreaming()
    {
        RequireOpen();
        _capture!.Start();
        _streaming = true;
    }

    /// <inheritdoc />
    public void StopStreaming()
    {
        _streaming = false;
        _capture?.Stop();
    }

    /// <inheritdoc />
    /// <remarks>Devuelve PCM estéreo de 16 bits intercalado; si la entrada es mono se duplica el canal.</remarks>
    public int Read(Span<byte> destination)
    {
        IPcmCapture? capture = _capture;
        if (!_open || !_streaming || capture is null)
        {
            return 0;
        }

        Span<short> samples = MemoryMarshal.Cast<byte, short>(destination);
        samples = samples[..(samples.Length & ~1)];
        for (int attempt = 0; attempt < 10; attempt++)
        {
            int n = capture.Channels == 2 ? capture.Read(samples) : ReadMonoAsStereo(capture, samples);
            if (n > 0)
            {
                return n * sizeof(short);
            }

            if (capture.IsDisconnected)
            {
                _open = false;
                throw new HardwareDisconnectedException(Device.DeviceName);
            }

            Thread.Sleep(2);
        }

        return 0;
    }

    /// <inheritdoc />
    public void NotifyDetached()
    {
        _open = false;
        _polling = false;
        _transport?.MarkDetached();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _polling = false;
        _poller?.Join(TimeSpan.FromSeconds(1));
        StopStreaming();
        lock (_gate)
        {
            _disposed = true;
            if (_open && _transport is { IsDetached: false })
            {
                try
                {
                    _registers[PowerCfg] = PowerCfgDmute | PowerCfgEnable | PowerCfgDisable;
                    WriteRegister(PowerCfg);
                }
                catch (HardwareException)
                {
                    // Se está cerrando: si no responde, no hay nada más que hacer.
                }
            }

            _open = false;
            _capture?.Dispose();
            _capture = null;
            _transport?.Dispose();
            _transport = null;
        }
    }

    private static TunerCapabilities CreateCapabilities(int sampleRate) => new(
        BandMask.FM,
        Frequency.FromKilohertz(87_500),
        Frequency.FromKilohertz(108_000),
        HardwareStreamFormat.PcmInt16Estereo,
        sampleRate,
        SupportsHardwareRds: true);

    private int ReadMonoAsStereo(IPcmCapture capture, Span<short> stereo)
    {
        int frames = Math.Min(stereo.Length / 2, _mono.Length);
        int n = capture.Read(_mono.AsSpan(0, frames));
        for (int i = n - 1; i >= 0; i--)
        {
            stereo[2 * i] = _mono[i];
            stereo[(2 * i) + 1] = _mono[i];
        }

        return n * 2;
    }

    private void PollLoop()
    {
        while (_polling)
        {
            Thread.Sleep(25);
            if (!_polling)
            {
                return;
            }

            try
            {
                lock (_gate)
                {
                    if (!_open)
                    {
                        return;
                    }

                    ReadAllRegisters();
                    ushort status = _registers[StatusRssi];
                    RssiDbuV = status & 0xFF;
                    _metrics = new SignalMetrics(RssiDbuV - 75f, Math.Max(0f, RssiDbuV - 10f), (status & StatusStereo) != 0, (status & StatusRdsSync) != 0);
                    if ((status & StatusRdsReady) != 0)
                    {
                        ProcessRds();
                    }
                }
            }
            catch (HardwareDisconnectedException)
            {
                _open = false;
                return;
            }
            catch (HardwareException)
            {
                // Fallo puntual de una consulta: se reintenta en la siguiente vuelta.
            }
        }
    }

    private void ProcessRds()
    {
        // BLER de A en STATUSRSSI[10:9]; de B, C y D en READCHAN[15:10]. 3 = no corregible.
        int blerA = (_registers[StatusRssi] >> 9) & 0x3;
        int blerB = (_registers[ReadChan] >> 14) & 0x3;
        int blerC = (_registers[ReadChan] >> 12) & 0x3;
        int blerD = (_registers[ReadChan] >> 10) & 0x3;
        if (blerA == 3 || blerB == 3 || blerC == 3 || blerD == 3)
        {
            return;
        }

        ushort a = _registers[RdsA];
        ushort b = _registers[RdsA + 1];
        ushort c = _registers[RdsA + 2];
        ushort d = _registers[RdsA + 3];

        // RDSR se mantiene ~40 ms: con consultas cada 25 ms el mismo grupo puede leerse dos veces.
        long now = Environment.TickCount64;
        if (a == _lastGroup[0] && b == _lastGroup[1] && c == _lastGroup[2] && d == _lastGroup[3] && now - _lastGroupTicks < 60)
        {
            return;
        }

        _lastGroup[0] = a;
        _lastGroup[1] = b;
        _lastGroup[2] = c;
        _lastGroup[3] = d;
        _lastGroupTicks = now;
        _rds.DecodeGroup(a, b, c, d);
    }

    private void ResetRds()
    {
        _rds.Reset();
        Array.Clear(_lastGroup);
    }

    private bool WaitForStc(int timeoutMs, CancellationToken cancellationToken)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadRegister(StatusRssi);
            if ((_registers[StatusRssi] & StatusStc) != 0)
            {
                return true;
            }

            Thread.Sleep(10);
        }

        return false;
    }

    private void WaitForStcCleared()
    {
        long deadline = Environment.TickCount64 + 500;
        while (Environment.TickCount64 < deadline)
        {
            ReadRegister(StatusRssi);
            if ((_registers[StatusRssi] & StatusStc) == 0)
            {
                return;
            }

            Thread.Sleep(5);
        }
    }

    private void ReadAllRegisters()
    {
        Span<byte> report = _report;
        report.Clear();
        report[0] = EntireReport;
        GetReport(EntireReport, report);
        for (int i = 0; i < RegisterCount; i++)
        {
            _registers[i] = (ushort)((report[(i * 2) + 1] << 8) | report[(i * 2) + 2]);
        }
    }

    private void ReadRegister(int register)
    {
        Span<byte> report = stackalloc byte[3];
        report.Clear();
        byte id = (byte)(register + 1);
        report[0] = id;
        GetReport(id, report);
        _registers[register] = (ushort)((report[1] << 8) | report[2]);
    }

    private void WriteRegister(int register)
    {
        Span<byte> report = stackalloc byte[3];
        report[0] = (byte)(register + 1);
        report[1] = (byte)(_registers[register] >> 8);
        report[2] = (byte)_registers[register];
        Transport().ControlTransfer(0x21, 0x09, (ushort)(0x0300 | report[0]), (ushort)_hidInterface, report, ControlTimeoutMs);
    }

    private void GetReport(byte id, Span<byte> report)
    {
        int n = Transport().ControlTransfer(0xA1, 0x01, (ushort)(0x0300 | id), (ushort)_hidInterface, report, ControlTimeoutMs);
        if (n < report.Length)
        {
            throw new HardwareException(ErrorCode.FalloUsb, $"Informe HID {id} incompleto ({n} de {report.Length} bytes).");
        }
    }

    private IUsbTransport Transport() => _transport ?? throw new HardwareDisconnectedException(Device.DeviceName);

    private void RequireOpen()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_open)
        {
            throw new HardwareDisconnectedException(Device.DeviceName);
        }
    }
}
