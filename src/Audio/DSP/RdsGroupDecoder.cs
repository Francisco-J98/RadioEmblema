using System;
using RadioEmblema.Core.Events;

namespace RadioEmblema.Audio.DSP;

/// <summary>
/// Intérprete de grupos RDS ya sincronizados (cuatro bloques A, B, C, D de 16 bits): código PI, nombre de emisora
/// (PS, grupos 0A/0B) y RadioText (RT, grupos 2A/2B).
/// </summary>
/// <remarks>
/// <para>Lo usan tanto <see cref="RdsDecoder"/> (RDS demodulado por software desde el SDR) como los controladores de
/// sintonizadores con RDS por hardware (Si470x), de modo que la lógica de grupos existe una sola vez.</para>
/// <para><b>Memoria:</b> los textos se componen en búferes fijos; solo se crea una cadena cuando PS o RT cambian y
/// se publica con <see cref="EventBus.Post{T}"/> como <see cref="RdsDataEvent"/>. Complejidad O(1) por grupo.</para>
/// <para>No es seguro para varios hilos: cada instancia la usa un único hilo de captura.</para>
/// </remarks>
public sealed class RdsGroupDecoder
{
    private readonly char[] _ps = new char[8];
    private readonly char[] _rt = new char[64];
    private int _psMask;
    private int _rtMask;
    private int _rtEndSegment = 15;
    private int _rtAbFlag = -1;
    private string? _psText;
    private string? _rtText;

    /// <summary>Crea el intérprete con el estado vacío.</summary>
    public RdsGroupDecoder()
    {
        Reset();
    }

    /// <summary>Último código PI.</summary>
    public ushort ProgramIdentification { get; private set; }

    /// <summary>Último nombre de emisora (PS) completo.</summary>
    public string? ProgramService => _psText;

    /// <summary>Último RadioText completo.</summary>
    public string? RadioText => _rtText;

    /// <summary>Grupos interpretados (diagnóstico).</summary>
    public long GroupsDecoded { get; private set; }

    /// <summary>Reinicia el estado (al cambiar de emisora).</summary>
    public void Reset()
    {
        _psMask = 0;
        _rtMask = 0;
        _rtEndSegment = 15;
        _rtAbFlag = -1;
        _psText = null;
        _rtText = null;
        ProgramIdentification = 0;
        GroupsDecoded = 0;
        Array.Fill(_ps, ' ');
        Array.Fill(_rt, ' ');
    }

    /// <summary>Interpreta un grupo completo y publica <see cref="RdsDataEvent"/> si PS o RT cambian.</summary>
    /// <param name="a">Bloque A (PI).</param>
    /// <param name="b">Bloque B (tipo de grupo, versión, dirección).</param>
    /// <param name="c">Bloque C o C'.</param>
    /// <param name="d">Bloque D.</param>
    public void DecodeGroup(ushort a, ushort b, ushort c, ushort d)
    {
        GroupsDecoded++;
        ProgramIdentification = a;
        int groupType = b >> 12;
        bool versionB = ((b >> 11) & 1) != 0;
        bool changed = false;
        if (groupType == 0)
        {
            int segment = b & 0x03;
            _ps[segment * 2] = RdsChar((byte)(d >> 8));
            _ps[(segment * 2) + 1] = RdsChar((byte)(d & 0xFF));
            _psMask |= 1 << segment;
            if (_psMask == 0xF)
            {
                changed |= UpdateText(_ps, 8, ref _psText);
                _psMask = 0;
            }
        }
        else if (groupType == 2)
        {
            int ab = (b >> 4) & 1;
            if (ab != _rtAbFlag)
            {
                _rtAbFlag = ab;
                Array.Fill(_rt, ' ');
                _rtMask = 0;
                _rtEndSegment = 15;
            }

            int address = b & 0x0F;
            if (!versionB)
            {
                WriteRt(address * 4, 4, c, d);
            }
            else
            {
                WriteRt(address * 2, 2, d, 0);
            }

            _rtMask |= 1 << address;
            int needed = (2 << _rtEndSegment) - 1;
            if ((_rtMask & needed) == needed)
            {
                int length = Math.Min(_rt.Length, (_rtEndSegment + 1) * (versionB ? 2 : 4));
                changed |= UpdateText(_rt, length, ref _rtText);
                _rtMask = 0;
            }
        }

        if (changed)
        {
            EventBus.Post(new RdsDataEvent(_psText, _rtText, ProgramIdentification));
        }
    }

    /// <summary>Escribe 2 o 4 caracteres de RadioText (sin asignaciones) procedentes de una o dos palabras de 16 bits.</summary>
    private void WriteRt(int position, int count, ushort first, ushort second)
    {
        for (int k = 0; k < count && position + k < _rt.Length; k++)
        {
            ushort word = k < 2 ? first : second;
            byte code = (k & 1) == 0 ? (byte)(word >> 8) : (byte)(word & 0xFF);
            if (code == 0x0D)
            {
                _rtEndSegment = Math.Min(_rtEndSegment, (position + k) / count);
                _rt.AsSpan(position + k).Fill(' ');
                return;
            }

            _rt[position + k] = RdsChar(code);
        }
    }

    private static bool UpdateText(char[] buffer, int length, ref string? current)
    {
        ReadOnlySpan<char> text = buffer.AsSpan(0, length).TrimEnd(' ');
        if (current is not null && text.SequenceEqual(current))
        {
            return false;
        }

        current = text.IsEmpty ? null : new string(text);
        return true;
    }

    /// <summary>Convierte un carácter de la tabla RDS (anexo E de EN 50067) a Unicode.</summary>
    /// <param name="code">Código RDS.</param>
    /// <returns>Carácter.</returns>
    public static char RdsChar(byte code) => code switch
    {
        >= 0x20 and <= 0x7D when code != 0x24 => (char)code,
        0x24 => '¤',
        0x80 => 'á',
        0x81 => 'à',
        0x82 => 'é',
        0x83 => 'è',
        0x84 => 'í',
        0x85 => 'ì',
        0x86 => 'ó',
        0x87 => 'ò',
        0x88 => 'ú',
        0x89 => 'ù',
        0x8A => 'Ñ',
        0x8B => 'Ç',
        0x8D => 'ß',
        0x8E => '¡',
        0x90 => 'â',
        0x91 => 'ä',
        0x92 => 'ê',
        0x93 => 'ë',
        0x94 => 'î',
        0x95 => 'ï',
        0x96 => 'ô',
        0x97 => 'ö',
        0x98 => 'û',
        0x99 => 'ü',
        0x9A => 'ñ',
        0x9B => 'ç',
        0xC0 => 'Á',
        0xC1 => 'À',
        0xC2 => 'É',
        0xC3 => 'È',
        0xC4 => 'Í',
        0xC5 => 'Ì',
        0xC6 => 'Ó',
        0xC7 => 'Ò',
        0xC8 => 'Ú',
        0xC9 => 'Ù',
        _ => ' ',
    };
}
