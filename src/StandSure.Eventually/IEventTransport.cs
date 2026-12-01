using System;
using System.Threading;
using System.Threading.Tasks;

namespace StandSure.Eventually;

/// <summary>
/// The one port to a message backend. Delivery is at most once: success means the backend took the message at its
/// confirmation level, never that anyone received it. Adapters return Unavailable when the backend can't take it.
/// </summary>
public interface IEventTransport
{
    /// <summary>Sends one message. Never creates topics, streams or queues.</summary>
    Task<Result<Unit>> SendAsync(TransportMessage message, CancellationToken ct);

    /// <summary>
    /// Delivers every message whose topic matches <paramref name="filter"/> (<c>*</c> one token, <c>&gt;</c> the rest)
    /// until disposed. Completes once the backend has the subscription, so a message sent afterwards reaches it.
    /// </summary>
    Task<Result<IAsyncDisposable>> SubscribeAsync(string filter, Func<TransportMessage, CancellationToken, Task> onMessage, CancellationToken ct);
}
