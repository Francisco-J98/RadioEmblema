#if GODOT
using Godot;

namespace RadioEmblema.Hardware.Android;

/// <summary>
/// Implementación de <see cref="IAndroidPlugin"/> sobre el singleton JNI que Godot 4.8 crea para los plugins Android v2
/// (<c>Engine.GetSingleton("RadioEmblema")</c>).
/// </summary>
/// <remarks>
/// Debe usarse desde el hilo principal de Godot (las llamadas JNI del singleton se hacen en ese hilo). Fuera de Android,
/// o si el plugin no se exportó, <see cref="IsAvailable"/> es <c>false</c> y el resto de llamadas no hacen nada.
/// </remarks>
public sealed class GodotAndroidPlugin : IAndroidPlugin
{
    /// <summary>Nombre del plugin (coincide con <c>getPluginName()</c> en Kotlin).</summary>
    public const string SingletonName = "RadioEmblema";

    private readonly GodotObject? _singleton;

    /// <summary>Localiza el singleton del plugin.</summary>
    public GodotAndroidPlugin()
    {
        if (OS.GetName() == "Android" && Engine.HasSingleton(SingletonName))
        {
            _singleton = Engine.GetSingleton(SingletonName);
        }
    }

    /// <inheritdoc />
    public bool IsAvailable => _singleton is not null;

    /// <inheritdoc />
    public bool ConnectBridge(string socketName, string tokenHex) =>
        _singleton is not null && _singleton.Call("connectBridge", socketName, tokenHex).AsBool();

    /// <inheritdoc />
    public void DisconnectBridge() => _singleton?.Call("disconnectBridge");

    /// <inheritdoc />
    public bool IsUsbHostAvailable() => _singleton is not null && _singleton.Call("isUsbHostAvailable").AsBool();

    /// <inheritdoc />
    public void RequestNotificationPermission() => _singleton?.Call("requestNotificationPermission");
}
#endif
