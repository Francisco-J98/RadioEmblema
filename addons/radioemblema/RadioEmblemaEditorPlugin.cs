#if TOOLS
using Godot;

namespace RadioEmblema.Editor;

/// <summary>
/// Complemento del editor que registra <see cref="RadioEmblemaExportPlugin"/>. Se activa en
/// <c>Proyecto → Configuración del proyecto → Complementos</c> (ya viene activado en <c>project.godot</c>).
/// </summary>
[Tool]
public partial class RadioEmblemaEditorPlugin : EditorPlugin
{
    private RadioEmblemaExportPlugin? _exportPlugin;

    /// <summary>Registra el complemento de exportación al cargar el complemento.</summary>
    public override void _EnterTree()
    {
        _exportPlugin = new RadioEmblemaExportPlugin();
        AddExportPlugin(_exportPlugin);
    }

    /// <summary>Retira el complemento de exportación al desactivar el complemento.</summary>
    public override void _ExitTree()
    {
        if (_exportPlugin is not null)
        {
            RemoveExportPlugin(_exportPlugin);
            _exportPlugin = null;
        }
    }
}
#endif
