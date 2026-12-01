namespace StandSure.Eventually;

/// <summary>The four parts of a topic after the fixed <c>standsure.eventually</c> root, decoded.</summary>
/// <param name="EntityType">The fully qualified entity type name.</param>
/// <param name="Action">What happened.</param>
/// <param name="EntityId">The entity's id.</param>
/// <param name="Tenant">The tenant, or <see cref="Tenant.None"/>.</param>
public sealed record TopicParts(string EntityType, ChangeVerb Action, string EntityId, Tenant Tenant);
