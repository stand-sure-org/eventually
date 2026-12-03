using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using AwesomeAssertions;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using RabbitMQ.Client;

using Xunit;
using Xunit.Sdk;

namespace StandSure.Eventually.RabbitMq.Tests;

/// <summary>What the RabbitMQ transport does without a broker, so these run in GitHub CI.</summary>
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

        var result = await transport.SubscribeAsync(filter, (_, _) => Task.CompletedTask, Ct);

        var error = Failed(result);
        error.Kind.Should().Be(ErrorKind.Validation);
        error.Code.Should().Be("filter.invalid");
    }

    [Fact]
    public async Task Subscribe_FilterOverTheKeyLimit_IsInvalid_WithoutConnecting()
    {
        await using var transport = NoBrokerTransport();
        var filter = $"{Topics.Root}.{new string('a', RabbitMqTransport.MaxKeyBytes)}.*.*.*";

        var error = Failed(await transport.SubscribeAsync(filter, (_, _) => Task.CompletedTask, Ct));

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

        var result = await transport.SubscribeAsync("standsure.eventually.*.*.*.*", (_, _) => Task.CompletedTask, Ct);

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

    private static RabbitMqTransport NoBrokerTransport() => new(new ConnectionFactory { Uri = NoBroker });

    private static Error Failed<T>(Result<T> result) =>
        result.Match(onFailure: e => e, onSuccess: v => throw new XunitException($"Expected failure, got {v}"));
}
