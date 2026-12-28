using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace RadioEmblema.Core.Utilities;

/// <summary>Gravedad de una entrada del registro.</summary>
public enum LogLevel
{
    /// <summary>Información de diagnóstico.</summary>
    Info = 0,

    /// <summary>Situación anómala recuperable.</summary>
    Aviso = 1,

    /// <summary>Error que afecta a una función.</summary>
    Error = 2,

    /// <summary>Fallo crítico (excepción no controlada).</summary>
    Critico = 3,
}

/// <summary>
/// Registro de la aplicación en disco, rotativo y seguro para varios hilos, independiente de Godot.
/// </summary>
/// <remarks>
/// <para><b>Ficheros:</b> escribe en <c>registro.log</c> dentro del directorio indicado a <see cref="Initialize"/>;
/// al superar <see cref="MaxFileBytes"/> lo renombra a <c>registro.1.log</c> (y así hasta
/// <see cref="MaxArchivedFiles"/>), descartando el más antiguo. El uso de disco queda acotado a ≈ 1,5 MiB.</para>
/// <para><b>Privacidad:</b> no registra direcciones de flujos con credenciales ni datos personales: los llamadores
/// pasan mensajes ya saneados; <see cref="Sanitize"/> elimina además la información de usuario de cualquier URL.</para>
/// <para><b>Memoria:</b> registrar asigna (formato del texto). Nunca se llama desde el hilo de audio ni desde
/// bucles por fotograma: solo ante eventos (errores, cambios de estado, arranque). Si el disco falla, el registro
/// se desactiva en silencio para no convertir un problema de almacenamiento en un cierre de la app.</para>
/// <para>Antes de <see cref="Initialize"/>, las entradas se conservan solo en memoria (<see cref="Recent"/>).</para>
/// </remarks>
public static class AppLog
{
    /// <summary>Tamaño máximo del fichero activo antes de rotar.</summary>
    public const long MaxFileBytes = 512 * 1024;

    /// <summary>Ficheros rotados que se conservan.</summary>
    public const int MaxArchivedFiles = 2;

    /// <summary>Entradas recientes que se guardan en memoria.</summary>
    public const int RecentCapacity = 64;

    /// <summary>Caracteres que se copian como máximo al exportar el registro (caben en el portapapeles de Android).</summary>
    public const int MaxExportChars = 100_000;

    /// <summary>Nombre del fichero activo.</summary>
    public const string FileName = "registro.log";

    private static readonly object Gate = new();
    private static readonly Queue<string> RecentEntries = new(RecentCapacity);
    private static string? _directory;
    private static StreamWriter? _writer;
    private static long _length;
    private static bool _diskDisabled;

    /// <summary>Se invoca (fuera del candado) tras registrar una entrada de nivel <see cref="LogLevel.Error"/> o superior.</summary>
    public static event Action<LogLevel, string>? ErrorLogged;

    /// <summary>Ruta completa del fichero activo, o <c>null</c> si el registro en disco no está activo.</summary>
    public static string? CurrentPath
    {
        get
        {
            lock (Gate)
            {
                return _directory is null || _diskDisabled ? null : Path.Combine(_directory, FileName);
            }
        }
    }

    /// <summary>Activa el registro en disco.</summary>
    /// <param name="directory">Directorio (se crea si no existe).</param>
    /// <returns><c>true</c> si se pudo abrir el fichero; <c>false</c> si se sigue solo en memoria.</returns>
    /// <exception cref="ArgumentException">Si <paramref name="directory"/> está vacío.</exception>
    public static bool Initialize(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        lock (Gate)
        {
            CloseWriter();
            _directory = directory;
            _diskDisabled = false;
            try
            {
                Directory.CreateDirectory(directory);
                OpenWriter();
                foreach (string entry in RecentEntries)
                {
                    WriteLine(entry);
                }

                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                _diskDisabled = true;
                return false;
            }
        }
    }

    /// <summary>Cierra el fichero (al salir de la app). Las entradas posteriores van solo a memoria.</summary>
    public static void Shutdown()
    {
        lock (Gate)
        {
            CloseWriter();
            _directory = null;
        }
    }

    /// <summary>Fuerza la escritura a disco de lo pendiente (p. ej. durante el arranque, para diagnosticar bloqueos).</summary>
    public static void Flush()
    {
        lock (Gate)
        {
            try
            {
                _writer?.Flush();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                CloseWriter();
                _diskDisabled = true;
            }
        }
    }

    /// <summary>Registra información.</summary>
    /// <param name="message">Mensaje en español.</param>
    public static void Info(string message) => Write(LogLevel.Info, message, null);

    /// <summary>Registra un aviso.</summary>
    /// <param name="message">Mensaje.</param>
    /// <param name="exception">Excepción asociada (opcional).</param>
    public static void Warning(string message, Exception? exception = null) => Write(LogLevel.Aviso, message, exception);

    /// <summary>Registra un error.</summary>
    /// <param name="message">Mensaje.</param>
    /// <param name="exception">Excepción asociada (opcional).</param>
    public static void Error(string message, Exception? exception = null) => Write(LogLevel.Error, message, exception);

    /// <summary>Registra un fallo crítico y fuerza la escritura a disco.</summary>
    /// <param name="message">Mensaje.</param>
    /// <param name="exception">Excepción asociada (opcional).</param>
    public static void Critical(string message, Exception? exception = null) => Write(LogLevel.Critico, message, exception);

    /// <summary>Copia de las últimas entradas (las más recientes al final).</summary>
    /// <returns>Entradas formateadas.</returns>
    public static string[] Recent()
    {
        lock (Gate)
        {
            return RecentEntries.ToArray();
        }
    }

    /// <summary>Lee el final del registro para que el usuario lo comparta. Si no hay fichero, usa las entradas en memoria.</summary>
    /// <param name="maxChars">Máximo de caracteres (se conservan los últimos).</param>
    /// <returns>Texto del registro. Asigna memoria: solo se llama al pulsar un botón.</returns>
    public static string ReadTail(int maxChars)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxChars);
        Flush();
        string text = string.Join(Environment.NewLine, Recent());
        if (CurrentPath is { } path)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                text = reader.ReadToEnd();
                string archived = Path.Combine(Path.GetDirectoryName(path)!, "registro.1.log");
                if (text.Length < maxChars && File.Exists(archived))
                {
                    text = File.ReadAllText(archived) + text; // El fichero activo acaba de rotar.
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Se mantienen las entradas en memoria.
            }
        }

        return text.Length <= maxChars ? text : text[^maxChars..];
    }

    /// <summary>
    /// Elimina credenciales de las URL presentes en un texto (<c>usuario:clave@</c>) y recorta su longitud.
    /// </summary>
    /// <param name="text">Texto de entrada.</param>
    /// <returns>Texto apto para registrar.</returns>
    public static string Sanitize(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(text.Length, 4096));
        int i = 0;
        while (i < text.Length && builder.Length < 4096)
        {
            int scheme = text.IndexOf("://", i, StringComparison.Ordinal);
            if (scheme < 0)
            {
                builder.Append(text, i, Math.Min(text.Length - i, 4096 - builder.Length));
                break;
            }

            int authorityStart = scheme + 3;
            builder.Append(text, i, authorityStart - i);
            int end = authorityStart;
            while (end < text.Length && text[end] is not ('/' or ' ' or '\n' or '\r' or '\t' or '"' or '\''))
            {
                end++;
            }

            int at = text.LastIndexOf('@', end - 1, end - authorityStart);
            if (at >= authorityStart)
            {
                builder.Append("***@");
                builder.Append(text, at + 1, end - at - 1);
            }
            else
            {
                builder.Append(text, authorityStart, end - authorityStart);
            }

            i = end;
        }

        return builder.ToString();
    }

    private static void Write(LogLevel level, string message, Exception? exception)
    {
        string line = Format(level, message, exception);
        lock (Gate)
        {
            if (RecentEntries.Count == RecentCapacity)
            {
                RecentEntries.Dequeue();
            }

            RecentEntries.Enqueue(line);
            if (_writer is not null)
            {
                try
                {
                    if (_length > MaxFileBytes)
                    {
                        Rotate();
                    }

                    WriteLine(line);
                    if (level >= LogLevel.Error)
                    {
                        _writer?.Flush();
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
                {
                    CloseWriter();
                    _diskDisabled = true;
                }
            }
        }

        if (level >= LogLevel.Error)
        {
            ErrorLogged?.Invoke(level, message);
        }
    }

    private static string Format(LogLevel level, string message, Exception? exception)
    {
        string stamp = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture);
        string tag = level switch
        {
            LogLevel.Info => "INFO ",
            LogLevel.Aviso => "AVISO",
            LogLevel.Error => "ERROR",
            _ => "CRÍTICO",
        };

        string text = $"{stamp} [{tag}] [hilo {Environment.CurrentManagedThreadId}] {Sanitize(message)}";
        return exception is null ? text : $"{text}{Environment.NewLine}    {Sanitize(exception.ToString()).Replace("\n", "\n    ", StringComparison.Ordinal)}";
    }

    private static void OpenWriter()
    {
        string path = Path.Combine(_directory!, FileName);
        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.None);
        _length = stream.Length;
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = false };
    }

    private static void CloseWriter()
    {
        try
        {
            _writer?.Flush();
            _writer?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // El disco ya falló: no hay nada más que hacer con este fichero.
        }

        _writer = null;
    }

    private static void WriteLine(string line)
    {
        _writer!.WriteLine(line);
        _length += Encoding.UTF8.GetByteCount(line) + Environment.NewLine.Length;
    }

    private static void Rotate()
    {
        CloseWriter();
        string directory = _directory!;
        string Archived(int n) => Path.Combine(directory, $"registro.{n}.log");
        File.Delete(Archived(MaxArchivedFiles));
        for (int n = MaxArchivedFiles - 1; n >= 1; n--)
        {
            if (File.Exists(Archived(n)))
            {
                File.Move(Archived(n), Archived(n + 1), overwrite: true);
            }
        }

        File.Move(Path.Combine(directory, FileName), Archived(1), overwrite: true);
        OpenWriter();
    }
}
