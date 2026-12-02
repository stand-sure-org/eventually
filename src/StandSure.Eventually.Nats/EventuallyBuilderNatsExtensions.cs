using System;

using Microsoft.Extensions.DependencyInjection;

using NATS.Client.Core;

using StandSure.Eventually.Nats;

namespace StandSure.Eventually;

/// <summary>Chooses NATS as the transport.</summary>
public static class EventuallyBuilderNatsExtensions
{
    /// <summary>
    /// Registers <see cref="NatsTransport"/> as the transport. <paramref name="configure"/> gets
    /// <see cref="NatsOpts.Default"/> and returns the options to use, for example <c>o =&gt; o with { Url = "nats://host:4222" }</c>.
    /// The transport connects on first use and closes its connection when the service provider is disposed asynchronously.
    /// </summary>
    public static EventuallyBuilder UseNats(this EventuallyBuilder builder, Func<NatsOpts, NatsOpts> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        var opts = configure(NatsOpts.Default);
        builder.Services.AddSingleton(_ => new NatsTransport(opts));
        builder.Services.AddSingleton<IEventTransport>(sp => sp.GetRequiredService<NatsTransport>());
        return builder;
    }
}
