# Observability: Eventually

Publish and subscribe hides its failures well. A change is saved, nobody hears about it, and nothing looks broken.
Eventually's telemetry answers the three questions that matter then: did the event leave, did it arrive, and if it was
dropped, why?

Eventually is a library, so it has no process of its own. It uses only the BCL (`ActivitySource`, `Meter`) and `ILogger`,
and your app decides what to collect and where to send it.

- **Service name (`service.name`):** your app's. The library's `ActivitySource` and `Meter` are both named `StandSure.Eventually`.
- **Health endpoint:** N/A, library.
- **Log location:** wherever your app's `ILogger` writes.

```mermaid
flowchart LR
    P["PublishAsync"] -->|accepted| A["eventually.published"]
    P -->|failed| F["eventually.publish.failures"]
    P --> T[("NATS, RabbitMQ<br/>or memory")]
    T --> H["Your handler"]
    H -->|completed| R["eventually.received"]
    H -->|threw| D["eventually.dropped<br/>handler_failed"]
    T -->|not a valid event| I["eventually.dropped<br/>invalid"]
```

## Turn it on

Nothing is collected until you subscribe. In an app that uses `OpenTelemetry.Extensions.Hosting` and the OTLP exporter:

```csharp
builder.Services.AddOpenTelemetry()
    .WithMetrics(metrics => metrics
        .AddMeter("StandSure.Eventually", "StandSure.Functional")
        .AddOtlpExporter())
    .WithTracing(tracing => tracing
        .AddSource("StandSure.Eventually")
        .AddOtlpExporter());
```

`StandSure.Functional` is optional. It counts every error the two libraries create, by code:
[its observability doc](https://github.com/stand-sure-org/stand-sure-functional/blob/main/docs/observability.md).

## Configuration

Eventually has no telemetry settings of its own. Your exporter reads `OTEL_EXPORTER_OTLP_ENDPOINT` and the other standard
OpenTelemetry variables.

## Emitted metrics

All four are counters.

| Metric | Unit | Tags | Meaning |
| --- | --- | --- | --- |
| `eventually.published` | `{event}` | `eventually.entity_type`, `eventually.action` | The transport accepted the event |
| `eventually.publish.failures` | `{event}` | the same, plus `error.kind`, `error.code` | The change was invalid, or the transport didn't accept the event |
| `eventually.received` | `{event}` | `eventually.entity_type`, `eventually.action` | A handler completed |
| `eventually.dropped` | `{message}` | `eventually.drop.reason`, and more by reason | A message arrived but wasn't handled |

`eventually.drop.reason` decides the other tags on `eventually.dropped`:

| Reason | Other tags | What happened |
| --- | --- | --- |
| `invalid` | `error.kind`, `error.code` | The message wasn't a valid event |
| `handler_failed` | `eventually.entity_type`, `eventually.action`, `error.type` | Your handler threw. `error.type` is the exception's type. The event isn't redelivered |

`eventually.action` is `none`, `create`, `update`, `patch`, `archive`, `delete` or `purge`. Ids, tenants and topics never
go on a counter, so the number of series grows with your entity types and not with your data.

A cancelled publish is counted neither as published nor as failed. Don't expect `received` to equal `published` either:
most topics have no subscribers, and some have several.

## Error codes worth knowing

| Code | Where | What it means |
| --- | --- | --- |
| `nats.unavailable`, `rabbitmq.unavailable` | publish | The broker didn't accept the event |
| `rabbitmq.key.too_long` | publish | The topic is over RabbitMQ's 255-byte limit |
| `event.invalid` | publish, drop | The change or message broke a rule. It groups one error for each problem |
| `exception.unhandled` | publish | The transport threw something unexpected |

A drop says only `event.invalid`. To see which rule broke, subscribe to `StandSure.Functional` as well: its
`functional.failures` counter counts each problem by its own code, such as `event.json.malformed` when something that
isn't JSON is being published to your topics.

## Emitted spans

| Span | Kind | Covers |
| --- | --- | --- |
| `eventually.publish` | Producer | One call to `PublishAsync` |
| `eventually.process` | Consumer | One message, including your handler |

Both carry `cloudevents.event_id`, `cloudevents.event_source`, `cloudevents.event_spec_version`, `cloudevents.event_type`,
`cloudevents.event_subject`, `messaging.destination.name` (the topic), `eventually.entity_type` and `eventually.action`.
A failure sets the status to Error and adds the same error tags as the counters.

Ids and tenants do appear on spans, in the subject and the topic. Treat traces as you treat the data they point to.

The library doesn't pass the trace context along with the message, so a publish and its handling can be two separate
traces. Match them by `cloudevents.event_id`.

## Logs

| Event id | Level | Message |
| --- | --- | --- |
| 1 | Error | The event was not delivered, with its subject, topic and error code |
| 2 | Error | Your `OnUndelivered` handler failed |
| 3 | Warning | A message was dropped because it isn't a valid event |
| 4 | Error | Your handler failed for an event |

An invalid change is returned to the caller and counted, but not logged, because it is the caller's bug to see.

## Quick debug queries

**PromQL.** With the usual Prometheus naming, dots become underscores and counters end in `_total`:

```promql
# Share of publishes that fail
sum(rate(eventually_publish_failures_total[5m]))
  / (sum(rate(eventually_publish_failures_total[5m])) + sum(rate(eventually_published_total[5m])))

# Why they fail
sum by (error_code) (rate(eventually_publish_failures_total[5m]))

# Which handlers throw, and what
sum by (eventually_entity_type, error_type) (rate(eventually_dropped_total{eventually_drop_reason="handler_failed"}[5m]))
```

**TraceQL** (Grafana Tempo). Follow one event from publish to handler:

```traceql
{ span.cloudevents.event_id = "<event id from the log>" }
```

**LogQL:**

```logql
{service_name="<your-service>"} |= "was not delivered to"
```

## The short version

1. Subscribe to `StandSure.Eventually` with `AddMeter` and `AddSource`.
2. Alert on `eventually_publish_failures_total` with a code ending in `.unavailable`: your broker is not taking events, and
   nothing retries them.
3. Alert on `eventually_dropped_total`. Each one is a change that a subscriber missed for good.
