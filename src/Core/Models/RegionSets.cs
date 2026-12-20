using System;
using System.Numerics;

namespace RadioEmblema.Core.Models;

/// <summary>
/// Conjunto inmutable de provincias representado como máscara de 64 bits (52 provincias caben de sobra).
/// Pertenencia, unión e intersección son O(1) y no generan asignaciones.
/// </summary>
public readonly struct ProvinceSet : IEquatable<ProvinceSet>
{
    /// <summary>Máscara con los 52 bits de provincias activados.</summary>
    private const ulong AllMask = (1UL << 52) - 1UL;

    private readonly ulong _bits;

    private ProvinceSet(ulong bits) => _bits = bits & AllMask;

    /// <summary>Conjunto vacío.</summary>
    public static ProvinceSet Empty => default;

    /// <summary>Conjunto con todas las provincias de España.</summary>
    public static ProvinceSet All => new(AllMask);

    /// <summary>Máscara de bits subyacente (bit = código INE − 1).</summary>
    public ulong Bits => _bits;

    /// <summary>Indica si el conjunto está vacío.</summary>
    public bool IsEmpty => _bits == 0;

    /// <summary>Número de provincias del conjunto (popcount, O(1)).</summary>
    public int Count => BitOperations.PopCount(_bits);

    /// <summary>Crea un conjunto a partir de su máscara de bits.</summary>
    /// <param name="bits">Máscara; los bits superiores al 52 se descartan.</param>
    /// <returns>El conjunto.</returns>
    public static ProvinceSet FromBits(ulong bits) => new(bits);

    /// <summary>Crea un conjunto con una sola provincia.</summary>
    /// <param name="province">Provincia.</param>
    /// <returns>El conjunto.</returns>
    public static ProvinceSet Of(Province province) => new(BitFor(province));

    /// <summary>Indica si la provincia pertenece al conjunto.</summary>
    /// <param name="province">Provincia a comprobar.</param>
    /// <returns><c>true</c> si pertenece.</returns>
    public bool Contains(Province province) => (_bits & BitFor(province)) != 0;

    /// <summary>Devuelve un nuevo conjunto que incluye además la provincia indicada.</summary>
    /// <param name="province">Provincia a añadir.</param>
    /// <returns>Nuevo conjunto.</returns>
    public ProvinceSet With(Province province) => new(_bits | BitFor(province));

    /// <summary>Unión de conjuntos.</summary>
    /// <param name="other">Otro conjunto.</param>
    /// <returns>La unión.</returns>
    public ProvinceSet Union(ProvinceSet other) => new(_bits | other._bits);

    /// <summary>Indica si ambos conjuntos comparten alguna provincia.</summary>
    /// <param name="other">Otro conjunto.</param>
    /// <returns><c>true</c> si la intersección no es vacía.</returns>
    public bool Overlaps(ProvinceSet other) => (_bits & other._bits) != 0;

    /// <summary>Enumerador por valor (sin asignaciones) para usar en <c>foreach</c>.</summary>
    /// <returns>El enumerador.</returns>
    public Enumerator GetEnumerator() => new(_bits);

    /// <inheritdoc />
    public bool Equals(ProvinceSet other) => _bits == other._bits;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is ProvinceSet other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => _bits.GetHashCode();

    /// <summary>Igualdad por valor.</summary>
    public static bool operator ==(ProvinceSet left, ProvinceSet right) => left._bits == right._bits;

    /// <summary>Desigualdad por valor.</summary>
    public static bool operator !=(ProvinceSet left, ProvinceSet right) => left._bits != right._bits;

    private static ulong BitFor(Province province)
    {
        int index = (int)province - 1;
        if ((uint)index >= 52u)
        {
            throw new ArgumentOutOfRangeException(nameof(province), province, "Código de provincia INE no válido.");
        }

        return 1UL << index;
    }

    /// <summary>Enumerador de provincias que recorre los bits activos con <see cref="BitOperations.TrailingZeroCount(ulong)"/>.</summary>
    public struct Enumerator
    {
        private ulong _remaining;

        internal Enumerator(ulong bits)
        {
            _remaining = bits;
            Current = default;
        }

        /// <summary>Provincia actual.</summary>
        public Province Current { get; private set; }

        /// <summary>Avanza a la siguiente provincia.</summary>
        /// <returns><c>true</c> si hay más elementos.</returns>
        public bool MoveNext()
        {
            if (_remaining == 0)
            {
                return false;
            }

            int index = BitOperations.TrailingZeroCount(_remaining);
            _remaining &= _remaining - 1;
            Current = (Province)(index + 1);
            return true;
        }
    }
}

/// <summary>
/// Conjunto inmutable de comunidades autónomas representado como máscara de 32 bits.
/// Operaciones O(1) sin asignaciones.
/// </summary>
public readonly struct CommunitySet : IEquatable<CommunitySet>
{
    /// <summary>Número de comunidades y ciudades autónomas.</summary>
    public const int CommunityCount = 19;

    private const uint AllMask = (1u << CommunityCount) - 1u;

    private readonly uint _bits;

    private CommunitySet(uint bits) => _bits = bits & AllMask;

    /// <summary>Conjunto vacío.</summary>
    public static CommunitySet Empty => default;

    /// <summary>Conjunto con todas las comunidades y ciudades autónomas.</summary>
    public static CommunitySet All => new(AllMask);

    /// <summary>Máscara de bits subyacente.</summary>
    public uint Bits => _bits;

    /// <summary>Indica si el conjunto está vacío.</summary>
    public bool IsEmpty => _bits == 0;

    /// <summary>Número de comunidades del conjunto.</summary>
    public int Count => BitOperations.PopCount(_bits);

    /// <summary>Crea un conjunto a partir de su máscara.</summary>
    /// <param name="bits">Máscara; los bits fuera de rango se descartan.</param>
    /// <returns>El conjunto.</returns>
    public static CommunitySet FromBits(uint bits) => new(bits);

    /// <summary>Crea un conjunto con una sola comunidad.</summary>
    /// <param name="community">Comunidad.</param>
    /// <returns>El conjunto.</returns>
    public static CommunitySet Of(AutonomousCommunity community) => new(BitFor(community));

    /// <summary>Indica si la comunidad pertenece al conjunto.</summary>
    /// <param name="community">Comunidad.</param>
    /// <returns><c>true</c> si pertenece.</returns>
    public bool Contains(AutonomousCommunity community) => (_bits & BitFor(community)) != 0;

    /// <summary>Devuelve un nuevo conjunto que incluye la comunidad indicada.</summary>
    /// <param name="community">Comunidad a añadir.</param>
    /// <returns>Nuevo conjunto.</returns>
    public CommunitySet With(AutonomousCommunity community) => new(_bits | BitFor(community));

    /// <summary>Unión de conjuntos.</summary>
    /// <param name="other">Otro conjunto.</param>
    /// <returns>La unión.</returns>
    public CommunitySet Union(CommunitySet other) => new(_bits | other._bits);

    /// <summary>Enumerador por valor sin asignaciones.</summary>
    /// <returns>El enumerador.</returns>
    public Enumerator GetEnumerator() => new(_bits);

    /// <inheritdoc />
    public bool Equals(CommunitySet other) => _bits == other._bits;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is CommunitySet other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => (int)_bits;

    /// <summary>Igualdad por valor.</summary>
    public static bool operator ==(CommunitySet left, CommunitySet right) => left._bits == right._bits;

    /// <summary>Desigualdad por valor.</summary>
    public static bool operator !=(CommunitySet left, CommunitySet right) => left._bits != right._bits;

    private static uint BitFor(AutonomousCommunity community)
    {
        int index = (int)community;
        if ((uint)index >= CommunityCount)
        {
            throw new ArgumentOutOfRangeException(nameof(community), community, "Comunidad autónoma no válida.");
        }

        return 1u << index;
    }

    /// <summary>Enumerador de comunidades por bits activos.</summary>
    public struct Enumerator
    {
        private uint _remaining;

        internal Enumerator(uint bits)
        {
            _remaining = bits;
            Current = default;
        }

        /// <summary>Comunidad actual.</summary>
        public AutonomousCommunity Current { get; private set; }

        /// <summary>Avanza a la siguiente comunidad.</summary>
        /// <returns><c>true</c> si hay más elementos.</returns>
        public bool MoveNext()
        {
            if (_remaining == 0)
            {
                return false;
            }

            int index = BitOperations.TrailingZeroCount(_remaining);
            _remaining &= _remaining - 1;
            Current = (AutonomousCommunity)index;
            return true;
        }
    }
}
