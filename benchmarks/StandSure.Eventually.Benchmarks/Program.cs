using BenchmarkDotNet.Running;

using StandSure.Eventually.Benchmarks;

// Local only (SC-003, T021). Needs a nats-server; see CLAUDE.md. CI compiles this project but never runs it.
BenchmarkSwitcher.FromAssembly(typeof(PublishBenchmarks).Assembly).Run(args);
