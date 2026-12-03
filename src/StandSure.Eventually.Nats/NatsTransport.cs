using System;
using System.Threading;
using System.Threading.Tasks;

using NATS.Client.Core;

namespace StandSure.Eventually.Nats;

/// <summary>
/// The transport over NATS core. Each message is published on its topic as CloudEvents structured JSON with the header
/// <c>Content-Type: application/cloudevents+json</c>. Success means the client accepted the message into its connection;
/// NATS core gives no server receipt. A named subscription joins the queue group of that name on its filter, so NATS
/// gives each message to one member; an unnamed one is a plain subscription. A backend that can't be reached comes back
/// as Unavailable <c>nats.unavailable</c>.
/// </summary>
public sealed class NatsTransport : IEventTransport, IAsyncDisposable
{
    private const string ContentTypeHeader = "Content-Type";

    private readonly INatsConnection connection;
    private readonly bool ownsConnection;
    private int disposed;

    /// <summary>Connects with these options on first use, and closes the connection when disposed.</summary>
    public NatsTransport(NatsOpts opts)
        : this(new NatsConnection(opts ?? throw new ArgumentNullException(nameof(opts))), ownsConnection: true)
    {
    }

    /// <summary>Uses a connection the app owns; disposing the transport leaves it open.</summary>
    public NatsTransport(INatsConnection connection)
        : this(connection ?? throw new ArgumentNullException(nameof(connection)), ownsConnection: false)
    {
    }

    private NatsTransport(INatsConnection connection, bool ownsConnection)
    {
        this.connection = connection;
        this.ownsConnection = ownsConnection;
    }

    /// <inheritdoc />
    public async Task<Result<Unit>> SendAsync(TransportMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        ct.ThrowIfCancellationRequested();

        try
        {
            var headers = new NatsHeaders { [ContentTypeHeader] = TransportMessage.ContentType };
            await this.connection.PublishAsync(
                    message.Topic,
                    message.Body,
                    headers,
                    serializer: NatsRawSerializer<ReadOnlyMemory<byte>>.Default,
                    cancellationToken: ct)
                .ConfigureAwait(false);
            return Result.Success();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result.Failure<Unit>(Unavailable(ex));
        }
    }

    /// <inheritdoc />
    public async Task<Result<IAsyncDisposable>> SubscribeAsync(
        string filter, string? name, Func<TransportMessage, CancellationToken, Task> onMessage, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(onMessage);
        ct.ThrowIfCancellationRequested();

        return await Topics.ValidateFilter(filter)
            .Bind(valid => name is null ? Result.Success(valid) : Topics.ValidateSubscriptionName(name).Map(_ => valid))
            .Match<Task<Result<IAsyncDisposable>>>(
                onFailure: error => Task.FromResult(Result.Failure<IAsyncDisposable>(error)),
                onSuccess: valid => this.SubscribeValidAsync(valid, name, onMessage, ct))
            .ConfigureAwait(false);
    }

    /// <summary>Closes the connection if the transport opened it.</summary>
    public async ValueTask DisposeAsync()
    {
        // Safe to call twice: a container that registers this as itself and as IEventTransport disposes it twice.
        if (this.ownsConnection && Interlocked.Exchange(ref this.disposed, 1) == 0)
        {
            await this.connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static Error Unavailable(Exception ex) =>
        Error.Unavailable("nats.unavailable", $"NATS didn't take the request: {ex.Message}");

    private async Task<Result<IAsyncDisposable>> SubscribeValidAsync(
        string filter, string? queueGroup, Func<TransportMessage, CancellationToken, Task> onMessage, CancellationToken ct)
    {
        INatsSub<byte[]> sub;
        try
        {
            sub = await this.connection.SubscribeCoreAsync(
                    filter, queueGroup, NatsRawSerializer<byte[]>.Default, cancellationToken: ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result.Failure<IAsyncDisposable>(Unavailable(ex));
        }

        try
        {
            // The server handles a connection's commands in order, so its answer to a ping means it has the subscription.
            await this.connection.PingAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await sub.UnsubscribeAsync().ConfigureAwait(false);
            if (ex is OperationCanceledException && ct.IsCancellationRequested)
            {
                throw;
            }

            return Result.Failure<IAsyncDisposable>(Unavailable(ex));
        }

        return Result.Success<IAsyncDisposable>(new Subscription(sub, onMessage));
    }

    // Reads the subscription's messages one at a time until disposed. A handler that throws loses that message only.
    private sealed class Subscription : IAsyncDisposable
    {
        private readonly INatsSub<byte[]> sub;
        private readonly CancellationTokenSource stop = new();
        private readonly Task reading;
        private int disposed;

        internal Subscription(INatsSub<byte[]> sub, Func<TransportMessage, CancellationToken, Task> onMessage)
        {
            this.sub = sub;
            this.reading = Task.Run(() => ReadAsync(sub, onMessage, this.stop.Token));
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref this.disposed, 1) != 0)
            {
                return;
            }

            try
            {
                await this.sub.UnsubscribeAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is ObjectDisposedException or NatsException)
            {
                // The connection is already closed, so the server has dropped the subscription too.
            }

            await this.stop.CancelAsync().ConfigureAwait(false);
            await this.reading.ConfigureAwait(false);
            this.stop.Dispose();
        }

        private static async Task ReadAsync(
            INatsSub<byte[]> sub, Func<TransportMessage, CancellationToken, Task> onMessage, CancellationToken ct)
        {
            try
            {
                await foreach (var msg in sub.Msgs.ReadAllAsync(ct).ConfigureAwait(false))
                {
                    try
                    {
                        await onMessage(new TransportMessage(msg.Subject, msg.Data ?? []), ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception)
                    {
                        // At most once: a subscriber's failure is its own and never stops the subscription.
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Disposed.
            }
        }
    }
}
