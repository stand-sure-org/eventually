namespace StandSure.Eventually;

/// <summary>An event the transport didn't take, with the topic it was for and the transport's error.</summary>
public sealed record UndeliveredEvent(ChangeEvent Event, string Topic, Error Error);
