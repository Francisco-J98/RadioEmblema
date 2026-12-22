using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using RadioEmblema.Core.Events;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;

namespace RadioEmblema.Audio.Engine;

/// <summary>
/// Salida de audio nativa de Android mediante AAudio en modo de retrollamada, formato float estéreo.
/// </summary>
/// <remarks>
/// <para>La retrollamada nativa entra en código gestionado a través de un puntero de función
/// <c>[UnmanagedCallersOnly]</c>; el objeto se recupera con un <see cref="GCHandle"/> (sin asignaciones).</para>
/// <para>Si el sistema cambia la ruta de audio (auriculares, Bluetooth), AAudio informa
/// <c>AAUDIO_ERROR_DISCONNECTED</c>; el flujo se reabre automáticamente desde un hilo del pool, como exige AAudio.</para>
/// <para>Liberación determinista: <see cref="Stop"/> cierra el flujo nativo y libera el <see cref="GCHandle"/>.</para>
/// </remarks>
public sealed unsafe class AAudioOutput : IAudioOutput
{
    private readonly object _gate = new();
    private GCHandle _self;
    private nint _stream;
    private IAudioRenderer? _renderer;
    private int _sampleRate;
    private int _channels = 2;
    private bool _disposed;
    private int _reopening;

    /// <summary>Esperas antes de cada intento de reapertura del flujo.</summary>
    private static readonly int[] ReopenDelaysMs = { 50, 250, 750, 1500, 3000 };

    /// <inheritdoc />
    public string OutputName => "AAudio (Android)";

    /// <inheritdoc />
    public bool IsRunning => Volatile.Read(ref _stream) != 0;

    /// <inheritdoc />
    public int SampleRate => _sampleRate == 0 ? 48_000 : _sampleRate;

    /// <inheritdoc />
    public int Channels => _channels;

    /// <inheritdoc />
    public void Start(IAudioRenderer renderer)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_gate)
        {
            CloseStream();
            _renderer = renderer;
            if (!_self.IsAllocated)
            {
                _self = GCHandle.Alloc(this, GCHandleType.Normal);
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
            _renderer = null;
            if (_self.IsAllocated)
            {
                _self.Free();
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }

    private void OpenStream()
    {
        int result = AAudioNative.AAudio_createStreamBuilder(out nint builder);
        if (result != AAudioNative.Ok)
        {
            throw new RadioEmblemaException(ErrorCode.Interno, $"No se pudo crear la salida de audio ({AAudioNative.ResultText(result)}).");
        }

        try
        {
            AAudioNative.AAudioStreamBuilder_setDirection(builder, AAudioNative.DirectionOutput);
            AAudioNative.AAudioStreamBuilder_setFormat(builder, AAudioNative.FormatPcmFloat);
            AAudioNative.AAudioStreamBuilder_setChannelCount(builder, 2);
            AAudioNative.AAudioStreamBuilder_setSharingMode(builder, AAudioNative.SharingModeShared);
            AAudioNative.AAudioStreamBuilder_setPerformanceMode(builder, AAudioNative.PerformanceModePowerSaving);
            AAudioNative.TrySetMediaAttributes(builder);
            nint user = GCHandle.ToIntPtr(_self);
            AAudioNative.AAudioStreamBuilder_setDataCallback(builder, &OnData, user);
            AAudioNative.AAudioStreamBuilder_setErrorCallback(builder, &OnError, user);

            result = AAudioNative.AAudioStreamBuilder_openStream(builder, out nint stream);
            if (result != AAudioNative.Ok)
            {
                throw new RadioEmblemaException(ErrorCode.Interno, $"No se pudo abrir la salida de audio ({AAudioNative.ResultText(result)}).");
            }

            _sampleRate = AAudioNative.AAudioStream_getSampleRate(stream);
            _channels = Math.Max(1, AAudioNative.AAudioStream_getChannelCount(stream));
            Volatile.Write(ref _stream, stream);
            result = AAudioNative.AAudioStream_requestStart(stream);
            if (result != AAudioNative.Ok)
            {
                CloseStream();
                throw new RadioEmblemaException(ErrorCode.Interno, $"No se pudo iniciar la salida de audio ({AAudioNative.ResultText(result)}).");
            }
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

    /// <summary>
    /// Reabre el flujo tras un error del dispositivo (auriculares o Bluetooth que se conectan o desconectan, reinicio
    /// del servidor de audio). Lo intenta varias veces con esperas crecientes: justo después de una desconexión el
    /// dispositivo nuevo puede tardar en estar listo, y un único intento fallido dejaba la app muda hasta reiniciarla.
    /// </summary>
    private void Reopen()
    {
        if (Interlocked.Exchange(ref _reopening, 1) != 0)
        {
            return; // Ya hay una reapertura en curso.
        }

        try
        {
            RadioEmblemaException? last = null;
            foreach (int delayMs in ReopenDelaysMs)
            {
                Thread.Sleep(delayMs);
                lock (_gate)
                {
                    if (_disposed || _renderer is null || !_self.IsAllocated)
                    {
                        return;
                    }

                    CloseStream();
                    try
                    {
                        OpenStream();
                        return;
                    }
                    catch (RadioEmblemaException ex)
                    {
                        last = ex;
                    }
                }
            }

            if (last is not null)
            {
                EventBus.Post(new ErrorRaisedEvent(last.Code, "Se ha perdido la salida de audio del dispositivo.", last));
            }
        }
        finally
        {
            Volatile.Write(ref _reopening, 0);
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int OnData(nint stream, nint userData, nint audioData, int numFrames)
    {
        try
        {
            if (GCHandle.FromIntPtr(userData).Target is AAudioOutput self && self._renderer is { } renderer)
            {
                int ch = self._channels;
                renderer.Render(new Span<float>((void*)audioData, numFrames * ch), ch, self.SampleRate);
                return AAudioNative.CallbackResultContinue;
            }
        }
        catch (Exception)
        {
            // Nunca propagar excepciones a código nativo: se emite silencio en este bloque.
        }

        // Silencio con el número real de canales del flujo (suponer 2 podía escribir fuera del búfer nativo).
        int channels = 2;
        try
        {
            channels = Math.Clamp(AAudioNative.AAudioStream_getChannelCount(stream), 1, 8);
        }
        catch (Exception)
        {
            // Sin información del flujo: se mantiene el estéreo solicitado al abrirlo.
        }

        new Span<float>((void*)audioData, Math.Max(0, numFrames) * channels).Clear();
        return AAudioNative.CallbackResultContinue;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnError(nint stream, nint userData, int error)
    {
        try
        {
            // Solo cuenta el flujo en uso: un error tardío de un flujo ya sustituido no debe reabrir el nuevo.
            if (GCHandle.FromIntPtr(userData).Target is AAudioOutput self && Volatile.Read(ref self._stream) == stream)
            {
                // AAudio prohíbe cerrar el flujo desde esta retrollamada: se reabre en otro hilo.
                Task.Run(self.Reopen);
            }
        }
        catch (Exception)
        {
            // Ignorado: no se puede propagar a código nativo.
        }
    }
}
