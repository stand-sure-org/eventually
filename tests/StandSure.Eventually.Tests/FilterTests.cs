using System.Linq;

using AwesomeAssertions;

using Xunit;

using static StandSure.Eventually.Tests.Fixtures;

namespace StandSure.Eventually.Tests;

// T011a
public sealed class FilterTests
{
    private const string Invoice = "StandSure.Billing.Invoice";

    [Fact]
    public void Filter_EntityOnly_MatchesThatEntityTypeAndNoOther()
    {
        var filter = Ok(Topics.Filter(entityType: Invoice));

        filter.Should().Be("standsure.eventually.StandSure%2EBilling%2EInvoice.*.*.*");
        Matches(filter, TopicOf(Invoice, ChangeVerb.Update, "42", Tenant.Of("t1"))).Should().BeTrue();
        Matches(filter, TopicOf(Invoice, ChangeVerb.Delete, "urn:isbn:0451450523", Tenant.None)).Should().BeTrue();
        Matches(filter, TopicOf("StandSure.Billing", ChangeVerb.Update, "42", Tenant.Of("t1"))).Should().BeFalse();
        Matches(filter, TopicOf("StandSure.Billing.Invoice.Line", ChangeVerb.Update, "42", Tenant.Of("t1"))).Should().BeFalse();
        Matches(filter, TopicOf("Invoice", ChangeVerb.Update, "42", Tenant.Of("t1"))).Should().BeFalse();
    }

    [Fact]
    public void Filter_EntityAndId_MatchesEveryChangeToThatEntity()
    {
        var filter = Ok(Topics.Filter(entityType: Invoice, entityId: "42"));

        filter.Should().Be("standsure.eventually.StandSure%2EBilling%2EInvoice.*.42.*");
        Matches(filter, TopicOf(Invoice, ChangeVerb.Update, "42", Tenant.Of("t1"))).Should().BeTrue();
        Matches(filter, TopicOf(Invoice, ChangeVerb.Purge, "42", Tenant.None)).Should().BeTrue();
        Matches(filter, TopicOf(Invoice, ChangeVerb.Update, "420", Tenant.Of("t1"))).Should().BeFalse();
        Matches(filter, TopicOf("Order", ChangeVerb.Update, "42", Tenant.Of("t1"))).Should().BeFalse();
    }

    [Fact]
    public void Filter_VerbOnly_MatchesThatVerbOnAnyEntity()
    {
        var filter = Ok(Topics.Filter(action: ChangeVerb.Delete));

        filter.Should().Be("standsure.eventually.*.delete.*.*");
        Matches(filter, TopicOf(Invoice, ChangeVerb.Delete, "42", Tenant.Of("t1"))).Should().BeTrue();
        Matches(filter, TopicOf("Book", ChangeVerb.Delete, "urn:isbn:0451450523", Tenant.None)).Should().BeTrue();
        Matches(filter, TopicOf(Invoice, ChangeVerb.Update, "42", Tenant.Of("t1"))).Should().BeFalse();
        Matches(filter, TopicOf(Invoice, ChangeVerb.Purge, "42", Tenant.Of("t1"))).Should().BeFalse();
    }

    [Fact]
    public void Filter_TenantOnly_MatchesThatTenantOnly()
    {
        var filter = Ok(Topics.Filter(tenant: Tenant.Of("t1")));

        filter.Should().Be("standsure.eventually.*.*.*.t1");
        Matches(filter, TopicOf(Invoice, ChangeVerb.Update, "42", Tenant.Of("t1"))).Should().BeTrue();
        Matches(filter, TopicOf(Invoice, ChangeVerb.Update, "42", Tenant.Of("t2"))).Should().BeFalse();
        Matches(filter, TopicOf(Invoice, ChangeVerb.Update, "42", Tenant.None)).Should().BeFalse();
    }

    [Fact]
    public void Filter_NoTenant_MatchesOnlyEntitiesWithoutATenant()
    {
        var filter = Ok(Topics.Filter(tenant: Tenant.None));

        filter.Should().Be("standsure.eventually.*.*.*._");
        Matches(filter, TopicOf(Invoice, ChangeVerb.Update, "42", Tenant.None)).Should().BeTrue();
        Matches(filter, TopicOf(Invoice, ChangeVerb.Update, "42", Tenant.Of("_"))).Should().BeFalse();
    }

    [Fact]
    public void Filter_NothingSelected_MatchesEveryTopic()
    {
        var filter = Ok(Topics.Filter());

        filter.Should().Be("standsure.eventually.*.*.*.*");
        Matches(filter, TopicOf(Invoice, ChangeVerb.None, "42", Tenant.None)).Should().BeTrue();
        Matches(filter, TopicOf("a.b*c", ChangeVerb.Create, "x>y#z w", Tenant.Of("t.1"))).Should().BeTrue();
    }

    [Fact]
    public void Filter_BadSelections_ReportEveryProblem()
    {
        var error = Failed(Topics.Filter(entityType: "billing:invoice", action: (ChangeVerb)99, entityId: " ", tenant: Tenant.Of("")));

        error.Kind.Should().Be(ErrorKind.Validation);
        error.Code.Should().Be("filter.invalid");
        error.Errors.Select(e => e.Code).Should().BeEquivalentTo(
            "event.entity_type.colon",
            "event.verb.unknown",
            "event.entity_id.required",
            "event.tenant_id.required");
    }

    [Theory]
    [InlineData("standsure.eventually.>")]
    [InlineData("standsure.eventually.*.delete.*.*")]
    [InlineData("standsure.eventually.StandSure%2EBilling%2EInvoice.*.42.t1")]
    [InlineData(">")]
    public void ValidateFilter_GoodFilter_ComesBackUnchanged(string filter) =>
        Ok(Topics.ValidateFilter(filter)).Should().Be(filter);

    [Theory]
    [InlineData("")]
    [InlineData("standsure..eventually")]
    [InlineData("standsure.eventually.")]
    [InlineData("standsure.>.eventually")]
    [InlineData("standsure.eventually.>>")]
    [InlineData("standsure.ev*nt")]
    [InlineData("stand sure.eventually")]
    public void ValidateFilter_BadFilter_IsInvalid(string filter)
    {
        var error = Failed(Topics.ValidateFilter(filter));

        error.Kind.Should().Be(ErrorKind.Validation);
        error.Code.Should().Be("filter.invalid");
    }
}
