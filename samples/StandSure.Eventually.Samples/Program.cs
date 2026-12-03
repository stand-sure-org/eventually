using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using StandSure.Eventually;
using StandSure.Eventually.Samples;

// Subscribe to invoice updates for one tenant, publish three changes, and check what came through.
const string InvoiceType = "StandSure.Billing.Invoice";
var tenant = Tenant.Of("t1");

using var loggerFactory = LoggerFactory.Create(builder => builder.AddSimpleConsole(o => o.SingleLine = true));
var log = loggerFactory.CreateLogger("Samples");

var services = new ServiceCollection()
    .AddSingleton(loggerFactory)
    .AddSingleton(typeof(ILogger<>), typeof(Logger<>));

var eventually = services.AddEventually(o =>
{
    o.Source = new Uri("urn:standsure:samples");
    o.OnUndelivered = (undelivered, _) =>
    {
        log.Undelivered(undelivered.Event.Id, undelivered.Topic, undelivered.Error.Code);
        return Task.CompletedTask;
    };
});

// The transport is the only thing that changes between environments.
if (Environment.GetEnvironmentVariable("EVENTUALLY_NATS_URL") is { Length: > 0 } natsUrl)
{
    eventually.UseNats(o => o with { Url = natsUrl });
    log.Starting($"NATS at {natsUrl}");
}
else
{
    eventually.UseInMemory();
    log.Starting("in memory");
}

await using var provider = services.BuildServiceProvider();
var publisher = provider.GetRequiredService<IChangePublisher>();
var subscriber = provider.GetRequiredService<ChangeSubscriber>();

using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
var ct = cts.Token;

// 1. Subscribe. Topics.Filter encodes each part, so the dots in the type name stay one token. Every instance of this
// workload subscribes under the same name, so each event reaches one of them; a workload that wants every event uses a
// name of its own, or leaves the name out (SubscribeAsync(filter, handler, ct)) for a private subscription.
var seen = new TaskCompletionSource<ChangeEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
var filter = Topics.Filter(entityType: InvoiceType, action: ChangeVerb.Update, tenant: tenant);
var subscribed = await filter.Match(
        onFailure: error => Task.FromResult(Result.Failure<IAsyncDisposable>(error)),
        onSuccess: f => subscriber.SubscribeAsync(
            f,
            "invoice-indexer",
            (e, _) =>
            {
                log.Received(e.Subject, e.Source.ToString(), e.EntityId);
                seen.TrySetResult(e);
                return Task.CompletedTask;
            },
            ct));

var (subscription, subscribeError) = subscribed;
if (subscribeError is not null)
{
    log.Unexpected($"subscribe failed: {subscribeError.Code}");
    return 1;
}

await using (subscription!)
{
    log.Subscribed(filter.GetValueOrDefault(string.Empty));

    // 2. An update the subscriber wants, with optional audit data.
    using var audit = JsonDocument.Parse("""{"name":"Q4 retainer"}""");
    var renamed = new EntityChange(InvoiceType, "42", ChangeVerb.Update, tenant, audit.RootElement.Clone());
    var first = await publisher.PublishAsync(renamed, ct);
    first.Match(onFailure: e => log.Unexpected($"publish failed: {e.Code}"), onSuccess: _ => log.Published("invoice 42 update"));

    // 3. A change nobody subscribed to: no tenant, no data. It still succeeds.
    var created = new EntityChange("StandSure.Billing.Currency", "USD", ChangeVerb.Create, Tenant.None, Option<JsonElement>.None);
    var second = await publisher.PublishAsync(created, ct);
    second.Match(onFailure: e => log.Unexpected($"publish failed: {e.Code}"), onSuccess: _ => log.Published("currency USD create, no subscribers"));

    // 4. A bad change: a colon in the entity type and an empty id. Nothing is sent; every problem comes back at once.
    var bad = new EntityChange("Billing:Invoice", string.Empty, ChangeVerb.Delete, tenant, Option<JsonElement>.None);
    var third = await publisher.PublishAsync(bad, ct);
    third.Match(
        onFailure: e => log.Rejected("bad change", e.Code, string.Join(", ", e.Errors.Select(child => child.Code))),
        onSuccess: _ => log.Unexpected("a bad change was published"));

    // 5. In memory delivery is synchronous; over NATS the handler runs on its own, so wait for it.
    ChangeEvent? received;
    try
    {
        received = await seen.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
    }
    catch (TimeoutException)
    {
        received = null;
        log.Unexpected("the update never reached the handler");
    }

    log.Counts(subscriber.Received, subscriber.Dropped, subscriber.Failed);

    var ok = first.IsSuccess
        && second.IsSuccess
        && third.Match(onFailure: e => e.Code == "event.invalid" && e.Errors.Count == 2, onSuccess: _ => false)
        && received is { EntityId: "42" };
    return ok ? 0 : 1;
}
