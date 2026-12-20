#if TOOLS
using Godot;

namespace RadioEmblema.Editor;

/// <summary>
/// Complemento de exportación Android (Godot 4.8): añade el AAR del plugin nativo, sus dependencias Maven y el
/// <c>intent-filter</c> de conexión USB a la actividad.
/// </summary>
/// <remarks>
/// <para>Requiere <c>gradle_build/use_gradle_build=true</c> en el preajuste Android (ya configurado).</para>
/// <para>Las versiones de las dependencias coinciden con <c>android/radioemblema-plugin/plugin/build.gradle.kts</c> y son compatibles con
/// la plantilla Gradle de Godot 4.8 (AGP 8.13.2, compileSdk 36, Kotlin 2.1.21).</para>
/// </remarks>
[Tool]
public partial class RadioEmblemaExportPlugin : EditorExportPlugin
{
    /// <summary>Nombre del plugin (coincide con el del singleton JNI).</summary>
    public const string PluginName = "RadioEmblema";

    private static readonly string[] Dependencies =
    [
        "androidx.core:core-ktx:1.17.0",
        "androidx.media:media:1.8.0",
        "androidx.media3:media3-common:1.11.1",
        "androidx.media3:media3-session:1.11.1",
    ];

    /// <summary>
    /// Contenido añadido a la actividad de Godot. Godot 4.8 lo copia también en el <c>activity-alias</c> exportado
    /// (el lanzador), que es el que recibe el aviso del sistema al conectar un receptor USB.
    /// </summary>
    private const string ActivityContents =
        "            <intent-filter>\n" +
        "                <action android:name=\"android.hardware.usb.action.USB_DEVICE_ATTACHED\" />\n" +
        "            </intent-filter>\n" +
        "            <meta-data android:name=\"android.hardware.usb.action.USB_DEVICE_ATTACHED\" android:resource=\"@xml/radioemblema_usb_filter\" />\n";

    /// <inheritdoc />
    public override string _GetName() => PluginName;

    /// <inheritdoc />
    public override bool _SupportsPlatform(EditorExportPlatform platform) => platform is EditorExportPlatformAndroid;

    /// <inheritdoc />
    public override string[] _GetAndroidLibraries(EditorExportPlatform platform, bool debug) =>
        [debug ? "radioemblema/bin/RadioEmblema-debug.aar" : "radioemblema/bin/RadioEmblema-release.aar"];

    /// <inheritdoc />
    public override string[] _GetAndroidDependencies(EditorExportPlatform platform, bool debug) => Dependencies;

    /// <inheritdoc />
    public override string _GetAndroidManifestActivityElementContents(EditorExportPlatform platform, bool debug) => ActivityContents;
}
#endif
