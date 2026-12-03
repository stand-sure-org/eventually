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
    /// Delivers messages whose topic matches <paramref name="filter"/> (<c>*</c> one token, <c>&gt;</c> the rest)
    /// until disposed. Completes once the backend has the subscription, so a message sent afterwards reaches it.
    /// </summary>
    /// <param name="filter">Checked with <see cref="Topics.ValidateFilter"/> first; a bad filter is <c>filter.invalid</c>.</param>
    /// <param name="name">
    /// Null for a private subscription that gets every matching message. Otherwise subscriptions with the same name and
    /// filter share the messages, each reaching one of them; checked with <see cref="Topics.ValidateSubscriptionName"/>
    /// after the filter, so a bad name is <c>subscription_name.invalid</c>.
    /// </param>
    /// <param name="onMessage">Called for each message delivered to this subscription.</param>
    /// <param name="ct">Cancels the subscribing, not the subscription.</param>
    Task<Result<IAsyncDisposable>> SubscribeAsync(
        string filter, string? name, Func<TransportMessage, CancellationToken, Task> onMessage, CancellationToken ct);
}
