using System;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.Logging;

namespace StandSure.Eventually;

/// <summary>The subscriber: parses each message and calls the handler, counting and dropping what fails.</summary>
public sealed partial class ChangeSubscriber : IChangeSubscriber
{
    private readonly IEventTransport transport;
    private readonly ILogger<ChangeSubscriber> logger;
    private long received;
    private long dropped;
    private long failed;

    /// <summary>Creates the subscriber.</summary>
    public ChangeSubscriber(IEventTransport transport, ILogger<ChangeSubscriber> logger)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(logger);

        this.transport = transport;
        this.logger = logger;
    }

    /// <summary>Events handed to a handler that completed.</summary>
    public long Received => Interlocked.Read(ref this.received);

    /// <summary>Messages that weren't a valid event, dropped.</summary>
    public long Dropped => Interlocked.Read(ref this.dropped);

    /// <summary>Events whose handler threw, counted and not redelivered.</summary>
    public long Failed => Interlocked.Read(ref this.failed);

    /// <inheritdoc />
    public Task<Result<IAsyncDisposable>> SubscribeAsync(string filter, Func<ChangeEvent, CancellationToken, Task> handler, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return this.transport.SubscribeAsync(filter, null, (message, token) => this.DeliverAsync(message, handler, token), ct);
    }

    /// <inheritdoc />
    public Task<Result<IAsyncDisposable>> SubscribeAsync(
        string filter, string name, Func<ChangeEvent, CancellationToken, Task> handler, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ct.ThrowIfCancellationRequested();

        // Checked here too, so a bad name never reaches a transport.
        return Topics.ValidateFilter(filter)
            .Bind(_ => Topics.ValidateSubscriptionName(name))
            .Match<Task<Result<IAsyncDisposable>>>(
                onFailure: error => Task.FromResult(Result.Failure<IAsyncDisposable>(error)),
                onSuccess: valid => this.transport.SubscribeAsync(filter, valid, (message, token) => this.DeliverAsync(message, handler, token), ct));
    }

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Dropped a message on {Topic} that is not a valid event: {ErrorCode}")]
    private static partial void LogDropped(ILogger logger, string topic, string errorCode);

    [LoggerMessage(EventId = 4, Level = LogLevel.Error, Message = "The handler failed for event {CloudEventId} on {Topic}")]
    private static partial void LogHandlerFailed(ILogger logger, Exception exception, string cloudEventId, string topic);

    private async Task DeliverAsync(TransportMessage message, Func<ChangeEvent, CancellationToken, Task> handler, CancellationToken ct)
    {
        using var activity = EventuallyDiagnostics.StartProcess(message.Topic);

        var e = ChangeEvents.FromJson(message.Body).Match<ChangeEvent?>(
            onFailure: error =>
            {
                Interlocked.Increment(ref this.dropped);
                LogDropped(this.logger, message.Topic, error.Code);
                EventuallyDiagnostics.RecordInvalid(activity, error);
                return null;
            },
            onSuccess: parsed => parsed);

        if (e is null)
        {
            return;
        }

        EventuallyDiagnostics.TagEvent(activity, e, message.Topic);

        try
        {
            await handler(e, ct).ConfigureAwait(false);
            Interlocked.Increment(ref this.received);
            EventuallyDiagnostics.RecordReceived(e);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref this.failed);
            LogHandlerFailed(this.logger, ex, e.Id, message.Topic);
            EventuallyDiagnostics.RecordHandlerFailed(activity, e, ex);
        }
    }
}
