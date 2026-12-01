namespace StandSure.Eventually;

/// <summary>An event the transport didn't take, with the topic it was for and the transport's error.</summary>
/// <param name="Event">The event that wasn't delivered.</param>
/// <param name="Topic">The topic it was for.</param>
/// <param name="Error">The transport's error.</param>
public sealed record UndeliveredEvent(ChangeEvent Event, string Topic, Error Error);
