using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RadioEmblema.Audio.Streaming;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using Xunit;

namespace RadioEmblema.Tests;

/// <summary>Registro rotativo, red de seguridad de fallos críticos y selección de decodificador por plataforma.</summary>
public sealed class RobustezTests
{
    [Fact]
    public void Registro_RotaYAcotaElUsoDeDisco()
    {
        string dir = TestSupport.NewTempDir();
        Assert.True(AppLog.Initialize(dir));
        try
        {
            string line = new('x', 1000);
            for (int i = 0; i < 4_000; i++)
            {
                AppLog.Info($"{i} {line}");
            }

            AppLog.Error("Final");
        }
        finally
        {
            AppLog.Shutdown();
        }

        long total = 0;
        foreach (string file in Directory.GetFiles(dir, "registro*.log"))
        {
            total += new FileInfo(file).Length;
        }

        Assert.True(File.Exists(Path.Combine(dir, "registro.1.log")));
        Assert.True(File.Exists(Path.Combine(dir, "registro.2.log")));
        Assert.False(File.Exists(Path.Combine(dir, "registro.3.log")));
        Assert.True(total <= (AppLog.MaxArchivedFiles + 1) * (AppLog.MaxFileBytes + 4096), $"Uso de disco {total} bytes.");
        Assert.Contains("Final", File.ReadAllText(Path.Combine(dir, AppLog.FileName)));
    }

    [Fact]
    [Trait("Categoria", "Estres")]
    public void Registro_OchoHilosALaVez_SinPerderLineas()
    {
        string dir = TestSupport.NewTempDir();
        AppLog.Initialize(dir);
        try
        {
            Parallel.For(0, 8, t =>
            {
                for (int i = 0; i < 500; i++)
                {
                    AppLog.Warning($"hilo {t} entrada {i}");
                }
            });
        }
        finally
        {
            AppLog.Shutdown();
        }

        int lines = 0;
        foreach (string file in Directory.GetFiles(dir, "registro*.log"))
        {
            foreach (string line in File.ReadAllLines(file))
            {
                if (line.Contains("] hilo ", StringComparison.Ordinal) && line.Contains(" entrada ", StringComparison.Ordinal))
                {
                    lines++;
                }
            }
        }

        Assert.Equal(8 * 500, lines);
    }

    [Theory]
    [InlineData("Conectando a https://usuario:clave@ejemplo.es/directo", "https://***@ejemplo.es/directo")]
    [InlineData("http://ejemplo.es:8000/radio.mp3", "http://ejemplo.es:8000/radio.mp3")]
    [InlineData("sin url", "sin url")]
    public void Registro_SaneaCredencialesDeLasUrl(string input, string expected)
    {
        Assert.Contains(expected, AppLog.Sanitize(input));
        Assert.DoesNotContain("clave", AppLog.Sanitize(input));
    }

    [Fact]
    public void RedDeSeguridad_MarcaElFalloYLoEntregaUnaSolaVez()
    {
        string dir = TestSupport.NewTempDir();
        CrashGuard.Install(dir);
        CrashGuard.ReportCritical("una prueba", new InvalidOperationException("fallo simulado"));
        string? first = CrashGuard.ConsumePreviousCrash();
        Assert.NotNull(first);
        Assert.Contains("fallo simulado", first);
        Assert.Null(CrashGuard.ConsumePreviousCrash());
    }

    [Fact]
    public void RedDeSeguridad_TareasNoObservadas_NoTumbanElProceso()
    {
        CrashGuard.Install(TestSupport.NewTempDir());
        int before = CrashGuard.UnobservedTaskExceptions;
        StartFaultedTask();
        for (int i = 0; i < 20 && CrashGuard.UnobservedTaskExceptions == before; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Thread.Sleep(20);
        }

        Assert.True(CrashGuard.UnobservedTaskExceptions > before);
    }

    [Fact]
    public void Decodificador_PlataformaSinSoporte_LanzaFormatoNoSoportado()
    {
        if (PlatformAudioDecoders.IsSupported)
        {
            return; // En Android o Windows hay decodificador real.
        }

        var ex = Assert.Throws<RadioEmblemaException>(() => PlatformAudioDecoders.Create(StreamCodec.Mp3, 44_100, 2, default, default, 0));
        Assert.Equal(ErrorCode.FormatoNoSoportado, ex.Code);
        Assert.Throws<RadioEmblemaException>(() => MediaFoundationDecoder.Create(StreamCodec.Aac, 44_100, 2, default, default, 0));
    }

    [Theory]
    [InlineData(44_100, 2, 0x12, 0x10)]
    [InlineData(48_000, 2, 0x11, 0x90)]
    [InlineData(22_050, 1, 0x13, 0x88)]
    public void Decodificador_AudioSpecificConfigAac(int rate, int channels, byte b0, byte b1)
    {
        Span<byte> asc = stackalloc byte[2];
        Assert.Equal(2, MediaFoundationDecoder.WriteAacAudioSpecificConfig(rate, channels, asc));
        Assert.Equal(b0, asc[0]);
        Assert.Equal(b1, asc[1]);
    }

    [Fact]
    public void Decodificador_FrecuenciaAacNoEstandar_SeRechaza()
    {
        Assert.Throws<RadioEmblemaException>(() => MediaFoundationDecoder.WriteAacAudioSpecificConfig(44_000, 2, new byte[2]));
    }

    [Fact]
    public void Preferencias_Restablecer_ApartaLosArchivos()
    {
        string dir = TestSupport.NewTempDir();
        File.WriteAllText(Path.Combine(dir, RadioEmblema.Data.SettingsManager.FileName), "{}");
        File.WriteAllText(Path.Combine(dir, RadioEmblema.Data.SettingsManager.FileName + ".bak"), "{}");
        Assert.Equal(2, RadioEmblema.Data.SettingsManager.QuarantineFiles(dir));
        Assert.False(File.Exists(Path.Combine(dir, RadioEmblema.Data.SettingsManager.FileName)));
        Assert.Equal(2, Directory.GetFiles(dir, "*.apartado-*").Length);
    }

    [Fact]
    public async Task LimitesHttp_RechazanCuerposGigantes()
    {
        using var small = new System.Net.Http.ByteArrayContent(new byte[1000]);
        Assert.Equal(1000, (await HttpLimits.ReadBytesAsync(small, 1000, CancellationToken.None)).Length);

        using var declared = new System.Net.Http.ByteArrayContent(new byte[2000]);
        await Assert.ThrowsAsync<InvalidDataException>(() => HttpLimits.ReadBytesAsync(declared, 1000, CancellationToken.None));

        // Sin Content-Length declarado: se corta al superar el límite durante la lectura.
        using var undeclared = new System.Net.Http.StreamContent(new MemoryStream(new byte[5000]));
        undeclared.Headers.ContentLength = null;
        await Assert.ThrowsAsync<InvalidDataException>(() => HttpLimits.ReadBytesAsync(undeclared, 1000, CancellationToken.None));

        using var limited = new LengthLimitedStream(new MemoryStream(new byte[300]), 200);
        Assert.Throws<InvalidDataException>(() => limited.CopyTo(Stream.Null));
    }

    private static void StartFaultedTask()
    {
        _ = Task.Run(() => throw new InvalidOperationException("tarea olvidada"));
        Thread.Sleep(50);
    }
}

/// <summary>Formato en español sin datos de cultura del sistema (modo de globalización invariable).</summary>
public sealed class FormatoEspanolTests
{
    [Fact]
    public void Numeros_UsanComaDecimal()
    {
        Assert.Equal("4,5:1", string.Create(SpanishFormat.Numbers, $"{4.5:0.0}:1"));
    }

    [Fact]
    public void FechaLarga_EnEspanol()
    {
        Assert.Equal("20 de diciembre de 2026, 01:05", SpanishFormat.LongDateTime(new DateTimeOffset(2026, 12, 20, 1, 5, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void ElProyectoNoPideCulturasDelSistema()
    {
        foreach (string file in Directory.GetFiles(TestSupport.PathOf("src"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.EndsWith("SpanishFormat.cs", StringComparison.Ordinal))
            {
                continue; // Lo menciona en su documentación.
            }

            string code = File.ReadAllText(file);
            Assert.False(code.Contains("GetCultureInfo(\"", StringComparison.Ordinal) || code.Contains("new CultureInfo(\"", StringComparison.Ordinal), $"{file} usa una cultura concreta, que falla con InvariantGlobalization.");
        }
    }
}
