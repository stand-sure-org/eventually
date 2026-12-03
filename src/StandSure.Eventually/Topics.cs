using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace StandSure.Eventually;

/// <summary>
/// Topics in the form <c>standsure.eventually.{entitytype}.{action}.{entityid}.{tenant}</c>, and filters over them.
/// Each of the last four parts is exactly one token, so every filter has the same fixed shape on NATS and AMQP.
/// </summary>
public static class Topics
{
    /// <summary>The first two tokens of every topic.</summary>
    public const string Root = ChangeEvent.Type;

    /// <summary>The tenant token for an entity with no tenant. A real tenant named <c>_</c> is <c>%5F</c>.</summary>
    public const string NoTenant = "_";

    /// <summary>The single-token wildcard, the same on NATS and AMQP.</summary>
    public const string AnyToken = "*";

    private const char Separator = '.';

    private const int TokenCount = 6;

    private const int MaxSubscriptionNameLength = 100;

    private const string Specials = ".*>#%";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The topic for an event. An event that wouldn't pass <see cref="ChangeEvents.FromJson"/> is Validation <c>event.invalid</c>.</summary>
    public static Result<string> For(ChangeEvent e)
    {
        var problems = ChangeEvents.Check(e);

        if (problems.Count > 0)
        {
            return ChangeEvents.Invalid<string>(problems);
        }

        return ChangeVerbs.ToToken(e.Action).Map(action =>
            string.Join(
                Separator,
                Root,
                EncodeToken(e.EntityType),
                action,
                EncodeToken(e.EntityId),
                e.TenantId.Match(onNone: () => NoTenant, onSome: EncodeToken)));
    }

    /// <summary>Reads a topic back into its parts. Problems come back as one Validation error <c>topic.invalid</c>.</summary>
    public static Result<TopicParts> Parse(string topic)
    {
        var tokens = (topic ?? string.Empty).Split(Separator);

        if (tokens.Length != TokenCount || !string.Equals(tokens[0] + Separator + tokens[1], Root, StringComparison.Ordinal))
        {
            return Failure<TopicParts>("topic.invalid",
                [Error.Validation("topic.shape", $"A topic is {Root}.{{entitytype}}.{{action}}.{{entityid}}.{{tenant}}.")]);
        }

        List<Error> problems = [];
        var entityType = Decoded(tokens[2], Rules.EntityType, problems);

        var action = ChangeVerbs.FromToken(tokens[3]).Match<ChangeVerb?>(
            onFailure: error =>
            {
                problems.Add(error);
                return null;
            },
            onSuccess: verb => verb);

        var entityId = Decoded(tokens[4], Rules.EntityId, problems);

        Tenant? tenant = tokens[5] == NoTenant
            ? (Tenant?)Tenant.None
            : Decoded(tokens[5], Rules.TenantId, problems) is { } id
                ? Tenant.Of(id)
                : null;

        if (problems.Count > 0 || entityType is null || action is null || entityId is null || tenant is null)
        {
            return Failure<TopicParts>("topic.invalid", problems);
        }

        return new TopicParts(entityType, action.Value, entityId, tenant.Value);
    }

    /// <summary>
    /// A filter for the selected parts; an unselected part matches any token. Problems come back as one Validation
    /// error <c>filter.invalid</c>.
    /// </summary>
    public static Result<string> Filter(
        Option<string> entityType = default,
        Option<ChangeVerb> action = default,
        Option<string> entityId = default,
        Option<Tenant> tenant = default)
    {
        List<Error> problems = [];
        var entityTypeToken = entityType.Match(onNone: () => AnyToken, onSome: value => Encoded(value, Rules.EntityType, problems));

        var actionToken = action.Match(
            onNone: () => AnyToken,
            onSome: verb => ChangeVerbs.ToToken(verb).Match(
                onFailure: error =>
                {
                    problems.Add(error);
                    return AnyToken;
                },
                onSuccess: token => token));

        var entityIdToken = entityId.Match(onNone: () => AnyToken, onSome: value => Encoded(value, Rules.EntityId, problems));

        var tenantToken = tenant.Match(
            onNone: () => AnyToken,
            onSome: t => t.Id.Match(onNone: () => NoTenant, onSome: value => Encoded(value, Rules.TenantId, problems)));

        if (problems.Count > 0)
        {
            return Failure<string>("filter.invalid", problems);
        }

        return string.Join(Separator, Root, entityTypeToken, actionToken, entityIdToken, tenantToken);
    }

    /// <summary>
    /// Checks a subscription filter: dot-separated, non-empty tokens without whitespace, where <c>*</c> stands alone for
    /// one token and <c>&gt;</c> stands alone, last, for the rest. Returns the filter, or a Validation error
    /// <c>filter.invalid</c>. Every transport checks filters this way before it subscribes.
    /// </summary>
    public static Result<string> ValidateFilter(string filter)
    {
        var tokens = (filter ?? string.Empty).Split(Separator);

        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];

            if (token.Length == 0
                || token.Any(char.IsWhiteSpace)
                || (token.Contains('>', StringComparison.Ordinal) && (token != ">" || i != tokens.Length - 1))
                || (token.Contains('*', StringComparison.Ordinal) && token != AnyToken))
            {
                return Result.Failure<string>(Error.Validation("filter.invalid", $"'{filter}' is not a valid filter."));
            }
        }

        return filter!;
    }

    /// <summary>
    /// Checks a subscription name: 1 to 100 characters, each an ASCII letter or digit, <c>.</c>, <c>_</c> or <c>-</c>, so
    /// it is a valid NATS queue group and part of a RabbitMQ queue name. Returns the name, or a Validation error
    /// <c>subscription_name.invalid</c>. Every transport checks names this way, after the filter.
    /// </summary>
    public static Result<string> ValidateSubscriptionName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxSubscriptionNameLength || !name.All(IsNameCharacter))
        {
            return Result.Failure<string>(Error.Validation(
                "subscription_name.invalid",
                $"A subscription name is 1 to {MaxSubscriptionNameLength} ASCII letters, digits, '.', '_' or '-'."));
        }

        return name;
    }

    /// <summary>
    /// Percent-encodes, as UTF-8, every character NATS or AMQP treats as a separator or wildcard (<c>. * &gt; #</c>),
    /// whitespace, control characters and <c>%</c> itself. The value <c>_</c> becomes <c>%5F</c>.
    /// </summary>
    public static string EncodeToken(string value)
    {
        if (value == NoTenant)
        {
            return "%5F";
        }

        var builder = new StringBuilder(value.Length);
        Span<byte> utf8 = stackalloc byte[4];

        foreach (var rune in value.EnumerateRunes())
        {
            if (MustEncode(rune))
            {
                var length = rune.EncodeToUtf8(utf8);

                for (var i = 0; i < length; i++)
                {
                    builder.Append('%').Append(utf8[i].ToString("X2", CultureInfo.InvariantCulture));
                }
            }
            else
            {
                builder.Append(rune.ToString());
            }
        }

        return builder.ToString();
    }

    /// <summary>Reverses <see cref="EncodeToken"/>. A bad escape or an unencoded special character is Validation <c>topic.token.malformed</c>.</summary>
    public static Result<string> DecodeToken(string token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return Malformed(string.Empty);
        }

        var bytes = new List<byte>(token.Length);
        Span<byte> utf8 = stackalloc byte[4];
        var i = 0;

        while (i < token.Length)
        {
            if (token[i] == '%')
            {
                if (i + 2 >= token.Length
                    || !byte.TryParse(token.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var escaped))
                {
                    return Malformed(token);
                }

                bytes.Add(escaped);
                i += 3;
            }
            else if (Rune.TryGetRuneAt(token, i, out var rune) && !MustEncode(rune))
            {
                var length = rune.EncodeToUtf8(utf8);

                for (var b = 0; b < length; b++)
                {
                    bytes.Add(utf8[b]);
                }

                i += rune.Utf16SequenceLength;
            }
            else
            {
                return Malformed(token);
            }
        }

        try
        {
            return StrictUtf8.GetString(bytes.ToArray());
        }
        catch (DecoderFallbackException)
        {
            return Malformed(token);
        }
    }

    private static bool IsNameCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-';

    private static bool MustEncode(Rune rune) =>
        (rune.IsAscii && Specials.Contains((char)rune.Value, StringComparison.Ordinal)) || Rune.IsWhiteSpace(rune) || Rune.IsControl(rune);

    private static string Encoded(string value, Func<string, Error?> rule, List<Error> problems)
    {
        if (rule(value) is { } problem)
        {
            problems.Add(problem);
            return AnyToken;
        }

        if (!Rules.IsValidText(value))
        {
            problems.Add(Rules.InvalidText());
            return AnyToken;
        }

        return EncodeToken(value);
    }

    private static string? Decoded(string token, Func<string, Error?> rule, List<Error> problems) =>
        DecodeToken(token).Match<string?>(
            onFailure: error =>
            {
                problems.Add(error);
                return null;
            },
            onSuccess: value =>
            {
                if (rule(value) is { } problem)
                {
                    problems.Add(problem);
                    return null;
                }

                return value;
            });

    private static Result<string> Malformed(string token) =>
        Result.Failure<string>(Error.Validation("topic.token.malformed", $"'{token}' is not a valid topic token."));

    private static Result<T> Failure<T>(string code, List<Error> problems) =>
        Result.Failure<T>(Error.Validation(code, code == "filter.invalid" ? "The filter has errors." : "The topic has errors.", problems));
}
