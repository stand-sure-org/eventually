using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using AwesomeAssertions;

using Xunit;

using static StandSure.Eventually.Tests.Fixtures;
using static StandSure.Eventually.Tests.Publishing;

namespace StandSure.Eventually.Tests;

// T025: subscription names are checked before the transport sees them (open question 8).
public sealed class NamedSubscriptionTests
{
    private static readonly string AnyFilter = Topics.Root + ".>";

    // Null is an InlineData on each theory, since TheoryData's rows are non-nullable.
    public static TheoryData<string> BadNames => new()
    {
        string.Empty,
        new string('a', 101),
        "é",
        "billing-é",
        "billing worker",
        "billing/worker",
        "billing*",
        "billing>",
        "billing#",
        "billing\n",
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [MemberData(nameof(BadNames))]
    [InlineData(null)]
    public async Task Subscribe_BadName_IsInvalid_BeforeTheTransportIsCalled(string? name)
    {
        var transport = new ScriptedTransport((_, _) => Task.FromResult(Result.Success()));
        var subscriber = new ChangeSubscriber(transport, new RecordingLogger<ChangeSubscriber>());

        var error = Failed(await subscriber.SubscribeAsync(AnyFilter, name!, (_, _) => Task.CompletedTask, Ct));

        error.Kind.Should().Be(ErrorKind.Validation);
        error.Code.Should().Be("subscription_name.invalid");
        transport.Subscribes.Should().Be(0);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("billing-worker")]
    [InlineData("Billing.Worker_2")]
    [InlineData("amq.test")]
    public void ValidateSubscriptionName_AcceptsLettersDigitsDotsDashesAndUnderscores(string name) =>
        Ok(Topics.ValidateSubscriptionName(name)).Should().Be(name);

    [Fact]
    public void ValidateSubscriptionName_AcceptsOneHundredCharacters()
    {
        var name = new string('a', 100);

        Ok(Topics.ValidateSubscriptionName(name)).Should().Be(name);
    }

    [Theory]
    [MemberData(nameof(BadNames))]
    [InlineData(null)]
    public void ValidateSubscriptionName_RejectsEverythingElse(string? name)
    {
        var error = Failed(Topics.ValidateSubscriptionName(name!));

        error.Kind.Should().Be(ErrorKind.Validation);
        error.Code.Should().Be("subscription_name.invalid");
    }

    [Fact]
    public async Task Subscribe_BadFilterAndBadName_ReportsTheFilter()
    {
        var transport = new ScriptedTransport((_, _) => Task.FromResult(Result.Success()));
        var subscriber = new ChangeSubscriber(transport, new RecordingLogger<ChangeSubscriber>());

        var error = Failed(await subscriber.SubscribeAsync("standsure..eventually", "bad name", (_, _) => Task.CompletedTask, Ct));

        error.Code.Should().Be("filter.invalid");
        transport.Subscribes.Should().Be(0);
    }

    [Fact]
    public async Task Subscribe_WithACancelledToken_Throws_LikeTheUnnamedOverload()
    {
        var transport = new ScriptedTransport((_, _) => Task.FromResult(Result.Success()));
        var subscriber = new ChangeSubscriber(transport, new RecordingLogger<ChangeSubscriber>());

        var act = () => subscriber.SubscribeAsync(AnyFilter, "bad name", (_, _) => Task.CompletedTask, new CancellationToken(canceled: true));

        await act.Should().ThrowAsync<OperationCanceledException>();
        transport.Subscribes.Should().Be(0);
    }

    [Fact]
    public async Task Subscribe_GoodName_ReachesTheTransport()
    {
        var transport = new ScriptedTransport((_, _) => Task.FromResult(Result.Success()));
        var subscriber = new ChangeSubscriber(transport, new RecordingLogger<ChangeSubscriber>());

        _ = await subscriber.SubscribeAsync(AnyFilter, "billing-worker", (_, _) => Task.CompletedTask, Ct);

        transport.Subscribes.Should().Be(1);
    }

    [Fact]
    public async Task InMemory_SameNameAndFilter_TakeTurns()
    {
        var transport = new InMemoryTransport();
        var subscriber = new ChangeSubscriber(transport, new RecordingLogger<ChangeSubscriber>());
        var first = new List<string>();
        var second = new List<string>();
        Ok(await subscriber.SubscribeAsync(AnyFilter, "workers", (e, _) => Add(first, e.EntityId), Ct));
        Ok(await subscriber.SubscribeAsync(AnyFilter, "workers", (e, _) => Add(second, e.EntityId), Ct));
        var publisher = Publisher(transport);

        foreach (var id in new[] { "1", "2", "3", "4" })
        {
            Ok(await publisher.PublishAsync(Change(entityId: id), Ct));
        }

        first.Should().Equal("1", "3");
        second.Should().Equal("2", "4");
    }

    [Fact]
    public async Task InMemory_DisposingAGroupMember_LeavesTheRestTheWholeStream()
    {
        var transport = new InMemoryTransport();
        var subscriber = new ChangeSubscriber(transport, new RecordingLogger<ChangeSubscriber>());
        var kept = new List<string>();
        var gone = Ok(await subscriber.SubscribeAsync(AnyFilter, "workers", (_, _) => Task.CompletedTask, Ct));
        Ok(await subscriber.SubscribeAsync(AnyFilter, "workers", (e, _) => Add(kept, e.EntityId), Ct));
        var publisher = Publisher(transport);

        await gone.DisposeAsync();
        Ok(await publisher.PublishAsync(Change(entityId: "1"), Ct));
        Ok(await publisher.PublishAsync(Change(entityId: "2"), Ct));

        kept.Should().Equal("1", "2");
    }

    private static Task Add(List<string> into, string value)
    {
        into.Add(value);
        return Task.CompletedTask;
    }
}
