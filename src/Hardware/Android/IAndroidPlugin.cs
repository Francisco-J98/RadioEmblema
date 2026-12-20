namespace RadioEmblema.Hardware.Android;

/// <summary>
/// Acceso al plugin nativo «RadioEmblema» (Kotlin). Solo se usa para arrancar el canal de control; el resto de la
/// comunicación viaja por <see cref="ControlChannelServer"/>. Se abstrae para poder probar el puente sin Android.
/// </summary>
public interface IAndroidPlugin
{
    /// <summary>Indica si el plugin está disponible (aplicación exportada para Android con el plugin incluido).</summary>
    bool IsAvailable { get; }

    /// <summary>Pide al plugin que se conecte al canal de control.</summary>
    /// <param name="socketName">Nombre del socket abstracto.</param>
    /// <param name="tokenHex">Testigo de 128 bits en hexadecimal.</param>
    /// <returns><c>true</c> si el plugin aceptó los parámetros.</returns>
    bool ConnectBridge(string socketName, string tokenHex);

    /// <summary>Pide al plugin que cierre el canal (el motor se apaga).</summary>
    void DisconnectBridge();

    /// <summary>Indica si el teléfono admite USB OTG en modo anfitrión.</summary>
    /// <returns><c>true</c> si hay USB anfitrión.</returns>
    bool IsUsbHostAvailable();

    /// <summary>Pide el permiso de notificaciones (Android 13+).</summary>
    void RequestNotificationPermission();
}
