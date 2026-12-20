using System;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Audio.DSP;

/// <summary>
/// Decodificador RDS (EN 50067 / IEC 62106) a partir de la señal MPX a 190 kHz: nombre de emisora (PS, grupos 0A/0B),
/// RadioText (RT, grupos 2A/2B) y código PI.
/// </summary>
/// <remarks>
/// <para><b>Cadena:</b> mezcla con un NCO de 57 kHz → FIR paso bajo 2,4 kHz y diezmado /10 → banda base compleja a
/// 19 kHz → lazo de Costas (BPSK, resuelve fase y deriva) → filtro adaptado bifase con recuperación de reloj por
/// máxima energía (16 muestras/bit) → decodificación diferencial → sincronía de bloque por síndrome
/// (polinomio x¹⁰+x⁸+x⁷+x⁵+x⁴+x³+1 y palabras de desplazamiento A, B, C, C', D) → grupos.</para>
/// <para><b>Memoria:</b> búferes fijos; Zero-GC salvo cuando PS o RT cambian (una cadena nueva, publicada como
/// <see cref="Core.Events.RdsDataEvent"/>). La interpretación de grupos se delega en <see cref="RdsGroupDecoder"/>, compartido con los sintonizadores que entregan bloques RDS por hardware.</para>
/// <para>Los caracteres se convierten con la tabla RDS (anexo E) para las letras del castellano, catalán y gallego.</para>
/// </remarks>
public sealed class RdsDecoder
{
    private const int SamplesPerBit = DspConstants.RdsRate * 2 / 2375;
    private const uint Poly = 0x5B9;
    private const int OffsetA = 0x0FC;
    private const int OffsetB = 0x198;
    private const int OffsetC = 0x168;
    private const int OffsetCp = 0x350;
    private const int OffsetD = 0x1B4;

    private readonly ComplexFirDecimator _filter = new(10, 95, 2_400f, DspConstants.MpxRate);
    private readonly float[] _mixed = new float[(DspConstants.MaxIqBlock / 6 * 2) + 8];
    private readonly float[] _baseband = new float[(DspConstants.MaxIqBlock / 60 * 2) + 8];
    private readonly float[] _history = new float[SamplesPerBit];
    private readonly float[] _phaseEnergy = new float[SamplesPerBit];
    private readonly ushort[] _blocks = new ushort[4];
    private readonly RdsGroupDecoder _groups = new();

    private double _ncoPhase;
    private float _costasPhase;
    private float _costasFreq;
    private int _historyPos;
    private int _sampleCounter;
    private int _bestPhase;
    private bool _lastSymbol;
    private uint _shift;
    private int _bitsSinceBlock;
    private int _expectedBlock;
    private bool _synced;
    private int _goodBlocks;
    private int _badBlocks;
    private int _lastMatchBit = -1;
    private int _lastMatchType = -1;
    private int _bitCounter;
    private int _blockMask;

    /// <summary>Crea el decodificador.</summary>
    public RdsDecoder()
    {
        Reset();
    }

    /// <summary>Indica si hay sincronía de bloque.</summary>
    public bool IsSynchronized => _synced;

    /// <summary>Último código PI.</summary>
    public ushort ProgramIdentification => _groups.ProgramIdentification;

    /// <summary>Último nombre de emisora (PS) completo.</summary>
    public string? ProgramService => _groups.ProgramService;

    /// <summary>Último RadioText completo.</summary>
    public string? RadioText => _groups.RadioText;

    /// <summary>Grupos válidos decodificados (diagnóstico).</summary>
    public long GroupsDecoded => _groups.GroupsDecoded;

    /// <summary>Reinicia todo el estado (al cambiar de emisora).</summary>
    public void Reset()
    {
        _filter.Reset();
        Array.Clear(_history);
        Array.Clear(_phaseEnergy);
        _ncoPhase = 0;
        _costasPhase = 0;
        _costasFreq = 0;
        _historyPos = 0;
        _sampleCounter = 0;
        _bestPhase = 0;
        _shift = 0;
        _bitsSinceBlock = 0;
        _synced = false;
        _goodBlocks = 0;
        _badBlocks = 0;
        _lastMatchBit = -1;
        _lastMatchType = -1;
        _bitCounter = 0;
        _blockMask = 0;
        _groups.Reset();
    }

    /// <summary>Procesa un bloque de MPX a 190 kHz.</summary>
    /// <param name="mpx">Señal MPX.</param>
    public void Process(ReadOnlySpan<float> mpx)
    {
        const double step = 2.0 * Math.PI * 57_000.0 / DspConstants.MpxRate;
        int count = Math.Min(mpx.Length, _mixed.Length / 2);
        double phase = _ncoPhase;
        for (int i = 0; i < count; i++)
        {
            (float sin, float cos) = MathF.SinCos((float)phase);
            _mixed[2 * i] = mpx[i] * cos;
            _mixed[(2 * i) + 1] = -mpx[i] * sin;
            phase += step;
            if (phase > 2.0 * Math.PI)
            {
                phase -= 2.0 * Math.PI;
            }
        }

        _ncoPhase = phase;
        int bb = _filter.Process(_mixed.AsSpan(0, count * 2), _baseband);
        for (int i = 0; i + 1 < bb; i += 2)
        {
            ProcessBaseband(_baseband[i], _baseband[i + 1]);
        }
    }

    private void ProcessBaseband(float re, float im)
    {
        // Lazo de Costas BPSK: rota la constelación al eje real.
        (float s, float c) = MathF.SinCos(_costasPhase);
        float i = (re * c) + (im * s);
        float q = (im * c) - (re * s);
        float mag = MathF.Sqrt((i * i) + (q * q)) + 1e-9f;
        float error = MathF.Sign(i) * q / mag;
        _costasFreq = Math.Clamp(_costasFreq + (error * 0.00002f), -0.01f, 0.01f);
        _costasPhase += _costasFreq + (error * 0.01f);
        if (_costasPhase > MathF.PI)
        {
            _costasPhase -= 2f * MathF.PI;
        }
        else if (_costasPhase < -MathF.PI)
        {
            _costasPhase += 2f * MathF.PI;
        }

        // Filtro adaptado bifase: (suma de la primera mitad del bit) − (suma de la segunda mitad).
        _history[_historyPos] = i;
        _historyPos = (_historyPos + 1) % SamplesPerBit;
        float corr = 0f;
        for (int k = 0; k < SamplesPerBit; k++)
        {
            float v = _history[(_historyPos + k) % SamplesPerBit];
            corr += k < SamplesPerBit / 2 ? v : -v;
        }

        int phaseIndex = _sampleCounter % SamplesPerBit;
        _phaseEnergy[phaseIndex] += (MathF.Abs(corr) - _phaseEnergy[phaseIndex]) * 0.02f;
        _sampleCounter++;
        if (_sampleCounter % (SamplesPerBit * 32) == 0)
        {
            int best = 0;
            for (int k = 1; k < SamplesPerBit; k++)
            {
                if (_phaseEnergy[k] > _phaseEnergy[best])
                {
                    best = k;
                }
            }

            _bestPhase = best;
        }

        if (phaseIndex == _bestPhase)
        {
            bool symbol = corr > 0f;
            bool bit = symbol != _lastSymbol;
            _lastSymbol = symbol;
            ProcessBit(bit);
        }
    }

    private void ProcessBit(bool bit)
    {
        _shift = ((_shift << 1) | (bit ? 1u : 0u)) & 0x3FFFFFF;
        _bitCounter++;
        if (!_synced)
        {
            int type = OffsetType(Syndrome(_shift));
            if (type < 0)
            {
                return;
            }

            if (_lastMatchType >= 0 && _bitCounter - _lastMatchBit == 26 && type == NextType(_lastMatchType))
            {
                _synced = true;
                _goodBlocks = 0;
                _badBlocks = 0;
                _bitsSinceBlock = 0;
                _blockMask = 0;
                StoreBlock(type, (ushort)(_shift >> 10));
                _expectedBlock = NextType(type);
            }

            _lastMatchBit = _bitCounter;
            _lastMatchType = type;
            return;
        }

        if (++_bitsSinceBlock < 26)
        {
            return;
        }

        _bitsSinceBlock = 0;
        int syndromeType = OffsetType(Syndrome(_shift));
        bool ok = syndromeType == _expectedBlock || (_expectedBlock == 2 && syndromeType == 4);
        if (ok)
        {
            _goodBlocks++;
            StoreBlock(_expectedBlock, (ushort)(_shift >> 10));
        }
        else
        {
            _badBlocks++;
            _blockMask = 0;
        }

        if (_goodBlocks + _badBlocks >= 50)
        {
            if (_badBlocks > 35)
            {
                _synced = false;
                _lastMatchType = -1;
            }

            _goodBlocks = 0;
            _badBlocks = 0;
        }

        _expectedBlock = NextType(_expectedBlock);
    }

    private void StoreBlock(int type, ushort info)
    {
        int index = type == 4 ? 2 : type;
        if (index == 0)
        {
            _blockMask = 0;
        }

        _blocks[index] = info;
        _blockMask |= 1 << index;
        if (index == 3 && _blockMask == 0xF)
        {
            _groups.DecodeGroup(_blocks[0], _blocks[1], _blocks[2], _blocks[3]);
            _blockMask = 0;
        }
    }

    /// <summary>Resto de dividir el bloque de 26 bits entre el polinomio generador (= palabra de desplazamiento si no hay errores).</summary>
    /// <param name="block">Bloque de 26 bits.</param>
    /// <returns>Síndrome de 10 bits.</returns>
    public static int Syndrome(uint block)
    {
        for (int bitIndex = 25; bitIndex >= 10; bitIndex--)
        {
            if ((block & (1u << bitIndex)) != 0)
            {
                block ^= Poly << (bitIndex - 10);
            }
        }

        return (int)(block & 0x3FF);
    }

    /// <summary>Calcula la palabra de comprobación de un bloque (para pruebas y generadores).</summary>
    /// <param name="info">16 bits de información.</param>
    /// <param name="blockType">0 = A, 1 = B, 2 = C, 3 = D, 4 = C'.</param>
    /// <returns>Bloque completo de 26 bits.</returns>
    public static uint EncodeBlock(ushort info, int blockType)
    {
        int offset = blockType switch
        {
            0 => OffsetA,
            1 => OffsetB,
            2 => OffsetC,
            3 => OffsetD,
            4 => OffsetCp,
            _ => throw new ArgumentOutOfRangeException(nameof(blockType)),
        };
        uint shifted = (uint)info << 10;
        return shifted | (uint)(Syndrome(shifted) ^ offset);
    }

    private static int OffsetType(int syndrome) => syndrome switch
    {
        OffsetA => 0,
        OffsetB => 1,
        OffsetC => 2,
        OffsetD => 3,
        OffsetCp => 4,
        _ => -1,
    };

    private static int NextType(int type) => type switch
    {
        0 => 1,
        1 => 2,
        2 or 4 => 3,
        _ => 0,
    };

    /// <summary>Convierte un carácter de la tabla RDS (anexo E de EN 50067) a Unicode.</summary>
    /// <param name="code">Código RDS.</param>
    /// <returns>Carácter.</returns>
    public static char RdsChar(byte code) => RdsGroupDecoder.RdsChar(code);
}
