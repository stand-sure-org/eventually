using System;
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
/// dropped. Success means the client wrote the message to its connection; there are no publisher confirms. Each
/// subscription is its own exclusive, auto-deleting queue bound with the filter (<c>&gt;</c> becomes <c>#</c>), consumed
/// with automatic acks: at most once, like NATS core. A broker that can't be reached comes back as Unavailable
/// <c>rabbitmq.unavailable</c>; a topic or filter over <see cref="MaxKeyBytes"/> UTF-8 bytes is Validation
/// <c>rabbitmq.key.too_long</c>.
/// </summary>
public sealed class RabbitMqTransport : IEventTransport, IAsyncDisposable
{
    /// <summary>The topic exchange every event goes through. The transport declares it (durable) when it connects.</summary>
    public const string Exchange = Topics.Root;

    /// <summary>The longest routing or binding key AMQP 0-9-1 carries, in UTF-8 bytes.</summary>
    public const int MaxKeyBytes = 255;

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
        string filter, Func<TransportMessage, CancellationToken, Task> onMessage, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(onMessage);
        ct.ThrowIfCancellationRequested();

        var bindingKey = Topics.ValidateFilter(filter)
            .Map(valid => valid.EndsWith(".>", StringComparison.Ordinal) || valid == ">" ? valid[..^1] + "#" : valid)
            .Bind(key => CheckKey(key, "filter") is { } tooLong ? Result.Failure<string>(tooLong) : Result.Success(key));

        return await bindingKey
            .Match<Task<Result<IAsyncDisposable>>>(
                onFailure: error => Task.FromResult(Result.Failure<IAsyncDisposable>(error)),
                onSuccess: key => this.SubscribeValidAsync(key, onMessage, ct))
            .ConfigureAwait(false);
    }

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
        string bindingKey, Func<TransportMessage, CancellationToken, Task> onMessage, CancellationToken ct)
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
            var queue = await channel.QueueDeclareAsync(string.Empty, false, true, true, null, false, false, ct).ConfigureAwait(false);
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

    // One channel and queue per subscription. Closing the channel cancels the consumer, so the broker deletes the queue.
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
