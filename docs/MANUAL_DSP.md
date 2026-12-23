# Manual DSP de RadioEmblema

Este documento describe la cadena de procesado de señal de `src/Audio/DSP`, que solo se usa en modo USB con receptores SDR (los Si470x demodulan por hardware). No ha cambiado en la 1.1.x. Todo el código es C# puro, sin bibliotecas nativas, y no asigna memoria por bloque: los búferes se dimensionan en el constructor (máximo `DspConstants.MaxIqBlock` = 65 536 muestras IQ por llamada).

## Frecuencias de muestreo

Todas las decimaciones son enteras, así no hace falta interpolar dentro de la cadena:

| Etapa | Frecuencia | Decimación |
|-------|-----------:|-----------:|
| IQ del RTL-SDR | 1 140 000 S/s | — |
| Discriminador FM | 380 000 S/s | /3 |
| Señal múltiplex (MPX) | 190 000 S/s | /2 |
| Audio | 47 500 S/s | /4 |
| RDS (banda base) | 19 000 S/s | MPX /10 |

El `AudioEngine` remuestrea los 47 500 Hz a la frecuencia de la salida (48 kHz habitualmente) con interpolación cúbica de Hermite.

## FM de banda ancha (WFM, `FmDemodulator`)

1. **Filtro de canal**: FIR complejo de 31 coeficientes, corte 110 kHz, decimación /3.
2. **Discriminador**: diferencia de fase entre muestras consecutivas, `atan2(Im(x·conj(x₋₁)), Re(...))` con `DspMath.FastAtan2` (error < 3·10⁻⁴ rad), normalizada a la desviación de 75 kHz.
3. **MPX**: FIR /2 con corte 68 kHz (conserva piloto a 19 kHz, L−R a 38 kHz y RDS a 57 kHz).
4. **Piloto**: paso banda (biquad, Q = 25) a 19 kHz y PLL proporcional-integral (kp = 0,02, ki = 0,0002). El oscilador da `sin(2θ)` coherente para demodular L−R.
5. **Detección de estéreo con histéresis**: se exige potencia de piloto > 0,0005 y calidad de enganche > 0,35 para activar, y se desactiva por debajo de 0,2. Así se evita el parpadeo del indicador.
6. **Mezcla estéreo progresiva (*blend*)**: con señal débil se reduce la componente L−R para no amplificar ruido.
7. **Suma y diferencia**: FIR /4 de 127 coeficientes con corte 15,5 kHz. `L = S + D`, `R = S − D`.
8. **Desénfasis** de 50 µs (norma europea), bloqueo de continua y salida estéreo.

**FM estrecha (NFM)** usa decimación /6 y /4 con canal de 8 kHz y sin piloto ni RDS.

## AM (`AmDemodulator`)

FIR complejo /6 y luego /4 con corte de 4,5 kHz (canal de 9 kHz, rejilla europea), detector de envolvente `|x|`, control automático de ganancia que normaliza por el nivel de portadora (constante de tiempo de 0,5 s), bloqueo de continua y paso bajo de 4,5 kHz. En onda media el RTL-SDR trabaja en muestreo directo (rama Q), lo configura `RtlSdrDriver`.

## RDS (`RdsDecoder`)

1. **Bajada a banda base**: NCO a 57 kHz sobre la MPX y FIR complejo /10 de 95 coeficientes con corte 2,4 kHz → 19 000 S/s, es decir 16 muestras por bit (1 187,5 bit/s).
2. **Bucle de Costas** para recuperar la portadora suprimida.
3. **Filtro adaptado bifase** de 16 muestras. Cada 32 bits se elige la fase de muestreo con más energía.
4. **Decodificación diferencial** de los bits.
5. **Sincronía de bloque**: síndrome = resto del bloque de 26 bits módulo el polinomio 0x5B9. Desplazamientos A = 0x0FC, B = 0x198, C = 0x168, C' = 0x350, D = 0x1B4. Se exigen dos bloques válidos consecutivos y en el orden correcto, separados exactamente 26 bits, para entrar en sincronía. Se pierde si más de 35 de cada 50 bloques son erróneos.
6. **Grupos**: 0A/0B (PS, 8 caracteres en 4 segmentos), 2A/2B (RadioText de 64 o 32 caracteres) y PI. Los caracteres se traducen con la tabla RDS de Europa occidental (tildes, ñ, ç) sin asignar cadenas: el texto se compone en búferes fijos y se publica con `RdsDataEvent` solo cuando está completo y ha cambiado.

## Medida de señal (`SignalMeter`)

- **Nivel** en dBFS a partir de la potencia media del IQ.
- **SNR** estimada comparando la densidad de potencia dentro del canal con la de fuera del canal en el mismo bloque. Es la base de la búsqueda automática (`SdrRadioSource.ScanAsync`, umbral configurable) y del vúmetro.

## Comprobaciones

`tests/Verificacion` genera IQ sintético con un transmisor FM completo (piloto, L−R, RDS con PS, RT y PI) y comprueba:

- el enganche estéreo;
- la separación L 39 dB / R 29 dB;
- la decodificación RDS exacta;
- la recuperación AM de un tono de 1 kHz 56 dB por encima de los armónicos;
- cero bytes asignados por bloque.

Todo ello con señal sintética: no consta ninguna prueba con un receptor físico.

Ver [ARQUITECTURA.md](ARQUITECTURA.md).
