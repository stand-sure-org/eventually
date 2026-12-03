using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using AwesomeAssertions;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using NATS.Client.Core;

using Xunit;
using Xunit.Sdk;

namespace StandSure.Eventually.Nats.Tests;

/// <summary>What the NATS transport does without a server, so these run in GitHub CI.</summary>
public sealed class NatsTransportTests
{
    // A loopback port nothing listens on: connecting fails at once and nothing leaves the machine.
    private const string NoServer = "nats://127.0.0.1:1";

    private static readonly Uri Source = new("urn:standsure:eventually:nats-tests");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task UseNats_RegistersNatsAsTheOneTransport()
    {
        var services = new ServiceCollection();
        services.AddEventually(o => o.Source = Source).UseNats(o => o with { Url = NoServer });
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });

        await provider.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(Ct);

        provider.GetRequiredService<IEventTransport>().Should().BeSameAs(provider.GetRequiredService<NatsTransport>());
    }

    [Theory]
    [InlineData("")]
    [InlineData("standsure..eventually")]
    [InlineData("standsure.>.eventually")]
    [InlineData("standsure.ev*nt")]
    [InlineData("stand sure.eventually")]
    public async Task Subscribe_BadFilter_IsInvalid_WithoutConnecting(string filter)
    {
        await using var transport = new NatsTransport(NatsOpts.Default with { Url = NoServer });

        var result = await transport.SubscribeAsync(filter, null, (_, _) => Task.CompletedTask, Ct);

        var error = Failed(result);
        error.Kind.Should().Be(ErrorKind.Validation);
        error.Code.Should().Be("filter.invalid");
    }

    [Theory]
    [InlineData("")]
    [InlineData("billing worker")]
    [InlineData("billing-\u00e9")]
    public async Task Subscribe_BadName_IsInvalid_WithoutConnecting(string name)
    {
        await using var transport = new NatsTransport(NatsOpts.Default with { Url = NoServer });

        var error = Failed(await transport.SubscribeAsync("standsure.eventually.>", name, (_, _) => Task.CompletedTask, Ct));

        error.Kind.Should().Be(ErrorKind.Validation);
        error.Code.Should().Be("subscription_name.invalid");
    }

    [Fact]
    public async Task Send_WithNoServer_IsUnavailable()
    {
        await using var transport = new NatsTransport(NatsOpts.Default with { Url = NoServer });

        var result = await transport.SendAsync(new TransportMessage("standsure.eventually.test", Encoding.UTF8.GetBytes("{}")), Ct);

        var error = Failed(result);
        error.Kind.Should().Be(ErrorKind.Unavailable);
        error.Code.Should().Be("nats.unavailable");
    }

    [Fact]
    public async Task Send_WithACancelledToken_Throws()
    {
        await using var transport = new NatsTransport(NatsOpts.Default with { Url = NoServer });

        var act = () => transport.SendAsync(new TransportMessage("standsure.eventually.test", Encoding.UTF8.GetBytes("{}")), new CancellationToken(canceled: true));

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    private static Error Failed<T>(Result<T> result) =>
        result.Match(onFailure: e => e, onSuccess: v => throw new XunitException($"Expected failure, got {v}"));
}
