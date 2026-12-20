using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;

namespace RadioEmblema.Core.Utilities;

/// <summary>
/// Búfer circular sin bloqueos para un productor y un consumidor (SPSC), pensado para pasar
/// muestras de audio/IQ entre el hilo de red/USB y el hilo de audio.
/// </summary>
/// <typeparam name="T">Tipo de muestra sin referencias (float, short, byte…).</typeparam>
/// <remarks>
/// <para>Memoria: un único array se reserva en el constructor; después ninguna operación asigna.</para>
/// <para>Capacidad: se redondea a potencia de dos para sustituir el módulo por una máscara AND.</para>
/// <para>Concurrencia: correcto con exactamente un hilo escritor y un hilo lector simultáneos.
/// Los índices son contadores monótonos de 64 bits (no desbordan en la práctica) publicados con
/// semántica acquire/release mediante <see cref="Volatile"/>.</para>
/// <para>Complejidad: <see cref="Write"/> y <see cref="Read"/> son O(n) en elementos copiados, con como
/// mucho dos copias de bloque (vectorizadas por <see cref="Span{T}.CopyTo"/>).</para>
/// </remarks>
public sealed class RingBuffer<T>
    where T : unmanaged
{
    private readonly T[] _buffer;
    private readonly int _mask;

    // Separación en líneas de caché distintas para evitar «false sharing» entre productor y consumidor.
    private PaddedCounter _writeIndex;
    private PaddedCounter _readIndex;

    /// <summary>Crea el búfer.</summary>
    /// <param name="minimumCapacity">Capacidad mínima deseada (se redondea a potencia de dos, máx. 2^30).</param>
    /// <exception cref="ArgumentOutOfRangeException">Si la capacidad no es válida.</exception>
    public RingBuffer(int minimumCapacity)
    {
        Guard.InRange(minimumCapacity, 2, 1 << 30, nameof(minimumCapacity));
        int capacity = (int)BitOperations.RoundUpToPowerOf2((uint)minimumCapacity);
        _buffer = GC.AllocateUninitializedArray<T>(capacity, pinned: false);
        _mask = capacity - 1;
    }

    /// <summary>Capacidad total en elementos (potencia de dos).</summary>
    public int Capacity => _buffer.Length;

    /// <summary>Elementos disponibles para leer (instantánea; seguro desde cualquiera de los dos hilos).</summary>
    public int AvailableToRead
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (int)(Volatile.Read(ref _writeIndex.Value) - Volatile.Read(ref _readIndex.Value));
    }

    /// <summary>Espacio libre para escribir.</summary>
    public int AvailableToWrite => Capacity - AvailableToRead;

    /// <summary>Nivel de llenado en [0, 1] (útil para histéresis de almacenamiento previo).</summary>
    public float FillRatio => AvailableToRead / (float)Capacity;

    /// <summary>
    /// Escribe tantos elementos como quepan. Solo debe llamarlo el hilo productor.
    /// </summary>
    /// <param name="source">Elementos a escribir.</param>
    /// <returns>Elementos escritos realmente (puede ser menor si el búfer está lleno).</returns>
    public int Write(ReadOnlySpan<T> source)
    {
        long write = _writeIndex.Value; // Solo este hilo lo modifica.
        long read = Volatile.Read(ref _readIndex.Value);
        int free = Capacity - (int)(write - read);
        int count = Math.Min(free, source.Length);
        if (count <= 0)
        {
            return 0;
        }

        int start = (int)(write & _mask);
        int firstChunk = Math.Min(count, Capacity - start);
        source[..firstChunk].CopyTo(_buffer.AsSpan(start, firstChunk));
        if (count > firstChunk)
        {
            source.Slice(firstChunk, count - firstChunk).CopyTo(_buffer.AsSpan(0, count - firstChunk));
        }

        Volatile.Write(ref _writeIndex.Value, write + count);
        return count;
    }

    /// <summary>
    /// Escribe todos los elementos descartando los más antiguos si no caben. Solo para el productor y
    /// cuando el consumidor esté detenido o la pérdida sea aceptable (p. ej. vúmetro).
    /// </summary>
    /// <param name="source">Elementos a escribir.</param>
    /// <returns>Elementos antiguos descartados.</returns>
    /// <remarks>No es seguro si el consumidor lee simultáneamente; úsese <see cref="Write"/> en el flujo de audio.</remarks>
    public int WriteOverwrite(ReadOnlySpan<T> source)
    {
        if (source.Length > Capacity)
        {
            source = source[^Capacity..];
        }

        int overflow = Math.Max(0, source.Length - AvailableToWrite);
        if (overflow > 0)
        {
            Volatile.Write(ref _readIndex.Value, Volatile.Read(ref _readIndex.Value) + overflow);
        }

        Write(source);
        return overflow;
    }

    /// <summary>Lee y consume hasta <c>destination.Length</c> elementos. Solo para el hilo consumidor.</summary>
    /// <param name="destination">Destino.</param>
    /// <returns>Elementos leídos.</returns>
    public int Read(Span<T> destination)
    {
        int count = Peek(destination);
        if (count > 0)
        {
            Volatile.Write(ref _readIndex.Value, _readIndex.Value + count);
        }

        return count;
    }

    /// <summary>Copia elementos sin consumirlos. Solo para el hilo consumidor.</summary>
    /// <param name="destination">Destino.</param>
    /// <returns>Elementos copiados.</returns>
    public int Peek(Span<T> destination)
    {
        long read = _readIndex.Value;
        long write = Volatile.Read(ref _writeIndex.Value);
        int count = Math.Min((int)(write - read), destination.Length);
        if (count <= 0)
        {
            return 0;
        }

        int start = (int)(read & _mask);
        int firstChunk = Math.Min(count, Capacity - start);
        _buffer.AsSpan(start, firstChunk).CopyTo(destination);
        if (count > firstChunk)
        {
            _buffer.AsSpan(0, count - firstChunk).CopyTo(destination[firstChunk..]);
        }

        return count;
    }

    /// <summary>Descarta hasta <paramref name="count"/> elementos sin copiarlos. Solo para el consumidor.</summary>
    /// <param name="count">Elementos a descartar.</param>
    /// <returns>Elementos descartados.</returns>
    public int Skip(int count)
    {
        int skipped = Math.Clamp(count, 0, AvailableToRead);
        Volatile.Write(ref _readIndex.Value, _readIndex.Value + skipped);
        return skipped;
    }

    /// <summary>
    /// Vacía el búfer descartando lo pendiente. Solo para el hilo consumidor (modifica el índice de lectura),
    /// o con ambos hilos detenidos.
    /// </summary>
    public void Clear() => Volatile.Write(ref _readIndex.Value, Volatile.Read(ref _writeIndex.Value));
}

/// <summary>
/// Contador de 64 bits rodeado de relleno para aislarlo en su propia línea de caché (evita «false sharing»).
/// Se declara fuera de <see cref="RingBuffer{T}"/> porque el CLR no admite diseño explícito en tipos genéricos.
/// </summary>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit, Size = 128)]
internal struct PaddedCounter
{
    /// <summary>Valor del contador (en el centro de 128 bytes de relleno).</summary>
    [System.Runtime.InteropServices.FieldOffset(64)]
    public long Value;
}
