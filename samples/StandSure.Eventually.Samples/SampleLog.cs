using Microsoft.Extensions.Logging;

namespace StandSure.Eventually.Samples;

internal static partial class SampleLog
{
    [LoggerMessage(LogLevel.Information, EventId = 1, EventName = nameof(Starting), Message = "Transport: {Transport}")]
    public static partial void Starting(this ILogger logger, string transport);

    [LoggerMessage(LogLevel.Information, EventId = 2, EventName = nameof(Subscribed), Message = "Subscribed to {Filter}")]
    public static partial void Subscribed(this ILogger logger, string filter);

    [LoggerMessage(LogLevel.Information, EventId = 3, EventName = nameof(Published), Message = "Published {What}")]
    public static partial void Published(this ILogger logger, string what);

    [LoggerMessage(LogLevel.Information, EventId = 4, EventName = nameof(Rejected),
        Message = "Rejected {What}: {Code} ({Problems})")]
    public static partial void Rejected(this ILogger logger, string what, string code, string problems);

    [LoggerMessage(LogLevel.Information, EventId = 5, EventName = nameof(Received),
        Message = "Handler got {Subject} from {Source}; a real handler fetches entity {EntityId} fresh")]
    public static partial void Received(this ILogger logger, string subject, string source, string entityId);

    [LoggerMessage(LogLevel.Warning, EventId = 6, EventName = nameof(Undelivered),
        Message = "Not delivered: event {EventId} on {Topic}, {Code}. A real app records it somewhere durable.")]
    public static partial void Undelivered(this ILogger logger, string eventId, string topic, string code);

    [LoggerMessage(LogLevel.Information, EventId = 7, EventName = nameof(Counts),
        Message = "Subscriber counts: received {Received}, dropped {Dropped}, failed {Failed}")]
    public static partial void Counts(this ILogger logger, long received, long dropped, long failed);

    [LoggerMessage(LogLevel.Error, EventId = 8, EventName = nameof(Unexpected), Message = "Unexpected: {What}")]
    public static partial void Unexpected(this ILogger logger, string what);
}
