# Eventually

One uniform [CloudEvents 1.0](https://github.com/cloudevents/spec) message for every mutation of persisted data.

Every save, update or delete publishes the same small event: which entity changed, how, and for which tenant. Subscribers fetch fresh data themselves, so the message never carries state that can go stale. Most topics have no subscribers, and that's fine.

```text
type     standsure.eventually
subject  StandSure.Billing.Invoice:update:42
topic    standsure.eventually.StandSure%2EBilling%2EInvoice.update.42.t1
```

Status: 0.1, not yet released. The event model, publisher, subscriber, DI, in-memory and NATS transports, and telemetry are in; AMQP comes later. See `.specify/features/eventually-core/` for the spec, plan and tasks.

## Use it

```csharp
services.AddEventually(o => o.Source = new Uri("urn:standsure:billing"))
    .UseNats(o => o with { Url = "nats://localhost:4222" }); // or .UseInMemory()

// After the save commits:
await publisher.PublishAsync(
    new EntityChange("StandSure.Billing.Invoice", "42", ChangeVerb.Update, Tenant.Of("t1"), Option<JsonElement>.None), ct);
```

The [API summary](docs/llm-api-summary.md) is the short reference, written for people and coding agents alike; it also ships in the package under `docs/`. [samples/StandSure.Eventually.Samples](samples/StandSure.Eventually.Samples) subscribes, publishes and handles a bad change, in memory or over NATS.

## Telemetry

BCL-only, like StandSure.Functional: an `ActivitySource` and a `Meter`, both named `StandSure.Eventually`. With OpenTelemetry, add both by that name.

- **Spans:** `eventually.publish` (Producer) and `eventually.process` (Consumer), with the OpenTelemetry CloudEvents attributes, the topic as `messaging.destination.name`, and Error status on failure.
- **Counters:** `eventually.published`, `eventually.publish.failures` (tagged `error.kind` and `error.code`), `eventually.received` and `eventually.dropped` (tagged `eventually.drop.reason`: `invalid` or `handler_failed`). All are tagged `eventually.entity_type` and `eventually.action` where the event is known. Ids, tenants and topics never go on a counter.

Built on [StandSure.Functional](https://github.com/stand-sure-org/stand-sure-functional).
