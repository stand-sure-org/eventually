using System;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Xunit.Sdk;

namespace StandSure.Eventually.Tests;

internal static class Fixtures
{
    internal static readonly Uri Source = new("urn:example:billing");

    internal static readonly DateTimeOffset Now = new(2026, 11, 25, 14, 0, 0, TimeSpan.Zero);

    internal static readonly Guid Id = Guid.Parse("0193b5c2-7d1e-7c3a-9f00-1a2b3c4d5e6f");

    internal static EventContext Context() => new(Source, Now, Id);

    internal static EntityChange Change(
        string entityType = "StandSure.Billing.Invoice",
        string entityId = "42",
        ChangeVerb verb = ChangeVerb.Update,
        Tenant? tenant = null,
        Option<JsonElement> data = default) =>
        new(entityType, entityId, verb, tenant ?? Tenant.Of("t1"), data);

    internal static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    internal static T Ok<T>(Result<T> result) =>
        result.Match<T>(
            onFailure: e => throw new XunitException($"Expected success, got {e.Kind} {e.Code}: {e.Message}"),
            onSuccess: v => v);

    internal static Error Failed<T>(Result<T> result) =>
        result.Match<Error>(
            onFailure: e => e,
            onSuccess: v => throw new XunitException($"Expected failure, got {v}"));

    /// <summary>The fixture event as hand-written CloudEvents JSON, so reader tests don't depend on the writer.</summary>
    internal const string ValidJson =
        """{"specversion":"1.0","id":"0193b5c2-7d1e-7c3a-9f00-1a2b3c4d5e6f","source":"urn:example:billing","type":"standsure.eventually","subject":"StandSure.Billing.Invoice:update:42","time":"2026-11-25T14:00:00+00:00","entitytype":"StandSure.Billing.Invoice","entityid":"42","action":"update","tenantid":"t1"}""";

    internal static ChangeEvent Event(EntityChange change) => Ok(ChangeEvents.Create(change, Context()));

    internal static string TopicOf(string entityType, ChangeVerb verb, string entityId, Tenant tenant) =>
        Ok(Topics.For(Event(Change(entityType: entityType, entityId: entityId, verb: verb, tenant: tenant))));

    internal static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    /// <summary>
    /// <see cref="ValidJson"/> with one attribute changed: <paramref name="rawJson"/> is the new value as JSON
    /// (<c>null</c> for a JSON null), or a C# null to remove the attribute.
    /// </summary>
    internal static byte[] Mutated(string attribute, string? rawJson)
    {
        var json = JsonNode.Parse(ValidJson)!.AsObject();
        if (rawJson is null)
        {
            json.Remove(attribute);
        }
        else
        {
            json[attribute] = JsonNode.Parse(rawJson);
        }

        return Utf8(json.ToJsonString());
    }

    /// <summary>NATS subject matching: <c>*</c> is one token, <c>&gt;</c> the rest.</summary>
    internal static bool Matches(string filter, string topic)
    {
        var f = filter.Split('.');
        var t = topic.Split('.');
        for (var i = 0; i < f.Length; i++)
        {
            if (f[i] == ">")
            {
                return t.Length > i;
            }

            if (i >= t.Length || (f[i] != "*" && f[i] != t[i]))
            {
                return false;
            }
        }

        return f.Length == t.Length;
    }

    /// <summary>Value equality, with audit data compared as JSON rather than by reference.</summary>
    internal static bool Same(ChangeEvent a, ChangeEvent b) =>
        a with { Data = default } == b with { Data = default }
        && a.Data.Match(
            onNone: () => b.Data.IsNone,
            onSome: x => b.Data.Match(onNone: () => false, onSome: y => JsonElement.DeepEquals(x, y)));
}
