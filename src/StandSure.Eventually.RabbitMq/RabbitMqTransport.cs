using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace StandSure.Eventually.RabbitMq;

/// <summary>
/// The transport over a RabbitMQ topic exchange (AMQP 0-9-1). Each message is published to the exchange
/// <see cref="Exchange"/> with its topic as the routing key, as CloudEvents structured JSON with the content type
/// <c>application/cloudevents+json</c>, transient and without the mandatory flag, so a topic nobody is bound to is
/// dropped. Success means the client wrote the message to its connection; there are no publisher confirms. An unnamed
/// subscription is its own server-named, exclusive, auto-deleting queue; a named one consumes from the shared,
/// non-exclusive, auto-deleting queue <see cref="SharedQueueName"/> gives its name and filter, so the broker hands each
/// message to one of its consumers and deletes the queue when the last one leaves. A shared queue is also declared with
/// <c>x-expires</c> of one minute, so one that never got a consumer (a subscribe that failed after declaring it) is
/// deleted instead of collecting messages. Each queue is bound with the filter
/// (<c>&gt;</c> becomes <c>#</c>) and consumed with automatic acks: at most once, like NATS core. A broker that can't
/// be reached, or a shared queue deleted just before it is consumed, comes back as Unavailable
/// <c>rabbitmq.unavailable</c>; a topic or filter over <see cref="MaxKeyBytes"/> UTF-8 bytes is Validation
/// <c>rabbitmq.key.too_long</c>.
/// </summary>
public sealed class RabbitMqTransport : IEventTransport, IAsyncDisposable
{
    /// <summary>The topic exchange every event goes through. The transport declares it (durable) when it connects.</summary>
    public const string Exchange = Topics.Root;

    /// <summary>The longest routing or binding key AMQP 0-9-1 carries, in UTF-8 bytes.</summary>
    public const int MaxKeyBytes = 255;

    private const string ExpiresArgument = "x-expires";

    private const int SharedQueueExpiresMilliseconds = 60_000;

    private readonly IConnectionFactory? factory;
    private readonly SemaphoreSlim gate = new(1, 1);
    private IConnection? connection;
    private IChannel? publishChannel;
    private int disposed;

    /// <summary>Connects with this factory on first use, and closes the connection when disposed.</summary>
    public RabbitMqTransport(IConnectionFactory factory)
    {
        this.factory = factory ?? throw new ArgumentNullException(nameof(factory));
    }

    /// <summary>Uses a connection the app owns; disposing the transport closes only the channels it opened.</summary>
    public RabbitMqTransport(IConnection connection)
    {
        this.connection = connection ?? throw new ArgumentNullException(nameof(connection));
    }

    /// <inheritdoc />
    public async Task<Result<Unit>> SendAsync(TransportMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        ct.ThrowIfCancellationRequested();

        var tooLong = CheckKey(message.Topic, "topic");
        if (tooLong is not null)
        {
            return Result.Failure<Unit>(tooLong);
        }

        await this.gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var channel = await this.PublishChannelAsync(ct).ConfigureAwait(false);
            var properties = new BasicProperties { ContentType = TransportMessage.ContentType, DeliveryMode = DeliveryModes.Transient };
            await channel.BasicPublishAsync(Exchange, message.Topic, false, properties, message.Body, ct).ConfigureAwait(false);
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
        finally
        {
            this.gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Result<IAsyncDisposable>> SubscribeAsync(
        string filter, string? name, Func<TransportMessage, CancellationToken, Task> onMessage, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(onMessage);
        ct.ThrowIfCancellationRequested();

        var bindingKey = Topics.ValidateFilter(filter)
            .Map(valid => valid.EndsWith(".>", StringComparison.Ordinal) || valid == ">" ? valid[..^1] + "#" : valid)
            .Bind(key => CheckKey(key, "filter") is { } tooLong ? Result.Failure<string>(tooLong) : Result.Success(key))
            .Bind(key => name is null ? Result.Success(key) : Topics.ValidateSubscriptionName(name).Map(_ => key));

        // An empty queue name asks the broker for a fresh, server-named queue.
        return await bindingKey
            .Match<Task<Result<IAsyncDisposable>>>(
                onFailure: error => Task.FromResult(Result.Failure<IAsyncDisposable>(error)),
                onSuccess: key => this.SubscribeValidAsync(key, name is null ? string.Empty : QueueName(filter, name), onMessage, ct))
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The queue that subscriptions named <paramref name="name"/> on <paramref name="filter"/> share:
    /// <c>standsure.eventually.{name}.{hash}</c>, where the hash is the first 16 lowercase hex digits of the SHA-256 of
    /// the filter's UTF-8 bytes, so the same name on another filter is another queue. For finding it on the broker; a
    /// bad filter or name is the same Validation error <see cref="SubscribeAsync"/> returns.
    /// </summary>
    public static Result<string> SharedQueueName(string filter, string name) =>
        Topics.ValidateFilter(filter)
            .Bind(valid => Topics.ValidateSubscriptionName(name).Map(checkedName => QueueName(valid, checkedName)));

    /// <summary>Closes the publishing channel, and the connection if the transport opened it.</summary>
    public async ValueTask DisposeAsync()
    {
        // Safe to call twice: a container that registers this as itself and as IEventTransport disposes it twice.
        if (Interlocked.Exchange(ref this.disposed, 1) != 0)
        {
            return;
        }

        if (this.publishChannel is { } channel)
        {
            await CloseQuietlyAsync(channel).ConfigureAwait(false);
        }

        if (this.factory is not null && this.connection is { } owned)
        {
            try
            {
                await owned.CloseAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Already closed or unreachable: nothing left to release on the broker.
            }

            await owned.DisposeAsync().ConfigureAwait(false);
        }

        this.gate.Dispose();
    }

    private static string QueueName(string filter, string name) =>
        $"{Exchange}.{name}.{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(filter)))[..16]}";

    private static Error Unavailable(Exception ex) =>
        Error.Unavailable("rabbitmq.unavailable", $"RabbitMQ didn't take the request: {ex.Message}");

    private static Error? CheckKey(string key, string what) =>
        Encoding.UTF8.GetByteCount(key) > MaxKeyBytes
            ? Error.Validation("rabbitmq.key.too_long", $"The {what} is longer than RabbitMQ's {MaxKeyBytes}-byte limit.")
            : null;

    private static async Task<IChannel> OpenChannelAsync(IConnection connection, CancellationToken ct)
    {
        var channel = await connection.CreateChannelAsync(cancellationToken: ct).ConfigureAwait(false);
        try
        {
            // Idempotent: the same declaration from every publisher and subscriber.
            await channel.ExchangeDeclareAsync(Exchange, ExchangeType.Topic, true, false, null, false, false, ct).ConfigureAwait(false);
            return channel;
        }
        catch
        {
            await CloseQuietlyAsync(channel).ConfigureAwait(false);
            throw;
        }
    }

    private static async Task CloseQuietlyAsync(IChannel channel)
    {
        try
        {
            await channel.CloseAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The channel or its connection is already closed.
        }

        await channel.DisposeAsync().ConfigureAwait(false);
    }

    private async Task<IConnection> ConnectionAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref this.disposed) != 0, this);

        if (this.connection is { } existing)
        {
            return existing;
        }

        // Only the factory constructor leaves the connection unset, so the factory is there.
        this.connection = await this.factory!.CreateConnectionAsync(ct).ConfigureAwait(false);
        return this.connection;
    }

    // Callers hold the gate.
    private async Task<IChannel> PublishChannelAsync(CancellationToken ct)
    {
        if (this.publishChannel is { IsOpen: true } open)
        {
            return open;
        }

        if (this.publishChannel is { } closed)
        {
            await CloseQuietlyAsync(closed).ConfigureAwait(false);
            this.publishChannel = null;
        }

        var connection = await this.ConnectionAsync(ct).ConfigureAwait(false);
        this.publishChannel = await OpenChannelAsync(connection, ct).ConfigureAwait(false);
        return this.publishChannel;
    }

    private async Task<Result<IAsyncDisposable>> SubscribeValidAsync(
        string bindingKey, string queueName, Func<TransportMessage, CancellationToken, Task> onMessage, CancellationToken ct)
    {
        IChannel? channel = null;
        try
        {
            IConnection connection;
            await this.gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                connection = await this.ConnectionAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                this.gate.Release();
            }

            channel = await OpenChannelAsync(connection, ct).ConfigureAwait(false);
            // A private queue is exclusive to this connection; a shared one isn't, so other connections can consume it.
            // Both are transient and auto-deleting. The same declaration from every member makes it idempotent.
            // Auto-delete only applies once a queue has had a consumer, so a shared one also expires when unused.
            var exclusive = queueName.Length == 0;
            var arguments = exclusive ? null : new Dictionary<string, object?> { [ExpiresArgument] = SharedQueueExpiresMilliseconds };
            var queue = await channel.QueueDeclareAsync(queueName, false, exclusive, true, arguments, false, false, ct).ConfigureAwait(false);
            await channel.QueueBindAsync(queue.QueueName, Exchange, bindingKey, null, false, ct).ConfigureAwait(false);

            var subscription = new Subscription(channel, onMessage);
            await subscription.StartAsync(queue.QueueName, ct).ConfigureAwait(false);
            return Result.Success<IAsyncDisposable>(subscription);
        }
        catch (Exception ex)
        {
            if (channel is not null)
            {
                await CloseQuietlyAsync(channel).ConfigureAwait(false);
            }

            if (ex is OperationCanceledException && ct.IsCancellationRequested)
            {
                throw;
            }

            return Result.Failure<IAsyncDisposable>(Unavailable(ex));
        }
    }

    // One channel and consumer per subscription. Closing the channel cancels the consumer; the broker deletes a queue
    // when its last consumer is gone.
    private sealed class Subscription : IAsyncDisposable
    {
        private readonly IChannel channel;
        private readonly Func<TransportMessage, CancellationToken, Task> onMessage;
        private readonly CancellationTokenSource stop = new();
        private int disposed;

        internal Subscription(IChannel channel, Func<TransportMessage, CancellationToken, Task> onMessage)
        {
            this.channel = channel;
            this.onMessage = onMessage;
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref this.disposed, 1) != 0)
            {
                return;
            }

            await this.stop.CancelAsync().ConfigureAwait(false);
            await CloseQuietlyAsync(this.channel).ConfigureAwait(false);
            this.stop.Dispose();
        }

        internal async Task StartAsync(string queue, CancellationToken ct)
        {
            var consumer = new AsyncEventingBasicConsumer(this.channel);
            consumer.ReceivedAsync += this.ReceivedAsync;
            await this.channel.BasicConsumeAsync(queue, true, consumer, ct).ConfigureAwait(false);
        }

        private async Task ReceivedAsync(object sender, BasicDeliverEventArgs delivery)
        {
            if (Volatile.Read(ref this.disposed) != 0)
            {
                return;
            }

            // The body is only valid during this call, so it is copied before the handler sees it.
            var message = new TransportMessage(delivery.RoutingKey, delivery.Body.ToArray());
            try
            {
                await this.onMessage(message, this.stop.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // At most once: a subscriber's failure is its own and never stops the subscription.
            }
        }
    }
}
