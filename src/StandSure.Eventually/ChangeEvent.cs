using System;
using System.Text.Json;

namespace StandSure.Eventually;

/// <summary>
/// One CloudEvents 1.0 event for one persisted mutation. <see cref="Subject"/> is
/// <c>{entitytype}:{action}:{entityid}</c>; <see cref="EntityType"/>, <see cref="EntityId"/>, <see cref="Action"/> and
/// <see cref="TenantId"/> are the <c>entitytype</c>, <c>entityid</c>, <c>action</c> and <c>tenantid</c> extension attributes.
/// </summary>
/// <param name="Id">The CloudEvents <c>id</c>: a version 7 GUID, so ids sort by time.</param>
/// <param name="Source">The CloudEvents <c>source</c>: the service that made the change.</param>
/// <param name="Subject">The CloudEvents <c>subject</c>: <c>{entitytype}:{action}:{entityid}</c>.</param>
/// <param name="Time">The CloudEvents <c>time</c>, in UTC.</param>
/// <param name="EntityType">The <c>entitytype</c> extension attribute: the fully qualified entity type name.</param>
/// <param name="EntityId">The <c>entityid</c> extension attribute: the entity's id.</param>
/// <param name="Action">The <c>action</c> extension attribute: what happened.</param>
/// <param name="TenantId">The <c>tenantid</c> extension attribute, when the change belongs to a tenant.</param>
/// <param name="Data">The audit data, when the change carries any.</param>
public sealed record ChangeEvent(
    string Id,
    Uri Source,
    string Subject,
    DateTimeOffset Time,
    string EntityType,
    string EntityId,
    ChangeVerb Action,
    Option<string> TenantId,
    Option<JsonElement> Data)
{
    /// <summary>The CloudEvents <c>specversion</c>.</summary>
    public const string SpecVersion = "1.0";

    /// <summary>The CloudEvents <c>type</c> of every event. Also the root of every topic.</summary>
    public const string Type = "standsure.eventually";

    /// <summary>The content type of every message: CloudEvents structured JSON.</summary>
    public const string MediaType = "application/cloudevents+json";

    /// <summary>The <c>datacontenttype</c> of audit data.</summary>
    public const string DataContentType = "application/json";
}
