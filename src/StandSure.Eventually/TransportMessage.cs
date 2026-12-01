using System;

namespace StandSure.Eventually;

/// <summary>One message on the wire: the topic and the event as CloudEvents structured JSON (<see cref="ContentType"/>).</summary>
/// <param name="Topic">The topic the message is sent on.</param>
/// <param name="Body">The event as CloudEvents structured JSON.</param>
public sealed record TransportMessage(string Topic, ReadOnlyMemory<byte> Body)
{
    /// <summary>The content type of every body.</summary>
    public const string ContentType = ChangeEvent.MediaType;

    /// <summary>The message for an event: its topic and its JSON.</summary>
    public static Result<TransportMessage> For(ChangeEvent e) =>
        Topics.For(e).Bind(topic => ChangeEvents.ToJson(e).Map(body => new TransportMessage(topic, body)));
}
