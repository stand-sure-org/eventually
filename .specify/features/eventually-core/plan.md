# Eventually core: plan

## Stack

- .NET 11 and C# 15, same global constraints as stand-sure-functional (warnings as errors, no throwing APIs, failure-first Match, braces, one type per file, xUnit v3 with AwesomeAssertions, feature branches, draft PRs).
- StandSure.Functional 1.0.0 from the stand-sure-org GitHub Packages feed.
- Core depends only on StandSure.Functional, Microsoft.Extensions.DependencyInjection.Abstractions and Microsoft.Extensions.Logging.Abstractions (for the undelivered-event log). JSON through System.Text.Json. Time comes from the BCL TimeProvider, ids from Guid.CreateVersion7.
- NATS adapter on NATS.Net (3.4.1, published Nov 19 on nuget.org). RabbitMQ adapter on RabbitMQ.Client (7.3.0).
- The wire is always CloudEvents structured JSON. In code, an event is our own immutable C# record rather than the CloudNative.CloudEvents SDK's CloudEvent class: the record gives value equality and Option-typed fields for pure functions and property tests, and validation returns a Result, where the SDK's CloudEvent is a mutable attribute bag whose setters validate on assignment and whose Validate throws InvalidOperationException. The cost is writing our own small JSON formatter for about ten attributes. An optional StandSure.Eventually.CloudEvents package can map to and from the SDK's CloudEvent for anyone using its Kafka, MQTT or HTTP bindings. The SDK's NATS binding is a third-party 1.0.0-preview from April 2023 on the old NATS.Client, past the repo's two-year staleness rule.

## Shape: pure core, effects at the edges

```mermaid
flowchart LR
  A[EntityChange] --> B[ChangeEvents.Create]
  C[EventContext: source, prefix, now, id] --> B
  B -->|Result of ChangeEvent| D[ToJson + Topics.For]
  D -->|TransportMessage| E[IEventTransport.SendAsync]
  E --> F[(NATS / AMQP / in-memory)]
  F --> G[FromJson]
  G -->|Result of ChangeEvent| H[subscriber handler]
```

The shell reads the clock and makes the id once, puts them in EventContext, and everything after that is deterministic until the transport call. Only the transport and the handler call are effects, and both are wrapped in Try.RunAsync at the edge.

## Core types (sketch)

```csharp
public enum ChangeVerb { None, Create, Update, Patch, Archive, Delete, Purge }

public readonly record struct Tenant   // Tenant.Of("t1") or Tenant.None: never left out by accident
{
    public static Tenant None { get; }
    public static Tenant Of(string id);
    public Option<string> Id { get; }
}

public sealed record EntityChange(string EntityType, string EntityId, ChangeVerb Verb,
    Tenant Tenant, Option<JsonElement> Data);

public sealed record EventContext(Uri Source, DateTimeOffset Now, Guid Id);

// One CloudEvent: required and optional attributes, plus our extension attributes.
public sealed record ChangeEvent(string Id, Uri Source, string Subject, DateTimeOffset Time,
    string EntityType, string EntityId, ChangeVerb Action, Option<string> TenantId, Option<JsonElement> Data)
{
    public const string Type = "standsure.eventually";   // fixed; also the topic root
}

public static class ChangeEvents
{
    public static Result<ChangeEvent> Create(EntityChange change, EventContext context);   // pure; subject = {entitytype}:{action}:{entityid}
    public static Result<ReadOnlyMemory<byte>> ToJson(ChangeEvent e);                      // pure; refuses what FromJson would
    public static Result<ChangeEvent> FromJson(ReadOnlyMemory<byte> json);                 // pure; never throws
}

public static class Topics
{
    public static Result<string> For(ChangeEvent e);                                      // pure
    public static Result<TopicParts> Parse(string topic);                                 // pure; topic.invalid
    public static Result<string> Filter(Option<string> entityType = default, Option<ChangeVerb> action = default,
        Option<string> entityId = default, Option<Tenant> tenant = default);              // pure; filter.invalid
    public static string EncodeToken(string value);
    public static Result<string> DecodeToken(string token);                               // topic.token.malformed
    public static Result<string> ValidateSubscriptionName(string name);                   // subscription_name.invalid
}

public interface IEventTransport
{
    Task<Result<Unit>> SendAsync(TransportMessage message, CancellationToken ct);
    // name null: private, every matching message. Otherwise the same name and filter share the messages (open question 8).
    Task<Result<IAsyncDisposable>> SubscribeAsync(string filter, string? name, Func<TransportMessage, CancellationToken, Task> onMessage, CancellationToken ct);
}

public interface IChangePublisher
{
    Task<Result<Unit>> PublishAsync(EntityChange change, CancellationToken ct);
}

public interface IChangeSubscriber
{
    // Parses each message; a malformed one is dropped and counted, a throwing handler is counted, neither is redelivered.
    Task<Result<IAsyncDisposable>> SubscribeAsync(string filter, Func<ChangeEvent, CancellationToken, Task> handler, CancellationToken ct);
    // Shared with every subscription of the same name and filter: each event reaches one of them.
    Task<Result<IAsyncDisposable>> SubscribeAsync(string filter, string name, Func<ChangeEvent, CancellationToken, Task> handler, CancellationToken ct);
}

// For tests: synchronous delivery, NATS-style filters (* one token, > the rest), Sent records every message; a named group takes turns.
public sealed class InMemoryTransport : IEventTransport;
```

The publisher is one pipeline over the library's combinators:

```csharp
public async Task<Result<Unit>> PublishAsync(EntityChange change, CancellationToken ct)
{
    ct.ThrowIfCancellationRequested();
    var now = time.GetUtcNow();
    var context = new EventContext(source, now, Guid.CreateVersion7(now)) { MaxDataBytes = options.MaxDataBytes };
    return await ChangeEvents.Create(change, context)
        .Bind(e => TransportMessage.For(e).Map(message => (Event: e, Message: message)))  // ToJson + Topics.For
        .Match(onFailure: ..., onSuccess: ready => SendAsync(ready.Event, ready.Message, ct));  // guarded send
}
```

The send is guarded: an exception from the transport becomes Unexpected through Error.FromException, and OperationCanceledException is rethrown, so nothing else escapes.

Create validates every field and returns one Validation error with all children (via Combine), so a caller sees every problem at once. Transport adapters map client exceptions to Unavailable with MapError and Wrap.

## Wire format

Structured content mode, JSON only: each message's payload is the whole CloudEvent as JSON, with content type application/cloudevents+json (a NATS header on NATS, the AMQP content-type property on AMQP). Audit data, when present, is the event's data member with datacontenttype application/json. One format on every transport keeps parsing to one pure function and lets any CloudEvents-aware tool read the messages.

## No-ack semantics

Delivery is at most once. For NATS core, success means the client accepted the message into its connection; there is no server confirmation. Subscribers never ack. Handler failures are counted, not retried. A consumer that must not miss events needs to reconcile by fetching, or a durable path (open question 9).

## When the backend is down

Publish never hides a failure: it returns Unavailable (or Unexpected) to the caller either way. On top of that, the publisher runs the configured undelivered handling, so a caller that ignores the Result still leaves a trace.

```csharp
public sealed record UndeliveredEvent(ChangeEvent Event, string Topic, Error Error);

// Options
public Func<UndeliveredEvent, CancellationToken, Task>? OnUndelivered { get; set; }
```

The default is one structured log entry at Error. When OnUndelivered is set, it runs after that entry, inside a try/catch that rethrows cancellation, so its own failure is logged at Error rather than thrown. Typical handlers write to a local file, a dead-letter table, or a metric. The library itself keeps no buffer and never retries.

```mermaid
flowchart LR
  P[PublishAsync] --> T{transport SendAsync}
  T -->|Success| S[return Success]
  T -->|Failure| L[log at Error]
  L --> H{OnUndelivered set?}
  H -->|no| R[return the failure]
  H -->|yes| U[run handler in Try.RunAsync]
  U --> R
```

## A failed publish: the caller decides

The library never decides what a failed publish means for the update. It returns the failure, logs it, runs the caller's handler if there is one, and stops. The docs show the common choices:

- **Log and carry on:** a decorator over the repository commits the update, publishes, and only logs a failure. Simple, but consumers can miss changes.
- **The message is part of the update:** publish inside the unit of work and roll back when publishing fails, so a failed message means a failed update. This is Chris's own view, offered as a pattern, not a default.
- **Outbox:** write the event in the same transaction as the update and publish it afterwards. The strongest guarantee, and it couples to persistence, so it stays outside this library.

Two things make the second pattern honest. First, NATS core gives no server receipt, so "published" there only means the client took it; a caller who rolls back on failure should set a confirmation level that waits for the server (a round trip after publish, or a JetStream publish acknowledgement, which is the server confirming receipt, not a consumer ack). Second, because consumers fetch fresh data, publishing before commit is mostly safe: if the commit then fails, consumers fetch and find nothing changed. A create or delete that never committed is the exception, since the fetch finds no entity.

```csharp
// The message is part of the update: one Result pipeline, rollback on any failure.
Result<Unit> saved = await repository.SaveAsync(invoice, ct)          // Task<Result<Invoice>>
    .BindAsync(i => publisher.PublishAsync(Changes.Update(i), ct));
if (saved.IsFailure)
{
    await unitOfWork.RollbackAsync(ct);
}
```

stand-sure-functional has TapError on Result but no TapAsync or TapErrorAsync on Task of Result yet, so the rollback is a plain if. Exercising the library is meant to surface gaps like this one; it's a candidate addition there.

## Topics

A pure Topics.For maps an event to a dot-separated NATS or AMQP subject in the same order as the CloudEvents subject: entity type, verb, entity id, then tenant. The CloudEvents subject itself can't serve, because NATS wildcards only match whole dot-separated tokens, so a pattern like Invoice:delete:\* isn't possible. The topic starts with the fixed standsure.eventually, and each of the four parts after it is exactly one token, percent-encoded where needed, so every wildcard pattern has a fixed shape.

```text
standsure.eventually.{entitytype}.{action}.{entityid}.{tenant}
standsure.eventually.invoice.update.42.t1
standsure.eventually.StandSure%2EBilling%2EInvoice.update.42.t1    entity type StandSure.Billing.Invoice
standsure.eventually.user.update.chris@example%2Ecom._              hypothetical id chris@example.com, no tenant
```

Without encoding, a dotted entity type or id adds tokens, so the verb and tenant shift position and fixed-shape patterns such as the every-delete one below miss the event; with dots in two parts, different events can even produce the same topic. Per the NATS docs, a subject token may hold any Unicode character except null, space, . \* and >; the recommended set is letters, digits, - and \_, with at most about 16 tokens and 256 characters. % is allowed but outside the recommended set.

NATS wildcards (`*` for one token, `>` for the rest) and AMQP topic-exchange patterns (`*` and `#`) both filter on it. A matching pure filter builder, Topics.Filter, turns selections into patterns. Every pattern has the same six-token shape, with `*` for each part left unselected, so the same string works on NATS and on an AMQP topic exchange: `standsure.eventually.invoice.*.*.*` for every invoice change, `standsure.eventually.*.delete.*.*` for every delete of any entity type, `standsure.eventually.invoice.*.42.*` for every change to invoice 42, `standsure.eventually.*.*.*.t1` for everything in tenant t1, and `standsure.eventually.*.*.*._` for entities with no tenant. Selected parts are encoded exactly as in the topic.

Topics.Parse reverses Topics.For, so a subscriber can recover the parts of a topic; a bad shape, an unknown verb or a malformed token comes back as Validation `topic.invalid` with a child per problem.

## DI

```csharp
services.AddEventually(o =>
        {
            o.Source = new Uri("urn:example:billing");
            o.OnUndelivered = (undelivered, ct) => deadLetters.WriteAsync(undelivered, ct); // optional
        })
        .UseNats(o => o with { Url = "nats://localhost:4222" }); // NatsOpts is an immutable record
```

Options are validated at startup (ValidateOnStart, run by the host): Source is required, MaxDataBytes must be positive, and exactly one IEventTransport must be registered, so zero or two fail before the first publish. UseInMemory() serves tests and samples. Publisher, subscriber and transport are singletons; TimeProvider defaults to TimeProvider.System unless the app registers its own, and logging falls back to a null logger when the app registers none. A transport adapter registers itself through EventuallyBuilder.Services.

## Projects

- src/StandSure.Eventually: types, pure functions, ports, publisher, subscriber, DI.
- InMemoryTransport lives in src/StandSure.Eventually; the abstract contract suite is shared test source in tests/Contract, compiled into each adapter's test project.
- src/StandSure.Eventually.Nats: NATS core adapter (NatsTransport, UseNats), with tests/StandSure.Eventually.Nats.Tests.
- src/StandSure.Eventually.RabbitMq: RabbitMQ adapter over AMQP 0-9-1 on RabbitMQ.Client (RabbitMqTransport, UseRabbitMq), with tests/StandSure.Eventually.RabbitMq.Tests. Named for RabbitMQ rather than AMQP because AMQP 0-9-1 topic exchanges are RabbitMQ's model; an AMQP 1.0 broker (Azure Service Bus, ActiveMQ) would need its own adapter. RabbitMQ 4.0 and later also speak AMQP 1.0 natively and recommend it for new apps, so 1.0 is the target for this adapter; it stays on 0-9-1 until a 1.0 client passes the license check (RabbitMQ.AMQP.Client 1.5.0 is listed as Apache-2.0 AND MPL-2.0). Azure Service Bus gets its own later adapter (decided Dec 3): it speaks AMQP 1.0 but has no wildcard routing, filtering instead with SQL or correlation rules on subscriptions created through its admin API, which open question 7 covers. One durable topic exchange, standsure.eventually, declared idempotently whenever the publisher or a subscriber opens a channel; no per-topic provisioning. An unnamed subscription gets a server-named exclusive auto-delete queue bound with the filter (`>` becomes `#`); a named one shares a non-exclusive auto-delete queue named standsure.eventually.{name}.{first 16 hex of SHA-256 of the validated filter} (open question 8), declared with x-expires of one minute, because auto-delete only applies once a queue has had a consumer and a shared queue whose first subscribe failed after declaring it would otherwise collect messages indefinitely. If the broker deletes a shared queue between declare and consume (its last consumer just left), the consume's NOT_FOUND returns Unavailable; nothing throws but OperationCanceledException. Publishes are transient, unmandatory and unconfirmed, matching at-most-once.
- benchmarks/StandSure.Eventually.Benchmarks: the SC-003 publish benchmark (BenchmarkDotNet, in-process), run locally against a NATS server; CI only compiles it.
- tests/ per project, docs/llm-api-summary.md for agents, CLAUDE.md with the consumer block.

## Risks

- **Audit vs no-ack:** an audit log fed by at-most-once events can have gaps. Decide whether audit gets a durable path.
- **Mutation and publish aren't atomic:** a crash between commit and publish loses the event. The outbox pattern fixes that but couples the library to persistence (open question 5).
- **NATS tests need a server:** the NATS contract tests are tagged Category=Integration and run locally against a NATS server; GitHub CI filters them out (`--filter-not-trait Category=Integration`), because tests that talk to anything real stay out of CI. The adapter's other tests need no server and run in CI.
- **Feed auth:** consuming StandSure.Functional from GitHub Packages needs a read token in CI and locally.

