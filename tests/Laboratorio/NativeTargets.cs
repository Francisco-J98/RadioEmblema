using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using RadioEmblema.Audio.Engine;
using RadioEmblema.Audio.Streaming;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using RadioEmblema.Hardware.Usb;

namespace RadioEmblema.Laboratorio;

/// <summary>
/// Objetivos de fuzzing del código con memoria nativa: el lector USB, el decodificador <c>AMediaCodec</c> y AAudio,
/// contra el sistema simulado de <c>nativo/falso_nativo.c</c> (compilado con ASan y UBSan). Véase <c>sanitizadores.sh</c>.
/// </summary>
public static unsafe class NativeTargets
{
    private const string Shim = "falso_nativo";
    private const int FakeFd = 1000;
    private static bool _ready;

    public static readonly string[] Names = ["nat-usb", "nat-mediacodec", "nat-aaudio"];

    public static FuzzTarget? Find(string name) => name switch
    {
        "nat-usb" => data => Run(data, Usb),
        "nat-mediacodec" => data => Run(data, MediaCodec),
        "nat-aaudio" => data => Run(data, AAudio),
        _ => null,
    };

    /// <summary>Comete un error de memoria a propósito para demostrar que la vigilancia correspondiente lo detiene.</summary>
    public static int Control(string kind)
    {
        Prepare();
        byte* p = (byte*)NativeMemory.AlignedAlloc(4096, 64);
        NativeMemory.Clear(p, 4096);
        switch (kind)
        {
            case "asan-fuera": falso_control(0, p, 4096); break;
            case "asan-liberada": NativeMemory.AlignedFree(p); falso_control(1, p, 0); break;
            case "asan-doble-free": NativeMemory.AlignedFree(p); NativeMemory.AlignedFree(p); break;
            case "ubsan-alineacion": falso_control(2, p, 0); break;
            case "ubsan-desbordamiento": falso_control(3, p, 1); break;
            case "guarda-fuera": Volatile.Write(ref p[4096], 1); break;
            case "guarda-liberada": NativeMemory.AlignedFree(p); Volatile.Write(ref p[0], 1); break;
            case "prestado-fuera": Volatile.Write(ref falso_reserva(100)[100], 1); break;
            default: return 2;
        }

        Console.WriteLine($"{kind}: NO DETECTADO");
        return 0;
    }

    private delegate void Body(ref Script script);

    /// <summary>La primera parte de los datos decide lo que hace C#; el resto, lo que responde el sistema simulado.</summary>
    private static void Run(ReadOnlySpan<byte> data, Body body)
    {
        Prepare();
        int split = Math.Min(data.Length, 32);
        fixed (byte* p = data)
        {
            falso_inicio(p + split, data.Length - split);
        }

        var script = new Script(data[..split]);
        body(ref script);
        falso_fin();
    }

    private static void Usb(ref Script s)
    {
        using var transport = new UsbDevFsTransport(FakeFd, "/dev/bus/usb/001/002");
        int size = 512 * (1 + (s.Next() & 7));
        int count = 2 + (s.Next() & 15);
        var reader = transport.CreateBulkReader(0x81, size, count);
        try
        {
            uint expected = 0;
            while (s.More)
            {
                int op = s.Next();
                if (op < 32)
                {
                    int length = op;
                    transport.ControlTransfer((byte)((op & 1) << 7), 0, 0, 0, new Span<byte>(falso_reserva(length), length), 100);
                }
                else if (op < 48)
                {
                    reader.Stop();
                }
                else if (op < 96)
                {
                    if (!reader.IsRunning)
                    {
                        reader.Stop();
                        expected = falso_usb_pos();
                        reader.Start();
                    }
                }
                else
                {
                    int length = op * 23;
                    byte* p = falso_reserva(length);
                    int n = reader.Read(new Span<byte>(p, length), 100);
                    for (int i = 0; i < n; i++)
                    {
                        if (p[i] != falso_usb_byte(expected++))
                        {
                            throw new InvalidOperationException($"Muestras USB perdidas o cambiadas en la posición {expected - 1}.");
                        }
                    }
                }
            }
        }
        catch (HardwareException)
        {
            // Desconexión o fallo del dispositivo: es la excepción prevista.
        }

        reader.Dispose();
        reader.Dispose();
        if (transport.IsDetached)
        {
            falso_usb_desconectado();
        }
        else if (falso_usb_en_vuelo() != 0)
        {
            throw new InvalidOperationException("Quedan URB en el núcleo tras liberar el lector.");
        }
    }

    private static void MediaCodec(ref Script s)
    {
        int kind = s.Next();
        Span<byte> csd = stackalloc byte[32];
        csd.Fill((byte)kind);
        MediaCodecDecoder decoder;
        try
        {
            decoder = (kind & 3) switch
            {
                0 => MediaCodecDecoder.CreateCore(StreamCodec.Mp3, 44_100, 2, default, default),
                1 => MediaCodecDecoder.CreateCore(StreamCodec.Aac, 48_000, 2, csd[..2], default),
                2 => MediaCodecDecoder.CreateCore(StreamCodec.Ogg, 44_100, 2, csd, csd[..20]),
                _ => MediaCodecDecoder.CreateCore(StreamCodec.Ogg, 48_000, 1, csd, default, kind),
            };
        }
        catch (RadioEmblemaException)
        {
            return;
        }

        using (decoder)
        {
            Span<byte> frame = stackalloc byte[2048];
            for (long time = 0; s.More; time++)
            {
                int op = s.Next();
                if (op < 8)
                {
                    decoder.Flush();
                }
                else if (op < 110)
                {
                    decoder.SubmitFrame(frame[..(op * 18)], time);
                }
                else
                {
                    int length = op - 109;
                    int n = decoder.DrainPcm(new Span<float>((float*)falso_reserva(length * 4), length));
                    if ((uint)n > (uint)length)
                    {
                        throw new InvalidOperationException("DrainPcm devuelve más muestras de las pedidas.");
                    }
                }
            }
        }
    }

    private sealed class Renderer : IAudioRenderer
    {
        public bool Fail;

        public void Render(Span<float> destination, int channels, int sampleRate)
        {
            destination.Fill(0.5f);
            if (Fail)
            {
                throw new InvalidOperationException("Fallo a propósito.");
            }
        }
    }

    private static void AAudio(ref Script s)
    {
        bool capture = (s.Next() & 1) != 0;
        var renderer = new Renderer();
        using var output = capture ? null : new AAudioOutput();
        using var input = capture ? new AAudioCapture(7) : null;
        Span<short> pcm = stackalloc short[512];
        while (s.More)
        {
            int op = s.Next();
            try
            {
                switch (op & 7)
                {
                    case 0:
                        output?.Start(renderer);
                        input?.Start();
                        break;
                    case 1:
                        output?.Stop();
                        input?.Stop();
                        break;
                    case 2:
                        renderer.Fail = !renderer.Fail;
                        break;
                    case 3 when capture:
                        falso_aaudio_error(-899);
                        break;
                    case 4:
                        input?.Read(pcm[..(op * 2)]);
                        break;
                    default:
                        falso_aaudio_bloque(op);
                        break;
                }
            }
            catch (RadioEmblemaException)
            {
                // El sistema simulado se ha negado a abrir el flujo.
            }
        }
    }

    private static void Prepare()
    {
        if (_ready)
        {
            return;
        }

        string path = Environment.GetEnvironmentVariable("FALSO_NATIVO") ?? throw new FileNotFoundException("Falta la variable FALSO_NATIVO (véase sanitizadores.sh).");
        nint shim = NativeLibrary.Load(path);
        DllImportResolver resolver = (name, _, _) => name is Shim or "libc" or "libmediandk.so" or "libaaudio.so" ? shim : 0;
        NativeLibrary.SetDllImportResolver(typeof(MediaCodecDecoder).Assembly, resolver);
        NativeLibrary.SetDllImportResolver(Assembly.GetExecutingAssembly(), resolver);
        _ready = true;
    }

    private ref struct Script(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _position;

        public readonly bool More => _position < _data.Length;

        public int Next() => _position < _data.Length ? _data[_position++] : 0;
    }

    [DllImport(Shim)] private static extern void falso_inicio(byte* data, int length);
    [DllImport(Shim)] private static extern void falso_fin();
    [DllImport(Shim)] private static extern byte* falso_reserva(int length);
    [DllImport(Shim)] private static extern byte falso_usb_byte(uint position);
    [DllImport(Shim)] private static extern uint falso_usb_pos();
    [DllImport(Shim)] private static extern int falso_usb_en_vuelo();
    [DllImport(Shim)] private static extern void falso_usb_desconectado();
    [DllImport(Shim)] private static extern int falso_aaudio_bloque(int frames);
    [DllImport(Shim)] private static extern void falso_aaudio_error(int code);
    [DllImport(Shim)] private static extern int falso_control(int kind, byte* p, int n);
}
