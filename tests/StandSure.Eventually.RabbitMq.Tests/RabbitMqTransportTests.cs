using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using AwesomeAssertions;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

using Xunit;
using Xunit.Sdk;

namespace StandSure.Eventually.RabbitMq.Tests;

/// <summary>What the RabbitMQ transport does without a broker, or with a fake one, so these run in GitHub CI.</summary>
public sealed class RabbitMqTransportTests
{
    // A loopback port nothing listens on: connecting fails at once and nothing leaves the machine.
    private static readonly Uri NoBroker = new("amqp://guest:guest@127.0.0.1:1/");

    private static readonly Uri Source = new("urn:standsure:eventually:rabbitmq-tests");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task UseRabbitMq_RegistersRabbitMqAsTheOneTransport()
    {
        var services = new ServiceCollection();
        services.AddEventually(o => o.Source = Source).UseRabbitMq(f => f.Uri = NoBroker);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });

        await provider.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(Ct);

        provider.GetRequiredService<IEventTransport>().Should().BeSameAs(provider.GetRequiredService<RabbitMqTransport>());
    }

    [Theory]
    [InlineData("")]
    [InlineData("standsure..eventually")]
    [InlineData("standsure.>.eventually")]
    [InlineData("standsure.ev*nt")]
    [InlineData("stand sure.eventually")]
    public async Task Subscribe_BadFilter_IsInvalid_WithoutConnecting(string filter)
    {
        await using var transport = NoBrokerTransport();

        var result = await transport.SubscribeAsync(filter, null, (_, _) => Task.CompletedTask, Ct);

        var error = Failed(result);
        error.Kind.Should().Be(ErrorKind.Validation);
        error.Code.Should().Be("filter.invalid");
    }

    [Fact]
    public async Task Subscribe_FilterOverTheKeyLimit_IsInvalid_WithoutConnecting()
    {
        await using var transport = NoBrokerTransport();
        var filter = $"{Topics.Root}.{new string('a', RabbitMqTransport.MaxKeyBytes)}.*.*.*";

        var error = Failed(await transport.SubscribeAsync(filter, null, (_, _) => Task.CompletedTask, Ct));

        error.Kind.Should().Be(ErrorKind.Validation);
        error.Code.Should().Be("rabbitmq.key.too_long");
    }

    [Fact]
    public async Task Send_TopicOverTheKeyLimit_IsInvalid_WithoutConnecting()
    {
        await using var transport = NoBrokerTransport();
        var topic = $"{Topics.Root}.Invoice.update.{new string('9', RabbitMqTransport.MaxKeyBytes)}._";

        var error = Failed(await transport.SendAsync(new TransportMessage(topic, Encoding.UTF8.GetBytes("{}")), Ct));

        error.Kind.Should().Be(ErrorKind.Validation);
        error.Code.Should().Be("rabbitmq.key.too_long");
    }

    [Fact]
    public async Task Send_WithNoBroker_IsUnavailable()
    {
        await using var transport = NoBrokerTransport();

        var result = await transport.SendAsync(new TransportMessage("standsure.eventually.test", Encoding.UTF8.GetBytes("{}")), Ct);

        var error = Failed(result);
        error.Kind.Should().Be(ErrorKind.Unavailable);
        error.Code.Should().Be("rabbitmq.unavailable");
    }

    [Fact]
    public async Task Subscribe_WithNoBroker_IsUnavailable()
    {
        await using var transport = NoBrokerTransport();

        var result = await transport.SubscribeAsync("standsure.eventually.*.*.*.*", null, (_, _) => Task.CompletedTask, Ct);

        var error = Failed(result);
        error.Kind.Should().Be(ErrorKind.Unavailable);
        error.Code.Should().Be("rabbitmq.unavailable");
    }

    [Fact]
    public async Task Send_WithACancelledToken_Throws()
    {
        await using var transport = NoBrokerTransport();

        var act = () => transport.SendAsync(new TransportMessage("standsure.eventually.test", Encoding.UTF8.GetBytes("{}")), new CancellationToken(canceled: true));

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void SharedQueueName_IsTheNameAndAHashOfTheFilter()
    {
        Ok(RabbitMqTransport.SharedQueueName("standsure.eventually.*.update.*.*", "billing-worker"))
            .Should().Be("standsure.eventually.billing-worker.2a794cc32c3bfc6b");
        Ok(RabbitMqTransport.SharedQueueName("standsure.eventually.>", "billing-worker"))
            .Should().Be("standsure.eventually.billing-worker.9661eefe27771e47");
    }

    [Fact]
    public void SharedQueueName_ChecksTheFilterThenTheName()
    {
        Failed(RabbitMqTransport.SharedQueueName("standsure..eventually", "bad name")).Code.Should().Be("filter.invalid");
        Failed(RabbitMqTransport.SharedQueueName("standsure.eventually.>", "bad name")).Code.Should().Be("subscription_name.invalid");
    }

    [Theory]
    [InlineData("")]
    [InlineData("billing worker")]
    [InlineData("billing-\u00e9")]
    public async Task Subscribe_BadName_IsInvalid_WithoutConnecting(string name)
    {
        await using var transport = NoBrokerTransport();

        var error = Failed(await transport.SubscribeAsync("standsure.eventually.>", name, (_, _) => Task.CompletedTask, Ct));

        error.Kind.Should().Be(ErrorKind.Validation);
        error.Code.Should().Be("subscription_name.invalid");
    }

    [Fact]
    public async Task Subscribe_Named_SharesOneNonExclusiveAutoDeletingExpiringQueue()
    {
        var broker = new FakeBroker();
        await using var transport = new RabbitMqTransport(broker.Connection());
        const string queue = "standsure.eventually.billing-worker.9661eefe27771e47";

        await using var first = Ok(await transport.SubscribeAsync("standsure.eventually.>", "billing-worker", (_, _) => Task.CompletedTask, Ct));
        await using var second = Ok(await transport.SubscribeAsync("standsure.eventually.>", "billing-worker", (_, _) => Task.CompletedTask, Ct));

        // Auto-delete needs a consumer first; x-expires removes a shared queue whose subscribe failed before consuming.
        var shared = new FakeBroker.Declaration(queue, Durable: false, Exclusive: false, AutoDelete: true, Expires: 60_000, ArgumentCount: 1);
        broker.Declared.Should().Equal(shared, shared);
        broker.Bound.Should().AllBeEquivalentTo(new FakeBroker.Binding(queue, RabbitMqTransport.Exchange, "standsure.eventually.#"));
    }

    [Fact]
    public async Task Subscribe_Unnamed_GetsItsOwnServerNamedExclusiveQueue()
    {
        var broker = new FakeBroker();
        await using var transport = new RabbitMqTransport(broker.Connection());

        await using var subscription = Ok(await transport.SubscribeAsync("standsure.eventually.*.update.*.*", null, (_, _) => Task.CompletedTask, Ct));

        broker.Declared.Should().Equal(
            new FakeBroker.Declaration(string.Empty, Durable: false, Exclusive: true, AutoDelete: true, Expires: null, ArgumentCount: 0));
        broker.Bound.Should().Equal(new FakeBroker.Binding("amq.gen-fake", RabbitMqTransport.Exchange, "standsure.eventually.*.update.*.*"));
    }

    [Fact]
    public async Task Subscribe_QueueGoneBeforeConsume_IsUnavailable()
    {
        // A shared queue can be deleted between declare and consume, when its last other consumer leaves.
        var notFound = new ShutdownEventArgs(ShutdownInitiator.Peer, 404, "NOT_FOUND - no queue", new InvalidOperationException("no queue"));
        var broker = new FakeBroker { ConsumeFails = new OperationInterruptedException(notFound) };
        await using var transport = new RabbitMqTransport(broker.Connection());

        var error = Failed(await transport.SubscribeAsync("standsure.eventually.>", "billing-worker", (_, _) => Task.CompletedTask, Ct));

        error.Kind.Should().Be(ErrorKind.Unavailable);
        error.Code.Should().Be("rabbitmq.unavailable");
    }

    private static RabbitMqTransport NoBrokerTransport() => new(new ConnectionFactory { Uri = NoBroker });

    private static T Ok<T>(Result<T> result) =>
        result.Match<T>(onFailure: e => throw new XunitException($"Expected success, got {e.Kind} {e.Code}: {e.Message}"), onSuccess: v => v);

    private static Error Failed<T>(Result<T> result) =>
        result.Match(onFailure: e => e, onSuccess: v => throw new XunitException($"Expected failure, got {v}"));
}
