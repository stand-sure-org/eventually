# Eventually

One uniform [CloudEvents 1.0](https://github.com/cloudevents/spec) message for every mutation of persisted data.

Every save, update or delete publishes the same small event: which entity changed, how, and for which tenant. Subscribers fetch fresh data themselves, so the message never carries state that can go stale. Most topics have no subscribers, and that's fine.

```text
type     standsure.eventually
subject  StandSure.Billing.Invoice:update:42
topic    standsure.eventually.StandSure%2EBilling%2EInvoice.update.42.t1
```

Status: early. The core event model and its failing tests are in; the publisher and transports come next. See `.specify/features/eventually-core/` for the spec, plan and tasks.

## Telemetry

BCL-only, like StandSure.Functional: an `ActivitySource` and a `Meter`, both named `StandSure.Eventually`. With OpenTelemetry, add both by that name.

- **Spans:** `eventually.publish` (Producer) and `eventually.process` (Consumer), with the OpenTelemetry CloudEvents attributes, the topic as `messaging.destination.name`, and Error status on failure.
- **Counters:** `eventually.published`, `eventually.publish.failures` (tagged `error.kind` and `error.code`), `eventually.received` and `eventually.dropped` (tagged `eventually.drop.reason`: `invalid` or `handler_failed`). All are tagged `eventually.entity_type` and `eventually.action` where the event is known. Ids, tenants and topics never go on a counter.

Built on [StandSure.Functional](https://github.com/stand-sure-org/stand-sure-functional).
