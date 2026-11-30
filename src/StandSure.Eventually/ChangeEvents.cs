using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace StandSure.Eventually;

/// <summary>Pure functions over change events.</summary>
public static partial class ChangeEvents
{
    /// <summary>
    /// Builds and validates an event. Every problem is reported at once: one Validation error <c>event.invalid</c>
    /// whose <see cref="Error.Errors"/> hold a child per problem.
    /// </summary>
    public static Result<ChangeEvent> Create(EntityChange change, EventContext context)
    {
        List<Error> problems = [.. Problems(change, context)];
        if (problems.Count > 0)
        {
            return Invalid<ChangeEvent>(problems);
        }

        return ChangeVerbs.ToToken(change.Verb).Map(token => Build(change, context, token));
    }

    internal static Result<T> Invalid<T>(List<Error> problems) =>
        Result.Failure<T>(Error.Validation("event.invalid", "The event has errors.", problems));

    /// <summary>
    /// The problems with an event that may have been built by hand rather than by <see cref="Create"/>, so that nothing
    /// is written or routed that <see cref="FromJson"/> would refuse.
    /// </summary>
    internal static List<Error> Check(ChangeEvent e)
    {
        List<Error> problems = [];
        if (string.IsNullOrEmpty(e.Id))
        {
            problems.Add(Error.Validation("event.id.required", "The id is required."));
        }

        if (string.IsNullOrEmpty(e.Source?.OriginalString))
        {
            problems.Add(Error.Validation("event.source.required", "The source is required."));
        }

        var entityType = Rules.EntityType(e.EntityType);
        if (entityType is not null)
        {
            problems.Add(entityType);
        }

        var entityId = Rules.EntityId(e.EntityId);
        if (entityId is not null)
        {
            problems.Add(entityId);
        }

        var token = ChangeVerbs.ToToken(e.Action).Match<string?>(
            onFailure: error =>
            {
                problems.Add(error);
                return null;
            },
            onSuccess: t => t);

        if (e.TenantId.Match<Error?>(onNone: () => null, onSome: Rules.TenantId) is { } tenant)
        {
            problems.Add(tenant);
        }

        if (e.Data.Match(onNone: () => false, onSome: d => d.ValueKind == JsonValueKind.Undefined))
        {
            problems.Add(Error.Validation("event.data.invalid", "The audit data is an undefined JSON element."));
        }

        if (!Rules.IsValidText(e.Id)
            || !Rules.IsValidText(e.Source?.OriginalString)
            || !Rules.IsValidText(e.Subject)
            || !Rules.IsValidText(e.EntityType)
            || !Rules.IsValidText(e.EntityId)
            || !e.TenantId.Match(onNone: () => true, onSome: Rules.IsValidText))
        {
            problems.Add(Rules.InvalidText());
        }

        if (string.IsNullOrEmpty(e.Subject))
        {
            problems.Add(Error.Validation("event.subject.required", "The subject is required."));
        }
        else if (entityType is null && entityId is null && token is not null
            && !string.Equals(e.Subject, SubjectFor(e.EntityType, token, e.EntityId), StringComparison.Ordinal))
        {
            problems.Add(Error.Validation("event.subject.mismatch", "The subject must be {entitytype}:{action}:{entityid}."));
        }

        return problems;
    }

    internal static string SubjectFor(string entityType, string actionToken, string entityId) =>
        $"{entityType}:{actionToken}:{entityId}";

    private static ChangeEvent Build(EntityChange change, EventContext context, string token) =>
        new(
            Id: context.Id.ToString(),
            Source: context.Source,
            Subject: SubjectFor(change.EntityType, token, change.EntityId),
            Time: context.Now.ToUniversalTime(),
            EntityType: change.EntityType,
            EntityId: change.EntityId,
            Action: change.Verb,
            TenantId: change.Tenant.Id,
            Data: change.Data);

    private static IEnumerable<Error> Problems(EntityChange change, EventContext context)
    {
        if (Rules.EntityType(change.EntityType) is { } entityType)
        {
            yield return entityType;
        }

        if (Rules.EntityId(change.EntityId) is { } entityId)
        {
            yield return entityId;
        }

        if (ChangeVerbs.ToToken(change.Verb).Match<Error?>(onFailure: e => e, onSuccess: _ => null) is { } verb)
        {
            yield return verb;
        }

        if (change.Tenant.Id.Match<Error?>(onNone: () => null, onSome: Rules.TenantId) is { } tenant)
        {
            yield return tenant;
        }

        if (!Rules.IsValidText(change.EntityType)
            || !Rules.IsValidText(change.EntityId)
            || !change.Tenant.Id.Match(onNone: () => true, onSome: Rules.IsValidText))
        {
            yield return Rules.InvalidText();
        }

        if (change.Data.Match(onNone: () => 0, onSome: DataBytes) > context.MaxDataBytes)
        {
            yield return Error.Validation("event.data.too_large", $"The audit data is over {context.MaxDataBytes} bytes.");
        }
    }

    private static int DataBytes(JsonElement data) => Encoding.UTF8.GetByteCount(data.GetRawText());
}
