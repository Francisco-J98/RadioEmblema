using System;
using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;

namespace RadioEmblema.Hardware.Android;

/// <summary>Receptor de los mensajes del canal de control.</summary>
public interface IControlMessageHandler
{
    /// <summary>Se ha autenticado un cliente (también tras cada reconexión).</summary>
    void OnClientConnected();

    /// <summary>El cliente se ha desconectado.</summary>
    void OnClientDisconnected();

    /// <summary>Mensaje recibido. Se llama en el hilo lector del canal; no debe bloquear.</summary>
    /// <param name="message">Lector de la carga (válido solo durante la llamada).</param>
    void OnMessage(ref ControlFrameReader message);
}

/// <summary>
/// Servidor del canal de control: socket Unix de espacio abstracto con nombre aleatorio, al que se conecta el plugin
/// Kotlin del mismo proceso.
/// </summary>
/// <remarks>
/// <para><b>Seguridad:</b> los sockets abstractos no tienen permisos de archivo, así que se exigen tres barreras:
/// (1) nombre aleatorio de 128 bits que solo viaja por JNI; (2) el UID del par (<c>SO_PEERCRED</c>) debe ser el del
/// propio proceso; (3) el primer mensaje debe ser <see cref="ControlMessageType.Hello"/> con la versión y el testigo
/// de 128 bits, comparado en tiempo constante, en menos de 2 s. Si algo falla se cierra la conexión.</para>
/// <para><b>Hilos:</b> un hilo de fondo acepta y lee; <see cref="Send"/> es seguro desde cualquier hilo. Solo hay un
/// cliente activo: uno nuevo y autenticado sustituye al anterior.</para>
/// <para><b>Memoria:</b> búfer de recepción fijo de <see cref="ControlProtocol.MaxFrame"/> bytes; recibir no asigna.</para>
/// </remarks>
public sealed class ControlChannelServer : IDisposable
{
    private const int SolSocket = 1;
    private const int SoPeerCred = 17;

    private readonly IControlMessageHandler _handler;
    private readonly byte[] _token = new byte[ControlProtocol.TokenBytes];
    private readonly byte[] _receive = new byte[ControlProtocol.MaxFrame];
    private readonly object _sendGate = new();
    private readonly uint? _requiredUid;
    private Socket? _listener;
    private Socket? _client;
    private Thread? _thread;
    private volatile bool _running;
    private int _rejected;

    /// <summary>Crea el servidor con un nombre y un testigo aleatorios.</summary>
    /// <param name="handler">Receptor de mensajes.</param>
    /// <param name="requiredUid">UID exigido al par; <c>null</c> = el del propio proceso.</param>
    public ControlChannelServer(IControlMessageHandler handler, uint? requiredUid = null)
    {
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        _requiredUid = requiredUid;
        RandomNumberGenerator.Fill(_token);
        Span<byte> nameBytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(nameBytes);
        SocketName = "radioemblema-" + Convert.ToHexStringLower(nameBytes);
    }

    /// <summary>Nombre del socket abstracto (sin el byte nulo inicial).</summary>
    public string SocketName { get; }

    /// <summary>Testigo en hexadecimal para entregarlo al plugin por JNI.</summary>
    public string TokenHex => Convert.ToHexStringLower(_token);

    /// <summary>Indica si hay un cliente autenticado.</summary>
    public bool IsClientConnected => Volatile.Read(ref _client) is not null;

    /// <summary>Conexiones rechazadas (UID, testigo o versión incorrectos).</summary>
    public int RejectedConnections => Volatile.Read(ref _rejected);

    /// <summary>Empieza a escuchar (idempotente).</summary>
    /// <exception cref="SocketException">Si el sistema no permite crear el socket.</exception>
    public void Start()
    {
        if (_running)
        {
            return;
        }

        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint("\0" + SocketName));
            listener.Listen(2);
        }
        catch
        {
            listener.Dispose();
            throw;
        }

        _listener = listener;
        _running = true;
        _thread = new Thread(AcceptLoop) { IsBackground = true, Name = "RadioEmblema canal de control" };
        _thread.Start();
    }

    /// <summary>
    /// Envía una trama completa (con cabecera). Seguro desde cualquier hilo; no bloquea más que la escritura local.
    /// </summary>
    /// <param name="frame">Trama.</param>
    /// <returns><c>true</c> si se envió; <c>false</c> sin cliente o si falló (el cliente se descarta).</returns>
    public bool Send(ReadOnlySpan<byte> frame)
    {
        if (frame.IsEmpty)
        {
            return false;
        }

        lock (_sendGate)
        {
            Socket? client = _client;
            if (client is null)
            {
                return false;
            }

            try
            {
                while (!frame.IsEmpty)
                {
                    int sent = client.Send(frame);
                    frame = frame[sent..];
                }

                return true;
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                DropClient(client);
                return false;
            }
        }
    }

    /// <summary>Cierra el servidor y el cliente (idempotente).</summary>
    public void Dispose()
    {
        if (!_running)
        {
            return;
        }

        _running = false;
        _listener?.Dispose();
        Socket? client = Volatile.Read(ref _client);
        if (client is not null)
        {
            DropClient(client);
        }

        _thread?.Join(TimeSpan.FromSeconds(2));
        _thread = null;
    }

    private void AcceptLoop()
    {
        while (_running)
        {
            Socket candidate;
            try
            {
                candidate = _listener!.Accept();
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                if (!_running)
                {
                    return;
                }

                Thread.Sleep(100);
                continue;
            }

            if (!Authenticate(candidate))
            {
                Interlocked.Increment(ref _rejected);
                candidate.Dispose();
                continue;
            }

            Socket? previous;
            lock (_sendGate)
            {
                previous = _client;
                Volatile.Write(ref _client, candidate);
            }

            previous?.Dispose();
            SafeInvoke(_handler.OnClientConnected);
            ReadLoop(candidate);
        }
    }

    private bool Authenticate(Socket socket)
    {
        try
        {
            Span<byte> cred = stackalloc byte[12]; // struct ucred { pid_t pid; uid_t uid; gid_t gid; }
            int length = socket.GetRawSocketOption(SolSocket, SoPeerCred, cred);
            uint expected = _requiredUid ?? LinuxNative.GetUid();
            if (length < 12 || BinaryPrimitives.ReadUInt32LittleEndian(cred[4..]) != expected)
            {
                return false;
            }

            socket.ReceiveTimeout = 2000;
            if (!TryReadFrame(socket, out ControlMessageType type, out int payloadLength) || type != ControlMessageType.Hello
                || payloadLength != 2 + ControlProtocol.TokenBytes)
            {
                return false;
            }

            ReadOnlySpan<byte> payload = _receive.AsSpan(1, payloadLength);
            if (BinaryPrimitives.ReadUInt16LittleEndian(payload) != ControlProtocol.Version
                || !CryptographicOperations.FixedTimeEquals(payload.Slice(2, ControlProtocol.TokenBytes), _token))
            {
                return false;
            }

            Span<byte> ack = stackalloc byte[8];
            var writer = new ControlFrameWriter(ack, ControlMessageType.HelloAck);
            writer.U16(ControlProtocol.Version);
            int n = writer.Complete();
            socket.Send(ack[..n]);
            socket.ReceiveTimeout = 0;
            return true;
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private void ReadLoop(Socket socket)
    {
        try
        {
            while (_running)
            {
                if (!TryReadFrame(socket, out ControlMessageType type, out int payloadLength))
                {
                    break;
                }

                var reader = new ControlFrameReader(type, _receive.AsSpan(1, payloadLength));
                try
                {
                    _handler.OnMessage(ref reader);
                }
                catch (FormatException)
                {
                    // Trama mal formada: se ignora sin cortar el canal.
                }
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            // Conexión cerrada.
        }
        finally
        {
            DropClient(socket);
        }
    }

    private bool TryReadFrame(Socket socket, out ControlMessageType type, out int payloadLength)
    {
        type = default;
        payloadLength = 0;
        Span<byte> header = stackalloc byte[2];
        if (!ReceiveExactly(socket, header))
        {
            return false;
        }

        int length = BinaryPrimitives.ReadUInt16LittleEndian(header);
        if (length < 1 || length > ControlProtocol.MaxFrame || !ReceiveExactly(socket, _receive.AsSpan(0, length)))
        {
            return false;
        }

        type = (ControlMessageType)_receive[0];
        payloadLength = length - 1;
        return true;
    }

    private static bool ReceiveExactly(Socket socket, Span<byte> destination)
    {
        while (!destination.IsEmpty)
        {
            int n = socket.Receive(destination);
            if (n <= 0)
            {
                return false;
            }

            destination = destination[n..];
        }

        return true;
    }

    private void DropClient(Socket socket)
    {
        bool wasCurrent;
        lock (_sendGate)
        {
            wasCurrent = ReferenceEquals(_client, socket);
            if (wasCurrent)
            {
                Volatile.Write(ref _client, null);
            }
        }

        try
        {
            socket.Shutdown(SocketShutdown.Both);
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            // Ya cerrado.
        }

        socket.Dispose();
        if (wasCurrent)
        {
            SafeInvoke(_handler.OnClientDisconnected);
        }
    }

    private static void SafeInvoke(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Core.Events.EventBus.HandlerFaulted?.Invoke(ex);
        }
    }
}
