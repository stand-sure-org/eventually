using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace StandSure.Eventually;

/// <summary>Registers Eventually with dependency injection.</summary>
public static class EventuallyServiceCollectionExtensions
{
    /// <summary>
    /// Registers the publisher and subscriber and validates the options at startup: Source is required, MaxDataBytes
    /// must be positive, and exactly one <see cref="IEventTransport"/> must be registered.
    /// </summary>
    public static EventuallyBuilder AddEventually(this IServiceCollection services, Action<EventuallyOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddOptions<EventuallyOptions>().Configure(configure).ValidateOnStart();
        services.AddSingleton<IValidateOptions<EventuallyOptions>>(new OptionsValidator(services));
        services.TryAddSingleton(TimeProvider.System);

        services.AddSingleton(sp => new ChangePublisher(
            sp.GetRequiredService<IEventTransport>(),
            sp.GetRequiredService<IOptions<EventuallyOptions>>().Value,
            sp.GetRequiredService<TimeProvider>(),
            LoggerFor<ChangePublisher>(sp)));
        services.AddSingleton<IChangePublisher>(sp => sp.GetRequiredService<ChangePublisher>());

        services.AddSingleton(sp => new ChangeSubscriber(sp.GetRequiredService<IEventTransport>(), LoggerFor<ChangeSubscriber>(sp)));
        services.AddSingleton<IChangeSubscriber>(sp => sp.GetRequiredService<ChangeSubscriber>());

        return new EventuallyBuilder(services);
    }

    // Logging is optional: an app that registers none still gets a working publisher and subscriber.
    private static ILogger<T> LoggerFor<T>(IServiceProvider sp) => sp.GetService<ILogger<T>>() ?? NullLogger<T>.Instance;

    // Holds the collection so it counts transports as registered when the host starts, after every Use* call.
    private sealed class OptionsValidator(IServiceCollection services) : IValidateOptions<EventuallyOptions>
    {
        public ValidateOptionsResult Validate(string? name, EventuallyOptions options)
        {
            List<string> failures = [];
            if (options.Source is null)
            {
                failures.Add("EventuallyOptions.Source is required.");
            }

            if (options.MaxDataBytes <= 0)
            {
                failures.Add($"EventuallyOptions.MaxDataBytes must be positive; it is {options.MaxDataBytes}.");
            }

            var transports = services.Count(d => d.ServiceType == typeof(IEventTransport));
            if (transports != 1)
            {
                failures.Add($"Eventually needs exactly one transport registered (for example UseInMemory()); found {transports}.");
            }

            return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
        }
    }
}
