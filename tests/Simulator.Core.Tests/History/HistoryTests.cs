using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Simulator.Core.History;
using Simulator.Core.Replay;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Replay;
using Xunit;

namespace Simulator.Core.Tests.History;

public sealed class HistoryTests
{
    private static string Small => Path.Combine(AppContext.BaseDirectory, "Fixtures", "S02.02");
    private static string? Archive => Environment.GetEnvironmentVariable("SIMULATOR_HISTORY_ARCHIVE");
    public static bool HasArchive => !string.IsNullOrWhiteSpace(Archive);
    private static string Digest(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    [Fact]
    public void SmallInputsMatchOracle() => Check(Small, false);

    [Fact(SkipUnless = nameof(HasArchive), Skip = "NEEDS_DATA: SIMULATOR_HISTORY_ARCHIVE")]
    [Trait("Profile", "Archive")]
    public void ArchiveMatchesOracle() => Check(Archive!, true);

    private static void Check(string directory, bool archive)
    {
        using var hashes = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "hashes.json")));
        Assert.Equal("0025a5d81e891234b09cf956e1665345ade254c2", hashes.RootElement.GetProperty("referenceCommit").GetString());
        var digests = hashes.RootElement.GetProperty("fixtureSha256");
        foreach (var label in new[] { "full", "inner" })
        {
            var inner = label == "inner";
            var fixture = new HistoryFixture(Path.Combine(directory, label + ".json"));
            var reference = label + "-expected.json";
            foreach (var name in fixture.Sources.Keys.Append(label + ".json").Append(reference))
            {
                Assert.Equal(digests.GetProperty(name).GetString(), Digest(Path.Combine(directory, name)));
            }

            using var expected = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, reference)));
            var loaded = fixture.Load();
            HistoryComparison.Verify(expected.RootElement, HistoryComparison.Project(fixture, loaded));
            var window = loaded.Window;
            var count = archive ? (inner ? 2143 : 3943) : (inner ? 5 : 6);
            Assert.Equal(count, window.Trade.Length);
            Assert.Equal(count, window.Mark.Length);
            Assert.Equal(archive ? (inner ? 861 : 3942) : 3, window.ExecutionTrade.Length);
            Assert.Equal(archive ? 9 : 2, loaded.Data.Funding.Count);
            var rates = archive && !inner ? 9 : 2;
            Assert.Equal(new FundingCoverage("COMPLETE", rates, rates, 0, 0), window.Coverage);
            var rules = archive ? new InstrumentRules(0.01m, 0.1, 0.1, 5) { PriceScale = 3 } : new InstrumentRules(0.01m, 0.01, 0.01, 1);
            Assert.Equal(rules, loaded.Data.Instrument);
            var direct = expected.RootElement.GetProperty("window").Deserialize<HistoryWindow>(S01Fixture.Json)!;
            foreach (var side in new[] { "LONG", "SHORT" })
            {
                SeriesResult Run(HistoryWindow w, InstrumentRules instrument) => ReplayEngine.RunSeries(
                    new(w.ExecutionTrade, w.ExecutionMark, fixture.Start, fixture.End, [fixture.Start, fixture.End],
                        instrument, new(100, 1, 0.0005, 0.001, 0.02, Side: side)));
                var result = Run(window, loaded.Data.Instrument);
                ReplayComparison.Verify(Run(direct, rules), result, rules);
                Assert.Equal(window.ExecutionTrade.Length, result.Minutes.Count);
                Assert.All(result.Trades, t =>
                {
                    Assert.InRange(t.EntryMs, fixture.Start, fixture.End - 1);
                    Assert.InRange(t.ExitMs, fixture.Start, fixture.End);
                });
                if (!archive)
                {
                    continue;
                }

                if (side == "LONG")
                {
                    Assert.NotNull(result.Position);
                    Assert.Equal(1, result.Missed);
                    Assert.Empty(result.Trades);
                }
                else
                {
                    Assert.Single(result.Trades);
                    Assert.Null(result.Position);
                    Assert.Equal("next_open_outside_window", result.Signals[1].Reason);
                }
            }
        }
    }

    [Theory]
    [InlineData(120000, 120000, null)]
    [InlineData(120001, 300000, null)]
    [InlineData(120000, 300001, null)]
    [InlineData(0, 300000, null)]
    [InlineData(120000, 420000, null)]
    [InlineData(120000, 300000, 120000L)]
    [InlineData(120000, 300000, -60000L)]
    [InlineData(120000, 300000, 1L)]
    public void InvalidWindow(long start, long end, long? first)
    {
        var data = new HistoryFixture(Path.Combine(Small, "full.json")).Load().Data;
        Assert.Throws<InvalidDataException>(() => data.Window(start, end, first));
    }

    [Fact]
    public void WeeklyWarmPreservesSmallContributions()
    {
        const int minutes = 7 * 24 * 60;
        var monday = DateTimeOffset.UnixEpoch.AddDays(4).ToUnixTimeMilliseconds();
        var source = Enumerable.Range(0, minutes).Select(i =>
        {
            var volume = i == 0 ? 1e16 : 1d;
            return new HistoryBar(new(monday + i * PreparedReplay.MinuteMs, 2, 2, 2, 2), volume, 2 * volume);
        });
        var week = Assert.Single(HistoricalData.AggregateWarm(source, 1, minutes));
        Assert.Equal(monday, week.Prices.StartMs);
        // The reference aggregate rounds the exact sums to the nearest binary64.
        Assert.Equal(10_000_000_000_010_080d, week.Volume);
        Assert.Equal(20_000_000_000_020_160d, week.Turnover);
    }

    [Fact]
    public void FundingAndWarmBoundaries()
    {
        var loaded = new HistoryFixture(Path.Combine(Small, "full.json")).Load();
        var w = loaded.Window;
        FundingCoverage Coverage(int? interval, params long[] times) =>
            new HistoricalData(w.Trade, w.Mark, times.Select(t => KeyValuePair.Create(t, 0d)),
                interval, loaded.Data.Instrument, loaded.Data.Warm).Window(120000, 300000).Coverage;
        Assert.Equal(new FundingCoverage("INCOMPLETE", 1, 2, 1, 0), Coverage(2, 120000, 300000));
        Assert.Equal(new FundingCoverage("INCOMPLETE", 3, 2, 0, 1), Coverage(2, 120000, 180000, 240000));
        foreach (var interval in new int?[] { null, 0, -1 })
        {
            Assert.Equal(new FundingCoverage("UNVERIFIED", 1), Coverage(interval, 120000));
        }

        Assert.Equal(new HistoryBar(new(-120000, 100, 102, 88, 99), 2.2, 222), Assert.Single(loaded.Data.Warm[2]));
        Assert.Throws<InvalidDataException>(() => HistoricalData.AggregateWarm(w.Trade, 2, 3));
    }

    [Theory]
    [InlineData("full", "/market/symbol", "42", "market.symbol")]
    [InlineData("full", "/data/minute_start_ms", "\"bad\"", "data.minute_start_ms")]
    [InlineData("full", "/schema_version", "2", "schema_version")]
    [InlineData("full", "/schema_version", "\"1\"", "schema_version")]
    [InlineData("full", "/market/settleCoin", "\"BTC\"", "market")]
    [InlineData("full", "/data/source_interval_minutes", "5", "interval")]
    [InlineData("instrument", "/0/symbol", "\"BAD\"", "instrument")]
    [InlineData("instrument", "/0/lotSizeFilter/qtyStep", "\"Infinity\"", "limits")]
    [InlineData("page", "/retCode", "1", "retCode")]
    [InlineData("page", "/result/category", "\"spot\"", "market")]
    [InlineData("page", "/result/symbol", "\"BAD\"", "market")]
    [InlineData("trade", "/1/3", "0", "OHLC")]
    [InlineData("trade", "/1/2", "99", "OHLC")]
    [InlineData("trade", "/1/1", "\"bad\"", "trade.json[1]")]
    [InlineData("trade", "/1/2", "\"Infinity\"", "OHLC")]
    [InlineData("trade", "/1/5", "-1", "volume")]
    [InlineData("trade", "/1/6", "-1", "turnover")]
    [InlineData("trade", "/0/6", "1", "conflicting")]
    [InlineData("mark", "/1/0", "60001", "timestamp")]
    [InlineData("mark", "/1", null, "gap")]
    [InlineData("mark", "/0", null, "timelines")]
    [InlineData("warm", "/1", null, "gap")]
    [InlineData("rates", "/0/symbol", "\"BAD\"", "symbol")]
    [InlineData("rates", "/0/fundingRate", "1", "conflicting")]
    [InlineData("rates", "/2/fundingRate", "\"NaN\"", "funding")]
    [InlineData("trade", "/1/1", "1", "SHA-256")]
    public void RejectBadInput(string file, string pointer, string? value, string diagnostic)
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            foreach (var path in Directory.GetFiles(Small, "*.json"))
            {
                File.Copy(path, Path.Combine(temp.FullName, Path.GetFileName(path)));
            }

            var pathToFile = Path.Combine(temp.FullName, file + ".json");
            var manifest = Path.Combine(temp.FullName, "full.json");
            var root = JsonNode.Parse(File.ReadAllBytes(pathToFile))!;
            var keys = pointer.Split('/').Skip(1).ToArray();
            var node = root;
            foreach (var key in keys[..^1])
            {
                node = (node is JsonArray ? node[int.Parse(key)] : node[key])!;
            }

            if (value is null)
            {
                node.AsArray().RemoveAt(int.Parse(keys[^1]));
            }
            else if (node is JsonArray)
            {
                node[int.Parse(keys[^1])] = JsonNode.Parse(value);
            }
            else
            {
                node[keys[^1]] = JsonNode.Parse(value);
            }

            var before = Digest(pathToFile);
            File.WriteAllText(pathToFile, root.ToJsonString());
            if (file != "full" && diagnostic != "SHA-256")
            {
                File.WriteAllText(manifest, File.ReadAllText(manifest).Replace(before, Digest(pathToFile)));
            }

            var error = Assert.Throws<InvalidDataException>(() => new HistoryFixture(manifest).Load());
            Assert.Contains(diagnostic, error.Message);
            if (file == "full")
            {
                Assert.Contains("full.json", error.Message);
            }
        }
        finally { temp.Delete(true); }
    }

    [Theory]
    [InlineData("[{\"open\":2}]", "trade[0].open", "2")]
    [InlineData("[]", "trade[0]", "<missing>")]
    public void LocatesDifference(string actual, string field, string value)
    {
        using var left = JsonDocument.Parse("[{\"open\":1}]");
        using var right = JsonDocument.Parse(actual);
        var error = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            HistoryComparison.Verify(left.RootElement, right.RootElement, "trade"));
        Assert.Contains(field, error.Message);
        Assert.Contains("1", error.Message);
        Assert.Contains(value, error.Message);
    }
}
