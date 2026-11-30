using System;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.Logging;

namespace StandSure.Eventually;

/// <summary>The subscriber: parses each message and calls the handler, counting and dropping what fails.</summary>
public sealed partial class ChangeSubscriber : IChangeSubscriber
{
    /// <summary>Creates the subscriber.</summary>
    public ChangeSubscriber(IEventTransport transport, ILogger<ChangeSubscriber> logger)
    {
        _ = (transport, logger);
    }

    /// <summary>Events handed to a handler that completed.</summary>
    public long Received => 0;

    /// <summary>Messages that weren't a valid event, dropped.</summary>
    public long Dropped => 0;

    /// <summary>Events whose handler threw, counted and not redelivered.</summary>
    public long Failed => 0;

    /// <inheritdoc />
    public Result<IAsyncDisposable> Subscribe(string filter, Func<ChangeEvent, CancellationToken, Task> handler) =>
        Result.Failure<IAsyncDisposable>(Error.Unexpected("eventually.not_implemented", "Subscribe is not implemented yet."));
}
