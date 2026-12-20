using System;
using System.Collections.Generic;
using System.Threading;

namespace RadioEmblema.Core.Events;

/// <summary>Marca de los tipos de evento del bus. Los eventos deben ser <c>readonly struct</c>.</summary>
public interface IRadioEvent
{
}

/// <summary>Manejador que recibe el evento por referencia de solo lectura (sin copiar el struct).</summary>
/// <typeparam name="T">Tipo de evento.</typeparam>
/// <param name="evt">Evento publicado.</param>
public delegate void RadioEventHandler<T>(in T evt)
    where T : struct, IRadioEvent;

/// <summary>
/// Bus de eventos desacoplado y sin asignaciones en publicación.
/// </summary>
/// <remarks>
/// <para><b>Diseño:</b> cada tipo de evento tiene su propio canal estático genérico
/// (<c>Channel&lt;T&gt;</c>), por lo que no hay diccionarios, conversiones de tipo ni <i>boxing</i>.</para>
/// <para><b>Publicar</b> (<see cref="Publish{T}"/>): síncrono en el hilo llamante; recorre una instantánea
/// inmutable del array de suscriptores (copy-on-write). Coste O(suscriptores), cero asignaciones.</para>
/// <para><b>Encolar</b> (<see cref="Post{T}"/>): para hilos de audio/red/USB. Copia el evento en una cola
/// circular preasignada por tipo; <see cref="DispatchPending"/> (llamado desde <c>_Process</c> del hilo
/// principal de Godot) los entrega. Si la cola se llena, se descarta el evento más antiguo y se cuenta.</para>
/// <para><b>Suscribir/cancelar</b>: asigna (copia del array) y debe hacerse fuera de rutas críticas.</para>
/// <para>Una excepción en un manejador no interrumpe al resto: se notifica a <see cref="HandlerFaulted"/>.</para>
/// </remarks>
public static class EventBus
{
    private static readonly object RegistryLock = new();
    private static IPendingQueue[] _pendingQueues = Array.Empty<IPendingQueue>();

    /// <summary>
    /// Se invoca cuando un manejador lanza una excepción (en el hilo que publicaba).
    /// Por defecto no hace nada; la capa de aplicación lo conecta al registro de errores.
    /// </summary>
    public static Action<Exception>? HandlerFaulted { get; set; }

    /// <summary>Suscribe un manejador a un tipo de evento.</summary>
    /// <typeparam name="T">Tipo de evento.</typeparam>
    /// <param name="handler">Manejador (no nulo).</param>
    /// <returns>Testigo cuya liberación cancela la suscripción.</returns>
    public static EventSubscription Subscribe<T>(RadioEventHandler<T> handler)
        where T : struct, IRadioEvent
    {
        ArgumentNullException.ThrowIfNull(handler);
        Channel<T>.Add(handler);
        return new EventSubscription(handler, static h => Channel<T>.Remove((RadioEventHandler<T>)h));
    }

    /// <summary>Publica un evento de forma síncrona en el hilo actual. Zero-GC.</summary>
    /// <typeparam name="T">Tipo de evento.</typeparam>
    /// <param name="evt">Evento.</param>
    public static void Publish<T>(in T evt)
        where T : struct, IRadioEvent
    {
        ImmediateChannel<T>.Invoke(in evt);
        DeliverToSubscribers(in evt);
    }

    /// <summary>
    /// Suscribe un observador que se invoca de forma síncrona en el hilo que llama a <see cref="Post{T}"/>, sin esperar
    /// a <see cref="DispatchPending"/>.
    /// </summary>
    /// <remarks>
    /// Existe para los componentes que deben reaccionar con Godot en pausa (pantalla apagada en Android), cuando el
    /// bucle principal no llama a <see cref="DispatchPending"/>: p. ej. el puente que actualiza la notificación
    /// multimedia. El observador puede ejecutarse en hilos de audio o de captura, así que debe ser breve, seguro para
    /// varios hilos, no bloquear y no asignar memoria (lo habitual es copiar el valor y despertar a un hilo propio).
    /// También recibe los eventos de <see cref="Publish{T}"/>.
    /// </remarks>
    /// <typeparam name="T">Tipo de evento.</typeparam>
    /// <param name="observer">Observador (no nulo).</param>
    /// <returns>Testigo cuya liberación cancela la suscripción.</returns>
    public static EventSubscription SubscribeOnPostingThread<T>(RadioEventHandler<T> observer)
        where T : struct, IRadioEvent
    {
        ArgumentNullException.ThrowIfNull(observer);
        ImmediateChannel<T>.Add(observer);
        return new EventSubscription(observer, static h => ImmediateChannel<T>.Remove((RadioEventHandler<T>)h));
    }

    /// <summary>
    /// Encola un evento desde cualquier hilo para entregarlo en el próximo <see cref="DispatchPending"/>, y lo entrega
    /// antes, en el hilo actual, a los observadores de <see cref="SubscribeOnPostingThread{T}"/>.
    /// Zero-GC tras la primera llamada de cada tipo (que crea su cola).
    /// </summary>
    /// <typeparam name="T">Tipo de evento.</typeparam>
    /// <param name="evt">Evento.</param>
    public static void Post<T>(in T evt)
        where T : struct, IRadioEvent
    {
        ImmediateChannel<T>.Invoke(in evt);
        PendingQueue<T>.Instance.Enqueue(in evt);
    }

    /// <summary>
    /// Entrega todos los eventos encolados. Debe llamarse desde el hilo principal (p. ej. en <c>_Process</c>).
    /// </summary>
    /// <param name="maxPerType">Máximo de eventos por tipo en esta llamada (evita bloquear un fotograma).</param>
    /// <returns>Eventos entregados en total.</returns>
    public static int DispatchPending(int maxPerType = 256)
    {
        IPendingQueue[] queues = Volatile.Read(ref _pendingQueues);
        int total = 0;
        for (int i = 0; i < queues.Length; i++)
        {
            total += queues[i].Drain(maxPerType);
        }

        return total;
    }

    /// <summary>Número de suscriptores de un tipo de evento (diagnóstico y pruebas).</summary>
    /// <typeparam name="T">Tipo de evento.</typeparam>
    /// <returns>Cantidad de manejadores.</returns>
    public static int SubscriberCount<T>()
        where T : struct, IRadioEvent => Volatile.Read(ref Channel<T>.Handlers).Length;

    /// <summary>Eventos descartados por cola llena para un tipo (diagnóstico).</summary>
    /// <typeparam name="T">Tipo de evento.</typeparam>
    /// <returns>Total descartado desde el arranque.</returns>
    public static long DroppedCount<T>()
        where T : struct, IRadioEvent => PendingQueue<T>.Instance.Dropped;

    /// <summary>Elimina todos los suscriptores de un tipo (para pruebas o reinicio del módulo).</summary>
    /// <typeparam name="T">Tipo de evento.</typeparam>
    public static void Clear<T>()
        where T : struct, IRadioEvent => Channel<T>.Clear();

    private static void DeliverToSubscribers<T>(in T evt)
        where T : struct, IRadioEvent
    {
        RadioEventHandler<T>[] handlers = Volatile.Read(ref Channel<T>.Handlers);
        for (int i = 0; i < handlers.Length; i++)
        {
            try
            {
                handlers[i](in evt);
            }
            catch (Exception ex)
            {
                HandlerFaulted?.Invoke(ex);
            }
        }
    }

    private static void RegisterQueue(IPendingQueue queue)
    {
        lock (RegistryLock)
        {
            IPendingQueue[] current = _pendingQueues;
            var next = new IPendingQueue[current.Length + 1];
            current.CopyTo(next, 0);
            next[^1] = queue;
            Volatile.Write(ref _pendingQueues, next);
        }
    }

    private interface IPendingQueue
    {
        int Drain(int max);
    }

    /// <summary>Canal de suscriptores por tipo (copy-on-write).</summary>
    private static class Channel<T>
        where T : struct, IRadioEvent
    {
        internal static RadioEventHandler<T>[] Handlers = Array.Empty<RadioEventHandler<T>>();
        private static readonly object Gate = new();

        internal static void Add(RadioEventHandler<T> handler)
        {
            lock (Gate)
            {
                RadioEventHandler<T>[] current = Handlers;
                var next = new RadioEventHandler<T>[current.Length + 1];
                current.CopyTo(next, 0);
                next[^1] = handler;
                Volatile.Write(ref Handlers, next);
            }
        }

        internal static void Remove(RadioEventHandler<T> handler)
        {
            lock (Gate)
            {
                RadioEventHandler<T>[] current = Handlers;
                int index = Array.IndexOf(current, handler);
                if (index < 0)
                {
                    return;
                }

                var next = new RadioEventHandler<T>[current.Length - 1];
                Array.Copy(current, 0, next, 0, index);
                Array.Copy(current, index + 1, next, index, current.Length - index - 1);
                Volatile.Write(ref Handlers, next);
            }
        }

        internal static void Clear()
        {
            lock (Gate)
            {
                Volatile.Write(ref Handlers, Array.Empty<RadioEventHandler<T>>());
            }
        }
    }

    /// <summary>Cola circular preasignada multi-productor / consumidor único para un tipo de evento.</summary>
    private static class ImmediateChannel<T>
        where T : struct, IRadioEvent
    {
        private static RadioEventHandler<T>[] _observers = Array.Empty<RadioEventHandler<T>>();
        private static readonly object Gate = new();

        internal static void Invoke(in T evt)
        {
            RadioEventHandler<T>[] observers = Volatile.Read(ref _observers);
            for (int i = 0; i < observers.Length; i++)
            {
                try
                {
                    observers[i](in evt);
                }
                catch (Exception ex)
                {
                    HandlerFaulted?.Invoke(ex);
                }
            }
        }

        internal static void Add(RadioEventHandler<T> observer)
        {
            lock (Gate)
            {
                RadioEventHandler<T>[] current = _observers;
                var next = new RadioEventHandler<T>[current.Length + 1];
                current.CopyTo(next, 0);
                next[^1] = observer;
                Volatile.Write(ref _observers, next);
            }
        }

        internal static void Remove(RadioEventHandler<T> observer)
        {
            lock (Gate)
            {
                RadioEventHandler<T>[] current = _observers;
                int index = Array.IndexOf(current, observer);
                if (index < 0)
                {
                    return;
                }

                var next = new RadioEventHandler<T>[current.Length - 1];
                Array.Copy(current, 0, next, 0, index);
                Array.Copy(current, index + 1, next, index, current.Length - index - 1);
                Volatile.Write(ref _observers, next);
            }
        }
    }

    private sealed class PendingQueue<T> : IPendingQueue
        where T : struct, IRadioEvent
    {
        private const int Capacity = 64; // Potencia de dos.
        private const int Mask = Capacity - 1;

        // Inicialización perezosa thread-safe garantizada por el CLR para campos estáticos.
        internal static readonly PendingQueue<T> Instance = Create();

        private readonly T[] _items = new T[Capacity];
        private readonly object _gate = new();
        private int _head;
        private int _count;
        private long _dropped;

        public long Dropped => Interlocked.Read(ref _dropped);

        public void Enqueue(in T evt)
        {
            lock (_gate)
            {
                if (_count == Capacity)
                {
                    _head = (_head + 1) & Mask;
                    _count--;
                    _dropped++;
                }

                _items[(_head + _count) & Mask] = evt;
                _count++;
            }
        }

        public int Drain(int max)
        {
            int delivered = 0;
            while (delivered < max)
            {
                T evt;
                lock (_gate)
                {
                    if (_count == 0)
                    {
                        break;
                    }

                    evt = _items[_head];
                    _items[_head] = default; // Libera referencias contenidas (p. ej. Station).
                    _head = (_head + 1) & Mask;
                    _count--;
                }

                DeliverToSubscribers(in evt);
                delivered++;
            }

            return delivered;
        }

        private static PendingQueue<T> Create()
        {
            var queue = new PendingQueue<T>();
            RegisterQueue(queue);
            return queue;
        }
    }
}

/// <summary>
/// Testigo de suscripción. Liberarlo (<c>Dispose</c>) cancela la suscripción; es idempotente a efectos
/// prácticos (cancelar dos veces no tiene efecto). Es un struct: no genera basura al devolverse.
/// </summary>
public readonly struct EventSubscription : IDisposable
{
    private readonly Delegate? _handler;
    private readonly Action<Delegate>? _unsubscribe;

    internal EventSubscription(Delegate handler, Action<Delegate> unsubscribe)
    {
        _handler = handler;
        _unsubscribe = unsubscribe;
    }

    /// <summary>Indica si el testigo está asociado a una suscripción.</summary>
    public bool IsActive => _handler is not null;

    /// <summary>Cancela la suscripción.</summary>
    public void Dispose()
    {
        if (_handler is not null)
        {
            _unsubscribe?.Invoke(_handler);
        }
    }
}

/// <summary>
/// Agrupa varias suscripciones para liberarlas juntas (p. ej. en <c>_ExitTree</c> de un nodo de Godot).
/// </summary>
public sealed class SubscriptionBag : IDisposable
{
    private readonly List<EventSubscription> _subscriptions = new(8);
    private bool _disposed;

    /// <summary>Añade una suscripción a la bolsa.</summary>
    /// <param name="subscription">Suscripción.</param>
    /// <exception cref="ObjectDisposedException">Si la bolsa ya se liberó.</exception>
    public void Add(EventSubscription subscription)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _subscriptions.Add(subscription);
    }

    /// <summary>Cancela todas las suscripciones.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (EventSubscription s in _subscriptions)
        {
            s.Dispose();
        }

        _subscriptions.Clear();
    }
}
