using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace StandSure.Eventually;

/// <summary>
/// A transport in process memory, for tests. Delivery is synchronous: SendAsync returns after every matching subscriber
/// has run. A subscriber that throws is dropped for that message, as on a real backend.
/// </summary>
public sealed class InMemoryTransport : IEventTransport
{
    /// <summary>Every message sent, in order.</summary>
    public IReadOnlyList<TransportMessage> Sent => [];

    /// <inheritdoc />
    public Task<Result<Unit>> SendAsync(TransportMessage message, CancellationToken ct) =>
        Task.FromResult(Result.Failure<Unit>(Error.Unexpected("eventually.not_implemented", "SendAsync is not implemented yet.")));

    /// <inheritdoc />
    public Result<IAsyncDisposable> Subscribe(string filter, Func<TransportMessage, CancellationToken, Task> onMessage) =>
        Result.Failure<IAsyncDisposable>(Error.Unexpected("eventually.not_implemented", "Subscribe is not implemented yet."));
}
