# Eventually

**Tell every service that something changed, without designing an event for each thing that can change.**

Most event systems start small. Then every entity gets its own message, every message carries a copy of the data, and the
copy is out of date by the time someone reads it. Soon the team maintains fifty schemas and still can't trust the payload.

Eventually publishes one small [CloudEvents 1.0](https://github.com/cloudevents/spec) message for every save, update or
delete. It says which entity changed, how, and for which tenant. Whoever cares fetches the current data themselves, so
nothing in the message can go stale.

- **One message shape.** A new entity needs no new schema, and a new subscriber needs no change in the publisher.
- **Your choice of transport.** Use memory in tests, and NATS or RabbitMQ in production. One line changes.
- **Failures you can see.** Publishing returns a `Result`, so a broker that is down doesn't throw into your save. An
  optional handler keeps what couldn't be delivered.
- **Observable from the start.** Every publish and every handled message has a span and a count:
  [Observability](https://github.com/stand-sure-org/eventually/blob/main/docs/observability.md).

> **Status: 0.1, not released yet.** The event model, publisher, subscriber, dependency injection, telemetry and the
> in-memory, NATS and RabbitMQ transports are in. The packages aren't on nuget.org. The
> [project page](https://standsure.io/eventually.html) has the short tour.

## Get started in three steps

### 1. Register it

```csharp
services.AddEventually(o => o.Source = new Uri("urn:standsure:billing"))
    .UseNats(o => o with { Url = "nats://localhost:4222" }); // or .UseInMemory(), or .UseRabbitMq(...)
```

### 2. Publish after the save

```csharp
// After the save commits:
await publisher.PublishAsync(
    new EntityChange("StandSure.Billing.Invoice", "42", ChangeVerb.Update, Tenant.Of("t1"), Option<JsonElement>.None), ct);
```

### 3. Subscribe, and fetch what is true now

```csharp
Result<string> filter = Topics.Filter(entityType: "StandSure.Billing.Invoice", action: ChangeVerb.Update);

Result<IAsyncDisposable> subscription = await filter.Match(
    onFailure: e => Task.FromResult(Result.Failure<IAsyncDisposable>(e)),
    onSuccess: f => subscriber.SubscribeAsync(f, async (e, token) =>
    {
        var invoice = await invoices.GetAsync(e.EntityId, token); // the current data, not a copy from the event
        await search.ReindexAsync(invoice, token);
    }, ct));
```

Delivery is at most once and nothing is retried, so write handlers that can run twice and can miss an event.

To watch all three steps run, use the
[sample](https://github.com/stand-sure-org/eventually/tree/main/samples/StandSure.Eventually.Samples): `dotnet run --project
samples/StandSure.Eventually.Samples` works in memory, and over NATS when `EVENTUALLY_NATS_URL` is set. Building needs the
.NET 11 SDK and a GitHub token with `read:packages`, because StandSure.Functional comes from this organization's GitHub
Packages feed.

## What goes over the wire

```text
type     standsure.eventually
subject  StandSure.Billing.Invoice:update:42
topic    standsure.eventually.StandSure%2EBilling%2EInvoice.update.42.t1
```

Most topics have no subscribers, and that's fine.

## Reference

- [API summary](https://github.com/stand-sure-org/eventually/blob/main/docs/llm-api-summary.md): the whole API on one page, for people and coding agents alike, with the
  traps. It also ships in the package under `docs/`.
- [Observability](https://github.com/stand-sure-org/eventually/blob/main/docs/observability.md): every span, counter, log and error code, with starter queries.
- [Spec, plan and tasks](https://github.com/stand-sure-org/eventually/tree/main/.specify/features/eventually-core).

Built on [StandSure.Functional](https://github.com/stand-sure-org/stand-sure-functional).

## License

[MIT](https://github.com/stand-sure-org/eventually/blob/main/LICENSE)
