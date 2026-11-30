using AwesomeAssertions;

using Xunit;

using static StandSure.Eventually.Tests.Fixtures;

namespace StandSure.Eventually.Tests;

// T011
public sealed class TopicTests
{
    public static TheoryData<string, string> Encodings => new()
    {
        { "invoice", "invoice" },
        { "StandSure.Billing.Invoice", "StandSure%2EBilling%2EInvoice" },
        { "a*b", "a%2Ab" },
        { "a>b", "a%3Eb" },
        { "a#b", "a%23b" },
        { "100%", "100%25" },
        { "a b", "a%20b" },
        { "a\tb", "a%09b" },
        { "a\u00A0b", "a%C2%A0b" },
        { "_", "%5F" },
        { "snake_case", "snake_case" },
        { "café-№7", "café-№7" },
        { "chris@example.com", "chris@example%2Ecom" },
        { "urn:isbn:0451450523", "urn:isbn:0451450523" },
    };

    [Theory]
    [MemberData(nameof(Encodings))]
    public void EncodeToken_EncodesSeparatorsWildcardsWhitespaceAndPercent(string value, string token)
    {
        Topics.EncodeToken(value).Should().Be(token);
    }

    [Theory]
    [MemberData(nameof(Encodings))]
    public void DecodeToken_ReversesEncodeToken(string value, string token)
    {
        Ok(Topics.DecodeToken(token)).Should().Be(value);
        Ok(Topics.DecodeToken(Topics.EncodeToken(value))).Should().Be(value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("%")]
    [InlineData("%4")]
    [InlineData("a%2")]
    [InlineData("%G1")]
    [InlineData("%C3")]
    [InlineData("a.b")]
    [InlineData("a*b")]
    [InlineData("a>b")]
    [InlineData("a b")]
    public void DecodeToken_Malformed_IsTokenMalformed(string token)
    {
        var error = Failed(Topics.DecodeToken(token));

        error.Kind.Should().Be(ErrorKind.Validation);
        error.Code.Should().Be("topic.token.malformed");
    }

    [Fact]
    public void For_FixtureEvent_IsRootEntityVerbIdTenant()
    {
        Ok(Topics.For(Event(Change()))).Should().Be("standsure.eventually.StandSure%2EBilling%2EInvoice.update.42.t1");
    }

    [Fact]
    public void For_NoTenant_IsUnderscore()
    {
        Ok(Topics.For(Event(Change(tenant: Tenant.None)))).Should().Be("standsure.eventually.StandSure%2EBilling%2EInvoice.update.42._");
    }

    [Fact]
    public void For_TenantNamedUnderscore_IsEncoded()
    {
        Ok(Topics.For(Event(Change(tenant: Tenant.Of("_"))))).Should().Be("standsure.eventually.StandSure%2EBilling%2EInvoice.update.42.%5F");
    }

    public static TheoryData<string, string, string> AwkwardParts => new()
    {
        { "a.b*c", "x>y#z w", "t.1" },
        { "StandSure.Billing.Invoice", "urn:isbn:0451450523", "_" },
        { "Café.Ünïcode", "chris@example.com", "100%" },
        { "_", "_", "*" },
    };

    [Theory]
    [MemberData(nameof(AwkwardParts))]
    public void For_AwkwardParts_IsAlwaysSixTokens(string entityType, string entityId, string tenantId)
    {
        var topic = Ok(Topics.For(Event(Change(entityType: entityType, entityId: entityId, tenant: Tenant.Of(tenantId)))));

        topic.Split('.').Should().HaveCount(6);
    }

    [Theory]
    [MemberData(nameof(AwkwardParts))]
    public void Parse_ReversesFor(string entityType, string entityId, string tenantId)
    {
        foreach (var tenant in new[] { Tenant.Of(tenantId), Tenant.None })
        {
            var topic = Ok(Topics.For(Event(Change(entityType: entityType, entityId: entityId, verb: ChangeVerb.Archive, tenant: tenant))));

            Ok(Topics.Parse(topic)).Should().Be(new TopicParts(entityType, ChangeVerb.Archive, entityId, tenant));
        }
    }

    [Theory]
    [InlineData("standsure.eventually.invoice.update.42", "topic.shape")]
    [InlineData("standsure.eventually.invoice.update.42.t1.extra", "topic.shape")]
    [InlineData("other.root.invoice.update.42.t1", "topic.shape")]
    [InlineData("standsure.eventually.invoice.updated.42.t1", "event.verb.unknown")]
    [InlineData("standsure.eventually.in%G1voice.update.42.t1", "topic.token.malformed")]
    [InlineData("standsure.eventually.invoice.update.%.t1", "topic.token.malformed")]
    [InlineData("standsure.eventually.invoice.update.42.*", "topic.token.malformed")]
    public void Parse_Malformed_IsTopicInvalid(string topic, string childCode)
    {
        var error = Failed(Topics.Parse(topic));

        error.Kind.Should().Be(ErrorKind.Validation);
        error.Code.Should().Be("topic.invalid");
        error.Errors.Should().ContainSingle(e => e.Code == childCode);
    }
}
