using System;
using System.Threading.Tasks;

using RabbitMQ.Client;

using StandSure.Eventually.Contract;

using Xunit;

namespace StandSure.Eventually.RabbitMq.Tests;

/// <summary>
/// The transport contract against a real RabbitMQ broker, so it runs locally and GitHub CI leaves it out
/// (<c>--filter-not-trait Category=Integration</c>). Start a broker first, for example <c>brew services start rabbitmq</c>
/// or <c>docker run -p 5672:5672 rabbitmq</c>, and set <c>EVENTUALLY_RABBITMQ_URL</c> if it isn't on
/// amqp://guest:guest@localhost:5672/.
/// </summary>
[Trait("Category", "Integration")]
public sealed class RabbitMqContractTests : TransportContract
{
    private static Uri Url =>
        new(Environment.GetEnvironmentVariable("EVENTUALLY_RABBITMQ_URL") is { Length: > 0 } url ? url : "amqp://guest:guest@localhost:5672/");

    protected override ValueTask<IEventTransport> CreateTransportAsync() =>
        ValueTask.FromResult<IEventTransport>(new RabbitMqTransport(new ConnectionFactory { Uri = Url }));
}
