using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using AwesomeAssertions;

using Microsoft.Extensions.Logging;

using Xunit;

using static StandSure.Eventually.Tests.Fixtures;
using static StandSure.Eventually.Tests.Publishing;

namespace StandSure.Eventually.Tests;

// T015, T016
public sealed class SubscriberTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Filter(string entityType) => Ok(Topics.Filter(entityType: entityType));

    [Fact]
    public async Task Subscribe_ReceivesOnlyMatchingEvents()
    {
        var transport = new InMemoryTransport();
        var subscriber = new ChangeSubscriber(transport, new RecordingLogger<ChangeSubscriber>());
        var received = new List<ChangeEvent>();
        Ok(await subscriber.SubscribeAsync(Filter("StandSure.Billing.Invoice"), (e, _) =>
        {
            received.Add(e);
            return Task.CompletedTask;
        }, Ct));
        var publisher = Publisher(transport);

        Ok(await publisher.PublishAsync(Change(), Ct));
        Ok(await publisher.PublishAsync(Change(entityType: "StandSure.Billing.Order"), Ct));
        Ok(await publisher.PublishAsync(Change(verb: ChangeVerb.Delete, tenant: Tenant.None), Ct));

        received.Should().HaveCount(2).And.OnlyContain(e => e.EntityType == "StandSure.Billing.Invoice");
        received[1].Action.Should().Be(ChangeVerb.Delete);
        subscriber.Received.Should().Be(2);
    }

    [Fact]
    public async Task Subscribe_AfterDispose_ReceivesNothing()
    {
        var transport = new InMemoryTransport();
        var calls = 0;
        var subscription = Ok(await new ChangeSubscriber(transport, new RecordingLogger<ChangeSubscriber>()).SubscribeAsync(Filter("StandSure.Billing.Invoice"), (_, _) =>
        {
            calls++;
            return Task.CompletedTask;
        }, Ct));

        await subscription.DisposeAsync();
        Ok(await Publisher(transport).PublishAsync(Change(), Ct));

        calls.Should().Be(0);
    }

    [Fact]
    public async Task Subscribe_TwoSubscriptions_EachGetTheEvent()
    {
        var transport = new InMemoryTransport();
        var subscriber = new ChangeSubscriber(transport, new RecordingLogger<ChangeSubscriber>());
        var calls = 0;
        Ok(await subscriber.SubscribeAsync(Filter("StandSure.Billing.Invoice"), (_, _) => Task.FromResult(++calls), Ct));
        Ok(await subscriber.SubscribeAsync(Ok(Topics.Filter(tenant: Tenant.Of("t1"))), (_, _) => Task.FromResult(++calls), Ct));

        Ok(await Publisher(transport).PublishAsync(Change(), Ct));

        calls.Should().Be(2);
    }

    [Fact]
    public async Task Subscribe_RestWildcard_ReceivesEverything()
    {
        var transport = new InMemoryTransport();
        var calls = 0;
        Ok(await new ChangeSubscriber(transport, new RecordingLogger<ChangeSubscriber>()).SubscribeAsync(Topics.Root + ".>", (_, _) => Task.FromResult(++calls), Ct));
        var publisher = Publisher(transport);

        Ok(await publisher.PublishAsync(Change(), Ct));
        Ok(await publisher.PublishAsync(Change(entityType: "a.b*c", entityId: "x>y", tenant: Tenant.None), Ct));

        calls.Should().Be(2);
    }

    [Fact]
    public async Task Subscribe_HandlerThrows_IsCountedLoggedAndNotRedelivered()
    {
        var transport = new InMemoryTransport();
        var logger = new RecordingLogger<ChangeSubscriber>();
        var subscriber = new ChangeSubscriber(transport, logger);
        var calls = 0;
        Ok(await subscriber.SubscribeAsync(Filter("StandSure.Billing.Invoice"), (_, _) =>
        {
            calls++;
            throw new InvalidOperationException("handler broke");
        }, Ct));

        Ok(await Publisher(transport).PublishAsync(Change(), Ct));

        calls.Should().Be(1);
        subscriber.Failed.Should().Be(1);
        subscriber.Received.Should().Be(0);
        var entry = logger.Entries.Should().ContainSingle().Subject;
        entry.Level.Should().Be(LogLevel.Error);
        entry.Exception.Should().BeOfType<InvalidOperationException>();
    }

    [Fact]
    public async Task Subscribe_MalformedMessage_IsDroppedAndCounted()
    {
        var transport = new InMemoryTransport();
        var logger = new RecordingLogger<ChangeSubscriber>();
        var subscriber = new ChangeSubscriber(transport, logger);
        var calls = 0;
        Ok(await subscriber.SubscribeAsync(Filter("StandSure.Billing.Invoice"), (_, _) => Task.FromResult(++calls), Ct));

        Ok(await transport.SendAsync(new TransportMessage(InvoiceTopic, Utf8("not json")), Ct));

        calls.Should().Be(0);
        subscriber.Dropped.Should().Be(1);
        logger.Entries.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Warning);
    }

    [Theory]
    [InlineData("")]
    [InlineData("standsure..eventually")]
    [InlineData("standsure.>.eventually")]
    [InlineData("stand sure.eventually")]
    public async Task InMemorySubscribe_BadFilter_IsInvalid(string filter)
    {
        var error = Failed(await new InMemoryTransport().SubscribeAsync(filter, null, (_, _) => Task.CompletedTask, Ct));

        error.Kind.Should().Be(ErrorKind.Validation);
        error.Code.Should().Be("filter.invalid");
    }

    [Fact]
    public async Task InMemorySend_ARawSubscriberThatThrows_DoesNotFailTheSend()
    {
        var transport = new InMemoryTransport();
        Ok(await transport.SubscribeAsync(Topics.Root + ".>", null, (_, _) => throw new InvalidOperationException("raw handler broke"), Ct));

        Ok(await Publisher(transport).PublishAsync(Change(), Ct));

        transport.Sent.Should().ContainSingle();
    }
}
