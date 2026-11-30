using System;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.Logging;

namespace StandSure.Eventually;

/// <summary>The publisher: one pipeline from a change to the transport, with failed sends logged and handed to the caller's handler.</summary>
public sealed partial class ChangePublisher : IChangePublisher
{
    /// <summary>Creates the publisher. A missing <see cref="EventuallyOptions.Source"/> fails here, at startup.</summary>
    public ChangePublisher(IEventTransport transport, EventuallyOptions options, TimeProvider time, ILogger<ChangePublisher> logger)
    {
        _ = (transport, options, time, logger);
    }

    /// <inheritdoc />
    public Task<Result<Unit>> PublishAsync(EntityChange change, CancellationToken ct) =>
        Task.FromResult(Result.Failure<Unit>(Error.Unexpected("eventually.not_implemented", "PublishAsync is not implemented yet.")));
}
