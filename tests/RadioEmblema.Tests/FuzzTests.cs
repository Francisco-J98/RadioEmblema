using System;
using System.IO;
using System.Text;
using System.Text.Json;
using RadioEmblema.Core.Events;
using RadioEmblema.Core.Models;
using RadioEmblema.Data;
using RadioEmblema.Hardware;
using RadioEmblema.Hardware.Android;
using Xunit;

namespace RadioEmblema.Tests;

/// <summary>
/// Pruebas de entrada hostil (fuzzing determinista): el canal de control con Android y el archivo de
/// preferencias nunca deben provocar excepciones distintas de las tipadas y documentadas.
/// </summary>
public sealed class FuzzTests
{
    private sealed class FakePlugin : IAndroidPlugin
    {
        public bool IsAvailable => true;

        public bool ConnectBridge(string socketName, string tokenHex) => true;

        public void DisconnectBridge()
        {
        }

        public bool IsUsbHostAvailable() => true;

        public void RequestNotificationPermission()
        {
        }
    }

    [Fact]
    [Trait("Categoria", "Estres")]
    public void CanalDeControl_TramasAleatorias_SoloFormatException()
    {
        using var bridge = new AndroidUsbBridge(new FakePlugin());
        IControlMessageHandler handler = bridge;
        var random = new Random(20_261_219);
        byte[] payload = new byte[ControlProtocol.MaxFrame];
        byte[] valid = new byte[ControlProtocol.MaxFrame];
        var types = Enum.GetValues<ControlMessageType>();
        int formatErrors = 0;

        for (int iteration = 0; iteration < 200_000; iteration++)
        {
            ControlMessageType type = random.Next(20) == 0 ? (ControlMessageType)random.Next(256) : types[random.Next(types.Length)];
            int length;
            if (random.Next(2) == 0)
            {
                length = random.Next(0, random.Next(2) == 0 ? 64 : 2048);
                random.NextBytes(payload.AsSpan(0, length));
            }
            else
            {
                // Trama válida mutada: forma correcta con algunos bytes alterados o recortada.
                length = BuildPlausible(type, valid, random);
                valid.AsSpan(0, length).CopyTo(payload);
                int mutations = random.Next(0, 4);
                for (int m = 0; m < mutations && length > 0; m++)
                {
                    payload[random.Next(length)] = (byte)random.Next(256);
                }

                if (random.Next(4) == 0 && length > 0)
                {
                    length = random.Next(length);
                }
            }

            var reader = new ControlFrameReader(type, payload.AsSpan(0, length));
            try
            {
                handler.OnMessage(ref reader);
            }
            catch (FormatException)
            {
                formatErrors++;
            }
            catch (Exception ex)
            {
                Assert.Fail($"Iteración {iteration}, tipo {type}, {length} bytes: excepción no tipada {ex.GetType().Name}: {ex.Message}");
            }

            if ((iteration & 1023) == 0)
            {
                EventBus.DispatchPending(int.MaxValue);
            }
        }

        EventBus.DispatchPending(int.MaxValue);
        Assert.True(formatErrors > 0);
    }

    [Fact]
    public void ControlFrameReader_LecturasFueraDeRango_LanzanFormatException()
    {
        byte[] data = [1, 2, 3];
        Assert.Throws<FormatException>(() =>
        {
            var reader = new ControlFrameReader(ControlMessageType.UsbDetached, data);
            reader.I32();
        });
        Assert.Throws<FormatException>(() =>
        {
            var reader = new ControlFrameReader(ControlMessageType.UsbDetached, new byte[] { 0xFF, 0xFF, 0x41 });
            reader.Str();
        });
        Assert.Throws<FormatException>(() =>
        {
            var reader = new ControlFrameReader(ControlMessageType.UsbDetached, new byte[] { 0x02, 0x00, 0xC3, 0x28 });
            reader.Str();
        });
    }

    [Fact]
    public void Preferencias_ArchivoAleatorio_CargaSinExcepcionYSaneado()
    {
        var random = new Random(4242);
        string dir = TestSupport.NewTempDir();
        string path = Path.Combine(dir, SettingsManager.FileName);
        var manager = new SettingsManager(dir);
        manager.Load();
        manager.Update(s => s with { Volume = 0.33f, Favorites = ["cadena-ser", "cope"] });
        Assert.True(manager.Save());
        byte[] validJson = File.ReadAllBytes(path);

        for (int i = 0; i < 3_000; i++)
        {
            byte[] content;
            switch (i % 3)
            {
                case 0:
                    content = new byte[random.Next(0, 4096)];
                    random.NextBytes(content);
                    break;
                case 1:
                    content = (byte[])validJson.Clone();
                    for (int m = 0; m < 1 + random.Next(6); m++)
                    {
                        content[random.Next(content.Length)] = (byte)random.Next(32, 127);
                    }

                    break;
                default:
                    content = Encoding.UTF8.GetBytes(HostileJson(random));
                    break;
            }

            File.WriteAllBytes(path, content);
            var loader = new SettingsManager(dir);
            UserSettings loaded = loader.Load();
            AssertSane(loaded);
        }
    }

    [Fact]
    public void Preferencias_ValoresExtremos_SeSanean()
    {
        string json = """
        {"esquema":1,"tema":"inexistente","estetica":"","banda":"XX","modo":"satelite","volumen":1e30,
         "fm_khz":-1,"am_khz":999999999,"provincia":"200",
         "paleta":{"fondo":"#zzz","superficie":"","botones":"#00000000","texto":"#000000FF","acento":"#000000FF"},
         "favoritas":["","x","x","../../etc/passwd","%s%s%s"],"ultima_emisora":"\u0000\u0001"}
        """;
        UserSettings parsed = SettingsManager.Parse(Encoding.UTF8.GetBytes(json));
        AssertSane(parsed);
    }

    [Fact]
    public void Preferencias_ArchivoEnorme_SeRechazaSinLeerloEntero()
    {
        string dir = TestSupport.NewTempDir();
        string path = Path.Combine(dir, SettingsManager.FileName);
        using (var stream = File.Create(path))
        {
            stream.SetLength(64L * 1024 * 1024);
        }

        var manager = new SettingsManager(dir);
        UserSettings loaded = manager.Load();
        AssertSane(loaded);
        Assert.NotNull(manager.LastError);
    }

    private static void AssertSane(UserSettings s)
    {
        Assert.InRange(s.Volume, 0f, 1f);
        Assert.True(Enum.IsDefined(s.ThemeMode));
        Assert.True(Enum.IsDefined(s.ViewStyle));
        Assert.True(Enum.IsDefined(s.Band));
        Assert.True(Enum.IsDefined(s.Mode));
        Assert.True(Enum.IsDefined(s.Province));
        Assert.True(FrequencyBand.FM.Contains(new Frequency(s.LastFmHz)), $"FM fuera de banda: {s.LastFmHz}");
        Assert.True(FrequencyBand.AM.Contains(new Frequency(s.LastAmHz)), $"OM fuera de banda: {s.LastAmHz}");
        Assert.True(s.Favorites.Length <= UserSettings.MaxFavorites);
        foreach (string id in s.Favorites)
        {
            Assert.False(string.IsNullOrWhiteSpace(id));
        }
    }

    private static string HostileJson(Random random)
    {
        var sb = new StringBuilder("{\"esquema\":1");
        string[] keys = ["tema", "estetica", "volumen", "fm_khz", "am_khz", "banda", "modo", "provincia", "favoritas", "ultima_emisora", "paleta", "ultima_sincronizacion"];
        foreach (string key in keys)
        {
            if (random.Next(3) == 0)
            {
                continue;
            }

            sb.Append(",\"").Append(key).Append("\":");
            sb.Append(random.Next(7) switch
            {
                0 => random.Next().ToString(),
                1 => "-" + random.NextInt64(),
                2 => "\"" + new string('a', random.Next(0, 5000)) + "\"",
                3 => RandomIdList(random),
                4 => "null",
                5 => "{\"fondo\":\"#zzz\",\"acento\":12}",
                _ => "1.5e308",
            });
        }

        return sb.Append('}').ToString();
    }

    private static string RandomIdList(Random random)
    {
        var sb = new StringBuilder("[");
        int count = random.Next(0, 400);
        for (int i = 0; i < count; i++)
        {
            sb.Append(i == 0 ? "\"" : ",\"").Append("id").Append(random.Next(50)).Append('"');
        }

        return sb.Append(']').ToString();
    }

    private static int BuildPlausible(ControlMessageType type, byte[] buffer, Random random)
    {
        var writer = new ControlFrameWriter(buffer, type);
        switch (type)
        {
            case ControlMessageType.MediaCommand:
                writer.U8((byte)random.Next(0, 12));
                break;
            case ControlMessageType.UsbDevices:
                int count = random.Next(0, 6);
                writer.U16((ushort)count);
                for (int i = 0; i < count; i++)
                {
                    WriteDevice(ref writer, random);
                }

                break;
            case ControlMessageType.UsbAttached:
                WriteDevice(ref writer, random);
                break;
            case ControlMessageType.UsbDetached:
                writer.Str("/dev/bus/usb/001/00" + random.Next(10));
                break;
            case ControlMessageType.UsbPermission:
                writer.Str("/dev/bus/usb/001/00" + random.Next(10));
                writer.U8((byte)random.Next(2));
                break;
            case ControlMessageType.UsbOpened:
                writer.I32(random.Next(-2, 5));
                writer.Str("/dev/bus/usb/001/002");
                writer.U8((byte)random.Next(0, 8));
                writer.I32(random.Next(-1, 100));
                writer.I32(random.Next(-1, 100));
                writer.Str("texto");
                writer.U8((byte)random.Next(256));
                break;
            default:
                writer.U16((ushort)random.Next(ushort.MaxValue));
                break;
        }

        // El escritor antepone longitud (2 bytes) y tipo (1 byte); el lector recibe solo la carga.
        int total = writer.Complete();
        Buffer.BlockCopy(buffer, FrameHeaderBytes, buffer, 0, total - FrameHeaderBytes);
        return total - FrameHeaderBytes;
    }

    private const int FrameHeaderBytes = 3;

    private static void WriteDevice(ref ControlFrameWriter writer, Random random)
    {
        writer.Str("/dev/bus/usb/001/00" + random.Next(10));
        writer.U16((ushort)(random.Next(2) == 0 ? 0x0BDA : random.Next(ushort.MaxValue)));
        writer.U16((ushort)(random.Next(2) == 0 ? 0x2838 : random.Next(ushort.MaxValue)));
        writer.Str(random.Next(2) == 0 ? string.Empty : "Receptor de prueba");
        writer.U8((byte)random.Next(0, 10));
        writer.U8((byte)random.Next(2));
    }
}
