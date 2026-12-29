using System;
using System.Diagnostics;
using System.IO;
using SharpFuzz;

namespace RadioEmblema.Laboratorio;

/// <summary>Punto de entrada: <c>fuzz</c> (libFuzzer), <c>repetir</c> (corpus guardado) y <c>dif</c> (órdenes diferenciales).</summary>
public static class Program
{
    public static int Main(string[] args)
    {
        if (args is [{ } joined] && joined.StartsWith("fuzz:", StringComparison.Ordinal))
        {
            args = joined.Split(':'); // libfuzzer-dotnet solo pasa un argumento.
        }

        switch (args.Length > 0 ? args[0] : string.Empty)
        {
            case "fuzz" when args.Length >= 2:
                FuzzTarget target = Target(args[1]);
                Fuzzer.LibFuzzer.Run(data => target(data));
                return 0;
            case "repetir" when args.Length >= 3:
                return Replay(args[1], args[2]);
            case "control" when args.Length >= 2:
                return NativeTargets.Control(args[1]);
            case "dif":
                return DifferentialCommands.Run(Console.In, Console.Out);
            default:
                Console.Error.WriteLine("Uso: fuzz <objetivo> | repetir <objetivo> <archivo o carpeta> | control <error> | dif\nObjetivos: " + string.Join(", ", FuzzTargets.Names) + ", " + string.Join(", ", NativeTargets.Names));
                return 2;
        }
    }

    private static FuzzTarget Target(string name) => NativeTargets.Find(name) ?? FuzzTargets.Get(name);

    private static int Replay(string name, string path)
    {
        FuzzTarget target = Target(name);
        string[] files = Directory.Exists(path) ? Directory.GetFiles(path) : [path];
        int failures = 0;
        foreach (string file in files)
        {
            byte[] data = File.ReadAllBytes(file);
            var clock = Stopwatch.StartNew();
            try
            {
                target(data);
            }
            catch (Exception ex)
            {
                failures++;
                Console.WriteLine($"FALLO {name} {Path.GetFileName(file)} ({data.Length} bytes): {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
            }

            if (clock.ElapsedMilliseconds > 1_000)
            {
                failures++;
                Console.WriteLine($"LENTO {name} {Path.GetFileName(file)} ({data.Length} bytes): {clock.ElapsedMilliseconds} ms");
            }
        }

        Console.WriteLine($"{name}: {files.Length} entradas, {failures} fallos");
        return failures == 0 ? 0 : 1;
    }
}
