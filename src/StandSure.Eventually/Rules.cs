using System;

namespace StandSure.Eventually;

/// <summary>The field rules shared by event creation, parsing and topic filters. Each returns the problem, or null.</summary>
internal static class Rules
{
    internal static Error? EntityType(string value) =>
        string.IsNullOrWhiteSpace(value)
            ? Error.Validation("event.entity_type.required", "The entity type is required.")
            : value.Contains(':', StringComparison.Ordinal)
                ? Error.Validation("event.entity_type.colon", "The entity type can't contain a colon.")
                : null;

    internal static Error? EntityId(string value) =>
        string.IsNullOrWhiteSpace(value)
            ? Error.Validation("event.entity_id.required", "The entity id is required.")
            : null;

    internal static Error? TenantId(string value) =>
        string.IsNullOrWhiteSpace(value)
            ? Error.Validation("event.tenant_id.required", "A tenant's id is required; use Tenant.None for no tenant.")
            : null;
}
