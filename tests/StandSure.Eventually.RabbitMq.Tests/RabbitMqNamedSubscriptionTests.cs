using System;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using AwesomeAssertions;

using RabbitMQ.Client;

using Xunit;
using Xunit.Sdk;

namespace StandSure.Eventually.RabbitMq.Tests;

/// <summary>
/// Named subscriptions against a real RabbitMQ broker (T026), so GitHub CI leaves them out. They need the broker
/// <see cref="RabbitMqContractTests"/> describes.
/// </summary>
[Trait("Category", "Integration")]
public sealed class RabbitMqNamedSubscriptionTests
{
    private static Uri Url =>
        new(Environment.GetEnvironmentVariable("EVENTUALLY_RABBITMQ_URL") is { Length: > 0 } url ? url : "amqp://guest:guest@localhost:5672/");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NameThatLooksReserved_Subscribes_BecauseTheQueueHasThePrefix()
    {
        await using var transport = new RabbitMqTransport(new ConnectionFactory { Uri = Url });
        var topic = $"{Topics.Root}.T{Guid.NewGuid():N}.update.42._";
        var received = new ConcurrentQueue<TransportMessage>();

        await using var subscription = Ok(await transport.SubscribeAsync(topic, "amq.test", (message, _) =>
        {
            received.Enqueue(message);
            return Task.CompletedTask;
        }, Ct));
        Ok(await transport.SendAsync(new TransportMessage(topic, Encoding.UTF8.GetBytes("{}")), Ct));

        await WaitUntilAsync(() => !received.IsEmpty);
        received.Should().ContainSingle().Which.Topic.Should().Be(topic);
    }

    [Fact]
    public async Task QueueDeletedBetweenDeclareAndConsume_IsUnavailable()
    {
        await using var real = await new ConnectionFactory { Uri = Url }.CreateConnectionAsync(Ct);
        await using var transport = new RabbitMqTransport(DeletingBeforeConsume(real));

        var result = await transport.SubscribeAsync($"{Topics.Root}.T{Guid.NewGuid():N}.>", "deleted-first", (_, _) => Task.CompletedTask, Ct);

        var error = result.Match(onFailure: e => e, onSuccess: v => throw new XunitException($"Expected failure, got {v}"));
        error.Kind.Should().Be(ErrorKind.Unavailable);
        error.Code.Should().Be("rabbitmq.unavailable");
    }

    // The real connection, whose channels delete the queue just before consuming from it, as another subscriber
    // leaving at that moment would.
    private static IConnection DeletingBeforeConsume(IConnection real) =>
        Proxy.Create<IConnection>((method, args) => method.Name == nameof(IConnection.CreateChannelAsync)
            ? WrapAsync((Task<IChannel>)method.Invoke(real, args)!)
            : method.Invoke(real, args));

    private static async Task<IChannel> WrapAsync(Task<IChannel> opening)
    {
        var channel = await opening;
        return Proxy.Create<IChannel>((method, args) => method.Name == nameof(IChannel.BasicConsumeAsync)
            ? DeleteThenConsumeAsync(channel, method, args)
            : method.Invoke(channel, args));
    }

    private static async Task<string> DeleteThenConsumeAsync(IChannel channel, MethodInfo consume, object?[] args)
    {
        await channel.QueueDeleteAsync((string)args[0]!, false, false, false, CancellationToken.None);
        return await (Task<string>)consume.Invoke(channel, args)!;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        while (!condition())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(10), deadline.Token);
        }
    }

    private static T Ok<T>(Result<T> result) =>
        result.Match<T>(onFailure: e => throw new XunitException($"Expected success, got {e.Kind} {e.Code}: {e.Message}"), onSuccess: v => v);
}
