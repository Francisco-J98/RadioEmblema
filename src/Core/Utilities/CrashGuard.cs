using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RadioEmblema.Core.Utilities;

/// <summary>
/// Red de seguridad para fallos críticos: captura excepciones no controladas de cualquier hilo y tareas cuyo
/// error nadie observó, las registra en <see cref="AppLog"/> y deja una marca para avisar al usuario en el
/// siguiente arranque.
/// </summary>
/// <remarks>
/// <para><b>Excepciones de tareas no observadas:</b> se marcan como observadas (no tumban el proceso) y se
/// registran como error.</para>
/// <para><b>Excepciones no controladas en un hilo:</b> el runtime de .NET termina el proceso tras notificar; aquí solo
/// se garantiza que quede constancia en disco (registro + <c>ultimo_fallo.txt</c>) para mostrarla al volver a abrir.</para>
/// <para>Independiente de Godot. La instalación es idempotente y segura para varios hilos.</para>
/// </remarks>
public static class CrashGuard
{
    /// <summary>Nombre del fichero marcador del último fallo crítico.</summary>
    public const string MarkerFileName = "ultimo_fallo.txt";

    private const int MaxMarkerBytes = 16 * 1024;
    private static int _installed;
    private static string? _directory;
    private static int _unobservedCount;

    /// <summary>Número de excepciones de tareas no observadas capturadas desde la instalación.</summary>
    public static int UnobservedTaskExceptions => Volatile.Read(ref _unobservedCount);

    /// <summary>Instala los manejadores globales (una sola vez por proceso).</summary>
    /// <param name="directory">Directorio donde dejar el marcador de fallo (normalmente el del registro).</param>
    /// <exception cref="ArgumentException">Si <paramref name="directory"/> está vacío.</exception>
    public static void Install(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Volatile.Write(ref _directory, directory);
        if (Interlocked.Exchange(ref _installed, 1) == 1)
        {
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    /// <summary>
    /// Lee y borra la marca del último fallo crítico (si la hubo).
    /// </summary>
    /// <returns>Resumen del fallo anterior en español, o <c>null</c> si el último cierre fue normal.</returns>
    public static string? ConsumePreviousCrash()
    {
        string? directory = Volatile.Read(ref _directory);
        if (directory is null)
        {
            return null;
        }

        string path = Path.Combine(directory, MarkerFileName);
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var info = new FileInfo(path);
            string text = info.Length > MaxMarkerBytes ? "(marca de fallo demasiado grande)" : File.ReadAllText(path, Encoding.UTF8);
            File.Delete(path);
            string firstLine = text.Split('\n', 2)[0].Trim();
            return firstLine.Length == 0 ? "La aplicación se cerró inesperadamente." : firstLine;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning("No se pudo leer la marca del último fallo.", ex);
            return null;
        }
    }

    /// <summary>Registra una excepción crítica capturada por el llamador y deja la marca para el próximo arranque.</summary>
    /// <param name="context">Dónde ocurrió (en español).</param>
    /// <param name="exception">Excepción.</param>
    public static void ReportCritical(string context, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        AppLog.Critical($"Fallo crítico en {context}.", exception);
        WriteMarker(context, exception);
    }

    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        Exception exception = e.ExceptionObject as Exception ?? new InvalidOperationException(e.ExceptionObject?.ToString() ?? "Excepción desconocida.");
        AppLog.Critical(e.IsTerminating ? "Excepción no controlada: la aplicación se cerrará." : "Excepción no controlada.", exception);
        WriteMarker("un hilo de la aplicación", exception);
        AppLog.Shutdown();
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Interlocked.Increment(ref _unobservedCount);
        e.SetObserved();
        AppLog.Error("Error en una tarea en segundo plano que nadie esperaba.", e.Exception);
    }

    private static void WriteMarker(string context, Exception exception)
    {
        string? directory = Volatile.Read(ref _directory);
        if (directory is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(directory);
            string summary = $"La última sesión se cerró por un error en {context}: {AppLog.Sanitize(exception.Message)}";
            string body = $"{summary}\n{DateTimeOffset.Now:O}\n{AppLog.Sanitize(exception.ToString())}";
            if (body.Length > MaxMarkerBytes / 2)
            {
                body = body[..(MaxMarkerBytes / 2)];
            }

            File.WriteAllText(Path.Combine(directory, MarkerFileName), body, new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning("No se pudo guardar la marca de fallo.", ex);
        }
    }
}
