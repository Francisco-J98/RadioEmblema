#if GODOT
using System;
using RadioEmblema.Core.Events;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using GodotFileAccess = Godot.FileAccess;

namespace RadioEmblema.Data;

/// <summary>
/// Adaptador entre el repositorio (C# puro) y el sistema de archivos de Godot: lee el catálogo embebido
/// en el paquete (<c>res://</c>) y la caché de sincronización en el almacenamiento de usuario (<c>user://</c>).
/// </summary>
/// <remarks>
/// Solo se compila dentro de Godot (símbolo <c>GODOT</c>), de modo que el núcleo y el repositorio siguen
/// siendo comprobables con <c>dotnet test</c> sin el motor.
/// </remarks>
public static class GodotStationDataSource
{
    /// <summary>Ruta del catálogo embebido en el APK.</summary>
    public const string EmbeddedPath = "res://assets/data/spain_stations.json";

    /// <summary>Ruta de la caché de sincronización (JSON comprimido con GZip).</summary>
    public const string CachePath = "user://cache/spain_stations.json.gz";

    /// <summary>
    /// Carga la caché si existe y es válida; si no, el catálogo embebido. Nunca deja el repositorio vacío
    /// salvo que el propio APK esté dañado, en cuyo caso publica un <see cref="ErrorRaisedEvent"/>.
    /// </summary>
    /// <param name="repository">Repositorio de destino.</param>
    /// <returns>Origen cargado, o <c>null</c> si no se pudo cargar nada.</returns>
    public static CatalogOrigin? LoadInto(SpainStationsRepo repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        byte[] cache = GodotFileAccess.FileExists(CachePath) ? GodotFileAccess.GetFileAsBytes(CachePath) : Array.Empty<byte>();
        byte[] embedded = GodotFileAccess.GetFileAsBytes(EmbeddedPath);
        try
        {
            return repository.LoadWithFallback(cache, embedded);
        }
        catch (StationCatalogException ex)
        {
            EventBus.Post(new ErrorRaisedEvent(ex.Code, "No se ha podido cargar el catálogo de emisoras integrado.", ex));
            return null;
        }
    }

    /// <summary>
    /// Guarda la caché de sincronización de forma atómica (archivo temporal + renombrado) para que un cierre
    /// inesperado nunca deje una caché a medias.
    /// </summary>
    /// <param name="data">Bytes GZip del catálogo.</param>
    /// <param name="cancellationToken">Cancelación (no usada: la escritura es breve).</param>
    /// <returns>Tarea completada.</returns>
    public static System.Threading.Tasks.Task SaveCacheAsync(byte[] data, System.Threading.CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        string directory = Godot.ProjectSettings.GlobalizePath("user://cache");
        System.IO.Directory.CreateDirectory(directory);
        string final = Godot.ProjectSettings.GlobalizePath(CachePath);
        string temp = final + ".tmp";
        System.IO.File.WriteAllBytes(temp, data);
        System.IO.File.Move(temp, final, overwrite: true);
        return System.Threading.Tasks.Task.CompletedTask;
    }
}
#endif
