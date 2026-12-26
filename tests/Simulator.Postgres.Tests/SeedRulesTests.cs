using System.Text.Json;
using Simulator.Persistence.Seeding;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed class SeedRulesTests
{
    [Theory]
    [InlineData("example.org", "https://EXAMPLE.ORG/path", true)]
    [InlineData("пример.рф", "https://xn--e1afmkfd.xn--p1ai/", false)]
    [InlineData("example.org", "https://user@example.org/path", false)]
    [InlineData("host", "a/b/host", true)]
    [InlineData("", "invalid", true)]
    [InlineData("i", "x//İ", true)]
    [InlineData("σ", "x//ς", false)]
    public void HostComparisonDoesNotNormalizeUrls(string host, string url, bool expected) =>
        Assert.Equal(expected, ProjectLink.MatchesHost(host, url));

    [Fact]
    public void BindingChangesOnlyInstrumentAndKeepsNullsAndLargeIds()
    {
        using var source = JsonDocument.Parse("""
            [
                {"id":1,"symbol":"A","name":"Ä","network":{"a":"Case-A","b":null},"instrument":null},
                {"id":2,"symbol":"B","name":"Б","network":{},"instrument":{"exchange":"x","market":"m","symbol":"s"}}
            ]
            """);
        using var expected = JsonDocument.Parse("""
            [
                {"id":1,"symbol":"A","name":"Ä","network":{"a":"Case-A","b":null},"instrument_id":null},
                {"id":2,"symbol":"B","name":"Б","network":{},"instrument_id":5000000000}
            ]
            """);
        var instruments = new Dictionary<SeedCoins.InstrumentKey, long>
        {
            [new("x", "m", "s")] = 5000000000,
            [new("x", "M", "s")] = 1,
        };
        var result = SeedCoins.Bind(source.RootElement, instruments, TestContext.Current.CancellationToken);
        Assert.True(JsonElement.DeepEquals(expected.RootElement, result));
    }
}
