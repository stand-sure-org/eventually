using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

using AwesomeAssertions;

using Xunit;

using static StandSure.Eventually.Tests.Fixtures;

namespace StandSure.Eventually.Tests;

// T010
public sealed class RoundTripTests
{
    private const int Count = 500;

    private static readonly string[] Pieces =
    [
        "a", "Z", "7", ".", "*", ">", "#", "%", "_", "-", " ", "\t", "\n", "\"", "\\", "/", "<", "&", "+", "'",
        "\u0000", "\u001F", "\u007F", " ", " ", "﻿", "é", "№", "日本", "😀", "%2E", "%5F",
    ];

    private static readonly string[] Sources = ["urn:example:billing", "https://example.com/svc?x=1", "relative/source", "urn:x:caf%C3%A9"];

    private static readonly string[] DataSamples = ["null", "true", "0", "-1.5e10", "\"\"", "[]", "{}", """{"a":[1,{"b":null}],"c":"d"}"""];

    private static IEnumerable<ChangeEvent> Generated()
    {
        var random = new Random(20261130);
        for (var i = 0; i < Count; i++)
        {
            var context = new EventContext(
                new Uri(Sources[random.Next(Sources.Length)], UriKind.RelativeOrAbsolute),
                new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(random.NextInt64(0, TimeSpan.TicksPerDay * 365 * 50))
                    .ToOffset(TimeSpan.FromMinutes(15 * random.Next(-48, 57))),
                new Guid(Bytes(random, 16)));

            var change = new EntityChange(
                Text(random).Replace(':', '-'),
                Text(random),
                (ChangeVerb)random.Next(0, 7),
                random.Next(3) == 0 ? Tenant.None : Tenant.Of(Text(random)),
                Data(random, i));

            yield return Ok(ChangeEvents.Create(change, context));
        }
    }

    [Fact]
    public void FromJson_ReversesToJson()
    {
        foreach (var e in Generated())
        {
            var back = Ok(ChangeEvents.FromJson(Ok(ChangeEvents.ToJson(e))));

            Same(back, e).Should().BeTrue($"{e} should survive the round trip");
        }
    }

    [Fact]
    public void ToJson_OfFromJson_IsStable()
    {
        foreach (var e in Generated())
        {
            var once = Ok(ChangeEvents.ToJson(e));
            var twice = Ok(ChangeEvents.ToJson(Ok(ChangeEvents.FromJson(once))));

            twice.ToArray().Should().Equal(once.ToArray());
        }
    }

    [Fact]
    public void Topics_ParseReversesFor()
    {
        foreach (var e in Generated())
        {
            var parts = Ok(Topics.Parse(Ok(Topics.For(e))));

            parts.EntityType.Should().Be(e.EntityType);
            parts.Action.Should().Be(e.Action);
            parts.EntityId.Should().Be(e.EntityId);
            parts.Tenant.Id.Should().Be(e.TenantId);
        }
    }

    private static string Text(Random random)
    {
        var text = string.Empty;
        for (var n = random.Next(1, 9); n > 0; n--)
        {
            text += Pieces[random.Next(Pieces.Length)];
        }

        return string.IsNullOrWhiteSpace(text) ? "x" + text : text;
    }

    private static Option<JsonElement> Data(Random random, int i) =>
        (i % 3) switch
        {
            0 => default,
            1 => Option.Some(Json(DataSamples[random.Next(DataSamples.Length)])),
            _ => Option.Some(Json(new JsonObject { ["note"] = Text(random), ["n"] = random.Next(), ["when"] = Now }.ToJsonString())),
        };

    private static byte[] Bytes(Random random, int count)
    {
        var bytes = new byte[count];
        random.NextBytes(bytes);
        return bytes;
    }
}
