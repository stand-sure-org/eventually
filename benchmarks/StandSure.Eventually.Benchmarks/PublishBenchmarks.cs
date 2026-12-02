using System;
using System.Threading;
using System.Threading.Tasks;

using BenchmarkDotNet.Attributes;

using Microsoft.Extensions.Logging.Abstractions;

using NATS.Client.Core;

using StandSure.Eventually.Nats;

namespace StandSure.Eventually.Benchmarks;

/// <summary>
/// SC-003: publishing to an unsubscribed NATS subject should cost within a small constant of building and serializing
/// the envelope. The baseline does exactly the work <see cref="ChangePublisher.PublishAsync"/> does before it calls
/// the transport, so the ratio column is the cost the transport adds.
/// </summary>
/// <remarks>
/// Runs in-process so BenchmarkDotNet doesn't generate and restore a project of its own. The NATS URL comes from
/// EVENTUALLY_NATS_URL (default nats://localhost:4222). Nothing subscribes to the subject while this runs.
/// </remarks>
[InProcess]
[MemoryDiagnoser]
public class PublishBenchmarks
{
    private static readonly Uri Source = new("urn:example:billing");

    private readonly EntityChange change =
        new("StandSure.Billing.Invoice", "42", ChangeVerb.Update, Tenant.Of("t1"), default);

    private readonly EventuallyOptions options = new() { Source = Source };

    private NatsTransport? nats;
    private ChangePublisher? natsPublisher;
    private ChangePublisher? inMemoryPublisher;

    /// <summary>Connects to NATS before measuring, so the connect isn't counted.</summary>
    [GlobalSetup]
    public async Task SetupAsync()
    {
        var url = Environment.GetEnvironmentVariable("EVENTUALLY_NATS_URL") ?? "nats://localhost:4222";

        this.nats = new NatsTransport(NatsOpts.Default with { Url = url });
        this.natsPublisher = new ChangePublisher(this.nats, this.options, TimeProvider.System, NullLogger<ChangePublisher>.Instance);
        this.inMemoryPublisher = new ChangePublisher(new InMemoryTransport(), this.options, TimeProvider.System, NullLogger<ChangePublisher>.Instance);

        // The first publish connects; a failure here means no server, so stop rather than measure failures.
        var first = await this.natsPublisher.PublishAsync(this.change, CancellationToken.None).ConfigureAwait(false);
        first.Match<Unit>(
            onFailure: e => throw new InvalidOperationException($"NATS isn't reachable at {url}: {e.Code} {e.Message}"),
            onSuccess: u => u);
    }

    /// <summary>Closes the NATS connection.</summary>
    [GlobalCleanup]
    public async Task CleanupAsync()
    {
        if (this.nats is not null)
        {
            await this.nats.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Builds the event and serializes the envelope, as the publisher does, without sending.</summary>
    [Benchmark(Baseline = true)]
    public Result<TransportMessage> BuildAndSerialize()
    {
        var now = TimeProvider.System.GetUtcNow();
        var context = new EventContext(Source, now, Guid.CreateVersion7(now)) { MaxDataBytes = this.options.MaxDataBytes };

        return ChangeEvents.Create(this.change, context).Bind(TransportMessage.For);
    }

    /// <summary>The whole publish through <see cref="NatsTransport"/> to a subject nobody subscribes to.</summary>
    [Benchmark]
    public Task<Result<Unit>> PublishToUnsubscribedNatsSubject() =>
        this.natsPublisher!.PublishAsync(this.change, CancellationToken.None);

    /// <summary>For reference: the whole publish through the in-memory transport with no subscribers.</summary>
    [Benchmark]
    public Task<Result<Unit>> PublishInMemoryNoSubscribers() =>
        this.inMemoryPublisher!.PublishAsync(this.change, CancellationToken.None);
}
