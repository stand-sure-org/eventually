using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using AwesomeAssertions;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;
using Xunit.Sdk;

namespace StandSure.Eventually.Contract;

/// <summary>
/// The behaviour every <see cref="IEventTransport"/> owes Eventually (story 3, SC-001). Each adapter's tests derive from
/// this class and say only how to make the transport; producers and consumers use it unchanged. Every test uses its own
/// entity type, so runs against a shared server don't see each other. Delivery may be asynchronous, so tests wait for
/// what they expect, and a test that expects nothing more publishes a later matching event and waits for that: on one
/// connection a message that wrongly matched would have arrived first.
/// </summary>
public abstract class TransportContract : IAsyncLifetime
{
    private static readonly Uri Source = new("urn:standsure:eventually:contract");

    private readonly List<IAsyncDisposable> subscriptions = [];
    private readonly string entityType = $"Contract.T{Guid.NewGuid():N}.Invoice";
    private IEventTransport? transport;

    /// <summary>How long a test waits for a delivery before it fails.</summary>
    protected virtual TimeSpan DeliveryTimeout => TimeSpan.FromSeconds(5);

    /// <summary>The transport under test, made by <see cref="CreateTransportAsync"/>.</summary>
    protected IEventTransport Transport => this.transport ?? throw new InvalidOperationException("The transport isn't made yet.");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Makes a connected transport. It's disposed after the test if it's disposable.</summary>
    protected abstract ValueTask<IEventTransport> CreateTransportAsync();

    /// <inheritdoc />
    public async ValueTask InitializeAsync() => this.transport = await this.CreateTransportAsync();

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        foreach (var subscription in this.subscriptions)
        {
            await subscription.DisposeAsync();
        }

        switch (this.transport)
        {
            case IAsyncDisposable asyncDisposable:
                await asyncDisposable.DisposeAsync();
                break;
            case IDisposable disposable:
                disposable.Dispose();
                break;
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task Publish_ReachesAMatchingSubscription_WithEveryAttribute()
    {
        var inbox = await this.SubscribeAsync(this.Filter());

        Ok(await this.Publisher().PublishAsync(this.Change(data: Json("""{"total":12.5,"lines":[1,2]}""")), Ct));

        var e = (await inbox.WaitForAsync(1, this.DeliveryTimeout)).Single();
        e.Source.Should().Be(Source);
        e.EntityType.Should().Be(this.entityType);
        e.EntityId.Should().Be("42");
        e.Action.Should().Be(ChangeVerb.Update);
        e.TenantId.Match<string?>(onNone: () => null, onSome: t => t).Should().Be("t1");
        e.Subject.Should().Be($"{this.entityType}:update:42");
        e.Data.Match(onNone: () => false, onSome: d => JsonElement.DeepEquals(d, Json("""{"total":12.5,"lines":[1,2]}""").GetValueOrDefault(new JsonElement()))).Should().BeTrue();
    }

    [Fact]
    public async Task Publish_WithNoSubscribers_Succeeds()
    {
        Ok(await this.Publisher().PublishAsync(this.Change(), Ct));
    }

    [Fact]
    public async Task Subscription_GetsOnlyMatchingTopics()
    {
        var deletes = await this.SubscribeAsync(this.Filter(action: ChangeVerb.Delete));
        var publisher = this.Publisher();

        Ok(await publisher.PublishAsync(this.Change(verb: ChangeVerb.Update), Ct));
        Ok(await publisher.PublishAsync(this.Change(verb: ChangeVerb.Delete), Ct));

        (await deletes.WaitForAsync(1, this.DeliveryTimeout)).Should().ContainSingle().Which.Action.Should().Be(ChangeVerb.Delete);
    }

    [Fact]
    public async Task OneTokenWildcards_MatchAnyValueInTheirPlace()
    {
        var forId42 = await this.SubscribeAsync(this.Filter(entityId: "42"));
        var publisher = this.Publisher();

        Ok(await publisher.PublishAsync(this.Change(entityId: "42", verb: ChangeVerb.Create), Ct));
        Ok(await publisher.PublishAsync(this.Change(entityId: "43"), Ct));
        Ok(await publisher.PublishAsync(this.Change(entityId: "42", verb: ChangeVerb.Delete, tenant: Tenant.None), Ct));

        var received = await forId42.WaitForAsync(2, this.DeliveryTimeout);
        received.Select(e => e.Action).Should().Equal(ChangeVerb.Create, ChangeVerb.Delete);
        received.Should().OnlyContain(e => e.EntityId == "42");
    }

    [Fact]
    public async Task RestWildcard_MatchesEveryTopicUnderIt()
    {
        var everything = await this.SubscribeAsync($"{Topics.Root}.{Topics.EncodeToken(this.entityType)}.>");
        var publisher = this.Publisher();

        Ok(await publisher.PublishAsync(this.Change(verb: ChangeVerb.Create), Ct));
        Ok(await publisher.PublishAsync(this.Change(entityId: "43", tenant: Tenant.None), Ct));
        Ok(await publisher.PublishAsync(this.Change(verb: ChangeVerb.Purge, tenant: Tenant.Of("t2")), Ct));

        (await everything.WaitForAsync(3, this.DeliveryTimeout)).Select(e => e.Action)
            .Should().Equal(ChangeVerb.Create, ChangeVerb.Update, ChangeVerb.Purge);
    }

    [Fact]
    public async Task TenantFilter_SeparatesTenantsAndNoTenant()
    {
        var t1 = await this.SubscribeAsync(this.Filter(tenant: Tenant.Of("t1")));
        var none = await this.SubscribeAsync(this.Filter(tenant: Tenant.None));
        var publisher = this.Publisher();

        Ok(await publisher.PublishAsync(this.Change(tenant: Tenant.Of("t2")), Ct));
        Ok(await publisher.PublishAsync(this.Change(tenant: Tenant.None), Ct));
        Ok(await publisher.PublishAsync(this.Change(tenant: Tenant.Of("t1")), Ct));

        (await t1.WaitForAsync(1, this.DeliveryTimeout)).Should().ContainSingle().Which.TenantId.Match<string?>(onNone: () => null, onSome: t => t).Should().Be("t1");
        (await none.WaitForAsync(1, this.DeliveryTimeout)).Should().ContainSingle().Which.TenantId.IsNone.Should().BeTrue();
    }

    [Theory]
    [InlineData("chris@example.com")]
    [InlineData("x>y*z")]
    [InlineData("a.b c%d")]
    [InlineData("_")]
    public async Task EncodedIds_AreMatchedExactly(string entityId)
    {
        var exact = await this.SubscribeAsync(this.Filter(entityId: entityId));
        var publisher = this.Publisher();

        Ok(await publisher.PublishAsync(this.Change(entityId: entityId + "0"), Ct));
        Ok(await publisher.PublishAsync(this.Change(entityId: entityId), Ct));

        (await exact.WaitForAsync(1, this.DeliveryTimeout)).Should().ContainSingle().Which.EntityId.Should().Be(entityId);
    }

    [Fact]
    public async Task TwoSubscriptions_EachGetTheEvent()
    {
        var first = await this.SubscribeAsync(this.Filter());
        var second = await this.SubscribeAsync(this.Filter(action: ChangeVerb.Update));

        Ok(await this.Publisher().PublishAsync(this.Change(), Ct));

        (await first.WaitForAsync(1, this.DeliveryTimeout)).Should().ContainSingle();
        (await second.WaitForAsync(1, this.DeliveryTimeout)).Should().ContainSingle();
    }

    [Fact]
    public async Task DisposedSubscription_GetsNothingMore()
    {
        var gone = new Inbox();
        var subscription = Ok(await this.Subscriber().SubscribeAsync(this.Filter(), gone.AddAsync, Ct));
        var kept = await this.SubscribeAsync(this.Filter());

        await subscription.DisposeAsync();
        Ok(await this.Publisher().PublishAsync(this.Change(), Ct));

        (await kept.WaitForAsync(1, this.DeliveryTimeout)).Should().ContainSingle();
        gone.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task HandlerThatThrows_IsCounted_AndLaterEventsStillArrive()
    {
        var subscriber = this.Subscriber();
        var inbox = new Inbox();
        var calls = 0;
        await this.TrackAsync(subscriber.SubscribeAsync(
            this.Filter(),
            (e, ct) => Interlocked.Increment(ref calls) == 1 ? throw new InvalidOperationException("handler broke") : inbox.AddAsync(e, ct),
            Ct));
        var publisher = this.Publisher();

        Ok(await publisher.PublishAsync(this.Change(verb: ChangeVerb.Create), Ct));
        Ok(await publisher.PublishAsync(this.Change(verb: ChangeVerb.Update), Ct));

        await WaitUntilAsync(() => subscriber.Received == 1, this.DeliveryTimeout);
        inbox.Events.Should().ContainSingle().Which.Action.Should().Be(ChangeVerb.Update);
        subscriber.Failed.Should().Be(1);
    }

    [Fact]
    public async Task MalformedMessage_IsDroppedAndCounted()
    {
        var subscriber = this.Subscriber();
        var inbox = new Inbox();
        await this.TrackAsync(subscriber.SubscribeAsync(this.Filter(), inbox.AddAsync, Ct));
        var topic = Ok(Topics.Filter(entityType: this.entityType, action: ChangeVerb.Update, entityId: "42", tenant: Tenant.Of("t1")));

        Ok(await this.Transport.SendAsync(new TransportMessage(topic, Encoding.UTF8.GetBytes("not json")), Ct));
        Ok(await this.Publisher().PublishAsync(this.Change(), Ct));

        (await inbox.WaitForAsync(1, this.DeliveryTimeout)).Should().ContainSingle();
        subscriber.Dropped.Should().Be(1);
    }

    [Fact]
    public async Task Send_DeliversTheTopicAndBodyUnchanged()
    {
        var messages = new ConcurrentQueue<TransportMessage>();
        var topic = Ok(Topics.Filter(entityType: this.entityType, action: ChangeVerb.Patch, entityId: "a.b", tenant: Tenant.None));
        byte[] body = [0x7b, 0x7d, 0x00, 0xff];
        await this.TrackAsync(this.Transport.SubscribeAsync(
            topic,
            null,
            (message, _) =>
            {
                messages.Enqueue(message);
                return Task.CompletedTask;
            },
            Ct));

        Ok(await this.Transport.SendAsync(new TransportMessage(topic, body), Ct));

        await WaitUntilAsync(() => !messages.IsEmpty, this.DeliveryTimeout);
        var received = messages.Should().ContainSingle().Which;
        received.Topic.Should().Be(topic);
        received.Body.ToArray().Should().Equal(body);
    }

    [Fact]
    public async Task Send_WithACancelledToken_Throws()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var topic = Ok(Topics.Filter(entityType: this.entityType, action: ChangeVerb.Update, entityId: "42", tenant: Tenant.None));

        var send = () => this.Transport.SendAsync(new TransportMessage(topic, Encoding.UTF8.GetBytes("{}")), cancelled.Token);

        await send.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("standsure..eventually")]
    [InlineData("standsure.>.eventually")]
    [InlineData("standsure.ev*nt")]
    [InlineData("stand sure.eventually")]
    public async Task BadFilter_IsAValidationFailure(string filter)
    {
        var error = Failed(await this.Transport.SubscribeAsync(filter, null, (_, _) => Task.CompletedTask, Ct));

        error.Kind.Should().Be(ErrorKind.Validation);
        error.Code.Should().Be("filter.invalid");
    }

    [Fact]
    public async Task SameNameAndFilter_ShareTheEvents_EachReachingOneOfThem()
    {
        var name = Name();
        var shared = new Inbox();
        await this.TrackAsync(this.Subscriber().SubscribeAsync(this.Filter(), name, shared.AddAsync, Ct));
        await this.TrackAsync(this.Subscriber().SubscribeAsync(this.Filter(), name, shared.AddAsync, Ct));
        var publisher = this.Publisher();

        for (var i = 1; i <= 6; i++)
        {
            Ok(await publisher.PublishAsync(this.Change(entityId: i.ToString(CultureInfo.InvariantCulture)), Ct));
        }

        await shared.WaitForAsync(6, this.DeliveryTimeout);

        // A copy of an earlier event would arrive before this later one on the same connection.
        Ok(await publisher.PublishAsync(this.Change(entityId: "7"), Ct));
        (await shared.WaitForAsync(7, this.DeliveryTimeout)).Select(e => e.EntityId).Order(StringComparer.Ordinal)
            .Should().Equal("1", "2", "3", "4", "5", "6", "7");
    }

    [Fact]
    public async Task DifferentNames_OrNoName_EachGetEveryEvent()
    {
        var first = await this.SubscribeAsync(this.Filter(), Name());
        var second = await this.SubscribeAsync(this.Filter(), Name());
        var private1 = await this.SubscribeAsync(this.Filter());
        var private2 = await this.SubscribeAsync(this.Filter());
        var publisher = this.Publisher();

        Ok(await publisher.PublishAsync(this.Change(entityId: "1"), Ct));
        Ok(await publisher.PublishAsync(this.Change(entityId: "2"), Ct));
        Ok(await publisher.PublishAsync(this.Change(entityId: "3"), Ct));

        foreach (var inbox in new[] { first, second, private1, private2 })
        {
            (await inbox.WaitForAsync(3, this.DeliveryTimeout)).Select(e => e.EntityId).Should().Equal("1", "2", "3");
        }
    }

    [Fact]
    public async Task SameName_WithADifferentFilter_IsASeparateGroup()
    {
        var name = Name();
        var everything = await this.SubscribeAsync(this.Filter(), name);
        var updates = await this.SubscribeAsync(this.Filter(action: ChangeVerb.Update), name);

        Ok(await this.Publisher().PublishAsync(this.Change(), Ct));

        (await everything.WaitForAsync(1, this.DeliveryTimeout)).Should().ContainSingle();
        (await updates.WaitForAsync(1, this.DeliveryTimeout)).Should().ContainSingle();
    }

    [Theory]
    [InlineData("")]
    [InlineData("billing worker")]
    [InlineData("billing-\u00e9")]
    [InlineData("billing>")]
    public async Task BadName_IsAValidationFailure(string name)
    {
        var error = Failed(await this.Transport.SubscribeAsync(this.Filter(), name, (_, _) => Task.CompletedTask, Ct));

        error.Kind.Should().Be(ErrorKind.Validation);
        error.Code.Should().Be("subscription_name.invalid");
    }

    [Fact]
    public async Task BadFilterAndBadName_IsTheFilterFailure()
    {
        var error = Failed(await this.Transport.SubscribeAsync("standsure..eventually", "bad name", (_, _) => Task.CompletedTask, Ct));

        error.Code.Should().Be("filter.invalid");
    }

    private static Error Failed<T>(Result<T> result) =>
        result.Match(onFailure: e => e, onSuccess: v => throw new XunitException($"Expected failure, got {v}"));

    private static string Name() => $"contract-{Guid.NewGuid():N}";

    private static T Ok<T>(Result<T> result) =>
        result.Match<T>(
            onFailure: e => throw new XunitException($"Expected success, got {e.Kind} {e.Code}: {e.Message}"),
            onSuccess: v => v);

    private static Option<JsonElement> Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return Option.Some(document.RootElement.Clone());
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(timeout);
        while (!condition())
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(10), deadline.Token);
            }
            catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
            {
                throw new XunitException($"Nothing arrived within {timeout}.");
            }
        }
    }

    private string Filter(Option<ChangeVerb> action = default, Option<string> entityId = default, Option<Tenant> tenant = default) =>
        Ok(Topics.Filter(entityType: this.entityType, action: action, entityId: entityId, tenant: tenant));

    private EntityChange Change(string entityId = "42", ChangeVerb verb = ChangeVerb.Update, Tenant? tenant = null, Option<JsonElement> data = default) =>
        new(this.entityType, entityId, verb, tenant ?? Tenant.Of("t1"), data);

    private ChangePublisher Publisher() =>
        new(this.Transport, new EventuallyOptions { Source = Source }, TimeProvider.System, NullLogger<ChangePublisher>.Instance);

    private ChangeSubscriber Subscriber() => new(this.Transport, NullLogger<ChangeSubscriber>.Instance);

    private async Task<Inbox> SubscribeAsync(string filter, string? name = null)
    {
        var inbox = new Inbox();
        var subscriber = this.Subscriber();
        await this.TrackAsync(name is null
            ? subscriber.SubscribeAsync(filter, inbox.AddAsync, Ct)
            : subscriber.SubscribeAsync(filter, name, inbox.AddAsync, Ct));
        return inbox;
    }

    private async Task TrackAsync(Task<Result<IAsyncDisposable>> subscribing) => this.subscriptions.Add(Ok(await subscribing));

    private sealed class Inbox
    {
        private readonly ConcurrentQueue<ChangeEvent> events = new();

        public IReadOnlyList<ChangeEvent> Events => [.. this.events];

        public Task AddAsync(ChangeEvent e, CancellationToken ct)
        {
            this.events.Enqueue(e);
            return Task.CompletedTask;
        }

        /// <summary>Waits for <paramref name="count"/> events, then returns them.</summary>
        public async Task<IReadOnlyList<ChangeEvent>> WaitForAsync(int count, TimeSpan timeout)
        {
            await WaitUntilAsync(() => this.events.Count >= count, timeout);
            return this.Events;
        }
    }
}
