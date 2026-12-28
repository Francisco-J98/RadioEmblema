using System;
using System.IO;

/// <summary>Localiza la raíz del proyecto (carpeta con <c>project.godot</c>) desde el directorio de ejecución.</summary>
static class RepoPaths
{
    private static readonly Lazy<string> RootPath = new(() =>
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir, "project.godot")))
            {
                return dir;
            }

            dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar));
        }

        throw new DirectoryNotFoundException("No se encontró project.godot por encima de " + AppContext.BaseDirectory);
    });

    /// <summary>Raíz del proyecto.</summary>
    public static string Root => RootPath.Value;

    /// <summary>Ruta absoluta de un archivo relativo a la raíz.</summary>
    /// <param name="relative">Ruta relativa con «/».</param>
    /// <returns>Ruta absoluta.</returns>
    public static string Of(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
}
