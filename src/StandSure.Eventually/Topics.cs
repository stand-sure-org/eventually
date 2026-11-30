using System.Collections.Generic;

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

    /// <summary>The topic for an event.</summary>
    public static Result<string> For(ChangeEvent e) => Stub<string>(nameof(For));

    /// <summary>Reads a topic back into its parts. Problems come back as one Validation error <c>topic.invalid</c>.</summary>
    public static Result<TopicParts> Parse(string topic) => Stub<TopicParts>(nameof(Parse));

    /// <summary>
    /// A filter for the selected parts; an unselected part matches any token. Problems come back as one Validation
    /// error <c>filter.invalid</c>.
    /// </summary>
    public static Result<string> Filter(
        Option<string> entityType = default,
        Option<ChangeVerb> action = default,
        Option<string> entityId = default,
        Option<Tenant> tenant = default) =>
        Stub<string>(nameof(Filter));

    /// <summary>
    /// Percent-encodes, as UTF-8, every character NATS or AMQP treats as a separator or wildcard (<c>. * &gt; #</c>),
    /// whitespace, control characters and <c>%</c> itself. The value <c>_</c> becomes <c>%5F</c>.
    /// </summary>
    public static string EncodeToken(string value) => value;

    /// <summary>Reverses <see cref="EncodeToken"/>. A bad escape or an unencoded special character is Validation <c>topic.token.malformed</c>.</summary>
    public static Result<string> DecodeToken(string token) => Stub<string>(nameof(DecodeToken));

    private static Result<T> Stub<T>(string member) =>
        Result.Failure<T>(Error.Unexpected("eventually.not_implemented", $"{member} is not implemented yet."));
}
