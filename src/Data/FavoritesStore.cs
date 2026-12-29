using System;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Threading;
using RadioEmblema.Core.Events;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;

namespace RadioEmblema.Data;

/// <summary>
/// Emisoras favoritas del usuario: guardar, quitar, consultar y recorrer en orden. Se apoya en
/// <see cref="SettingsManager"/> y guarda en disco en cuanto cambia algo, para que una favorita recién
/// guardada no se pierda aunque Android cierre la app en segundo plano.
/// </summary>
/// <remarks>
/// <para><b>Rendimiento:</b> <see cref="IsFavorite"/> es O(1) y no asigna (conjunto congelado reconstruido solo al
/// cambiar), por lo que la lista de emisoras puede consultarlo en cada fila dibujada.</para>
/// <para><b>Eventos:</b> cada cambio publica <see cref="FavoritesChangedEvent"/>.</para>
/// </remarks>
public sealed class FavoritesStore
{
    private readonly SettingsManager _settings;
    private FrozenSet<string> _set;
    private ImmutableArray<string> _source;

    /// <summary>Crea el almacén.</summary>
    /// <param name="settings">Gestor de preferencias ya cargado.</param>
    /// <exception cref="ArgumentNullException">Si es nulo.</exception>
    public FavoritesStore(SettingsManager settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _source = settings.Current.Favorites;
        _set = _source.ToFrozenSet(StringComparer.Ordinal);
    }

    /// <summary>Identificadores de las favoritas en el orden en que se guardaron.</summary>
    public ImmutableArray<string> Ids => _settings.Current.Favorites;

    /// <summary>Número de favoritas.</summary>
    public int Count => Ids.Length;

    /// <summary>Indica si una emisora es favorita (O(1), sin asignaciones).</summary>
    /// <param name="stationId">Identificador.</param>
    /// <returns><c>true</c> si está guardada.</returns>
    public bool IsFavorite(string? stationId)
    {
        if (stationId is null)
        {
            return false;
        }

        Refresh();
        return Volatile.Read(ref _set).Contains(stationId);
    }

    /// <summary>Guarda la emisora en favoritas o la quita si ya lo era.</summary>
    /// <param name="station">Emisora.</param>
    /// <returns><c>true</c> si tras la llamada es favorita.</returns>
    /// <exception cref="ArgumentNullException">Si es nula.</exception>
    /// <exception cref="InvalidOperationException">Si se ha alcanzado el máximo de favoritas.</exception>
    public bool Toggle(Station station)
    {
        ArgumentNullException.ThrowIfNull(station);
        return IsFavorite(station.Id) ? !Remove(station.Id) : Add(station.Id);
    }

    /// <summary>Guarda una emisora en favoritas (al final de la lista). No hace nada si ya lo era.</summary>
    /// <param name="stationId">Identificador válido.</param>
    /// <returns><c>true</c> (es favorita).</returns>
    /// <exception cref="ArgumentException">Si el identificador no es válido.</exception>
    /// <exception cref="InvalidOperationException">Si se ha alcanzado el máximo.</exception>
    public bool Add(string stationId)
    {
        if (!Station.IsValidId(stationId))
        {
            throw new ArgumentException("Identificador de emisora no válido.", nameof(stationId));
        }

        if (IsFavorite(stationId))
        {
            return true;
        }

        if (Count >= UserSettings.MaxFavorites)
        {
            throw new InvalidOperationException($"Solo se pueden guardar {UserSettings.MaxFavorites} emisoras favoritas.");
        }

        UserSettings next = _settings.Update(s => s with { Favorites = s.Favorites.Add(stationId) });
        Commit(stationId, true, next.Favorites.Length);
        return true;
    }

    /// <summary>Quita una emisora de favoritas.</summary>
    /// <param name="stationId">Identificador.</param>
    /// <returns><c>true</c> si estaba y se ha quitado.</returns>
    public bool Remove(string stationId)
    {
        if (!IsFavorite(stationId))
        {
            return false;
        }

        UserSettings next = _settings.Update(s => s with { Favorites = s.Favorites.Remove(stationId, StringComparer.Ordinal) });
        Commit(stationId, false, next.Favorites.Length);
        return true;
    }

    /// <summary>Mueve una favorita a otra posición (para ordenar las presintonías).</summary>
    /// <param name="stationId">Identificador.</param>
    /// <param name="newIndex">Nueva posición (se acota a la lista).</param>
    /// <returns><c>true</c> si se movió.</returns>
    public bool Move(string stationId, int newIndex)
    {
        int index = Ids.IndexOf(stationId, StringComparer.Ordinal);
        if (index < 0)
        {
            return false;
        }

        newIndex = Math.Clamp(newIndex, 0, Count - 1);
        if (newIndex == index)
        {
            return false;
        }

        _settings.Update(s => s with { Favorites = s.Favorites.RemoveAt(index).Insert(newIndex, stationId) });
        _settings.Save();
        return true;
    }

    /// <summary>
    /// Copia en <paramref name="results"/> los índices del repositorio de las favoritas que existen en el catálogo,
    /// en el orden de guardado. Las favoritas que ya no estén en el catálogo se omiten (no se borran: pueden volver
    /// tras una sincronización).
    /// </summary>
    /// <param name="repository">Repositorio de emisoras.</param>
    /// <param name="results">Destino.</param>
    /// <returns>Número de índices escritos.</returns>
    public int Resolve(SpainStationsRepo repository, Span<int> results)
    {
        ArgumentNullException.ThrowIfNull(repository);
        int written = 0;
        foreach (string id in Ids)
        {
            if (written >= results.Length)
            {
                break;
            }

            if (repository.TryGetIndex(id, out int index))
            {
                results[written++] = index;
            }
        }

        return written;
    }

    private void Commit(string stationId, bool isFavorite, int count)
    {
        Refresh();
        _settings.Save();
        EventBus.Post(new FavoritesChangedEvent(stationId, isFavorite, count));
    }

    private void Refresh()
    {
        ImmutableArray<string> current = _settings.Current.Favorites;
        if (current != _source)
        {
            _source = current;
            Volatile.Write(ref _set, current.ToFrozenSet(StringComparer.Ordinal));
        }
    }
}
