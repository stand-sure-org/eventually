# Eventually core: tasks

Each task is red, green, refactor: the test lands first and fails, then the code.

## Phase 0: setup

- [x] T001 Scaffold: slnx, global.json (11.0.100), Directory.Build.props, Directory.Packages.props, BannedSymbols.txt, nuget.config with nuget.org and the stand-sure-org feed, CLAUDE.md with the consumer block, docs/standsure-functional.md copied from the library.
- [x] T002 CI through Oui-DELIVER's reusable .NET workflows, copied from stand-sure-functional.

## Phase 1: pure core (story 1)

- [x] T003 Test: each ChangeVerb maps to and from its token; an unknown token is Validation event.verb.unknown.
- [x] T004 Test: entity types and ids are any non-empty strings, dots and Unicode included; empty ones fail validation.
- [x] T005 Test: Create builds every attribute, extensions included, from a fixed EntityChange and EventContext.
- [x] T006 Test: several bad fields give one Validation error whose Errors hold every child.
- [x] T007 Test: Tenant.None means no tenantid; Tenant.Of sets it; data over the cap is event.data.too\_large.
- [x] T007a Test: a none change builds like any other, with the context's new id and time; two none events for the same entity have distinct ids and non-decreasing times.
- [x] T008 Implement Create, Tenant and the verb rules to green.

## Phase 2: wire format and topics (stories 1, 2, 6)

- [x] T009 Test: ToJson writes a valid structured CloudEvent (required attributes, extensions, data only when present), and null-valued attributes read back as unset.
- [x] T010 Test: FromJson round trip over generated events; each malformed document gives its own Validation code and never throws.
- [x] T011 Test: Topics.For encodes each part to one token (. \* > # % whitespace), is reversible, uses \_ for no tenant, and encodes a real tenant named \_.
- [x] T011a Test: the filter builder for entity-only, entity-and-id, verb-only and tenant-only selections, each checked against the topics it should and shouldn't match, dotted entity types included.
- [x] T012 Implement to green.
- [x] T012a Test: Create rejects an unpaired UTF-16 surrogate in the entity type, id or tenant as event.text.invalid, since UTF-8 can't carry it; paired surrogates are fine.

## Phase 3: publisher and subscriber (stories 1, 2, 4, 5)

- [x] T013 Test: publish through the in-memory transport with a fixed TimeProvider sends exactly one message on the expected topic.
- [x] T014 Test: a transport failure becomes Unavailable; cancellation propagates; nothing else escapes.
- [x] T014a Test: with no handler, a transport failure writes one log entry at Error with id, type, subject, topic, kind and code, and no data (fake logger).
- [x] T014b Test: a configured OnUndelivered runs once after the log entry with the event, topic and error; a throwing handler is logged at Error and PublishAsync still returns the transport failure.
- [x] T014c Test: a Validation failure is returned without logging or calling the handler.
- [x] T015 Test: publishing to a topic with no subscribers succeeds.
- [x] T016 Test: a throwing handler is counted and not redelivered; a malformed message is dropped and counted.
- [x] T017 Implement publisher, subscriber, undelivered handling and in-memory transport to green.

## Phase 4: DI (story 3)

- [x] T018 Test: AddEventually().UseInMemory() resolves the publisher; no transport or two transports fail at startup.

## Phase 5: NATS (stories 3, 5)

- [x] T019 Extract the abstract contract suite and run it against in-memory. Subscribing became async (SubscribeAsync), since NATS and AMQP register subscriptions over the network.
- [x] T020 NATS adapter passes the same suite against a NATS server, run locally and excluded from GitHub CI (tests that talk to anything real stay out of CI). Adapter written (Dec 1): NatsTransport over NATS core, UseNats, filters checked by Topics.ValidateFilter, and server-free tests that run in CI. Passed Dec 2 on a local nats-server: 29 of 29, 21 of them Integration.
- [x] T021 Benchmark: publish to an unsubscribed subject vs build and serialize. benchmarks/StandSure.Eventually.Benchmarks (BenchmarkDotNet, in-process), local only. Dec 2 on an Apple M5 Max, .NET 11, local nats-server: build and serialize 1.227 us / 7.57 KB; publish over NATS to an unsubscribed subject 1.937 us / 8.27 KB (ratio 1.58, about 0.7 us and 0.7 KB added); in-memory publish 1.659 us (ratio 1.35). SC-003 met.

## Phase 6: finish

- [x] T022 Telemetry: spans and counters, with tests on a listener. Done (Dec 2, PR 8, 6 listener tests green in CI): EventuallyDiagnostics (internal), publish and process spans with CloudEvents attributes, four counters per FR-012 (handler failures count as dropped with reason handler_failed), TelemetryTests on ActivityListener and MeterListener.
- [x] T023 docs/llm-api-summary.md and a sample, so agents reach for the library. Done (Dec 3): the summary in StandSure.Functional's style (API list, task-shaped examples, traps), packed into the NuGet package under docs/; samples/StandSure.Eventually.Samples subscribes, publishes two changes and a bad one, in memory or over NATS (EVENTUALLY_NATS_URL), exit code 0 when all is as expected. CI compiles it and never runs it. CLAUDE.md and README point at both.
- [x] T024 RabbitMQ (AMQP 0-9-1) adapter against the same suite: src/StandSure.Eventually.RabbitMq, contract tests tagged Integration, server-free tests in CI.

## Phase 7: named subscriptions (open question 8)

- [ ] T025 Test: SubscribeAsync with a name that is null, empty, over 100 characters, non-ASCII (for example "é") or holds a character outside A-Z, a-z, 0-9, '-', '_' and '.' fails with one Validation error, subscription_name.invalid, before the transport is called; a 100-character ASCII name passes; with both a bad filter and a bad name, the filter's filter.invalid error comes back. A pure test pins the RabbitMQ queue name for a fixed name and filter.
- [ ] T026 Contract test: two subscribers with the same name and filter receive each event exactly once between them; two with different names, or with no name, each receive every event; the same name with a different filter is a separate group. RabbitMQ (Integration): the name amq.test subscribes successfully; a NOT_FOUND on consume, when a shared queue was deleted between declare and consume, comes back as Unavailable, not an exception.
- [ ] T027 Implement: the SubscribeAsync(filter, name, handler, ct) overload on IChangeSubscriber and ChangeSubscriber, a name parameter on IEventTransport.SubscribeAsync (null for a private subscription), round-robin in InMemoryTransport, NATS queue groups, and a named shared RabbitMQ queue. Doc comments on both overloads say how the default is named. PublicAPI files and the approval snapshot updated.
- [ ] T028 Docs: docs/llm-api-summary.md and the sample show both overloads and when to share a name.
