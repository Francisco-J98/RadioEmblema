using System;
using System.Buffers;

namespace RadioEmblema.Core.Utilities;

/// <summary>
/// Alquiler RAII de un array de <see cref="ArrayPool{T}.Shared"/>: <c>using var tmp = PooledArray&lt;float&gt;.Rent(n);</c>.
/// Garantiza la devolución determinista al pool y expone solo la longitud solicitada.
/// </summary>
/// <typeparam name="T">Tipo de elemento.</typeparam>
/// <remarks>
/// Es una <c>ref struct</c>: no puede copiarse al montón ni capturarse, lo que impide devolver dos veces
/// el mismo array por accidente. Coste: O(1) por alquiler/devolución, sin asignaciones tras el calentamiento del pool.
/// </remarks>
public ref struct PooledArray<T>
{
    private T[]? _array;

    private PooledArray(T[] array, int length)
    {
        _array = array;
        Length = length;
    }

    /// <summary>Longitud útil solicitada.</summary>
    public int Length { get; }

    /// <summary>Vista de la parte útil del array alquilado.</summary>
    /// <exception cref="ObjectDisposedException">Si ya se ha devuelto.</exception>
    public Span<T> Span => _array is null
        ? throw new ObjectDisposedException(nameof(PooledArray<T>))
        : _array.AsSpan(0, Length);

    /// <summary>Alquila un array de al menos <paramref name="length"/> elementos.</summary>
    /// <param name="length">Longitud útil (≥ 0).</param>
    /// <param name="clear">Si es <c>true</c>, pone a cero la parte útil.</param>
    /// <returns>El alquiler.</returns>
    public static PooledArray<T> Rent(int length, bool clear = false)
    {
        Guard.InRange(length, 0, int.MaxValue, nameof(length));
        T[] array = ArrayPool<T>.Shared.Rent(length);
        if (clear)
        {
            Array.Clear(array, 0, length);
        }

        return new PooledArray<T>(array, length);
    }

    /// <summary>Devuelve el array al pool (idempotente).</summary>
    public void Dispose()
    {
        T[]? array = _array;
        if (array is not null)
        {
            _array = null;
            ArrayPool<T>.Shared.Return(array);
        }
    }
}
