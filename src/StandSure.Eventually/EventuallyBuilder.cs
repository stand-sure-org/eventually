using System;

using Microsoft.Extensions.DependencyInjection;

namespace StandSure.Eventually;

/// <summary>Chooses the transport after <see cref="EventuallyServiceCollectionExtensions.AddEventually"/>. Exactly one is allowed.</summary>
public sealed class EventuallyBuilder
{
    internal EventuallyBuilder(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        this.Services = services;
    }

    /// <summary>The service collection, for transport adapters that register themselves.</summary>
    public IServiceCollection Services { get; }

    /// <summary>Registers <see cref="InMemoryTransport"/> as the transport, for tests and samples.</summary>
    public EventuallyBuilder UseInMemory()
    {
        this.Services.AddSingleton<InMemoryTransport>();
        this.Services.AddSingleton<IEventTransport>(sp => sp.GetRequiredService<InMemoryTransport>());
        return this;
    }
}
