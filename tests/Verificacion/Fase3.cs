using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RadioEmblema.Audio.DSP;
using RadioEmblema.Audio.Engine;
using RadioEmblema.Core.Events;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using RadioEmblema.Hardware;
using RadioEmblema.Hardware.Android;
using RadioEmblema.Hardware.Drivers;
using RadioEmblema.Hardware.Usb;

static class Fase3
{
    static int fails;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "OK   " : "FALLO ") + what); if (!ok) fails++; }
    static long Alloc(Action a) { a(); long b = GC.GetAllocatedBytesForCurrentThread(); a(); return GC.GetAllocatedBytesForCurrentThread() - b; }
    static bool WaitFor(Func<bool> cond, int ms = 5000) { var sw = System.Diagnostics.Stopwatch.StartNew(); while (sw.ElapsedMilliseconds < ms) { if (cond()) return true; Thread.Sleep(10); } return cond(); }

    public static async Task<int> RunAsync()
    {
        Console.WriteLine("\n=== FASE 3 ===");
        EventBusImmediate();
        UsbDevFsCodes();
        ProtocolVectors();
        FactoryTable();
        await BridgeTests();
        await RtlSdrTests();
        await Si470xTests();
        return fails;
    }

    // ---------------------------------------------------------------- EventBus
    readonly record struct TestEvt(int Value) : IRadioEvent;

    static void EventBusImmediate()
    {
        int immediate = 0, queued = 0, threadOk = 0; int postingThread = Environment.CurrentManagedThreadId;
        using var s1 = EventBus.SubscribeOnPostingThread<TestEvt>((in TestEvt e) => { immediate += e.Value; if (Environment.CurrentManagedThreadId == postingThread) threadOk++; });
        using var s2 = EventBus.Subscribe<TestEvt>((in TestEvt e) => queued += e.Value);
        EventBus.Post(new TestEvt(1));
        bool before = immediate == 1 && queued == 0;
        EventBus.DispatchPending();
        Check(before && immediate == 1 && queued == 1 && threadOk == 1, "EventBus: observador inmediato en el hilo que publica, sin duplicar al despachar");
        EventBus.Publish(new TestEvt(10));
        Check(immediate == 11 && queued == 11, "EventBus: Publish llega a ambos tipos de suscriptor");
        Check(Alloc(() => EventBus.Post(new TestEvt(0))) == 0, "EventBus.Post con observador inmediato Zero-GC");
        EventBus.DispatchPending();
    }

    // ---------------------------------------------------------------- usbdevfs
    static void UsbDevFsCodes()
    {
        if (IntPtr.Size != 8) { Console.WriteLine("   (códigos ioctl de 64 bits omitidos: proceso de 32 bits)"); return; }
        Check(UsbDevFs.UrbSize == 56, $"usbdevfs: struct usbdevfs_urb = {UsbDevFs.UrbSize} bytes (56 en 64 bits)");
        Check(UsbDevFs.Control == 0xC0185500 && UsbDevFs.Bulk == 0xC0185502, $"usbdevfs: CONTROL 0x{(ulong)UsbDevFs.Control:X8}, BULK 0x{(ulong)UsbDevFs.Bulk:X8}");
        Check(UsbDevFs.SubmitUrb == 0x8038550A && UsbDevFs.ReapUrb == 0x4008550C && UsbDevFs.ReapUrbNoDelay == 0x4008550D && UsbDevFs.DiscardUrb == 0x550B,
            $"usbdevfs: SUBMITURB 0x{(ulong)UsbDevFs.SubmitUrb:X8}, REAPURB(NDELAY), DISCARDURB");
        Check(UsbDevFs.ClaimInterface == 0x8004550F && UsbDevFs.ReleaseInterface == 0x80045510 && UsbDevFs.ClearHalt == 0x80045515, "usbdevfs: CLAIM/RELEASE_INTERFACE y CLEAR_HALT");
    }

    // ---------------------------------------------------------------- Protocolo
    const string HelloHex = "1300010100000102030405060708090a0b0c0d0e0f";
    const string OpenedHex = "2700240700000014002f6465762f6275732f7573622f3030312f303032002a000000ffffffff000002";
    const string MetadataHex = "1b00910a00436164656e61205345520c004275656e6f732064c3ad6173";

    static void ProtocolVectors()
    {
        Span<byte> buf = stackalloc byte[256];
        var w = new ControlFrameWriter(buf, ControlMessageType.Hello); w.U16(1); Span<byte> tok = stackalloc byte[16]; for (int i = 0; i < 16; i++) tok[i] = (byte)i; w.Bytes(tok);
        string a = Convert.ToHexStringLower(buf[..w.Complete()]);
        w = new ControlFrameWriter(buf, ControlMessageType.UsbOpened); w.I32(7); w.Str("/dev/bus/usb/001/002"); w.U8(0); w.I32(42); w.I32(-1); w.Str(""); w.U8(2);
        string b = Convert.ToHexStringLower(buf[..w.Complete()]);
        w = new ControlFrameWriter(buf, ControlMessageType.Metadata); w.Str("Cadena SER"); w.Str("Buenos días");
        string c = Convert.ToHexStringLower(buf[..w.Complete()]);
        Check(a == HelloHex && b == OpenedHex && c == MetadataHex, "Protocolo: tramas idénticas a los vectores de las pruebas de Kotlin");
        var bytes = Convert.FromHexString(MetadataHex); var r = new ControlFrameReader((ControlMessageType)bytes[2], bytes.AsSpan(3));
        Check(r.Type == ControlMessageType.Metadata && r.Str() == "Cadena SER" && r.Str() == "Buenos días", "Protocolo: lectura UTF-8 con tildes");
        bool truncated = false; try { var r2 = new ControlFrameReader(ControlMessageType.UsbOpened, bytes.AsSpan(3, 4)); r2.I32(); r2.Str(); } catch (FormatException) { truncated = true; }
        Check(truncated, "Protocolo: trama truncada → FormatException (no se lee fuera de límites)");
        var small = new byte[12]; var ws = new ControlFrameWriter(small, ControlMessageType.Metadata); ws.Str(new string('ñ', 50));
        int len = ws.Complete(); var rs = new ControlFrameReader(ControlMessageType.Metadata, small.AsSpan(3, len - 3));
        Check(len <= 12 && rs.Str() == "ñññ", "Protocolo: cadena recortada sin partir caracteres UTF-8");
        Check(Alloc(() => { Span<byte> f = stackalloc byte[64]; var x = new ControlFrameWriter(f, ControlMessageType.Playback); x.U8(3); x.U8(0); x.Str("Radio"); x.Complete(); }) == 0, "Protocolo: escritura de tramas Zero-GC");
    }

    static void FactoryTable()
    {
        Check(HardwareDriverFactory.Identify(0x0BDA, 0x2838) == HardwareKind.RtlSdr && HardwareDriverFactory.Identify(0x10C4, 0x818A) == HardwareKind.Si470x
            && HardwareDriverFactory.Identify(0x1234, 0x5678) == HardwareKind.Desconocido && HardwareDriverFactory.KnownDevices.Length == 29,
            $"Fábrica: {HardwareDriverFactory.KnownDevices.Length} modelos (27 RTL-SDR + 2 Si470x) identificados por VID/PID");
        var xml = System.IO.File.ReadAllText(RepoPaths.Of("android/radioemblema-plugin/plugin/src/main/res/xml/radioemblema_usb_filter.xml"));
        var kt = System.IO.File.ReadAllText(RepoPaths.Of("android/radioemblema-plugin/plugin/src/main/java/es/radioemblema/android/usb/SupportedDevices.kt"));
        bool same = HardwareDriverFactory.KnownDevices.All(d => xml.Contains($"vendor-id=\"{d.VendorId}\" product-id=\"{d.ProductId}\"") && kt.Contains($"SupportedDevice(0x{d.VendorId:X4}, 0x{d.ProductId:X4}"));
        Check(same, "Fábrica: la tabla C# coincide con device_filter.xml y SupportedDevices.kt");
    }

    // ---------------------------------------------------------------- Puente
    sealed class FakePlugin : IAndroidPlugin
    {
        public string? Name; public string? Token; public bool Disconnected;
        public bool IsAvailable => true;
        public bool ConnectBridge(string socketName, string tokenHex) { Name = socketName; Token = tokenHex; return true; }
        public void DisconnectBridge() => Disconnected = true;
        public bool IsUsbHostAvailable() => true;
        public void RequestNotificationPermission() { }
    }

    sealed class FakeKotlin : IDisposable
    {
        public readonly Socket S = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        public FakeKotlin(string name) { S.Connect(new UnixDomainSocketEndPoint("\0" + name)); S.ReceiveTimeout = 3000; }
        public void Send(Func<byte[], int> build) { var b = new byte[4096]; int n = build(b); S.Send(b.AsSpan(0, n)); }
        public bool Hello(string tokenHex)
        {
            // El puente puede cerrar un par no autorizado antes de que termine de saludar: también es un rechazo.
            try { Send(b => { var w = new ControlFrameWriter(b, ControlMessageType.Hello); w.U16(1); w.Bytes(Convert.FromHexString(tokenHex)); return w.Complete(); }); }
            catch (SocketException) { return false; }
            var f = Read(); return f is { } x && x.Type == ControlMessageType.HelloAck;
        }
        public (ControlMessageType Type, byte[] Payload)? Read()
        {
            try
            {
                var h = new byte[2]; if (!Recv(h)) return null; int len = h[0] | (h[1] << 8);
                var body = new byte[len]; if (!Recv(body)) return null; return ((ControlMessageType)body[0], body[1..]);
            }
            catch (SocketException) { return null; }
        }
        bool Recv(byte[] d) { int o = 0; while (o < d.Length) { int n = S.Receive(d, o, d.Length - o, SocketFlags.None); if (n <= 0) return false; o += n; } return true; }
        public (ControlMessageType Type, byte[] Payload)? ReadUntil(ControlMessageType t, int max = 20) { for (int i = 0; i < max; i++) { var f = Read(); if (f is null) return null; if (f.Value.Type == t) return f; } return null; }
        public void Dispose() => S.Dispose();
    }

    sealed class TrackedDriver : IRadioHardwareDriver
    {
        public bool Detached;
        public HardwareDeviceInfo Device { get; } = new(0x0BDA, 0x2838, "/dev/bus/usb/001/002", HardwareKind.RtlSdr, "RTL2838UHIDIR");
        public TunerCapabilities Capabilities => default;
        public bool IsOpen => !Detached; public bool IsStreaming => false; public Frequency CurrentFrequency => default;
        public void Open(int fd) { } public void SetFrequency(Frequency f) { } public void SetGain(float? g) { } public void StartStreaming() { } public void StopStreaming() { }
        public int Read(Span<byte> d) => 0; public void NotifyDetached() => Detached = true; public void Dispose() { }
    }

    static async Task BridgeTests()
    {
        var plugin = new FakePlugin();
        var bridge = new AndroidUsbBridge(plugin);
        Check(bridge.Start() && plugin.Name!.StartsWith("radioemblema-") && plugin.Token!.Length == 32, "Puente: canal abierto, nombre y testigo de 128 bits entregados al plugin");

        using (var rogue = new FakeKotlin(plugin.Name!))
        {
            bool accepted = rogue.Hello(new string('0', 32));
            Check(!accepted && WaitFor(() => bridge.Channel.RejectedConnections == 1), "Puente: cliente con testigo incorrecto rechazado");
        }

        using var kotlin = new FakeKotlin(plugin.Name!);
        Check(kotlin.Hello(plugin.Token!) && WaitFor(() => bridge.IsConnected), "Puente: saludo con testigo y UID del par correctos aceptado");
        var md = kotlin.ReadUntil(ControlMessageType.Metadata);
        Check(md is { } m0 && Encoding.UTF8.GetString(m0.Payload, 2, m0.Payload[0]) == "RadioEmblema", "Puente: al conectar se envía el estado actual a la notificación");

        var events = new List<HardwareConnectionEvent>(); using var hs = EventBus.Subscribe<HardwareConnectionEvent>((in HardwareConnectionEvent e) => events.Add(e));
        kotlin.Send(b => { var w = new ControlFrameWriter(b, ControlMessageType.UsbDevices); w.U16(1); w.Str("/dev/bus/usb/001/002"); w.U16(0x0BDA); w.U16(0x2838); w.Str("RTL2838UHIDIR"); w.U8(1); w.U8(0); return w.Complete(); });
        Check(WaitFor(() => bridge.Devices.Length == 1) && bridge.Devices[0].Device.Kind == HardwareKind.RtlSdr && !bridge.Devices[0].HasPermission, "Puente: lista de receptores recibida e identificada (RTL-SDR, sin permiso)");
        EventBus.DispatchPending();
        Check(events.Count == 1 && events[0].State == HardwareConnectionState.Detectado, "Puente: HardwareConnectionEvent «Detectado» publicado");

        var gotCommand = new ManualResetEventSlim(); MediaCommand received = default; int bridgeThread = 0;
        using var mc = EventBus.Subscribe<MediaCommandEvent>((in MediaCommandEvent e) => { received = e.Command; bridgeThread = Environment.CurrentManagedThreadId; gotCommand.Set(); });
        kotlin.Send(b => { var w = new ControlFrameWriter(b, ControlMessageType.MediaCommand); w.U8((byte)MediaCommand.Siguiente); return w.Complete(); });
        Check(gotCommand.Wait(2000) && received == MediaCommand.Siguiente && bridgeThread != Environment.CurrentManagedThreadId,
            "Puente: «Siguiente» de la pantalla de bloqueo llega como MediaCommandEvent sin esperar al bucle de Godot");

        var permTask = bridge.RequestPermissionAsync("/dev/bus/usb/001/002", CancellationToken.None);
        var preq = kotlin.ReadUntil(ControlMessageType.UsbPermissionRequest);
        kotlin.Send(b => { var w = new ControlFrameWriter(b, ControlMessageType.UsbPermission); w.Str("/dev/bus/usb/001/002"); w.U8(1); return w.Complete(); });
        Check(preq is not null && await permTask.WaitAsync(TimeSpan.FromSeconds(3)) && bridge.Devices[0].HasPermission, "Puente: petición de permiso USB y respuesta del usuario");

        var openTask = bridge.OpenAsync("/dev/bus/usb/001/002", CancellationToken.None);
        var req = kotlin.ReadUntil(ControlMessageType.UsbOpenRequest);
        int requestId = req is { } rq ? BitConverter.ToInt32(rq.Payload, 0) : -1;
        kotlin.Send(b => { var w = new ControlFrameWriter(b, ControlMessageType.UsbOpened); w.I32(requestId); w.Str("/dev/bus/usb/001/002"); w.U8(0); w.I32(42); w.I32(-1); w.Str(""); w.U8(0); return w.Complete(); });
        var opened = await openTask.WaitAsync(TimeSpan.FromSeconds(3));
        Check(opened.Succeeded && opened.FileDescriptor == 42 && opened.ControlInterface == 0, $"Puente: apertura USB → descriptor {opened.FileDescriptor}, interfaz {opened.ControlInterface}");

        var station = new Station("cadena-ser", "Cadena SER", CoverageScope.Nacional, CommunitySet.Empty, ProvinceSet.Empty, StationGenre.Ninguno,
            System.Collections.Immutable.ImmutableArray<StreamEndpoint>.Empty, System.Collections.Immutable.ImmutableArray<TerrestrialFrequency>.Empty, null, null);
        EventBus.Post(new StationChangedEvent(station, SourceKind.Internet));
        EventBus.Post(new NowPlayingEvent("Hoy por hoy", SourceKind.Internet));
        EventBus.Post(new PlaybackStateChangedEvent(PlaybackState.Almacenando, PlaybackState.Reproduciendo, SourceKind.Internet));
        (ControlMessageType, byte[])? meta = null, play = null;
        for (int i = 0; i < 20 && (meta is null || play is null); i++)
        {
            var f = kotlin.Read(); if (f is null) break;
            if (f.Value.Type == ControlMessageType.Metadata) meta = f; else if (f.Value.Type == ControlMessageType.Playback) play = f;
        }
        string metaText = meta is { } mm ? $"{Encoding.UTF8.GetString(mm.Item2, 2, mm.Item2[0])} / {Encoding.UTF8.GetString(mm.Item2, 4 + mm.Item2[0], mm.Item2[2 + mm.Item2[0]])}" : "";
        Check(metaText == "Cadena SER / Hoy por hoy" && play is { } pp && pp.Item2[0] == (byte)PlaybackState.Reproduciendo,
            $"Puente: la notificación recibe «{metaText}» y el estado Reproduciendo sin despachar eventos en el hilo principal");
        EventBus.DispatchPending();

        var tracked = new TrackedDriver(); bridge.TrackDriver(tracked); events.Clear();
        kotlin.Send(b => { var w = new ControlFrameWriter(b, ControlMessageType.UsbDetached); w.Str("/dev/bus/usb/001/002"); return w.Complete(); });
        Check(WaitFor(() => tracked.Detached && bridge.Devices.Length == 0), "Puente: desconexión en caliente avisa al controlador al instante");
        EventBus.DispatchPending();
        Check(events.Count == 1 && events[0].State == HardwareConnectionState.Desconectado, "Puente: HardwareConnectionEvent «Desconectado» publicado");

        bridge.Dispose();
        Check(plugin.Disconnected && !bridge.IsConnected, "Puente: cierre ordenado del canal");

        var plugin2 = new FakePlugin(); var strict = new AndroidUsbBridge(plugin2, requiredPeerUid: LinuxNativeUid() + 1); strict.Start();
        using (var other = new FakeKotlin(plugin2.Name!))
        {
            Check(!other.Hello(plugin2.Token!) && WaitFor(() => strict.Channel.RejectedConnections == 1), "Puente: par con otro UID rechazado aunque conozca el testigo");
        }

        strict.Dispose();
        EventBus.DispatchPending();
    }

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "getuid")] static extern uint LinuxNativeUid();

    // ---------------------------------------------------------------- RTL-SDR simulado
    sealed class FakeBulk : IUsbBulkReader
    {
        readonly byte[] _data; int _pos; public volatile bool Unplugged; public bool IsRunning { get; private set; }
        public FakeBulk(byte[] data) => _data = data;
        public void Start() => IsRunning = true; public void Stop() => IsRunning = false; public void Dispose() => IsRunning = false;
        public int Read(Span<byte> d, int timeoutMs)
        {
            if (Unplugged) throw new HardwareDisconnectedException("/dev/bus/usb/001/003");
            Thread.Sleep(1);
            int n = Math.Min(d.Length, 32768); for (int i = 0; i < n; i++) { d[i] = _data[_pos]; _pos = (_pos + 1) % _data.Length; }
            return n;
        }
    }

    sealed class FakeRtl : IUsbTransport
    {
        public readonly Dictionary<(int Page, int Addr), int> Demod = new();
        public readonly Dictionary<(int Block, int Addr), int> Regs = new();
        public readonly byte[] Tuner = new byte[32];
        public readonly List<string> Log = new();
        public FakeBulk? Bulk; readonly byte[] _iq; public bool Detached;
        public FakeRtl(byte[] iq) => _iq = iq;
        public string DeviceName => "/dev/bus/usb/001/003";
        public bool IsDetached => Detached;
        public int ControlTransfer(byte type, byte request, ushort value, ushort index, Span<byte> data, int timeoutMs)
        {
            bool input = (type & 0x80) != 0; int block = index >> 8;
            if (block == 6)
            {
                byte addr = (byte)value;
                if (addr != 0x34) throw new HardwareException(ErrorCode.FalloUsb, "I2C NAK");
                if (!input) { if (data.Length > 1) for (int i = 1; i < data.Length; i++) Tuner[data[0] + i - 1] = data[i]; return data.Length; }
                byte[] raw = { 0x69, 0x00, R82xxTuner.BitReverse(0x40), 0x00, R82xxTuner.BitReverse(0x28) };
                for (int i = 0; i < data.Length; i++) data[i] = i < raw.Length ? raw[i] : (byte)0;
                return data.Length;
            }

            if ((value & 0xFF) == 0x20 && block == 0)
            {
                if (input) { data.Clear(); return data.Length; }
                int v = data.Length == 1 ? data[0] : (data[0] << 8) | data[1];
                Demod[(index & 0x0F, value >> 8)] = v; return data.Length;
            }

            if (input) { data.Clear(); return data.Length; }
            Regs[(block, value)] = data.Length == 1 ? data[0] : (data[0] << 8) | data[1];
            return data.Length;
        }
        public IUsbBulkReader CreateBulkReader(byte endpoint, int size, int count) => Bulk = new FakeBulk(_iq);
        public void MarkDetached() => Detached = true;
        public void Dispose() { }
    }

    static async Task RtlSdrTests()
    {
        var packed = new byte[20]; Rtl2832.PackFir(Rtl2832.DefaultFir, packed);
        Check(packed[0] == unchecked((byte)-54) && packed[7] == 53 && packed[8] == 0x06 && packed[9] == 0x50 && packed[10] == 0x9C && packed[19] == unchecked((byte)421),
            "RTL2832U: empaquetado del FIR por defecto (8×int8 + 8×int12)");
        uint ratio = Rtl2832.ComputeResamplerRatio(1_140_000, out uint real);
        Check(Math.Abs((int)real - 1_140_000) <= 1 && (ratio & 3) == 0, $"RTL2832U: remuestreador para 1,14 MS/s → {real} S/s");

        double worst = 0;
        for (long f = 87_500_000; f <= 108_000_000; f += 100_000)
        {
            long lo = f + R82xxTuner.IfHz;
            R82xxTuner.ComputePll(lo, 28_800_000, out int div, out int nint, out int sdm);
            worst = Math.Max(worst, Math.Abs(R82xxTuner.LocalOscillatorFrom(28_800_000, div, nint, sdm) - lo));
        }
        Check(worst < 50, $"R820T: PLL fraccional en toda la FM, error máximo {worst:F1} Hz");

        var iq = Fase2.SyntheticFmIq(2.0);
        var fake = new FakeRtl(iq);
        var info = new HardwareDeviceInfo(0x0BDA, 0x2838, "/dev/bus/usb/001/003", HardwareKind.RtlSdr, "RTL2838UHIDIR");
        var driver = new RtlSdrDriver(info, (fd, name) => fake);
        driver.Open(42);
        Check(driver.IsOpen && driver.TunerName == "R820T" && Math.Abs((int)driver.ActualSampleRate - 1_140_000) <= 1, $"RTL-SDR: abierto, sintonizador {driver.TunerName}, {driver.ActualSampleRate} S/s");
        int ifReg = Rtl2832.ComputeIfRegister(R82xxTuner.IfHz);
        Check(fake.Demod[(1, 0x9F)] == (int)(ratio >> 16) && fake.Demod[(1, 0xA1)] == (int)(ratio & 0xFFFF)
            && fake.Demod[(1, 0x19)] == ((ifReg >> 16) & 0x3F) && fake.Demod[(1, 0x1A)] == ((ifReg >> 8) & 0xFF) && fake.Demod[(1, 0x1B)] == (ifReg & 0xFF)
            && fake.Demod[(1, 0x15)] == 1 && fake.Demod[(1, 0xB1)] == 0x1A && fake.Demod[(0, 0x08)] == 0x4D,
            "RTL2832U: registros de muestreo, FI de 3,57 MHz, inversión de espectro y ruta de ADC");
        Check(Enumerable.Range(0, 20).All(i => fake.Demod[(1, 0x1C + i)] == packed[i]), "RTL2832U: FIR cargado en los registros 0x1C–0x2F");

        driver.SetFrequency(Frequency.FromKilohertz(98_000));
        int nintReg = fake.Tuner[0x14]; int ni = nintReg & 0x3F, si = nintReg >> 6; int nintR = 13 + 4 * ni + si;
        int sdmR = (fake.Tuner[0x16] << 8) | fake.Tuner[0x15]; int divNum = fake.Tuner[0x10] >> 5; int mixDiv = 2 << divNum;
        double loFromRegs = 2.0 * 28_800_000 * (nintR + sdmR / 65536.0) / mixDiv;
        Check(Math.Abs(loFromRegs - 101_570_000) < 100 && Math.Abs(driver.TunerLocalOscillatorHz - 101_570_000) < 100,
            $"R820T: 98,0 MHz → OL {loFromRegs / 1e6:F4} MHz leído de los registros 0x10/0x14–0x16 (FI 3,57 MHz)");

        driver.SetFrequency(Frequency.FromKilohertz(999));
        int ifAm = Rtl2832.ComputeIfRegister(999_000);
        Check(driver.IsDirectSampling && fake.Demod[(0, 0x06)] == 0x90 && fake.Demod[(1, 0x1B)] == (ifAm & 0xFF) && fake.Demod[(1, 0x19)] == ((ifAm >> 16) & 0x3F),
            "RTL-SDR: onda media (999 kHz) por muestreo directo de la rama Q");
        driver.SetFrequency(Frequency.FromKilohertz(98_000));
        Check(!driver.IsDirectSampling && fake.Demod[(0, 0x06)] == 0x80 && fake.Demod[(1, 0xB1)] == 0x1A && fake.Demod[(1, 0x15)] == 1, "RTL-SDR: vuelta a FM restablece la ruta del sintonizador");
        driver.SetGain(29.7f);
        Check((fake.Tuner[0x05] & 0x10) != 0 && (fake.Tuner[0x07] & 0x10) == 0 && (fake.Tuner[0x05] & 0x0F) > 0, "R820T: ganancia manual (LNA y mezclador fijos)");
        driver.SetGain(null);

        var source = new SdrRadioSource(driver) { ListenerProvince = Province.Madrid };
        var errors = new List<ErrorRaisedEvent>(); using var es = EventBus.Subscribe<ErrorRaisedEvent>((in ErrorRaisedEvent e) => errors.Add(e));
        await source.StartAsync(TuneRequest.ForFrequency(RadioBand.FM, Frequency.FromKilohertz(98_000)), CancellationToken.None);
        var buf = new float[4096]; long got = 0;
        bool ok = WaitFor(() => { got += source.ReadSamples(buf); return source.Rds.ProgramService == "RADIO 1" && source.State == PlaybackState.Reproduciendo; }, 30000);
        Check(ok && got > 0 && fake.Regs.ContainsKey((1, Rtl2832.UsbEpaCtl)), $"RTL-SDR → SdrRadioSource: audio y RDS «{source.Rds.ProgramService}» de extremo a extremo (búfer USB vaciado al empezar)");
        EventBus.DispatchPending();

        fake.Bulk!.Unplugged = true;
        Check(WaitFor(() => source.State == PlaybackState.Error) && !driver.IsOpen, "RTL-SDR: desconexión en caliente → estado Error y controlador cerrado");
        EventBus.DispatchPending();
        Check(errors.Any(e => e.Code == ErrorCode.DispositivoDesconectado), "RTL-SDR: se publica ErrorCode.DispositivoDesconectado");
        await source.DisposeAsync();
        int before = fake.Demod.Count; driver.Dispose();
        Check(fake.Demod.Count == before, "RTL-SDR: tras la desconexión, Dispose no vuelve a tocar el dispositivo");

        var nak = new FakeRtl(iq); var bad = new RtlSdrDriver(info with { DeviceName = "x" }, (fd, n) => new NoTunerTransport(nak));
        bool unsupported = false; try { bad.Open(1); } catch (HardwareException ex) when (ex.Code == ErrorCode.HardwareNoSoportado) { unsupported = true; }
        Check(unsupported && !bad.IsOpen, "RTL-SDR: sin R820T/R828D → HardwareNoSoportado y recursos liberados");
        EventBus.DispatchPending();
    }

    /// Transporte que no responde a ninguna dirección I²C (sintonizador no compatible).
    sealed class NoTunerTransport : IUsbTransport
    {
        readonly FakeRtl _inner; public NoTunerTransport(FakeRtl inner) => _inner = inner;
        public string DeviceName => "x"; public bool IsDetached => false;
        public int ControlTransfer(byte t, byte r, ushort v, ushort i, Span<byte> d, int ms) => (i >> 8) == 6 ? throw new HardwareException(ErrorCode.FalloUsb, "NAK") : _inner.ControlTransfer(t, r, v, i, d, ms);
        public IUsbBulkReader CreateBulkReader(byte e, int s, int c) => throw new InvalidOperationException();
        public void MarkDetached() { } public void Dispose() { }
    }

    // ---------------------------------------------------------------- Si470x simulado
    internal sealed class FakeSi : IUsbTransport
    {
        public readonly ushort[] R = new ushort[16]; public int Hid = -1; int _stcCountdown = -1; readonly List<ushort[]> _groups; int _g, _reads;
        public bool SeekUp; public int Writes;
        public FakeSi(List<ushort[]> groups, ushort deviceId = 0x1242) { _groups = groups; R[0] = deviceId; R[1] = 0x1053; R[0xA] = 0x0100 | 45; }
        public string DeviceName => "/dev/bus/usb/001/004"; public bool IsDetached => false;
        public int ControlTransfer(byte type, byte request, ushort value, ushort index, Span<byte> data, int ms)
        {
            Hid = index; int id = value & 0xFF;
            if (type == 0xA1 && request == 0x01)
            {
                Tick();
                if (id == 17) { data[0] = 17; for (int i = 0; i < 16; i++) { data[1 + 2 * i] = (byte)(R[i] >> 8); data[2 + 2 * i] = (byte)R[i]; } return data.Length; }
                int reg = id - 1; data[0] = (byte)id; data[1] = (byte)(R[reg] >> 8); data[2] = (byte)R[reg]; return 3;
            }

            if (type == 0x21 && request == 0x09)
            {
                Writes++; int reg = data[0] - 1; ushort v = (ushort)((data[1] << 8) | data[2]); R[reg] = v;
                if (reg == 3) { if ((v & 0x8000) != 0) { _stcCountdown = 2; R[0xB] = (ushort)(v & 0x3FF); } else R[0xA] &= 0xBFFF; }
                if (reg == 2) { if ((v & 0x0100) != 0) { SeekUp = (v & 0x0200) != 0; _stcCountdown = 3; R[0xB] = (ushort)((R[0xB] & 0x3FF) + (SeekUp ? 5 : -5)); } else R[0xA] &= 0xBFFF; }
                return data.Length;
            }

            throw new HardwareException(ErrorCode.FalloUsb, "petición desconocida");
        }
        void Tick()
        {
            if (_stcCountdown > 0 && --_stcCountdown == 0) R[0xA] |= 0x4000;
            if (_groups.Count > 0 && (++_reads % 2) == 0)
            {
                var g = _groups[_g++ % _groups.Count]; R[0xC] = g[0]; R[0xD] = g[1]; R[0xE] = g[2]; R[0xF] = g[3]; R[0xA] |= 0x8000 | 0x0800;
            }
        }
        public IUsbBulkReader CreateBulkReader(byte e, int s, int c) => throw new NotSupportedException();
        public void MarkDetached() { } public void Dispose() { }
    }

    internal sealed class FakeCapture : IPcmCapture
    {
        double _phase; public bool Started; public int SampleRate => 48_000; public int Channels => 2; public bool IsDisconnected { get; set; }
        public void Start() => Started = true; public void Stop() => Started = false; public void Dispose() { }
        public int Read(Span<short> d)
        {
            if (!Started) return 0; Thread.Sleep(1); int n = Math.Min(d.Length, 960) & ~1;
            for (int i = 0; i < n; i += 2) { short v = (short)(8000 * Math.Sin(_phase)); d[i] = v; d[i + 1] = v; _phase += 2 * Math.PI * 1000 / 48_000; }
            return n;
        }
    }

    static async Task Si470xTests()
    {
        ushort pi = 0xE212; var groups = new List<ushort[]>(); string ps = "RNE R5  ";
        for (int seg = 0; seg < 4; seg++) groups.Add(new ushort[] { pi, (ushort)((0 << 12) | seg), 0, (ushort)((ps[seg * 2] << 8) | ps[seg * 2 + 1]) });
        var fake = new FakeSi(groups); var capture = new FakeCapture();
        var info = new HardwareDeviceInfo(0x10C4, 0x818A, "/dev/bus/usb/001/004", HardwareKind.Si470x, "FM Radio");
        var rdsSeen = new List<RdsDataEvent>(); using var rs = EventBus.Subscribe<RdsDataEvent>((in RdsDataEvent e) => rdsSeen.Add(e));
        var driver = new Si470xDriver(info, 2, 17, (fd, n) => fake, id => capture);
        driver.Open(7);
        Check(driver.IsOpen && fake.Hid == 2 && (fake.R[2] & 0x0001) != 0 && (fake.R[4] & 0x1800) == 0x1800 && (fake.R[5] & 0x00F0) == 0x0010,
            "Si470x: encendido, RDS activo, desénfasis 50 µs, banda 87,5–108 MHz y paso de 100 kHz");
        driver.SetFrequency(Frequency.FromKilohertz(98_000));
        Check(driver.CurrentFrequency == Frequency.FromKilohertz(98_000) && (fake.R[3] & 0x3FF) == 105 && (fake.R[3] & 0x8000) == 0, "Si470x: sintonía 98,0 MHz (canal 105) con espera de STC");
        Check(WaitFor(() => driver.Rds.ProgramService == "RNE R5" && driver.Metrics.IsStereo, 3000) && driver.Rds.ProgramIdentification == pi,
            $"Si470x: RDS por hardware → PS «{driver.Rds.ProgramService}», PI {driver.Rds.ProgramIdentification:X4}, estéreo");
        EventBus.DispatchPending();
        Check(rdsSeen.Any(e => e.ProgramService == "RNE R5"), "Si470x: RdsDataEvent publicado (mismo intérprete de grupos que el SDR)");
        Check(driver.Metrics.LevelDbfs == 45 - 75 && driver.RssiDbuV == 45, $"Si470x: RSSI {driver.RssiDbuV} dBµV → nivel {driver.Metrics.LevelDbfs} dB");

        var source = new TunerRadioSource(driver);
        await source.StartAsync(TuneRequest.ForFrequency(RadioBand.FM, Frequency.FromKilohertz(98_000)), CancellationToken.None);
        var buf = new float[4096]; long got = 0;
        Check(WaitFor(() => { got += source.ReadSamples(buf); return source.State == PlaybackState.Reproduciendo && got > 0; }, 5000) && source.SampleRate == 48_000,
            "Si470x → TunerRadioSource: audio PCM de la tarjeta USB a 48 kHz");
        var found = await source.ScanAsync(+1, 10, CancellationToken.None);
        Check(found == Frequency.FromKilohertz(98_500) && source.Frequency == found && fake.SeekUp, $"Si470x: búsqueda por hardware hacia arriba → {found}");
        await source.DisposeAsync(); driver.Dispose();
        Check((fake.R[2] & 0x0040) != 0, "Si470x: apagado (DISABLE) al liberar");

        var notSi = new Si470xDriver(info, 2, 17, (fd, n) => new FakeSi(groups, 0x0000), id => new FakeCapture());
        bool rejected = false; try { notSi.Open(1); } catch (HardwareException ex) when (ex.Code == ErrorCode.HardwareNoSoportado) { rejected = true; }
        Check(rejected, "Si470x: dispositivo con otro fabricante rechazado");
        EventBus.DispatchPending();
    }
}
