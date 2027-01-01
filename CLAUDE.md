# Eventually

A C# library that publishes one uniform CloudEvents 1.0 message for every mutation of persisted data, over a transport chosen by dependency injection (in-memory, NATS, RabbitMQ).

The spec, plan and tasks live in `.specify/features/eventually-core/`. Read them before changing behaviour. Open design questions are in `open-questions.md`; don't settle them in code.

## Working rules

- Spec-kit and TDD: each task lands its failing test first, then the code, then a refactor.
- Prefer pure static methods. Side effects (transport, logging, clock, id generation) stay at the edges behind interfaces.
- Expected failures are values. Use `Result<T>`, `Option<T>` and `Error` from StandSure.Functional; don't write your own result or option types, and don't throw for validation.
- `Match` is failure-first, with named arguments: `result.Match(onFailure: ..., onSuccess: ...)`, `option.Match(onNone: ..., onSome: ...)`.
- The StandSure.Functional API summary is in `docs/standsure-functional.md`.
- Eventually's own API summary is in `docs/llm-api-summary.md`, and `samples/StandSure.Eventually.Samples` shows it end to end. Every span, counter and log is in `docs/observability.md`; update it with `EventuallyDiagnostics`. When the public API changes, update both in the same PR.
- Every PR that isn't a draft gets a Claude code review (`.github/workflows/claude-code-review.yml`, skipped when the repo has no `ANTHROPIC_API_KEY` secret). Its findings are written for an agent to act on: fix the blocking and important ones in the same PR. Comment `@claude` on a PR or issue for an ad hoc run (`claude.yml`, needs `CLAUDE_CODE_OAUTH_TOKEN`).
- Error codes are lowercase dotted, under `event.` (for example `event.entity_type.colon`). Validation failures come back as one `event.invalid` error with a child per problem.
- Warnings are errors, nullable is on, and banned APIs are in `BannedSymbols.txt`.
- The public API is tracked twice, so a breaking change has to be deliberate. The public API analyzer fails the build when a public symbol isn't in `PublicAPI.Shipped.txt` or `PublicAPI.Unshipped.txt` (list new ones with the RS0016 command in `src/Directory.Build.props`). `tests/StandSure.Eventually.ApprovalTests` fails when the public API differs from `PublicApi.verified.txt`; approve an intended change by replacing it with the received file.

## Settled design (Nov 25)

- Wire format: structured JSON, `application/cloudevents+json`.
- `type` is the constant `standsure.eventually`; callers can't change it.
- `subject` is `{entitytype}:{action}:{entityid}`. A colon in the entity type is rejected; ids may contain colons.
- Extension attributes: `entitytype`, `entityid`, `action`, `tenantid` (unset when there is no tenant).
- Verbs are lowercase tokens: none, create, update, patch, archive, delete, purge.
- Topic: `standsure.eventually.{entitytype}.{action}.{entityid}.{tenant}`, each part percent-encoded; no tenant is `_`.
- Consumers fetch fresh data. The optional `data` is for audit only.
- No acks. A failed publish is the caller's call: the library logs at Error and runs an optional `OnUndelivered` handler.

## Build

- .NET 11 SDK (see `global.json`). StandSure.Functional comes from the stand-sure-org GitHub Packages feed, which needs a token with `read:packages`.
- `dotnet test` runs the xUnit v3 tests.
- Tests that talk to a real backend carry `[Trait("Category", "Integration")]` and run locally only; GitHub CI passes `--filter-not-trait Category=Integration`. The NATS contract tests need a NATS server on nats://localhost:4222 (or `EVENTUALLY_NATS_URL`). The RabbitMQ contract tests need a broker on amqp://guest:guest@localhost:5672/ (or `EVENTUALLY_RABBITMQ_URL`), for example `brew services start rabbitmq` or `docker run -p 5672:5672 rabbitmq:4`. Every test project must keep at least one test that runs in CI, since a run with no tests fails.
- The publish benchmark (SC-003) runs locally only, against the same NATS server: `dotnet run -c Release --project benchmarks/StandSure.Eventually.Benchmarks -- --filter '*'`. CI compiles it but never runs it. Results land in `BenchmarkDotNet.Artifacts/` (ignored by git).
- The sample runs in memory with `dotnet run --project samples/StandSure.Eventually.Samples`, or over NATS with `EVENTUALLY_NATS_URL` set; exit code 0 means every step did what it expects. CI compiles it but never runs it.
- CI uses the Oui-DELIVER reusable workflows in `.github/workflows/`.
