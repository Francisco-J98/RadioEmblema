using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using RadioEmblema.Core.Events;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Hardware.Android;
using RadioEmblema.Hardware.Drivers;

namespace RadioEmblema.Hardware;

/// <summary>Receptor USB conocido por el puente.</summary>
/// <param name="Device">Identificación del dispositivo.</param>
/// <param name="HasPermission">El usuario ya concedió acceso.</param>
public readonly record struct UsbDeviceEntry(HardwareDeviceInfo Device, bool HasPermission);

/// <summary>Resultado de abrir un receptor USB en Android.</summary>
/// <param name="Status">Resultado.</param>
/// <param name="FileDescriptor">Descriptor de <c>UsbDeviceConnection</c> (propiedad de Android: no cerrarlo).</param>
/// <param name="AudioDeviceId">Id de la entrada de audio USB (sintonizadores) o -1.</param>
/// <param name="ControlInterface">Interfaz reclamada para el control.</param>
/// <param name="Message">Detalle legible del error.</param>
public readonly record struct UsbOpenResult(UsbOpenStatus Status, int FileDescriptor, int AudioDeviceId, int ControlInterface, string Message)
{
    /// <summary>Indica si la apertura tuvo éxito.</summary>
    public bool Succeeded => Status == UsbOpenStatus.Correcto && FileDescriptor >= 0;
}

/// <summary>
/// Puente con la parte nativa de Android: receptores USB (detección, permisos, apertura) y servicio en primer plano
/// (notificación multimedia, pantalla de bloqueo, foco de audio y auriculares).
/// </summary>
/// <remarks>
/// <para><b>Arquitectura:</b> el plugin Kotlin se conecta a <see cref="ControlChannelServer"/> (socket local autenticado)
/// tras una única llamada JNI (<see cref="IAndroidPlugin.ConnectBridge"/>). A partir de ahí todo funciona aunque Godot
/// esté en pausa con la pantalla apagada:</para>
/// <list type="bullet">
/// <item>Las órdenes de la pantalla de bloqueo, el foco de audio y los auriculares llegan como
/// <see cref="MediaCommandEvent"/> publicados con <see cref="EventBus.Publish{T}"/> <b>en el hilo del canal</b>: quien
/// los atienda debe ser seguro para varios hilos.</item>
/// <item>El estado y los metadatos se observan con <see cref="EventBus.SubscribeOnPostingThread{T}"/> (sin depender del
/// bucle de Godot) y un hilo emisor propio los envía a la notificación, agrupando cambios rápidos.</item>
/// <item>Las desconexiones USB se notifican de inmediato al controlador abierto (<see cref="IRadioHardwareDriver.NotifyDetached"/>)
/// y se anuncian con <see cref="HardwareConnectionEvent"/>.</item>
/// </list>
/// </remarks>
public sealed class AndroidUsbBridge : IControlMessageHandler, IDisposable
{
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(60);

    private readonly IAndroidPlugin _plugin;
    private readonly ControlChannelServer _server;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<UsbOpenResult>> _pendingOpens = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _pendingPermissions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, IRadioHardwareDriver> _openDrivers = new(StringComparer.Ordinal);
    private readonly SubscriptionBag _subscriptions = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly object _stateGate = new();
    private ImmutableArray<UsbDeviceEntry> _devices = ImmutableArray<UsbDeviceEntry>.Empty;
    private Thread? _sender;
    private volatile bool _running;
    private int _nextRequestId;

    // Estado de la notificación (protegido por _stateGate).
    private PlaybackState _playback;
    private SourceKind _source;
    private string? _stationName;
    private string? _frequencyText;
    private string? _rdsName;
    private string? _rdsText;
    private string? _streamTitle;
    private bool _playbackDirty;
    private bool _metadataDirty;

    /// <summary>Crea el puente.</summary>
    /// <param name="plugin">Acceso al plugin nativo.</param>
    /// <param name="requiredPeerUid">UID exigido al cliente del canal (pruebas); <c>null</c> = el del proceso.</param>
    public AndroidUsbBridge(IAndroidPlugin plugin, uint? requiredPeerUid = null)
    {
        _plugin = plugin ?? throw new ArgumentNullException(nameof(plugin));
        _server = new ControlChannelServer(this, requiredPeerUid);
    }

    /// <summary>Servidor del canal (expuesto para diagnóstico y pruebas).</summary>
    public ControlChannelServer Channel => _server;

    /// <summary>Indica si el plugin está conectado al canal.</summary>
    public bool IsConnected => _server.IsClientConnected;

    /// <summary>Receptores compatibles conectados (instantánea inmutable; leerla es atómico: un solo campo de referencia).</summary>
    public ImmutableArray<UsbDeviceEntry> Devices => _devices;

    /// <summary>
    /// Arranca el canal y pide al plugin que se conecte. Llamar desde el hilo principal de Godot.
    /// </summary>
    /// <returns><c>false</c> si no hay plugin (escritorio, editor) y el puente queda inactivo.</returns>
    public bool Start()
    {
        if (_running)
        {
            return true;
        }

        if (!_plugin.IsAvailable)
        {
            return false;
        }

        _server.Start();
        _running = true;
        _subscriptions.Add(EventBus.SubscribeOnPostingThread<PlaybackStateChangedEvent>(OnPlaybackState));
        _subscriptions.Add(EventBus.SubscribeOnPostingThread<StationChangedEvent>(OnStationChanged));
        _subscriptions.Add(EventBus.SubscribeOnPostingThread<FrequencyChangedEvent>(OnFrequencyChanged));
        _subscriptions.Add(EventBus.SubscribeOnPostingThread<NowPlayingEvent>(OnNowPlaying));
        _subscriptions.Add(EventBus.SubscribeOnPostingThread<RdsDataEvent>(OnRds));
        _sender = new Thread(SenderLoop) { IsBackground = true, Name = "RadioEmblema notificación" };
        _sender.Start();
        return _plugin.ConnectBridge(_server.SocketName, _server.TokenHex);
    }

    /// <summary>Pide al plugin la lista actualizada de receptores.</summary>
    /// <returns><c>true</c> si se envió.</returns>
    public bool RefreshDevices() => SendSimple(ControlMessageType.UsbListRequest);

    /// <summary>Pide permiso USB al usuario (o confirma que ya lo tiene).</summary>
    /// <param name="deviceName">Ruta del dispositivo.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns><c>true</c> si el usuario concedió el permiso.</returns>
    /// <exception cref="InvalidOperationException">Si el plugin no está conectado.</exception>
    public async Task<bool> RequestPermissionAsync(string deviceName, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(deviceName);
        var tcs = _pendingPermissions.GetOrAdd(deviceName, static _ => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
        if (!SendString(ControlMessageType.UsbPermissionRequest, deviceName))
        {
            _pendingPermissions.TryRemove(deviceName, out _);
            throw new InvalidOperationException("El puente con Android no está conectado.");
        }

        using CancellationTokenRegistration registration = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        return await tcs.Task.ConfigureAwait(false);
    }

    /// <summary>
    /// Abre un receptor: Android reclama la interfaz y entrega el descriptor (y la entrada de audio en sintonizadores,
    /// pidiendo el permiso de audio si falta).
    /// </summary>
    /// <param name="deviceName">Ruta del dispositivo.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Resultado; comprobar <see cref="UsbOpenResult.Succeeded"/>.</returns>
    /// <exception cref="InvalidOperationException">Si el plugin no está conectado.</exception>
    /// <exception cref="TimeoutException">Si Android no responde en 60 s.</exception>
    public async Task<UsbOpenResult> OpenAsync(string deviceName, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(deviceName);
        int requestId = Interlocked.Increment(ref _nextRequestId);
        var tcs = new TaskCompletionSource<UsbOpenResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingOpens[requestId] = tcs;
        Span<byte> frame = stackalloc byte[ControlProtocol.MaxStringBytes + 16];
        var writer = new ControlFrameWriter(frame, ControlMessageType.UsbOpenRequest);
        writer.I32(requestId);
        writer.Str(deviceName);
        if (!_server.Send(frame[..writer.Complete()]))
        {
            _pendingOpens.TryRemove(requestId, out _);
            throw new InvalidOperationException("El puente con Android no está conectado.");
        }

        try
        {
            return await tcs.Task.WaitAsync(OpenTimeout, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _pendingOpens.TryRemove(requestId, out _);
        }
    }

    /// <summary>
    /// Registra el controlador que usa un dispositivo abierto para avisarle de inmediato si se desconecta.
    /// </summary>
    /// <param name="driver">Controlador abierto.</param>
    public void TrackDriver(IRadioHardwareDriver driver)
    {
        ArgumentNullException.ThrowIfNull(driver);
        _openDrivers[driver.Device.DeviceName] = driver;
    }

    /// <summary>Cierra un receptor en Android (después de liberar el controlador).</summary>
    /// <param name="deviceName">Ruta del dispositivo.</param>
    public void Close(string deviceName)
    {
        _openDrivers.TryRemove(deviceName, out _);
        SendString(ControlMessageType.UsbClose, deviceName);
    }

    /// <summary>Detiene el servicio en primer plano y retira la notificación.</summary>
    public void StopService() => SendSimple(ControlMessageType.StopService);

    /// <summary>Cierra el canal y libera los recursos (idempotente).</summary>
    public void Dispose()
    {
        if (!_running)
        {
            _server.Dispose();
            return;
        }

        _running = false;
        _subscriptions.Dispose();
        _wake.Set();
        _sender?.Join(TimeSpan.FromSeconds(1));
        _plugin.DisconnectBridge();
        _server.Dispose();
        _wake.Dispose();
        foreach (var pending in _pendingOpens.Values)
        {
            pending.TrySetCanceled();
        }

        foreach (var pending in _pendingPermissions.Values)
        {
            pending.TrySetCanceled();
        }
    }

    /// <inheritdoc />
    void IControlMessageHandler.OnClientConnected()
    {
        lock (_stateGate)
        {
            _playbackDirty = true;
            _metadataDirty = true;
        }

        _wake.Set();
    }

    /// <inheritdoc />
    void IControlMessageHandler.OnClientDisconnected()
    {
        foreach (var pending in _pendingOpens.Values)
        {
            pending.TrySetResult(new UsbOpenResult(UsbOpenStatus.FalloApertura, -1, -1, -1, "Se perdió la conexión con Android."));
        }
    }

    /// <inheritdoc />
    void IControlMessageHandler.OnMessage(ref ControlFrameReader message)
    {
        switch (message.Type)
        {
            case ControlMessageType.MediaCommand:
                byte command = message.U8();
                if (command <= (byte)MediaCommand.AuricularesDesconectados)
                {
                    EventBus.Publish(new MediaCommandEvent((MediaCommand)command));
                }

                break;

            case ControlMessageType.UsbDevices:
                int count = message.U16();
                var builder = ImmutableArray.CreateBuilder<UsbDeviceEntry>(count);
                for (int i = 0; i < count; i++)
                {
                    builder.Add(ReadDevice(ref message));
                }

                ImmutableArray<UsbDeviceEntry> previous = ImmutableInterlocked.InterlockedExchange(ref _devices, builder.MoveToImmutable());
                foreach (UsbDeviceEntry entry in _devices)
                {
                    if (!Contains(previous, entry.Device.DeviceName))
                    {
                        EventBus.Post(new HardwareConnectionEvent(entry.Device, entry.HasPermission ? HardwareConnectionState.PermisoConcedido : HardwareConnectionState.Detectado));
                    }
                }

                break;

            case ControlMessageType.UsbAttached:
                UsbDeviceEntry attached = ReadDevice(ref message);
                ImmutableInterlocked.Update(ref _devices, static (list, item) => Remove(list, item.Device.DeviceName).Add(item), attached);
                EventBus.Post(new HardwareConnectionEvent(attached.Device, attached.HasPermission ? HardwareConnectionState.PermisoConcedido : HardwareConnectionState.Detectado));
                break;

            case ControlMessageType.UsbDetached:
                OnDetached(message.Str());
                break;

            case ControlMessageType.UsbPermission:
                string name = message.Str();
                bool granted = message.U8() != 0;
                ImmutableInterlocked.Update(ref _devices, static (list, arg) => SetPermission(list, arg.name, arg.granted), (name, granted));
                if (_pendingPermissions.TryRemove(name, out TaskCompletionSource<bool>? tcs))
                {
                    tcs.TrySetResult(granted);
                }

                if (TryFind(name, out UsbDeviceEntry device))
                {
                    EventBus.Post(new HardwareConnectionEvent(device.Device, granted ? HardwareConnectionState.PermisoConcedido : HardwareConnectionState.PermisoDenegado));
                }

                break;

            case ControlMessageType.UsbOpened:
                int requestId = message.I32();
                message.Str(); // Nombre (informativo).
                var status = (UsbOpenStatus)message.U8();
                int fd = message.I32();
                int audioId = message.I32();
                string text = message.Str();
                int controlInterface = message.Remaining > 0 ? message.U8() : 0;
                if (_pendingOpens.TryGetValue(requestId, out TaskCompletionSource<UsbOpenResult>? open))
                {
                    open.TrySetResult(new UsbOpenResult(status, fd, audioId, controlInterface == 0xFF ? -1 : controlInterface, text));
                }

                break;
        }
    }

    private void OnDetached(string name)
    {
        if (_openDrivers.TryRemove(name, out IRadioHardwareDriver? driver))
        {
            driver.NotifyDetached();
        }

        if (TryFind(name, out UsbDeviceEntry entry))
        {
            ImmutableInterlocked.Update(ref _devices, static (list, n) => Remove(list, n), name);
            EventBus.Post(new HardwareConnectionEvent(entry.Device, HardwareConnectionState.Desconectado));
        }
    }

    private static UsbDeviceEntry ReadDevice(ref ControlFrameReader message)
    {
        string name = message.Str();
        int vid = message.U16();
        int pid = message.U16();
        string product = message.Str();
        byte family = message.U8();
        bool permission = message.U8() != 0;
        HardwareKind kind = HardwareDriverFactory.Identify(vid, pid);
        if (kind == HardwareKind.Desconocido && family <= (byte)HardwareKind.AudioUsbGenerico)
        {
            kind = (HardwareKind)family;
        }

        return new UsbDeviceEntry(new HardwareDeviceInfo(vid, pid, name, kind, product.Length == 0 ? null : product), permission);
    }

    private bool TryFind(string name, out UsbDeviceEntry entry)
    {
        foreach (UsbDeviceEntry e in Devices)
        {
            if (string.Equals(e.Device.DeviceName, name, StringComparison.Ordinal))
            {
                entry = e;
                return true;
            }
        }

        entry = default;
        return false;
    }

    private static bool Contains(ImmutableArray<UsbDeviceEntry> list, string name)
    {
        foreach (UsbDeviceEntry e in list)
        {
            if (string.Equals(e.Device.DeviceName, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static ImmutableArray<UsbDeviceEntry> Remove(ImmutableArray<UsbDeviceEntry> list, string name)
    {
        for (int i = 0; i < list.Length; i++)
        {
            if (string.Equals(list[i].Device.DeviceName, name, StringComparison.Ordinal))
            {
                return list.RemoveAt(i);
            }
        }

        return list;
    }

    private static ImmutableArray<UsbDeviceEntry> SetPermission(ImmutableArray<UsbDeviceEntry> list, string name, bool granted)
    {
        for (int i = 0; i < list.Length; i++)
        {
            if (string.Equals(list[i].Device.DeviceName, name, StringComparison.Ordinal))
            {
                return list.SetItem(i, list[i] with { HasPermission = granted });
            }
        }

        return list;
    }

    // ---- Observadores en el hilo que publica: copian y despiertan al emisor (no bloquean) ----

    private void OnPlaybackState(in PlaybackStateChangedEvent evt)
    {
        lock (_stateGate)
        {
            _playback = evt.Current;
            _source = evt.Source;
            _playbackDirty = true;
            if (evt.Current == PlaybackState.Detenido)
            {
                _streamTitle = null;
                _rdsName = null;
                _rdsText = null;
                _metadataDirty = true;
            }
        }

        _wake.Set();
    }

    private void OnStationChanged(in StationChangedEvent evt)
    {
        lock (_stateGate)
        {
            _stationName = evt.Station?.Name;
            _source = evt.Source;
            _streamTitle = null;
            _rdsName = null;
            _rdsText = null;
            _metadataDirty = true;
        }

        _wake.Set();
    }

    private void OnFrequencyChanged(in FrequencyChangedEvent evt)
    {
        string text = string.Concat(evt.Band == RadioBand.FM ? "FM " : "AM ", evt.Frequency.ToString());
        lock (_stateGate)
        {
            _frequencyText = text;
            _rdsName = null;
            _rdsText = null;
            _metadataDirty = true;
        }

        _wake.Set();
    }

    private void OnNowPlaying(in NowPlayingEvent evt)
    {
        lock (_stateGate)
        {
            _streamTitle = evt.Title;
            _metadataDirty = true;
        }

        _wake.Set();
    }

    private void OnRds(in RdsDataEvent evt)
    {
        lock (_stateGate)
        {
            _rdsName = evt.ProgramService;
            _rdsText = evt.RadioText;
            _metadataDirty = true;
        }

        _wake.Set();
    }

    /// <summary>Compone el título y el subtítulo de la notificación a partir del estado observado.</summary>
    /// <returns>Título (emisora, PS de RDS o frecuencia) y subtítulo (título ICY o RadioText).</returns>
    internal (string Title, string Subtitle) ComposeMetadata()
    {
        lock (_stateGate)
        {
            string title = _stationName ?? _rdsName ?? _frequencyText ?? "RadioEmblema";
            string subtitle = _source == SourceKind.Internet
                ? _streamTitle ?? string.Empty
                : _rdsText ?? (ReferenceEquals(title, _frequencyText) ? null : _frequencyText) ?? string.Empty;
            return (title, subtitle);
        }
    }

    private void SenderLoop()
    {
        byte[] frame = new byte[(ControlProtocol.MaxStringBytes * 2) + 16];
        while (_running)
        {
            _wake.WaitOne(1000);
            if (!_running)
            {
                return;
            }

            // Agrupar ráfagas (p. ej. RDS + estado) en un solo envío.
            Thread.Sleep(50);
            bool playbackDirty;
            bool metadataDirty;
            PlaybackState playback;
            SourceKind source;
            lock (_stateGate)
            {
                playbackDirty = _playbackDirty;
                metadataDirty = _metadataDirty;
                playback = _playback;
                source = _source;
                _playbackDirty = false;
                _metadataDirty = false;
            }

            if (!_server.IsClientConnected)
            {
                continue;
            }

            if (metadataDirty)
            {
                (string title, string subtitle) = ComposeMetadata();
                var writer = new ControlFrameWriter(frame, ControlMessageType.Metadata);
                writer.Str(title);
                writer.Str(subtitle);
                _server.Send(frame.AsSpan(0, writer.Complete()));
            }

            if (playbackDirty)
            {
                var writer = new ControlFrameWriter(frame, ControlMessageType.Playback);
                writer.U8((byte)playback);
                writer.U8((byte)source);
                _server.Send(frame.AsSpan(0, writer.Complete()));
            }
        }
    }

    private bool SendSimple(ControlMessageType type)
    {
        Span<byte> frame = stackalloc byte[4];
        var writer = new ControlFrameWriter(frame, type);
        return _server.Send(frame[..writer.Complete()]);
    }

    private bool SendString(ControlMessageType type, string value)
    {
        Span<byte> frame = stackalloc byte[ControlProtocol.MaxStringBytes + 8];
        var writer = new ControlFrameWriter(frame, type);
        writer.Str(value);
        return _server.Send(frame[..writer.Complete()]);
    }
}
