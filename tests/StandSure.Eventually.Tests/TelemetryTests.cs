using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AwesomeAssertions;

using Xunit;

using static StandSure.Eventually.Tests.Fixtures;
using static StandSure.Eventually.Tests.Publishing;

namespace StandSure.Eventually.Tests;

// T022. Listeners see every test in the process, so each test uses its own entity type or topic and looks only at
// spans and measurements carrying it.
public sealed class TelemetryTests : IDisposable
{
    private const string SourceName = "StandSure.Eventually";

    private const string Publish = "eventually.publish";

    private const string Process = "eventually.process";

    private readonly ActivityListener activityListener;
    private readonly MeterListener meterListener = new();
    private readonly ConcurrentQueue<Activity> spans = new();
    private readonly ConcurrentQueue<Measurement> measurements = new();

    public TelemetryTests()
    {
        this.activityListener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = a => this.spans.Enqueue(a),
        };
        ActivitySource.AddActivityListener(this.activityListener);

        this.meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == SourceName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        this.meterListener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            var copy = new Dictionary<string, object?>();
            foreach (var tag in tags)
            {
                copy[tag.Key] = tag.Value;
            }

            this.measurements.Enqueue(new Measurement(instrument.Name, value, copy));
        });
        this.meterListener.Start();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        this.meterListener.Dispose();
        this.activityListener.Dispose();
    }

    [Fact]
    public async Task Publish_Success_RecordsProducerSpanAndCountsPublished()
    {
        const string entityType = "Telemetry.Published";

        Ok(await Publisher(new InMemoryTransport()).PublishAsync(Change(entityType: entityType), Ct));

        var span = this.Spans(Publish, entityType).Should().ContainSingle().Subject;
        span.Kind.Should().Be(ActivityKind.Producer);
        span.Status.Should().Be(ActivityStatusCode.Unset);
        span.GetTagItem("cloudevents.event_type").Should().Be("standsure.eventually");
        span.GetTagItem("cloudevents.event_spec_version").Should().Be("1.0");
        span.GetTagItem("cloudevents.event_source").Should().Be(Source.OriginalString);
        span.GetTagItem("cloudevents.event_subject").Should().Be($"{entityType}:update:42");
        span.GetTagItem("cloudevents.event_id").Should().BeOfType<string>().Which.Should().NotBeEmpty();
        span.GetTagItem("messaging.destination.name").Should().Be("standsure.eventually.Telemetry%2EPublished.update.42.t1");
        span.GetTagItem("eventually.action").Should().Be("update");

        var published = this.Measured("eventually.published", entityType).Should().ContainSingle().Subject;
        published.Value.Should().Be(1);
        published.Tags["eventually.action"].Should().Be("update");
        this.Measured("eventually.publish.failures", entityType).Should().BeEmpty();
    }

    [Fact]
    public async Task Publish_TransportFails_CountsFailureAndMarksSpan()
    {
        const string entityType = "Telemetry.Undelivered";

        Failed(await Publisher(ScriptedTransport.Failing(Down)).PublishAsync(Change(entityType: entityType), Ct));

        var span = this.Spans(Publish, entityType).Should().ContainSingle().Subject;
        span.Status.Should().Be(ActivityStatusCode.Error);
        span.StatusDescription.Should().Be("test.backend.down");
        span.GetTagItem("error.kind").Should().Be("Unavailable");
        span.GetTagItem("cloudevents.event_id").Should().NotBeNull("the event was built before the send failed");

        var failure = this.Measured("eventually.publish.failures", entityType).Should().ContainSingle().Subject;
        failure.Tags["error.kind"].Should().Be("Unavailable");
        failure.Tags["error.code"].Should().Be("test.backend.down");
        this.Measured("eventually.published", entityType).Should().BeEmpty();
    }

    [Fact]
    public async Task Publish_InvalidChange_CountsValidationFailure()
    {
        // A colon makes the entity type invalid (FR-004), so no event is built and nothing is sent.
        const string entityType = "Telemetry:Invalid";

        Failed(await Publisher(new InMemoryTransport()).PublishAsync(Change(entityType: entityType), Ct));

        var span = this.Spans(Publish, entityType).Should().ContainSingle().Subject;
        span.Status.Should().Be(ActivityStatusCode.Error);
        span.GetTagItem("error.kind").Should().Be("Validation");
        span.GetTagItem("cloudevents.event_id").Should().BeNull();

        this.Measured("eventually.publish.failures", entityType).Should().ContainSingle()
            .Which.Tags["error.kind"].Should().Be("Validation");
    }

    [Fact]
    public async Task Receive_HandlerCompletes_RecordsConsumerSpanAndCountsReceived()
    {
        const string entityType = "Telemetry.Received";
        var transport = new InMemoryTransport();
        var subscriber = new ChangeSubscriber(transport, new RecordingLogger<ChangeSubscriber>());
        Ok(await subscriber.SubscribeAsync(Ok(Topics.Filter(entityType: entityType)), (_, _) => Task.CompletedTask, Ct));

        Ok(await Publisher(transport).PublishAsync(Change(entityType: entityType, verb: ChangeVerb.Create), Ct));

        var publish = this.Spans(Publish, entityType).Should().ContainSingle().Subject;
        var process = this.Spans(Process, entityType).Should().ContainSingle().Subject;
        process.Kind.Should().Be(ActivityKind.Consumer);
        process.Status.Should().Be(ActivityStatusCode.Unset);
        process.GetTagItem("cloudevents.event_id").Should().Be(publish.GetTagItem("cloudevents.event_id"));
        process.GetTagItem("messaging.destination.name").Should().Be(publish.GetTagItem("messaging.destination.name"));

        this.Measured("eventually.received", entityType).Should().ContainSingle()
            .Which.Tags["eventually.action"].Should().Be("create");
        this.Measured("eventually.dropped", entityType).Should().BeEmpty();
    }

    [Fact]
    public async Task Receive_HandlerThrows_CountsDroppedAndRecordsException()
    {
        const string entityType = "Telemetry.HandlerFails";
        var transport = new InMemoryTransport();
        var subscriber = new ChangeSubscriber(transport, new RecordingLogger<ChangeSubscriber>());
        Ok(await subscriber.SubscribeAsync(
            Ok(Topics.Filter(entityType: entityType)),
            (_, _) => throw new InvalidOperationException("handler broke"),
            Ct));

        Ok(await Publisher(transport).PublishAsync(Change(entityType: entityType), Ct));

        var process = this.Spans(Process, entityType).Should().ContainSingle().Subject;
        process.Status.Should().Be(ActivityStatusCode.Error);
        process.GetTagItem("eventually.drop.reason").Should().Be("handler_failed");
        process.GetTagItem("error.type").Should().Be("System.InvalidOperationException");
        process.Events.Should().Contain(e => e.Name == "exception");

        var dropped = this.Measured("eventually.dropped", entityType).Should().ContainSingle().Subject;
        dropped.Tags["eventually.drop.reason"].Should().Be("handler_failed");
        dropped.Tags["error.type"].Should().Be("System.InvalidOperationException");
        this.Measured("eventually.received", entityType).Should().BeEmpty();
    }

    [Fact]
    public async Task Receive_InvalidMessage_CountsDroppedAndMarksSpan()
    {
        const string topic = "standsure.eventually.Telemetry%2EInvalidMessage.update.1._";
        var transport = new InMemoryTransport();
        var subscriber = new ChangeSubscriber(transport, new RecordingLogger<ChangeSubscriber>());
        Ok(await subscriber.SubscribeAsync(topic, (_, _) => Task.CompletedTask, Ct));

        Ok(await transport.SendAsync(new TransportMessage(topic, Utf8("not json")), Ct));

        var process = this.spans.Where(a => a.OperationName == Process
                && Equals(a.GetTagItem("messaging.destination.name"), topic))
            .Should().ContainSingle().Subject;
        process.Status.Should().Be(ActivityStatusCode.Error);
        process.GetTagItem("eventually.drop.reason").Should().Be("invalid");
        process.GetTagItem("cloudevents.event_id").Should().BeNull();

        // A dropped invalid message has no entity type to tell tests apart, and topics never go on a counter.
        this.measurements.Should().Contain(m => m.Instrument == "eventually.dropped"
            && Equals(m.Tags["eventually.drop.reason"], "invalid")
            && m.Tags.ContainsKey("error.code"));
    }

    private IEnumerable<Activity> Spans(string name, string entityType) =>
        this.spans.Where(a => a.OperationName == name && Equals(a.GetTagItem("eventually.entity_type"), entityType));

    private IEnumerable<Measurement> Measured(string instrument, string entityType) =>
        this.measurements.Where(m => m.Instrument == instrument
            && m.Tags.TryGetValue("eventually.entity_type", out var value) && Equals(value, entityType));

    private sealed record Measurement(string Instrument, long Value, IReadOnlyDictionary<string, object?> Tags);
}
