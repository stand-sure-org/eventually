using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AwesomeAssertions;

using Microsoft.Extensions.Logging;

using Xunit;

using static StandSure.Eventually.Tests.Fixtures;
using static StandSure.Eventually.Tests.Publishing;

namespace StandSure.Eventually.Tests;

// T013, T014, T014a, T014b, T014c, T015
public sealed class PublisherTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Publish_SendsExactlyOneMessageOnTheTopic()
    {
        var transport = new InMemoryTransport();

        Ok(await Publisher(transport).PublishAsync(Change(), Ct));

        var message = transport.Sent.Should().ContainSingle().Subject;
        message.Topic.Should().Be(InvoiceTopic);
        var e = Ok(ChangeEvents.FromJson(message.Body));
        e.Source.Should().Be(Source);
        e.Time.Should().Be(Now);
        e.Subject.Should().Be("StandSure.Billing.Invoice:update:42");
        Guid.Parse(e.Id).Version.Should().Be(7);
    }

    [Fact]
    public async Task Publish_TwoChanges_HaveDistinctIds()
    {
        var transport = new InMemoryTransport();
        var publisher = Publisher(transport);

        Ok(await publisher.PublishAsync(Change(), Ct));
        Ok(await publisher.PublishAsync(Change(), Ct));

        transport.Sent.Select(m => Ok(ChangeEvents.FromJson(m.Body)).Id).Should().OnlyHaveUniqueItems().And.HaveCount(2);
    }

    [Fact]
    public async Task Publish_NoSubscribers_Succeeds()
    {
        Ok(await Publisher(new InMemoryTransport()).PublishAsync(Change(verb: ChangeVerb.None), Ct));
    }

    [Fact]
    public async Task Publish_DataOverTheConfiguredCap_IsTooLarge()
    {
        var options = Options();
        options.MaxDataBytes = 16;

        var error = Failed(await Publisher(new InMemoryTransport(), options: options)
            .PublishAsync(Change(data: Option.Some(Json("\"" + new string('x', 15) + "\""))), Ct));

        error.Errors.Should().ContainSingle(x => x.Code == "event.data.too_large");
    }

    [Fact]
    public async Task Publish_TransportUnavailable_ReturnsThatFailure()
    {
        var error = Failed(await Publisher(ScriptedTransport.Failing(Down)).PublishAsync(Change(), Ct));

        error.Kind.Should().Be(ErrorKind.Unavailable);
        error.Code.Should().Be(Down.Code);
    }

    [Fact]
    public async Task Publish_TransportThrows_IsAFailureNotAnException()
    {
        var error = Failed(await Publisher(ScriptedTransport.Throwing(new InvalidOperationException("boom"))).PublishAsync(Change(), Ct));

        error.Kind.Should().Be(ErrorKind.Unexpected);
    }

    [Fact]
    public async Task Publish_Cancelled_Throws()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var transport = new InMemoryTransport();

        var act = () => Publisher(transport).PublishAsync(Change(), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        transport.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Publish_TransportCancelled_Propagates()
    {
        var act = () => Publisher(ScriptedTransport.Throwing(new OperationCanceledException())).PublishAsync(Change(), Ct);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Publish_TransportFailure_LogsOnceAtErrorWithTheEnvelopeAndNoData()
    {
        var logger = new RecordingLogger<ChangePublisher>();

        _ = await Publisher(ScriptedTransport.Failing(Down), logger)
            .PublishAsync(Change(data: Option.Some(Json("""{"secret":"s3cret"}"""))), Ct);

        var entry = logger.Entries.Should().ContainSingle().Subject;
        entry.Level.Should().Be(LogLevel.Error);
        Guid.TryParse(entry.Fields["CloudEventId"]?.ToString(), out _).Should().BeTrue();
        entry.Fields["CloudEventType"].Should().Be(ChangeEvent.Type);
        entry.Fields["Subject"].Should().Be("StandSure.Billing.Invoice:update:42");
        entry.Fields["Topic"].Should().Be(InvoiceTopic);
        entry.Fields["ErrorKind"]?.ToString().Should().Be(nameof(ErrorKind.Unavailable));
        entry.Fields["ErrorCode"].Should().Be(Down.Code);
        entry.Message.Should().NotContain("s3cret");
        entry.Fields.Values.Select(v => v?.ToString() ?? string.Empty).Should().NotContain(v => v.Contains("s3cret"));
    }

    [Fact]
    public async Task Publish_TransportFailure_RunsTheHandlerOnceAfterTheLogEntry()
    {
        var journal = new List<string>();
        var undelivered = new List<UndeliveredEvent>();
        var options = Options((u, _) =>
        {
            journal.Add("handler");
            undelivered.Add(u);
            return Task.CompletedTask;
        });

        var error = Failed(await Publisher(ScriptedTransport.Failing(Down), new RecordingLogger<ChangePublisher>(journal), options)
            .PublishAsync(Change(), Ct));

        error.Code.Should().Be(Down.Code);
        journal.Should().Equal("log:Error", "handler");
        var u = undelivered.Should().ContainSingle().Subject;
        u.Topic.Should().Be(InvoiceTopic);
        u.Error.Code.Should().Be(Down.Code);
        u.Event.Subject.Should().Be("StandSure.Billing.Invoice:update:42");
    }

    [Fact]
    public async Task Publish_HandlerThrows_IsLoggedAndTheTransportFailureStillReturned()
    {
        var logger = new RecordingLogger<ChangePublisher>();
        var options = Options((_, _) => throw new InvalidOperationException("handler broke"));

        var error = Failed(await Publisher(ScriptedTransport.Failing(Down), logger, options).PublishAsync(Change(), Ct));

        error.Code.Should().Be(Down.Code);
        logger.Entries.Should().HaveCount(2).And.OnlyContain(e => e.Level == LogLevel.Error);
        logger.Entries[1].Exception.Should().BeOfType<InvalidOperationException>();
    }

    [Fact]
    public async Task Publish_Invalid_ReturnsValidationWithoutLoggingSendingOrTheHandler()
    {
        var logger = new RecordingLogger<ChangePublisher>();
        var handled = 0;
        var transport = ScriptedTransport.Failing(Down);
        var options = Options((_, _) =>
        {
            handled++;
            return Task.CompletedTask;
        });

        var error = Failed(await Publisher(transport, logger, options).PublishAsync(Change(entityId: ""), Ct));

        error.Kind.Should().Be(ErrorKind.Validation);
        error.Code.Should().Be("event.invalid");
        logger.Entries.Should().BeEmpty();
        handled.Should().Be(0);
        transport.Sends.Should().Be(0);
    }

    [Fact]
    public void Publisher_WithoutASource_FailsAtStartup()
    {
        var act = () => new ChangePublisher(new InMemoryTransport(), new EventuallyOptions(), new FixedTime(Now), new RecordingLogger<ChangePublisher>());

        act.Should().Throw<InvalidOperationException>();
    }
}
