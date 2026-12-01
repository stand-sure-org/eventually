using System;
using System.Threading.Tasks;

using NATS.Client.Core;

using StandSure.Eventually.Contract;

using Xunit;

namespace StandSure.Eventually.Nats.Tests;

/// <summary>
/// The transport contract against a real NATS server, so it runs locally and GitHub CI leaves it out
/// (<c>--filter-not-trait Category=Integration</c>). Start a server first, for example <c>nats-server</c> or
/// <c>docker run -p 4222:4222 nats</c>, and set <c>EVENTUALLY_NATS_URL</c> if it isn't on nats://localhost:4222.
/// </summary>
[Trait("Category", "Integration")]
public sealed class NatsContractTests : TransportContract
{
    private static string Url =>
        Environment.GetEnvironmentVariable("EVENTUALLY_NATS_URL") is { Length: > 0 } url ? url : "nats://localhost:4222";

    protected override ValueTask<IEventTransport> CreateTransportAsync() =>
        ValueTask.FromResult<IEventTransport>(new NatsTransport(NatsOpts.Default with { Url = Url }));
}
