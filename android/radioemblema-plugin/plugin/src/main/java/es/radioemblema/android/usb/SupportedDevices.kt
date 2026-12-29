package es.radioemblema.android.usb

/** Familia de receptor; los valores coinciden con `HardwareKind` de C# (0 desconocido, 1 RTL-SDR, 2 Si470x). */
enum class DeviceFamily(val code: Int) {
    UNKNOWN(0), RTL_SDR(1), SI470X(2)
}

/**
 * Modelo de receptor USB reconocido.
 * @property vendorId VID USB.
 * @property productId PID USB.
 * @property family familia de controlador.
 * @property label nombre comercial.
 */
data class SupportedDevice(val vendorId: Int, val productId: Int, val family: DeviceFamily, val label: String)

/**
 * Tabla de receptores compatibles. Debe coincidir con `res/xml/radioemblema_usb_filter.xml` y con
 * `HardwareDriverFactory.cs` (las tres se generan de la misma lista).
 */
object SupportedDevices {
    /** Todos los modelos conocidos. */
    val all: List<SupportedDevice> = listOf(
        SupportedDevice(0x0BDA, 0x2832, DeviceFamily.RTL_SDR, "RTL2832U genérico"),
        SupportedDevice(0x0BDA, 0x2838, DeviceFamily.RTL_SDR, "RTL2832U OEM (RTL-SDR Blog, Nooelec)"),
        SupportedDevice(0x0413, 0x6680, DeviceFamily.RTL_SDR, "DigitalNow Quad DVB-T"),
        SupportedDevice(0x0413, 0x6F0F, DeviceFamily.RTL_SDR, "Leadtek WinFast DTV Dongle mini D"),
        SupportedDevice(0x0458, 0x707F, DeviceFamily.RTL_SDR, "Genius TVGo DVB-T03"),
        SupportedDevice(0x0CCD, 0x00A9, DeviceFamily.RTL_SDR, "Terratec Cinergy T Stick Black (rev. 1)"),
        SupportedDevice(0x0CCD, 0x00B3, DeviceFamily.RTL_SDR, "Terratec NOXON DAB/DAB+ (rev. 1)"),
        SupportedDevice(0x0CCD, 0x00D3, DeviceFamily.RTL_SDR, "Terratec Cinergy T Stick RC (rev. 3)"),
        SupportedDevice(0x0CCD, 0x00D7, DeviceFamily.RTL_SDR, "Terratec T Stick PLUS"),
        SupportedDevice(0x0CCD, 0x00E0, DeviceFamily.RTL_SDR, "Terratec NOXON DAB/DAB+ (rev. 2)"),
        SupportedDevice(0x1554, 0x5020, DeviceFamily.RTL_SDR, "PixelView PV-DT235U(RN)"),
        SupportedDevice(0x15F4, 0x0131, DeviceFamily.RTL_SDR, "Astrometa DVB-T/DVB-T2"),
        SupportedDevice(0x15F4, 0x0133, DeviceFamily.RTL_SDR, "HanfTek DAB+FM+DVB-T"),
        SupportedDevice(0x185B, 0x0620, DeviceFamily.RTL_SDR, "Compro Videomate U620F"),
        SupportedDevice(0x185B, 0x0650, DeviceFamily.RTL_SDR, "Compro Videomate U650F"),
        SupportedDevice(0x1B80, 0xD393, DeviceFamily.RTL_SDR, "GIGABYTE GT-U7300"),
        SupportedDevice(0x1B80, 0xD394, DeviceFamily.RTL_SDR, "DIKOM USB-DVBT HD"),
        SupportedDevice(0x1B80, 0xD395, DeviceFamily.RTL_SDR, "Peak 102569AGPK"),
        SupportedDevice(0x1B80, 0xD39D, DeviceFamily.RTL_SDR, "SVEON STV20 DVB-T USB & FM"),
        SupportedDevice(0x1D19, 0x1101, DeviceFamily.RTL_SDR, "Dexatek DK DVB-T (Logilink VG0002A)"),
        SupportedDevice(0x1D19, 0x1102, DeviceFamily.RTL_SDR, "Dexatek DK DVB-T (MSI DigiVox mini II)"),
        SupportedDevice(0x1D19, 0x1103, DeviceFamily.RTL_SDR, "Dexatek DK 5217 DVB-T"),
        SupportedDevice(0x1D19, 0x1104, DeviceFamily.RTL_SDR, "MSI DigiVox Micro HD"),
        SupportedDevice(0x1F4D, 0xB803, DeviceFamily.RTL_SDR, "GTek T803"),
        SupportedDevice(0x1F4D, 0xC803, DeviceFamily.RTL_SDR, "Lifeview LV5TDeluxe"),
        SupportedDevice(0x1F4D, 0xD286, DeviceFamily.RTL_SDR, "MyGica TD312"),
        SupportedDevice(0x1F4D, 0xD803, DeviceFamily.RTL_SDR, "PROlectrix DV107669"),
        SupportedDevice(0x10C4, 0x818A, DeviceFamily.SI470X, "Silicon Labs USB FM Radio (Si470x)"),
        SupportedDevice(0x06E1, 0xA155, DeviceFamily.SI470X, "ADS InstantFM Music (Si470x)"),
    )

    private val byId: Map<Int, SupportedDevice> = all.associateBy { key(it.vendorId, it.productId) }

    /** Busca un modelo por VID/PID; `null` si no es compatible. */
    fun find(vendorId: Int, productId: Int): SupportedDevice? = byId[key(vendorId, productId)]

    private fun key(vendorId: Int, productId: Int): Int = (vendorId shl 16) or (productId and 0xFFFF)
}
