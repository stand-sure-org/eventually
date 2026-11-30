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
            return Invalid(problems);
        }

        return ChangeVerbs.ToToken(change.Verb).Map(token => Build(change, context, token));
    }

    internal static Result<ChangeEvent> Invalid(List<Error> problems) =>
        Result.Failure<ChangeEvent>(Error.Validation("event.invalid", "The event has errors.", problems));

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

        if (change.Data.Match(onNone: () => 0, onSome: DataBytes) > context.MaxDataBytes)
        {
            yield return Error.Validation("event.data.too_large", $"The audit data is over {context.MaxDataBytes} bytes.");
        }
    }

    private static int DataBytes(JsonElement data) => Encoding.UTF8.GetByteCount(data.GetRawText());
}
