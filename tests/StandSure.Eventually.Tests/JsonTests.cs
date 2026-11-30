using System;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using AwesomeAssertions;

using Xunit;

using static StandSure.Eventually.Tests.Fixtures;

namespace StandSure.Eventually.Tests;

// T009 and the malformed half of T010
public sealed class JsonTests
{
    private static JsonElement Written(ChangeEvent e) => Json(Encoding.UTF8.GetString(Ok(ChangeEvents.ToJson(e)).Span));

    [Fact]
    public void ToJson_FixtureEvent_IsTheStructuredCloudEvent()
    {
        JsonElement.DeepEquals(Written(Event(Change())), Json(ValidJson)).Should().BeTrue();
    }

    [Fact]
    public void ToJson_IsUtf8WithNoByteOrderMark()
    {
        Ok(ChangeEvents.ToJson(Event(Change()))).Span[0].Should().Be((byte)'{');
    }

    [Fact]
    public void ToJson_WithData_WritesDataAndItsContentType()
    {
        var data = Json("""{"total":12.5,"currency":"USD","lines":[1,2]}""");

        var root = Written(Event(Change(data: Option.Some(data))));

        root.GetProperty("datacontenttype").GetString().Should().Be(ChangeEvent.DataContentType);
        JsonElement.DeepEquals(root.GetProperty("data"), data).Should().BeTrue();
    }

    [Fact]
    public void ToJson_NoData_WritesNeitherDataNorContentType()
    {
        var root = Written(Event(Change()));

        root.TryGetProperty("data", out _).Should().BeFalse();
        root.TryGetProperty("datacontenttype", out _).Should().BeFalse();
    }

    [Fact]
    public void ToJson_NoTenant_LeavesTenantIdOut()
    {
        Written(Event(Change(tenant: Tenant.None))).TryGetProperty("tenantid", out _).Should().BeFalse();
    }

    [Fact]
    public void ToJson_SubjectThatDisagreesWithItsParts_IsInvalid()
    {
        var error = Failed(ChangeEvents.ToJson(Event(Change()) with { Subject = "StandSure.Billing.Invoice:update:43" }));

        error.Code.Should().Be("event.invalid");
        error.Errors.Should().ContainSingle(e => e.Code == "event.subject.mismatch");
    }

    [Fact]
    public void ToJson_UnpairedSurrogate_IsInvalidText()
    {
        var e = Event(Change()) with { EntityId = "4\uD8002", Subject = "StandSure.Billing.Invoice:update:4\uD8002" };

        var error = Failed(ChangeEvents.ToJson(e));

        error.Code.Should().Be("event.invalid");
        error.Errors.Should().ContainSingle(x => x.Code == "event.text.invalid");
    }

    [Fact]
    public void FromJson_ValidJson_IsTheFixtureEvent()
    {
        Same(Ok(ChangeEvents.FromJson(Utf8(ValidJson))), Event(Change())).Should().BeTrue();
    }

    [Fact]
    public void FromJson_NullTenantId_IsNoTenant()
    {
        Ok(ChangeEvents.FromJson(Mutated("tenantid", "null"))).TenantId.IsNone.Should().BeTrue();
    }

    [Fact]
    public void FromJson_NullDataContentType_IsUnset()
    {
        Ok(ChangeEvents.FromJson(Mutated("datacontenttype", "null"))).Data.IsNone.Should().BeTrue();
    }

    [Fact]
    public void FromJson_DataNull_IsJsonNullData()
    {
        var data = Ok(ChangeEvents.FromJson(Mutated("data", "null"))).Data;

        data.Match(onNone: () => JsonValueKind.Undefined, onSome: d => d.ValueKind).Should().Be(JsonValueKind.Null);
    }

    [Theory]
    [InlineData("\"application/json\"")]
    [InlineData("\"application/json; charset=utf-8\"")]
    [InlineData("\"Application/JSON\"")]
    [InlineData(null)]
    public void FromJson_JsonDataContentTypes_AreAccepted(string? contentType)
    {
        var json = JsonNode.Parse(ValidJson)!.AsObject();
        json["data"] = JsonNode.Parse("""{"total":12.5}""");
        if (contentType is not null)
        {
            json["datacontenttype"] = JsonNode.Parse(contentType);
        }

        var data = Ok(ChangeEvents.FromJson(Utf8(json.ToJsonString()))).Data;

        data.Match(onNone: () => string.Empty, onSome: d => d.GetRawText()).Should().Be("""{"total":12.5}""");
    }

    [Fact]
    public void FromJson_UnknownExtension_IsIgnored()
    {
        var e = Ok(ChangeEvents.FromJson(Mutated("traceparent", "\"00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01\"")));

        Same(e, Event(Change())).Should().BeTrue();
    }

    [Fact]
    public void FromJson_TimeWithAnOffset_IsUtc()
    {
        var e = Ok(ChangeEvents.FromJson(Mutated("time", "\"2026-11-25T16:00:00+02:00\"")));

        e.Time.Offset.Should().Be(TimeSpan.Zero);
        e.Time.Should().Be(Now);
    }

    [Theory]
    [InlineData("specversion", null, "event.specversion.required")]
    [InlineData("specversion", "null", "event.specversion.required")]
    [InlineData("specversion", "\"0.3\"", "event.specversion.unsupported")]
    [InlineData("id", null, "event.id.required")]
    [InlineData("id", "\"\"", "event.id.required")]
    [InlineData("id", "42", "event.attribute.not_string")]
    [InlineData("source", null, "event.source.required")]
    [InlineData("source", "\"\"", "event.source.required")]
    [InlineData("type", null, "event.type.required")]
    [InlineData("type", "\"com.example.other\"", "event.type.unexpected")]
    [InlineData("subject", null, "event.subject.required")]
    [InlineData("subject", "\"StandSure.Billing.Invoice:update:43\"", "event.subject.mismatch")]
    [InlineData("time", null, "event.time.required")]
    [InlineData("time", "\"yesterday\"", "event.time.invalid")]
    [InlineData("time", "\"2026-11-25T14:00:00\"", "event.time.invalid")]
    [InlineData("time", "1764079200", "event.attribute.not_string")]
    [InlineData("entitytype", null, "event.entity_type.required")]
    [InlineData("entitytype", "\"StandSure:Invoice\"", "event.entity_type.colon")]
    [InlineData("entityid", null, "event.entity_id.required")]
    [InlineData("entityid", "\" \"", "event.entity_id.required")]
    [InlineData("action", null, "event.verb.required")]
    [InlineData("action", "\"Update\"", "event.verb.unknown")]
    [InlineData("tenantid", "\"\"", "event.tenant_id.required")]
    [InlineData("tenantid", "7", "event.attribute.not_string")]
    [InlineData("datacontenttype", "\"text/plain\"", "event.data_content_type.unsupported")]
    [InlineData("data_base64", "\"AAAA\"", "event.data_base64.unsupported")]
    public void FromJson_BadAttribute_HasItsOwnCode(string attribute, string? rawJson, string childCode)
    {
        var error = Failed(ChangeEvents.FromJson(Mutated(attribute, rawJson)));

        error.Kind.Should().Be(ErrorKind.Validation);
        error.Code.Should().Be("event.invalid");
        error.Errors.Should().ContainSingle().Which.Code.Should().Be(childCode);
    }

    [Theory]
    [InlineData("", "event.json.malformed")]
    [InlineData("{", "event.json.malformed")]
    [InlineData("not json", "event.json.malformed")]
    [InlineData("""{"id":"a","id":"b"}""", "event.json.malformed")]
    [InlineData("[]", "event.json.not_object")]
    [InlineData("null", "event.json.not_object")]
    [InlineData("\"standsure.eventually\"", "event.json.not_object")]
    public void FromJson_BadDocument_HasItsOwnCode(string json, string childCode)
    {
        var error = Failed(ChangeEvents.FromJson(Utf8(json)));

        error.Kind.Should().Be(ErrorKind.Validation);
        error.Code.Should().Be("event.invalid");
        error.Errors.Should().ContainSingle().Which.Code.Should().Be(childCode);
    }

    [Fact]
    public void FromJson_InvalidUtf8_IsMalformed()
    {
        var error = Failed(ChangeEvents.FromJson(new byte[] { (byte)'{', 0xFF, (byte)'}' }));

        error.Errors.Should().ContainSingle().Which.Code.Should().Be("event.json.malformed");
    }

    [Fact]
    public void FromJson_DeeplyNestedData_IsMalformedRatherThanThrown()
    {
        var deep = string.Concat(Enumerable.Repeat("[", 500)) + string.Concat(Enumerable.Repeat("]", 500));

        var json = ValidJson[..^1] + ",\"data\":" + deep + "}";

        var error = Failed(ChangeEvents.FromJson(Utf8(json)));

        error.Errors.Should().ContainSingle().Which.Code.Should().Be("event.json.malformed");
    }

    [Fact]
    public void FromJson_SeveralProblems_ReportsEveryOne()
    {
        var json = JsonNode.Parse(ValidJson)!.AsObject();
        json.Remove("id");
        json["action"] = "updated";
        json["time"] = "soon";

        var error = Failed(ChangeEvents.FromJson(Utf8(json.ToJsonString())));

        error.Code.Should().Be("event.invalid");
        error.Errors.Select(e => e.Code).Should().BeEquivalentTo("event.id.required", "event.verb.unknown", "event.time.invalid");
    }
}
