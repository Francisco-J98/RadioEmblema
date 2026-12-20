using System;

namespace RadioEmblema.Core.Models;

/// <summary>
/// Géneros de programación como máscara de bits: una emisora puede tener varios y el filtrado
/// se resuelve con una única operación AND (O(1), sin asignaciones).
/// </summary>
[Flags]
public enum StationGenre : uint
{
    /// <summary>Sin clasificar.</summary>
    Ninguno = 0,

    /// <summary>Generalista (magacines, tertulias, variedad).</summary>
    Generalista = 1u << 0,

    /// <summary>Informativa (noticias continuas).</summary>
    Informativa = 1u << 1,

    /// <summary>Deportiva.</summary>
    Deportes = 1u << 2,

    /// <summary>Éxitos actuales (radiofórmula).</summary>
    Exitos = 1u << 3,

    /// <summary>Música en español.</summary>
    MusicaEnEspanol = 1u << 4,

    /// <summary>Clásicos de los 70, 80 y 90.</summary>
    Clasicos = 1u << 5,

    /// <summary>Rock.</summary>
    Rock = 1u << 6,

    /// <summary>Dance y electrónica.</summary>
    Dance = 1u << 7,

    /// <summary>Música urbana y latina.</summary>
    Urbana = 1u << 8,

    /// <summary>Flamenco, rumba y copla.</summary>
    Flamenco = 1u << 9,

    /// <summary>Música clásica.</summary>
    Clasica = 1u << 10,

    /// <summary>Cultural y alternativa.</summary>
    Cultural = 1u << 11,

    /// <summary>Melódica / adulto contemporáneo.</summary>
    Melodica = 1u << 12,

    /// <summary>Religiosa.</summary>
    Religiosa = 1u << 13,

    /// <summary>Emisión en lengua cooficial (catalán, valenciano, gallego, euskera, aranés).</summary>
    LenguaCooficial = 1u << 14,

    /// <summary>Servicio público (RTVE y radiotelevisiones autonómicas).</summary>
    ServicioPublico = 1u << 15,

    /// <summary>Música independiente y alternativa.</summary>
    Alternativa = 1u << 16,

    /// <summary>Jazz, blues y músicas del mundo.</summary>
    Jazz = 1u << 17,
}
