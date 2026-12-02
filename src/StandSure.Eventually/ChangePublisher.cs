using System;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.Logging;

namespace StandSure.Eventually;

/// <summary>The publisher: one pipeline from a change to the transport, with failed sends logged and handed to the caller's handler.</summary>
public sealed partial class ChangePublisher : IChangePublisher
{
    private readonly IEventTransport transport;
    private readonly EventuallyOptions options;
    private readonly Uri source;
    private readonly TimeProvider time;
    private readonly ILogger<ChangePublisher> logger;

    /// <summary>Creates the publisher. A missing <see cref="EventuallyOptions.Source"/> fails here, at startup.</summary>
    public ChangePublisher(IEventTransport transport, EventuallyOptions options, TimeProvider time, ILogger<ChangePublisher> logger)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);

        this.transport = transport;
        this.options = options;
        this.source = options.Source ?? throw new InvalidOperationException("EventuallyOptions.Source is required.");
        this.time = time;
        this.logger = logger;
    }

    /// <inheritdoc />
    public async Task<Result<Unit>> PublishAsync(EntityChange change, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        using var activity = EventuallyDiagnostics.StartPublish(change);

        var now = this.time.GetUtcNow();
        var context = new EventContext(this.source, now, Guid.CreateVersion7(now)) { MaxDataBytes = this.options.MaxDataBytes };

        var published = await ChangeEvents.Create(change, context)
            .Bind(e => TransportMessage.For(e).Map(message => (Event: e, Message: message)))
            .Tap(ready => EventuallyDiagnostics.TagEvent(activity, ready.Event, ready.Message.Topic))
            .Match<Task<Result<Unit>>>(
                onFailure: error => Task.FromResult(Result.Failure<Unit>(error)),
                onSuccess: ready => this.SendAsync(ready.Event, ready.Message, ct))
            .ConfigureAwait(false);

        EventuallyDiagnostics.RecordPublish(activity, change, published);
        return published;
    }

    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Error,
        Message = "Event {CloudEventId} ({CloudEventType}, {Subject}) was not delivered to {Topic}: {ErrorKind} {ErrorCode}")]
    private static partial void LogUndelivered(
        ILogger logger, string cloudEventId, string cloudEventType, string subject, string topic, ErrorKind errorKind, string errorCode);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "The undelivered-event handler failed for event {CloudEventId} on {Topic}")]
    private static partial void LogHandlerFailed(ILogger logger, Exception exception, string cloudEventId, string topic);

    private async Task<Result<Unit>> SendAsync(ChangeEvent e, TransportMessage message, CancellationToken ct)
    {
        Result<Unit> sent;
        try
        {
            sent = await this.transport.SendAsync(message, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            sent = Result.Failure<Unit>(Error.FromException(ex));
        }

        return await sent.Match<Task<Result<Unit>>>(
                onFailure: error => this.UndeliveredAsync(e, message.Topic, error, ct),
                onSuccess: _ => Task.FromResult(sent))
            .ConfigureAwait(false);
    }

    private async Task<Result<Unit>> UndeliveredAsync(ChangeEvent e, string topic, Error error, CancellationToken ct)
    {
        LogUndelivered(this.logger, e.Id, ChangeEvent.Type, e.Subject, topic, error.Kind, error.Code);

        if (this.options.OnUndelivered is { } handler)
        {
            try
            {
                await handler(new UndeliveredEvent(e, topic, error), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                LogHandlerFailed(this.logger, ex, e.Id, topic);
            }
        }

        return Result.Failure<Unit>(error);
    }
}
