using System;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Hardware.Drivers;

/// <summary>Variante del sintonizador Rafael Micro.</summary>
internal enum R82xxChip : byte
{
    /// <summary>R820T / R820T2 (dirección I²C 0x34, cristal compartido de 28,8 MHz).</summary>
    R820T = 0,

    /// <summary>R828D (dirección I²C 0x74, cristal propio de 16 MHz salvo en el RTL-SDR Blog V4).</summary>
    R828D = 1,
}

/// <summary>
/// Controlador del sintonizador Rafael Micro R820T/R820T2/R828D, portado del controlador de código abierto de
/// <c>librtlsdr</c> (<c>tuner_r82xx.c</c>, GPL‑2.0+, basado en el de Linux de Mauro Carvalho Chehab).
/// </summary>
/// <remarks>
/// <para><b>Funcionamiento:</b> mezclador a FI baja (3,57 MHz). El oscilador local (VCO de 1,77–3,54 GHz dividido por
/// 2–64) se programa con un sintetizador fraccional: <c>LO = 2·f_ref·(N + SDM/65536) / div</c>.</para>
/// <para><b>Registros:</b> el chip no permite leer registros sueltos (las lecturas empiezan siempre en el 0 y llegan
/// con los bits invertidos), así que se mantiene una copia «sombra» de los registros 0x05–0x1F para las escrituras
/// con máscara. Escrituras I²C en bloques de 7 bytes (límite del RTL2832U).</para>
/// <para>Todas las llamadas deben hacerse con el repetidor I²C del RTL2832U activado.</para>
/// </remarks>
internal sealed class R82xxTuner
{
    /// <summary>Dirección I²C del R820T.</summary>
    public const byte R820TAddress = 0x34;

    /// <summary>Dirección I²C del R828D.</summary>
    public const byte R828DAddress = 0x74;

    /// <summary>Registro de identificación.</summary>
    public const byte CheckRegister = 0x00;

    /// <summary>Valor de identificación.</summary>
    public const byte CheckValue = 0x69;

    /// <summary>Frecuencia intermedia en el modo de 6 MHz.</summary>
    public const long IfHz = 3_570_000;

    private const int ShadowStart = 0x05;
    private const int MaxI2cMessage = 8;
    private const int VersionNumber = 49;
    private const uint VcoMinKhz = 1_770_000;
    private const uint VcoMaxKhz = VcoMinKhz * 2;

    /// <summary>Valores iniciales de los registros 0x05–0x1F.</summary>
    private static ReadOnlySpan<byte> InitArray =>
    [
        0x83, 0x32, 0x75,                   // 05–07
        0xC0, 0x40, 0xD6, 0x6C,             // 08–0B
        0xF5, 0x63, 0x75, 0x68,             // 0C–0F
        0x6C, 0x83, 0x80, 0x00,             // 10–13
        0x0F, 0x00, 0xC0, 0x30,             // 14–17
        0x48, 0xCC, 0x60, 0x00,             // 18–1B
        0x54, 0xAE, 0x4A, 0xC0,             // 1C–1F
    ];

    /// <summary>Pasos de ganancia del LNA en décimas de dB.</summary>
    private static ReadOnlySpan<sbyte> LnaGainSteps => [0, 9, 13, 40, 38, 13, 31, 22, 26, 31, 26, 14, 19, 5, 35, 13];

    /// <summary>Pasos de ganancia del mezclador en décimas de dB.</summary>
    private static ReadOnlySpan<sbyte> MixerGainSteps => [0, 5, 10, 10, 19, 9, 10, 25, 17, 10, 8, 16, 13, 6, 3, -8];

    /// <summary>Tabla de bandas: MHz, open_d, rf_mux_ploy, tf_c, xtal_cap20p, xtal_cap10p, xtal_cap0p.</summary>
    private static ReadOnlySpan<ushort> FrequencyRanges =>
    [
        0, 0x08, 0x02, 0xDF, 0x02, 0x01, 0x00,
        50, 0x08, 0x02, 0xBE, 0x02, 0x01, 0x00,
        55, 0x08, 0x02, 0x8B, 0x02, 0x01, 0x00,
        60, 0x08, 0x02, 0x7B, 0x02, 0x01, 0x00,
        65, 0x08, 0x02, 0x69, 0x02, 0x01, 0x00,
        70, 0x08, 0x02, 0x58, 0x02, 0x01, 0x00,
        75, 0x00, 0x02, 0x44, 0x02, 0x01, 0x00,
        80, 0x00, 0x02, 0x44, 0x02, 0x01, 0x00,
        90, 0x00, 0x02, 0x34, 0x01, 0x01, 0x00,
        100, 0x00, 0x02, 0x34, 0x01, 0x01, 0x00,
        110, 0x00, 0x02, 0x24, 0x01, 0x01, 0x00,
        120, 0x00, 0x02, 0x24, 0x01, 0x01, 0x00,
        140, 0x00, 0x02, 0x14, 0x01, 0x01, 0x00,
        180, 0x00, 0x02, 0x13, 0x00, 0x00, 0x00,
        220, 0x00, 0x02, 0x13, 0x00, 0x00, 0x00,
        250, 0x00, 0x02, 0x11, 0x00, 0x00, 0x00,
        280, 0x00, 0x02, 0x00, 0x00, 0x00, 0x00,
        310, 0x00, 0x41, 0x00, 0x00, 0x00, 0x00,
        450, 0x00, 0x41, 0x00, 0x00, 0x00, 0x00,
        588, 0x00, 0x40, 0x00, 0x00, 0x00, 0x00,
        650, 0x00, 0x40, 0x00, 0x00, 0x00, 0x00,
    ];

    private readonly II2cBus _bus;
    private readonly byte[] _shadow = new byte[0x20 - ShadowStart];
    private readonly uint _xtalHz;
    private bool _initialized;
    private byte _input = 0xFF;

    /// <summary>Crea el controlador.</summary>
    /// <param name="bus">Bus I²C (repetidor del RTL2832U).</param>
    /// <param name="chip">Variante.</param>
    /// <param name="xtalHz">Frecuencia del cristal del sintonizador.</param>
    public R82xxTuner(II2cBus bus, R82xxChip chip, uint xtalHz)
    {
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        Chip = chip;
        _xtalHz = xtalHz;
        Address = chip == R82xxChip.R828D ? R828DAddress : R820TAddress;
    }

    /// <summary>Variante.</summary>
    public R82xxChip Chip { get; }

    /// <summary>Dirección I²C.</summary>
    public byte Address { get; }

    /// <summary>Frecuencia intermedia actual.</summary>
    public long IntermediateFrequency { get; private set; } = IfHz;

    /// <summary>El PLL quedó enganchado en la última sintonía.</summary>
    public bool HasLock { get; private set; }

    /// <summary>Código de calibración del filtro de FI obtenido en <see cref="Initialize"/>.</summary>
    public int FilterCalibrationCode { get; private set; }

    /// <summary>Último oscilador local programado (Hz), calculado a partir de los registros escritos.</summary>
    public double LastLocalOscillatorHz { get; private set; }

    /// <summary>Inicializa el sintonizador (registros, estándar de 6 MHz con calibración de filtro y modo de sistema).</summary>
    /// <exception cref="HardwareException">Si el PLL no engancha durante la calibración.</exception>
    public void Initialize()
    {
        WriteBlock(ShadowStart, InitArray);
        SetTvStandard();
        SelectSystemFrequency();
        _initialized = true;
    }

    /// <summary>Sintoniza una frecuencia de RF.</summary>
    /// <param name="frequencyHz">Frecuencia en Hz.</param>
    /// <exception cref="HardwareException">Si el PLL no engancha.</exception>
    public void SetFrequency(long frequencyHz)
    {
        long lo = frequencyHz + IntermediateFrequency;
        SetMux(lo);
        SetPll(lo);
        if (!HasLock)
        {
            throw new HardwareException(ErrorCode.FalloUsb, $"El sintonizador no engancha en {new Frequency(frequencyHz)}.");
        }

        if (Chip == R82xxChip.R828D)
        {
            // R828D: entrada «Cable1» por debajo de 345 MHz, «Air-In» por encima.
            byte input = (byte)(frequencyHz > 345_000_000 ? 0x00 : 0x60);
            if (input != _input)
            {
                _input = input;
                WriteMasked(0x05, input, 0x60);
            }
        }
    }

    /// <summary>Ganancia manual o automática.</summary>
    /// <param name="tenthsDb">Ganancia en décimas de dB (0–496), o <c>null</c> para AGC del sintonizador.</param>
    public void SetGain(int? tenthsDb)
    {
        if (tenthsDb is int gain)
        {
            WriteMasked(0x05, 0x10, 0x10); // LNA manual.
            WriteMasked(0x07, 0x00, 0x10); // Mezclador manual.
            WriteMasked(0x0C, 0x08, 0x9F); // VGA fija 16,3 dB.
            int total = 0;
            int lna = 0;
            int mix = 0;
            for (int i = 0; i < 15; i++)
            {
                if (total >= gain)
                {
                    break;
                }

                total += LnaGainSteps[++lna];
                if (total >= gain)
                {
                    break;
                }

                total += MixerGainSteps[++mix];
            }

            WriteMasked(0x05, (byte)lna, 0x0F);
            WriteMasked(0x07, (byte)mix, 0x0F);
        }
        else
        {
            WriteMasked(0x05, 0x00, 0x10); // LNA automático.
            WriteMasked(0x07, 0x10, 0x10); // Mezclador automático.
            WriteMasked(0x0C, 0x0B, 0x9F); // VGA fija 26,5 dB.
        }
    }

    /// <summary>Ganancias manuales disponibles en décimas de dB (sumas acumuladas de la tabla de pasos).</summary>
    /// <param name="destination">Destino (al menos 29 elementos).</param>
    /// <returns>Número de valores.</returns>
    public static int GetGainSteps(Span<int> destination)
    {
        int total = 0;
        int count = 0;
        destination[count++] = 0;
        for (int i = 1; i < 16 && count < destination.Length; i++)
        {
            total += LnaGainSteps[i];
            destination[count++] = total;
            if (i < 15 && count < destination.Length)
            {
                total += MixerGainSteps[i];
                destination[count++] = total;
            }
        }

        return count;
    }

    /// <summary>Pone el sintonizador en reposo (<c>r82xx_standby</c>).</summary>
    public void Standby()
    {
        if (!_initialized)
        {
            return;
        }

        WriteRegister(0x06, 0xB1);
        WriteRegister(0x05, 0xA0);
        WriteRegister(0x07, 0x3A);
        WriteRegister(0x08, 0x40);
        WriteRegister(0x09, 0xC0);
        WriteRegister(0x0A, 0x36);
        WriteRegister(0x0C, 0x35);
        WriteRegister(0x0F, 0x68);
        WriteRegister(0x11, 0x03);
        WriteRegister(0x17, 0xF4);
        WriteRegister(0x19, 0x0C);
        _initialized = false;
    }

    /// <summary>
    /// Calcula los parámetros del sintetizador para un oscilador local (función pura, comprobable sin hardware).
    /// </summary>
    /// <param name="loHz">Oscilador local deseado.</param>
    /// <param name="xtalHz">Cristal de referencia.</param>
    /// <param name="mixDiv">Divisor del VCO (2–64).</param>
    /// <param name="nint">Parte entera del divisor del PLL.</param>
    /// <param name="sdm">Parte fraccional (1/65536).</param>
    /// <returns><c>false</c> si no hay combinación válida.</returns>
    public static bool ComputePll(long loHz, uint xtalHz, out int mixDiv, out int nint, out int sdm)
    {
        uint freqKhz = (uint)((loHz + 500) / 1000);
        mixDiv = 2;
        while (mixDiv <= 64)
        {
            if (freqKhz * (uint)mixDiv >= VcoMinKhz && freqKhz * (uint)mixDiv < VcoMaxKhz)
            {
                break;
            }

            mixDiv <<= 1;
        }

        ulong vcoFreq = (ulong)loHz * (ulong)mixDiv;
        ulong vcoDiv = (xtalHz + (65536UL * vcoFreq)) / (2UL * xtalHz);
        nint = (int)(vcoDiv / 65536);
        sdm = (int)(vcoDiv % 65536);
        return mixDiv <= 64 && nint >= 13 && nint <= 127;
    }

    /// <summary>Oscilador local resultante de unos parámetros del PLL.</summary>
    /// <param name="xtalHz">Cristal.</param>
    /// <param name="mixDiv">Divisor del VCO.</param>
    /// <param name="nint">Parte entera.</param>
    /// <param name="sdm">Parte fraccional.</param>
    /// <returns>Frecuencia en Hz.</returns>
    public static double LocalOscillatorFrom(uint xtalHz, int mixDiv, int nint, int sdm) =>
        2.0 * xtalHz * (nint + (sdm / 65536.0)) / mixDiv;

    private void SetTvStandard()
    {
        const byte filtGain = 0x10;
        const byte imgR = 0x00;
        const byte filtQ = 0x10;
        const byte hpCor = 0x6B;
        const byte extEnable = 0x60;
        const byte loopThrough = 0x01;
        const byte ltAtt = 0x00;
        const byte fltExtWidest = 0x00;
        const byte polyfilCur = 0x60;
        const long filterCalLoHz = 56_000_000;

        InitArray.CopyTo(_shadow);
        WriteMasked(0x0C, 0x00, 0x0F);
        WriteMasked(0x13, VersionNumber, 0x3F);
        WriteMasked(0x1D, 0x00, 0x38);
        Rtl2832.Delay(1);
        IntermediateFrequency = IfHz;

        Span<byte> data = stackalloc byte[5];
        for (int attempt = 0; attempt < 2; attempt++)
        {
            WriteMasked(0x0B, hpCor, 0x60);
            WriteMasked(0x0F, 0x04, 0x04);  // Reloj de calibración activo.
            WriteMasked(0x10, 0x00, 0x03);  // Condensador del cristal 0 pF para el PLL.
            SetPll(filterCalLoHz);
            if (!HasLock)
            {
                throw new HardwareException(ErrorCode.FalloUsb, "El PLL del sintonizador no engancha durante la calibración.");
            }

            WriteMasked(0x0B, 0x10, 0x10);  // Disparo.
            Rtl2832.Delay(2);
            WriteMasked(0x0B, 0x00, 0x10);
            WriteMasked(0x0F, 0x00, 0x04);
            ReadRegisters(data);
            FilterCalibrationCode = data[4] & 0x0F;
            if (FilterCalibrationCode != 0 && FilterCalibrationCode != 0x0F)
            {
                break;
            }
        }

        if (FilterCalibrationCode == 0x0F)
        {
            FilterCalibrationCode = 0; // El más estrecho.
        }

        WriteMasked(0x0A, (byte)(filtQ | FilterCalibrationCode), 0x1F);
        WriteMasked(0x0B, hpCor, 0xEF);
        WriteMasked(0x07, imgR, 0x80);
        WriteMasked(0x06, filtGain, 0x30);
        WriteMasked(0x1E, extEnable, 0x60);
        WriteMasked(0x05, loopThrough, 0x80);
        WriteMasked(0x1F, ltAtt, 0x80);
        WriteMasked(0x0F, fltExtWidest, 0x80);
        WriteMasked(0x19, polyfilCur, 0x60);
    }

    private void SelectSystemFrequency()
    {
        const byte mixerTop = 0x24;
        const byte lnaTop = 0xE5;
        const byte cpCur = 0x38;
        const byte divBufCur = 0x30;
        const byte lnaVthL = 0x53;
        const byte mixerVthL = 0x75;
        const byte airCable1In = 0x00;
        const byte cable2In = 0x00;
        const byte lnaDischarge = 14;
        const byte filterCur = 0x40;

        WriteMasked(0x1D, lnaTop, 0xC7);
        WriteMasked(0x1C, mixerTop, 0xF8);
        WriteRegister(0x0D, lnaVthL);
        WriteRegister(0x0E, mixerVthL);
        WriteMasked(0x05, airCable1In, 0x60);
        WriteMasked(0x06, cable2In, 0x08);
        WriteMasked(0x11, cpCur, 0x38);
        WriteMasked(0x17, divBufCur, 0x30);
        WriteMasked(0x0A, filterCur, 0x60);

        // LNA para recepción digital: arranque con TOP mínimo y AGC rápido, luego valores de trabajo.
        WriteMasked(0x1D, 0x00, 0x38);
        WriteMasked(0x1C, 0x00, 0x04);
        WriteMasked(0x06, 0x00, 0x40);
        WriteMasked(0x1A, 0x30, 0x30);
        Rtl2832.Delay(250);
        WriteMasked(0x1D, 0x18, 0x38);
        WriteMasked(0x1C, mixerTop, 0x04);
        WriteMasked(0x1E, lnaDischarge, 0x1F);
        WriteMasked(0x1A, 0x20, 0x30);
    }

    private void SetMux(long loHz)
    {
        long mhz = loHz / 1_000_000;
        ReadOnlySpan<ushort> table = FrequencyRanges;
        int rows = table.Length / 7;
        int row = 0;
        for (int i = 0; i < rows - 1; i++)
        {
            if (mhz < table[(i + 1) * 7])
            {
                break;
            }

            row = i + 1;
        }

        ReadOnlySpan<ushort> range = table.Slice(row * 7, 7);
        WriteMasked(0x17, (byte)range[1], 0x08);    // Drenador abierto.
        WriteMasked(0x1A, (byte)range[2], 0xC3);    // RF_MUX / Polymux.
        WriteRegister(0x1B, (byte)range[3]);        // Banda del filtro de seguimiento.
        WriteMasked(0x10, (byte)range[6], 0x0B);    // Condensador del cristal (alta capacidad 0 pF).
        WriteMasked(0x08, 0x00, 0x3F);
        WriteMasked(0x09, 0x00, 0x3F);
    }

    private void SetPll(long loHz)
    {
        const int sleepMs = 10;
        byte vcoPowerRef = (byte)(Chip == R82xxChip.R828D ? 1 : 2);
        WriteMasked(0x10, 0x00, 0x10);          // refdiv2 = 0.
        WriteMasked(0x1A, 0x00, 0x0C);          // Autoajuste del PLL a 128 kHz.
        WriteMasked(0x12, 0x80, 0xE0);          // Corriente del VCO = 100.

        if (!ComputePll(loHz, _xtalHz, out int mixDiv, out int nint, out int sdm) || nint > (128 / vcoPowerRef) - 1)
        {
            HasLock = false;
            throw new HardwareException(ErrorCode.FrecuenciaInvalida, $"No hay valores de PLL válidos para {new Frequency(loHz)}.");
        }

        int divNum = 0;
        for (int d = mixDiv; d > 2; d >>= 1)
        {
            divNum++;
        }

        Span<byte> data = stackalloc byte[5];
        ReadRegisters(data);
        int vcoFineTune = (data[4] & 0x30) >> 4;
        if (vcoFineTune > vcoPowerRef)
        {
            divNum--;
        }
        else if (vcoFineTune < vcoPowerRef)
        {
            divNum++;
        }

        WriteMasked(0x10, (byte)(divNum << 5), 0xE0);
        int ni = (nint - 13) / 4;
        int si = nint - (4 * ni) - 13;
        WriteRegister(0x14, (byte)(ni + (si << 6)));
        WriteMasked(0x12, (byte)(sdm == 0 ? 0x08 : 0x00), 0x08); // pw_sdm.
        WriteRegister(0x16, (byte)(sdm >> 8));
        WriteRegister(0x15, (byte)(sdm & 0xFF));
        LastLocalOscillatorHz = LocalOscillatorFrom(_xtalHz, mixDiv, nint, sdm);

        Span<byte> status = stackalloc byte[3];
        HasLock = false;
        for (int i = 0; i < 2; i++)
        {
            Rtl2832.Delay(sleepMs);
            ReadRegisters(status);
            if ((status[2] & 0x40) != 0)
            {
                HasLock = true;
                break;
            }

            if (i == 0)
            {
                WriteMasked(0x12, 0x60, 0xE0); // Sin enganche: subir la corriente del VCO.
            }
        }

        if (HasLock)
        {
            WriteMasked(0x1A, 0x08, 0x08); // Autoajuste a 8 kHz.
        }
    }

    private void WriteRegister(int register, byte value)
    {
        Span<byte> one = [value];
        WriteBlock(register, one);
    }

    private void WriteMasked(int register, byte value, byte mask)
    {
        byte current = _shadow[register - ShadowStart];
        WriteRegister(register, (byte)((current & ~mask) | (value & mask)));
    }

    private void WriteBlock(int register, ReadOnlySpan<byte> values)
    {
        int start = register - ShadowStart;
        if (start >= 0 && start + values.Length <= _shadow.Length)
        {
            values.CopyTo(_shadow.AsSpan(start));
        }

        Span<byte> message = stackalloc byte[MaxI2cMessage];
        int position = 0;
        while (position < values.Length)
        {
            int size = Math.Min(values.Length - position, MaxI2cMessage - 1);
            message[0] = (byte)(register + position);
            values.Slice(position, size).CopyTo(message[1..]);
            _bus.Write(Address, message[..(size + 1)]);
            position += size;
        }
    }

    private void ReadRegisters(Span<byte> destination)
    {
        Span<byte> reg = [0x00];
        _bus.Write(Address, reg);
        _bus.Read(Address, destination);
        for (int i = 0; i < destination.Length; i++)
        {
            destination[i] = BitReverse(destination[i]);
        }
    }

    /// <summary>Invierte el orden de los bits de un byte (las lecturas del R82xx llegan invertidas).</summary>
    /// <param name="value">Byte.</param>
    /// <returns>Byte invertido.</returns>
    public static byte BitReverse(byte value)
    {
        ReadOnlySpan<byte> lut = [0x0, 0x8, 0x4, 0xC, 0x2, 0xA, 0x6, 0xE, 0x1, 0x9, 0x5, 0xD, 0x3, 0xB, 0x7, 0xF];
        return (byte)((lut[value & 0xF] << 4) | lut[value >> 4]);
    }
}
