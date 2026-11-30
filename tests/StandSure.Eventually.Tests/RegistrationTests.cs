using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using AwesomeAssertions;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using Xunit;

using static StandSure.Eventually.Tests.Fixtures;

namespace StandSure.Eventually.Tests;

// T018
public sealed class RegistrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ServiceProvider Build(IServiceCollection services) =>
        services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

    // What a host does when it starts: run every ValidateOnStart registration.
    private static void Start(IServiceProvider provider) => provider.GetRequiredService<IStartupValidator>().Validate();

    [Fact]
    public async Task UseInMemory_ResolvesAWorkingPublisherAndSubscriber()
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new FixedTime(Now));
        services.AddEventually(o => o.Source = Source).UseInMemory();
        await using var provider = Build(services);

        Start(provider);
        var received = new List<ChangeEvent>();
        Ok(provider.GetRequiredService<IChangeSubscriber>().Subscribe(Topics.Root + ".>", (e, _) =>
        {
            received.Add(e);
            return Task.CompletedTask;
        }));
        Ok(await provider.GetRequiredService<IChangePublisher>().PublishAsync(Change(), Ct));

        received.Should().ContainSingle().Which.Time.Should().Be(Now);
        received[0].Source.Should().Be(Source);
        provider.GetRequiredService<InMemoryTransport>().Sent.Should().ContainSingle();
        provider.GetRequiredService<ChangeSubscriber>().Received.Should().Be(1);
    }

    [Fact]
    public void Services_AreSingletons()
    {
        var services = new ServiceCollection();
        services.AddEventually(o => o.Source = Source).UseInMemory();
        using var provider = Build(services);

        provider.GetRequiredService<IChangePublisher>().Should().BeSameAs(provider.GetRequiredService<IChangePublisher>());
        provider.GetRequiredService<IChangeSubscriber>().Should().BeSameAs(provider.GetRequiredService<ChangeSubscriber>());
        provider.GetRequiredService<IEventTransport>().Should().BeSameAs(provider.GetRequiredService<InMemoryTransport>());
    }

    [Fact]
    public void Startup_FailsWithNoTransport()
    {
        var services = new ServiceCollection();
        services.AddEventually(o => o.Source = Source);
        using var provider = Build(services);

        var act = () => Start(provider);

        act.Should().Throw<OptionsValidationException>().WithMessage("*exactly one transport*found 0*");
    }

    [Fact]
    public void Startup_FailsWithTwoTransports()
    {
        var services = new ServiceCollection();
        services.AddEventually(o => o.Source = Source).UseInMemory();
        services.AddSingleton<IEventTransport>(ScriptedTransport.Failing(Publishing.Down));
        using var provider = Build(services);

        var act = () => Start(provider);

        act.Should().Throw<OptionsValidationException>().WithMessage("*exactly one transport*found 2*");
    }

    [Fact]
    public void Startup_FailsWithoutSource()
    {
        var services = new ServiceCollection();
        services.AddEventually(_ => { }).UseInMemory();
        using var provider = Build(services);

        var act = () => Start(provider);

        act.Should().Throw<OptionsValidationException>().WithMessage("*Source is required*");
    }

    [Fact]
    public void Startup_FailsWithANonPositiveDataCap()
    {
        var services = new ServiceCollection();
        services.AddEventually(o =>
        {
            o.Source = Source;
            o.MaxDataBytes = 0;
        }).UseInMemory();
        using var provider = Build(services);

        var act = () => Start(provider);

        act.Should().Throw<OptionsValidationException>().WithMessage("*MaxDataBytes*");
    }

    [Fact]
    public void Startup_SucceedsWithOneTransportAndASource()
    {
        var services = new ServiceCollection();
        services.AddEventually(o => o.Source = Source).UseInMemory();
        using var provider = Build(services);

        var act = () => Start(provider);

        act.Should().NotThrow();
    }

    [Fact]
    public async Task OnUndelivered_FromOptions_RunsOnAFailedSend()
    {
        var undelivered = new List<UndeliveredEvent>();
        var services = new ServiceCollection();
        services.AddEventually(o =>
        {
            o.Source = Source;
            o.OnUndelivered = (u, _) =>
            {
                undelivered.Add(u);
                return Task.CompletedTask;
            };
        });
        services.AddSingleton<IEventTransport>(ScriptedTransport.Failing(Publishing.Down));
        await using var provider = Build(services);
        Start(provider);

        var result = await provider.GetRequiredService<IChangePublisher>().PublishAsync(Change(), Ct);

        Failed(result).Code.Should().Be(Publishing.Down.Code);
        undelivered.Should().ContainSingle().Which.Topic.Should().Be(Publishing.InvoiceTopic);
    }

    [Fact]
    public void AddEventually_RejectsNullArguments()
    {
        var services = new ServiceCollection();

        ((Action)(() => services.AddEventually(null!))).Should().Throw<ArgumentNullException>();
        ((Action)(() => ((IServiceCollection)null!).AddEventually(_ => { }))).Should().Throw<ArgumentNullException>();
    }
}
