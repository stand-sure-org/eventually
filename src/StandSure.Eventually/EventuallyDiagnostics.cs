using System;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace StandSure.Eventually;

/// <summary>BCL-only telemetry: one <see cref="ActivitySource"/> and one <see cref="Meter"/>, both named StandSure.Eventually.</summary>
/// <remarks>
/// <para>Two spans. <c>eventually.publish</c> (Producer) covers one publish; <c>eventually.process</c> (Consumer) covers one
/// message handed to the subscriber. Both carry the OpenTelemetry CloudEvents attributes (<c>cloudevents.event_id</c>,
/// <c>_source</c>, <c>_spec_version</c>, <c>_type</c>, <c>_subject</c>) once the event exists, plus
/// <c>messaging.destination.name</c> (the topic), <c>eventually.entity_type</c> and <c>eventually.action</c>. A failure
/// sets the span's status to Error.</para>
/// <para>Four counters, tagged with <c>eventually.entity_type</c> and <c>eventually.action</c> where the event is known:</para>
/// <list type="bullet">
/// <item><c>eventually.published</c>: the transport took the event.</item>
/// <item><c>eventually.publish.failures</c>: a publish returned a failure; also tagged <c>error.kind</c> and <c>error.code</c>.</item>
/// <item><c>eventually.received</c>: a handler completed.</item>
/// <item><c>eventually.dropped</c>: the subscriber dropped a message; tagged <c>eventually.drop.reason</c>, which is
/// <c>invalid</c> (not a valid event, with <c>error.kind</c> and <c>error.code</c>) or <c>handler_failed</c> (with
/// <c>error.type</c>, the exception's type).</item>
/// </list>
/// <para>Ids, tenants, topics and data never go on a counter, so the series stay few.</para>
/// </remarks>
internal static class EventuallyDiagnostics
{
    internal const string Name = "StandSure.Eventually";

    internal const string PublishActivityName = "eventually.publish";

    internal const string ProcessActivityName = "eventually.process";

    internal const string EntityTypeTag = "eventually.entity_type";

    internal const string ActionTag = "eventually.action";

    internal const string DropReasonTag = "eventually.drop.reason";

    internal const string DestinationTag = "messaging.destination.name";

    internal const string Invalid = "invalid";

    internal const string HandlerFailed = "handler_failed";

    private const string UnknownAction = "unknown";

    private static readonly ActivitySource Source = new(Name);

    private static readonly Meter Meter = new(Name);

    private static readonly Counter<long> PublishedCounter = Meter.CreateCounter<long>(
        "eventually.published",
        unit: "{event}",
        description: "Events the transport took.");

    private static readonly Counter<long> PublishFailuresCounter = Meter.CreateCounter<long>(
        "eventually.publish.failures",
        unit: "{event}",
        description: "Publishes that returned a failure: the change was invalid, or the transport didn't take the event.");

    private static readonly Counter<long> ReceivedCounter = Meter.CreateCounter<long>(
        "eventually.received",
        unit: "{event}",
        description: "Events whose handler completed.");

    private static readonly Counter<long> DroppedCounter = Meter.CreateCounter<long>(
        "eventually.dropped",
        unit: "{message}",
        description: "Messages the subscriber dropped: not a valid event, or the handler threw.");

    /// <summary>Starts the publish span, tagged with what the change says before anything is built.</summary>
    internal static Activity? StartPublish(EntityChange change)
    {
        var activity = Source.StartActivity(PublishActivityName, ActivityKind.Producer);
        if (activity is { IsAllDataRequested: true })
        {
            activity.SetTag(EntityTypeTag, change.EntityType);
            activity.SetTag(ActionTag, Action(change.Verb));
        }

        return activity;
    }

    /// <summary>Starts the process span for one message on <paramref name="topic"/>.</summary>
    internal static Activity? StartProcess(string topic)
    {
        var activity = Source.StartActivity(ProcessActivityName, ActivityKind.Consumer);
        if (activity is { IsAllDataRequested: true })
        {
            activity.SetTag(DestinationTag, topic);
        }

        return activity;
    }

    /// <summary>Adds the event's CloudEvents attributes and topic to a span.</summary>
    internal static void TagEvent(Activity? activity, ChangeEvent e, string topic)
    {
        if (activity is not { IsAllDataRequested: true })
        {
            return;
        }

        activity.SetTag("cloudevents.event_id", e.Id);
        activity.SetTag("cloudevents.event_source", e.Source.OriginalString);
        activity.SetTag("cloudevents.event_spec_version", ChangeEvent.SpecVersion);
        activity.SetTag("cloudevents.event_type", ChangeEvent.Type);
        activity.SetTag("cloudevents.event_subject", e.Subject);
        activity.SetTag(DestinationTag, topic);
        activity.SetTag(EntityTypeTag, e.EntityType);
        activity.SetTag(ActionTag, Action(e.Action));
    }

    /// <summary>Counts a publish's outcome and marks its span when it failed.</summary>
    internal static void RecordPublish(Activity? activity, EntityChange change, Result<Unit> result) =>
        result.Match(
            onFailure: error =>
            {
                if (PublishFailuresCounter.Enabled)
                {
                    PublishFailuresCounter.Add(1, new TagList
                    {
                        { EntityTypeTag, change.EntityType },
                        { ActionTag, Action(change.Verb) },
                        { "error.kind", error.Kind.ToString() },
                        { "error.code", error.Code },
                    });
                }

                MarkFailed(activity, error);
                return Unit.Value;
            },
            onSuccess: _ =>
            {
                if (PublishedCounter.Enabled)
                {
                    PublishedCounter.Add(1, new TagList
                    {
                        { EntityTypeTag, change.EntityType },
                        { ActionTag, Action(change.Verb) },
                    });
                }

                return Unit.Value;
            });

    /// <summary>Counts an event whose handler completed.</summary>
    internal static void RecordReceived(ChangeEvent e)
    {
        if (ReceivedCounter.Enabled)
        {
            ReceivedCounter.Add(1, new TagList
            {
                { EntityTypeTag, e.EntityType },
                { ActionTag, Action(e.Action) },
            });
        }
    }

    /// <summary>Counts a message that wasn't a valid event and marks its span.</summary>
    internal static void RecordInvalid(Activity? activity, Error error)
    {
        if (DroppedCounter.Enabled)
        {
            DroppedCounter.Add(1, new TagList
            {
                { DropReasonTag, Invalid },
                { "error.kind", error.Kind.ToString() },
                { "error.code", error.Code },
            });
        }

        if (activity is { IsAllDataRequested: true })
        {
            activity.SetTag(DropReasonTag, Invalid);
        }

        MarkFailed(activity, error);
    }

    /// <summary>Counts an event whose handler threw and records the exception on its span.</summary>
    internal static void RecordHandlerFailed(Activity? activity, ChangeEvent e, Exception exception)
    {
        var errorType = exception.GetType().FullName ?? exception.GetType().Name;

        if (DroppedCounter.Enabled)
        {
            DroppedCounter.Add(1, new TagList
            {
                { DropReasonTag, HandlerFailed },
                { EntityTypeTag, e.EntityType },
                { ActionTag, Action(e.Action) },
                { "error.type", errorType },
            });
        }

        if (activity is null)
        {
            return;
        }

        if (activity.IsAllDataRequested)
        {
            activity.SetTag(DropReasonTag, HandlerFailed);
            activity.SetTag("error.type", errorType);
            activity.AddException(exception);
        }

        activity.SetStatus(ActivityStatusCode.Error, errorType);
    }

    private static void MarkFailed(Activity? activity, Error error)
    {
        if (activity is null)
        {
            return;
        }

        if (activity.IsAllDataRequested)
        {
            activity.SetTag("error.kind", error.Kind.ToString());
            activity.SetTag("error.code", error.Code);
        }

        activity.SetStatus(ActivityStatusCode.Error, error.Code);
    }

    // A defined verb's token never builds an Error, so tagging adds no failure telemetry of its own.
    private static string Action(ChangeVerb verb) =>
        Enum.IsDefined(verb)
            ? ChangeVerbs.ToToken(verb).Match(onFailure: _ => UnknownAction, onSuccess: token => token)
            : UnknownAction;
}
