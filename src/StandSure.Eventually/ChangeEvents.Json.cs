using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace StandSure.Eventually;

/// <summary>CloudEvents structured JSON.</summary>
public static partial class ChangeEvents
{
    private static readonly JsonDocumentOptions ReadOptions = new() { AllowDuplicateProperties = false };

    /// <summary>
    /// The event as CloudEvents structured JSON (<see cref="ChangeEvent.MediaType"/>), UTF-8 with no byte order mark.
    /// An event that <see cref="FromJson"/> would refuse is Validation <c>event.invalid</c>.
    /// </summary>
    public static Result<ReadOnlyMemory<byte>> ToJson(ChangeEvent e)
    {
        var problems = Check(e);
        if (problems.Count > 0)
        {
            return Invalid<ReadOnlyMemory<byte>>(problems);
        }

        return ChangeVerbs.ToToken(e.Action).Map(action => Write(e, action));
    }

    /// <summary>
    /// Reads CloudEvents structured JSON. Never throws: problems come back as one Validation error <c>event.invalid</c>
    /// with a child per problem. A null-valued optional attribute reads as unset. Unknown extensions are ignored.
    /// </summary>
    public static Result<ChangeEvent> FromJson(ReadOnlyMemory<byte> json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, ReadOptions);
            return Read(document.RootElement);
        }
        catch (JsonException)
        {
            return Malformed();
        }
        catch (InvalidOperationException)
        {
            return Malformed();
        }
    }

    private static ReadOnlyMemory<byte> Write(ChangeEvent e, string action)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("specversion", ChangeEvent.SpecVersion);
            writer.WriteString("id", e.Id);
            writer.WriteString("source", e.Source.OriginalString);
            writer.WriteString("type", ChangeEvent.Type);
            writer.WriteString("subject", e.Subject);
            writer.WriteString("time", FormatTime(e.Time));
            writer.WriteString("entitytype", e.EntityType);
            writer.WriteString("entityid", e.EntityId);
            writer.WriteString("action", action);
            _ = e.TenantId.Match(
                onNone: () => false,
                onSome: tenant =>
                {
                    writer.WriteString("tenantid", tenant);
                    return true;
                });
            _ = e.Data.Match(
                onNone: () => false,
                onSome: data =>
                {
                    writer.WriteString("datacontenttype", ChangeEvent.DataContentType);
                    writer.WritePropertyName("data");
                    data.WriteTo(writer);
                    return true;
                });
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static string FormatTime(DateTimeOffset time) =>
        time.ToUniversalTime().ToString("yyyy'-'MM'-'dd'T'HH':'mm':'ss.FFFFFFFzzz", CultureInfo.InvariantCulture);

    private static Result<ChangeEvent> Read(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return Invalid<ChangeEvent>([Error.Validation("event.json.not_object", "A structured CloudEvent is a JSON object.")]);
        }

        List<Error> problems = [];

        if (ReadString(root, "specversion", problems, out var specVersion))
        {
            if (specVersion is null)
            {
                problems.Add(Error.Validation("event.specversion.required", "The specversion is required."));
            }
            else if (specVersion != ChangeEvent.SpecVersion)
            {
                problems.Add(Error.Validation("event.specversion.unsupported", $"Only specversion {ChangeEvent.SpecVersion} is supported."));
            }
        }

        var id = Required(root, "id", "event.id.required", "The id is required.", problems);

        Uri? source = null;
        if (Required(root, "source", "event.source.required", "The source is required.", problems) is { } sourceText)
        {
            if (Uri.TryCreate(sourceText, UriKind.RelativeOrAbsolute, out var uri))
            {
                source = uri;
            }
            else
            {
                problems.Add(Error.Validation("event.source.invalid", "The source is not a URI reference."));
            }
        }

        if (Required(root, "type", "event.type.required", "The type is required.", problems) is { } type
            && type != ChangeEvent.Type)
        {
            problems.Add(Error.Validation("event.type.unexpected", $"The type must be {ChangeEvent.Type}."));
        }

        var subject = Required(root, "subject", "event.subject.required", "The subject is required.", problems);
        var time = ReadTime(root, problems);
        var entityType = Checked(root, "entitytype", Rules.EntityType, problems);
        var entityId = Checked(root, "entityid", Rules.EntityId, problems);
        var action = ReadAction(root, problems);

        Option<string> tenantId = default;
        if (ReadString(root, "tenantid", problems, out var tenantText) && tenantText is not null)
        {
            if (Rules.TenantId(tenantText) is { } tenantProblem)
            {
                problems.Add(tenantProblem);
            }
            else
            {
                tenantId = Option.Some(tenantText);
            }
        }

        if (ReadString(root, "datacontenttype", problems, out var contentType)
            && contentType is not null
            && !IsJson(contentType))
        {
            problems.Add(Error.Validation("event.data_content_type.unsupported", $"Only {ChangeEvent.DataContentType} data is supported."));
        }

        if (root.TryGetProperty("data_base64", out var base64) && base64.ValueKind != JsonValueKind.Null)
        {
            problems.Add(Error.Validation("event.data_base64.unsupported", "Binary data is not supported."));
        }

        Option<JsonElement> data = root.TryGetProperty("data", out var dataElement) ? Option.Some(dataElement.Clone()) : default;

        if (!Rules.IsValidText(id)
            || !Rules.IsValidText(subject)
            || !Rules.IsValidText(entityType)
            || !Rules.IsValidText(entityId)
            || !Rules.IsValidText(tenantText))
        {
            problems.Add(Rules.InvalidText());
        }

        if (subject is not null && entityType is not null && entityId is not null && action is { } verb
            && ChangeVerbs.ToToken(verb).Match<string?>(onFailure: _ => null, onSuccess: token => token) is { } actionToken
            && !string.Equals(subject, SubjectFor(entityType, actionToken, entityId), StringComparison.Ordinal))
        {
            problems.Add(Error.Validation("event.subject.mismatch", "The subject must be {entitytype}:{action}:{entityid}."));
        }

        if (problems.Count > 0 || id is null || source is null || subject is null || time is null
            || entityType is null || entityId is null || action is null)
        {
            return Invalid<ChangeEvent>(problems);
        }

        return new ChangeEvent(id, source, subject, time.Value, entityType, entityId, action.Value, tenantId, data);
    }

    /// <summary>
    /// Reads an optional string attribute: false when it has the wrong JSON kind (reported here), else true with the
    /// value, or null when it is missing or JSON null.
    /// </summary>
    private static bool ReadString(JsonElement root, string name, List<Error> problems, out string? value)
    {
        value = null;
        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            problems.Add(Error.Validation("event.attribute.not_string", $"The {name} attribute must be a string."));
            return false;
        }

        value = element.GetString();
        return true;
    }

    private static string? Required(JsonElement root, string name, string code, string message, List<Error> problems)
    {
        if (!ReadString(root, name, problems, out var value))
        {
            return null;
        }

        if (string.IsNullOrEmpty(value))
        {
            problems.Add(Error.Validation(code, message));
            return null;
        }

        return value;
    }

    private static string? Checked(JsonElement root, string name, Func<string, Error?> rule, List<Error> problems)
    {
        if (!ReadString(root, name, problems, out var value))
        {
            return null;
        }

        if (rule(value ?? string.Empty) is { } problem)
        {
            problems.Add(problem);
            return null;
        }

        return value;
    }

    private static DateTimeOffset? ReadTime(JsonElement root, List<Error> problems)
    {
        if (Required(root, "time", "event.time.required", "The time is required.", problems) is not { } text)
        {
            return null;
        }

        if (HasOffset(text) && root.GetProperty("time").TryGetDateTimeOffset(out var time))
        {
            return time.ToUniversalTime();
        }

        problems.Add(Error.Validation("event.time.invalid", "The time must be an RFC 3339 timestamp with an offset."));
        return null;
    }

    private static bool HasOffset(string text) =>
        text.EndsWith('Z')
        || text.EndsWith('z')
        || (text.Length >= 6 && (text[^6] == '+' || text[^6] == '-') && text[^3] == ':');

    private static ChangeVerb? ReadAction(JsonElement root, List<Error> problems)
    {
        if (!ReadString(root, "action", problems, out var token))
        {
            return null;
        }

        if (string.IsNullOrEmpty(token))
        {
            problems.Add(Error.Validation("event.verb.required", "The action is required."));
            return null;
        }

        return ChangeVerbs.FromToken(token).Match<ChangeVerb?>(
            onFailure: error =>
            {
                problems.Add(error);
                return null;
            },
            onSuccess: verb => verb);
    }

    private static bool IsJson(string contentType)
    {
        var semicolon = contentType.IndexOf(';', StringComparison.Ordinal);
        var mediaType = (semicolon < 0 ? contentType : contentType[..semicolon]).Trim();
        return string.Equals(mediaType, ChangeEvent.DataContentType, StringComparison.OrdinalIgnoreCase);
    }

    private static Result<ChangeEvent> Malformed() =>
        Invalid<ChangeEvent>([Error.Validation("event.json.malformed", "The message is not well-formed UTF-8 JSON.")]);
}
