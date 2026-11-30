namespace StandSure.Eventually;

/// <summary>The four parts of a topic after the fixed <c>standsure.eventually</c> root, decoded.</summary>
public sealed record TopicParts(string EntityType, ChangeVerb Action, string EntityId, Tenant Tenant);
