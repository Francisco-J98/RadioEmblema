using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Audio.Engine;

/// <summary>Captura de PCM de 16 bits desde una entrada de audio (abstracción para pruebas).</summary>
public interface IPcmCapture : IDisposable
{
    /// <summary>Frecuencia de muestreo real.</summary>
    int SampleRate { get; }

    /// <summary>Canales reales (1 o 2).</summary>
    int Channels { get; }

    /// <summary>Indica si la entrada se ha perdido definitivamente.</summary>
    bool IsDisconnected { get; }

    /// <summary>Empieza a capturar.</summary>
    void Start();

    /// <summary>Detiene la captura (idempotente).</summary>
    void Stop();

    /// <summary>Lee muestras intercaladas disponibles. Zero-GC, no bloquea.</summary>
    /// <param name="destination">Destino.</param>
    /// <returns>Muestras copiadas.</returns>
    int Read(Span<short> destination);
}

/// <summary>
/// Captura AAudio de una entrada concreta (la tarjeta de audio USB de un sintonizador Si470x) en PCM de 16 bits.
/// </summary>
/// <remarks>
/// <para>AAudio llama a la retrollamada en su propio hilo de tiempo real, independiente de Godot: la captura sigue con la
/// pantalla apagada (el servicio en primer plano declara el tipo <c>microphone</c> para ello).</para>
/// <para><b>Memoria:</b> anillo fijo de 2¹⁷ muestras (~1,4 s estéreo a 48 kHz); la retrollamada no asigna. Requiere el
/// permiso <c>RECORD_AUDIO</c>, que el plugin pide antes de abrir el sintonizador.</para>
/// <para><b>Privacidad:</b> el id pedido es solo una preferencia para Android, que puede dar otra entrada (p. ej. el
/// micrófono) si la del sintonizador desaparece. Cada bloque comprueba el dispositivo real: si no es el pedido, se
/// descarta sin leerlo y la captura se detiene.</para>
/// <para>Ante <c>AAUDIO_ERROR_DISCONNECTED</c> intenta reabrir una vez en otro hilo; si falla, queda
/// <see cref="IsDisconnected"/>.</para>
/// </remarks>
public sealed unsafe class AAudioCapture : IPcmCapture
{
    private readonly RingBuffer<short> _ring = new(1 << 17);
    private readonly object _gate = new();
    private readonly int _deviceId;
    private GCHandle _self;
    private nint _stream;
    private int _sampleRate;
    private int _channels = 2;
    private volatile bool _disconnected;
    private bool _reopened;
    private bool _disposed;

    /// <summary>Crea la captura (sin abrir).</summary>
    /// <param name="deviceId">Id de <c>AudioDeviceInfo</c> de la entrada.</param>
    public AAudioCapture(int deviceId)
    {
        _deviceId = deviceId;
    }

    /// <inheritdoc />
    public int SampleRate => _sampleRate == 0 ? 48_000 : _sampleRate;

    /// <inheritdoc />
    public int Channels => _channels;

    /// <inheritdoc />
    public bool IsDisconnected => _disconnected;

    /// <inheritdoc />
    /// <exception cref="HardwareException">Si AAudio no puede abrir la entrada.</exception>
    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_stream != 0)
            {
                return;
            }

            if (!_self.IsAllocated)
            {
                _self = GCHandle.Alloc(this);
            }

            OpenStream();
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        lock (_gate)
        {
            CloseStream();
            _ring.Clear();
        }
    }

    /// <inheritdoc />
    public int Read(Span<short> destination) => _ring.Read(destination);

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CloseStream();
            if (_self.IsAllocated)
            {
                _self.Free();
            }
        }
    }

    private void OpenStream()
    {
        int result = AAudioNative.AAudio_createStreamBuilder(out nint builder);
        if (result != AAudioNative.Ok)
        {
            throw new HardwareException(ErrorCode.FalloUsb, $"No se pudo preparar la captura de audio ({AAudioNative.ResultText(result)}).");
        }

        try
        {
            AAudioNative.AAudioStreamBuilder_setDirection(builder, AAudioNative.DirectionInput);
            AAudioNative.AAudioStreamBuilder_setDeviceId(builder, _deviceId);
            AAudioNative.AAudioStreamBuilder_setFormat(builder, AAudioNative.FormatPcmI16);
            AAudioNative.AAudioStreamBuilder_setChannelCount(builder, 2);
            AAudioNative.AAudioStreamBuilder_setSharingMode(builder, AAudioNative.SharingModeShared);
            AAudioNative.AAudioStreamBuilder_setPerformanceMode(builder, AAudioNative.PerformanceModePowerSaving);
            try
            {
                AAudioNative.AAudioStreamBuilder_setInputPreset(builder, AAudioNative.InputPresetUnprocessed);
            }
            catch (EntryPointNotFoundException)
            {
                // Android 8.x: preajuste por defecto.
            }

            nint user = GCHandle.ToIntPtr(_self);
            AAudioNative.AAudioStreamBuilder_setDataCallback(builder, &OnData, user);
            AAudioNative.AAudioStreamBuilder_setErrorCallback(builder, &OnError, user);
            result = AAudioNative.AAudioStreamBuilder_openStream(builder, out nint stream);
            if (result != AAudioNative.Ok)
            {
                throw new HardwareException(ErrorCode.PermisoAudioDenegado, $"No se pudo abrir la entrada de audio del sintonizador ({AAudioNative.ResultText(result)}).");
            }

            _sampleRate = AAudioNative.AAudioStream_getSampleRate(stream);
            _channels = Math.Clamp(AAudioNative.AAudioStream_getChannelCount(stream), 1, 2);
            Volatile.Write(ref _stream, stream);
            result = AAudioNative.AAudioStream_requestStart(stream);
            if (result != AAudioNative.Ok)
            {
                CloseStream();
                throw new HardwareException(ErrorCode.FalloUsb, $"No se pudo iniciar la captura de audio ({AAudioNative.ResultText(result)}).");
            }

            _disconnected = false;
        }
        finally
        {
            AAudioNative.AAudioStreamBuilder_delete(builder);
        }
    }

    private void CloseStream()
    {
        nint stream = Interlocked.Exchange(ref _stream, 0);
        if (stream != 0)
        {
            AAudioNative.AAudioStream_requestStop(stream);
            AAudioNative.AAudioStream_close(stream);
        }
    }

    private void Reopen()
    {
        lock (_gate)
        {
            if (_disposed || _reopened)
            {
                _disconnected = true;
                return;
            }

            _reopened = true;
            CloseStream();
            try
            {
                OpenStream();
            }
            catch (HardwareException)
            {
                _disconnected = true;
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int OnData(nint stream, nint userData, nint audioData, int numFrames)
    {
        try
        {
            if (GCHandle.FromIntPtr(userData).Target is AAudioCapture self)
            {
                int actual = AAudioNative.AAudioStream_getDeviceId(stream);
                if (actual != 0 && actual != self._deviceId)
                {
                    self._disconnected = true;
                    return AAudioNative.CallbackResultStop;
                }

                self._ring.Write(new ReadOnlySpan<short>((void*)audioData, numFrames * self._channels));
            }
        }
        catch (Exception)
        {
            // Nunca propagar excepciones a código nativo.
        }

        return AAudioNative.CallbackResultContinue;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnError(nint stream, nint userData, int error)
    {
        try
        {
            if (error == AAudioNative.ErrorDisconnected && GCHandle.FromIntPtr(userData).Target is AAudioCapture self)
            {
                Task.Run(self.Reopen); // AAudio prohíbe cerrar el flujo desde esta retrollamada.
            }
        }
        catch (Exception)
        {
            // Ignorado: no se puede propagar a código nativo.
        }
    }
}
