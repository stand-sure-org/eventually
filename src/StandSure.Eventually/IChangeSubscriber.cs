using System;
using System.Threading;
using System.Threading.Tasks;

namespace StandSure.Eventually;

/// <summary>Receives change events. Malformed messages and handler failures are counted and dropped, never redelivered.</summary>
public interface IChangeSubscriber
{
    /// <summary>
    /// Calls <paramref name="handler"/> for every event whose topic matches <paramref name="filter"/>, until disposed.
    /// Completes once the backend has the subscription, so an event published afterwards reaches it.
    /// </summary>
    /// <remarks>
    /// The subscription is private, under a unique name the backend generates: a plain subscription on NATS, and on
    /// RabbitMQ a server-named exclusive queue the broker deletes when it is disposed. It gets every matching event, as
    /// does every other subscription. To share events between instances, use the overload that takes a name.
    /// </remarks>
    Task<Result<IAsyncDisposable>> SubscribeAsync(string filter, Func<ChangeEvent, CancellationToken, Task> handler, CancellationToken ct);

    /// <summary>
    /// Calls <paramref name="handler"/> for events whose topic matches <paramref name="filter"/>, until disposed,
    /// sharing them with every other subscription that has the same <paramref name="name"/> and filter: each event
    /// reaches one of them. Completes once the backend has the subscription.
    /// </summary>
    /// <remarks>
    /// Give instances of one workload the same name to spread its events between them; give a workload that wants every
    /// event a name of its own, or use the overload without one. The same name with another filter is a separate group.
    /// A name is 1 to 100 ASCII letters, digits, <c>.</c>, <c>_</c> or <c>-</c>; anything else is Validation
    /// <c>subscription_name.invalid</c>, checked after the filter and before the backend is called. On NATS the name is
    /// the queue group; on RabbitMQ it names a shared, auto-deleting queue (see the adapter).
    /// </remarks>
    Task<Result<IAsyncDisposable>> SubscribeAsync(
        string filter, string name, Func<ChangeEvent, CancellationToken, Task> handler, CancellationToken ct);
}
