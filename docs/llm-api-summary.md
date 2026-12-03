# StandSure.Eventually: API summary

Eventually publishes one CloudEvents 1.0 message for every mutation of persisted data: which entity changed, how, and for which tenant. Subscribers fetch fresh data themselves. Expected failures are StandSure.Functional values (`Result<T>`, `Option<T>`, `Error`; see `docs/standsure-functional.md`), and `Match` is failure-first with named arguments.

Implicit usings may be off: write `using StandSure.Eventually;` and a `using` for every other namespace you use. `UseNats` is in `StandSure.Eventually` (package `StandSure.Eventually.Nats`); `NatsTransport` is in `StandSure.Eventually.Nats`. `UseRabbitMq` is in `StandSure.Eventually` (package `StandSure.Eventually.RabbitMq`); `RabbitMqTransport` is in `StandSure.Eventually.RabbitMq`. Nothing here throws for an expected failure; cancellation still throws `OperationCanceledException`.

- `EntityChange(EntityType, EntityId, Verb, Tenant, Data)`: what you publish. `EntityType` is the fully qualified type name (dots fine, no colon), `EntityId` an opaque non-empty string, `Data` an `Option<JsonElement>` for audit only (usually `Option<JsonElement>.None`).
- `ChangeVerb`: `None`, `Create`, `Update`, `Patch`, `Archive`, `Delete`, `Purge`. On the wire as lowercase tokens: `ChangeVerbs.ToToken(verb)`, `ChangeVerbs.FromToken(token)`.
- `Tenant.Of(id)` or `Tenant.None`, always said on purpose. No tenant is an unset `tenantid` and the topic token `_`.
- `IChangePublisher.PublishAsync(change, ct)` returns `Task<Result<Unit>>`. A bad change is Validation `event.invalid` (one child per problem in `Errors`), not logged. A transport failure (NATS: Unavailable `nats.unavailable`; RabbitMQ: Unavailable `rabbitmq.unavailable`, or Validation `rabbitmq.key.too_long` for a topic over RabbitMQ's 255-byte routing key limit) is logged at Error, handed to `EventuallyOptions.OnUndelivered` if set, then returned. No retries, no buffer, no acks.
- `IChangeSubscriber.SubscribeAsync(filter, (e, ct) => ..., ct)` returns `Task<Result<IAsyncDisposable>>`: dispose it to unsubscribe. The handler gets a parsed `ChangeEvent`. At most once: a handler that throws is logged and counted, never redelivered; a message that isn't a valid event is dropped and counted. `ChangeSubscriber.Received`, `Dropped`, `Failed` are the counts. Without a name the subscription is private (a unique name the backend generates) and gets every matching event.
- `IChangeSubscriber.SubscribeAsync(filter, name, (e, ct) => ..., ct)`: subscriptions with the same name and filter share the events, each event reaching one of them (NATS queue group; RabbitMQ shared queue `RabbitMqTransport.SharedQueueName(filter, name)`, non-exclusive, auto-deleting, and expiring after a minute unused). Give every instance of one workload the same name; give each workload that wants every event its own name. The same name with another filter is a separate group. A name is 1 to 100 ASCII letters, digits, `.`, `_` or `-`, else Validation `subscription_name.invalid` (`Topics.ValidateSubscriptionName(name)`), checked after the filter.
- `ChangeEvent`: `Id`, `Source`, `Subject` (`{entitytype}:{action}:{entityid}`), `Time`, `EntityType`, `EntityId`, `Action`, `TenantId` (`Option<string>`), `Data`. Constants `ChangeEvent.Type` (`standsure.eventually`), `SpecVersion`, `MediaType`, `DataContentType`.
- `Topics`: `standsure.eventually.{entitytype}.{action}.{entityid}.{tenant}`, each part percent-encoded (`EncodeToken`, `DecodeToken`; a dot becomes `%2E`). `Topics.Filter(entityType:, action:, entityId:, tenant:)` builds a filter (an unset part matches any one token) or Validation `filter.invalid`; `Topics.For(e)`, `Topics.Parse(topic)`, `Topics.ValidateFilter(filter)`.
- DI: `services.AddEventually(o => o.Source = new Uri(...))` then exactly one transport: `.UseInMemory()` or `.UseNats(o => o with { Url = "nats://host:4222" })` or `.UseRabbitMq(f => f.Uri = new Uri("amqp://host:5672/"))` (a RabbitMQ.Client `ConnectionFactory`; messages go to the durable topic exchange `standsure.eventually`, and `>` in a filter becomes `#`). Startup fails when `Source` is missing, `MaxDataBytes` (default 65536) isn't positive, or there isn't exactly one transport.
- Pure functions, for tests and tools: `ChangeEvents.Create(change, context)`, `ChangeEvents.ToJson(e)`, `ChangeEvents.FromJson(bytes)`, `TransportMessage.For(e)`. `InMemoryTransport` delivers synchronously and keeps every message in `Sent`.
- Telemetry: an `ActivitySource` and a `Meter` named `StandSure.Eventually`. Spans `eventually.publish` and `eventually.process`; counters `eventually.published`, `eventually.publish.failures`, `eventually.received`, `eventually.dropped`.

## Register and publish after a save

```csharp
using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using StandSure.Eventually;
using StandSure.Functional;

services.AddEventually(o =>
    {
        o.Source = new Uri("urn:standsure:billing"); // one per producing service
        o.OnUndelivered = (undelivered, ct) => deadLetters.AddAsync(undelivered.Event, ct); // optional; its own failure is only logged
    })
    .UseNats(o => o with { Url = "nats://localhost:4222" }); // or .UseInMemory() in tests

public async Task<Result<Unit>> RenameAsync(Invoice invoice, string name, CancellationToken ct)
{
    invoice.Name = name;
    await db.SaveChangesAsync(ct);   // publish after the data is saved; subscribers read it back
    return await publisher.PublishAsync(
        new EntityChange("StandSure.Billing.Invoice", invoice.Id.ToString(), ChangeVerb.Update, Tenant.Of(invoice.TenantId), Option<JsonElement>.None),
        ct);
}
```

## Subscribe to what you care about

```csharp
Result<string> filter = Topics.Filter(entityType: "StandSure.Billing.Invoice", action: ChangeVerb.Update, tenant: Tenant.Of("t1"));

Result<IAsyncDisposable> subscription = await filter.Match(
    onFailure: e => Task.FromResult(Result.Failure<IAsyncDisposable>(e)),
    onSuccess: f => subscriber.SubscribeAsync(f, async (e, token) =>
    {
        var invoice = await invoices.GetAsync(e.EntityId, token); // fetch fresh data; e.Data is audit only
        await search.ReindexAsync(invoice, token);
    }, ct));

// Keep the IAsyncDisposable for the subscription's lifetime; DisposeAsync unsubscribes.
```

## Share events between instances of one workload

```csharp
// Every instance of the indexer runs this: each invoice event reaches one of them.
Result<IAsyncDisposable> indexer = await filter.Match(
    onFailure: e => Task.FromResult(Result.Failure<IAsyncDisposable>(e)),
    onSuccess: f => subscriber.SubscribeAsync(f, "invoice-indexer", (e, token) => search.ReindexAsync(e.EntityId, token), ct));

// The auditor wants every event too, so it uses its own name (or none): it doesn't take events from the indexer.
Result<IAsyncDisposable> auditor = await filter.Match(
    onFailure: e => Task.FromResult(Result.Failure<IAsyncDisposable>(e)),
    onSuccess: f => subscriber.SubscribeAsync(f, "invoice-auditor", (e, token) => audit.RecordAsync(e, token), ct));
```

## Handle a publish result

```csharp
string outcome = (await publisher.PublishAsync(change, ct)).Match(
    onFailure: e => e.Kind == ErrorKind.Validation
        ? $"bad change: {string.Join(", ", e.Errors.Select(c => c.Code))}" // a caller bug: fix the EntityChange
        : $"not delivered: {e.Code}",                                     // already logged at Error and handed to OnUndelivered
    onSuccess: _ => "published");
```

## Traps

- The data change and the publish are not one transaction. Publish after the save succeeds, and don't roll the save back because the publish failed; use `OnUndelivered` to record what was missed.
- `Data` is not the entity. Subscribers that need state fetch it, because the entity may have changed again by the time the event is handled. Data over `MaxDataBytes` (UTF-8) is Validation `event.data.too_large`.
- A colon in `EntityType` is Validation `event.entity_type.colon` (the subject uses colons as separators). Ids may contain colons.
- `Tenant` is a struct: `default(Tenant)` is `Tenant.None`, but write `Tenant.None` so the intent shows. `Tenant.Of("")` fails when the event is built (`event.tenant_id.required`).
- Build filters with `Topics.Filter`, not by hand: it encodes each part and uses only `*`, which means the same on NATS and AMQP. A hand-written `StandSure.Billing.Invoice` in a filter is three tokens, not one.
- Delivery is at most once. A handler must be idempotent and must not rely on seeing every event; throwing from it loses that event.
- `PublishAsync` with no subscribers succeeds. Most topics have none.
- A shared name spreads events, it doesn't copy them: two workloads that both need every event must not share a name. Copying events elsewhere for redundancy belongs in the backend's own configuration, not in a subscriber.
- `ChangeEvent.Type` is fixed; there is no per-event type to set. The verb carries what happened.
- Never write your own Result, Option or error types alongside this library; use StandSure.Functional's.
