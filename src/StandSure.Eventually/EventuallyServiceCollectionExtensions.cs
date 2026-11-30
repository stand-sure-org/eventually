using System;

using Microsoft.Extensions.DependencyInjection;

namespace StandSure.Eventually;

/// <summary>Registers Eventually with dependency injection.</summary>
public static class EventuallyServiceCollectionExtensions
{
    /// <summary>
    /// Registers the publisher and subscriber and validates the options at startup: Source is required, MaxDataBytes
    /// must be positive, and exactly one <see cref="IEventTransport"/> must be registered.
    /// </summary>
    public static EventuallyBuilder AddEventually(this IServiceCollection services, Action<EventuallyOptions> configure) =>
        throw new NotImplementedException();
}
