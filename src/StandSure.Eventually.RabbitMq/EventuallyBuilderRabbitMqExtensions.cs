using System;

using Microsoft.Extensions.DependencyInjection;

using RabbitMQ.Client;

using StandSure.Eventually.RabbitMq;

namespace StandSure.Eventually;

/// <summary>Chooses RabbitMQ as the transport.</summary>
public static class EventuallyBuilderRabbitMqExtensions
{
    /// <summary>
    /// Registers <see cref="RabbitMqTransport"/> as the transport. <paramref name="configure"/> sets up a new
    /// <see cref="ConnectionFactory"/>, for example <c>f =&gt; f.Uri = new Uri("amqp://guest:guest@localhost:5672/")</c>.
    /// The transport connects on first use and closes its connection when the service provider is disposed asynchronously.
    /// </summary>
    public static EventuallyBuilder UseRabbitMq(this EventuallyBuilder builder, Action<ConnectionFactory> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        var factory = new ConnectionFactory();
        configure(factory);
        builder.Services.AddSingleton(_ => new RabbitMqTransport(factory));
        builder.Services.AddSingleton<IEventTransport>(sp => sp.GetRequiredService<RabbitMqTransport>());
        return builder;
    }
}
