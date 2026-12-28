using System;
using System.Threading;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using RadioEmblema.Hardware.Usb;

namespace RadioEmblema.Hardware.Drivers;

/// <summary>Bus I²C de un sintonizador (a través del repetidor del RTL2832U).</summary>
internal interface II2cBus
{
    /// <summary>Escribe bytes en un dispositivo I²C.</summary>
    /// <param name="address">Dirección de 8 bits (escritura).</param>
    /// <param name="data">Datos (el primero suele ser el registro).</param>
    void Write(byte address, ReadOnlySpan<byte> data);

    /// <summary>Lee bytes de un dispositivo I²C.</summary>
    /// <param name="address">Dirección de 8 bits.</param>
    /// <param name="data">Destino.</param>
    void Read(byte address, Span<byte> data);
}

/// <summary>
/// Acceso a los registros del demodulador RTL2832U por transferencias de control USB (protocolo de <c>librtlsdr</c>).
/// </summary>
/// <remarks>
/// <para>Bloques: DEMOD (páginas 0–4), USB, SYS e IIC. Lectura: <c>bmRequestType 0xC0</c>; escritura: <c>0x40</c>;
/// <c>bRequest 0</c>. Para el demodulador, <c>wValue = (registro &lt;&lt; 8) | 0x20</c> y <c>wIndex = página</c>
/// (| 0x10 al escribir), seguido de una lectura ficticia de la página 0x0A como hace <c>librtlsdr</c>.</para>
/// <para>Las operaciones usan búferes en pila: sin asignaciones.</para>
/// </remarks>
internal sealed class Rtl2832 : II2cBus
{
    /// <summary>Frecuencia del cristal de referencia del RTL2832U.</summary>
    public const uint XtalHz = 28_800_000;

    private const byte CtrlIn = 0xC0;
    private const byte CtrlOut = 0x40;
    private const int TimeoutMs = 300;

    private const int BlockDemod = 0;
    private const int BlockUsb = 1;
    private const int BlockSys = 2;
    private const int BlockIic = 6;

    /// <summary>USB_SYSCTL.</summary>
    public const ushort UsbSysCtl = 0x2000;

    /// <summary>USB_EPA_CTL.</summary>
    public const ushort UsbEpaCtl = 0x2148;

    /// <summary>USB_EPA_MAXPKT.</summary>
    public const ushort UsbEpaMaxPkt = 0x2158;

    /// <summary>DEMOD_CTL.</summary>
    public const ushort DemodCtl = 0x3000;

    /// <summary>GPO.</summary>
    public const ushort Gpo = 0x3001;

    /// <summary>GPOE.</summary>
    public const ushort Gpoe = 0x3003;

    /// <summary>GPD.</summary>
    public const ushort Gpd = 0x3004;

    /// <summary>DEMOD_CTL_1.</summary>
    public const ushort DemodCtl1 = 0x300B;

    /// <summary>Coeficientes por defecto del FIR del diezmador (8 de 8 bits + 8 de 12 bits), de <c>librtlsdr</c>.</summary>
    public static ReadOnlySpan<short> DefaultFir => [-54, -36, -41, -40, -32, -14, 14, 53, 101, 156, 215, 273, 327, 372, 404, 421];

    private readonly IUsbTransport _usb;

    /// <summary>Crea el acceso a registros.</summary>
    /// <param name="usb">Transporte USB.</param>
    public Rtl2832(IUsbTransport usb)
    {
        _usb = usb ?? throw new ArgumentNullException(nameof(usb));
    }

    /// <summary>Escribe un registro de bloque (1 o 2 bytes, big-endian).</summary>
    /// <param name="block">Bloque.</param>
    /// <param name="address">Dirección.</param>
    /// <param name="value">Valor.</param>
    /// <param name="length">1 o 2.</param>
    public void WriteReg(int block, ushort address, ushort value, int length)
    {
        Span<byte> data = stackalloc byte[2];
        if (length == 1)
        {
            data[0] = (byte)value;
        }
        else
        {
            data[0] = (byte)(value >> 8);
            data[1] = (byte)value;
        }

        Control(CtrlOut, address, (ushort)((block << 8) | 0x10), data[..length]);
    }

    /// <summary>Lee un registro de bloque (little-endian).</summary>
    /// <param name="block">Bloque.</param>
    /// <param name="address">Dirección.</param>
    /// <param name="length">1 o 2.</param>
    /// <returns>Valor.</returns>
    public ushort ReadReg(int block, ushort address, int length)
    {
        Span<byte> data = stackalloc byte[2];
        data.Clear();
        Control(CtrlIn, address, (ushort)(block << 8), data[..length]);
        return (ushort)((data[1] << 8) | data[0]);
    }

    /// <summary>Escribe un registro del demodulador.</summary>
    /// <param name="page">Página (0–4).</param>
    /// <param name="address">Registro.</param>
    /// <param name="value">Valor.</param>
    /// <param name="length">1 o 2 bytes.</param>
    public void DemodWrite(int page, int address, ushort value, int length)
    {
        Span<byte> data = stackalloc byte[2];
        if (length == 1)
        {
            data[0] = (byte)value;
        }
        else
        {
            data[0] = (byte)(value >> 8);
            data[1] = (byte)value;
        }

        Control(CtrlOut, (ushort)((address << 8) | 0x20), (ushort)(0x10 | page), data[..length]);
        DemodRead(0x0A, 0x01, 1); // Lectura ficticia que confirma la escritura (como librtlsdr).
    }

    /// <summary>Lee un registro del demodulador.</summary>
    /// <param name="page">Página.</param>
    /// <param name="address">Registro.</param>
    /// <param name="length">1 o 2 bytes.</param>
    /// <returns>Valor.</returns>
    public ushort DemodRead(int page, int address, int length)
    {
        Span<byte> data = stackalloc byte[2];
        data.Clear();
        Control(CtrlIn, (ushort)((address << 8) | 0x20), (ushort)page, data[..length]);
        return (ushort)((data[1] << 8) | data[0]);
    }

    /// <inheritdoc />
    public void Write(byte address, ReadOnlySpan<byte> data)
    {
        Span<byte> copy = stackalloc byte[data.Length];
        data.CopyTo(copy);
        Control(CtrlOut, address, (BlockIic << 8) | 0x10, copy);
    }

    /// <inheritdoc />
    public void Read(byte address, Span<byte> data) => Control(CtrlIn, address, BlockIic << 8, data);

    /// <summary>Lee un registro de un dispositivo I²C (sin inversión de bits).</summary>
    /// <param name="address">Dirección I²C.</param>
    /// <param name="register">Registro.</param>
    /// <returns>Valor.</returns>
    public byte I2cReadRegister(byte address, byte register)
    {
        Span<byte> reg = [register];
        Write(address, reg);
        Span<byte> value = stackalloc byte[1];
        Read(address, value);
        return value[0];
    }

    /// <summary>Activa o desactiva el repetidor I²C hacia el sintonizador.</summary>
    /// <param name="enabled">Estado.</param>
    public void SetI2cRepeater(bool enabled) => DemodWrite(1, 0x01, (ushort)(enabled ? 0x18 : 0x10), 1);

    /// <summary>Configura un GPIO como salida.</summary>
    /// <param name="gpio">Número de GPIO.</param>
    public void SetGpioOutput(int gpio)
    {
        int bit = 1 << gpio;
        int r = ReadReg(BlockSys, Gpd, 1);
        WriteReg(BlockSys, Gpd, (ushort)(r & ~bit), 1);
        r = ReadReg(BlockSys, Gpoe, 1);
        WriteReg(BlockSys, Gpoe, (ushort)(r | bit), 1);
    }

    /// <summary>Fija el nivel de un GPIO.</summary>
    /// <param name="gpio">Número de GPIO.</param>
    /// <param name="high">Nivel.</param>
    public void SetGpioBit(int gpio, bool high)
    {
        int bit = 1 << gpio;
        int r = ReadReg(BlockSys, Gpo, 1);
        WriteReg(BlockSys, Gpo, (ushort)(high ? r | bit : r & ~bit), 1);
    }

    /// <summary>Escritura ficticia inicial: comprueba que el dispositivo responde.</summary>
    public void Probe() => WriteReg(BlockUsb, UsbSysCtl, 0x09, 1);

    /// <summary>Inicialización de banda base (<c>rtlsdr_init_baseband</c>).</summary>
    public void InitBaseband()
    {
        // USB.
        WriteReg(BlockUsb, UsbSysCtl, 0x09, 1);
        WriteReg(BlockUsb, UsbEpaMaxPkt, 0x0002, 2);
        WriteReg(BlockUsb, UsbEpaCtl, 0x1002, 2);

        // Encender demodulador.
        WriteReg(BlockSys, DemodCtl1, 0x22, 1);
        WriteReg(BlockSys, DemodCtl, 0xE8, 1);

        // Reinicio suave del demodulador.
        DemodWrite(1, 0x01, 0x14, 1);
        DemodWrite(1, 0x01, 0x10, 1);

        // Sin inversión de espectro ni rechazo de canal adyacente.
        DemodWrite(1, 0x15, 0x00, 1);
        DemodWrite(1, 0x16, 0x0000, 2);

        // Borrar desplazamiento DDC y frecuencia intermedia.
        for (int i = 0; i < 6; i++)
        {
            DemodWrite(1, 0x16 + i, 0x00, 1);
        }

        SetFir(DefaultFir);

        // Modo SDR, sin DAGC.
        DemodWrite(0, 0x19, 0x05, 1);

        // Registro de estado de la máquina de estados.
        DemodWrite(1, 0x93, 0xF0, 1);
        DemodWrite(1, 0x94, 0x0F, 1);

        // Sin AGC digital ni lazos de AGC RF/FI.
        DemodWrite(1, 0x11, 0x00, 1);
        DemodWrite(1, 0x04, 0x00, 1);

        // Sin filtro PID; ruta ADC I/Q por defecto.
        DemodWrite(0, 0x61, 0x60, 1);
        DemodWrite(0, 0x06, 0x80, 1);

        // Zero-IF, cancelación de continua y compensación I/Q.
        DemodWrite(1, 0xB1, 0x1B, 1);

        // Sin salida de reloj de 4,096 MHz en TP_CK0.
        DemodWrite(0, 0x0D, 0x83, 1);
    }

    /// <summary>Apaga demodulador y ADC.</summary>
    public void PowerOff() => WriteReg(BlockSys, DemodCtl, 0x20, 1);

    /// <summary>Carga los coeficientes del FIR del diezmador (formato empaquetado de 20 bytes).</summary>
    /// <param name="fir">16 coeficientes: 8 de −128…127 y 8 de −2048…2047.</param>
    /// <exception cref="ArgumentOutOfRangeException">Si algún coeficiente no cabe en su formato.</exception>
    public void SetFir(ReadOnlySpan<short> fir)
    {
        Span<byte> packed = stackalloc byte[20];
        PackFir(fir, packed);
        for (int i = 0; i < packed.Length; i++)
        {
            DemodWrite(1, 0x1C + i, packed[i], 1);
        }
    }

    /// <summary>Empaqueta los coeficientes del FIR (8 × int8 seguidos de 8 × int12).</summary>
    /// <param name="fir">16 coeficientes.</param>
    /// <param name="packed">Destino de 20 bytes.</param>
    public static void PackFir(ReadOnlySpan<short> fir, Span<byte> packed)
    {
        if (fir.Length != 16 || packed.Length < 20)
        {
            throw new ArgumentException("El FIR del RTL2832U tiene 16 coeficientes y ocupa 20 bytes.");
        }

        for (int i = 0; i < 8; i++)
        {
            if (fir[i] is < -128 or > 127)
            {
                throw new ArgumentOutOfRangeException(nameof(fir), "Coeficiente de 8 bits fuera de rango.");
            }

            packed[i] = (byte)fir[i];
        }

        for (int i = 0; i < 8; i += 2)
        {
            int v0 = fir[8 + i];
            int v1 = fir[8 + i + 1];
            if (v0 is < -2048 or > 2047 || v1 is < -2048 or > 2047)
            {
                throw new ArgumentOutOfRangeException(nameof(fir), "Coeficiente de 12 bits fuera de rango.");
            }

            int o = 8 + (i * 3 / 2);
            packed[o] = (byte)(v0 >> 4);
            packed[o + 1] = (byte)((v0 << 4) | ((v1 >> 8) & 0x0F));
            packed[o + 2] = (byte)v1;
        }
    }

    /// <summary>Programa la frecuencia intermedia del DDC (<c>rtlsdr_set_if_freq</c>).</summary>
    /// <param name="frequencyHz">FI en Hz (también la frecuencia directa en muestreo directo).</param>
    public void SetIfFrequency(long frequencyHz)
    {
        int ifFreq = ComputeIfRegister(frequencyHz);
        DemodWrite(1, 0x19, (ushort)((ifFreq >> 16) & 0x3F), 1);
        DemodWrite(1, 0x1A, (ushort)((ifFreq >> 8) & 0xFF), 1);
        DemodWrite(1, 0x1B, (ushort)(ifFreq & 0xFF), 1);
    }

    /// <summary>Valor de 22 bits del registro de FI: <c>−(f · 2²² / xtal)</c>.</summary>
    /// <param name="frequencyHz">Frecuencia.</param>
    /// <returns>Valor con signo.</returns>
    public static int ComputeIfRegister(long frequencyHz) => (int)-(frequencyHz * (1L << 22) / XtalHz);

    /// <summary>
    /// Programa la frecuencia de muestreo (<c>rtlsdr_set_sample_rate</c>): razón del remuestreador y reinicio suave.
    /// </summary>
    /// <param name="sampleRate">Frecuencia en Hz (225 001–300 000 o 900 001–3 200 000).</param>
    /// <returns>Frecuencia real obtenida.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Si el remuestreador no admite la frecuencia.</exception>
    public uint SetSampleRate(uint sampleRate)
    {
        uint ratio = ComputeResamplerRatio(sampleRate, out uint realRate);
        DemodWrite(1, 0x9F, (ushort)(ratio >> 16), 2);
        DemodWrite(1, 0xA1, (ushort)(ratio & 0xFFFF), 2);
        SetSampleFrequencyCorrection(0);
        DemodWrite(1, 0x01, 0x14, 1);
        DemodWrite(1, 0x01, 0x10, 1);
        return realRate;
    }

    /// <summary>Razón del remuestreador del RTL2832U para una frecuencia de muestreo.</summary>
    /// <param name="sampleRate">Frecuencia pedida.</param>
    /// <param name="realRate">Frecuencia real resultante.</param>
    /// <returns>Valor de 28 bits para los registros 0x9F/0xA1.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Si no está en los rangos admitidos.</exception>
    public static uint ComputeResamplerRatio(uint sampleRate, out uint realRate)
    {
        if (sampleRate <= 225_000 || sampleRate > 3_200_000 || (sampleRate > 300_000 && sampleRate <= 900_000))
        {
            throw new ArgumentOutOfRangeException(nameof(sampleRate), "Frecuencia de muestreo no admitida por el RTL2832U.");
        }

        uint ratio = (uint)((XtalHz * (1UL << 22)) / sampleRate) & 0x0FFFFFFC;
        ulong realRatio = ratio | ((ratio & 0x08000000UL) << 1);
        realRate = (uint)((XtalHz * (1UL << 22)) / realRatio);
        return ratio;
    }

    /// <summary>Corrección de frecuencia de muestreo en ppm.</summary>
    /// <param name="ppm">Desviación del cristal.</param>
    public void SetSampleFrequencyCorrection(int ppm)
    {
        int offset = (int)(-ppm * (1L << 24) / 1_000_000);
        DemodWrite(1, 0x3F, (ushort)(offset & 0xFF), 1);
        DemodWrite(1, 0x3E, (ushort)((offset >> 8) & 0x3F), 1);
    }

    /// <summary>Vacía el FIFO del endpoint bulk antes de capturar (<c>rtlsdr_reset_buffer</c>).</summary>
    public void ResetBuffer()
    {
        WriteReg(BlockUsb, UsbEpaCtl, 0x1002, 2);
        WriteReg(BlockUsb, UsbEpaCtl, 0x0000, 2);
    }

    /// <summary>AGC digital del RTL2832U.</summary>
    /// <param name="enabled">Estado.</param>
    public void SetDigitalAgc(bool enabled) => DemodWrite(0, 0x19, (ushort)(enabled ? 0x25 : 0x05), 1);

    /// <summary>Configura la ruta para sintonizadores R82xx (FI de baja frecuencia, solo ADC I, inversión de espectro).</summary>
    /// <param name="ifHz">Frecuencia intermedia del sintonizador.</param>
    public void ConfigureForLowIfTuner(long ifHz)
    {
        DemodWrite(1, 0xB1, 0x1A, 1);   // Sin Zero-IF.
        DemodWrite(0, 0x08, 0x4D, 1);   // Solo ADC I.
        SetIfFrequency(ifHz);
        DemodWrite(1, 0x15, 0x01, 1);   // Inversión de espectro.
    }

    /// <summary>Activa el muestreo directo por la rama Q (onda media sin sintonizador, p. ej. RTL-SDR Blog V3).</summary>
    public void EnableDirectSamplingQ()
    {
        DemodWrite(1, 0xB1, 0x1A, 1);   // Sin Zero-IF.
        DemodWrite(1, 0x15, 0x00, 1);   // Sin inversión.
        DemodWrite(0, 0x08, 0x4D, 1);   // Solo una entrada ADC.
        DemodWrite(0, 0x06, 0x90, 1);   // Intercambiar I/Q: entrada por la rama Q.
    }

    /// <summary>
    /// Vuelve al modo con sintonizador tras el muestreo directo: ruta ADC por defecto y la misma configuración de FI
    /// baja que en la apertura (el sintonizador debe reinicializarse aparte).
    /// </summary>
    /// <param name="ifHz">FI del sintonizador.</param>
    public void DisableDirectSampling(long ifHz)
    {
        DemodWrite(0, 0x06, 0x80, 1);
        ConfigureForLowIfTuner(ifHz);
    }

    private void Control(byte requestType, ushort value, int index, Span<byte> data)
    {
        int transferred = _usb.ControlTransfer(requestType, 0, value, (ushort)index, data, TimeoutMs);
        if (transferred != data.Length)
        {
            throw new HardwareException(ErrorCode.FalloUsb, $"El RTL2832U respondió {transferred} de {data.Length} bytes.");
        }
    }

    /// <summary>Espera breve entre operaciones del sintonizador.</summary>
    /// <param name="milliseconds">Milisegundos.</param>
    public static void Delay(int milliseconds) => Thread.Sleep(milliseconds);
}
