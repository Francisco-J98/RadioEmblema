package es.radioemblema.android.usb

/** Decide qué entrada de audio USB pertenece al sintonizador. Sin dependencias de Android, para poder probarlo. */
internal object AudioInputMatcher {
    /**
     * @param tunerName nombre de producto del sintonizador, si lo informa.
     * @param inputNames nombres de las entradas de audio USB presentes.
     * @param otherUsbAudio hay otro aparato USB con audio conectado (auriculares, cámara…).
     * @return posición en [inputNames], o -1 si ninguna es con seguridad la del sintonizador.
     */
    fun choose(tunerName: String?, inputNames: List<String?>, otherUsbAudio: Boolean): Int {
        if (!tunerName.isNullOrBlank()) {
            val byName = inputNames.indexOfFirst { it?.contains(tunerName.trim(), ignoreCase = true) == true }
            if (byName >= 0) return byName
        }
        return if (inputNames.size == 1 && !otherUsbAudio) 0 else -1
    }
}
