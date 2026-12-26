using System.Text.Json.Nodes;
using Simulator.Persistence.Seeding;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed class SeedDecisionTests
{
    private static SeedTable Table(string name) => SeedTable.Ordered.Single(t => t.Name == name);

    [Fact]
    public void AppliedNullCanChangeButAbsentAndManuallyEditedFieldsStayUnclaimed()
    {
        var table = Table("news_publishers");
        var current = JsonNode.Parse("""{"id":"p","name":"manual","purpose":null,"selected":false}""")!.AsObject();
        var input = JsonNode.Parse("""{"id":"p","name":"manual","purpose":"context","selected":true}""")!.AsObject();
        var previous = JsonNode.Parse("""{"name":"old","purpose":null}""")!.AsObject();
        Assert.Null(SeedRules.Decide(table, input, current, null, false));
        var change = Assert.IsType<SeedChange>(SeedRules.Decide(table, input, current, previous, false));
        Assert.Equal(["purpose"], change.Fields);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"name":"old","purpose":"context"}"""), change.Payload));
        Assert.Null(previous["purpose"]);
    }

    [Fact]
    public void OnlyNewNetworksEnterBothResults()
    {
        var table = Table("coins");
        var current = JsonNode.Parse("""{"id":7,"network":{"local":null},"instrument_id":42}""")!.AsObject();
        var input = JsonNode.Parse("""{"id":7,"network":{"deleted":null,"local":null,"new":"A"},"instrument_id":null}""")!.AsObject();
        var previous = JsonNode.Parse("""{"network":{"deleted":null},"instrument_id":42}""")!.AsObject();
        var change = Assert.IsType<SeedChange>(SeedRules.Decide(table, input, current, previous, false));
        Assert.Equal(["network"], change.Fields);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"local":null,"new":"A"}"""), change.Values["network"]));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"deleted":null,"new":"A"}"""), change.Payload["network"]));
        Assert.Null(SeedRules.Decide(table, input, null, previous, false));
        Assert.Throws<InvalidDataException>(() => SeedRules.Decide(table, input, null, null, false));
    }

    [Fact]
    public void PublisherResetRetainsLimitationsAndRequiresStrictlyNewerProof()
    {
        var table = Table("news_channels");
        var previous = JsonNode.Parse("""{"checked_at":"2025-01-01T00:00:00Z","limitations":"old"}""")!.AsObject();
        var actual = JsonNode.Parse("""{"id":"a","checked_at":null,"limitations":"manual","verification":"pending"}""")!.AsObject();
        var payload = SeedRules.AfterReset(previous, actual, "2024-01-01T00:00:00Z", publisher: true);
        Assert.Equal("old", payload["limitations"]!.GetValue<string>());
        var input = actual.DeepClone().AsObject();
        input["verification"] = "verified";
        input["checked_at"] = "2025-01-01T03:00:00+03:00";
        Assert.Null(SeedRules.Decide(table, input, actual, payload, false));
        input["checked_at"] = "2025-01-01T00:00:00.000001Z";
        var change = Assert.IsType<SeedChange>(SeedRules.Decide(table, input, actual, payload, false));
        Assert.Equal(["verification", "checked_at"], change.Fields);
        Assert.False(change.Payload.ContainsKey("_recheckAfter"));
    }
}
