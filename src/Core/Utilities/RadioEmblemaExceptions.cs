using System;
using RadioEmblema.Core.Models;

namespace RadioEmblema.Core.Utilities;

/// <summary>
/// Excepción base tipada de RadioEmblema. Lleva un <see cref="Models.ErrorCode"/> para que la UI muestre
/// un mensaje en español sin analizar texto, y para que los manejadores puedan decidir la recuperación.
/// </summary>
public class RadioEmblemaException : Exception
{
    /// <summary>Crea la excepción.</summary>
    /// <param name="code">Código de error.</param>
    /// <param name="message">Mensaje en español, apto para el usuario.</param>
    /// <param name="innerException">Causa original, opcional.</param>
    public RadioEmblemaException(ErrorCode code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }

    /// <summary>Código de error tipado.</summary>
    public ErrorCode Code { get; }
}

/// <summary>El catálogo de emisoras no se ha podido leer o validar.</summary>
public sealed class StationCatalogException : RadioEmblemaException
{
    /// <summary>Crea la excepción.</summary>
    /// <param name="message">Mensaje en español.</param>
    /// <param name="innerException">Causa original.</param>
    public StationCatalogException(string message, Exception? innerException = null)
        : base(ErrorCode.CatalogoInvalido, message, innerException)
    {
    }
}

/// <summary>Error de comunicación con un receptor USB.</summary>
public class HardwareException : RadioEmblemaException
{
    /// <summary>Crea la excepción.</summary>
    /// <param name="code">Código de error.</param>
    /// <param name="message">Mensaje en español.</param>
    /// <param name="innerException">Causa original.</param>
    public HardwareException(ErrorCode code, string message, Exception? innerException = null)
        : base(code, message, innerException)
    {
    }
}

/// <summary>El receptor USB se ha desconectado en caliente.</summary>
public sealed class HardwareDisconnectedException : HardwareException
{
    /// <summary>Crea la excepción.</summary>
    /// <param name="deviceName">Nombre del dispositivo afectado.</param>
    public HardwareDisconnectedException(string deviceName)
        : base(ErrorCode.DispositivoDesconectado, $"El receptor USB «{deviceName}» se ha desconectado.")
    {
        DeviceName = deviceName;
    }

    /// <summary>Nombre del dispositivo desconectado.</summary>
    public string DeviceName { get; }
}

/// <summary>Fallo de conexión con un flujo por Internet.</summary>
public sealed class StreamConnectionException : RadioEmblemaException
{
    /// <summary>Crea la excepción.</summary>
    /// <param name="url">URL afectada.</param>
    /// <param name="message">Mensaje en español.</param>
    /// <param name="innerException">Causa original.</param>
    public StreamConnectionException(Uri url, string message, Exception? innerException = null)
        : base(ErrorCode.RedNoDisponible, message, innerException)
    {
        Url = url;
    }

    /// <summary>URL del flujo.</summary>
    public Uri Url { get; }
}
